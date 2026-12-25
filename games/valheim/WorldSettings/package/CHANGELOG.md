# Changelog

## 0.1.3

- Tested on Valheim l-1.0.32 on a real server, without a player on. No change
  to what the mod does.
- An untested game version now points to this project's issues page.

## 0.1.2

- Fixed: switching a setting off, or back to the world's own setting, threw
  an error right after applying it (the change itself landed). Three at once
  would have switched the mod off. The guard against fighting another mod
  now tracks a removal as its own value, so switching a flag on and off is
  still never mistaken for a fight.
- Sending the settings to players is its own step: a send that fails is
  retried until it goes through, and never stops the settings being applied.
- Failure lines say where the failure happened, including in game methods
  another mod has patched (shared code).

## 0.1.1

- One warning per run of failures instead of one per failure (shared code).
- Before first release: failures counted per task, settings a game update
  removed are never applied, config reloads never write the file, a setting
  something else keeps changing is paused rather than fought, per-setting
  ranges, and corrected descriptions for EventRate and EnemySpeedSize.

## 0.1.0

First build. Every Valheim world modifier as a live, server-only setting, each
starting at WorldDefault.
