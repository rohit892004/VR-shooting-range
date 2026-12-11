using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Custom physics-based grabbable object component for VR hand attachment,
/// supporting optional secondary (two-handed) grab and shoulder stock anchoring.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
public class CustomGrabbable : MonoBehaviour
{
    public enum GrabCategory
    {
        Default,
        Magazine
    }

    [Header("Grab Settings")]
    [SerializeField] private GrabCategory category = GrabCategory.Default;
    [SerializeField] private Transform attachTransform;
    [SerializeField] private bool snapToHand = true;
    [SerializeField] private Collider[] grabColliders;

    [Header("Two-Handed Grab Settings")]
    [SerializeField] private bool allowSecondaryGrab;
    [SerializeField] private Transform secondaryAttachTransform;
    [SerializeField] private Collider[] secondaryGrabColliders;
    [SerializeField] private Transform stockAnchorTransform;
    [SerializeField] [Range(0f, 1f)] private float shoulderPullWeight = 0.9f;
    [SerializeField] private float maxShoulderPullDistance = 0.75f;

    private Rigidbody cachedRb;
    private bool defaultUseGravity = true;
    private bool initialized;

    public GrabCategory Category => category;
    public Transform AttachTransform => attachTransform != null ? attachTransform : transform;
    public Transform SecondaryAttachTransform => secondaryAttachTransform != null ? secondaryAttachTransform : AttachTransform;
    public Transform StockAnchorTransform => stockAnchorTransform;
    public bool SnapToHand => snapToHand;
    public bool AllowSecondaryGrab => allowSecondaryGrab;
    public bool DefaultUseGravity => defaultUseGravity;
    public CustomHand CurrentHand { get; private set; }
    public CustomHand SecondaryHand { get; private set; }
    public CustomMagazineSocket CurrentSocket { get; private set; }
    public bool IsHeld => CurrentHand != null;
    public bool IsTwoHandedHeld => CurrentHand != null && SecondaryHand != null;
    public bool IsSocketed => CurrentSocket != null;
    public Vector3 RecoilPositionOffset { get; private set; }
    public Quaternion RecoilRotationOffset { get; private set; } = Quaternion.identity;

    public Rigidbody Rb
    {
        get
        {
            InitializeIfNeeded();
            return cachedRb;
        }
    }

    public event Action<CustomHand> Grabbed;
    public event Action<CustomHand> Released;
    public event Action<CustomHand> SecondaryGrabbed;
    public event Action<CustomHand> SecondaryReleased;
    public event Action<CustomHand> TriggerActivated;
    public event Action<CustomHand> TriggerReleased;
    public event Action<CustomHand> SecondaryButtonActivated;

    private void Awake()
    {
        InitializeIfNeeded();
    }

    private void InitializeIfNeeded()
    {
        if (initialized)
            return;

        initialized = true;
        cachedRb = GetComponent<Rigidbody>();
        if (cachedRb != null)
        {
            defaultUseGravity = cachedRb.useGravity;
            cachedRb.constraints = RigidbodyConstraints.None;
            cachedRb.interpolation = RigidbodyInterpolation.Interpolate;
            cachedRb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        }

        if (grabColliders == null || grabColliders.Length == 0)
        {
            Collider[] allColliders = GetComponentsInChildren<Collider>(true);
            List<Collider> nonTriggers = new List<Collider>(allColliders.Length);
            for (int i = 0; i < allColliders.Length; i++)
            {
                if (allColliders[i] != null && !allColliders[i].isTrigger)
                    nonTriggers.Add(allColliders[i]);
            }
            grabColliders = nonTriggers.ToArray();
        }
    }

    /// <summary>
    /// Returns the shortest distance from a world-space point to any active primary grab collider.
    /// </summary>
    public float GetClosestDistance(Vector3 worldPoint)
    {
        InitializeIfNeeded();
        return GetClosestDistanceFromColliders(worldPoint, grabColliders, AttachTransform.position);
    }

    /// <summary>
    /// Returns the shortest distance from a world-space point to the secondary (foregrip) grab zone.
    /// </summary>
    public float GetSecondaryClosestDistance(Vector3 worldPoint)
    {
        InitializeIfNeeded();
        return GetClosestDistanceFromColliders(worldPoint, secondaryGrabColliders, SecondaryAttachTransform.position);
    }

