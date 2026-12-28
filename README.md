# PoE2PerfFix — Telemetry & Session Degradation Fixes (Pillars of Eternity II: Deadfire)

A **BepInEx 5 / Harmony** mod created to diagnose and fix progressive FPS degradation during long sessions of *Pillars of Eternity II: Deadfire* (v5.1.0 / Unity 2019.4.41 MonoBleedingEdge).

## Quick Installation
1. With the game closed, run `install.bat` (installs BepInEx 5.4.23.2 x64 and `dist\PoE2PerfFix.dll`, backs up `boot.config` as `boot.config.bak`, and adds `gc-max-time-slice=3` if absent). Re-run it when upgrading from 1.0.0: that installer could silently omit the setting.
2. Launch the game normally through Steam.
3. To remove only the plugin, delete `BepInEx\plugins\PoE2PerfFix.dll`. `uninstall.bat` removes the entire BepInEx folder (including other plugins and logs) and restores the boot configuration backup.

## In-Game Hotkeys
- **`F7`**: Toggle the live per-type CPU profiler (`OnyxProfiler`). Zero overhead when off; when enabled, times each `OnyxBehavior` type bucket in `Update()` and `LateUpdate()`, shows the Top 5 `ms/frame` consumers inside the `F9` HUD (auto-opens the HUD when turned on), and writes periodic Top-8 + peak single-frame spike snapshots (`[PoE2PerfFix][CPU]`) to `BepInEx\LogOutput.log` every `ProfilerLogIntervalSeconds` (default 15s, plus on stop/quit). Configurable via `ToggleProfilerKey`, `EnableCpuProfiler`, and `ProfilerLogIntervalSeconds` in `[Telemetry]`.
- **`F9`**: Show or hide the real-time telemetry HUD (now also showing managed allocation rate `Alloc: MB/s`, `Glossary` cache size, active attacks/armed consumables, and skipped cloth frames).
- **`F11`**: Hide or restore the ground rings of all active party members and companions (including unselected party members, animal companions, and party summons — whether all or only one character is selected), even with the HUD off. Hostile or charmed/dominated units, targeting, engagement, and flanking indicators remain controlled by the game. The preference persists between sessions. To change the hotkey, edit `ToggleSelectionCirclesKey` in `[Immersion]` in `BepInEx\config\com.poe2.perffix.cfg`. `HideSelectionCircles` defaults to `false`.
- **`F10`**: Request a cleanup. The mod waits for `Resources.UnloadUnusedAssets()` to finish, runs one managed collection and prunes dead references. Requests during loading or another cleanup are ignored. Manual cleanup always prunes abilities, attacks, consumables, fading effects, and destroyed toggles; the Onyx, static event, glossary, UI and prefab settings still apply.

## Flickering or unresponsive menus with a joystick connected

Deadfire can mistake a resting throttle, flight stick or wheel for gamepad input. If the menu keeps switching between mouse and controller prompts, open `BepInEx\config\com.poe2.perffix.cfg` and change the existing `[Input]` setting:

```ini
[Input]
Controllers = GamepadsOnly
```

Save the file, switch back to the game and move the mouse. The filter takes effect without a restart. Check `BepInEx\LogOutput.log` for `Controllers=GamepadsOnly`.

- `All` (default): use the game's original input handling, including non-XInput controllers.
- `GamepadsOnly`: require activity from an XInput pad (Windows or Proton) to enter gamepad mode. Keyboard and mouse still work. If your controller is not exposed through XInput, use `All`. Once in gamepad mode, Unity can still combine inputs from a pad and a joystick.
- `None`: use keyboard and mouse only.

