# Changelog

## 0.1.2

- A change that reached the server but not the players is sent again on the
  next tick, until it goes through. Before, a failed send was never retried,
  because the change itself had already landed, so players kept the old
  setting until they rejoined.
- Failure lines say where the failure happened, not only what it was
  (shared code).

## 0.1.1

- One warning per run of failures instead of one per failure (shared code).
- Before first release: failures counted per task, settings a game update
  removed are never applied, config reloads never write the file, a setting
  something else keeps changing is paused rather than fought, per-setting
  ranges, and corrected descriptions for EventRate and EnemySpeedSize.

## 0.1.0

First build. Every Valheim world modifier as a live, server-only setting, each
starting at WorldDefault.
