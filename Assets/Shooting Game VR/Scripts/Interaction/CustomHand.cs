using System.Collections.Generic;
using Project.Core;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;

/// <summary>
/// Custom VR hand controller reading pose, grip, and trigger from the Unity Input System,
/// attaching CustomGrabbable objects via a spring-damped ConfigurableJoint on an unparented GrabAnchor
/// and imparting release velocity.
/// </summary>
public class CustomHand : MonoBehaviour
{
    public enum HandSide
    {
        Left,
        Right
    }

    private struct PoseSample
    {
        public Vector3 Position;
        public Quaternion Rotation;
        public float Time;
    }

    [Header("Hand Identity")]
    [SerializeField] private HandSide handSide = HandSide.Right;
    [SerializeField] private VRPlayerSettings playerSettings;

    [Header("Input Actions")]
    [SerializeField] private InputActionProperty positionAction;
    [SerializeField] private InputActionProperty rotationAction;
    [SerializeField] private InputActionProperty gripValueAction;
    [SerializeField] private InputActionProperty gripPressAction;
    [SerializeField] private InputActionProperty triggerValueAction;
    [SerializeField] private InputActionProperty triggerPressAction;
    [SerializeField] private InputActionProperty secondaryButtonAction;

    [Header("Tracking")]
    [Tooltip("Applies Input System pose directly when no TrackedPoseDriver is attached.")]
    [SerializeField] private bool applyPoseWhenNoTrackedPoseDriver = true;

    [Header("Grab References")]
    [SerializeField] private SphereCollider grabTrigger;
    [SerializeField] private Transform grabAttachPoint;

    [Header("Grab & Throw Settings")]
    [SerializeField] private float minGrabTriggerRadius = 0.16f;
    [SerializeField] private float gripGrabThreshold = 0.35f;
    [SerializeField] private float gripReleaseThreshold = 0.20f;
    [SerializeField] private float overlapForgivenessSeconds = 0.14f;
    [SerializeField] private float forgivenessMaxDistance = 0.22f;
    [SerializeField] private float triggerActivateThreshold = 0.40f;
    [SerializeField] private float throwVelocityScale = 1f;
    [SerializeField] private float throwAngularVelocityScale = 1f;
    [SerializeField] private float velocitySampleWindow = 0.06f;

    [Header("Joint Spring & Damper Tuning")]
    [SerializeField] private float linearSpring = 4500f;
    [SerializeField] private float linearDamper = 150f;
    [SerializeField] private float angularSpring = 900f;
    [SerializeField] private float angularDamper = 45f;
    [SerializeField] private bool logJointDiagnostics;

    private const int MaxSamples = 10;
    private readonly PoseSample[] samples = new PoseSample[MaxSamples];
    private int sampleHead;
    private int sampleCount;

    private readonly HashSet<CustomGrabbable> overlappingGrabbables = new HashSet<CustomGrabbable>();
    private readonly Dictionary<CustomGrabbable, float> recentOverlapExpiry = new Dictionary<CustomGrabbable, float>(16);
    private readonly List<CustomGrabbable> staleOverlapKeys = new List<CustomGrabbable>(16);
    private readonly List<CustomGrabbable> candidateBuffer = new List<CustomGrabbable>(16);
    private readonly Collider[] overlapBuffer = new Collider[64];

    private TrackedPoseDriver trackedPoseDriver;
    private CharacterController playerBodyCollider;
    private Transform anchorTransform;
    private Rigidbody anchorRb;
    private ConfigurableJoint activeJoint;
    private CustomGrabbable heldObject;
    private bool holdingAsSecondary;

    private bool wasGripHeld;
    private bool wasTriggerHeld;
    private bool wasSecondaryButtonHeld;

