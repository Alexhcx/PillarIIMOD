/*
    Copyright (C) 2026 alexhcx

    This program is free software: you can redistribute it and/or modify
    it under the terms of the GNU General Public License as published by
    the Free Software Foundation, either version 3 of the License, or
    (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program.  If not, see <https://www.gnu.org/licenses/>.

    Contact: ale.df.hc@gmail.com
*/

using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace PoE2PerfFix
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.poe2.perffix";
        public const string PluginName = "PoE2 Session Performance Fix & Telemetry";
        public const string PluginVersion = "1.7.1";

        internal static ManualLogSource Log;

        // Telemetry Config
        internal static ConfigEntry<bool> EnableOverlay;
        internal static ConfigEntry<bool> EnableCpuProfiler;
        internal static ConfigEntry<float> ProfilerLogIntervalSeconds;
        internal static ConfigEntry<bool> EnableCsvLogging;
        internal static ConfigEntry<float> CsvIntervalSeconds;
        internal static ConfigEntry<int> CsvMaxSizeMB;
        internal static ConfigEntry<ControllerMode> Controllers;
        internal static ConfigEntry<KeyCode> ToggleProfilerKey;
        internal static ConfigEntry<KeyCode> ToggleOverlayKey;
        internal static ConfigEntry<KeyCode> ManualCleanupKey;
        internal static ConfigEntry<KeyCode> ToggleSelectionCirclesKey;
        internal static ConfigEntry<bool> HideSelectionCircles;

        // Patch Config (every fix independently toggleable)
        internal static ConfigEntry<bool> FixAbilityManagerLeak;
        internal static ConfigEntry<bool> FixAttackManagerLeak;
        internal static ConfigEntry<bool> FixOnyxRegistryLeak;
        internal static ConfigEntry<bool> FixConditionalToggleLeak;
        internal static ConfigEntry<bool> DisableVisitedScenesInMemory;
        internal static ConfigEntry<bool> ClearPrefabCachesOnSceneLoad;
        internal static ConfigEntry<int> PrefabCacheMaxEntries;
        internal static ConfigEntry<bool> ForceGcOnSceneTransition;
        internal static ConfigEntry<bool> FixUIEventLeaks;
        internal static ConfigEntry<bool> CleanAllStaticOnyxEvents;
        internal static ConfigEntry<bool> TrimGlossaryCache;
        internal static ConfigEntry<bool> OptimizeVerletCloth;
        internal static ConfigEntry<bool> OptimizeItemManager;
        internal static ConfigEntry<bool> OptimizeAttackManager;
        internal static ConfigEntry<bool> OptimizeAbilityManager;
        internal static ConfigEntry<bool> OptimizeStatusEffectUI;
        internal static ConfigEntry<bool> OptimizePartyPortraitBar;
        internal static ConfigEntry<bool> OptimizeUIPanelSort;
        internal static ConfigEntry<bool> OptimizeCombatLogBatching;
        internal static ConfigEntry<bool> FixTownieClearBug;
        internal static ConfigEntry<bool> FixInventoryFlicker;
        internal static ConfigEntry<bool> FixShipDuelBearing;
        internal static ConfigEntry<bool> FixInactivePartyXp;

        private Harmony _harmony;
        private DateTime _configWriteTime;

        private void Awake()
        {
            Log = Logger;

            EnableOverlay = Config.Bind("Telemetry", "EnableOverlay", true,
                "Show live on-screen performance & leak telemetry HUD on startup (toggle anytime with ToggleOverlayKey).");
            EnableCpuProfiler = Config.Bind("Telemetry", "EnableCpuProfiler", false,
                "Enable per-type OnyxBehavior CPU timing in the F9 HUD on startup (zero overhead when off; toggle anytime with ToggleProfilerKey).");
            ProfilerLogIntervalSeconds = Config.Bind("Telemetry", "ProfilerLogIntervalSeconds", 15.0f,
                "Interval in seconds between [PoE2PerfFix][CPU] Top-8 breakdown snapshots written to BepInEx\\LogOutput.log while the F7 profiler is enabled (also flushes on stop/quit).");
            EnableCsvLogging = Config.Bind("Telemetry", "EnableCsvLogging", true,
                "Write periodic + scene-transition snapshots to BepInEx\\PoE2PerfFix_telemetry_v2.csv.");
            CsvIntervalSeconds = Config.Bind("Telemetry", "CsvIntervalSeconds", 10.0f,
                "Interval in seconds between periodic CSV telemetry snapshots.");
            CsvMaxSizeMB = Config.Bind("Telemetry", "CsvMaxSizeMB", 5,
                new ConfigDescription("Maximum size per telemetry CSV in MiB. Keeps one previous file.",
                    new AcceptableValueRange<int>(1, 1024)));
            Controllers = Config.Bind("Input", "Controllers", ControllerMode.All,
                "All = game default. GamepadsOnly = require XInput activity to enter gamepad mode " +
                "(helps with menu flicker from flight sticks and wheels). None = keyboard and mouse only. " +
                "After editing this file, switch back to the game to apply.");
            ToggleProfilerKey = Config.Bind("Telemetry", "ToggleProfilerKey", KeyCode.F7,
                "Hotkey to toggle the live per-type CPU profiler (displays Top 5 ms/frame consumers in the HUD).");
            ToggleOverlayKey = Config.Bind("Telemetry", "ToggleOverlayKey", KeyCode.F9,
                "Hotkey to toggle the telemetry HUD overlay.");
            ManualCleanupKey = Config.Bind("Telemetry", "ManualCleanupKey", KeyCode.F10,
                "Hotkey to manually purge dead WeakReferences, null toggles, prefab caches, UnloadUnusedAssets, and GC.Collect.");
            ToggleSelectionCirclesKey = Config.Bind("Immersion", "ToggleSelectionCirclesKey", KeyCode.F11,
                "Toggle the ground rings of active party members and companions, independently of the telemetry HUD.");
            HideSelectionCircles = Config.Bind("Immersion", "HideSelectionCircles", false,
                "Hide active party members' and companions' ground rings (whether all or only one character is selected). The hotkey saves this preference.");

            FixAbilityManagerLeak = Config.Bind("Patches", "FixAbilityManagerLeak", true,
                "Purges dead (!IsAlive) WeakReferences leaked by Game.AbilityManager.OnyxUpdate.");
            FixAttackManagerLeak = Config.Bind("Patches", "FixAttackManagerLeak", true,
                "Purges dead (!IsAlive) WeakReferences leaked by Game.AttackManager.OnyxUpdate.");
            FixOnyxRegistryLeak = Config.Bind("Patches", "FixOnyxRegistryLeak", true,
                "Remove dead weak references from OnyxObject.s_allObjects after map loads and periodically after GC outside combat.");
            FixConditionalToggleLeak = Config.Bind("Patches", "FixConditionalToggleLeak", true,
                "Remove destroyed toggles from all three ConditionalToggleManager lists, preserving live inactive objects.");
            DisableVisitedScenesInMemory = Config.Bind("Patches", "DisableVisitedScenesInMemory", true,
                "Sets SceneLoadManager.s_sceneStreamingMode = Disabled so visited maps in a zone are unloaded instead of staying in RAM (slightly longer intra-zone load times, much lower RAM/GC bloat).");
            ClearPrefabCachesOnSceneLoad = Config.Bind("Patches", "ClearPrefabCachesOnSceneLoad", true,
                "Trims ResourceManager's strong prefab caches (VFX, projectiles, traps) on scene transitions when they exceed PrefabCacheMaxEntries (and always on F10).");
            PrefabCacheMaxEntries = Config.Bind("Patches", "PrefabCacheMaxEntries", 300,
                new ConfigDescription(
                    "Maximum combined VFX + Projectile + Trap prefabs kept warm across scene transitions before clearing. " +
                    "Prevents 30-77ms first-spell reload hitches on new maps while capping RAM. Set to 0 to clear on every scene transition.",
                    new AcceptableValueRange<int>(0, 5000)));
            ForceGcOnSceneTransition = Config.Bind("Patches", "ForceGcOnSceneTransition", true,
                "Runs GC.Collect() after level load finalization to reclaim dead scene objects instead of only doing so at Main Menu.");
            FixUIEventLeaks = Config.Bind("Patches", "FixUIEventLeaks", true,
                "Cleans destroyed delegate targets from static UI events and unsubscribes UIAbilityBar from TacticalModeManager.OnTurnStart on destroy.");
            CleanAllStaticOnyxEvents = Config.Bind("Patches", "CleanAllStaticOnyxEvents", true,
                "Automatically discovers all static BaseOnyxEvent<T> fields and cleans destroyed UnityEngine.Object delegate targets on scene transitions and manual cleanup.");
            TrimGlossaryCache = Config.Bind("Patches", "TrimGlossaryCache", true,
                "Clears Glossary.s_cachedResults on scene transitions when it exceeds 1500 entries (and on F10 cleanup) to prevent unbounded string retention.");
            OptimizeVerletCloth = Config.Bind("Patches", "OptimizeVerletCloth", true,
                "Skips Game.VerletCloth simulation and mesh re-uploads when off-screen or while the game is paused (keeping Inventory/Character Creation paperdoll cloth active).");
            OptimizeItemManager = Config.Bind("Patches", "OptimizeItemManager", true,
                "Tracks only consumables with an active pickpocket trigger timer instead of scanning ~1000+ WeakReferences every frame, preserves WorldTime low-frequency updates, and purges dead consumable WeakReferences.");
            OptimizeAttackManager = Config.Bind("Patches", "OptimizeAttackManager", true,
                "Tracks only active attacks (Entered/Independent) instead of scanning ~1000+ idle attack WeakReferences every frame.");
            OptimizeAbilityManager = Config.Bind("Patches", "OptimizeAbilityManager", true,
                "Optimizes AbilityManager.OnyxUpdate with single WeakReference deref, per-frame Owner.activeInHierarchy caching, single Time.deltaTime read, and 15 Hz staggered throttling for idle out-of-combat non-party NPC abilities.");
            OptimizeStatusEffectUI = Config.Bind("Patches", "OptimizeStatusEffectUI", true,
                "Skips per-frame LINQ/string/TMPro rebuilds in UIStatusEffectBundleLine.RefreshDynamic when bundle, displayed duration (0.1s), suspended state, and advanced mode are unchanged.");
            OptimizePartyPortraitBar = Config.Bind("Patches", "OptimizePartyPortraitBar", true,
                "Skips redundant per-frame SetActive/SetPartyMember/CompressPortraits calls in UIPartyPortraitBar.RefreshPortraits when the active party slots are unchanged. Automatically skipped when Unity Console: Reforged is detected. Restart to apply.");
            OptimizeUIPanelSort = Config.Bind("Patches", "OptimizeUIPanelSort", true,
                "Caches the Comparison<UIWidget> delegate in UIPanel.OnyxLateUpdate to avoid per-sort delegate allocations. Restart to apply.");
            OptimizeCombatLogBatching = Config.Bind("Patches", "OptimizeCombatLogBatching", true,
                "Fast-paths Console.ProcessBatched to skip LINQ GroupBy allocations when no batchable combat messages are queued.");
            FixTownieClearBug = Config.Bind("Patches", "FixTownieClearBug", true,
                "Fixes the vanilla bug in TownieScheduleManager.ClearTownies(int count) where the cleared counter is never incremented, preventing partial schedule reductions from wiping all townies at once.");
            FixInventoryFlicker = Config.Bind("Patches", "FixInventoryFlicker", true,
                "Use single-sample inventory preview buffers and keep preview meshes updating. Restart to apply.");
            FixShipDuelBearing = Config.Bind("Patches", "FixShipDuelBearing", true,
                "Fix naval dial initialization and animate turns and sailing using live duel results. Restart to apply.");
            FixInactivePartyXp = Config.Bind("Patches", "FixInactivePartyXp", true,
                "Fix vanilla bug where inactive companions receive compounding reduced XP (90%, 81%, 72.9%...) so every inactive companion receives the same configured percentage.");

            try
            {
                _harmony = new Harmony(PluginGuid);
                PerfPatches.ApplyAll(_harmony);
                HotPathPatches.ApplyAll(_harmony);
                UiAndAbilityPatches.ApplyAll(_harmony);
                OnyxProfiler.Apply(_harmony);
                VisualFixes.Apply(_harmony);
                InputFilter.Apply(_harmony);
                InactivePartyXpFix.Apply(_harmony);
            }
            catch (Exception ex)
            {
                Log.LogError("[PoE2PerfFix] Fatal error applying Harmony patches: " + ex);
            }

            try
            {
                GameObject host = new GameObject("PoE2PerfFix_TelemetryHost");
                DontDestroyOnLoad(host);
                host.hideFlags = HideFlags.HideAndDontSave;
                host.AddComponent<TelemetryMonitor>();
                host.AddComponent<SelectionCircleToggle>();
            }
            catch (Exception ex)
            {
                Log.LogError("[PoE2PerfFix] Failed to initialize TelemetryMonitor: " + ex);
            }

            MonoGcNative.GcSnapshot gc = MonoGcNative.Capture();
            Log.LogInfo(string.Format(
                "[PoE2PerfFix] v{0} loaded. Mono GC Incremental={1} (TimeSlice={2:0.0}ms), Heap={3:0.0}MB, StaticOnyxEvents={4}",
                PluginVersion, gc.NativeAvailable ? gc.IsIncremental.ToString() : "unknown",
                gc.TimeSliceMs, gc.HeapBytes / (1024.0 * 1024.0), GameReflector.StaticOnyxEvents.Length));
        }

        // BepInEx 5 does not watch .cfg files. Reload on focus rather than
        // polling the disk every frame or requiring a separate config manager.
        private void OnApplicationFocus(bool focused)
        {
            if (!focused || Controllers == null) return;
            try
            {
                DateTime modified = File.GetLastWriteTimeUtc(Config.ConfigFilePath);
                if (modified == _configWriteTime || !File.Exists(Config.ConfigFilePath)) return;
                bool autoSave = Config.SaveOnConfigSet;
                try
                {
                    Config.SaveOnConfigSet = false;
                    Config.Reload();
                    _configWriteTime = modified;
                }
                finally { Config.SaveOnConfigSet = autoSave; }
            }
            catch (Exception ex)
            {
                Log.LogWarning("[PoE2PerfFix] Could not reload settings: " + ex.Message);
            }
        }
    }
}
