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
using System.Reflection.Emit;
using UnityEngine;

namespace PoE2PerfFix
{
    /// <summary>
    /// Cached reflection accessors for verified internal/private fields in Assembly-CSharp.dll.
    /// Avoids per-frame reflection lookup overhead and gracefully handles missing members.
    /// </summary>
    internal static class GameReflector
    {
        private const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        public static Assembly GameAssembly;

        // AbilityManager / AttackManager / ItemManager
        public static Type TypeAbilityManager;
        public static FieldInfo FieldAbilities;

        public static Type TypeAttackManager;
        public static FieldInfo FieldAttacks;

        public static Type TypeItemManager;
        public static FieldInfo FieldConsumableItems;

        // ConditionalToggleManager
        public static Type TypeConditionalToggleManager;
        public static PropertyInfo PropConditionalToggleManagerInstance;
        public static FieldInfo FieldActiveToggleList;
        public static FieldInfo FieldInactiveToggleList;
        public static FieldInfo FieldScriptInactiveToggleList;

        // SceneLoadManager
        public static Type TypeSceneLoadManager;
        public static PropertyInfo PropSceneLoadManagerInstance;
        public static FieldInfo FieldSceneStreamingMode;
        public static FieldInfo FieldLoadedScenes;
        public static Type TypeSceneStreamingModeEnum;

        // ResourceManager
        public static Type TypeResourceManager;
        public static FieldInfo FieldEffectsPrefabCache;
        public static FieldInfo FieldProjectilePrefabCache;
        public static FieldInfo FieldTrapPrefabCache;
        public static FieldInfo FieldLoadedAssets;
        public static MethodInfo MethodRemoveNullEntriesFromAssetCache;

        // GameState
        public static Type TypeGameState;
        public static PropertyInfo PropGameStateInstance;
        public static PropertyInfo PropCurrentMap;
        public static PropertyInfo PropNumSceneLoads;
        public static PropertyInfo PropIsLoading;
        public static PropertyInfo PropInCombat;
        public static PropertyInfo PropMapSceneName;

        // OnyxObject & OnyxBehaviorManager
        public static Type TypeOnyxObject;
        public static FieldInfo FieldAllOnyxObjects;

        public static Type TypeOnyxBehaviorManager;
        public static PropertyInfo PropOnyxBehaviorManagerInstance;
        public static FieldInfo FieldUpdateInstances;
        public static FieldInfo FieldLateUpdateInstances;

        // World & UI active registries
        public static FieldInfo FieldActiveFactions;
        public static FieldInfo FieldActiveAIControllers;
        public static FieldInfo FieldActiveMovers;
        public static FieldInfo FieldActiveProjectiles;
        public static FieldInfo FieldAllUILabels;

        // UI Event Leak Targets
        public static Type TypeUIInventoryKnownCrewGrid;
        public static MethodInfo MethodKnownCrewOnFilterChanged;
        public static Type TypeUIInventoryShipCrewFilter;
        public static FieldInfo FieldOnCurrentFilterChanged;

        public static Type TypeUIAbilityBar;
        public static MethodInfo MethodAbilityBarOnTurnStart;
        public static Type TypeTacticalModeManager;
        public static FieldInfo FieldTacticalOnTurnStart;

        // Tier 3 Leak Targets (all static BaseOnyxEvent<T>, Glossary cache, fading effects)
        public sealed class StaticOnyxEventAccessor
        {
            public FieldInfo EventField;
            public FieldInfo DelegatesField;
            public FieldInfo IsTriggeringField;
            public MethodInfo CleanMethod;
        }

        public static StaticOnyxEventAccessor[] StaticOnyxEvents = new StaticOnyxEventAccessor[0];
        public static FieldInfo FieldGlossaryCachedResults;
        public static FieldInfo FieldFadingEffects;

        public static bool Initialized { get; private set; }

        public static void Initialize()
        {
            if (Initialized) return;

            Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < loaded.Length; i++)
            {
                if (string.Equals(loaded[i].GetName().Name, "Assembly-CSharp", StringComparison.OrdinalIgnoreCase))
                {
                    GameAssembly = loaded[i];
                    break;
                }
            }
            if (GameAssembly == null)
            {
                Plugin.Log.LogError("[PoE2PerfFix] Could not locate Assembly-CSharp in AppDomain!");
                return;
            }

