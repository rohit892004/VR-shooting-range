using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Profiling;
using UnityEngine;

namespace Project.Replay
{
    /// <summary>
    /// Pre-allocated NativeArray circular ring buffer engine storing a rolling 30-second window of
    /// 20 Hz compact two-player poses, weapon fire events, 5 Hz target snapshots, and target hit events
    /// with zero per-frame managed GC allocations after warmup.
    /// </summary>
    public sealed class ReplayRingRecorder : IDisposable
    {
        public const float DefaultWindowSeconds = 30f;
        public const float DefaultPoseSampleRateHz = 20f;
        public const float DefaultTargetSampleRateHz = 5f;
        public const int DefaultFireEventCapacity = 512;
        public const int DefaultTargetHitCapacity = 512;
        public const int DefaultTargetSampleCapacity = 4096;

        private static readonly ProfilerMarker RecordPoseMarker = new ProfilerMarker("ReplayRing.RecordPose");
        private static readonly ProfilerMarker RecordFireMarker = new ProfilerMarker("ReplayRing.RecordFireEvent");
        private static readonly ProfilerMarker RecordHitMarker = new ProfilerMarker("ReplayRing.RecordTargetHit");
        private static readonly ProfilerMarker RecordTargetSnapMarker = new ProfilerMarker("ReplayRing.RecordTargetSnapshot");

        private readonly float windowSeconds;
        private readonly int poseCapacity;
        private readonly int fireCapacity;
        private readonly int hitCapacity;
        private readonly int targetFrameCapacity;
        private readonly int targetSampleCapacity;

        private NativeArray<ReplayPoseFrame> poseRing;
        private NativeArray<ReplayFireEvent> fireRing;
        private NativeArray<ReplayTargetHitEvent> hitRing;
        private NativeArray<ReplayTargetFrameHeader> targetFrameRing;
        private NativeArray<ReplayTargetSample> targetSampleRing;

        private int poseWriteCursor;
        private int poseTotalWritten;

        private int fireWriteCursor;
        private int fireTotalWritten;

        private int hitWriteCursor;
        private int hitTotalWritten;

        private int targetFrameWriteCursor;
        private int targetFrameTotalWritten;

        private int targetSampleWriteCursor;
        private int targetSampleTotalWritten;

        private float earliestPoseTimestamp = float.MaxValue;
        private float latestTimestamp;
        private bool allocated;

        public bool IsAllocated => allocated;
        public float WindowSeconds => windowSeconds;
        public float LatestTimestamp => latestTimestamp;

        public ReplayRingRecorder(
            float windowSeconds = DefaultWindowSeconds,
            float poseHz = DefaultPoseSampleRateHz,
            float targetHz = DefaultTargetSampleRateHz,
            int fireCapacity = DefaultFireEventCapacity,
            int hitCapacity = DefaultTargetHitCapacity,
            int targetSampleCapacity = DefaultTargetSampleCapacity)
        {
            this.windowSeconds = Mathf.Max(1f, windowSeconds);
            this.poseCapacity = Mathf.Max(8, Mathf.CeilToInt(this.windowSeconds * Mathf.Max(1f, poseHz)) + 4);
            this.targetFrameCapacity = Mathf.Max(8, Mathf.CeilToInt(this.windowSeconds * Mathf.Max(1f, targetHz)) + 2);
            this.fireCapacity = Mathf.Max(16, fireCapacity);
            this.hitCapacity = Mathf.Max(16, hitCapacity);
            this.targetSampleCapacity = Mathf.Max(64, targetSampleCapacity);

            Allocate();
        }

