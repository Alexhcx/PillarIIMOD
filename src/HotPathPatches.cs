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
using System.Collections.Generic;
using System.Reflection;
using Game;
using HarmonyLib;
using Onyx;
using UnityEngine;

namespace PoE2PerfFix
{
    /// <summary>
    /// Tier 1 per-frame CPU optimizations for PoE2: Deadfire (v5.1.0).
    /// Targets verified hot loops in VerletCloth, ItemManager, and AttackManager
    /// without altering gameplay behavior or Paperdoll preview rendering.
    /// </summary>
    internal static class HotPathPatches
    {
        // --- Telemetry Counters ---
        public static long TotalClothFramesSkipped;
        public static long TotalItemLoopSkips;
        public static long TotalAttackLoopSkips;

        // --- VerletCloth Cache ---
        private sealed class ClothMeta
        {
            public Renderer Renderer;
            public bool IsPaperdoll;
            public int WarmupFrames;
        }

        private static readonly Dictionary<int, ClothMeta> _clothCache = new Dictionary<int, ClothMeta>(64);
        private static FieldInfo _fieldClothMeshFilter;

        // --- ItemManager Active Consumable Tracking ---
        private static readonly List<Consumable> _armedConsumables = new List<Consumable>(8);
        private static readonly HashSet<Consumable> _armedSet = new HashSet<Consumable>();
        private static bool _armedSeeded;
        private static Func<Consumable, float> _getTriggerTimer;
        private static Func<ItemManager, GameDateTime> _getNextLowFreq;
        private static Action<ItemManager, GameDateTime> _setNextLowFreq;
        private static FieldInfo _fieldLowFreqRate;
        private static GameTimeInterval _lowFreqRate;
        private static bool _itemManagerReady;

        // --- AttackManager Active Attack Tracking ---
        private static readonly List<AttackBase> _activeAttacks = new List<AttackBase>(32);
        private static readonly HashSet<AttackBase> _activeAttackSet = new HashSet<AttackBase>();
        private static readonly List<AttackBase> _attackIterBuffer = new List<AttackBase>(32);
        private static bool _attacksSeeded;
        private static FieldInfo _fieldDelayedAttacks;
        private static AttackManager _cachedAttackManager;
        private static IList _cachedDelayedList;
        private static FieldInfo _fieldDelayedTimer;
        private static MethodInfo _methodDelayedResolve;
        private static MethodInfo _methodDelayedDestroy;
        private static bool _attackManagerReady;

        // --- TownieScheduleManager.ClearTownies Fix ---
        private static Func<TownieScheduleManager, List<AIController>> _getActiveTownies;

        public static int ActiveAttackCount { get { return _activeAttacks.Count; } }
        public static int ArmedConsumableCount { get { return _armedConsumables.Count; } }

        public static void ApplyAll(Harmony harmony)
        {
            InitVerletCloth(harmony);
            InitItemManager(harmony);
            InitAttackManager(harmony);
            InitTownieClearFix(harmony);
        }

        public static void OnSceneTransition()
        {
            _clothCache.Clear();
            PruneArmedConsumables();
            PruneActiveAttacks();
        }

        // =====================================================================
        // 1. Game.VerletCloth.OnyxUpdate — Pause & Frustum Culling
        // =====================================================================
        private static void InitVerletCloth(Harmony harmony)
        {
            _fieldClothMeshFilter = typeof(VerletCloth).GetField("m_meshFilter", BindingFlags.Instance | BindingFlags.NonPublic);
            PerfPatches.TryPatch(
                harmony,
                typeof(VerletCloth),
                "OnyxUpdate",
                new HarmonyMethod(typeof(HotPathPatches), "VerletCloth_OnyxUpdate_Prefix"),
                null
            );
        }

        private static bool VerletCloth_OnyxUpdate_Prefix(VerletCloth __instance)
        {
            if (!Plugin.OptimizeVerletCloth.Value || __instance == null) return true;

            int id = __instance.GetInstanceID();
            ClothMeta meta;
            if (!_clothCache.TryGetValue(id, out meta))
            {
                meta = new ClothMeta();
                GameObject go = __instance.gameObject;
                meta.IsPaperdoll = go != null && Paperdoll.IsObjectPaperdoll(go);
                Renderer r = __instance.GetComponent<Renderer>();
                if (r == null && _fieldClothMeshFilter != null)
                {
                    MeshFilter mf = _fieldClothMeshFilter.GetValue(__instance) as MeshFilter;
                    if (mf != null) r = mf.GetComponent<Renderer>();
                }
                meta.Renderer = r;
                meta.WarmupFrames = 2;
                _clothCache[id] = meta;
            }

            // Always allow initial bind-pose frames so cloth vertices settle cleanly.
            if (meta.WarmupFrames > 0)
            {
                meta.WarmupFrames--;
                return true;
            }

            // Skip off-screen cloth (ClothCullingManager only culls UnityEngine.Cloth, not VerletCloth).
            if (meta.Renderer != null && !meta.Renderer.isVisible)
            {
                TotalClothFramesSkipped++;
                return false;
            }

            // Skip world cloth when game is paused; keep Paperdoll (Inventory/Chargen) animating smoothly.
            if (!meta.IsPaperdoll && (GameState.Paused || Time.timeScale <= 0f))
            {
                TotalClothFramesSkipped++;
                return false;
            }

            return true;
        }

