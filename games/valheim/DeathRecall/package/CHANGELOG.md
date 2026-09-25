# Changelog

## 0.1.1

- Lands you where your body came to rest, not where you were when you died:
  a death mid-air (knocked off a cliff, killed while gliding) no longer drops
  you back into the air.
- Follows the NoPortals world modifier as well as NoBossPortals. The setting
  is now FollowPortalRules.
- A trip only counts once you arrive. If your game refused the teleport (it
  does for two seconds after spawning or using a portal), the trip is still
  yours and you are told to try again.
- Catches a cry cut short by moving.
- Says nothing when you cry with no death to go back to.
- Keeps the way you were facing.

## 0.1.0

First build. A player goes back to where they last died by using an emote.
Off until switched on; once per death, within 10 minutes, by default.
