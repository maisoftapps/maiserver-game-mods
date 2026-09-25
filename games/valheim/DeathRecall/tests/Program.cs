using System;
using System.Collections.Generic;
using System.Linq;
using MaiServer.Mods.Testing;
using MaiServer.Valheim.DeathRecall;

// A tiny world: Ann, her tombstones, and a clock. World time runs with the steady
// clock here (nobody sleeps) unless a test moves it on its own.
const long Ann = 42;
var home = new Vec3(0, 30, 0);
var bag = new Vec3(100, 31, -250);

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

// Ann's tombstones, which tests add and empty. Newest wins, as in the game bridge.
var tombs = new List<DeathSpot>();
DeathSpot? Newest(long id) => id == Ann ? tombs.OrderByDescending(t => t.WorldTicks).FirstOrDefault() : null;

List<RecallAction> Tick(Recall r, PlayerSnapshot s, double minutes, RecallRules? rules = null) =>
    r.Tick(new[] { s }, rules ?? On(), Min(minutes), Newest);

// Ann joins, dies at the bag (the game makes a tombstone there), respawns at home.
Recall Died()
{
    tombs.Clear();
    var r = new Recall();
    Tick(r, Snap(pos: bag), 0);
    Tick(r, Snap(dead: true, pos: bag), 1);
    tombs.Add(new DeathSpot(bag, W(1)));
    Tick(r, Snap(body: "b2", pos: home), 1.1);
    return r;
}

List<RecallAction> Cry(Recall r, int emoteId, double minutes, RecallRules? rules = null) =>
    Tick(r, Snap(body: "b2", emoteId: emoteId, emote: "cry", pos: home), minutes, rules);

// Ann's character turns up beside the spot: the trip happened.
List<RecallAction> Arrive(Recall r, int emoteId, Vec3 at, double minutes) =>
    Tick(r, Snap(body: "b2", emoteId: emoteId, emote: "cry", pos: new Vec3(at.X + 3, at.Y, at.Z + 2)), minutes);

