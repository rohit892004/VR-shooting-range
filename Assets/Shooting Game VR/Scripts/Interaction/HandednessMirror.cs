using UnityEngine;

/// <summary>
/// Mirrors a local X position (and optional Y rotation) whenever VRPlayerSettings.LeftHandedMode changes.
/// Used for handedness-specific weapon UI and body holster/socket transforms.
/// </summary>
public class HandednessMirror : MonoBehaviour
{
    [SerializeField] private VRPlayerSettings playerSettings;
    [SerializeField] private bool mirrorLocalX = true;
    [SerializeField] private bool mirrorLocalYaw;

    private Vector3 rightHandedLocalPosition;
    private Quaternion rightHandedLocalRotation;
    private RectTransform rectTransform;
    private Vector2 rightHandedAnchoredPos;
    private bool capturedBasePose;

    private void Awake()
    {
        CaptureBasePose();
        ResolvePlayerSettings();
    }

    public void SetPlayerSettings(VRPlayerSettings settings)
    {
        if (playerSettings == settings)
            return;

        if (playerSettings != null && isActiveAndEnabled)
            playerSettings.LeftHandedModeChanged -= OnLeftHandedModeChanged;

        playerSettings = settings;

        if (playerSettings != null && isActiveAndEnabled)
        {
            playerSettings.LeftHandedModeChanged += OnLeftHandedModeChanged;
            Apply(playerSettings.LeftHandedMode);
        }
    }

    private VRPlayerSettings ResolvePlayerSettings()
    {
        if (playerSettings == null)
            playerSettings = GetComponentInParent<VRPlayerSettings>();
        if (playerSettings == null)
            playerSettings = FindObjectOfType<VRPlayerSettings>();
        return playerSettings;
    }

    private void OnEnable()
    {
        CaptureBasePose();
        VRPlayerSettings settings = ResolvePlayerSettings();
        if (settings != null)
        {
            settings.LeftHandedModeChanged -= OnLeftHandedModeChanged;
            settings.LeftHandedModeChanged += OnLeftHandedModeChanged;
            Apply(settings.LeftHandedMode);
        }
    }

    private void Start()
    {
        VRPlayerSettings settings = ResolvePlayerSettings();
        if (settings != null)
        {
            settings.LeftHandedModeChanged -= OnLeftHandedModeChanged;
            settings.LeftHandedModeChanged += OnLeftHandedModeChanged;
            Apply(settings.LeftHandedMode);
        }
    }

    private void OnDisable()
    {
        if (playerSettings != null)
            playerSettings.LeftHandedModeChanged -= OnLeftHandedModeChanged;
    }

    private void CaptureBasePose()
    {
        if (capturedBasePose)
            return;

        capturedBasePose = true;
        rectTransform = GetComponent<RectTransform>();
        if (rectTransform != null)
            rightHandedAnchoredPos = rectTransform.anchoredPosition;

        rightHandedLocalPosition = transform.localPosition;
        rightHandedLocalRotation = transform.localRotation;
    }

    private void OnLeftHandedModeChanged(bool leftHanded)
    {
        Apply(leftHanded);
    }

    public void Apply(bool leftHanded)
    {
        CaptureBasePose();

        if (mirrorLocalX)
        {
            if (rectTransform != null)
            {
                Vector2 anchored = rightHandedAnchoredPos;
                anchored.x = leftHanded ? -rightHandedAnchoredPos.x : rightHandedAnchoredPos.x;
                rectTransform.anchoredPosition = anchored;
            }
            else
            {
                Vector3 localPos = rightHandedLocalPosition;
                localPos.x = leftHanded ? -rightHandedLocalPosition.x : rightHandedLocalPosition.x;
                transform.localPosition = localPos;
            }
        }

        if (mirrorLocalYaw)
        {
            Vector3 euler = rightHandedLocalRotation.eulerAngles;
            if (leftHanded)
                euler.y = -euler.y;
            transform.localRotation = Quaternion.Euler(euler);
        }
    }
}
