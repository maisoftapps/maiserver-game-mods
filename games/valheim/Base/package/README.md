# Base

Who is on your server, written to the server console as lines a program can
read: a line when someone joins, a line when they leave, and the full player
list whenever it changes and at least once a minute.

- **Server only.** Players install nothing. Crossplay players join as normal.
- **Changes nothing in the game.** It only reads the server's own list of
  connections, and patches nothing.
- **Made for hosts and tools.** A panel, a bot or a script can show who is on
  without guessing from the game's own log lines, which change between
  updates. Each line is versioned, and fields are only ever added.

## What a line looks like

```
[maiServer.Base] event {"v":1,"type":"join","at":"2026-09-25T06:23:05Z","player":{"name":"Yorik","platformId":"Steam_76561198073476969","platformIdVerified":false,"networkId":"playfab/D0B1A0E754455A43","playerId":0,"peer":111}}
[maiServer.Base] event {"v":1,"type":"players","at":"2026-09-25T06:23:05Z","count":1,"players":[...]}
[maiServer.Base] event {"v":1,"type":"leave","at":"2026-09-25T07:01:39Z","player":{...}}
```

- `platformId` is what the game's ban, admin and permitted lists hold.
  `platformIdVerified` says whether the game checked it: Steam connections
  are checked with a session ticket; on a crossplay server the player's own
  game says what it is.
- `networkId`, on crossplay servers, is the PlayFab account the network
  connected. The player's game does not choose it.
- `playerId` is the character's id, known once they spawn (0 before).
- `peer` is this connection; a reconnect gets a new one.

## Settings

Edit `BepInEx/config/com.maiserver.valheim.base.cfg`. Changes apply while the
server is running.

| Setting | Default | What it does |
|---|---|---|
| Enabled | true | Writes the event lines. |
| ListEverySeconds | 60 | The full list is written when it changes, and at least this often (10 to 3600). |

---

Made by [maiServer](https://maiserver.com), game server hosting. Free, open
source (MIT), no ads, no telemetry. It works on any host.
