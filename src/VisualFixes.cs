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
using Game.UI;
using GripDigital.Poe2.UI;
using HarmonyLib;
using UnityEngine;
using Bearing = Game.GameData.ShipCombatRelativeBearing;

namespace PoE2PerfFix
{
    internal static class VisualFixes
    {
        public static void Apply(Harmony harmony)
        {
            if (Plugin.FixInventoryFlicker.Value)
            {
                Postfix(harmony, typeof(Paperdoll), "SetRenderSize", "OnRenderSize");
                Postfix(harmony, typeof(Paperdoll), "SetPaperdollCharacter", "OnCharacterChanged");
                Postfix(harmony, typeof(PaperdollCharacter), "HandlePostGenerate", "OnModelGenerated");
            }
            if (Plugin.FixShipDuelBearing.Value)
            {
                Type widget = typeof(UIShipDuelBearingWidget);
                PerfPatches.TryPatch(harmony, widget, "OnyxAwake",
                    new HarmonyMethod(typeof(VisualFixes), "CheckBearingControls"), null);
                Postfix(harmony, widget, "OnyxEnable", "OnBearingEnabled");
                PerfPatches.TryPatch(harmony, widget, "OnyxUpdate",
                    new HarmonyMethod(typeof(VisualFixes), "UseOriginalBearingUpdate"), null);
                Postfix(harmony, typeof(ShipDuelManager), "ReportActionTaken", "OnDuelAction");
                Postfix(harmony, typeof(ShipDuelManager), "ResetCombat", "OnDuelReset");
            }
        }

        private static void Postfix(Harmony harmony, Type type, string method, string callback)
        {
            PerfPatches.TryPatch(harmony, type, method, null, new HarmonyMethod(typeof(VisualFixes), callback));
        }

        private static bool IsInventoryPreview()
        {
            Paperdoll doll = Paperdoll.Instance;
            return doll != null && doll.InventorySettings != null && doll.InventorySettings.gameObject.activeSelf;
        }

        private static void OnRenderSize()
        {
            if (!IsInventoryPreview()) return;
            RenderTargets targets = Paperdoll.RenderTargets;
            RenderTexture output = Paperdoll.RenderImage;
            if (targets == null || output == null || output.width <= 0 || output.height <= 0) return;

            // SetRenderSize can resize the output while reusing the previous render
            // buffers. Use the game's own single-sample/FXAA path for this view only.
            if (targets.Samples != 1 || targets.Size.x != output.width || targets.Size.y != output.height)
            {
                targets.Size = new Vector2i(output.width, output.height);
                targets.Samples = 1;
                targets.Update();
            }

            // The camera drawing the model can be a child of the preview rig.
            PaperdollRender pass = Paperdoll.Instance.GetComponentInChildren<PaperdollRender>(true);
            Camera camera = pass != null ? pass.GetComponent<Camera>() : Paperdoll.s_Camera;
            if (camera != null)
            {
                camera.allowMSAA = false;
                camera.useOcclusionCulling = false;
                if (camera.clearFlags == CameraClearFlags.Nothing)
                    camera.clearFlags = CameraClearFlags.Depth;
            }
            OnCharacterChanged();
        }

        private static void OnModelGenerated(PaperdollCharacter __instance)
        {
            if (__instance == Paperdoll.ActivePaperdollCharacter) OnCharacterChanged();
        }

        private static void OnCharacterChanged()
        {
            if (!IsInventoryPreview()) return;
            Paperdoll doll = Paperdoll.Instance;
            InventoryPreview preview = doll.GetComponent<InventoryPreview>();
            if (preview == null) preview = doll.gameObject.AddComponent<InventoryPreview>();
            preview.Track(Paperdoll.ActivePaperdollCharacter);
        }

