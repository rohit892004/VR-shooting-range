using System.IO;
using NUnit.Framework;
using Project.Core;
using UnityEngine;

namespace Project.Tests.EditMode
{
    public class SaveMigrationAndLocomotionTests
    {
        private string tempSavePath;

        [SetUp]
        public void SetUp()
        {
            tempSavePath = Path.Combine(Path.GetTempPath(), $"vr_save_test_{System.Guid.NewGuid():N}.json");
        }

        [TearDown]
        public void TearDown()
        {
            if (!string.IsNullOrEmpty(tempSavePath) && File.Exists(tempSavePath))
                File.Delete(tempSavePath);
        }

        [Test]
        public void SaveDataV1_LoadedWithV2Loader_MigratesCleanlyWithoutDataLoss()
        {
            // Step 1 ("before"): write a legacy V1 save file to disk
            SaveDataV1 v1 = new SaveDataV1
            {
                version = 1,
                useSnapTurn = true,
                snapAngle = 30f,
                smoothSpeed = 95f,
                comfortVignette = true,
                leftHanded = true,
                seated = true,
                highScore = 42
            };

            string v1Json = SaveSystem.SerializeV1(v1);
            File.WriteAllText(tempSavePath, v1Json);
            StringAssert.Contains("\"version\": 1", v1Json);
            StringAssert.Contains("\"useSnapTurn\": true", v1Json);

            // Step 2 ("after" V2 schema upgrade): load old V1 file -> migrates to V2 without data loss
            SaveDataV2 upgraded = SaveSystem.LoadFromFile(tempSavePath, out bool wasMigrated);
            Assert.IsTrue(wasMigrated, "Expected V1 JSON file to trigger V1 -> V2 migration.");
            Assert.AreEqual(SaveDataV2.CurrentVersion, upgraded.version);
            Assert.AreEqual(TurnMode.Snap, upgraded.turnMode);
            Assert.AreEqual(30f, upgraded.snapTurnAngleDegrees, 0.01f);
            Assert.AreEqual(95f, upgraded.smoothTurnSpeedDegreesPerSec, 0.01f);
            Assert.IsTrue(upgraded.comfortVignetteEnabled);
            Assert.AreEqual(0.7f, upgraded.comfortVignetteStrength, 0.01f);
            Assert.IsTrue(upgraded.leftHandedMode);
            Assert.IsTrue(upgraded.seatedMode);
            Assert.AreEqual(42, upgraded.scoreData.bestHits);

            // Re-loading the upgraded file should now read directly as V2 without further migration
            SaveDataV2 secondLoad = SaveSystem.LoadFromFile(tempSavePath, out bool secondMigrated);
            Assert.IsFalse(secondMigrated);
            Assert.AreEqual(2, secondLoad.version);
            Assert.AreEqual(42, secondLoad.scoreData.bestHits);
            Assert.AreEqual(TurnMode.Snap, secondLoad.turnMode);
        }

        [Test]
        public void SaveDataV2_RoundTripsAllSettingsAndNestedScoreData()
        {
            SaveDataV2 original = new SaveDataV2
            {
                version = SaveDataV2.CurrentVersion,
                turnMode = TurnMode.Smooth,
                snapTurnAngleDegrees = 60f,
                smoothTurnSpeedDegreesPerSec = 110f,
                comfortVignetteEnabled = true,
                comfortVignetteStrength = 0.85f,
                leftHandedMode = true,
                seatedMode = false,
                scoreData = new ScoreSaveData { bestHits = 128, bestDamage = 4480.5f }
            };

            SaveSystem.SaveToFile(tempSavePath, original);
            SaveDataV2 loaded = SaveSystem.LoadFromFile(tempSavePath, out bool wasMigrated);

            Assert.IsFalse(wasMigrated);
            Assert.AreEqual(2, loaded.version);
            Assert.AreEqual(TurnMode.Smooth, loaded.turnMode);
            Assert.AreEqual(60f, loaded.snapTurnAngleDegrees, 0.01f);
            Assert.AreEqual(110f, loaded.smoothTurnSpeedDegreesPerSec, 0.01f);
            Assert.IsTrue(loaded.comfortVignetteEnabled);
            Assert.AreEqual(0.85f, loaded.comfortVignetteStrength, 0.01f);
            Assert.IsTrue(loaded.leftHandedMode);
            Assert.IsFalse(loaded.seatedMode);
            Assert.AreEqual(128, loaded.scoreData.bestHits);
            Assert.AreEqual(4480.5f, loaded.scoreData.bestDamage, 0.01f);
        }
    }
}
