# WorldRules for RuneScape: Dragonwilds

Set the game's own world rules on a **Linux dedicated server**, in a Normal
world, with the characters you already have. Players install nothing.

The game has about 70 rules (carry weight, keeping items on death, XP, stamina
and more) but offers them only in worlds made as Custom, which characters from
Normal worlds cannot join. WorldRules gives the server your values and leaves
the world's difficulty as it is.

> Not made or endorsed by Jagex. Please tell your players which rules you changed.

## Build

On the server's own system or container image (a library built on a newer Linux may
stop the server from loading):

```
gcc -O2 -fPIC -shared -Wall -Wextra -o worldrules.so src/worldrules.c
```

## Use

Put `worldrules.so` in the server's folder, and beside it a file `WorldRules.ini`
with one rule per line:

```
Difficulty.Player.InventoryCarryCapacityScale=10
```

Then start the server program with:

```
LD_PRELOAD=./worldrules.so MAISERVER_DW_RULES_FILE=WorldRules.ini \
./RSDragonwilds/Binaries/Linux/RSDragonwildsServer-Linux-Shipping -log
```

**Changes apply while the server runs.** Save the file and the world has the new rules
within about 3 seconds. Take a rule out, or remove the file, and it is back to normal.
`default` in place of the number leaves the rule to the world.
The number is 0 to 1000000 for the game's rules; `#` starts a comment, and the file must be
under 16 KB, saved as plain text (UTF-8, not UTF-16). A file that cannot be read changes
nothing, and the log says so.

Rules can also come from the environment, `MAISERVER_DW_RULES='name=number;name=number'`.
Those are read at the start only, and the file wins.

**Who is on.** Add `MAISERVER_DW_STATUS_FILE=WorldRules.status.json` and that file says how
many players are connected, by the game's own count: `{"players":2}`. It follows within
about a second, and is there only while the count is known: no file means unknown, not
nobody. After a stop or a crash the last one stays until the next start, so read it only
while the server runs. It works without a rules file too.

**Players.** Add `MAISERVER_DW_PLAYERS_DIR=.maiserver-players`, a folder for a control panel. The
library makes it, readable only by the server's own user, and uses the game's own lists and functions: a ban is the
game's ban, kept in its `DedicatedServer.ini`. Whoever can write in that folder can kick and ban
anybody, so never let players near it.

- `status` is there while the game answers, and is written when it changes and every 10 seconds.
  It holds `v=1`, `at=` (seconds since 1970), `run=` (another at each start), `can=message` (or
  `can=-` where messages do not work), `list`, then `p <rights> <player id> <name>` for each player
  who is on and `b <player id> <name>` for each who is banned (the first 1000), then `end`. Rights add up Admin 1,
  Build 2, OpenChests 4, Chat 8 and Owner 128; -1 is unknown. A name is the four hex digits of each of its
  first 64 UTF-16 units, or `-`. After a stop the last file stays until the next start: go by `at`.
- An order is a file `requests/r_<16 hex digits>.req` with these lines and nothing else:
  `v=1`, `action=`, `target=<player id>`, `text=` (messages only, hex like a name, no control characters),
  `expires=` (seconds since 1970), `end`. Actions: `kick` (the game keeps them out for a minute), `ban`,
  `unban`, `admin`, `unadmin` and `message`, a notice across the middle of the screen, to everybody when the
  target is empty. The file is deleted before anything is done, so an order is done once or not at all. The oldest goes
  first, one a second; after a kick or a ban the next waits up to 6 seconds for the player to leave.
- The answer is `results/r_<the same>.json`: `{"id":"r_...","ok":true,"code":"done"}`; `unsure` means it was tried and the
  library could not see whether it worked. A stop of the server in the middle leaves none. Answers are deleted after about 10
  minutes, while the server runs. The game never kicks the owner of the server, and the library does not ban them: `owner`.

The range is the game's own, from its Custom world menu. "Normal" is the value in a
Normal world. All names start with `Difficulty.`, apart from the two of our own below.