        private static bool CheckBearingControls(UIShipDuelBearingWidget __instance)
        {
            // In 5.1 the base OnyxAwake is empty. The PC scene lacks ShowStatus/Button,
            // so the unchecked GetComponent at IL_0037 prevents Awake from completing.
            Transform root = __instance.transform;
            Transform background = root.Find("PlayerShip/Background");
            Transform button = root.Find("ShowStatus/Button");
            UIFilledSprite icon = button != null ? button.GetComponent<UIFilledSprite>() : null;
            if (background != null && icon != null) return true;

            const GamepadActions action = GamepadActions.ShipDuelShowStatus;
            if (background != null)
            {
                GamepadActionButton control = background.GetComponent<GamepadActionButton>();
                if (control == null) control = background.gameObject.AddComponent<GamepadActionButton>();
                control.ActionType = action;
            }
            if (icon != null) icon.spriteName = GamepadControlMapping.GetSpriteName(action);
            Plugin.Log.LogInfo("[PoE2PerfFix] Naval dial: optional controls, background=" +
                (background != null) + ", status icon=" + (icon != null));
            return false;
        }

        private static void OnDuelReset()
        {
            ShipBearingMotion.ResetDuel();
        }

        private static void OnDuelAction(ShipDuelManager __instance, ShipDuelParticipant participant,
            ShipDuelActionResult result)
        {
            ShipDuelState state = __instance.CurrentState;
            if (state == null || state.IsSimulating || state.Player == null || state.Opponent == null) return;
            ShipBearingMotion.RecordMovement(participant, result.MovementDistance);
            Plugin.Log.LogInfo(string.Format(
                "[PoE2PerfFix] Naval dial: {0} {1}, moved={2}m, range={3}m, bearings={4}/{5}",
                participant, result.ActionType, result.MovementDistance, state.Distance,
                state.Player.BearingToOther, state.Opponent.BearingToOther));
        }

        private static void OnBearingEnabled(UIShipDuelBearingWidget __instance,
            Transform ___m_opponentShipParent, Transform ___m_playerShipShipWidget,
            Transform ___m_opponentShipShipWidget)
        {
            ShipBearingMotion motion = __instance.GetComponent<ShipBearingMotion>();
            if (motion == null) motion = __instance.gameObject.AddComponent<ShipBearingMotion>();
            motion.Bind(__instance, ___m_opponentShipParent, ___m_playerShipShipWidget, ___m_opponentShipShipWidget);
        }

        private static bool UseOriginalBearingUpdate(UIShipDuelBearingWidget __instance)
        {
            ShipBearingMotion motion = __instance.GetComponent<ShipBearingMotion>();
            return motion == null || !motion.isActiveAndEnabled;
        }
    }

    // The inventory camera is separate from the world. Restore only flags we
    // changed when the character is swapped, regenerated or the preview closes.
    internal sealed class InventoryPreview : MonoBehaviour
    {
        private readonly List<SkinnedMeshRenderer> _changed = new List<SkinnedMeshRenderer>();

        public void Track(PaperdollCharacter character)
        {
            Restore();
            if (character == null) return;
            foreach (SkinnedMeshRenderer mesh in character.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (mesh == null || mesh.updateWhenOffscreen) continue;
                mesh.updateWhenOffscreen = true;
                _changed.Add(mesh);
            }
        }

        private void OnDisable() { Restore(); }

        private void Restore()
        {
            foreach (SkinnedMeshRenderer mesh in _changed)
                if (mesh != null) mesh.updateWhenOffscreen = false;
            _changed.Clear();
        }
    }

    internal sealed class ShipBearingMotion : MonoBehaviour
    {
        private UIShipDuelBearingWidget _widget;
        private Transform _orbit, _player, _enemy;
        private UIWidget[] _graphics;
        private Quaternion _neutral, _orbitFrom, _orbitTo, _enemyFrom, _enemyTo;
        private Bearing _playerBearing, _enemyBearing;
        private float _orbitTime, _enemyTime, _tilt;
        private const float AnimationDuration = 1f;
        private static int _duel;
        private int _boundDuel;
        private static float _playerSail = 1f, _enemySail = 1f;
        private Vector3 _playerHome, _enemyHome;

