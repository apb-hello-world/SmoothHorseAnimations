using System;
using System.Collections.Generic;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SmoothHorseAnimations
{
    /// <summary>
    /// Smooths mount bone transforms in LateUpdate to bridge the gap between
    /// low-frequency animation clips (~10-15 Hz) and high-frequency display (~60 Hz).
    /// Uses exponential interpolation (Lerp/Slerp) per bone each frame.
    /// Skips head bone to avoid conflict with Better Mounts' HorseLookAt.
    /// </summary>
    [DefaultExecutionOrder(100)]
    public class MountSmoother : MonoBehaviour
    {
        private static readonly ManualLogSource Log =
            BepInEx.Logging.Logger.CreateLogSource("SmoothHorse");

        /// <summary>
        /// Smoothing factor calibrated for bridging ~10-15 Hz animation to 60 Hz display.
        /// Higher = snappier (less smoothing), lower = smoother (more lag).
        /// At 60 FPS: t = Clamp01(25 * 0.0167) ≈ 0.42 per frame.
        /// </summary>
        private const float SmoothFactor = 25f;

        private struct BoneState
        {
            public Transform Bone;
            public Vector3 SmoothedPosition;
            public Quaternion SmoothedRotation;
        }

        private Animator _animator;
        private BoneState[] _bones;
        private bool _initialized;

        /// <summary>
        /// Called from Harmony postfix after mount Animator is available.
        /// Discovers bones, initializes smoothing state, and optionally fixes updateMode.
        /// </summary>
        public void Initialize(Animator animator)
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

                // If Animator uses AnimatePhysics, switch to Normal as first-pass fix.
                // AnimatePhysics syncs to FixedUpdate which worsens visual jitter at high FPS.
                if (_animator.updateMode == AnimatorUpdateMode.Fixed)
                {
                    Log.LogInfo($"Animator.updateMode was Fixed (AnimatePhysics) — switching to Normal.");
                    _animator.updateMode = AnimatorUpdateMode.Normal;
                }

                var smrs = _animator.GetComponentsInChildren<SkinnedMeshRenderer>();
                if (smrs == null || smrs.Length == 0)
                {
                    Log.LogWarning("No SkinnedMeshRenderer found — smoother disabled.");
                    enabled = false;
                    return;
                }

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
                        SmoothedPosition = bone.localPosition,
                        SmoothedRotation = bone.localRotation
                    };
                }

                SceneManager.sceneLoaded += OnSceneLoaded;

                _initialized = true;
                Log.LogInfo($"MountSmoother initialized: {_bones.Length} bones, SmoothFactor={SmoothFactor}");
            }
            catch (Exception ex)
            {
                Log.LogError($"Initialize failed: {ex}");
                enabled = false;
            }
        }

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

                    Vector3 targetPos = state.Bone.localPosition;
                    Quaternion targetRot = state.Bone.localRotation;

                    state.SmoothedPosition = Vector3.Lerp(state.SmoothedPosition, targetPos, t);
                    state.SmoothedRotation = Quaternion.Slerp(state.SmoothedRotation, targetRot, t);

                    state.Bone.localPosition = state.SmoothedPosition;
                    state.Bone.localRotation = state.SmoothedRotation;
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
