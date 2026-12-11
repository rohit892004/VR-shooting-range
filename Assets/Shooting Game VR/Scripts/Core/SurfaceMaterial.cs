using UnityEngine;

/// <summary>
/// Physical surface tag attached to scene colliders to govern bullet impact behavior
/// (stop, penetrate, ricochet), speed loss, and damage retention.
/// </summary>
public class SurfaceMaterial : MonoBehaviour
{
    public enum SurfaceType
    {
        Wood,
        Metal,
        Glass,
        Default
    }

    public enum ImpactOutcome
    {
        Stop,
        Penetrate,
        Ricochet
    }

    public struct SurfaceRules
    {
        public bool allowPenetration;
        public bool penetrateSingleSided;
        public float maxPenetrationThickness;
        public float minPenetrationSpeed;
        public float minPenetrationDamage;
        public float penetrationDamageRetention;
        public float penetrationSpeedRetention;
        public int maxPenetrationCount;

        public bool allowRicochet;
        public float ricochetMinAngleFromNormal;
        public float ricochetDamageRetention;
        public float ricochetSpeedRetention;
        public int maxRicochetCount;

        public float stopDamageRetention;
    }

    [Header("Surface Classification")]
    [SerializeField] private SurfaceType surfaceType = SurfaceType.Wood;

    [Header("Penetration Rules")]
    [SerializeField] private bool allowPenetration = true;
    [SerializeField] private bool penetrateSingleSided;
    [Min(0.01f)] [SerializeField] private float maxPenetrationThickness = 0.45f;
    [Min(0f)] [SerializeField] private float minPenetrationSpeed = 50f;
    [Min(0f)] [SerializeField] private float minPenetrationDamage = 4f;
    [Range(0f, 1f)] [SerializeField] private float penetrationDamageRetention = 0.6f;
    [Range(0.05f, 1f)] [SerializeField] private float penetrationSpeedRetention = 0.65f;
    [Min(1)] [SerializeField] private int maxPenetrationCount = 3;

    [Header("Ricochet Rules")]
    [SerializeField] private bool allowRicochet;
    [Range(0f, 89f)] [SerializeField] private float ricochetMinAngleFromNormal = 20f;
    [Range(0f, 1f)] [SerializeField] private float ricochetDamageRetention = 0.55f;
    [Range(0.05f, 1f)] [SerializeField] private float ricochetSpeedRetention = 0.72f;
    [Min(1)] [SerializeField] private int maxRicochetCount = 3;

    [Header("Stop Rules")]
    [Range(0f, 1f)] [SerializeField] private float stopDamageRetention = 1f;

    [SerializeField] [HideInInspector] private SurfaceType lastAppliedPreset = (SurfaceType)(-1);

    public SurfaceType Type => surfaceType;
    public bool AllowPenetration => allowPenetration;
    public bool AllowRicochet => allowRicochet;
    public float PenetrationDamageRetention => penetrationDamageRetention;
    public float RicochetDamageRetention => ricochetDamageRetention;

    private void Reset()
    {
        ApplyPreset(surfaceType);
    }

    private void OnValidate()
    {
        if (lastAppliedPreset != surfaceType)
            ApplyPreset(surfaceType);
    }

