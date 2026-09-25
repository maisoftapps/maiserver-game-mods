using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using MaiServer.Mods.Testing;
using MaiServer.Valheim.Base;

// Every event must be one line of valid JSON: a host parses these by machine.
static JsonElement Parse(string e)
{
    Check.That(!e.Contains('\n') && !e.Contains('\r'), "one line: " + e);
    return JsonDocument.Parse(e).RootElement;
}

static List<JsonElement> Types(List<string> events, string type) =>
    events.Select(Parse).Where(j => j.GetProperty("type").GetString() == type).ToList();

var t0 = new DateTime(2026, 9, 25, 6, 23, 5, DateTimeKind.Utc);
static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

var yorik = new PlayerSeen(111, "Yorik", "Steam_76561198073476969", false, "playfab/D0B1A0E754455A43", 0);
var yorikSpawned = new PlayerSeen(111, "Yorik", "Steam_76561198073476969", false, "playfab/D0B1A0E754455A43", 2097591769);
var will = new PlayerSeen(222, "Will", "Xbox_123", false, "playfab/ABCDEF", 55);

return Check.Run(
    ("a join is one event with the player, then the list", () =>
    {
        var r = new Roster(S(60));
        var ev = r.Update(new[] { yorik }, S(0), t0);
        var join = Types(ev, "join").Single();
        Check.Equal(1, join.GetProperty("v").GetInt32());
        Check.Equal("2026-09-25T06:23:05Z", join.GetProperty("at").GetString());
        var p = join.GetProperty("player");
        Check.Equal("Yorik", p.GetProperty("name").GetString());
        Check.Equal("Steam_76561198073476969", p.GetProperty("platformId").GetString());
        Check.Equal(false, p.GetProperty("platformIdVerified").GetBoolean());
        Check.Equal("playfab/D0B1A0E754455A43", p.GetProperty("networkId").GetString());
        Check.Equal(1, Types(ev, "players").Single().GetProperty("count").GetInt32());
    }),

    ("nothing changes, nothing is said, until the list is due again", () =>
    {
        var r = new Roster(S(60));
        r.Update(new[] { yorik }, S(0), t0);
        Check.Equal(0, r.Update(new[] { yorik }, S(1), t0).Count);
        Check.Equal(0, r.Update(new[] { yorik }, S(59), t0).Count);
        var due = r.Update(new[] { yorik }, S(60), t0);
        Check.Equal(1, due.Count);
        Check.Equal(1, Types(due, "players").Count);
    }),

    ("an empty server still says so, so a reader learns there is nobody on", () =>
    {
        var r = new Roster(S(60));
        var ev = r.Update(Array.Empty<PlayerSeen>(), S(0), t0);
        Check.Equal(0, Types(ev, "players").Single().GetProperty("count").GetInt32());
    }),

    ("a leave names who left, with the ids they had", () =>
    {
        var r = new Roster(S(60));
        r.Update(new[] { yorik, will }, S(0), t0);
        var ev = r.Update(new[] { will }, S(5), t0);
        var leave = Types(ev, "leave").Single().GetProperty("player");
        Check.Equal("Yorik", leave.GetProperty("name").GetString());
        Check.Equal("playfab/D0B1A0E754455A43", leave.GetProperty("networkId").GetString());
        var list = Types(ev, "players").Single();
        Check.Equal(1, list.GetProperty("count").GetInt32());
        Check.Equal("Will", list.GetProperty("players")[0].GetProperty("name").GetString());
    }),

    ("the character's player id arriving later updates the list, without a second join", () =>
    {
        var r = new Roster(S(60));
        r.Update(new[] { yorik }, S(0), t0);
        var ev = r.Update(new[] { yorikSpawned }, S(3), t0);
        Check.Equal(0, Types(ev, "join").Count);
        var p = Types(ev, "players").Single().GetProperty("players")[0];
        Check.Equal(2097591769L, p.GetProperty("playerId").GetInt64());
    }),

    ("a reconnect is a leave and a join: it is a new connection", () =>
    {
        var r = new Roster(S(60));
        r.Update(new[] { yorik }, S(0), t0);
        var again = new PlayerSeen(333, "Yorik", yorik.PlatformId, false, yorik.NetworkId, 0);
        var ev = r.Update(new[] { again }, S(10), t0);
        Check.Equal(1, Types(ev, "leave").Count);
        Check.Equal(1, Types(ev, "join").Count);
    }),

    ("any name stays one line of valid JSON", () =>
    {
        var odd = new PlayerSeen(9, "Ann \"the\" \\ Bold\n\tΩ\u0001\u2028end", "Steam_1", true, "", 0);
        var ev = new Roster(S(60)).Update(new[] { odd }, S(0), t0);
        var name = Types(ev, "join").Single().GetProperty("player").GetProperty("name").GetString();
        Check.Equal(odd.Name, name);
        Check.That(!ev[0].Contains('\u2028'), "the line separator is escaped too");
    }),

    ("the list cadence can change while running", () =>
    {
        var r = new Roster(S(60));
        r.Update(new[] { yorik }, S(0), t0);
        r.ListEvery = S(10);
        Check.Equal(1, r.Update(new[] { yorik }, S(10), t0).Count);
    })
);
