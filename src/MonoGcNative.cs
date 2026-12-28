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
using System.Runtime.InteropServices;

namespace PoE2PerfFix
{
    /// <summary>
    /// Direct P/Invoke bridge into Pillars of Eternity II's MonoBleedingEdge runtime
    /// (mono-2.0-bdwgc.dll) for Boehm GC heap and incremental mode telemetry.
    /// </summary>
    internal static class MonoGcNative
    {
        private const string MonoDll = "mono-2.0-bdwgc.dll";

        [DllImport(MonoDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern long mono_gc_get_heap_size();

        [DllImport(MonoDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern long mono_gc_get_used_size();

        [DllImport(MonoDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern int mono_gc_collection_count(int generation);

        [DllImport(MonoDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern int mono_gc_is_incremental();

        [DllImport(MonoDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern long mono_gc_get_max_time_slice_ns();

        private static bool _nativeFailed;

        public struct GcSnapshot
        {
            public bool NativeAvailable;
            public bool IsIncremental;
            public double TimeSliceMs;
            public long HeapBytes;
            public long UsedBytes;
            public int CollectionCount;
        }

        public static GcSnapshot Capture()
        {
            GcSnapshot snap = new GcSnapshot();
            if (!_nativeFailed)
            {
                try
                {
                    snap.HeapBytes = mono_gc_get_heap_size();
                    snap.UsedBytes = mono_gc_get_used_size();
                    snap.CollectionCount = mono_gc_collection_count(0);
                    snap.IsIncremental = mono_gc_is_incremental() != 0;
                    snap.TimeSliceMs = mono_gc_get_max_time_slice_ns() / 1000000.0;
                    snap.NativeAvailable = true;
                    return snap;
                }
                catch
                {
                    _nativeFailed = true;
                }
            }

            snap.NativeAvailable = false;
            snap.UsedBytes = GC.GetTotalMemory(false);
            snap.HeapBytes = snap.UsedBytes;
            snap.CollectionCount = GC.CollectionCount(0);
            snap.IsIncremental = false;
            snap.TimeSliceMs = 0.0;
            return snap;
        }
    }
}