    public HandSide Side => handSide;
    public Transform GrabAttachPoint => grabAttachPoint != null ? grabAttachPoint : transform;
    public Vector3 ControllerPosition { get; private set; }
    public Quaternion ControllerRotation { get; private set; } = Quaternion.identity;
    public float GripValue { get; private set; }
    public float TriggerValue { get; private set; }
    public CustomGrabbable HeldObject => heldObject;
    public bool IsHolding => heldObject != null;
    public bool IsHoldingAsSecondary => holdingAsSecondary;
    public ConfigurableJoint ActiveJoint => activeJoint;

    private void Awake()
    {
        trackedPoseDriver = GetComponent<TrackedPoseDriver>();
        ResolvePlayerSettings();
        playerBodyCollider = GetComponentInParent<CharacterController>();
        EnsureGrabReferences();
        EnsureAnchorRigidbody();
    }

    private void OnDestroy()
    {
        if (heldObject != null)
            Release();

        if (anchorTransform != null)
            Destroy(anchorTransform.gameObject);
    }

    public void SetPlayerSettings(VRPlayerSettings settings)
    {
        playerSettings = settings;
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
        positionAction.action?.Enable();
        rotationAction.action?.Enable();
        gripValueAction.action?.Enable();
        gripPressAction.action?.Enable();
        triggerValueAction.action?.Enable();
        triggerPressAction.action?.Enable();
        secondaryButtonAction.action?.Enable();
        ResetVelocityHistory();
    }

    private void OnDisable()
    {
        if (heldObject != null)
            Release();

        overlappingGrabbables.Clear();
        recentOverlapExpiry.Clear();
    }

    private void Update()
    {
        ReadControllerInput();
        HandleGrabInput();
        HandleTriggerInput();
        HandleSecondaryButtonInput();
    }

    private void FixedUpdate()
    {
        UpdateAnchorPose();
    }

    private void LateUpdate()
    {
        RecordPoseSample();
    }

    private void OnTriggerEnter(Collider other)
    {
        CustomGrabbable grabbable = other.GetComponentInParent<CustomGrabbable>();
        if (grabbable != null)
        {
            overlappingGrabbables.Add(grabbable);
            recentOverlapExpiry.Remove(grabbable);
        }
    }

    private void OnTriggerExit(Collider other)
    {
        CustomGrabbable grabbable = other.GetComponentInParent<CustomGrabbable>();
        if (grabbable == null)
            return;

        if (grabTrigger != null)
        {
            Vector3 center = GetTriggerWorldCenter();
            float radius = GetTriggerWorldRadius() + 0.005f;
            bool primaryIn = grabbable.GetClosestDistance(center) <= radius;
            bool secondaryIn = grabbable.AllowSecondaryGrab && grabbable.GetSecondaryClosestDistance(center) <= radius;
            if (primaryIn || secondaryIn)
                return;
        }

        if (overlappingGrabbables.Remove(grabbable) && overlapForgivenessSeconds > 0f)
            recentOverlapExpiry[grabbable] = Time.unscaledTime + overlapForgivenessSeconds;
    }

    public bool TryGrab()
    {
        if (heldObject != null)
            return false;

        CustomGrabbable target = FindBestGrabbable();
        if (target == null)
            return false;

        return Grab(target);
    }

    public bool Grab(CustomGrabbable target)
    {
        if (target == null || heldObject == target)
            return false;

        EnsureGrabReferences();
        EnsureAnchorRigidbody();

        if (heldObject != null)
            Release();

        if (target.IsSocketed)
            target.CurrentSocket.ReleaseMagazine(target);

        if (target.IsHeld && target.CurrentHand != this)
        {
            if (target.AllowSecondaryGrab)
                return AttachAsTwoHanded(target);

            target.CurrentHand.ForceReleaseForHandoff();
        }

        return AttachAsPrimary(target, snapToHand: target.SnapToHand);
    }

