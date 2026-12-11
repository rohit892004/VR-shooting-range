using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Custom direct proximity/collider poke interactor for world-space UI elements (no XRI).
/// Fires pointer down/click when a free fingertip/poke point presses into a Canvas element from its front face.
/// </summary>
public class WorldSpaceUIPokeInteractor : MonoBehaviour
{
    [Header("Hand & Poke References")]
    [SerializeField] private CustomHand hand;
    [SerializeField] private Transform pokePoint;

    [Header("Poke Thresholds")]
    [SerializeField] private float pokeRadius = 0.025f;
    [SerializeField] private float pressDepth = 0.035f;
    [SerializeField] private float pokeCooldown = 0.2f;

    private Selectable hoveredSelectable;
    private Selectable pressedSelectable;
    private float nextAllowedPokeTime;

    public Selectable HoveredSelectable => hoveredSelectable;
    public Selectable LastPokedSelectable { get; private set; }
    public Transform PokePoint => pokePoint != null ? pokePoint : transform;

    private void Awake()
    {
        if (hand == null)
            hand = GetComponent<CustomHand>();

        if (pokePoint == null)
            pokePoint = hand != null ? hand.GrabAttachPoint : transform;
    }

    private void OnDisable()
    {
        ReleasePokeState();
    }

    private void Update()
    {
        if (hand != null && hand.IsHolding)
        {
            ReleasePokeState();
            return;
        }

        StepPokeAt(PokePoint.position);
    }

    public void StepPokeAt(Vector3 worldPos)
    {
        bool found = WorldSpaceUIHitUtility.FindClosestPokeTarget(worldPos, pokeRadius, pressDepth, out WorldSpaceUIHitUtility.UIHit hit);
        Selectable current = found ? hit.selectable : null;

        if (hoveredSelectable != current)
        {
            if (hoveredSelectable != null)
                WorldSpaceUIHitUtility.DispatchExit(hoveredSelectable, worldPos);
            hoveredSelectable = current;
            if (hoveredSelectable != null)
                WorldSpaceUIHitUtility.DispatchEnter(hoveredSelectable, hit.worldPoint);
        }

        if (found && hit.signedPlaneDistance <= 0.015f)
        {
            if (pressedSelectable == null && Time.unscaledTime >= nextAllowedPokeTime)
            {
                pressedSelectable = hit.selectable;
                LastPokedSelectable = pressedSelectable;
                nextAllowedPokeTime = Time.unscaledTime + pokeCooldown;

                WorldSpaceUIHitUtility.DispatchPointerDown(pressedSelectable, hit.worldPoint);
                if (pressedSelectable is Slider slider)
                    WorldSpaceUIHitUtility.UpdateSliderFromWorldPoint(slider, hit.worldPoint);
                else
                    WorldSpaceUIHitUtility.DispatchPointerUpAndClick(pressedSelectable, hit.worldPoint, triggerClick: true);
            }
            else if (pressedSelectable is Slider dragSlider && dragSlider == hit.selectable)
            {
                WorldSpaceUIHitUtility.UpdateSliderFromWorldPoint(dragSlider, hit.worldPoint);
            }
        }
        else if (pressedSelectable != null)
        {
            if (pressedSelectable is Slider)
                WorldSpaceUIHitUtility.DispatchPointerUpAndClick(pressedSelectable, worldPos, triggerClick: false);
            pressedSelectable = null;
        }
    }

    private void ReleasePokeState()
    {
        if (pressedSelectable != null)
        {
            WorldSpaceUIHitUtility.DispatchPointerUpAndClick(pressedSelectable, PokePoint.position, triggerClick: false);
            pressedSelectable = null;
        }

        if (hoveredSelectable != null)
        {
            WorldSpaceUIHitUtility.DispatchExit(hoveredSelectable, PokePoint.position);
            hoveredSelectable = null;
        }
    }
}
