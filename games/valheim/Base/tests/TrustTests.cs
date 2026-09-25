using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MaiServer.Mods.Testing;
using MaiServer.Valheim.Base;

/// <summary>Trusted joins: the list file, the two join moments, and the trust and untrust requests.</summary>
internal static class TrustTests
{
    private static readonly DateTime Now = new DateTime(2026, 9, 25, 18, 0, 0, DateTimeKind.Utc);
    private const string Yorik = "playfab/D0B1A0E754455A43";

    private static string Req(string action, string? peer = null, string? expect = null, string[]? targets = null) =>
        string.Join("\n", new[] { "v=1", "id=t1", "action=" + action }
            .Concat(peer == null ? Array.Empty<string>() : new[] { "peer=" + peer })
            .Concat(expect == null ? Array.Empty<string>() : new[] { "expect=" + expect })
            .Concat((targets ?? Array.Empty<string>()).Select(t => "target=" + t))
            .Concat(new[] { "expires=2026-09-25T18:05:00Z", "end" })) + "\n";

    private static string Refusal(string text)
    {
        try { RequestFormat.Parse(text); }
        catch (FormatException e) { return e.Message; }
        throw new Exception("expected a refusal for:\n" + text);
    }

    private sealed class Game : IServerActions
    {
        public readonly Dictionary<long, PeerIdentity> Connected = new Dictionary<long, PeerIdentity>
        {
            [42] = new PeerIdentity("Steam_1", Yorik, Yorik),
        };
        public readonly List<string> Calls = new List<string>();
        public PeerIdentity? IdentityOf(long peer) => Connected.TryGetValue(peer, out var id) ? id : null;
        public bool Kick(long peer) { Calls.Add("kick " + peer); return true; }
        public bool Add(GameList l, string t) { Calls.Add("add " + t); return true; }
        public bool Remove(GameList l, string t) { Calls.Add("remove " + t); return true; }
        public bool Listed(GameList l, string t) => true;
        public void SendAdminList() => Calls.Add("send admin list");
    }

    private sealed class Memory : ITrustList
    {
        public readonly HashSet<string> Keys = new HashSet<string>();
        public bool Contains(string key) => Keys.Contains(key);
        public bool Add(string key) => Keys.Add(key);
        public bool Remove(string key) => Keys.Remove(key);
    }

    private static Outcome Run(string text, Game g, ITrustList? trust) => RequestRunner.Run(RequestFormat.Parse(text), g, Now, trust);

    private sealed class Dir : IDisposable
    {
        public readonly string Root = Path.Combine(Path.GetTempPath(), "base-trust-" + Guid.NewGuid().ToString("N"));
        public readonly TrustFile File;
        public Dir() => File = new TrustFile(Root);
        public void Dispose() { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }

