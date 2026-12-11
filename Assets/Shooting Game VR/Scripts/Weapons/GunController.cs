using System.Diagnostics;
using Project.Core;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Data-driven, weapon-agnostic firearm controller supporting Semi, Burst, and FullAuto modes,
/// real-time Stopwatch fire-rate timing, chambered-round & reload/jam state machine,
/// and weight/grip-scaled procedural recoil.
/// </summary>
public class GunController : MonoBehaviour
{
    public struct ShotFireRequest
    {
        public GunController gun;
        public Vector3 origin;
        public Vector3 direction;
        public float speed;
        public float damage;
        public int collisionLayerMask;
        public int shooterRootInstanceId;
        public float lifetime;
    }
    private static readonly double StopwatchTickSeconds = 1.0 / Stopwatch.Frequency;

    [Header("Weapon Data")]
    [SerializeField] private WeaponDefinition weaponDefinition;

    [Header("Interaction & Simulation References")]
    [Tooltip("The CustomGrabbable on this gun. Used to detect trigger, fire-mode button, and grip state.")]
    [SerializeField] private CustomGrabbable grabInteractable;

    [Tooltip("The CustomMagazineSocket that the magazine snaps into.")]
    [SerializeField] private CustomMagazineSocket magazineSocket;

    [Tooltip("Projectile simulation manager in scene (auto-resolved if left unassigned).")]
    [SerializeField] private ProjectileSimulationManager projectileSimulationManager;

    [Header("Animation")]
    [SerializeField] private Animator gunAnimator;

    [Header("Location References")]
    [Tooltip("Empty GameObject at the tip of the barrel. Used for muzzle flash + projectile origin.")]
    [SerializeField] private Transform barrelLocation;

    [Tooltip("Empty GameObject where the shell casing spawns and ejects from.")]
    [SerializeField] private Transform casingExitLocation;

    [Header("Prefabs")]
    [SerializeField] private GameObject muzzleFlashPrefab;
    [SerializeField] private GameObject casingPrefab;

    [Header("Audio")]
    [Tooltip("Single AudioSource on the gun used for all gun sounds.")]
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip fireSound;
    [SerializeField] private AudioClip reloadSound;
    [SerializeField] private AudioClip noAmmoSound;

    [Header("Shooting Settings")]
    [Tooltip("Target layer mask for weapon projectiles.")]
    [SerializeField] private LayerMask targetLayerMask;
    [Tooltip("Additional world/surface layers checked by simulated projectiles (excludes Ignore Raycast and Magazine by default).")]
    [SerializeField] private LayerMask surfaceCollisionMask = ~((1 << 2) | (1 << 6));
    [SerializeField] private float projectileLifetime = 5f;

    [Header("Casing Ejection Settings")]
    [SerializeField] private float ejectPower = 150f;
    [SerializeField] private float casingDestroyTime = 2f;

    [Header("UI & Shortcuts")]
    [Tooltip("Displays magazine ammo, chambered round, fire mode, and jam status.")]
    [SerializeField] private TMP_Text ammoText;
    [SerializeField] private bool enableKeyboardDebugShortcuts = true;
    [SerializeField] private bool logFireTelemetry;

    private WeaponDefinition fallbackDefinition;
    private WeaponFireStateMachine fireStateMachine;
    private IMagazine currentMagazine;

    private bool hasChamberedRound;
    private bool isJammed;
    private bool pendingJamOnNextShot;

    private bool recoilActive;
    private double recoilStartTime;
    private bool suppressNextAnimCasing;

    private ObjectPool<PooledEffect> muzzleFlashPool;
    private ObjectPool<PooledEffect> casingPool;
    private Transform effectPoolRoot;
    private System.Func<bool> cachedShotExecutor;

    public WeaponDefinition Definition => weaponDefinition != null ? weaponDefinition : EnsureFallbackDefinition();
    public WeaponDefinition.FireMode CurrentFireMode => fireStateMachine.GetCurrentMode(Definition.availableFireModes);
    public Transform BarrelTransform => barrelLocation;
    public bool HasChamberedRound => hasChamberedRound;
    public bool IsJammed => isJammed;
    public IMagazine CurrentMagazine => currentMagazine;
    public int FireAttemptsTotal { get; private set; }
    public int ShotsFiredTotal { get; private set; }
    public bool PredictOnlyLocally { get; set; }

    public event System.Action<ShotFireRequest> ShotFired;

    private void Awake()
    {
        cachedShotExecutor = TryExecuteSingleShot;
        ApplyDefinitionSettings();
        InitializeEffectPools();
        ResolveSimulationManager();
    }

