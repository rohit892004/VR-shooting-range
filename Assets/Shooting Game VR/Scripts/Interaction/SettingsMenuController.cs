using Project.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Stationary world-space settings menu panel wired to VRLocomotion, VRPlayerSettings,
/// and versioned JSON SaveSystem (turn mode, snap angle, smooth speed, vignette, handedness, seated mode).
/// </summary>
public class SettingsMenuController : MonoBehaviour
{
    [Header("System References")]
    [SerializeField] private VRLocomotion locomotion;
    [SerializeField] private VRPlayerSettings playerSettings;
    [SerializeField] private bool autoLoadAndSave = true;

    [Header("UI Controls")]
    [SerializeField] private Button turnModeButton;
    [SerializeField] private TMP_Text turnModeLabel;
    [SerializeField] private Slider snapAngleSlider;
    [SerializeField] private TMP_Text snapAngleLabel;
    [SerializeField] private Slider smoothSpeedSlider;
    [SerializeField] private TMP_Text smoothSpeedLabel;
    [SerializeField] private Toggle vignetteToggle;
    [SerializeField] private Toggle leftHandedToggle;
    [SerializeField] private Toggle seatedToggle;
    [SerializeField] private Button recenterHeightButton;
    [SerializeField] private TMP_Text highScoreText;
    [SerializeField] private Button saveNowButton;

    private string customSavePath;
    private SaveDataV2 loadedSave;
    private bool suppressingUiCallbacks;

    public SaveDataV2 CurrentSaveData => loadedSave;

    private void Awake()
    {
        if (locomotion == null)
            locomotion = FindObjectOfType<VRLocomotion>();
        if (playerSettings == null)
            playerSettings = FindObjectOfType<VRPlayerSettings>();
    }

    private void OnEnable()
    {
        BindUIEvents(true);
        BindModelEvents(true);
    }

    private void OnDisable()
    {
        BindUIEvents(false);
        BindModelEvents(false);
    }

    private void Start()
    {
        if (autoLoadAndSave)
            LoadSettings();
        else
            loadedSave = CaptureCurrentSettings();

        RefreshUI();
    }

    public void ConfigureReferences(
        VRLocomotion loco,
        VRPlayerSettings settings,
        Button turnBtn, TMP_Text turnTxt,
        Slider snapSlider, TMP_Text snapTxt,
        Slider smoothSlider, TMP_Text smoothTxt,
        Toggle vigToggle, Toggle leftToggle, Toggle seatToggle,
        Button recenterBtn, TMP_Text hiScoreTxt, Button saveBtn)
    {
        BindUIEvents(false);
        BindModelEvents(false);

        locomotion = loco;
        playerSettings = settings;
        turnModeButton = turnBtn;
        turnModeLabel = turnTxt;
        snapAngleSlider = snapSlider;
        snapAngleLabel = snapTxt;
        smoothSpeedSlider = smoothSlider;
        smoothSpeedLabel = smoothTxt;
        vignetteToggle = vigToggle;
        leftHandedToggle = leftToggle;
        seatedToggle = seatToggle;
        recenterHeightButton = recenterBtn;
        highScoreText = hiScoreTxt;
        saveNowButton = saveBtn;

        if (isActiveAndEnabled)
        {
            BindUIEvents(true);
            BindModelEvents(true);
            RefreshUI();
        }
    }

    public void SetCustomSavePath(string path)
    {
        customSavePath = path;
    }

    public string GetSavePath()
    {
        return !string.IsNullOrEmpty(customSavePath) ? customSavePath : SaveSystem.GetDefaultSavePath();
    }

    public void LoadSettings()
    {
        loadedSave = SaveSystem.LoadFromFile(GetSavePath(), out _);
        ApplySaveToSystems(loadedSave);
        RefreshUI();
    }

    public void SaveSettings()
    {
        loadedSave = CaptureCurrentSettings(loadedSave);
        SaveSystem.SaveToFile(GetSavePath(), loadedSave);
        RefreshUI();
    }

