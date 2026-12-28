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
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx;
using UnityEngine;
using UnityEngine.Profiling;

namespace PoE2PerfFix
{
    /// <summary>
    /// Lightweight runtime diagnostic HUD (F9) + CSV telemetry logger.
    /// Measures FPS, frame spikes, native Mono Boehm GC heap/incremental status,
    /// and exact sizes of every known leak-prone collection across a play session.
    /// </summary>
    internal sealed class TelemetryMonitor : MonoBehaviour
    {
        public static TelemetryMonitor Instance { get; private set; }

        private bool _showOverlay;
        private float _sessionStartRealtime;

        private FrameWindow _hudWindow;
        private FrameWindow _csvWindow;
        private FrameWindow _profLogWindow;

        private struct FrameWindow
        {
            public int Frames;
            public float Seconds;
            public float MaxSpikeMs;

            public void Add(float dt)
            {
                if (dt <= 0f) return;
                Frames++;
                Seconds += dt;
                MaxSpikeMs = Math.Max(MaxSpikeMs, dt * 1000f);
            }
        }

        // GC rate & managed allocation rate tracking
        private int _lastGcCount;
        private int _gcDeltaWindow;
        private long _lastGcUsedBytes;
        private double _allocRateMbPerSec;

        // CPU profiler window cache
        private bool _hasCpuProfile;
        private double _cpuUpdMs;
        private double _cpuLateMs;
        private string _cpuTopLine1 = "";
        private string _cpuTopLine2 = "";

        // Cached display string (rebuilt only every 0.5s to keep HUD near-zero allocation)
        private string _hudText = "Initializing PoE2PerfFix Telemetry...";
        private GUIStyle _boxStyle;
        private GUIStyle _textStyle;
        private Rect _hudRect = new Rect(12f, 12f, 590f, 380f);
        private string _csvPath;
        private bool _csvErrorLogged;

        private struct MetricsSnapshot
        {
            public float SessionSec;
            public string MapName;
            public int SceneLoads;
            public int LoadedScenes;
            public string StreamMode;
            public bool InCombat;
            public float Fps;
            public float FrameMs;
            public float MaxSpikeMs;
            public MonoGcNative.GcSnapshot Gc;
            public long UnityAllocatedBytes, UnityReservedBytes;
            public int AbilitiesTotal, AbilitiesDead;
            public int AttacksTotal, AttacksDead;
            public int ConsumablesTotal, ConsumablesDead;
            public int TogglesActive, TogglesActiveNulls, TogglesInactive, TogglesInactiveNulls;
            public int EffectsCache, ProjCache, TrapCache, LoadedAssetsCache, GlossaryCache;
            public int OnyxObjectsCount;
            public int OnyxUpdateCount, OnyxLateUpdateCount;
            public string TopOnyxUpdateTypes;
            public int Factions, AiControllers, Movers, Projectiles, UiLabels;
        }

        private void Awake()
        {
            Instance = this;
            _showOverlay = Plugin.EnableOverlay.Value;
            _sessionStartRealtime = Time.realtimeSinceStartup;
            _csvPath = Path.Combine(Paths.BepInExRootPath, "PoE2PerfFix_telemetry_v2.csv");
            MonoGcNative.GcSnapshot gc0 = MonoGcNative.Capture();
            _lastGcCount = gc0.CollectionCount;
            _lastGcUsedBytes = gc0.UsedBytes;
        }

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;
            _hudWindow.Add(dt);
            if (Plugin.EnableCsvLogging.Value) _csvWindow.Add(dt);
            if (OnyxProfiler.Enabled) _profLogWindow.Add(dt);

            if (Input.GetKeyDown(Plugin.ToggleOverlayKey.Value))
            {
                _showOverlay = !_showOverlay;
            }

            if (Input.GetKeyDown(Plugin.ToggleProfilerKey.Value))
            {
                if (OnyxProfiler.Enabled && _profLogWindow.Seconds >= 1f)
                    FlushProfilerLog("STOP");
                bool nowOn = OnyxProfiler.Toggle();
                _profLogWindow = new FrameWindow();
                if (nowOn) _showOverlay = true;
                Plugin.Log.LogInfo("[PoE2PerfFix] Per-type CPU profiler " + (nowOn ? "ENABLED" : "DISABLED"));
            }

