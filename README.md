# PoE2PerfFix — Telemetry & Session Degradation Fixes (Pillars of Eternity II: Deadfire)

A **BepInEx 5 / Harmony** mod created to diagnose and fix progressive FPS degradation during long sessions of *Pillars of Eternity II: Deadfire* (v5.1.0 / Unity 2019.4.41 MonoBleedingEdge).

## Quick Installation
1. Run `install.bat` (installs BepInEx 5.4.23.2 x64 and the `dist\PoE2PerfFix.dll` plugin, backs up `boot.config` as `boot.config.bak`, and adds `gc-max-time-slice=3` to `PillarsOfEternityII_Data\boot.config`).
2. Launch the game normally through Steam.
3. To completely restore everything to its original state, run `uninstall.bat`.

## In-Game Hotkeys
- **`F9`**: Show or hide the real-time telemetry HUD.
- **`F10`**: Immediately perform a safe cleanup (dead `WeakReference`s, null toggles, prefab caches, `Resources.UnloadUnusedAssets()`, and `GC.Collect()`) — useful for testing whether FPS rises immediately when you notice a drop.

## What the HUD and CSV Monitor
The continuous log is saved to `BepInEx\PoE2PerfFix_telemetry.csv` (every 10 seconds, on each map transition, and after manual cleanup) and contains:
- **Average FPS, frame time (ms), and maximum frame-time spike (stutter)**
- **Actual Boehm GC state via `mono-2.0-bdwgc.dll`**: whether Incremental GC is enabled (`INCREMENTAL (3.0ms)` vs. `STOP-THE-WORLD`), used/total heap (MB), fragmentation (%), and collection count
- **`AbilityManager.m_abilities` and `AttackManager.m_attacks`**: total vs. dead `WeakReference`s (`!IsAlive`), and the total purged by the mod
- **`ConditionalToggleManager`**: `ActiveList` / `InactiveList` and the number of destroyed (`null`) objects cleaned up
- **`SceneLoadManager`**: streaming mode (`Disabled` vs. `LeaveVisitedScenesInMemory`) and the number of scenes simultaneously kept in memory
- **`ResourceManager`**: sizes of the strong static caches (`VFX`, `Proj`, `Trap`) and `s_loadedAssets`
- **`OnyxObject.s_allObjects` and `OnyxBehaviorManager`**: total components running `OnyxUpdate` / `OnyxLateUpdate` per frame, plus the **top 3 types** with the most active instances (to detect any other leaks in real time!)

## Configurable Patches (`BepInEx\config\com.poe2.perffix.cfg`)
After the first launch of the game, you can enable or disable each patch individually:
- `FixAbilityManagerLeak` (`true`): Purges dead `WeakReference`s that `AbilityManager.OnyxUpdate` skips without removing.
- `FixAttackManagerLeak` (`true`): Purges dead `WeakReference`s that `AttackManager.OnyxUpdate` skips without removing.
- `FixConditionalToggleLeak` (`true`): Cleans up destroyed/inactive entries in `ConditionalToggleManager.ActiveList` and `InactiveList`.
- `DisableVisitedScenesInMemory` (`true`): Changes `SceneLoadManager.s_sceneStreamingMode` from `LeaveVisitedScenesInMemory` to `Disabled` (intra-zone loading screens take about 1–3 seconds longer, but this prevents entire old zone maps from staying in memory).
- `ClearPrefabCachesOnSceneLoad` (`true`): Clears `m_effectsPrefabCache`, `m_projectilePrefabCache`, and `m_trapPrefabCache` when changing maps so `Resources.UnloadUnusedAssets()` can release unused prefabs/textures.
- `ForceGcOnSceneTransition` (`true`): Runs `GC.Collect()` after map transitions complete.
- `FixUIEventLeaks` (`true`): Cleans up orphaned delegates in static UI events and unsubscribes `UIAbilityBar` from `TacticalModeManager.OnTurnStart` in `OnyxDestroy`.

> **A/B testing tip:** To first measure the game "as is" (with the bug occurring) and see what grows in the CSV graph as FPS drops from 120 → 47, set every item in `[Patches]` to `false`, play until FPS drops, then press `F10` or re-enable the patches.

## License

Copyright (C) 2026 Alexhcx.

This project is licensed under the GNU General Public License, version 3 or any later version. See [LICENSE](LICENSE) for the full text.
