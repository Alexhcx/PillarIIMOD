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
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Onyx;
using UnityEngine;

namespace PoE2PerfFix
{
    /// <summary>
    /// Zero-overhead-when-disabled per-type CPU micro-profiler for OnyxBehaviorManagerBase.
    /// When enabled (F7), times each individual OnyxBehavior instance by its exact runtime
    /// Type across Early/Default/Late managers (counting real Unity frames via Time.frameCount)
    /// and reports Top 5 in the F9 HUD + Top 8 and worst single-call spikes in LogOutput.log.
    /// </summary>
    internal static class OnyxProfiler
    {
        private sealed class BucketStat
        {
            public readonly Type BehaviorType;
            public readonly bool IsLate;

            // 0.5s HUD window accumulators
            public long Ticks;
            public long InstanceCalls;

            // Periodic log-window accumulators (flushed to LogOutput.log while F7 is ON)
            public long LogTicks;
            public long LogMaxCallTicks;
            public long LogInstanceCalls;

            public BucketStat(Type type, bool isLate)
            {
                BehaviorType = type;
                IsLate = isLate;
            }

            public void ResetHud()
            {
                Ticks = 0;
                InstanceCalls = 0;
            }

            public void ResetLog()
            {
                LogTicks = 0;
                LogMaxCallTicks = 0;
                LogInstanceCalls = 0;
            }
        }

        private struct RankedEntry
        {
            public string Name;
            public bool IsLate;
            public double MsPerFrame;
            public double MaxCallMs;
            public int AvgCount;
        }

        public static bool Enabled;
        public static bool Ready { get; private set; }

        private static Action<OnyxBehaviorManagerBase, bool> _setUpdateLocked;
        private static Func<OnyxBehaviorManagerBase, List<List<OnyxBehavior>>> _getUpdateLists;
        private static Func<OnyxBehaviorManagerBase, List<List<OnyxBehavior>>> _getLateLists;
        private static Action<OnyxBehaviorManagerBase> _processRegistrations;

        private static readonly Dictionary<Type, BucketStat> _updateStats = new Dictionary<Type, BucketStat>(256);
        private static readonly Dictionary<Type, BucketStat> _lateStats = new Dictionary<Type, BucketStat>(256);
        private static readonly List<BucketStat> _allBuckets = new List<BucketStat>(384);
        private static readonly RankedEntry[] _topHudEntries = new RankedEntry[5];
        private static readonly RankedEntry[] _topLogEntries = new RankedEntry[8];

        // Real Unity frame tracking (3 managers run per frame: Early, Default, Late)
        private static int _lastHudUpdateFrame = -1;
        private static int _lastHudLateFrame = -1;
        private static long _totalUpdateTicks;
        private static long _totalLateTicks;
        private static int _updateFrames;
        private static int _lateFrames;

        private static int _lastLogUpdateFrame = -1;
        private static int _lastLogLateFrame = -1;
        private static long _curLogUpdateFrameTicks;
        private static long _curLogLateFrameTicks;
        private static long _logTotalUpdateTicks;
        private static long _logTotalLateTicks;
        private static long _logMaxUpdateFrameTicks;
        private static long _logMaxLateFrameTicks;
        private static int _logUpdateFrames;
        private static int _logLateFrames;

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
            _lastHudUpdateFrame = -1;
            _lastHudLateFrame = -1;
            _totalUpdateTicks = 0;
            _totalLateTicks = 0;
            _updateFrames = 0;
            _lateFrames = 0;
            for (int i = 0; i < _allBuckets.Count; i++)
                _allBuckets[i].ResetHud();
        }

        public static void ResetLogWindow()
        {
            _lastLogUpdateFrame = -1;
            _lastLogLateFrame = -1;
            _curLogUpdateFrameTicks = 0;
            _curLogLateFrameTicks = 0;
            _logTotalUpdateTicks = 0;
            _logTotalLateTicks = 0;
            _logMaxUpdateFrameTicks = 0;
            _logMaxLateFrameTicks = 0;
            _logUpdateFrames = 0;
            _logLateFrames = 0;
            for (int i = 0; i < _allBuckets.Count; i++)
                _allBuckets[i].ResetLog();
        }

