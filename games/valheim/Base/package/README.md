# Base

Who is on your server, in a file your host, a bot or a script can read:
`BepInEx/maiServer/status.json`, rewritten whenever someone joins or leaves,
and at least once a minute so its time stamp also says the server is up. And
kick, ban and admin, asked for by your host the same way, through files.

- **Server only.** Players install nothing. Crossplay players join as normal.
- **Patches nothing.** It reads the server's own list of connections. It
  changes something only when your host asks (below): a kick, or an entry in
  the game's own ban or admin list, saved to the game's own `bannedlist.txt`
  and `adminlist.txt` exactly as the game's console commands would.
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
      "joinedAt": "2026-09-25T06:23:05Z",
      "admin": false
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
- `admin` is whether the game counts this connection as admin, checked the
  way the game checks it: by `platformId`. On a crossplay server that is the
  player's own claim, so anyone whose game claims an admin's id is treated as
  that admin, by the game itself, with or without this mod.
- Fields are only ever added; a change of meaning is a new `v`.

## Requests: kick, ban, admin

Your host writes a file into `BepInEx/maiServer/requests`, named `<id>.req`,
of `key=value` lines:

```
v=1
id=r_0a1b2c
action=ban
peer=111
target=Steam_76561198073476969
expires=2026-09-25T18:05:00Z
```

- `action` is `kick`, `ban`, `unban`, `admin` or `unadmin`.
- `kick` takes a `peer` (from the status file) and nothing else. The others
  take one to four `target` lines: platform ids, as the game's lists hold
  them. `ban` may also take a `peer`, kicked at once; the game itself kicks
  anyone on its ban list within 5 seconds anyway.
- `id` is letters, digits, `-` and `_`, and must match the file name. A
  target must look like `Platform_id`: nothing else can reach the game's
  lists, where a line break would add an entry.
- After `expires` (UTC) the request is refused, so one left waiting while the
  server was down does not act hours later.
- The answer appears as `BepInEx/maiServer/results/<id>.json`, kept an hour:
  `{"v":1,"id":"r_0a1b2c","ok":true,"code":"done","detail":"banned and kicked","at":"…"}`.
  `code` is `done`, `not_connected` (a kick found nobody), `expired`,
  `invalid` or `off`. Each request runs at most once.
- Admin changes are sent to every connected game at once, so a new admin
  does not have to rejoin. Removing an entry also removes a bare SteamID
  (`7656…`), which the game treats as the same person.

## Settings

Edit `BepInEx/config/com.maiserver.valheim.base.cfg`. Changes apply while the
server is running.

| Setting | Default | What it does |
|---|---|---|
| Enabled | true | Keeps the file. Off: it says `"reporting": false`. |
| WriteEverySeconds | 60 | The file is rewritten when the list changes, and at least this often (10 to 3600). |
| AllowRequests | true | Carries out your host's kick, ban and admin requests. Off: each is answered `off`. |

---

Made by [maiServer](https://maiserver.com), game server hosting. Free, open
source (MIT), no ads, no telemetry. It works on any host.
