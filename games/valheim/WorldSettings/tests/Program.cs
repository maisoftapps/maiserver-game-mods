using System;
using System.Collections.Generic;
using System.Linq;
using MaiServer.Mods.Testing;
using MaiServer.Valheim.WorldSettings;

// Maps are key -> value, as the game holds them: "" for a flag.
static Dictionary<string, string> Keys(params string[] lines) => Reconciler.ParseLines(lines);

static Dictionary<string, KeyState?> Want(params (string Key, object Value)[] set)
{
    var wanted = Settings.All.ToDictionary(s => s.Key, s => (KeyState?)null);
    foreach (var (key, value) in set)
        wanted[key] = Reconciler.Wanted(Settings.All.Single(s => s.Key == key), value);
    return wanted;
}

static Plan Plan(Dictionary<string, KeyState?> wanted, Dictionary<string, string> world,
    Dictionary<string, string> live, params string[] touched) =>
    Reconciler.Plan(Settings.All, wanted, world, live, new HashSet<string>(touched));

// The world modifiers of Valheim l-1.0.15, read from its GlobalKeys enum: every
// member below NonServerOption, less Preset. When a game update adds one, the
// mod logs "not managed" at startup; add it to Settings.All and here together.
string[] gameKeys =
{
    "playerdamage", "enemydamage", "worldlevel", "eventrate", "resourcerate", "staminarate",
    "adrenalinerate", "eitrrate", "durabilityrate", "foodrate", "movestaminarate",
    "staminaregenrate", "skillgainrate", "skillreductionrate", "enemyspeedsize",
    "enemyleveluprate", "carryweightrate", "playerevents", "fire", "deathkeepequip",
    "deathdeleteitems", "deathdeleteunequipped", "deathskillsreset", "deathkeepinventory",
    "nobuildcost", "nocraftcost", "allpiecesunlocked", "noworkbench", "allrecipesunlocked",
    "worldlevellockedtools", "passivemobs", "nomap", "noportals", "nobossportals",
    "dungeonbuild", "teleportall", "nopseudodrops", "nobuildingfall", "noheavysnow",
    "allheavysnow",
};