            if (Input.GetKeyDown(Plugin.ManualCleanupKey.Value))
            {
                StartCoroutine(PerfPatches.RunManualCleanup());
            }

            if (_hudWindow.Seconds >= 0.5f)
            {
                PerfPatches.CheckForCollection();
                if (_showOverlay)
                {
                    MetricsSnapshot snap = CaptureMetrics(_hudWindow);
                    UpdateAllocRate(snap.Gc, _hudWindow.Seconds);
                    _hasCpuProfile = OnyxProfiler.TakeWindowSummary(out _cpuUpdMs, out _cpuLateMs, out _cpuTopLine1, out _cpuTopLine2);
                    RebuildHudText(snap);
                }
                else if (OnyxProfiler.Enabled)
                {
                    UpdateAllocRate(MonoGcNative.Capture(), _hudWindow.Seconds);
                    OnyxProfiler.ResetWindow();
                }
                _hudWindow = new FrameWindow();
            }

            if (OnyxProfiler.Enabled && _profLogWindow.Seconds >= Mathf.Max(5f, Plugin.ProfilerLogIntervalSeconds.Value))
                FlushProfilerLog("TICK");

            if (Plugin.EnableCsvLogging.Value && _csvWindow.Seconds >= Mathf.Max(2f, Plugin.CsvIntervalSeconds.Value))
                LogCsvSnapshot("TICK");
        }

        private void UpdateAllocRate(MonoGcNative.GcSnapshot gc, float elapsedSec)
        {
            _gcDeltaWindow = gc.CollectionCount - _lastGcCount;
            if (_gcDeltaWindow == 0 && _lastGcUsedBytes > 0 && gc.UsedBytes >= _lastGcUsedBytes && elapsedSec > 0.05f)
            {
                double instantMbPerSec = (gc.UsedBytes - _lastGcUsedBytes) / (1048576.0 * elapsedSec);
                _allocRateMbPerSec = _allocRateMbPerSec <= 0.0
                    ? instantMbPerSec
                    : (_allocRateMbPerSec * 0.6 + instantMbPerSec * 0.4);
            }
            _lastGcCount = gc.CollectionCount;
            _lastGcUsedBytes = gc.UsedBytes;
        }

        private void OnApplicationQuit()
        {
            if (OnyxProfiler.Enabled && _profLogWindow.Seconds >= 1f)
                FlushProfilerLog("QUIT");
        }

        private void FlushProfilerLog(string tag)
        {
            FrameWindow w = _profLogWindow;
            _profLogWindow = new FrameWindow();
            string profSummary;
            if (!OnyxProfiler.TakeLogSummary(out profSummary)) return;

            float fps = w.Seconds > 0f ? w.Frames / w.Seconds : 0f;
            CultureInfo inv = CultureInfo.InvariantCulture;
            Plugin.Log.LogInfo(string.Format(inv,
                "[PoE2PerfFix][CPU:{0}] map={1} combat={2} FPS={3:0.0} spk={4:0.0}ms alloc={5:0.00}MB/s | {6}",
                tag,
                GameReflector.GetCurrentMapName(),
                GameReflector.GetInCombat() ? 1 : 0,
                fps,
                w.MaxSpikeMs,
                _allocRateMbPerSec,
                profSummary));
        }

        private static void CountWeakRefList(List<WeakReference> list, out int total, out int dead)
        {
            total = -1;
            dead = 0;
            if (list == null) return;
            total = list.Count;
            for (int i = 0; i < total; i++)
            {
                WeakReference wr = list[i];
                if (wr == null || !wr.IsAlive) dead++;
            }
        }

