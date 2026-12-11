using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Project.Multiplayer
{
    /// <summary>
    /// Syncs VR head + left/right hand transforms across LAN clients and provides
    /// an owner-authenticated ServerRpc channel for submitting local shots to the server.
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    public class NetworkVRPoseSync : NetworkBehaviour
    {
        [Header("Sync Settings")]
        [SerializeField] private float poseSendRateHz = 45f;
        [SerializeField] private float remoteInterpolationSpeed = 24f;

        [Header("Remote Avatar References (Optional - Auto-Created if Null)")]
        [SerializeField] private Transform remoteAvatarRoot;
        [SerializeField] private Transform remoteHeadVisual;
        [SerializeField] private Transform remoteLeftHandVisual;
        [SerializeField] private Transform remoteRightHandVisual;

        public readonly NetworkVariable<VRPlayerPoseState> SyncedPose =
            new NetworkVariable<VRPlayerPoseState>(
                default,
                NetworkVariableReadPermission.Everyone,
                NetworkVariableWritePermission.Owner);

        private Transform localHead;
        private CustomHand localLeftHand;
        private CustomHand localRightHand;
        private NetworkRangeGameState gameState;

        private float nextSendTime;
        private bool hasRemoteTarget;
        private VRPlayerPoseState remoteTargetPose;
        private Material headVisorMat;
        private Material avatarBodyMat;
        private readonly List<GunController> boundGuns = new List<GunController>(4);

        public Transform RemoteHeadVisual => remoteHeadVisual;
        public Transform RemoteLeftHandVisual => remoteLeftHandVisual;
        public Transform RemoteRightHandVisual => remoteRightHandVisual;

        public static NetworkVRPoseSync LocalPlayerInstance { get; private set; }
        public static readonly List<NetworkVRPoseSync> ActiveSyncInstances = new List<NetworkVRPoseSync>(4);

        public VRPlayerPoseState LatestPose => IsOwner ? SyncedPose.Value : (hasRemoteTarget ? remoteTargetPose : SyncedPose.Value);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            LocalPlayerInstance = null;
            ActiveSyncInstances.Clear();
        }

        public void BindLocalRig(Transform head, CustomHand leftHand, CustomHand rightHand)
        {
            localHead = head;
            localLeftHand = leftHand;
            localRightHand = rightHand;
        }

        public void BindWeapon(GunController gun)
        {
            if (gun == null || boundGuns.Contains(gun))
                return;

            boundGuns.Add(gun);
            gun.PredictOnlyLocally = true;
            gun.ShotFired += OnLocalGunShotFired;
        }

        public void UnbindAllWeapons()
        {
            for (int i = 0; i < boundGuns.Count; i++)
            {
                GunController g = boundGuns[i];
                if (g == null)
                    continue;
                g.ShotFired -= OnLocalGunShotFired;
                g.PredictOnlyLocally = false;
            }
            boundGuns.Clear();
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            if (!ActiveSyncInstances.Contains(this))
                ActiveSyncInstances.Add(this);
            EnsureRemoteVisuals();
            gameState = FindObjectOfType<NetworkRangeGameState>();

            if (IsOwner)
            {
                LocalPlayerInstance = this;
                SetRemoteVisualsActive(false);
                ResolveLocalRigIfNeeded();
                BindSceneWeapons();
            }
            else
            {
                SetRemoteVisualsActive(true);
                remoteTargetPose = SyncedPose.Value;
                hasRemoteTarget = true;
                SyncedPose.OnValueChanged += OnRemotePoseChanged;
                ApplyRemotePoseImmediate(remoteTargetPose);
            }
        }

        public override void OnNetworkDespawn()
        {
            ActiveSyncInstances.Remove(this);
            if (IsOwner)
            {
                UnbindAllWeapons();
                if (LocalPlayerInstance == this)
                    LocalPlayerInstance = null;
            }
            else
            {
                SyncedPose.OnValueChanged -= OnRemotePoseChanged;
            }

            base.OnNetworkDespawn();
        }

        private void OnDestroy()
        {
            ActiveSyncInstances.Remove(this);
            UnbindAllWeapons();
            if (headVisorMat != null) Destroy(headVisorMat);
            if (avatarBodyMat != null) Destroy(avatarBodyMat);
        }

        private void Update()
        {
            if (!IsSpawned)
                return;

            if (IsOwner)
            {
                UpdateOwnerPoseSync();
            }
            else if (hasRemoteTarget)
            {
                InterpolateRemoteVisuals(Time.deltaTime);
            }
        }

        private void UpdateOwnerPoseSync()
        {
            ResolveLocalRigIfNeeded();

            float interval = 1f / Mathf.Max(10f, poseSendRateHz);
            if (Time.unscaledTime < nextSendTime)
                return;
            nextSendTime = Time.unscaledTime + interval;

            VRPlayerPoseState pose = new VRPlayerPoseState
            {
                headPosition = localHead != null ? localHead.position : new Vector3(0f, 1.6f, 0f),
                headRotation = localHead != null ? localHead.rotation : Quaternion.identity,
                leftHandPosition = localLeftHand != null ? localLeftHand.transform.position : Vector3.zero,
                leftHandRotation = localLeftHand != null ? localLeftHand.transform.rotation : Quaternion.identity,
                rightHandPosition = localRightHand != null ? localRightHand.transform.position : Vector3.zero,
                rightHandRotation = localRightHand != null ? localRightHand.transform.rotation : Quaternion.identity,
                leftGrip = localLeftHand != null ? localLeftHand.GripValue : 0f,
                rightGrip = localRightHand != null ? localRightHand.GripValue : 0f
            };

            if (!pose.Equals(SyncedPose.Value))
                SyncedPose.Value = pose;
        }

        private void OnRemotePoseChanged(VRPlayerPoseState previousValue, VRPlayerPoseState newValue)
        {
            remoteTargetPose = newValue;
            hasRemoteTarget = true;
        }

        private void InterpolateRemoteVisuals(float dt)
        {
            float t = 1f - Mathf.Exp(-remoteInterpolationSpeed * dt);
            if (remoteHeadVisual != null)
            {
                remoteHeadVisual.SetPositionAndRotation(
                    Vector3.Lerp(remoteHeadVisual.position, remoteTargetPose.headPosition, t),
                    Quaternion.Slerp(remoteHeadVisual.rotation, remoteTargetPose.headRotation, t));
            }
            if (remoteLeftHandVisual != null)
            {
                remoteLeftHandVisual.SetPositionAndRotation(
                    Vector3.Lerp(remoteLeftHandVisual.position, remoteTargetPose.leftHandPosition, t),
                    Quaternion.Slerp(remoteLeftHandVisual.rotation, remoteTargetPose.leftHandRotation, t));
            }
            if (remoteRightHandVisual != null)
            {
                remoteRightHandVisual.SetPositionAndRotation(
                    Vector3.Lerp(remoteRightHandVisual.position, remoteTargetPose.rightHandPosition, t),
                    Quaternion.Slerp(remoteRightHandVisual.rotation, remoteTargetPose.rightHandRotation, t));
            }
        }

        private void ApplyRemotePoseImmediate(VRPlayerPoseState pose)
        {
            if (remoteHeadVisual != null)
                remoteHeadVisual.SetPositionAndRotation(pose.headPosition, pose.headRotation);
            if (remoteLeftHandVisual != null)
                remoteLeftHandVisual.SetPositionAndRotation(pose.leftHandPosition, pose.leftHandRotation);
            if (remoteRightHandVisual != null)
                remoteRightHandVisual.SetPositionAndRotation(pose.rightHandPosition, pose.rightHandRotation);
        }

        private void OnLocalGunShotFired(GunController.ShotFireRequest req)
        {
            if (!IsSpawned || !IsOwner)
                return;

            if (gameState == null)
                gameState = FindObjectOfType<NetworkRangeGameState>();

            if (gameState == null)
                return;

            int shotId = gameState.RegisterLocalPredictedShot();
            double visualSimTime = gameState.CurrentClientVisualSimTime;

            SubmitShotServerRpc(
                shotId,
                req.origin,
                req.direction,
                req.speed,
                req.damage,
                req.collisionLayerMask,
                req.shooterRootInstanceId,
                visualSimTime);
        }

        [ServerRpc]
        public void SubmitShotServerRpc(
            int clientShotId,
            Vector3 origin,
            Vector3 direction,
            float speed,
            float damage,
            int collisionLayerMask,
            int shooterRootInstanceId,
            double shooterVisualSimTime,
            ServerRpcParams rpcParams = default)
        {
            if (gameState == null)
                gameState = FindObjectOfType<NetworkRangeGameState>();

            if (gameState != null)
            {
                gameState.HandleServerShotSubmission(
                    rpcParams.Receive.SenderClientId,
                    clientShotId,
                    origin,
                    direction,
                    speed,
                    damage,
                    collisionLayerMask,
                    shooterRootInstanceId,
                    shooterVisualSimTime);
            }
        }

        private void ResolveLocalRigIfNeeded()
        {
            if (localHead != null && localLeftHand != null && localRightHand != null)
                return;

            VRPlayerSettings settings = FindObjectOfType<VRPlayerSettings>();
            GameObject playerRoot = settings != null ? settings.gameObject : GameObject.Find("VR Player");
            if (playerRoot == null)
                return;

            if (localHead == null)
            {
                Camera cam = playerRoot.GetComponentInChildren<Camera>(true);
                if (cam != null)
                    localHead = cam.transform;
            }

            foreach (CustomHand h in playerRoot.GetComponentsInChildren<CustomHand>(true))
            {
                if (h.Side == CustomHand.HandSide.Left && localLeftHand == null)
                    localLeftHand = h;
                else if (h.Side == CustomHand.HandSide.Right && localRightHand == null)
                    localRightHand = h;
            }
        }

        private void BindSceneWeapons()
        {
            GunController[] guns = FindObjectsOfType<GunController>(true);
            for (int i = 0; i < guns.Length; i++)
                BindWeapon(guns[i]);
        }

        private void EnsureRemoteVisuals()
        {
            if (remoteHeadVisual != null && remoteLeftHandVisual != null && remoteRightHandVisual != null)
                return;

            if (remoteAvatarRoot == null)
            {
                GameObject rootGo = new GameObject("RemoteAvatarVisuals");
                rootGo.transform.SetParent(transform, false);
                remoteAvatarRoot = rootGo.transform;
            }

            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null)
                shader = Shader.Find("Standard");

            avatarBodyMat = new Material(shader) { color = new Color(0.95f, 0.52f, 0.16f, 1f) };
            headVisorMat = new Material(shader) { color = new Color(0.12f, 0.22f, 0.34f, 1f) };

            if (remoteHeadVisual == null)
            {
                GameObject headGo = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                headGo.name = "RemoteHead";
                headGo.transform.SetParent(remoteAvatarRoot, false);
                headGo.transform.localScale = new Vector3(0.20f, 0.13f, 0.22f);
                DestroyCollider(headGo);
                ApplyMat(headGo, avatarBodyMat);

                GameObject visorGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
                visorGo.name = "RemoteVisor";
                visorGo.transform.SetParent(headGo.transform, false);
                visorGo.transform.localPosition = new Vector3(0f, 0.12f, 0.38f);
                visorGo.transform.localScale = new Vector3(0.75f, 0.34f, 0.35f);
                DestroyCollider(visorGo);
                ApplyMat(visorGo, headVisorMat);

                remoteHeadVisual = headGo.transform;
            }

            if (remoteLeftHandVisual == null)
                remoteLeftHandVisual = CreateHandBlock("RemoteLeftHand", avatarBodyMat);

            if (remoteRightHandVisual == null)
                remoteRightHandVisual = CreateHandBlock("RemoteRightHand", avatarBodyMat);
        }

        private Transform CreateHandBlock(string objName, Material mat)
        {
            GameObject handGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            handGo.name = objName;
            handGo.transform.SetParent(remoteAvatarRoot, false);
            handGo.transform.localScale = new Vector3(0.085f, 0.045f, 0.14f);
            DestroyCollider(handGo);
            ApplyMat(handGo, mat);
            return handGo.transform;
        }

        private void SetRemoteVisualsActive(bool active)
        {
            if (remoteAvatarRoot != null)
                remoteAvatarRoot.gameObject.SetActive(active);
        }

        private static void DestroyCollider(GameObject go)
        {
            Collider c = go.GetComponent<Collider>();
            if (c != null)
                Destroy(c);
        }

        private static void ApplyMat(GameObject go, Material mat)
        {
            Renderer r = go.GetComponent<Renderer>();
            if (r != null && mat != null)
                r.sharedMaterial = mat;
        }
    }
}
