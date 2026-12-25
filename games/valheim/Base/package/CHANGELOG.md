# Changelog

## 0.4.1

- Tested on Valheim l-1.0.32: the player list file, requests and the game's
  lists on a real server; kick and trusted joins only by comparing the game's
  code, not yet with a player on. No change to what the mod does.
- An untested game version now points to this project's issues page.

## 0.4.0

- `status.json` gains `session` (the crossplay session's state, "" with none)
  and `joinCode` (the code players can use now, only while the session is
  active), read from the game rather than its console, where the line with
  the code scrolls away and a player can print a forged one.

## 0.3.0

- Trusted joins: a player your host trusts joins without the password, from
  the account they were trusted on (`BepInEx/maiServer/trusted.txt`). Requests
  `trust` and `untrust`. `TrustedJoins` switches it off. A `ban` on a trusted
  player takes their trust too.
- The one patch this mod makes, to the game's password check. A game build it
  cannot patch turns trusted joins off and nothing else.
- `status.json` gains `trust` (whether trusted joins are working), and each player `trusted`.

## 0.2.0

- Player actions from your host: kick, ban, unban, make admin, remove admin,
  through request files in `BepInEx/maiServer/requests`, answered in
  `BepInEx/maiServer/results`. `AllowRequests` switches them off.
- `status.json` gains `requests` (whether requests are being carried out), and each player `admin`.
- Tested on Valheim l-1.0.16.

## 0.1.0

- First build: `BepInEx/maiServer/status.json`, format version 1.
