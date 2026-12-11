using Project.Core;
using UnityEngine;

/// <summary>
/// Goes on a magazine prefab and tracks current/max round capacity.
/// </summary>
public class Magazine : MonoBehaviour, IMagazine
{
    [SerializeField] private int startingBullets = 8;
    public int maxBullets = 8;

    // Current bullet count - public so weapon controllers/inspectors can read it directly.
    public int numberOfBullet;

    public int NumberOfBullets => numberOfBullet;
    public int MaxBullets => maxBullets;
    public bool IsEmpty => numberOfBullet <= 0;
    public bool HasAmmo => numberOfBullet > 0;

    private void Awake()
    {
        numberOfBullet = Mathf.Clamp(startingBullets, 0, Mathf.Max(1, maxBullets));
    }

    /// <summary>
    /// Configures magazine capacity from weapon data when desired.
    /// </summary>
    public void ConfigureCapacity(int capacity, bool refill = true)
    {
        maxBullets = Mathf.Max(1, capacity);
        startingBullets = maxBullets;
        if (refill)
            numberOfBullet = maxBullets;
        else
            numberOfBullet = Mathf.Clamp(numberOfBullet, 0, maxBullets);
    }

    /// <summary>
    /// Attempts to strip one round from the magazine. Returns true if a round was available.
    /// </summary>
    public bool TryConsumeRound()
    {
        if (numberOfBullet <= 0)
            return false;

        numberOfBullet--;
        return true;
    }
}
