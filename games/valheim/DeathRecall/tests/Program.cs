using System;
using System.Collections.Generic;
using System.Linq;
using MaiServer.Mods.Testing;
using MaiServer.Valheim.DeathRecall;

// A tiny world: one player, driven tick by tick.
const long Ann = 42;
var at = new Vec3(100, 30, -250);
var home = new Vec3(0, 30, 0);

static PlayerSnapshot Snap(string body = "b1", bool dead = false, int emoteId = 0, string emote = "", Vec3 pos = default) =>
    new PlayerSnapshot(Ann, "Ann", body, dead, emoteId, emote, pos);

static RecallRules On(Action<RecallRules>? tweak = null)
{
    var r = new RecallRules { Enabled = true };
    tweak?.Invoke(r);
    return r;
}

static TimeSpan Min(double m) => TimeSpan.FromMinutes(m);

// Ann joins, dies at `at`, respawns at home as a new body. Returns the Recall, ready for an emote.
Recall Died()
{
    var r = new Recall();
    r.Tick(new[] { Snap(pos: at) }, On(), Min(0));
    r.Tick(new[] { Snap(dead: true, pos: at) }, On(), Min(1));
    r.Tick(new[] { Snap(body: "b2", pos: home) }, On(), Min(1.1));
    return r;
}

static List<RecallAction> Cry(Recall r, int emoteId, RecallRules rules, TimeSpan now) =>
    r.Tick(new[] { Snap(body: "b2", emoteId: emoteId, emote: "cry", pos: new Vec3(0, 30, 0)) }, rules, now);

