// Test double for the WebView2 surface used by Hub. Compile WITHOUT the real browser assemblies.
// No browser, network, saved profile, or activity file is opened by this test.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using FitToCoros;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Microsoft.Web.WebView2.WinForms
{
    public class WebView2
    {
        public readonly CoreWebView2 CoreWebView2 = new CoreWebView2();
        public bool FailInit;
        public Task EnsureCoreWebView2Async(CoreWebView2Environment env)
        {
            if (FailInit) throw new InvalidOperationException("Simulated WebView2 runtime unavailable");
            return Task.CompletedTask;
        }
    }
}

namespace Microsoft.Web.WebView2.Core
{
    public class CoreWebView2Environment
    {
        public static Task<CoreWebView2Environment> CreateAsync(string unused, string profile)
        { return Task.FromResult(new CoreWebView2Environment()); }
    }
    public class Options
    {
        public bool IsPasswordAutosaveEnabled = true, IsGeneralAutofillEnabled = true,
            AreDevToolsEnabled = true, AreHostObjectsAllowed = true, IsWebMessageEnabled = true,
            AreDefaultContextMenusEnabled = true;
    }
    public class Navigation : EventArgs
    {
        public string Uri;
        public bool Cancel, Handled;
    }
    public class Request
    {
        public string Uri, Method;
    }
    public class Response
    {
        public int StatusCode, Reads;
        public string Body;
        public Task<Stream> GetContentAsync()
        {
            Reads++;
            return Task.FromResult<Stream>(Body == null ? null : new MemoryStream(Encoding.UTF8.GetBytes(Body)));
        }
    }
    public class CoreWebView2WebResourceResponseReceivedEventArgs : EventArgs
    {
        public Request Request;
        public Response Response;
    }
    public enum CoreWebView2WebResourceContext { All }
    public class CoreWebView2
    {
        public readonly Options Settings = new Options();
        public event EventHandler<Navigation> NewWindowRequested, NavigationStarting;
        public event EventHandler<CoreWebView2WebResourceResponseReceivedEventArgs> WebResourceRequested, WebResourceResponseReceived;
        public string Source = "about:blank", Scenario;
        public int Posts, Selections, Clicks, Marks, Notes, ProgressReads;
        public bool GuardInstalled, Released, BeforeClick, ChangedInput;
        public string Selection;
        public Response Preparation;
        public const string SubmitUrl = "https://teamcnapi.coros.com/activity/fit/import";
        public const string ListUrl = "https://teamcnapi.coros.com/activity/fit/getImportSportList";
        public void AddWebResourceRequestedFilter(string filter, CoreWebView2WebResourceContext context)
        { GuardInstalled = filter.Contains("/activity/fit/import"); }
        public void Navigate(string uri)
        {
            var ev = new Navigation { Uri = uri };
            NavigationStarting(this,ev);
            if (!ev.Cancel) Source = uri;
        }
        public bool PopupBlocked()
        {
            var ev = new Navigation();
            NewWindowRequested(this, ev);
            return ev.Handled;
        }
        public Response Deliver(string url, string method, int status, string body)
        {
            var response = new Response { StatusCode = status, Body = body };
            WebResourceResponseReceived(this, new CoreWebView2WebResourceResponseReceivedEventArgs {
                Request = new Request { Uri = url, Method = method }, Response = response
            });
            return response;
        }
        void Post()
        {
            Posts++;
            WebResourceRequested(this, new CoreWebView2WebResourceResponseReceivedEventArgs {
                Request = new Request { Uri = SubmitUrl, Method = "POST" }
            });
            switch (Scenario)
            {
                case "http": Deliver(SubmitUrl,"POST",503,"{}"); break;
                case "refusal": Deliver(SubmitUrl,"POST",200,"{\"result\":\"3001\",\"data\":{\"id\":12}}"); break;
                case "badid": Deliver(SubmitUrl,"POST",200,"{\"result\":\"0000\",\"data\":{\"id\":false}}"); break;
                case "malformed":
                    Deliver(SubmitUrl,"POST",200,"<html>");
                    // Terminate the wait via a realistic login redirect after unreadable data.
                    Source = "https://trainingcn.coros.com/login";
                    break;
                case "lost": throw new InvalidOperationException("Simulated lost browser after POST");
                case "refresh":
                    Deliver(SubmitUrl,"POST",200,"{\"result\":\"1019\"}");
                    goto default;
                default: Deliver(SubmitUrl,"POST",200,"{\"result\":\"0000\",\"data\":{\"id\":1234567890123456789}}"); break;
            }
        }
        public Task<string> ExecuteScriptAsync(string expression)
        {
            string args = expression.Substring(expression.LastIndexOf(")(",StringComparison.Ordinal)+2).TrimEnd(')');
            var values = (object[])Store.Json().DeserializeObject("[" + args + "]");
            bool result = true;
            switch ((string)values[0])
            {
                case "ready": result = Scenario != "denied"; break;
                case "open":
                    if (Scenario == "denied") return Task.FromResult("false");
                    if (Scenario == "signin") { Source = "https://t.coros.com/login"; break; }
                    Preparation = Deliver("https://t.coros.com/api/proxy/oss/sts","GET",Scenario=="init403"?403:200,"private");
                    break;
                case "submit":
                    if (!BeforeClick || !Released || !ChangedInput || (string)values[1] != Path.GetFileName(Selection)
                        || Convert.ToInt64(values[2]) != 30720) throw new Exception("Wrong selection or operation order");
                    if (Scenario == "disabled") return Task.FromResult("false");
                    Clicks++;
                    if (Scenario == "offline") break;
                    Post();
                    break;
                case "uploading": result = ++ProgressReads == 1; break;
                default: throw new Exception("Unexpected script");
            }
            return Task.FromResult(result ? "true" : "false");
        }
        public Task<string> CallDevToolsProtocolMethodAsync(string method, string args)
        {
            object root = Store.Json().DeserializeObject(args);
            if (method == "Runtime.evaluate")
            {
                if (!Protocol.Value(root,"expression").Contains(")(\"input\"")) throw new Exception("Not an input query");
                return Task.FromResult("{\"result\":{\"objectId\":\"fakeInput\"}}");
            }
            if (Protocol.Value(root,"objectId") != "fakeInput") throw new Exception("Wrong input");
            if (method == "DOM.setFileInputFiles")
            {
                Selections++;
                Selection = (string)((object[])Protocol.Field(root,"files")).Single();
                ChangedInput = true;
            }
            else if (method == "Runtime.releaseObject") Released = true;
            else throw new Exception("Unexpected CDP method");
            return Task.FromResult("{}");
        }
    }
}