            TypeAbilityManager = FindType("Game.AbilityManager");
            FieldAbilities = GetField(TypeAbilityManager, "m_abilities", AnyStatic);

            TypeAttackManager = FindType("Game.AttackManager");
            FieldAttacks = GetField(TypeAttackManager, "m_attacks", AnyStatic);

            TypeItemManager = FindType("Game.ItemManager");
            FieldConsumableItems = GetField(TypeItemManager, "s_consumableItems", AnyStatic);

            TypeConditionalToggleManager = FindType("Game.ConditionalToggleManager");
            PropConditionalToggleManagerInstance = GetProperty(TypeConditionalToggleManager, "Instance", AnyStatic | BindingFlags.FlattenHierarchy);
            FieldActiveToggleList = GetField(TypeConditionalToggleManager, "ActiveList", AnyInstance);
            FieldInactiveToggleList = GetField(TypeConditionalToggleManager, "InactiveList", AnyInstance);
            FieldScriptInactiveToggleList = GetField(TypeConditionalToggleManager, "ScriptInactiveList", AnyInstance);

            TypeSceneLoadManager = FindType("Game.SceneLoadManager");
            PropSceneLoadManagerInstance = GetProperty(TypeSceneLoadManager, "Instance", AnyStatic);
            FieldSceneStreamingMode = GetField(TypeSceneLoadManager, "s_sceneStreamingMode", AnyStatic);
            FieldLoadedScenes = GetField(TypeSceneLoadManager, "m_loadedScenes", AnyInstance);
            TypeSceneStreamingModeEnum = FindType("Game.SceneLoadManager+SceneStreamingMode");

            TypeResourceManager = FindType("Game.ResourceManager");
            FieldEffectsPrefabCache = GetField(TypeResourceManager, "m_effectsPrefabCache", AnyStatic);
            FieldProjectilePrefabCache = GetField(TypeResourceManager, "m_projectilePrefabCache", AnyStatic);
            FieldTrapPrefabCache = GetField(TypeResourceManager, "m_trapPrefabCache", AnyStatic);
            FieldLoadedAssets = GetField(TypeResourceManager, "s_loadedAssets", AnyStatic);
            MethodRemoveNullEntriesFromAssetCache = GetMethod(TypeResourceManager, "RemoveNullEntriesFromAssetCache", AnyStatic);

            TypeGameState = FindType("Game.GameState");
            PropGameStateInstance = GetProperty(TypeGameState, "Instance", AnyStatic);
            PropCurrentMap = GetProperty(TypeGameState, "CurrentMap", AnyInstance);
            PropNumSceneLoads = GetProperty(TypeGameState, "NumSceneLoads", AnyStatic);
            PropIsLoading = GetProperty(TypeGameState, "IsLoading", AnyStatic);
            PropInCombat = GetProperty(TypeGameState, "InCombat", AnyStatic);
            Type mapDataType = FindType("Game.GameData.MapGameData");
            PropMapSceneName = GetProperty(mapDataType, "SceneName", AnyInstance);

            TypeOnyxObject = FindType("Onyx.OnyxObject");
            FieldAllOnyxObjects = GetField(TypeOnyxObject, "s_allObjects", AnyStatic);

            TypeOnyxBehaviorManager = FindType("Onyx.OnyxBehaviorManager");
            PropOnyxBehaviorManagerInstance = GetProperty(TypeOnyxBehaviorManager, "Instance", AnyStatic);
            Type behaviorMgrBase = FindType("Onyx.OnyxBehaviorManagerBase");
            FieldUpdateInstances = GetField(behaviorMgrBase, "m_updateInstances", AnyInstance);
            FieldLateUpdateInstances = GetField(behaviorMgrBase, "m_lateUpdateInstances", AnyInstance);

