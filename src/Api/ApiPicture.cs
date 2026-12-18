using System;
using System.Collections.Generic;
using Overwatch.Game;

namespace Overwatch.Api
{
    /// <summary>What the local player's side has DETECTED, plus the player's own state. Returned by
    /// <see cref="OverwatchApi.GetPicture"/>.</summary>
    public sealed class OverwatchPicture
    {
        /// <summary>The player's radio callsign as OVERWATCH uses it, or null when not known.</summary>
        public string Callsign;
        /// <summary>The player's aircraft type (display name).</summary>
        public string AircraftType;
        /// <summary>Short weapons summary, for example "2x AAM-36, 4x AGM-48, gun 400"; "" when nothing is loaded or unknown.</summary>
        public string Weapons;
        /// <summary>World position of the player (X east, Y up, Z north), altitude above sea level in metres.</summary>
        public float X, Y, Z, AltitudeMeters;
        public float SpeedKnots, HeadingDegrees;
        /// <summary>Fuel as a percentage, 0 to 100.</summary>
        public float FuelPercent;
        public bool Airborne;
        /// <summary>Detected tracks only, nearest the player first.</summary>
        public List<OverwatchContact> Contacts;
    }

    /// <summary>One track the player's side has detected.</summary>
    public sealed class OverwatchContact
    {
        public uint TrackId;
        /// <summary>air, ground, sea, sam or structure.</summary>
        public string Kind;
        /// <summary>The unit's display name, for example "FS-20B Vortex".</summary>
        public string TypeName;
        /// <summary>hostile, unknown or friendly. Detected tracks are enemy units, so they read hostile.</summary>
        public string Side;
        public float X, Y, Z;
        /// <summary>Seconds since the side last saw the track (0 while it is being seen).</summary>
        public float SecondsSinceSeen;
    }

    /// <summary>Pure builders for the picture; no game types beyond the snapshot data.</summary>
    internal static class PictureBuilder
    {
        internal const int MaxContactsCap = 200;
        internal const float KnotsPerMs = 1.943844f;

        /// <summary>Null when the snapshot is missing, not in a mission, or the player has no aircraft.
        /// Uses the same tracks as OVERWATCH's own picture and bogey-dope answers: observed, not missiles.</summary>
        internal static OverwatchPicture Build(Snapshot s, int maxContacts, string callsign)
        {
            if (s == null || !s.InMission || !s.Player.Valid) return null;
            var p = s.Player;
            var picture = new OverwatchPicture
            {
                Callsign = callsign, AircraftType = p.AircraftName ?? "", Weapons = p.Weapons ?? "",
                X = p.Position.x, Y = p.Position.y, Z = p.Position.z, AltitudeMeters = p.AltitudeMslM,
                SpeedKnots = p.SpeedMs * KnotsPerMs, HeadingDegrees = p.HeadingDeg,
                FuelPercent = Math.Max(0f, Math.Min(100f, p.FuelFraction * 100f)),
                Airborne = !p.Grounded, Contacts = new List<OverwatchContact>()
            };
            int limit = Math.Max(0, Math.Min(maxContacts, MaxContactsCap));
            if (limit == 0) return picture;
            var kinds = new Dictionary<uint, UnitLifecycleInfo>();
            foreach (var u in s.UnitLifecycles) kinds[u.Id] = u;
            var rows = new List<KeyValuePair<float, ContactInfo>>();
            foreach (var c in s.Contacts)
            {
                if (!c.Observed || c.IsMissile || c.Id == 0) continue;
                rows.Add(new KeyValuePair<float, ContactInfo>(GPos.Distance2D(c.Position, p.Position), c));
            }
            rows.Sort((a, b) => { int d = a.Key.CompareTo(b.Key); return d != 0 ? d : a.Value.Id.CompareTo(b.Value.Id); });
            foreach (var row in rows)
            {
                if (picture.Contacts.Count >= limit) break;
                var c = row.Value; kinds.TryGetValue(c.Id, out var life);
                picture.Contacts.Add(new OverwatchContact
                {
                    TrackId = c.Id, Kind = KindOf(c, life), Side = "hostile",
                    TypeName = !string.IsNullOrEmpty(c.DisplayName) ? c.DisplayName : c.BogeyName ?? "",
                    X = c.Position.x, Y = c.Position.y, Z = c.Position.z,
                    SecondsSinceSeen = Math.Max(0f, s.Time - c.LastSpottedTime)
                });
            }
            return picture;
        }