        private MetricsSnapshot CaptureMetrics(FrameWindow window)
        {
            MetricsSnapshot s = new MetricsSnapshot();
            s.SessionSec = Time.realtimeSinceStartup - _sessionStartRealtime;
            s.MapName = GameReflector.GetCurrentMapName();
            s.SceneLoads = GameReflector.GetNumSceneLoads();
            s.LoadedScenes = GameReflector.GetLoadedScenesCount();
            s.StreamMode = GameReflector.GetSceneStreamingModeName();
            s.InCombat = GameReflector.GetInCombat();
            s.Fps = window.Seconds > 0 ? window.Frames / window.Seconds : 0;
            s.FrameMs = window.Frames > 0 ? window.Seconds * 1000f / window.Frames : 0;
            s.MaxSpikeMs = window.MaxSpikeMs;
            s.Gc = MonoGcNative.Capture();
            s.UnityAllocatedBytes = Profiler.GetTotalAllocatedMemoryLong();
            s.UnityReservedBytes = Profiler.GetTotalReservedMemoryLong();

            CountWeakRefList(GameReflector.GetAbilitiesList(), out s.AbilitiesTotal, out s.AbilitiesDead);
            CountWeakRefList(GameReflector.GetAttacksList(), out s.AttacksTotal, out s.AttacksDead);
            CountWeakRefList(GameReflector.GetConsumablesList(), out s.ConsumablesTotal, out s.ConsumablesDead);

            int scriptInact;
            GameReflector.GetConditionalToggleCounts(out s.TogglesActive, out s.TogglesActiveNulls, out s.TogglesInactive, out s.TogglesInactiveNulls, out scriptInact);

            s.EffectsCache = GameReflector.GetCollectionCount(GameReflector.FieldEffectsPrefabCache);
            s.ProjCache = GameReflector.GetCollectionCount(GameReflector.FieldProjectilePrefabCache);
            s.TrapCache = GameReflector.GetCollectionCount(GameReflector.FieldTrapPrefabCache);
            s.LoadedAssetsCache = GameReflector.GetCollectionCount(GameReflector.FieldLoadedAssets);
            s.GlossaryCache = GameReflector.GetCollectionCount(GameReflector.FieldGlossaryCachedResults);
            s.OnyxObjectsCount = GameReflector.GetCollectionCount(GameReflector.FieldAllOnyxObjects);

            GameReflector.GetOnyxBehaviorCounts(out s.OnyxUpdateCount, out s.OnyxLateUpdateCount, out s.TopOnyxUpdateTypes);

            s.Factions = GameReflector.GetCollectionCount(GameReflector.FieldActiveFactions);
            s.AiControllers = GameReflector.GetCollectionCount(GameReflector.FieldActiveAIControllers);
            s.Movers = GameReflector.GetCollectionCount(GameReflector.FieldActiveMovers);
            s.Projectiles = GameReflector.GetCollectionCount(GameReflector.FieldActiveProjectiles);
            s.UiLabels = GameReflector.GetCollectionCount(GameReflector.FieldAllUILabels);
            return s;
        }

