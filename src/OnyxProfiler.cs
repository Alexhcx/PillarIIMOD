using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Onyx;
using UnityEngine;

namespace PoE2PerfFix
{
    /// <summary>
    /// Zero-overhead-when-disabled per-type CPU micro-profiler for OnyxBehaviorManagerBase.
    /// When enabled (F7), times each OnyxBehavior Type bucket in Update() and LateUpdate()
    /// using Stopwatch.GetTimestamp() and reports Top 5 ms/frame consumers in the F9 HUD.
    /// </summary>
    internal static class OnyxProfiler
    {
        private sealed class BucketStat
        {
            public readonly Type BehaviorType;
            public readonly bool IsLate;
            public long Ticks;
            public long InstanceCalls;
            public int Frames;

            public BucketStat(Type type, bool isLate)
            {
                BehaviorType = type;
                IsLate = isLate;
            }

            public void Reset()
            {
                Ticks = 0;
                InstanceCalls = 0;
                Frames = 0;
            }
        }

        private struct RankedEntry
        {
            public string Name;
            public bool IsLate;
            public double MsPerFrame;
            public int AvgCount;
        }

        public static bool Enabled;
        public static bool Ready { get; private set; }

        private static Action<OnyxBehaviorManagerBase, bool> _setUpdateLocked;
        private static Func<OnyxBehaviorManagerBase, List<List<OnyxBehavior>>> _getUpdateLists;
        private static Func<OnyxBehaviorManagerBase, List<List<OnyxBehavior>>> _getLateLists;
        private static Action<OnyxBehaviorManagerBase> _processRegistrations;

        private static readonly Dictionary<Type, BucketStat> _updateStats = new Dictionary<Type, BucketStat>(128);
        private static readonly Dictionary<Type, BucketStat> _lateStats = new Dictionary<Type, BucketStat>(128);
        private static readonly List<BucketStat> _allBuckets = new List<BucketStat>(192);
        private static readonly RankedEntry[] _topEntries = new RankedEntry[5];

        private static long _totalUpdateTicks;
        private static long _totalLateTicks;
        private static int _updateFrames;
        private static int _lateFrames;

