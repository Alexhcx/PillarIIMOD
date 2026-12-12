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
        private FieldInfo _partyInstance, _selectedMembers, _faction, _selectionCircle, _ring;
        private readonly List<MeshRenderer> _selected = new List<MeshRenderer>(8);
        private readonly List<MeshRenderer> _hidden = new List<MeshRenderer>(8);

        private void Awake()
        {
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            try
            {
                Assembly game = GameReflector.GameAssembly;
                Type party = game.GetType("Game.PartyManager", true);
                // Read the existing singleton without causing a scene lookup during boot.
                _partyInstance = party.BaseType.GetField("s_instance", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                _selectedMembers = party.GetField("m_selectedPartyMembers", instance);
                _faction = game.GetType("Game.PartyMember", true).GetField("<Faction>k__BackingField", instance);
                _selectionCircle = game.GetType("Game.Faction", true).GetField("m_selectionCircle", instance);
                _ring = game.GetType("Game.SelectionCircle", true).GetField("m_Circle", instance);
                if (_partyInstance == null || _selectedMembers == null || _faction == null ||
                    _selectionCircle == null || _ring == null || _ring.FieldType != typeof(MeshRenderer))
                    throw new MissingFieldException("Unexpected party or selection circle layout.");
            }
            catch (Exception ex)
            {
                enabled = false;
                Plugin.Log.LogWarning("[PoE2PerfFix] Selection circle toggle unavailable: " + ex.Message);
            }
        }

        private void LateUpdate()
        {
            if (Input.GetKeyDown(Plugin.ToggleSelectionCirclesKey.Value))
                Plugin.HideSelectionCircles.Value = !Plugin.HideSelectionCircles.Value;

            if (!Plugin.HideSelectionCircles.Value && _hidden.Count == 0) return;
            if (Plugin.HideSelectionCircles.Value) CollectSelectedRings();

            // The game controls Renderer.enabled for fog, targeting and HUD visibility.
            // Only override drawing of the base ring, never the other combat meshes.
            RestoreDeselected();
            foreach (MeshRenderer ring in _selected)
            {
                if (ring.forceRenderingOff) continue;
                ring.forceRenderingOff = true;
                if (!_hidden.Contains(ring)) _hidden.Add(ring);
            }
            _selected.Clear();
        }

        private void CollectSelectedRings()
        {
            Object party = _partyInstance.GetValue(null) as Object;
            if (party == null) return;
            IList members = _selectedMembers.GetValue(party) as IList;
            if (members == null) return;

            for (int i = 0; i < members.Count; i++)
            {
                Object member = members[i] as Object;
                if (member == null) continue;
                Object faction = _faction.GetValue(member) as Object;
                if (faction == null) continue;
                Object circle = _selectionCircle.GetValue(faction) as Object;
                if (circle == null) continue;
                MeshRenderer ring = _ring.GetValue(circle) as MeshRenderer;
                if (ring != null) _selected.Add(ring);
            }
        }

        private void RestoreDeselected()
        {
            for (int i = _hidden.Count - 1; i >= 0; i--)
            {
                MeshRenderer ring = _hidden[i];
                if (ring != null && _selected.Contains(ring)) continue;
                if (ring != null) ring.forceRenderingOff = false;
                _hidden.RemoveAt(i);
            }
        }

        private void OnDisable()
        {
            _selected.Clear();
            RestoreDeselected();
        }
    }
}
