using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using UnityEngine;

namespace SmoothHorseAnimations
{
    public class MountDiagnostics : MonoBehaviour
    {
        private static readonly ManualLogSource Log =
            BepInEx.Logging.Logger.CreateLogSource("SmoothHorse:Diag");

        private const int TotalFramesToTrack = 300;
        private const int LogEveryNthFrame = 10;

        private Animator _animator;
        private GameObject _mountRoot;
        private int _frameCount;
        private bool _initialized;

        private struct BoneSnapshot
        {
            public Transform Bone;
            public string Name;
            public Vector3 PreviousLocalPosition;
            public Quaternion PreviousLocalRotation;
            public float TotalPosDelta;
            public float TotalRotDelta;
            public float MaxPosDelta;
            public float MaxRotDelta;
            public double SumPosSquared;
            public double SumRotSquared;
            public int SampleCount;
            public float LastPosDelta;
            public float LastRotDelta;
        }

        private BoneSnapshot[] _trackedBones;

        public void Initialize(Animator animator, GameObject mountRoot)
        {
            try
            {
                _animator = animator;
                _mountRoot = mountRoot;

                if (_animator == null)
                {
                    Log.LogWarning("Animator is null — cannot initialize diagnostics.");
                    enabled = false;
                    return;
                }

                Log.LogInfo("=== Mount Diagnostics Initializing ===");
                Log.LogInfo($"Mount root: {_mountRoot.name}");
                Log.LogInfo($"Animator GameObject: {_animator.gameObject.name}");

                Log.LogInfo($"Animator.updateMode = {_animator.updateMode}");
                Log.LogInfo($"Animator.speed = {_animator.speed}");
                Log.LogInfo($"Animator.cullingMode = {_animator.cullingMode}");
                Log.LogInfo($"Time.fixedDeltaTime = {Time.fixedDeltaTime:F4} ({1f / Time.fixedDeltaTime:F0}Hz)");

                var rac = _animator.runtimeAnimatorController;
                if (rac != null)
                {
                    Log.LogInfo($"Controller type: {rac.GetType().Name}");
                    Log.LogInfo($"Controller name: {rac.name}");

                    var clips = rac.animationClips;
                    if (clips != null && clips.Length > 0)
                    {
                        Log.LogInfo($"AnimationClips count: {clips.Length}");
                        foreach (var clip in clips)
                        {
                            if (clip == null) continue;
                            Log.LogInfo(
                                $"  Clip: \"{clip.name}\" | frameRate={clip.frameRate} " +
                                $"| length={clip.length:F3}s " +
                                $"| wrapMode={clip.wrapMode} " +
                                $"| isLooping={clip.isLooping}");
                        }
                    }
                    else
                    {
                        Log.LogWarning("No animation clips found on controller.");
                    }
                }
                else
                {
                    Log.LogWarning("runtimeAnimatorController is null.");
                }

                SetupBoneTracking();

                _initialized = true;
                Log.LogInfo($"Diagnostics ready. Tracking {_trackedBones?.Length ?? 0} bones for {TotalFramesToTrack} frames.");
                Log.LogInfo("=== Diagnostics Init Complete ===");
            }
            catch (Exception ex)
            {
                Log.LogError($"[ERROR] Initialize failed: {ex}");
                enabled = false;
            }
        }

