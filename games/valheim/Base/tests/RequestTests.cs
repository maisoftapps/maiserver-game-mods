using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MaiServer.Mods.Testing;
using MaiServer.Valheim.Base;

/// <summary>The owner's requests: the file format, what each action does, and the request box's once-only handling.</summary>
internal static class RequestTests
{
    private static readonly DateTime Now = new DateTime(2026, 9, 25, 18, 0, 0, DateTimeKind.Utc);

    private static string Req(string action, string id = "r1", string? peer = null, string[]? targets = null, string expires = "2026-09-25T18:05:00Z", string v = "1", string? expect = null, string extra = "") =>
        string.Join("\n", new[] { "v=" + v, "id=" + id, "action=" + action }
            .Concat(peer == null ? Array.Empty<string>() : new[] { "peer=" + peer })
            .Concat(expect == null ? Array.Empty<string>() : new[] { "expect=" + expect })
            .Concat((targets ?? Array.Empty<string>()).Select(t => "target=" + t))
            .Concat(new[] { "expires=" + expires })) + "\n" + extra + "end\n";

    private static string Refusal(string text)
    {
        try { RequestFormat.Parse(text); }
        catch (FormatException e) { return e.Message; }
        throw new Exception("expected a refusal for:\n" + text);
    }

    /// <summary>
    /// Records every call. Connections map a peer to its platform id. Lists hold
    /// ids; <see cref="Unrecognised"/> are ids the game would not match, and
    /// <see cref="Stuck"/> ones it keeps matching after a remove (another form).
    /// </summary>
    private sealed class FakeGame : IServerActions
    {
        public readonly List<string> Calls = new List<string>();
        public readonly Dictionary<long, PeerIdentity> Connected = new Dictionary<long, PeerIdentity> { [42] = new PeerIdentity("Steam_1", "playfab/A1") };
        public readonly Dictionary<GameList, HashSet<string>> Lists = new Dictionary<GameList, HashSet<string>>
        {
            [GameList.Banned] = new HashSet<string>(),
            [GameList.Admin] = new HashSet<string>(),
        };
        public readonly HashSet<string> Unrecognised = new HashSet<string>();
        public readonly HashSet<string> Stuck = new HashSet<string>();
        public Exception? Throw;
        public PeerIdentity? IdentityOf(long peer) => Connected.TryGetValue(peer, out var id) ? id : null;
        public bool Kick(long peer) { Calls.Add("kick " + peer); if (Throw != null) throw Throw; return Connected.Remove(peer); }
        public bool Add(GameList l, string t) { Calls.Add($"add {l} {t}"); return Lists[l].Add(t); }
        public static PeerIdentity Id(string platformId, string networkId = "") => new PeerIdentity(platformId, networkId);
        public bool Remove(GameList l, string t) { Calls.Add($"remove {l} {t}"); return Lists[l].Remove(t) || Stuck.Contains(t); }
        public bool Listed(GameList l, string t) => !Unrecognised.Contains(t) && (Lists[l].Contains(t) || Stuck.Contains(t));
        public void SendAdminList() => Calls.Add("send admin list");
    }

    private static Outcome Run(string text, FakeGame game, DateTime? now = null) =>
        RequestRunner.Run(RequestFormat.Parse(text), game, now ?? Now);

    private sealed class Box : IDisposable
    {
        public readonly string Root = Path.Combine(Path.GetTempPath(), "base-req-" + Guid.NewGuid().ToString("N"));
        public string Requests => Path.Combine(Root, "maiServer", "requests");
        public string Results => Path.Combine(Root, "maiServer", "results");
        public readonly RequestBox It;
        public Box() { It = new RequestBox(Root); Directory.CreateDirectory(Requests); }
        public string Drop(string name, string text, DateTime? written = null)
        {
            var p = Path.Combine(Requests, name + ".req");
            File.WriteAllText(p, text);
            File.SetLastWriteTimeUtc(p, written ?? Now.AddSeconds(-30));
            return p;
        }
        public JsonElement Result(string id) => JsonDocument.Parse(File.ReadAllText(Path.Combine(Results, id + ".json"))).RootElement;
        public void Dispose() { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }

