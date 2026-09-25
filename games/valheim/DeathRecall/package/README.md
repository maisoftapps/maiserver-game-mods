# DeathRecall

Died somewhere far away? Stand still and use an emote (cry, by default), and
you are taken straight back to your tombstone, the bag of things you dropped.

- **Server only.** Players install nothing. Vanilla PC players and crossplay
  console players can use it.
- **Off until you switch it on.** Installing it changes nothing.
- **Your tombstone, and only that.** It is where your things are, it lives in
  the world, so it works after a server restart and for deaths from before the
  mod was installed. Several tombstones? You go to the newest; empty it and
  cry again for the next.
- **Follows your world's portal rules**: no trips at all if portals are
  switched off, and none during a boss fight if your world blocks portals then.
  An owner can also limit it to one trip per tombstone.

## Settings

Edit `BepInEx/config/com.maiserver.valheim.deathrecall.cfg`. Changes apply while
the server is running.

| Setting | Default | What it does |
|---|---|---|
| Enabled | false | Turns it on. |
| TriggerEmote | Cry | The emote that sends a player back. Any of Valheim's emotes. |
| OncePerDeath | false | On: one trip back per tombstone. Off: as many as they like while it is there. |
| FollowPortalRules | true | Blocked when the world switches portals off (NoPortals), and during a boss fight when it blocks portals then (NoBossPortals). |

## Worth knowing

- **Stand still to cry.** A cry started while moving is stopped by the game
  a split second later, before the server sees it.
- **Ore and metal are not checked.** Portals refuse them, but the server never
  sees what a player carries, so this cannot. A player can spend their trip
  back carrying metal out to their tombstone, or die at a mine and carry ore
  home. If that matters on your server, leave this off.
- **No tombstone, no trip.** The game removes a tombstone once it is emptied,
  and a player who died carrying nothing, or on a world that keeps inventory
  on death, has none. Crying then does nothing, so the emote still works for
  fun.
- A trip only counts once the player arrives. The game refuses a teleport for
  two seconds after spawning or using a portal; if that happens, the trip is
  still theirs and they are told to try again.

The server log says what happened:

```
[maiServer.DeathRecall] ready 0.1.3 on Valheim l-1.0.15
[maiServer.DeathRecall] Ann died at 1204, -388
[maiServer.DeathRecall] sending Ann back to 1204, -388
[maiServer.DeathRecall] applied: Ann is back at 1204, -388
```

---

Made by [maiServer](https://maiserver.com), game server hosting. Free, open
source (MIT), no ads, no telemetry. It works on any host.
