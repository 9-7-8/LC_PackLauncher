using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PackLauncher.Core
{
    /// <summary>
    /// A tiny block-style YAML reader, enough for r2modman's export.r2x and mods.yml:
    /// nested maps, "- " lists (of scalars or maps), [] / {} empty flow values, plain,
    /// 'single' and "double" quoted scalars, and # comments. No anchors, tags or multi-line scalars.
    /// Maps become Dictionary&lt;string, object&gt;, lists List&lt;object&gt;, scalars string (null for ~/null/empty).
    /// </summary>
    public static class MiniYaml
    {
        sealed class Line { public int Indent; public string Text; public int Number; }

        public static object Parse(string text)
        {
            var lines = new List<Line>();
            var raw = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < raw.Length; i++)
            {
                var l = raw[i];
                if (i == 0 && l.Length > 0 && l[0] == '﻿') l = l.Substring(1);
                if (l.Contains("\t") && l.TrimStart(' ').StartsWith("\t")) throw new FormatException($"YAML line {i + 1}: tabs are not allowed for indentation");
                var stripped = StripComment(l).TrimEnd();
                if (stripped.Trim().Length == 0) continue;
                if (stripped.Trim() == "---") continue;
                int indent = 0; while (indent < stripped.Length && stripped[indent] == ' ') indent++;
                lines.Add(new Line { Indent = indent, Text = stripped.Substring(indent), Number = i + 1 });
            }
            if (lines.Count == 0) return null;
            int pos = 0;
            var result = ParseBlock(lines, ref pos, lines[0].Indent);
            if (pos < lines.Count) throw new FormatException($"YAML line {lines[pos].Number}: unexpected indentation");
            return result;
        }

        static object ParseBlock(List<Line> lines, ref int pos, int indent)
        {
            if (lines[pos].Text.StartsWith("- ") || lines[pos].Text == "-") return ParseList(lines, ref pos, indent);
            return ParseMap(lines, ref pos, indent);
        }

        static List<object> ParseList(List<Line> lines, ref int pos, int indent)
        {
            var list = new List<object>();
            while (pos < lines.Count && lines[pos].Indent == indent && (lines[pos].Text.StartsWith("- ") || lines[pos].Text == "-"))
            {
                var line = lines[pos];
                var rest = line.Text.Length > 1 ? line.Text.Substring(2) : "";
                int restIndentExtra = 2; while (restIndentExtra < line.Text.Length && line.Text[restIndentExtra] == ' ') restIndentExtra++;
                rest = rest.TrimStart(' ');
                if (rest.Length == 0)
                {
                    pos++;
                    if (pos < lines.Count && lines[pos].Indent > indent) list.Add(ParseBlock(lines, ref pos, lines[pos].Indent));
                    else list.Add(null);
                }
                else if (SplitKey(rest, out _, out _))
                {
                    // "- key: value" starts a map whose keys sit at indent + offset of "key"
                    int childIndent = indent + restIndentExtra;
                    lines[pos] = new Line { Indent = childIndent, Text = rest, Number = line.Number };
                    list.Add(ParseMap(lines, ref pos, childIndent));
                }
                else
                {
                    list.Add(Scalar(rest, line.Number));
                    pos++;
                }
            }
            return list;
        }

        static Dictionary<string, object> ParseMap(List<Line> lines, ref int pos, int indent)
        {
            var map = new Dictionary<string, object>(StringComparer.Ordinal);
            while (pos < lines.Count && lines[pos].Indent == indent)
            {
                var line = lines[pos];
                if (line.Text.StartsWith("- ")) throw new FormatException($"YAML line {line.Number}: list item where a key was expected");
                if (!SplitKey(line.Text, out var key, out var value)) throw new FormatException($"YAML line {line.Number}: expected 'key: value'");
                pos++;
                if (value.Length == 0)
                {
                    if (pos < lines.Count && lines[pos].Indent > indent) map[key] = ParseBlock(lines, ref pos, lines[pos].Indent);
                    else if (pos < lines.Count && lines[pos].Indent == indent && lines[pos].Text.StartsWith("- ")) map[key] = ParseList(lines, ref pos, indent); // list at same indent as key
                    else map[key] = null;
                }
                else map[key] = Scalar(value, line.Number);
            }
            return map;
        }

        /// <summary>Splits "key: value" (key may be quoted). False when the line is not a mapping entry.</summary>
        static bool SplitKey(string text, out string key, out string value)
        {
            key = value = null;
            int i;
            if (text.StartsWith("\"") || text.StartsWith("'"))
            {
                char q = text[0];
                int end = FindClosingQuote(text, 0, q);
                if (end < 0) return false;
                if (end + 1 >= text.Length || text[end + 1] != ':') return false;
                key = Unquote(text.Substring(0, end + 1), 0);
                i = end + 1;
            }
            else
            {
                i = -1;
                for (int k = 0; k < text.Length; k++)
                    if (text[k] == ':' && (k + 1 == text.Length || text[k + 1] == ' ')) { i = k; break; }
                if (i <= 0) return false;
                key = text.Substring(0, i).Trim();
            }
            value = text.Substring(i + 1).Trim();
            return true;
        }

        static int FindClosingQuote(string s, int start, char q)
        {
            for (int k = start + 1; k < s.Length; k++)
            {
                if (q == '"' && s[k] == '\\') { k++; continue; }
                if (s[k] == q)
                {
                    if (q == '\'' && k + 1 < s.Length && s[k + 1] == '\'') { k++; continue; }
                    return k;
                }
            }
            return -1;
        }

        static object Scalar(string v, int lineNo)
        {
            v = v.Trim();
            if (v == "[]") return new List<object>();
            if (v == "{}") return new Dictionary<string, object>();
            if (v == "~" || v == "null" || v == "Null" || v == "NULL") return null;
            if (v.StartsWith("\"") || v.StartsWith("'")) return Unquote(v, lineNo);
            if (v.StartsWith("[") || v.StartsWith("{")) throw new FormatException($"YAML line {lineNo}: flow collections are not supported");
            return v;
        }

        static string Unquote(string v, int lineNo)
        {
            char q = v[0];
            int end = FindClosingQuote(v, 0, q);
            if (end != v.Length - 1) throw new FormatException($"YAML line {lineNo}: bad quoted string");
            var inner = v.Substring(1, v.Length - 2);
            if (q == '\'') return inner.Replace("''", "'");
            var sb = new StringBuilder();
            for (int k = 0; k < inner.Length; k++)
            {
                char c = inner[k];
                if (c != '\\' || k + 1 >= inner.Length) { sb.Append(c); continue; }
                char e = inner[++k];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case 'r': sb.Append('\r'); break;
                    case '0': sb.Append('\0'); break;
                    case '"': sb.Append('"'); break;
                    case '/': sb.Append('/'); break;
                    case '\\': sb.Append('\\'); break;
                    case 'u':
                        if (k + 4 < inner.Length && int.TryParse(inner.Substring(k + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var cp))
                        { sb.Append((char)cp); k += 4; }
                        else throw new FormatException($"YAML line {lineNo}: bad \\u escape");
                        break;
                    case 'x':
                        if (k + 2 < inner.Length && int.TryParse(inner.Substring(k + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var xb))
                        { sb.Append((char)xb); k += 2; }
                        else throw new FormatException($"YAML line {lineNo}: bad \\x escape");
                        break;
                    case 'U':
                        if (k + 8 < inner.Length && int.TryParse(inner.Substring(k + 1, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var big))
                        { sb.Append(char.ConvertFromUtf32(big)); k += 8; }
                        else throw new FormatException($"YAML line {lineNo}: bad \\U escape");
                        break;
                    default: sb.Append('\\').Append(e); break;
                }
            }
            return sb.ToString();
        }

        static string StripComment(string l)
        {
            bool inS = false, inD = false;
            for (int k = 0; k < l.Length; k++)
            {
                char c = l[k];
                if (inD && c == '\\') { k++; continue; }
                if (c == '"' && !inS) inD = !inD;
                else if (c == '\'' && !inD) inS = !inS;
                else if (c == '#' && !inS && !inD && (k == 0 || l[k - 1] == ' ')) return l.Substring(0, k);
            }
            return l;
        }
    }
}
