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
