using System;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Manages VR player comfort and handedness settings:
/// - Left-handed mode (swaps main vs off hand, mirrors shoulder anchor, holsters, and handedness UI)
/// - Seated mode (adjusts XROrigin vertical offset so seated head height maps to standing world scale)
/// </summary>
public class VRPlayerSettings : MonoBehaviour
{
    [Header("Hands & Rig")]
    [SerializeField] private CustomHand leftHand;
    [SerializeField] private CustomHand rightHand;
    [SerializeField] private XROrigin xrOrigin;
    [SerializeField] private Transform cameraOffset;
    [SerializeField] private Transform headTransform;

    [Header("Left-Handed Mode")]
    [SerializeField] private bool leftHandedMode;
    [SerializeField] private Transform shoulderAnchor;
    [SerializeField] private Vector3 rightHandedShoulderOffset = new Vector3(0.18f, -0.18f, -0.04f);

    [Header("Body Holsters / Pouches")]
    [SerializeField] private Transform bodyHolsterRoot;
    [SerializeField] private float holsterVerticalOffset = -0.58f;

    [Header("Seated Mode")]
    [SerializeField] private bool seatedMode;
    [SerializeField] private float standingCameraYOffset = 0f;
    [SerializeField] private float targetStandingEyeHeight = 1.65f;
    [SerializeField] private float deviceModeSeatedBoost = 0.45f;

    [Header("Debug / Play Mode Shortcuts & UI")]
    [SerializeField] private bool enableKeyboardShortcuts = true;
    [SerializeField] private TMP_Text statusText;

    public bool LeftHandedMode => leftHandedMode;
    public bool SeatedMode => seatedMode;
    public CustomHand LeftHand => leftHand;
    public CustomHand RightHand => rightHand;
    public CustomHand MainHand => leftHandedMode ? leftHand : rightHand;
    public CustomHand OffHand => leftHandedMode ? rightHand : leftHand;
    public Transform ShoulderAnchor => shoulderAnchor;

    public event Action<bool> LeftHandedModeChanged;
    public event Action<bool> SeatedModeChanged;

    private void Awake()
    {
        if (xrOrigin == null)
            xrOrigin = GetComponent<XROrigin>();

        if (cameraOffset == null && xrOrigin != null && xrOrigin.CameraFloorOffsetObject != null)
            cameraOffset = xrOrigin.CameraFloorOffsetObject.transform;

        if (headTransform == null && xrOrigin != null && xrOrigin.Camera != null)
            headTransform = xrOrigin.Camera.transform;

        if (xrOrigin != null && xrOrigin.RequestedTrackingOriginMode == XROrigin.TrackingOriginMode.Floor)
            standingCameraYOffset = 0f;
    }

    private void Start()
    {
        ApplySeatedMode();
        UpdateShoulderAndHolsterAnchors();
        LeftHandedModeChanged?.Invoke(leftHandedMode);
        SeatedModeChanged?.Invoke(seatedMode);
        RefreshStatusText();
    }

    private void Update()
    {
        if (!enableKeyboardShortcuts || Keyboard.current == null)
            return;

        if (Keyboard.current.lKey.wasPressedThisFrame)
            ToggleLeftHandedMode();

        if (Keyboard.current.cKey.wasPressedThisFrame)
            ToggleSeatedMode();
    }

    private void LateUpdate()
    {
        UpdateShoulderAndHolsterAnchors();
    }

    public bool IsMainHand(CustomHand hand)
    {
        return hand != null && hand == MainHand;
    }

    [ContextMenu("Toggle Left-Handed Mode")]
    public void ToggleLeftHandedMode()
    {
        SetLeftHandedMode(!leftHandedMode);
    }

    public void SetLeftHandedMode(bool enabled)
    {
        if (leftHandedMode == enabled)
            return;

        leftHandedMode = enabled;
        UpdateShoulderAndHolsterAnchors();
        LeftHandedModeChanged?.Invoke(leftHandedMode);
        RefreshStatusText();
    }

    [ContextMenu("Toggle Seated Mode")]
    public void ToggleSeatedMode()
    {
        SetSeatedMode(!seatedMode);
    }

    public void SetSeatedMode(bool enabled)
    {
        if (seatedMode == enabled)
            return;

        seatedMode = enabled;
        ApplySeatedMode();
        SeatedModeChanged?.Invoke(seatedMode);
        RefreshStatusText();
    }

    /// <summary>
    /// Recomputes the vertical offset for the current seated head height.
    /// </summary>
    public void RecenterSeatedHeight()
    {
        ApplySeatedMode();
        RefreshStatusText();
    }

    private void ApplySeatedMode()
    {
        bool isFloorOrigin = xrOrigin != null && xrOrigin.RequestedTrackingOriginMode == XROrigin.TrackingOriginMode.Floor;
        float targetOffsetY = isFloorOrigin ? 0f : standingCameraYOffset;

        if (seatedMode)
        {
            float headLocalY = headTransform != null ? headTransform.localPosition.y : 0f;
            if (headLocalY > 0.2f)
                targetOffsetY = Mathf.Max(0f, targetStandingEyeHeight - headLocalY);
            else
                targetOffsetY = (isFloorOrigin ? 0f : standingCameraYOffset) + deviceModeSeatedBoost;
        }

        if (xrOrigin != null)
            xrOrigin.CameraYOffset = targetOffsetY;

        if (cameraOffset != null)
        {
            Vector3 localPos = cameraOffset.localPosition;
            localPos.y = targetOffsetY;
            cameraOffset.localPosition = localPos;
        }
    }

    private void UpdateShoulderAndHolsterAnchors()
    {
        if (headTransform == null)
            return;

        Quaternion yawOnly = Quaternion.Euler(0f, headTransform.eulerAngles.y, 0f);

        if (shoulderAnchor != null)
        {
            Vector3 offset = rightHandedShoulderOffset;
            if (leftHandedMode)
                offset.x = -offset.x;

            shoulderAnchor.position = headTransform.position + yawOnly * offset;
            shoulderAnchor.rotation = yawOnly;
        }

        if (bodyHolsterRoot != null)
        {
            bodyHolsterRoot.position = headTransform.position + new Vector3(0f, holsterVerticalOffset, 0f);
            bodyHolsterRoot.rotation = yawOnly;
        }
    }

    private void RefreshStatusText()
    {
        if (statusText == null)
            return;

        string handLabel = leftHandedMode ? "LEFT-HANDED" : "RIGHT-HANDED";
        string poseLabel = seatedMode ? "SEATED" : "STANDING";
        statusText.text = $"Handedness [L]: {handLabel}\nPosture [C]: {poseLabel}";
    }
}
