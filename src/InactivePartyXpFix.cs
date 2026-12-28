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
using Game;
using Game.GameData;
using HarmonyLib;

namespace PoE2PerfFix
{
    // Vanilla PartyManager.AssignXPToInactiveParty overwrites its `xp` parameter
    // inside the foreach loop (xp = xp * percent / 100), compounding the reduction
    // for every subsequent inactive companion (90%, 81%, 72.9%, 65.6%...).
    internal static class InactivePartyXpFix
    {
        public static void Apply(Harmony harmony)
        {
            PerfPatches.TryPatch(
                harmony,
                typeof(PartyManager),
                "AssignXPToInactiveParty",
                new HarmonyMethod(typeof(InactivePartyXpFix), "AssignXPToInactiveParty_Prefix"),
                null
            );
        }

        internal static int ComputeMemberXp(int baseXp, int memberLevel, int playerLevel,
            int storedPercent, int higherLevelPercent)
        {
            int percent = memberLevel <= playerLevel ? storedPercent : higherLevelPercent;
            return (int)((long)baseXp * percent / 100L);
        }

        private static bool AssignXPToInactiveParty_Prefix(PartyManager __instance, int xp)
        {
            if (!Plugin.FixInactivePartyXp.Value) return true;

            Player player = GameState.PlayerCharacter;
            if (player == null) return false;
            CharacterStats playerStats = player.Stats;
            if (playerStats == null) return false;
            ExperienceTableGameData table = ExperienceTable.GameData;
            if (table == null || table.ID == Guid.Empty) return false;

            List<PartyMemberData> inactive = __instance.GetPartyMembersOfInactiveStatus();
            if (inactive == null || inactive.Count <= 0) return false;

            int playerLevel = playerStats.Level;
            int storedPercent = table.StoredExperiencePercent;
            int higherLevelPercent = table.StoredExperienceHigherLevelPercent;

            for (int i = 0; i < inactive.Count; i++)
            {
                PartyMemberData member = inactive[i];
                if (member == null || member.MemberType != PartyMemberType.Primary) continue;
                member.Experience += ComputeMemberXp(xp, member.Level, playerLevel, storedPercent, higherLevelPercent);
            }

            return false;
        }
    }
}
