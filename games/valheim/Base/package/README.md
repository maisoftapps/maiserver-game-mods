# Base

Who is on your server, in a file your host, a bot or a script can read:
`BepInEx/maiServer/status.json`, rewritten whenever someone joins or leaves,
and at least once a minute so its time stamp also says the server is up. And
kick, ban, admin and trusted joins, asked for by your host the same way,
through files.

- **Server only.** Players install nothing. Crossplay players join as normal.
- **Patches one thing: the password check, for trusted players.** Otherwise it
  reads the server's own list of connections, and changes something only when
  your host asks (below): a kick, or an entry in the game's own ban or admin
  list, saved to the game's own `bannedlist.txt` and `adminlist.txt` exactly
  as the game's console commands would. If a game update moves the password
  check, trusted joins switch off and everything else carries on.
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
  "requests": true,
  "trust": true,
  "session": "active",
  "joinCode": "931604",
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
      "admin": false,
      "trusted": false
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
- `requests` is true while the mod is carrying out your host's requests
  (below): a host should not send one when it is false or absent.
- `reporting` is false when the mod is switched off, the server has shut
  down, or it has only just started. An `at` older than `writeEverySeconds`
  plus a little means the file is stale: the server stopped without saying so.
  `unreadable` counts players who are on but could not be read.
- `admin` is whether the game counts this connection as admin, checked the
  way the game checks it: by `platformId`. On a crossplay server that is the
  player's own claim, so anyone whose game claims an admin's id is treated as
  that admin, by the game itself, with or without this mod.
- `trust` is true while trusted joins are working (switched on, and the
  game's password check patched), false otherwise; a mod before 0.3.0 does
  not write it. Trust is asked for as a request, so a host offers it only
  while `requests` is true too. `trusted` says the account this player came in
  on is trusted: their next join skips the password.
- `session` is the crossplay session's state as the game keeps it:
  `active`, `creating`, `regeneratejoincode` (the first code was taken and a
  new one is being made), or `""` with none (crossplay off, or not
  registered yet). `joinCode` is the code players can join by right now:
  set only while `session` is `active`, `""` otherwise. The game can replace
  it mid-session; the file follows within a second.
- Fields are only ever added; a change of meaning is a new `v`.

## Requests: kick, ban, admin

Your host writes a file into `BepInEx/maiServer/requests`, named `<id>.req`,
of `key=value` lines ending with `end`:

```
v=1
id=r_0a1b2c
action=ban
peer=111
target=Steam_76561198073476969
expires=2026-09-25T18:05:00Z
end
```

- `action` is `kick`, `ban`, `unban`, `admin`, `unadmin`, `trust` or `untrust`.
- `kick` takes a `peer` (from the status file) and optionally `expect`: who
  the host saw on it, by `networkId` (`playfab/…`, which a crossplay player
  cannot change) or `platformId`. If someone else holds that connection now,
  nobody is kicked. The others take one to four `target` lines: platform ids,
  as the game's lists hold them. `ban` may also take a `peer` (and `expect`),
  kicked at once if it is who was meant; the game itself kicks anyone on its
  ban list within 5 seconds anyway.
- `trust` takes a `peer` and an `expect` that is the account that connection
  came in on: its `networkId` on a crossplay server, or its `platformId` on a
  Steam connection (where `platformIdVerified` is true). Anything else is
  refused: a crossplay platform id is only the player's claim. `untrust`
  takes one to four such accounts as `target` lines.
- `end` must be the last line: a file read before it has all arrived is
  never taken for a shorter request.
- `id` is letters, digits, `-` and `_` (at most 64), unique per request, and
  must match the file name. A file named otherwise is removed unanswered. A
  target must be one of the game's own platforms, `Steam_…`, `Xbox_…`,
  `PlayStation_…`, `Nintendo_…` or `GameCenter_…`: nothing else can reach
  the game's lists, where a line break would add an entry, and the game would
  match an id of any other shape to nobody.
- After `expires` (UTC) the request is refused, and so is one that expires
  more than 10 minutes ahead, so a request left waiting while the server was
  down does not act hours later.
- The answer appears as `BepInEx/maiServer/results/<id>.json`, kept an hour:
  `{"v":1,"id":"r_0a1b2c","ok":true,"code":"done","detail":"banned and kicked","at":"…"}`.
  `code` is one of:
  - `done`;
  - `not_connected` or `someone_else` (a kick or trust found nobody, or not the player meant);
  - `not_trustable` (a connection with no account the server can check);
  - `not_recognised` (the game would not match that id; nothing was changed);
  - `still_listed` (the list still holds them in a form this could not remove);
  - `expired`, `invalid`, or `off` (switched off, or trusted joins not working);
  - `failed` (the game threw);
  - `interrupted` (the server stopped mid-request: check the list).
- Each request runs at most once: it is renamed `<id>.run` before it runs,
  and a `.run` found later is answered `interrupted`, never run again.
- After every change the game itself is asked whether the id is on the list
  (its own check, with every form of an id it accepts), and the answer says
  so if it disagrees. Admin changes are sent to every connected game at once,
  so a new admin does not have to rejoin. Removing an entry also removes
  duplicates and a bare SteamID (`7656…`).
- If the folder itself cannot be handled (a full disk), requests stop until
  the server restarts. The player list carries on.

## Trusted joins

A player you trust joins without the password. Trust is given to a player who
is on (so they got in with the password once), and recorded as the account
their game connected with, in `BepInEx/maiServer/trusted.txt`, one per line:

- `playfab/<id>` on a crossplay server: the PlayFab account the network
  connected. The player's game cannot choose it, so nobody else can join as
  them by claiming their Steam or Xbox id. A player who signs in to another
  account is asked for the password again.
- `Steam_<id>` on a Steam connection (crossplay off): checked by the game with
  a Steam session ticket.

The ban list and the permitted list still apply, before the password, as
always. A `ban` with a `peer` also takes that connection's account off the
trusted list: on crossplay the ban is on an id the player's game claims and
can change, so trust would otherwise let them past a new password. `untrust`
works even with trusted joins switched off. Trust is not the game's permitted list: that list refuses everyone
who is not on it. Edit the file by hand if you like; a change counts within a
second. A line that is not one of the two forms counts for nothing.

How: when a trusted account connects, the game is told this connection needs
no password, and the password check lets its empty password through. Nobody
else's join is touched. If anything about it fails, the password is asked
for.

## Settings

Edit `BepInEx/config/com.maiserver.valheim.base.cfg`. Changes apply while the
server is running.

| Setting | Default | What it does |
|---|---|---|
| Enabled | true | Keeps the file. Off: it says `"reporting": false`. |
| WriteEverySeconds | 60 | The file is rewritten when the list changes, and at least this often (10 to 3600). |
| AllowRequests | true | Carries out your host's kick, ban, admin and trust requests. Off (or `Enabled` off): each is answered `off`. |
| TrustedJoins | true | Trusted players join without the password. Off (or `Enabled` off): everyone is asked for it, and `trust` is answered `off` (`untrust` still works). |

---

Made by [maiServer](https://maiserver.com), game server hosting. Free, open
source (MIT), no ads, no telemetry. It works on any host.