        private void RebuildHudText(MetricsSnapshot s)
        {
            double usedMb = s.Gc.UsedBytes / (1024.0 * 1024.0);
            double heapMb = s.Gc.HeapBytes / (1024.0 * 1024.0);
            StringBuilder sb = new StringBuilder(768);
            sb.AppendFormat("PoE2PerfFix v" + Plugin.PluginVersion + " | Session: {0:0}s | Map: {1} {2}\n",
                s.SessionSec, s.MapName, s.InCombat ? "[COMBAT]" : "");
            sb.AppendFormat("FPS: {0:0.0} ({1:0.00} ms) | Max Spike(0.5s): {2:0.00} ms\n",
                s.Fps, s.FrameMs, s.MaxSpikeMs);
            sb.AppendFormat("Mono GC: {0} | Heap: {1:0.0}/{2:0.0} MB | GCs: {3} (+{4}) | Alloc: {5:0.00} MB/s\n",
                !s.Gc.NativeAvailable ? "UNKNOWN" : s.Gc.IsIncremental
                    ? string.Format("INCREMENTAL ({0:0.0}ms)", s.Gc.TimeSliceMs)
                    : "STOP-THE-WORLD (OFF)",
                usedMb, heapMb, s.Gc.CollectionCount, _gcDeltaWindow, _allocRateMbPerSec);
            sb.AppendFormat("Unity: {0:0.0} MB allocated / {1:0.0} MB reserved\n",
                s.UnityAllocatedBytes / 1048576.0, s.UnityReservedBytes / 1048576.0);
            sb.AppendFormat("Scenes: Loads={0} | InRAM={1} | StreamMode={2}\n",
                s.SceneLoads, s.LoadedScenes, s.StreamMode);
            sb.AppendLine("--- Leak & Per-Frame Counters ---");
            sb.AppendFormat("Abilities : {0,5} (Dead:{1,4}) | Purged total: {2}\n",
                s.AbilitiesTotal, s.AbilitiesDead, PerfPatches.TotalAbilitiesPurged);
            sb.AppendFormat("Attacks   : {0,5} (Dead:{1,4}, Act:{2,2}) | Purged: {3}\n",
                s.AttacksTotal, s.AttacksDead, HotPathPatches.ActiveAttackCount, PerfPatches.TotalAttacksPurged);
            sb.AppendFormat("Consumable: {0,5} (Dead:{1,4}, Arm:{2,2}) | Purged: {3} | Onyx: {4} (Prg:{5})\n",
                s.ConsumablesTotal, s.ConsumablesDead, HotPathPatches.ArmedConsumableCount, PerfPatches.TotalConsumablesPurged,
                s.OnyxObjectsCount, PerfPatches.TotalOnyxPurged);
            sb.AppendFormat("CondToggle: Act={0} (Null:{1}) Inact={2} (Null:{3}) | Purged: {4}\n",
                s.TogglesActive, s.TogglesActiveNulls, s.TogglesInactive, s.TogglesInactiveNulls, PerfPatches.TotalTogglesPurged);
            sb.AppendFormat("Caches    : VFX={0} Proj={1} Trap={2} Assets={3} Glos={4} | EvPrg={5} ClothSkp={6}\n",
                s.EffectsCache, s.ProjCache, s.TrapCache, s.LoadedAssetsCache, s.GlossaryCache,
                PerfPatches.TotalEventsPurged, HotPathPatches.TotalClothFramesSkipped);
            sb.AppendFormat("OnyxUpdate: {0} | LateUpd: {1} | Top: {2}\n",
                s.OnyxUpdateCount, s.OnyxLateUpdateCount, s.TopOnyxUpdateTypes);
            sb.AppendFormat("World/UI  : Factions={0} AI={1} Movers={2} Proj={3} UILabels={4}\n",
                s.Factions, s.AiControllers, s.Movers, s.Projectiles, s.UiLabels);
            if (OnyxProfiler.Enabled)
            {
                if (_hasCpuProfile)
                {
                    sb.AppendFormat("CPU Prof  : Onyx={0:0.00} ms/f (Upd:{1:0.00} Late:{2:0.00})\n",
                        _cpuUpdMs + _cpuLateMs, _cpuUpdMs, _cpuLateMs);
                    if (_cpuTopLine1.Length > 0) sb.Append("  Top1-3  : ").Append(_cpuTopLine1).Append('\n');
                    if (_cpuTopLine2.Length > 0) sb.Append("  Top4-5  : ").Append(_cpuTopLine2).Append('\n');
                }
                else
                {
                    sb.AppendLine("CPU Prof  : Sampling...");
                }
                _hudRect.height = 465f;
            }
            else
            {
                _hudRect.height = 395f;
            }
            sb.AppendFormat("Pack A/B  : Cloth={0} Itm={1} Atk={2} Abil={3} UI={4} Log={5}\n",
                Plugin.OptimizeVerletCloth.Value ? "ON" : "OFF",
                Plugin.OptimizeItemManager.Value ? "ON" : "OFF",
                Plugin.OptimizeAttackManager.Value ? "ON" : "OFF",
                Plugin.OptimizeAbilityManager.Value ? "ON" : "OFF",
                (Plugin.OptimizeStatusEffectUI.Value || UiAndAbilityPatches.PortraitBarPatchActive || Plugin.OptimizeUIPanelSort.Value) ? "ON" : "OFF",
                Plugin.OptimizeCombatLogBatching.Value ? "ON" : "OFF");
            sb.AppendFormat("Skips     : Cloth={0} StatUI={1} Port={2} Log={3} AbilThr={4}\n",
                HotPathPatches.TotalClothFramesSkipped,
                UiAndAbilityPatches.TotalStatusLinesSkipped,
                UiAndAbilityPatches.TotalPortraitRefreshesSkipped,
                UiAndAbilityPatches.TotalConsoleBatchesSkipped,
                UiAndAbilityPatches.TotalAbilityTicksThrottled);
            sb.AppendFormat("[{0}] CPU Prof:{1} | [{2}] HUD | [{3}] Purge+GC | [{4}] Rings:{5}",
                Plugin.ToggleProfilerKey.Value, OnyxProfiler.Enabled ? "ON" : "OFF",
                Plugin.ToggleOverlayKey.Value, Plugin.ManualCleanupKey.Value,
                Plugin.ToggleSelectionCirclesKey.Value, Plugin.HideSelectionCircles.Value ? "Hidden" : "Default");

            _hudText = sb.ToString();
        }

