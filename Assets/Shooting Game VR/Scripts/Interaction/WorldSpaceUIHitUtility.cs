using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Shared raycast and proximity-poke hit detection & EventSystem dispatch helper
/// for World-Space UI elements (Button, Toggle, Slider, IPointerClickHandler).
/// Uses camera-independent 3D Ray-to-RectTransform math so standalone XR stereo builds behave identically to Editor.
/// </summary>
public static class WorldSpaceUIHitUtility
{
    public struct UIHit
    {
        public Canvas canvas;
        public Selectable selectable;
        public RectTransform rectTransform;
        public Vector3 worldPoint;
        public Vector3 worldNormal;
        public float distance;
        public float signedPlaneDistance;
    }

    private static readonly List<Canvas> CachedCanvases = new List<Canvas>(16);
    private static readonly List<Selectable> SelectableBuffer = new List<Selectable>(64);
    private static float nextCanvasRefreshTime = -1f;
    private static int cachedSceneHandle = -1;
    private static PointerEventData cachedPointerData;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticCache()
    {
        CachedCanvases.Clear();
        SelectableBuffer.Clear();
        nextCanvasRefreshTime = -1f;
        cachedSceneHandle = -1;
        cachedPointerData = null;
    }

    public static void RefreshCanvases()
    {
        CachedCanvases.Clear();
        Canvas[] all = Object.FindObjectsOfType<Canvas>(false);
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] != null && all[i].renderMode == RenderMode.WorldSpace && all[i].isActiveAndEnabled)
                CachedCanvases.Add(all[i]);
        }
        cachedSceneHandle = SceneManager.GetActiveScene().handle;
        nextCanvasRefreshTime = Time.unscaledTime + 0.5f;
    }

    private static void EnsureCanvasesFresh()
    {
        int activeHandle = SceneManager.GetActiveScene().handle;
        if (Time.unscaledTime >= nextCanvasRefreshTime ||
            CachedCanvases.Count == 0 ||
            cachedSceneHandle != activeHandle)
        {
            RefreshCanvases();
            return;
        }

        for (int i = 0; i < CachedCanvases.Count; i++)
        {
            if (CachedCanvases[i] == null)
            {
                RefreshCanvases();
                return;
            }
        }
    }

    public static bool RaycastWorldSpaceUI(
        Ray ray,
        float maxDistance,
        LayerMask physicsOcclusionMask,
        out UIHit bestHit,
        Transform ignoreOcclusionRoot = null)
    {
        EnsureCanvasesFresh();
        bestHit = default;

        float limitDistance = maxDistance;
        if (physicsOcclusionMask.value != 0 &&
            Physics.Raycast(ray, out RaycastHit physHit, maxDistance, physicsOcclusionMask, QueryTriggerInteraction.Ignore))
        {
            bool isSelf = ignoreOcclusionRoot != null && physHit.collider != null &&
                          physHit.collider.transform.IsChildOf(ignoreOcclusionRoot);
            if (!isSelf)
                limitDistance = Mathf.Min(limitDistance, physHit.distance + 0.005f);
        }

        bool found = false;
        float bestDist = float.MaxValue;
        bool foundCanvasPanelFallback = false;
        UIHit panelFallbackHit = default;
        float bestPanelDist = float.MaxValue;

        for (int c = 0; c < CachedCanvases.Count; c++)
        {
            Canvas canvas = CachedCanvases[c];
            if (canvas == null || !canvas.isActiveAndEnabled)
                continue;

            // Check overall canvas rect plane so aiming at panel background gives crisp visual ray feedback.
            RectTransform canvasRt = canvas.transform as RectTransform;
            if (canvasRt != null && TryIntersectRect(ray, canvasRt, limitDistance, out float canvasT, out Vector3 canvasPoint))
            {
                if (canvasT < bestPanelDist)
                {
                    bestPanelDist = canvasT;
                    panelFallbackHit = new UIHit
                    {
                        canvas = canvas,
                        selectable = null,
                        rectTransform = canvasRt,
                        worldPoint = canvasPoint,
                        worldNormal = -canvasRt.forward,
                        distance = canvasT
                    };
                    foundCanvasPanelFallback = true;
                }
            }

            SelectableBuffer.Clear();
            canvas.GetComponentsInChildren(false, SelectableBuffer);

            for (int s = 0; s < SelectableBuffer.Count; s++)
            {
                Selectable sel = SelectableBuffer[s];
                if (sel == null || !sel.IsActive() || !sel.IsInteractable())
                    continue;

                RectTransform rt = sel.transform as RectTransform;
                if (rt == null)
                    continue;

                if (!TryIntersectRect(ray, rt, limitDistance, out float t, out Vector3 worldHit) || t >= bestDist)
                    continue;

                bestDist = t;
                bestHit = new UIHit
                {
                    canvas = canvas,
                    selectable = sel,
                    rectTransform = rt,
                    worldPoint = worldHit,
                    worldNormal = -rt.forward,
                    distance = t,
                    signedPlaneDistance = 0f
                };
                found = true;
            }
        }

        if (!found && foundCanvasPanelFallback)
        {
            bestHit = panelFallbackHit;
            return true;
        }

        return found;
    }

    /// <summary>
    /// Returns true when the ray origin is within maxDistance of any active world-space Canvas
    /// and its forward direction faces generally toward that Canvas (dot >= minFacingDot).
    /// </summary>
    public static bool IsNearAndFacingWorldSpaceUI(Ray ray, float maxDistance, float minFacingDot)
    {
        EnsureCanvasesFresh();
        float maxDistSq = maxDistance * maxDistance;

        for (int c = 0; c < CachedCanvases.Count; c++)
        {
            Canvas canvas = CachedCanvases[c];
            if (canvas == null || !canvas.isActiveAndEnabled)
                continue;

            // Only treat interactive UI panels (e.g. SettingsMenuCanvas) as ray activation targets,
            // ignoring weapon-mounted HUD readouts like Ammo Canvas.
            if (canvas.GetComponentInChildren<Selectable>(false) == null)
                continue;

            Vector3 toCanvas = canvas.transform.position - ray.origin;
            float distSq = toCanvas.sqrMagnitude;
            if (distSq > maxDistSq)
                continue;

            if (distSq < 1e-4f)
                return true;

            float dot = Vector3.Dot(ray.direction.normalized, toCanvas / Mathf.Sqrt(distSq));
            if (dot >= minFacingDot)
                return true;
        }

        return false;
    }

    private static bool TryIntersectRect(Ray ray, RectTransform rt, float maxDist, out float t, out Vector3 worldHit)
    {
        t = 0f;
        worldHit = Vector3.zero;

        float denom = Vector3.Dot(ray.direction, rt.forward);
        if (Mathf.Abs(denom) < 1e-4f)
            return false;

        t = Vector3.Dot(rt.position - ray.origin, rt.forward) / denom;
        if (t < 0.01f || t > maxDist)
            return false;

        worldHit = ray.origin + ray.direction * t;
        Vector3 localHit = rt.InverseTransformPoint(worldHit);

        Rect rect = rt.rect;
        return localHit.x >= rect.xMin && localHit.x <= rect.xMax &&
               localHit.y >= rect.yMin && localHit.y <= rect.yMax;
    }

    public static bool FindClosestPokeTarget(
        Vector3 worldPoint,
        float pokeRadius,
        float frontPressDepth,
        out UIHit bestHit)
    {
        EnsureCanvasesFresh();
        bestHit = default;

        bool found = false;
        float bestScore = float.MaxValue;

        for (int c = 0; c < CachedCanvases.Count; c++)
        {
            Canvas canvas = CachedCanvases[c];
            if (canvas == null || !canvas.isActiveAndEnabled)
                continue;

            SelectableBuffer.Clear();
            canvas.GetComponentsInChildren(false, SelectableBuffer);

            for (int s = 0; s < SelectableBuffer.Count; s++)
            {
                Selectable sel = SelectableBuffer[s];
                if (sel == null || !sel.IsActive() || !sel.IsInteractable())
                    continue;

                RectTransform rt = sel.transform as RectTransform;
                if (rt == null)
                    continue;

                Vector3 localPos = rt.InverseTransformPoint(worldPoint);
                float worldScaleZ = Mathf.Max(0.0001f, rt.lossyScale.z);
                float worldScaleX = Mathf.Max(0.0001f, rt.lossyScale.x);
                float worldScaleY = Mathf.Max(0.0001f, rt.lossyScale.y);

                float worldSignedFrontDist = -localPos.z * worldScaleZ;
                if (worldSignedFrontDist < -pokeRadius || worldSignedFrontDist > frontPressDepth + pokeRadius)
                    continue;

                float marginX = pokeRadius / worldScaleX;
                float marginY = pokeRadius / worldScaleY;
                Rect rect = rt.rect;

                if (localPos.x < rect.xMin - marginX || localPos.x > rect.xMax + marginX ||
                    localPos.y < rect.yMin - marginY || localPos.y > rect.yMax + marginY)
                    continue;

                float absDist = Mathf.Abs(worldSignedFrontDist);
                if (absDist < bestScore)
                {
                    bestScore = absDist;
                    Vector3 projectedWorld = rt.TransformPoint(new Vector3(localPos.x, localPos.y, 0f));
                    bestHit = new UIHit
                    {
                        canvas = canvas,
                        selectable = sel,
                        rectTransform = rt,
                        worldPoint = projectedWorld,
                        worldNormal = -rt.forward,
                        distance = absDist,
                        signedPlaneDistance = worldSignedFrontDist
                    };
                    found = true;
                }
            }
        }

        return found;
    }

    public static PointerEventData GetPointerData(Vector3 worldHitPoint)
    {
        EventSystem eventSystem = EventSystem.current;
        if (eventSystem == null)
            return null;

        if (cachedPointerData == null || cachedPointerData.GetType() != typeof(PointerEventData))
            cachedPointerData = new PointerEventData(eventSystem);

        cachedPointerData.Reset();

        Camera cam = Camera.main;
        if (cam != null && Vector3.Dot(worldHitPoint - cam.transform.position, cam.transform.forward) > 0.01f)
        {
            Vector2 screenPos = cam.WorldToScreenPoint(worldHitPoint);
            cachedPointerData.position = screenPos;
            cachedPointerData.pressPosition = screenPos;
        }
        else
        {
            cachedPointerData.position = Vector2.zero;
            cachedPointerData.pressPosition = Vector2.zero;
        }

        cachedPointerData.button = PointerEventData.InputButton.Left;
        return cachedPointerData;
    }

    public static void DispatchEnter(Selectable target, Vector3 worldHitPoint)
    {
        if (target == null)
            return;

        PointerEventData pd = GetPointerData(worldHitPoint);
        if (pd != null)
            ExecuteEvents.Execute(target.gameObject, pd, ExecuteEvents.pointerEnterHandler);
    }

    public static void DispatchExit(Selectable target, Vector3 worldHitPoint)
    {
        if (target == null)
            return;

        PointerEventData pd = GetPointerData(worldHitPoint);
        if (pd != null)
            ExecuteEvents.Execute(target.gameObject, pd, ExecuteEvents.pointerExitHandler);
    }

    public static void DispatchPointerDown(Selectable target, Vector3 worldHitPoint)
    {
        if (target == null)
            return;

        PointerEventData pd = GetPointerData(worldHitPoint);
        if (pd != null)
            ExecuteEvents.Execute(target.gameObject, pd, ExecuteEvents.pointerDownHandler);
    }

    public static void DispatchPointerUpAndClick(Selectable target, Vector3 worldHitPoint, bool triggerClick)
    {
        if (target == null)
            return;

        PointerEventData pd = GetPointerData(worldHitPoint);
        if (pd == null)
            return;

        if (triggerClick)
            ExecuteEvents.Execute(target.gameObject, pd, ExecuteEvents.pointerClickHandler);

        ExecuteEvents.Execute(target.gameObject, pd, ExecuteEvents.pointerUpHandler);
    }

    public static void UpdateSliderFromWorldPoint(Slider slider, Vector3 worldHitPoint)
    {
        if (slider == null)
            return;

        RectTransform trackRect = slider.fillRect != null && slider.fillRect.parent is RectTransform fillParent
            ? fillParent
            : slider.transform as RectTransform;

        if (trackRect == null)
            return;

        Vector3 localPoint = trackRect.InverseTransformPoint(worldHitPoint);
        Rect rect = trackRect.rect;

        float norm;
        switch (slider.direction)
        {
            case Slider.Direction.RightToLeft:
                norm = 1f - Mathf.InverseLerp(rect.xMin, rect.xMax, localPoint.x);
                break;
            case Slider.Direction.BottomToTop:
                norm = Mathf.InverseLerp(rect.yMin, rect.yMax, localPoint.y);
                break;
            case Slider.Direction.TopToBottom:
                norm = 1f - Mathf.InverseLerp(rect.yMin, rect.yMax, localPoint.y);
                break;
            default:
                norm = Mathf.InverseLerp(rect.xMin, rect.xMax, localPoint.x);
                break;
        }

        slider.normalizedValue = Mathf.Clamp01(norm);
    }
}
