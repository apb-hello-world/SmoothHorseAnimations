using System;
using System.Collections.Generic;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SmoothHorseAnimations
{
    /// <summary>
    /// Two-pronged approach to smooth mount animation jitter at high refresh rates:
    ///   1. Reduces Time.fixedDeltaTime to 1/120s so AnimatePhysics Animator evaluates at 120Hz
    ///   2. LateUpdate bone interpolation as backup for frames between FixedUpdate ticks
    ///
    /// Critical design decisions:
    ///   - Does NOT change Animator.updateMode (game depends on AnimatePhysics / Fixed mode)
    ///   - Finds bones from mount ROOT (VMount's GameObject), not Animator's child
    ///     (SMR is a sibling of Armature under mount root, not a child of Armature)
    ///   - Skips head bone to avoid conflict with Better Mounts' HorseLookAt
    ///   - Restores original fixedDeltaTime on destroy/scene change
    /// </summary>
    [DefaultExecutionOrder(100)]
    public class MountSmoother : MonoBehaviour
    {
        private static readonly ManualLogSource Log =
            BepInEx.Logging.Logger.CreateLogSource("SmoothHorse");

        /// <summary>
        /// Target FixedUpdate rate. At 120Hz, AnimatePhysics bones update every frame at 120fps.
        /// Bone interpolation then covers even higher refresh rates (144Hz, 240Hz).
        /// </summary>
        private const float TargetFixedRate = 1f / 120f;

        private const float SmoothFactor = 25f;

        private struct BoneState
        {
            public Transform Bone;
            public Vector3 PreviousPosition;
            public Quaternion PreviousRotation;
        }

        private Animator _animator;
        private BoneState[] _bones;
        private bool _initialized;
        private float _originalFixedDeltaTime;
        private bool _fixedTimeModified;

        public void Initialize(Animator animator, GameObject mountRoot)
        {
            try
            {
                _animator = animator;

                if (_animator == null)
                {
                    Log.LogWarning("Animator is null — cannot initialize smoother.");
                    enabled = false;
                    return;
                }

                // DO NOT change updateMode — game depends on AnimatePhysics (Fixed).
                // Switching to Normal broke animation completely (normalizedTime stuck at 0).
                Log.LogInfo($"Animator.updateMode = {_animator.updateMode} (NOT changing)");

                // Strategy 1: Reduce fixedDeltaTime so FixedUpdate (and AnimatePhysics) runs at 120Hz
                _originalFixedDeltaTime = Time.fixedDeltaTime;
                if (Time.fixedDeltaTime > TargetFixedRate)
                {
                    Time.fixedDeltaTime = TargetFixedRate;
                    _fixedTimeModified = true;
                    Log.LogInfo($"fixedDeltaTime: {_originalFixedDeltaTime:F4} -> {TargetFixedRate:F4} (120Hz)");
                }
                else
                {
                    Log.LogInfo($"fixedDeltaTime already <= target: {Time.fixedDeltaTime:F4}");
                }

                // Find bones from MOUNT ROOT, not animator's child.
                // Hierarchy: MountRoot / { Armature(Animator), HorseBody_Mesh(SMR), HorseArmor_Mesh(SMR) }
                // animator.GetComponentsInChildren<SMR>() finds NOTHING because SMR is a sibling.
                var smrs = mountRoot.GetComponentsInChildren<SkinnedMeshRenderer>();
                if (smrs == null || smrs.Length == 0)
                {
                    Log.LogWarning($"No SkinnedMeshRenderer found under mount root '{mountRoot.name}' — smoother disabled.");
                    enabled = false;
                    return;
                }

                Log.LogInfo($"Found {smrs.Length} SkinnedMeshRenderer(s) under mount root '{mountRoot.name}'");

                var allBones = new HashSet<Transform>();
                foreach (var smr in smrs)
                {
                    if (smr.bones == null) continue;
                    foreach (var bone in smr.bones)
                    {
                        if (bone != null)
                            allBones.Add(bone);
                    }
                }

                if (allBones.Count == 0)
                {
                    Log.LogWarning("Bone set is empty — smoother disabled.");
                    enabled = false;
                    return;
                }

                // Skip head bone — Better Mounts' HorseLookAt rotates it in FixedUpdate
                var filteredBones = new List<Transform>();
                int skippedHead = 0;
                foreach (var bone in allBones)
                {
                    if (bone.name.IndexOf("head", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        skippedHead++;
                        continue;
                    }
                    filteredBones.Add(bone);
                }

                if (skippedHead > 0)
                    Log.LogInfo($"Skipped {skippedHead} head bone(s) (HorseLookAt conflict avoidance).");

                _bones = new BoneState[filteredBones.Count];
                for (int i = 0; i < filteredBones.Count; i++)
                {
                    var bone = filteredBones[i];
                    _bones[i] = new BoneState
                    {
                        Bone = bone,
                        PreviousPosition = bone.localPosition,
                        PreviousRotation = bone.localRotation
                    };
                }

                _animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

                SceneManager.sceneLoaded += OnSceneLoaded;

                _initialized = true;
                Log.LogInfo($"MountSmoother initialized: {_bones.Length} bones, fixedDeltaTime={Time.fixedDeltaTime:F4}, SmoothFactor={SmoothFactor}");
            }
            catch (Exception ex)
            {
                Log.LogError($"Initialize failed: {ex}");
                enabled = false;
            }
        }

        /// <summary>
        /// Strategy 2: Bone-level interpolation between FixedUpdate ticks.
        /// With fixedDeltaTime at 1/120, most frames at 120fps will have fresh bone data.
        /// This covers higher refresh rates (144Hz, 240Hz) or frames where FixedUpdate is skipped.
        /// </summary>
        private void LateUpdate()
        {
            try
            {
                if (!_initialized || _animator == null)
                {
                    enabled = false;
                    return;
                }

                float t = Mathf.Clamp01(SmoothFactor * Time.deltaTime);

                for (int i = 0; i < _bones.Length; i++)
                {
                    ref var state = ref _bones[i];
                    if (state.Bone == null) continue;

                    Vector3 currentPos = state.Bone.localPosition;
                    Quaternion currentRot = state.Bone.localRotation;

                    Vector3 smoothedPos = Vector3.Lerp(state.PreviousPosition, currentPos, t);
                    Quaternion smoothedRot = Quaternion.Slerp(state.PreviousRotation, currentRot, t);

                    state.Bone.localPosition = smoothedPos;
                    state.Bone.localRotation = smoothedRot;

                    state.PreviousPosition = smoothedPos;
                    state.PreviousRotation = smoothedRot;
                }
            }
            catch (Exception ex)
            {
                Log.LogError($"LateUpdate error: {ex}");
                enabled = false;
            }
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            try
            {
                Destroy(this);
            }
            catch (Exception ex)
            {
                Log.LogError($"OnSceneLoaded cleanup error: {ex}");
            }
        }

        private void OnDisable()
        {
            Log.LogInfo("MountSmoother disabled.");
        }

        private void OnDestroy()
        {
            try
            {
                // CRITICAL: Restore original fixedDeltaTime so physics isn't permanently altered
                if (_fixedTimeModified)
                {
                    Time.fixedDeltaTime = _originalFixedDeltaTime;
                    _fixedTimeModified = false;
                    Log.LogInfo($"fixedDeltaTime restored to {_originalFixedDeltaTime:F4}");
                }

                SceneManager.sceneLoaded -= OnSceneLoaded;
                Log.LogInfo("MountSmoother destroyed — cleanup complete.");
            }
            catch (Exception ex)
            {
                Log.LogError($"OnDestroy cleanup error: {ex}");
            }
        }
    }
}
