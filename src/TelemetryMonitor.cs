using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx;
using UnityEngine;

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
        private float _sampleTimer;
        private float _csvTimer;
        private float _sessionStartRealtime;

        // Frame timing stats
        private int _framesInWindow;
        private float _timeInWindow;
        private float _fpsAvg;
        private float _frameMsAvg;
        private float _maxSpikeMsWindow;
        private float _lastMaxSpikeMs;

        // GC rate tracking
        private int _lastGcCount;
        private int _gcDeltaWindow;

        // Cached display string (rebuilt only every 0.5s to keep HUD near-zero allocation)
        private string _hudText = "Initializing PoE2PerfFix Telemetry...";
        private GUIStyle _boxStyle;
        private GUIStyle _textStyle;
        private Rect _hudRect = new Rect(12f, 12f, 540f, 340f);
        private string _csvPath;
        private bool _csvHeaderWritten;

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
            public int AbilitiesTotal, AbilitiesDead;
            public int AttacksTotal, AttacksDead;
            public int ConsumablesTotal, ConsumablesDead;
            public int TogglesActive, TogglesActiveNulls, TogglesInactive, TogglesInactiveNulls;
            public int EffectsCache, ProjCache, TrapCache, LoadedAssetsCache;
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
            _csvPath = Path.Combine(Paths.BepInExRootPath, "PoE2PerfFix_telemetry.csv");
            MonoGcNative.GcSnapshot gc0 = MonoGcNative.Capture();
            _lastGcCount = gc0.CollectionCount;
        }

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;
            if (dt > 0f && dt < 5f)
            {
                _framesInWindow++;
                _timeInWindow += dt;
                float ms = dt * 1000f;
                if (ms > _maxSpikeMsWindow) _maxSpikeMsWindow = ms;
            }

            if (Input.GetKeyDown(Plugin.ToggleOverlayKey.Value))
            {
                _showOverlay = !_showOverlay;
            }

            if (Input.GetKeyDown(Plugin.ManualCleanupKey.Value))
            {
                PerfPatches.RunManualCleanup();
            }

            _sampleTimer += dt;
            if (_sampleTimer >= 0.5f)
            {
                if (_timeInWindow > 0.0001f)
                {
                    _fpsAvg = _framesInWindow / _timeInWindow;
                    _frameMsAvg = (_timeInWindow / _framesInWindow) * 1000f;
                }
                _lastMaxSpikeMs = _maxSpikeMsWindow;
                _framesInWindow = 0;
                _timeInWindow = 0f;
                _maxSpikeMsWindow = 0f;
                _sampleTimer = 0f;

                if (_showOverlay)
                {
                    MetricsSnapshot snap = CaptureMetrics();
                    RebuildHudText(snap);
                }
            }

            if (Plugin.EnableCsvLogging.Value)
            {
                _csvTimer += dt;
                float interval = Mathf.Max(2f, Plugin.CsvIntervalSeconds.Value);
                if (_csvTimer >= interval)
                {
                    _csvTimer = 0f;
                    LogCsvSnapshot("TICK");
                }
            }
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

        private MetricsSnapshot CaptureMetrics()
        {
            MetricsSnapshot s = new MetricsSnapshot();
            s.SessionSec = Time.realtimeSinceStartup - _sessionStartRealtime;
            s.MapName = GameReflector.GetCurrentMapName();
            s.SceneLoads = GameReflector.GetNumSceneLoads();
            s.LoadedScenes = GameReflector.GetLoadedScenesCount();
            s.StreamMode = GameReflector.GetSceneStreamingModeName();
            s.InCombat = GameReflector.GetInCombat();
            s.Fps = _fpsAvg;
            s.FrameMs = _frameMsAvg;
            s.MaxSpikeMs = _lastMaxSpikeMs;
            s.Gc = MonoGcNative.Capture();

            _gcDeltaWindow = s.Gc.CollectionCount - _lastGcCount;
            _lastGcCount = s.Gc.CollectionCount;

            CountWeakRefList(GameReflector.GetAbilitiesList(), out s.AbilitiesTotal, out s.AbilitiesDead);
            CountWeakRefList(GameReflector.GetAttacksList(), out s.AttacksTotal, out s.AttacksDead);
            CountWeakRefList(GameReflector.GetConsumablesList(), out s.ConsumablesTotal, out s.ConsumablesDead);

            int scriptInact;
            GameReflector.GetConditionalToggleCounts(out s.TogglesActive, out s.TogglesActiveNulls, out s.TogglesInactive, out s.TogglesInactiveNulls, out scriptInact);

            s.EffectsCache = GameReflector.GetCollectionCount(GameReflector.FieldEffectsPrefabCache);
            s.ProjCache = GameReflector.GetCollectionCount(GameReflector.FieldProjectilePrefabCache);
            s.TrapCache = GameReflector.GetCollectionCount(GameReflector.FieldTrapPrefabCache);
            s.LoadedAssetsCache = GameReflector.GetCollectionCount(GameReflector.FieldLoadedAssets);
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
            double fragPct = heapMb > 0.01 ? (1.0 - (usedMb / heapMb)) * 100.0 : 0.0;

            StringBuilder sb = new StringBuilder(768);
            sb.AppendFormat("PoE2PerfFix v1.0 | Session: {0:0}s | Map: {1} {2}\n",
                s.SessionSec, s.MapName, s.InCombat ? "[COMBAT]" : "");
            sb.AppendFormat("FPS: {0:0.0} ({1:0.1} ms) | Max Spike(0.5s): {2:0.1} ms\n",
                s.Fps, s.FrameMs, s.MaxSpikeMs);
            sb.AppendFormat("Mono GC: {0} | Heap: {1:0.0}/{2:0.0} MB (Free/Frag {3:0.0}%) | GCs: {4} (+{5})\n",
                s.Gc.IsIncremental
                    ? string.Format("INCREMENTAL ({0:0.1}ms)", s.Gc.TimeSliceMs)
                    : "STOP-THE-WORLD (OFF)",
                usedMb, heapMb, fragPct, s.Gc.CollectionCount, _gcDeltaWindow);
            sb.AppendFormat("Scenes: Loads={0} | InRAM={1} | StreamMode={2}\n",
                s.SceneLoads, s.LoadedScenes, s.StreamMode);
            sb.AppendLine("--- Leak & Per-Frame Counters ---");
            sb.AppendFormat("Abilities : {0,5} (Dead:{1,4}) | Purged total: {2}\n",
                s.AbilitiesTotal, s.AbilitiesDead, PerfPatches.TotalAbilitiesPurged);
            sb.AppendFormat("Attacks   : {0,5} (Dead:{1,4}) | Purged total: {2}\n",
                s.AttacksTotal, s.AttacksDead, PerfPatches.TotalAttacksPurged);
            sb.AppendFormat("Consumable: {0,5} (Dead:{1,4}) | OnyxObjects : {2}\n",
                s.ConsumablesTotal, s.ConsumablesDead, s.OnyxObjectsCount);
            sb.AppendFormat("CondToggle: Act={0} (Null:{1}) Inact={2} (Null:{3}) | Purged: {4}\n",
                s.TogglesActive, s.TogglesActiveNulls, s.TogglesInactive, s.TogglesInactiveNulls, PerfPatches.TotalTogglesPurged);
            sb.AppendFormat("PrefabCach: VFX={0} Proj={1} Trap={2} LoadedAssets={3} | Cleared: {4}\n",
                s.EffectsCache, s.ProjCache, s.TrapCache, s.LoadedAssetsCache, PerfPatches.TotalPrefabsCleared);
            sb.AppendFormat("OnyxUpdate: {0} | LateUpd: {1} | Top: {2}\n",
                s.OnyxUpdateCount, s.OnyxLateUpdateCount, s.TopOnyxUpdateTypes);
            sb.AppendFormat("World/UI  : Factions={0} AI={1} Movers={2} Proj={3} UILabels={4}\n",
                s.Factions, s.AiControllers, s.Movers, s.Projectiles, s.UiLabels);
            sb.AppendFormat("Patches   : Abil={0} Atk={1} Tog={2} NoCacheScene={3} PrefabClr={4} SceneGC={5}\n",
                Plugin.FixAbilityManagerLeak.Value ? "ON" : "OFF",
                Plugin.FixAttackManagerLeak.Value ? "ON" : "OFF",
                Plugin.FixConditionalToggleLeak.Value ? "ON" : "OFF",
                Plugin.DisableVisitedScenesInMemory.Value ? "ON" : "OFF",
                Plugin.ClearPrefabCachesOnSceneLoad.Value ? "ON" : "OFF",
                Plugin.ForceGcOnSceneTransition.Value ? "ON" : "OFF");
            sb.AppendFormat("[{0}] Toggle HUD | [{1}] Manual Purge + GC",
                Plugin.ToggleOverlayKey.Value, Plugin.ManualCleanupKey.Value);

            _hudText = sb.ToString();
        }

        public void LogCsvSnapshot(string eventTag)
        {
            if (!Plugin.EnableCsvLogging.Value) return;
            try
            {
                MetricsSnapshot s = CaptureMetrics();
                CultureInfo inv = CultureInfo.InvariantCulture;

                if (!_csvHeaderWritten)
                {
                    bool exists = File.Exists(_csvPath);
                    if (!exists)
                    {
                        File.WriteAllText(_csvPath,
                            "TimestampUtc,Event,SessionSec,Map,SceneLoads,LoadedScenes,StreamMode,InCombat," +
                            "FPS,FrameMs,MaxSpikeMs,GcIncremental,GcTimeSliceMs,GcUsedMB,GcHeapMB,GcCount," +
                            "Abilities,AbilitiesDead,AbilitiesPurged,Attacks,AttacksDead,AttacksPurged," +
                            "Consumables,ConsumablesDead,TogglesAct,TogglesActNull,TogglesInact,TogglesPurged," +
                            "VfxCache,ProjCache,TrapCache,LoadedAssets,OnyxObjects,OnyxUpdate,OnyxLateUpdate," +
                            "Factions,AI,Movers,Projectiles,UILabels\r\n");
                    }
                    _csvHeaderWritten = true;
                }

                string line = string.Format(inv,
                    "{0},{1},{2:0.0},{3},{4},{5},{6},{7}," +
                    "{8:0.0},{9:0.2},{10:0.2},{11},{12:0.1},{13:0.1},{14:0.1},{15}," +
                    "{16},{17},{18},{19},{20},{21}," +
                    "{22},{23},{24},{25},{26},{27}," +
                    "{28},{29},{30},{31},{32},{33},{34}," +
                    "{35},{36},{37},{38},{39}\r\n",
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
                    s.Gc.IsIncremental ? 1 : 0,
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
                    s.UiLabels);

                File.AppendAllText(_csvPath, line);
            }
            catch { }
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
