using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Tests.EditMode
{
    public class BallisticsAndSurfaceTests
    {
        [Test]
        public void StepBallisticState_IntegratesGravityAndWindAccurately()
        {
            float3 pos = new float3(0f, 10f, 0f);
            float3 vel = new float3(0f, 0f, 100f);
            float3 gravity = new float3(0f, -9.81f, 0f);
            float3 wind = new float3(5f, 0f, 0f);
            float dt = 0.02f;

            for (int i = 0; i < 50; i++) // 1.0s
            {
                ProjectileSimulationManager.StepBallisticState(
                    pos, vel, gravity, wind, 0f, dt,
                    out pos, out vel);
            }

            // Expected analytical kinematics after t = 1s:
            // y = 10 - 0.5 * 9.81 * 1^2 = 5.095
            // x = 0.5 * 5 * 1^2 = 2.5
            // z = 100
            Assert.AreEqual(5.095f, pos.y, 0.01f);
            Assert.AreEqual(2.5f, pos.x, 0.01f);
            Assert.AreEqual(100f, pos.z, 0.01f);
            Assert.AreEqual(-9.81f, vel.y, 0.01f);
            Assert.AreEqual(5f, vel.x, 0.01f);
        }

        [Test]
        public void SurfaceMaterial_Wood_PenetratesThinAndStopsThick()
        {
            SurfaceMaterial.SurfaceRules wood = SurfaceMaterial.GetDefaultRules(SurfaceMaterial.SurfaceType.Wood);

            // Thin wood crate (0.25m <= 0.45m max): penetrates with 40% damage loss
            SurfaceMaterial.EvaluateImpactPure(
                in wood,
                Vector3.forward,
                Vector3.back,
                100f,
                250f,
                penetrationCount: 0,
                ricochetCount: 0,
                hasValidThickness: true,
                measuredThickness: 0.25f,
                out SurfaceMaterial.ImpactOutcome thinOutcome,
                out Vector3 thinNextVel,
                out float thinNextDmg);

            Assert.AreEqual(SurfaceMaterial.ImpactOutcome.Penetrate, thinOutcome);
            Assert.AreEqual(60f, thinNextDmg, 0.01f);
            Assert.AreEqual(250f * 0.65f, thinNextVel.magnitude, 0.01f);

            // Thick wood log (0.90m > 0.45m max): stops cleanly
            SurfaceMaterial.EvaluateImpactPure(
                in wood,
                Vector3.forward,
                Vector3.back,
                100f,
                250f,
                penetrationCount: 0,
                ricochetCount: 0,
                hasValidThickness: true,
                measuredThickness: 0.90f,
                out SurfaceMaterial.ImpactOutcome thickOutcome,
                out Vector3 thickNextVel,
                out _);

            Assert.AreEqual(SurfaceMaterial.ImpactOutcome.Stop, thickOutcome);
            Assert.AreEqual(Vector3.zero, thickNextVel);
        }

        [Test]
        public void SurfaceMaterial_Metal_RicochetsAtGrazingAngleAndStopsHeadOn()
        {
            SurfaceMaterial.SurfaceRules metal = SurfaceMaterial.GetDefaultRules(SurfaceMaterial.SurfaceType.Metal);

            // 45 deg off normal (>= 20 deg threshold) -> ricochets with 45% damage loss
            Vector3 plateNormal = new Vector3(-1f, 0f, -1f).normalized;
            SurfaceMaterial.EvaluateImpactPure(
                in metal,
                Vector3.forward,
                plateNormal,
                100f,
                250f,
                penetrationCount: 0,
                ricochetCount: 0,
                hasValidThickness: true,
                measuredThickness: 0.05f,
                out SurfaceMaterial.ImpactOutcome angledOutcome,
                out Vector3 angledNextVel,
                out float angledNextDmg);

            Assert.AreEqual(SurfaceMaterial.ImpactOutcome.Ricochet, angledOutcome);
            Assert.AreEqual(55f, angledNextDmg, 0.01f);
            Assert.Less(angledNextVel.x, -100f); // Reflected to -X

            // 0 deg head-on (< 20 deg threshold) -> stops
            SurfaceMaterial.EvaluateImpactPure(
                in metal,
                Vector3.forward,
                Vector3.back,
                100f,
                250f,
                penetrationCount: 0,
                ricochetCount: 0,
                hasValidThickness: true,
                measuredThickness: 0.05f,
                out SurfaceMaterial.ImpactOutcome headOnOutcome,
                out Vector3 headOnVel,
                out _);

            Assert.AreEqual(SurfaceMaterial.ImpactOutcome.Stop, headOnOutcome);
            Assert.AreEqual(Vector3.zero, headOnVel);
        }

        [Test]
        public void SurfaceMaterial_Glass_PenetratesSingleSidedWithSmallDamageLoss()
        {
            SurfaceMaterial.SurfaceRules glass = SurfaceMaterial.GetDefaultRules(SurfaceMaterial.SurfaceType.Glass);

            SurfaceMaterial.EvaluateImpactPure(
                in glass,
                Vector3.forward,
                Vector3.back,
                100f,
                250f,
                penetrationCount: 0,
                ricochetCount: 0,
                hasValidThickness: false,
                measuredThickness: 0f,
                out SurfaceMaterial.ImpactOutcome outcome,
                out Vector3 nextVel,
                out float nextDmg);

            Assert.AreEqual(SurfaceMaterial.ImpactOutcome.Penetrate, outcome);
            Assert.AreEqual(85f, nextDmg, 0.01f);
            Assert.AreEqual(250f * 0.90f, nextVel.magnitude, 0.01f);
        }
    }
}
