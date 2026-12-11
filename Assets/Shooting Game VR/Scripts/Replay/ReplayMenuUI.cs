using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Project.Replay
{
    /// <summary>
    /// World-space UI controller for the 30-second Replay panel (operated by WorldSpaceUIRayPointer
    /// and WorldSpaceUIPokeInteractor): Play/Stop, Pause/Resume, Scrub Slider, and live KB/s telemetry.
    /// </summary>
    public class ReplayMenuUI : MonoBehaviour
    {
        [SerializeField] private ReplaySystemManager replayManager;
        [SerializeField] private TMP_Text statusLabel;
        [SerializeField] private TMP_Text statsLabel;
        [SerializeField] private Button playStopButton;
        [SerializeField] private TMP_Text playStopButtonLabel;
        [SerializeField] private Button pauseResumeButton;
        [SerializeField] private TMP_Text pauseResumeButtonLabel;
        [SerializeField] private Slider scrubSlider;

        private bool suppressingSliderCallback;
        private float nextStatsRefreshTime;

        private void Awake()
        {
            if (replayManager == null)
                replayManager = FindObjectOfType<ReplaySystemManager>();
        }

        private void OnEnable()
        {
            BindUI(true);
            if (replayManager != null)
                replayManager.ReplayStateChanged += RefreshUI;
            RefreshUI();
        }

        private void OnDisable()
        {
            BindUI(false);
            if (replayManager != null)
                replayManager.ReplayStateChanged -= RefreshUI;
        }

        private void Update()
        {
            if (replayManager == null)
                return;

            if (replayManager.IsPlayingBack && scrubSlider != null)
            {
                suppressingSliderCallback = true;
                scrubSlider.SetValueWithoutNotify(replayManager.PlaybackNormalized);
                suppressingSliderCallback = false;
            }

            if (Time.unscaledTime >= nextStatsRefreshTime)
            {
                nextStatsRefreshTime = Time.unscaledTime + 1.5f;
                RefreshMetricsText();
            }
        }

        public void ConfigureReferences(
            ReplaySystemManager mgr,
            TMP_Text status,
            TMP_Text stats,
            Button playStopBtn,
            TMP_Text playStopTxt,
            Button pauseResumeBtn,
            TMP_Text pauseResumeTxt,
            Slider scrub)
        {
            replayManager = mgr;
            statusLabel = status;
            statsLabel = stats;
            playStopButton = playStopBtn;
            playStopButtonLabel = playStopTxt;
            pauseResumeButton = pauseResumeBtn;
            pauseResumeButtonLabel = pauseResumeTxt;
            scrubSlider = scrub;
        }

        public void RefreshUI()
        {
            if (replayManager == null)
                replayManager = FindObjectOfType<ReplaySystemManager>();
            if (replayManager == null)
                return;

            bool playing = replayManager.IsPlayingBack;
            bool paused = replayManager.IsPaused;

            if (playStopButtonLabel != null)
                playStopButtonLabel.text = playing ? "Stop Replay" : "Replay Last 30s";

            if (pauseResumeButton != null)
                pauseResumeButton.interactable = playing;

            if (pauseResumeButtonLabel != null)
                pauseResumeButtonLabel.text = paused ? "Resume" : "Pause";

            if (scrubSlider != null)
            {
                suppressingSliderCallback = true;
                scrubSlider.SetValueWithoutNotify(playing ? replayManager.PlaybackNormalized : 0f);
                suppressingSliderCallback = false;
            }

            RefreshMetricsText();
        }

        private void RefreshMetricsText()
        {
            if (replayManager == null)
                return;

            ReplayDataRateReport rate = replayManager.GetDataRateReport();

            if (statusLabel != null)
            {
                if (replayManager.IsPlayingBack)
                {
                    string stateStr = replayManager.IsPaused ? "PAUSED" : "PLAYBACK";
                    statusLabel.text = $"State: {stateStr} ({replayManager.PlaybackElapsed:F1}s / {replayManager.PlaybackDuration:F1}s)";
                }
                else
                {
                    statusLabel.text = $"State: RECORDING ({rate.recordedDurationSeconds:F1}s / {rate.windowSeconds:F0}s)";
                }
            }

            if (statsLabel != null)
            {
                statsLabel.text =
                    $"Ring Alloc: {rate.totalAllocatedBufferBytes / 1024f:F1} KB ({rate.allocatedRateKBps:F2} KB/s)\n" +
                    $"Live Rate: {rate.liveWindowRateKBps:F2} KB/s | Poses:{rate.poseFrameCount} Shots:{rate.fireEventCount}";
            }
        }

        private void BindUI(bool register)
        {
            if (playStopButton != null)
            {
                if (register) playStopButton.onClick.AddListener(OnPlayStopClicked);
                else playStopButton.onClick.RemoveListener(OnPlayStopClicked);
            }

            if (pauseResumeButton != null)
            {
                if (register) pauseResumeButton.onClick.AddListener(OnPauseResumeClicked);
                else pauseResumeButton.onClick.RemoveListener(OnPauseResumeClicked);
            }

            if (scrubSlider != null)
            {
                if (register) scrubSlider.onValueChanged.AddListener(OnScrubValueChanged);
                else scrubSlider.onValueChanged.RemoveListener(OnScrubValueChanged);
            }
        }

        private void OnPlayStopClicked()
        {
            if (replayManager == null)
                return;

            if (replayManager.IsPlayingBack)
                replayManager.StopPlayback();
            else
                replayManager.StartPlayback();
        }

        private void OnPauseResumeClicked()
        {
            if (replayManager == null)
                return;

            replayManager.TogglePlayPause();
        }

        private void OnScrubValueChanged(float val)
        {
            if (suppressingSliderCallback || replayManager == null)
                return;

            replayManager.ScrubNormalized(val);
        }
    }
}