    public static (string Name, Action Body)[] All => new (string Name, Action Body)[]
    {
        ("a kick names a connection; a ban names ids, and may name the connection to kick now", () =>
        {
            var k = RequestFormat.Parse(Req("kick", peer: "4417228871230"));
            Check.Equal(ActionKind.Kick, k.Kind);
            Check.Equal(4417228871230L, k.Peer);
            Check.Equal(new DateTime(2026, 9, 25, 18, 5, 0, DateTimeKind.Utc), k.Expires);
            var b = RequestFormat.Parse(Req("ban", peer: "-7", targets: new[] { "Steam_76561198073476969", "Xbox_123", "Steam_76561198073476969" }));
            Check.Equal("Steam_9", RequestFormat.Parse(Req("kick", peer: "5", expect: "Steam_9")).Expect);
            Check.Equal(-7L, b.Peer);
            Check.Equal("Steam_76561198073476969,Xbox_123", string.Join(",", b.Targets));
            foreach (var ok in new[] { "Steam_1", "Xbox_1", "PlayStation_1", "Nintendo_1", "GameCenter_1" })
                Check.Equal(ActionKind.Unadmin, RequestFormat.Parse(Req("unadmin", targets: new[] { ok })).Kind, ok);
            Check.Equal("playfab/D0B1A0", RequestFormat.Parse(Req("ban", peer: "5", targets: new[] { "Steam_1" }, expect: "playfab/D0B1A0")).Expect);
            // Windows line ends are tolerated.
            Check.Equal(ActionKind.Kick, RequestFormat.Parse(Req("kick", peer: "5").Replace("\n", "\r\n")).Kind);
        }),

        ("a request is only whole once its end line has arrived, however it was cut", () =>
        {
            var full = Req("ban", peer: "42", targets: new[] { "Steam_1", "Steam_2" });
            for (var cut = 0; cut < full.Length - 1; cut++)
                Check.Equal("no end line: not all of it has arrived", Refusal(full.Substring(0, cut)), "cut at " + cut);
            Check.Equal(2, RequestFormat.Parse(full.TrimEnd('\n')).Targets.Count);
            Check.Equal("a line that is not key=value", Refusal("end\n" + full));
        }),

        ("nothing but a platform id can reach the game's lists", () =>
        {
            foreach (var bad in new[] { "Steam_", "_123", "Steam_123 456", "Steam_1;x", "../Steam_1", "Steam_1\rSteam_2", "Steam__1", "7656119807347696", "Steam_" + new string('1', 65), "Foo_1", "steam_1", "V_7656", "PlayFab_1", "XboxOne_1" })
                Check.Equal("a target that is not a platform id", Refusal(Req("ban", targets: new[] { bad })), bad);
        }),

        ("every rule of the format is enforced", () =>
        {
            Check.Equal("not a version 1 request", Refusal(Req("kick", peer: "5", v: "2")));
            Check.Equal("no usable id", Refusal(Req("kick", id: "a/b", peer: "5")));
            Check.Equal("no usable id", Refusal(Req("kick", id: new string('a', 65), peer: "5")));
            Check.Equal("an unknown action", Refusal(Req("op", peer: "5")));
            Check.Equal("no usable expiry", Refusal(Req("kick", peer: "5", expires: "soon")));
            Check.Equal("no usable expiry", Refusal(Req("kick", peer: "5", expires: "2026-09-25 18:05:00")));
            Check.Equal("a peer that is not a connection id", Refusal(Req("kick", peer: "0")));
            Check.Equal("a peer that is not a connection id", Refusal(Req("kick", peer: "12a")));
            Check.Equal("a peer that is not a connection id", Refusal(Req("kick", peer: "99999999999999999999")));
            Check.Equal("kick without a peer", Refusal(Req("kick")));
            Check.Equal("kick takes no targets", Refusal(Req("kick", peer: "5", targets: new[] { "Steam_1" })));
            Check.Equal("ban without a target", Refusal(Req("ban", peer: "5")));
            Check.Equal("unban takes no peer", Refusal(Req("unban", peer: "5", targets: new[] { "Steam_1" })));
            Check.Equal("admin takes no peer", Refusal(Req("admin", peer: "5", targets: new[] { "Steam_1" })));
            Check.Equal("more than 4 targets", Refusal(Req("ban", targets: new[] { "Steam_1", "Steam_2", "Steam_3", "Steam_4", "Steam_5" })));
            Check.Equal("an unknown key", Refusal(Req("kick", peer: "5", extra: "note=hi\n")));
            Check.Equal("a key given twice: action", Refusal(Req("kick", peer: "5", extra: "action=ban\n")));
            Check.Equal("a line that is not key=value", Refusal(Req("kick", peer: "5", extra: "hello\n")));
            Check.Equal("a line that is not key=value", Refusal("=1\n" + Req("kick", peer: "5")));
            Check.Equal("an expect that is not a platform or network id", Refusal(Req("kick", peer: "5", expect: "bob")));
            Check.Equal("an expect that is not a platform or network id", Refusal(Req("kick", peer: "5", expect: "playfab/a b")));
            Check.Equal("ban takes no expect without a peer", Refusal(Req("ban", targets: new[] { "Steam_1" }, expect: "Steam_1")));
        }),

        ("an expired request is refused, and so is one valid too far ahead; the game is not touched", () =>
        {
            var g = new FakeGame();
            var o = Run(Req("ban", peer: "42", targets: new[] { "Steam_1" }), g, new DateTime(2026, 9, 25, 18, 5, 1, DateTimeKind.Utc));
            Check.Equal("expired", o.Code);
            Check.Equal(false, o.Ok);
            Check.Equal("invalid", Run(Req("kick", peer: "42", expires: "2026-09-25T18:10:01Z"), g).Code);
            Check.Equal(0, g.Calls.Count);
            // The last second still counts, and so does exactly ten minutes ahead.
            Check.Equal("done", Run(Req("kick", peer: "42", expires: "2026-09-25T18:10:00Z"), g).Code);
            g.Connected[42] = FakeGame.Id("Steam_1");
            Check.Equal("done", Run(Req("kick", peer: "42"), g, new DateTime(2026, 9, 25, 18, 5, 0, DateTimeKind.Utc)).Code);
        }),

        ("kick says when nobody is connected by that id, or someone else is", () =>
        {
            var g = new FakeGame();
            Check.Equal("someone_else", Run(Req("kick", peer: "42", expect: "Steam_2"), g).Code);
            Check.Equal("someone_else", Run(Req("kick", peer: "42", expect: "playfab/B2"), g).Code);
            Check.Equal(0, g.Calls.Count);
            // By network account: a crossplay player who changed their claimed id is still who was meant.
            g.Connected[42] = FakeGame.Id("Steam_9", "playfab/A1");
            Check.Equal("kicked", Run(Req("kick", peer: "42", expect: "playfab/A1"), g).Detail);
            g.Connected[42] = FakeGame.Id("Steam_1", "playfab/A1");
            g.Calls.Clear();
            Check.Equal("kicked", Run(Req("kick", peer: "42", expect: "Steam_1"), g).Detail);
            var gone = Run(Req("kick", peer: "42"), g);
            Check.Equal("not_connected", gone.Code);
            Check.Equal(false, gone.Ok);
            Check.Equal("kick 42", string.Join("|", g.Calls));
        }),

        ("ban lists every id, and kicks the connection now only if it is one of them", () =>
        {
            var g = new FakeGame();
            g.Connected[7] = FakeGame.Id("Xbox_9", "playfab/C3");
            var o = Run(Req("ban", peer: "42", targets: new[] { "Steam_1", "Xbox_2" }), g);
            Check.Equal("add Banned Steam_1|add Banned Xbox_2|kick 42", string.Join("|", g.Calls));
            Check.Equal("banned and kicked", o.Detail);
            Check.Equal(true, o.Ok);
            g.Calls.Clear();
            Check.Equal("banned", Run(Req("ban", peer: "7", targets: new[] { "Steam_3" }), g).Detail);
            Check.That(!g.Calls.Contains("kick 7"), "Xbox_9 was not the one banned");
            // Named by network account, a ban kicks the one meant whatever id they claim now.
            Check.Equal("banned and kicked", Run(Req("ban", peer: "7", targets: new[] { "Steam_4" }, expect: "playfab/C3"), g).Detail);
            Check.Equal("already banned", Run(Req("ban", targets: new[] { "Steam_1" }), g).Detail);
            Check.Equal("unbanned", Run(Req("unban", targets: new[] { "Xbox_2" }), g).Detail);
            Check.Equal("was not banned", Run(Req("unban", targets: new[] { "Xbox_2" }), g).Detail);
        }),

        ("the game's own check decides: all or nothing, and what was added is taken back", () =>
        {
            var g = new FakeGame();
            g.Unrecognised.Add("Xbox_7");
            var ban = Run(Req("ban", peer: "42", targets: new[] { "Steam_1", "Xbox_7" }), g);
            Check.Equal("not_recognised", ban.Code);
            Check.Equal(false, ban.Ok);
            Check.That(!g.Calls.Contains("kick 42"), "no kick on a ban that does not hold");
            Check.That(g.Lists[GameList.Banned].Count == 0, "Steam_1 taken back: " + string.Join(",", g.Lists[GameList.Banned]));
            g.Lists[GameList.Admin].Add("Steam_5");
            Check.Equal("not_recognised", Run(Req("admin", targets: new[] { "Steam_5", "Xbox_7" }), g).Code);
            Check.That(g.Lists[GameList.Admin].Contains("Steam_5"), "an admin who was already there stays");
        }),

        ("an unban or admin removal the game still sees through another form says so", () =>
        {
            var g = new FakeGame();
            g.Stuck.Add("Steam_5");
            var u = Run(Req("unban", targets: new[] { "Steam_5" }), g);
            Check.Equal("still_listed", u.Code);
            Check.Equal(false, u.Ok);
            Check.Equal("still_listed", Run(Req("unadmin", targets: new[] { "Steam_5" }), g).Code);
        }),

        ("an admin change is sent to every connected game at once", () =>
        {
            var g = new FakeGame();
            Check.Equal("made admin", Run(Req("admin", targets: new[] { "Steam_1" }), g).Detail);
            Check.Equal("add Admin Steam_1|send admin list", string.Join("|", g.Calls));
            Check.Equal("already admin", Run(Req("admin", targets: new[] { "Steam_1" }), g).Detail);
            g.Calls.Clear();
            Check.Equal("no longer admin", Run(Req("unadmin", targets: new[] { "Steam_1" }), g).Detail);
            Check.Equal("remove Admin Steam_1|send admin list", string.Join("|", g.Calls));
            Check.Equal("was not admin", Run(Req("unadmin", targets: new[] { "Steam_1" }), g).Detail);
        }),

        ("a request is answered in results/ and removed from requests/", () =>
        {
            using var b = new Box();
            var g = new FakeGame();
            var p = b.Drop("r1", Req("kick", peer: "42"));
            Check.Equal(1, b.It.Process(g, Now));
            Check.That(!File.Exists(p), "request removed");
            var r = b.Result("r1");
            Check.Equal("r1", r.GetProperty("id").GetString());
            Check.Equal(true, r.GetProperty("ok").GetBoolean());
            Check.Equal("done", r.GetProperty("code").GetString());
            Check.Equal("kicked", r.GetProperty("detail").GetString());
            Check.Equal("2026-09-25T18:00:00Z", r.GetProperty("at").GetString());
            Check.That(!Directory.GetFiles(b.Results, "*.tmp").Any(), "no leftover");
        }),

        ("a request already answered is never run twice", () =>
        {
            using var b = new Box();
            var g = new FakeGame();
            b.Drop("r1", Req("kick", peer: "42"));
            b.It.Process(g, Now);
            var again = b.Drop("r1", Req("kick", peer: "42"));
            g.Connected[42] = FakeGame.Id("Steam_1");
            Check.Equal(0, b.It.Process(g, Now));
            Check.That(!File.Exists(again), "the repeat is removed");
            Check.Equal("kick 42", string.Join("|", g.Calls));
            Check.Equal("kicked", b.Result("r1").GetProperty("detail").GetString());
        }),

        ("a request that does not parse yet may still be arriving; after the grace it is answered as invalid", () =>
        {
            using var b = new Box();
            var p = b.Drop("r1", "v=1\nid=r1\naction=kick\npeer=42\nexpires=2026-09-25T18:05:00Z\n", written: Now.AddSeconds(-9));
            Check.Equal(0, b.It.Process(new FakeGame(), Now));
            Check.That(File.Exists(p), "left for the next look");
            File.SetLastWriteTimeUtc(p, Now.AddSeconds(-10));
            Check.Equal(1, b.It.Process(new FakeGame(), Now));
            Check.That(!File.Exists(p), "answered");
            Check.Equal("invalid", b.Result("r1").GetProperty("code").GetString());
        }),

        ("a request's id must be its file name", () =>
        {
            using var b = new Box();
            var g = new FakeGame();
            b.Drop("r2", Req("kick", id: "r1", peer: "42"));
            b.It.Process(g, Now);
            Check.Equal("an id that does not match its file name", b.Result("r2").GetProperty("detail").GetString());
            Check.Equal(0, g.Calls.Count);
            Check.That(!File.Exists(Path.Combine(b.Results, "r1.json")), "nothing answered under another name");
        }),

        ("switched off, every request is answered and none carried out", () =>
        {
            using var b = new Box();
            b.Drop("r1", Req("kick", peer: "42"));
            b.It.Process(null, Now);
            var r = b.Result("r1");
            Check.Equal("off", r.GetProperty("code").GetString());
            Check.Equal(false, r.GetProperty("ok").GetBoolean());
        }),

        ("a few at a time, oldest first, and other files are left alone", () =>
        {
            using var b = new Box();
            var g = new FakeGame();
            // Written in reverse name order: arrival decides, not the name.
            for (var i = 0; i < 10; i++) { g.Connected[100 + i] = FakeGame.Id("Steam_1"); b.Drop("r" + i, Req("kick", id: "r" + i, peer: (100 + i).ToString()), Now.AddSeconds(-100 - i)); }
            File.WriteAllText(Path.Combine(b.Requests, "notes.txt"), "hi");
            Check.Equal(RequestBox.MaxPerLook, b.It.Process(g, Now));
            Check.Equal("kick 109|kick 108|kick 107|kick 106|kick 105|kick 104|kick 103|kick 102", string.Join("|", g.Calls));
            Check.Equal(2, b.It.Process(g, Now));
            Check.That(File.Exists(Path.Combine(b.Requests, "notes.txt")), "not ours to delete");
        }),

        ("results are kept an hour", () =>
        {
            using var b = new Box();
            b.Drop("r1", Req("kick", peer: "42"));
            b.It.Process(new FakeGame(), Now);
            var r = Path.Combine(b.Results, "r1.json");
            File.SetLastWriteTimeUtc(r, Now - RequestBox.KeepResults);
            b.It.Process(new FakeGame(), Now);
            Check.That(File.Exists(r), "an hour exactly is kept");
            File.SetLastWriteTimeUtc(r, Now - RequestBox.KeepResults - TimeSpan.FromSeconds(1));
            b.It.Process(new FakeGame(), Now);
            Check.That(!File.Exists(r), "older is pruned");
        }),

        ("no requests folder yet: nothing happens, nothing is created", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "base-req-" + Guid.NewGuid().ToString("N"));
            Check.Equal(0, new RequestBox(root).Process(new FakeGame(), Now));
            Check.That(!Directory.Exists(root), "nothing created");
        }),
        ("a request the game throws on is answered failed, and the rest still run", () =>
        {
            using var b = new Box();
            var g = new FakeGame { Throw = new System.Reflection.TargetInvocationException(new InvalidOperationException("no peer")) };
            b.Drop("r1", Req("kick", id: "r1", peer: "42"), Now.AddSeconds(-20));
            b.Drop("r2", Req("admin", id: "r2", targets: new[] { "Steam_1" }), Now.AddSeconds(-19));
            Check.Equal(2, b.It.Process(g, Now));
            var r1 = b.Result("r1");
            Check.Equal("failed", r1.GetProperty("code").GetString());
            Check.Equal("the game refused: InvalidOperationException: no peer", r1.GetProperty("detail").GetString());
            Check.Equal("done", b.Result("r2").GetProperty("code").GetString());
            Check.That(!Directory.GetFiles(b.Requests).Any(), "nothing left");
        }),