        // A broadside sail can leave both bearings AND the range unchanged.
        // Only advance the action while the dial is visible: the interaction
        // window can reload between ReportActionTaken and the next rendered frame.
        public static void RecordMovement(ShipDuelParticipant participant, float meters)
        {
            if (meters <= 0f) return;
            if (participant == ShipDuelParticipant.Player) _playerSail = 0f;
            if (participant == ShipDuelParticipant.Opponent) _enemySail = 0f;
        }

        public static void ResetDuel()
        {
            // The game reuses the same ShipDuelState for successive encounters.
            _duel++;
            _playerSail = _enemySail = 1f;
        }

        public void Bind(UIShipDuelBearingWidget widget, Transform orbit, Transform player, Transform enemy)
        {
            enabled = false;
            if (orbit == null || player == null || enemy == null)
            {
                Plugin.Log.LogWarning("[PoE2PerfFix] Naval dial: missing ship transforms; using game update.");
                return;
            }
            ShipDuelState state = GetState();
            if (state == null)
            {
                Plugin.Log.LogWarning("[PoE2PerfFix] Naval dial: no duel state; using game update.");
                return;
            }
            bool resume = _widget == widget && _boundDuel == _duel;
            _widget = widget;
            _orbit = orbit;
            _player = player;
            _enemy = enemy;
            _graphics = widget.GetComponentsInChildren<UIWidget>(true);
            _playerHome = player.localPosition;
            _enemyHome = enemy.localPosition;
            _neutral = player.localRotation;
            // The scene starts with TweenRotation enabled. SetPlayerRotation
            // resets its time but leaves it writing to the same transforms.
            StopRotation(orbit);
            StopRotation(player);
            StopRotation(enemy);
            if (!resume) SetInitialBearings(state);
            else
            {
                // OnyxEnable snaps to the new bearings on every reload. Resume
                // the last visible frame so Update can animate a turn made while hidden.
                _orbit.localRotation = Quaternion.Slerp(_orbitFrom, _orbitTo, _orbitTime);
                _enemy.localRotation = Quaternion.Slerp(_enemyFrom, _enemyTo, _enemyTime);
            }
            MarkChanged();
            enabled = true;
            Plugin.Log.LogInfo("[PoE2PerfFix] Naval dial: bound " + _graphics.Length + " UI widgets.");
        }

        private void SetInitialBearings(ShipDuelState state)
        {
            _boundDuel = _duel;
            _playerBearing = state.Player.BearingToOther;
            _enemyBearing = state.Opponent.BearingToOther;
            _orbitFrom = _orbitTo = Quaternion.Euler(0f, 0f, BearingAngle(_playerBearing, false));
            _enemyFrom = _enemyTo = Quaternion.Euler(0f, 0f, BearingAngle(_enemyBearing, true));
            _orbit.localRotation = _orbitTo;
            _enemy.localRotation = _enemyTo;
            _orbitTime = _enemyTime = 1f;
        }

        private static void StopRotation(Transform target)
        {
            TweenRotation tween = target.GetComponent<TweenRotation>();
            if (tween != null) tween.enabled = false;
        }

        private static ShipDuelState GetState()
        {
            ShipDuelManager manager = ShipDuelManager.Instance;
            ShipDuelState state = manager != null ? manager.CurrentState : null;
            return state != null && state.Player != null && state.Opponent != null ? state : null;
        }

