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
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Bootstrap;
using Game;
using Game.UI;
using HarmonyLib;
using Onyx;
using UnityEngine;

namespace PoE2PerfFix
{
    /// <summary>
    /// Pack B (Tier 2 + AbilityManager) zero-allocation UI, combat log, and
    /// AbilityManager optimizations for PoE2: Deadfire (v5.1.0).
    /// </summary>
    internal static class UiAndAbilityPatches
    {
        // --- Telemetry Counters ---
        public static long TotalStatusLinesSkipped;
        public static long TotalPortraitRefreshesSkipped;
        public static long TotalConsoleBatchesSkipped;
        public static long TotalAbilityTicksThrottled;

        // --- 1. UIStatusEffectBundleLine cache ---
        private sealed class BundleLineState
        {
            public StatusEffectBundle Bundle;
            public int Deciseconds;
            public bool Suspended;
            public bool AdvancedMode;
        }

        private static readonly Dictionary<int, BundleLineState> _bundleLineCache = new Dictionary<int, BundleLineState>(64);
        private static Func<UIStatusEffectBundleLine, StatusEffectBundle> _getLineBundle;
        private static Func<UIStatusEffectBundleLine, IAdvancedModeCapable> _getLineAdvParent;
        private static bool _statusLineReady;

        // --- 2. UIPartyPortraitBar cache ---
        private static Func<UIPartyPortraitBar, UIPartyPortrait[]> _getBarPortraits;
        private static Func<UIPartyPortraitBar, UIPartyPortrait> _getBarPrevDragLeader;
        private static Func<UIPartyPortrait, PartyMember> _getPortraitMember;
        private static bool _portraitBarReady;
        public static bool PortraitBarPatchActive { get; private set; }

        // --- 3. UIPanel cached delegate ---
        public static readonly Comparison<UIWidget> CachedWidgetComparison = UIWidget.CompareFunc;

        // --- 4. Console.ProcessBatched fast-path ---
        private static FieldInfo _fieldConsoleMessageBuffer;

        // --- 5. AbilityManager fast loop ---
        private static Func<GenericAbility, float> _getCooldownTimer;
        private static Func<GenericAbility, float> _getPerEncounterResetTimer;
        private static readonly Dictionary<int, bool> _ownerActiveCache = new Dictionary<int, bool>(160);
        private static int _abilityFrameCounter;
        private static bool _abilityManagerReady;

        public static void ApplyAll(Harmony harmony)
        {
            InitStatusEffectLine(harmony);
            InitPartyPortraitBar(harmony);
            InitUIPanelSort(harmony);
            InitConsoleBatching(harmony);
            InitAbilityManager(harmony);
        }

        public static void OnSceneTransition()
        {
            _bundleLineCache.Clear();
            _ownerActiveCache.Clear();
        }

        // =====================================================================
        // 1. Game.UI.UIStatusEffectBundleLine.OnyxUpdate — Dirty-check RefreshDynamic
        // =====================================================================
        private static void InitStatusEffectLine(Harmony harmony)
        {
            try
            {
                _getLineBundle = GameReflector.CreateFieldGetter<UIStatusEffectBundleLine, StatusEffectBundle>("m_bundle");
                _getLineAdvParent = GameReflector.CreateFieldGetter<UIStatusEffectBundleLine, IAdvancedModeCapable>("m_advancedModeParent");
                _statusLineReady = (_getLineBundle != null && _getLineAdvParent != null);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[PoE2PerfFix] UIStatusEffectBundleLine init failed: " + ex.Message);
                _statusLineReady = false;
            }

            if (!_statusLineReady) return;

            PerfPatches.TryPatch(
                harmony,
                typeof(UIStatusEffectBundleLine),
                "OnyxUpdate",
                new HarmonyMethod(typeof(UiAndAbilityPatches), "UIStatusEffectBundleLine_OnyxUpdate_Prefix"),
                null
            );
        }

        internal static int QuantizeDeciseconds(float duration)
        {
            if (duration <= 0f) return 0;
            int q = (int)System.Math.Round(duration * 10.0, MidpointRounding.AwayFromZero);
            return q <= 0 ? 1 : q;
        }

