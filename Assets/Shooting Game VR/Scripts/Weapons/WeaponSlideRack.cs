using Project.Core;
using UnityEngine;

/// <summary>
/// Physical slide-rack interaction zone. When a free hand pinches/grips inside the slide trigger
/// and pulls backward relative to the barrel axis, triggers GunController.RackSlide().
/// </summary>
public class WeaponSlideRack : MonoBehaviour, IGrabExclusionZone
{
    [SerializeField] private GunController gunController;
    [SerializeField] private float pullDistanceThreshold = 0.02f;
    [SerializeField] private float inputActivationThreshold = 0.35f;
    [SerializeField] private float rackCooldown = 0.35f;

    private CustomHand trackingHand;
    private float initialPullDot;
    private bool rackedDuringGrab;
    private float nextRackTime;
    private CustomGrabbable parentGrabbable;

    public Component OwnerGrabbableComponent => ParentGrabbable;

    public CustomGrabbable ParentGrabbable
    {
        get
        {
            if (parentGrabbable == null)
                parentGrabbable = GetComponentInParent<CustomGrabbable>();
            return parentGrabbable;
        }
    }

    private void Awake()
    {
        if (gunController == null)
            gunController = GetComponentInParent<GunController>();

        parentGrabbable = GetComponentInParent<CustomGrabbable>();

        if (TryGetComponent<Collider>(out Collider col))
            col.isTrigger = true;
    }

    private void OnTriggerStay(Collider other)
    {
        if (gunController == null || Time.time < nextRackTime)
            return;

        CustomHand hand = other.GetComponentInParent<CustomHand>();
        if (hand == null || hand.IsHolding)
            return;

        // Measure pull along true barrel forward axis regardless of child mesh orientation.
        Transform basis = gunController.BarrelTransform != null ? gunController.BarrelTransform : gunController.transform;
        bool pinchOrGripHeld = Mathf.Max(hand.GripValue, hand.TriggerValue) >= inputActivationThreshold;

        if (pinchOrGripHeld && trackingHand == null)
        {
            trackingHand = hand;
            initialPullDot = Vector3.Dot(hand.GrabAttachPoint.position - basis.position, basis.forward);
            rackedDuringGrab = false;
        }
        else if (pinchOrGripHeld && trackingHand == hand && !rackedDuringGrab)
        {
            float currentPullDot = Vector3.Dot(hand.GrabAttachPoint.position - basis.position, basis.forward);
            if (initialPullDot - currentPullDot >= pullDistanceThreshold)
            {
                rackedDuringGrab = true;
                nextRackTime = Time.time + rackCooldown;
                gunController.RackSlide();
            }
        }
        else if (!pinchOrGripHeld && trackingHand == hand)
        {
            trackingHand = null;
            rackedDuringGrab = false;
        }
    }

    private void OnTriggerExit(Collider other)
    {
        CustomHand hand = other.GetComponentInParent<CustomHand>();
        if (hand != null && hand == trackingHand)
        {
            trackingHand = null;
            rackedDuringGrab = false;
        }
    }
}
