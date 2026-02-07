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
                var vmountAnimator = Traverse.Create(__instance).Field("_animator").GetValue();
                if (vmountAnimator == null) return;

                var animator = Traverse.Create(vmountAnimator).Field("_animator").GetValue<Animator>();
                if (animator == null) return;

                var diag = animator.gameObject.AddComponent<MountDiagnostics>();
                diag.Initialize(animator);

                var smoother = animator.gameObject.AddComponent<MountSmoother>();
                smoother.Initialize(animator);
            }
            catch (System.Exception ex)
            {
                BepInEx.Logging.Logger.CreateLogSource("SmoothHorse")
                    .LogError($"VMount.OnInitialize postfix failed: {ex}");
            }
        }
    }
}
