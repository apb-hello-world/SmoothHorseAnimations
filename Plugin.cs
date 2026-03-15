using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace SmoothHorseAnimations
{
    [BepInPlugin("com.smoothhorse.taintedgrail", "Smooth Horse Animations", "1.1.0")]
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

                var smoother = mountRoot.AddComponent<MountSmoother>();
                smoother.Setup(mountRoot);
            }
            catch (System.Exception ex)
            {
                BepInEx.Logging.Logger.CreateLogSource("SmoothHorse")
                    .LogError($"VMount.OnInitialize postfix failed: {ex}");
            }
        }
    }

    [HarmonyPatch(typeof(Awaken.TG.Main.Fights.Mounts.VMount), "ToggleMountState")]
    public static class VMount_ToggleMountState_Patch
    {
        static void Postfix(object __instance, bool mounted)
        {
            try
            {
                var mountRoot = (__instance as MonoBehaviour)?.gameObject;
                if (mountRoot == null) return;

                var smoother = mountRoot.GetComponent<MountSmoother>();
                if (smoother == null) return;

                if (mounted)
                    smoother.OnMounted();
                else
                    smoother.OnDismounted();
            }
            catch (System.Exception ex)
            {
                BepInEx.Logging.Logger.CreateLogSource("SmoothHorse")
                    .LogError($"VMount.ToggleMountState postfix failed: {ex}");
            }
        }
    }

    [HarmonyPatch(typeof(Awaken.Kandra.Managers.RigManager), "CollectBoneMatrices")]
    public static class RigManager_CollectBoneMatrices_Patch
    {
        static void Prefix()
        {
            MountSmoother.ApplyAllInterpolations();
        }
    }
}