return Check.Run(
    ("crying sends the player to their tombstone", () =>
    {
        var acts = Cry(Died(), 1, 2);
        var tp = acts.Single(a => a.Kind == RecallActionKind.Teleport);
        Check.Equal(Ann, tp.PlayerId);
        Check.Equal(100f, tp.To.X);
        Check.Equal(-250f, tp.To.Z);
        Check.Equal("sending Ann back to 100, -250", tp.Text);
        Check.That(acts.Any(a => a.Kind == RecallActionKind.Tell && a.Text.StartsWith("Taking you back")));
    }),

    ("it goes to the tombstone, not where the body fell", () =>
    {
        // The teleport lands at exactly the height given, so only a settled spot is safe.
        var r = Died();
        Tick(r, Snap(body: "b2", dead: true, pos: new Vec3(500, 80, 500)), 3); // killed mid-air
        tombs.Add(new DeathSpot(new Vec3(505, 20, 498), W(3)));
        Tick(r, Snap(body: "b3", pos: home), 3.2);
        var tp = Tick(r, Snap(body: "b3", emoteId: 1, emote: "cry"), 4).Single(a => a.Kind == RecallActionKind.Teleport);
        Check.Equal(20f + Recall.LandAbove, tp.To.Y);     // a little above, like a portal
        Check.Equal(505f, tp.To.X);
    }),

    ("a tombstone from before the mod was watching still works, however old", () =>
    {
        // The case that started this: a death before the server's last restart.
        tombs.Clear();
        tombs.Add(new DeathSpot(bag, W(-60 * 24 * 30)));      // a month of game time ago
        var r = new Recall();
        Tick(r, Snap(pos: home), 0);
        var acts = Tick(r, Snap(emoteId: 1, emote: "cry", pos: home), 1);
        Check.Equal(100f, acts.Single(a => a.Kind == RecallActionKind.Teleport).To.X);
    }),

    ("several tombstones: newest first, then the next once it is emptied", () =>
    {
        var older = new Vec3(-300, 25, 40);
        tombs.Clear();
        tombs.Add(new DeathSpot(older, W(-30)));
        var r = new Recall();
        Tick(r, Snap(pos: home), 0);
        Tick(r, Snap(dead: true, pos: bag), 1);
        tombs.Add(new DeathSpot(bag, W(1)));
        Tick(r, Snap(body: "b2", pos: home), 1.1);

        Check.Equal(100f, Cry(r, 1, 2).Single(a => a.Kind == RecallActionKind.Teleport).To.X);
        Arrive(r, 1, bag, 2.2);
        tombs.RemoveAll(t => t.Position.X == 100);            // she empties it; the game removes it
        var next = Cry(r, 2, 3).Single(a => a.Kind == RecallActionKind.Teleport);
        Check.Equal(-300f, next.To.X);
    }),

    ("no tombstone and no death seen: says nothing (people cry for fun)", () =>
    {
        tombs.Clear();
        var r = new Recall();
        Tick(r, Snap(), 0);
        Check.Equal(0, Tick(r, Snap(emoteId: 1, emote: "cry"), 1).Count);
    }),

    ("a death with no tombstone: says why there is nowhere to go", () =>
    {
        var r = Died();
        tombs.Clear();                                         // emptied, or nothing dropped
        var acts = Cry(r, 1, 2);
        Check.That(acts.Single().Text.StartsWith("No tombstone to go back to"));
    }),

    ("off by default: nothing happens, and nothing is said", () =>
    {
        Check.Equal(0, Cry(Died(), 1, 2, new RecallRules()).Count);
    }),

    ("other emotes do nothing; the trigger is whatever the owner picked", () =>
    {
        var r = Died();
        Check.Equal(0, Tick(r, Snap(body: "b2", emoteId: 1, emote: "wave"), 2).Count);
        var acts = Tick(r, Snap(body: "b2", emoteId: 2, emote: "wave"), 2.1, On(x => x.Trigger = "wave"));
        Check.That(acts.Any(a => a.Kind == RecallActionKind.Teleport));
    }),

    ("a trip counts once the player is seen to arrive, and is logged then", () =>
    {
        var r = Died();
        Cry(r, 1, 2);
        var acts = Arrive(r, 1, bag, 2.2);
        Check.Equal("Ann is back at 100, -250", acts.Single(a => a.Kind == RecallActionKind.Arrived).Text);
    }),

    ("a teleport the player's game refused gives the trip back, and says so", () =>
    {
        // Player.TeleportTo refuses silently for 2 s after a spawn or a portal.
        var r = Died();
        Cry(r, 1, 2);
        var late = 2 + (Recall.ArriveTimeout + TimeSpan.FromSeconds(1)).TotalMinutes;
        var acts = Cry(r, 1, late);
        Check.That(acts.Any(a => a.Kind == RecallActionKind.Tell && a.Text.StartsWith("That did not work")));
        Check.That(Cry(r, 2, late + 0.1).Any(a => a.Kind == RecallActionKind.Teleport), "the trip is still theirs");
    }),

    ("one cry is one trip: the same emote seen again after arriving does nothing", () =>
    {
        var r = Died();
        Cry(r, 1, 2, On(x => x.OncePerDeath = false));
        Arrive(r, 1, bag, 2.02);
        Check.Equal(0, Arrive(r, 1, bag, 2.05).Count);
    }),

    ("dying while a trip is on its way drops it quietly", () =>
    {
        var r = Died();
        Cry(r, 1, 2);
        var acts = Tick(r, Snap(body: "b2", emoteId: 1, emote: "cry", dead: true, pos: home), 2.05);
        Check.That(acts.All(a => a.Kind == RecallActionKind.Log), "only the death is logged");
        Tick(r, Snap(body: "b3", pos: home), 2.2);
        Check.That(Tick(r, Snap(body: "b3", emoteId: 1, emote: "cry"), 3).Any(a => a.Kind == RecallActionKind.Teleport), "the trip is still theirs");
    }),

    ("a new body while a trip is on its way gives the trip back, and says so", () =>
    {
        var r = Died();
        Cry(r, 1, 2);
        var acts = Tick(r, Snap(body: "b7", pos: home), 2.05);
        Check.That(acts.Any(a => a.Kind == RecallActionKind.Tell && a.Text.StartsWith("That did not work")));
    }),

    ("already standing at the tombstone counts as arrived", () =>
    {
        var r = Died();
        Tick(r, Snap(body: "b2", emoteId: 1, emote: "cry", pos: bag), 2);
        var acts = Tick(r, Snap(body: "b2", emoteId: 1, emote: "cry", pos: bag), 2.01);
        Check.That(acts.Any(a => a.Kind == RecallActionKind.Arrived));
    }),

    ("arriving on the map but far above or below does not count", () =>
    {
        var r = Died();
        Cry(r, 1, 2);
        var acts = Tick(r, Snap(body: "b2", emoteId: 1, emote: "cry", pos: new Vec3(bag.X, bag.Y + 40, bag.Z)), 2.02);
        Check.That(acts.All(a => a.Kind != RecallActionKind.Arrived));
    }),

    ("while a trip is on its way, another cry does nothing", () =>
    {
        var r = Died();
        Cry(r, 1, 2);
        Check.Equal(0, Cry(r, 2, 2.05).Count);
    }),

    ("a stopped emote (id moved, name empty) never triggers", () =>
    {
        var r = Died();
        Check.Equal(0, Tick(r, Snap(body: "b2", emoteId: 2, emote: ""), 2).Count);
    }),

    ("any number of trips by default", () =>
    {
        Check.That(!new RecallRules().OncePerDeath);
        var r = Died();
        Cry(r, 1, 2);
        Arrive(r, 1, bag, 2.2);
        Check.That(Cry(r, 2, 3).Any(a => a.Kind == RecallActionKind.Teleport));
    }),

    ("with OncePerDeath on, a second cry is refused, and says why", () =>
    {
        var once = On(x => x.OncePerDeath = true);
        var r = Died();
        Cry(r, 1, 2, once);
        Arrive(r, 1, bag, 2.2);
        var acts = Cry(r, 2, 3, once);
        Check.That(acts.All(a => a.Kind != RecallActionKind.Teleport));
        Check.That(acts.Single().Text.Contains("already gone back"));
    }),

    ("with OncePerDeath off, a second cry goes back again", () =>
    {
        var r = Died();
        Cry(r, 1, 2, On(x => x.OncePerDeath = false));
        Arrive(r, 1, bag, 2.2);
        Check.That(Cry(r, 2, 3, On(x => x.OncePerDeath = false)).Any(a => a.Kind == RecallActionKind.Teleport));
    }),

    ("a new death with a new tombstone allows a new trip", () =>
    {
        var r = Died();
        Cry(r, 1, 2);
        Arrive(r, 1, bag, 2.2);
        Tick(r, Snap(body: "b2", emoteId: 1, dead: true, pos: home), 4);
        tombs.Add(new DeathSpot(home, W(4)));
        Tick(r, Snap(body: "b3", pos: bag), 4.1);
        var tp = Tick(r, Snap(body: "b3", emoteId: 1, emote: "cry", pos: bag), 5).Single(a => a.Kind == RecallActionKind.Teleport);
        Check.Equal(0f, tp.To.X);
    }),

    ("the world's portal rules block it, the player is told why, and the trip is kept", () =>
    {
        var r = Died();
        var acts = Cry(r, 1, 2, On(x => x.BlockedBecause = "Not while a boss fight is on."));
        Check.Equal("Not while a boss fight is on.", acts.Single().Text);
        Check.That(Cry(r, 2, 3).Any(a => a.Kind == RecallActionKind.Teleport));
    }),

    ("an emote made before the mod first saw the player never fires", () =>
    {
        tombs.Clear();
        tombs.Add(new DeathSpot(bag, W(0)));
        var r = new Recall();
        Check.Equal(0, Tick(r, Snap(emoteId: 7, emote: "cry"), 0).Count);
    }),

    ("players are tracked apart", () =>
    {
        var r = Died();
        var bob = new PlayerSnapshot(7, "Bob", "x1", false, 0, "", home);
        r.Tick(new[] { bob }, On(), Min(2), Newest);
        var acts = r.Tick(new[] { new PlayerSnapshot(7, "Bob", "x1", false, 1, "cry", home) }, On(), Min(3), Newest);
        Check.Equal(0, acts.Count);
    }),

    ("a reconnect keeps things working", () =>
    {
        var r = Died();
        r.Tick(Array.Empty<PlayerSnapshot>(), On(), Min(2), Newest);
        Tick(r, Snap(body: "b9", pos: home), 3);
        Check.That(Tick(r, Snap(body: "b9", emoteId: 1, emote: "cry"), 4).Any(a => a.Kind == RecallActionKind.Teleport));
    })
);
