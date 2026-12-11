using NUnit.Framework;

namespace Project.Tests.EditMode
{
    public class FireModeStateMachineTests
    {
        [Test]
        public void CycleFireMode_CyclesAndWrapsAcrossAvailableModes()
        {
            WeaponDefinition.FireMode[] modes =
            {
                WeaponDefinition.FireMode.Semi,
                WeaponDefinition.FireMode.Burst,
                WeaponDefinition.FireMode.FullAuto
            };

            WeaponFireStateMachine fsm = default;
            Assert.AreEqual(WeaponDefinition.FireMode.Semi, fsm.GetCurrentMode(modes));

            Assert.IsTrue(fsm.CycleFireMode(modes, out var m1));
            Assert.AreEqual(WeaponDefinition.FireMode.Burst, m1);

            Assert.IsTrue(fsm.CycleFireMode(modes, out var m2));
            Assert.AreEqual(WeaponDefinition.FireMode.FullAuto, m2);

            Assert.IsTrue(fsm.CycleFireMode(modes, out var m3));
            Assert.AreEqual(WeaponDefinition.FireMode.Semi, m3);
        }

        [Test]
        public void SemiMode_FiresOncePerPressEdge_RespectingInterval()
        {
            WeaponFireStateMachine fsm = default;
            int shots = 0;
            double interval = 0.2;

            // Held across multiple frames: fires only 1 shot
            fsm.UpdateTriggerAndProcess(true, 1.0, WeaponDefinition.FireMode.Semi, interval, 3, true, () => { shots++; return true; });
            fsm.UpdateTriggerAndProcess(true, 1.3, WeaponDefinition.FireMode.Semi, interval, 3, true, () => { shots++; return true; });
            Assert.AreEqual(1, shots);

            // Release and re-press too early (before 1.2s wait from 1.0 -> actually 1.15 < 1.2 is blocked; wait let's test at 1.15 after release at 1.05):
            fsm.UpdateTriggerAndProcess(false, 1.05, WeaponDefinition.FireMode.Semi, interval, 3, true, () => { shots++; return true; });
            fsm.UpdateTriggerAndProcess(true, 1.15, WeaponDefinition.FireMode.Semi, interval, 3, true, () => { shots++; return true; });
            Assert.AreEqual(1, shots);

            // Release and re-press after interval elapsed
            fsm.UpdateTriggerAndProcess(false, 1.18, WeaponDefinition.FireMode.Semi, interval, 3, true, () => { shots++; return true; });
            fsm.UpdateTriggerAndProcess(true, 1.25, WeaponDefinition.FireMode.Semi, interval, 3, true, () => { shots++; return true; });
            Assert.AreEqual(2, shots);
        }

        [Test]
        public void BurstMode_FiresConfiguredBurstCountAcrossTime()
        {
            WeaponFireStateMachine fsm = default;
            int shots = 0;
            double interval = 0.05;

            // Initial trigger press queues burst of 3 -> first shot fires immediately at t = 1.00
            fsm.UpdateTriggerAndProcess(true, 1.00, WeaponDefinition.FireMode.Burst, interval, 3, true, () => { shots++; return true; });
            Assert.AreEqual(1, shots);

            // Release trigger early — remaining burst rounds still complete on schedule
            fsm.UpdateTriggerAndProcess(false, 1.06, WeaponDefinition.FireMode.Burst, interval, 3, true, () => { shots++; return true; });
            Assert.AreEqual(2, shots);

            fsm.UpdateTriggerAndProcess(false, 1.12, WeaponDefinition.FireMode.Burst, interval, 3, true, () => { shots++; return true; });
            Assert.AreEqual(3, shots);

            // Extra frames after burst finished fire nothing
            fsm.UpdateTriggerAndProcess(false, 1.50, WeaponDefinition.FireMode.Burst, interval, 3, true, () => { shots++; return true; });
            Assert.AreEqual(3, shots);
        }

        [Test]
        public void FullAutoMode_RealTimeCadenceAndCatchupCap()
        {
            WeaponFireStateMachine fsm = default;
            int shots = 0;
            double interval = 60.0 / 900.0; // 900 RPM = 15 shots/sec

            // Trigger press at t = 0
            fsm.UpdateTriggerAndProcess(true, 0.0, WeaponDefinition.FireMode.FullAuto, interval, 3, true, () => { shots++; return true; });
            Assert.AreEqual(1, shots);

            // Simulate a giant 1-second hitch: capped to MaxCatchupShotsPerFrame (4) on a single frame
            fsm.UpdateTriggerAndProcess(true, 1.0, WeaponDefinition.FireMode.FullAuto, interval, 3, true, () => { shots++; return true; });
            Assert.AreEqual(1 + WeaponFireStateMachine.MaxCatchupShotsPerFrame, shots);

            // Release stops auto fire
            fsm.UpdateTriggerAndProcess(false, 1.1, WeaponDefinition.FireMode.FullAuto, interval, 3, true, () => { shots++; return true; });
            int afterRelease = shots;
            fsm.ProcessPendingShots(2.0, WeaponDefinition.FireMode.FullAuto, interval, () => { shots++; return true; });
            Assert.AreEqual(afterRelease, shots);
        }
    }
}
