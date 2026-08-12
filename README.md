# NO-MissionMemory

A [BepInEx](https://github.com/BepInEx/BepInEx) plugin for **Nuclear Option**
that remembers your mission customisations — money per player, faction
budgets, AI limits, respawns, escalation thresholds and the rest — per
mission, and reapplies them automatically the next time you pick that
mission, even after a game restart.

## How it works

- When you launch a mission (Confirm in the mission picker), the plugin
  snapshots the customisation state — the Parameters tab
  (`MissionSettings`) and every faction's Factions-tab values
  (`MissionFaction`) — into
  `BepInEx/config/local.nomissionmemory.json`, keyed by the mission's
  load key.
- When you select that mission again, the saved values are written back
  into the loaded mission before the customise menu reads it, so the
  sliders show your restored settings and they apply even if you never
  open the menu. A small toast confirms the restore.
- Factions are matched by name, so if a mission update renames or removes
  factions, unmatched entries are skipped gracefully.

Not yet remembered (v1 scope): faction supply inventories, aircraft
restrictions, camera positions, and the Environment tab (time/weather).

## Configuration

`BepInEx/config/local.nomissionmemory.cfg`:

| Section | Key | Default | Notes |
|---|---|---|---|
| General | `Enabled` | `true` | Master switch for capture + restore |
| General | `ShowToast` | `true` | On-screen note when settings are restored |

Delete `local.nomissionmemory.json` (or a single mission's entry in it) to
forget saved settings.

## Building

```
dotnet build src/NOMissionMemory/NOMissionMemory.csproj -c Release
```

Pass `-p:GameDir="<path>"` if your install is not at the default Windows
Steam location. Copy the resulting DLL into `BepInEx/plugins/`.

## Status

v0.1.0 — tested and working in game.