    private void OnDestroy()
    {
        if (effectPoolRoot != null)
            Destroy(effectPoolRoot.gameObject);
    }

    private void OnEnable()
    {
        if (grabInteractable != null)
        {
            grabInteractable.TriggerActivated += OnTriggerPulled;
            grabInteractable.TriggerReleased += OnTriggerReleased;
            grabInteractable.SecondaryButtonActivated += OnFireModeButtonPressed;
        }

        if (magazineSocket != null)
        {
            magazineSocket.MagazineInserted += OnMagazineInserted;
            magazineSocket.MagazineRemoved += OnMagazineRemoved;
        }
    }

    private void OnDisable()
    {
        if (grabInteractable != null)
        {
            grabInteractable.TriggerActivated -= OnTriggerPulled;
            grabInteractable.TriggerReleased -= OnTriggerReleased;
            grabInteractable.SecondaryButtonActivated -= OnFireModeButtonPressed;
            grabInteractable.ClearProceduralRecoil();
        }

        if (magazineSocket != null)
        {
            magazineSocket.MagazineInserted -= OnMagazineInserted;
            magazineSocket.MagazineRemoved -= OnMagazineRemoved;
        }

        fireStateMachine.ResetAll();
        recoilActive = false;
    }

    private void Start()
    {
        if (magazineSocket != null && magazineSocket.HasMagazine && currentMagazine == null)
        {
            currentMagazine = magazineSocket.CurrentMagazine;
            if (!hasChamberedRound && currentMagazine != null && currentMagazine.TryConsumeRound())
                hasChamberedRound = true;
        }

        UpdateAmmoText();
    }

    private void Update()
    {
        HandleDebugShortcuts();
        ProcessFireStateMachine();
        UpdateProceduralRecoil();
    }

    private void FixedUpdate()
    {
        UpdateProceduralRecoil();
    }

    public void SetProjectileSimulationManager(ProjectileSimulationManager manager)
    {
        projectileSimulationManager = manager;
    }

    public void SetWeaponDefinition(WeaponDefinition definition)
    {
        weaponDefinition = definition;
        fireStateMachine.ResetModeIndex();
        ApplyDefinitionSettings();
        UpdateAmmoText();
    }

    public WeaponDefinition.FireMode CycleFireMode()
    {
        if (fireStateMachine.CycleFireMode(Definition.availableFireModes, out WeaponDefinition.FireMode newMode))
            PlayClip(reloadSound);

        UpdateAmmoText();
        return newMode;
    }

    /// <summary>
    /// Physically racks the slide: clears any jam, ejects any live/spent round in chamber,
    /// and strips the next round from the inserted magazine into the chamber.
    /// </summary>
    public void RackSlide()
    {
        bool hadRoundOrJam = hasChamberedRound || isJammed;

        // Clear active jam (keep pendingJamOnNextShot if racking solely to chamber a freshly inserted magazine).
        if (isJammed)
        {
            isJammed = false;
            pendingJamOnNextShot = false;
        }

        fireStateMachine.ClearForRackOrMagRemoved();

        if (hasChamberedRound)
            hasChamberedRound = false;

        if (currentMagazine != null && currentMagazine.TryConsumeRound())
            hasChamberedRound = true;

        PlayClip(reloadSound);

        if (gunAnimator != null)
        {
            suppressNextAnimCasing = !hadRoundOrJam;
            gunAnimator.SetTrigger("Fire");
        }
        else if (hadRoundOrJam)
        {
            CasingRelease();
        }

        UpdateAmmoText();
    }

    /// <summary>
    /// Sets trigger state directly (used by CustomHand events and tests).
    /// </summary>
    public void SetTriggerHeld(bool held)
    {
        if (held && !fireStateMachine.IsTriggerHeld)
            FireAttemptsTotal++;

        WeaponDefinition def = Definition;
        bool canFire = !isJammed && hasChamberedRound;
        bool dryFire = fireStateMachine.UpdateTriggerAndProcess(
            held,
            GetRealElapsedSeconds(),
            CurrentFireMode,
            def.GetShotIntervalSeconds(),
            def.burstCount,
            canFire,
            cachedShotExecutor ?? TryExecuteSingleShot);

        if (dryFire)
        {
            if (logFireTelemetry)
                UnityEngine.Debug.Log($"[GunController] DryFire blocked on {name}: jammed={isJammed}, chambered={hasChamberedRound}, hasMag={currentMagazine != null}");
            PlayClip(noAmmoSound);
            UpdateAmmoText();
        }
    }

    // ANIMATION EVENT receiver kept for M1911@Fire.anim compatibility.
    public void Shoot()
    {
    }

