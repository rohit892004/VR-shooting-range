using System;
using System.Collections;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

namespace Project.Multiplayer
{
    /// <summary>
    /// Coordinates two-player LAN Host / Client sessions using Unity Netcode for GameObjects + UnityTransport,
    /// including clean disconnect, reconnect/rejoin, and offline fallback cleanup.
    /// </summary>
    public class NetworkLanSessionManager : MonoBehaviour
    {
        public enum SessionStatus
        {
            Offline,
            Hosting,
            Connecting,
            ConnectedClient,
            Disconnected
        }

        [Header("Network Components")]
        [SerializeField] private NetworkManager networkManager;
        [SerializeField] private UnityTransport unityTransport;
        [SerializeField] private NetworkRangeGameState rangeGameState;

        [Header("LAN Settings")]
        [SerializeField] private string targetIpAddress = "127.0.0.1";
        [SerializeField] private ushort lanPort = 7777;
        [SerializeField] [Min(2)] private int maxLanConnectAttempts = 8;
        [SerializeField] [Min(2f)] private float connectAttemptTimeoutSeconds = 9.0f;
        [SerializeField] private bool offsetClientRigSideBySide = true;
        [SerializeField] private Vector3 clientLaneOffset = new Vector3(1.1f, 0f, 0f);

        private string statusMessage = "Offline (Single Player)";
        private bool hasAppliedLaneOffset;
        private Vector3 savedPlayerRootPos;
        private bool callbacksRegistered;
        private bool transportEventsRegistered;
        private bool isConnectingAttempt;
        private float connectStartedUnscaledTime;
        private int lastReportedConnectSecond = -1;
        private bool transportFailureTriggered;
        private bool transportDisconnectDuringConnect;

        public SessionStatus Status { get; private set; } = SessionStatus.Offline;
        public string TargetIpAddress => targetIpAddress;
        public ushort LanPort => lanPort;
        public string LocalLanIp { get; private set; } = "127.0.0.1";
        public string StatusMessage => statusMessage;
        public string LastConnectionError { get; private set; } = string.Empty;
        public int ConnectedClientCount
        {
            get
            {
                if (networkManager == null || !networkManager.IsListening)
                    return 0;
                return networkManager.IsServer ? networkManager.ConnectedClientsIds.Count : 1;
            }
        }

        public event Action SessionStateChanged;

        private void Awake()
        {
            NetworkManager ownNm = GetComponent<NetworkManager>();
            if (ownNm != null && NetworkManager.Singleton != null && NetworkManager.Singleton != ownNm)
            {
                Destroy(gameObject);
                return;
            }

            ResolveNetworkReferences();
            LocalLanIp = DetectLocalIPv4();
        }

        private void OnEnable()
        {
            RegisterCallbacks();
        }

        private void Start()
        {
            TryAutoJoinFromCommandLine();
        }

