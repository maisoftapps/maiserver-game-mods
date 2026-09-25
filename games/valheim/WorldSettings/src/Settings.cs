using System.Collections.Generic;

namespace MaiServer.Valheim.WorldSettings
{
    internal enum SettingKind
    {
        /// <summary>On or off. The key is present or absent.</summary>
        Flag,
        /// <summary>A percentage of normal: the key carries a value, and 100 means normal.</summary>
        Percent,
        /// <summary>Valheim's world level, 0 to 10.</summary>
        Level,
    }

    internal sealed class SettingSpec
    {
        public SettingSpec(string key, string section, string name, SettingKind kind, string description, int min = 0, int max = 0)
        {
            Key = key;
            Section = section;
            Name = name;
            Kind = kind;
            Description = description;
            Min = min;
            Max = max;
        }

        /// <summary>The global key as the game spells it: the GlobalKeys enum name, lower-cased.</summary>
        public string Key { get; }
        public string Section { get; }
        public string Name { get; }
        public SettingKind Kind { get; }
        public string Description { get; }

        /// <summary>Smallest value a number setting accepts. Anything from 0 up to this is raised to it.</summary>
        public int Min { get; }
        /// <summary>Largest value a number setting accepts.</summary>
        public int Max { get; }
    }

    /// <summary>
    /// Every world modifier Valheim has, taken from the game's own GlobalKeys enum
    /// (every member below NonServerOption, less Preset, which is the world
    /// creation screen's memory of which preset was picked, not a setting). The
    /// Plugin checks this table against the running game at startup and logs any
    /// key the game has that this table does not.
    ///
    /// Descriptions say what the game does with the key, read from where the game
    /// reads it, not from a wiki. Sections follow the in-game World Modifiers
    /// screen.
    /// </summary>
    internal static class Settings
    {
        public const int WorldDefault = -1;

        private const string KeepsWorld = " -1 keeps the world's own setting.";