        public static bool Toggle()
        {
            if (!Ready) return false;
            Enabled = !Enabled;
            ResetWindow();
            ResetLogWindow();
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

            int frameNo = Time.frameCount;
            if (frameNo != _lastHudUpdateFrame)
            {
                _lastHudUpdateFrame = frameNo;
                _updateFrames++;
            }
            if (frameNo != _lastLogUpdateFrame)
            {
                if (_curLogUpdateFrameTicks > _logMaxUpdateFrameTicks)
                    _logMaxUpdateFrameTicks = _curLogUpdateFrameTicks;
                _curLogUpdateFrameTicks = 0;
                _lastLogUpdateFrame = frameNo;
                _logUpdateFrames++;
            }

            _setUpdateLocked(__instance, true);
            List<List<OnyxBehavior>> lists = _getUpdateLists(__instance);
            int listCount = lists.Count;
            long managerTicks = 0;

            Type lastType = null;
            BucketStat lastStat = null;

            for (int i = 0; i < listCount; i++)
            {
                List<OnyxBehavior> bucket = lists[i];
                int n = bucket.Count;
                for (int j = 0; j < n; j++)
                {
                    OnyxBehavior item = bucket[j];
                    if (item == null) continue;

                    Type t = item.GetType();
                    BucketStat stat;
                    if (ReferenceEquals(t, lastType))
                    {
                        stat = lastStat;
                    }
                    else
                    {
                        stat = GetOrCreateBucket(_updateStats, t, false);
                        lastType = t;
                        lastStat = stat;
                    }

                    long t0 = Stopwatch.GetTimestamp();
                    try
                    {
                        item.DoUpdate();
                    }
                    catch (Exception ex)
                    {
                        UnityEngine.Debug.LogException(ex);
                    }
                    long elapsed = Stopwatch.GetTimestamp() - t0;

                    managerTicks += elapsed;
                    stat.Ticks += elapsed;
                    stat.InstanceCalls++;
                    stat.LogTicks += elapsed;
                    if (elapsed > stat.LogMaxCallTicks) stat.LogMaxCallTicks = elapsed;
                    stat.LogInstanceCalls++;
                }
            }

            _setUpdateLocked(__instance, false);
            _processRegistrations(__instance);

            _totalUpdateTicks += managerTicks;
            _logTotalUpdateTicks += managerTicks;
            _curLogUpdateFrameTicks += managerTicks;
            return false;
        }

