using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Custom world-space UI ray pointer (no XRI UI components).
/// Runs every Update() reading live hand/controller pose when free (!hand.IsHolding),
/// showing a visible LineRenderer beam + reticle dot to hover, click Buttons/Toggles,
/// and drag Sliders cleanly on world-space UI Canvases.
/// </summary>
public class WorldSpaceUIRayPointer : MonoBehaviour
{
    [Header("Hand & Ray References")]
    [SerializeField] private CustomHand hand;
    [SerializeField] private Transform rayOriginTransform;
    [SerializeField] private LineRenderer rayLine;
    [SerializeField] private Transform reticleDot;

    [Header("Ray Settings")]
    [SerializeField] private float maxRayDistance = 10f;
    [SerializeField] private float triggerPressThreshold = 0.40f;
    [SerializeField] private LayerMask occlusionMask = 1 << 0;
    [SerializeField] private bool alwaysShowBeamWhenFree = false;
    [SerializeField] private bool showWhenNearAndFacingUI = true;
    [SerializeField] private float uiProximityDistance = 3.5f;
    [SerializeField] private float uiFacingMinDot = 0.45f;
    [SerializeField] private Color idleRayColor = new Color(0.25f, 0.78f, 1f, 0.55f);
    [SerializeField] private Color hoverRayColor = new Color(0.15f, 0.96f, 1f, 0.95f);

    private Selectable hoveredSelectable;
    private Selectable pressedSelectable;
    private Slider activeDragSlider;
    private bool wasTriggerPressed;
    private bool hasSimulatedTrigger;
    private bool simulatedTriggerState;
    private Material runtimeLineMat;
    private Material runtimeDotMat;

    public Selectable HoveredSelectable => hoveredSelectable;
    public bool IsRayVisible => rayLine != null && rayLine.enabled;
    public Transform RayOriginTransform => rayOriginTransform != null ? rayOriginTransform : transform;

    private void Awake()
    {
        if (hand == null)
            hand = GetComponent<CustomHand>();

        if (rayOriginTransform == null)
            rayOriginTransform = hand != null ? hand.GrabAttachPoint : transform;

        maxRayDistance = Mathf.Max(maxRayDistance, 10f);

        EnsureVisuals();
    }

    private void OnDisable()
    {
        ClearInteractionState();
        SetVisualsVisible(false, Vector3.zero, Vector3.zero, false, false);
    }

    private void OnDestroy()
    {
        if (runtimeLineMat != null) Destroy(runtimeLineMat);
        if (runtimeDotMat != null) Destroy(runtimeDotMat);
    }

    private void LateUpdate()
    {
        // Run in LateUpdate so rayOriginTransform reflects TrackedPoseDriver's final pose for this frame.
        StepPointer();
    }

    public void SetSimulatedTrigger(bool pressed)
    {
        hasSimulatedTrigger = true;
        simulatedTriggerState = pressed;
    }

    public void ClearSimulatedTrigger()
    {
        hasSimulatedTrigger = false;
        simulatedTriggerState = false;
    }

    public void StepPointer()
    {
        if (hand != null && hand.IsHolding)
        {
            ClearInteractionState();
            SetVisualsVisible(false, Vector3.zero, Vector3.zero, false, false);
            return;
        }

        Transform origin = rayOriginTransform != null ? rayOriginTransform : transform;
        Ray ray = new Ray(origin.position, origin.forward);

        bool hitCanvasOrUI = WorldSpaceUIHitUtility.RaycastWorldSpaceUI(
            ray,
            maxRayDistance,
            occlusionMask,
            out WorldSpaceUIHitUtility.UIHit hit,
            transform.root);

        bool hitSelectable = hitCanvasOrUI && hit.selectable != null;
        Vector3 endPoint = hitCanvasOrUI ? hit.worldPoint : (origin.position + origin.forward * maxRayDistance);

        UpdateHover(hitSelectable ? hit.selectable : null, endPoint);

        bool triggerDown = hasSimulatedTrigger
            ? simulatedTriggerState
            : (hand != null && hand.TriggerValue >= triggerPressThreshold);

        if (triggerDown && !wasTriggerPressed)
        {
            wasTriggerPressed = true;
            if (hitSelectable)
            {
                pressedSelectable = hit.selectable;
                WorldSpaceUIHitUtility.DispatchPointerDown(pressedSelectable, hit.worldPoint);

                if (pressedSelectable is Slider slider)
                {
                    activeDragSlider = slider;
                    WorldSpaceUIHitUtility.UpdateSliderFromWorldPoint(slider, hit.worldPoint);
                }
            }
        }
        else if (triggerDown && wasTriggerPressed)
        {
            if (activeDragSlider != null && hitCanvasOrUI)
                WorldSpaceUIHitUtility.UpdateSliderFromWorldPoint(activeDragSlider, hit.worldPoint);
        }
        else if (!triggerDown && wasTriggerPressed)
        {
            wasTriggerPressed = false;
            if (pressedSelectable != null)
            {
                bool shouldClick = activeDragSlider == null && hitSelectable && hit.selectable == pressedSelectable;
                WorldSpaceUIHitUtility.DispatchPointerUpAndClick(pressedSelectable, endPoint, shouldClick);
                pressedSelectable = null;
            }
            activeDragSlider = null;
        }

        bool nearAndFacingUI = showWhenNearAndFacingUI &&
                               WorldSpaceUIHitUtility.IsNearAndFacingWorldSpaceUI(ray, uiProximityDistance, uiFacingMinDot);
        bool showBeam = alwaysShowBeamWhenFree || hitCanvasOrUI || activeDragSlider != null || nearAndFacingUI;
        SetVisualsVisible(showBeam, origin.position, endPoint, hitCanvasOrUI, hitSelectable);
    }

