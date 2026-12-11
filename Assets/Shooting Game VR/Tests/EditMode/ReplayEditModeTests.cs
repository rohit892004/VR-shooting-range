using System;
using NUnit.Framework;
using Project.Replay;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace Project.Tests.EditMode
{
    public class ReplayEditModeTests
    {
        [Test]
        public void ReplayCompactCodec_PackedSizesAndRoundTripPrecision_AreCompactAndAccurate()
        {
            Assert.AreEqual(32, UnsafeUtility.SizeOf<ReplayCompactRigPose>());
            Assert.AreEqual(69, UnsafeUtility.SizeOf<ReplayPoseFrame>());
            Assert.LessOrEqual(UnsafeUtility.SizeOf<ReplayFireEvent>(), 44);
            Assert.LessOrEqual(UnsafeUtility.SizeOf<ReplayTargetSample>(), 16);

            UnpackedRigPose src = new UnpackedRigPose
            {
                headPosition = new Vector3(1.245f, 1.682f, -2.411f),
                headRotation = Quaternion.Euler(14f, -35f, 6f),
                leftHandPosition = new Vector3(0.955f, 1.184f, -2.015f),
                leftHandRotation = Quaternion.Euler(-20f, 15f, 10f),
                rightHandPosition = new Vector3(1.482f, 1.293f, -1.912f),
                rightHandRotation = Quaternion.Euler(5f, 18f, -12f),
                leftGrip = 0.72f,
                rightGrip = 1.0f
            };

            ReplayCompactRigPose packed = ReplayCompactCodec.PackRigPose(src);
            UnpackedRigPose dst = ReplayCompactCodec.UnpackRigPose(packed);

            Assert.Less(Vector3.Distance(src.headPosition, dst.headPosition), 0.004f);
            Assert.Less(Vector3.Distance(src.leftHandPosition, dst.leftHandPosition), 0.005f);
            Assert.Less(Vector3.Distance(src.rightHandPosition, dst.rightHandPosition), 0.005f);
            Assert.Less(Quaternion.Angle(src.headRotation, dst.headRotation), 0.35f);
            Assert.Less(Quaternion.Angle(src.leftHandRotation, dst.leftHandRotation), 0.35f);
            Assert.Less(Quaternion.Angle(src.rightHandRotation, dst.rightHandRotation), 0.35f);
            Assert.AreEqual(src.leftGrip, dst.leftGrip, 0.01f);
            Assert.AreEqual(src.rightGrip, dst.rightGrip, 0.01f);
        }

        [Test]
        public void ReplayRingRecorder_Rolling30sWindow_DiscardsOldSamplesZeroGcAndReportsKBps()
        {
            using ReplayRingRecorder ring = new ReplayRingRecorder(windowSeconds: 30f, poseHz: 20f, targetHz: 5f);

            TargetManager.ReplayActiveTargetInfo[] targets = new TargetManager.ReplayActiveTargetInfo[3];

            // Record 35 seconds at 20 Hz poses + 5 Hz targets + periodic shots/hits
            for (int tick = 0; tick <= 700; tick++)
            {
                float t = tick * 0.05f;
                UnpackedRigPose p0 = new UnpackedRigPose
                {
                    headPosition = new Vector3(t * 0.1f, 1.65f, 0f),
                    headRotation = Quaternion.Euler(0f, t * 2f, 0f),
                    leftHandPosition = new Vector3(t * 0.1f - 0.2f, 1.2f, 0.3f),
                    leftHandRotation = Quaternion.identity,
                    rightHandPosition = new Vector3(t * 0.1f + 0.2f, 1.25f, 0.35f),
                    rightHandRotation = Quaternion.identity,
                    leftGrip = 0f,
                    rightGrip = 1f
                };
                UnpackedRigPose p1 = p0;
                p1.headPosition += Vector3.right * 1.1f;

                ring.RecordPoseFrame(t, true, p0, true, p1);

                if (tick % 4 == 0)
                {
                    for (int ti = 0; ti < 3; ti++)
                    {
                        targets[ti] = new TargetManager.ReplayActiveTargetInfo
                        {
                            instanceId = 100 + ti,
                            prefabIndex = ti,
                            position = new Vector3(ti - 1f + Mathf.Sin(t), 1.4f, 8f + ti),
                            rotation = Quaternion.identity,
                            healthRatio = 1f
                        };
                    }
                    ring.RecordTargetSnapshotFrame(t, targets, 3);
                }

                if (tick % 20 == 0)
                {
                    ring.RecordFireEvent(t, 0, 0, p0.rightHandPosition, Vector3.forward, 360f, 35f);
                    ring.RecordTargetHitEvent(t + 0.02f, 100, new Vector3(0f, 1.4f, 8f), 0, false, 35f);
                }
            }

            // Steady-state zero-GC verification after warmup
            long gcBefore = GC.GetAllocatedBytesForCurrentThread();
            UnpackedRigPose gcPose = new UnpackedRigPose { headPosition = Vector3.up, headRotation = Quaternion.identity, leftHandRotation = Quaternion.identity, rightHandRotation = Quaternion.identity };
            ring.RecordPoseFrame(35.05f, true, gcPose, false, default);
            ring.RecordTargetSnapshotFrame(35.05f, targets, 3);
            ring.RecordFireEvent(35.05f, 0, 0, Vector3.zero, Vector3.forward, 360f, 35f);
            ring.RecordTargetHitEvent(35.06f, 100, Vector3.forward * 8f, 0, false, 35f);
            long gcDelta = GC.GetAllocatedBytesForCurrentThread() - gcBefore;
            Assert.AreEqual(0, gcDelta, $"Replay recording path must allocate 0 managed bytes in steady state, got {gcDelta} B.");

            // Old entries past 30 seconds (< 5.06s) should be evicted
            ring.GetWindowRange(out float startT, out float endT);
            Assert.AreEqual(35.06f, endT, 0.02f);
            Assert.That(startT, Is.InRange(4.8f, 5.4f), $"30s window start should discard data older than ~5s, got start={startT}");
            Assert.LessOrEqual(endT - startT, 30.2f);

            // Verify mid-tick interpolation on poses (e.g. t = 20.025s between 20.00 and 20.05)
            Assert.IsTrue(ring.SampleInterpolatedPoses(20.025f, out bool p0v, out UnpackedRigPose p0Out, out bool p1v, out UnpackedRigPose p1Out));
            Assert.IsTrue(p0v);
            Assert.IsTrue(p1v);
            Assert.AreEqual(20.025f * 0.1f, p0Out.headPosition.x, 0.02f);

            // Report exact KB/s numbers clearly in test log
            ReplayDataRateReport report = ring.ComputeDataRateReport();
            Debug.Log($"[ReplayDataRate] Window={report.windowSeconds}s, AllocBytes={report.totalAllocatedBufferBytes} B ({report.allocatedRateKBps:F2} KB/s), LiveUsedBytes={report.liveWindowUsedBytes} B ({report.liveWindowRateKBps:F2} KB/s over {report.recordedDurationSeconds:F2}s)");

            Assert.Greater(report.totalAllocatedBufferBytes, 10000);
            Assert.Less(report.allocatedRateKBps, 10f);
            Assert.Greater(report.liveWindowRateKBps, 0.5f);
        }
    }
}
