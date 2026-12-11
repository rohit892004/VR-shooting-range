using System;
using UnityEngine;

/// <summary>
/// Pure C# state machine managing Semi, Burst, and FullAuto fire-mode selection,
/// real-time shot cadence scheduling, and frame-drop catch-up capping.
/// </summary>
public struct WeaponFireStateMachine
{
    public const int MaxCatchupShotsPerFrame = 4;

    private int currentFireModeIndex;
    private bool isTriggerHeld;
    private int burstShotsRemaining;
    private double nextAllowedShotTime;
    private double reloadCompleteTime;

    public bool IsTriggerHeld => isTriggerHeld;
    public int BurstShotsRemaining => burstShotsRemaining;
    public double NextAllowedShotTime => nextAllowedShotTime;
    public double ReloadCompleteTime => reloadCompleteTime;

    public WeaponDefinition.FireMode GetCurrentMode(WeaponDefinition.FireMode[] availableModes)
    {
        if (availableModes == null || availableModes.Length == 0)
            return WeaponDefinition.FireMode.Semi;

        int idx = Mathf.Clamp(currentFireModeIndex, 0, availableModes.Length - 1);
        return availableModes[idx];
    }

    public void ClampModeIndex(WeaponDefinition.FireMode[] availableModes)
    {
        if (availableModes == null || availableModes.Length == 0)
            currentFireModeIndex = 0;
        else
            currentFireModeIndex = Mathf.Clamp(currentFireModeIndex, 0, availableModes.Length - 1);
    }

    public void ResetModeIndex()
    {
        currentFireModeIndex = 0;
    }

    public bool CycleFireMode(WeaponDefinition.FireMode[] availableModes, out WeaponDefinition.FireMode newMode)
    {
        burstShotsRemaining = 0;
        if (availableModes != null && availableModes.Length > 1)
        {
            currentFireModeIndex = (currentFireModeIndex + 1) % availableModes.Length;
            newMode = GetCurrentMode(availableModes);
            return true;
        }

        newMode = GetCurrentMode(availableModes);
        return false;
    }

    public void BeginReloadLock(double nowSeconds, float reloadDuration)
    {
        reloadCompleteTime = nowSeconds + Mathf.Max(0f, reloadDuration);
    }

    public void ClearForRackOrMagRemoved()
    {
        burstShotsRemaining = 0;
        nextAllowedShotTime = 0;
    }

    public void ResetAll()
    {
        isTriggerHeld = false;
        burstShotsRemaining = 0;
        nextAllowedShotTime = 0;
        reloadCompleteTime = 0;
    }

    /// <summary>
    /// Updates trigger edge state and invokes tryFireShot() for every shot due at nowSeconds.
    /// Returns true if a trigger press was blocked by jam/empty state (for dry-fire audio feedback).
    /// </summary>
    public bool UpdateTriggerAndProcess(
        bool newTriggerHeld,
        double nowSeconds,
        WeaponDefinition.FireMode mode,
        double shotIntervalSeconds,
        int burstCount,
        bool canFire,
        Func<bool> tryFireShot)
    {
        bool dryFireBlocked = false;

        if (newTriggerHeld && !isTriggerHeld)
        {
            isTriggerHeld = true;
            if (nowSeconds >= reloadCompleteTime)
            {
                if (!canFire)
                {
                    dryFireBlocked = true;
                }
                else
                {
                    switch (mode)
                    {
                        case WeaponDefinition.FireMode.Semi:
                            if (nowSeconds >= nextAllowedShotTime && tryFireShot != null && tryFireShot())
                                nextAllowedShotTime = nowSeconds + shotIntervalSeconds;
                            break;

                        case WeaponDefinition.FireMode.Burst:
                            if (burstShotsRemaining <= 0 && nowSeconds >= nextAllowedShotTime)
                            {
                                burstShotsRemaining = Mathf.Max(1, burstCount);
                                nextAllowedShotTime = nowSeconds;
                            }
                            break;

                        case WeaponDefinition.FireMode.FullAuto:
                            if (nextAllowedShotTime < nowSeconds)
                                nextAllowedShotTime = nowSeconds;
                            break;
                    }
                }
            }
        }
        else if (!newTriggerHeld && isTriggerHeld)
        {
            isTriggerHeld = false;
        }

        ProcessPendingShots(nowSeconds, mode, shotIntervalSeconds, tryFireShot);
        return dryFireBlocked;
    }

    /// <summary>
    /// Advances queued Burst / FullAuto shots for the current timestamp using real-time intervals
    /// and a per-step catch-up limit of MaxCatchupShotsPerFrame.
    /// </summary>
    public void ProcessPendingShots(
        double nowSeconds,
        WeaponDefinition.FireMode mode,
        double shotIntervalSeconds,
        Func<bool> tryFireShot)
    {
        if (mode == WeaponDefinition.FireMode.Semi || nowSeconds < reloadCompleteTime || tryFireShot == null)
            return;

        double interval = Math.Max(0.0001, shotIntervalSeconds);
        int shotsThisStep = 0;

        if (mode == WeaponDefinition.FireMode.Burst)
        {
            while (burstShotsRemaining > 0 && nowSeconds >= nextAllowedShotTime && shotsThisStep < MaxCatchupShotsPerFrame)
            {
                nextAllowedShotTime += interval;
                burstShotsRemaining--;
                shotsThisStep++;

                if (!tryFireShot())
                {
                    burstShotsRemaining = 0;
                    break;
                }
            }
        }
        else if (mode == WeaponDefinition.FireMode.FullAuto)
        {
            while (isTriggerHeld && nowSeconds >= nextAllowedShotTime && shotsThisStep < MaxCatchupShotsPerFrame)
            {
                nextAllowedShotTime += interval;
                shotsThisStep++;

                if (!tryFireShot())
                    break;
            }
        }
    }
}