        private static bool UIStatusEffectBundleLine_OnyxUpdate_Prefix(UIStatusEffectBundleLine __instance)
        {
            if (!Plugin.OptimizeStatusEffectUI.Value || !_statusLineReady || __instance == null)
                return true;

            if (!__instance.ShowDuration)
                return false;

            StatusEffectBundle bundle = _getLineBundle(__instance);
            if (bundle == null || bundle.IsEmpty)
            {
                _bundleLineCache.Remove(__instance.GetInstanceID());
                TotalStatusLinesSkipped++;
                return false;
            }

            float dur = bundle.GetMaxDurationLeft((StatusEffectFormatMode)5, true);
            int decis = QuantizeDeciseconds(dur);

            bool suspended = false;
            ReadOnlyCollection<StatusEffectInstance> effects = bundle.StatusEffects;
            if (effects != null && effects.Count > 0 && effects[0] != null)
                suspended = effects[0].IsSuspended;

            IAdvancedModeCapable advParent = _getLineAdvParent(__instance);
            bool advMode = advParent != null && advParent.IsAdvancedMode;

            int id = __instance.GetInstanceID();
            BundleLineState state;
            if (_bundleLineCache.TryGetValue(id, out state))
            {
                if (ReferenceEquals(state.Bundle, bundle)
                    && state.Deciseconds == decis
                    && state.Suspended == suspended
                    && state.AdvancedMode == advMode)
                {
                    TotalStatusLinesSkipped++;
                    return false;
                }
            }
            else
            {
                state = new BundleLineState();
                _bundleLineCache[id] = state;
            }

            state.Bundle = bundle;
            state.Deciseconds = decis;
            state.Suspended = suspended;
            state.AdvancedMode = advMode;
            return true;
        }

        // =====================================================================
        // 2. Game.UI.UIPartyPortraitBar.RefreshPortraits — Dirty-check
        // =====================================================================
        internal static bool HasUnityConsoleReforgedOnDisk(string gameRoot)
        {
            if (string.IsNullOrEmpty(gameRoot)) return false;
            try
            {
                string modsDir = Path.Combine(gameRoot, "Mods");
                if (!Directory.Exists(modsDir)) return false;

                string defaultDll = Path.Combine(Path.Combine(modsDir, "UnityConsoleReforged"), "UnityConsole.Reforged.UMM.dll");
                if (File.Exists(defaultDll)) return true;

                string[] subdirs = Directory.GetDirectories(modsDir);
                for (int i = 0; i < subdirs.Length; i++)
                {
                    if (File.Exists(Path.Combine(subdirs[i], "UnityConsole.Reforged.UMM.dll")))
                        return true;
                }
            }
            catch
            {
                // Ignore filesystem permission/path issues during detection.
            }
            return false;
        }

        internal static bool DetectUnityConsoleReforged(out string reason)
        {
            reason = null;

            try
            {
                Dictionary<string, PluginInfo> plugins = Chainloader.PluginInfos;
                if (plugins != null)
                {
                    foreach (string key in plugins.Keys)
                    {
                        if (key != null && key.StartsWith("unityconsole.reforged", StringComparison.OrdinalIgnoreCase))
                        {
                            reason = "BepInEx plugin '" + key + "'";
                            return true;
                        }
                    }
                }
            }
            catch
            {
                // Chainloader may be uninitialized in standalone test harnesses.
            }

            try
            {
                Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < loaded.Length; i++)
                {
                    Assembly asm = loaded[i];
                    if (asm == null) continue;
                    string asmName = asm.GetName().Name;
                    if (!string.IsNullOrEmpty(asmName)
                        && asmName.StartsWith("UnityConsole.Reforged", StringComparison.OrdinalIgnoreCase))
                    {
                        reason = "loaded assembly '" + asmName + "'";
                        return true;
                    }
                }
            }
            catch
            {
                // Ignore assembly inspection errors.
            }

