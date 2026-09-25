# Base

Who is on your server, in a file your host, a bot or a script can read:
`BepInEx/maiServer/status.json`, rewritten whenever someone joins or leaves,
and at least once a minute so its time stamp also says the server is up.

- **Server only.** Players install nothing. Crossplay players join as normal.
- **Changes nothing in the game.** It only reads the server's own list of
  connections, and patches nothing.
- **A file, not console lines.** Players control text the game prints to the
  console (their character name, and on crossplay their platform id), and a
  line break in it prints a forged line. Players cannot write this file; like
  any file on the server, the owner and their other mods can.

## The file

```json
{
  "v": 1,
  "at": "2026-09-25T06:23:05Z",
  "writeEverySeconds": 60,
  "reporting": true,
  "count": 1,
  "unreadable": 0,
  "players": [
    {
      "peer": "111",
      "name": "Yorik",
      "platformId": "Steam_76561198073476969",
      "platformIdVerified": false,
      "platformIdFirstSeen": "Steam_76561198073476969",
      "networkId": "playfab/D0B1A0E754455A43",
      "playerId": "2097591769",
      "joinedAt": "2026-09-25T06:23:05Z"
    }
  ]
}
```

- `platformId` is what the game's ban, admin and permitted lists hold, always
  as `Steam_…`, `Xbox_…` and so on. `platformIdVerified` says whether the game
  checked it: Steam connections are checked with a session ticket. On a
  crossplay server the player's own game says what it is, **and can change it
  mid-session**; the game checks admin rights against the current one.
  `platformIdFirstSeen` is the first value this mod saw, up to a second after
  they joined. Never trust a crossplay `platformId` for anything that matters.
- `networkId`, on crossplay servers, is the PlayFab account the network
  connected. The player's game cannot choose it, so it proves "the same
  account as last time". It does not prove who someone is: anyone can make a
  new account.
- `playerId` is the character's id (what tombstones and beds belong to), empty
  until they first spawn. `peer` is this connection; a reconnect gets a new one. Ids
  are strings, because they do not fit in a JavaScript number.
- `reporting` is false when the mod is switched off, the server has shut
  down, or it has only just started. An `at` older than `writeEverySeconds`
  plus a little means the file is stale: the server stopped without saying so.
  `unreadable` counts players who are on but could not be read.
- Fields are only ever added; a change of meaning is a new `v`.

## Settings

Edit `BepInEx/config/com.maiserver.valheim.base.cfg`. Changes apply while the
server is running.

| Setting | Default | What it does |
|---|---|---|
| Enabled | true | Keeps the file. Off: it says `"reporting": false`. |
| WriteEverySeconds | 60 | The file is rewritten when the list changes, and at least this often (10 to 3600). |

---

Made by [maiServer](https://maiserver.com), game server hosting. Free, open
source (MIT), no ads, no telemetry. It works on any host.
