# WorldSettings

Every Valheim world modifier as a live server setting. Turn on free building,
raise carry weight, soften the death penalty or slow the raids down, and it
applies to everyone on the server within a couple of seconds. No restart, and
nobody has to rejoin.

- **Server only.** Players install nothing. Vanilla PC players and crossplay
  console players join exactly as before.
- **Changes nothing until you ask.** Every setting starts at `WorldDefault`,
  which leaves your world's own modifier alone. Installing it is a no-op.
- **Never touches your world file.** Settings live in the mod's config. Remove
  the mod and your world is exactly as it was.

## Settings

Edit `BepInEx/config/com.maiserver.valheim.worldsettings.cfg`. Changes apply
while the server is running.

- **On/off settings** take `WorldDefault`, `On` or `Off`.
- **Number settings** are percentages of normal (`100` is normal, `200` is
  double). `-1` keeps the world's own value. World level runs from 0 to 10.

Two rates run the opposite way to their names: a higher `EventRate` means
*fewer* raids, and a higher `FoodRate` makes food run out *sooner*. Each
setting's description in the file says exactly what it does.

| Section | Settings |
|---|---|
| Combat | PlayerDamage, EnemyDamage, EnemySpeedSize, EnemyLevelUpRate, PassiveMobs |
| Death | DeathKeepEquip, DeathKeepInventory, DeathDeleteUnequipped, DeathDeleteItems, DeathSkillsReset, SkillReductionRate |
| Resources | ResourceRate, NoPseudoDrops |
| Raids | EventRate, PlayerEvents |
| Portals | TeleportAll, NoBossPortals, NoPortals |
| Building | NoBuildCost, NoCraftCost, NoWorkbench, AllPiecesUnlocked, AllRecipesUnlocked, DungeonBuild, NoBuildingFall, NoHeavySnow, AllHeavySnow |
| Rates | StaminaRate, MoveStaminaRate, StaminaRegenRate, EitrRate, AdrenalineRate, DurabilityRate, FoodRate, SkillGainRate, CarryWeightRate |
| World | WorldLevel, WorldLevelLockedTools, Fire, NoMap |

## Checking it works

The server log says what the mod did, one line per change:

```
[maiServer.WorldSettings] ready 0.1.1 on Valheim l-1.0.15
[maiServer.WorldSettings] applied: nobuildcost on
[maiServer.WorldSettings] applied: nobuildcost back to the world's own setting (off)
```

If a game update moves something the mod needs, it logs a `disabled:` line
and steps aside. The server keeps running without it.

---

Made by [maiServer](https://maiserver.com), game server hosting. Free, open
source (MIT), no ads, no telemetry. It works on any host.
