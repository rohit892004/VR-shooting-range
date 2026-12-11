using System;
using Unity.Netcode;
using UnityEngine;

namespace Project.Multiplayer
{
    /// <summary>
    /// Compact head + dual-hand pose payload synced over Netcode for GameObjects.
    /// </summary>
    public struct VRPlayerPoseState : INetworkSerializable, IEquatable<VRPlayerPoseState>
    {
        public Vector3 headPosition;
        public Quaternion headRotation;
        public Vector3 leftHandPosition;
        public Quaternion leftHandRotation;
        public Vector3 rightHandPosition;
        public Quaternion rightHandRotation;
        public float leftGrip;
        public float rightGrip;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref headPosition);
            serializer.SerializeValue(ref headRotation);
            serializer.SerializeValue(ref leftHandPosition);
            serializer.SerializeValue(ref leftHandRotation);
            serializer.SerializeValue(ref rightHandPosition);
            serializer.SerializeValue(ref rightHandRotation);
            serializer.SerializeValue(ref leftGrip);
            serializer.SerializeValue(ref rightGrip);
        }

        public bool Equals(VRPlayerPoseState other)
        {
            return (headPosition - other.headPosition).sqrMagnitude < 1e-6f &&
                   Quaternion.Angle(headRotation, other.headRotation) < 0.25f &&
                   (leftHandPosition - other.leftHandPosition).sqrMagnitude < 1e-6f &&
                   Quaternion.Angle(leftHandRotation, other.leftHandRotation) < 0.25f &&
                   (rightHandPosition - other.rightHandPosition).sqrMagnitude < 1e-6f &&
                   Quaternion.Angle(rightHandRotation, other.rightHandRotation) < 0.25f &&
                   Mathf.Abs(leftGrip - other.leftGrip) < 0.02f &&
                   Mathf.Abs(rightGrip - other.rightGrip) < 0.02f;
        }
    }

    /// <summary>
    /// Serializable target snapshot item sent on late-join and reconnect.
    /// </summary>
    public struct NetworkTargetSnapshotItem : INetworkSerializable
    {
        public int poolPrefabIndex;
        public Vector3 basePosition;
        public Quaternion baseRotation;
        public float phaseOffset;
        public float elapsedTime;
        public float health;
        public float maxHealth;
        public int flippedZoneMask;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref poolPrefabIndex);
            serializer.SerializeValue(ref basePosition);
            serializer.SerializeValue(ref baseRotation);
            serializer.SerializeValue(ref phaseOffset);
            serializer.SerializeValue(ref elapsedTime);
            serializer.SerializeValue(ref health);
            serializer.SerializeValue(ref maxHealth);
            serializer.SerializeValue(ref flippedZoneMask);
        }
    }

    /// <summary>
    /// Full match state payload delivered directly to a late-joining or reconnecting client.
    /// </summary>
    public struct NetworkMatchSnapshot : INetworkSerializable
    {
        public int totalHits;
        public float totalDamage;
        public int targetsDefeated;
        public double authoritativeSimTime;
        public NetworkTargetSnapshotItem[] targets;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref totalHits);
            serializer.SerializeValue(ref totalDamage);
            serializer.SerializeValue(ref targetsDefeated);
            serializer.SerializeValue(ref authoritativeSimTime);

            int count = targets != null ? targets.Length : 0;
            serializer.SerializeValue(ref count);

            if (serializer.IsReader)
                targets = count > 0 ? new NetworkTargetSnapshotItem[count] : Array.Empty<NetworkTargetSnapshotItem>();

            for (int i = 0; i < count; i++)
                serializer.SerializeValue(ref targets[i]);
        }
    }
}