            try
            {
                if (HasUnityConsoleReforgedOnDisk(Paths.GameRootPath))
                {
                    reason = "UMM mod 'UnityConsole.Reforged.UMM.dll'";
                    return true;
                }
            }
            catch
            {
                // Paths.GameRootPath may be uninitialized in standalone test harnesses.
            }

            return false;
        }

        internal static bool ShouldPatchPartyPortraitBar(out string skipReason)
        {
            if (Plugin.OptimizePartyPortraitBar == null || !Plugin.OptimizePartyPortraitBar.Value)
            {
                skipReason = "disabled by config";
                return false;
            }

            string detectedReason;
            if (DetectUnityConsoleReforged(out detectedReason))
            {
                skipReason = "Unity Console: Reforged detected (" + detectedReason + ") — preserving expanded party compatibility";
                return false;
            }

            skipReason = null;
            return true;
        }

        private static void InitPartyPortraitBar(Harmony harmony)
        {
            PortraitBarPatchActive = false;

            string skipReason;
            if (!ShouldPatchPartyPortraitBar(out skipReason))
            {
                if (Plugin.Log != null)
                    Plugin.Log.LogInfo("[PoE2PerfFix] Skipping UIPartyPortraitBar::RefreshPortraits patch (" + skipReason + ").");
                return;
            }

            try
            {
                _getBarPortraits = GameReflector.CreateFieldGetter<UIPartyPortraitBar, UIPartyPortrait[]>("m_Portraits");
                _getBarPrevDragLeader = GameReflector.CreateFieldGetter<UIPartyPortraitBar, UIPartyPortrait>("m_prevDragLeader");
                _getPortraitMember = GameReflector.CreateFieldGetter<UIPartyPortrait, PartyMember>("m_partyMember");
                _portraitBarReady = (_getBarPortraits != null && _getBarPrevDragLeader != null && _getPortraitMember != null);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[PoE2PerfFix] UIPartyPortraitBar init failed: " + ex.Message);
                _portraitBarReady = false;
            }

            if (!_portraitBarReady) return;

            PerfPatches.TryPatch(
                harmony,
                typeof(UIPartyPortraitBar),
                "RefreshPortraits",
                new HarmonyMethod(typeof(UiAndAbilityPatches), "UIPartyPortraitBar_RefreshPortraits_Prefix"),
                null
            );
            PortraitBarPatchActive = true;
        }

        private static bool UIPartyPortraitBar_RefreshPortraits_Prefix(UIPartyPortraitBar __instance)
        {
            if (!Plugin.OptimizePartyPortraitBar.Value || !_portraitBarReady || __instance == null)
                return true;

            // Never interfere while the user is actively dragging portraits to reorder.
            if (_getBarPrevDragLeader(__instance) != null)
                return true;

            PartyManager pm = PartyManager.Instance;
            if (pm == null) return true;

            UIPartyPortrait[] portraits = _getBarPortraits(__instance);
            if (portraits == null || portraits.Length == 0) return true;

            List<PartyMember> members = pm.GetActivePrimaryPartyMembers();
            if (members == null) return true;

            int slot = 0;
            for (int i = 0; i < members.Count; i++)
            {
                PartyMember member = members[i];
                if (member == null || slot >= portraits.Length) continue;

                UIPartyPortrait p = portraits[slot];
                if (p == null) return true;
                GameObject pgo = p.gameObject;
                if (pgo == null || !pgo.activeSelf) return true;
                if (_getPortraitMember(p) != member) return true;
                if (p.CurrentSlot != slot) return true;

                slot++;
            }

            for (int i = slot; i < portraits.Length; i++)
            {
                UIPartyPortrait p = portraits[i];
                if (p == null) return true;
                GameObject pgo = p.gameObject;
                if (pgo != null && pgo.activeSelf) return true;
            }

            // Every slot matches 100%; restore ActivePortraitCount (OnyxUpdate resets it to 0 before calling).
            __instance.ActivePortraitCount = slot;
            TotalPortraitRefreshesSkipped++;
            return false;
        }