    public static (string Name, Action Body)[] All => new (string Name, Action Body)[]
    {
        ("a trust key is an account the network connected, never a claimed crossplay id", () =>
        {
            Check.That(TrustKeys.IsKey(Yorik), Yorik);
            Check.That(TrustKeys.IsKey("Steam_76561198073476969"), "a SteamID from a Steam connection");
            foreach (var bad in new[] { "", "playfab/", "Xbox_123", "Steam_abc", "playfab/A\nSteam_1", "Steam_1 ", " playfab/A", "PlayStation_1", "playfab/A/B" })
                Check.That(!TrustKeys.IsKey(bad), bad);
            Check.That(!TrustKeys.IsKey(null), "null");
        }),

        ("trust names a connection and the account the host saw on it", () =>
        {
            var r = RequestFormat.Parse(Req("trust", peer: "42", expect: Yorik));
            Check.Equal(ActionKind.Trust, r.Kind);
            Check.Equal(42L, r.Peer);
            Check.Equal(Yorik, r.Expect);
            Check.Equal("trust without a peer", Refusal(Req("trust", expect: Yorik)));
            Check.Equal("trust without an expect that is an account (playfab/… or Steam_…)", Refusal(Req("trust", peer: "42")));
            // A crossplay player's claimed id is not an account.
            Check.Equal("trust without an expect that is an account (playfab/… or Steam_…)", Refusal(Req("trust", peer: "42", expect: "Xbox_1")));
            Check.Equal("trust takes no targets", Refusal(Req("trust", peer: "42", expect: Yorik, targets: new[] { "Steam_1" })));
        }),

        ("untrust takes accounts; the game's lists still take platform ids only", () =>
        {
            var r = RequestFormat.Parse(Req("untrust", targets: new[] { Yorik, "Steam_7" }));
            Check.Equal(ActionKind.Untrust, r.Kind);
            Check.Equal(Yorik + "|Steam_7", string.Join("|", r.Targets));
            Check.Equal("a target that is not an account (playfab/… or Steam_…)", Refusal(Req("untrust", targets: new[] { "Xbox_1" })));
            Check.Equal("untrust takes no peer", Refusal(Req("untrust", peer: "42", targets: new[] { Yorik })));
            Check.Equal("untrust without a target", Refusal(Req("untrust")));
            // An account is not something the game's ban or admin list can hold.
            Check.Equal("a target that is not a platform id", Refusal(Req("ban", targets: new[] { Yorik })));
            Check.Equal("a target that is not a platform id", Refusal(Req("admin", targets: new[] { Yorik })));
            Check.Equal("a target that is not a platform id", Refusal(Req("untrust", targets: new[] { "Foo_1" })));
        }),

        ("trust records the connection's account, and only if it is who the host saw", () =>
        {
            var g = new Game();
            var t = new Memory();
            var o = Run(Req("trust", peer: "42", expect: Yorik), g, t);
            Check.Equal("done", o.Code);
            Check.Equal("trusted", o.Detail);
            Check.Equal(Yorik, t.Keys.Single());
            Check.Equal("already trusted", Run(Req("trust", peer: "42", expect: Yorik), g, t).Detail);
            Check.Equal(0, g.Calls.Count);

            // The same connection id, someone else's account now.
            g.Connected[42] = new PeerIdentity("Steam_1", "playfab/OTHER", "playfab/OTHER");
            t.Keys.Clear();
            Check.Equal("someone_else", Run(Req("trust", peer: "42", expect: Yorik), g, t).Code);
            Check.Equal(0, t.Keys.Count);
        }),

        ("a connection that claims the host's id but came in on another account is not trusted", () =>
        {
            var g = new Game();
            // Their game claims Steam_1; the account the network connected is theirs.
            g.Connected[42] = new PeerIdentity("Steam_1", "playfab/POSER", "playfab/POSER");
            var t = new Memory();
            Check.Equal("someone_else", Run(Req("trust", peer: "42", expect: "Steam_1"), g, t).Code);
            Check.Equal(0, t.Keys.Count);
        }),

        ("trust refuses nobody, and a connection with no account to check", () =>
        {
            var g = new Game();
            var t = new Memory();
            Check.Equal("not_connected", Run(Req("trust", peer: "43", expect: Yorik), g, t).Code);
            g.Connected[42] = new PeerIdentity("Steam_1", "", "");
            Check.Equal("not_trustable", Run(Req("trust", peer: "42", expect: "Steam_1"), g, t).Code);
            Check.Equal(0, t.Keys.Count);
        }),

        ("with trusted joins off, trust and untrust are answered off", () =>
        {
            var g = new Game();
            Check.Equal("off", Run(Req("trust", peer: "42", expect: Yorik), g, null).Code);
            Check.Equal("off", Run(Req("untrust", targets: new[] { Yorik }), g, null).Code);
        }),

        ("untrust takes the account off, and says when it was not there", () =>
        {
            var g = new Game();
            var t = new Memory();
            t.Keys.Add(Yorik);
            Check.Equal("no longer trusted", Run(Req("untrust", targets: new[] { Yorik }), g, t).Detail);
            Check.Equal(0, t.Keys.Count);
            Check.Equal("was not trusted", Run(Req("untrust", targets: new[] { Yorik }), g, t).Detail);
        }),

        ("the request box hands the list through, and answers off without one", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "base-trust-box-" + Guid.NewGuid().ToString("N"));
            try
            {
                var box = new RequestBox(root);
                var requests = Path.Combine(root, "maiServer", "requests");
                Directory.CreateDirectory(requests);
                void Drop(string id, string text)
                {
                    var p = Path.Combine(requests, id + ".req");
                    File.WriteAllText(p, text.Replace("id=t1", "id=" + id));
                    File.SetLastWriteTimeUtc(p, Now.AddSeconds(-30));
                }
                string Code(string id) => JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "maiServer", "results", id + ".json"))).RootElement.GetProperty("code").GetString()!;
                var t = new Memory();
                Drop("a", Req("trust", peer: "42", expect: Yorik));
                box.Process(new Game(), Now, null, t);
                Check.Equal("done", Code("a"));
                Check.That(t.Contains(Yorik), "trusted");
                Drop("b", Req("untrust", targets: new[] { Yorik }));
                box.Process(new Game(), Now);
                Check.Equal("off", Code("b"));
                Check.That(t.Contains(Yorik), "still trusted");
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }),

        ("the file: none is nobody; add writes it with a header; remove takes every copy", () =>
        {
            using var d = new Dir();
            d.File.Refresh();
            Check.Equal(0, d.File.Count);
            Check.Equal(false, d.File.Remove(Yorik));
            Check.That(!File.Exists(d.File.Location), "no file made by a remove");
            Check.Equal(true, d.File.Add(Yorik));
            Check.Equal(false, d.File.Add(Yorik));
            Check.That(d.File.Contains(Yorik), "in memory at once");
            var text = File.ReadAllText(d.File.Location);
            Check.That(text.StartsWith("// Players who join"), text);
            Check.That(text.EndsWith("\n" + Yorik + "\n"), text);
            Check.That(d.File.Location.EndsWith(Path.Combine("maiServer", "trusted.txt")), d.File.Location);
            Check.That(!File.Exists(d.File.Location + ".tmp"), "no leftover");

            File.AppendAllText(d.File.Location, "  " + Yorik + "  \r\n");
            Check.Equal(true, d.File.Remove(Yorik));
            Check.That(!d.File.Contains(Yorik), "gone from memory");
            Check.That(!File.ReadAllText(d.File.Location).Contains(Yorik), "every copy gone from the file");
        }),

        ("a hand edit counts at the next refresh, and a change never writes over one", () =>
        {
            using var d = new Dir();
            d.File.Add(Yorik);
            File.WriteAllText(d.File.Location, "// mine\nSteam_7\nnot a key\n");
            File.SetLastWriteTimeUtc(d.File.Location, Now.AddMinutes(5));
            d.File.Refresh();
            Check.That(!d.File.Contains(Yorik), "removed by hand");
            Check.That(d.File.Contains("Steam_7"), "added by hand");
            Check.That(!d.File.Contains("not a key"), "a line that is not a key counts for nothing");

            // Edited again, and not refreshed: the add reads the disk first.
            File.WriteAllText(d.File.Location, "// mine\nSteam_7\nnot a key\nSteam_8\n");
            d.File.Add(Yorik);
            Check.Equal("// mine\nSteam_7\nnot a key\nSteam_8\n" + Yorik + "\n", File.ReadAllText(d.File.Location));
            Check.That(d.File.Contains("Steam_8"), "the hand edit is in memory too");
        }),

        ("the file taken away is nobody trusted", () =>
        {
            using var d = new Dir();
            d.File.Add(Yorik);
            File.Delete(d.File.Location);
            d.File.Refresh();
            Check.That(!d.File.Contains(Yorik), "gone");
        }),

        ("the gate: a trusted account skips the password at the handshake and at its reply", () =>
        {
            var t = new Memory();
            t.Keys.Add(Yorik);
            var gate = new TrustGate(t) { On = true };
            var conn = new object();
            Check.Equal(true, gate.Handshake(conn, Yorik, Now));
            Check.Equal(true, gate.PeerInfo(conn, Yorik, Now.AddSeconds(3)));
            // Used once: a second reply on the same connection is asked for the password.
            Check.Equal(false, gate.PeerInfo(conn, Yorik, Now.AddSeconds(4)));
        }),

        ("the gate: nobody else, and never a reply that was not waived at its own handshake", () =>
        {
            var t = new Memory();
            t.Keys.Add(Yorik);
            var gate = new TrustGate(t) { On = true };
            var a = new object();
            var b = new object();
            Check.Equal(false, gate.Handshake(a, "playfab/OTHER", Now));
            Check.Equal(false, gate.PeerInfo(a, "playfab/OTHER", Now));
            // A reply with no handshake of its own, even from a trusted account.
            Check.Equal(false, gate.PeerInfo(b, Yorik, Now));
            // Waived as one account, replying as another (trusted too, so only the match refuses it).
            Check.Equal(true, gate.Handshake(a, Yorik, Now));
            t.Keys.Add("playfab/OTHER");
            Check.Equal(false, gate.PeerInfo(a, "playfab/OTHER", Now));
            t.Keys.Remove("playfab/OTHER");
            Check.Equal(false, gate.Handshake(a, "", Now));
            Check.Equal(false, gate.Handshake(a, "Xbox_1", Now));
        }),

        ("the gate: untrusted between the two moments, too late, or switched off is asked for the password", () =>
        {
            var t = new Memory();
            t.Keys.Add(Yorik);
            var gate = new TrustGate(t) { On = true };
            var conn = new object();
            gate.Handshake(conn, Yorik, Now);
            t.Keys.Clear();
            Check.Equal(false, gate.PeerInfo(conn, Yorik, Now));

            t.Keys.Add(Yorik);
            gate.Handshake(conn, Yorik, Now);
            Check.Equal(false, gate.PeerInfo(conn, Yorik, Now + TrustGate.WaiverLasts + TimeSpan.FromSeconds(1)));

            gate.Handshake(conn, Yorik, Now);
            gate.On = false;
            Check.Equal(false, gate.PeerInfo(conn, Yorik, Now));
            Check.Equal(false, gate.Handshake(conn, Yorik, Now));
            Check.Equal(0, gate.Waiting);
        }),

        ("the gate forgets waivers nobody replied to", () =>
        {
            var t = new Memory();
            t.Keys.Add(Yorik);
            var gate = new TrustGate(t) { On = true };
            for (var i = 0; i < 10; i++) gate.Handshake(new object(), Yorik, Now);
            Check.Equal(10, gate.Waiting);
            gate.Handshake(new object(), Yorik, Now + TrustGate.WaiverLasts + TimeSpan.FromSeconds(1));
            Check.Equal(1, gate.Waiting);
        }),

        ("the gate: a second handshake on a connection replaces its waiver", () =>
        {
            var t = new Memory();
            t.Keys.Add(Yorik);
            var gate = new TrustGate(t) { On = true };
            var conn = new object();
            gate.Handshake(conn, Yorik, Now);
            Check.Equal(false, gate.Handshake(conn, "playfab/OTHER", Now));
            Check.Equal(false, gate.PeerInfo(conn, Yorik, Now));
        }),
    };
}