    // ANIMATION EVENT: Called from M1911@Fire.anim (or directly when no Animator exists).
    public void CasingRelease()
    {
        if (suppressNextAnimCasing)
        {
            suppressNextAnimCasing = false;
            return;
        }

        if (!casingExitLocation || !casingPrefab)
            return;

        PooledEffect casing = casingPool != null ? casingPool.Get() : null;
        if (casing == null)
            return;

        casing.Activate(casingExitLocation.position, casingExitLocation.rotation, casingDestroyTime);
        Rigidbody casingRb = casing.Rb;
        if (casingRb != null)
        {
            casingRb.WakeUp();
            casingRb.AddExplosionForce(
                Random.Range(ejectPower * 0.7f, ejectPower),
                casingExitLocation.position - casingExitLocation.right * 0.3f - casingExitLocation.up * 0.6f,
                1f);

            casingRb.AddTorque(
                new Vector3(0, Random.Range(100f, 500f), Random.Range(100f, 1000f)),
                ForceMode.Impulse);
        }
    }

    private void OnTriggerPulled(CustomHand hand)
    {
        SetTriggerHeld(true);
    }

    private void OnTriggerReleased(CustomHand hand)
    {
        SetTriggerHeld(false);
    }

    private void OnFireModeButtonPressed(CustomHand hand)
    {
        CycleFireMode();
    }

    private void ProcessFireStateMachine()
    {
        WeaponDefinition def = Definition;
        fireStateMachine.ProcessPendingShots(
            GetRealElapsedSeconds(),
            CurrentFireMode,
            def.GetShotIntervalSeconds(),
            cachedShotExecutor ?? TryExecuteSingleShot);
    }

    private bool TryExecuteSingleShot()
    {
        if (isJammed || !hasChamberedRound)
        {
            PlayClip(noAmmoSound);
            UpdateAmmoText();
            return false;
        }

        if (pendingJamOnNextShot)
        {
            pendingJamOnNextShot = false;
            isJammed = true;
            PlayClip(noAmmoSound);
            UpdateAmmoText();
            return false;
        }

        hasChamberedRound = false;
        if (currentMagazine != null && currentMagazine.TryConsumeRound())
            hasChamberedRound = true;

        ShotsFiredTotal++;
        UpdateAmmoText();
        PlayClip(fireSound);

        if (gunAnimator != null)
        {
            suppressNextAnimCasing = false;
            gunAnimator.SetTrigger("Fire");
        }
        else
        {
            CasingRelease();
        }

        FireProjectileAndEffects();
        TriggerProceduralRecoil();
        return true;
    }

    private void FireProjectileAndEffects()
    {
        if (!barrelLocation)
            return;

        if (muzzleFlashPool != null)
        {
            PooledEffect flash = muzzleFlashPool.Get();
            if (flash != null)
                flash.Activate(barrelLocation.position, barrelLocation.rotation, 1.0f);
        }

        ProjectileSimulationManager sim = ResolveSimulationManager();
        if (sim == null)
            return;

        WeaponDefinition def = Definition;
        int hitMask = targetLayerMask.value | surfaceCollisionMask.value;
        int shooterRootId = transform.root.GetInstanceID();

        if (logFireTelemetry)
            UnityEngine.Debug.Log($"[GunController] Spawned bullet from {name} at {barrelLocation.position} fwd={barrelLocation.forward} speed={def.muzzleVelocity} dmg={def.damage} mask={hitMask}");

        sim.SpawnBullet(
            barrelLocation.position,
            barrelLocation.forward,
            def.muzzleVelocity,
            def.damage,
            hitMask,
            shooterRootId,
            projectileLifetime,
            PredictOnlyLocally);

        ShotFired?.Invoke(new ShotFireRequest
        {
            gun = this,
            origin = barrelLocation.position,
            direction = barrelLocation.forward,
            speed = def.muzzleVelocity,
            damage = def.damage,
            collisionLayerMask = hitMask,
            shooterRootInstanceId = shooterRootId,
            lifetime = projectileLifetime
        });
    }

    private ProjectileSimulationManager ResolveSimulationManager()
    {
        if (projectileSimulationManager == null)
            projectileSimulationManager = FindObjectOfType<ProjectileSimulationManager>();
        return projectileSimulationManager;
    }

    private void InitializeEffectPools()
    {
        if (muzzleFlashPrefab == null && casingPrefab == null)
            return;

        if (effectPoolRoot == null)
        {
            GameObject poolGo = new GameObject($"{name}_EffectPool");
            effectPoolRoot = poolGo.transform;
        }

        if (muzzleFlashPrefab != null && muzzleFlashPool == null)
            muzzleFlashPool = CreateEffectPool(muzzleFlashPrefab, 8);

        if (casingPrefab != null && casingPool == null)
            casingPool = CreateEffectPool(casingPrefab, 16);
    }