            FieldActiveFactions = GetField(FindType("Game.Faction"), "ActiveFactionComponents", AnyStatic);
            FieldActiveAIControllers = GetField(FindType("Game.AIController"), "s_activeControllers", AnyStatic);
            FieldActiveMovers = GetField(FindType("Game.Mover"), "s_moverList", AnyStatic);
            FieldActiveProjectiles = GetField(FindType("Game.Projectile"), "ActiveProjectiles", AnyStatic);
            FieldAllUILabels = GetField(FindType("UILabel"), "AllLabels", AnyStatic);

            TypeUIInventoryKnownCrewGrid = FindType("Game.UI.UIInventoryKnownCrewGrid");
            MethodKnownCrewOnFilterChanged = GetMethod(TypeUIInventoryKnownCrewGrid, "OnShipCrewFilterChanged", AnyInstance);
            TypeUIInventoryShipCrewFilter = FindType("Game.UI.UIInventoryShipCrewFilter");
            FieldOnCurrentFilterChanged = GetField(TypeUIInventoryShipCrewFilter, "OnCurrentFilterChanged", AnyStatic);

            TypeUIAbilityBar = FindType("Game.UI.UIAbilityBar");
            MethodAbilityBarOnTurnStart = GetMethod(TypeUIAbilityBar, "OnTurnStart", AnyInstance);
            TypeTacticalModeManager = FindType("Game.TacticalModeManager");
            FieldTacticalOnTurnStart = GetField(TypeTacticalModeManager, "OnTurnStart", AnyStatic);

            FieldGlossaryCachedResults = GetField(FindType("Game.Glossary"), "s_cachedResults", AnyStatic);
            FieldFadingEffects = GetField(FindType("Game.GameUtilities"), "s_fadingEffects", AnyStatic);
            DiscoverStaticOnyxEvents();

            Initialized = true;
        }

        private static void DiscoverStaticOnyxEvents()
        {
            Type baseEventDef = FindType("Onyx.BaseOnyxEvent`1");
            if (baseEventDef == null || GameAssembly == null) return;

            List<StaticOnyxEventAccessor> found = new List<StaticOnyxEventAccessor>(80);
            Type[] allTypes;
            try
            {
                allTypes = GameAssembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                allTypes = ex.Types;
            }
            catch
            {
                return;
            }

            if (allTypes == null) return;
            for (int i = 0; i < allTypes.Length; i++)
            {
                Type t = allTypes[i];
                if (t == null || t.ContainsGenericParameters) continue;

                FieldInfo[] fields;
                try
                {
                    fields = t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                }
                catch
                {
                    continue;
                }

                for (int j = 0; j < fields.Length; j++)
                {
                    FieldInfo f = fields[j];
                    Type baseMatch = FindGenericBase(f.FieldType, baseEventDef);
                    if (baseMatch == null) continue;

                    FieldInfo delField = baseMatch.GetField("m_delegates", AnyInstance);
                    FieldInfo trigField = baseMatch.GetField("m_isTriggering", AnyInstance);
                    MethodInfo cleanMethod = baseMatch.GetMethod("CleanMissingTargets", AnyInstance);
                    if (delField == null || cleanMethod == null) continue;

                    StaticOnyxEventAccessor acc = new StaticOnyxEventAccessor();
                    acc.EventField = f;
                    acc.DelegatesField = delField;
                    acc.IsTriggeringField = trigField;
                    acc.CleanMethod = cleanMethod;
                    found.Add(acc);
                }
            }

            StaticOnyxEvents = found.ToArray();
        }

        private static Type FindGenericBase(Type candidate, Type openGenericBase)
        {
            Type cur = candidate;
            while (cur != null && cur != typeof(object))
            {
                if (cur.IsGenericType && cur.GetGenericTypeDefinition() == openGenericBase)
                    return cur;
                cur = cur.BaseType;
            }
            return null;
        }

        private static Type FindType(string fullName)
        {
            if (GameAssembly == null) return null;
            return GameAssembly.GetType(fullName, false);
        }

        private static FieldInfo GetField(Type t, string name, BindingFlags flags)
        {
            return t != null ? t.GetField(name, flags) : null;
        }

        private static PropertyInfo GetProperty(Type t, string name, BindingFlags flags)
        {
            return t != null ? t.GetProperty(name, flags) : null;
        }