        private static bool Manager_LateUpdate_Prefix(OnyxBehaviorManagerBase __instance)
        {
            if (!Enabled || !Ready || __instance == null)
                return true;

            int frameNo = Time.frameCount;
            if (frameNo != _lastHudLateFrame)
            {
                _lastHudLateFrame = frameNo;
                _lateFrames++;
            }
            if (frameNo != _lastLogLateFrame)
            {
                if (_curLogLateFrameTicks > _logMaxLateFrameTicks)
                    _logMaxLateFrameTicks = _curLogLateFrameTicks;
                _curLogLateFrameTicks = 0;
                _lastLogLateFrame = frameNo;
                _logLateFrames++;
            }

            _setUpdateLocked(__instance, true);
            List<List<OnyxBehavior>> lists = _getLateLists(__instance);
            int listCount = lists.Count;
            long managerTicks = 0;

            Type lastType = null;
            BucketStat lastStat = null;

            for (int i = 0; i < listCount; i++)
            {
                List<OnyxBehavior> bucket = lists[i];
                int n = bucket.Count;
                for (int j = 0; j < n; j++)
                {
                    OnyxBehavior item = bucket[j];
                    if (item == null) continue;

                    Type t = item.GetType();
                    BucketStat stat;
                    if (ReferenceEquals(t, lastType))
                    {
                        stat = lastStat;
                    }
                    else
                    {
                        stat = GetOrCreateBucket(_lateStats, t, true);
                        lastType = t;
                        lastStat = stat;
                    }

                    long t0 = Stopwatch.GetTimestamp();
                    try
                    {
                        item.DoLateUpdate();
                    }
                    catch (Exception ex)
                    {
                        UnityEngine.Debug.LogException(ex);
                    }
                    long elapsed = Stopwatch.GetTimestamp() - t0;

                    managerTicks += elapsed;
                    stat.Ticks += elapsed;
                    stat.InstanceCalls++;
                    stat.LogTicks += elapsed;
                    if (elapsed > stat.LogMaxCallTicks) stat.LogMaxCallTicks = elapsed;
                    stat.LogInstanceCalls++;
                }
            }

            _setUpdateLocked(__instance, false);
            _processRegistrations(__instance);
            __instance.OnLateUpdate.Trigger();

            _totalLateTicks += managerTicks;
            _logTotalLateTicks += managerTicks;
            _curLogLateFrameTicks += managerTicks;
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
            for (int i = 0; i < _topHudEntries.Length; i++)
                _topHudEntries[i] = new RankedEntry();

            for (int i = 0; i < _allBuckets.Count; i++)
            {
                BucketStat s = _allBuckets[i];
                if (s.InstanceCalls == 0 || s.Ticks <= 0) continue;

                int denom = s.IsLate ? lFrames : uFrames;
                double ms = (s.Ticks * ticksToMs) / denom;
                int avgCnt = (int)((s.InstanceCalls + (denom / 2)) / denom);

                int pos = -1;
                int limit = topCount < _topHudEntries.Length ? topCount : _topHudEntries.Length;
                for (int k = 0; k < limit; k++)
                {
                    if (ms > _topHudEntries[k].MsPerFrame)
                    {
                        pos = k;
                        break;
                    }
                }
                if (pos == -1 && topCount < _topHudEntries.Length)
                    pos = topCount;

                if (pos >= 0)
                {
                    if (topCount < _topHudEntries.Length) topCount++;
                    for (int k = topCount - 1; k > pos; k--)
                        _topHudEntries[k] = _topHudEntries[k - 1];

                    _topHudEntries[pos].Name = s.BehaviorType.Name;
                    _topHudEntries[pos].IsLate = s.IsLate;
                    _topHudEntries[pos].MsPerFrame = ms;
                    _topHudEntries[pos].AvgCount = avgCnt;
                }
            }

            StringBuilder sb1 = new StringBuilder(128);
            StringBuilder sb2 = new StringBuilder(128);
            for (int i = 0; i < topCount; i++)
            {
                RankedEntry e = _topHudEntries[i];
                StringBuilder target = i < 3 ? sb1 : sb2;
                if (target.Length > 0) target.Append(" | ");
                target.AppendFormat(CultureInfo.InvariantCulture, "{0}[{1}] {2:0.00}ms({3})",
                    e.Name, e.IsLate ? "L" : "U", e.MsPerFrame, e.AvgCount);
            }

            topLine1 = sb1.ToString();
            topLine2 = sb2.ToString();
            ResetWindow();
            return true;
        }