return Check.Run(
    ("crying after a death sends the player back to where they died", () =>
    {
        var acts = Cry(Died(), 1, On(), Min(2));
        var tp = acts.Single(a => a.Kind == RecallActionKind.Teleport);
        Check.Equal(Ann, tp.PlayerId);
        Check.Equal(100f, tp.To.X);
        Check.Equal(-250f, tp.To.Z);
        Check.Equal("sent Ann back to 100, -250", tp.Text);
        Check.That(acts.Any(a => a.Kind == RecallActionKind.Tell && a.Text.StartsWith("Taking you back")));
    }),

    ("the death is logged where it happened", () =>
    {
        var r = new Recall();
        r.Tick(new[] { Snap(pos: at) }, On(), Min(0));
        var acts = r.Tick(new[] { Snap(dead: true, pos: at) }, On(), Min(1));
        Check.Equal("Ann died at 100, -250", acts.Single().Text);
    }),

    ("off by default: nothing happens, and nothing is said", () =>
    {
        var acts = Cry(Died(), 1, new RecallRules(), Min(2));
        Check.Equal(0, acts.Count);
    }),

    ("switched on after the death, it still knows where the death was", () =>
    {
        var r = new Recall();
        var off = new RecallRules();
        r.Tick(new[] { Snap(pos: at) }, off, Min(0));
        r.Tick(new[] { Snap(dead: true, pos: at) }, off, Min(1));
        r.Tick(new[] { Snap(body: "b2", pos: home) }, off, Min(1.1));
        Check.That(Cry(r, 1, On(), Min(2)).Any(a => a.Kind == RecallActionKind.Teleport));
    }),

    ("other emotes do nothing", () =>
    {
        var r = Died();
        var acts = r.Tick(new[] { Snap(body: "b2", emoteId: 1, emote: "wave") }, On(), Min(2));
        Check.Equal(0, acts.Count);
    }),

    ("the trigger is whatever the owner picked", () =>
    {
        var r = Died();
        var acts = r.Tick(new[] { Snap(body: "b2", emoteId: 1, emote: "wave") }, On(x => x.Trigger = "wave"), Min(2));
        Check.That(acts.Any(a => a.Kind == RecallActionKind.Teleport));
    }),

    ("one cry is one trip: the same emote seen on the next tick does not fire again", () =>
    {
        var r = Died();
        Cry(r, 1, On(x => x.OncePerDeath = false), Min(2));
        var again = Cry(r, 1, On(x => x.OncePerDeath = false), Min(2.01));
        Check.Equal(0, again.Count);
    }),

    ("once per death: a second cry is refused, and says why", () =>
    {
        var r = Died();
        Cry(r, 1, On(), Min(2));
        var acts = Cry(r, 2, On(), Min(3));
        Check.That(acts.All(a => a.Kind != RecallActionKind.Teleport));
        Check.That(acts.Single().Text.Contains("already gone back"));
    }),

    ("with OncePerDeath off, a second cry goes back again", () =>
    {
        var r = Died();
        Cry(r, 1, On(x => x.OncePerDeath = false), Min(2));
        Check.That(Cry(r, 2, On(x => x.OncePerDeath = false), Min(3)).Any(a => a.Kind == RecallActionKind.Teleport));
    }),

    ("a new death allows a new trip", () =>
    {
        var r = Died();
        Cry(r, 1, On(), Min(2));
        r.Tick(new[] { Snap(body: "b2", emoteId: 1, dead: true, pos: home) }, On(), Min(4));
        r.Tick(new[] { Snap(body: "b3", pos: at) }, On(), Min(4.1));
        var acts = r.Tick(new[] { Snap(body: "b3", emoteId: 1, emote: "cry") }, On(), Min(5));
        var tp = acts.Single(a => a.Kind == RecallActionKind.Teleport);
        Check.Equal(0f, tp.To.X);
    }),

    ("after the time limit it is refused, and says why", () =>
    {
        var acts = Cry(Died(), 1, On(), Min(12));
        Check.That(acts.All(a => a.Kind != RecallActionKind.Teleport));
        Check.That(acts.Single().Text.Contains("more than 10 minutes"));
    }),

    ("a time limit of 0 means none", () =>
    {
        Check.That(Cry(Died(), 1, On(x => x.TimeLimit = TimeSpan.Zero), Min(600)).Any(a => a.Kind == RecallActionKind.Teleport));
    }),

    ("blocked during a boss fight when the world blocks portals then", () =>
    {
        var acts = Cry(Died(), 1, On(x => x.BossFightBlocks = true), Min(2));
        Check.Equal("Not while a boss fight is on.", acts.Single().Text);
    }),

    ("a refused trip is not used up", () =>
    {
        var r = Died();
        Cry(r, 1, On(x => x.BossFightBlocks = true), Min(2));
        Check.That(Cry(r, 2, On(), Min(3)).Any(a => a.Kind == RecallActionKind.Teleport));
    }),

    ("no death yet: says so, goes nowhere", () =>
    {
        var r = new Recall();
        r.Tick(new[] { Snap() }, On(), Min(0));
        var acts = r.Tick(new[] { Snap(emoteId: 1, emote: "cry") }, On(), Min(1));
        Check.Equal("No death to go back to yet.", acts.Single().Text);
    }),

    ("an emote made before the mod first saw the player never fires", () =>
    {
        var r = new Recall();
        var acts = r.Tick(new[] { Snap(emoteId: 7, emote: "cry") }, On(), Min(0));
        Check.Equal(0, acts.Count);
    }),

    ("players are tracked apart", () =>
    {
        var r = Died();
        var bob = new PlayerSnapshot(7, "Bob", "x1", false, 0, "", home);
        r.Tick(new[] { bob }, On(), Min(2));
        var acts = r.Tick(new[] { new PlayerSnapshot(7, "Bob", "x1", false, 1, "cry", home) }, On(), Min(3));
        Check.Equal("No death to go back to yet.", acts.Single().Text);
    }),

    ("a reconnect keeps the death", () =>
    {
        var r = Died();
        r.Tick(Array.Empty<PlayerSnapshot>(), On(), Min(2));        // gone
        r.Tick(new[] { Snap(body: "b9", pos: home) }, On(), Min(3)); // back, new body
        var acts = r.Tick(new[] { Snap(body: "b9", emoteId: 1, emote: "cry") }, On(), Min(4));
        Check.That(acts.Any(a => a.Kind == RecallActionKind.Teleport));
    })
);
