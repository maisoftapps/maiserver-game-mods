# DeathRecall

Died somewhere far away? Use an emote (cry, by default) and you are taken
straight back to where you died, to pick up your things.

- **Server only.** Players install nothing. Vanilla PC players and crossplay
  console players can use it.
- **Off until you switch it on.** Installing it changes nothing.
- **Fair by default.** One trip back per death, within 10 minutes of dying, and
  it follows your world's portal rules: none at all if portals are switched
  off, and none during a boss fight if your world blocks portals then.

## Settings

Edit `BepInEx/config/com.maiserver.valheim.deathrecall.cfg`. Changes apply while
the server is running.

| Setting | Default | What it does |
|---|---|---|
| Enabled | false | Turns it on. |
| TriggerEmote | Cry | The emote that sends a player back. Any of Valheim's emotes. |
| TimeLimitMinutes | 10 | How long after dying a player can still go back. 0 means no limit. |
| OncePerDeath | true | One trip back per death. |
| FollowPortalRules | true | Blocked when the world switches portals off (NoPortals), and during a boss fight when it blocks portals then (NoBossPortals). |

## Worth knowing

- **Ore and metal are not checked.** Portals refuse them, but the server never
  sees what a player carries, so this cannot. A player can spend their trip
  back carrying metal out to where they died, or die at a mine and carry ore
  home, and on a world that keeps inventory on death nothing is left in a
  tombstone at all. If that matters on your server, leave this off, or keep
  the time limit short.
- Deaths are remembered until the server restarts, including across a player
  leaving and rejoining.
- The player's own game does the teleport, exactly as it does for a portal. It
  lands them where their body came to rest.
- A trip only counts once the player arrives. The game refuses a teleport for
  two seconds after spawning or using a portal; if that happens, the trip is
  still theirs and they are told to try again.
- Crying with no death to go back to does nothing, so the emote still works
  for fun.

The server log says what happened:

```
[maiServer.DeathRecall] ready 0.1.1 on Valheim l-1.0.15
[maiServer.DeathRecall] Ann died at 1204, -388
[maiServer.DeathRecall] sending Ann back to 1204, -388
[maiServer.DeathRecall] applied: Ann is back at 1204, -388
```

---

Made by [maiServer](https://maiserver.com), game server hosting. Free, open
source (MIT), no ads, no telemetry. It works on any host.