        public static readonly IReadOnlyList<SettingSpec> All = new[]
        {
            // Combat
            Percent("playerdamage", "Combat", "PlayerDamage", "Damage players deal, as a percentage of normal: 100 is normal, 50 is half, 200 is double."),
            Percent("enemydamage", "Combat", "EnemyDamage", "Damage enemies deal, as a percentage of normal: 100 is normal, 50 is half, 200 is double."),
            Percent("enemyspeedsize", "Combat", "EnemySpeedSize", "Enemy speed and size, as a percentage of normal, from 25 to 300. Applies to creatures as they spawn; ones already in the world keep their size.", 25, 300),
            Percent("enemyleveluprate", "Combat", "EnemyLevelUpRate", "How often enemies spawn with extra stars, as a percentage of normal."),
            Flag("passivemobs", "Combat", "PassiveMobs", "On: creatures do not attack unless they are attacked first."),

            // Death penalty
            Flag("deathkeepequip", "Death", "DeathKeepEquip", "On: players keep the items they have equipped when they die. The rest goes to the tombstone."),
            Flag("deathkeepinventory", "Death", "DeathKeepInventory", "On: players keep their whole inventory when they die."),
            Flag("deathdeleteunequipped", "Death", "DeathDeleteUnequipped", "On: items a player has not equipped are destroyed when they die, instead of going to the tombstone."),
            Flag("deathdeleteitems", "Death", "DeathDeleteItems", "On: everything a player carries is destroyed when they die."),
            Flag("deathskillsreset", "Death", "DeathSkillsReset", "On: every skill resets to zero when a player dies."),
            Percent("skillreductionrate", "Death", "SkillReductionRate", "Skill lost on death, as a percentage of the normal loss. 0 means no skill loss."),

            // Resources
            Percent("resourcerate", "Resources", "ResourceRate", "Resources gathered from trees, rocks, ore and creatures, as a percentage of normal: 200 is double."),
            Flag("nopseudodrops", "Resources", "NoPseudoDrops", "On: rare creature drops (30% chance or less) are purely random. Off, the game smooths out long unlucky streaks."),

            // Raids
            Percent("eventrate", "Raids", "EventRate", "How rare raids are, as a percentage of normal, from 10 to 1000. Higher means FEWER raids, and the effect compounds because it stretches the time between raid checks AND lowers the chance at each: 200 gives roughly a quarter as many, 50 up to about four times as many. It cannot turn raids off.", 10),
            Flag("playerevents", "Raids", "PlayerEvents", "On: which raids can happen depends on each player's own progress, not the world's."),

            // Portals
            Flag("teleportall", "Portals", "TeleportAll", "On: every item can go through portals, ore and metal included."),
            Flag("nobossportals", "Portals", "NoBossPortals", "On: while a boss fight is on, portals and dungeon exits are blocked, so nobody can leave it."),
            Flag("noportals", "Portals", "NoPortals", "On: portals do not work at all."),

            // Building and crafting
            Flag("nobuildcost", "Building", "NoBuildCost", "On: building costs no materials."),
            Flag("nocraftcost", "Building", "NoCraftCost", "On: crafting costs no materials."),
            Flag("noworkbench", "Building", "NoWorkbench", "On: building does not need a workbench nearby."),
            Flag("allpiecesunlocked", "Building", "AllPiecesUnlocked", "On: every build piece is available without first finding its materials."),
            Flag("allrecipesunlocked", "Building", "AllRecipesUnlocked", "On: every crafting recipe is available without first finding its materials."),
            Flag("dungeonbuild", "Building", "DungeonBuild", "On: players can build inside dungeons."),
            Flag("nobuildingfall", "Building", "NoBuildingFall", "On: builds never break from lack of support."),
            Flag("noheavysnow", "Building", "NoHeavySnow", "On: heavy snow never weighs on builds, so builds in snowy places keep their full support."),
            Flag("allheavysnow", "Building", "AllHeavySnow", "On: every build carries heavy snow, which weakens its support, wherever it stands."),

            // Player rates
            Percent("staminarate", "Rates", "StaminaRate", "Stamina used by actions, as a percentage of normal: 50 is half."),
            Percent("movestaminarate", "Rates", "MoveStaminaRate", "Stamina used by running, swimming and jumping, as a percentage of normal."),
            Percent("staminaregenrate", "Rates", "StaminaRegenRate", "How fast stamina comes back, as a percentage of normal, from 10.", 10),
            Percent("eitrrate", "Rates", "EitrRate", "Eitr used by magic, as a percentage of normal."),
            Percent("adrenalinerate", "Rates", "AdrenalineRate", "Adrenaline gained, as a percentage of normal."),
            Percent("durabilityrate", "Rates", "DurabilityRate", "Durability lost by tools, weapons and armour, as a percentage of normal."),
            Percent("foodrate", "Rates", "FoodRate", "How fast food wears off, as a percentage of normal. Higher means food runs out SOONER: 50 makes food last twice as long."),
            Percent("skillgainrate", "Rates", "SkillGainRate", "How fast skills improve, as a percentage of normal: 200 is twice as fast."),
            Percent("carryweightrate", "Rates", "CarryWeightRate", "How much players can carry, as a percentage of normal, from 10: 200 is twice as much.", 10),

            // World
            Level("worldlevel", "World", "WorldLevel", "The world level, 0 to 10. Higher levels make enemies stronger and change what they drop."),
            Flag("worldlevellockedtools", "World", "WorldLevelLockedTools", "On: gathering needs a better tool as the world level rises."),
            Flag("fire", "World", "Fire", "On: fire spreads, to builds and to the land."),
            Flag("nomap", "World", "NoMap", "On: no map and no minimap."),
        };

        private static SettingSpec Flag(string key, string section, string name, string description) =>
            new SettingSpec(key, section, name, SettingKind.Flag,
                description + " WorldDefault keeps the world's own setting.");

        private static SettingSpec Percent(string key, string section, string name, string description, int min = 0, int max = 1000) =>
            new SettingSpec(key, section, name, SettingKind.Percent, description + KeepsWorld, min, max);

        private static SettingSpec Level(string key, string section, string name, string description) =>
            new SettingSpec(key, section, name, SettingKind.Level, description + KeepsWorld, 0, 10);

        /// <summary>
        /// The settings the running game actually has. A key a game update removed
        /// must not be applied: the game would not recognise it as a world modifier,
        /// so its save would keep it in the world's .db, where it would outlive this
        /// mod. (ZoneSystem.Save drops only keys it recognises as modifiers.)
        /// </summary>
        public static List<SettingSpec> Present(ICollection<string> gameKeys)
        {
            var present = new List<SettingSpec>();
            foreach (var spec in All)
                if (gameKeys.Contains(spec.Key)) present.Add(spec);
            return present;
        }
    }
}