    public void ToggleTurnMode()
    {
        if (locomotion == null)
            return;

        TurnMode next = locomotion.CurrentTurnMode == TurnMode.Smooth ? TurnMode.Snap : TurnMode.Smooth;
        locomotion.SetTurnMode(next);
        SaveIfEnabled();
        RefreshUI();
    }

    private void OnSnapAngleChanged(float val)
    {
        if (suppressingUiCallbacks || locomotion == null)
            return;

        locomotion.SetSnapTurnAngle(val);
        SaveIfEnabled();
        RefreshUI();
    }

    private void OnSmoothSpeedChanged(float val)
    {
        if (suppressingUiCallbacks || locomotion == null)
            return;

        locomotion.SetSmoothTurnSpeed(val);
        SaveIfEnabled();
        RefreshUI();
    }

    private void OnVignetteToggled(bool enabled)
    {
        if (suppressingUiCallbacks || locomotion == null)
            return;

        locomotion.SetComfortVignetteEnabled(enabled);
        SaveIfEnabled();
        RefreshUI();
    }

    private void OnLeftHandedToggled(bool enabled)
    {
        if (suppressingUiCallbacks || playerSettings == null)
            return;

        playerSettings.SetLeftHandedMode(enabled);
        SaveIfEnabled();
        RefreshUI();
    }

    private void OnSeatedToggled(bool enabled)
    {
        if (suppressingUiCallbacks || playerSettings == null)
            return;

        playerSettings.SetSeatedMode(enabled);
        SaveIfEnabled();
        RefreshUI();
    }

    private void OnRecenterClicked()
    {
        if (playerSettings != null)
            playerSettings.RecenterSeatedHeight();
    }

    private void OnExternalSettingChanged()
    {
        RefreshUI();
    }

    private void OnExternalBoolSettingChanged(bool _)
    {
        RefreshUI();
    }

    private void SaveIfEnabled()
    {
        if (autoLoadAndSave)
            SaveSettings();
    }

    private void ApplySaveToSystems(SaveDataV2 data)
    {
        if (data == null)
            return;

        if (locomotion != null)
        {
            locomotion.SetTurnMode(data.turnMode);
            locomotion.SetSnapTurnAngle(data.snapTurnAngleDegrees);
            locomotion.SetSmoothTurnSpeed(data.smoothTurnSpeedDegreesPerSec);
            locomotion.SetComfortVignetteEnabled(data.comfortVignetteEnabled);
            if (locomotion.Vignette != null && data.comfortVignetteStrength > 0f)
                locomotion.Vignette.SetMaxIntensity(data.comfortVignetteStrength);
        }

        if (playerSettings != null)
        {
            playerSettings.SetLeftHandedMode(data.leftHandedMode);
            playerSettings.SetSeatedMode(data.seatedMode);
        }
    }

    private SaveDataV2 CaptureCurrentSettings(SaveDataV2 existing = null)
    {
        SaveDataV2 data = existing ?? SaveDataV2.CreateDefault();
        data.version = SaveDataV2.CurrentVersion;

        if (locomotion != null)
        {
            data.turnMode = locomotion.CurrentTurnMode;
            data.snapTurnAngleDegrees = locomotion.SnapTurnAngle;
            data.smoothTurnSpeedDegreesPerSec = locomotion.SmoothTurnSpeed;
            data.comfortVignetteEnabled = locomotion.ComfortVignetteEnabled;
            if (locomotion.Vignette != null)
                data.comfortVignetteStrength = locomotion.Vignette.MaxIntensity;
        }

        if (playerSettings != null)
        {
            data.leftHandedMode = playerSettings.LeftHandedMode;
            data.seatedMode = playerSettings.SeatedMode;
        }

        return data;
    }