        private void TryAutoJoinFromCommandLine()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "-autolanclient", StringComparison.OrdinalIgnoreCase))
                {
                    string ip = (i + 1 < args.Length && !args[i + 1].StartsWith("-")) ? args[i + 1] : "127.0.0.1";
                    StartCoroutine(DelayedAutoJoinCoroutine(ip));
                    return;
                }
            }
        }

        private IEnumerator DelayedAutoJoinCoroutine(string ip)
        {
            yield return new WaitForSecondsRealtime(0.4f);
            JoinLanClient(ip);
        }

        private void OnDisable()
        {
            UnregisterCallbacks();
        }

        private void Update()
        {
            if (Status != SessionStatus.Connecting || !isConnectingAttempt)
                return;

            float elapsed = Time.unscaledTime - connectStartedUnscaledTime;
            int wholeSec = Mathf.FloorToInt(elapsed);
            if (wholeSec != lastReportedConnectSecond)
            {
                lastReportedConnectSecond = wholeSec;
                statusMessage = $"CONNECTING -> {targetIpAddress}:{lanPort} ({wholeSec}s)...";
                SessionStateChanged?.Invoke();
            }

            if (elapsed >= connectAttemptTimeoutSeconds)
                HandleConnectAttemptFailed(timedOut: true, reasonOverride: null);
        }

        public static bool TryNormalizeIPv4(string raw, out string normalizedIp)
        {
            normalizedIp = string.Empty;
            if (string.IsNullOrWhiteSpace(raw))
                return false;

            string cleaned = raw
                .Replace("\u200B", string.Empty)
                .Replace("\uFEFF", string.Empty)
                .Trim();

            string[] parts = cleaned.Split('.');
            if (parts.Length != 4)
                return false;

            byte[] octets = new byte[4];
            for (int i = 0; i < 4; i++)
            {
                if (!byte.TryParse(parts[i].Trim(), out octets[i]))
                    return false;
            }

            normalizedIp = $"{octets[0]}.{octets[1]}.{octets[2]}.{octets[3]}";
            return true;
        }

        public void SetTargetIpAddress(string ip)
        {
            if (TryNormalizeIPv4(ip, out string normalized))
                targetIpAddress = normalized;
            else if (!string.IsNullOrWhiteSpace(ip))
                targetIpAddress = ip.Replace("\u200B", string.Empty).Trim();

            SessionStateChanged?.Invoke();
        }

        public bool StartLanHost()
        {
            ResolveNetworkReferences();
            if (networkManager == null || unityTransport == null)
            {
                LastConnectionError = "Missing NetworkManager or UnityTransport.";
                statusMessage = LastConnectionError;
                SessionStateChanged?.Invoke();
                return false;
            }

            if (networkManager.IsListening)
                networkManager.Shutdown();

            isConnectingAttempt = false;
            LastConnectionError = string.Empty;
            LocalLanIp = DetectLocalIPv4();

            // Bind explicitly on 0.0.0.0 (all interfaces) so remote Wi-Fi/LAN machines can reach port lanPort.
            unityTransport.SetConnectionData("127.0.0.1", lanPort, "0.0.0.0");
            RegisterCallbacks();

            bool approvalEnabled = networkManager.NetworkConfig != null && networkManager.NetworkConfig.ConnectionApproval;
            bool hasApprovalCallback = networkManager.ConnectionApprovalCallback != null;
            uint protocolVer = networkManager.NetworkConfig != null ? networkManager.NetworkConfig.ProtocolVersion : 0u;

            Debug.Log(
                $"[NetworkLanSessionManager] Starting LAN Host: ListenEndPoint={unityTransport.ConnectionData.ListenEndPoint}, " +
                $"ServerEndPoint={unityTransport.ConnectionData.ServerEndPoint}, LocalLanIp={LocalLanIp}:{lanPort}, " +
                $"ConnectionApproval={approvalEnabled} (Callback={hasApprovalCallback}), ProtocolVersion={protocolVer}, " +
                $"AllCandidateIPs=[{GetCandidateIPv4Summary()}]");

            if (approvalEnabled || hasApprovalCallback)
                Debug.LogWarning("[NetworkLanSessionManager] ConnectionApproval is enabled; unmatched payloads will reject cross-PC clients.");

            bool started = networkManager.StartHost();
            if (started && networkManager.IsListening)
            {
                Status = SessionStatus.Hosting;
                statusMessage = $"HOSTING {LocalLanIp}:{lanPort} (1/2)";
            }
            else
            {
                Status = SessionStatus.Disconnected;
                LastConnectionError = $"Host bind failed on 0.0.0.0:{lanPort} (port in use or blocked)";
                statusMessage = LastConnectionError;
                Debug.LogError($"[NetworkLanSessionManager] {LastConnectionError}");
                started = false;
            }

            SessionStateChanged?.Invoke();
            return started;
        }

        public bool JoinLanClient(string ipOverride = null)
        {
            ResolveNetworkReferences();
            if (networkManager == null || unityTransport == null)
            {
                LastConnectionError = "Missing NetworkManager or UnityTransport.";
                statusMessage = LastConnectionError;
                SessionStateChanged?.Invoke();
                return false;
            }

            string rawIp = !string.IsNullOrWhiteSpace(ipOverride) ? ipOverride : targetIpAddress;
            if (!TryNormalizeIPv4(rawIp, out string normalizedIp))
            {
                LastConnectionError = $"Invalid IPv4 address '{rawIp}'";
                Status = SessionStatus.Disconnected;
                statusMessage = $"Join Failed: {LastConnectionError}";
                Debug.LogError($"[NetworkLanSessionManager] {statusMessage}");
                SessionStateChanged?.Invoke();
                return false;
            }

            targetIpAddress = normalizedIp;
            LocalLanIp = DetectLocalIPv4();

            if (networkManager.IsListening)
                networkManager.Shutdown();

            unityTransport.ConnectTimeoutMS = 1000;
            unityTransport.MaxConnectAttempts = Mathf.Max(2, maxLanConnectAttempts);
            unityTransport.SetConnectionData(targetIpAddress, lanPort);
            RegisterCallbacks();

            isConnectingAttempt = true;
            connectStartedUnscaledTime = Time.unscaledTime;
            lastReportedConnectSecond = 0;
            transportFailureTriggered = false;
            transportDisconnectDuringConnect = false;
            LastConnectionError = string.Empty;

            uint protocolVer = networkManager.NetworkConfig != null ? networkManager.NetworkConfig.ProtocolVersion : 0u;
            bool approvalEnabled = networkManager.NetworkConfig != null && networkManager.NetworkConfig.ConnectionApproval;
            Debug.Log(
                $"[NetworkLanSessionManager] Joining LAN Host: Target={unityTransport.ConnectionData.ServerEndPoint}, " +
                $"LocalLanIp={LocalLanIp}, ConnectTimeoutMS={unityTransport.ConnectTimeoutMS}, " +
                $"MaxAttempts={unityTransport.MaxConnectAttempts}, ProtocolVersion={protocolVer}, ConnectionApproval={approvalEnabled}");

            bool started = networkManager.StartClient();
            if (started)
            {
                Status = SessionStatus.Connecting;
                statusMessage = $"CONNECTING -> {targetIpAddress}:{lanPort} (0s)...";
            }
            else
            {
                isConnectingAttempt = false;
                LastConnectionError = $"Client socket start failed for {targetIpAddress}:{lanPort}";
                Status = SessionStatus.Disconnected;
                statusMessage = $"Join Failed: {LastConnectionError}";
                Debug.LogError($"[NetworkLanSessionManager] {statusMessage}");
            }

            SessionStateChanged?.Invoke();
            return started;
        }

        public void DisconnectSession()
        {
            ResolveNetworkReferences();
            isConnectingAttempt = false;

            if (networkManager != null && networkManager.IsListening)
                networkManager.Shutdown();

            CleanupAfterDisconnect("Disconnected (Ready to Host/Rejoin)");
        }

        /// <summary>
        /// Convenience helper for testing moving pooled targets in 2-player LAN matches.
        /// </summary>
        public void SpawnSampleMovingTargets()
        {
            if (networkManager == null || !networkManager.IsServer)
                return;

            if (rangeGameState == null)
                rangeGameState = FindObjectOfType<NetworkRangeGameState>();

            if (rangeGameState == null)
                return;

            rangeGameState.SpawnNetworkTarget(0, new Vector3(-1.8f, 1.4f, 6.0f), Quaternion.identity, 0.2f);
            rangeGameState.SpawnNetworkTarget(1, new Vector3(0.0f, 1.2f, 7.0f), Quaternion.identity, 0.7f);
            rangeGameState.SpawnNetworkTarget(2, new Vector3(1.8f, 1.5f, 6.5f), Quaternion.identity, 1.4f);
        }

        private void RegisterCallbacks()
        {
            ResolveNetworkReferences();
            if (!callbacksRegistered && networkManager != null)
            {
                callbacksRegistered = true;
                networkManager.OnServerStarted += HandleServerStarted;
                networkManager.OnClientConnectedCallback += HandleClientConnected;
                networkManager.OnClientDisconnectCallback += HandleClientDisconnected;
                networkManager.OnClientStopped += HandleClientStopped;
                networkManager.OnTransportFailure += HandleTransportFailure;
            }

            if (!transportEventsRegistered && unityTransport != null)
            {
                transportEventsRegistered = true;
                unityTransport.OnTransportEvent += HandleTransportEvent;
            }
        }

        private void UnregisterCallbacks()
        {
            if (callbacksRegistered && networkManager != null)
            {
                callbacksRegistered = false;
                networkManager.OnServerStarted -= HandleServerStarted;
                networkManager.OnClientConnectedCallback -= HandleClientConnected;
                networkManager.OnClientDisconnectCallback -= HandleClientDisconnected;
                networkManager.OnClientStopped -= HandleClientStopped;
                networkManager.OnTransportFailure -= HandleTransportFailure;
            }

            if (transportEventsRegistered && unityTransport != null)
            {
                transportEventsRegistered = false;
                unityTransport.OnTransportEvent -= HandleTransportEvent;
            }
        }

        private void HandleTransportEvent(NetworkEvent eventType, ulong clientId, ArraySegment<byte> payload, float receiveTime)
        {
            if (eventType == NetworkEvent.TransportFailure)
            {
                transportFailureTriggered = true;
                Debug.LogError($"[NetworkLanSessionManager] UnityTransport reported TransportFailure (clientId={clientId}, target={targetIpAddress}:{lanPort}).");
            }
            else if (eventType == NetworkEvent.Disconnect && Status == SessionStatus.Connecting && isConnectingAttempt)
            {
                transportDisconnectDuringConnect = true;
                Debug.LogWarning($"[NetworkLanSessionManager] UnityTransport Disconnect while connecting to {targetIpAddress}:{lanPort} (clientId={clientId}).");
            }
        }

        private void HandleServerStarted()
        {
            isConnectingAttempt = false;
            Status = SessionStatus.Hosting;
            statusMessage = $"HOSTING {LocalLanIp}:{lanPort} ({ConnectedClientCount}/2)";
            SessionStateChanged?.Invoke();
        }

        private void HandleClientConnected(ulong clientId)
        {
            if (networkManager == null)
                return;

            if (networkManager.IsServer)
            {
                statusMessage = $"HOSTING {LocalLanIp}:{lanPort} ({ConnectedClientCount}/2)";
                SessionStateChanged?.Invoke();
                return;
            }

            if (clientId == networkManager.LocalClientId)
            {
                isConnectingAttempt = false;
                LastConnectionError = string.Empty;
                Status = SessionStatus.ConnectedClient;
                statusMessage = $"CONNECTED to {targetIpAddress}:{lanPort}";
                Debug.Log($"[NetworkLanSessionManager] Client connected cleanly: localClientId={clientId}, endpoint={targetIpAddress}:{lanPort}");
                if (offsetClientRigSideBySide)
                    ApplyClientLaneOffset(true);
                SessionStateChanged?.Invoke();
            }
        }

        private void HandleClientDisconnected(ulong clientId)
        {
            if (networkManager == null)
                return;

            if (networkManager.IsServer)
            {
                // Host remains alive cleanly when guest disconnects!
                if (clientId != NetworkManager.ServerClientId)
                {
                    int remaining = Mathf.Max(1, networkManager.ConnectedClientsIds.Count - 1);
                    statusMessage = $"HOSTING {LocalLanIp}:{lanPort} ({remaining}/2) - Client Left";
                    SessionStateChanged?.Invoke();
                }
                return;
            }

            if (clientId == networkManager.LocalClientId || !networkManager.IsConnectedClient)
            {
                if (isConnectingAttempt)
                {
                    HandleConnectAttemptFailed(timedOut: false, reasonOverride: networkManager.DisconnectReason);
                }
                else
                {
                    string reason = !string.IsNullOrEmpty(networkManager.DisconnectReason)
                        ? $"Disconnected: {networkManager.DisconnectReason}"
                        : "Disconnected from Host (Ready to Rejoin)";
                    CleanupAfterDisconnect(reason);
                }
            }
        }

        private void HandleClientStopped(bool isHostMode)
        {
            if (isHostMode || Status != SessionStatus.Connecting || !isConnectingAttempt)
                return;

            HandleConnectAttemptFailed(timedOut: false, reasonOverride: networkManager != null ? networkManager.DisconnectReason : null);
        }

        private void HandleTransportFailure()
        {
            transportFailureTriggered = true;
            if (isConnectingAttempt)
                HandleConnectAttemptFailed(timedOut: false, reasonOverride: null);
            else
                CleanupAfterDisconnect($"Transport Failure on {targetIpAddress}:{lanPort} (Socket Error / Port Blocked)");
        }

        private void HandleConnectAttemptFailed(bool timedOut, string reasonOverride)
        {
            if (!isConnectingAttempt)
                return;

            isConnectingAttempt = false;
            float elapsed = Time.unscaledTime - connectStartedUnscaledTime;
            string ngoReason = !string.IsNullOrEmpty(reasonOverride)
                ? reasonOverride
                : (networkManager != null ? networkManager.DisconnectReason : string.Empty);

            string diagnosis;
            if (!string.IsNullOrEmpty(ngoReason))
            {
                diagnosis = $"Approval/Server Rejected: {ngoReason}";
            }
            else if (transportFailureTriggered)
            {
                diagnosis = $"Transport/Socket Error -> {targetIpAddress}:{lanPort} (Check Wi-Fi/Firewall)";
            }
            else if (timedOut || elapsed >= Mathf.Min(connectAttemptTimeoutSeconds - 0.5f, 4.0f))
            {
                diagnosis = $"Connection Timed Out -> {targetIpAddress}:{lanPort} (Check Host running, same Wi-Fi, & UDP {lanPort} firewall)";
            }
            else if (transportDisconnectDuringConnect)
            {
                diagnosis = $"Connection Refused / Unreachable -> {targetIpAddress}:{lanPort} (Host not listening or UDP {lanPort} blocked)";
            }
            else
            {
                diagnosis = $"Connection Failed -> {targetIpAddress}:{lanPort}";
            }

            LastConnectionError = diagnosis;
            Debug.LogError(
                $"[NetworkLanSessionManager] {diagnosis} | elapsed={elapsed:F2}s, disconnectDuringConnect={transportDisconnectDuringConnect}, " +
                $"transportFail={transportFailureTriggered}, ngoReason='{ngoReason}'");

            if (networkManager != null && networkManager.IsListening)
                networkManager.Shutdown();

            CleanupAfterDisconnect(diagnosis);
        }

        private void CleanupAfterDisconnect(string reason)
        {
            isConnectingAttempt = false;
            ApplyClientLaneOffset(false);

            foreach (GunController gun in FindObjectsOfType<GunController>(true))
                gun.PredictOnlyLocally = false;

            TargetManager tm = FindObjectOfType<TargetManager>();
            if (tm != null)
                tm.SetMultiplayerState(false, false);

            Status = SessionStatus.Disconnected;
            statusMessage = reason;
            SessionStateChanged?.Invoke();
        }

        private void ApplyClientLaneOffset(bool enable)
        {
            VRPlayerSettings settings = FindObjectOfType<VRPlayerSettings>();
            Transform playerRoot = settings != null ? settings.transform : GameObject.Find("VR Player")?.transform;
            if (playerRoot == null)
                return;

            if (enable && !hasAppliedLaneOffset)
            {
                savedPlayerRootPos = playerRoot.position;
                playerRoot.position = savedPlayerRootPos + clientLaneOffset;
                hasAppliedLaneOffset = true;
            }
            else if (!enable && hasAppliedLaneOffset)
            {
                playerRoot.position = savedPlayerRootPos;
                hasAppliedLaneOffset = false;
            }
        }

        private void ResolveNetworkReferences()
        {
            if (networkManager == null)
                networkManager = GetComponent<NetworkManager>();
            if (networkManager == null)
                networkManager = NetworkManager.Singleton;
            if (unityTransport == null && networkManager != null)
                unityTransport = networkManager.GetComponent<UnityTransport>();
            if (rangeGameState == null)
                rangeGameState = FindObjectOfType<NetworkRangeGameState>();
        }

        public static string DetectLocalIPv4()
        {
            try
            {
                // First ask OS routing table which outbound LAN interface handles traffic (avoids Hyper-V/VMware/APIPA).
                string routedIp = DetectOutboundRoutedIPv4();
                if (!string.IsNullOrEmpty(routedIp))
                    return routedIp;

                string bestFallback = null;
                int bestScore = int.MinValue;

                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                        continue;

                    if (IsVirtualOrNonLanAdapter(ni.Name, ni.Description))
                        continue;

                    IPInterfaceProperties props = ni.GetIPProperties();
                    bool hasGateway = false;
                    foreach (GatewayIPAddressInformation gw in props.GatewayAddresses)
                    {
                        if (gw != null && gw.Address != null &&
                            gw.Address.AddressFamily == AddressFamily.InterNetwork &&
                            !IPAddress.IsLoopback(gw.Address) &&
                            !gw.Address.Equals(IPAddress.Any))
                        {
                            hasGateway = true;
                            break;
                        }
                    }

                    foreach (UnicastIPAddressInformation addr in props.UnicastAddresses)
                    {
                        if (addr.Address.AddressFamily != AddressFamily.InterNetwork ||
                            IPAddress.IsLoopback(addr.Address) ||
                            IsLinkLocalApipa(addr.Address))
                            continue;

                        int score = 0;
                        if (hasGateway) score += 100;
                        if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) score += 20;
                        else if (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet) score += 15;

                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestFallback = addr.Address.ToString();
                        }
                    }
                }

                if (!string.IsNullOrEmpty(bestFallback))
                    return bestFallback;

                IPAddress[] hostAddrs = Dns.GetHostAddresses(Dns.GetHostName());
                for (int i = 0; i < hostAddrs.Length; i++)
                {
                    if (hostAddrs[i].AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(hostAddrs[i]) &&
                        !IsLinkLocalApipa(hostAddrs[i]))
                    {
                        return hostAddrs[i].ToString();
                    }
                }
            }
            catch
            {
                // Fallback safely on restricted sandboxes
            }

            return "127.0.0.1";
        }

        private static string DetectOutboundRoutedIPv4()
        {
            try
            {
                using Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.Connect("8.8.8.8", 65530);
                if (socket.LocalEndPoint is IPEndPoint endPoint &&
                    endPoint.Address != null &&
                    endPoint.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(endPoint.Address) &&
                    !IPAddress.Any.Equals(endPoint.Address) &&
                    !IsLinkLocalApipa(endPoint.Address))
                {
                    return endPoint.Address.ToString();
                }
            }
            catch
            {
                // Ignore if offline / no default route
            }

            return null;
        }

        private static bool IsLinkLocalApipa(IPAddress address)
        {
            byte[] bytes = address.GetAddressBytes();
            return bytes.Length == 4 && bytes[0] == 169 && bytes[1] == 254;
        }

        private static bool IsVirtualOrNonLanAdapter(string name, string description)
        {
            string combined = $"{name} {description}".ToLowerInvariant();
            return combined.Contains("vethernet") ||
                   combined.Contains("vmware") ||
                   combined.Contains("virtualbox") ||
                   combined.Contains("hyper-v") ||
                   combined.Contains("wsl") ||
                   combined.Contains("zerotier") ||
                   combined.Contains("tailscale") ||
                   combined.Contains("bluetooth") ||
                   combined.Contains("npcap") ||
                   combined.Contains("loopback") ||
                   combined.Contains("vpn");
        }

        private static string GetCandidateIPv4Summary()
        {
            try
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                        continue;

                    foreach (UnicastIPAddressInformation addr in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (addr.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(addr.Address))
                        {
                            if (sb.Length > 0) sb.Append(", ");
                            sb.Append(ni.Name).Append('=').Append(addr.Address);
                        }
                    }
                }
                return sb.ToString();
            }
            catch
            {
                return string.Empty;
            }
        }
    }
}