        ("a request claimed but never answered is answered interrupted, never run again", () =>
        {
            using var b = new Box();
            var g = new FakeGame();
            File.WriteAllText(Path.Combine(b.Requests, "r1.run"), Req("kick", peer: "42"));
            Check.Equal(1, b.It.Process(g, Now));
            Check.Equal("interrupted", b.Result("r1").GetProperty("code").GetString());
            Check.Equal(0, g.Calls.Count);
            Check.That(!File.Exists(Path.Combine(b.Requests, "r1.run")), "cleared");
        }),

        ("a file with a name no host writes is removed, unanswered", () =>
        {
            using var b = new Box();
            var name = new string('a', 70);
            var p = b.Drop(name, Req("kick", id: name, peer: "42"));
            File.WriteAllText(Path.Combine(b.Requests, "x.y.run"), "junk");
            Check.Equal(0, b.It.Process(new FakeGame(), Now));
            Check.That(!File.Exists(p), "removed");
            Check.That(!Directory.GetFiles(b.Requests).Any(), "the odd .run too");
            Check.That(!Directory.GetFiles(b.Results).Any(), "no answer written");
        }),

        ("leftover temporary answers are pruned with the rest", () =>
        {
            using var b = new Box();
            Directory.CreateDirectory(b.Results);
            var tmp = Path.Combine(b.Results, "r9.json.tmp");
            File.WriteAllText(tmp, "{");
            File.SetLastWriteTimeUtc(tmp, Now - RequestBox.KeepResults - TimeSpan.FromSeconds(1));
            b.It.Process(new FakeGame(), Now);
            Check.That(!File.Exists(tmp), "pruned");
        }),
        ("a claimed request already answered is only cleared: a real answer is never overwritten", () =>
        {
            using var b = new Box();
            var g = new FakeGame();
            b.Drop("r1", Req("kick", peer: "42"));
            b.It.Process(g, Now);
            File.WriteAllText(Path.Combine(b.Requests, "r1.run"), Req("kick", peer: "42"));
            b.It.Process(g, Now);
            Check.Equal("done", b.Result("r1").GetProperty("code").GetString());
            Check.That(!File.Exists(Path.Combine(b.Requests, "r1.run")), "cleared");
        }),

        ("the game's exception message is one line in the answer and the log", () =>
        {
            Check.Equal("a b c", RequestBox.OneLine("a\nb\u2028c"));
            Check.Equal(300, RequestBox.OneLine(new string('x', 400)).Length);
        }),
    };
}
