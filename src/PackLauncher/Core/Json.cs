using System.Collections;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace PackLauncher.Core
{
    /// <summary>JSON through the framework's own JavaScriptSerializer (System.Web.Extensions), so nothing is embedded.</summary>
    public static class Json
    {
        static JavaScriptSerializer Make() => new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 };

        /// <summary>Parses to Dictionary&lt;string, object&gt; / object[] / string / numbers / bool / null.</summary>
        public static object Parse(string text) => Make().DeserializeObject(text);

        public static T Deserialize<T>(string text) => Make().Deserialize<T>(text);

        public static string Serialize(object value) => Make().Serialize(value);

        public static IDictionary<string, object> AsObject(object o) => o as IDictionary<string, object>;

        public static IList AsList(object o) => o as IList;

        public static string Str(IDictionary<string, object> o, string key)
        {
            if (o == null || !o.TryGetValue(key, out var v) || v == null) return null;
            return v as string ?? v.ToString();
        }
    }
}
