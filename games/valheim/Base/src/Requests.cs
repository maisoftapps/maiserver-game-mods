using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace MaiServer.Valheim.Base
{
    internal enum ActionKind { Kick, Ban, Unban, Admin, Unadmin, Trust, Untrust }

    internal enum GameList { Banned, Admin }

    /// <summary>One thing the server's owner asked for, through their host.</summary>
    internal sealed class Request
    {
        public Request(string id, ActionKind kind, long peer, string? expect, IReadOnlyList<string> targets, DateTime expires)
        {
            Id = id;
            Kind = kind;
            Peer = peer;
            Expect = expect;
            Targets = targets;
            Expires = expires;
        }

        /// <summary>Names the request's file and its result's. Unique per request: a reused id is answered by the old result.</summary>
        public string Id { get; }
        public ActionKind Kind { get; }
        /// <summary>The connection to kick or trust (status.json's "peer"), or 0.</summary>
        public long Peer { get; }
        /// <summary>With a peer: who the host saw on that connection, by network id ("playfab/…") or platform id. Someone else there now is not kicked.</summary>
        public string? Expect { get; }
        /// <summary>Platform ids for the game's ban or admin list, as those lists hold them ("Steam_7656…"); for untrust, trust keys (TrustKeys).</summary>
        public IReadOnlyList<string> Targets { get; }
        /// <summary>After this (UTC) the request is refused, not carried out.</summary>
        public DateTime Expires { get; }
    }

    /// <summary>
    /// The request file a host drops into BepInEx/maiServer/requests. Players cannot
    /// write server files, so a request is the owner's act; what this guards
    /// against is a request that is malformed, cut off, stale, or would write
    /// anything but one platform id into one of the game's lists.
    ///
    /// Lines of key=value, not JSON: the game's lists are one id per line, and a
    /// format with escapes is a format where a line break can hide in a value.
    /// Here nothing can, and every value is checked against a narrow pattern.
    /// The last line is "end": the host's file write is not atomic, and a file
    /// read before it has all arrived must never parse as a smaller request.
    ///
    ///   v=1
    ///   id=r_0a1b2c
    ///   action=ban
    ///   peer=4417228871230       (kick, trust: required; ban: optional, kicked at once if it is who was meant)
    ///   expect=playfab/D0B1…     (with a peer: who the host saw on it, its network or platform id; trust: required, its trust key)
    ///   target=Steam_76561198…   (ban, unban, admin, unadmin: 1 to 4 platform ids; untrust: 1 to 4 trust keys)
    ///   expires=2026-09-25T18:05:00Z
    ///   end
    /// </summary>
    internal static class RequestFormat
    {
        public const int Version = 1;
        public const int MaxTargets = 4;

        public static readonly Regex IdPattern = new Regex("^[A-Za-z0-9_-]{1,64}\\z", RegexOptions.CultureInvariant);
        // "Steam_7656…", "Xbox_…": one of the game's own platform names
        // (Splatform.PlatformUserID, l-1.0.16), one underscore, an id; the form
        // PlatformUserID.ToString() writes and the game's lists match. Nothing else
        // may reach the game's list files: the game would read "Foo_1" as a platform
        // of its own and match nobody, so a ban on it would do nothing.
        private static readonly Regex TargetPattern = new Regex("^(Steam|Xbox|PlayStation|Nintendo|GameCenter)_[A-Za-z0-9]{1,64}\\z", RegexOptions.CultureInvariant);
        // The PlayFab account a crossplay connection came in on (status.json's
        // networkId): the player's game cannot choose it, unlike its platform id.
        private static readonly Regex NetworkIdPattern = new Regex("^playfab/[A-Za-z0-9]{1,64}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex PeerPattern = new Regex("^-?[0-9]{1,19}\\z", RegexOptions.CultureInvariant);
        private static readonly string[] Keys = { "v", "id", "action", "peer", "expect", "expires" };

        /// <exception cref="FormatException">Anything not exactly as described above; the message says what.</exception>
        public static Request Parse(string text)
        {
            var lines = text.Split('\n')
                .Select(raw => raw.EndsWith("\r", StringComparison.Ordinal) ? raw.Substring(0, raw.Length - 1) : raw)
                .Where(line => line.Length > 0)
                .ToList();
            if (lines.Count == 0 || lines[lines.Count - 1] != "end") throw new FormatException("no end line: not all of it has arrived");
            lines.RemoveAt(lines.Count - 1);

            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var targets = new List<string>();
            foreach (var line in lines)
            {
                var eq = line.IndexOf('=');
                if (eq <= 0) throw new FormatException("a line that is not key=value");
                var key = line.Substring(0, eq);
                var value = line.Substring(eq + 1);
                if (key == "target")
                {
                    // Held to a pattern once the action is known: platform ids for the
                    // game's lists, trust keys for untrust.
                    if (!TargetPattern.IsMatch(value) && !TrustKeys.IsKey(value)) throw new FormatException("a target that is not a platform id");
                    if (!targets.Contains(value)) targets.Add(value);
                    continue;
                }
                if (Array.IndexOf(Keys, key) < 0) throw new FormatException("an unknown key");
                if (values.ContainsKey(key)) throw new FormatException("a key given twice: " + key);
                values[key] = value;
            }

            if (!values.TryGetValue("v", out var v) || v != Version.ToString(CultureInfo.InvariantCulture))
                throw new FormatException("not a version " + Version + " request");
            if (!values.TryGetValue("id", out var id) || !IdPattern.IsMatch(id))
                throw new FormatException("no usable id");
            if (!values.TryGetValue("action", out var action)) throw new FormatException("no action");
            var kind = action switch
            {
                "kick" => ActionKind.Kick,
                "ban" => ActionKind.Ban,
                "unban" => ActionKind.Unban,
                "admin" => ActionKind.Admin,
                "unadmin" => ActionKind.Unadmin,
                "trust" => ActionKind.Trust,
                "untrust" => ActionKind.Untrust,
                _ => throw new FormatException("an unknown action"),
            };
            if (!values.TryGetValue("expires", out var ex)
                || !DateTime.TryParseExact(ex, "yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var expires))
                throw new FormatException("no usable expiry");

            long peer = 0;
            if (values.TryGetValue("peer", out var p))
            {
                if (!PeerPattern.IsMatch(p) || !long.TryParse(p, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out peer) || peer == 0)
                    throw new FormatException("a peer that is not a connection id");
            }
            values.TryGetValue("expect", out var expect);
            if (expect != null && !TargetPattern.IsMatch(expect) && !NetworkIdPattern.IsMatch(expect))
                throw new FormatException("an expect that is not a platform or network id");

            if (kind == ActionKind.Kick)
            {
                if (peer == 0) throw new FormatException("kick without a peer");
                if (targets.Count > 0) throw new FormatException("kick takes no targets");
            }
            else if (kind == ActionKind.Trust)
            {
                // By connection only, and only the account the host saw on it: an id
                // alone could be anyone's claim.
                if (peer == 0) throw new FormatException("trust without a peer");
                if (!TrustKeys.IsKey(expect)) throw new FormatException("trust without an expect that is an account (playfab/… or Steam_…)");
                if (targets.Count > 0) throw new FormatException("trust takes no targets");
            }
            else
            {
                if (targets.Count == 0) throw new FormatException(action + " without a target");
                if (targets.Count > MaxTargets) throw new FormatException("more than " + MaxTargets + " targets");
                var fits = kind == ActionKind.Untrust ? (Func<string, bool>)TrustKeys.IsKey : TargetPattern.IsMatch;
                if (!targets.All(fits))
                    throw new FormatException(kind == ActionKind.Untrust ? "a target that is not an account (playfab/… or Steam_…)" : "a target that is not a platform id");
                if (peer != 0 && kind != ActionKind.Ban) throw new FormatException(action + " takes no peer");
                if (expect != null && peer == 0) throw new FormatException(action + " takes no expect without a peer");
            }

            return new Request(id, kind, peer, expect, targets, expires);
        }
    }

    /// <summary>What a request came to, for the host to read back.</summary>
    internal sealed class Outcome
    {
        private Outcome(bool ok, string code, string detail)
        {
            Ok = ok;
            Code = code;
            Detail = detail;
        }

        public bool Ok { get; }
        /// <summary>
        /// Machine-readable: done; not_connected, someone_else (a kick or trust found
        /// nobody, or not the player meant); not_trustable (a connection with no
        /// account the server can check); not_recognised, still_listed (the game's own
        /// check disagrees after the change); expired, invalid, off; failed (the
        /// game threw); interrupted (the server stopped mid-request: check the list).
        /// </summary>
        public string Code { get; }
        /// <summary>For people: what happened, in a line.</summary>
        public string Detail { get; }

        public static Outcome Done(string detail) => new Outcome(true, "done", detail);
        public static Outcome Refused(string code, string detail) => new Outcome(false, code, detail);
    }

    /// <summary>What the game can be asked to do. The real one is GameBridge's; tests pass their own.</summary>
    internal interface IServerActions
    {
        /// <summary>Who is on this connection, as status.json writes them; null when nobody is connected by that id.</summary>
        PeerIdentity? IdentityOf(long peer);
        /// <summary>Kick this connection. False when nobody is connected by that id.</summary>
        bool Kick(long peer);
        /// <summary>Add to one of the game's lists (the game reloads and saves its file). False when it was already there.</summary>
        bool Add(GameList list, string target);
        /// <summary>Take every form of this id off one of the game's lists. False when none was there.</summary>
        bool Remove(GameList list, string target);
        /// <summary>Does the game itself count this id as on the list (ZNet.ListContainsId)?</summary>
        bool Listed(GameList list, string target);
        /// <summary>Tell every connected game the current admin list, so a change counts without a rejoin.</summary>
        void SendAdminList();
    }

    /// <summary>A connection's ids: the platform id the game checks, and on crossplay the network account.</summary>
    internal sealed class PeerIdentity
    {
        public PeerIdentity(string platformId, string networkId, string trustKey = "")
        {
            PlatformId = platformId;
            NetworkId = networkId;
            TrustKey = trustKey;
        }

        public string PlatformId { get; }
        public string NetworkId { get; }
        /// <summary>What trust would record for this connection (TrustKeys), or empty: a connection with no account the server can check.</summary>
        public string TrustKey { get; }

        /// <summary>Is this who the host meant? The network id when both have one, since a crossplay player can change their platform id mid-session.</summary>
        /// <remarks>Never empty: Parse holds <c>expect</c> to a pattern, so an empty id here never matches.</remarks>
        public bool Is(string expect) => expect == NetworkId || expect == PlatformId;
    }

    internal static class RequestRunner
    {
        /// <summary>A request may not be valid for longer than this: one written long ago, or by a clock far ahead, is refused.</summary>
        public static readonly TimeSpan MaxAhead = TimeSpan.FromMinutes(10);

        /// <summary>Carry out one request, or say why not. May throw where the game does; the caller answers that as failed.</summary>
        /// <param name="trust">The trusted list, or null: trust and untrust are then answered "off".</param>
        /// <param name="trusting">Trusted joins are working. Off, trust is answered "off"; untrust still works, so an owner can always take someone off.</param>
        public static Outcome Run(Request r, IServerActions game, DateTime utcNow, ITrustList? trust = null, bool trusting = false)
        {
            if (utcNow > r.Expires) return Outcome.Refused("expired", "the request expired before the server saw it");
            if (r.Expires - utcNow > MaxAhead) return Outcome.Refused("invalid", "the request expires too far ahead");
            switch (r.Kind)
            {
                case ActionKind.Kick:
                {
                    var on = game.IdentityOf(r.Peer);
                    if (on == null) return Outcome.Refused("not_connected", "nobody is connected by that id now");
                    if (r.Expect != null && !on.Is(r.Expect)) return Outcome.Refused("someone_else", "that connection is someone else now");
                    game.Kick(r.Peer);
                    return Outcome.Done("kicked");
                }
                case ActionKind.Ban:
                {
                    var added = AddAll(GameList.Banned, r, game, out var refusal);
                    if (refusal != null) return refusal;
                    // The game also kicks anyone on its ban list every 5 s; this is the
                    // same thing, now, and only if that connection is who was meant.
                    var on = r.Peer != 0 ? game.IdentityOf(r.Peer) : null;
                    var meant = on != null && (r.Expect != null ? on.Is(r.Expect) : r.Targets.Contains(on.PlatformId));
                    var kicked = meant && game.Kick(r.Peer);
                    // A banned player is trusted no longer. On crossplay the ban is on a
                    // claimed id they can change; their trust is on their account, and
                    // would otherwise let them past a new password. After the kick, and
                    // on its own: a list that cannot be written must not undo the rest.
                    var trustNote = "";
                    if (meant && trust != null && on!.TrustKey.Length > 0)
                    {
                        try { trustNote = trust.Remove(on.TrustKey) ? ", no longer trusted" : ""; }
                        catch (Exception e) { trustNote = $"; could not take their trust: {e.GetType().Name}"; }
                    }
                    return Outcome.Done((added ? "banned" : "already banned") + (kicked ? " and kicked" : "") + trustNote);
                }
                case ActionKind.Unban:
                {
                    var removed = r.Targets.Count(t => game.Remove(GameList.Banned, t));
                    if (r.Targets.Any(t => game.Listed(GameList.Banned, t)))
                        return Outcome.Refused("still_listed", "still banned: the list holds them in a form this could not remove");
                    return Outcome.Done(removed > 0 ? "unbanned" : "was not banned");
                }
                case ActionKind.Admin:
                {
                    var added = AddAll(GameList.Admin, r, game, out var refusal);
                    game.SendAdminList();
                    return refusal ?? Outcome.Done(added ? "made admin" : "already admin");
                }
                case ActionKind.Unadmin:
                {
                    var removed = r.Targets.Count(t => game.Remove(GameList.Admin, t));
                    game.SendAdminList();
                    if (r.Targets.Any(t => game.Listed(GameList.Admin, t)))
                        return Outcome.Refused("still_listed", "still admin: the list holds them in a form this could not remove");
                    return Outcome.Done(removed > 0 ? "no longer admin" : "was not admin");
                }
                case ActionKind.Trust:
                {
                    if (trust == null || !trusting) return Outcome.Refused("off", "trusted joins are not working on this server");
                    var on = game.IdentityOf(r.Peer);
                    if (on == null) return Outcome.Refused("not_connected", "nobody is connected by that id now");
                    if (on.TrustKey.Length == 0)
                        return Outcome.Refused("not_trustable", "this connection has no account the server can check, so it cannot be trusted");
                    // The account itself, never "a connection that also claims that id".
                    if (r.Expect != on.TrustKey) return Outcome.Refused("someone_else", "that connection is someone else now");
                    var added = trust.Add(on.TrustKey);
                    return Outcome.Done(added ? "trusted" : "already trusted");
                }
                case ActionKind.Untrust:
                {
                    if (trust == null) return Outcome.Refused("off", "trusted joins are not working on this server");
                    var removed = r.Targets.Count(trust.Remove);
                    if (r.Targets.Any(trust.Contains))
                        return Outcome.Refused("still_listed", "still trusted: the list could not be changed");
                    return Outcome.Done(removed > 0 ? "no longer trusted" : "was not trusted");
                }
                default:
                    return Outcome.Refused("invalid", "an unknown action");
            }
        }

        /// <summary>
        /// Add every target, then ask the game whether each counts. If one does not,
        /// take back what this request added (all or nothing) and refuse.
        /// </summary>
        private static bool AddAll(GameList list, Request r, IServerActions game, out Outcome? refusal)
        {
            var added = r.Targets.Where(t => game.Add(list, t)).ToList();
            refusal = null;
            if (r.Targets.All(t => game.Listed(list, t))) return added.Count > 0;
            foreach (var t in added) game.Remove(list, t);
            refusal = Outcome.Refused("not_recognised", "the game does not recognise that id, so it would do nothing: nothing was changed");
            return false;
        }
    }
}
