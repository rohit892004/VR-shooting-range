using UnityEngine;

/// <summary>
/// Data-driven configuration for any firearm (pistol, rifle, SMG, etc.).
/// Create one asset per weapon via Assets > Create > VR Shooting > Weapon Definition.
/// </summary>
[CreateAssetMenu(fileName = "NewWeaponDefinition", menuName = "VR Shooting/Weapon Definition")]
public class WeaponDefinition : ScriptableObject
{
    public enum FireMode
    {
        Semi,
        Burst,
        FullAuto
    }

    [Header("Identity")]
    public string displayName = "M1911 Pistol";

    [Header("Fire Modes & Rate")]
    public FireMode[] availableFireModes = new FireMode[] { FireMode.Semi };
    [Min(1f)] public float roundsPerMinute = 400f;
    [Min(1)] public int burstCount = 3;

    [Header("Magazine & Reload")]
    [Min(1)] public int magazineSize = 8;
    [Min(0f)] public float reloadDuration = 0.25f;
    [Range(0f, 1f)] public float jamChancePerReload = 0.05f;

    [Header("Ballistics & Physical")]
    [Min(0.1f)] public float weaponWeight = 1.1f;
    [Min(1f)] public float muzzleVelocity = 250f;
    [Min(0f)] public float damage = 35f;

    [Header("Procedural Recoil")]
    public AnimationCurve recoilCurve = new AnimationCurve(
        new Keyframe(0f, 0f),
        new Keyframe(0.12f, 1f),
        new Keyframe(1f, 0f));
    [Min(0.02f)] public float recoilDuration = 0.14f;
    public Vector3 recoilKickPosition = new Vector3(0f, 0.012f, -0.04f);
    public Vector3 recoilKickRotation = new Vector3(-9f, 0f, 0f);
    [Min(0f)] public float oneHandedRecoilMultiplier = 1f;
    [Min(0f)] public float twoHandedRecoilMultiplier = 0.45f;

    /// <summary>
    /// Time in seconds between consecutive shots at roundsPerMinute.
    /// </summary>
    public double GetShotIntervalSeconds()
    {
        return 60.0 / Mathf.Max(1f, roundsPerMinute);
    }

    /// <summary>
    /// Evaluates procedural recoil position and rotation offsets at normalized time [0..1],
    /// scaled by grip state (one-handed vs two-handed) and inversely by weapon weight.
    /// </summary>
    public void EvaluateRecoil(float normalizedTime, bool isTwoHanded, out Vector3 localPositionOffset, out Quaternion localRotationOffset)
    {
        float clampedT = Mathf.Clamp01(normalizedTime);
        float curveValue = recoilCurve != null ? recoilCurve.Evaluate(clampedT) : (1f - clampedT);
        float gripMultiplier = isTwoHanded ? twoHandedRecoilMultiplier : oneHandedRecoilMultiplier;
        float weightFactor = 1f / Mathf.Max(0.25f, weaponWeight);
        float scale = curveValue * gripMultiplier * weightFactor;

        localPositionOffset = recoilKickPosition * scale;
        localRotationOffset = Quaternion.Euler(recoilKickRotation * scale);
    }
}
