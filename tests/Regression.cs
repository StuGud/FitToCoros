// Offline tests. No browser, account, network, or real activity data needed.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FitToCoros;

static class Regression
{
    static int checks;
    static readonly DateTime Epoch = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    static string root;
    static void Check(bool condition, string label)
    {
        if (!condition) throw new Exception("Failed: " + label);
        checks++;
    }

    // Only header signature and length matter to the scanner. Not a real activity.
    static byte[] Sample(byte marker, int length = 24576)
    {
        var b = new byte[length];
        b[0] = 14;
        b[1] = 0x20;
        BitConverter.GetBytes((uint)(length - b[0] - 2)).CopyTo(b, 4);
        Encoding.ASCII.GetBytes(".FIT").CopyTo(b, 8);
        b[14] = marker;
        return b;
    }
    static string Hash(byte[] b)
    {
        using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(b)).Replace("-", "");
    }
    static string DirectoryFor(string name)
    {
        return Directory.CreateDirectory(Path.Combine(root, name)).FullName;
    }
    static Scan Poll(Scanner sc, Settings state, int second)
    {
        var scan = sc.Poll(state.Folder, state.Baseline, state.Skip(second), Epoch.AddSeconds(second));
        foreach (string name in scan.Removed) state.Baseline.Remove(name);
        return scan;
    }
    static void Watch()
    {
        string dir = DirectoryFor("监控 A");
        File.WriteAllBytes(Path.Combine(dir,"a.FiT"),Sample(1));
        File.WriteAllBytes(Path.Combine(dir,"b.fit.bak"),Sample(2));
        File.WriteAllBytes(Path.Combine(dir,"c.tcx"),Sample(3));
        File.WriteAllBytes(Path.Combine(DirectoryFor("监控 A/sub"),"d.fit"),Sample(4));
        var state = new Settings { Folder = dir, Enabled = true, Baseline = Scanner.Snapshot(dir) };
        Check(state.Baseline.Count == 1 && state.Baseline.ContainsKey("A.fit"), "case-insensitive baseline, one level, FIT only");
        var sc = new Scanner();
        Check(Poll(sc,state,0).Next == null && Poll(sc,state,10).Next == null, "old files stay ignored");
        string tmp = Path.Combine(dir, "staging.part");
        byte[] bytes = Sample(5);
        File.WriteAllBytes(tmp,bytes);
        Check(Poll(sc,state,12).Next == null, "ignore staging files");
        string path = Path.Combine(dir,"骑行 Sam's 木桥.FIT");
        File.Move(tmp,path);
        Check(Poll(sc,state,20).Next == null && Poll(sc,state,24).Next == null, "rename to .FIT and settle");
        using (var c = Poll(sc,state,25).Next)
        {
            Check(c != null && c.Length == bytes.Length && c.Path == path && c.Hash == Hash(bytes), "intact candidate and SHA-256");
            Check(c.Stream.CanRead && !c.Stream.CanWrite, "read-only handle");
            using (var r = File.OpenRead(c.Path)) Check(r.ReadByte() == 14, "browser can read concurrently");
            bool locked = false;
            try { using (File.Open(c.Path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) {} }
            catch (IOException) { locked = true; }
            Check(locked, "no writer while submitting");
            state.History[c.Hash] = new Job { Name = Path.GetFileName(c.Path), Status = "accepted", Id = "Q1" };
        }
        Check(File.ReadAllBytes(path).SequenceEqual(bytes), "original contents untouched");
        string copy = Path.Combine(dir, "copy.fit");
        File.Copy(path,copy);
        File.Move(path,Path.Combine(dir,"renamed.fit"));
        Check(Poll(sc,state,26).Next == null && Poll(sc,state,31).Next == null, "copy and rename deduplicated");
        string save = Path.Combine(root, "state.json");
        Store.Save(state,save);
        File.WriteAllBytes(Path.Combine(dir,"offline.fit"),Sample(6));
        state = Store.Load(save);
        sc = new Scanner();
        Check(state.Baseline.ContainsKey("A.FIT") && state.History[Hash(bytes)].Id == "Q1", "persisted baseline and accepted receipt");
        Check(Poll(sc,state,40).Next == null, "restart still waits for stability");
        using (var c = Poll(sc,state,45).Next)
        {
            Check(c != null && c.Hash == Hash(Sample(6)), "find offline addition");
            state.History[c.Hash] = new Job { Name = "offline.fit", Status = "done" };
        }
        Check(Poll(sc,state,50).Next == null, "no repeats after restart");
        File.Delete(Path.Combine(dir,"a.FiT"));
        Check(Poll(sc,state,51).Removed.Contains("a.FiT") && state.Baseline.Count == 0, "retire absent baseline path");
        File.WriteAllBytes(Path.Combine(dir,"a.FiT"),Sample(7));
        Check(Poll(sc,state,52).Next == null, "settle reused path");
        using (var c = Poll(sc,state,57).Next) Check(c != null && c.Hash == Hash(Sample(7)), "allow reused path");
    }
    static void Batch()
    {
        string dir = DirectoryFor("batch");
        string old = Path.Combine(dir, "training.fit");
        File.WriteAllBytes(old, Sample(20));
        var state = new Settings { Folder = dir, Enabled = true, Baseline = Scanner.Snapshot(dir) };
        var sc = new Scanner();
        File.WriteAllBytes(old, Sample(21,25600));
        File.WriteAllBytes(Path.Combine(dir, "next.fit"), Sample(22));
        File.WriteAllBytes(Path.Combine(dir, "again.fit"), Sample(22));
        File.WriteAllBytes(Path.Combine(dir, "cycle.FIT"), Sample(23));
        string blocked = Path.Combine(dir, "busy.fit");
        File.WriteAllBytes(blocked, Sample(24));
        Check(Poll(sc,state,0).Next == null && state.Baseline.Count == 0, "replacing a pre-existing file retires baseline");
        var hashes = new HashSet<string> { Hash(Sample(21,25600)), Hash(Sample(22)), Hash(Sample(23)) };
        using (File.Open(blocked,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        {
            for (int t=5; t<8; t++)
            {
                using (var c = Poll(sc,state,t).Next)
                {
                    Check(c != null && hashes.Remove(c.Hash), "batch one-at-a-time and dedup " + t);
                    state.History[c.Hash] = new Job { Status = "unknown" };
                }
            }
            Check(hashes.Count == 0 && Poll(sc,state,8).Next == null, "processing stays independent of locked path");
        }
        using (var c = Poll(sc,state,9).Next)
            Check(c != null && c.Hash == Hash(Sample(24)), "batch resumes last file");
    }
    static void ChangingFiles()
    {
        var state = new Settings { Folder = DirectoryFor("changing") };
        string path = Path.Combine(state.Folder,"grow.fit");
        byte[] bytes = Sample(8);
        var sc = new Scanner();
        File.WriteAllBytes(path, bytes.Take(90).ToArray());
        Check(Poll(sc,state,0).Next == null, "partial initial");
        var truncated = Poll(sc,state,6);
        Check(truncated.Next == null && truncated.Notes.Count != 0, "length protects stalled partial write");
        Check(Poll(sc,state,42).Notes.Count == 0, "no repeated warnings");
        File.WriteAllBytes(path,bytes.Take(1000).ToArray());
        Check(Poll(sc,state,43).Next == null, "resumed write");
        File.WriteAllBytes(path,bytes);
        Check(Poll(sc,state,47).Next == null && Poll(sc,state,50).Next == null, "each change restarts settling period");
        using (var c = Poll(sc,state,52).Next)
        {
            Check(c != null && c.Hash == Hash(bytes),"complete partial file recovered");
            state.History[c.Hash] = new Job { Name = "grow.fit", Status = "retry", RetryAfter = 90, Attempts = 1 };
        }
        Check(Poll(sc,state,89).Next == null, "wait for retry deadline");
        using (var c = Poll(sc,state,90).Next)
        {
            Check(c != null && c.Hash == Hash(bytes), "retry on deadline");
            state.History[c.Hash].Status = "done";
        }
        File.WriteAllBytes(path,Sample(9,25000));
        Check(Poll(sc,state,92).Next == null, "settle replacement");
        using (var c = Poll(sc,state,100).Next)
        {
            Check(c != null && c.Hash == Hash(Sample(9,25000)), "replacement under same name");
            state.History[c.Hash] = new Job { Status = "done" };
        }
        string other = Path.Combine(state.Folder,"busy.fit");
        File.WriteAllBytes(other,Sample(10));
        using (File.Open(other, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Check(Poll(sc,state,110).Next == null && Poll(sc,state,116).Next == null, "defer locked file");
            var busy = Poll(sc,state,140);
            Check(busy.Next == null && busy.Notes.Count == 1, "warn for persistent lock");
            Check(Poll(sc,state,142).Notes.Count == 0, "one warning while locked");
        }
        using (var c = Poll(sc,state,145).Next) Check(c != null && c.Hash == Hash(Sample(10)), "unlocked file recovered");
    }
    static void InvalidFiles()
    {
        var state = new Settings { Folder = DirectoryFor("invalid") };
        string path = Path.Combine(state.Folder, "invalid.fit");
        var sc = new Scanner();
        int t = 0;
        foreach (int length in new[] {0, 3, 13, 14, 256, 21000})
        {
            File.WriteAllBytes(path, new byte[length]);
            Check(Poll(sc,state,t).Next == null && Poll(sc,state,t+6).Next == null, "invalid body of size " + length);
            t += 10;
        }
        var bytes = Sample(11,26000);
        for (int i = 4; i <= 7; i++) bytes[i] = 255;
        File.WriteAllBytes(path,bytes);
        Check(Poll(sc,state,t).Next == null && Poll(sc,state,t+6).Next == null,"unsigned declared length cannot overflow");
        File.WriteAllBytes(path,Sample(11));
        Check(Poll(sc,state,t+10).Next == null, "settle repaired invalid file");
        using (var c = Poll(sc,state,t+15).Next) Check(c != null && c.Hash == Hash(Sample(11)), "repaired FIT recovered");
    }
    static void Persistence()
    {
        string path = Path.Combine(root,"restart.json");
        var state = Store.Load(path);
        Check(!state.Enabled && state.History.Count == 0, "clean first run");
        state.Enabled = true;
        state.Folder = DirectoryFor("state");
        state.History.Add("H", new Job { Name = "测试.fit", Status = "sending" });
        state.History.Add("D", new Job { Status = "done" });
        state.History.Add("F", new Job { Status = "rejected" });
        state.History.Add("A", new Job { Id = "123", Status = "accepted" });
        state.History.Add("B", new Job { Id = "124", Status = "accepted" });
        state.History.Add("R", new Job { RetryAfter = 85, Attempts = 3, Status = "retry" });
        Store.Save(state,path);
        state = Store.Load(path);
        Check(state.Enabled && state.History["H"].Status == "unknown" && state.History["H"].Name == "测试.fit", "interrupted submit becomes unknown");
        Check(state.Skip(84).Count == 6 && state.Skip(85).SetEquals(new[]{"H","D","F","A","B"}), "only due retries resubmit");
        Check(!state.Apply(new Progress { Id = "other", Success = true }), "unknown server id ignored");
        Check(state.Apply(new Progress { Id = "123", Success = true }) && state.History["A"].Status == "done", "only correct job completed");
        Check(!state.Apply(new Progress { Id = "123", Success = false }) && state.History["A"].Status == "done", "ignore late events after completion");
        Check(state.Apply(new Progress { Id = "124", Success = false }) && state.History["B"].Status == "rejected", "server rejected job");
        Store.Save(state,path);
        Check(!File.Exists(path+".tmp") && Store.Load(path).History["B"].Status == "rejected", "atomic replacement");
        byte[] good = File.ReadAllBytes(path);
        Directory.CreateDirectory(path+".tmp");
        bool failed = false;
        try { Store.Save(state,path); }
        catch (UnauthorizedAccessException) { failed = true; }
        catch (IOException) { failed = true; }
        Check(failed && File.ReadAllBytes(path).SequenceEqual(good), "failed save leaves previous state intact");
        foreach (string bad in new[] {"{", "{\"Enabled\":true,\"Folder\":\"e:/studies\"}", "null", "{\"Enabled\":true,\"Folder\":\"\"}", "{\"History\":null}"})
        {
            File.WriteAllText(path,bad);
            bool rejected = false;
            try { Store.Load(path); }
            catch (Exception) { rejected = true; }
            Check(rejected, "refuse corrupted state " + bad);
        }
    }
    static object Parse(string json) { return Store.Json().DeserializeObject(json.Replace('\'', '"')); }
    static void Responses()
    {
        Check(Protocol.Receipt(Parse("{'result':'0000','data':{'id':1234567890123456789}}")) == "1234567890123456789", "large integer receipt");
        Check(Protocol.Receipt(Parse("{'result':'0000','data':{'id':'A7'}}")) == "A7", "string receipt");
        foreach (string bad in new[] {"{}", "{'result':'1019','data':{'id':5}}", "{'result':'ACCESS_TOKEN_IS_INVALID','data':{'id':6}}", "{'result':'1001'}", "{'result':'0000','data':{}}", "{'result':'0000','data':{'id':0}}", "{'result':'0000','data':{'id':' '}}"})
            Check(Protocol.Receipt(Parse(bad)) == null, "ignore invalid or unauthorized receipt " + bad);
        foreach (string id in new[] { "false", "true", "[]", "{}", "-10" })
        {
            var invalid = Parse("{'result':'0000','data':{'id':" + id + "}}");
            Check(Protocol.Receipt(invalid) == null, "malformed receipt id " + id);
            var invalidList = Parse("{'result':'0000','data':[{'id':" + id + ",'status':2}]}");
            Check(!Protocol.ReadList(invalidList).Any(), "malformed progress id " + id);
        }
        object list = Parse("{'result':'0000','data':[{'id':1,'status':0},{'id':2,'status':1},{'id':3,'status':3},{'id':4,'status':2,'errorSize':0},{'id':'5','status':2,'errorSize':1},{'id':6,'status':-1},{'id':'7','status':'2'},{'id':8,'status':2,'errorSize':'bad'},{'status':2}]}");
        var all = Protocol.ReadList(list).ToDictionary(p=>p.Id,p=>p.Success);
        Check(all.Count == 4 && all["4"] && !all["5"] && !all["6"] && all["7"], "completed, failed, server error, processing, unknown");
        Check(!Protocol.ReadList(Parse("{'result':'1019','data':[{'id':4,'status':2}]}")).Any(), "expired list has no authority");
        Check(!Protocol.ReadList(Parse("{'result':'0000','data':null}")).Any(), "missing list ignored");
        foreach (string host in new[] {"t","training","trainingcn","trainingeu","trainingsg"})
        {
            string origin = "https://"+host+".coros.com";
            Check(Protocol.Page(origin + Protocol.Activities) != null, "official page "+host);
            Check(Protocol.Target(origin + "/api/proxy/oss/sts", "GET") == "ready", "official startup "+host);
        }
        foreach (string host in new[] {"teamapi","teamcnapi","teameuapi","teamsgapi"})
        {
            string api = "https://"+host+".coros.com/activity/fit/";
            Check(Protocol.Target(api+"import", "POST") == "submit", "official submission "+host);
            Check(Protocol.Target(api+"getImportSportList?x=y","POST") == "list", "official progress "+host);
            Check(Protocol.Target(api+"import","OPTIONS") == "" && Protocol.Target(api+"import","GET") == "", "unrelated methods "+host);
            Check(Protocol.Target(api+"importOther","POST") == "", "unrelated endpoint "+host);
        }
        foreach (string origin in new[] {"http://t.coros.com","https://other.coros.com","https://t.coros.com.test","https://t.coros.com:9876","https://u@t.coros.com","https://t.coros.com@example.org","file:///","invalid"})
            Check(Protocol.Page(origin+Protocol.Activities) == null, "skip unexpected page "+origin);
        foreach (string origin in new[] {"http://teamapi.coros.com","https://teamapi.coros.com.example.com","https://u@teamapi.coros.com","https://teamapi.coros.com:9876","https://t.coros.com"})
            Check(Protocol.Target(origin+"/activity/fit/import","POST") == "", "skip unexpected response "+origin);
    }
    public static void Main()
    {
        root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "FitToCorosTests_" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            Watch();
            Batch();
            ChangingFiles();
            InvalidFiles();
            Persistence();
            Responses();
            Console.WriteLine("PASS: " + checks + " offline checks");
        }
        finally { Directory.Delete(root,true); }
    }
}
