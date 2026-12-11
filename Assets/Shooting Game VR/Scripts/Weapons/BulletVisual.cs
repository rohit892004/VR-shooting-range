using UnityEngine;

/// <summary>
/// Pooled visual representation of a live projectile (tracer mesh + optional TrailRenderer).
/// </summary>
public class BulletVisual : MonoBehaviour
{
    [SerializeField] private TrailRenderer trailRenderer;
    [SerializeField] private MeshRenderer meshRenderer;

    public int PoolId { get; set; } = -1;

    private void Awake()
    {
        if (trailRenderer == null)
            trailRenderer = GetComponent<TrailRenderer>();
        if (meshRenderer == null)
            meshRenderer = GetComponentInChildren<MeshRenderer>();
    }

    public void OnSpawned(Vector3 position, Quaternion rotation)
    {
        transform.SetPositionAndRotation(position, rotation);
        if (trailRenderer != null)
            trailRenderer.Clear();
        if (meshRenderer != null)
            meshRenderer.enabled = true;
    }

    public void OnDespawned()
    {
        if (trailRenderer != null)
            trailRenderer.Clear();
    }

    public void UpdatePose(Vector3 position, Quaternion rotation)
    {
        transform.SetPositionAndRotation(position, rotation);
    }
}