    public void Release()
    {
        if (heldObject == null)
            return;

        CustomGrabbable target = heldObject;

        if (holdingAsSecondary)
        {
            DetachJoint();
            SetIgnorePlayerBodyCollisions(target, false);
            heldObject = null;
            holdingAsSecondary = false;
            target.InternalSetSecondaryHand(null);
            if (target.CurrentHand != null)
                target.CurrentHand.ResetAnchorToHand();
            target.NotifySecondaryReleased(this);
            return;
        }

        if (target.IsTwoHandedHeld)
        {
            CustomHand remainingHand = target.SecondaryHand;
            DetachJoint();
            ResetAnchorToHand();
            heldObject = null;
            target.InternalSetHand(null);
            target.NotifyReleased(this);

            remainingHand.PromoteSecondaryToPrimary(target);
            return;
        }

        Vector3 releaseVelocity = GetReleaseVelocity() * throwVelocityScale;
        Vector3 releaseAngularVelocity = GetReleaseAngularVelocity() * throwAngularVelocityScale;

        DetachJoint();
        ResetAnchorToHand();
        SetIgnorePlayerBodyCollisions(target, false);

        Rigidbody rb = target.Rb;
        if (rb != null)
        {
            rb.useGravity = target.DefaultUseGravity;
            rb.velocity = releaseVelocity;
            rb.angularVelocity = releaseAngularVelocity;
        }

        heldObject = null;
        holdingAsSecondary = false;
        target.ClearProceduralRecoil();
        target.InternalSetHand(null);
        target.NotifyReleased(this);
    }

    public void ForceReleaseForHandoff()
    {
        if (heldObject == null)
            return;

        CustomGrabbable released = heldObject;
        DetachJoint();
        ResetAnchorToHand();
        SetIgnorePlayerBodyCollisions(released, false);

        Rigidbody rb = released.Rb;
        if (rb != null)
        {
            rb.useGravity = released.DefaultUseGravity;
            rb.velocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }

        bool wasSecondary = holdingAsSecondary;
        heldObject = null;
        holdingAsSecondary = false;

        if (wasSecondary)
        {
            released.InternalSetSecondaryHand(null);
            released.NotifySecondaryReleased(this);
        }
        else
        {
            released.ClearProceduralRecoil();
            released.InternalSetHand(null);
            released.NotifyReleased(this);
        }
    }

    public void ReleaseForSocket()
    {
        if (heldObject == null)
            return;

        CustomGrabbable released = heldObject;
        DetachJoint();
        ResetAnchorToHand();
        SetIgnorePlayerBodyCollisions(released, false);

        Rigidbody rb = released.Rb;
        if (rb != null)
        {
            rb.velocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }

        bool wasSecondary = holdingAsSecondary;
        heldObject = null;
        holdingAsSecondary = false;

        if (wasSecondary)
        {
            released.InternalSetSecondaryHand(null);
            released.NotifySecondaryReleased(this);
        }
        else
        {
            released.ClearProceduralRecoil();
            released.InternalSetHand(null);
            released.NotifyReleased(this);
        }
    }

    public void TriggerHeldObject()
    {
        if (heldObject != null && !holdingAsSecondary)
            heldObject.NotifyTriggerActivated(this);
    }

    public void ResetVelocityHistory()
    {
        sampleHead = 0;
        sampleCount = 0;
        RecordPoseSample();
    }

    public Vector3 GetReleaseVelocity()
    {
        if (!TryGetVelocityWindow(out PoseSample oldest, out PoseSample newest, out float dt))
            return Vector3.zero;

        return (newest.Position - oldest.Position) / dt;
    }

    public Vector3 GetReleaseAngularVelocity()
    {
        if (!TryGetVelocityWindow(out PoseSample oldest, out PoseSample newest, out float dt))
            return Vector3.zero;

        Quaternion delta = newest.Rotation * Quaternion.Inverse(oldest.Rotation);
        delta.ToAngleAxis(out float angleDegrees, out Vector3 axis);

        if (float.IsNaN(axis.x) || axis.sqrMagnitude < 1e-6f)
            return Vector3.zero;

        if (angleDegrees > 180f)
            angleDegrees -= 360f;

        return axis.normalized * (angleDegrees * Mathf.Deg2Rad / dt);
    }