        private void SetupBoneTracking()
        {
            // Search from mount root — SMR is a sibling of Armature, not a child of Animator
            var smrs = _mountRoot.GetComponentsInChildren<SkinnedMeshRenderer>();
            if (smrs == null || smrs.Length == 0)
            {
                Log.LogWarning($"No SkinnedMeshRenderer found under mount root '{_mountRoot.name}'. Bone tracking disabled.");
                _trackedBones = Array.Empty<BoneSnapshot>();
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

            Log.LogInfo($"Found {allBones.Count} unique bones across {smrs.Length} SkinnedMeshRenderers.");

            if (allBones.Count == 0)
            {
                Log.LogWarning("Bone array is empty. Will still track Animator state.");
                _trackedBones = Array.Empty<BoneSnapshot>();
                return;
            }

            var boneList = allBones.ToList();
            var selected = SelectRepresentativeBones(boneList);

            _trackedBones = new BoneSnapshot[selected.Count];
            for (int i = 0; i < selected.Count; i++)
            {
                var bone = selected[i];
                _trackedBones[i] = new BoneSnapshot
                {
                    Bone = bone,
                    Name = bone.name,
                    PreviousLocalPosition = bone.localPosition,
                    PreviousLocalRotation = bone.localRotation,
                    TotalPosDelta = 0f,
                    TotalRotDelta = 0f,
                    MaxPosDelta = 0f,
                    MaxRotDelta = 0f,
                    SumPosSquared = 0.0,
                    SumRotSquared = 0.0,
                    SampleCount = 0
                };
                Log.LogInfo($"  Tracking bone [{i}]: \"{bone.name}\"");
            }
        }

        private static List<Transform> SelectRepresentativeBones(List<Transform> bones)
        {
            int count = bones.Count;
            if (count <= 8)
                return bones;

            var selected = new List<Transform>();
            for (int i = 0; i < 8; i++)
            {
                int idx = (int)((long)i * (count - 1) / 7);
                if (!selected.Contains(bones[idx]))
                    selected.Add(bones[idx]);
            }

            return selected;
        }

        private void LateUpdate()
        {
            try
            {
                if (!_initialized) return;

                if (_animator == null)
                {
                    Log.LogWarning("Animator destroyed — disabling diagnostics.");
                    LogSummary();
                    enabled = false;
                    return;
                }

                _frameCount++;

                TrackBoneDeltas();

                if (_frameCount % LogEveryNthFrame == 0)
                    LogFrameData();

                if (_frameCount >= TotalFramesToTrack)
                {
                    LogSummary();
                    enabled = false;
                }
            }
            catch (Exception ex)
            {
                Log.LogError($"[ERROR] LateUpdate frame {_frameCount}: {ex}");
                enabled = false;
            }
        }

        private void TrackBoneDeltas()
        {
            if (_trackedBones == null) return;

            for (int i = 0; i < _trackedBones.Length; i++)
            {
                ref var snap = ref _trackedBones[i];
                if (snap.Bone == null) continue;

                float posDelta = (snap.Bone.localPosition - snap.PreviousLocalPosition).magnitude;
                float rotDelta = Quaternion.Angle(snap.Bone.localRotation, snap.PreviousLocalRotation);

                snap.TotalPosDelta += posDelta;
                snap.TotalRotDelta += rotDelta;
                snap.SumPosSquared += (double)posDelta * posDelta;
                snap.SumRotSquared += (double)rotDelta * rotDelta;
                snap.SampleCount++;

                if (posDelta > snap.MaxPosDelta) snap.MaxPosDelta = posDelta;
                if (rotDelta > snap.MaxRotDelta) snap.MaxRotDelta = rotDelta;

                snap.LastPosDelta = posDelta;
                snap.LastRotDelta = rotDelta;

                snap.PreviousLocalPosition = snap.Bone.localPosition;
                snap.PreviousLocalRotation = snap.Bone.localRotation;
            }
        }

        private void LogFrameData()
        {
            if (_trackedBones == null || _trackedBones.Length == 0)
            {
                LogAnimatorState();
                return;
            }

            for (int i = 0; i < _trackedBones.Length; i++)
            {
                ref var snap = ref _trackedBones[i];
                if (snap.Bone == null) continue;

                Log.LogInfo(
                    $"Frame {_frameCount} | dt={Time.deltaTime:F4} | fixedDt={Time.fixedDeltaTime:F4} | " +
                    $"{snap.Name}: dPos={snap.LastPosDelta:F6} dRot={snap.LastRotDelta:F3}\u00b0");
            }
        }

        private void LogAnimatorState()
        {
            if (_animator == null) return;

            try
            {
                var stateInfo = _animator.GetCurrentAnimatorStateInfo(0);
                Log.LogInfo(
                    $"Frame {_frameCount} | dt={Time.deltaTime:F4} | fixedDt={Time.fixedDeltaTime:F4} | " +
                    $"AnimState: hash={stateInfo.fullPathHash} " +
                    $"normalizedTime={stateInfo.normalizedTime:F3} " +
                    $"speed={stateInfo.speed:F3} " +
                    $"length={stateInfo.length:F3}");
            }
            catch (Exception ex)
            {
                Log.LogWarning($"Could not read AnimatorStateInfo: {ex.Message}");
            }
        }

        private void LogSummary()
        {
            Log.LogInfo("=== DIAGNOSTICS SUMMARY ===");
            Log.LogInfo($"Total frames tracked: {_frameCount}");
            Log.LogInfo($"Time.fixedDeltaTime = {Time.fixedDeltaTime:F4} ({1f / Time.fixedDeltaTime:F0}Hz)");

            LogAnimatorState();

            if (_trackedBones == null || _trackedBones.Length == 0)
            {
                Log.LogInfo("No bones were tracked.");
                Log.LogInfo("=== END SUMMARY ===");
                return;
            }

            for (int i = 0; i < _trackedBones.Length; i++)
            {
                ref var snap = ref _trackedBones[i];
                if (snap.SampleCount == 0) continue;

                float avgPos = snap.TotalPosDelta / snap.SampleCount;
                float avgRot = snap.TotalRotDelta / snap.SampleCount;

                double posVariance = (snap.SumPosSquared / snap.SampleCount) - ((double)avgPos * avgPos);
                double rotVariance = (snap.SumRotSquared / snap.SampleCount) - ((double)avgRot * avgRot);
                float posStdDev = (float)Math.Sqrt(Math.Max(0.0, posVariance));
                float rotStdDev = (float)Math.Sqrt(Math.Max(0.0, rotVariance));

                Log.LogInfo(
                    $"  Bone \"{snap.Name}\": " +
                    $"avgDPos={avgPos:F6} maxDPos={snap.MaxPosDelta:F6} stdDPos={posStdDev:F6} | " +
                    $"avgDRot={avgRot:F3}\u00b0 maxDRot={snap.MaxRotDelta:F3}\u00b0 stdDRot={rotStdDev:F3}\u00b0 | " +
                    $"samples={snap.SampleCount}");
            }

            Log.LogInfo("=== END SUMMARY ===");
        }
    }
}
