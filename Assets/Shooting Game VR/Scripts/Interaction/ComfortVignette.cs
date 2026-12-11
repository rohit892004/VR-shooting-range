using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Non-Canvas peripheral darkening overlay attached near the camera during locomotion/turning.
/// Stereo-compatible via VR Shooting/ComfortVignette shader; requires no head-anchored Canvas.
/// </summary>
public class ComfortVignette : MonoBehaviour
{
    private static readonly int IntensityId = Shader.PropertyToID("_Intensity");
    private static readonly int InnerRadiusId = Shader.PropertyToID("_InnerRadius");
    private static readonly int OuterRadiusId = Shader.PropertyToID("_OuterRadius");

    [Header("Overlay Geometry & Material")]
    [SerializeField] private Material vignetteMaterial;
    [SerializeField] private float distanceFromCamera = 0.16f;
    [SerializeField] private float quadScale = 0.65f;

    [Header("Vignette Tuning")]
    [SerializeField] private bool vignetteEnabled;
    [Range(0f, 1f)] [SerializeField] private float maxIntensity = 0.78f;
    [Range(0.05f, 0.9f)] [SerializeField] private float innerRadius = 0.36f;
    [Range(0.2f, 1.2f)] [SerializeField] private float outerRadius = 0.78f;
    [SerializeField] private float fadeInSpeed = 8f;
    [SerializeField] private float fadeOutSpeed = 5f;

    private MeshRenderer quadRenderer;
    private Material runtimeMaterial;
    private float currentIntensity;
    private float targetIntensity;
    private float snapPulseTimer;

    public bool VignetteEnabled => vignetteEnabled;
    public float CurrentIntensity => currentIntensity;
    public float MaxIntensity => maxIntensity;

    private void Awake()
    {
        EnsureQuadOverlay();
        ApplyMaterialProperties(0f);
    }

    private void OnDestroy()
    {
        if (runtimeMaterial != null)
            Destroy(runtimeMaterial);
    }

    private void Update()
    {
        if (snapPulseTimer > 0f)
            snapPulseTimer = Mathf.Max(0f, snapPulseTimer - Time.deltaTime);

        float desired = vignetteEnabled && (targetIntensity > 0f || snapPulseTimer > 0f)
            ? Mathf.Max(targetIntensity, snapPulseTimer > 0f ? maxIntensity : 0f)
            : 0f;

        float speed = desired > currentIntensity ? fadeInSpeed : fadeOutSpeed;
        currentIntensity = Mathf.MoveTowards(currentIntensity, desired, speed * Time.deltaTime);
        ApplyMaterialProperties(currentIntensity);
    }

    public void SetVignetteEnabled(bool enabled)
    {
        vignetteEnabled = enabled;
        if (!vignetteEnabled)
        {
            targetIntensity = 0f;
            snapPulseTimer = 0f;
        }
    }

    public void SetMaxIntensity(float strength)
    {
        maxIntensity = Mathf.Clamp01(strength);
    }

    public void SetMotionActive(bool movingOrTurning)
    {
        targetIntensity = (vignetteEnabled && movingOrTurning) ? maxIntensity : 0f;
    }

    public void PulseForSnapTurn(float duration = 0.16f)
    {
        if (!vignetteEnabled)
            return;

        snapPulseTimer = Mathf.Max(snapPulseTimer, duration);
        currentIntensity = Mathf.Max(currentIntensity, maxIntensity * 0.75f);
        ApplyMaterialProperties(currentIntensity);
    }

    private void EnsureQuadOverlay()
    {
        Transform existing = transform.Find("VignetteOverlayQuad");
        GameObject quadGo;
        if (existing != null)
        {
            quadGo = existing.gameObject;
        }
        else
        {
            quadGo = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quadGo.name = "VignetteOverlayQuad";
            quadGo.layer = 2; // Ignore Raycast
            quadGo.transform.SetParent(transform, false);
            Collider col = quadGo.GetComponent<Collider>();
            if (col != null)
                Destroy(col);
        }

        quadGo.transform.localPosition = new Vector3(0f, 0f, distanceFromCamera);
        quadGo.transform.localRotation = Quaternion.identity;
        quadGo.transform.localScale = new Vector3(quadScale, quadScale, 1f);

        quadRenderer = quadGo.GetComponent<MeshRenderer>();
        if (quadRenderer != null)
        {
            quadRenderer.shadowCastingMode = ShadowCastingMode.Off;
            quadRenderer.receiveShadows = false;

            if (vignetteMaterial != null)
            {
                runtimeMaterial = new Material(vignetteMaterial);
            }
            else
            {
                Shader shader = Shader.Find("VR Shooting/ComfortVignette");
                if (shader == null)
                    shader = Shader.Find("Universal Render Pipeline/Unlit");
                runtimeMaterial = new Material(shader);
            }

            quadRenderer.sharedMaterial = runtimeMaterial;
        }
    }

    private void ApplyMaterialProperties(float intensity)
    {
        if (runtimeMaterial != null)
        {
            runtimeMaterial.SetFloat(IntensityId, intensity);
            runtimeMaterial.SetFloat(InnerRadiusId, innerRadius);
            runtimeMaterial.SetFloat(OuterRadiusId, outerRadius);
        }

        if (quadRenderer != null)
            quadRenderer.enabled = intensity > 0.002f;
    }
}
