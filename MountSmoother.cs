using System;
using System.Collections.Generic;
using Awaken.Kandra;
using Awaken.TG.Main.Fights.Mounts;
using BepInEx.Logging;
using UnityEngine;

namespace SmoothHorseAnimations
{
    /// <summary>
    /// Interpolates mount bone transforms between physics ticks for smooth animation.
    /// Starts disabled; activated/deactivated by ToggleMountState Harmony postfix.
    /// OnEnable re-captures bones to handle visual hierarchy rebuilds (building transitions).
    /// </summary>
    [DefaultExecutionOrder(1000)]
    public class MountSmoother : MonoBehaviour
    {
        private static readonly ManualLogSource Log =
            BepInEx.Logging.Logger.CreateLogSource("SmoothHorse");

        private const float TeleportThreshold = 2.0f;
        private const string HeadBoneFilter = "head";

        // --- Static registry so the Harmony patch can find all active smoothers ---

        private static readonly List<MountSmoother> ActiveSmoothers = new List<MountSmoother>();

        // --- Types ---

        private struct BoneState
        {
            public Transform Bone;
            public Vector3 PrevPos, CurrPos;
            public Quaternion PrevRot, CurrRot;
        }

        // --- Instance state ---

        private BoneState[] _bones;
        private Animator _animator;
        private bool _initialized;
        private int _lastFixedFrame = -1;
        private GameObject _mountRoot;

        private MountComponents _mountComponents;
        private Transform _mountTransform;

        // --- Setup ---

        public void Setup(GameObject mountRoot)
        {
            _mountRoot = mountRoot;
            _mountComponents = mountRoot.GetComponent<MountComponents>();
            _mountTransform = mountRoot.transform;
            enabled = false;

            Log.LogDebug($"MountSmoother attached to '{mountRoot.name}' (waiting for mount).");
        }

        // --- Bone initialization ---

        /// <summary>
        /// Grabs fresh bone references from KandraRig. Called on every OnEnable
        /// so we always have current references after visual hierarchy rebuilds.
        /// </summary>
        private bool InitializeBones()
        {
            _initialized = false;
            _lastFixedFrame = -1;

            if (_mountRoot == null)
            {
                Log.LogWarning("Mount root is null — cannot initialize.");
                return false;
            }

            _animator = _mountRoot.GetComponentInChildren<Animator>();
            if (_animator == null)
            {
                Log.LogWarning($"No Animator found under '{_mountRoot.name}'.");
                return false;
            }

            var bones = CollectBones();
            if (bones == null || bones.Count == 0)
            {
                Log.LogWarning("No bones to track.");
                return false;
            }

            InitializeBoneStates(bones);
            _animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

            if (_mountComponents != null && _mountComponents.MountingParent != null)
                Log.LogDebug("Rider will be repositioned after interpolation.");

            _initialized = true;
            Log.LogInfo($"MountSmoother active: {_bones.Length} bones on '{_mountRoot.name}'");
            return true;
        }

