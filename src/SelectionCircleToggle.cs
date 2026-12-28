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
using UnityEngine;
using Object = UnityEngine.Object;

namespace PoE2PerfFix
{
    internal sealed class SelectionCircleToggle : MonoBehaviour
    {
        private FieldInfo _partyInstance, _activeMembers, _selectedMembers, _faction, _selectionCircle, _ring;
        private Func<object, bool> _isHostile;
        private readonly List<MeshRenderer> _targets = new List<MeshRenderer>(16);
        private readonly List<MeshRenderer> _hidden = new List<MeshRenderer>(16);

        private void Awake()
        {
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            try
            {
                Assembly game = GameReflector.GameAssembly;
                Type party = game.GetType("Game.PartyManager", true);
                Type faction = game.GetType("Game.Faction", true);
                // Read the existing singleton without causing a scene lookup during boot.
                _partyInstance = party.BaseType.GetField("s_instance", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                _activeMembers = party.GetField("m_activePartyMembers", instance);
                _selectedMembers = party.GetField("m_selectedPartyMembers", instance);
                _faction = game.GetType("Game.PartyMember", true).GetField("<Faction>k__BackingField", instance);
                _selectionCircle = faction.GetField("m_selectionCircle", instance);
                _ring = game.GetType("Game.SelectionCircle", true).GetField("m_Circle", instance);
                MethodInfo isHostile = faction.GetMethod("IsHostileToPlayer", instance, null, Type.EmptyTypes, null);
                if (isHostile != null && isHostile.ReturnType == typeof(bool))
                    _isHostile = BindPredicate(isHostile);
                if (_partyInstance == null || _activeMembers == null || _selectedMembers == null ||
                    _faction == null || _selectionCircle == null || _ring == null || _ring.FieldType != typeof(MeshRenderer))
                    throw new MissingFieldException("Unexpected party or selection circle layout.");
            }
            catch (Exception ex)
            {
                enabled = false;
                Plugin.Log.LogWarning("[PoE2PerfFix] Selection circle toggle unavailable: " + ex.Message);
            }
        }

        private static Func<object, bool> BindPredicate(MethodInfo method)
        {
            MethodInfo helper = typeof(SelectionCircleToggle)
                .GetMethod("WrapPredicate", BindingFlags.Static | BindingFlags.NonPublic)
                .MakeGenericMethod(method.DeclaringType);
            return (Func<object, bool>)helper.Invoke(null, new object[] { method });
        }

        private static Func<object, bool> WrapPredicate<T>(MethodInfo method) where T : class
        {
            Func<T, bool> fn = (Func<T, bool>)Delegate.CreateDelegate(typeof(Func<T, bool>), method);
            return target => fn((T)target);
        }

        private void LateUpdate()
        {
            if (Input.GetKeyDown(Plugin.ToggleSelectionCirclesKey.Value))
                Plugin.HideSelectionCircles.Value = !Plugin.HideSelectionCircles.Value;

            if (!Plugin.HideSelectionCircles.Value && _hidden.Count == 0) return;
            if (Plugin.HideSelectionCircles.Value) CollectPartyRings();

            // The game controls Renderer.enabled for fog, targeting and HUD visibility.
            // Only override drawing of the base ring, never the other combat meshes.
            RestoreUntargeted();
            foreach (MeshRenderer ring in _targets)
            {
                if (ring.forceRenderingOff) continue;
                ring.forceRenderingOff = true;
                if (!_hidden.Contains(ring)) _hidden.Add(ring);
            }
            _targets.Clear();
        }

        private void CollectPartyRings()
        {
            Object party = _partyInstance.GetValue(null) as Object;
            if (party == null) return;
            // Faction.ShouldShowSelectionCircle draws rings for every active party member
            // (including unselected companions, animal companions, and summons), not only
            // currently selected ones. Keep hostile (e.g. charmed/dominated) members visible.
            CollectMemberList(_activeMembers.GetValue(party) as IList);
            CollectMemberList(_selectedMembers.GetValue(party) as IList);
        }

        private void CollectMemberList(IList members)
        {
            if (members == null) return;
            for (int i = 0; i < members.Count; i++)
            {
                Object member = members[i] as Object;
                if (member == null) continue;
                Object faction = _faction.GetValue(member) as Object;
                if (faction == null) continue;
                if (_isHostile != null && _isHostile(faction)) continue;
                Object circle = _selectionCircle.GetValue(faction) as Object;
                if (circle == null) continue;
                MeshRenderer ring = _ring.GetValue(circle) as MeshRenderer;
                if (ring != null && !_targets.Contains(ring)) _targets.Add(ring);
            }
        }

        private void RestoreUntargeted()
        {
            for (int i = _hidden.Count - 1; i >= 0; i--)
            {
                MeshRenderer ring = _hidden[i];
                if (ring != null && _targets.Contains(ring)) continue;
                if (ring != null) ring.forceRenderingOff = false;
                _hidden.RemoveAt(i);
            }
        }

        private void OnDisable()
        {
            _targets.Clear();
            RestoreUntargeted();
        }
    }
}
