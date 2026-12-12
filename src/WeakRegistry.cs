using System;
using System.Collections.Generic;

namespace PoE2PerfFix
{
    internal static class WeakRegistry
    {
        private static readonly Predicate<WeakReference> IsDead = reference =>
            reference == null || reference.Target == null;

        public static int Purge(List<WeakReference> list)
        {
            // Stable linear compaction, even when a collection kills most of a zone.
            return list == null ? 0 : list.RemoveAll(IsDead);
        }

        public static int Purge(Dictionary<Guid, WeakReference> objects)
        {
            if (objects == null || objects.Count == 0) return 0;

            // OnyxObject.Finalize compares the short weak target to 'this'. A GC
            // can already have cleared it, leaving the GUID and wrapper registered.
            List<Guid> dead = null;
            try
            {
                foreach (KeyValuePair<Guid, WeakReference> entry in objects)
                {
                    if (!IsDead(entry.Value)) continue;
                    if (dead == null) dead = new List<Guid>();
                    dead.Add(entry.Key);
                }
            }
            catch (InvalidOperationException)
            {
                // Registry changed during enumeration. Retry on the next sweep.
                return 0;
            }

            if (dead == null) return 0;
            int removed = 0;
            foreach (Guid id in dead)
            {
                // Loading can rebind an existing ID to a new live object.
                WeakReference current;
                if (objects.TryGetValue(id, out current) && IsDead(current) && objects.Remove(id))
                    removed++;
            }
            return removed;
        }
    }
}
