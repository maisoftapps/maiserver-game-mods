# The contract every maiServer mod follows

These rules are why a server owner can install one of these mods without
reading its source. A pull request that breaks one needs a very good reason,
written down.

## 1. Server only

A mod never requires players to install anything. It acts only through state
the vanilla game client already understands (for Valheim: global keys, ZDOs,
the game's own RPCs), so unmodded PC players and crossplay console players join
as normal. Published with Thunderstore's Server-side tag, never Client-side.

## 2. Changes nothing until asked

Every setting defaults to "leave the game as it is". Installing a mod is a
no-op. A mod that quietly changes a world the moment it loads is the most
common way server mods hurt their owners: the change sticks, and nobody knows
where it came from.

## 3. Never takes a server down

Every entry point runs through `Guard`. On a failure the mod logs one
`disabled:` line and steps aside, and the server keeps running without it.
Everything a mod reaches into in the game is looked up at startup, so a game
update that moves something disables the mod at boot with the member's name in
the log, not mid-session.

A mod knows the game builds it was tested on. On any other build it still
runs, and says so with an `untested build` line.

## 4. Live config

A mod reads BepInEx's own config file and applies a change to it without a
restart (`LiveConfig`). A setting that genuinely needs a restart says so in its
description.

## 5. Self-describing config

Every setting has a description that says what it does in the game, read from
where the game uses it, not from a wiki. Types are bool, int, float or enum
only. Ranges and value lists are declared, so a host can render a setting
without guessing.

## 6. Standard log lines

```
[maiServer.<Mod>] ready <version> on <Game> <build>
[maiServer.<Mod>] applied: <what changed>
[maiServer.<Mod>] untested build <build>: running, report issues at <url>
[maiServer.<Mod>] disabled: <reason>
```

A host reads a mod's health from these without knowing anything else about
it. Their wording is part of the contract (`shared/MaiServer.Mods.Common/ModLog.cs`).

**Console lines are for people, never for a machine to decide on.** Players
control text the game prints to the console (a character name; on Valheim
crossplay, even the platform id, before the password check), and a line break
in it prints a forged line of their choosing, these health lines included. A
host may show them; it must not act on them. Anything a host acts on goes in a
file only the mod writes (Base: `BepInEx/maiServer/status.json`).

## 7. One DLL, one dependency

The only dependency is the game's standard loader pack. Shared code in
`shared/` is compiled into each mod, never shipped as a separate package, so
an owner installs exactly one thing.

## 8. Honest identity

BepInEx GUID `com.maiserver.<game>.<mod>`, so the config file is
`com.maiserver.<game>.<mod>.cfg`. Thunderstore team maiServer. Every README
ends by saying who made it. No ads, no telemetry, no network calls, open
source.

## Mods for games without a loader

A game with no mod loader (Dragonwilds' Linux server) gets a small library loaded
with `LD_PRELOAD`. Sections 1, 2, 3, 6 and the honesty rules of 8 hold as they
are: it checks everything it relies on before it changes anything, and steps
aside with a `disabled:` line. Its settings are in a file it watches, so a change
applies while the server runs. Where the game makes that impossible, its README says
that a change needs a restart.

## The optional sidecar: `maiserver.json`

Shipped in the package beside Thunderstore's `manifest.json`. Mod managers
ignore files they do not know, so it costs nobody anything. A host that reads
it (maiServer's does) can badge the mod, say a change "applies now" instead of
offering a restart, use the declared labels, and warn when a server runs a
build outside `testedBuilds`. Format: `schema/maiserver.schema.json`.
