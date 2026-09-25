using System;
using System.Collections.Generic;
using System.Linq;
using MaiServer.Mods.Testing;
using MaiServer.Valheim.DeathRecall;

// A tiny world: Ann, her tombstones and beds, and a clock in minutes.
const long Ann = 42;
var home = new Vec3(0, 30, 0);
var bag = new Vec3(100, 31, -250);
var world = new FakeWorld();

static PlayerSnapshot Snap(string body = "b1", bool dead = false, int emoteId = 0, string emote = "", Vec3 pos = default) =>
    new PlayerSnapshot(Ann, "Ann", body, dead, emoteId, emote, pos);

static RecallRules On(Action<RecallRules>? tweak = null)
{
    var r = new RecallRules { Enabled = true };
    tweak?.Invoke(r);
    return r;
}

static TimeSpan Min(double m) => TimeSpan.FromMinutes(m);
static long W(double minutes) => TimeSpan.FromMinutes(minutes).Ticks;

List<RecallAction> Tick(Recall r, PlayerSnapshot s, double minutes, RecallRules? rules = null) =>
    r.Tick(new[] { s }, rules ?? On(), Min(minutes), world);

// Ann joins at home, dies at the bag (the game makes a tombstone there), respawns at home.
Recall Died()
{
    world.Reset();
    var r = new Recall();
    Tick(r, Snap(pos: bag), 0);
    Tick(r, Snap(dead: true, pos: bag), 1);
    world.Tombs.Add(new DeathSpot("t1", bag, W(1)));
    Tick(r, Snap(body: "b2", pos: home), 1.1);
    return r;
}

List<RecallAction> Emote(Recall r, int emoteId, string emote, double minutes, RecallRules? rules = null, string body = "b2") =>
    Tick(r, Snap(body: body, emoteId: emoteId, emote: emote, pos: new Vec3(900, 30, 900)), minutes, rules);
List<RecallAction> Cry(Recall r, int emoteId, double minutes, RecallRules? rules = null) => Emote(r, emoteId, "cry", minutes, rules);
List<RecallAction> Thumbs(Recall r, int emoteId, double minutes, RecallRules? rules = null, string body = "b2") => Emote(r, emoteId, "thumbsup", minutes, rules, body);

// Ann's character turns up beside a spot: the trip happened.
List<RecallAction> Arrive(Recall r, int emoteId, Vec3 at, double minutes, string body = "b2") =>
    Tick(r, Snap(body: body, emoteId: emoteId, emote: "", pos: new Vec3(at.X + 3, at.Y, at.Z + 2)), minutes);

static RecallAction TeleportIn(List<RecallAction> acts) => acts.Single(a => a.Kind == RecallActionKind.Teleport);