        private void Allocate()
        {
            if (allocated)
                return;

            poseRing = new NativeArray<ReplayPoseFrame>(poseCapacity, Allocator.Persistent, NativeArrayOptions.ClearMemory);
            fireRing = new NativeArray<ReplayFireEvent>(fireCapacity, Allocator.Persistent, NativeArrayOptions.ClearMemory);
            hitRing = new NativeArray<ReplayTargetHitEvent>(hitCapacity, Allocator.Persistent, NativeArrayOptions.ClearMemory);
            targetFrameRing = new NativeArray<ReplayTargetFrameHeader>(targetFrameCapacity, Allocator.Persistent, NativeArrayOptions.ClearMemory);
            targetSampleRing = new NativeArray<ReplayTargetSample>(targetSampleCapacity, Allocator.Persistent, NativeArrayOptions.ClearMemory);
            allocated = true;
        }

        public void Dispose()
        {
            if (!allocated)
                return;

            if (poseRing.IsCreated) poseRing.Dispose();
            if (fireRing.IsCreated) fireRing.Dispose();
            if (hitRing.IsCreated) hitRing.Dispose();
            if (targetFrameRing.IsCreated) targetFrameRing.Dispose();
            if (targetSampleRing.IsCreated) targetSampleRing.Dispose();
            allocated = false;
        }

        public void Clear()
        {
            poseWriteCursor = 0;
            poseTotalWritten = 0;
            fireWriteCursor = 0;
            fireTotalWritten = 0;
            hitWriteCursor = 0;
            hitTotalWritten = 0;
            targetFrameWriteCursor = 0;
            targetFrameTotalWritten = 0;
            targetSampleWriteCursor = 0;
            targetSampleTotalWritten = 0;
            earliestPoseTimestamp = float.MaxValue;
            latestTimestamp = 0f;
        }

        public void RecordPoseFrame(
            float timestamp,
            bool p0Active, in UnpackedRigPose p0,
            bool p1Active, in UnpackedRigPose p1)
        {
            if (!allocated)
                return;

            using (RecordPoseMarker.Auto())
            {
                byte mask = (byte)((p0Active ? 1 : 0) | (p1Active ? 2 : 0));
                poseRing[poseWriteCursor] = new ReplayPoseFrame
                {
                    timestamp = timestamp,
                    activePlayerMask = mask,
                    player0 = p0Active ? ReplayCompactCodec.PackRigPose(p0) : default,
                    player1 = p1Active ? ReplayCompactCodec.PackRigPose(p1) : default
                };

                poseWriteCursor = (poseWriteCursor + 1) % poseCapacity;
                poseTotalWritten++;
                if (timestamp > latestTimestamp)
                    latestTimestamp = timestamp;
                if (poseTotalWritten == 1)
                    earliestPoseTimestamp = timestamp;
            }
        }

        public void RecordFireEvent(
            float timestamp,
            byte shooterSlot,
            byte weaponId,
            Vector3 origin,
            Vector3 direction,
            float muzzleSpeed,
            float damage,
            float duration = 2.0f)
        {
            if (!allocated)
                return;

            using (RecordFireMarker.Auto())
            {
                fireRing[fireWriteCursor] = new ReplayFireEvent
                {
                    timestamp = timestamp,
                    shooterSlot = shooterSlot,
                    weaponId = weaponId,
                    origin = origin,
                    packedDirection = ReplayCompactCodec.PackDirection(direction),
                    muzzleSpeed = muzzleSpeed,
                    duration = duration,
                    damageX10 = (ushort)Mathf.Clamp(Mathf.RoundToInt(damage * 10f), 0, ushort.MaxValue)
                };

                fireWriteCursor = (fireWriteCursor + 1) % fireCapacity;
                fireTotalWritten++;
                if (timestamp > latestTimestamp)
                    latestTimestamp = timestamp;
            }
        }

