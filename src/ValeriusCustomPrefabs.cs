using BepInEx;
using HarmonyLib;
using Jotunn.Managers;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    [BepInPlugin(PluginGUID, PluginName, PluginVersion)]
    [BepInDependency(Jotunn.Main.ModGuid)]
    internal class ValeriusCustomPrefabs : BaseUnityPlugin
    {
        public const string PluginGUID = ModInfo.Guid;
        public const string PluginName = ModInfo.Name;
        public const string PluginVersion = ModInfo.Version;
        internal static ValeriusCustomPrefabs Instance;

        private void Awake()
        {
            Instance = this;
            gameObject.AddComponent<TerrainUpdateScheduler>();
            gameObject.AddComponent<HazardUpdateScheduler>();
            gameObject.AddComponent<TerrainMenu>();
            gameObject.AddComponent<SculptTool>();
            gameObject.AddComponent<SnapCalibrationController>();
            new Harmony(PluginGUID).PatchAll();
            PrefabManager.OnVanillaPrefabsAvailable += InvisibleBarriers.Register;
            PrefabManager.OnVanillaPrefabsAvailable += DungeonMarkers.Register;
            PrefabManager.OnVanillaPrefabsAvailable += TerrainRegistry.Register;
            PrefabManager.OnVanillaPrefabsAvailable += SculptRegistry.Register;
            PrefabManager.OnVanillaPrefabsAvailable += DungeonEntranceRegistry.Register;
        }
    }

}