Thanks to **bacon** for the [original filter and HOTAS report](https://dpaste.org/ghPoy).

## What the HUD and CSV Monitor
Since version 1.1 the mod writes `BepInEx\PoE2PerfFix_telemetry_v2.csv` every 10 seconds, after map transitions, and before/after manual cleanup. Keep the old CSV separate: version 1.0 incorrectly formatted milliseconds and memory values.

In `[Telemetry]`, `CsvMaxSizeMB` limits each new log to **5 MiB** by default (range: 1–1024). Before a row would exceed the limit, the current file becomes `PoE2PerfFix_telemetry_v2.previous.csv`, replacing the previous backup. A new log starts with the same header. An oversized log from an older version is preserved in full at the first rotation. Set `EnableCsvLogging = false` to stop recording.

- **Average FPS, frame time (ms), and maximum frame-time spike**: the HUD uses a half-second window. CSV rows cover all frames since the previous row (`WindowSec`), including stalls.
- **Boehm GC state via `mono-2.0-bdwgc.dll`**: incremental mode (`GcIncremental`: 1 on, 0 off, -1 unavailable), time slice, used/total heap (MB), and collection count. `UnityAllocatedMB` and `UnityReservedMB` track Unity's allocator separately. Do not sum these with the Mono heap.
- **`AbilityManager.m_abilities` and `AttackManager.m_attacks`**: total vs. dead `WeakReference`s (`!IsAlive`), and the total purged by the mod
- **`ConditionalToggleManager`**: `ActiveList` / `InactiveList` and the number of destroyed (`null`) objects cleaned up
- **`SceneLoadManager`**: streaming mode (`Disabled` vs. `LeaveVisitedScenesInMemory`) and the number of scenes simultaneously kept in memory
- **`ResourceManager`**: sizes of the strong static caches (`VFX`, `Proj`, `Trap`) and `s_loadedAssets`
- **`OnyxObject.s_allObjects`**: current registry size (`OnyxObjects`) and cumulative dead entries removed (`OnyxPurged`). `OnyxUpdate` and `OnyxLateUpdate` count registered components; the HUD also shows the top three update types.

## Configurable Patches (`BepInEx\config\com.poe2.perffix.cfg`)
After the first launch of the game, you can enable or disable each patch individually:
- `FixAbilityManagerLeak` (`true`): Purges dead `WeakReference`s that `AbilityManager.OnyxUpdate` skips without removing.
- `FixAttackManagerLeak` (`true`): Purges dead `WeakReference`s that `AttackManager.OnyxUpdate` skips without removing.
- `FixOnyxRegistryLeak` (`true`): Prunes dead GUID entries after map loads and manual cleanup. During play, checks at most once per minute after GC, outside loading and combat. Does not initiate a GC.
- `FixConditionalToggleLeak` (`true`): Removes destroyed objects from `ActiveList`, `InactiveList` and `ScriptInactiveList`, preserving live objects even if their hierarchy is inactive.
- `DisableVisitedScenesInMemory` (`true`): Changes `SceneLoadManager.s_sceneStreamingMode` from `LeaveVisitedScenesInMemory` to `Disabled` (intra-zone loading screens take about 1–3 seconds longer, but this prevents entire old zone maps from staying in memory).
- `ClearPrefabCachesOnSceneLoad` (`true`) & `PrefabCacheMaxEntries` (`300`): Trims `m_effectsPrefabCache`, `m_projectilePrefabCache`, and `m_trapPrefabCache` on scene transitions once combined entries exceed `PrefabCacheMaxEntries` (default `300`, keeping recent combat VFX/projectiles warm to prevent 30–77 ms first-cast reload hitches; set to `0` to clear on every scene transition; `F10` always clears).
- `ForceGcOnSceneTransition` (`true`): Runs `GC.Collect()` after map transitions complete.
- `FixUIEventLeaks` (`true`): Cleans up orphaned delegates in static UI events and unsubscribes `UIAbilityBar` from `TacticalModeManager.OnTurnStart` in `OnyxDestroy`.
- `CleanAllStaticOnyxEvents` (`true`): Automatically discovers all static `BaseOnyxEvent<T>` fields across `Assembly-CSharp` and removes destroyed `UnityEngine.Object` delegate targets on scene transitions and `F10` cleanup (without touching events currently firing).
- `TrimGlossaryCache` (`true`): Clears the unbounded `Glossary.s_cachedResults` dictionary on scene transitions when it exceeds 1,500 entries (and on `F10` cleanup).
- `OptimizeVerletCloth` (`true`): Skips `Game.VerletCloth` CPU physics and mesh vertex/normal/bounds re-uploads when off-screen or while the game is paused, while keeping Inventory/Character Creation paperdoll capes active.
- `OptimizeItemManager` (`true`): Tracks only consumables with an active pickpocket trigger timer instead of scanning ~1,000+ `WeakReference` entries every frame, preserves the exact `WorldTime` low-frequency update schedule, and purges dead consumable `WeakReference`s.
- `OptimizeAttackManager` (`true`): Tracks only active attacks (`Entered` / `Independent`) instead of scanning ~1,000+ idle attack `WeakReference` entries every frame.
- `OptimizeAbilityManager` (`true`): Eliminates duplicate `WeakReference` lookups and ~2,200 redundant `Time.deltaTime` calls/frame, caches `Owner.activeInHierarchy` per owner per frame, removes dead entries immediately, and throttles idle out-of-combat non-party NPC plain `GenericAbility` updates to 15 Hz (full frame rate in combat and for all party/companions/special subclasses).
- `OptimizeStatusEffectUI` (`true`): Dirty-checks `UIStatusEffectBundleLine.OnyxUpdate` so `RefreshDynamic()` (which runs LINQ/string formatting and rebuilds TMPro) only executes when the bundle, displayed 0.1s duration, suspended state, or advanced mode actually changes.
- `OptimizePartyPortraitBar` (`true`): Dirty-checks `UIPartyPortraitBar.RefreshPortraits` to skip redundant per-frame `SetActive`, `SetPartyMember`, and `CompressPortraits` calls when party slots are unchanged. Automatically skipped when *Unity Console: Reforged* is detected so its expanded party hooks remain active. Restart to apply.
- `OptimizeUIPanelSort` (`true`): Replaces the per-sort `new Comparison<UIWidget>` allocation in `UIPanel.OnyxLateUpdate` with a cached static delegate. Restart to apply.
- `OptimizeCombatLogBatching` (`true`): Fast-paths `Game.Console.ProcessBatched` to skip LINQ `GroupBy` allocations when no batchable combat messages are queued.
- `FixTownieClearBug` (`true`): Fixes the vanilla bug in `TownieScheduleManager.ClearTownies(int count)` where the `cleared` counter is never incremented, preventing partial time-of-day/weather reductions from despawning every active townie in the map at once.
- `FixInventoryFlicker` (`true`): Uses the game's single-sample/FXAA path for the inventory model, matches preview buffers to the output size, and keeps the displayed character's skinned meshes updating. World MSAA is independent.
- `FixShipDuelBearing` (`true`): Handles missing controller elements on the PC naval combat dial. Animates turns from the live bearings and sailing from the distance each ship actually moved, using unscaled time.
- `FixInactivePartyXp` (`true`): Fixes the vanilla bug in `PartyManager.AssignXPToInactiveParty` where the `xp` parameter is overwritten inside the loop (causing inactive companions to receive compounding reductions of 90%, 81%, 72.9%, ... instead of the same percentage). Uses the game's live `StoredExperiencePercent` and `StoredExperienceHigherLevelPercent` values.

## Checking the visual fixes

Restart the game after changing either setting. For a comparison, switch one setting at a time and load the same save.

- **Inventory:** switch between characters, rotate the model, change equipment and reopen the inventory. Compare with the same graphics settings, especially MSAA.
- **Naval duel:** sail at full or half speed. When the move resolves, the moving ship should briefly slide forward and return, even if the bearing stays the same. On a turn to port or starboard, the small ship moves around the dial while the large ship tilts and returns upright. When the opponent turns, the small ship rotates in place. Check `Naval dial:` in `BepInEx\LogOutput.log` for panel initialization, movement, range and bearings.

## Verifying the long-session fix

`OnyxObject` registers each GUID with a short `WeakReference`. Its finalizer compares the target with the object being finalized, but the GC can clear the target first. The dictionary then retains the GUID and wrapper. `FindObjectByID` already returns null for such entries. This explains registry growth; the impact on FPS needs to be measured in gameplay.

Build with `build.bat` or `.\build.ps1`. Run `pwsh -File .\tests\WeakRegistry.ps1` to exercise the compiled plugin against the installed game's `OnyxObject` in an isolated .NET process. Run `pwsh -File .\tests\TelemetryCsv.ps1` to verify log rotation using temporary files.

For an in-game comparison, restart from the same save with `FixOnyxRegistryLeak=false`, then `true`. Repeat the same route and revisit the same map and camera position. Keep other settings fixed, avoid F10 during the comparison, and compare `TICK` rows outside combat and loading. Check `OnyxObjects`, `OnyxPurged`, `GcUsedMB`, `UnityAllocatedMB`, `FrameMs` and `MaxSpikeMs`. A larger reserved heap alone does not prove a leak.

## License

Copyright (C) 2026 Alexhcx.

This project is licensed under the GNU General Public License, version 3 or any later version. See [LICENSE](LICENSE) for the full text.
