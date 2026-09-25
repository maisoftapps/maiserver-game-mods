using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MaiServer.Valheim.Base
{
    internal enum ActionKind { Kick, Ban, Unban, Admin, Unadmin }

    /// <summary>One thing the server's owner asked for, through their host.</summary>
    internal sealed class Request
    {
        public Request(string id, ActionKind kind, long peer, IReadOnlyList<string> targets, DateTime expires)
        {
            Id = id;
            Kind = kind;
            Peer = peer;
            Targets = targets;
            Expires = expires;
        }

        /// <summary>Names the request's file and its result's.</summary>
        public string Id { get; }
        public ActionKind Kind { get; }
        /// <summary>The connection to kick (status.json's "peer"), or 0.</summary>
        public long Peer { get; }
        /// <summary>Platform ids for the game's ban or admin list, as those lists hold them ("Steam_7656…").</summary>
        public IReadOnlyList<string> Targets { get; }
        /// <summary>After this (UTC) the request is refused, not carried out.</summary>
        public DateTime Expires { get; }
    }

    /// <summary>
    /// The request file a host drops into BepInEx/maiServer/requests. Players cannot
    /// write server files, so a request is the owner's act; what this guards
    /// against is a request that is malformed, stale, or would write more than one
    /// line into one of the game's lists.
    ///
    /// Lines of key=value, not JSON: the game's lists are one id per line, and a
    /// format with escapes is a format where a line break can hide in a value.
    /// Here nothing can, and every value is checked against a narrow pattern.
    ///
    ///   v=1
    ///   id=r_0a1b2c
    ///   action=ban
    ///   peer=4417228871230       (kick: required; ban: optional, kicked at once)
    ///   target=Steam_76561198…   (ban, unban, admin, unadmin: 1 to 4 lines)
    ///   expires=2026-09-25T18:05:00Z
    /// </summary>
    internal static class RequestFormat
    {
        public const int Version = 1;
        public const int MaxTargets = 4;

        private static readonly Regex IdPattern = new Regex("^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant);
        // "Steam_7656…", "Xbox_…", "PlayFab_…": a platform, one underscore, an id.
        // Nothing else may reach the game's list files.
        private static readonly Regex TargetPattern = new Regex("^[A-Za-z]{1,16}_[A-Za-z0-9]{1,64}$", RegexOptions.CultureInvariant);
        private static readonly Regex PeerPattern = new Regex("^-?[0-9]{1,19}$", RegexOptions.CultureInvariant);

        /// <exception cref="FormatException">Anything not exactly as described above; the message says what.</exception>
        public static Request Parse(string text)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var targets = new List<string>();
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.EndsWith("\r", StringComparison.Ordinal) ? raw.Substring(0, raw.Length - 1) : raw;
                if (line.Length == 0) continue;
                var eq = line.IndexOf('=');
                if (eq <= 0) throw new FormatException("a line that is not key=value");
                var key = line.Substring(0, eq);
                var value = line.Substring(eq + 1);
                if (key == "target")
                {
                    if (!TargetPattern.IsMatch(value)) throw new FormatException("a target that is not a platform id");
                    if (!targets.Contains(value)) targets.Add(value);
                    continue;
                }
                if (key != "v" && key != "id" && key != "action" && key != "peer" && key != "expires")
                    throw new FormatException("an unknown key");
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

            if (kind == ActionKind.Kick)
            {
                if (peer == 0) throw new FormatException("kick without a peer");
                if (targets.Count > 0) throw new FormatException("kick takes no targets");
            }
            else
            {
                if (targets.Count == 0) throw new FormatException(action + " without a target");
                if (targets.Count > MaxTargets) throw new FormatException("more than " + MaxTargets + " targets");
                if (peer != 0 && kind != ActionKind.Ban) throw new FormatException(action + " takes no peer");
            }

            return new Request(id, kind, peer, targets, expires);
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
        /// <summary>Machine-readable: done, not_connected, expired, invalid, failed, off.</summary>
        public string Code { get; }
        /// <summary>For people: what happened, in a line.</summary>
        public string Detail { get; }

        public static Outcome Done(string detail) => new Outcome(true, "done", detail);
        public static Outcome Refused(string code, string detail) => new Outcome(false, code, detail);
    }

    /// <summary>What the game can be asked to do. The real one is GameBridge's; tests pass their own.</summary>
    internal interface IServerActions
    {
        /// <summary>Kick this connection. False when nobody is connected by that id.</summary>
        bool Kick(long peer);
        /// <summary>Add to the game's ban list; the game saves its file. False when it was already there.</summary>
        bool Ban(string target);
        bool Unban(string target);
        /// <summary>Add to the game's admin list; the game saves its file. False when it was already there.</summary>
        bool Admin(string target);
        bool Unadmin(string target);
        /// <summary>Tell every connected game the current admin list, so a change counts without a rejoin.</summary>
        void SendAdminList();
    }

    internal static class RequestRunner
    {
        /// <summary>Carry out one request, or say why not.</summary>
        public static Outcome Run(Request r, IServerActions game, DateTime utcNow)
        {
            if (utcNow > r.Expires) return Outcome.Refused("expired", "the request expired before the server saw it");
            switch (r.Kind)
            {
                case ActionKind.Kick:
                    return game.Kick(r.Peer)
                        ? Outcome.Done("kicked")
                        : Outcome.Refused("not_connected", "nobody is connected by that id now");
                case ActionKind.Ban:
                {
                    var added = 0;
                    foreach (var t in r.Targets) if (game.Ban(t)) added++;
                    // The game also kicks anyone on its ban list every 5 s; this is
                    // the same thing, now, for the connection the owner pointed at.
                    var kicked = r.Peer != 0 && game.Kick(r.Peer);
                    return Outcome.Done((added > 0 ? "banned" : "already banned") + (kicked ? " and kicked" : ""));
                }
                case ActionKind.Unban:
                {
                    var removed = 0;
                    foreach (var t in r.Targets) if (game.Unban(t)) removed++;
                    return Outcome.Done(removed > 0 ? "unbanned" : "was not banned");
                }
                case ActionKind.Admin:
                {
                    var added = 0;
                    foreach (var t in r.Targets) if (game.Admin(t)) added++;
                    game.SendAdminList();
                    return Outcome.Done(added > 0 ? "made admin" : "already admin");
                }
                case ActionKind.Unadmin:
                {
                    var removed = 0;
                    foreach (var t in r.Targets) if (game.Unadmin(t)) removed++;
                    game.SendAdminList();
                    return Outcome.Done(removed > 0 ? "no longer admin" : "was not admin");
                }
                default:
                    return Outcome.Refused("invalid", "an unknown action");
            }
        }
    }
}