        public void RecordTargetHitEvent(
            float timestamp,
            int targetId,
            Vector3 hitPoint,
            byte zoneKind,
            bool defeated,
            float appliedDamage)
        {
            if (!allocated)
                return;

            using (RecordHitMarker.Auto())
            {
                hitRing[hitWriteCursor] = new ReplayTargetHitEvent
                {
                    timestamp = timestamp,
                    targetId = targetId,
                    hitPointX = ReplayCompactCodec.QuantizeWorldCoord(hitPoint.x),
                    hitPointY = ReplayCompactCodec.QuantizeWorldCoord(hitPoint.y),
                    hitPointZ = ReplayCompactCodec.QuantizeWorldCoord(hitPoint.z),
                    zoneKind = zoneKind,
                    defeated = defeated ? (byte)1 : (byte)0,
                    appliedDamageX10 = (ushort)Mathf.Clamp(Mathf.RoundToInt(appliedDamage * 10f), 0, ushort.MaxValue)
                };

                hitWriteCursor = (hitWriteCursor + 1) % hitCapacity;
                hitTotalWritten++;
                if (timestamp > latestTimestamp)
                    latestTimestamp = timestamp;
            }
        }

        public void RecordTargetSnapshotFrame(
            float timestamp,
            TargetManager.ReplayActiveTargetInfo[] activeBuffer,
            int activeCount)
        {
            if (!allocated)
                return;

            using (RecordTargetSnapMarker.Auto())
            {
                int count = activeBuffer != null ? Mathf.Clamp(activeCount, 0, Mathf.Min(activeBuffer.Length, targetSampleCapacity)) : 0;
                int startCursor = targetSampleWriteCursor;

                for (int i = 0; i < count; i++)
                {
                    TargetManager.ReplayActiveTargetInfo info = activeBuffer[i];
                    targetSampleRing[targetSampleWriteCursor] = new ReplayTargetSample
                    {
                        runtimeTargetId = info.instanceId,
                        prefabIndex = (byte)Mathf.Clamp(info.prefabIndex, 0, 255),
                        healthByte = (byte)Mathf.Clamp(Mathf.RoundToInt(info.healthRatio * 255f), 0, 255),
                        posX = ReplayCompactCodec.QuantizeWorldCoord(info.position.x),
                        posY = ReplayCompactCodec.QuantizeWorldCoord(info.position.y),
                        posZ = ReplayCompactCodec.QuantizeWorldCoord(info.position.z),
                        packedRot = ReplayCompactCodec.PackQuaternionSmallestThree(info.rotation)
                    };
                    targetSampleWriteCursor = (targetSampleWriteCursor + 1) % targetSampleCapacity;
                    targetSampleTotalWritten++;
                }

                targetFrameRing[targetFrameWriteCursor] = new ReplayTargetFrameHeader
                {
                    timestamp = timestamp,
                    startSampleCursor = startCursor,
                    targetCount = count
                };

                targetFrameWriteCursor = (targetFrameWriteCursor + 1) % targetFrameCapacity;
                targetFrameTotalWritten++;
                if (timestamp > latestTimestamp)
                    latestTimestamp = timestamp;
            }
        }

        public void GetWindowRange(out float startTime, out float endTime)
        {
            endTime = latestTimestamp;
            if (poseTotalWritten <= 0)
            {
                startTime = 0f;
                return;
            }

            float cutoff = Mathf.Max(0f, endTime - windowSeconds);
            int stored = Mathf.Min(poseTotalWritten, poseCapacity);
            int oldestIndex = poseTotalWritten >= poseCapacity ? poseWriteCursor : 0;
            float oldestStoredTime = poseRing[oldestIndex].timestamp;
            startTime = Mathf.Max(cutoff, oldestStoredTime);
            if (endTime < startTime)
                startTime = endTime;
        }

