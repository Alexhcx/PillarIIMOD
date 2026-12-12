using System;
using System.Collections.Generic;
using Game;
using Game.UI;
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
                Postfix(harmony, widget, "OnyxEnable", "OnBearingEnabled");
                PerfPatches.TryPatch(harmony, widget, "OnyxUpdate",
                    new HarmonyMethod(typeof(VisualFixes), "UseOriginalBearingUpdate"), null);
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
        private const float Duration = 0.45f;

        public void Bind(UIShipDuelBearingWidget widget, Transform orbit, Transform player, Transform enemy)
        {
            enabled = false;
            if (orbit == null || player == null || enemy == null) return;
            ShipDuelState state = GetState();
            if (state == null) return;
            _widget = widget;
            _orbit = orbit;
            _player = player;
            _enemy = enemy;
            _graphics = widget.GetComponentsInChildren<UIWidget>(true);
            // OnyxEnable has already placed the icons at the initial bearings.
            _neutral = player.localRotation;
            _playerBearing = state.Player.BearingToOther;
            _enemyBearing = state.Opponent.BearingToOther;
            _orbitTime = _enemyTime = 1f;
            MarkChanged();
            enabled = true;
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
            if (_orbitTime >= 1f && _enemyTime >= 1f) return;
            float step = Time.unscaledDeltaTime / Duration;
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
            MarkChanged();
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

        private void OnDisable()
        {
            if (_player != null) _player.localRotation = _neutral;
        }
    }
}