    private bool AttachAsPrimary(CustomGrabbable target, bool snapToHand)
    {
        Rigidbody targetRb = target.Rb;
        if (targetRb == null)
            return false;

        targetRb.isKinematic = false;
        targetRb.useGravity = false;
        targetRb.constraints = RigidbodyConstraints.None;
        targetRb.interpolation = RigidbodyInterpolation.Interpolate;
        targetRb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        targetRb.velocity = Vector3.zero;
        targetRb.angularVelocity = Vector3.zero;

        SetIgnorePlayerBodyCollisions(target, true);

        Transform attachPoint = GrabAttachPoint;
        if (snapToHand)
        {
            Transform targetAttach = target.AttachTransform;
            Quaternion rotDelta = attachPoint.rotation * Quaternion.Inverse(targetAttach.rotation);
            target.transform.rotation = rotDelta * target.transform.rotation;
            target.transform.position += attachPoint.position - targetAttach.position;
            targetRb.position = target.transform.position;
            targetRb.rotation = target.transform.rotation;
        }

        ResetAnchorToHand();
        Vector3 connectedWorldPoint = snapToHand ? attachPoint.position : target.AttachTransform.position;
        activeJoint = CreateSpringJoint(targetRb, connectedWorldPoint);

        if (logJointDiagnostics)
            Debug.Log($"[CustomHand] Grabbed {target.name}: anchor={activeJoint.anchor}, connectedAnchor={activeJoint.connectedAnchor}, spring=({linearSpring},{angularSpring})");

        heldObject = target;
        holdingAsSecondary = false;
        heldObject.InternalSetHand(this);
        heldObject.NotifyGrabbed(this);
        return true;
    }

    private bool AttachAsTwoHanded(CustomGrabbable target)
    {
        if (target.IsTwoHandedHeld)
            return false;

        CustomHand otherHand = target.CurrentHand;
        VRPlayerSettings settings = ResolvePlayerSettings();
        bool thisIsPreferredMain = settings != null && settings.IsMainHand(this);
        bool otherIsPreferredMain = settings != null && settings.IsMainHand(otherHand);

        if (thisIsPreferredMain && !otherIsPreferredMain)
        {
            otherHand.DemotePrimaryToSecondary(target);
            if (!AttachAsPrimary(target, snapToHand: false))
                return false;
            UpdateTwoHandedAnchorPose();
            return true;
        }

        return AttachAsSecondaryInternal(target);
    }

    private bool AttachAsSecondaryInternal(CustomGrabbable target)
    {
        Rigidbody targetRb = target.Rb;
        if (targetRb == null)
            return false;

        SetIgnorePlayerBodyCollisions(target, true);
        ResetAnchorToHand();
        activeJoint = CreateSecondaryTetherJoint(targetRb, target.SecondaryAttachTransform.position);
        heldObject = target;
        holdingAsSecondary = true;
        heldObject.InternalSetSecondaryHand(this);
        heldObject.NotifySecondaryGrabbed(this);

        if (target.CurrentHand != null)
            target.CurrentHand.UpdateTwoHandedAnchorPose();

        return true;
    }

    private void DemotePrimaryToSecondary(CustomGrabbable target)
    {
        DetachJoint();
        ResetAnchorToHand();
        target.InternalSetHand(null);

        activeJoint = CreateSecondaryTetherJoint(target.Rb, target.SecondaryAttachTransform.position);
        holdingAsSecondary = true;
        target.InternalSetSecondaryHand(this);
        target.NotifySecondaryGrabbed(this);
    }