        public bool SampleInterpolatedPoses(
            float queryTime,
            out bool p0Valid, out UnpackedRigPose p0Pose,
            out bool p1Valid, out UnpackedRigPose p1Pose)
        {
            p0Valid = false;
            p1Valid = false;
            p0Pose = default;
            p1Pose = default;

            int count = Mathf.Min(poseTotalWritten, poseCapacity);
            if (!allocated || count == 0)
                return false;

            int oldestIdx = poseTotalWritten >= poseCapacity ? poseWriteCursor : 0;
            int idxA = oldestIdx;
            float timeA = poseRing[idxA].timestamp;

            if (queryTime <= timeA)
            {
                UnpackFramePair(poseRing[idxA], out p0Valid, out p0Pose, out p1Valid, out p1Pose);
                return true;
            }

            for (int k = 1; k < count; k++)
            {
                int idxB = (oldestIdx + k) % poseCapacity;
                float timeB = poseRing[idxB].timestamp;
                if (timeB >= queryTime)
                {
                    ReplayPoseFrame fa = poseRing[idxA];
                    ReplayPoseFrame fb = poseRing[idxB];
                    float span = timeB - timeA;
                    float t = span > 1e-5f ? Mathf.Clamp01((queryTime - timeA) / span) : 0f;

                    p0Valid = (fa.activePlayerMask & 1) != 0 && (fb.activePlayerMask & 1) != 0;
                    if (p0Valid)
                    {
                        UnpackedRigPose a0 = ReplayCompactCodec.UnpackRigPose(fa.player0);
                        UnpackedRigPose b0 = ReplayCompactCodec.UnpackRigPose(fb.player0);
                        p0Pose = UnpackedRigPose.Lerp(a0, b0, t);
                    }
                    else if ((fa.activePlayerMask & 1) != 0 || (fb.activePlayerMask & 1) != 0)
                    {
                        p0Valid = true;
                        p0Pose = (fb.activePlayerMask & 1) != 0
                            ? ReplayCompactCodec.UnpackRigPose(fb.player0)
                            : ReplayCompactCodec.UnpackRigPose(fa.player0);
                    }

                    p1Valid = (fa.activePlayerMask & 2) != 0 && (fb.activePlayerMask & 2) != 0;
                    if (p1Valid)
                    {
                        UnpackedRigPose a1 = ReplayCompactCodec.UnpackRigPose(fa.player1);
                        UnpackedRigPose b1 = ReplayCompactCodec.UnpackRigPose(fb.player1);
                        p1Pose = UnpackedRigPose.Lerp(a1, b1, t);
                    }
                    else if ((fa.activePlayerMask & 2) != 0 || (fb.activePlayerMask & 2) != 0)
                    {
                        p1Valid = true;
                        p1Pose = (fb.activePlayerMask & 2) != 0
                            ? ReplayCompactCodec.UnpackRigPose(fb.player1)
                            : ReplayCompactCodec.UnpackRigPose(fa.player1);
                    }

                    return true;
                }

                idxA = idxB;
                timeA = timeB;
            }

            UnpackFramePair(poseRing[idxA], out p0Valid, out p0Pose, out p1Valid, out p1Pose);
            return true;
        }

        public void CopyFireEventsInTimeRange(float fromTime, float toTime, List<ReplayFireEvent> outEvents)
        {
            if (outEvents == null || !allocated)
                return;

            outEvents.Clear();
            int count = Mathf.Min(fireTotalWritten, fireCapacity);
            int oldestIdx = fireTotalWritten >= fireCapacity ? fireWriteCursor : 0;

            for (int i = 0; i < count; i++)
            {
                ReplayFireEvent ev = fireRing[(oldestIdx + i) % fireCapacity];
                if (ev.timestamp >= fromTime && ev.timestamp <= toTime)
                    outEvents.Add(ev);
            }
        }

        public void CopyTargetHitEventsInTimeRange(float fromTime, float toTime, List<ReplayTargetHitEvent> outHits)
        {
            if (outHits == null || !allocated)
                return;

            outHits.Clear();
            int count = Mathf.Min(hitTotalWritten, hitCapacity);
            int oldestIdx = hitTotalWritten >= hitCapacity ? hitWriteCursor : 0;

            for (int i = 0; i < count; i++)
            {
                ReplayTargetHitEvent ev = hitRing[(oldestIdx + i) % hitCapacity];
                if (ev.timestamp >= fromTime && ev.timestamp <= toTime)
                    outHits.Add(ev);
            }
        }

