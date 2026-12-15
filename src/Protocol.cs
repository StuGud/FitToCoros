using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Reflection;

namespace FitToCoros
{
    // Responses observed from the official web page, never direct API calls.
    public sealed class Progress
    {
        public string Id;
        public bool Success;
    }
    public static class Protocol
    {
        public const string Activities = "/admin/views/activities";
        public const string Start = "https://t.coros.com" + Activities;
        const string Import = "/activity/fit/import";
        const string List = "/activity/fit/getImportSportList";
        static readonly string[] Pages = { "t.coros.com", "training.coros.com", "trainingcn.coros.com",
                                            "trainingeu.coros.com", "trainingsg.coros.com" };
        static readonly string[] Hosts = { "teamapi.coros.com", "teamcnapi.coros.com",
                                            "teameuapi.coros.com", "teamsgapi.coros.com" };
        static Uri Safe(string url)
        {
            Uri u;
            return Uri.TryCreate(url, UriKind.Absolute, out u) && u.Scheme == "https" &&
                u.IsDefaultPort && u.UserInfo == "" ? u : null;
        }
        public static Uri Page(string url)
        {
            var u = Safe(url);
            return u != null && Pages.Contains(u.Host) ? u : null;
        }
        public static string Target(string url, string method)
        {
            var u = Safe(url);
            if (u == null) return "";
            if (method == "GET" && Pages.Contains(u.Host) && u.AbsolutePath == "/api/proxy/oss/sts") return "ready";
            if (method != "POST" || !Hosts.Contains(u.Host)) return "";
            if (u.AbsolutePath == Import) return "submit";
            if (u.AbsolutePath == List) return "list";
            return "";
        }
        public static object Field(object data, string key)
        {
            var map = data as Dictionary<string,object>;
            object result;
            return map != null && map.TryGetValue(key, out result) ? result : null;
        }
        public static string Value(object data, string key)
        {
            return Convert.ToString(Field(data,key), CultureInfo.InvariantCulture);
        }
        static string Identifier(object item)
        {
            var value = Field(item,"id");
            if (!(value is string || value is int || value is long || value is decimal)) return null;
            string id = Value(item,"id");
            if (string.IsNullOrWhiteSpace(id) || id.Length > 127 || !char.IsLetterOrDigit(id[0]) ||
                id.Any(c => !char.IsLetterOrDigit(c) && c != '-' && c != '_') || id.All(c => c == '0')) return null;
            return id;
        }
        public static string Receipt(object root)
        {
            return Value(root, "result") == "0000" ? Identifier(Field(root, "data")) : null;
        }
        public static IEnumerable<Progress> ReadList(object root)
        {
            if (Value(root, "result") != "0000") yield break;
            var data = Field(root, "data") as IEnumerable;
            if (data == null) yield break;
            foreach (object item in data)
            {
                int status, count = 0;
                string id = Identifier(item);
                if (string.IsNullOrEmpty(id) || !int.TryParse(Value(item, "status"), out status)) continue;
                if (status != 2 && status >= 0) continue;
                if (status == 2 && Field(item,"errorSize") != null && !int.TryParse(Value(item,"errorSize"),out count)) continue;
                yield return new Progress { Id = id, Success = status == 2 && count == 0 };
            }
        }
        public static string Script()
        {
            using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("actions.js")))
                return r.ReadToEnd();
        }
    }
}