        private void Update()
        {
            if (_widget == null || !_widget.isActiveAndEnabled || _orbit == null || _player == null || _enemy == null)
            {
                enabled = false;
                return;
            }
            ShipDuelState state = GetState();
            if (state == null) return;
            if (_boundDuel != _duel)
            {
                RestoreIcons();
                SetInitialBearings(state);
                MarkChanged();
            }

            // The large ship stays upright. Its turn moves the small ship around
            // the dial. An opponent turn rotates just the small ship in place.
            Bearing player = state.Player.BearingToOther;
            Bearing enemy = state.Opponent.BearingToOther;
            if (_playerBearing != player)
            {
                _playerBearing = player;
                _orbitFrom = _orbit.localRotation;
                _orbitTo = Quaternion.Euler(0f, 0f, BearingAngle(player, false));
                _tilt = -25f * Mathf.Sign(Mathf.DeltaAngle(_orbitFrom.eulerAngles.z, _orbitTo.eulerAngles.z));
                _orbitTime = 0f;
            }
            if (_enemyBearing != enemy)
            {
                _enemyBearing = enemy;
                _enemyFrom = _enemy.localRotation;
                _enemyTo = Quaternion.Euler(0f, 0f, BearingAngle(enemy, true));
                _enemyTime = 0f;
            }
            if (_orbitTime >= 1f && _enemyTime >= 1f && _playerSail >= 1f && _enemySail >= 1f) return;
            float step = Time.unscaledDeltaTime / AnimationDuration;
            if (step <= 0f) return;
            if (_orbitTime == 0f || _enemyTime == 0f || _playerSail == 0f || _enemySail == 0f)
                Plugin.Log.LogInfo("[PoE2PerfFix] Naval dial: animating " + player + "/" + enemy +
                    ", sailing=" + (_playerSail < 1f) + "/" + (_enemySail < 1f));
            if (_orbitTime < 1f)
            {
                _orbitTime = Mathf.Min(1f, _orbitTime + step);
                _orbit.localRotation = Quaternion.Slerp(_orbitFrom, _orbitTo, _orbitTime);
                _player.localRotation = _orbitTime >= 1f ? _neutral :
                    _neutral * Quaternion.Euler(0f, 0f, _tilt * Mathf.Sin(Mathf.PI * _orbitTime));
            }
            if (_enemyTime < 1f)
            {
                _enemyTime = Mathf.Min(1f, _enemyTime + step);
                _enemy.localRotation = Quaternion.Slerp(_enemyFrom, _enemyTo, _enemyTime);
            }
            if (_playerSail < 1f) MoveIcon(_player, _playerHome, ref _playerSail, step, 18f);
            if (_enemySail < 1f) MoveIcon(_enemy, _enemyHome, ref _enemySail, step, 10f);
            MarkChanged();
        }

        private static void MoveIcon(Transform icon, Vector3 home, ref float progress, float step, float units)
        {
            // Both icons have unit-scale parents inside the scaled dial.
            progress = Mathf.Min(1f, progress + step);
            icon.localPosition = progress >= 1f ? home :
                home + (icon.localRotation * Vector3.up) * (units * Mathf.Sin(Mathf.PI * progress));
        }

        // UIShipDuelBearingWidget.BearingToRotation uses reversed fore/aft
        // orientation for the opponent, but the same port/starboard angles.
        internal static float BearingAngle(Bearing bearing, bool opponent)
        {
            switch (bearing)
            {
                case Bearing.Fore: return opponent ? 180f : 0f;
                case Bearing.Aft: return opponent ? 0f : 180f;
                case Bearing.Port: return 90f;
                case Bearing.Starboard: return 270f;
                default: throw new ArgumentOutOfRangeException("bearing");
            }
        }

        private void MarkChanged()
        {
            // NGUI panels with static widgets can ignore Transform.hasChanged.
            foreach (UIWidget graphic in _graphics)
                if (graphic != null) graphic.MarkAsChanged();
        }

        private void OnDisable() { RestoreIcons(); }

        private void RestoreIcons()
        {
            if (_player != null)
            {
                _player.localRotation = _neutral;
                _player.localPosition = _playerHome;
            }
            if (_enemy != null) _enemy.localPosition = _enemyHome;
        }
    }
}
