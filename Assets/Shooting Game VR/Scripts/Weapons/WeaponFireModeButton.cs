using UnityEngine;

/// <summary>
/// Physical weapon fire-mode selector trigger. Touching with a CustomHand cycles GunController's fire mode.
/// </summary>
public class WeaponFireModeButton : MonoBehaviour
{
    [SerializeField] private GunController gunController;
    [SerializeField] private float pressCooldown = 0.35f;

    private float nextPressTime;

    private void Awake()
    {
        if (gunController == null)
            gunController = GetComponentInParent<GunController>();

        if (TryGetComponent<Collider>(out Collider col))
            col.isTrigger = true;
    }

    private void OnTriggerEnter(Collider other)
    {
        if (Time.time < nextPressTime || gunController == null)
            return;

        CustomHand hand = other.GetComponentInParent<CustomHand>();
        if (hand == null)
            return;

        // Only allow the non-trigger hand (or unheld press) to toggle the physical button.
        if (hand.HeldObject != null && !hand.IsHoldingAsSecondary && hand.HeldObject.GetComponentInChildren<GunController>(true) == gunController)
            return;

        Press();
    }

    public void Press()
    {
        if (gunController == null || Time.time < nextPressTime)
            return;

        nextPressTime = Time.time + pressCooldown;
        gunController.CycleFireMode();
    }
}
