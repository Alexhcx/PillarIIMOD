PoE2PerfFix 1.4.0
Pillars of Eternity II: Deadfire | Windows x64 | Game version 5.1.0
By Alexhcx

This mod cleans up stale game objects during long sessions, adds a performance
monitor, and fixes visual issues in the inventory and naval combat. It also
lets you hide the selection circles under party members.

MANUAL INSTALLATION

Close the game and extract the ZIP to a temporary folder. In Steam, right-click
Pillars of Eternity II: Deadfire and select Manage > Browse local files.
The game folder is the one containing PillarsOfEternityII.exe.

First installation:
  Copy everything INSIDE "Game Files" into the game folder. The BepInEx folder,
  winhttp.dll, doorstop_config.ini and .doorstop_version belong next to the
  game executable. BepInEx 5.4.23.2 x64 is included.

Updating PoE2PerfFix or already using a compatible BepInEx 5 x64 installation:
  Copy only "Game Files\BepInEx\plugins\PoE2PerfFix.dll" to the game's
  BepInEx\plugins folder. Replace the old DLL and keep your existing settings.
  Keep only one copy of the plugin under BepInEx\plugins.

Launch the game normally. To verify the installation, open BepInEx\LogOutput.log
and look for "[PoE2PerfFix] v1.4.0 loaded". If the log is missing, check that
you copied the contents of "Game Files" rather than the folder itself.

OPTIONAL UNITY SETTING

To set the incremental garbage collection time slice, back up
PillarsOfEternityII_Data\boot.config and open it in a text editor.
If there is no gc-max-time-slice entry, add this on its own line:

gc-max-time-slice=3

Leave an existing entry in place. The plugin works without this edit.

CONTROLS

F9   Show or hide the performance overlay.
F10  Request a memory cleanup. This can cause a brief pause. The game ignores
     requests during loading or while another cleanup is running.
F11  Hide or restore selected party members' ground circles. This preference
     persists between sessions. Targeting and engagement indicators remain.

FLICKERING OR UNRESPONSIVE MENUS

If you use a flight stick, throttle or wheel, the game may mistake a resting
axis for gamepad input. To stop the menu from repeatedly switching between
mouse and gamepad prompts, open this file after starting the game:
  BepInEx\config\com.poe2.perffix.cfg

Under [Input], change the existing line to:
  Controllers = GamepadsOnly

Save the file, switch back to the game and move the mouse. No restart needed.
Check BepInEx\LogOutput.log for "Controllers=GamepadsOnly".

  All           Default. Keeps the game's original controller support.
  GamepadsOnly  Only XInput pad activity can switch the UI into gamepad mode.
                Keyboard and mouse still work. On Windows and Proton, pads
                that are not exposed via XInput require All. While in gamepad
                mode, Unity may still mix pad and joystick axes.
  None          Keyboard and mouse only.

Thanks to bacon for the HOTAS report and original filter: https://dpaste.org/ghPoy

SETTINGS AND LOGS

Use the same configuration file to customize other settings. Restart the game
after changing patches.

  [Telemetry]  Set EnableOverlay or EnableCsvLogging to false to disable the
               overlay at startup or stop CSV logging. The default interval
               is 10 seconds. F9 only toggles the overlay.
  [Immersion]  Change ToggleSelectionCirclesKey or HideSelectionCircles.
  [Patches]    Set DisableVisitedScenesInMemory to false if you prefer faster
               return trips to previously visited areas over lower memory use.
               FixInventoryFlicker controls the character preview fix.
               FixShipDuelBearing controls the naval combat dial.

The performance log is BepInEx\PoE2PerfFix_telemetry_v2.csv. It records frame
times, memory use and cleanup statistics. To compare sessions, use the same
save, route and graphics settings. Under [Telemetry], CsvMaxSizeMB sets the
limit per file in MiB (default 5; range 1 to 1024). Before the next row would
exceed the limit, the mod keeps the current log as
PoE2PerfFix_telemetry_v2.previous.csv and starts a new CSV with a header.
Only one backup is kept. Older oversized logs are preserved on first rotation.

NAVAL COMBAT

When a ship sails, its icon moves forward and returns. When you turn, your
ship tilts and the opponent moves around the dial. When the opponent turns,
its icon rotates in place. Each animation lasts one second. A ship sailing
broadside can move without changing the displayed range.

If the dial stays still, look for "Naval dial:" in BepInEx\LogOutput.log.

REMOVAL

Close the game and delete BepInEx\plugins\PoE2PerfFix.dll. You can also delete
the mod's configuration and CSV files. If you added the optional boot.config
line, remove that line to restore the previous setting. Keep BepInEx if other
plugins use it.

LICENSES AND SOURCE

PoE2PerfFix is copyright (C) 2026 Alexhcx, licensed under GPL version 3 or
later. See Licenses\PoE2PerfFix.txt. The Source folder is for developers only.
Project: https://github.com/Alexhcx/PillarIIMOD

BepInEx 5.4.23.2 (MIT): https://github.com/BepInEx/BepInEx/tree/v5.4.23.2
Unity Doorstop 4.3.0 (LGPL 2.1): https://github.com/NeighTools/UnityDoorstop/tree/v4.3.0
Their license texts are in the Licenses folder.
