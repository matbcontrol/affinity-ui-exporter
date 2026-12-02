using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AffinityUIExporter.Editor
{
    /// <summary>Small dependency-free JSON reader: objects become Dictionary&lt;string, object&gt;,
    /// arrays List&lt;object&gt;, numbers double, plus string / bool / null.</summary>
    internal static class MiniJson
    {
        public static object Parse(string json)
        {
            var p = new Parser(json);
            var value = p.ReadValue();
            p.SkipWhitespace();
            if (!p.AtEnd) throw new FormatException($"Unexpected data at {p.Position}");
            return value;
        }

        private sealed class Parser
        {
            private readonly string _s;
            private int _i;

            public Parser(string s) { _s = s; }
            public bool AtEnd => _i >= _s.Length;
            public int Position => _i;

            public void SkipWhitespace()
            {
                while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++;
            }

            public object ReadValue()
            {
                SkipWhitespace();
                if (AtEnd) throw new FormatException("Unexpected end of JSON");
                char c = _s[_i];
                switch (c)
                {
                    case '{': return ReadObject();
                    case '[': return ReadArray();
                    case '"': return ReadString();
                    case 't': Expect("true"); return true;
                    case 'f': Expect("false"); return false;
                    case 'n': Expect("null"); return null;
                    default: return ReadNumber();
                }
            }

            private void Expect(string word)
            {
                if (string.CompareOrdinal(_s, _i, word, 0, word.Length) != 0)
                    throw new FormatException($"Expected '{word}' at {_i}");
                _i += word.Length;
            }

            private Dictionary<string, object> ReadObject()
            {
                var dict = new Dictionary<string, object>();
                _i++; // {
                SkipWhitespace();
                if (_s[_i] == '}') { _i++; return dict; }
                while (true)
                {
                    SkipWhitespace();
                    string key = ReadString();
                    SkipWhitespace();
                    if (_s[_i] != ':') throw new FormatException($"Expected ':' at {_i}");
                    _i++;
                    dict[key] = ReadValue();
                    SkipWhitespace();
                    char c = _s[_i++];
                    if (c == '}') return dict;
                    if (c != ',') throw new FormatException($"Expected ',' or '}}' at {_i - 1}");
                }
            }

            private List<object> ReadArray()
            {
                var list = new List<object>();
                _i++; // [
                SkipWhitespace();
                if (_s[_i] == ']') { _i++; return list; }
                while (true)
                {
                    list.Add(ReadValue());
                    SkipWhitespace();
                    char c = _s[_i++];
                    if (c == ']') return list;
                    if (c != ',') throw new FormatException($"Expected ',' or ']' at {_i - 1}");
                }
            }

            private string ReadString()
            {
                if (_s[_i] != '"') throw new FormatException($"Expected string at {_i}");
                _i++;
                var sb = new StringBuilder();
                while (true)
                {
                    char c = _s[_i++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }
                    char e = _s[_i++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            sb.Append((char)Convert.ToInt32(_s.Substring(_i, 4), 16));
                            _i += 4;
                            break;
                        default: throw new FormatException($"Bad escape at {_i - 1}");
                    }
                }
            }

            private double ReadNumber()
            {
                int start = _i;
                while (_i < _s.Length && "+-0123456789.eE".IndexOf(_s[_i]) >= 0) _i++;
                return double.Parse(_s.Substring(start, _i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }
    }

    /// <summary>Typed accessors over MiniJson output.</summary>
    internal static class J
    {
        public static Dictionary<string, object> Obj(object o, string key) =>
            (o as Dictionary<string, object>) != null && ((Dictionary<string, object>)o).TryGetValue(key, out var v) ? v as Dictionary<string, object> : null;

        public static List<object> Arr(object o, string key) =>
            (o as Dictionary<string, object>) != null && ((Dictionary<string, object>)o).TryGetValue(key, out var v) ? v as List<object> : null;

        public static string Str(object o, string key, string fallback = null) =>
            (o as Dictionary<string, object>) != null && ((Dictionary<string, object>)o).TryGetValue(key, out var v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : fallback;

        public static float Num(object o, string key, float fallback = 0f) =>
            (o as Dictionary<string, object>) != null && ((Dictionary<string, object>)o).TryGetValue(key, out var v) && v is double d ? (float)d : fallback;

        public static bool Bool(object o, string key) =>
            o is Dictionary<string, object> d && d.TryGetValue(key, out var v) && v is bool b && b;

        public static bool Has(object o, string key) =>
            (o as Dictionary<string, object>) != null && ((Dictionary<string, object>)o).ContainsKey(key) && ((Dictionary<string, object>)o)[key] != null;
    }
}