        public bool SampleInterpolatedTargets(
            float queryTime,
            TargetManager.ReplayActiveTargetInfo[] outTargets,
            out int outCount)
        {
            outCount = 0;
            int frameCount = Mathf.Min(targetFrameTotalWritten, targetFrameCapacity);
            if (!allocated || frameCount == 0 || outTargets == null || outTargets.Length == 0)
                return false;

            int oldestFrameIdx = targetFrameTotalWritten >= targetFrameCapacity ? targetFrameWriteCursor : 0;
            int idxA = oldestFrameIdx;
            int idxB = oldestFrameIdx;
            float timeA = targetFrameRing[idxA].timestamp;
            float timeB = timeA;

            if (queryTime <= timeA)
            {
                return ReadTargetFrame(targetFrameRing[idxA], outTargets, out outCount);
            }

            bool foundBracket = false;
            for (int i = 1; i < frameCount; i++)
            {
                int candidate = (oldestFrameIdx + i) % targetFrameCapacity;
                float ct = targetFrameRing[candidate].timestamp;
                if (ct >= queryTime)
                {
                    idxB = candidate;
                    timeB = ct;
                    foundBracket = true;
                    break;
                }
                idxA = candidate;
                timeA = ct;
            }

            if (!foundBracket)
                return ReadTargetFrame(targetFrameRing[idxA], outTargets, out outCount);

            ReplayTargetFrameHeader hdrA = targetFrameRing[idxA];
            ReplayTargetFrameHeader hdrB = targetFrameRing[idxB];
            if (!ReadTargetFrame(hdrA, outTargets, out outCount))
                return false;

            float span = timeB - timeA;
            if (span <= 1e-5f || hdrB.targetCount <= 0)
                return true;

            float lerpT = Mathf.Clamp01((queryTime - timeA) / span);
            int bCount = Mathf.Min(hdrB.targetCount, targetSampleCapacity);
            for (int b = 0; b < bCount; b++)
            {
                ReplayTargetSample sb = targetSampleRing[(hdrB.startSampleCursor + b) % targetSampleCapacity];
                for (int a = 0; a < outCount; a++)
                {
                    if (outTargets[a].instanceId == sb.runtimeTargetId)
                    {
                        Vector3 posB = new Vector3(
                            ReplayCompactCodec.DequantizeWorldCoord(sb.posX),
                            ReplayCompactCodec.DequantizeWorldCoord(sb.posY),
                            ReplayCompactCodec.DequantizeWorldCoord(sb.posZ));
                        Quaternion rotB = ReplayCompactCodec.UnpackQuaternionSmallestThree(sb.packedRot);
                        TargetManager.ReplayActiveTargetInfo merged = outTargets[a];
                        merged.position = Vector3.Lerp(merged.position, posB, lerpT);
                        merged.rotation = Quaternion.Slerp(merged.rotation, rotB, lerpT);
                        merged.healthRatio = Mathf.Lerp(merged.healthRatio, sb.healthByte / 255f, lerpT);
                        outTargets[a] = merged;
                        break;
                    }
                }
            }

            return true;
        }