        /// <summary>
        /// Builds a single invariant-culture log line summarizing the Top 8 exact OnyxBehavior
        /// types (avg ms/frame + worst single instance call ms) plus the overall #1 single-call
        /// spike culprit over the log window, then resets the log window accumulators.
        /// </summary>
        public static bool TakeLogSummary(out string summary)
        {
            summary = "";
            if (!Ready || (_logUpdateFrames == 0 && _logLateFrames == 0))
            {
                ResetLogWindow();
                return false;
            }

            if (_curLogUpdateFrameTicks > _logMaxUpdateFrameTicks)
                _logMaxUpdateFrameTicks = _curLogUpdateFrameTicks;
            if (_curLogLateFrameTicks > _logMaxLateFrameTicks)
                _logMaxLateFrameTicks = _curLogLateFrameTicks;

            double ticksToMs = 1000.0 / Stopwatch.Frequency;
            int uFrames = _logUpdateFrames > 0 ? _logUpdateFrames : 1;
            int lFrames = _logLateFrames > 0 ? _logLateFrames : 1;

            double updMs = (_logTotalUpdateTicks * ticksToMs) / uFrames;
            double lateMs = (_logTotalLateTicks * ticksToMs) / lFrames;
            double maxUpdFrameMs = _logMaxUpdateFrameTicks * ticksToMs;
            double maxLateFrameMs = _logMaxLateFrameTicks * ticksToMs;

            int topCount = 0;
            for (int i = 0; i < _topLogEntries.Length; i++)
                _topLogEntries[i] = new RankedEntry();

            string worstCallName = "";
            bool worstCallLate = false;
            double worstCallMs = 0.0;

            for (int i = 0; i < _allBuckets.Count; i++)
            {
                BucketStat s = _allBuckets[i];
                if (s.LogInstanceCalls == 0 || s.LogTicks <= 0) continue;

                int denom = s.IsLate ? lFrames : uFrames;
                double ms = (s.LogTicks * ticksToMs) / denom;
                double maxMs = s.LogMaxCallTicks * ticksToMs;
                int avgCnt = (int)((s.LogInstanceCalls + (denom / 2)) / denom);

                if (maxMs > worstCallMs)
                {
                    worstCallMs = maxMs;
                    worstCallName = s.BehaviorType.Name;
                    worstCallLate = s.IsLate;
                }

                int pos = -1;
                int limit = topCount < _topLogEntries.Length ? topCount : _topLogEntries.Length;
                for (int k = 0; k < limit; k++)
                {
                    if (ms > _topLogEntries[k].MsPerFrame)
                    {
                        pos = k;
                        break;
                    }
                }
                if (pos == -1 && topCount < _topLogEntries.Length)
                    pos = topCount;

                if (pos >= 0)
                {
                    if (topCount < _topLogEntries.Length) topCount++;
                    for (int k = topCount - 1; k > pos; k--)
                        _topLogEntries[k] = _topLogEntries[k - 1];

                    _topLogEntries[pos].Name = s.BehaviorType.Name;
                    _topLogEntries[pos].IsLate = s.IsLate;
                    _topLogEntries[pos].MsPerFrame = ms;
                    _topLogEntries[pos].MaxCallMs = maxMs;
                    _topLogEntries[pos].AvgCount = avgCnt;
                }
            }

            CultureInfo inv = CultureInfo.InvariantCulture;
            StringBuilder sb = new StringBuilder(384);
            sb.AppendFormat(inv,
                "frames={0} Onyx={1:0.00}ms/f (Upd={2:0.00} max={3:0.0} | Late={4:0.00} max={5:0.0})",
                uFrames, updMs + lateMs, updMs, maxUpdFrameMs, lateMs, maxLateFrameMs);
            if (worstCallName.Length > 0)
            {
                sb.AppendFormat(inv, " | WorstCall={0}[{1}] {2:0.00}ms",
                    worstCallName, worstCallLate ? "L" : "U", worstCallMs);
            }
            sb.Append(" | Top8: ");
            for (int i = 0; i < topCount; i++)
            {
                RankedEntry e = _topLogEntries[i];
                if (i > 0) sb.Append(" ; ");
                sb.AppendFormat(inv, "{0}[{1}]={2:0.00}ms(maxCall {3:0.0},n={4})",
                    e.Name, e.IsLate ? "L" : "U", e.MsPerFrame, e.MaxCallMs, e.AvgCount);
            }

            summary = sb.ToString();
            ResetLogWindow();
            return true;
        }
    }
}
