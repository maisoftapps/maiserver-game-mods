# DeathRecall

Died somewhere far away? Use an emote (cry, by default) and you are taken
straight back to where you died, to pick up your things.

- **Server only.** Players install nothing. Vanilla PC players and crossplay
  console players can use it.
- **Off until you switch it on.** Installing it changes nothing.
- **Fair by default.** One trip back per death, within 10 minutes of dying, and
  not during a boss fight if your world blocks portals during one.

## Settings

Edit `BepInEx/config/com.maiserver.valheim.deathrecall.cfg`. Changes apply while
the server is running.

| Setting | Default | What it does |
|---|---|---|
| Enabled | false | Turns it on. |
| TriggerEmote | Cry | The emote that sends a player back. Any of Valheim's emotes. |
| TimeLimitMinutes | 10 | How long after dying a player can still go back. 0 means no limit. |
| OncePerDeath | true | One trip back per death. |
| FollowBossPortalRule | true | Blocked during a boss fight when the world's NoBossPortals modifier is on. |

## Worth knowing

- **Ore and metal are not checked.** Portals refuse them, but the server never
  sees what a player carries, so this cannot. After a normal death your things
  are in your tombstone and you respawn with nothing, so it rarely matters; the
  time limit and once-per-death keep it from being a free ride home.
- Deaths are remembered until the server restarts, including across a player
  leaving and rejoining.
- The player's own game does the teleport, exactly as it does for a portal, and
  lands them on the ground at the spot.

The server log says what happened:

```
[maiServer.DeathRecall] ready 0.1.0 on Valheim l-1.0.15
[maiServer.DeathRecall] Ann died at 1204, -388
[maiServer.DeathRecall] applied: sent Ann back to 1204, -388
```

---

Made by [maiServer](https://maiserver.com), game server hosting. Free, open
source (MIT), no ads, no telemetry. It works on any host.
