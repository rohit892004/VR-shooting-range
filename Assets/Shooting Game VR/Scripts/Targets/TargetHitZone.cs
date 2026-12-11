using UnityEngine;

/// <summary>
/// Attached to an individual hit-zone Collider on a PooledTarget prefab.
/// Defines per-zone damage multiplier (e.g. weak point vs body armour) and optional paddle flip reaction.
/// </summary>
public class TargetHitZone : MonoBehaviour
{
    public enum ZoneKind
    {
        Standard,
        WeakPoint,
        Armour
    }

    [Header("Hit Zone Configuration")]
    [SerializeField] private ZoneKind zoneKind = ZoneKind.Standard;
    [Min(0f)] [SerializeField] private float damageMultiplier = 1f;

    [Header("Optional Local Reaction")]
    [Tooltip("Optional child mesh/paddle to flip when this specific hit zone is struck.")]
    [SerializeField] private Transform visualPart;
    [SerializeField] private Vector3 localFlipAxis = Vector3.right;
    [SerializeField] private float localFlipAngle = 75f;

    private PooledTarget ownerTarget;
    private Collider cachedCollider;
    private Quaternion initialVisualLocalRotation = Quaternion.identity;
    private bool capturedInitialRotation;
    private bool hasFlippedVisual;

    public ZoneKind Kind => zoneKind;
    public float DamageMultiplier => damageMultiplier;
    public bool HasFlippedVisual => hasFlippedVisual;
    public PooledTarget OwnerTarget
    {
        get
        {
            if (ownerTarget == null)
                ownerTarget = GetComponentInParent<PooledTarget>();
            return ownerTarget;
        }
    }

    public Collider ZoneCollider
    {
        get
        {
            if (cachedCollider == null)
                cachedCollider = GetComponent<Collider>();
            return cachedCollider;
        }
    }

    private void Awake()
    {
        ownerTarget = GetComponentInParent<PooledTarget>();
        cachedCollider = GetComponent<Collider>();
        CaptureInitialVisualState();
    }

    public void Configure(ZoneKind kind, float multiplier, Transform visual = null, float flipAngle = 75f)
    {
        zoneKind = kind;
        damageMultiplier = Mathf.Max(0f, multiplier);
        if (visual != null)
            visualPart = visual;
        localFlipAngle = flipAngle;
    }

    public void CaptureInitialVisualState()
    {
        if (capturedInitialRotation || visualPart == null)
            return;

        initialVisualLocalRotation = visualPart.localRotation;
        capturedInitialRotation = true;
    }

    public void TriggerZoneReaction()
    {
        if (visualPart == null || Mathf.Approximately(localFlipAngle, 0f))
            return;

        CaptureInitialVisualState();
        if (!hasFlippedVisual)
        {
            hasFlippedVisual = true;
            visualPart.localRotation = initialVisualLocalRotation * Quaternion.AngleAxis(localFlipAngle, localFlipAxis.normalized);
        }
    }

    public void ResetZoneState()
    {
        hasFlippedVisual = false;
        if (visualPart != null && capturedInitialRotation)
            visualPart.localRotation = initialVisualLocalRotation;
    }

    public void SetFlippedVisual(bool flipped)
    {
        if (flipped)
            TriggerZoneReaction();
        else
            ResetZoneState();
    }
}
