using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Project.Multiplayer
{
    /// <summary>
    /// World-space LAN multiplayer UI panel driven by WorldSpaceUIRayPointer and WorldSpaceUIPokeInteractor.
    /// Supports both keyboard/TMP_InputField entry and keyboard-free VR preset/octet stepper buttons.
    /// </summary>
    public class LanConnectionMenuUI : MonoBehaviour
    {
        [Header("Dependencies")]
        [SerializeField] private NetworkLanSessionManager sessionManager;

        [Header("UI Elements")]
        [SerializeField] private TMP_Text statusLabel;
        [SerializeField] private TMP_Text localIpLabel;
        [SerializeField] private TMP_InputField targetIpInput;
        [SerializeField] private TMP_Text targetIpDisplayLabel;

        [SerializeField] private Button hostButton;
        [SerializeField] private Button joinButton;
        [SerializeField] private Button disconnectButton;
        [SerializeField] private Button localhostPresetButton;
        [SerializeField] private Button octet3IncButton;
        [SerializeField] private Button octet3DecButton;
        [SerializeField] private Button octet4IncButton;
        [SerializeField] private Button octet4DecButton;
        [SerializeField] private Button spawnMovingTargetsButton;

        private readonly byte[] ipOctets = { 127, 0, 0, 1 };

        private NetworkLanSessionManager EnsureSessionManager()
        {
            if (Unity.Netcode.NetworkManager.Singleton != null)
            {
                NetworkLanSessionManager singletonSession =
                    Unity.Netcode.NetworkManager.Singleton.GetComponent<NetworkLanSessionManager>();
                if (singletonSession != null)
                {
                    sessionManager = singletonSession;
                    return sessionManager;
                }
            }

            if (sessionManager == null)
                sessionManager = FindObjectOfType<NetworkLanSessionManager>();
            return sessionManager;
        }

        private void Awake()
        {
            if (statusLabel != null)
                statusLabel.enableWordWrapping = true;

            if (EnsureSessionManager() != null)
                ParseIpIntoOctets(sessionManager.TargetIpAddress);
        }

        private void OnEnable()
        {
            BindListeners(true);
            if (sessionManager != null)
                sessionManager.SessionStateChanged += RefreshUI;
            RefreshUI();
        }

        private void OnDisable()
        {
            BindListeners(false);
            if (sessionManager != null)
                sessionManager.SessionStateChanged -= RefreshUI;
        }

        public void ConfigureReferences(
            NetworkLanSessionManager mgr,
            TMP_Text status,
            TMP_Text localIp,
            TMP_InputField ipInput,
            TMP_Text ipDisplay,
            Button host,
            Button join,
            Button disconnect,
            Button localhostPreset,
            Button oct3Inc,
            Button oct3Dec,
            Button oct4Inc,
            Button oct4Dec,
            Button spawnMoving)
        {
            sessionManager = mgr;
            statusLabel = status;
            localIpLabel = localIp;
            targetIpInput = ipInput;
            targetIpDisplayLabel = ipDisplay;
            hostButton = host;
            joinButton = join;
            disconnectButton = disconnect;
            localhostPresetButton = localhostPreset;
            octet3IncButton = oct3Inc;
            octet3DecButton = oct3Dec;
            octet4IncButton = oct4Inc;
            octet4DecButton = oct4Dec;
            spawnMovingTargetsButton = spawnMoving;
        }

        public void RefreshUI()
        {
            if (EnsureSessionManager() == null)
                return;

            if (statusLabel != null)
                statusLabel.text = $"Status: {sessionManager.StatusMessage}";

            if (localIpLabel != null)
                localIpLabel.text = $"My LAN IP: {sessionManager.LocalLanIp}:{sessionManager.LanPort}";

            string targetIp = sessionManager.TargetIpAddress;
            if (targetIpDisplayLabel != null)
                targetIpDisplayLabel.text = $"Join IP: {targetIp}:{sessionManager.LanPort}";

            if (targetIpInput != null && !targetIpInput.isFocused)
            {
                string sanitized = NetworkLanSessionManager.TryNormalizeIPv4(targetIpInput.text, out string normalized)
                    ? normalized
                    : targetIpInput.text;
                if (sanitized != targetIp)
                    targetIpInput.SetTextWithoutNotify(targetIp);
            }

            bool active = sessionManager.Status == NetworkLanSessionManager.SessionStatus.Hosting ||
                          sessionManager.Status == NetworkLanSessionManager.SessionStatus.Connecting ||
                          sessionManager.Status == NetworkLanSessionManager.SessionStatus.ConnectedClient;

            if (hostButton != null)
                hostButton.interactable = !active;
            if (joinButton != null)
                joinButton.interactable = !active;
            if (disconnectButton != null)
                disconnectButton.interactable = active;
            if (spawnMovingTargetsButton != null)
                spawnMovingTargetsButton.interactable = sessionManager.Status == NetworkLanSessionManager.SessionStatus.Hosting;
        }

        private void BindListeners(bool register)
        {
            BindButton(hostButton, OnHostClicked, register);
            BindButton(joinButton, OnJoinClicked, register);
            BindButton(disconnectButton, OnDisconnectClicked, register);
            BindButton(localhostPresetButton, OnLocalhostPresetClicked, register);
            BindButton(octet3IncButton, OnOctet3Inc, register);
            BindButton(octet3DecButton, OnOctet3Dec, register);
            BindButton(octet4IncButton, OnOctet4Inc, register);
            BindButton(octet4DecButton, OnOctet4Dec, register);
            BindButton(spawnMovingTargetsButton, OnSpawnMovingClicked, register);

            if (targetIpInput != null)
            {
                if (register)
                    targetIpInput.onEndEdit.AddListener(OnIpInputEndEdit);
                else
                    targetIpInput.onEndEdit.RemoveListener(OnIpInputEndEdit);
            }
        }

        private static void BindButton(Button btn, UnityEngine.Events.UnityAction action, bool register)
        {
            if (btn == null)
                return;
            if (register)
                btn.onClick.AddListener(action);
            else
                btn.onClick.RemoveListener(action);
        }

        private void OnHostClicked()
        {
            if (EnsureSessionManager() != null)
                sessionManager.StartLanHost();
            RefreshUI();
        }

        private void OnJoinClicked()
        {
            if (EnsureSessionManager() != null)
            {
                string rawInput = targetIpInput != null ? targetIpInput.text : string.Empty;
                string ip;
                if (!string.IsNullOrWhiteSpace(rawInput) && !string.IsNullOrWhiteSpace(rawInput.Replace("\u200B", string.Empty)))
                {
                    ip = NetworkLanSessionManager.TryNormalizeIPv4(rawInput, out string normalized)
                        ? normalized
                        : rawInput;
                    if (NetworkLanSessionManager.TryNormalizeIPv4(ip, out string valid))
                        ParseIpIntoOctets(valid);
                }
                else
                {
                    ip = FormatOctets();
                }

                sessionManager.JoinLanClient(ip);
            }
            RefreshUI();
        }

        private void OnDisconnectClicked()
        {
            if (EnsureSessionManager() != null)
                sessionManager.DisconnectSession();
            RefreshUI();
        }

        private void OnLocalhostPresetClicked()
        {
            // Cycle: 127.0.0.1 -> 192.168.1.2 -> detected LAN subnet (e.g. 10.9.2.2) -> 127.0.0.1
            if (ipOctets[0] == 127)
            {
                ipOctets[0] = 192;
                ipOctets[1] = 168;
                ipOctets[2] = 1;
                ipOctets[3] = 2;
            }
            else if (ipOctets[0] == 192 && ipOctets[1] == 168 &&
                     TryGetDetectedLanOctets(out byte d0, out byte d1, out byte d2) &&
                     (d0 != 192 || d1 != 168))
            {
                ipOctets[0] = d0;
                ipOctets[1] = d1;
                ipOctets[2] = d2;
                ipOctets[3] = 2;
            }
            else
            {
                ipOctets[0] = 127;
                ipOctets[1] = 0;
                ipOctets[2] = 0;
                ipOctets[3] = 1;
            }

            ApplyOctetsToSession();
        }

        private void OnOctet3Inc()
        {
            EnsureLanSubnetPrefix();
            ipOctets[2] = (byte)((ipOctets[2] + 1) & 0xFF);
            ApplyOctetsToSession();
        }

        private void OnOctet3Dec()
        {
            EnsureLanSubnetPrefix();
            ipOctets[2] = (byte)((ipOctets[2] + 255) & 0xFF);
            ApplyOctetsToSession();
        }

        private void OnOctet4Inc()
        {
            EnsureLanSubnetPrefix();
            ipOctets[3] = (byte)((ipOctets[3] + 1) & 0xFF);
            ApplyOctetsToSession();
        }

        private void OnOctet4Dec()
        {
            EnsureLanSubnetPrefix();
            ipOctets[3] = (byte)((ipOctets[3] + 255) & 0xFF);
            ApplyOctetsToSession();
        }

        private void OnSpawnMovingClicked()
        {
            if (sessionManager != null)
                sessionManager.SpawnSampleMovingTargets();
        }

        private void OnIpInputEndEdit(string text)
        {
            if (NetworkLanSessionManager.TryNormalizeIPv4(text, out string normalized))
            {
                ParseIpIntoOctets(normalized);
                if (EnsureSessionManager() != null)
                    sessionManager.SetTargetIpAddress(normalized);
            }
            else if (EnsureSessionManager() != null && !string.IsNullOrWhiteSpace(text))
            {
                sessionManager.SetTargetIpAddress(text);
            }
            RefreshUI();
        }

        private void EnsureLanSubnetPrefix()
        {
            if (ipOctets[0] == 127)
            {
                if (TryGetDetectedLanOctets(out byte d0, out byte d1, out byte d2))
                {
                    ipOctets[0] = d0;
                    ipOctets[1] = d1;
                    ipOctets[2] = d2;
                    ipOctets[3] = 2;
                }
                else
                {
                    ipOctets[0] = 192;
                    ipOctets[1] = 168;
                    ipOctets[2] = 1;
                    ipOctets[3] = 2;
                }
            }
        }

        private bool TryGetDetectedLanOctets(out byte o0, out byte o1, out byte o2)
        {
            o0 = 0;
            o1 = 0;
            o2 = 0;
            string localIp = EnsureSessionManager() != null ? sessionManager.LocalLanIp : NetworkLanSessionManager.DetectLocalIPv4();
            if (!NetworkLanSessionManager.TryNormalizeIPv4(localIp, out string normalized))
                return false;

            string[] parts = normalized.Split('.');
            if (parts.Length != 4)
                return false;

            if (!byte.TryParse(parts[0], out o0) || o0 == 127)
                return false;

            return byte.TryParse(parts[1], out o1) && byte.TryParse(parts[2], out o2);
        }

        private void ApplyOctetsToSession()
        {
            string formatted = FormatOctets();
            if (targetIpInput != null)
                targetIpInput.SetTextWithoutNotify(formatted);
            if (EnsureSessionManager() != null)
                sessionManager.SetTargetIpAddress(formatted);
            RefreshUI();
        }

        private void ParseIpIntoOctets(string ip)
        {
            if (string.IsNullOrWhiteSpace(ip))
                return;

            string[] parts = ip.Trim().Split('.');
            if (parts.Length != 4)
                return;

            for (int i = 0; i < 4; i++)
            {
                if (byte.TryParse(parts[i], out byte b))
                    ipOctets[i] = b;
            }
        }

        private string FormatOctets()
        {
            return $"{ipOctets[0]}.{ipOctets[1]}.{ipOctets[2]}.{ipOctets[3]}";
        }
    }
}
