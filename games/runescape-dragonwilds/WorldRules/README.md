# WorldRules for RuneScape: Dragonwilds

Set the game's own world rules on a **Linux dedicated server**, in a Normal
world, with the characters you already have. Players install nothing.

The game has about 60 rules (carry weight, keeping items on death, XP, stamina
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
The number is 0 to 1000000, in plain digits; `#` starts a comment, and the file must be
under 16 KB. A file that cannot be read changes nothing, and the log says so.

Rules can also come from the environment, `MAISERVER_DW_RULES='name=number;name=number'`.
Those are read at the start only, and the file wins.

| Rule | What it does |
|---|---|
| `Difficulty.Player.InventoryCarryCapacityScale` | Carry limit, times this number. 10 is ten times as much. 0 is no limit at all, and the game then shows no limit. |
| `Difficulty.Player.KeepInventoryOnDeath` | 1 keeps your items when you die. |

The other names it accepts are listed at the top of `src/worldrules.c`. Only these two
have been tried.

The log says what happened:

```
[maiServer.WorldRules] ready 0.2.1 on RuneScape: Dragonwilds 12022226
[maiServer.WorldRules] applied: Difficulty.Player.InventoryCarryCapacityScale = 10
[maiServer.WorldRules] the rules file changed
```

## Safe to remove

It writes nothing to the save or to disk. Start without it and the world has its
normal rules again. If a game update changes something it relies on, it says
`disabled` with the reason and the server runs as if it were not there. If only the
part for live changes is affected, it says `changes apply at the next start`.

## Tested

Game build 5.6.1-271820 (hotfix), 25 December 2026.

- 0.2.1: the start, and a rule written with spaces.
- 0.2.0: rules changed, added and removed while the server ran, bad lines, and files that
  were too long, unreadable or half written. A player who was on got each change, and no
  limit at 0; their screen caught up when their load changed, which 0.2.1 does for them.
- 0.1.1: a player online saw the 10 times limit; an existing world; a symbol file from
  another build.
- 0.1.0: a new world, a missing symbol file, and removal.

Made by [maiServer](https://maiserver.com). MIT licence.
