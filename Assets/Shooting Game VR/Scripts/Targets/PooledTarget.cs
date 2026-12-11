using UnityEngine;

/// <summary>
/// Poolable target root component holding target movement/health configuration and cached hit zones.
/// Contains NO per-frame Update(); all movement, health, and stagger math runs in a batched Burst job in TargetManager.
/// </summary>
public class PooledTarget : MonoBehaviour
{
    public enum TargetBehaviourType
    {
        Strafe,
        PopUp,
        ZigZag,
        Armoured
    }

    [Header("Behaviour & Health")]
    [SerializeField] private TargetBehaviourType behaviourType = TargetBehaviourType.Strafe;
    [Min(1f)] [SerializeField] private float maxHealth = 100f;
    [Min(0f)] [SerializeField] private float respawnDelay = 3f;
    [SerializeField] private bool autoRespawn = true;

    [Header("Strafe Settings")]
    [Min(0f)] [SerializeField] private float strafeDistance = 1.6f;
    [Min(0f)] [SerializeField] private float strafeSpeed = 1.4f;

    [Header("Pop-Up Settings")]
    [Min(0f)] [SerializeField] private float popUpHeight = 1.25f;
    [Min(0.1f)] [SerializeField] private float popUpRiseDuration = 0.35f;
    [Min(0.1f)] [SerializeField] private float popUpVisibleDuration = 2.0f;
    [Min(0.1f)] [SerializeField] private float popUpHiddenDuration = 1.2f;

    [Header("Zig-Zag Settings")]
    [Min(0f)] [SerializeField] private float zigZagWidth = 1.7f;
    [Min(0f)] [SerializeField] private float zigZagSpeed = 2.0f;
    [Min(0f)] [SerializeField] private float zigZagVerticalAmplitude = 0.2f;

    [Header("Armoured Settings")]
    [Min(0f)] [SerializeField] private float armouredSwayDistance = 0.45f;
    [Min(0f)] [SerializeField] private float armouredSwaySpeed = 0.7f;

    [Header("Hit Reaction")]
    [SerializeField] private float staggerRecoverySpeed = 10f;
    [SerializeField] private float standardStaggerAngle = 20f;
    [SerializeField] private float weakPointStaggerAngle = 32f;
    [SerializeField] private float armourStaggerAngle = 9f;
    [SerializeField] private float knockbackDistance = 0.08f;

    private TargetHitZone[] hitZones;
    private Collider[] allColliders;
    private float localBoundingRadius = 1.8f;

    public TargetBehaviourType Behaviour => behaviourType;
    public float MaxHealth => maxHealth;
    public float RespawnDelay => respawnDelay;
    public bool AutoRespawn => autoRespawn;
    public float StrafeDistance => strafeDistance;
    public float StrafeSpeed => strafeSpeed;
    public float PopUpHeight => popUpHeight;
    public float PopUpRiseDuration => popUpRiseDuration;
    public float PopUpVisibleDuration => popUpVisibleDuration;
    public float PopUpHiddenDuration => popUpHiddenDuration;
    public float ZigZagWidth => zigZagWidth;
    public float ZigZagSpeed => zigZagSpeed;
    public float ZigZagVerticalAmplitude => zigZagVerticalAmplitude;
    public float ArmouredSwayDistance => armouredSwayDistance;
    public float ArmouredSwaySpeed => armouredSwaySpeed;
    public float StaggerRecoverySpeed => staggerRecoverySpeed;
    public float StandardStaggerAngle => standardStaggerAngle;
    public float WeakPointStaggerAngle => weakPointStaggerAngle;
    public float ArmourStaggerAngle => armourStaggerAngle;
    public float KnockbackDistance => knockbackDistance;
    public float LocalBoundingRadius
    {
        get
        {
            if (allColliders == null)
                CacheHierarchy();
            return localBoundingRadius;
        }
    }

    public int PoolPrefabIndex { get; set; } = -1;
    public int ActiveSimulationIndex { get; set; } = -1;
    public TargetHitZone[] HitZones
    {
        get
        {
            if (hitZones == null)
                CacheHierarchy();
            return hitZones;
        }
    }

    private void Awake()
    {
        CacheHierarchy();
    }

