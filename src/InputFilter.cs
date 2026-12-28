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
using Game;
using HarmonyLib;
using UnityEngine;

namespace PoE2PerfFix
{
    public enum ControllerMode { All, GamepadsOnly, None }

    // Adapted from bacon's HOTAS fix (https://dpaste.org/ghPoy).
    // Unity merges joystick axes, so even a parked throttle can set
    // GamepadInput.m_switchState and repeatedly take focus from the mouse.
    internal static class InputFilter
    {
        private static int _frame = -1;
        private static bool _blocked;

        public static void Apply(Harmony harmony)
        {
            PerfPatches.TryPatch(harmony, typeof(GamepadInput), "GetRawValue",
                new HarmonyMethod(typeof(InputFilter), "FilterValue"), null);
            PerfPatches.TryPatch(harmony, typeof(GamepadInput), "AnyPhysicalButtonDown",
                new HarmonyMethod(typeof(InputFilter), "FilterButtons"), null);
            PerfPatches.TryPatch(harmony, typeof(UICamera), "Update",
                new HarmonyMethod(typeof(InputFilter), "FilterMenuKeys"), null,
                new HarmonyMethod(typeof(InputFilter), "RestoreMenuKeys"));

            Plugin.Controllers.SettingChanged += delegate { _frame = -1; LogMode(); };
            LogMode();
        }

        private static void LogMode()
        {
            Plugin.Log.LogInfo("[PoE2PerfFix] Controllers=" + Plugin.Controllers.Value);
        }

        private static bool Blocked()
        {
            ControllerMode mode = Plugin.Controllers.Value;
            if (mode != ControllerMode.GamepadsOnly) return mode == ControllerMode.None;

            // UpdateState alone checks 30 buttons per frame. Poll once and use
            // the same decision for gameplay, navigation and menu shortcuts.
            int frame = Time.frameCount;
            if (_frame != frame)
            {
                _frame = frame;
                bool connected = XInputPads.Poll(Time.unscaledTime);
                _blocked = !connected || !(XInputPads.Active || GameInput.UsingGamepad);
            }
            return _blocked;
        }

        private static bool FilterValue(ref float __result)
        {
            if (!Blocked()) return true;
            __result = 0f;
            return false;
        }

        // CheckInputType also reads Unity's JoystickButton0..19 directly when
        // deciding whether a keyboard press should return focus to the mouse.
        private static bool FilterButtons(ref bool __result)
        {
            if (Plugin.Controllers.Value == ControllerMode.All) return true;
            __result = !Blocked() && XInputPads.ButtonDown;
            return false;
        }

        private struct MenuKeys
        {
            public KeyCode Submit0, Submit1, Cancel0, Cancel1;
        }

        private static void FilterMenuKeys(UICamera __instance, out MenuKeys __state)
        {
            __state = default(MenuKeys);
            if (!Blocked()) return;
            __state.Submit0 = MaskJoystick(ref __instance.submitKey0);
            __state.Submit1 = MaskJoystick(ref __instance.submitKey1);
            __state.Cancel0 = MaskJoystick(ref __instance.cancelKey0);
            __state.Cancel1 = MaskJoystick(ref __instance.cancelKey1);
        }

        private static KeyCode MaskJoystick(ref KeyCode key)
        {
            if (key < KeyCode.JoystickButton0 || key > KeyCode.Joystick8Button19) return KeyCode.None;
            KeyCode original = key;
            key = KeyCode.None;
            return original;
        }

        // Harmony finalizer: restore only the masked bindings, even if the
        // menu throws. Keyboard submit/cancel bindings stay live throughout.
        private static void RestoreMenuKeys(UICamera __instance, MenuKeys __state)
        {
            if (__state.Submit0 != KeyCode.None) __instance.submitKey0 = __state.Submit0;
            if (__state.Submit1 != KeyCode.None) __instance.submitKey1 = __state.Submit1;
            if (__state.Cancel0 != KeyCode.None) __instance.cancelKey0 = __state.Cancel0;
            if (__state.Cancel1 != KeyCode.None) __instance.cancelKey1 = __state.Cancel1;
        }
    }

    internal static class XInputPads
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct State
        {
            public uint PacketNumber;
            public ushort Buttons;
            public byte LeftTrigger, RightTrigger;
            public short ThumbLX, ThumbLY, ThumbRX, ThumbRY;

            public bool IsActive()
            {
                // Match the game's strict > 0.5 switch threshold. Widen before
                // taking the absolute value so -32768 is a valid stick position.
                return Buttons != 0 || LeftTrigger > 127 || RightTrigger > 127 ||
                    Math.Abs((int)ThumbLX) > 16384 || Math.Abs((int)ThumbLY) > 16384 ||
                    Math.Abs((int)ThumbRX) > 16384 || Math.Abs((int)ThumbRY) > 16384;
            }
        }

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
        private static extern int GetState14(int index, out State state);

        [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
        private static extern int GetState910(int index, out State state);

        private static int _api;
        private static readonly bool[] Connected = new bool[4];
        private static float _nextScan;
        public static bool Active { get; private set; }
        public static bool ButtonDown { get; private set; }

        public static bool Poll(float now)
        {
            // Empty XInput slots can be expensive on Windows and Proton.
            bool scan = now >= _nextScan;
            if (scan) _nextScan = now + 1f;
            bool connected = false;
            Active = ButtonDown = false;
            for (int i = 0; i < Connected.Length; i++)
            {
                if (!Connected[i] && !scan) continue;
                State state;
                Connected[i] = TryRead(i, out state);
                if (!Connected[i]) continue;
                connected = true;
                Active |= state.IsActive();
                ButtonDown |= state.Buttons != 0;
            }
            return connected;
        }

        private static bool TryRead(int index, out State state)
        {
            while (_api < 2)
            {
                try
                {
                    return (_api == 0 ? GetState14(index, out state) : GetState910(index, out state)) == 0;
                }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
                catch (BadImageFormatException) { }
                if (++_api == 2)
                    Plugin.Log.LogWarning("[PoE2PerfFix] XInput unavailable. GamepadsOnly will ignore all controllers.");
            }
            state = default(State);
            return false;
        }
    }
}