    private void PromoteSecondaryToPrimary(CustomGrabbable target)
    {
        DetachJoint();
        ResetAnchorToHand();
        target.InternalSetSecondaryHand(null);

        Transform attachPoint = GrabAttachPoint;
        anchorRb.position = attachPoint.position;
        anchorRb.rotation = attachPoint.rotation;

        activeJoint = CreateSpringJoint(target.Rb, target.SecondaryAttachTransform.position);
        holdingAsSecondary = false;
        target.InternalSetHand(this);
        target.NotifyGrabbed(this);
    }

    private void UpdateAnchorPose()
    {
        if (heldObject == null || holdingAsSecondary)
            return;

        if (heldObject.IsTwoHandedHeld)
        {
            UpdateTwoHandedAnchorPose();
            return;
        }

        Transform attachPoint = GrabAttachPoint;
        Vector3 desiredPos = attachPoint.position + attachPoint.rotation * heldObject.RecoilPositionOffset;
        Quaternion desiredRot = attachPoint.rotation * heldObject.RecoilRotationOffset;

        // Move purely via Rigidbody.MovePosition/MoveRotation (unparented anchorRb) so PhysX interpolates smooth velocity.
        if (anchorRb != null)
        {
            anchorRb.MovePosition(desiredPos);
            anchorRb.MoveRotation(desiredRot);
        }
    }

    private void UpdateTwoHandedAnchorPose()
    {
        if (heldObject == null || holdingAsSecondary || !heldObject.IsTwoHandedHeld)
            return;

        VRPlayerSettings settings = ResolvePlayerSettings();
        Transform shoulder = settings != null ? settings.ShoulderAnchor : null;
        Transform attachPoint = GrabAttachPoint;
        Vector3 offHandPos = heldObject.SecondaryHand.GrabAttachPoint.position;

        heldObject.ComputeTwoHandedTargetPose(
            attachPoint.position,
            attachPoint.rotation,
            offHandPos,
            shoulder,
            out Vector3 targetRootPos,
            out Quaternion targetRootRot);

        Transform targetAttach = heldObject.AttachTransform;
        Vector3 localPrimary = heldObject.transform.InverseTransformPoint(targetAttach.position);
        Quaternion localPrimaryRot = Quaternion.Inverse(heldObject.transform.rotation) * targetAttach.rotation;

        Vector3 desiredAnchorPos = targetRootPos + (targetRootRot * (localPrimary + heldObject.RecoilPositionOffset));
        Quaternion desiredAnchorRot = targetRootRot * localPrimaryRot * heldObject.RecoilRotationOffset;

        if (anchorRb != null)
        {
            anchorRb.MovePosition(desiredAnchorPos);
            anchorRb.MoveRotation(desiredAnchorRot);
        }
    }

    private void ResetAnchorToHand()
    {
        EnsureGrabReferences();
        EnsureAnchorRigidbody();
        Transform attachPoint = GrabAttachPoint;
        anchorTransform.SetPositionAndRotation(attachPoint.position, attachPoint.rotation);
        if (anchorRb != null)
        {
            anchorRb.position = attachPoint.position;
            anchorRb.rotation = attachPoint.rotation;
        }
    }

    private void ReadControllerInput()
    {
        if (positionAction.action != null)
            ControllerPosition = positionAction.action.ReadValue<Vector3>();

        if (rotationAction.action != null)
            ControllerRotation = rotationAction.action.ReadValue<Quaternion>();

        if (applyPoseWhenNoTrackedPoseDriver && trackedPoseDriver == null)
        {
            if (positionAction.action != null)
                transform.localPosition = ControllerPosition;
            if (rotationAction.action != null)
                transform.localRotation = ControllerRotation;
        }

        float gripVal = gripValueAction.action != null ? gripValueAction.action.ReadValue<float>() : 0f;
        float gripBtn = gripPressAction.action != null ? gripPressAction.action.ReadValue<float>() : 0f;
        GripValue = Mathf.Max(gripVal, gripBtn);

        float trigVal = triggerValueAction.action != null ? triggerValueAction.action.ReadValue<float>() : 0f;
        float trigBtn = triggerPressAction.action != null ? triggerPressAction.action.ReadValue<float>() : 0f;
        TriggerValue = Mathf.Max(trigVal, trigBtn);
    }