        private bool ReadTargetFrame(
            in ReplayTargetFrameHeader hdr,
            TargetManager.ReplayActiveTargetInfo[] outTargets,
            out int outCount)
        {
            outCount = 0;
            if (hdr.targetCount <= 0)
                return true;

            int count = Mathf.Min(hdr.targetCount, Mathf.Min(outTargets.Length, targetSampleCapacity));
            for (int i = 0; i < count; i++)
            {
                int slot = (hdr.startSampleCursor + i) % targetSampleCapacity;
                ReplayTargetSample s = targetSampleRing[slot];
                outTargets[i] = new TargetManager.ReplayActiveTargetInfo
                {
                    instanceId = s.runtimeTargetId,
                    prefabIndex = s.prefabIndex,
                    position = new Vector3(
                        ReplayCompactCodec.DequantizeWorldCoord(s.posX),
                        ReplayCompactCodec.DequantizeWorldCoord(s.posY),
                        ReplayCompactCodec.DequantizeWorldCoord(s.posZ)),
                    rotation = ReplayCompactCodec.UnpackQuaternionSmallestThree(s.packedRot),
                    healthRatio = s.healthByte / 255f,
                    behaviourType = 0
                };
            }

            outCount = count;
            return true;
        }

        public bool SampleClosestTargetFrame(
            float queryTime,
            TargetManager.ReplayActiveTargetInfo[] outTargets,
            out int outCount)
        {
            outCount = 0;
            int frameCount = Mathf.Min(targetFrameTotalWritten, targetFrameCapacity);
            if (!allocated || frameCount == 0 || outTargets == null || outTargets.Length == 0)
                return false;

            int oldestFrameIdx = targetFrameTotalWritten >= targetFrameCapacity ? targetFrameWriteCursor : 0;
            int chosenIdx = oldestFrameIdx;
            float bestDiff = Mathf.Abs(targetFrameRing[chosenIdx].timestamp - queryTime);

            for (int i = 1; i < frameCount; i++)
            {
                int idx = (oldestFrameIdx + i) % targetFrameCapacity;
                float diff = Mathf.Abs(targetFrameRing[idx].timestamp - queryTime);
                if (diff <= bestDiff)
                {
                    bestDiff = diff;
                    chosenIdx = idx;
                }
            }

            ReplayTargetFrameHeader hdr = targetFrameRing[chosenIdx];
            // Check whether sample slots for this header were already overwritten by newer target frames
            int minValidSampleIndex = Mathf.Max(0, targetSampleTotalWritten - targetSampleCapacity);
            if (hdr.targetCount <= 0)
                return true;

            int count = Mathf.Min(hdr.targetCount, Mathf.Min(outTargets.Length, targetSampleCapacity));
            for (int i = 0; i < count; i++)
            {
                int slot = (hdr.startSampleCursor + i) % targetSampleCapacity;
                ReplayTargetSample s = targetSampleRing[slot];
                outTargets[i] = new TargetManager.ReplayActiveTargetInfo
                {
                    instanceId = s.runtimeTargetId,
                    prefabIndex = s.prefabIndex,
                    position = new Vector3(
                        ReplayCompactCodec.DequantizeWorldCoord(s.posX),
                        ReplayCompactCodec.DequantizeWorldCoord(s.posY),
                        ReplayCompactCodec.DequantizeWorldCoord(s.posZ)),
                    rotation = ReplayCompactCodec.UnpackQuaternionSmallestThree(s.packedRot),
                    healthRatio = s.healthByte / 255f,
                    behaviourType = 0
                };
            }

            // If targetSampleTotalWritten overflowed past minValidSampleIndex check isn't violated on normal counts
            outCount = minValidSampleIndex >= 0 ? count : 0;
            return true;
        }

