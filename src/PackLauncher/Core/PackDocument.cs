using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace PackLauncher.Core
{
    /// <summary>A JSON object that keeps its fields in the order they were read or added.</summary>
    public sealed class JsonObj
    {
        public readonly List<KeyValuePair<string, object>> Fields = new List<KeyValuePair<string, object>>();

        public bool Has(string key) => Fields.Any(f => f.Key == key);

        public object Get(string key) => Fields.FirstOrDefault(f => f.Key == key).Value;

        /// <summary>Replaces the value in place, or adds the field at <paramref name="insertAt"/> (default: the end).</summary>
        public void Set(string key, object value, int insertAt = -1)
        {
            int i = Fields.FindIndex(f => f.Key == key);
            if (i >= 0) { Fields[i] = new KeyValuePair<string, object>(key, value); return; }
            var kv = new KeyValuePair<string, object>(key, value);
            if (insertAt < 0 || insertAt > Fields.Count) Fields.Add(kv); else Fields.Insert(insertAt, kv);
        }
    }

    /// <summary>
    /// A pack file kept as written, for the pack editor. Every field is kept in its order, including fields this
    /// version doesn't use ("replaces", or anything newer); only the parts that are edited change. The file is written
    /// back in the same layout as the packs in this repo: two-space indent, one value per line, and the file's own line ends.
    /// </summary>
    public sealed class PackDocument
    {
        public JsonObj Root { get; private set; }
        /// <summary>Kept from the file as read: CRLF or LF line ends, and whether it ends with a line end.</summary>
        bool crlf, finalNewline = true;

        public static PackDocument Parse(string json)
        {
            object parsed;
            try { parsed = Json.Parse(json); }
            catch (Exception e) { throw new FormatException("The pack file is not valid JSON: " + e.Message); }
            if (!(Convert(parsed) is JsonObj root)) throw new FormatException("The pack file must be a JSON object with a \"sources\" list.");
            return new PackDocument { Root = root, crlf = json.Contains("\r\n"), finalNewline = json.EndsWith("\n") };
        }

        /// <summary>JavaScriptSerializer gives dictionaries (filled in document order) and arrays; turn them into ordered objects and lists.</summary>
        static object Convert(object o)
        {
            if (o is IDictionary<string, object> d)
            {
                var obj = new JsonObj();
                foreach (var kv in d) obj.Fields.Add(new KeyValuePair<string, object>(kv.Key, Convert(kv.Value)));
                return obj;
            }
            if (o is IList l && !(o is string)) return l.Cast<object>().Select(Convert).ToList();
            return o;
        }

        public string ToJson()
        {
            var text = JsonWriter.Write(Root); // LF, ends with one; strings never hold a raw line break (it's written as \n)
            if (!finalNewline) text = text.Substring(0, text.Length - 1);
            return crlf ? text.Replace("\n", "\r\n") : text;
        }

        /// <summary>The pack as the installer reads it (throws FormatException with the parser's message if it isn't valid).</summary>
        public Pack ToPack() => PackParser.Parse(ToJson());

        // ---- name and description ----

        public string Name
        {
            get => Root.Get("name") as string;
            set => SetText("name", value, 0);
        }

        public string Description
        {
            get => Root.Get("description") as string;
            set => SetText("description", value, Root.Has("name") ? Root.Fields.FindIndex(f => f.Key == "name") + 1 : 0);
        }

        void SetText(string key, string value, int insertAt)
        {
            if (!Root.Has(key) && string.IsNullOrEmpty(value)) return; // don't add an empty field the file didn't have
            Root.Set(key, value ?? "", insertAt);
        }

        // ---- sources ----

        public List<object> Sources
        {
            get
            {
                if (Root.Get("sources") is List<object> l) return l;
                var n = new List<object>();
                Root.Set("sources", n);
                return n;
            }
        }

        JsonObj Source(int i) => i >= 0 && i < Sources.Count ? Sources[i] as JsonObj : null;

        public string SourceType(int i) => Source(i)?.Get("type") as string;

        /// <summary>The list field that holds a source's entries: "mods" or "repos" (null for a profile code).</summary>
        static string ListField(string type) => type == "github" ? "repos" : type == "thunderstore-code" ? null : "mods";

        List<object> Items(int source)
        {
            var s = Source(source);
            var field = s == null ? null : ListField(s.Get("type") as string);
            return field == null ? null : s.Get(field) as List<object>;
        }

        /// <summary>The text of one entry of a thunderstore or github source.</summary>
        public string Entry(int source, int item)
        {
            var l = Items(source);
            return l != null && item >= 0 && item < l.Count ? l[item] as string : null;
        }

        /// <summary>Only thunderstore and github entries are edited in the window; url and nexus entries are edited in the file.</summary>
        public bool CanEditEntry(int source, int item) => (SourceType(source) == "thunderstore" || SourceType(source) == "github") && Entry(source, item) != null;

        /// <summary>
        /// Adds a mod: "Author-Mod" / "Author-Mod-1.2.3" (Thunderstore) or "owner/repo" / "owner/repo@tag" (GitHub release).
        /// A Thunderstore mod already in a thunderstore source gets the new version instead of a second line.
        /// Returns what was done, for the window's status line.
        /// </summary>
        public string AddMod(string text)
        {
            var t = (text ?? "").Trim();
            if (t.Length == 0) throw new FormatException("Type a mod: Author-Mod, Author-Mod-1.2.3, owner/repo or owner/repo@tag.");
            if (t.Contains("/"))
            {
                var repo = GitHubSource.ParseRepo(t);
                var norm = repo.ToString();
                for (int s = 0; s < Sources.Count; s++)
                    if (SourceType(s) == "github" && Items(s) is List<object> l)
                        foreach (var e in l.OfType<string>())
                        {
                            GitHubRepo have;
                            try { have = GitHubSource.ParseRepo(e); } catch (FormatException) { continue; }
                            if (have.Slug.Equals(repo.Slug, StringComparison.OrdinalIgnoreCase) && string.Equals(have.Tag, repo.Tag, StringComparison.OrdinalIgnoreCase))
                                throw new FormatException($"{norm} is already in the pack.");
                        }
                int at = LastSourceOf("github");
                if (at < 0)
                {
                    // a new github source goes last: later sources win, so it replaces a Thunderstore copy of the same mod
                    Sources.Add(new JsonObj { Fields = { new KeyValuePair<string, object>("type", "github"), new KeyValuePair<string, object>("repos", new List<object>()) } });
                    at = Sources.Count - 1;
                }
                Items(at).Add(norm);
                return $"Added GitHub release {norm}" + (repo.Tag == null ? " (latest)" : "");
            }
            if (!PackageId.TryParse(t, out var id, out var err)) throw new FormatException(err);
            for (int s = 0; s < Sources.Count; s++)
                if (SourceType(s) == "thunderstore" && Items(s) is List<object> l)
                    for (int i = 0; i < l.Count; i++)
                        if (l[i] is string e && PackageId.TryParse(e, out var have, out _) && have.Key.Equals(id.Key, StringComparison.OrdinalIgnoreCase))
                        {
                            if (string.Equals(have.Version, id.Version)) throw new FormatException($"{id} is already in the pack.");
                            l[i] = id.ToString();
                            return $"{id.Key}: version changed from {have.Version ?? "latest"} to {id.Version ?? "latest"}";
                        }
            int ts = LastSourceOf("thunderstore");
            if (ts < 0)
            {
                // a new thunderstore source goes after any profile codes (so it wins over them) and before everything else
                ts = LastSourceOf("thunderstore-code") + 1;
                Sources.Insert(ts, new JsonObj { Fields = { new KeyValuePair<string, object>("type", "thunderstore"), new KeyValuePair<string, object>("mods", new List<object>()) } });
            }
            Items(ts).Add(id.ToString());
            return $"Added Thunderstore mod {id}" + (id.Version == null ? " (latest)" : "");
        }

        int LastSourceOf(string type)
        {
            for (int s = Sources.Count - 1; s >= 0; s--) if (SourceType(s) == type && (type == "thunderstore-code" || Items(s) != null)) return s;
            return -1;
        }

        /// <summary>Removes one entry (item &gt;= 0) or a whole source (item = -1). A source left empty is removed too.</summary>
        public string Remove(int source, int item)
        {
            if (Source(source) == null) throw new ArgumentOutOfRangeException(nameof(source));
            var type = SourceType(source);
            if (item < 0)
            {
                Sources.RemoveAt(source);
                return $"Removed source {source + 1} ({type})";
            }
            var l = Items(source);
            if (l == null || item >= l.Count) throw new ArgumentOutOfRangeException(nameof(item));
            var what = l[item] as string ?? Json.Serialize(l[item] is JsonObj o ? o.Fields.ToDictionary(f => f.Key, f => f.Value) : l[item]);
            l.RemoveAt(item);
            if (l.Count == 0) Sources.RemoveAt(source); // the installer refuses empty lists
            return $"Removed {what}";
        }

        /// <summary>Changes a thunderstore entry's version (empty = latest) or a github entry's release tag (empty = latest).</summary>
        public string SetVersion(int source, int item, string version)
        {
            if (!CanEditEntry(source, item)) throw new InvalidOperationException("Only Thunderstore mods and GitHub releases can be changed here; edit url and nexus entries in the file.");
            var v = (version ?? "").Trim();
            var l = Items(source);
            var old = (string)l[item];
            if (SourceType(source) == "github")
            {
                var r = GitHubSource.ParseRepo(old);
                var updated = GitHubSource.ParseRepo(v.Length == 0 ? r.Slug : r.Slug + "@" + v);
                l[item] = updated.ToString();
                return $"{r.Slug}: release {r.Tag ?? "latest"} -> {updated.Tag ?? "latest"}";
            }
            var id = PackageId.Parse(old);
            if (!PackageId.TryParse(v.Length == 0 ? id.Key : id.Key + "-" + v, out var nid, out _))
                throw new FormatException($"\"{v}\" is not a Thunderstore version (like 1.2.3); leave it empty for the latest.");
            l[item] = nid.ToString();
            return $"{id.Key}: {id.Version ?? "latest"} -> {nid.Version ?? "latest"}";
        }
    }

    /// <summary>Writes JSON in the layout of this repo's pack files.</summary>
    public static class JsonWriter
    {
        public static string Write(object value)
        {
            var sb = new StringBuilder();
            WriteValue(sb, value, 0);
            sb.Append('\n');
            return sb.ToString();
        }

        static void Indent(StringBuilder sb, int level) => sb.Append(' ', level * 2);

        static void WriteValue(StringBuilder sb, object v, int level)
        {
            switch (v)
            {
                case null: sb.Append("null"); break;
                case string s: WriteString(sb, s); break;
                case bool b: sb.Append(b ? "true" : "false"); break;
                case JsonObj o:
                    if (o.Fields.Count == 0) { sb.Append("{}"); break; }
                    sb.Append("{\n");
                    for (int i = 0; i < o.Fields.Count; i++)
                    {
                        Indent(sb, level + 1);
                        WriteString(sb, o.Fields[i].Key);
                        sb.Append(": ");
                        WriteValue(sb, o.Fields[i].Value, level + 1);
                        if (i < o.Fields.Count - 1) sb.Append(',');
                        sb.Append('\n');
                    }
                    Indent(sb, level); sb.Append('}');
                    break;
                case IDictionary<string, object> d:
                    var conv = new JsonObj();
                    foreach (var kv in d) conv.Fields.Add(kv);
                    WriteValue(sb, conv, level);
                    break;
                case IList l:
                    if (l.Count == 0) { sb.Append("[]"); break; }
                    sb.Append("[\n");
                    for (int i = 0; i < l.Count; i++)
                    {
                        Indent(sb, level + 1);
                        WriteValue(sb, l[i], level + 1);
                        if (i < l.Count - 1) sb.Append(',');
                        sb.Append('\n');
                    }
                    Indent(sb, level); sb.Append(']');
                    break;
                case IFormattable f: sb.Append(f.ToString(null, CultureInfo.InvariantCulture)); break;
                default: WriteString(sb, v.ToString()); break;
            }
        }

        static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (var c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4")); else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