        private static MethodInfo GetMethod(Type t, string name, BindingFlags flags)
        {
            return t != null ? t.GetMethod(name, flags) : null;
        }

        public static Func<TOwner, TField> CreateFieldGetter<TOwner, TField>(string fieldName)
        {
            FieldInfo fi = typeof(TOwner).GetField(fieldName, AnyInstance);
            if (fi == null || fi.FieldType != typeof(TField)) return null;
            DynamicMethod dm = new DynamicMethod(
                "get_" + typeof(TOwner).Name + "_" + fieldName,
                typeof(TField), new Type[] { typeof(TOwner) }, typeof(TOwner), true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, fi);
            il.Emit(OpCodes.Ret);
            return (Func<TOwner, TField>)dm.CreateDelegate(typeof(Func<TOwner, TField>));
        }

        public static Action<TOwner, TField> CreateFieldSetter<TOwner, TField>(string fieldName)
        {
            FieldInfo fi = typeof(TOwner).GetField(fieldName, AnyInstance);
            if (fi == null || fi.FieldType != typeof(TField)) return null;
            DynamicMethod dm = new DynamicMethod(
                "set_" + typeof(TOwner).Name + "_" + fieldName,
                null, new Type[] { typeof(TOwner), typeof(TField) }, typeof(TOwner), true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Stfld, fi);
            il.Emit(OpCodes.Ret);
            return (Action<TOwner, TField>)dm.CreateDelegate(typeof(Action<TOwner, TField>));
        }

        public static List<WeakReference> GetAbilitiesList()
        {
            return FieldAbilities != null ? FieldAbilities.GetValue(null) as List<WeakReference> : null;
        }

        public static List<WeakReference> GetAttacksList()
        {
            return FieldAttacks != null ? FieldAttacks.GetValue(null) as List<WeakReference> : null;
        }

        public static List<WeakReference> GetConsumablesList()
        {
            return FieldConsumableItems != null ? FieldConsumableItems.GetValue(null) as List<WeakReference> : null;
        }

        public static Dictionary<Guid, WeakReference> GetOnyxRegistry()
        {
            return FieldAllOnyxObjects != null
                ? FieldAllOnyxObjects.GetValue(null) as Dictionary<Guid, WeakReference> : null;
        }

        public static bool IsLoading()
        {
            return PropIsLoading == null || (bool)PropIsLoading.GetValue(null, null);
        }

        public static int GetCollectionCount(FieldInfo staticField)
        {
            if (staticField == null) return -1;
            ICollection col = staticField.GetValue(null) as ICollection;
            return col != null ? col.Count : -1;
        }

        public static string GetCurrentMapName()
        {
            try
            {
                if (PropGameStateInstance == null || PropCurrentMap == null) return "N/A";
                object gs = PropGameStateInstance.GetValue(null, null);
                if (gs == null) return "Menu/None";
                object map = PropCurrentMap.GetValue(gs, null);
                if (map == null) return "None";
                if (PropMapSceneName != null)
                {
                    string name = PropMapSceneName.GetValue(map, null) as string;
                    if (!string.IsNullOrEmpty(name)) return name;
                }
                return map.ToString();
            }
            catch
            {
                return "Err";
            }
        }

        public static int GetNumSceneLoads()
        {
            try
            {
                if (PropNumSceneLoads == null) return -1;
                return (int)PropNumSceneLoads.GetValue(null, null);
            }
            catch { return -1; }
        }

        public static bool GetInCombat()
        {
            try
            {
                if (PropInCombat == null) return false;
                return (bool)PropInCombat.GetValue(null, null);
            }
            catch { return false; }
        }

        public static string GetSceneStreamingModeName()
        {
            try
            {
                if (FieldSceneStreamingMode == null) return "?";
                object v = FieldSceneStreamingMode.GetValue(null);
                return v != null ? v.ToString() : "?";
            }
            catch { return "?"; }
        }

        public static int GetLoadedScenesCount()
        {
            try
            {
                if (PropSceneLoadManagerInstance == null || FieldLoadedScenes == null) return -1;
                object inst = PropSceneLoadManagerInstance.GetValue(null, null);
                if (inst == null) return 0;
                ICollection col = FieldLoadedScenes.GetValue(inst) as ICollection;
                return col != null ? col.Count : 0;
            }
            catch { return -1; }
        }