| Rule | Range | Normal | What it does |
|---|---|---|---|
| `Player.InventoryCarryCapacityScale` | 0 to 3 | 1 | Carry limit. 10 works too. 0 is no limit, and the game then shows none. |
| `Player.KeepInventoryOnDeath` | 0 or 1 | 0 | 1 keeps everything you carry and wear when you die. |
| `Player.MaxNumberOfGravestonesPerPlayer` | 0 to 20 | 10 | Gravestones each player can have at once. |
| `Player.ResetLastCompletedXPLevelOnDeath` | 0 or 1 | 0 | 1 loses the XP since your last skill level when you die. |
| `Player.HealthScale`, `Player.StaminaScale` | 0.5 to 3 | 1 | Read when a character loads. |
| `Player.LifewardScale` | 1 to 3 | 1 | |
| `Player.Invulnerable` | 0 or 1 | 0 | 1: players cannot be hurt. |
| `Player.DamageScale`, `Player.ResistancesScale` | 0.5 to 3 | 1 | |
| `Player.SpellCostScale`, `Player.SpellCooldownScale`, `Player.TeleportationCostScale` | 0 to 3 | 1 | |
| `SurvivalCore.SustenanceDrainScale`, `.HydrationDrainScale`, `.EnduranceDrainScale` | 0 to 3 | 1 | 0 never drains. |
| `SurvivalCore.HungerKills`, `SurvivalCore.ThirstKills` | 0 or 1 | 0 | |
| `Progression.XPGainScale` | 0.5 to 3 | 1 | |
| `Progression.CraftingCostScale`, `Progression.BuildingMaterialCostScale` | 0 to 3 | 1 | 0 is free. |
| `Progression.ProcessingSpeedScale` | 0.5 to 3 | 1 | Higher is faster. |
| `Progression.AllCraftingRecipesUnlocked`, `Progression.AllBuildingPiecesUnlocked` | 0 or 1 | 0 | Players who are on get their menus refreshed about 2 seconds later. After turning building off, or back to `default`, some see the right menu only once they join again. |
| `AI.<kind>.Health`, `.Damage`, `.Resistances` | 0.5 to 3 | 1 | Kinds: Beast, Boss, Construct, Critter, Garou, Goblin, Kalphite, Kothaar, MiniBoss, Skeleton, Undead, Zamorak. Health is read as an enemy appears. |
| `AI.Global` | 0 to 2 | 1 | How much harder enemies get with more players. |
| `WorldEvents.MajorWorldEventFrequencyScale`, `.MinorWorldEventFrequencyScale` | 0 to 3 | 1 | Partly read at the start: restart after going to or from 0. |

**Building reach** is not a rule of the game but ours: `maiServer.BuildingReachScale=2`, from 1
(normal) to 100. Each piece gets less strength the further it is from its support; at 2 it
loses half as much, so roofs, floors and bridges carry about twice as far. Existing buildings
follow within seconds.

- **Back up first, and turn it down with care.** What was built further out than the normal
  reach falls when you lower the number, write `default`, or start without the line, the file
  or the library.
- While the server runs, a line that is wrong or gone does not lower it: the last number stays
  until the next start.
- If the file cannot be read at the start, its number cannot be used, or a game update moved
  this code while the file asks for more than 1, the library freezes the strengths instead:
  nothing falls, with or without support, and the log says so at every start where it applies.
  It ends once the file has a number the library can use, or, after a game update, with a
  version of the library that fits. Build nothing until then: every new piece counts as fully supported, and can fall once the freeze is over. If
  it cannot freeze them either, the log says that buildings may fall.

**Food and potion buffs** is ours too: `Buffs.FoodDurationScale=2`, from 0.1 to 100, makes the
buffs of food, drinks and potions last twice as long. Spells have a rule of their own, below.

- It counts for what is eaten or drunk after the change. What is running keeps its time
  until the player joins again. The game then cuts the time left of food and drink to the length
  that counts at that moment. A potion keeps what it had left, also after you lower the number or
  remove the library, and its slot stays taken until it runs out.
- The game takes the same food again, or another one when every slot is full, only once a buff
  has nearly run out. Longer buffs mean a longer wait.
- A player's own game works out the full length of the bar without our number, so the bar may
  look full for longer.
- The log says it once for each length: `a buff of 900 seconds now lasts 1800`.

