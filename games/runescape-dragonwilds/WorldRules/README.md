# WorldRules for RuneScape: Dragonwilds

Set the game's own world rules on a **Linux dedicated server**, in a Normal
world, with the characters you already have. Players install nothing.

The game has about 60 rules (carry weight, keeping items on death, XP, stamina
and more) but offers them only in worlds made as Custom, which characters from
Normal worlds cannot join. WorldRules gives the server your values and leaves
the world's difficulty as it is.

> Not made or endorsed by Jagex. Please tell your players which rules you changed.

## Build

```
gcc -O2 -fPIC -shared -Wall -Wextra -o worldrules.so src/worldrules.c
```

## Use

Put `worldrules.so` in the server's folder and start the server program with:

```
LD_PRELOAD=./worldrules.so \
MAISERVER_DW_RULES='Difficulty.Player.InventoryCarryCapacityScale=10' \
./RSDragonwilds/Binaries/Linux/RSDragonwildsServer-Linux-Shipping -log
```

Separate several rules with `;`. Changes apply at the next start.

| Rule | What it does |
|---|---|
| `Difficulty.Player.InventoryCarryCapacityScale` | Carry limit, times this number. 10 is ten times as much; 1000 is as good as no limit. |
| `Difficulty.Player.KeepInventoryOnDeath` | 1 keeps your items when you die. |

The log says what happened:

```
[maiServer.WorldRules] Difficulty.Player.InventoryCarryCapacityScale = 10
[maiServer.WorldRules] ON: 1 of 1 rules set.
```

## Safe to remove

It writes nothing to the save or to disk. Start without it and the world has its
normal rules again. If a game update changes something it relies on, it says
`OFF` with the reason and the server runs as if it were not there.

## Tested

Game build 5.6.1-271820 (hotfix), 25 December 2026: a new world, an existing
world, two rules at once, an unknown rule, a missing symbol file, and removal.
Not yet confirmed with a player online.

Made by [maiServer](https://maiserver.com). MIT licence.
