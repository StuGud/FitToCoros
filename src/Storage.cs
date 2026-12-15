using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace FitToCoros
{
    public sealed class Job
    {
        public string Name { get; set; }
        public string Status { get; set; } // sending, accepted, done, rejected, unknown, retry
        public string Id { get; set; }
        public int Attempts { get; set; }
        public long RetryAfter { get; set; }
    }
    public sealed class Settings
    {
        public string Folder { get; set; }
        public bool Enabled { get; set; }
        public Dictionary<string, string> Baseline { get; set; }
        public Dictionary<string, Job> History { get; set; }
        public Settings()
        {
            Folder = "";
            Baseline = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            History = new Dictionary<string, Job>();
        }
        public HashSet<string> Skip(long now)
        {
            return new HashSet<string>(History.Where(x => x.Value.Status != "retry" ||
                x.Value.RetryAfter > now).Select(x => x.Key));
        }
        public bool Apply(Progress item)
        {
            var job = History.Values.FirstOrDefault(j => j.Id == item.Id && j.Status == "accepted");
            if (job == null) return false;
            job.Status = item.Success ? "done" : "rejected";
            return true;
        }
    }
    public static class Store
    {
        public static readonly string Home = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FitToCoros");
        public static string Filename { get { return Path.Combine(Home, "state.json"); } }
        public static Settings Load(string path)
        {
            if (!File.Exists(path)) return new Settings();
            string text = File.ReadAllText(path, Encoding.UTF8).Trim();
            var json = Json();
            if (!text.EndsWith("}")) throw new InvalidDataException("记录文件被截断。");
            var raw = json.DeserializeObject(text) as Dictionary<string,object>;
            if (raw == null || !raw.ContainsKey("Folder") || !raw.ContainsKey("Enabled") ||
                !raw.ContainsKey("Baseline") || !raw.ContainsKey("History") ||
                !(raw["Enabled"] is bool) || !(raw["Folder"] is string) ||
                !(raw["Baseline"] is Dictionary<string,object>) || !(raw["History"] is Dictionary<string,object>))
                throw new InvalidDataException("保存的监控状态缺少字段。");
            var s = json.Deserialize<Settings>(text);
            if (s == null || s.Baseline == null || s.History == null ||
                (s.Enabled && string.IsNullOrWhiteSpace(s.Folder)))
                throw new InvalidDataException("保存的监控状态不完整。");
            s.Baseline = new Dictionary<string, string>(s.Baseline, StringComparer.OrdinalIgnoreCase);
            foreach (var job in s.History.Values)
                if (job.Status == "sending") job.Status = "unknown";  // crashed during submission
            return s;
        }
        public static void Save(Settings s, string path)
        {
            string tmp = path + ".tmp";
            byte[] bytes = Encoding.UTF8.GetBytes(Json().Serialize(s));
            using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                f.Write(bytes, 0, bytes.Length);
                f.Flush(true);
            }
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
        public static JavaScriptSerializer Json()
        {
            return new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024, RecursionLimit = 40 };
        }
    }
    public sealed class Candidate : IDisposable
    {
        public string Path, Hash;
        public long Length;
        public FileStream Stream;
        public void Dispose() { if (Stream != null) Stream.Dispose(); }
    }
    public sealed class Scan
    {
        public List<string> Removed = new List<string>();
        public List<string> Notes = new List<string>();
        public Candidate Next;
    }
    public sealed class Scanner
    {
        class Seen
        {
            public string Stamp;
            public DateTime Since;
            public string Hash;
            public bool Warned, Invalid;
        }
        readonly Dictionary<string, Seen> seen =
            new Dictionary<string, Seen>(StringComparer.OrdinalIgnoreCase);
        static string Stamp(FileInfo f)
        {
            return f.Length + "/" + f.LastWriteTimeUtc.Ticks + "/" + f.CreationTimeUtc.Ticks;
        }
        static IEnumerable<FileInfo> Files(string folder)
        {
            return new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.TopDirectoryOnly)
                .Where(f => f.Extension.Equals(".fit", StringComparison.OrdinalIgnoreCase));
        }
        public static Dictionary<string, string> Snapshot(string folder)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in Files(folder)) result[f.Name] = Stamp(f);
            return result;
        }
        // Check the FIT header and the declared data length before giving the file to the website.
        static string Problem(Stream input)
        {
            if (input.Length < 14) return "尚未写完或缺少 FIT 文件头";
            byte[] header = new byte[12];
            if (input.Read(header, 0, 12) != 12 || header[0] < 12 ||
                Encoding.ASCII.GetString(header, 8, 4) != ".FIT") return "未找到有效的 FIT 文件头";
            long required = header[0] + (long)BitConverter.ToUInt32(header, 4) + 2;
            if (input.Length < required) return "数据尚未写完，等待文件继续变化";
            if (input.Length > 200L * 1024 * 1024) return "超过 COROS 说明中的 200 MB 上限";
            return null;
        }
        public Scan Poll(string folder, Dictionary<string,string> baseline,
                         HashSet<string> skip, DateTime now)
        {
            var result = new Scan();
            var files = Files(folder).ToList();
            var present = new HashSet<string>(files.Select(x => x.Name), StringComparer.OrdinalIgnoreCase);
            result.Removed.AddRange(baseline.Keys.Where(n => !present.Contains(n)));
            foreach (var n in seen.Keys.Where(n => !present.Contains(n)).ToList()) seen.Remove(n);
            foreach (var f in files)
            {
                Seen old = null;
                try
                {
                    string stamp = Stamp(f), previous;
                    if (baseline.TryGetValue(f.Name, out previous))
                    {
                        if (stamp == previous) continue;
                        result.Removed.Add(f.Name);
                    }
                    if (!seen.TryGetValue(f.Name, out old) || old.Stamp != stamp)
                    {
                        seen[f.Name] = new Seen { Stamp = stamp, Since = now };
                        continue;
                    }
                    if ((now - old.Since).TotalSeconds < 5 || old.Invalid ||
                        (old.Hash != null && skip.Contains(old.Hash))) continue;
                    if ((f.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        result.Notes.Add("跳过链接或云端占位文件  " + f.Name);
                        old.Invalid = true;
                        continue;
                    }
                    FileStream stream = null;
                    try
                    {
                        // On Windows, deny concurrent writes and replacement during selection / upload.
                        stream = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
                        f.Refresh();
                        if (Stamp(f) != stamp || stream.Length != f.Length ||
                            (f.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        string problem = Problem(stream);
                        if (problem != null)
                        {
                            result.Notes.Add(f.Name + "  ·  " + problem);
                            old.Invalid = true;
                            continue;
                        }
                        stream.Position = 0;
                        using (var sha = SHA256.Create())
                            old.Hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                        if (skip.Contains(old.Hash))
                        {
                            result.Notes.Add("已记录相同内容，跳过  " + f.Name);
                            continue;
                        }
                        result.Next = new Candidate { Stream = stream, Path = f.FullName,
                                                       Length = stream.Length, Hash = old.Hash };
                        stream = null;
                        break;
                    }
                    finally { if (stream != null) stream.Dispose(); }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    if (old != null && !old.Warned && (now - old.Since).TotalSeconds > 25)
                    {
                        old.Warned = true;
                        result.Notes.Add("文件占用或无法读取，会再试  " + f.Name);
                    }
                }
            }
            return result;
        }
    }
}
