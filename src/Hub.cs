using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace FitToCoros
{
    public sealed class Hub
    {
        CoreWebView2 core;
        readonly string script = Protocol.Script();
        public event Action<Progress> Updated;
        public bool Loaded { get { return core != null; } }
        public bool Login
        {
            get
            {
                var page = Loaded ? Protocol.Page(core.Source) : null;
                return page != null && page.AbsolutePath.StartsWith("/login",StringComparison.Ordinal);
            }
        }
        public string PageHost
        {
            get
            {
                var page = Loaded ? Protocol.Page(core.Source) : null;
                return page == null ? "" : page.Host;
            }
        }
        sealed class Pending
        {
            public bool Started, Posted, Prepared, PreparationFailed;
            public string Id, Error;
        }
        Pending current;
        public async Task Init(WebView2 browser)
        {
            string profile = Path.Combine(Store.Home, "WebView");
            var env = await CoreWebView2Environment.CreateAsync(null, profile);
            await browser.EnsureCoreWebView2Async(env);
            var c = browser.CoreWebView2;
            c.Settings.IsPasswordAutosaveEnabled = false;
            c.Settings.IsGeneralAutofillEnabled = false;
            c.Settings.AreDevToolsEnabled = false;
            c.Settings.AreHostObjectsAllowed = false;
            c.Settings.IsWebMessageEnabled = false;
            c.Settings.AreDefaultContextMenusEnabled = false;
            c.NewWindowRequested += (s,e) => e.Handled = true;
            c.NavigationStarting += (s,e) => { if (Protocol.Page(e.Uri) == null) e.Cancel = true; };
            c.AddWebResourceRequestedFilter("https://*.coros.com/activity/fit/import*", CoreWebView2WebResourceContext.All);
            c.WebResourceRequested += (s,e) =>
            {
                if (current != null && current.Started && Protocol.Target(e.Request.Uri,e.Request.Method) == "submit")
                    current.Posted = true;
            };
            c.WebResourceResponseReceived += OnResponse;
            core = c;
            Go();
        }
        public void Go()
        {
            if (!Loaded) return;
            var u = Protocol.Page(core.Source);
            core.Navigate(u == null ? Protocol.Start : u.GetLeftPart(UriPartial.Authority) + Protocol.Activities);
        }
        async void OnResponse(object sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
        {
            try
            {
                var pending = current;
                string kind = Protocol.Target(e.Request.Uri, e.Request.Method);
                if (kind == "" || (pending == null && kind != "list")) return;
                var response = e.Response;
                int code = response.StatusCode;
                if (kind == "ready")
                {
                    // Only the HTTP status is needed here. Leave temporary storage credentials in the page.
                    pending.Prepared = code == 200;
                    pending.PreparationFailed = !pending.Prepared;
                    return;
                }
                if (kind == "submit")
                {
                    if (!pending.Started) return;
                    pending.Posted = true;
                    if (code < 200 || code >= 300)
                    {
                        pending.Error = "HTTP " + code;
                        return;
                    }
                }
                // Never read request headers, cookies or unrelated web responses.
                using (var stream = await response.GetContentAsync())
                {
                    if (stream == null) return;
                    using (var reader = new StreamReader(stream))
                    {
                        object root = Store.Json().DeserializeObject(await reader.ReadToEndAsync());
                        if (kind == "list")
                        {
                            foreach (var item in Protocol.ReadList(root))
                                if (Updated != null) Updated(item);
                        }
                        else
                        {
                            string result = Protocol.Value(root,"result");
                            if (result == "1019") return;  // the site automatically refreshes its login
                            pending.Id = Protocol.Receipt(root);
                            if (pending.Id == null)
                                pending.Error = "未收到有效的导入编号";
                        }
                    }
                }
            }
            catch (Exception) { /* Missing or malformed replies are never treated as a success. */ }
        }
        string Expression(string action, string name = "", long size = 0)
        {
            var j = Store.Json();
            return "(" + script + ")(" + j.Serialize(action) + "," + j.Serialize(name) + "," + size + ")";
        }
        async Task<bool> Run(string action, string name = "", long size = 0)
        {
            var u = Protocol.Page(core.Source);
            if (u == null || u.AbsolutePath.TrimEnd('/') != Protocol.Activities) return false;
            return await core.ExecuteScriptAsync(Expression(action,name,size)) == "true";
        }
        public async Task<bool> Ready()
        {
            return Loaded && await Run("ready");
        }
        async Task SetFile(string filename)
        {
            var js = Store.Json();
            string query = js.Serialize(new { expression = Expression("input"), returnByValue = false });
            string obj = null;
            for (int tries=0; tries<40; tries++)
            {
                object result = js.DeserializeObject(await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",query));
                obj = Protocol.Value(Protocol.Field(result,"result"),"objectId");
                if (!string.IsNullOrEmpty(obj)) break;
                await Task.Delay(180);
            }
            if (string.IsNullOrEmpty(obj)) throw new IOException("没有找到 FIT 文件选择框");
            try
            {
                var args = js.Serialize(new { objectId = obj, files = new [] { filename } });
                await core.CallDevToolsProtocolMethodAsync("DOM.setFileInputFiles", args);
            }
            finally
            {
                await core.CallDevToolsProtocolMethodAsync("Runtime.releaseObject",js.Serialize(new { objectId = obj }));
            }
        }
        // The caller persists an in-flight mark *before* the only irreversible click.
        public async Task<string> Upload(Candidate c, Func<bool> beforeClick, Action<string> note)
        {
            var p = new Pending();
            current = p;
            try
            {
                if (!await Run("open")) throw new IOException("无法打开导入窗口");
                for (int i=0; i<175 && !p.Prepared && !p.PreparationFailed && !Login; i++)
                    await Task.Delay(200);
                if (!p.Prepared || Login) throw new IOException("网页上传服务尚未就绪");
                await Task.Delay(600);
                await SetFile(c.Path);
                await Task.Delay(350);
                if (!beforeClick()) throw new OperationCanceledException();
                p.Started = true;
                if (!await Run("submit", Path.GetFileName(c.Path), c.Length))
                {
                    p.Started = false;
                    throw new IOException("网页未确认选中的文件");
                }
                note("正在提交  " + Path.GetFileName(c.Path));
                bool uploading = false;
                var deadline = DateTime.UtcNow.AddMinutes(8);
                while (DateTime.UtcNow < deadline)
                {
                    await Task.Delay(800);
                    if (p.Id != null) return p.Id;
                    if (p.Error != null || Login) break;
                    if (!p.Posted)
                    {
                        if (await Run("uploading")) uploading = true;
                        else if (uploading || DateTime.UtcNow > deadline.AddSeconds(-465)) break;
                    }
                }
                if (p.Id != null) return p.Id;
                if (p.Posted) throw new UncertainException(p.Error ?? "等待导入回执超时");
                throw new IOException("上传中断或网站未发起导入");
            }
            catch (Exception ex) when (!(ex is UncertainException) && p.Started && p.Posted)
            {
                throw new UncertainException("已发出请求，未能核实回执");
            }
            finally { current = null; }
        }
    }
    public sealed class UncertainException : Exception
    {
        public UncertainException(string message) : base(message) {}
    }
}
