using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using MaiServer.Mods.Testing;
using MaiServer.Valheim.Base;

// The file must always be valid JSON: a host parses it by machine.
static JsonElement Parse(string? s)
{
    Check.That(s != null, "expected a write");
    return JsonDocument.Parse(s!).RootElement;
}

static JsonElement Only(JsonElement file) => file.GetProperty("players").EnumerateArray().Single();

var t0 = new DateTime(2026, 9, 25, 6, 23, 5, DateTimeKind.Utc);
static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

var yorik = new PlayerSeen(111, "Yorik", "Steam_76561198073476969", false, "playfab/D0B1A0E754455A43", 0);
var yorikSpawned = new PlayerSeen(111, "Yorik", "Steam_76561198073476969", false, "playfab/D0B1A0E754455A43", 2097591769);
var will = new PlayerSeen(222, "Will", "Xbox_123", false, "playfab/ABCDEF", 55);

var rosterTests = new (string Name, Action Body)[] {
    ("the first look writes the file, with each player", () =>
    {
        var f = Parse(new Roster(S(60)).Update(new[] { yorik }, S(0), t0));
        Check.Equal(60, f.GetProperty("writeEverySeconds").GetInt32());
        Check.Equal(0, f.GetProperty("unreadable").GetInt32());
        Check.Equal(1, f.GetProperty("v").GetInt32());
        Check.Equal("2026-09-25T06:23:05Z", f.GetProperty("at").GetString());
        Check.Equal(true, f.GetProperty("reporting").GetBoolean());
        Check.Equal(false, f.GetProperty("requests").GetBoolean());
        Check.Equal(1, f.GetProperty("count").GetInt32());
        var p = Only(f);
        Check.Equal("111", p.GetProperty("peer").GetString());
        Check.Equal("Yorik", p.GetProperty("name").GetString());
        Check.Equal("Steam_76561198073476969", p.GetProperty("platformId").GetString());
        Check.Equal(false, p.GetProperty("platformIdVerified").GetBoolean());
        Check.Equal("Steam_76561198073476969", p.GetProperty("platformIdFirstSeen").GetString());
        Check.Equal("playfab/D0B1A0E754455A43", p.GetProperty("networkId").GetString());
        Check.Equal("", p.GetProperty("playerId").GetString());
        Check.Equal("2026-09-25T06:23:05Z", p.GetProperty("joinedAt").GetString());
        Check.Equal(false, p.GetProperty("admin").GetBoolean());
        Check.Equal(false, p.GetProperty("trusted").GetBoolean());
        Check.Equal(false, f.GetProperty("trust").GetBoolean());
        // Not known to this mod (not read yet, or not readable on this build): left out.
        Check.That(!f.TryGetProperty("session", out _) && !f.TryGetProperty("joinCode", out _), "no session fields");
    }),

    ("the join code is written while the session is active, and a new one at once", () =>
    {
        var r = new Roster(S(60)) { SessionKnown = true, Session = "active", JoinCode = "931604" };
        var f = Parse(r.Update(new[] { yorik }, S(0), t0));
        Check.Equal("active", f.GetProperty("session").GetString());
        Check.Equal("931604", f.GetProperty("joinCode").GetString());
        r.Written();
        Check.Equal(null, r.Update(new[] { yorik }, S(1), t0));
        // The game makes a new code when its first is taken.
        r.Session = "regeneratejoincode";
        r.JoinCode = "";
        Check.Equal("", Parse(r.Update(new[] { yorik }, S(2), t0)).GetProperty("joinCode").GetString());
        r.Written();
        r.Session = "active";
        r.JoinCode = "552001";
        Check.Equal("552001", Parse(r.Update(new[] { yorik }, S(3), t0)).GetProperty("joinCode").GetString());
        Check.Equal("", Parse(new Roster(S(60)) { SessionKnown = true, Session = "active", JoinCode = "931604" }.Stopped(t0)).GetProperty("joinCode").GetString());
        // Becoming unreadable is a change too: the fields go.
        r.Written();
        r.SessionKnown = false;
        Check.That(!Parse(r.Update(new[] { yorik }, S(4), t0)).TryGetProperty("joinCode", out _), "left out");
    }),

    ("only digits are ever written as a join code", () =>
    {
        foreach (var bad in new[] { "", "12", "12345678901", "93160a", "931604\n", " 931604", null })
            Check.Equal("", new Roster(S(60)) { JoinCode = bad! }.JoinCode, bad ?? "null");
        Check.Equal("000000", new Roster(S(60)) { JoinCode = "000000" }.JoinCode);
    }),

    ("trust working, and a trusted player, are written, and a change to either at once", () =>
    {
        var r = new Roster(S(60)) { TrustWorking = true };
        var f = Parse(r.Update(new[] { yorik }, S(0), t0));
        Check.Equal(true, f.GetProperty("trust").GetBoolean());
        r.Written();
        var trusted = new PlayerSeen(111, "Yorik", yorik.PlatformId, false, yorik.NetworkId, 0, trusted: true);
        Check.Equal(true, Only(Parse(r.Update(new[] { trusted }, S(1), t0))).GetProperty("trusted").GetBoolean());
        r.Written();
        r.TrustWorking = false;
        Check.Equal(false, Parse(r.Update(new[] { trusted }, S(2), t0)).GetProperty("trust").GetBoolean());
        Check.Equal(false, Parse(new Roster(S(60)) { TrustWorking = true }.Stopped(t0)).GetProperty("trust").GetBoolean());
    }),

    ("an admin is marked, and becoming one is written at once", () =>
    {
        var r = new Roster(S(60));
        r.Update(new[] { yorik }, S(0), t0);
        r.Written();
        var made = new PlayerSeen(111, "Yorik", yorik.PlatformId, false, yorik.NetworkId, 0, admin: true);
        Check.Equal(true, Only(Parse(r.Update(new[] { made }, S(1), t0))).GetProperty("admin").GetBoolean());
    }),

    ("an empty server is written too, so a reader learns there is nobody on", () =>
    {
        var f = Parse(new Roster(S(60)).Update(Array.Empty<PlayerSeen>(), S(0), t0));
        Check.Equal(0, f.GetProperty("count").GetInt32());
    }),

    ("nothing changes, nothing is written, until the time stamp is due", () =>
    {
        var r = new Roster(S(60));
        r.Update(new[] { yorik }, S(0), t0);
        r.Written();
        Check.That(r.Update(new[] { yorik }, S(1), t0) == null);
        Check.That(r.Update(new[] { yorik }, S(59), t0) == null);
        Check.That(r.Update(new[] { yorik }, S(60), t0.AddSeconds(60)) != null);
    }),

    ("a join or a leave is written at once", () =>
    {
        var r = new Roster(S(60));
        r.Update(new[] { yorik }, S(0), t0);
        Check.Equal(2, Parse(r.Update(new[] { yorik, will }, S(2), t0)).GetProperty("count").GetInt32());
        var left = Parse(r.Update(new[] { will }, S(4), t0));
        Check.Equal("Will", Only(left).GetProperty("name").GetString());
    }),

    ("the character's player id, once they spawn, is written at once, and as a string", () =>
    {
        var r = new Roster(S(60));
        r.Update(new[] { yorik }, S(0), t0);
        var p = Only(Parse(r.Update(new[] { yorikSpawned }, S(3), t0)));
        Check.Equal("2097591769", p.GetProperty("playerId").GetString());
    }),

    ("a platform id changed mid-session keeps the first one seen alongside", () =>
    {
        var r = new Roster(S(60));
        r.Update(new[] { yorik }, S(0), t0);
        var claimed = new PlayerSeen(111, "Yorik", "Steam_11111111111111111", false, yorik.NetworkId, 0);
        var p = Only(Parse(r.Update(new[] { claimed }, S(5), t0)));
        Check.Equal("Steam_11111111111111111", p.GetProperty("platformId").GetString());
        Check.Equal("Steam_76561198073476969", p.GetProperty("platformIdFirstSeen").GetString());
        Check.Equal("2026-09-25T06:23:05Z", p.GetProperty("joinedAt").GetString());
    }),

    ("a reconnect is a new connection: a new joinedAt", () =>
    {
        var r = new Roster(S(60));
        r.Update(new[] { yorik }, S(0), t0);
        var again = new PlayerSeen(333, "Yorik", yorik.PlatformId, false, yorik.NetworkId, 0);
        var p = Only(Parse(r.Update(new[] { again }, S(10), t0.AddSeconds(10))));
        Check.Equal("333", p.GetProperty("peer").GetString());
        Check.Equal("2026-09-25T06:23:15Z", p.GetProperty("joinedAt").GetString());
    }),

    ("a name built to forge a line stays inside its own string", () =>
    {
        var forged = "x\n[Info   :maiServer Base] [maiServer.Base] event {\"v\":1}\r\u0085\u2028\u0001\"\\";
        var odd = new PlayerSeen(9, forged, "Steam_1", true, "", 0);
        var text = new Roster(S(60)).Update(new[] { odd }, S(0), t0)!;
        Check.That(!text.Contains('\n') && !text.Contains('\r') && !text.Contains('\u0085') && !text.Contains('\u2028'), text);
        Check.Equal(forged, Only(Parse(text)).GetProperty("name").GetString());
    }),

    ("a peer id past what JavaScript can hold survives as a string", () =>
    {
        var big = new PlayerSeen(long.MaxValue, "Big", "Steam_1", true, "", long.MaxValue - 1);
        var p = Only(Parse(new Roster(S(60)).Update(new[] { big }, S(0), t0)));
        Check.Equal(long.MaxValue.ToString(), p.GetProperty("peer").GetString());
        Check.Equal((long.MaxValue - 1).ToString(), p.GetProperty("playerId").GetString());
    }),

    ("a write that failed is due again at the next look, not at the next change", () =>
    {
        var r = new Roster(S(3600));
        r.Update(new[] { yorik }, S(0), t0);
        r.Written();
        Check.That(r.Update(new[] { yorik, will }, S(5), t0) != null, "Will joined");
        // ...and the write threw, so Written() was never called.
        Check.That(r.Update(new[] { yorik, will }, S(6), t0) != null, "still due");
        r.Written();
        Check.That(r.Update(new[] { yorik, will }, S(7), t0) == null, "written now");
    }),

    ("players who could not be read are counted, so the list says it is short", () =>
    {
        var f = Parse(new Roster(S(60)).Update(new[] { yorik }, S(0), t0, unreadable: 2));
        Check.Equal(2, f.GetProperty("unreadable").GetInt32());
        Check.Equal(1, f.GetProperty("count").GetInt32());
    }),

    ("the character id survives the gap between a death and the respawn", () =>
    {
        var r = new Roster(S(60));
        r.Update(new[] { yorikSpawned }, S(0), t0);
        r.Written();
        Check.That(r.Update(new[] { yorik }, S(1), t0) == null, "the cleared id changes nothing");
        var p = Only(Parse(r.Update(new[] { yorik }, S(61), t0.AddSeconds(61))));
        Check.Equal("2097591769", p.GetProperty("playerId").GetString());
    }),

    ("a new WriteEverySeconds is written at once, so a reader never judges by the old one", () =>
    {
        var r = new Roster(S(60));
        r.Update(new[] { yorik }, S(0), t0);
        r.Written();
        r.WriteEvery = S(3600);
        var f = Parse(r.Update(new[] { yorik }, S(10), t0));
        Check.Equal(3600, f.GetProperty("writeEverySeconds").GetInt32());
    }),

    ("taking requests is stated, and a change to it is written at once", () =>
    {
        var r = new Roster(S(60));
        r.Update(new[] { yorik }, S(0), t0);
        r.Written();
        r.TakingRequests = true;
        Check.Equal(true, Parse(r.Update(new[] { yorik }, S(1), t0)).GetProperty("requests").GetBoolean());
        var stopped = new Roster(S(60)) { TakingRequests = true };
        Check.Equal(false, Parse(stopped.Stopped(t0)).GetProperty("requests").GetBoolean());
    }),

    ("stopped says so, with nobody listed", () =>
    {
        var f = Parse(new Roster(S(60)).Stopped(t0));
        Check.Equal(false, f.GetProperty("reporting").GetBoolean());
        Check.Equal(0, f.GetProperty("count").GetInt32());
    }),

    ("after a reset everyone is new again, and the next look writes", () =>
    {
        var r = new Roster(S(60));
        r.Update(new[] { yorik }, S(0), t0);
        r.Reset();
        var p = Only(Parse(r.Update(new[] { yorik }, S(1), t0.AddHours(1))));
        Check.Equal("2026-09-25T07:23:05Z", p.GetProperty("joinedAt").GetString());
    }),

    ("the file is replaced whole, and a first write creates its folder", () =>
    {
        var root = Path.Combine(Path.GetTempPath(), "base-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var f = new StatusFile(root);
            f.Write("{\"a\":1}");
            f.Write("{\"a\":2}");
            Check.Equal("{\"a\":2}\n", File.ReadAllText(f.Location));
            Check.That(!File.Exists(f.Location + ".tmp"), "no leftover");
            Check.That(f.Location.EndsWith(Path.Combine("maiServer", "status.json")), f.Location);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    })
};

return Check.Run(rosterTests.Concat(RequestTests.All).Concat(TrustTests.All).ToArray());