        public static void Apply(Harmony harmony)
        {
            try
            {
                _setUpdateLocked = GameReflector.CreateFieldSetter<OnyxBehaviorManagerBase, bool>("m_updateLocked");
                _getUpdateLists = GameReflector.CreateFieldGetter<OnyxBehaviorManagerBase, List<List<OnyxBehavior>>>("m_updateInstancesForIteration");
                _getLateLists = GameReflector.CreateFieldGetter<OnyxBehaviorManagerBase, List<List<OnyxBehavior>>>("m_lateUpdateInstancesForIteration");

                MethodInfo procReg = typeof(OnyxBehaviorManagerBase).GetMethod(
                    "ProcessRegistrations", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (procReg != null)
                    _processRegistrations = (Action<OnyxBehaviorManagerBase>)Delegate.CreateDelegate(
                        typeof(Action<OnyxBehaviorManagerBase>), null, procReg);

                Ready = (_setUpdateLocked != null && _getUpdateLists != null
                    && _getLateLists != null && _processRegistrations != null);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[PoE2PerfFix] OnyxProfiler init failed: " + ex.Message);
                Ready = false;
            }

            if (!Ready) return;

            Enabled = Plugin.EnableCpuProfiler.Value;

            PerfPatches.TryPatch(
                harmony,
                typeof(OnyxBehaviorManagerBase),
                "Update",
                new HarmonyMethod(typeof(OnyxProfiler), "Manager_Update_Prefix"),
                null
            );
            PerfPatches.TryPatch(
                harmony,
                typeof(OnyxBehaviorManagerBase),
                "LateUpdate",
                new HarmonyMethod(typeof(OnyxProfiler), "Manager_LateUpdate_Prefix"),
                null
            );
        }

        public static void ResetWindow()
        {
            _totalUpdateTicks = 0;
            _totalLateTicks = 0;
            _updateFrames = 0;
            _lateFrames = 0;
            for (int i = 0; i < _allBuckets.Count; i++)
                _allBuckets[i].Reset();
        }

        public static bool Toggle()
        {
            if (!Ready) return false;
            Enabled = !Enabled;
            ResetWindow();
            return Enabled;
        }

        private static BucketStat GetOrCreateBucket(Dictionary<Type, BucketStat> map, Type t, bool isLate)
        {
            BucketStat stat;
            if (!map.TryGetValue(t, out stat))
            {
                stat = new BucketStat(t, isLate);
                map[t] = stat;
                _allBuckets.Add(stat);
            }
            return stat;
        }

        private static bool Manager_Update_Prefix(OnyxBehaviorManagerBase __instance)
        {
            if (!Enabled || !Ready || __instance == null || __instance.ShowFrameTime)
                return true;

            _setUpdateLocked(__instance, true);
            List<List<OnyxBehavior>> lists = _getUpdateLists(__instance);
            int listCount = lists.Count;
            long frameTicks = 0;

            for (int i = 0; i < listCount; i++)
            {
                List<OnyxBehavior> bucket = lists[i];
                int n = bucket.Count;
                if (n == 0) continue;

                OnyxBehavior first = bucket[0];
                Type bucketType = first != null ? first.GetType() : typeof(OnyxBehavior);
                long t0 = Stopwatch.GetTimestamp();

                for (int j = 0; j < n; j++)
                {
                    try
                    {
                        bucket[j].DoUpdate();
                    }
                    catch (Exception ex)
                    {
                        UnityEngine.Debug.LogException(ex);
                    }
                }

                long elapsed = Stopwatch.GetTimestamp() - t0;
                frameTicks += elapsed;

                BucketStat stat = GetOrCreateBucket(_updateStats, bucketType, false);
                stat.Ticks += elapsed;
                stat.InstanceCalls += n;
                stat.Frames++;
            }

            _setUpdateLocked(__instance, false);
            _processRegistrations(__instance);

            _totalUpdateTicks += frameTicks;
            _updateFrames++;
            return false;
        }

        private static bool Manager_LateUpdate_Prefix(OnyxBehaviorManagerBase __instance)
        {
            if (!Enabled || !Ready || __instance == null)
                return true;

            _setUpdateLocked(__instance, true);
            List<List<OnyxBehavior>> lists = _getLateLists(__instance);
            int listCount = lists.Count;
            long frameTicks = 0;

            for (int i = 0; i < listCount; i++)
            {
                List<OnyxBehavior> bucket = lists[i];
                int n = bucket.Count;
                if (n == 0) continue;

                OnyxBehavior first = bucket[0];
                Type bucketType = first != null ? first.GetType() : typeof(OnyxBehavior);
                long t0 = Stopwatch.GetTimestamp();

                for (int j = 0; j < n; j++)
                {
                    try
                    {
                        bucket[j].DoLateUpdate();
                    }
                    catch (Exception ex)
                    {
                        UnityEngine.Debug.LogException(ex);
                    }
                }

                long elapsed = Stopwatch.GetTimestamp() - t0;
                frameTicks += elapsed;

                BucketStat stat = GetOrCreateBucket(_lateStats, bucketType, true);
                stat.Ticks += elapsed;
                stat.InstanceCalls += n;
                stat.Frames++;
            }

            _setUpdateLocked(__instance, false);
            _processRegistrations(__instance);
            __instance.OnLateUpdate.Trigger();

            _totalLateTicks += frameTicks;
            _lateFrames++;
            return false;
        }

        public static bool TakeWindowSummary(out double updMsPerFrame, out double lateMsPerFrame,
            out string topLine1, out string topLine2)
        {
            updMsPerFrame = 0.0;
            lateMsPerFrame = 0.0;
            topLine1 = "";
            topLine2 = "";

            if (!Enabled || !Ready || (_updateFrames == 0 && _lateFrames == 0))
            {
                ResetWindow();
                return false;
            }

            double ticksToMs = 1000.0 / Stopwatch.Frequency;
            int uFrames = _updateFrames > 0 ? _updateFrames : 1;
            int lFrames = _lateFrames > 0 ? _lateFrames : 1;

            updMsPerFrame = (_totalUpdateTicks * ticksToMs) / uFrames;
            lateMsPerFrame = (_totalLateTicks * ticksToMs) / lFrames;

            int topCount = 0;
            for (int i = 0; i < _topEntries.Length; i++)
                _topEntries[i] = new RankedEntry();

            for (int i = 0; i < _allBuckets.Count; i++)
            {
                BucketStat s = _allBuckets[i];
                if (s.Frames == 0 || s.Ticks <= 0) continue;

                int denom = s.IsLate ? lFrames : uFrames;
                double ms = (s.Ticks * ticksToMs) / denom;
                int avgCnt = (int)(s.InstanceCalls / s.Frames);

                // Insertion into fixed-size top-5 array (zero allocation).
                int pos = -1;
                int limit = topCount < _topEntries.Length ? topCount : _topEntries.Length;
                for (int k = 0; k < limit; k++)
                {
                    if (ms > _topEntries[k].MsPerFrame)
                    {
                        pos = k;
                        break;
                    }
                }
                if (pos == -1 && topCount < _topEntries.Length)
                    pos = topCount;

                if (pos >= 0)
                {
                    if (topCount < _topEntries.Length) topCount++;
                    for (int k = topCount - 1; k > pos; k--)
                        _topEntries[k] = _topEntries[k - 1];

                    _topEntries[pos].Name = s.BehaviorType.Name;
                    _topEntries[pos].IsLate = s.IsLate;
                    _topEntries[pos].MsPerFrame = ms;
                    _topEntries[pos].AvgCount = avgCnt;
                }
            }

            StringBuilder sb1 = new StringBuilder(128);
            StringBuilder sb2 = new StringBuilder(128);
            for (int i = 0; i < topCount; i++)
            {
                RankedEntry e = _topEntries[i];
                StringBuilder target = i < 3 ? sb1 : sb2;
                if (target.Length > 0) target.Append(" | ");
                target.AppendFormat("{0}[{1}] {2:0.00}ms({3})",
                    e.Name, e.IsLate ? "L" : "U", e.MsPerFrame, e.AvgCount);
            }

            topLine1 = sb1.ToString();
            topLine2 = sb2.ToString();
            ResetWindow();
            return true;
        }
    }
}
