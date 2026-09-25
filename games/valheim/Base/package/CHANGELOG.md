# Changelog

## 0.2.0

- Player actions from your host: kick, ban, unban, make admin, remove admin,
  through request files in `BepInEx/maiServer/requests`, answered in
  `BepInEx/maiServer/results`. `AllowRequests` switches them off.
- `status.json` gains `requests` (whether requests are being carried out), and each player `admin`.
- Tested on Valheim l-1.0.16.

## 0.1.0

- First build: `BepInEx/maiServer/status.json`, format version 1.
