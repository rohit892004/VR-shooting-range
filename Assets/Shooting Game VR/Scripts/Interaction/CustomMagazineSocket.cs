using System;
using System.Collections.Generic;
using Project.Core;
using UnityEngine;

/// <summary>
/// Custom trigger + distance/angle magazine socket for weapon reloading.
/// Uses IMagazine from Project.Core to avoid any dependency on Project.Weapons.
/// </summary>
public class CustomMagazineSocket : MonoBehaviour
{
    [Header("Socket References")]
    [SerializeField] private Transform attachTransform;
    [SerializeField] private SphereCollider triggerCollider;

    [Header("Snap Tolerances")]
    [SerializeField] private float maxSnapDistance = 0.15f;
    [SerializeField] private float maxSnapAngle = 65f;
    [SerializeField] private float reinsertCooldown = 0.35f;

    private readonly HashSet<CustomGrabbable> overlappingMagazines = new HashSet<CustomGrabbable>();
    private IMagazine currentMagazine;
    private CustomGrabbable currentGrabbable;
    private CustomGrabbable lastRemovedGrabbable;
    private float cooldownUntil;

    public IMagazine CurrentMagazine => currentMagazine;
    public bool HasMagazine => currentMagazine != null;

    public event Action<IMagazine> MagazineInserted;
    public event Action<IMagazine> MagazineRemoved;

    private void Awake()
    {
        if (attachTransform == null)
            attachTransform = transform;

        if (triggerCollider == null)
            triggerCollider = GetComponent<SphereCollider>();

        if (triggerCollider != null)
            triggerCollider.isTrigger = true;
    }

    private void OnTriggerEnter(Collider other)
    {
        TryTrackAndSnap(other);
    }

    private void OnTriggerStay(Collider other)
    {
        TryTrackAndSnap(other);
    }

    private void OnTriggerExit(Collider other)
    {
        CustomGrabbable grabbable = other.GetComponentInParent<CustomGrabbable>();
        if (grabbable == null)
            return;

        overlappingMagazines.Remove(grabbable);
        if (grabbable == lastRemovedGrabbable)
            lastRemovedGrabbable = null;
    }

    private void Update()
    {
        if (currentMagazine != null || overlappingMagazines.Count == 0)
            return;

        foreach (CustomGrabbable candidate in overlappingMagazines)
        {
            if (TrySnapCandidate(candidate))
                break;
        }
    }

    /// <summary>
    /// Releases the currently socketed magazine so a hand can grab it out of the weapon.
    /// </summary>
    public void ReleaseMagazine(CustomGrabbable grabbable)
    {
        if (grabbable == null || grabbable != currentGrabbable)
            return;

        IMagazine removedMag = currentMagazine;

        grabbable.transform.SetParent(null, true);
        Rigidbody rb = grabbable.Rb;
        if (rb != null)
        {
            rb.isKinematic = false;
            rb.useGravity = grabbable.DefaultUseGravity;
        }

        grabbable.InternalSetSocket(null);
        lastRemovedGrabbable = grabbable;
        cooldownUntil = Time.time + reinsertCooldown;

        currentGrabbable = null;
        currentMagazine = null;

        if (removedMag != null)
            MagazineRemoved?.Invoke(removedMag);
    }

    /// <summary>
    /// Checks distance and angle tolerances and snaps a valid magazine into the socket.
    /// </summary>
    public bool TrySnapCandidate(CustomGrabbable candidate)
    {
        if (currentMagazine != null || candidate == null || !candidate.gameObject.activeInHierarchy)
            return false;

        if (candidate.Category != CustomGrabbable.GrabCategory.Magazine)
            return false;

        if (candidate == lastRemovedGrabbable && Time.time < cooldownUntil)
            return false;

        IMagazine mag = candidate.GetComponent<IMagazine>();
        if (mag == null)
            return false;

        Transform targetAttach = attachTransform != null ? attachTransform : transform;
        float distance = Vector3.Distance(candidate.transform.position, targetAttach.position);
        if (distance > maxSnapDistance)
            return false;

        float angle = Vector3.Angle(candidate.transform.up, targetAttach.up);
        if (angle > maxSnapAngle)
            return false;

        InsertMagazine(candidate, mag, targetAttach);
        return true;
    }

    private void TryTrackAndSnap(Collider other)
    {
        CustomGrabbable grabbable = other.GetComponentInParent<CustomGrabbable>();
        if (grabbable == null || grabbable.Category != CustomGrabbable.GrabCategory.Magazine)
            return;

        overlappingMagazines.Add(grabbable);
        TrySnapCandidate(grabbable);
    }

    private void InsertMagazine(CustomGrabbable grabbable, IMagazine mag, Transform targetAttach)
    {
        if (grabbable.IsHeld)
            grabbable.CurrentHand.ReleaseForSocket();

        Rigidbody rb = grabbable.Rb;
        if (rb != null)
        {
            rb.velocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.useGravity = false;
            rb.isKinematic = true;
        }

        grabbable.transform.SetParent(targetAttach, false);
        grabbable.transform.localPosition = Vector3.zero;
        grabbable.transform.localRotation = Quaternion.identity;

        grabbable.InternalSetSocket(this);
        currentGrabbable = grabbable;
        currentMagazine = mag;
        lastRemovedGrabbable = null;

        MagazineInserted?.Invoke(mag);
    }
}