        // =====================================================================
        // 3. UIPanel.OnyxLateUpdate — Cache Comparison<UIWidget> delegate
        // =====================================================================
        private static void InitUIPanelSort(Harmony harmony)
        {
            if (!Plugin.OptimizeUIPanelSort.Value) return;
            try
            {
                MethodInfo target = typeof(UIPanel).GetMethod(
                    "OnyxLateUpdate", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (target == null)
                {
                    Plugin.Log.LogWarning("[PoE2PerfFix] UIPanel::OnyxLateUpdate not found; sort patch skipped.");
                    return;
                }
                harmony.Patch(target, null, null, new HarmonyMethod(typeof(UiAndAbilityPatches), "UIPanel_OnyxLateUpdate_Transpiler"), null, null);
                Plugin.Log.LogInfo("[PoE2PerfFix] Patched UIPanel::OnyxLateUpdate (cached Comparison<UIWidget>)");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[PoE2PerfFix] Failed to patch UIPanel::OnyxLateUpdate -> " + ex.Message);
            }
        }

        internal static IEnumerable<CodeInstruction> UIPanel_OnyxLateUpdate_Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo compareFunc = typeof(UIWidget).GetMethod("CompareFunc", BindingFlags.Static | BindingFlags.Public);
            ConstructorInfo compCtor = typeof(Comparison<UIWidget>).GetConstructor(new Type[] { typeof(object), typeof(IntPtr) });
            FieldInfo cachedField = typeof(UiAndAbilityPatches).GetField("CachedWidgetComparison", BindingFlags.Static | BindingFlags.Public);

            List<CodeInstruction> list = new List<CodeInstruction>(instructions);
            int replaced = 0;

            for (int i = 0; i < list.Count; i++)
            {
                if (i + 2 < list.Count
                    && list[i].opcode == OpCodes.Ldnull
                    && list[i + 1].opcode == OpCodes.Ldftn && object.Equals(list[i + 1].operand, compareFunc)
                    && list[i + 2].opcode == OpCodes.Newobj && object.Equals(list[i + 2].operand, compCtor))
                {
                    CodeInstruction ldsfld = new CodeInstruction(OpCodes.Ldsfld, cachedField);
                    ldsfld.labels.AddRange(list[i].labels);
                    ldsfld.blocks.AddRange(list[i].blocks);
                    yield return ldsfld;
                    i += 2;
                    replaced++;
                    continue;
                }
                yield return list[i];
            }

            if (replaced == 0 && Plugin.Log != null)
                Plugin.Log.LogWarning("[PoE2PerfFix] UIPanel::OnyxLateUpdate transpiler found 0 delegate allocations to replace.");
        }

        // =====================================================================
        // 4. Game.Console.ProcessBatched — Zero-alloc fast-path when no batchable msgs
        // =====================================================================
        private static void InitConsoleBatching(Harmony harmony)
        {
            _fieldConsoleMessageBuffer = typeof(Game.Console).GetField("m_MessageBuffer", BindingFlags.Static | BindingFlags.NonPublic);
            if (_fieldConsoleMessageBuffer == null) return;

            PerfPatches.TryPatch(
                harmony,
                typeof(Game.Console),
                "ProcessBatched",
                new HarmonyMethod(typeof(UiAndAbilityPatches), "Console_ProcessBatched_Prefix"),
                null
            );
        }

        private static bool Console_ProcessBatched_Prefix()
        {
            if (!Plugin.OptimizeCombatLogBatching.Value || _fieldConsoleMessageBuffer == null)
                return true;

            List<ConsoleMessage> buffer = _fieldConsoleMessageBuffer.GetValue(null) as List<ConsoleMessage>;
            if (buffer == null || buffer.Count == 0)
            {
                TotalConsoleBatchesSkipped++;
                return false;
            }

            for (int i = 0; i < buffer.Count; i++)
            {
                ConsoleMessage msg = buffer[i];
                if (msg != null && msg.BatchData != null)
                    return true;
            }

            // No batchable entries at all: skip LINQ GroupBy + Lookup + Enumerator allocations.
            TotalConsoleBatchesSkipped++;
            return false;
        }