    public void RefreshUI()
    {
        suppressingUiCallbacks = true;

        if (locomotion != null)
        {
            if (turnModeLabel != null)
                turnModeLabel.text = $"Turn Mode: {locomotion.CurrentTurnMode.ToString().ToUpperInvariant()}";

            if (snapAngleSlider != null)
                snapAngleSlider.SetValueWithoutNotify(locomotion.SnapTurnAngle);

            if (snapAngleLabel != null)
                snapAngleLabel.text = $"Snap Angle: {locomotion.SnapTurnAngle:F0} deg";

            if (smoothSpeedSlider != null)
                smoothSpeedSlider.SetValueWithoutNotify(locomotion.SmoothTurnSpeed);

            if (smoothSpeedLabel != null)
                smoothSpeedLabel.text = $"Smooth Speed: {locomotion.SmoothTurnSpeed:F0} deg/s";

            if (vignetteToggle != null)
                vignetteToggle.SetIsOnWithoutNotify(locomotion.ComfortVignetteEnabled);
        }

        if (playerSettings != null)
        {
            if (leftHandedToggle != null)
                leftHandedToggle.SetIsOnWithoutNotify(playerSettings.LeftHandedMode);

            if (seatedToggle != null)
                seatedToggle.SetIsOnWithoutNotify(playerSettings.SeatedMode);
        }

        if (highScoreText != null)
        {
            int bestHits = loadedSave != null ? loadedSave.scoreData.bestHits : 0;
            highScoreText.text = $"High Score: {bestHits}";
        }

        suppressingUiCallbacks = false;
    }

    private void BindUIEvents(bool bind)
    {
        if (turnModeButton != null)
        {
            turnModeButton.onClick.RemoveListener(ToggleTurnMode);
            if (bind) turnModeButton.onClick.AddListener(ToggleTurnMode);
        }

        if (snapAngleSlider != null)
        {
            snapAngleSlider.onValueChanged.RemoveListener(OnSnapAngleChanged);
            if (bind) snapAngleSlider.onValueChanged.AddListener(OnSnapAngleChanged);
        }

        if (smoothSpeedSlider != null)
        {
            smoothSpeedSlider.onValueChanged.RemoveListener(OnSmoothSpeedChanged);
            if (bind) smoothSpeedSlider.onValueChanged.AddListener(OnSmoothSpeedChanged);
        }

        if (vignetteToggle != null)
        {
            vignetteToggle.onValueChanged.RemoveListener(OnVignetteToggled);
            if (bind) vignetteToggle.onValueChanged.AddListener(OnVignetteToggled);
        }

        if (leftHandedToggle != null)
        {
            leftHandedToggle.onValueChanged.RemoveListener(OnLeftHandedToggled);
            if (bind) leftHandedToggle.onValueChanged.AddListener(OnLeftHandedToggled);
        }

        if (seatedToggle != null)
        {
            seatedToggle.onValueChanged.RemoveListener(OnSeatedToggled);
            if (bind) seatedToggle.onValueChanged.AddListener(OnSeatedToggled);
        }

        if (recenterHeightButton != null)
        {
            recenterHeightButton.onClick.RemoveListener(OnRecenterClicked);
            if (bind) recenterHeightButton.onClick.AddListener(OnRecenterClicked);
        }

        if (saveNowButton != null)
        {
            saveNowButton.onClick.RemoveListener(SaveSettings);
            if (bind) saveNowButton.onClick.AddListener(SaveSettings);
        }
    }

    private void BindModelEvents(bool bind)
    {
        if (locomotion != null)
        {
            locomotion.SettingsChanged -= OnExternalSettingChanged;
            if (bind) locomotion.SettingsChanged += OnExternalSettingChanged;
        }

        if (playerSettings != null)
        {
            playerSettings.LeftHandedModeChanged -= OnExternalBoolSettingChanged;
            playerSettings.SeatedModeChanged -= OnExternalBoolSettingChanged;
            if (bind)
            {
                playerSettings.LeftHandedModeChanged += OnExternalBoolSettingChanged;
                playerSettings.SeatedModeChanged += OnExternalBoolSettingChanged;
            }
        }
    }
}