    public static SurfaceRules GetDefaultRules(SurfaceType type)
    {
        switch (type)
        {
            case SurfaceType.Wood:
                return new SurfaceRules
                {
                    allowPenetration = true,
                    penetrateSingleSided = false,
                    maxPenetrationThickness = 0.45f,
                    minPenetrationSpeed = 50f,
                    minPenetrationDamage = 4f,
                    penetrationDamageRetention = 0.60f,
                    penetrationSpeedRetention = 0.65f,
                    maxPenetrationCount = 3,
                    allowRicochet = false,
                    ricochetMinAngleFromNormal = 70f,
                    ricochetDamageRetention = 0.4f,
                    ricochetSpeedRetention = 0.5f,
                    maxRicochetCount = 2,
                    stopDamageRetention = 1f
                };

            case SurfaceType.Metal:
                return new SurfaceRules
                {
                    allowPenetration = false,
                    penetrateSingleSided = false,
                    maxPenetrationThickness = 0.02f,
                    minPenetrationSpeed = 400f,
                    minPenetrationDamage = 40f,
                    penetrationDamageRetention = 0.3f,
                    penetrationSpeedRetention = 0.4f,
                    maxPenetrationCount = 1,
                    allowRicochet = true,
                    ricochetMinAngleFromNormal = 20f,
                    ricochetDamageRetention = 0.55f,
                    ricochetSpeedRetention = 0.72f,
                    maxRicochetCount = 3,
                    stopDamageRetention = 1f
                };

            case SurfaceType.Glass:
                return new SurfaceRules
                {
                    allowPenetration = true,
                    penetrateSingleSided = true,
                    maxPenetrationThickness = 0.25f,
                    minPenetrationSpeed = 20f,
                    minPenetrationDamage = 1f,
                    penetrationDamageRetention = 0.85f,
                    penetrationSpeedRetention = 0.90f,
                    maxPenetrationCount = 5,
                    allowRicochet = false,
                    ricochetMinAngleFromNormal = 82f,
                    ricochetDamageRetention = 0.7f,
                    ricochetSpeedRetention = 0.8f,
                    maxRicochetCount = 2,
                    stopDamageRetention = 1f
                };

            default:
                return new SurfaceRules
                {
                    allowPenetration = false,
                    penetrateSingleSided = false,
                    maxPenetrationThickness = 0.1f,
                    minPenetrationSpeed = 100f,
                    minPenetrationDamage = 10f,
                    penetrationDamageRetention = 0.5f,
                    penetrationSpeedRetention = 0.5f,
                    maxPenetrationCount = 1,
                    allowRicochet = false,
                    ricochetMinAngleFromNormal = 45f,
                    ricochetDamageRetention = 0.5f,
                    ricochetSpeedRetention = 0.6f,
                    maxRicochetCount = 2,
                    stopDamageRetention = 1f
                };
        }
    }

    public void ApplyPreset(SurfaceType type)
    {
        surfaceType = type;
        lastAppliedPreset = type;

        SurfaceRules r = GetDefaultRules(type);
        allowPenetration = r.allowPenetration;
        penetrateSingleSided = r.penetrateSingleSided;
        maxPenetrationThickness = r.maxPenetrationThickness;
        minPenetrationSpeed = r.minPenetrationSpeed;
        minPenetrationDamage = r.minPenetrationDamage;
        penetrationDamageRetention = r.penetrationDamageRetention;
        penetrationSpeedRetention = r.penetrationSpeedRetention;
        maxPenetrationCount = r.maxPenetrationCount;
        allowRicochet = r.allowRicochet;
        ricochetMinAngleFromNormal = r.ricochetMinAngleFromNormal;
        ricochetDamageRetention = r.ricochetDamageRetention;
        ricochetSpeedRetention = r.ricochetSpeedRetention;
        maxRicochetCount = r.maxRicochetCount;
        stopDamageRetention = r.stopDamageRetention;
    }

    public SurfaceRules ToRules()
    {
        return new SurfaceRules
        {
            allowPenetration = allowPenetration,
            penetrateSingleSided = penetrateSingleSided,
            maxPenetrationThickness = maxPenetrationThickness,
            minPenetrationSpeed = minPenetrationSpeed,
            minPenetrationDamage = minPenetrationDamage,
            penetrationDamageRetention = penetrationDamageRetention,
            penetrationSpeedRetention = penetrationSpeedRetention,
            maxPenetrationCount = maxPenetrationCount,
            allowRicochet = allowRicochet,
            ricochetMinAngleFromNormal = ricochetMinAngleFromNormal,
            ricochetDamageRetention = ricochetDamageRetention,
            ricochetSpeedRetention = ricochetSpeedRetention,
            maxRicochetCount = maxRicochetCount,
            stopDamageRetention = stopDamageRetention
        };
    }

