using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Overwatch
{
    /// <summary>State OVERWATCH hands to its own next copy across a hot reload (strings only: types of the old copy are not the
    /// types of the new one). Pure data plus a small JSON writer/reader, so the round trip is unit-testable. Times are game
    /// seconds (Snapshot.Time); the new copy applies the state only when the same mission is still running.</summary>
    internal sealed class HotState
    {
        internal const int Version = 1;
        /// <summary>Calls older than this (game seconds before the save) are not worth keeping.</summary>
        internal const float RecentCallSeconds = 600f;

        internal sealed class Coord
        {
            internal bool Active; internal uint TargetId, KeyId; internal List<uint> TargetIds = new List<uint>();
            internal float X, Y, Z; internal string Label; internal int Role; internal float SeenAt;
        }
        internal sealed class Mission
        {
            internal int Id, Role; internal float Cx, Cy, Cz, Radius; internal uint Preferred; internal string Issuer, Reason;
            internal float AddedAt, ExpiresAt, NextCheck; internal bool EverAssigned; internal int EmptyChecks;
            internal Coord Coord = new Coord();
        }
        internal sealed class TextCall { internal string Text; internal float At; }
        internal sealed class TypeCall { internal int Type; internal float At; }
        internal sealed class StationCall { internal int Station; internal string Text, Controller; internal float At; }

        internal int MissionInstanceId;
        internal float SavedAt;
        internal List<Mission> Areas = new List<Mission>();
        internal Coord Task = new Coord();
        internal float TaskGivenAt = float.NegativeInfinity;
        internal int FlightRole;
        internal bool CheckedIn;
        internal List<TextCall> Texts = new List<TextCall>();
        internal List<TypeCall> Types = new List<TypeCall>();
        internal List<StationCall> Stations = new List<StationCall>();

        static string N(float v) => float.IsNegativeInfinity(v) ? "-1e30" : v.ToString("R", CultureInfo.InvariantCulture);
        static string Q(string s)
        {
            if (s == null) return "null";
            var b = new StringBuilder("\"");
            foreach (char c in s)
            {
                if (c == '"' || c == '\\') b.Append('\\').Append(c);
                else if (c < 32) b.Append("\\u").Append(((int)c).ToString("x4"));
                else b.Append(c);
            }
            return b.Append('"').ToString();
        }
        static string B(bool v) => v ? "true" : "false";

        static void WriteCoord(StringBuilder b, Coord c)
        {
            b.Append("{\"active\":").Append(B(c.Active)).Append(",\"target\":").Append(c.TargetId).Append(",\"key\":").Append(c.KeyId)
             .Append(",\"targets\":[").Append(string.Join(",", c.TargetIds)).Append("],\"x\":").Append(N(c.X)).Append(",\"y\":").Append(N(c.Y))
             .Append(",\"z\":").Append(N(c.Z)).Append(",\"label\":").Append(Q(c.Label)).Append(",\"role\":").Append(c.Role)
             .Append(",\"seen\":").Append(N(c.SeenAt)).Append('}');
        }

        internal string ToJson()
        {
            var b = new StringBuilder();
            b.Append("{\"v\":").Append(Version).Append(",\"mission\":").Append(MissionInstanceId).Append(",\"savedAt\":").Append(N(SavedAt))
             .Append(",\"role\":").Append(FlightRole).Append(",\"checkedIn\":").Append(B(CheckedIn)).Append(",\"taskGivenAt\":").Append(N(TaskGivenAt)).Append(",\"task\":");
            WriteCoord(b, Task);
            b.Append(",\"areas\":[");
            for (int i = 0; i < Areas.Count; i++)
            {
                var m = Areas[i]; if (i > 0) b.Append(',');
                b.Append("{\"id\":").Append(m.Id).Append(",\"role\":").Append(m.Role).Append(",\"cx\":").Append(N(m.Cx)).Append(",\"cy\":").Append(N(m.Cy))
                 .Append(",\"cz\":").Append(N(m.Cz)).Append(",\"radius\":").Append(N(m.Radius)).Append(",\"preferred\":").Append(m.Preferred)
                 .Append(",\"issuer\":").Append(Q(m.Issuer)).Append(",\"reason\":").Append(Q(m.Reason)).Append(",\"added\":").Append(N(m.AddedAt))
                 .Append(",\"expires\":").Append(N(m.ExpiresAt)).Append(",\"next\":").Append(N(m.NextCheck)).Append(",\"ever\":").Append(B(m.EverAssigned))
                 .Append(",\"empty\":").Append(m.EmptyChecks).Append(",\"coord\":");
                WriteCoord(b, m.Coord); b.Append('}');
            }
            b.Append("],\"texts\":[");
            for (int i = 0; i < Texts.Count; i++) { if (i > 0) b.Append(','); b.Append("[").Append(Q(Texts[i].Text)).Append(',').Append(N(Texts[i].At)).Append(']'); }
            b.Append("],\"types\":[");
            for (int i = 0; i < Types.Count; i++) { if (i > 0) b.Append(','); b.Append("[").Append(Types[i].Type).Append(',').Append(N(Types[i].At)).Append(']'); }
            b.Append("],\"stations\":[");
            for (int i = 0; i < Stations.Count; i++)
            { var s = Stations[i]; if (i > 0) b.Append(','); b.Append("[").Append(s.Station).Append(',').Append(Q(s.Text)).Append(',').Append(Q(s.Controller)).Append(',').Append(N(s.At)).Append(']'); }
            return b.Append("]}").ToString();
        }

        /// <summary>Null when the text is empty, damaged or from another version: the new copy then starts clean.</summary>
        internal static HotState FromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var root = new Reader(json).Value() as Dictionary<string, object>;
                if (root == null || Int(root, "v") != Version) return null;
                var s = new HotState
                {
                    MissionInstanceId = Int(root, "mission"), SavedAt = Flt(root, "savedAt"), FlightRole = Int(root, "role"), CheckedIn = root.TryGetValue("checkedIn", out var ci) && ci is bool cib && cib,
                    TaskGivenAt = Flt(root, "taskGivenAt"), Task = ReadCoord(root.TryGetValue("task", out var t) ? t as Dictionary<string, object> : null)
                };
                foreach (var o in List(root, "areas"))
                {
                    var d = (Dictionary<string, object>)o;
                    s.Areas.Add(new Mission
                    {
                        Id = Int(d, "id"), Role = Int(d, "role"), Cx = Flt(d, "cx"), Cy = Flt(d, "cy"), Cz = Flt(d, "cz"), Radius = Flt(d, "radius"),
                        Preferred = (uint)Dbl(d, "preferred"), Issuer = Str(d, "issuer"), Reason = Str(d, "reason"), AddedAt = Flt(d, "added"),
                        ExpiresAt = Flt(d, "expires"), NextCheck = Flt(d, "next"), EverAssigned = d.TryGetValue("ever", out var e) && e is bool eb && eb,
                        EmptyChecks = Int(d, "empty"), Coord = ReadCoord(d.TryGetValue("coord", out var c) ? c as Dictionary<string, object> : null)
                    });
                }
                foreach (var o in List(root, "texts")) { var a = (List<object>)o; s.Texts.Add(new TextCall { Text = a[0] as string, At = Num(a[1]) }); }
                foreach (var o in List(root, "types")) { var a = (List<object>)o; s.Types.Add(new TypeCall { Type = (int)Num(a[0]), At = Num(a[1]) }); }
                foreach (var o in List(root, "stations")) { var a = (List<object>)o; s.Stations.Add(new StationCall { Station = (int)Num(a[0]), Text = a[1] as string, Controller = a[2] as string, At = Num(a[3]) }); }
                return s;
            }
            catch (Exception) { return null; }
        }

        static Coord ReadCoord(Dictionary<string, object> d)
        {
            var c = new Coord(); if (d == null) return c;
            c.Active = d.TryGetValue("active", out var a) && a is bool ab && ab; c.TargetId = (uint)Dbl(d, "target"); c.KeyId = (uint)Dbl(d, "key");
            foreach (var o in List(d, "targets")) c.TargetIds.Add((uint)(double)o);
            c.X = Flt(d, "x"); c.Y = Flt(d, "y"); c.Z = Flt(d, "z"); c.Label = Str(d, "label"); c.Role = Int(d, "role"); c.SeenAt = Flt(d, "seen");
            return c;
        }
        static float Num(object o) => (float)(double)o;
        static double Dbl(Dictionary<string, object> d, string k) => d.TryGetValue(k, out var v) && v is double x ? x : 0;
        static float Flt(Dictionary<string, object> d, string k) => d.TryGetValue(k, out var v) && v is double x ? (x <= -1e29 ? float.NegativeInfinity : (float)x) : 0f;
        static int Int(Dictionary<string, object> d, string k) => (int)Dbl(d, k);
        static string Str(Dictionary<string, object> d, string k) => d.TryGetValue(k, out var v) ? v as string : null;
        static List<object> List(Dictionary<string, object> d, string k) => d.TryGetValue(k, out var v) && v is List<object> l ? l : new List<object>();

        sealed class Reader
        {
            readonly string _s; int _i;
            internal Reader(string s) { _s = s; }
            void Ws() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }
            internal object Value()
            {
                Ws(); char c = _s[_i];
                if (c == '{')
                {
                    _i++; var d = new Dictionary<string, object>(); Ws();
                    if (_s[_i] == '}') { _i++; return d; }
                    while (true) { Ws(); string k = Text(); Ws(); Expect(':'); d[k] = Value(); Ws(); if (_s[_i] == ',') { _i++; continue; } Expect('}'); return d; }
                }
                if (c == '[')
                {
                    _i++; var l = new List<object>(); Ws();
                    if (_s[_i] == ']') { _i++; return l; }
                    while (true) { l.Add(Value()); Ws(); if (_s[_i] == ',') { _i++; continue; } Expect(']'); return l; }
                }
                if (c == '"') return Text();
                if (Take("true")) return true;
                if (Take("false")) return false;
                if (Take("null")) return null;
                int st = _i; while (_i < _s.Length && "+-0123456789.eE".IndexOf(_s[_i]) >= 0) _i++;
                if (st == _i) throw new FormatException("bad json at " + _i);
                return double.Parse(_s.Substring(st, _i - st), CultureInfo.InvariantCulture);
            }
            bool Take(string w) { if (string.CompareOrdinal(_s, _i, w, 0, w.Length) != 0) return false; _i += w.Length; return true; }
            void Expect(char c) { if (_s[_i] != c) throw new FormatException("expected " + c + " at " + _i); _i++; }
            string Text()
            {
                Expect('"'); var b = new StringBuilder();
                while (_s[_i] != '"')
                {
                    char c = _s[_i++];
                    if (c != '\\') { b.Append(c); continue; }
                    char e = _s[_i++];
                    if (e == 'u') { b.Append((char)Convert.ToInt32(_s.Substring(_i, 4), 16)); _i += 4; }
                    else b.Append(e == 'n' ? '\n' : e == 't' ? '\t' : e == 'r' ? '\r' : e);
                }
                _i++; return b.ToString();
            }
        }
    }
}