        public static void SetSceneStreamingDisabled()
        {
            try
            {
                if (FieldSceneStreamingMode != null && TypeSceneStreamingModeEnum != null)
                {
                    object disabledVal = Enum.ToObject(TypeSceneStreamingModeEnum, 0);
                    FieldSceneStreamingMode.SetValue(null, disabledVal);
                }
            }
            catch { }
        }

        public static void GetConditionalToggleCounts(out int active, out int activeNulls, out int inactive, out int inactiveNulls, out int scriptInactive)
        {
            active = -1; activeNulls = 0; inactive = -1; inactiveNulls = 0; scriptInactive = -1;
            try
            {
                if (PropConditionalToggleManagerInstance == null) return;
                UnityEngine.Object inst = PropConditionalToggleManagerInstance.GetValue(null, null) as UnityEngine.Object;
                if (inst == null) return;

                IList actList = FieldActiveToggleList != null ? FieldActiveToggleList.GetValue(inst) as IList : null;
                if (actList != null)
                {
                    active = actList.Count;
                    for (int i = 0; i < actList.Count; i++)
                    {
                        UnityEngine.Object uo = actList[i] as UnityEngine.Object;
                        if (uo == null) activeNulls++;
                    }
                }

                IList inactList = FieldInactiveToggleList != null ? FieldInactiveToggleList.GetValue(inst) as IList : null;
                if (inactList != null)
                {
                    inactive = inactList.Count;
                    for (int i = 0; i < inactList.Count; i++)
                    {
                        UnityEngine.Object uo = inactList[i] as UnityEngine.Object;
                        if (uo == null) inactiveNulls++;
                    }
                }

                IList scriptList = FieldScriptInactiveToggleList != null ? FieldScriptInactiveToggleList.GetValue(inst) as IList : null;
                if (scriptList != null) scriptInactive = scriptList.Count;
            }
            catch { }
        }

        public static void GetOnyxBehaviorCounts(out int totalUpdate, out int totalLateUpdate, out string topUpdateTypes)
        {
            totalUpdate = -1;
            totalLateUpdate = -1;
            topUpdateTypes = "";
            try
            {
                if (PropOnyxBehaviorManagerInstance == null) return;
                UnityEngine.Object mgr = PropOnyxBehaviorManagerInstance.GetValue(null, null) as UnityEngine.Object;
                if (mgr == null) return;

                if (FieldUpdateInstances != null)
                {
                    IDictionary dict = FieldUpdateInstances.GetValue(mgr) as IDictionary;
                    if (dict != null)
                    {
                        totalUpdate = 0;
                        string t1 = "", t2 = "", t3 = "";
                        int c1 = 0, c2 = 0, c3 = 0;

                        foreach (DictionaryEntry kv in dict)
                        {
                            IList list = kv.Value as IList;
                            if (list == null) continue;
                            int cnt = list.Count;
                            totalUpdate += cnt;
                            if (cnt > c1)
                            {
                                c3 = c2; t3 = t2;
                                c2 = c1; t2 = t1;
                                c1 = cnt; t1 = ((Type)kv.Key).Name;
                            }
                            else if (cnt > c2)
                            {
                                c3 = c2; t3 = t2;
                                c2 = cnt; t2 = ((Type)kv.Key).Name;
                            }
                            else if (cnt > c3)
                            {
                                c3 = cnt; t3 = ((Type)kv.Key).Name;
                            }
                        }
                        if (c1 > 0)
                            topUpdateTypes = string.Format("{0}({1}), {2}({3}), {4}({5})", t1, c1, t2, c2, t3, c3);
                    }
                }

                if (FieldLateUpdateInstances != null)
                {
                    IDictionary dict = FieldLateUpdateInstances.GetValue(mgr) as IDictionary;
                    if (dict != null)
                    {
                        totalLateUpdate = 0;
                        foreach (DictionaryEntry kv in dict)
                        {
                            IList list = kv.Value as IList;
                            if (list != null) totalLateUpdate += list.Count;
                        }
                    }
                }
            }
            catch { }
        }
    }
}
