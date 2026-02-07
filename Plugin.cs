using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace SmoothHorseAnimations
{
    [BepInPlugin("com.smoothhorse.taintedgrail", "Smooth Horse Animations", "1.0.0")]
    [BepInDependency("PLACEHOLDER_BETTER_MOUNTS_GUID", BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        private void Awake()
        {
            new Harmony("com.smoothhorse.taintedgrail").PatchAll();
            Logger.LogInfo("SmoothHorseAnimations loaded!");
        }
    }
}