        // =====================================================================
        // 2. Game.ItemManager.OnyxUpdate — Track Only Armed Consumables
        // =====================================================================
        private static void InitItemManager(Harmony harmony)
        {
            try
            {
                MethodInfo getTimer = typeof(Consumable).GetMethod("get_m_triggerTimer", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (getTimer != null)
                    _getTriggerTimer = (Func<Consumable, float>)Delegate.CreateDelegate(typeof(Func<Consumable, float>), null, getTimer);

                _getNextLowFreq = GameReflector.CreateFieldGetter<ItemManager, GameDateTime>("m_nextLowFrequencyUpdate");
                _setNextLowFreq = GameReflector.CreateFieldSetter<ItemManager, GameDateTime>("m_nextLowFrequencyUpdate");
                _fieldLowFreqRate = typeof(ItemManager).GetField("LowFrequencyUpdateRate", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (_fieldLowFreqRate != null)
                    _lowFreqRate = (GameTimeInterval)_fieldLowFreqRate.GetValue(null);

                _itemManagerReady = (_getTriggerTimer != null && _getNextLowFreq != null && _setNextLowFreq != null && _fieldLowFreqRate != null);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[PoE2PerfFix] ItemManager optimization init failed: " + ex.Message);
                _itemManagerReady = false;
            }

            if (!_itemManagerReady) return;

            PerfPatches.TryPatch(
                harmony,
                typeof(Consumable),
                "SetTrigger",
                null,
                new HarmonyMethod(typeof(HotPathPatches), "Consumable_MaybeArm_Postfix")
            );
            PerfPatches.TryPatch(
                harmony,
                typeof(Consumable),
                "PostLoad",
                null,
                new HarmonyMethod(typeof(HotPathPatches), "Consumable_MaybeArm_Postfix")
            );
            PerfPatches.TryPatch(
                harmony,
                typeof(ItemManager),
                "TrackConsumable",
                null,
                new HarmonyMethod(typeof(HotPathPatches), "ItemManager_TrackConsumable_Postfix")
            );
            PerfPatches.TryPatch(
                harmony,
                typeof(ItemManager),
                "OnyxUpdate",
                new HarmonyMethod(typeof(HotPathPatches), "ItemManager_OnyxUpdate_Prefix"),
                null
            );
        }

        private static void RegisterIfArmed(Consumable c)
        {
            if (c == null || c.Destroyed || _getTriggerTimer == null) return;
            if (_getTriggerTimer(c) > 0f && _armedSet.Add(c))
                _armedConsumables.Add(c);
        }

        private static void Consumable_MaybeArm_Postfix(Consumable __instance)
        {
            RegisterIfArmed(__instance);
        }

        private static void ItemManager_TrackConsumable_Postfix(Item item)
        {
            Consumable c = item as Consumable;
            if (c != null) RegisterIfArmed(c);
        }

        private static void SeedArmedConsumables()
        {
            _armedSeeded = true;
            List<WeakReference> list = GameReflector.GetConsumablesList();
            if (list == null) return;
            for (int i = 0; i < list.Count; i++)
            {
                WeakReference wr = list[i];
                if (wr == null) continue;
                Consumable c = wr.Target as Consumable;
                if (c != null) RegisterIfArmed(c);
            }
        }

        private static void PruneArmedConsumables()
        {
            for (int i = _armedConsumables.Count - 1; i >= 0; i--)
            {
                Consumable c = _armedConsumables[i];
                if (c == null || c.Destroyed || (_getTriggerTimer != null && _getTriggerTimer(c) <= 0f))
                {
                    _armedConsumables.RemoveAt(i);
                    if (c != null) _armedSet.Remove(c);
                }
            }
        }

        private static bool ItemManager_OnyxUpdate_Prefix(ItemManager __instance)
        {
            if (!Plugin.OptimizeItemManager.Value || !_itemManagerReady || __instance == null)
                return true;

            if (!_armedSeeded) SeedArmedConsumables();

            // 1. Update only consumables with an active pickpocket trigger timer (usually 0).
            for (int i = _armedConsumables.Count - 1; i >= 0; i--)
            {
                Consumable c = _armedConsumables[i];
                if (c == null || c.Destroyed || _getTriggerTimer(c) <= 0f)
                {
                    _armedConsumables.RemoveAt(i);
                    if (c != null) _armedSet.Remove(c);
                    continue;
                }
                try
                {
                    c.Update();
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
                if (c.Destroyed || _getTriggerTimer(c) <= 0f)
                {
                    _armedConsumables.RemoveAt(i);
                    _armedSet.Remove(c);
                }
            }

            TotalItemLoopSkips++;

            // 2. Preserve exact vanilla low-frequency update schedule driven by WorldTime.
            WorldTime wt = WorldTime.Instance;
            if (wt == null) return false;

            GameDateTime now = wt.CurrentTime;
            GameDateTime nextLowFreq = _getNextLowFreq(__instance);
            if (nextLowFreq <= now)
            {
                List<WeakReference> all = GameReflector.GetConsumablesList();
                if (all != null)
                {
                    for (int i = all.Count - 1; i >= 0; i--)
                    {
                        WeakReference wr = all[i];
                        Item item = wr != null ? wr.Target as Item : null;
                        if (item == null || item.Destroyed)
                        {
                            all.RemoveAt(i);
                            PerfPatches.TotalConsumablesPurged++;
                            continue;
                        }
                        try
                        {
                            item.UpdateLowFrequency();
                        }
                        catch (Exception ex)
                        {
                            Debug.LogException(ex);
                        }
                    }
                }
                _setNextLowFreq(__instance, now + _lowFreqRate);
            }

            return false;
        }

        // =====================================================================
        // 3. Game.AttackManager.OnyxUpdate — Track Only Active Attacks
        // =====================================================================
        private static void InitAttackManager(Harmony harmony)
        {
            try
            {
                _fieldDelayedAttacks = typeof(AttackManager).GetField("m_attacksToResolveDelayed", BindingFlags.Instance | BindingFlags.NonPublic);
                Type delayedType = typeof(AttackManager).GetNestedType("DelayedAttack", BindingFlags.NonPublic | BindingFlags.Public);
                if (delayedType != null)
                {
                    _fieldDelayedTimer = delayedType.GetField("DelayTimer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    _methodDelayedResolve = delayedType.GetMethod("ResolveImmediately", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    _methodDelayedDestroy = delayedType.GetMethod("Destroy", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                }
                _attackManagerReady = (_fieldDelayedAttacks != null && _fieldDelayedTimer != null
                    && _methodDelayedResolve != null && _methodDelayedDestroy != null);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[PoE2PerfFix] AttackManager optimization init failed: " + ex.Message);
                _attackManagerReady = false;
            }

            if (!_attackManagerReady) return;

            PerfPatches.TryPatch(
                harmony,
                typeof(AttackBase),
                "set_CurrentState",
                null,
                new HarmonyMethod(typeof(HotPathPatches), "AttackBase_set_CurrentState_Postfix")
            );
            PerfPatches.TryPatch(
                harmony,
                typeof(AttackManager),
                "OnyxUpdate",
                new HarmonyMethod(typeof(HotPathPatches), "AttackManager_OnyxUpdate_Prefix"),
                null
            );
        }

        internal static bool IsActiveAttackState(AttackBase.State state)
        {
            return state == AttackBase.State.Entered || state == AttackBase.State.Independent;
        }

        private static void AttackBase_set_CurrentState_Postfix(AttackBase __instance, AttackBase.State value)
        {
            if (__instance == null) return;
            if (!__instance.Destroyed && IsActiveAttackState(value))
            {
                if (_activeAttackSet.Add(__instance))
                    _activeAttacks.Add(__instance);
            }
            else
            {
                if (_activeAttackSet.Remove(__instance))
                    _activeAttacks.Remove(__instance);
            }
        }

        private static void SeedActiveAttacks()
        {
            _attacksSeeded = true;
            List<WeakReference> list = GameReflector.GetAttacksList();
            if (list == null) return;
            for (int i = 0; i < list.Count; i++)
            {
                WeakReference wr = list[i];
                if (wr == null) continue;
                AttackBase atk = wr.Target as AttackBase;
                if (atk != null && !atk.Destroyed && IsActiveAttackState(atk.CurrentState))
                {
                    if (_activeAttackSet.Add(atk))
                        _activeAttacks.Add(atk);
                }
            }
        }

        private static void PruneActiveAttacks()
        {
            for (int i = _activeAttacks.Count - 1; i >= 0; i--)
            {
                AttackBase atk = _activeAttacks[i];
                if (atk == null || atk.Destroyed || !IsActiveAttackState(atk.CurrentState))
                {
                    _activeAttacks.RemoveAt(i);
                    if (atk != null) _activeAttackSet.Remove(atk);
                }
            }
        }

        private static bool AttackManager_OnyxUpdate_Prefix(AttackManager __instance)
        {
            if (!Plugin.OptimizeAttackManager.Value || !_attackManagerReady || __instance == null)
                return true;

            if (!_attacksSeeded) SeedActiveAttacks();

            // 1. Preserve exact vanilla delayed-attack resolution loop (typically empty).
            if (!ReferenceEquals(_cachedAttackManager, __instance))
            {
                _cachedAttackManager = __instance;
                _cachedDelayedList = _fieldDelayedAttacks.GetValue(__instance) as IList;
            }
            IList delayed = _cachedDelayedList;
            if (delayed != null && delayed.Count > 0)
            {
                for (int i = delayed.Count - 1; i >= 0; i--)
                {
                    object item = delayed[i];
                    if (item == null)
                    {
                        delayed.RemoveAt(i);
                        continue;
                    }
                    TimerValue timer = (TimerValue)_fieldDelayedTimer.GetValue(item);
                    if (timer.IsExpired)
                    {
                        _methodDelayedResolve.Invoke(item, null);
                        _methodDelayedDestroy.Invoke(item, null);
                        delayed.RemoveAt(i);
                    }
                }
            }

            // 2. Iterate only active attacks (State.Entered / State.Independent) via reusable buffer
            // so state transitions triggered inside atk.Update() cannot corrupt iteration.
            int count = _activeAttacks.Count;
            if (count > 0)
            {
                _attackIterBuffer.Clear();
                for (int i = count - 1; i >= 0; i--)
                {
                    AttackBase atk = _activeAttacks[i];
                    if (atk == null || atk.Destroyed || !IsActiveAttackState(atk.CurrentState))
                    {
                        _activeAttacks.RemoveAt(i);
                        if (atk != null) _activeAttackSet.Remove(atk);
                        continue;
                    }
                    _attackIterBuffer.Add(atk);
                }

                float dt = Time.deltaTime;
                for (int i = 0; i < _attackIterBuffer.Count; i++)
                {
                    AttackBase atk = _attackIterBuffer[i];
                    if (atk != null && !atk.Destroyed && IsActiveAttackState(atk.CurrentState))
                        atk.Update(dt);
                }
                _attackIterBuffer.Clear();
            }

            TotalAttackLoopSkips++;
            return false;
        }

        // =====================================================================
        // 4. Game.TownieScheduleManager.ClearTownies — Fix missing `cleared++`
        // =====================================================================
        private static void InitTownieClearFix(Harmony harmony)
        {
            try
            {
                _getActiveTownies = GameReflector.CreateFieldGetter<TownieScheduleManager, List<AIController>>("m_activeTownies");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[PoE2PerfFix] TownieScheduleManager fix init failed: " + ex.Message);
                _getActiveTownies = null;
            }

            if (_getActiveTownies == null) return;

            PerfPatches.TryPatch(
                harmony,
                typeof(TownieScheduleManager),
                "ClearTownies",
                new HarmonyMethod(typeof(HotPathPatches), "TownieScheduleManager_ClearTownies_Prefix"),
                null
            );
        }

        // Vanilla ClearTownies(int count) initializes `int cleared = 0` and checks `cleared < count`,
        // but never increments `cleared`, wiping every active townie in the map on any partial reduction.
        private static bool TownieScheduleManager_ClearTownies_Prefix(TownieScheduleManager __instance, int count)
        {
            if (!Plugin.FixTownieClearBug.Value || _getActiveTownies == null || __instance == null)
                return true;

            if (count <= 0)
                return false;

            List<AIController> active = _getActiveTownies(__instance);
            if (active == null || active.Count == 0)
                return false;

            int cleared = 0;
            for (int i = active.Count - 1; i >= 0 && cleared < count; i--)
            {
                AIController ai = active[i];
                if (ai == null)
                {
                    active.RemoveAt(i);
                    continue;
                }
                GameObject go = ai.gameObject;
                if (go != null && go.activeInHierarchy)
                {
                    AlphaControl.HandleFadeOutBehavior(go, AlphaControl.FadeOutBehavior.Deactivate);
                    __instance.DeactivateTownie(ai);
                    cleared++;
                }
            }

            return false;
        }
    }
}
