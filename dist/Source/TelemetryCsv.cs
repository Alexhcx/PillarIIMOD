using System.IO;
using System.Text;

namespace PoE2PerfFix
{
    internal static class TelemetryCsv
    {
        private const string Header =
            "TimestampUtc,Event,SessionSec,Map,SceneLoads,LoadedScenes,StreamMode,InCombat," +
            "FPS,FrameMs,MaxSpikeMs,GcIncremental,GcTimeSliceMs,GcUsedMB,GcHeapMB,GcCount," +
            "Abilities,AbilitiesDead,AbilitiesPurged,Attacks,AttacksDead,AttacksPurged," +
            "Consumables,ConsumablesDead,TogglesAct,TogglesActNull,TogglesInact,TogglesPurged," +
            "VfxCache,ProjCache,TrapCache,LoadedAssets,OnyxObjects,OnyxUpdate,OnyxLateUpdate," +
            "Factions,AI,Movers,Projectiles,UILabels,OnyxPurged,UnityAllocatedMB,UnityReservedMB,WindowSec\r\n";

        public static void Append(string path, string row, long maxBytes)
        {
            // Check the actual file on each sample so existing logs and files
            // removed between samples are handled without reading them into memory.
            FileInfo file = new FileInfo(path);
            long length = file.Exists ? file.Length : 0;
            if (length > 0 && length + Encoding.UTF8.GetByteCount(row) > maxBytes)
            {
                string previous = Path.ChangeExtension(path, "previous.csv");
                if (File.Exists(previous)) File.Replace(path, previous, null);
                else File.Move(path, previous);
                length = 0;
            }
            File.AppendAllText(path, length == 0 ? Header + row : row);
        }
    }
}
