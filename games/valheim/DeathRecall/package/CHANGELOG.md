# Changelog

## 0.4.1

- Tested on Valheim l-1.0.32: loading, finding beds, tombstones and the world's
  start, and the portal rules on a real server; the trips themselves only by
  comparing the game's code, not yet with a player on. No change to what the
  mod does.
- An untested game version now points to this project's issues page.

## 0.4.0

- The way back lasts until it is used, across logouts and server restarts
  (kept in `BepInEx/maiServer/deathrecall-waysback.txt`, per world). A death,
  a trip to a tombstone, or a newer trip home still replaces it.
- WayBackMinutes (default 0, until used) sets a limit if you want one; the
  trip home then says how long it lasts.

## 0.3.1

- The way back works from anywhere, not only from outside your home ground:
  a trip home from across your own base is remembered too, so the home emote
  toggles between home and where you were. It lasts 15 minutes, is taken
  only from nearer home than the spot it goes to (standing at that spot, the
  emote means home), and a trip to a tombstone replaces it.
- At your spawn point with nowhere to go back to, the home emote says
  "You're already home." instead of taking you where you stand.
- Tested on Valheim l-1.0.16.

## 0.3.0

- The trip home is a round trip. Going home from away from home remembers
  where you set off from, and the same emote anywhere on your home ground
  takes you back there, once. A death spends it.
- HomeRange (default 100 m) sets how far your home ground reaches, so a large
  fort counts as home all over.

## 0.2.1

- Home picks the right bed: beds are noted when a player joins and when they
  respawn, so a bed claimed after a respawn really is newer, and two beds
  claimed at once make it ask rather than guess.
- Lands beside a bed, at its spawn spot, as the game does; the world's start
  2 m up, as the game does.
- If the bed they last respawned at is gone, home is the world's start.
- A lookup that fails says "try again" rather than sending anyone anywhere.
- The cooldown is per trip, so a cry does not swallow a thumbs up.
- Waits for the world to load rather than giving up; forgets the old world
  when a player host loads another.

## 0.2.0

- Home: thumbs up (HomeEmote) takes a player home to their spawn point, any
  time. Their spawn point never leaves their own machine, so the server goes
  by what it can see: where the game last respawned them, or the bed they
  claimed most recently, or their only bed, or the world's start if they have
  none. Several beds and nothing to go on: it asks them to respawn once.
- Either trip can be switched off on its own (Off).
- Finding tombstones and beds looks through the whole world, so it happens at
  most once per tick, only when someone asks, and each player gets one every
  few seconds however fast they emote. The first one's cost is logged.
- OncePerDeath remembers every tombstone visited, not just the last, and sends
  a player to the newest one they have not been to.
- Messages say "tombstone", not "where you died".

## 0.1.3

- OncePerDeath is off by default: as many trips as a player likes while the
  tombstone is there. An owner can still switch it on.
- A settings change made while the server runs is logged when it takes
  effect: `applied: settings on, trigger cry, any number of trips, ...`.

## 0.1.2

- Goes to your tombstone, and only there: where your things are, already
  settled on the ground. It is in the world, so it works after a server
  restart and for deaths from before the mod was installed. Several
  tombstones? Newest first; empty it and cry again for the next.
- No time limit: a tombstone from before the server started only carries
  game time, which sleeping fast-forwards, so a limit could not mean the same
  thing for every death. The TimeLimitMinutes setting is gone.
- Lands half a metre above the tombstone, as a portal does.
- A refused teleport is given back after 10 seconds, not 30.
- Checks at startup that the game still has the two messages it sends.
- Stand still to cry: a cry started while moving is stopped by the game
  before the server sees it.

## 0.1.1

- Lands you where your body came to rest, not where you were when you died:
  a death mid-air (knocked off a cliff) no longer drops you back into the air.
- Follows the NoPortals world modifier as well as NoBossPortals. The setting
  is now FollowPortalRules (renamed from FollowBossPortalRule, so an owner's
  old value resets to the default, on). NoPortals worlds are now blocked.
- A trip only counts once you arrive. If your game refused the teleport (it
  does for two seconds after spawning or using a portal), the trip is still
  yours and you are told to try again.
- Catches a cry cut short by moving.
- Says nothing when you cry with no death to go back to.
- Keeps the way you were facing.

## 0.1.0

First build. A player goes back to where they last died by using an emote.
Off until switched on; once per death, within 10 minutes, by default.
