using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace PoE2PerfFix
{
    /// <summary>
    /// Modular, toggleable Harmony patches targeting the verified session-degradation root causes
    /// in Pillars of Eternity II: Deadfire (v5.1.0 / Unity 2019.4.41).
    /// </summary>
    internal static class PerfPatches
    {
        public static long TotalAbilitiesPurged;
        public static long TotalAttacksPurged;
        public static long TotalTogglesPurged;
        public static long TotalPrefabsCleared;
        public static long TotalSceneCleanups;
        public static long TotalManualCleanups;

        private static int _abilityFrameCounter;
        private static int _attackFrameCounter;
        private static int _toggleFrameCounter;

        public static void ApplyAll(Harmony harmony)
        {
            GameReflector.Initialize();

            if (Plugin.DisableVisitedScenesInMemory.Value)
            {
                GameReflector.SetSceneStreamingDisabled();
                Plugin.Log.LogInfo("[PoE2PerfFix] SceneLoadManager.s_sceneStreamingMode set to Disabled (0).");
            }

            TryPatch(
                harmony,
                GameReflector.TypeAbilityManager,
                "OnyxUpdate",
                null,
                new HarmonyMethod(typeof(PerfPatches), "AbilityManager_OnyxUpdate_Postfix")
            );

            TryPatch(
                harmony,
                GameReflector.TypeAttackManager,
                "OnyxUpdate",
                null,
                new HarmonyMethod(typeof(PerfPatches), "AttackManager_OnyxUpdate_Postfix")
            );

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

        private static void TryPatch(Harmony harmony, Type targetType, string methodName, HarmonyMethod prefix, HarmonyMethod postfix)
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
                harmony.Patch(target, prefix, postfix);
                Plugin.Log.LogInfo("[PoE2PerfFix] Patched " + targetType.FullName + "::" + methodName);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError("[PoE2PerfFix] Failed to patch " + (targetType != null ? targetType.FullName : "null") + "::" + methodName + " -> " + ex);
            }
        }

        /// <summary>
        /// Purges dead WeakReference entries (!IsAlive || Target == null) from a static List<WeakReference>.
        /// </summary>
        public static int PurgeDeadWeakRefs(List<WeakReference> list)
        {
            if (list == null || list.Count == 0) return 0;
            int removed = 0;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                WeakReference wr = list[i];
                if (wr == null || !wr.IsAlive || wr.Target == null)
                {
                    list.RemoveAt(i);
                    removed++;
                }
            }
            return removed;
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

        public static int ClearResourcePrefabCaches()
        {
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

        public static void RunManualCleanup()
        {
            TotalManualCleanups++;
            int ab = PurgeDeadWeakRefs(GameReflector.GetAbilitiesList());
            int at = PurgeDeadWeakRefs(GameReflector.GetAttacksList());
            TotalAbilitiesPurged += ab;
            TotalAttacksPurged += at;

            int tg = PurgeConditionalToggleNulls();
            int pf = Plugin.ClearPrefabCachesOnSceneLoad.Value ? ClearResourcePrefabCaches() : 0;

            if (Plugin.FixUIEventLeaks.Value)
                CleanStaticUIEventDeadTargets();

            try
            {
                if (GameReflector.MethodRemoveNullEntriesFromAssetCache != null)
                    GameReflector.MethodRemoveNullEntriesFromAssetCache.Invoke(null, null);
            }
            catch { }

            Resources.UnloadUnusedAssets();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            Plugin.Log.LogInfo(string.Format(
                "[PoE2PerfFix] Manual cleanup complete: abilities={0}, attacks={1}, toggles={2}, prefabs={3}",
                ab, at, tg, pf));

            if (TelemetryMonitor.Instance != null)
                TelemetryMonitor.Instance.LogCsvSnapshot("MANUAL_PURGE");
        }

        private static int PurgeConditionalToggleNulls()
        {
            int removed = 0;
            try
            {
                if (GameReflector.PropConditionalToggleManagerInstance == null) return 0;
                UnityEngine.Object inst = GameReflector.PropConditionalToggleManagerInstance.GetValue(null, null) as UnityEngine.Object;
                if (inst == null) return 0;

                if (GameReflector.FieldActiveToggleList != null)
                    removed += PurgeNullUnityObjects(GameReflector.FieldActiveToggleList.GetValue(inst) as IList);
                if (GameReflector.FieldInactiveToggleList != null)
                    removed += PurgeNullUnityObjects(GameReflector.FieldInactiveToggleList.GetValue(inst) as IList);
            }
            catch { }
            TotalTogglesPurged += removed;
            return removed;
        }

        // --- Harmony Patch Callbacks ---

        private static void AbilityManager_OnyxUpdate_Postfix()
        {
            if (!Plugin.FixAbilityManagerLeak.Value) return;
            _abilityFrameCounter++;
            if (_abilityFrameCounter < 60) return;
            _abilityFrameCounter = 0;

            TotalAbilitiesPurged += PurgeDeadWeakRefs(GameReflector.GetAbilitiesList());
        }

        private static void AttackManager_OnyxUpdate_Postfix()
        {
            if (!Plugin.FixAttackManagerLeak.Value) return;
            _attackFrameCounter++;
            if (_attackFrameCounter < 60) return;
            _attackFrameCounter = 0;

            TotalAttacksPurged += PurgeDeadWeakRefs(GameReflector.GetAttacksList());
        }

        private static void ConditionalToggleManager_ResetBetweenSceneLoads_Postfix(object __instance)
        {
            if (!Plugin.FixConditionalToggleLeak.Value || __instance == null) return;
            try
            {
                IList activeList = GameReflector.FieldActiveToggleList != null
                    ? GameReflector.FieldActiveToggleList.GetValue(__instance) as IList
                    : null;
                if (activeList != null)
                {
                    if (Plugin.DisableVisitedScenesInMemory.Value)
                    {
                        // When visited scenes are not cached in RAM, all previous scene toggles are unloaded.
                        // Only keep toggles that still live on DontDestroyOnLoad objects; drop scene toggles & nulls.
                        int removed = 0;
                        for (int i = activeList.Count - 1; i >= 0; i--)
                        {
                            Component comp = activeList[i] as Component;
                            if (comp == null || comp.gameObject == null || !comp.gameObject.activeInHierarchy)
                            {
                                activeList.RemoveAt(i);
                                removed++;
                            }
                        }
                        TotalTogglesPurged += removed;
                    }
                    else
                    {
                        TotalTogglesPurged += PurgeNullUnityObjects(activeList);
                    }
                }
            }
            catch { }
        }

        private static void ConditionalToggleManager_OnyxUpdate_Postfix(object __instance)
        {
            if (!Plugin.FixConditionalToggleLeak.Value || __instance == null) return;
            _toggleFrameCounter++;
            if (_toggleFrameCounter < 120) return;
            _toggleFrameCounter = 0;

            try
            {
                if (GameReflector.FieldActiveToggleList != null)
                    TotalTogglesPurged += PurgeNullUnityObjects(GameReflector.FieldActiveToggleList.GetValue(__instance) as IList);
                if (GameReflector.FieldInactiveToggleList != null)
                    TotalTogglesPurged += PurgeNullUnityObjects(GameReflector.FieldInactiveToggleList.GetValue(__instance) as IList);
            }
            catch { }
        }

        private static void GameState_HandleBeginLevelSwitch_Postfix()
        {
            TotalSceneCleanups++;

            if (Plugin.DisableVisitedScenesInMemory.Value)
                GameReflector.SetSceneStreamingDisabled();

            if (Plugin.FixAbilityManagerLeak.Value)
                TotalAbilitiesPurged += PurgeDeadWeakRefs(GameReflector.GetAbilitiesList());

            if (Plugin.FixAttackManagerLeak.Value)
                TotalAttacksPurged += PurgeDeadWeakRefs(GameReflector.GetAttacksList());

            if (Plugin.FixConditionalToggleLeak.Value)
                PurgeConditionalToggleNulls();

            if (Plugin.ClearPrefabCachesOnSceneLoad.Value)
                ClearResourcePrefabCaches();

            if (Plugin.FixUIEventLeaks.Value)
                CleanStaticUIEventDeadTargets();
        }

        private static void GameState_FinalizeLevelLoad_Postfix()
        {
            if (Plugin.FixAbilityManagerLeak.Value)
                TotalAbilitiesPurged += PurgeDeadWeakRefs(GameReflector.GetAbilitiesList());

            if (Plugin.FixAttackManagerLeak.Value)
                TotalAttacksPurged += PurgeDeadWeakRefs(GameReflector.GetAttacksList());

            if (Plugin.FixConditionalToggleLeak.Value)
                PurgeConditionalToggleNulls();

            if (Plugin.ForceGcOnSceneTransition.Value)
            {
                GC.Collect();
            }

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