return Check.Run(
    // ---- back to the tombstone -------------------------------------------------

    ("crying sends the player to their tombstone, a little above it", () =>
    {
        var acts = Cry(Died(), 1, 2);
        var tp = TeleportIn(acts);
        Check.Equal(100f, tp.To.X);
        Check.Equal(31f + Recall.LandAbove, tp.To.Y);
        Check.Equal("sending Ann back to their tombstone, 100, -250", tp.Text);
        Check.That(acts.Any(a => a.Kind == RecallActionKind.Tell && a.Text == "Taking you back to your tombstone."));
    }),

    ("a tombstone from before the mod was watching still works, however old", () =>
    {
        world.Reset();
        world.Tombs.Add(new DeathSpot("old", bag, W(-60 * 24 * 30)));
        var r = new Recall();
        Tick(r, Snap(pos: home), 0);
        Check.Equal(100f, TeleportIn(Tick(r, Snap(emoteId: 1, emote: "cry"), 1)).To.X);
    }),

    ("several tombstones: newest first, then the next once it is emptied", () =>
    {
        var r = Died();
        world.Tombs.Add(new DeathSpot("t0", new Vec3(-300, 25, 40), W(-30)));
        Check.Equal(100f, TeleportIn(Cry(r, 1, 2)).To.X);
        Arrive(r, 1, bag, 2.02);
        world.Tombs.RemoveAll(t => t.Id == "t1");             // she empties it; the game removes it
        Check.Equal(-300f, TeleportIn(Cry(r, 2, 3)).To.X);
    }),

    ("with OncePerDeath on: each tombstone once, newest first, even without emptying", () =>
    {
        // The review's A -> B -> A case: every tombstone is remembered, not just the last.
        var once = On(x => x.OncePerDeath = true);
        var r = Died();
        world.Tombs.Add(new DeathSpot("t0", new Vec3(-300, 25, 40), W(-30)));
        Check.Equal(100f, TeleportIn(Cry(r, 1, 2, once)).To.X);
        Arrive(r, 1, bag, 2.02);
        Check.Equal(-300f, TeleportIn(Cry(r, 2, 3, once)).To.X);
        Arrive(r, 2, new Vec3(-300, 25.5f, 40), 3.02);
        var acts = Cry(r, 3, 4, once);
        Check.Equal("You have already been back to each of your tombstones.", acts.Single().Text);
    }),

    ("any number of trips by default", () =>
    {
        Check.That(!new RecallRules().OncePerDeath);
        var r = Died();
        Cry(r, 1, 2);
        Arrive(r, 1, bag, 2.02);
        Check.That(Cry(r, 2, 3).Any(a => a.Kind == RecallActionKind.Teleport));
    }),

    ("no tombstone and no death seen: says nothing (people cry for fun)", () =>
    {
        world.Reset();
        var r = new Recall();
        Tick(r, Snap(), 0);
        Check.Equal(0, Tick(r, Snap(emoteId: 1, emote: "cry"), 1).Count);
    }),

    ("a death with no tombstone: says why there is nowhere to go", () =>
    {
        var r = Died();
        world.Tombs.Clear();
        Check.That(Cry(r, 1, 2).Single().Text.StartsWith("No tombstone to go back to"));
    }),

    ("a tombstone is picked newest first, ties broken the same way every time", () =>
    {
        var a = new DeathSpot("a", bag, 5);
        var b = new DeathSpot("b", home, 5);
        var c = new DeathSpot("c", home, 3);
        Check.Equal("b", Recall.PickTombstone(new[] { a, b, c }, new HashSet<string>(), false)!.Id);
        Check.Equal("b", Recall.PickTombstone(new[] { c, b, a }, new HashSet<string>(), false)!.Id);
        Check.Equal("a", Recall.PickTombstone(new[] { a, b, c }, new HashSet<string> { "b" }, true)!.Id);
        Check.That(Recall.PickTombstone(new[] { a }, new HashSet<string> { "a" }, true) is null);
    }),

    // ---- home ------------------------------------------------------------------

    ("thumbs up after a respawn goes to where the game respawned them", () =>
    {
        world.Reset();
        world.Beds.Add(new BedSpot("bedA", new Vec3(1, 30, 1)));
        world.Beds.Add(new BedSpot("bedB", new Vec3(700, 30, 700)));
        var r = new Recall();
        Tick(r, Snap(pos: bag), 0);
        Tick(r, Snap(dead: true, pos: bag), 1);
        Tick(r, Snap(body: "b2", pos: home), 1.1);             // the game respawns her at bedA
        var tp = TeleportIn(Thumbs(r, 1, 2));
        Check.Equal(0f, tp.To.X);
        Check.That(tp.Text.Contains("where they last respawned"));
    }),

    ("thumbs up with one bed and no respawn seen goes to the bed, on top of it", () =>
    {
        world.Reset();
        world.Beds.Add(new BedSpot("bedA", new Vec3(5, 30, 5)));
        var r = new Recall();
        Tick(r, Snap(pos: bag), 0);
        var tp = TeleportIn(Tick(r, Snap(emoteId: 1, emote: "thumbsup", pos: bag), 1));
        Check.Equal(5f, tp.To.X);
        Check.Equal(30f + Recall.LandAbove, tp.To.Y);        // the bed's spawn spot, as the game respawns
    }),

    ("thumbs up with no bed goes to the world's start", () =>
    {
        world.Reset();
        world.Start = new Vec3(10, 32, -8);
        var r = new Recall();
        Tick(r, Snap(pos: bag), 0);
        var tp = TeleportIn(Tick(r, Snap(emoteId: 1, emote: "thumbsup", pos: bag), 1));
        Check.Equal(10f, tp.To.X);
        Check.Equal(32f + Recall.LandAboveStart, tp.To.Y);
        Check.That(tp.Text.Contains("the world's starting point"));
    }),

    ("several beds and nothing to go on: asks for a respawn rather than guess", () =>
    {
        world.Reset();
        world.Beds.Add(new BedSpot("bedA", new Vec3(5, 30, 5)));
        world.Beds.Add(new BedSpot("bedB", new Vec3(700, 30, 700)));
        var r = new Recall();
        Tick(r, Snap(pos: bag), 0);
        var acts = Tick(r, Snap(emoteId: 1, emote: "thumbsup", pos: bag), 1);
        Check.That(acts.Single().Text.StartsWith("You have claimed beds in more than one place"));
    }),

    ("a bed claimed after the last look is newer than an older respawn", () =>
    {
        var r = Died();                                        // respawn evidence at minute 1.1
        world.Beds.Add(new BedSpot("bedA", new Vec3(5, 30, 5)));
        Thumbs(r, 1, 2);                                       // first look: bedA already there
        Arrive(r, 1, home.Up(Recall.LandAbove), 2.02);
        world.Beds.Add(new BedSpot("bedB", new Vec3(700, 30, 700))); // claims a new bed
        var tp = TeleportIn(Thumbs(r, 2, 3));
        Check.Equal(700f, tp.To.X);
    }),

    ("a respawn after claiming a bed wins again", () =>
    {
        var r = Died();
        world.Beds.Add(new BedSpot("bedA", new Vec3(5, 30, 5)));
        Thumbs(r, 1, 2);
        Arrive(r, 1, home.Up(Recall.LandAbove), 2.02);
        world.Beds.Add(new BedSpot("bedB", new Vec3(700, 30, 700)));
        Thumbs(r, 2, 3);
        Arrive(r, 2, new Vec3(700, 31, 700), 3.02);
        Tick(r, Snap(body: "b2", emoteId: 2, dead: true, pos: new Vec3(700, 31, 700)), 4);
        Tick(r, Snap(body: "b3", pos: new Vec3(702, 30, 701)), 4.2); // the game respawns her at bedB
        var tp = TeleportIn(Thumbs(r, 1, 5, body: "b3"));
        Check.Equal(702f, tp.To.X);
    }),

    ("respawned at bed A, then claims bed B: home is B (the review's probe A)", () =>
    {
        world.Reset();
        world.Beds.Add(new BedSpot("bedA", new Vec3(1, 30, 1)));
        var r = new Recall();
        Tick(r, Snap(pos: bag), 0);                            // server just restarted; she joins
        Tick(r, Snap(dead: true, pos: bag), 1);
        Tick(r, Snap(body: "b2", pos: home), 1.1);             // respawns at A
        world.Beds.Add(new BedSpot("bedB", new Vec3(700, 30, 700))); // claims B at a new base
        Check.Equal(700f, TeleportIn(Thumbs(r, 1, 2)).To.X);  // her very first thumbs up
    }),

    ("claims B, then C, then dies and respawns at C: home is C (the review's probe B)", () =>
    {
        world.Reset();
        world.Beds.Add(new BedSpot("bedA", new Vec3(1, 30, 1)));
        var r = new Recall();
        Tick(r, Snap(pos: bag), 0);
        world.Beds.Add(new BedSpot("bedB", new Vec3(700, 30, 700)));
        world.Beds.Add(new BedSpot("bedC", new Vec3(-700, 30, -700)));
        Tick(r, Snap(dead: true, pos: bag), 1);
        Tick(r, Snap(body: "b2", pos: new Vec3(-700, 30, -700)), 1.1); // the game respawns her at C
        Check.Equal(-700f, TeleportIn(Thumbs(r, 1, 2)).To.X);
    }),

    ("two beds claimed since the last look: asks rather than guess", () =>
    {
        world.Reset();
        var r = new Recall();
        Tick(r, Snap(pos: bag), 0);
        world.Beds.Add(new BedSpot("bedB", new Vec3(700, 30, 700)));
        world.Beds.Add(new BedSpot("bedC", new Vec3(-700, 30, -700)));
        Check.That(Thumbs(r, 1, 1, body: "b1").Single().Text.StartsWith("You have claimed beds in more than one place"));
    }),

    ("the bed they respawned at is gone: home is the world's start, as in the game", () =>
    {
        world.Reset();
        world.Start = new Vec3(10, 32, -8);
        world.Beds.Add(new BedSpot("bedA", new Vec3(1, 30, 1)));
        var r = new Recall();
        Tick(r, Snap(pos: bag), 0);
        Tick(r, Snap(dead: true, pos: bag), 1);
        Tick(r, Snap(body: "b2", pos: home), 1.1);             // respawned at A
        world.Beds.Clear();                                    // A is broken
        Check.Equal(10f, TeleportIn(Thumbs(r, 1, 2)).To.X);
    }),

    ("a failed lookup says try again, and does not lose track of beds", () =>
    {
        world.Reset();
        world.Beds.Add(new BedSpot("bedA", new Vec3(1, 30, 1)));
        var r = new Recall();
        Tick(r, Snap(pos: bag), 0);
        Tick(r, Snap(dead: true, pos: bag), 1);
        Tick(r, Snap(body: "b2", pos: home), 1.1);
        world.Fail = true;
        Check.That(Thumbs(r, 1, 2).Single().Text.StartsWith("Could not look that up"));
        Check.That(Cry(r, 2, 2.01).Single().Text.StartsWith("Could not look that up"));
        world.Fail = false;
        Check.Equal(0f, TeleportIn(Thumbs(r, 3, 3)).To.X);    // still the respawn, not a "new" bed A
    }),

    ("the cooldown is per trip: a cry that found nothing does not swallow a thumbs up", () =>
    {
        var r = Died();
        world.Tombs.Clear();
        Cry(r, 1, 2);
        Check.That(Thumbs(r, 2, 2.01).Any(a => a.Kind == RecallActionKind.Teleport));
    }),

    ("a reconnect is not a respawn", () =>
    {
        world.Reset();
        world.Start = new Vec3(10, 32, -8);
        var r = new Recall();
        Tick(r, Snap(pos: bag), 0);
        Tick(r, Snap(body: "b9", pos: new Vec3(400, 30, 400)), 1); // logged back in somewhere
        var tp = TeleportIn(Tick(r, Snap(body: "b9", emoteId: 1, emote: "thumbsup"), 2));
        Check.Equal(10f, tp.To.X);
    }),

    ("home works any time, as often as they like", () =>
    {
        var r = Died();
        for (var i = 1; i <= 3; i++)
        {
            Check.That(Thumbs(r, i, 2 + i).Any(a => a.Kind == RecallActionKind.Teleport), $"trip {i}");
            Arrive(r, i, home.Up(Recall.LandAbove), 2 + i + 0.02);
        }
    }),

    ("home arriving is logged; it does not use up a tombstone", () =>
    {
        var once = On(x => x.OncePerDeath = true);
        var r = Died();
        Thumbs(r, 1, 2, once);
        var arrived = Arrive(r, 1, home.Up(Recall.LandAbove), 2.02);
        Check.That(arrived.Single(a => a.Kind == RecallActionKind.Arrived).Text.StartsWith("Ann is home"));
        Check.That(Cry(r, 2, 3, once).Any(a => a.Kind == RecallActionKind.Teleport));
    }),

    ("each trip can be switched off on its own", () =>
    {
        var r = Died();
        Check.Equal(0, Thumbs(r, 1, 2, On(x => x.HomeTrigger = "")).Count);
        Check.Equal(0, Cry(r, 2, 3, On(x => x.Trigger = "")).Count);
    }),

    ("the same emote for both: the tombstone wins", () =>
    {
        var r = Died();
        var tp = TeleportIn(Cry(r, 1, 2, On(x => x.HomeTrigger = "cry")));
        Check.Equal(100f, tp.To.X);
    }),

    // ---- the world lookup is expensive: only when needed, never spammed ----------

    ("no world lookup when off, blocked, or for another emote", () =>
    {
        var r = Died();
        world.Scans = 0;
        Cry(r, 1, 2, new RecallRules());
        Emote(r, 2, "wave", 2.1);
        var acts = Cry(r, 3, 2.2, On(x => x.BlockedBecause = "Portals are switched off on this world, so this is too."));
        Check.Equal("Portals are switched off on this world, so this is too.", acts.Single().Text);
        Check.Equal(0, world.Scans);
    }),

    ("a player spamming the emote gets one lookup every few seconds", () =>
    {
        var r = Died();
        world.Tombs.Clear();                                   // nothing to find, so nothing is pending
        world.Scans = 0;
        for (var i = 1; i <= 20; i++) Cry(r, i, 2 + i * 0.05 / 60);     // 20 cries in a second
        Check.Equal(1, world.Scans);
        Cry(r, 21, 2 + (Recall.LookupCooldown + TimeSpan.FromSeconds(1)).TotalMinutes);
        Check.Equal(2, world.Scans);
    }),

    // ---- the trip itself ---------------------------------------------------------

    ("off by default: nothing happens, and nothing is said", () =>
    {
        Check.Equal(0, Cry(Died(), 1, 2, new RecallRules()).Count);
        Check.Equal(0, Thumbs(Died(), 1, 2, new RecallRules()).Count);
    }),

    ("a trip counts once the player is seen to arrive, and is logged then", () =>
    {
        var r = Died();
        Cry(r, 1, 2);
        var acts = Arrive(r, 1, bag, 2.02);
        Check.Equal("Ann is back at their tombstone, 100, -250", acts.Single(a => a.Kind == RecallActionKind.Arrived).Text);
    }),

    ("a teleport the player's game refused gives the trip back, and says so", () =>
    {
        // Player.TeleportTo refuses silently for 2 s after a spawn or a portal.
        var r = Died();
        Cry(r, 1, 2);
        var late = 2 + (Recall.ArriveTimeout + TimeSpan.FromSeconds(1)).TotalMinutes;
        var acts = Emote(r, 1, "cry", late);
        Check.That(acts.Any(a => a.Kind == RecallActionKind.Tell && a.Text.StartsWith("That did not work")));
        Check.That(Cry(r, 2, late + 0.1).Any(a => a.Kind == RecallActionKind.Teleport), "the trip is still theirs");
    }),

    ("while a trip is on its way, another emote does nothing", () =>
    {
        var r = Died();
        Cry(r, 1, 2);
        Check.Equal(0, Thumbs(r, 2, 2.05).Count);
    }),

    ("dying while a trip is on its way drops it quietly", () =>
    {
        var r = Died();
        Cry(r, 1, 2);
        var acts = Tick(r, Snap(body: "b2", emoteId: 1, emote: "cry", dead: true, pos: home), 2.05);
        Check.That(acts.All(a => a.Kind == RecallActionKind.Log), "only the death is logged");
    }),

    ("a new body while a trip is on its way gives the trip back, and says so", () =>
    {
        var r = Died();
        Cry(r, 1, 2);
        Check.That(Tick(r, Snap(body: "b7", pos: home), 2.05).Any(a => a.Kind == RecallActionKind.Tell && a.Text.StartsWith("That did not work")));
    }),

    ("arriving on the map but far above or below does not count", () =>
    {
        var r = Died();
        Cry(r, 1, 2);
        var acts = Tick(r, Snap(body: "b2", emoteId: 1, pos: new Vec3(bag.X, bag.Y + 40, bag.Z)), 2.02);
        Check.That(acts.All(a => a.Kind != RecallActionKind.Arrived));
    }),

    ("a stopped emote (id moved, name empty) never triggers", () =>
    {
        Check.Equal(0, Tick(Died(), Snap(body: "b2", emoteId: 2, emote: ""), 2).Count);
    }),

    ("one emote is one trip: the same emote seen again after arriving does nothing", () =>
    {
        var r = Died();
        Cry(r, 1, 2);
        Arrive(r, 1, bag, 2.02);
        Check.Equal(0, Tick(r, Snap(body: "b2", emoteId: 1, emote: "cry"), 2.1).Count);
    }),

    ("an emote made before the mod first saw the player never fires", () =>
    {
        world.Reset();
        world.Tombs.Add(new DeathSpot("t", bag, W(0)));
        Check.Equal(0, Tick(new Recall(), Snap(emoteId: 7, emote: "cry"), 0).Count);
    }),

    ("a player first seen already dead counts as a death", () =>
    {
        world.Reset();
        var r = new Recall();
        Tick(r, Snap(dead: true, pos: bag), 0);
        Tick(r, Snap(body: "b2", pos: home), 0.2);
        Check.That(Cry(r, 1, 1).Single().Text.StartsWith("No tombstone"));
    }),

    ("a body first seen already dead is recorded quietly, once", () =>
    {
        world.Reset();
        var r = new Recall();
        Tick(r, Snap(pos: home), 0);
        var acts = Tick(r, Snap(body: "b2", dead: true, pos: bag), 1);
        Check.Equal(0, acts.Count);
        Check.Equal(0, Tick(r, Snap(body: "b2", dead: true, pos: bag), 1.01).Count);
        world.Tombs.Clear();
        Tick(r, Snap(body: "b3", pos: home), 1.2);
        Check.That(Tick(r, Snap(body: "b3", emoteId: 1, emote: "cry"), 2).Single().Text.StartsWith("No tombstone"));
    }),

    ("players are tracked apart", () =>
    {
        var r = Died();
        r.Tick(new[] { new PlayerSnapshot(7, "Bob", "x1", false, 0, "", home) }, On(), Min(2), world);
        var acts = r.Tick(new[] { new PlayerSnapshot(7, "Bob", "x1", false, 1, "cry", home) }, On(), Min(3), world);
        Check.Equal(0, acts.Count);
    })
);

/// <summary>A world with tombstones and beds all owned by Ann, counting its scans.</summary>
sealed class FakeWorld : IWorldLookup
{
    public List<DeathSpot> Tombs { get; } = new List<DeathSpot>();
    public List<BedSpot> Beds { get; } = new List<BedSpot>();
    public Vec3? Start { get; set; }
    public int Scans { get; set; }
    /// <summary>The next lookups fail, as a real scan can.</summary>
    public bool Fail { get; set; }

    public void Reset()
    {
        Tombs.Clear();
        Beds.Clear();
        Start = null;
        Scans = 0;
        Fail = false;
    }

    public IReadOnlyList<DeathSpot>? TombstonesOf(long playerId)
    {
        Scans++;
        if (Fail) return null;
        return playerId == 42 ? Tombs.ToList() : new List<DeathSpot>();
    }

    public IReadOnlyList<BedSpot>? BedsOf(long playerId)
    {
        Scans++;
        if (Fail) return null;
        return playerId == 42 ? Beds.ToList() : new List<BedSpot>();
    }

    public Vec3? WorldStart => Start;
}
