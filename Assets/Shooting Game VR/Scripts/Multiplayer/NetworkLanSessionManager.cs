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

        public void SetTargetIpAddress(string ip)
        {
            if (!string.IsNullOrWhiteSpace(ip))
                targetIpAddress = ip.Trim();
            SessionStateChanged?.Invoke();
        }

        public bool StartLanHost()
        {
            ResolveNetworkReferences();
            if (networkManager == null || unityTransport == null)
            {
                statusMessage = "Missing NetworkManager or UnityTransport.";
                SessionStateChanged?.Invoke();
                return false;
            }

            if (networkManager.IsListening)
                networkManager.Shutdown();

            LocalLanIp = DetectLocalIPv4();
            unityTransport.SetConnectionData("127.0.0.1", lanPort, "0.0.0.0");
            RegisterCallbacks();

            bool started = networkManager.StartHost();
            if (started)
            {
                Status = SessionStatus.Hosting;
                statusMessage = $"HOSTING {LocalLanIp}:{lanPort} (1/2)";
            }
            else
            {
                Status = SessionStatus.Offline;
                statusMessage = "Host start failed.";
            }

            SessionStateChanged?.Invoke();
            return started;
        }

        public bool JoinLanClient(string ipOverride = null)
        {
            ResolveNetworkReferences();
            if (networkManager == null || unityTransport == null)
            {
                statusMessage = "Missing NetworkManager or UnityTransport.";
                SessionStateChanged?.Invoke();
                return false;
            }

            if (!string.IsNullOrWhiteSpace(ipOverride))
                targetIpAddress = ipOverride.Trim();

            if (networkManager.IsListening)
                networkManager.Shutdown();

            unityTransport.SetConnectionData(targetIpAddress, lanPort);
            RegisterCallbacks();

            bool started = networkManager.StartClient();
            if (started)
            {
                Status = SessionStatus.Connecting;
                statusMessage = $"CONNECTING -> {targetIpAddress}:{lanPort}...";
            }
            else
            {
                Status = SessionStatus.Offline;
                statusMessage = $"Failed to start client for {targetIpAddress}:{lanPort}.";
            }

            SessionStateChanged?.Invoke();
            return started;
        }

        public void DisconnectSession()
        {
            ResolveNetworkReferences();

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
            if (callbacksRegistered || networkManager == null)
                return;

            callbacksRegistered = true;
            networkManager.OnServerStarted += HandleServerStarted;
            networkManager.OnClientConnectedCallback += HandleClientConnected;
            networkManager.OnClientDisconnectCallback += HandleClientDisconnected;
            networkManager.OnTransportFailure += HandleTransportFailure;
        }

        private void UnregisterCallbacks()
        {
            if (!callbacksRegistered || networkManager == null)
                return;

            callbacksRegistered = false;
            networkManager.OnServerStarted -= HandleServerStarted;
            networkManager.OnClientConnectedCallback -= HandleClientConnected;
            networkManager.OnClientDisconnectCallback -= HandleClientDisconnected;
            networkManager.OnTransportFailure -= HandleTransportFailure;
        }

        private void HandleServerStarted()
        {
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
                Status = SessionStatus.ConnectedClient;
                statusMessage = $"CONNECTED to {targetIpAddress}:{lanPort}";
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
                CleanupAfterDisconnect("Disconnected from Host (Ready to Rejoin)");
            }
        }

        private void HandleTransportFailure()
        {
            CleanupAfterDisconnect("Transport Failure (Disconnected)");
        }

        private void CleanupAfterDisconnect(string reason)
        {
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
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                        continue;

                    IPInterfaceProperties props = ni.GetIPProperties();
                    foreach (UnicastIPAddressInformation addr in props.UnicastAddresses)
                    {
                        if (addr.Address.AddressFamily == AddressFamily.InterNetwork &&
                            !IPAddress.IsLoopback(addr.Address))
                        {
                            return addr.Address.ToString();
                        }
                    }
                }

                IPAddress[] hostAddrs = Dns.GetHostAddresses(Dns.GetHostName());
                for (int i = 0; i < hostAddrs.Length; i++)
                {
                    if (hostAddrs[i].AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(hostAddrs[i]))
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
    }
}