        internal static string KindOf(ContactInfo c, UnitLifecycleInfo life)
        {
            if (c.IsAircraft) return "air";
            if (c.IsAirDefense) return "sam";
            if (life.IsShip) return "sea";
            if (life.IsBuilding) return "structure";
            return "ground";
        }

        /// <summary>One line per contact, for logs and for the test that shows what the agent sees.</summary>
        internal static string Render(OverwatchPicture p)
        {
            if (p == null) return "(no picture)";
            var sb = new System.Text.StringBuilder();
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                "PLAYER: {0} {1} alt {2:0}m {3:0}kt hdg {4:0} fuel {5:0}% {6}; weapons: {7}",
                p.Callsign ?? "?", p.AircraftType, p.AltitudeMeters, p.SpeedKnots, p.HeadingDegrees, p.FuelPercent,
                p.Airborne ? "airborne" : "on ground", p.Weapons.Length == 0 ? "none" : p.Weapons);
            sb.Append("\nCONTACTS:");
            if (p.Contacts.Count == 0) sb.Append(" none");
            foreach (var c in p.Contacts)
                sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "\n  #{0} {1} {2} {3} at {4:0},{5:0},{6:0} seen {7:0}s ago",
                    c.TrackId, c.Side, c.Kind, c.TypeName, c.X, c.Y, c.Z, c.SecondsSinceSeen);
            return sb.ToString();
        }
    }

    /// <summary>Short weapons summary: "2x AAM-36, 4x AGM-48, gun 400".</summary>
    internal static class WeaponSummary
    {
        internal struct Entry { internal string Name; internal int Count; internal bool Gun; }

        internal static string Build(IEnumerable<Entry> entries)
        {
            var order = new List<string>(); var counts = new Dictionary<string, int>(); var guns = new HashSet<string>();
            if (entries != null)
                foreach (var e in entries)
                {
                    if (e.Count <= 0 || string.IsNullOrWhiteSpace(e.Name)) continue;
                    string key = e.Name.Trim();
                    if (!counts.ContainsKey(key)) { counts[key] = 0; order.Add(key); }
                    counts[key] += e.Count; if (e.Gun) guns.Add(key);
                }
            var parts = new List<string>(); var gunParts = new List<string>();
            foreach (var key in order)
                (guns.Contains(key) ? gunParts : parts).Add(guns.Contains(key) ? "gun " + counts[key] : counts[key] + "x " + key);
            parts.AddRange(gunParts);
            return string.Join(", ", parts);
        }
    }

    /// <summary>Radio settings requested through the API, applied the way the player's own buttons apply them.</summary>
    internal interface ITuningTarget
    {
        bool Transmitting { get; }
        void SetMonitor(Overwatch.Comms.RadioNet net, bool on);
        void Select(Overwatch.Comms.RadioNet net);
    }

    internal static class ApiTuning
    {
        internal static Overwatch.Comms.RadioNet? Map(OverwatchNet net)
        {
            switch (net)
            {
                case OverwatchNet.Command: return Overwatch.Comms.RadioNet.Command;
                case OverwatchNet.Tactical: return Overwatch.Comms.RadioNet.Tactical;
                case OverwatchNet.Air: return Overwatch.Comms.RadioNet.Air;
                case OverwatchNet.Tower: return Overwatch.Comms.RadioNet.Tower;
                case OverwatchNet.Hq: return Overwatch.Comms.RadioNet.Hq;
                default: return null;
            }
        }
        internal static bool SetMonitor(ITuningTarget target, OverwatchNet net, bool on)
        {
            var mapped = Map(net); if (target == null || mapped == null) return false;
            target.SetMonitor(mapped.Value, on); return true;
        }
        /// <summary>Like the channel keys, ignored while the player is transmitting.</summary>
        internal static bool Select(ITuningTarget target, OverwatchNet net)
        {
            var mapped = Map(net); if (target == null || mapped == null || target.Transmitting) return false;
            target.Select(mapped.Value); return true;
        }
    }
}
