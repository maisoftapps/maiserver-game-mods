using System;
using System.Collections.Generic;
using System.Linq;
using MaiServer.Mods.Testing;
using MaiServer.Valheim.DeathRecall;

// A tiny world: Ann, her tombstones and beds, and a clock in minutes.
const long Ann = 42;
var home = new Vec3(0, 30, 0);
var bag = new Vec3(100, 31, -250);
// Where the Thumbs and Cry helpers below emote from: a long way from home.
var far = new Vec3(900, 30, 900);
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
List<RecallAction> ThumbsAt(Recall r, int emoteId, Vec3 at, double minutes, RecallRules? rules = null, string body = "b2") =>
    Tick(r, Snap(body: body, emoteId: emoteId, emote: "thumbsup", pos: at), minutes, rules);
// Home, and arrived: the way back is only remembered once they are really there.
Recall WentHome(int emoteId = 1, double minutes = 2)
{
    var r = Died();
    Thumbs(r, emoteId, minutes);
    Arrive(r, emoteId, home.Up(Recall.LandAbove), minutes + 0.02);
    return r;
}

// Ann's character turns up beside a spot: the trip happened.
List<RecallAction> Arrive(Recall r, int emoteId, Vec3 at, double minutes, string body = "b2") =>
    Tick(r, Snap(body: body, emoteId: emoteId, emote: "", pos: new Vec3(at.X + 3, at.Y, at.Z + 2)), minutes);

static RecallAction TeleportIn(List<RecallAction> acts) => acts.Single(a => a.Kind == RecallActionKind.Teleport);

