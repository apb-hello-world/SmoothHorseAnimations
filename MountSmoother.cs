using System;
using System.Collections.Generic;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SmoothHorseAnimations
{
    [DefaultExecutionOrder(1000)]
    public class MountSmoother : MonoBehaviour
    {
        private static readonly ManualLogSource Log =
            BepInEx.Logging.Logger.CreateLogSource("SmoothHorse");

        private const float TELEPORT_THRESHOLD = 2.0f;

        private struct BoneState
        {
            public Transform Bone;
            public Vector3 PrevPos, CurrPos;
            public Quaternion PrevRot, CurrRot;
        }

        private BoneState[] _bones;
        private SkinnedMeshRenderer[] _smrs;
        private bool[] _originalForceRecalc;
        private Animator _animator;
        private bool _initialized;
        private bool _wasInterpolated;

        public void Initialize(Animator animator, GameObject mountRoot)
        {
            try
            {
                _animator = animator;
                if (_animator == null)
                {
                    Log.LogWarning("Animator is null — smoother disabled.");
                    enabled = false;
                    return;
                }

                // CRITICAL: use includeInactive: true — game pattern from TimeDependent.cs
                _smrs = mountRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                if (_smrs == null || _smrs.Length == 0)
                {
                    Log.LogWarning($"No SkinnedMeshRenderer found under '{mountRoot.name}' — smoother disabled.");
                    enabled = false;
                    return;
                }
                Log.LogInfo($"Found {_smrs.Length} SkinnedMeshRenderer(s) under '{mountRoot.name}'");

                // Save + set forceMatrixRecalculationPerRender on ALL SMRs
                _originalForceRecalc = new bool[_smrs.Length];
                for (int i = 0; i < _smrs.Length; i++)
                {
                    _originalForceRecalc[i] = _smrs[i].forceMatrixRecalculationPerRender;
                    _smrs[i].forceMatrixRecalculationPerRender = true;
                }

                // Collect unique bones, skip "head" (case-insensitive)
                var allBones = new HashSet<Transform>();
                int skippedHead = 0;
                foreach (var smr in _smrs)
                {
                    if (smr.bones == null) continue;
                    foreach (var bone in smr.bones)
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
                SceneManager.sceneLoaded += OnSceneLoaded;
                _initialized = true;
                Log.LogInfo($"MountSmoother initialized: {_bones.Length} bones, {_smrs.Length} SMRs");
            }
            catch (Exception ex)
            {
                Log.LogError($"Initialize failed: {ex}");
                enabled = false;
            }
        }

        private void FixedUpdate()
        {
            if (!_initialized || _animator == null) { enabled = false; return; }

            // Restore real bone positions if LateUpdate interpolated them
            if (_wasInterpolated)
            {
                for (int i = 0; i < _bones.Length; i++)
                {
                    if (_bones[i].Bone == null) continue;
                    _bones[i].Bone.localPosition = _bones[i].CurrPos;
                    _bones[i].Bone.localRotation = _bones[i].CurrRot;
                }
                _wasInterpolated = false;
            }

            // Shift window: prev = curr
            for (int i = 0; i < _bones.Length; i++)
            {
                _bones[i].PrevPos = _bones[i].CurrPos;
                _bones[i].PrevRot = _bones[i].CurrRot;
            }
            // After FixedUpdate returns, Unity's AnimatePhysics evaluates the Animator
            // and writes new bone transforms. We capture those in LateUpdate.
        }

        private void LateUpdate()
        {
            if (!_initialized || _animator == null) { enabled = false; return; }

            // Capture bone state written by Animator (post-AnimatePhysics)
            for (int i = 0; i < _bones.Length; i++)
            {
                if (_bones[i].Bone == null) continue;
                _bones[i].CurrPos = _bones[i].Bone.localPosition;
                _bones[i].CurrRot = _bones[i].Bone.localRotation;
            }

            // Compute interpolation alpha
            float alpha = Mathf.Clamp01((Time.time - Time.fixedTime) / Time.fixedDeltaTime);

            // Interpolate between prev and curr
            for (int i = 0; i < _bones.Length; i++)
            {
                if (_bones[i].Bone == null) continue;

                // Teleport detection: snap if bone jumped too far
                if (Vector3.Distance(_bones[i].PrevPos, _bones[i].CurrPos) > TELEPORT_THRESHOLD)
                {
                    _bones[i].PrevPos = _bones[i].CurrPos;
                    _bones[i].PrevRot = _bones[i].CurrRot;
                    continue;
                }

                _bones[i].Bone.localPosition = Vector3.Lerp(_bones[i].PrevPos, _bones[i].CurrPos, alpha);
                _bones[i].Bone.localRotation = Quaternion.Slerp(_bones[i].PrevRot, _bones[i].CurrRot, alpha);
            }

            _wasInterpolated = true;
        }

        private void OnEnable()
        {
            if (_initialized && _bones != null)
            {
                for (int i = 0; i < _bones.Length; i++)
                {
                    if (_bones[i].Bone == null) continue;
                    _bones[i].PrevPos = _bones[i].CurrPos = _bones[i].Bone.localPosition;
                    _bones[i].PrevRot = _bones[i].CurrRot = _bones[i].Bone.localRotation;
                }
                _wasInterpolated = false;
            }
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            Destroy(this);
        }

        private void OnDestroy()
        {
            try
            {
                if (_smrs != null && _originalForceRecalc != null)
                {
                    for (int i = 0; i < _smrs.Length; i++)
                    {
                        if (_smrs[i] != null)
                            _smrs[i].forceMatrixRecalculationPerRender = _originalForceRecalc[i];
                    }
                }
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
