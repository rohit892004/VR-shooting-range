namespace Project.Core
{
    /// <summary>
    /// Abstraction for a socketable ammunition magazine so Project.Interaction
    /// does not depend on Project.Weapons.
    /// </summary>
    public interface IMagazine
    {
        int NumberOfBullets { get; }
        int MaxBullets { get; }
        bool IsEmpty { get; }
        bool HasAmmo { get; }
        void ConfigureCapacity(int capacity, bool refill = true);
        bool TryConsumeRound();
    }
}
