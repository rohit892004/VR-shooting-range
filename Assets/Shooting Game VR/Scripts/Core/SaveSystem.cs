using System;
using System.IO;
using UnityEngine;

namespace Project.Core
{
    public enum TurnMode
    {
        Smooth = 0,
        Snap = 1
    }

    [Serializable]
    public struct SaveVersionHeader
    {
        public int version;
    }

    /// <summary>
    /// Legacy V1 save structure (kept so existing V1 JSON save files deserialize cleanly for migration).
    /// </summary>
    [Serializable]
    public class SaveDataV1
    {
        public int version = 1;
        public bool useSnapTurn;
        public float snapAngle = 45f;
        public float smoothSpeed = 60f;
        public bool comfortVignette;
        public bool leftHanded;
        public bool seated;
        public int highScore;
    }

    [Serializable]
    public struct ScoreSaveData
    {
        public int bestHits;
        public float bestDamage;
    }

    /// <summary>
    /// Current V2 save structure: restructures highScore into ScoreSaveData, replaces useSnapTurn bool
    /// with TurnMode enum, renames comfort fields, and introduces comfortVignetteStrength.
    /// </summary>
    [Serializable]
    public class SaveDataV2
    {
        public const int CurrentVersion = 2;

        public int version = CurrentVersion;
        public TurnMode turnMode = TurnMode.Smooth;
        public float snapTurnAngleDegrees = 45f;
        public float smoothTurnSpeedDegreesPerSec = 60f;
        public bool comfortVignetteEnabled;
        public float comfortVignetteStrength = 0.7f;
        public bool leftHandedMode;
        public bool seatedMode;
        public ScoreSaveData scoreData;

        public static SaveDataV2 CreateDefault()
        {
            return new SaveDataV2
            {
                version = CurrentVersion,
                turnMode = TurnMode.Smooth,
                snapTurnAngleDegrees = 45f,
                smoothTurnSpeedDegreesPerSec = 60f,
                comfortVignetteEnabled = false,
                comfortVignetteStrength = 0.7f,
                leftHandedMode = false,
                seatedMode = false,
                scoreData = new ScoreSaveData { bestHits = 0, bestDamage = 0f }
            };
        }
    }

    /// <summary>
    /// Versioned JSON save/load utility with explicit V1 -> V2 schema migration.
    /// </summary>
    public static class SaveSystem
    {
        public const string DefaultFileName = "vr_shooting_save.json";

        public static string GetDefaultSavePath()
        {
            return Path.Combine(Application.persistentDataPath, DefaultFileName);
        }

        public static string SerializeV1(SaveDataV1 data)
        {
            if (data == null)
                data = new SaveDataV1();
            data.version = 1;
            return JsonUtility.ToJson(data, true);
        }

        public static string SerializeV2(SaveDataV2 data)
        {
            if (data == null)
                data = SaveDataV2.CreateDefault();
            data.version = SaveDataV2.CurrentVersion;
            return JsonUtility.ToJson(data, true);
        }

        public static SaveDataV2 MigrateV1ToV2(SaveDataV1 v1)
        {
            if (v1 == null)
                return SaveDataV2.CreateDefault();

            return new SaveDataV2
            {
                version = SaveDataV2.CurrentVersion,
                turnMode = v1.useSnapTurn ? TurnMode.Snap : TurnMode.Smooth,
                snapTurnAngleDegrees = v1.snapAngle > 0f ? v1.snapAngle : 45f,
                smoothTurnSpeedDegreesPerSec = v1.smoothSpeed > 0f ? v1.smoothSpeed : 60f,
                comfortVignetteEnabled = v1.comfortVignette,
                comfortVignetteStrength = 0.7f,
                leftHandedMode = v1.leftHanded,
                seatedMode = v1.seated,
                scoreData = new ScoreSaveData
                {
                    bestHits = Mathf.Max(0, v1.highScore),
                    bestDamage = 0f
                }
            };
        }

        public static SaveDataV2 LoadFromJson(string json, out bool wasMigrated)
        {
            wasMigrated = false;
            if (string.IsNullOrWhiteSpace(json))
                return SaveDataV2.CreateDefault();

            SaveVersionHeader header;
            try
            {
                header = JsonUtility.FromJson<SaveVersionHeader>(json);
            }
            catch
            {
                return SaveDataV2.CreateDefault();
            }

            if (header.version <= 1)
            {
                SaveDataV1 v1 = JsonUtility.FromJson<SaveDataV1>(json);
                wasMigrated = true;
                return MigrateV1ToV2(v1);
            }

            if (header.version == SaveDataV2.CurrentVersion)
            {
                SaveDataV2 v2 = JsonUtility.FromJson<SaveDataV2>(json);
                if (v2 == null)
                    return SaveDataV2.CreateDefault();
                if (v2.comfortVignetteStrength <= 0f)
                    v2.comfortVignetteStrength = 0.7f;
                return v2;
            }

            // Future unknown version: attempt best-effort V2 deserialization safely.
            SaveDataV2 fallback = JsonUtility.FromJson<SaveDataV2>(json);
            return fallback ?? SaveDataV2.CreateDefault();
        }

        public static void SaveToFile(string filePath, SaveDataV2 data)
        {
            if (string.IsNullOrEmpty(filePath))
                return;

            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(filePath, SerializeV2(data));
        }

        public static SaveDataV2 LoadFromFile(string filePath, out bool wasMigrated)
        {
            wasMigrated = false;
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                return SaveDataV2.CreateDefault();

            string json = File.ReadAllText(filePath);
            SaveDataV2 loaded = LoadFromJson(json, out wasMigrated);
            if (wasMigrated)
                SaveToFile(filePath, loaded);

            return loaded;
        }
    }
}
