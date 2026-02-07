using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace SmoothHorseAnimations
{
    [BepInPlugin("com.smoothhorse.taintedgrail", "Smooth Horse Animations", "1.0.0")]
    [BepInDependency("BetterMounts", BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        private void Awake()
        {
            new Harmony("com.smoothhorse.taintedgrail").PatchAll();
            Logger.LogInfo("SmoothHorseAnimations loaded!");
        }
    }

    [HarmonyPatch(typeof(Awaken.TG.Main.Fights.Mounts.VMount), "OnInitialize")]
    [HarmonyAfter("BetterMounts")]
    public static class VMount_OnInitialize_Patch
    {
        static void Postfix(object __instance)
        {
            try
            {
                var mountRoot = (__instance as MonoBehaviour)?.gameObject;
                if (mountRoot == null) return;

                var animator = mountRoot.GetComponentInChildren<Animator>();
                if (animator == null) return;

                var smoother = mountRoot.AddComponent<MountSmoother>();
                smoother.Initialize(animator, mountRoot);
            }
            catch (System.Exception ex)
            {
                BepInEx.Logging.Logger.CreateLogSource("SmoothHorse")
                    .LogError($"VMount.OnInitialize postfix failed: {ex}");
            }
        }
    }

    /// <summary>
    /// Harmony prefix on RigManager.CollectBoneMatrices().
    /// This runs in PreLateUpdate, right BEFORE the KandraRenderer reads bone transforms
    /// via a Burst job. We apply our interpolation here so the GPU sees smoothed bones.
    /// </summary>
    [HarmonyPatch(typeof(Awaken.Kandra.Managers.RigManager), "CollectBoneMatrices")]
    public static class RigManager_CollectBoneMatrices_Patch
    {
        static void Prefix()
        {
            MountSmoother.ApplyAllInterpolations();
        }
    }
}