        // =====================================================================
        // 5. Game.AbilityManager.OnyxUpdate — Single-deref, cached Owner, safe OOC throttle
        // =====================================================================
        private static void InitAbilityManager(Harmony harmony)
        {
            try
            {
                MethodInfo getCd = typeof(GenericAbility).GetMethod("get_m_cooldownTimer", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                MethodInfo getReset = typeof(GenericAbility).GetMethod("get_m_perEncounterResetTimer", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (getCd != null)
                    _getCooldownTimer = (Func<GenericAbility, float>)Delegate.CreateDelegate(typeof(Func<GenericAbility, float>), null, getCd);
                if (getReset != null)
                    _getPerEncounterResetTimer = (Func<GenericAbility, float>)Delegate.CreateDelegate(typeof(Func<GenericAbility, float>), null, getReset);

                _abilityManagerReady = (_getCooldownTimer != null && _getPerEncounterResetTimer != null);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[PoE2PerfFix] AbilityManager optimization init failed: " + ex.Message);
                _abilityManagerReady = false;
            }

            if (!_abilityManagerReady) return;

            PerfPatches.TryPatch(
                harmony,
                typeof(AbilityManager),
                "OnyxUpdate",
                new HarmonyMethod(typeof(UiAndAbilityPatches), "AbilityManager_OnyxUpdate_Prefix"),
                null
            );
        }

        private static bool AbilityManager_OnyxUpdate_Prefix()
        {
            if (!Plugin.OptimizeAbilityManager.Value || !_abilityManagerReady)
                return true;

            if (GameState.IsLoading)
                return false;

            List<WeakReference> abilities = GameReflector.GetAbilitiesList();
            if (abilities == null || abilities.Count == 0)
                return false;

            float dt = Time.deltaTime;
            bool inCombat = GameState.InCombat;
            bool tacticalEnabled = TacticalModeManager.IsTacticalModeEnabled;
            int frame = ++_abilityFrameCounter;

            _ownerActiveCache.Clear();
            GameObject lastOwner = null;
            bool lastOwnerActive = true;

            for (int i = abilities.Count - 1; i >= 0; i--)
            {
                WeakReference wr = abilities[i];
                GenericAbility ability = wr != null ? wr.Target as GenericAbility : null;
                if (ability == null || ability.Destroyed)
                {
                    abilities.RemoveAt(i);
                    PerfPatches.TotalAbilitiesPurged++;
                    continue;
                }

                GameObject owner = ability.Owner;
                if (owner != null)
                {
                    bool active;
                    if (ReferenceEquals(owner, lastOwner))
                    {
                        active = lastOwnerActive;
                    }
                    else
                    {
                        int ownerId = owner.GetInstanceID();
                        if (!_ownerActiveCache.TryGetValue(ownerId, out active))
                        {
                            active = owner.activeInHierarchy;
                            _ownerActiveCache[ownerId] = active;
                        }
                        lastOwner = owner;
                        lastOwnerActive = active;
                    }

                    if (!active)
                        continue;
                }

                // Plain GenericAbility on out-of-combat non-party NPCs with no active timers or
                // pending trigger reports can safely update at 15 Hz (staggered 1-in-4 frames).
                bool isPlainGeneric = ability.GetType() == typeof(GenericAbility);
                if (!inCombat
                    && isPlainGeneric
                    && owner != null
                    && ability.OwnerPartyMember == null
                    && _getCooldownTimer(ability) <= 0f
                    && _getPerEncounterResetTimer(ability) <= 0f
                    && !ability.EffectTriggeredThisFrame
                    && !ability.EffectUntriggeredThisFrame)
                {
                    if (((i + frame) & 3) != 0)
                    {
                        TotalAbilityTicksThrottled++;
                        continue;
                    }
                    ability.Update();
                    continue;
                }

                if (!tacticalEnabled || !TacticalModeManager.IsInTacticalCombat(ability.OwnerAI))
                {
                    if (!isPlainGeneric || _getCooldownTimer(ability) > 0f)
                        ability.OnTimeElapsed((TimeType)1, dt);
                }

                if (!isPlainGeneric)
                    ability.OnTimeElapsed((TimeType)0, dt);

                ability.Update();
            }

            return false;
        }
    }
}