    /// <summary>
    /// Computes desired root position and rotation during a two-handed hold,
    /// steering the barrel toward the off-hand and pulling the stock against the player shoulder anchor.
    /// </summary>
    public void ComputeTwoHandedTargetPose(
        Vector3 mainHandPos,
        Quaternion mainHandRot,
        Vector3 offHandPos,
        Transform shoulderAnchor,
        out Vector3 targetRootPos,
        out Quaternion targetRootRot)
    {
        Transform primaryAttach = AttachTransform;
        Transform secondaryAttach = SecondaryAttachTransform;

        Vector3 localPrimary = transform.InverseTransformPoint(primaryAttach.position);
        Vector3 localSecondary = transform.InverseTransformPoint(secondaryAttach.position);
        Vector3 localAxis = localSecondary - localPrimary;
        if (localAxis.sqrMagnitude < 1e-6f)
            localAxis = Vector3.forward;
        else
            localAxis.Normalize();

        Vector3 aimDir = offHandPos - mainHandPos;
        if (aimDir.sqrMagnitude < 1e-6f)
            aimDir = mainHandRot * Vector3.forward;
        else
            aimDir.Normalize();

        Quaternion axisToForward = Quaternion.FromToRotation(localAxis, Vector3.forward);
        Vector3 mainUp = mainHandRot * Vector3.up;

        targetRootRot = Quaternion.LookRotation(aimDir, mainUp) * axisToForward;
        Vector3 gripAnchoredRootPos = mainHandPos - (targetRootRot * localPrimary);

        if (stockAnchorTransform != null && shoulderAnchor != null && shoulderPullWeight > 0f)
        {
            Vector3 localStock = transform.InverseTransformPoint(stockAnchorTransform.position);
            Vector3 currentStockWorld = gripAnchoredRootPos + (targetRootRot * localStock);
            float distToShoulder = Vector3.Distance(currentStockWorld, shoulderAnchor.position);

            if (maxShoulderPullDistance <= 0f || distToShoulder <= maxShoulderPullDistance)
            {
                Vector3 shoulderToOffHand = offHandPos - shoulderAnchor.position;
                if (shoulderToOffHand.sqrMagnitude > 1e-4f)
                {
                    Quaternion shoulderRot = Quaternion.LookRotation(shoulderToOffHand.normalized, mainUp) * axisToForward;
                    Vector3 shoulderSeatedRootPos = shoulderAnchor.position - (shoulderRot * localStock);

                    targetRootRot = Quaternion.Slerp(targetRootRot, shoulderRot, shoulderPullWeight);
                    targetRootPos = Vector3.Lerp(gripAnchoredRootPos, shoulderSeatedRootPos, shoulderPullWeight);
                    return;
                }
            }
        }

        targetRootPos = gripAnchoredRootPos;
    }

    private float GetClosestDistanceFromColliders(Vector3 worldPoint, Collider[] colliders, Vector3 fallbackPoint)
    {
        if (colliders == null || colliders.Length == 0)
            return Vector3.Distance(worldPoint, fallbackPoint);

        float bestDist = float.MaxValue;
        for (int i = 0; i < colliders.Length; i++)
        {
            Collider col = colliders[i];
            if (col == null || !col.enabled || !col.gameObject.activeInHierarchy)
                continue;

            Vector3 closest = col.ClosestPoint(worldPoint);
            float dist = Vector3.Distance(worldPoint, closest);
            if (dist < bestDist)
                bestDist = dist;
        }

        return bestDist < float.MaxValue ? bestDist : Vector3.Distance(worldPoint, fallbackPoint);
    }

    internal void InternalSetHand(CustomHand hand)
    {
        CurrentHand = hand;
    }

    internal void InternalSetSecondaryHand(CustomHand hand)
    {
        SecondaryHand = hand;
    }

    internal void InternalSetSocket(CustomMagazineSocket socket)
    {
        CurrentSocket = socket;
    }

    internal void NotifyGrabbed(CustomHand hand)
    {
        Grabbed?.Invoke(hand);
    }

    internal void NotifyReleased(CustomHand hand)
    {
        Released?.Invoke(hand);
    }

    internal void NotifySecondaryGrabbed(CustomHand hand)
    {
        SecondaryGrabbed?.Invoke(hand);
    }

    internal void NotifySecondaryReleased(CustomHand hand)
    {
        SecondaryReleased?.Invoke(hand);
    }

    internal void NotifyTriggerActivated(CustomHand hand)
    {
        TriggerActivated?.Invoke(hand);
    }

    internal void NotifyTriggerReleased(CustomHand hand)
    {
        TriggerReleased?.Invoke(hand);
    }

    internal void NotifySecondaryButtonActivated(CustomHand hand)
    {
        SecondaryButtonActivated?.Invoke(hand);
    }

    public void SetProceduralRecoilOffset(Vector3 localPos, Quaternion localRot)
    {
        RecoilPositionOffset = localPos;
        RecoilRotationOffset = localRot;
    }

    public void ClearProceduralRecoil()
    {
        RecoilPositionOffset = Vector3.zero;
        RecoilRotationOffset = Quaternion.identity;
    }
}
