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
                // __instance IS the VMount MonoBehaviour on the mount root
                var mountRoot = (__instance as MonoBehaviour)?.gameObject;
                if (mountRoot == null) return;

                var animator = mountRoot.GetComponentInChildren<Animator>();
                if (animator == null) return;

                var diag = mountRoot.AddComponent<MountDiagnostics>();
                diag.Initialize(animator, mountRoot);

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
}
