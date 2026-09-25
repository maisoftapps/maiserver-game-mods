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

    private static string Req(string action, string id = "r1", string? peer = null, string[]? targets = null, string expires = "2026-09-25T18:05:00Z", string v = "1") =>
        string.Join("\n", new[] { "v=" + v, "id=" + id, "action=" + action }
            .Concat(peer == null ? Array.Empty<string>() : new[] { "peer=" + peer })
            .Concat((targets ?? Array.Empty<string>()).Select(t => "target=" + t))
            .Concat(new[] { "expires=" + expires })) + "\n";

    private static string Refusal(string text)
    {
        try { RequestFormat.Parse(text); }
        catch (FormatException e) { return e.Message; }
        throw new Exception("expected a refusal for:\n" + text);
    }

    /// <summary>Records every call, and answers Kick by whether the peer is "connected".</summary>
    private sealed class FakeGame : IServerActions
    {
        public readonly List<string> Calls = new List<string>();
        public readonly HashSet<long> Connected = new HashSet<long> { 42 };
        public readonly HashSet<string> Banned = new HashSet<string>();
        public readonly HashSet<string> Admins = new HashSet<string>();
        public bool Kick(long peer) { Calls.Add("kick " + peer); return Connected.Remove(peer); }
        public bool Ban(string t) { Calls.Add("ban " + t); return Banned.Add(t); }
        public bool Unban(string t) { Calls.Add("unban " + t); return Banned.Remove(t); }
        public bool Admin(string t) { Calls.Add("admin " + t); return Admins.Add(t); }
        public bool Unadmin(string t) { Calls.Add("unadmin " + t); return Admins.Remove(t); }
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
            Check.Equal(-7L, b.Peer);
            Check.Equal("Steam_76561198073476969,Xbox_123", string.Join(",", b.Targets));
            Check.Equal(ActionKind.Unadmin, RequestFormat.Parse(Req("unadmin", targets: new[] { "PlayFab_ABC123" })).Kind);
            // Windows line ends are tolerated.
            Check.Equal(ActionKind.Kick, RequestFormat.Parse(Req("kick", peer: "5").Replace("\n", "\r\n")).Kind);
        }),

        ("nothing but a platform id can reach the game's lists", () =>
        {
            foreach (var bad in new[] { "Steam_", "_123", "Steam_123 456", "Steam_1;x", "../Steam_1", "Steam_1\rSteam_2", "Steam__1", "7656119807347696", "Steam_" + new string('1', 65) })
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
            Check.Equal("an unknown key", Refusal(Req("kick", peer: "5") + "note=hi\n"));
            Check.Equal("a key given twice: action", Refusal(Req("kick", peer: "5") + "action=ban\n"));
            Check.Equal("a line that is not key=value", Refusal(Req("kick", peer: "5") + "hello\n"));
            Check.Equal("a line that is not key=value", Refusal("=1\n" + Req("kick", peer: "5")));
        }),

        ("an expired request is refused, and the game is not touched", () =>
        {
            var g = new FakeGame();
            var o = Run(Req("ban", peer: "42", targets: new[] { "Steam_1" }), g, new DateTime(2026, 9, 25, 18, 5, 1, DateTimeKind.Utc));
            Check.Equal("expired", o.Code);
            Check.Equal(false, o.Ok);
            Check.Equal(0, g.Calls.Count);
            // The last second still counts.
            Check.Equal("done", Run(Req("kick", peer: "42"), g, new DateTime(2026, 9, 25, 18, 5, 0, DateTimeKind.Utc)).Code);
        }),

        ("kick says when nobody is connected by that id", () =>
        {
            var g = new FakeGame();
            Check.Equal("kicked", Run(Req("kick", peer: "42"), g).Detail);
            var gone = Run(Req("kick", peer: "42"), g);
            Check.Equal("not_connected", gone.Code);
            Check.Equal(false, gone.Ok);
        }),

        ("ban lists every id and kicks the connection now", () =>
        {
            var g = new FakeGame();
            var o = Run(Req("ban", peer: "42", targets: new[] { "Steam_1", "Xbox_2" }), g);
            Check.Equal("ban Steam_1|ban Xbox_2|kick 42", string.Join("|", g.Calls));
            Check.Equal("banned and kicked", o.Detail);
            Check.Equal(true, o.Ok);
            Check.Equal("already banned", Run(Req("ban", targets: new[] { "Steam_1" }), g).Detail);
            Check.Equal("unbanned", Run(Req("unban", targets: new[] { "Xbox_2" }), g).Detail);
            Check.Equal("was not banned", Run(Req("unban", targets: new[] { "Xbox_2" }), g).Detail);
        }),

        ("an admin change is sent to every connected game at once", () =>
        {
            var g = new FakeGame();
            Check.Equal("made admin", Run(Req("admin", targets: new[] { "Steam_1" }), g).Detail);
            Check.Equal("admin Steam_1|send admin list", string.Join("|", g.Calls));
            Check.Equal("already admin", Run(Req("admin", targets: new[] { "Steam_1" }), g).Detail);
            g.Calls.Clear();
            Check.Equal("no longer admin", Run(Req("unadmin", targets: new[] { "Steam_1" }), g).Detail);
            Check.Equal("unadmin Steam_1|send admin list", string.Join("|", g.Calls));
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
            g.Connected.Add(42);
            Check.Equal(0, b.It.Process(g, Now));
            Check.That(!File.Exists(again), "the repeat is removed");
            Check.Equal("kick 42", string.Join("|", g.Calls));
            Check.Equal("kicked", b.Result("r1").GetProperty("detail").GetString());
        }),

        ("a request that does not parse yet may still be arriving; after the grace it is answered as invalid", () =>
        {
            using var b = new Box();
            var p = b.Drop("r1", "v=1\nid=r1\nact", written: Now.AddSeconds(-9));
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

        ("a few at a time, oldest name first, and other files are left alone", () =>
        {
            using var b = new Box();
            var g = new FakeGame();
            for (var i = 0; i < 10; i++) { g.Connected.Add(100 + i); b.Drop("r" + i, Req("kick", id: "r" + i, peer: (100 + i).ToString())); }
            File.WriteAllText(Path.Combine(b.Requests, "notes.txt"), "hi");
            Check.Equal(RequestBox.MaxPerLook, b.It.Process(g, Now));
            Check.Equal("kick 100|kick 101|kick 102|kick 103|kick 104|kick 105|kick 106|kick 107", string.Join("|", g.Calls));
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
    };
}