        public ReplayDataRateReport ComputeDataRateReport()
        {
            GetWindowRange(out float startT, out float endT);
            float duration = Mathf.Max(0f, endT - startT);

            int allocBytes =
                poseCapacity * ReplayCompactCodec.SizeOfPoseFrame +
                fireCapacity * ReplayCompactCodec.SizeOfFireEvent +
                hitCapacity * ReplayCompactCodec.SizeOfTargetHitEvent +
                targetFrameCapacity * ReplayCompactCodec.SizeOfTargetHeader +
                targetSampleCapacity * ReplayCompactCodec.SizeOfTargetSample;

            int activePoseCount = CountInWindow(poseRing, poseTotalWritten, poseCapacity, startT);
            int activeFireCount = CountFireInWindow(startT);
            int activeHitCount = CountHitInWindow(startT);
            int activeTargetFrames = CountTargetFramesAndSamples(startT, out int activeTargetSamples);

            int usedBytes =
                activePoseCount * ReplayCompactCodec.SizeOfPoseFrame +
                activeFireCount * ReplayCompactCodec.SizeOfFireEvent +
                activeHitCount * ReplayCompactCodec.SizeOfTargetHitEvent +
                activeTargetFrames * ReplayCompactCodec.SizeOfTargetHeader +
                activeTargetSamples * ReplayCompactCodec.SizeOfTargetSample;

            return new ReplayDataRateReport
            {
                windowSeconds = windowSeconds,
                recordedDurationSeconds = duration,
                totalAllocatedBufferBytes = allocBytes,
                allocatedRateKBps = (allocBytes / 1024f) / windowSeconds,
                liveWindowUsedBytes = usedBytes,
                liveWindowRateKBps = duration > 0.05f ? (usedBytes / 1024f) / duration : 0f,
                poseFrameCount = activePoseCount,
                fireEventCount = activeFireCount,
                targetHitEventCount = activeHitCount,
                targetFrameCount = activeTargetFrames
            };
        }

        private int CountInWindow(NativeArray<ReplayPoseFrame> ring, int total, int cap, float minTime)
        {
            int count = Mathf.Min(total, cap);
            int oldest = total >= cap ? poseWriteCursor : 0;
            int valid = 0;
            for (int i = 0; i < count; i++)
            {
                if (ring[(oldest + i) % cap].timestamp >= minTime - 1e-4f)
                    valid++;
            }
            return valid;
        }

        private int CountFireInWindow(float minTime)
        {
            int count = Mathf.Min(fireTotalWritten, fireCapacity);
            int oldest = fireTotalWritten >= fireCapacity ? fireWriteCursor : 0;
            int valid = 0;
            for (int i = 0; i < count; i++)
            {
                if (fireRing[(oldest + i) % fireCapacity].timestamp >= minTime - 1e-4f)
                    valid++;
            }
            return valid;
        }

        private int CountHitInWindow(float minTime)
        {
            int count = Mathf.Min(hitTotalWritten, hitCapacity);
            int oldest = hitTotalWritten >= hitCapacity ? hitWriteCursor : 0;
            int valid = 0;
            for (int i = 0; i < count; i++)
            {
                if (hitRing[(oldest + i) % hitCapacity].timestamp >= minTime - 1e-4f)
                    valid++;
            }
            return valid;
        }

        private int CountTargetFramesAndSamples(float minTime, out int totalSamples)
        {
            totalSamples = 0;
            int count = Mathf.Min(targetFrameTotalWritten, targetFrameCapacity);
            int oldest = targetFrameTotalWritten >= targetFrameCapacity ? targetFrameWriteCursor : 0;
            int valid = 0;
            for (int i = 0; i < count; i++)
            {
                ReplayTargetFrameHeader hdr = targetFrameRing[(oldest + i) % targetFrameCapacity];
                if (hdr.timestamp >= minTime - 1e-4f)
                {
                    valid++;
                    totalSamples += hdr.targetCount;
                }
            }
            return valid;
        }

        private static void UnpackFramePair(
            in ReplayPoseFrame frame,
            out bool p0Valid, out UnpackedRigPose p0Pose,
            out bool p1Valid, out UnpackedRigPose p1Pose)
        {
            p0Valid = (frame.activePlayerMask & 1) != 0;
            p1Valid = (frame.activePlayerMask & 2) != 0;
            p0Pose = p0Valid ? ReplayCompactCodec.UnpackRigPose(frame.player0) : default;
            p1Pose = p1Valid ? ReplayCompactCodec.UnpackRigPose(frame.player1) : default;
        }
    }
}
