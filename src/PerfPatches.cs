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
using System.Collections;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace PoE2PerfFix
{
    /// <summary>
    /// Modular, toggleable Harmony patches targeting potential session degradation
    /// in Pillars of Eternity II: Deadfire (v5.1.0 / Unity 2019.4.41).
    /// </summary>
    internal static class PerfPatches
    {
        public static long TotalAbilitiesPurged;
        public static long TotalAttacksPurged;
        public static long TotalConsumablesPurged;
        public static long TotalOnyxPurged;
        public static long TotalTogglesPurged;
        public static long TotalPrefabsCleared;
        public static long TotalEventsPurged;
        public static long TotalGlossaryCleared;
        public static long TotalFadingPurged;
        public static long TotalSceneCleanups;
        public static long TotalManualCleanups;

        public const int GlossaryCacheTrimThreshold = 1500;

        private static int _lastManagerGc = -1;
        private static int _lastOnyxGc = -1;
        private static float _nextOnyxSweep;
        private static int _toggleFrameCounter;
        private static bool _manualCleanupRunning;

        public static void ApplyAll(Harmony harmony)
        {
            GameReflector.Initialize();

            if (Plugin.DisableVisitedScenesInMemory.Value)
            {
                GameReflector.SetSceneStreamingDisabled();
                Plugin.Log.LogInfo("[PoE2PerfFix] SceneLoadManager.s_sceneStreamingMode set to Disabled (0).");
            }

            if (Plugin.FixOnyxRegistryLeak.Value && GameReflector.GetOnyxRegistry() == null)
                Plugin.Log.LogWarning("[PoE2PerfFix] OnyxObject.s_allObjects unavailable; registry cleanup skipped.");

            TryPatch(
                harmony,
                GameReflector.TypeConditionalToggleManager,
                "ResetBetweenSceneLoads",
                null,
                new HarmonyMethod(typeof(PerfPatches), "ConditionalToggleManager_ResetBetweenSceneLoads_Postfix")
            );

            TryPatch(
                harmony,
                GameReflector.TypeConditionalToggleManager,
                "OnyxUpdate",
                null,
                new HarmonyMethod(typeof(PerfPatches), "ConditionalToggleManager_OnyxUpdate_Postfix")
            );

            TryPatch(
                harmony,
                GameReflector.TypeGameState,
                "HandleBeginLevelSwitch",
                null,
                new HarmonyMethod(typeof(PerfPatches), "GameState_HandleBeginLevelSwitch_Postfix")
            );

            TryPatch(
                harmony,
                GameReflector.TypeGameState,
                "FinalizeLevelLoad",
                null,
                new HarmonyMethod(typeof(PerfPatches), "GameState_FinalizeLevelLoad_Postfix")
            );

            TryPatch(
                harmony,
                GameReflector.TypeUIAbilityBar,
                "OnyxDestroy",
                null,
                new HarmonyMethod(typeof(PerfPatches), "UIAbilityBar_OnyxDestroy_Postfix")
            );
        }

        internal static void TryPatch(Harmony harmony, Type targetType, string methodName, HarmonyMethod prefix,
            HarmonyMethod postfix, HarmonyMethod finalizer = null)
        {
            try
            {
                if (targetType == null)
                {
                    Plugin.Log.LogWarning("[PoE2PerfFix] Skipping patch; type not found for method: " + methodName);
                    return;
                }
                MethodInfo target = targetType.GetMethod(
                    methodName,
                    BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
                );
                if (target == null)
                {
                    Plugin.Log.LogWarning("[PoE2PerfFix] Method not found: " + targetType.FullName + "::" + methodName);
                    return;
                }
                harmony.Patch(target, prefix, postfix, null, finalizer, null);
                Plugin.Log.LogInfo("[PoE2PerfFix] Patched " + targetType.FullName + "::" + methodName);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError("[PoE2PerfFix] Failed to patch " + (targetType != null ? targetType.FullName : "null") + "::" + methodName + " -> " + ex);
            }
        }

        // Called on the main thread at HUD sample time, even with telemetry disabled.
        // No new dead short weak targets are expected between collections.
        public static void CheckForCollection()
        {
            if (_manualCleanupRunning) return;
            int gc = GC.CollectionCount(0);
            bool sweepOnyx = Plugin.FixOnyxRegistryLeak.Value && gc != _lastOnyxGc
                && Time.realtimeSinceStartup >= _nextOnyxSweep;
            if (gc == _lastManagerGc && !sweepOnyx) return;
            if (GameReflector.IsLoading()) return;

            if (gc != _lastManagerGc) PurgeManagers(gc, false);
            if (sweepOnyx && !GameReflector.GetInCombat()) PurgeOnyxRegistry(gc);
        }

        private static void PurgeManagers(int gc, bool manual)
        {
            if (manual || Plugin.FixAbilityManagerLeak.Value)
                TotalAbilitiesPurged += WeakRegistry.Purge(GameReflector.GetAbilitiesList());
            if (manual || Plugin.FixAttackManagerLeak.Value)
                TotalAttacksPurged += WeakRegistry.Purge(GameReflector.GetAttacksList());
            if (manual || Plugin.OptimizeItemManager.Value)
                TotalConsumablesPurged += WeakRegistry.Purge(GameReflector.GetConsumablesList());
            _lastManagerGc = gc;
        }

        private static void PurgeOnyxRegistry(int gc)
        {
            if (!Plugin.FixOnyxRegistryLeak.Value) return;
            TotalOnyxPurged += WeakRegistry.Purge(GameReflector.GetOnyxRegistry());
            _lastOnyxGc = gc;
            _nextOnyxSweep = Time.realtimeSinceStartup + 60f;
        }

        /// <summary>
        /// Purges destroyed UnityEngine.Object entries (== null) from a ConditionalToggle list.
        /// </summary>
        public static int PurgeNullUnityObjects(IList list)
        {
            if (list == null || list.Count == 0) return 0;
            int removed = 0;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                UnityEngine.Object obj = list[i] as UnityEngine.Object;
                if (obj == null)
                {
                    list.RemoveAt(i);
                    removed++;
                }
            }
            return removed;
        }

        public static int GetPrefabCacheTotalCount()
        {
            int total = 0;
            int c;
            c = GameReflector.GetCollectionCount(GameReflector.FieldEffectsPrefabCache);
            if (c > 0) total += c;
            c = GameReflector.GetCollectionCount(GameReflector.FieldProjectilePrefabCache);
            if (c > 0) total += c;
            c = GameReflector.GetCollectionCount(GameReflector.FieldTrapPrefabCache);
            if (c > 0) total += c;
            return total;
        }

        public static int ClearResourcePrefabCaches(bool forceClear = true)
        {
            int maxEntries = Plugin.PrefabCacheMaxEntries != null ? Plugin.PrefabCacheMaxEntries.Value : 0;
            if (!forceClear && maxEntries > 0 && GetPrefabCacheTotalCount() <= maxEntries)
                return 0;

            int cleared = 0;
            cleared += ClearStaticDictionary(GameReflector.FieldEffectsPrefabCache);
            cleared += ClearStaticDictionary(GameReflector.FieldProjectilePrefabCache);
            cleared += ClearStaticDictionary(GameReflector.FieldTrapPrefabCache);
            TotalPrefabsCleared += cleared;
            return cleared;
        }

        private static int ClearStaticDictionary(FieldInfo field)
        {
            if (field == null) return 0;
            try
            {
                IDictionary dict = field.GetValue(null) as IDictionary;
                if (dict != null && dict.Count > 0)
                {
                    int c = dict.Count;
                    dict.Clear();
                    return c;
                }
            }
            catch { }
            return 0;
        }

        public static void CleanStaticUIEventDeadTargets()
        {
            TryCleanOnyxEvent(GameReflector.FieldOnCurrentFilterChanged);
            TryCleanOnyxEvent(GameReflector.FieldTacticalOnTurnStart);
            try
            {
                Type gameInput = GameReflector.GameAssembly != null ? GameReflector.GameAssembly.GetType("Game.GameInput", false) : null;
                if (gameInput != null)
                {
                    FieldInfo f = gameInput.GetField("OnInputTypeChanged", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    TryCleanOnyxEvent(f);
                }
            }
            catch { }
        }

        public static int CleanAllStaticOnyxEvents()
        {
            GameReflector.StaticOnyxEventAccessor[] accessors = GameReflector.StaticOnyxEvents;
            if (accessors == null || accessors.Length == 0) return 0;

            int purged = 0;
            for (int i = 0; i < accessors.Length; i++)
            {
                GameReflector.StaticOnyxEventAccessor acc = accessors[i];
                try
                {
                    object ev = acc.EventField.GetValue(null);
                    if (ev == null) continue;
                    if (acc.IsTriggeringField != null && (bool)acc.IsTriggeringField.GetValue(ev))
                        continue;

                    IEnumerable delegates = acc.DelegatesField.GetValue(ev) as IEnumerable;
                    if (delegates == null) continue;

                    int deadInEvent = 0;
                    foreach (object item in delegates)
                    {
                        Delegate del = item as Delegate;
                        if (del == null)
                        {
                            deadInEvent++;
                            continue;
                        }
                        UnityEngine.Object target = del.Target as UnityEngine.Object;
                        if (!ReferenceEquals(del.Target, null) && del.Target is UnityEngine.Object && target == null)
                            deadInEvent++;
                    }

                    if (deadInEvent > 0)
                    {
                        acc.CleanMethod.Invoke(ev, null);
                        purged += deadInEvent;
                    }
                }
                catch { }
            }

            TotalEventsPurged += purged;
            return purged;
        }

        public static int TrimGlossaryCache(bool forceClear)
        {
            if (GameReflector.FieldGlossaryCachedResults == null) return 0;
            try
            {
                IDictionary dict = GameReflector.FieldGlossaryCachedResults.GetValue(null) as IDictionary;
                if (dict != null && dict.Count > 0 && (forceClear || dict.Count > GlossaryCacheTrimThreshold))
                {
                    int c = dict.Count;
                    dict.Clear();
                    TotalGlossaryCleared += c;
                    return c;
                }
            }
            catch { }
            return 0;
        }

        public static int PurgeFadingEffects()
        {
            if (GameReflector.FieldFadingEffects == null) return 0;
            try
            {
                IList list = GameReflector.FieldFadingEffects.GetValue(null) as IList;
                int removed = PurgeNullUnityObjects(list);
                TotalFadingPurged += removed;
                return removed;
            }
            catch { return 0; }
        }

        private static void TryCleanOnyxEvent(FieldInfo staticEventField)
        {
            if (staticEventField == null) return;
            try
            {
                object ev = staticEventField.GetValue(null);
                if (ev == null) return;
                MethodInfo clean = ev.GetType().GetMethod("CleanMissingTargets", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (clean != null) clean.Invoke(ev, null);
            }
            catch { }
        }

        public static IEnumerator RunManualCleanup()
        {
            if (_manualCleanupRunning || GameReflector.IsLoading()) yield break;
            _manualCleanupRunning = true;
            try
            {
                if (TelemetryMonitor.Instance != null)
                    TelemetryMonitor.Instance.LogCsvSnapshot("MANUAL_BEGIN");
                int pf = Plugin.ClearPrefabCachesOnSceneLoad.Value ? ClearResourcePrefabCaches(true) : 0;
                int gl = Plugin.TrimGlossaryCache.Value ? TrimGlossaryCache(true) : 0;
                int ev = 0;
                if (Plugin.CleanAllStaticOnyxEvents.Value)
                    ev = CleanAllStaticOnyxEvents();
                else if (Plugin.FixUIEventLeaks.Value)
                    CleanStaticUIEventDeadTargets();
                int fd = PurgeFadingEffects();
                HotPathPatches.OnSceneTransition();
                UiAndAbilityPatches.OnSceneTransition();

                // Unloading is asynchronous. Only inspect weak targets after it finishes.
                yield return Resources.UnloadUnusedAssets();
                if (GameReflector.IsLoading()) yield break;
                GC.Collect();
                int gc = GC.CollectionCount(0);
                long ab = TotalAbilitiesPurged, at = TotalAttacksPurged, cs = TotalConsumablesPurged, onyx = TotalOnyxPurged;
                PurgeManagers(gc, true);
                PurgeOnyxRegistry(gc);
                int tg = PurgeConditionalToggleNulls();
                if (GameReflector.MethodRemoveNullEntriesFromAssetCache != null)
                    GameReflector.MethodRemoveNullEntriesFromAssetCache.Invoke(null, null);

                TotalManualCleanups++;
                Plugin.Log.LogInfo(string.Format(
                    "[PoE2PerfFix] Manual cleanup complete: abilities={0}, attacks={1}, consumables={2}, toggles={3}, prefabs={4}, onyx={5}, events={6}, glossary={7}, fading={8}",
                    TotalAbilitiesPurged - ab, TotalAttacksPurged - at, TotalConsumablesPurged - cs, tg, pf, TotalOnyxPurged - onyx, ev, gl, fd));
                if (TelemetryMonitor.Instance != null)
                    TelemetryMonitor.Instance.LogCsvSnapshot("MANUAL_PURGE");
            }
            finally
            {
                _manualCleanupRunning = false;
            }
        }

        private static int PurgeConditionalToggleNulls(object instance = null)
        {
            int removed = 0;
            try
            {
                if (instance == null && GameReflector.PropConditionalToggleManagerInstance != null)
                    instance = GameReflector.PropConditionalToggleManagerInstance.GetValue(null, null);
                UnityEngine.Object inst = instance as UnityEngine.Object;
                if (inst == null) return 0;

                if (GameReflector.FieldActiveToggleList != null)
                    removed += PurgeNullUnityObjects(GameReflector.FieldActiveToggleList.GetValue(inst) as IList);
                if (GameReflector.FieldInactiveToggleList != null)
                    removed += PurgeNullUnityObjects(GameReflector.FieldInactiveToggleList.GetValue(inst) as IList);
                if (GameReflector.FieldScriptInactiveToggleList != null)
                    removed += PurgeNullUnityObjects(GameReflector.FieldScriptInactiveToggleList.GetValue(inst) as IList);
            }
            catch { }
            TotalTogglesPurged += removed;
            return removed;
        }

        // --- Harmony Patch Callbacks ---

        private static void ConditionalToggleManager_ResetBetweenSceneLoads_Postfix(object __instance)
        {
            if (Plugin.FixConditionalToggleLeak.Value)
                PurgeConditionalToggleNulls(__instance);
        }

        private static void ConditionalToggleManager_OnyxUpdate_Postfix(object __instance)
        {
            if (!Plugin.FixConditionalToggleLeak.Value || __instance == null) return;
            _toggleFrameCounter++;
            if (_toggleFrameCounter < 120) return;
            _toggleFrameCounter = 0;

            PurgeConditionalToggleNulls(__instance);
        }

        private static void GameState_HandleBeginLevelSwitch_Postfix()
        {
            TotalSceneCleanups++;

            if (Plugin.DisableVisitedScenesInMemory.Value)
                GameReflector.SetSceneStreamingDisabled();

            if (Plugin.ClearPrefabCachesOnSceneLoad.Value)
                ClearResourcePrefabCaches(false);
        }

        private static void GameState_FinalizeLevelLoad_Postfix()
        {
            // The old scene's Unity objects are now destroyed, unlike at switch start.
            HotPathPatches.OnSceneTransition();
            UiAndAbilityPatches.OnSceneTransition();
            if (Plugin.CleanAllStaticOnyxEvents.Value)
                CleanAllStaticOnyxEvents();
            else if (Plugin.FixUIEventLeaks.Value)
                CleanStaticUIEventDeadTargets();
            if (Plugin.TrimGlossaryCache.Value)
                TrimGlossaryCache(false);
            PurgeFadingEffects();
            if (Plugin.FixConditionalToggleLeak.Value)
                PurgeConditionalToggleNulls();

            if (Plugin.ForceGcOnSceneTransition.Value)
                GC.Collect();

            int gc = GC.CollectionCount(0);
            PurgeManagers(gc, false);
            PurgeOnyxRegistry(gc);

            if (TelemetryMonitor.Instance != null)
                TelemetryMonitor.Instance.LogCsvSnapshot("SCENE_LOAD");
        }

        private static void UIAbilityBar_OnyxDestroy_Postfix(object __instance)
        {
            if (!Plugin.FixUIEventLeaks.Value || __instance == null) return;
            try
            {
                if (GameReflector.FieldTacticalOnTurnStart == null || GameReflector.MethodAbilityBarOnTurnStart == null)
                    return;
                object onTurnStartEvent = GameReflector.FieldTacticalOnTurnStart.GetValue(null);
                if (onTurnStartEvent == null) return;

                Type aiControllerType = GameReflector.GameAssembly.GetType("Game.AIController", false);
                if (aiControllerType == null) return;

                Type actionType = typeof(Action<>).MakeGenericType(aiControllerType);
                Delegate del = Delegate.CreateDelegate(actionType, __instance, GameReflector.MethodAbilityBarOnTurnStart, false);
                if (del != null)
                {
                    MethodInfo unsub = onTurnStartEvent.GetType().GetMethod("Unsubscribe", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (unsub != null) unsub.Invoke(onTurnStartEvent, new object[] { del });
                }
            }
            catch { }
        }
    }
}