    private void UpdateHover(Selectable newHover, Vector3 worldPoint)
    {
        if (hoveredSelectable == newHover)
            return;

        if (hoveredSelectable != null)
            WorldSpaceUIHitUtility.DispatchExit(hoveredSelectable, worldPoint);

        hoveredSelectable = newHover;

        if (hoveredSelectable != null)
            WorldSpaceUIHitUtility.DispatchEnter(hoveredSelectable, worldPoint);
    }

    private void ClearInteractionState()
    {
        if (pressedSelectable != null)
        {
            WorldSpaceUIHitUtility.DispatchPointerUpAndClick(pressedSelectable, transform.position, false);
            pressedSelectable = null;
        }
        activeDragSlider = null;
        wasTriggerPressed = false;
        UpdateHover(null, transform.position);
    }

    private void EnsureVisuals()
    {
        if (rayLine == null)
        {
            GameObject lineGo = new GameObject("UIRayLine");
            lineGo.layer = 2;
            lineGo.transform.SetParent(rayOriginTransform != null ? rayOriginTransform : transform, false);
            rayLine = lineGo.AddComponent<LineRenderer>();
            rayLine.useWorldSpace = true;
            rayLine.positionCount = 2;
            rayLine.startWidth = 0.004f;
            rayLine.endWidth = 0.0018f;
            rayLine.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            rayLine.receiveShadows = false;
            Shader lineShader = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            if (lineShader != null)
            {
                runtimeLineMat = new Material(lineShader);
                runtimeLineMat.color = Color.white;
                rayLine.sharedMaterial = runtimeLineMat;
            }
            rayLine.startColor = idleRayColor;
            rayLine.endColor = new Color(idleRayColor.r, idleRayColor.g, idleRayColor.b, 0.15f);
        }

        if (reticleDot == null)
        {
            GameObject dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            dot.name = "UIRayReticle";
            dot.layer = 2;
            dot.transform.SetParent(rayOriginTransform != null ? rayOriginTransform : transform, false);
            dot.transform.localScale = Vector3.one * 0.016f;
            Collider col = dot.GetComponent<Collider>();
            if (col != null) Destroy(col);
            MeshRenderer mr = dot.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                Shader dotShader = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
                if (dotShader != null)
                {
                    runtimeDotMat = new Material(dotShader);
                    runtimeDotMat.color = hoverRayColor;
                    mr.sharedMaterial = runtimeDotMat;
                }
            }
            reticleDot = dot.transform;
        }

        SetVisualsVisible(false, Vector3.zero, Vector3.zero, false, false);
    }

    private void SetVisualsVisible(bool showRay, Vector3 start, Vector3 end, bool showDot, bool hitInteractive)
    {
        if (rayLine != null)
        {
            rayLine.enabled = showRay;
            if (showRay)
            {
                rayLine.SetPosition(0, start);
                rayLine.SetPosition(1, end);
                Color activeColor = hitInteractive ? hoverRayColor : idleRayColor;
                rayLine.startColor = activeColor;
                rayLine.endColor = showDot
                    ? activeColor
                    : new Color(activeColor.r, activeColor.g, activeColor.b, 0.15f);
            }
        }

        if (reticleDot != null)
        {
            reticleDot.gameObject.SetActive(showRay && showDot);
            if (showRay && showDot)
            {
                reticleDot.position = end;
                reticleDot.localScale = Vector3.one * (hitInteractive ? 0.022f : 0.014f);
            }
        }
    }
}
