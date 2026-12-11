using UnityEngine;
using UnityEngine.InputSystem;

public class AnimateHandOnInput : MonoBehaviour
{
    public InputActionProperty triggerValue;
    public InputActionProperty gripValue;
    public Animator handAnimator;

    [Header("Weapon Hold Finger Pose")]
    [SerializeField] private bool overrideThumbWhenHoldingWeapon = true;
    [Tooltip("When false, the Animator Controller's masked Index Trigger Layer drives index1..3 directly from Trigger.")]
    [SerializeField] private bool overrideIndexInLateUpdate = false;

    private CustomHand ownerHand;
    private Transform index1;
    private Transform index2;
    private Transform index3;
    private Transform thumb1;
    private Transform thumb2;
    private Transform thumb3;
    private bool bonesResolved;

    private float lastTrigger;
    private bool hasManualOverride;
    private float manualGrip;
    private float manualTrigger;

    private static readonly Quaternion Index1RestRot = Quaternion.Euler(304f, 108f, 52f);
    private static readonly Quaternion Index2RestRot = Quaternion.Euler(0f, 0f, 324f);
    private static readonly Quaternion Index3RestRot = Quaternion.Euler(0f, 0f, 336f);

    private static readonly Quaternion Index1PullRot = Quaternion.Euler(302f, 110f, 45f);
    private static readonly Quaternion Index2PullRot = Quaternion.Euler(0f, 0f, 306f);
    private static readonly Quaternion Index3PullRot = Quaternion.Euler(0f, 0f, 322f);

    private static readonly Quaternion Thumb1Rot = Quaternion.Euler(11f, 166f, 24f);
    private static readonly Quaternion Thumb2Rot = Quaternion.Euler(0f, 0f, 355f);
    private static readonly Quaternion Thumb3Rot = Quaternion.Euler(0f, 0f, 358f);

    private void Awake()
    {
        if (handAnimator == null)
            handAnimator = GetComponent<Animator>();
        if (handAnimator != null)
            handAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

        ownerHand = GetComponentInParent<CustomHand>();
        ResolveFingerBones();
    }

    public void SetManualInput(float grip, float trigger)
    {
        hasManualOverride = true;
        manualGrip = Mathf.Clamp01(grip);
        manualTrigger = Mathf.Clamp01(trigger);
        lastTrigger = manualTrigger;

        if (handAnimator != null)
        {
            handAnimator.SetFloat("Grip", manualGrip);
            handAnimator.SetFloat("Trigger", manualTrigger);
        }
    }

    public void ClearManualInput()
    {
        hasManualOverride = false;
    }

    public void ApplyWeaponGripFingerPoseNow(float trigger)
    {
        ResolveFingerBones();
        ApplyWeaponFingerPose(Mathf.Clamp01(trigger), applyIndexFallback: overrideIndexInLateUpdate);
    }

    private void Update()
    {
        if (handAnimator == null)
            return;

        float trigger = hasManualOverride
            ? manualTrigger
            : (triggerValue.action != null ? triggerValue.action.ReadValue<float>() : 0f);
        float grip = hasManualOverride
            ? manualGrip
            : (gripValue.action != null ? gripValue.action.ReadValue<float>() : 0f);

        lastTrigger = Mathf.Clamp01(trigger);
        handAnimator.SetFloat("Trigger", trigger);
        handAnimator.SetFloat("Grip", grip);
    }

    private void LateUpdate()
    {
        if (!overrideThumbWhenHoldingWeapon)
            return;

        if (ownerHand == null)
            ownerHand = GetComponentInParent<CustomHand>();

        if (ownerHand == null || !ownerHand.IsHolding || ownerHand.IsHoldingAsSecondary)
            return;

        CustomGrabbable held = ownerHand.HeldObject;
        if (held == null || held.Category != CustomGrabbable.GrabCategory.Default)
            return;

        ResolveFingerBones();
        ApplyWeaponFingerPose(lastTrigger, applyIndexFallback: overrideIndexInLateUpdate);
    }

    private void ApplyWeaponFingerPose(float trigger, bool applyIndexFallback)
    {
        if (applyIndexFallback)
        {
            if (index1 != null) index1.localRotation = Quaternion.Slerp(Index1RestRot, Index1PullRot, trigger);
            if (index2 != null) index2.localRotation = Quaternion.Slerp(Index2RestRot, Index2PullRot, trigger);
            if (index3 != null) index3.localRotation = Quaternion.Slerp(Index3RestRot, Index3PullRot, trigger);
        }

        if (thumb1 != null) thumb1.localRotation = Thumb1Rot;
        if (thumb2 != null) thumb2.localRotation = Thumb2Rot;
        if (thumb3 != null) thumb3.localRotation = Thumb3Rot;
    }

    private void ResolveFingerBones()
    {
        if (bonesResolved)
            return;

        bonesResolved = true;
        foreach (Transform t in GetComponentsInChildren<Transform>(true))
        {
            string n = t.name;
            if (n.EndsWith("index1")) index1 = t;
            else if (n.EndsWith("index2")) index2 = t;
            else if (n.EndsWith("index3")) index3 = t;
            else if (n.EndsWith("thumb1")) thumb1 = t;
            else if (n.EndsWith("thumb2")) thumb2 = t;
            else if (n.EndsWith("thumb3")) thumb3 = t;
        }
    }
}