using UnityEngine;

/// <summary>
/// Reusable pooled wrapper for temporary effects such as muzzle flashes and shell casings.
/// </summary>
public class PooledEffect : MonoBehaviour
{
    private ObjectPool<PooledEffect> ownerPool;
    private ParticleSystem[] particleSystems;
    private Rigidbody cachedRigidbody;
    private Collider[] cachedColliders;
    private float returnAtTime = -1f;
    private bool isPooledEffectActive;

    public Rigidbody Rb
    {
        get
        {
            if (cachedRigidbody == null)
                cachedRigidbody = GetComponent<Rigidbody>();
            return cachedRigidbody;
        }
    }

    public void Initialize(ObjectPool<PooledEffect> pool)
    {
        ownerPool = pool;
        particleSystems = GetComponentsInChildren<ParticleSystem>(true);
        cachedRigidbody = GetComponent<Rigidbody>();
        cachedColliders = GetComponentsInChildren<Collider>(true);

        if (particleSystems != null)
        {
            for (int i = 0; i < particleSystems.Length; i++)
            {
                if (particleSystems[i] == null)
                    continue;
                ParticleSystem.MainModule main = particleSystems[i].main;
                if (main.stopAction == ParticleSystemStopAction.Destroy)
                    main.stopAction = ParticleSystemStopAction.None;
            }
        }
    }

    public void Activate(Vector3 position, Quaternion rotation, float lifetimeSeconds)
    {
        transform.SetPositionAndRotation(position, rotation);
        returnAtTime = lifetimeSeconds > 0f ? Time.time + lifetimeSeconds : -1f;
        isPooledEffectActive = true;

        if (cachedRigidbody != null)
        {
            cachedRigidbody.velocity = Vector3.zero;
            cachedRigidbody.angularVelocity = Vector3.zero;
            cachedRigidbody.Sleep();
        }

        if (particleSystems != null)
        {
            for (int i = 0; i < particleSystems.Length; i++)
            {
                if (particleSystems[i] == null)
                    continue;
                particleSystems[i].Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                particleSystems[i].Play(true);
            }
        }
    }

    public void PrepareReturn()
    {
        isPooledEffectActive = false;
        returnAtTime = -1f;

        if (cachedRigidbody != null)
        {
            cachedRigidbody.velocity = Vector3.zero;
            cachedRigidbody.angularVelocity = Vector3.zero;
        }

        if (particleSystems != null)
        {
            for (int i = 0; i < particleSystems.Length; i++)
            {
                if (particleSystems[i] != null)
                    particleSystems[i].Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
        }
    }

    private void Update()
    {
        if (!isPooledEffectActive || returnAtTime < 0f)
            return;

        if (Time.time >= returnAtTime)
        {
            isPooledEffectActive = false;
            returnAtTime = -1f;
            if (ownerPool != null)
                ownerPool.Release(this);
            else
                gameObject.SetActive(false);
        }
    }
}
