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

        private const float TELEPORT_THRESHOLD = 2.0f;

        // --- Static registry so the Harmony patch can find all active smoothers ---
        private static readonly List<MountSmoother> ActiveSmoothers = new List<MountSmoother>();

        private struct BoneState
        {
            public Transform Bone;
            public Vector3 PrevPos, CurrPos;
            public Quaternion PrevRot, CurrRot;
        }

        private BoneState[] _bones;
        private Animator _animator;
        private bool _initialized;
        private int _lastFixedFrame = -1;
        private GameObject _mountRoot;

        private MountComponents _mountComponents;
        private Transform _mountTransform;

        public void Setup(GameObject mountRoot)
        {
            _mountRoot = mountRoot;
            _mountComponents = mountRoot.GetComponent<MountComponents>();
            _mountTransform = mountRoot.transform;
            enabled = false;

            Log.LogInfo($"MountSmoother attached to '{mountRoot.name}' (waiting for mount).");
        }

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

            // CRITICAL: Game uses KandraRig (custom renderer), NOT SkinnedMeshRenderer
            var rigs = _mountRoot.GetComponentsInChildren<KandraRig>(true);
            if (rigs == null || rigs.Length == 0)
            {
                Log.LogWarning($"No KandraRig found under '{_mountRoot.name}'.");
                return false;
            }

            // Collect unique bones, skip "head" (case-insensitive) — Better Mounts HorseLookAt conflict
            var allBones = new HashSet<Transform>();
            int skippedHead = 0;
            foreach (var rig in rigs)
            {
                if (rig.bones == null) continue;
                foreach (var bone in rig.bones)
                {
                    if (bone == null) continue;
                    if (bone.name.IndexOf("head", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        skippedHead++;
                        continue;
                    }
                    allBones.Add(bone);
                }
            }

            if (allBones.Count == 0)
            {
                Log.LogWarning("No bones to track.");
                return false;
            }

            // Initialize both prev and curr to current state (no first-frame artifact)
            _bones = new BoneState[allBones.Count];
            int idx = 0;
            foreach (var bone in allBones)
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

            _animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

            if (_mountComponents != null && _mountComponents.MountingParent != null)
                Log.LogInfo($"Rider will be repositioned after interpolation.");

            _initialized = true;
            Log.LogInfo($"MountSmoother active: {_bones.Length} bones on '{_mountRoot.name}'");
            return true;
        }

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

            // Check if FixedUpdate ran this frame (Animator wrote new bone state)
            if (_lastFixedFrame == Time.frameCount)
            {
                for (int i = 0; i < _bones.Length; i++)
                {
                    if (_bones[i].Bone == null) continue;

                    // Shift: prev = curr (the old physics state)
                    _bones[i].PrevPos = _bones[i].CurrPos;
                    _bones[i].PrevRot = _bones[i].CurrRot;

                    // Capture: curr = what the Animator just wrote
                    _bones[i].CurrPos = _bones[i].Bone.localPosition;
                    _bones[i].CurrRot = _bones[i].Bone.localRotation;
                }
            }

            // Compute interpolation alpha
            float alpha = Mathf.Clamp01((Time.time - Time.fixedTime) / Time.fixedDeltaTime);

            // Apply interpolation — write interpolated values to the actual transforms
            for (int i = 0; i < _bones.Length; i++)
            {
                if (_bones[i].Bone == null) continue;

                // Teleport detection: snap if bone jumped too far
                if (Vector3.Distance(_bones[i].PrevPos, _bones[i].CurrPos) > TELEPORT_THRESHOLD)
                {
                    _bones[i].PrevPos = _bones[i].CurrPos;
                    _bones[i].PrevRot = _bones[i].CurrRot;
                    continue; // bone stays at CurrPos (already there from Animator)
                }

                _bones[i].Bone.localPosition = Vector3.Lerp(_bones[i].PrevPos, _bones[i].CurrPos, alpha);
                _bones[i].Bone.localRotation = Quaternion.Slerp(_bones[i].PrevRot, _bones[i].CurrRot, alpha);
            }

            // Recompute MountingParent position from interpolated bones so
            // the rider and camera see smooth positions matching the GPU mesh.
            // DynamicSaddlePosition is a child of a spine bone, so its world
            // position automatically reflects our interpolation above.
            if (_mountComponents != null
                && _mountComponents.MountingParent != null
                && _mountComponents.DynamicSaddlePosition != null)
            {
                var saddle = _mountComponents.DynamicSaddlePosition;
                var offset = _mountComponents.InitialSaddleToSpineOffset;
                _mountComponents.MountingParent.position =
                    saddle.position
                    + _mountTransform.up * offset.y
                    + _mountTransform.forward * offset.z;
            }
        }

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

        /// <summary>
        /// Called by ToggleMountState postfix on mount.
        /// </summary>
        public void OnMounted()
        {
            Log.LogInfo($"Horse mounted — activating smoother on '{_mountRoot?.name}'.");
            enabled = true;
        }

        /// <summary>
        /// Called by ToggleMountState postfix on dismount.
        /// </summary>
        public void OnDismounted()
        {
            Log.LogInfo($"Horse dismounted — deactivating smoother on '{_mountRoot?.name}'.");
            enabled = false;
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
                Log.LogInfo("MountSmoother destroyed — cleanup complete.");
            }
            catch (Exception ex)
            {
                Log.LogError($"OnDestroy error: {ex}");
            }
        }
    }
}
