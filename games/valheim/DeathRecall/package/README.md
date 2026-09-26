# DeathRecall

Two trips by emote, for players on your server:

- **Cry: back to your tombstone**, the bag of things you dropped when you
  died.
- **Thumbs up: home** to your spawn point, your bed, any time. Thumbs up
  again at home and it takes you back where you came from.

- **Server only.** Players install nothing. Vanilla PC players and crossplay
  console players can use it.
- **Off until you switch it on.** Installing it changes nothing.
- **Follows your world's portal rules**: no trips at all if portals are
  switched off, and none during a boss fight if your world blocks portals then.

## Settings

Edit `BepInEx/config/com.maiserver.valheim.deathrecall.cfg`. Changes apply while
the server is running.

| Setting | Default | What it does |
|---|---|---|
| Enabled | false | Turns both trips on. |
| TriggerEmote | Cry | The emote that goes back to your newest tombstone. Off: no tombstone trips. |
| HomeEmote | ThumbsUp | The emote that goes home, and back again from home. Off: no trips home. |
| HomeRange | 100 | How far your home ground reaches, in metres (25 to 1000). |
| WayBackMinutes | 0 | How long the way back lasts after a trip home, in minutes (up to 10080, a week). 0: until it is used, across logouts and restarts. |
| OncePerDeath | false | On: one trip back per tombstone. Off: as many as you like while it is there. |
| FollowPortalRules | true | Blocked when the world switches portals off (NoPortals), and during a boss fight when it blocks portals then (NoBossPortals). |

## Worth knowing

- **Stand still to emote.** An emote started while moving is stopped by the
  game a split second later, before the server sees it.
- **Ore and metal are not checked.** Portals refuse them, but the server never
  sees what a player carries, so this cannot. Going home any time means ore
  can go home without a boat or a cart, and a tombstone trip can carry metal
  out. If that matters on your server, switch HomeEmote off, or leave the mod
  off.
- **Tombstones.** You go to your newest; empty it and cry again for the next.
  The game removes a tombstone once it is emptied, and a player who died
  carrying nothing, or on a world that keeps inventory on death, has none.
  Crying with no tombstone does nothing, unless you died since the server
  started, when it tells you why.
- **Home** is your spawn point, which only your own game knows, so the server
  goes by what it can see: where the game last put you after a death, or the
  bed you claimed most recently, or your only bed, or the world's start if you
  have none (or if the bed you last respawned at is gone, as in the game). You
  land beside the bed, where the game respawns you. With beds in several
  places and nothing to go on, it asks you to respawn once. Switching back to
  a bed you already own is invisible to the server until your next death.
  Some of this is remembered only until the server restarts.
- **The way back.** Going home remembers where you set off from, even from
  the other end of your own base, until you use it (or for WayBackMinutes, if
  set), across logouts and server restarts. Use the home emote anywhere
  within HomeRange of where it put you, so anywhere on a large fort, and
  nearer home than that spot, and it takes you back there. It is used once:
  from there, the emote takes you home again, so it toggles. Standing at (or
  near) the spot itself, the emote means home. A death, or a trip to a
  tombstone, replaces it, since you have left that place behind. A trip your
  game refused leaves no way back, and standing at your spawn point with
  nowhere to go back to, the emote says you are already home. It is kept in
  `BepInEx/maiServer/deathrecall-waysback.txt`, per world. It takes you to
  exactly where you stood: if that floor has since been taken down, you land
  where it was and fall.
- **Thumbs up is a common emote.** Once this is on, it takes players home,
  and on home ground, while there is a way back, it takes them back to where
  they last set off from, however long ago. Tell your players, pick a
  different HomeEmote, or set WayBackMinutes.
- A trip only counts once the player arrives. The game refuses a teleport for
  two seconds after spawning or using a portal; if that happens, they are told
  to try again.

The server log says what happened:

```
[maiServer.DeathRecall] ready 0.3.0 on Valheim l-1.0.15
[maiServer.DeathRecall] Ann died at 1204, -388
[maiServer.DeathRecall] sending Ann back to their tombstone, 1204, -388
[maiServer.DeathRecall] applied: Ann is back at their tombstone, 1204, -388
[maiServer.DeathRecall] sending Ann home to their bed, 31, -12
[maiServer.DeathRecall] applied: Ann is home, 31, -12
[maiServer.DeathRecall] sending Ann back to where they were, 1204, -388
[maiServer.DeathRecall] applied: Ann is back where they were, 1204, -388
```

---

Made by [maiServer](https://maiserver.com), game server hosting. Free, open
source (MIT), no ads, no telemetry. It works on any host.