static class HubChecks
{
    static int count;
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("Failed: " + message);
        Interlocked.Increment(ref count);
    }
    static async Task Test(string mode)
    {
        var hub = new Hub();
        var view = new WebView2 { FailInit = mode == "runtime" };
        var c = view.CoreWebView2;
        c.Scenario = mode;
        if (mode == "runtime")
        {
            bool missing = false;
            try { await hub.Init(view); } catch (InvalidOperationException) { missing = true; }
            Check(missing && !hub.Loaded && !await hub.Ready(), "missing WebView2 runtime");
            return;
        }
        await hub.Init(view);
        Check(hub.Loaded && c.Source == Protocol.Start && hub.PageHost == "t.coros.com" && c.GuardInstalled, mode + " startup");
        if (mode == "ok")
        {
            Check(c.PopupBlocked() && !c.Settings.IsPasswordAutosaveEnabled && !c.Settings.IsGeneralAutofillEnabled, "profile settings");
            c.Navigate("https://t.coros.com.invalid.example/admin/views/activities");
            Check(c.Source == Protocol.Start, "reject unexpected origin");
            c.Navigate("https://trainingcn.coros.com/login");
            Check(hub.Login && !await hub.Ready(), "login page");
            hub.Go();
            Check(hub.PageHost == "trainingcn.coros.com" && await hub.Ready(), "return to regional hub");
            Check(c.Deliver("https://outside.example/activity/fit/getImportSportList","POST",200,"{}").Reads == 0, "unrelated response left unread");
        }
        var file = new Candidate { Path = Path.Combine("local","晨跑 Sam's.FIT"), Length = 30720 };
        var progress = new List<Progress>();
        hub.Updated += item => progress.Add(item);
        string id = null;
        Exception thrown = null;
        try
        {
            id = await hub.Upload(file, () => { c.Marks++; c.BeforeClick = true; return mode != "cancel"; }, text => c.Notes++);
        }
        catch (Exception e) { thrown = e; }
        Check(c.Preparation == null || c.Preparation.Reads == 0, mode + " keep storage response private");
        if (new[]{"denied","signin","init403"}.Contains(mode))
        {
            Check(thrown is IOException && c.Posts == 0 && c.Selections == 0 && c.Marks == 0, mode + " no file handoff");
            return;
        }
        Check(c.Selections == 1 && c.Selection == file.Path && c.Released && c.Marks == 1, mode + " one selection, mark and release");
        if (mode == "cancel" || mode == "disabled")
        {
            Check((mode == "cancel" ? thrown is OperationCanceledException : thrown is IOException) &&
                c.Clicks == 0 && c.Posts == 0 && c.Notes == 0, mode + " no upload");
            return;
        }
        if (mode == "offline")
        {
            Check(thrown is IOException && c.Clicks == 1 && c.Posts == 0 && c.ProgressReads == 2, "disconnect before POST can retry");
            return;
        }
        Check(c.Clicks == 1 && c.Posts == 1, mode + " single submission");
        if (mode != "ok" && mode != "refresh")
        {
            Check(thrown is UncertainException && id == null && progress.Count == 0, mode + " never mark successful or blindly retry");
            return;
        }
        Check(thrown == null && id == "1234567890123456789" && c.Notes == 1 && progress.Count == 0, mode + " receipt precedes server result");
        await Task.Delay(50);
        c.Deliver(CoreWebView2.ListUrl,"POST",200,"{\"result\":\"0000\",\"data\":[{\"id\":1234567890123456789,\"status\":1}]}");
        Check(progress.Count == 0,"pending task has no final result");
        await Task.Delay(50);
        c.Deliver(CoreWebView2.ListUrl,"POST",200,"{\"result\":\"0000\",\"data\":[{\"id\":1234567890123456789,\"status\":2,\"errorSize\":0},{\"id\":99,\"status\":2,\"errorSize\":1}]}");
        Check(progress.Count == 2 && progress[0].Id == id && progress[0].Success &&
              progress[1].Id == "99" && !progress[1].Success, mode + " asynchronous per-task completion");
    }
    public static void Main()
    {
        string[] modes = {"ok","runtime","denied","init403","signin","cancel","disabled","offline","http","refusal","badid","malformed","lost","refresh"};
        var run = Task.WhenAll(modes.Select(Test));
        if (Task.WhenAny(run, Task.Delay(12000)).GetAwaiter().GetResult() != run) throw new TimeoutException("Simulated WebView timed out");
        run.GetAwaiter().GetResult();
        Console.WriteLine("PASS: " + count + " checks in " + modes.Length + " offline WebView scenarios");
    }
}