    private void HandleGrabInput()
    {
        float effectiveGrabThreshold = Mathf.Min(gripGrabThreshold, 0.35f);
        float effectiveReleaseThreshold = Mathf.Min(gripReleaseThreshold, effectiveGrabThreshold - 0.1f);

        if (!wasGripHeld && GripValue >= effectiveGrabThreshold)
        {
            wasGripHeld = true;
            TryGrab();
        }
        else if (wasGripHeld && GripValue < effectiveReleaseThreshold)
        {
            wasGripHeld = false;
            Release();
        }
    }

    private void HandleTriggerInput()
    {
        float effectiveTriggerThreshold = Mathf.Min(triggerActivateThreshold, 0.40f);
        bool isPressed = TriggerValue >= effectiveTriggerThreshold;
        if (!wasTriggerHeld && isPressed)
        {
            wasTriggerHeld = true;
            TriggerHeldObject();
        }
        else if (wasTriggerHeld && TriggerValue < effectiveTriggerThreshold * 0.75f)
        {
            wasTriggerHeld = false;
            if (heldObject != null && !holdingAsSecondary)
                heldObject.NotifyTriggerReleased(this);
        }
    }

    private void HandleSecondaryButtonInput()
    {
        if (secondaryButtonAction.action == null)
            return;

        bool isPressed = secondaryButtonAction.action.ReadValue<float>() >= 0.5f;
        if (!wasSecondaryButtonHeld && isPressed)
        {
            wasSecondaryButtonHeld = true;
            if (heldObject != null && !holdingAsSecondary)
                heldObject.NotifySecondaryButtonActivated(this);
        }
        else if (wasSecondaryButtonHeld && !isPressed)
        {
            wasSecondaryButtonHeld = false;
        }
    }

