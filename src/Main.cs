using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Web.WebView2.WinForms;

[assembly: System.Reflection.AssemblyTitle("FitToCoros")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyDescription("将新增 FIT 活动自动提交至 COROS 训练管理平台")]
namespace FitToCoros
{
    static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            bool first;
            using (var single = new Mutex(true, @"Local\FitToCoros_Monitor_14CA1D22",out first))
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                if (!first)
                {
                    MessageBox.Show("程序已在运行，请双击任务栏通知区域的 FIT 图标。", "FIT 自动上传");
                    return;
                }
                try
                {
                    Directory.CreateDirectory(Store.Home);
                    var config = Store.Load(Store.Filename);
                    Application.Run(new Dashboard(config,args.Contains("--tray")));
                }
                catch (Exception e)
                {
                    MessageBox.Show("启动失败。请检查压缩包是否已完整解压，以及本地状态文件是否可读。\r\n" +
                       Store.Home + "\r\n" + e.Message, "FIT 自动上传", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                finally { single.ReleaseMutex(); }
            }
        }
    }

    public sealed class Dashboard : Form
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static readonly Color Ink = Color.FromArgb(25,43,58), Teal = Color.FromArgb(0,113,98),
            Muted = Color.FromArgb(73,94,112), Fog = Color.FromArgb(241,245,248);
        readonly Settings state;
        readonly Hub hub = new Hub();
        Scanner scanner = new Scanner();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 2500 };
        readonly NotifyIcon tray = new NotifyIcon();
        readonly TextBox folder = new TextBox { ReadOnly = true, BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.White, ForeColor = Ink, Dock = DockStyle.Fill };
        readonly ListBox log = new ListBox { BorderStyle = BorderStyle.None, BackColor = Fog,
            ForeColor = Ink, Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
        readonly CheckBox auto = new CheckBox { Text = "登录 Windows 后启动", AutoSize = true, ForeColor = Muted };
        readonly Label status = TextLabel("正在加载 COROS…", 10f, true);
        readonly Label address = TextLabel("COROS 训练管理平台", 9.5f, true);
        readonly Label count = TextLabel("", 9f, false);
        readonly Button choose = ButtonFor("选择文件夹"), toggle = ButtonFor("开始监控",true),
            retry = ButtonFor("重试异常项"), refresh = ButtonFor("打开活动列表");
        readonly Panel page = new Panel { BackColor = Color.White, Dock = DockStyle.Fill, Margin = new Padding(0) };
        readonly string logFile = Path.Combine(Store.Home, "monitor.log");
        WebView2 browser;
        bool busy, closing, capturing, initializing, notified, writingError, autoload, hasTip;
        DateTime nextRefresh = DateTime.UtcNow.AddSeconds(50);
        string lastHint = "";
        public Dashboard(Settings s, bool trayMode)
        {
            state = s;
            autoload = trayMode && state.Enabled;
            Text = "FIT 自动上传   ·   COROS";
            Font = new Font("Microsoft YaHei UI", 9.5f);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96,96);
            ClientSize = new Size(1080,760);
            MinimumSize = new Size(820,560);
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
            BuildUI();
            folder.Text = state.Folder;
            UpdateButtons();
            SetupTray();
            choose.Click += PickFolder;
            toggle.Click += ChangeWatch;
            retry.Click += Retry;
            refresh.Click += async (a,b) => { if (hub.Loaded) hub.Go(); else await OpenBrowser(); };
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(Key))
                    auto.Checked = k != null && k.GetValue("FitToCoros") != null;
            }
            catch { auto.Enabled = false; }
            auto.Click += AutoStart;
            hub.Updated += Result;
            timer.Tick += Tick;
            Shown += async (a,b) =>
            {
                var area = Screen.FromControl(this).WorkingArea;
                if (Width > area.Width || Height > area.Height) WindowState = FormWindowState.Maximized;
                foreach (var job in state.History.Values.Where(x=>x.Status=="unknown" || x.Status=="rejected").Take(5))
                    Log("待核对  " + job.Name);
                if (state.Enabled) Log("已恢复监控，自动补查退出期间新增的文件。");
                else Log("请选择文件夹并点击“开始监控”。请在下方 COROS 官网登录目标账号。");
                await OpenBrowser();
                if (autoload && hub.Loaded) Hide();
                timer.Start();
            };
            FormClosing += OnClose;
            FormClosed += (a,b) => { timer.Dispose(); tray.Visible = false; tray.Dispose(); };
        }
        static Label TextLabel(string text,float size,bool bold)
        {
            return new Label { Text = text, ForeColor = Ink, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0), Dock = DockStyle.Fill,
                Font = new Font("Microsoft YaHei UI",size, bold ? FontStyle.Bold : FontStyle.Regular) };
        }
        static Button ButtonFor(string caption, bool primary=false)
        {
            var b = new Button { Text = caption, Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat,
                ForeColor = primary ? Color.White : Ink, BackColor = primary ? Teal : Color.White,
                Margin = new Padding(6,3,0,3), Cursor = Cursors.Hand, UseVisualStyleBackColor = false };
            b.FlatAppearance.BorderColor = primary ? Teal : Color.FromArgb(199,212,221);
            return b;
        }
        static TableLayoutPanel Row(params int[] columns)
        {
            var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = columns.Length, RowCount = 1,
                Margin = new Padding(0), Padding = new Padding(18,0,18,0) };
            row.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            foreach (int col in columns)
                row.ColumnStyles.Add(col == 0 ? new ColumnStyle(SizeType.Percent,100) : new ColumnStyle(SizeType.Absolute,col));
            return row;
        }
        void BuildUI()
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7,
                Margin = new Padding(0), Padding = new Padding(0) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            int[] heights = { 58,41,38,40,0,40,82 };
            foreach (int h in heights)
                layout.RowStyles.Add(h == 0 ? new RowStyle(SizeType.Percent,100) : new RowStyle(SizeType.Absolute,h));
            var top = Row(180,0,126);
            var title = TextLabel("FIT 自动上传",15f,true);
            title.ForeColor = Ink;
            status.ForeColor = Teal;
            status.TextAlign = ContentAlignment.MiddleRight;
            var hide = ButtonFor("收至托盘");
            hide.Margin = new Padding(14,12,0,12);
            hide.Click += (a,b) => ToTray();
            top.Controls.Add(title,0,0); top.Controls.Add(status,1,0); top.Controls.Add(hide,2,0);
            layout.Controls.Add(top,0,0);
            var path = Row(80,0,114,118);
            path.Controls.Add(TextLabel("监控目录",10f,true),0,0);
            folder.Margin = new Padding(0,7,3,0);
            path.Controls.Add(folder,1,0); path.Controls.Add(choose,2,0); path.Controls.Add(toggle,3,0);
            layout.Controls.Add(path,0,1);
            var options = Row(0,190);
            var help = TextLabel("仅本层新建或替换的 .fit 文件。跳过原有文件，保留原件。",9f,false);
            help.ForeColor = Muted;
            options.Controls.Add(help,0,0);
            auto.Anchor = AnchorStyles.Right;
            options.Controls.Add(auto,1,0);
            layout.Controls.Add(options,0,2);
            var webHead = Row(0,130);
            webHead.BackColor = Fog;
            webHead.Controls.Add(address,0,0); webHead.Controls.Add(refresh,1,0);
            layout.Controls.Add(webHead,0,3);
            layout.Controls.Add(page,0,4);
            var foot = Row(91,0,116,104);
            foot.BackColor = Fog;
            foot.Controls.Add(TextLabel("运行记录",10f,true),0,0);
            count.ForeColor = Muted;
            foot.Controls.Add(count,1,0); foot.Controls.Add(retry,2,0);
            var logs = ButtonFor("查看日志");
            logs.Click += (a,b) =>
            {
                try { System.Diagnostics.Process.Start("notepad.exe", "\"" + logFile + "\""); }
                catch { MessageBox.Show(logFile, "日志位置"); }
            };
            foot.Controls.Add(logs,3,0);
            layout.Controls.Add(foot,0,5);
            log.Font = new Font("Microsoft YaHei UI",9f);
            log.Margin = new Padding(18,3,18,7);
            layout.Controls.Add(log,0,6);
            layout.BackColor = Fog;
            top.BackColor = path.BackColor = options.BackColor = Color.White;
            Controls.Add(layout);
        }
        void SetupTray()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("打开 FIT 自动上传",null,(s,e)=>Restore());
            menu.Items.Add("退出程序",null,(s,e)=> { closing=true; Close(); });
            tray.Icon = Icon;
            tray.Text = "FIT 自动上传";
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += (s,e)=>Restore();
            tray.BalloonTipClicked += (s,e)=>Restore();
            tray.Visible = true;
        }
        void ToTray()
        {
            Hide();
            if (!hasTip)
            {
                hasTip = true;
                Notify("程序保留在通知区域，双击图标可打开，右键可退出。");
            }
        }
        void Restore() { Show(); WindowState = FormWindowState.Normal; Activate(); }
        void Notify(string text)
        {
            if (!Visible || WindowState == FormWindowState.Minimized)
                tray.ShowBalloonTip(5000,"FIT 自动上传",text, ToolTipIcon.Info);
        }
        void OnClose(object sender, FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && !closing && state.Enabled)
            {
                e.Cancel = true; ToTray(); return;
            }
            if (e.CloseReason == CloseReason.UserClosing && capturing &&
                MessageBox.Show("正在处理文件，退出后可能需要核对导入结果。确定退出吗？","提示",
                  MessageBoxButtons.YesNo,MessageBoxIcon.Question) != DialogResult.Yes)
            {
                e.Cancel=true; closing=false; return;
            }
            closing = true;
            timer.Stop();
        }
        void AutoStart(object a, EventArgs b)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(Key))
                {
                    if (auto.Checked) k.SetValue("FitToCoros","\""+ Application.ExecutablePath + "\" --tray");
                    else k.DeleteValue("FitToCoros",false);
                }
            }
            catch { auto.Checked = !auto.Checked; MessageBox.Show("无法修改当前用户的启动项。"); }
        }
        void UpdateButtons()
        {
            folder.ReadOnly = state.Enabled || busy || writingError;
            toggle.Text = state.Enabled ? "暂停监控" : "开始监控";
            toggle.Enabled = !capturing && !writingError;
            refresh.Enabled = !capturing && !initializing;
            choose.Enabled = !state.Enabled && !busy && !writingError;
            int wait = state.History.Values.Count(j => j.Status == "accepted");
            int issue = state.History.Values.Count(j => j.Status == "rejected" || j.Status=="unknown");
            int done = state.History.Values.Count(j => j.Status == "done");
            int delay = state.History.Values.Count(j => j.Status == "retry");
            count.Text = "已导入 " + done + "     已提交 " + wait + "     待重试 " + delay + "     异常 " + issue;
            retry.Enabled = issue > 0 && !busy && !writingError;
        }
        void Log(string message)
        {
            if (closing) return;
            string line = DateTime.Now.ToString("HH:mm:ss") + "     " + message.Replace('\r',' ').Replace('\n',' ');
            log.Items.Insert(0,line);
            if (log.Items.Count > 160) log.Items.RemoveAt(log.Items.Count-1);
            log.TopIndex=0;
            try
            {
                if (File.Exists(logFile) && new FileInfo(logFile).Length > 2000000)
                {
                    File.Copy(logFile,logFile+".old",true);
                    File.WriteAllText(logFile,"");
                }
                File.AppendAllText(logFile,DateTime.Now.ToString("yyyy-MM-dd ")+line+Environment.NewLine,System.Text.Encoding.UTF8);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        void Hint(string text, bool warn=false)
        {
            if (closing || (writingError && !warn)) return;
            status.Text = text;
            status.ForeColor = warn ? Color.FromArgb(153,71,10) : Teal;
            tray.Text = "FIT  ·  " + (text.Length > 48 ? text.Substring(0,48) : text);
            if (warn && text != lastHint) Log(text);
            lastHint = text;
        }
        bool Persist()
        {
            if (writingError) return false;
            try { Store.Save(state, Store.Filename); return true; }
            catch (Exception)
            {
                writingError = true;
                state.Enabled = false;
                Hint("无法保存记录，已暂停。请检查磁盘权限并重启。",true);
                Notify(status.Text);
                UpdateButtons();
                return false;
            }
        }
        void PickFolder(object s, EventArgs e)
        {
            using (var d = new FolderBrowserDialog())
            {
                d.Description = "请选择存放新 FIT 运动记录的文件夹";
                if (Directory.Exists(folder.Text)) d.SelectedPath = folder.Text;
                if (d.ShowDialog(this) == DialogResult.OK) folder.Text = d.SelectedPath;
            }
        }
        async void ChangeWatch(object s,EventArgs e)
        {
            if (state.Enabled)
            {
                state.Enabled=false;
                Persist(); UpdateButtons(); Hint("已暂停监控"); Log("监控已暂停。");
                return;
            }
            if (busy) return;
            if (string.IsNullOrEmpty(folder.Text)) PickFolder(s,e);
            if (string.IsNullOrEmpty(folder.Text)) return;
            busy = capturing = true; UpdateButtons();
            try
            {
                string dir = folder.Text.Trim().Trim('"');
                if (!Path.IsPathRooted(dir) || !Directory.Exists(dir)) throw new DirectoryNotFoundException();
                dir = new DirectoryInfo(dir).FullName;
                folder.Text = dir;
                if (!string.Equals(dir.TrimEnd('\\'),state.Folder.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))
                {
                    var initial = await Task.Run(()=>Scanner.Snapshot(dir));
                    state.Folder = dir;
                    state.Baseline = initial;
                    scanner = new Scanner();
                    Log("已跳过目录中原有的 " + initial.Count + " 个 FIT 文件。");
                }
                state.Enabled = true;
                if (Persist()) { Hint("监控中"); Log("已开始监控。"); }
            }
            catch (Exception) { Hint("无法读取目录，请检查路径和访问权限。",true); }
            finally { busy=capturing=false; UpdateButtons(); }
        }
        void Retry(object s, EventArgs e)
        {
            if (busy) return;
            var items = state.History.Values.Where(j=>j.Status=="unknown" || j.Status=="rejected").ToList();
            string names = string.Join("\r\n",items.Take(8).Select(j=>j.Name));
            if (MessageBox.Show("请先在 COROS 核对以下活动是否已入库。重新提交可能产生重复记录。\r\n\r\n" +
                names + "\r\n\r\n要重新排队全部 " + items.Count + " 个异常项吗？只会提交仍在监控目录内的文件。",
                "重新提交",MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            foreach (var j in items) { j.Status = "retry"; j.RetryAfter = 0; j.Attempts=0; j.Id=null; }
            Persist(); UpdateButtons();
            Log("异常项已重新排队，将在开启监控时重试。");
        }
        void ResizePage()
        {
            if (browser == null || browser.IsDisposed || browser.ClientSize.Width < 100) return;
            double zoom = Math.Min(browser.ClientSize.Width / 1260.0, browser.ClientSize.Height / 680.0);
            try { browser.ZoomFactor = Math.Min(1, Math.Max(0.65, zoom)); } catch { }
        }
        async Task OpenBrowser()
        {
            initializing = true; UpdateButtons();
            try
            {
#if PREVIEW
                page.Controls.Add(TextLabel("    COROS 训练管理平台", 13f,true));
                Hint("请在下方登录 COROS");
                await Task.Delay(1);
#else
                if (browser != null) browser.Dispose();
                browser = new WebView2 { Dock=DockStyle.Fill };
                page.Controls.Add(browser);
                await hub.Init(browser);
                try { browser.AllowExternalDrop=false; } catch (NotImplementedException) { }
                browser.Resize += (s,e) => ResizePage();
                ResizePage();
                Hint(state.Enabled ? "监控中，正在连接 COROS" : "请选择监控目录并登录 COROS");
#endif
            }
            catch (Exception ex)
            {
                Hint("无法打开内置浏览器，请检查 WebView2 运行时。",true);
                Log("浏览器初始化失败  " + ex.GetType().Name + "。详见使用说明。");
                if (autoload) Restore();
                MessageBox.Show(this, "请确保已完整解压，并安装或更新 Microsoft Edge WebView2 Runtime 后重试。\r\n" +
                    "https://developer.microsoft.com/microsoft-edge/webview2/\r\n" + ex.Message,
                    "无法打开 COROS",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }
            finally { initializing=false; UpdateButtons(); }
        }
        void Result(Progress item)
        {
            if (closing || !state.Apply(item)) return;
            var job = state.History.Values.First(j=>j.Id==item.Id);
            Log((item.Success ? "导入成功  " : "导入失败，请在 COROS 查看原因  ") + job.Name);
            if (!item.Success) Notify("有活动导入失败，请打开程序核对。");
            Persist(); UpdateButtons();
        }
        async void Tick(object s, EventArgs e)
        {
            if (closing || busy || initializing || !hub.Loaded || writingError) return;
            busy = true;
            try
            {
                address.Text = "COROS 训练管理平台    " + hub.PageHost;
                if (hub.Login)
                {
                    Hint(state.Enabled ? "等待登录，文件将保留在队列中" : "请在下方登录 COROS");
                    if (!notified && state.Enabled) Notify("请在内置页面重新登录，之后会继续上传。");
                    notified = true;
                    return;
                }
                notified = false;
                if (!state.Enabled) { Hint(state.Folder=="" ? "请选择目录并开始监控" : "已暂停监控"); return; }
                if (!await hub.Ready())
                {
                    Hint("正在等待 COROS 活动列表");
                    if (DateTime.UtcNow > nextRefresh && !hub.Login)
                    {
                        nextRefresh = DateTime.UtcNow.AddMinutes(1);
                        Log("尚未就绪，正在重新连接活动列表。");
                        hub.Go();
                    }
                    return;
                }
                if (!state.Enabled || closing) return;
                nextRefresh = DateTime.UtcNow.AddSeconds(35);
                var now = DateTime.UtcNow;
                var known = state.Skip(now.Ticks);
                Scan scan = await Task.Run(()=>scanner.Poll(state.Folder,state.Baseline,known,now));
                using (var c = scan.Next)
                {
                    if (!state.Enabled || closing) return;
                    foreach (string name in scan.Removed) state.Baseline.Remove(name);
                    if (scan.Removed.Count != 0 && !Persist()) return;
                    foreach (string note in scan.Notes) Log(note);
                    if (c == null) { Hint("监控中   ·   等待新增 FIT 文件"); return; }
                    await Send(c);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Hint("文件夹暂时不可用，自动重试中",true);
            }
            catch (Exception)
            {
                Hint("连接异常，正在等待恢复",true);
                if (DateTime.UtcNow > nextRefresh)
                {
                    nextRefresh=DateTime.UtcNow.AddMinutes(1);
                    try { hub.Go(); } catch { }
                }
            }
            finally { busy = false; if (!closing) UpdateButtons(); }
        }
        async Task Send(Candidate c)
        {
            capturing = true; UpdateButtons();
            string name = Path.GetFileName(c.Path);
            Job job;
            if (!state.History.TryGetValue(c.Hash, out job)) job = new Job { Status = "retry" };
            job.Name = name;
            state.History[c.Hash] = job;
            Hint("准备上传  " + name);
            Log("发现活动  " + name);
            try
            {
                browser.Enabled=false;
                string id = await hub.Upload(c, () => {
                    if (!state.Enabled || closing) return false;
                    job.Status = "sending";
                    return Persist();
                }, text=> Hint(text));
                job.Status = "accepted"; job.Id = id;
                Persist();
                Log("COROS 已接收，等待处理  " + name);
                Hint("已提交  " + name);
            }
            catch (UncertainException ex)
            {
                job.Status="unknown"; Persist();
                Log(ex.Message + "，请在 COROS 核对后再重试  " + name);
                Notify("有活动的提交结果待核对。");
                if (!closing && !hub.Login) hub.Go();
            }
            catch (Exception ex)
            {
                if (writingError || closing) return;
                job.Status="retry"; job.Attempts++;
                int delay = 15 * (1 << Math.Min(5,job.Attempts-1));
                job.RetryAfter = DateTime.UtcNow.AddSeconds(delay).Ticks;
                Persist();
                Log((ex is IOException ? ex.Message : "网页操作失败") + "，" + delay + " 秒后重试  " + name);
                if (!hub.Login) hub.Go();
            }
            finally
            {
                capturing = false;
                if (!closing) { browser.Enabled=true; UpdateButtons(); }
            }
        }
    }
}