    public void CacheHierarchy()
    {
        hitZones = GetComponentsInChildren<TargetHitZone>(true);
        allColliders = GetComponentsInChildren<Collider>(true);
        localBoundingRadius = ComputeLocalBoundingRadius();

        if (hitZones != null)
        {
            for (int i = 0; i < hitZones.Length; i++)
            {
                if (hitZones[i] != null)
                    hitZones[i].CaptureInitialVisualState();
            }
        }
    }

    private float ComputeLocalBoundingRadius()
    {
        if (allColliders == null || allColliders.Length == 0)
            return 1.8f;

        float maxRadius = 0.6f;
        for (int i = 0; i < allColliders.Length; i++)
        {
            Collider col = allColliders[i];
            if (col == null)
                continue;

            Transform ct = col.transform;
            if (col is BoxCollider box)
            {
                Vector3 half = box.size * 0.5f;
                Vector3 c = box.center;
                for (int sx = -1; sx <= 1; sx += 2)
                for (int sy = -1; sy <= 1; sy += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 localCorner = new Vector3(c.x + sx * half.x, c.y + sy * half.y, c.z + sz * half.z);
                    Vector3 worldPt = ct.TransformPoint(localCorner);
                    Vector3 rootLocal = transform.InverseTransformPoint(worldPt);
                    maxRadius = Mathf.Max(maxRadius, rootLocal.magnitude);
                }
            }
            else if (col is SphereCollider sphere)
            {
                Vector3 rootLocal = transform.InverseTransformPoint(ct.TransformPoint(sphere.center));
                Vector3 scale = ct.lossyScale;
                Vector3 rootScale = transform.lossyScale;
                float relScale = Mathf.Max(
                    Mathf.Abs(scale.x) / Mathf.Max(0.001f, Mathf.Abs(rootScale.x)),
                    Mathf.Abs(scale.y) / Mathf.Max(0.001f, Mathf.Abs(rootScale.y)),
                    Mathf.Abs(scale.z) / Mathf.Max(0.001f, Mathf.Abs(rootScale.z)));
                maxRadius = Mathf.Max(maxRadius, rootLocal.magnitude + sphere.radius * relScale);
            }
            else if (col is CapsuleCollider cap)
            {
                float halfShaft = Mathf.Max(0f, cap.height * 0.5f - cap.radius);
                Vector3 axis = cap.direction == 0 ? Vector3.right : (cap.direction == 1 ? Vector3.up : Vector3.forward);
                Vector3 pA = cap.center + axis * halfShaft;
                Vector3 pB = cap.center - axis * halfShaft;
                float ext = Mathf.Max(rootLocalMag(ct, pA), rootLocalMag(ct, pB)) + cap.radius * 1.15f;
                maxRadius = Mathf.Max(maxRadius, ext);
            }
            else
            {
                maxRadius = Mathf.Max(maxRadius, 2.0f);
            }
        }

        // Small safety margin for collider thickness/rotation/sub-frame motion between Update & FixedUpdate
        return maxRadius + 0.35f;

        float rootLocalMag(Transform ct, Vector3 p)
        {
            return transform.InverseTransformPoint(ct.TransformPoint(p)).magnitude;
        }
    }

    public void ConfigureBehaviour(
        TargetBehaviourType type,
        float health = 100f,
        float strafeDist = 1.6f,
        float strafeSpd = 1.4f,
        float popHeight = 1.25f,
        float zigWidth = 1.7f,
        float zigSpd = 2.0f)
    {
        behaviourType = type;
        maxHealth = Mathf.Max(1f, health);
        strafeDistance = strafeDist;
        strafeSpeed = strafeSpd;
        popUpHeight = popHeight;
        zigZagWidth = zigWidth;
        zigZagSpeed = zigSpd;
    }

    public void PrepareForSpawn(Vector3 position, Quaternion rotation)
    {
        transform.SetPositionAndRotation(position, rotation);
        if (hitZones != null)
        {
            for (int i = 0; i < hitZones.Length; i++)
            {
                if (hitZones[i] != null)
                    hitZones[i].ResetZoneState();
            }
        }
    }

    public void PrepareForPoolRelease()
    {
        ActiveSimulationIndex = -1;
        if (hitZones != null)
        {
            for (int i = 0; i < hitZones.Length; i++)
            {
                if (hitZones[i] != null)
                    hitZones[i].ResetZoneState();
            }
        }
    }
}
