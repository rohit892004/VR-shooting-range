using System.Runtime.InteropServices;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace Project.Replay
{
    /// <summary>
    /// Compact 32-byte quantized head + dual-hand delta rig pose for replay recording.
    /// Head is quantized to 2mm world coordinates (±65.5m); hands are stored as deltas
    /// relative to head (±4.09m at 0.125mm precision); rotations use 32-bit smallest-three encoding.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct ReplayCompactRigPose
    {
        public short headPosX;
        public short headPosY;
        public short headPosZ;

        public short leftHandDeltaX;
        public short leftHandDeltaY;
        public short leftHandDeltaZ;

        public short rightHandDeltaX;
        public short rightHandDeltaY;
        public short rightHandDeltaZ;

        public uint packedHeadRot;
        public uint packedLeftRot;
        public uint packedRightRot;

        public byte leftGripByte;
        public byte rightGripByte;
    }

    /// <summary>
    /// Compact two-player pose snapshot sampled at 20 Hz (69 bytes per frame).
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct ReplayPoseFrame
    {
        public float timestamp;
        public byte activePlayerMask; // bit 0 = local/p0 active, bit 1 = remote/p1 active
        public ReplayCompactRigPose player0;
        public ReplayCompactRigPose player1;
    }

    /// <summary>
    /// Compact weapon fire event stored in circular NativeArray buffer (40 bytes).
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct ReplayFireEvent
    {
        public float timestamp;
        public byte shooterSlot; // 0 = Local/Host, 1 = Remote
        public byte weaponId;    // 0 = Pistol, 1 = Rifle
        public Vector3 origin;
        public uint packedDirection; // Smallest-three LookRotation
        public float muzzleSpeed;
        public float duration;
        public ushort damageX10;
    }

    /// <summary>
    /// Compact target hit / state-change event (26 bytes).
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct ReplayTargetHitEvent
    {
        public float timestamp;
        public int targetId;
        public short hitPointX;
        public short hitPointY;
        public short hitPointZ;
        public byte zoneKind; // 0=Standard, 1=WeakPoint, 2=Armour
        public byte defeated;
        public ushort appliedDamageX10;
    }

    /// <summary>
    /// Header indexing a slice in the sparse 5 Hz target position snapshot ring buffer (12 bytes).
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct ReplayTargetFrameHeader
    {
        public float timestamp;
        public int startSampleCursor;
        public int targetCount;
    }

    /// <summary>
    /// Compact moving target pose sample stored at 5 Hz (16 bytes per active target).
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct ReplayTargetSample
    {
        public int runtimeTargetId;
        public byte prefabIndex;
        public byte healthByte; // 0..255 normalized HP
        public short posX;
        public short posY;
        public short posZ;
        public uint packedRot;
    }

    /// <summary>
    /// Unpacked floating-point pose returned cleanly to the ghost playback renderer.
    /// </summary>
    public struct UnpackedRigPose
    {
        public Vector3 headPosition;
        public Quaternion headRotation;
        public Vector3 leftHandPosition;
        public Quaternion leftHandRotation;
        public Vector3 rightHandPosition;
        public Quaternion rightHandRotation;
        public float leftGrip;
        public float rightGrip;

        public static UnpackedRigPose Lerp(in UnpackedRigPose a, in UnpackedRigPose b, float t)
        {
            return new UnpackedRigPose
            {
                headPosition = Vector3.Lerp(a.headPosition, b.headPosition, t),
                headRotation = Quaternion.Slerp(a.headRotation, b.headRotation, t),
                leftHandPosition = Vector3.Lerp(a.leftHandPosition, b.leftHandPosition, t),
                leftHandRotation = Quaternion.Slerp(a.leftHandRotation, b.leftHandRotation, t),
                rightHandPosition = Vector3.Lerp(a.rightHandPosition, b.rightHandPosition, t),
                rightHandRotation = Quaternion.Slerp(a.rightHandRotation, b.rightHandRotation, t),
                leftGrip = Mathf.Lerp(a.leftGrip, b.leftGrip, t),
                rightGrip = Mathf.Lerp(a.rightGrip, b.rightGrip, t)
            };
        }
    }

    public struct ReplayDataRateReport
    {
        public float windowSeconds;
        public float recordedDurationSeconds;
        public int totalAllocatedBufferBytes;
        public float allocatedRateKBps;
        public int liveWindowUsedBytes;
        public float liveWindowRateKBps;
        public int poseFrameCount;
        public int fireEventCount;
        public int targetHitEventCount;
        public int targetFrameCount;
    }

    /// <summary>
    /// Pure quantization helpers for compact replay storage (world position 2mm, hand deltas 0.125mm,
    /// smallest-three 32-bit quaternions).
    /// </summary>
    public static class ReplayCompactCodec
    {
        private const float WorldPosScale = 500f;    // 2mm resolution, ±65.53m range
        private const float InvWorldPosScale = 1f / WorldPosScale;
        private const float HandDeltaScale = 8000f;  // 0.125mm resolution, ±4.09m range from head
        private const float InvHandDeltaScale = 1f / HandDeltaScale;
        private const float SmallestThreeMax = 0.70710678f;

        public static int SizeOfPoseFrame => UnsafeUtility.SizeOf<ReplayPoseFrame>();
        public static int SizeOfFireEvent => UnsafeUtility.SizeOf<ReplayFireEvent>();
        public static int SizeOfTargetHitEvent => UnsafeUtility.SizeOf<ReplayTargetHitEvent>();
        public static int SizeOfTargetHeader => UnsafeUtility.SizeOf<ReplayTargetFrameHeader>();
        public static int SizeOfTargetSample => UnsafeUtility.SizeOf<ReplayTargetSample>();

        public static short QuantizeWorldCoord(float meters)
        {
            return (short)Mathf.Clamp(Mathf.RoundToInt(meters * WorldPosScale), short.MinValue, short.MaxValue);
        }

        public static float DequantizeWorldCoord(short raw)
        {
            return raw * InvWorldPosScale;
        }

        public static short QuantizeHandDelta(float deltaMeters)
        {
            return (short)Mathf.Clamp(Mathf.RoundToInt(deltaMeters * HandDeltaScale), short.MinValue, short.MaxValue);
        }

        public static float DequantizeHandDelta(short raw)
        {
            return raw * InvHandDeltaScale;
        }

        public static uint PackQuaternionSmallestThree(Quaternion q)
        {
            if (q.x == 0f && q.y == 0f && q.z == 0f && q.w == 0f)
                q = Quaternion.identity;
            else
                q.Normalize();

            float ax = Mathf.Abs(q.x);
            float ay = Mathf.Abs(q.y);
            float az = Mathf.Abs(q.z);
            float aw = Mathf.Abs(q.w);

            int largestIndex = 3;
            float maxVal = aw;
            if (ax > maxVal) { maxVal = ax; largestIndex = 0; }
            if (ay > maxVal) { maxVal = ay; largestIndex = 1; }
            if (az > maxVal) { largestIndex = 2; }

            float sign = 1f;
            float a = 0f, b = 0f, c = 0f;
            switch (largestIndex)
            {
                case 0:
                    sign = q.x < 0f ? -1f : 1f;
                    a = q.y * sign; b = q.z * sign; c = q.w * sign;
                    break;
                case 1:
                    sign = q.y < 0f ? -1f : 1f;
                    a = q.x * sign; b = q.z * sign; c = q.w * sign;
                    break;
                case 2:
                    sign = q.z < 0f ? -1f : 1f;
                    a = q.x * sign; b = q.y * sign; c = q.w * sign;
                    break;
                default:
                    sign = q.w < 0f ? -1f : 1f;
                    a = q.x * sign; b = q.y * sign; c = q.z * sign;
                    break;
            }

            uint qa = Quantize10Bit(a);
            uint qb = Quantize10Bit(b);
            uint qc = Quantize10Bit(c);

            return ((uint)largestIndex << 30) | (qa << 20) | (qb << 10) | qc;
        }

        public static Quaternion UnpackQuaternionSmallestThree(uint packed)
        {
            int largestIndex = (int)((packed >> 30) & 0x3u);
            float a = Dequantize10Bit((packed >> 20) & 0x3FFu);
            float b = Dequantize10Bit((packed >> 10) & 0x3FFu);
            float c = Dequantize10Bit(packed & 0x3FFu);

            float largestSq = Mathf.Max(0f, 1f - (a * a + b * b + c * c));
            float largest = Mathf.Sqrt(largestSq);

            Quaternion q;
            switch (largestIndex)
            {
                case 0: q = new Quaternion(largest, a, b, c); break;
                case 1: q = new Quaternion(a, largest, b, c); break;
                case 2: q = new Quaternion(a, b, largest, c); break;
                default: q = new Quaternion(a, b, c, largest); break;
            }
            return q.normalized;
        }

        public static uint PackDirection(Vector3 dir)
        {
            Vector3 norm = dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector3.forward;
            return PackQuaternionSmallestThree(Quaternion.LookRotation(norm, Vector3.up));
        }

        public static Vector3 UnpackDirection(uint packed)
        {
            return (UnpackQuaternionSmallestThree(packed) * Vector3.forward).normalized;
        }

        public static ReplayCompactRigPose PackRigPose(in UnpackedRigPose src)
        {
            Vector3 ld = src.leftHandPosition - src.headPosition;
            Vector3 rd = src.rightHandPosition - src.headPosition;

            return new ReplayCompactRigPose
            {
                headPosX = QuantizeWorldCoord(src.headPosition.x),
                headPosY = QuantizeWorldCoord(src.headPosition.y),
                headPosZ = QuantizeWorldCoord(src.headPosition.z),
                leftHandDeltaX = QuantizeHandDelta(ld.x),
                leftHandDeltaY = QuantizeHandDelta(ld.y),
                leftHandDeltaZ = QuantizeHandDelta(ld.z),
                rightHandDeltaX = QuantizeHandDelta(rd.x),
                rightHandDeltaY = QuantizeHandDelta(rd.y),
                rightHandDeltaZ = QuantizeHandDelta(rd.z),
                packedHeadRot = PackQuaternionSmallestThree(src.headRotation),
                packedLeftRot = PackQuaternionSmallestThree(src.leftHandRotation),
                packedRightRot = PackQuaternionSmallestThree(src.rightHandRotation),
                leftGripByte = (byte)Mathf.Clamp(Mathf.RoundToInt(src.leftGrip * 255f), 0, 255),
                rightGripByte = (byte)Mathf.Clamp(Mathf.RoundToInt(src.rightGrip * 255f), 0, 255)
            };
        }

        public static UnpackedRigPose UnpackRigPose(in ReplayCompactRigPose packed)
        {
            Vector3 head = new Vector3(
                DequantizeWorldCoord(packed.headPosX),
                DequantizeWorldCoord(packed.headPosY),
                DequantizeWorldCoord(packed.headPosZ));

            Vector3 leftDelta = new Vector3(
                DequantizeHandDelta(packed.leftHandDeltaX),
                DequantizeHandDelta(packed.leftHandDeltaY),
                DequantizeHandDelta(packed.leftHandDeltaZ));

            Vector3 rightDelta = new Vector3(
                DequantizeHandDelta(packed.rightHandDeltaX),
                DequantizeHandDelta(packed.rightHandDeltaY),
                DequantizeHandDelta(packed.rightHandDeltaZ));

            return new UnpackedRigPose
            {
                headPosition = head,
                headRotation = UnpackQuaternionSmallestThree(packed.packedHeadRot),
                leftHandPosition = head + leftDelta,
                leftHandRotation = UnpackQuaternionSmallestThree(packed.packedLeftRot),
                rightHandPosition = head + rightDelta,
                rightHandRotation = UnpackQuaternionSmallestThree(packed.packedRightRot),
                leftGrip = packed.leftGripByte / 255f,
                rightGrip = packed.rightGripByte / 255f
            };
        }

        private static uint Quantize10Bit(float value)
        {
            float normalized = Mathf.Clamp01((value + SmallestThreeMax) / (2f * SmallestThreeMax));
            return (uint)Mathf.Clamp(Mathf.RoundToInt(normalized * 1023f), 0, 1023);
        }

        private static float Dequantize10Bit(uint quantized)
        {
            float normalized = quantized / 1023f;
            return (normalized * 2f * SmallestThreeMax) - SmallestThreeMax;
        }
    }
}
