using System;
using Project.Core;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Continuous movement and switchable Snap/Smooth VR turning driven directly by Unity Input System actions,
/// with optional ComfortVignette peripheral darkening during locomotion.
/// </summary>
public class VRLocomotion : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private Transform headTransform;
    [SerializeField] private ComfortVignette comfortVignette;

    [Header("Input")]
    [SerializeField] private InputActionProperty moveInput;
    [SerializeField] private InputActionProperty turnInput;

    [Header("Movement & Turn Settings")]
    [SerializeField] private TurnMode turnMode = TurnMode.Smooth;
    [SerializeField] private float moveSpeed = 1f;
    [SerializeField] private float smoothTurnSpeed = 60f;
    [SerializeField] private float snapTurnAngle = 45f;
    [SerializeField] private float stickDeadzone = 0.15f;
    [SerializeField] private float snapTurnTriggerThreshold = 0.55f;
    [SerializeField] private float snapTurnResetThreshold = 0.25f;
    [SerializeField] private bool comfortVignetteEnabled;

    private bool snapTurnReady = true;
    private bool hasSimulatedInput;
    private Vector2 simulatedMoveInput;
    private Vector2 simulatedTurnInput;

    public TurnMode CurrentTurnMode => turnMode;
    public float MoveSpeed => moveSpeed;
    public float SmoothTurnSpeed => smoothTurnSpeed;
    public float SnapTurnAngle => snapTurnAngle;
    public bool ComfortVignetteEnabled => comfortVignetteEnabled;
    public bool IsMovingOrTurning { get; private set; }
    public ComfortVignette Vignette => comfortVignette;

    public event Action SettingsChanged;

    private void Awake()
    {
        ResolveVignette();
    }

    private void OnEnable()
    {
        moveInput.action?.Enable();
        turnInput.action?.Enable();
    }

    private void Update()
    {
        Vector2 moveVec = hasSimulatedInput
            ? simulatedMoveInput
            : (moveInput.action != null ? moveInput.action.ReadValue<Vector2>() : Vector2.zero);
        Vector2 turnVec = hasSimulatedInput
            ? simulatedTurnInput
            : (turnInput.action != null ? turnInput.action.ReadValue<Vector2>() : Vector2.zero);

        bool moved = ApplyMoveInput(moveVec, Time.deltaTime);
        bool turned = ApplyTurnInput(turnVec, Time.deltaTime);
        IsMovingOrTurning = moved || turned;

        ResolveVignette();
        if (comfortVignette != null)
            comfortVignette.SetMotionActive(IsMovingOrTurning);
    }

    public void SetSimulatedInput(Vector2 move, Vector2 turn)
    {
        hasSimulatedInput = true;
        simulatedMoveInput = move;
        simulatedTurnInput = turn;
    }

    public void ClearSimulatedInput()
    {
        hasSimulatedInput = false;
        simulatedMoveInput = Vector2.zero;
        simulatedTurnInput = Vector2.zero;
    }

    public void SetTurnMode(TurnMode mode)
    {
        if (turnMode == mode)
            return;

        turnMode = mode;
        snapTurnReady = true;
        SettingsChanged?.Invoke();
    }

    public void SetSnapTurnAngle(float angleDegrees)
    {
        snapTurnAngle = Mathf.Clamp(angleDegrees, 15f, 90f);
        SettingsChanged?.Invoke();
    }

    public void SetSmoothTurnSpeed(float degreesPerSecond)
    {
        smoothTurnSpeed = Mathf.Clamp(degreesPerSecond, 20f, 180f);
        SettingsChanged?.Invoke();
    }

    public void SetComfortVignetteEnabled(bool enabled)
    {
        comfortVignetteEnabled = enabled;
        ResolveVignette();
        if (comfortVignette != null)
            comfortVignette.SetVignetteEnabled(enabled);
        SettingsChanged?.Invoke();
    }

    public void SetComfortVignette(ComfortVignette vignette)
    {
        comfortVignette = vignette;
        if (comfortVignette != null)
            comfortVignette.SetVignetteEnabled(comfortVignetteEnabled);
    }

    public bool ApplyMoveInput(Vector2 input, float dt)
    {
        if (input.sqrMagnitude < stickDeadzone * stickDeadzone)
            return false;

        Transform basis = headTransform != null ? headTransform : transform;
        Vector3 forward = Vector3.ProjectOnPlane(basis.forward, Vector3.up).normalized;
        Vector3 right = Vector3.ProjectOnPlane(basis.right, Vector3.up).normalized;

        Vector3 direction = forward * input.y + right * input.x;
        if (direction.sqrMagnitude > 1f)
            direction.Normalize();

        transform.position += direction * (moveSpeed * dt);
        return true;
    }

    public bool ApplyTurnInput(Vector2 input, float dt)
    {
        Vector3 pivot = headTransform != null ? headTransform.position : transform.position;

        if (turnMode == TurnMode.Snap)
        {
            float absX = Mathf.Abs(input.x);
            if (!snapTurnReady)
            {
                if (absX <= snapTurnResetThreshold)
                    snapTurnReady = true;
                return false;
            }

            if (absX >= snapTurnTriggerThreshold)
            {
                snapTurnReady = false;
                float signedAngle = Mathf.Sign(input.x) * snapTurnAngle;
                transform.RotateAround(pivot, Vector3.up, signedAngle);

                ResolveVignette();
                if (comfortVignette != null && comfortVignetteEnabled)
                    comfortVignette.PulseForSnapTurn();

                return true;
            }

            return false;
        }

        if (Mathf.Abs(input.x) < stickDeadzone)
            return false;

        transform.RotateAround(pivot, Vector3.up, input.x * smoothTurnSpeed * dt);
        return true;
    }

    private void ResolveVignette()
    {
        if (comfortVignette == null && headTransform != null)
            comfortVignette = headTransform.GetComponentInChildren<ComfortVignette>(true);

        if (comfortVignette != null && comfortVignette.VignetteEnabled != comfortVignetteEnabled)
            comfortVignette.SetVignetteEnabled(comfortVignetteEnabled);
    }
}
