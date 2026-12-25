# maiServer mods

Free, open-source, **server-only** mods for dedicated game servers, made by
[maiServer](https://maiserver.com). Players install nothing. No ads, no
telemetry, and they work on any host.

| Game | Mod | What it does |
|---|---|---|
| Valheim | [WorldSettings](games/valheim/WorldSettings/package/README.md) | Every world modifier as a live server setting: no build cost, carry weight, death penalty, raids and more. |
| Valheim | [DeathRecall](games/valheim/DeathRecall/package/README.md) | Emote to travel: cry to go back to your tombstone, thumbs up to go home to your bed. |
| Valheim | [Base](games/valheim/Base/package/README.md) | Who is on your server, in a file your host or tools can read, and kick, ban and admin when your host asks. |
| RuneScape: Dragonwilds | [WorldRules](games/runescape-dragonwilds/WorldRules/README.md) | The game's own world rules, carry weight first, in a Normal world on a Linux server. |

Every mod follows [the contract](docs/contract.md): server only, changes
nothing until asked, never takes a server down, applies config changes live,
and says in the log what it did.

## Layout

```
shared/MaiServer.Mods.Common/   compiled INTO each mod: guard, log lines, live config, build check
shared/MaiServer.Mods.Testing/  a small test runner, so tests need no packages
build/                          how a BepInEx mod for a Unity game is built
games/<game>/                   one directory per game: its build settings and refs.txt
games/<game>/<Mod>/             one directory per mod, all the same shape:
  <Mod>.csproj  src/  tests/  package/ (manifest.json, maiserver.json, README, CHANGELOG, icon)
templates/mod/                  what tools/new-mod copies
schema/maiserver.schema.json    the optional maiserver.json sidecar
tools/                          fetch-refs, test, pack, new-mod
```

Each mod has its own version, changelog and package. A fix to one never forces
a release of another.

## Building

You need the .NET SDK (10 or later) and a dedicated server install of the game
with its loader pack on it. Game assemblies are never committed: they are not
ours to share. Copy them from your server install once:

```
tools/fetch-refs valheim --from /path/to/valheim-server
```

or point a build at a server's files directly with `GameRefs`
(`dotnet build -p:GameRefs=/path/to/Managed/`, which also needs `BepInEx.dll`
beside the game's DLLs).

Mods compile against the game's own base class library, so a build matches
exactly what the game runs, and nothing is downloaded.

```
tools/test                          every mod's tests (no game, no network)
tools/pack valheim WorldSettings    dist/valheim-WorldSettings-<version>.zip
tools/new-mod valheim BetterRaids   start a new mod
```

## Licence

MIT. See [LICENSE](LICENSE).
