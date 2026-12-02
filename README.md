<div align="center">

<img width="96" height="auto" alt="332" src="https://github.com/user-attachments/assets/87ce35ec-7e90-4a0e-a61b-09e184a05bca" />

  
# CS2-AntiWallHack

### A Counter-Strike 2 AntiWallHack plugin built on SwiftlyS2.

**It does not detect cheats, issue bans or replace a complete anti-cheat system.**

[![Protection](https://img.shields.io/badge/protection-WallHack-6f42c1?style=for-the-badge)](#features)
[![Framework](https://img.shields.io/badge/framework-SwiftlyS2-2ea44f?style=for-the-badge)](https://github.com/swiftly-solution/swiftlys2)
[![License](https://img.shields.io/badge/license-GNU%20GPL%20v3-2ea44f?style=for-the-badge)](LICENSE)
[![Discord](https://img.shields.io/badge/Discord-Join-5865F2?style=for-the-badge&logo=discord&logoColor=white)](https://discord.gg/d5uvMmUpuE)
[![Buy Me a Coffee](https://img.shields.io/badge/Buy_Me_a_Coffee-Support_Development-FFDD00?style=for-the-badge&logo=buy-me-a-coffee&logoColor=000000)](https://buymeacoffee.com/cs4fun)

This AC feature is taken from [CS2 AntiCheat Defense](https://github.com/ZusDev/CS2-Anticheat-Defense)
</div>

## Showcase

<table>
<tr>
<td width="50%" align="center">
<img src="img/AntiWallHack_showcase_de_mirage.gif" width="100%" alt="CS2 AntiWallHack blocking wallhack on Mirage"><br>
<strong>Showcase on Mirage</strong>
</td>
<td width="50%" align="center">
<img src="img/AntiWallHack_showcase_de_dust2.gif" width="100%" alt="CS2 AntiWallHack blocking wallhack on Dust2"><br>
<strong>Showcase on Dust2</strong>
</td>
</tr>
</table>

### A wallhack cannot render player data that has not been transmitted by the server.

AntiWallHack aims to reduce the enemy information available to wallhacks. When an enemy is completely hidden behind solid cover, the plugin can stop sending that enemy and their equipment to a player's game client. Once a visibility check finds a clear path, normal transmission is allowed again.

<img src="img/awh.png" width="1200" alt="ACD (AntiCheat Defense)">

</div>

---

> [!NOTE]
> Teammates, dead or spectator viewers, warmup, freeze time and ended rounds are not filtered. Bots can be enemy targets, but the plugin does not filter what bot viewers receive. Enemies outside the selected nearest group are left untouched.

## Requirements

- [SwiftlyS2](https://github.com/swiftly-solution/swiftlys2)

## Features

- **Checks solid cover** using the game's line-tracing API.
- **Anticipates movement** to help reduce sudden appearances around corners.
- **Keeps recently visible enemies available briefly** to reduce flickering.

## How it works

1. **Check for a clear path.** Rays run from the viewer's eyes to several points around each selected enemy.
2. **Check ahead when moving.** Additional rays use estimated future positions based on current movement speed and direction.
3. **Keep visible enemies available.** One clear or uncertain result is enough to allow normal transmission.
4. **Hide fully blocked enemies.** If every tested path is blocked and the grace period has expired, the plugin withholds that enemy and their collected equipment from that viewer.

## How to bake map visibility

VisBaker is published separately at [VisBaker](https://github.com/ZusDev/VisBaker).
You do not need to download the AntiWallHack source project to build this tool.

<img src="img/wh.png" width="1200" alt="ACD (AntiCheat Defense)">

## Installation

1. Get the packaged `AntiWallHack.zip`.
2. Extract to your server's swiftlys2/plugins/ directory.
3. Restart the server.

The server files should look like this:

```text
game/csgo/addons/swiftlys2/
├── plugins/
│   └── AntiWallHack/
│       └── AntiWallHack.dll
└── config/
    └── plugins/
        └── AntiWallHack/
            └── config.jsonc
```

## Configuration

```text
addons/swiftlys2/config/plugins/AntiWallHack/config.jsonc
```

The included config.jsonc contains:

```jsonc
{
  "Enabled": true,
  "Debug": false,
  "SmokeOcclusion": true,
  "VisibleGraceTicks": 20,
  "BoundsPadding": 28,
  "CornerPrediction": true,
  "CornerPredictionSeconds": 0.1,
  "CornerMaxDistance": 32
}
```

### Adjusting corner pop-in

Larger `BoundsPadding` and `CornerPrediction` values can make enemies available earlier. A longer `VisibleGraceTicks` period delays hiding them again. These settings trade stricter hiding for smoother appearances and prediction is an estimate not a guarantee.

## Performance

Open paths can finish after one ray, fully blocked enemies can need all 12 sample rays, plus another 12 for predicted positions when players move.

The plugin reuses visibility decisions within the same tick. If the shared trace budget runs out, it leaves affected enemies available instead of hiding them without a completed check. A smaller budget can reduce trace work but also reduce filtering coverage.

## Compare harness (fork test tool)

Test builds of this fork (version `1.0.3-perf7-compare`) carry a copy of upstream's pipeline (commit 94270dd: `PlayerVisibility`, `LineOfSight` and `PlayerSnapshot` under `src/Reference/`, unchanged except for the `awh_test_bot_viewers` switch in its `Eligible`). While compare is on, the copy runs after every pass of the fork's filter (each CheckTransmit call, and each tick-driven pass of `awh_test_bot_viewers 2`) on the same tick, with the same viewers in the same order. It has its own snapshots, pair state, trace budget and smoke state, and it never withholds anything. For each recipient the harness compares two things: whether each side filters that recipient at all, and the set of entity indices each side would withhold. Every filter reset and HE detonation reaches both sides. The fork's withholds do not change, and with compare off the only added cost is a null test.

Server console commands (not saved):

- `awh_compare on` starts the reference. Creating it runs the smoke filter's server binary check again. Counting starts at the first filter reset (round start, death, spawn or freeze time) that comes at least 3 s later, when both sides hold the same state. `armed=1` in the log line shows that counting has started.
- `awh_compare status` prints the totals since `on`.
- `awh_compare selftest` waits for the next recipient that both sides filter and that has a hidden entity in both sets. It compares that recipient again with one index dropped from the harness's copy of the fork's set and one index added to it. The `selftest` line must say `PASS` (only_new +1, only_old +1). Real withholding is never touched.
- `awh_compare off` logs the totals and stops.

Every 5 s the log gets one line for the last 5 s, followed by the totals since `on`:

```text
[awh-compare] passes=.. recipients=.. pairs_hidden=fork/upstream entities_both=.. only_new=.. only_old=.. status_diff=.. ref_errors=.. armed=1 unarmed_passes=.. | since on: ...
```

- `only_new` counts entities the fork withholds and upstream does not (the fork hides a visible enemy). `only_old` counts entities upstream withholds and the fork does not (the fork leaks an enemy). `status_diff` counts recipients that one side filtered and the other did not. All three must stay 0. `entities_both` and `pairs_hidden` show that the comparison had work to do.
- The first 20 mismatches on each map get their own `mismatch` (or `status`) line. It gives the tick, the recipient's slot and team, the entity's index and designer name, the side that withheld it, the owning player's slot, and both sides' pair verdict for that viewer and owner.
- `ref_errors` counts exceptions inside the reference or the comparison; the first 5 are logged with their stack. They never reach the real filter, and counting pauses until the next filter reset.
- Recipients are the CheckTransmit recipients. With `awh_test_bot_viewers 2` they are the bot viewers. With `awh_test_bot_viewers 1`, both sides evaluate bots as viewers, but only real recipients are compared.
- Do not read `awh_perf` timings while compare is on, because the reference runs inside the timed transmit call.

## FAQ

### Does this stop every wallhack?

No. It limits transmission of hidden enemies and their equipment. It does not filter sound, radar messages or all other information a cheat might use.

### Does smoke hide enemies from transmission?

Yes. Smoke is part of the plugin's visibility checks.
## Discord
<a href="https://discord.gg/d5uvMmUpuE"><img src="img/discord.png"></a>