return Check.Run(
    ("installing it changes nothing, even where live keys differ from the world", () =>
    {
        var plan = Plan(Want(), Keys("enemydamage 75", "nobuildcost"), Keys("enemydamage 50", "passivemobs"));
        Check.Equal(0, plan.Changes.Count);
        Check.Equal(0, plan.Touched.Count);
    }),

    ("a flag turned On is added and held", () =>
    {
        var plan = Plan(Want(("nobuildcost", Override.On)), Keys(), Keys());
        Check.Equal(1, plan.Changes.Count);
        Check.Equal("nobuildcost", plan.Changes[0].Line);
        Check.Equal("nobuildcost on", plan.Changes[0].Describe());
        Check.That(plan.Touched.Contains("nobuildcost"));
    }),

    ("a flag already in the wanted state is left alone but still held", () =>
    {
        var plan = Plan(Want(("nobuildcost", Override.On)), Keys(), Keys("nobuildcost"));
        Check.Equal(0, plan.Changes.Count);
        Check.That(plan.Touched.Contains("nobuildcost"));
    }),

    ("a flag turned Off removes a key the world has on", () =>
    {
        var plan = Plan(Want(("deathkeepequip", Override.Off)), Keys("deathkeepequip"), Keys("deathkeepequip"));
        Check.Equal(1, plan.Changes.Count);
        Check.That(!plan.Changes[0].Target.Present);
        Check.Equal("deathkeepequip off", plan.Changes[0].Describe());
    }),

    ("a percentage replaces the world's value", () =>
    {
        var plan = Plan(Want(("enemydamage", 50)), Keys("enemydamage 75"), Keys("enemydamage 75"));
        Check.Equal("enemydamage 50", plan.Changes.Single().Line);
    }),

    ("numbers compare as numbers: 75 and 75.0 are the same", () =>
    {
        var plan = Plan(Want(("enemydamage", 75)), Keys(), Keys("enemydamage 75.0"));
        Check.Equal(0, plan.Changes.Count);
    }),

    ("the game re-applying the world's keys at boot is overridden again", () =>
    {
        // ZoneSystem.SetStartingGlobalKeys wipes every modifier and re-adds the world's.
        var plan = Plan(Want(("resourcerate", 300)), Keys("resourcerate 500"), Keys("resourcerate 500"), "resourcerate");
        Check.Equal("resourcerate 300", plan.Changes.Single().Line);
    }),

    ("back to WorldDefault restores the world's value once", () =>
    {
        var plan = Plan(Want(), Keys("enemydamage 75"), Keys("enemydamage 50"), "enemydamage");
        var change = plan.Changes.Single();
        Check.Equal("enemydamage 75", change.Line);
        Check.That(change.RestoringWorld);
        Check.Equal("enemydamage back to the world's own setting (75)", change.Describe());
        Check.That(!plan.Touched.Contains("enemydamage"), "the key is let go after the restore");
    }),

    ("back to WorldDefault removes a flag the world does not have", () =>
    {
        var plan = Plan(Want(), Keys(), Keys("nobuildcost"), "nobuildcost");
        var change = plan.Changes.Single();
        Check.That(!change.Target.Present);
        Check.Equal("nobuildcost back to the world's own setting (off)", change.Describe());
    }),

    ("after the restore, a WorldDefault key is never touched again", () =>
    {
        // Something else sets it later: that is not ours to undo.
        var plan = Plan(Want(), Keys(), Keys("nobuildcost"));
        Check.Equal(0, plan.Changes.Count);
    }),

    ("config values map to wanted states", () =>
    {
        var flag = Settings.All.Single(s => s.Key == "nomap");
        var pct = Settings.All.Single(s => s.Key == "carryweightrate");
        var level = Settings.All.Single(s => s.Key == "worldlevel");
        Check.That(Reconciler.Wanted(flag, Override.WorldDefault) is null);
        Check.Equal(KeyState.Of(""), Reconciler.Wanted(flag, Override.On)!.Value);
        Check.Equal(KeyState.Absent, Reconciler.Wanted(flag, Override.Off)!.Value);
        Check.That(Reconciler.Wanted(pct, Settings.WorldDefault) is null);
        Check.That(Reconciler.Wanted(pct, -40) is null, "anything below 0 is WorldDefault");
        Check.Equal("10", Reconciler.Wanted(pct, 0)!.Value.Value);
        Check.Equal("1000", Reconciler.Wanted(pct, 5000)!.Value.Value);
        Check.Equal("0", Reconciler.Wanted(level, 0)!.Value.Value);
        Check.Equal("10", Reconciler.Wanted(level, 12)!.Value.Value);
        var raids = Settings.All.Single(s => s.Key == "eventrate");
        Check.Equal("10", Reconciler.Wanted(raids, 0)!.Value.Value);
        var size = Settings.All.Single(s => s.Key == "enemyspeedsize");
        Check.Equal("300", Reconciler.Wanted(size, 1000)!.Value.Value);
        Check.Equal("0", Reconciler.Wanted(Settings.All.Single(s => s.Key == "skillreductionrate"), 0)!.Value.Value);
    }),

    ("no setting's range lets a raid rate of 0 through", () =>
    {
        // 0 is not "raids off": the standalone-event path divides by it (review, 2026-09-25).
        foreach (var s in Settings.All.Where(s => s.Kind != SettingKind.Flag))
            Check.That(s.Min >= 0 && s.Max > s.Min, s.Name);
        Check.That(Settings.All.Single(s => s.Key == "eventrate").Min > 0);
    }),

    ("a key the running game lacks is never applied", () =>
    {
        // A key the game does not know as a modifier would be saved into the world's .db.
        var game = new HashSet<string>(gameKeys.Where(k => k != "fire"));
        var present = Settings.Present(game);
        Check.That(present.All(p => p.Key != "fire"));
        Check.Equal(gameKeys.Length - 1, present.Count);
        var plan = Reconciler.Plan(present, Want(("fire", Override.On)), Keys(), Keys(), new HashSet<string>());
        Check.Equal(0, plan.Changes.Count);
    }),

    ("something else reverting a key over and over gets it paused, once", () =>
    {
        var churn = new ChurnGuard();
        var t = TimeSpan.Zero;
        var paused = 0;
        for (var i = 0; i <= ChurnGuard.Limit + 3; i++, t += TimeSpan.FromSeconds(1))
            if (churn.Record("enemydamage", "enemydamage 50", t)) paused++;
        Check.Equal(1, paused);
        Check.That(churn.IsPaused("enemydamage", t));
        Check.That(!churn.IsPaused("enemydamage", t + ChurnGuard.Pause));
        Check.That(!churn.IsPaused("nobuildcost", t), "other keys carry on");
    }),

    ("changing a setting back and forth is never mistaken for a fight", () =>
    {
        var churn = new ChurnGuard();
        var t = TimeSpan.Zero;
        for (var i = 0; i < 20; i++, t += TimeSpan.FromSeconds(1))
            Check.That(!churn.Record("nobuildcost", i % 2 == 0 ? "nobuildcost" : "nobuildcost-off", t));
    }),

    ("re-applies spread over more than the window are not a fight", () =>
    {
        var churn = new ChurnGuard();
        var t = TimeSpan.Zero;
        for (var i = 0; i < 20; i++, t += TimeSpan.FromSeconds(20))
            Check.That(!churn.Record("enemydamage", "enemydamage 50", t));
    }),

    ("world key lines parse the way the game reads them", () =>
    {
        var parsed = Reconciler.ParseLines(new[] { "EnemyDamage 75", "nobuildcost", " ", "resourcerate  500 " });
        Check.Equal("75", parsed["enemydamage"]);
        Check.Equal("", parsed["nobuildcost"]);
        Check.Equal("500", parsed["resourcerate"]);
        Check.Equal(3, parsed.Count);
    }),

    ("the table is exactly the game's world modifiers", () =>
    {
        var ours = Settings.All.Select(s => s.Key).ToList();
        var missing = gameKeys.Except(ours).ToList();
        var extra = ours.Except(gameKeys).ToList();
        Check.That(missing.Count == 0, "missing: " + string.Join(", ", missing));
        Check.That(extra.Count == 0, "not in the game: " + string.Join(", ", extra));
        Check.Equal(ours.Count, ours.Distinct().Count());
    }),

    ("every setting has a unique name and says how to keep the world's value", () =>
    {
        var names = Settings.All.Select(s => s.Section + "." + s.Name).ToList();
        Check.Equal(names.Count, names.Distinct().Count());
        foreach (var s in Settings.All)
        {
            Check.Equal(s.Name.ToLowerInvariant(), s.Key);
            Check.That(s.Description.Contains("the world's own setting"), s.Name);
        }
    }),

    // ---- where a failure happened (shared Guard) --------------------------------

    ("a Mono stack reads as the innermost game calls, reflection left out", () =>
    {
        const string mono =
            "  at ZRoutedRpc.RouteRPC (ZRoutedRpc+RoutedRPCData data) [0x00012] in <abc>:0 \n" +
            "  at ZRoutedRpc.InvokeRoutedRPC (System.Int64 targetPeerID, ZDOID targetZDO, System.String methodName, System.Object[] parameters) [0x0008c] in <abc>:0 \n" +
            "  at ZoneSystem.SendGlobalKeys (System.Int64 peer) [0x00021] in <abc>:0 \n" +
            "  at (wrapper managed-to-native) System.Reflection.RuntimeMethodInfo.InternalInvoke(System.Reflection.RuntimeMethodInfo,object,object[],System.Exception&)\n" +
            "  at System.Reflection.RuntimeMethodInfo.Invoke (System.Object obj) [0x0006a] in <def>:0 ";
        Check.Equal("ZRoutedRpc.RouteRPC < ZRoutedRpc.InvokeRoutedRPC < ZoneSystem.SendGlobalKeys", MaiServer.Mods.Common.StackWhere.Of(mono));
    }),

    ("a .NET stack reads the same, and fewer frames when asked", () =>
    {
        const string net = "   at A.B.C(Int32 x) in /x.cs:line 3\n   at D.E() in /y.cs:line 9\n";
        Check.Equal("A.B.C < D.E", MaiServer.Mods.Common.StackWhere.Of(net));
        Check.Equal("A.B.C", MaiServer.Mods.Common.StackWhere.Of(net, 1));
    }),

    ("reflection frames are left out even when there is room for them", () =>
    {
        const string mono =
            "  at ZoneSystem.SendGlobalKeys (System.Int64 peer) [0x00021] in <abc>:0 \n" +
            "  at (wrapper managed-to-native) System.Reflection.RuntimeMethodInfo.InternalInvoke(System.Reflection.RuntimeMethodInfo,object,object[],System.Exception&)\n" +
            "  at System.Reflection.RuntimeMethodInfo.Invoke (System.Object obj) [0x0006a] in <def>:0 \n" +
            "  at MaiServer.Valheim.WorldSettings.Plugin.Apply () [0x00001] in <ghi>:0 ";
        Check.Equal("ZoneSystem.SendGlobalKeys < MaiServer.Valheim.WorldSettings.Plugin.Apply", MaiServer.Mods.Common.StackWhere.Of(mono));
    }),

    ("a game method another mod patched is still named", () =>
    {
        const string patched =
            "  at ServersideQoL.Processors.PortalProcessor.UpdateTeleportableItems () [0x00093] in <x>:0 \n" +
            "  at (wrapper dynamic-method) ZoneSystem.DMD<ZoneSystem::SendGlobalKeys>(ZoneSystem,long)\n";
        Check.Equal("ServersideQoL.Processors.PortalProcessor.UpdateTeleportableItems < ZoneSystem.SendGlobalKeys",
            MaiServer.Mods.Common.StackWhere.Of(patched));
    }),

    // ---- the churn guard's view of a change -------------------------------------

    ("removing a key has a churn token, where it has no line", () =>
    {
        var spec = Settings.All.Single(s => s.Key == "nobuildcost");
        var off = new KeyChange(spec, KeyState.Absent, restoringWorld: true);
        Check.Equal("-nobuildcost", off.ChurnToken);
        Check.Equal("nobuildcost back to the world's own setting (off)", off.Describe());
        var on = new KeyChange(spec, KeyState.Of(""), restoringWorld: false);
        Check.Equal("nobuildcost", on.ChurnToken);
        Check.Equal("nobuildcost", on.Line);
    }),

    ("switching a flag on and off is never mistaken for a fight", () =>
    {
        var spec = Settings.All.Single(s => s.Key == "nobuildcost");
        var on = new KeyChange(spec, KeyState.Of(""), restoringWorld: false).ChurnToken;
        var off = new KeyChange(spec, KeyState.Absent, restoringWorld: false).ChurnToken;
        var guard = new ChurnGuard();
        var t = TimeSpan.Zero;
        for (var i = 0; i < 12; i++)
        {
            t += TimeSpan.FromSeconds(1);
            Check.That(!guard.Record("nobuildcost", i % 2 == 0 ? on : off, t), $"toggle {i}");
        }
    }),

    ("a removal has no line, and says so rather than failing somewhere else", () =>
    {
        var spec = Settings.All.Single(s => s.Key == "nobuildcost");
        var off = new KeyChange(spec, KeyState.Absent, restoringWorld: true);
        try
        {
            _ = off.Line;
            Check.That(false, "Line should throw for a removal");
        }
        catch (InvalidOperationException e)
        {
            Check.That(e.Message.Contains("nobuildcost"), e.Message);
        }
    }),

    ("a patched generic method keeps its own angle brackets", () =>
    {
        const string patched = "  at (wrapper dynamic-method) ZNetView.DMD<ZNetView::Register<T>>(ZNetView,string)\r\n";
        Check.Equal("ZNetView.Register<T>", MaiServer.Mods.Common.StackWhere.Of(patched));
    }),

    ("something that keeps putting back a key held off is paused, like any other fight", () =>
    {
        var guard = new ChurnGuard();
        var t = TimeSpan.Zero;
        var paused = false;
        for (var i = 0; i < ChurnGuard.Limit + 1; i++)
        {
            t += TimeSpan.FromSeconds(1);
            paused |= guard.Record("nobuildcost", "-nobuildcost", t);
        }
        Check.That(paused);
    }),

    ("no stack, no location", () =>
    {
        Check.Equal("", MaiServer.Mods.Common.StackWhere.Of(null));
        Check.Equal("", MaiServer.Mods.Common.StackWhere.Of(""));
    })
);