    /// <summary>
    /// Pure deterministic surface outcome evaluation usable directly in EditMode unit tests.
    /// </summary>
    public static void EvaluateImpactPure(
        in SurfaceRules rules,
        Vector3 incomingDirection,
        Vector3 surfaceNormal,
        float currentDamage,
        float currentSpeed,
        int penetrationCount,
        int ricochetCount,
        bool hasValidThickness,
        float measuredThickness,
        out ImpactOutcome outcome,
        out Vector3 nextVelocity,
        out float nextDamage)
    {
        Vector3 dir = incomingDirection.sqrMagnitude > 1e-6f ? incomingDirection.normalized : Vector3.forward;
        Vector3 norm = surfaceNormal.sqrMagnitude > 1e-6f ? surfaceNormal.normalized : -dir;

        bool thicknessOk = hasValidThickness
            ? measuredThickness <= rules.maxPenetrationThickness
            : rules.penetrateSingleSided;

        if (rules.allowPenetration &&
            penetrationCount < rules.maxPenetrationCount &&
            currentSpeed >= rules.minPenetrationSpeed &&
            currentDamage >= rules.minPenetrationDamage &&
            thicknessOk)
        {
            outcome = ImpactOutcome.Penetrate;
            nextVelocity = dir * (currentSpeed * rules.penetrationSpeedRetention);
            nextDamage = currentDamage * rules.penetrationDamageRetention;
            return;
        }

        if (rules.allowRicochet && ricochetCount < rules.maxRicochetCount)
        {
            float angleFromNormal = Vector3.Angle(-dir, norm);
            if (angleFromNormal >= rules.ricochetMinAngleFromNormal)
            {
                Vector3 reflectedDir = Vector3.Reflect(dir, norm).normalized;
                outcome = ImpactOutcome.Ricochet;
                nextVelocity = reflectedDir * (currentSpeed * rules.ricochetSpeedRetention);
                nextDamage = currentDamage * rules.ricochetDamageRetention;
                return;
            }
        }

        outcome = ImpactOutcome.Stop;
        nextVelocity = Vector3.zero;
        nextDamage = currentDamage * rules.stopDamageRetention;
    }

    /// <summary>
    /// Evaluates how an impacting projectile interacts with this surface collider.
    /// Zero GC allocations.
    /// </summary>
    public void EvaluateImpact(
        Vector3 incomingDirection,
        Vector3 surfaceNormal,
        Collider hitCollider,
        Vector3 hitPoint,
        float currentDamage,
        float currentSpeed,
        int penetrationCount,
        int ricochetCount,
        out ImpactOutcome outcome,
        out Vector3 nextOrigin,
        out Vector3 nextVelocity,
        out float nextDamage)
    {
        bool hasThickness = TryMeasureThickness(hitCollider, hitPoint, incomingDirection, out float thickness, out Vector3 exitPoint);
        SurfaceRules rules = ToRules();

        EvaluateImpactPure(
            in rules,
            incomingDirection,
            surfaceNormal,
            currentDamage,
            currentSpeed,
            penetrationCount,
            ricochetCount,
            hasThickness,
            thickness,
            out outcome,
            out nextVelocity,
            out nextDamage);

        if (outcome == ImpactOutcome.Penetrate)
        {
            nextOrigin = hasThickness ? exitPoint : hitPoint + incomingDirection.normalized * 0.025f;
        }
        else if (outcome == ImpactOutcome.Ricochet)
        {
            nextOrigin = hitPoint + surfaceNormal.normalized * 0.005f;
        }
        else
        {
            nextOrigin = hitPoint;
        }
    }

    private bool TryMeasureThickness(Collider hitCollider, Vector3 entryPoint, Vector3 dir, out float thickness, out Vector3 exitPoint)
    {
        if (hitCollider == null)
        {
            thickness = 0f;
            exitPoint = entryPoint;
            return false;
        }

        float probeDistance = maxPenetrationThickness + 0.02f;
        Ray backRay = new Ray(entryPoint + dir * probeDistance, -dir);
        if (hitCollider.Raycast(backRay, out RaycastHit exitHit, probeDistance))
        {
            thickness = Vector3.Distance(entryPoint, exitHit.point);
            exitPoint = exitHit.point + dir * 0.004f;
            return true;
        }

        thickness = 0f;
        exitPoint = entryPoint;
        return false;
    }
}