// At the spawn point with no way back: told so, and sent nowhere.
static void NotBack(List<RecallAction> acts)
{
    Check.That(!acts.Any(a => a.Kind == RecallActionKind.Teleport), "no trip: " + string.Join(" | ", acts.Select(a => a.Text)));
    Check.Equal("You're already home.", acts.Single(a => a.Kind == RecallActionKind.Tell).Text);
}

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

    // ---- the way back ----------------------------------------------------------

    ("the trip home says the same emote brings them back, and for how long if the owner set a limit", () =>
    {
        var tell = Thumbs(Died(), 1, 2).Single(a => a.Kind == RecallActionKind.Tell);
        Check.Equal("Taking you home. Use the same emote here to go back.", tell.Text);
        var limited = Thumbs(Died(), 1, 2, On(x => x.WayBackFor = Min(15))).Single(a => a.Kind == RecallActionKind.Tell);
        Check.Equal("Taking you home. Use the same emote here within 15 minutes to go back.", limited.Text);
        Check.Equal("Taking you home. Use the same emote here within 1 minute to go back.", Recall.HomeTell(Min(1)));
        Check.Equal("Taking you home. Use the same emote here within 3 hours to go back.", Recall.HomeTell(Min(180)));
        Check.Equal("Taking you home. Use the same emote here within 7 days to go back.", Recall.HomeTell(Min(10080)));
    }),

    ("thumbs up at home after a trip home goes back to where they set off from", () =>
    {
        var r = WentHome();
        var tp = TeleportIn(ThumbsAt(r, 2, home.Up(Recall.LandAbove), 3));
        Check.Equal(900f, tp.To.X);
        Check.Equal(900f, tp.To.Z);
        Check.Equal(30f + Recall.LandAbove, tp.To.Y);
        Check.That(tp.Text.Contains("back to where they were"), tp.Text);
    }),

    ("anywhere on home ground counts, not just the spot they landed on", () =>
    {
        var r = WentHome();
        var onTheWall = new Vec3(home.X + 70, home.Y, home.Z + 60);   // 92 m out: a large fort
        Check.Equal(900f, TeleportIn(ThumbsAt(r, 2, onTheWall, 3)).To.X);
    }),

    ("past the home grounds it is a trip home again, and the way back moves with them", () =>
    {
        var r = WentHome();
        var away = new Vec3(500, 30, 500);
        Check.Equal(0f, TeleportIn(ThumbsAt(r, 2, away, 3)).To.X);     // home, not back
        Arrive(r, 2, home.Up(Recall.LandAbove), 3.02);
        Check.Equal(500f, TeleportIn(ThumbsAt(r, 3, home, 4)).To.X);   // back to the newer spot
    }),

    ("how far home reaches is a setting", () =>
    {
        var justOutside = new Vec3(home.X + 150, home.Y, home.Z);
        Check.Equal(0f, TeleportIn(ThumbsAt(WentHome(), 2, justOutside, 3)).To.X);
        var wider = On(x => x.HomeRange = 200);
        Check.Equal(900f, TeleportIn(ThumbsAt(WentHome(), 2, justOutside, 3, wider)).To.X);
    }),

    ("the way back is used once: home again, the emote is a trip home, not back", () =>
    {
        var r = WentHome();
        ThumbsAt(r, 2, home, 3);
        Arrive(r, 2, far.Up(Recall.LandAbove), 3.02);
        Tick(r, Snap(body: "b2", emoteId: 2, pos: home), 3.5);  // walks home the long way
        NotBack(ThumbsAt(r, 3, home, 4));
    }),

    ("home ground reaches exactly HomeRange, and no further", () =>
    {
        var landed = home.Up(Recall.LandAbove);
        var edge = new Vec3(landed.X + 100, landed.Y, landed.Z);
        Check.Equal(900f, TeleportIn(ThumbsAt(WentHome(), 2, edge, 3)).To.X);
        var past = new Vec3(landed.X + 100.5f, landed.Y, landed.Z);
        Check.Equal(0f, TeleportIn(ThumbsAt(WentHome(), 2, past, 3)).To.X);
    }),

    ("a trip home from inside home ground still leaves a way back, and promises it", () =>
    {
        // Darryl's case, 2026-09-25: a tombstone 67 m from the bed, inside the fort.
        var r = Died();
        var acrossTheBase = new Vec3(31, 30, -59);
        var acts = ThumbsAt(r, 1, acrossTheBase, 2);
        Check.That(acts.Single(a => a.Kind == RecallActionKind.Tell).Text.Contains("to go back"), "promised");
        Arrive(r, 1, home.Up(Recall.LandAbove), 2.02);
        var tp = TeleportIn(ThumbsAt(r, 2, home, 3));
        Check.Equal(31f, tp.To.X);
        Check.Equal(-59f, tp.To.Z);
        // Back there, still inside home ground: the next thumbs up goes home again.
        Arrive(r, 2, acrossTheBase.Up(Recall.LandAbove), 3.02);
        Check.That(TeleportIn(ThumbsAt(r, 3, acrossTheBase, 4)).Text.Contains("home to"), "the toggle");
    }),

    ("a few steps from the bed is a journey too; standing at it is not a trip at all", () =>
    {
        var r = Died();
        var steps = new Vec3(12, 30, 0);
        Check.That(ThumbsAt(r, 1, steps, 2).Single(a => a.Kind == RecallActionKind.Tell).Text.Contains("to go back"), "promised");
        Arrive(r, 1, home.Up(Recall.LandAbove), 2.02);
        Check.Equal(12f, TeleportIn(ThumbsAt(r, 2, home, 3)).To.X);
        var at = Died();
        var acts = ThumbsAt(at, 1, new Vec3(Recall.ArrivedWithin - 1, 30, 0), 2);
        Check.Equal("You're already home.", acts.Single(a => a.Kind == RecallActionKind.Tell).Text);
        Check.That(!acts.Any(a => a.Kind == RecallActionKind.Teleport), "no trip");
    }),

    ("standing at (or near) the spot the way back goes to, the emote means home, never a trip onto your feet", () =>
    {
        // The review's case: home from inside the base, then walk (or cry) back there.
        var r = Died();
        var spot = new Vec3(31, 30, -59);
        ThumbsAt(r, 1, spot, 2);
        Arrive(r, 1, home.Up(Recall.LandAbove), 2.02);
        Tick(r, Snap(body: "b2", emoteId: 1, pos: spot), 2.5);               // walks back
        var tp = TeleportIn(ThumbsAt(r, 2, spot, 3));
        Check.That(tp.Text.Contains("home to"), tp.Text);
        Check.Equal(0f, tp.To.X);
        // A few metres off it, still nearer the spot than home: home too.
        var r2 = Died();
        ThumbsAt(r2, 1, spot, 2);
        Arrive(r2, 1, home.Up(Recall.LandAbove), 2.02);
        Check.That(TeleportIn(ThumbsAt(r2, 2, new Vec3(25, 30, -50), 3)).Text.Contains("home to"), "near the spot");
        // Nearer home than the spot: back.
        Check.Equal(31f, TeleportIn(ThumbsAt(r2, 3, new Vec3(10, 30, -20), 4)).To.X);
    }),

    ("with a limit set, a way back lasts that long from arriving home", () =>
    {
        var fifteen = On(x => x.WayBackFor = Min(15));
        var r = WentHome(1, 2);                                              // home at 2.02
        Check.Equal(900f, TeleportIn(ThumbsAt(r, 2, home, 2.02 + 14.99, fifteen)).To.X);
        var stale = WentHome(1, 2);
        NotBack(ThumbsAt(stale, 2, home, 2.02 + 15.01, fifteen));
    }),

    ("with no limit (the default), a way back lasts until it is used", () =>
    {
        var r = WentHome(1, 2);
        Check.Equal(900f, TeleportIn(ThumbsAt(r, 2, home, 60 * 24 * 30)).To.X);   // a month later
        Arrive(r, 2, far.Up(Recall.LandAbove), 60 * 24 * 30 + 0.02);
        // Used: the next one from home ground is home... from far away, it is a trip home.
        Check.That(TeleportIn(Thumbs(r, 3, 60 * 24 * 30 + 1)).Text.Contains("home to"), "home again");
    }),

    ("a logout and login keep the way back", () =>
    {
        var r = WentHome(1, 2);
        Tick(r, Snap(body: "b3", pos: home), 5);                             // back in: a new body, not a death
        Check.Equal(900f, TeleportIn(ThumbsAt(r, 1, home, 6, body: "b3")).To.X);
    }),

    ("a restart keeps the way back: saved, then restored before the player is seen again", () =>
    {
        var r = WentHome(1, 2);
        Check.That(r.WayBacksChanged, "armed: due to be saved");
        var kept = r.WayBacks();
        r.Saved();
        Check.That(!r.WayBacksChanged, "saved");
        Check.Equal(1, kept.Count);
        Check.Equal(900f, kept[0].To.X);
        Check.Equal(home.Up(Recall.LandAbove).Y, kept[0].Landed.Y);

        // The server comes back: a new Recall, its clock starting from zero again.
        var after = new Recall(new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc));
        after.Restore(kept);
        Check.That(!after.WayBacksChanged, "restoring is not a change");
        // First sight: baselines only. An emote their game was already showing is
        // not a new one, restored way back or not.
        Check.That(!Tick(after, Snap(body: "b9", emoteId: 7, emote: "thumbsup", pos: home), 0).Any(), "nothing on first sight");
        Check.Equal(900f, TeleportIn(ThumbsAt(after, 8, home, 1, body: "b9")).To.X);
    }),

    ("a limit counts wall time across a restart", () =>
    {
        var epoch = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var r = WentHome(1, 2);                                              // armed at epoch + 2.02 min
        var kept = r.WayBacks();
        Check.Equal(epoch + Min(2.02), kept[0].ArmedUtc);
        var fifteen = On(x => x.WayBackFor = Min(15));
        // Back up 10 minutes after it was armed: still fresh.
        var soon = new Recall(epoch + Min(12.02));
        soon.Restore(kept);
        Tick(soon, Snap(body: "b9", pos: home), 0, fifteen);
        Check.Equal(900f, TeleportIn(ThumbsAt(soon, 1, home, 4.9, fifteen, body: "b9")).To.X);
        // Back up 20 minutes after: gone, and the file is due for it.
        var late = new Recall(epoch + Min(22.02));
        late.Restore(kept);
        Tick(late, Snap(body: "b9", pos: home), 0, fifteen);
        // Not back (the new server does not know where home is yet, which is its own answer).
        Check.That(!ThumbsAt(late, 1, home, 0.1, fifteen, body: "b9").Any(x => x.Kind == RecallActionKind.Teleport && x.To.X == 900f), "not back");
        Check.That(late.WayBacksChanged, "cleared: due to be saved");
        Check.Equal(0, late.WayBacks().Count);
    }),

    ("a restored way back is cleared if the player is first seen dead", () =>
    {
        var kept = WentHome(1, 2).WayBacks();
        var after = new Recall();
        after.Restore(kept);
        Tick(after, Snap(body: "b9", dead: true, pos: bag), 0);
        Check.That(after.WayBacksChanged && after.WayBacks().Count == 0, "cleared, and due to be saved");
        Tick(after, Snap(body: "b10", pos: home), 0.1);                      // respawns at home
        Check.That(!ThumbsAt(after, 1, home, 1, body: "b10").Any(x => x.Kind == RecallActionKind.Teleport && x.To.X == 900f), "not back");
    }),

    ("past a limit a way back is gone for good: lifting the limit later does not bring it back", () =>
    {
        var r = WentHome(1, 2);
        r.Saved();
        Tick(r, Snap(body: "b2", emoteId: 1, pos: far), 20, On(x => x.WayBackFor = Min(15)));   // just ticking, away from home
        Check.That(r.WayBacksChanged && r.WayBacks().Count == 0, "expired while away, and due to be saved");
        NotBack(ThumbsAt(r, 2, home, 21));                                   // no limit now
    }),

    ("a death, a tombstone trip and using it each clear it, and each is due to be saved", () =>
    {
        var r = WentHome(1, 2);
        r.Saved();
        Tick(r, Snap(body: "b2", dead: true, pos: home), 3);
        Check.That(r.WayBacksChanged && r.WayBacks().Count == 0, "death");

        var t = WentHome(1, 2);
        t.Saved();
        TeleportIn(Cry(t, 2, 3));
        Arrive(t, 2, bag.Up(Recall.LandAbove), 3.02);
        Check.That(t.WayBacksChanged && t.WayBacks().Count == 0, "tombstone");

        var u = WentHome(1, 2);
        u.Saved();
        TeleportIn(ThumbsAt(u, 2, home, 3));
        Check.That(!u.WayBacksChanged, "not until they arrive");
        Arrive(u, 2, far.Up(Recall.LandAbove), 3.02);
        Check.That(u.WayBacksChanged && u.WayBacks().Count == 0, "used");
    }),

    ("the file: this world's ways back round-trip exactly; other worlds and comments are kept", () =>
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dr-wb-" + Guid.NewGuid().ToString("N"));
        try
        {
            var f = new WayBackFile(root);
            Check.Equal(0, f.Load(5).Count);
            var armed = new DateTime(2026, 9, 26, 1, 2, 3, DateTimeKind.Utc).AddTicks(4567);
            var a = new WayBack(42, new Vec3(-422.123456f, 31.5f, -1857.9f), new Vec3(0.1f, 30.5f, -0.2f), armed);
            f.Save(5, new[] { a });
            f.Save(6, new[] { new WayBack(7, new Vec3(1, 2, 3), new Vec3(4, 5, 6), armed) });
            var back = f.Load(5).Single();
            Check.Equal(42L, back.PlayerId);
            Check.Equal(-422.123456f, back.To.X);
            Check.Equal(-1857.9f, back.To.Z);
            Check.Equal(0.1f, back.Landed.X);
            Check.Equal(armed, back.ArmedUtc);
            Check.Equal(7L, f.Load(6).Single().PlayerId);
            // This world's are replaced whole: an empty list clears them, the other world stays.
            System.IO.File.AppendAllText(f.Location, "not a line\n");
            f.Save(5, Array.Empty<WayBack>());
            Check.That(System.IO.File.ReadAllText(f.Location).Contains("not a line\n"), "a line that does not read is kept as it is");
            Check.Equal(0, f.Load(5).Count);
            Check.Equal(1, f.Load(6).Count);
            Check.That(System.IO.File.ReadAllText(f.Location).StartsWith("// maiServer DeathRecall"), "header");
            Check.That(!System.IO.File.Exists(f.Location + ".tmp"), "no leftover");
        }
        finally
        {
            if (System.IO.Directory.Exists(root)) System.IO.Directory.Delete(root, true);
        }
    }),

    ("the file: a line that does not read is skipped, never fatal", () =>
    {
        foreach (var bad in new[] { "", "// note", "5 42 1 2 3 4 5 6", "5 42 1 2 3 4 5 6 7 8", "5 0 1 2 3 4 5 6 7", "5 42 x 2 3 4 5 6 7",
                     "5 42 NaN 2 3 4 5 6 7", "5 42 1 2 3 4 5 Infinity 7", "5 42 1 2 3 4 5 6 -7", "5 42 1 2 3 4 5 6 99999999999999999999" })
            Check.That(!WayBackFile.Parse(bad, out _, out _), bad);
        Check.That(WayBackFile.Parse("-5 42 1 2 3 4 5 6 7", out var world, out var w) && world == -5 && w!.PlayerId == 42, "a negative world uid is a uid");
    }),

    ("a trip to a tombstone replaces the way back: that is where they are now", () =>
    {
        var r = WentHome();                                                  // way back to far
        TeleportIn(Cry(r, 2, 3));
        Arrive(r, 2, bag.Up(Recall.LandAbove), 3.02);
        Tick(r, Snap(body: "b2", emoteId: 2, pos: home), 3.5);               // walks home
        NotBack(ThumbsAt(r, 3, home, 4));
    }),

    ("beside the world's start with no bed, the emote says already home too", () =>
    {
        world.Reset();
        world.Start = new Vec3(10, 32, -8);
        var r = new Recall();
        Tick(r, Snap(pos: new Vec3(12, 32, -8)), 0);
        NotBack(Tick(r, Snap(emoteId: 1, emote: "thumbsup", pos: new Vec3(12, 32, -8)), 1));
    }),
    ("a death spends the way back", () =>
    {
        var r = WentHome();
        Tick(r, Snap(body: "b2", emoteId: 1, dead: true, pos: home), 3);
        Tick(r, Snap(body: "b3", pos: home), 3.1);
        NotBack(ThumbsAt(r, 1, home, 4, body: "b3"));
    }),

    ("dying where the way back landed spends it too", () =>
    {
        var r = WentHome();
        ThumbsAt(r, 2, home, 3);                                            // on the way back
        Tick(r, Snap(body: "b2", emoteId: 2, dead: true, pos: far), 3.02);  // killed on arrival
        Tick(r, Snap(body: "b3", pos: home), 3.1);
        NotBack(ThumbsAt(r, 1, home, 4, body: "b3"));  // not flung back to where they died
    }),

    ("a tombstone trip never makes a way back", () =>
    {
        var r = Died();
        Cry(r, 1, 2);
        Arrive(r, 1, bag.Up(Recall.LandAbove), 2.02);
        var tp = TeleportIn(ThumbsAt(r, 2, bag, 3));
        Check.That(tp.Text.Contains("home to"), tp.Text);
    }),

    ("the cry never takes the way back: it goes to the tombstone", () =>
    {
        var r = WentHome();
        var tp = TeleportIn(Tick(r, Snap(body: "b2", emoteId: 2, emote: "cry", pos: home), 3));
        Check.Equal(100f, tp.To.X);
    }),

    ("arriving back where they were is logged as that", () =>
    {
        var r = WentHome();
        ThumbsAt(r, 2, home, 3);
        var arrived = Arrive(r, 2, far.Up(Recall.LandAbove), 3.02).Single(a => a.Kind == RecallActionKind.Arrived);
        Check.That(arrived.Text.StartsWith("Ann is back where they were"), arrived.Text);
    }),

    ("a trip home the game refused leaves no way back", () =>
    {
        var r = Died();
        Thumbs(r, 1, 2);                                          // sent, never arrives
        Tick(r, Snap(body: "b2", emoteId: 1, pos: far), 2.5);     // the timeout gives it back
        NotBack(ThumbsAt(r, 2, home, 3));
    }),

    ("the way back costs no world lookup", () =>
    {
        var r = WentHome();
        var before = world.Scans;
        Check.That(ThumbsAt(r, 2, home, 3).Any(a => a.Kind == RecallActionKind.Teleport));
        Check.Equal(before, world.Scans);
    }),

    ("the way back still follows the portal rules", () =>
    {
        var r = WentHome();
        var blocked = On(x => x.BlockedBecause = "No portals in this world.");
        var acts = ThumbsAt(r, 2, home, 3, blocked);
        Check.That(!acts.Any(a => a.Kind == RecallActionKind.Teleport));
        Check.Equal("No portals in this world.", acts.Single().Text);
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