    private CustomGrabbable FindBestGrabbable()
    {
        candidateBuffer.Clear();
        Vector3 attachPos = GrabAttachPoint.position;

        foreach (CustomGrabbable g in overlappingGrabbables)
        {
            if (g != null && g.gameObject.activeInHierarchy)
                candidateBuffer.Add(g);
        }

        // Apply forgiveness window for objects that overlapped within the last overlapForgivenessSeconds
        if (recentOverlapExpiry.Count > 0)
        {
            float now = Time.unscaledTime;
            staleOverlapKeys.Clear();
            foreach (KeyValuePair<CustomGrabbable, float> kvp in recentOverlapExpiry)
            {
                CustomGrabbable g = kvp.Key;
                if (g == null || !g.gameObject.activeInHierarchy || now > kvp.Value)
                {
                    staleOverlapKeys.Add(g);
                    continue;
                }

                float d = g.AllowSecondaryGrab && g.IsHeld && g.CurrentHand != this
                    ? Mathf.Min(g.GetClosestDistance(attachPos), g.GetSecondaryClosestDistance(attachPos))
                    : g.GetClosestDistance(attachPos);

                if (d <= forgivenessMaxDistance && !candidateBuffer.Contains(g))
                    candidateBuffer.Add(g);
            }

            for (int i = 0; i < staleOverlapKeys.Count; i++)
                recentOverlapExpiry.Remove(staleOverlapKeys[i]);
        }

        if (grabTrigger != null)
        {
            Vector3 center = GetTriggerWorldCenter();
            float radius = GetTriggerWorldRadius();
            int hitCount = Physics.OverlapSphereNonAlloc(center, radius, overlapBuffer, ~0, QueryTriggerInteraction.Collide);

            for (int i = 0; i < hitCount; i++)
            {
                IGrabExclusionZone exclusion = overlapBuffer[i].GetComponent<IGrabExclusionZone>();
                if (exclusion != null && exclusion.OwnerGrabbableComponent is CustomGrabbable ownerGrab &&
                    ownerGrab.IsHeld && ownerGrab.CurrentHand != this)
                    return null;
            }

            for (int i = 0; i < hitCount; i++)
            {
                CustomGrabbable g = overlapBuffer[i].GetComponentInParent<CustomGrabbable>();
                if (g != null && g.gameObject.activeInHierarchy && !candidateBuffer.Contains(g))
                    candidateBuffer.Add(g);
            }
        }

        if (candidateBuffer.Count == 0)
            return null;

        CustomGrabbable best = null;
        float bestScore = float.MaxValue;

        for (int i = 0; i < candidateBuffer.Count; i++)
        {
            CustomGrabbable candidate = candidateBuffer[i];
            if (candidate.IsTwoHandedHeld && candidate.CurrentHand != this && candidate.SecondaryHand != this)
                continue;

            bool isSecondaryCandidate = candidate.IsHeld && candidate.CurrentHand != this && candidate.AllowSecondaryGrab;
            float dist = isSecondaryCandidate
                ? Mathf.Min(candidate.GetSecondaryClosestDistance(attachPos), candidate.GetClosestDistance(attachPos))
                : candidate.GetClosestDistance(attachPos);

            float bias = 0f;
            if (candidate.Category == CustomGrabbable.GrabCategory.Magazine && candidate.IsSocketed)
                bias = -0.05f;
            else if (isSecondaryCandidate)
                bias = -0.02f;
            else if (candidate.IsHeld && candidate.CurrentHand != this)
                bias = 0.02f;

            float score = dist + bias;
            if (score < bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        return best;
    }

    private ConfigurableJoint CreateSpringJoint(Rigidbody targetRb, Vector3 worldConnectedPoint)
    {
        ConfigurableJoint joint = anchorRb.gameObject.AddComponent<ConfigurableJoint>();
        joint.connectedBody = targetRb;
        joint.autoConfigureConnectedAnchor = false;
        joint.anchor = Vector3.zero;
        joint.connectedAnchor = targetRb.transform.InverseTransformPoint(worldConnectedPoint);

        // Use critically-damped linear + Slerp spring drives instead of rigid Locked+Projection,
        // preventing solver jitter/snapping against walls while holding tight in air.
        joint.xMotion = ConfigurableJointMotion.Free;
        joint.yMotion = ConfigurableJointMotion.Free;
        joint.zMotion = ConfigurableJointMotion.Free;
        joint.angularXMotion = ConfigurableJointMotion.Free;
        joint.angularYMotion = ConfigurableJointMotion.Free;
        joint.angularZMotion = ConfigurableJointMotion.Free;

        JointDrive linDrive = new JointDrive
        {
            positionSpring = linearSpring,
            positionDamper = linearDamper,
            maximumForce = float.MaxValue
        };
        joint.xDrive = linDrive;
        joint.yDrive = linDrive;
        joint.zDrive = linDrive;

        joint.rotationDriveMode = RotationDriveMode.Slerp;
        joint.slerpDrive = new JointDrive
        {
            positionSpring = angularSpring,
            positionDamper = angularDamper,
            maximumForce = float.MaxValue
        };

        joint.enableCollision = false;
        return joint;
    }

    private ConfigurableJoint CreateSecondaryTetherJoint(Rigidbody targetRb, Vector3 worldConnectedPoint)
    {
        ConfigurableJoint joint = anchorRb.gameObject.AddComponent<ConfigurableJoint>();
        joint.connectedBody = targetRb;
        joint.autoConfigureConnectedAnchor = false;
        joint.anchor = Vector3.zero;
        joint.connectedAnchor = targetRb.transform.InverseTransformPoint(worldConnectedPoint);

        joint.xMotion = ConfigurableJointMotion.Free;
        joint.yMotion = ConfigurableJointMotion.Free;
        joint.zMotion = ConfigurableJointMotion.Free;
        joint.angularXMotion = ConfigurableJointMotion.Free;
        joint.angularYMotion = ConfigurableJointMotion.Free;
        joint.angularZMotion = ConfigurableJointMotion.Free;
        joint.enableCollision = false;
        return joint;
    }

    private void DetachJoint()
    {
        if (activeJoint == null)
            return;

        activeJoint.connectedBody = null;
        Destroy(activeJoint);
        activeJoint = null;
    }

    private void SetIgnorePlayerBodyCollisions(CustomGrabbable grabbable, bool ignore)
    {
        if (playerBodyCollider == null || grabbable == null)
            return;

        Collider[] cols = grabbable.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < cols.Length; i++)
        {
            if (cols[i] != null && !cols[i].isTrigger)
                Physics.IgnoreCollision(cols[i], playerBodyCollider, ignore);
        }
    }

    private void EnsureGrabReferences()
    {
        if (grabTrigger == null)
            grabTrigger = GetComponentInChildren<SphereCollider>(true);

        if (grabTrigger != null)
        {
            grabTrigger.isTrigger = true;
            if (grabTrigger.radius < minGrabTriggerRadius)
                grabTrigger.radius = minGrabTriggerRadius;
        }

        if (grabAttachPoint == null)
            grabAttachPoint = grabTrigger != null ? grabTrigger.transform : transform;
    }

    private void EnsureAnchorRigidbody()
    {
        if (anchorRb != null)
            return;

        // Keep GrabAnchor unparented at scene root so TrackedPoseDriver never teleports it directly.
        GameObject go = new GameObject($"{name}_GrabAnchor");
        anchorTransform = go.transform;
        Transform attach = GrabAttachPoint;
        anchorTransform.SetPositionAndRotation(attach.position, attach.rotation);

        anchorRb = go.AddComponent<Rigidbody>();
        anchorRb.isKinematic = true;
        anchorRb.useGravity = false;
        anchorRb.interpolation = RigidbodyInterpolation.None;
    }

    private Vector3 GetTriggerWorldCenter()
    {
        return grabTrigger.transform.TransformPoint(grabTrigger.center);
    }

    private float GetTriggerWorldRadius()
    {
        Vector3 lossy = grabTrigger.transform.lossyScale;
        float maxScale = Mathf.Max(Mathf.Abs(lossy.x), Mathf.Max(Mathf.Abs(lossy.y), Mathf.Abs(lossy.z)));
        return Mathf.Max(grabTrigger.radius, minGrabTriggerRadius) * maxScale;
    }

    private void RecordPoseSample()
    {
        Transform source = GrabAttachPoint;
        samples[sampleHead] = new PoseSample
        {
            Position = source.position,
            Rotation = source.rotation,
            Time = Time.time
        };
        sampleHead = (sampleHead + 1) % MaxSamples;
        if (sampleCount < MaxSamples)
            sampleCount++;
    }

    private bool TryGetVelocityWindow(out PoseSample oldest, out PoseSample newest, out float dt)
    {
        oldest = default;
        newest = default;
        dt = 0f;

        if (sampleCount < 2)
            return false;

        int newestIdx = (sampleHead - 1 + MaxSamples) % MaxSamples;
        newest = samples[newestIdx];

        float cutoff = newest.Time - velocitySampleWindow;
        int chosenIdx = newestIdx;

        for (int offset = 1; offset < sampleCount; offset++)
        {
            int idx = (sampleHead - 1 - offset + MaxSamples) % MaxSamples;
            PoseSample candidate = samples[idx];
            chosenIdx = idx;
            if (candidate.Time <= cutoff)
                break;
        }

        oldest = samples[chosenIdx];
        dt = newest.Time - oldest.Time;
        return dt > 1e-4f;
    }
}