        public void LogCsvSnapshot(string eventTag)
        {
            if (!Plugin.EnableCsvLogging.Value) return;
            FrameWindow window = _csvWindow;
            _csvWindow = new FrameWindow();
            try
            {
                MetricsSnapshot s = CaptureMetrics(window);
                CultureInfo inv = CultureInfo.InvariantCulture;

                string line = string.Format(inv,
                    "{0},{1},{2:0.0},{3},{4},{5},{6},{7}," +
                    "{8:0.0},{9:0.00},{10:0.00},{11},{12:0.0},{13:0.0},{14:0.0},{15}," +
                    "{16},{17},{18},{19},{20},{21}," +
                    "{22},{23},{24},{25},{26},{27}," +
                    "{28},{29},{30},{31},{32},{33},{34}," +
                    "{35},{36},{37},{38},{39},{40},{41:0.0},{42:0.0},{43:0.000}\r\n",
                    DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", inv),
                    eventTag,
                    s.SessionSec,
                    (s.MapName ?? "").Replace(",", "_"),
                    s.SceneLoads,
                    s.LoadedScenes,
                    s.StreamMode,
                    s.InCombat ? 1 : 0,
                    s.Fps,
                    s.FrameMs,
                    s.MaxSpikeMs,
                    !s.Gc.NativeAvailable ? -1 : s.Gc.IsIncremental ? 1 : 0,
                    s.Gc.TimeSliceMs,
                    s.Gc.UsedBytes / (1024.0 * 1024.0),
                    s.Gc.HeapBytes / (1024.0 * 1024.0),
                    s.Gc.CollectionCount,
                    s.AbilitiesTotal,
                    s.AbilitiesDead,
                    PerfPatches.TotalAbilitiesPurged,
                    s.AttacksTotal,
                    s.AttacksDead,
                    PerfPatches.TotalAttacksPurged,
                    s.ConsumablesTotal,
                    s.ConsumablesDead,
                    s.TogglesActive,
                    s.TogglesActiveNulls,
                    s.TogglesInactive,
                    PerfPatches.TotalTogglesPurged,
                    s.EffectsCache,
                    s.ProjCache,
                    s.TrapCache,
                    s.LoadedAssetsCache,
                    s.OnyxObjectsCount,
                    s.OnyxUpdateCount,
                    s.OnyxLateUpdateCount,
                    s.Factions,
                    s.AiControllers,
                    s.Movers,
                    s.Projectiles,
                    s.UiLabels,
                    PerfPatches.TotalOnyxPurged,
                    s.UnityAllocatedBytes / 1048576.0,
                    s.UnityReservedBytes / 1048576.0,
                    window.Seconds);

                TelemetryCsv.Append(_csvPath, line, Plugin.CsvMaxSizeMB.Value * 1024L * 1024L);
                _csvErrorLogged = false;
            }
            catch (Exception ex)
            {
                if (!_csvErrorLogged) Plugin.Log.LogWarning("[PoE2PerfFix] CSV snapshot failed: " + ex);
                _csvErrorLogged = true;
            }
        }

        private void EnsureStyles()
        {
            if (_boxStyle == null)
            {
                Texture2D bg = new Texture2D(1, 1);
                bg.SetPixel(0, 0, new Color(0.05f, 0.06f, 0.09f, 0.84f));
                bg.Apply();

                _boxStyle = new GUIStyle(GUI.skin.box);
                _boxStyle.normal.background = bg;
                _boxStyle.padding = new RectOffset(10, 10, 8, 8);
            }
            if (_textStyle == null)
            {
                _textStyle = new GUIStyle(GUI.skin.label);
                _textStyle.fontSize = 13;
                _textStyle.normal.textColor = new Color(0.92f, 0.96f, 1.0f, 1.0f);
                _textStyle.alignment = TextAnchor.UpperLeft;
                _textStyle.wordWrap = false;
            }
        }

        private void OnGUI()
        {
            if (!_showOverlay) return;
            EnsureStyles();
            GUI.Box(_hudRect, GUIContent.none, _boxStyle);
            Rect inner = new Rect(_hudRect.x + 10f, _hudRect.y + 8f, _hudRect.width - 20f, _hudRect.height - 16f);
            GUI.Label(inner, _hudText, _textStyle);
        }
    }
}
