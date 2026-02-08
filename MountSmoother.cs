using System;
using System.Collections.Generic;
using Awaken.Kandra;
using Awaken.TG.Main.Fights.Mounts;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SmoothHorseAnimations
{
    /// <summary>
    /// Tracks mount bone state for interpolation. The actual interpolation is applied
    /// in a Harmony prefix on RigManager.CollectBoneMatrices(), which runs right before
    /// the KandraRenderer reads bone transforms for GPU skinning.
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
        private int _rebindCheckCounter;
        private GameObject _mountRoot;

        private MountComponents _mountComponents;
        private Transform _mountTransform;

        public void Initialize(Animator animator, GameObject mountRoot)
        {
            try
            {
                _animator = animator;
                _mountRoot = mountRoot;
                if (_animator == null)
                {
                    Log.LogWarning("Animator is null — smoother disabled.");
                    enabled = false;
                    return;
                }

                // CRITICAL: Game uses KandraRig (custom renderer), NOT SkinnedMeshRenderer
                var rigs = mountRoot.GetComponentsInChildren<KandraRig>(true);
                if (rigs == null || rigs.Length == 0)
                {
                    Log.LogWarning($"No KandraRig found under '{mountRoot.name}' — smoother disabled.");
                    enabled = false;
                    return;
                }
                Log.LogInfo($"Found {rigs.Length} KandraRig(s) under '{mountRoot.name}'");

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

                if (skippedHead > 0)
                    Log.LogInfo($"Skipped {skippedHead} head bone(s) (HorseLookAt conflict avoidance).");

                if (allBones.Count == 0)
                {
                    Log.LogWarning("No bones to track — smoother disabled.");
                    enabled = false;
                    return;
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

                // Cache mount components for saddle repositioning after bone interpolation
                _mountComponents = mountRoot.GetComponent<MountComponents>();
                _mountTransform = mountRoot.transform;
                if (_mountComponents != null && _mountComponents.MountingParent != null)
                    Log.LogInfo($"MountingParent found — rider will be repositioned after interpolation.");

                SceneManager.sceneLoaded += OnSceneLoaded;
                _initialized = true;

                // Register in static list for the Harmony patch to find
                ActiveSmoothers.Add(this);

                Log.LogInfo($"MountSmoother initialized: {_bones.Length} bones, {rigs.Length} KandraRig(s)");
            }
            catch (Exception ex)
            {
                Log.LogError($"Initialize failed: {ex}");
                enabled = false;
            }
        }

        /// <summary>
        /// FixedUpdate runs at physics rate (~30Hz). After this returns, Unity evaluates
        /// the AnimatePhysics Animator, writing new bone transforms.
        /// We use this to track when new physics data arrives.
        /// </summary>
        private void FixedUpdate()
        {
            if (!_initialized || _animator == null) { enabled = false; return; }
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

            // Periodically check if our bone references are still valid.
            // The game can rebuild the horse visual hierarchy (e.g. after
            // entering/exiting buildings), orphaning our stored Transforms.
            if (++_rebindCheckCounter >= 60)
            {
                _rebindCheckCounter = 0;
                if (!ValidateBoneReferences())
                {
                    Log.LogInfo("Stale bones detected — rebinding...");
                    Rebind();
                    if (!_initialized) return;
                }
            }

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

        private bool ValidateBoneReferences()
        {
            if (_mountRoot == null) return false;

            var currentAnimator = _mountRoot.GetComponentInChildren<Animator>();
            if (currentAnimator == null || !ReferenceEquals(currentAnimator, _animator))
                return false;

            if (!_animator.enabled) return false;

            if (_bones.Length > 0 && _bones[0].Bone != null
                && !_bones[0].Bone.gameObject.activeInHierarchy)
                return false;

            return true;
        }

        private void Rebind()
        {
            _initialized = false;
            ActiveSmoothers.Remove(this);

            var newAnimator = _mountRoot.GetComponentInChildren<Animator>();
            if (newAnimator == null)
            {
                Log.LogWarning("Rebind failed — no Animator found.");
                enabled = false;
                return;
            }

            Initialize(newAnimator, _mountRoot);
        }

        private void OnEnable()
        {
            if (_initialized && _bones != null)
            {
                _lastFixedFrame = -1;
                for (int i = 0; i < _bones.Length; i++)
                {
                    if (_bones[i].Bone == null) continue;
                    _bones[i].PrevPos = _bones[i].CurrPos = _bones[i].Bone.localPosition;
                    _bones[i].PrevRot = _bones[i].CurrRot = _bones[i].Bone.localRotation;
                }

                if (!ActiveSmoothers.Contains(this))
                    ActiveSmoothers.Add(this);
            }
        }

        private void OnDisable()
        {
            ActiveSmoothers.Remove(this);
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            Destroy(this);
        }

        private void OnDestroy()
        {
            try
            {
                ActiveSmoothers.Remove(this);
                SceneManager.sceneLoaded -= OnSceneLoaded;
                Log.LogInfo("MountSmoother destroyed — cleanup complete.");
            }
            catch (Exception ex)
            {
                Log.LogError($"OnDestroy error: {ex}");
            }
        }
    }
}