    private ObjectPool<PooledEffect> CreateEffectPool(GameObject prefab, int warmupCount)
    {
        ObjectPool<PooledEffect> pool = null;
        pool = new ObjectPool<PooledEffect>(
            () =>
            {
                GameObject instance = Instantiate(prefab, effectPoolRoot);
                PooledEffect effect = instance.GetComponent<PooledEffect>();
                if (effect == null)
                    effect = instance.AddComponent<PooledEffect>();
                effect.Initialize(pool);
                return effect;
            },
            onGet: null,
            onRelease: e => e.PrepareReturn(),
            rootTransform: effectPoolRoot,
            initialCapacity: warmupCount);
        return pool;
    }

    private void TriggerProceduralRecoil()
    {
        recoilActive = true;
        recoilStartTime = GetRealElapsedSeconds();
        UpdateProceduralRecoil();
    }

    private void UpdateProceduralRecoil()
    {
        if (!recoilActive || grabInteractable == null)
            return;

        WeaponDefinition def = Definition;
        double elapsed = GetRealElapsedSeconds() - recoilStartTime;
        float duration = Mathf.Max(0.02f, def.recoilDuration);

        if (elapsed >= duration)
        {
            recoilActive = false;
            grabInteractable.ClearProceduralRecoil();
            return;
        }

        float normalizedTime = (float)(elapsed / duration);
        bool twoHanded = grabInteractable.IsTwoHandedHeld;
        def.EvaluateRecoil(normalizedTime, twoHanded, out Vector3 posOffset, out Quaternion rotOffset);
        grabInteractable.SetProceduralRecoilOffset(posOffset, rotOffset);
    }

    private void OnMagazineInserted(IMagazine magazine)
    {
        currentMagazine = magazine;
        WeaponDefinition def = Definition;
        fireStateMachine.BeginReloadLock(GetRealElapsedSeconds(), def.reloadDuration);

        if (magazine != null && magazine.HasAmmo && def.jamChancePerReload > 0f)
            pendingJamOnNextShot = Random.value < def.jamChancePerReload;
        else
            pendingJamOnNextShot = false;

        PlayClip(reloadSound);
        UpdateAmmoText();
    }

    private void OnMagazineRemoved(IMagazine magazine)
    {
        currentMagazine = null;
        pendingJamOnNextShot = false;
        fireStateMachine.ClearForRackOrMagRemoved();

        if (gunAnimator != null)
            gunAnimator.ResetTrigger("Fire");

        PlayClip(reloadSound);
        UpdateAmmoText();
    }

    private void HandleDebugShortcuts()
    {
        if (!enableKeyboardDebugShortcuts || Keyboard.current == null)
            return;

        if (grabInteractable != null && !grabInteractable.IsHeld)
            return;

        if (Keyboard.current.rKey.wasPressedThisFrame)
            RackSlide();

        if (Keyboard.current.bKey.wasPressedThisFrame)
            CycleFireMode();
    }

    private void ApplyDefinitionSettings()
    {
        WeaponDefinition def = Definition;
        if (grabInteractable != null && grabInteractable.Rb != null)
            grabInteractable.Rb.mass = Mathf.Max(0.1f, def.weaponWeight);

        fireStateMachine.ClampModeIndex(def.availableFireModes);
    }

    private WeaponDefinition EnsureFallbackDefinition()
    {
        if (fallbackDefinition == null)
            fallbackDefinition = ScriptableObject.CreateInstance<WeaponDefinition>();
        return fallbackDefinition;
    }

    private void PlayClip(AudioClip clip)
    {
        if (audioSource != null && clip != null)
            audioSource.PlayOneShot(clip);
    }

    private void UpdateAmmoText()
    {
        if (!ammoText)
            return;

        string magStr = currentMagazine != null
            ? $"{currentMagazine.NumberOfBullets}/{currentMagazine.MaxBullets}"
            : "--";

        string chamberStr = hasChamberedRound
            ? "+1"
            : (currentMagazine != null && currentMagazine.HasAmmo ? "[RACK]" : "");
        string stateStr = isJammed ? "JAM [R]" : CurrentFireMode.ToString().ToUpperInvariant();

        ammoText.text = string.IsNullOrEmpty(chamberStr)
            ? $"{magStr}\n{stateStr}"
            : $"{magStr} {chamberStr}\n{stateStr}";
    }

    private static double GetRealElapsedSeconds()
    {
        return Stopwatch.GetTimestamp() * StopwatchTickSeconds;
    }
}