**Spell buffs** are ours too: `Buffs.SpellDurationScale=2`, from 0.1 to 100, makes these spells
last twice as long, and nothing else: Vengeance, Shadow Veil, Detect Ore, Tempest Shield, Fire
Spirit, Corruption Arrows, and the air, water, earth and fire weapon enchants. Windstep ends with a
jump or a landing and Hunter's Sense when the player stands up, so there is no time to lengthen.
Surge and Phase Dash are timed by each player's own game, so a server cannot change them.
Prayers, cooldowns, poison and what enemies do keep their time.

- It counts for what is cast after the change. What is running keeps its time.
- A longer Tempest Shield takes as many hits as a normal one.
- A player's own game works out how far the shield and the spirit are without our number. So they
  look new until the last stretch, and the spirit's icon can run out before the spirit does.
- When a player joins again, the game cuts what is left of an enchant to its normal time.
- The log says it once for each spell and length: `GE_Vengeance_C of 45 seconds now lasts 90`.

Not useful live, by the game's design: `AI.DisableAggressiveAI`, `Progression.AllSkillsMaxed`
and `Player.NoBuildingStability`. `Environment.FriendlyFire` does nothing here: the game
reads that one from the world itself. A Hard world has its own normal values (enemies 2,
one gravestone, hunger and thirst kill).

The log says what happened:

```
[maiServer.WorldRules] ready 0.9.0 on RuneScape: Dragonwilds 12022226
[maiServer.WorldRules] applied: Difficulty.Player.InventoryCarryCapacityScale = 10
[maiServer.WorldRules] the rules file changed
```

## Safe to remove

It writes nothing to the save itself, and to disk only the status file and the players folder, if
you named them. Bans and admins stay as they are: they are the game's own.
What players do under a rule stays: XP, items, buildings (within the normal reach), the time left of a potion, and the game's own note that a
character has seen building unlocked. Start without it and the world has its
normal rules again. If a game update changes something it relies on, it says
`disabled` with the reason and the server runs as if it were not there, but for a building
reach the file asks for: see there. If only the
part for live changes is affected, it says `changes apply at the next start`.

## Tested

Game build 5.6.1-271820 (hotfix), 25 and 27 December 2026.

- 0.9.0: longer spell buffs. Seen with players on: Tempest Shield and the fire enchant. The other spells have not been cast yet.
- 0.8.0: longer food, drink and potion buffs. With a real player on: at 5, a food buff of 600
  seconds started at 3000 on their screen. Drinks and potions use the same function; not tried.
- 0.7.0: players. On a server with nobody on: the empty list, a ban loaded by the game and lifted,
  and orders for somebody who is not there. With a real player on: their row and rights; admin on
  and off at once, and kept when they rejoin; a kick (refused after 50 seconds, let in after two
  minutes); a ban that also held after a restart, and lifted; messages, seen on their screen. The
  game says "kicked" to a banned player as they are thrown out, and "banned" when they try to join.
  Not seen: what an admin can do in the game.
- 0.6.1: a rules file that is UTF-16 or has NUL (0x00) bytes in it counts as one that cannot be
  read, so it no longer lowers the building reach at a start. An empty file still does.
- 0.6.0: building reach. Confirmed by a player on a live server.
- 0.5.0 (31 December): both rules switched while an empty server ran, and with a real player on:
  their build and crafting menus changed by themselves.
- 0.4.0: the status file on an empty server (0), and with one real player on (1).
- 0.3.1: `default`, and long numbers.
- 0.3.0: 49 of the rules at once, highest and lowest values, changed while the server ran.
  No player was on, so what each one feels like in play is not confirmed.
- 0.2.1: the start, and a rule written with spaces.
- 0.2.0: rules changed, added and removed while the server ran, bad lines, and files that
  were too long, unreadable or half written. A player who was on got each change, and no
  limit at 0; their screen caught up when their load changed, which 0.2.1 does for them.
- 0.1.1: a player online saw the 10 times limit; an existing world; a symbol file from
  another build.
- 0.1.0: a new world, a missing symbol file, and removal.

Made by [maiServer](https://maiserver.com). MIT licence.