        /// <summary>
        /// Collects unique bone transforms from all KandraRigs under the mount root.
        /// Skips head bones (case-insensitive) to avoid conflict with BetterMounts HorseLookAt.
        /// </summary>
        private HashSet<Transform> CollectBones()
        {
            // CRITICAL: Game uses KandraRig (custom renderer), NOT SkinnedMeshRenderer
            var rigs = _mountRoot.GetComponentsInChildren<KandraRig>(true);
            if (rigs == null || rigs.Length == 0)
            {
                Log.LogWarning($"No KandraRig found under '{_mountRoot.name}'.");
                return null;
            }

            var allBones = new HashSet<Transform>();
            foreach (var rig in rigs)
            {
                if (rig.bones == null) continue;
                foreach (var bone in rig.bones)
                {
                    if (bone == null) continue;
                    if (bone.name.IndexOf(HeadBoneFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                        continue;
                    allBones.Add(bone);
                }
            }

            return allBones;
        }

        /// <summary>
        /// Initializes both prev and curr to current transform state so there
        /// is no first-frame interpolation artifact.
        /// </summary>
        private void InitializeBoneStates(HashSet<Transform> bones)
        {
            _bones = new BoneState[bones.Count];
            int idx = 0;
            foreach (var bone in bones)
            {
                _bones[idx++] = new BoneState
                {
                    Bone = bone,
                    PrevPos = bone.localPosition,
                    CurrPos = bone.localPosition,
                    PrevRot = bone.localRotation,
                    CurrRot = bone.localRotation
                };
            }
        }

        // --- Unity lifecycle ---

        /// <summary>
        /// FixedUpdate runs at physics rate (~30Hz). After this returns, Unity evaluates
        /// the AnimatePhysics Animator, writing new bone transforms.
        /// We use this to track when new physics data arrives.
        /// </summary>
        private void FixedUpdate()
        {
            if (!_initialized || _animator == null) return;
            _lastFixedFrame = Time.frameCount;
        }

        private void OnEnable()
        {
            if (!InitializeBones())
            {
                Log.LogWarning("Failed to initialize bones on enable — disabling smoother.");
                enabled = false;
                return;
            }

            if (!ActiveSmoothers.Contains(this))
                ActiveSmoothers.Add(this);
        }

        private void OnDisable()
        {
            ActiveSmoothers.Remove(this);
            _initialized = false;
        }

        private void OnDestroy()
        {
            try
            {
                ActiveSmoothers.Remove(this);
                Log.LogDebug("MountSmoother destroyed — cleanup complete.");
            }
            catch (Exception ex)
            {
                Log.LogError($"OnDestroy error: {ex}");
            }
        }

        // --- Mount/dismount events ---

        /// <summary>
        /// Called by ToggleMountState postfix on mount.
        /// </summary>
        public void OnMounted()
        {
            Log.LogDebug($"Horse mounted — activating smoother on '{_mountRoot?.name}'.");
            enabled = true;
        }

        /// <summary>
        /// Called by ToggleMountState postfix on dismount.
        /// </summary>
        public void OnDismounted()
        {
            Log.LogDebug($"Horse dismounted — deactivating smoother on '{_mountRoot?.name}'.");
            enabled = false;
        }

        // --- Interpolation ---

        /// <summary>
        /// Called by the Harmony prefix on RigManager.CollectBoneMatrices().
        /// This runs in PreLateUpdate, RIGHT BEFORE the renderer reads bone transforms.
        ///
        /// Flow:
        /// 1. If FixedUpdate ran this frame, the Animator has written new bone positions.
        ///    Shift prev=curr, capture new curr from transforms.
        /// 2. Compute alpha and interpolate bones between prev and curr.
        /// 3. The renderer's ReadTransforms job then reads our interpolated transforms.
        /// </summary>
        public void ApplyInterpolation()
        {
            if (!_initialized || _bones == null) return;

            if (_lastFixedFrame == Time.frameCount)
                CaptureBoneStates();

            float alpha = Mathf.Clamp01((Time.time - Time.fixedTime) / Time.fixedDeltaTime);
            InterpolateBones(alpha);
            RecomputeRiderPosition();
        }

        /// <summary>
        /// Captures new bone transforms written by the Animator after FixedUpdate.
        /// Shifts previous state and records current state from the live transforms.
        /// </summary>
        private void CaptureBoneStates()
        {
            for (int i = 0; i < _bones.Length; i++)
            {
                if (_bones[i].Bone == null) continue;

                _bones[i].PrevPos = _bones[i].CurrPos;
                _bones[i].PrevRot = _bones[i].CurrRot;

                _bones[i].CurrPos = _bones[i].Bone.localPosition;
                _bones[i].CurrRot = _bones[i].Bone.localRotation;
            }
        }

        /// <summary>
        /// Writes interpolated transforms between prev and curr bone states.
        /// Snaps instead of interpolating when a bone teleports beyond the threshold.
        /// </summary>
        private void InterpolateBones(float alpha)
        {
            for (int i = 0; i < _bones.Length; i++)
            {
                if (_bones[i].Bone == null) continue;

                if (Vector3.Distance(_bones[i].PrevPos, _bones[i].CurrPos) > TeleportThreshold)
                {
                    _bones[i].PrevPos = _bones[i].CurrPos;
                    _bones[i].PrevRot = _bones[i].CurrRot;
                    continue;
                }

                _bones[i].Bone.localPosition = Vector3.Lerp(_bones[i].PrevPos, _bones[i].CurrPos, alpha);
                _bones[i].Bone.localRotation = Quaternion.Slerp(_bones[i].PrevRot, _bones[i].CurrRot, alpha);
            }
        }

        /// <summary>
        /// Recomputes MountingParent position from interpolated bones so the rider
        /// and camera see smooth positions matching the GPU mesh.
        /// DynamicSaddlePosition is a child of a spine bone, so its world position
        /// automatically reflects the bone interpolation above.
        /// </summary>
        private void RecomputeRiderPosition()
        {
            if (_mountComponents == null
                || _mountComponents.MountingParent == null
                || _mountComponents.DynamicSaddlePosition == null)
                return;

            var saddle = _mountComponents.DynamicSaddlePosition;
            var offset = _mountComponents.InitialSaddleToSpineOffset;
            _mountComponents.MountingParent.position =
                saddle.position
                + _mountTransform.up * offset.y
                + _mountTransform.forward * offset.z;
        }

        // --- Static registry ---

        /// <summary>
        /// Called by the Harmony patch to iterate all active smoothers.
        /// </summary>
        public static void ApplyAllInterpolations()
        {
            for (int i = ActiveSmoothers.Count - 1; i >= 0; i--)
            {
                var smoother = ActiveSmoothers[i];
                if (smoother == null || !smoother.enabled)
                {
                    ActiveSmoothers.RemoveAt(i);
                    continue;
                }
                smoother.ApplyInterpolation();
            }
        }
    }
}
