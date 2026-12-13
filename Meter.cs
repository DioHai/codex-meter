using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed class Meter : Form {
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int m, int w, int l);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr p, uint flags, StringBuilder path, ref int length);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    delegate void ForegroundEvent(IntPtr hook, uint evt, IntPtr window, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, ForegroundEvent callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    readonly uint thisPid=(uint)Process.GetCurrentProcess().Id;
    readonly System.Windows.Forms.Timer focusTimer=new System.Windows.Forms.Timer { Interval=400 };
    readonly ToolStripMenuItem follow=new ToolStripMenuItem("在 Codex 前台显示") { Checked=true };
    ForegroundEvent foregroundEvent;
    IntPtr hook, host, lastCodex;
    uint hostPid, lastCodexPid;
    readonly Usage usage;
    Details details;
    IntPtr tracked;
    uint trackedPid;
    string key;
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd,StringBuilder text,int length);
    bool tokenBusy;
    DateTime scanAt;
    async void ScanTokens() {
        if (tokenBusy || preview || DateTime.UtcNow<scanAt) return;
        tokenBusy=true;
        long old=usage.Revision;
        string prior=usage.TokenError;
        try {
            var rows=await Task.Run(()=>ThreadTotal.Read(Quota.Home));
            if (IsDisposed || Disposing) return;
            SyncFocus();
            usage.UpdateTokens(rows);
            usage.TokenError="";
        } catch { usage.TokenError="无法读取本地对话统计，已有数据可能过期。"; }
        finally {
            scanAt=DateTime.UtcNow.AddSeconds(2);
            tokenBusy=false;
            if (!IsDisposed && (old!=usage.Revision || prior!=usage.TokenError)) {
                Invalidate();
                if (details!=null && !details.IsDisposed && details.Visible) details.UpdateData();
            }
        }
    }
    void Track(bool active) {
        if (!active) { usage.Focus(null); return; }
        if (host!=tracked || hostPid!=trackedPid) {
            tracked=host; trackedPid=hostPid;
            long started=0;
            try { using (var p=Process.GetProcessById((int)hostPid)) started=p.StartTime.ToUniversalTime().Ticks; } catch { }
            key=hostPid+"-"+started+"-"+host.ToInt64();
        }
        usage.Focus(key);
        var caption=new StringBuilder(512);
        GetWindowText(host,caption,caption.Capacity);
        usage.Caption(caption.ToString());
    }
    void ShowDetails() {
        ScanTokens();
        if (details==null || details.IsDisposed) details=new Details(usage);
        if (!details.Visible) details.Show();
        details.WindowState=FormWindowState.Normal;
        details.Activate(); details.UpdateData();
    }
    bool changing;
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams {
        get {
            var cp=base.CreateParams;
            cp.ExStyle|=0x08000000 | 0x80; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            return cp;
        }
    }
    protected override void WndProc(ref Message m) {
        if (m.Msg==0x21) { m.Result=(IntPtr)3; return; } // MA_NOACTIVATE
        base.WndProc(ref m);
    }
    static bool CodexImage(string path) {
        if (String.IsNullOrEmpty(path)) return false;
        string exe=Path.GetFileName(path);
        if (String.Equals(exe,"Codex.exe",StringComparison.OrdinalIgnoreCase)) return true;
        return String.Equals(exe,"ChatGPT.exe",StringComparison.OrdinalIgnoreCase) &&
            (path.IndexOf(@"\OpenAI.Codex_",StringComparison.OrdinalIgnoreCase)>=0 ||
             path.IndexOf(@"\OpenAI\Codex\",StringComparison.OrdinalIgnoreCase)>=0);
    }
    static bool CodexProcess(uint pid) {
        IntPtr process=OpenProcess(0x1000,false,pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process==IntPtr.Zero) return false;
        try {
            int len=4096;
            var path=new StringBuilder(len);
            return QueryFullProcessImageName(process,0,path,ref len) && CodexImage(path.ToString());
        } finally { CloseHandle(process); }
    }
    static bool Live(IntPtr h) {
        return h!=IntPtr.Zero && IsWindowVisible(h) && !IsIconic(h);
    }
    bool InCodex() {
        IntPtr front=GetForegroundWindow();
        uint pid;
        if (!Live(front) || GetWindowThreadProcessId(front,out pid)==0) return false;
        if (pid==thisPid) {
            if (details!=null && !details.IsDisposed && details.IsHandleCreated && front==details.Handle) return false;
            // A context menu can briefly take focus while the user operates the meter.
            uint owner;
            return Visible && Live(host) && GetWindowThreadProcessId(host,out owner)!=0 && owner==hostPid;
        }
        if (front==host && pid==hostPid) return true;
        if (!CodexProcess(pid)) {
            host=IntPtr.Zero; hostPid=0; return false;
        }
        lastCodex=host=front; lastCodexPid=hostPid=pid;
        return true;
    }
    bool HasCodexWindow() {
        uint pid;
        // A minimized app still has a visible top-level window. Do not count
        // the background CLI or a desktop process that no longer has a window.
        return lastCodex!=IntPtr.Zero && IsWindowVisible(lastCodex)
            && GetWindowThreadProcessId(lastCodex,out pid)!=0 && pid==lastCodexPid;
    }
    void CheckSession() {
        if (HasCodexWindow()) {
            if (DateTime.UtcNow>=next && !running) Poll();
            return;
        }
        if (lastCodex==IntPtr.Zero) return;
        lastCodex=host=IntPtr.Zero;
        lastCodexPid=hostPid=0;
        usage.Gap(); usage.Focus(null); usage.BeginTracking();
        q=null; previous=null; error=null; next=DateTime.MinValue;
        Hide();
        SyncFocus();
    }
    void SyncFocus() {
        if (changing || IsDisposed || Disposing) return;
        changing=true;
        try { bool active=InCodex(); Track(active); ApplyFocus(active); }
        finally { changing=false; }
    }
    void ApplyFocus(bool active) {
        bool show=follow.Checked && active;
        if (show==Visible) return;
        if (!show) { Hide(); return; }
        Show();
        if (!preview) {
            ScanTokens();
            if (!running && DateTime.UtcNow>=next) Poll();
            else NotifyLow();
        }
    }
    void SetFollow(bool on) {
        follow.Checked=on;
        SyncFocus();
    }
    const int W=348, H=368;
    readonly Color ink=Color.FromArgb(24,40,62), muted=Color.FromArgb(83,101,120),
        teal=Color.FromArgb(0,135,112), blue=Color.FromArgb(48,101,209), orange=Color.FromArgb(179,82,12);
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval=1000 };
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly NotifyIcon tray = new NotifyIcon();
    readonly ToolStripMenuItem history = new ToolStripMenuItem("使用本地额度记录（可能滞后）");
    readonly ToolStripMenuItem pin = new ToolStripMenuItem("在 Codex 内置顶");
    readonly float scale;
    Quota q;
    bool running, local, preview;
    DateTime next, refreshAllowed;
    string error;
    int seconds=60;
    string previous;
    static Icon MakeIcon() {
        using (var bmp=new Bitmap(32,32)) {
            using (var g=Graphics.FromImage(bmp)) {
                g.SmoothingMode=SmoothingMode.AntiAlias;
                g.FillEllipse(Brushes.MidnightBlue,0,0,32,32);
                using (var a=new Pen(Color.Turquoise,4))
                using (var b=new Pen(Color.White,4)) {
                    a.StartCap=a.EndCap=b.StartCap=b.EndCap=LineCap.Round;
                    g.DrawLine(a,8,12,23,12); g.DrawLine(b,8,20,17,20);
                }
            }
            IntPtr h=bmp.GetHicon();
            using (Icon i=Icon.FromHandle(h)) {
                Icon copy=(Icon)i.Clone(); DestroyIcon(h); return copy;
            }
        }
    }
    public Meter(bool test) {
        preview=test;
        usage=test?new Usage(null):Usage.Load();
        Text="Codex 剩余额度"; FormBorderStyle=FormBorderStyle.None;
        DoubleBuffered=true; BackColor=Color.White; ShowInTaskbar=false;
        AutoScaleMode=AutoScaleMode.None;
        using (var g=CreateGraphics()) scale=g.DpiX/96f;
        ClientSize=new Size((int)Math.Ceiling(W*scale),(int)Math.Ceiling(H*scale));
        var area=Screen.PrimaryScreen.WorkingArea;
        StartPosition=FormStartPosition.Manual;
        Location=new Point(area.Right-Width-18,area.Bottom-Height-18);
        if (test) return;
        TopMost=pin.Checked=true;
        menu.Font=new Font("Microsoft YaHei UI",9);
        follow.Click+=(s,e)=>SetFollow(!follow.Checked);
        menu.Items.Add(follow);
        menu.Items.Add("窗口和对话用量",null,(s,e)=>ShowDetails());
        menu.Items.Add("立即刷新",null,(s,e)=>Poll());
        menu.Items.Add("打开官方用量页面",null,(s,e)=>Dashboard());
        menu.Items.Add(new ToolStripSeparator());
        pin.Click+=(s,e)=>{ TopMost=pin.Checked=!TopMost; };
        menu.Items.Add(pin);
        var interval=new ToolStripMenuItem("刷新间隔");
        foreach (int n in new [] {30,60,120,300}) {
            int period=n;
            var item=new ToolStripMenuItem(period<60 ? "30 秒" : period/60+" 分钟");
            item.Checked=period==seconds;
            item.Click+=(s,e)=>{
                foreach (ToolStripMenuItem it in interval.DropDownItems) it.Checked=false;
                item.Checked=true; seconds=period; next=DateTime.UtcNow.AddSeconds(seconds);
            };
            interval.DropDownItems.Add(item);
        }
        menu.Items.Add(interval);
        history.Click+=(s,e)=>{
            if (running) return;
            local=history.Checked=!local; q=null; error=null; previous=null; usage.Gap();
            refreshAllowed=DateTime.MinValue; Poll();
        };
        menu.Items.Add(history);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出",null,(s,e)=>Close());
        ContextMenuStrip=tray.ContextMenuStrip=menu;
        tray.Icon=MakeIcon(); tray.Text="Codex 剩余额度"; tray.Visible=true;
        tray.MouseClick+=(s,e)=>{ if (e.Button==MouseButtons.Left) SetFollow(true); };
        timer.Tick+=(s,e)=>{
            CheckSession();
            if (HasCodexWindow() || (details!=null && !details.IsDisposed && details.Visible)) ScanTokens();
            UpdateTip(); if (Visible) Invalidate();
        };
        focusTimer.Tick+=(s,e)=>SyncFocus();
        // EVENT_SYSTEM_FOREGROUND, out-of-context. Always check the latest foreground
        // window since rapid Alt+Tab can queue multiple transitions.
        foregroundEvent=(h,evt,window,obj,child,thread,time)=>{
            if (IsHandleCreated && !IsDisposed && !Disposing) BeginInvoke((Action)SyncFocus);
        };
        hook=SetWinEventHook(3,3,IntPtr.Zero,foregroundEvent,0,0,0);
        if (hook==IntPtr.Zero) focusTimer.Interval=120;
        FormClosed+=(s,e)=>{
            if (details!=null && !details.IsDisposed) details.Close();
            if (hook!=IntPtr.Zero) UnhookWinEvent(hook);
            timer.Dispose(); focusTimer.Dispose(); tray.Visible=false; tray.Icon.Dispose();
            tray.Dispose(); menu.Dispose(); Application.ExitThread();
        };
        timer.Start(); focusTimer.Start();
        BeginInvoke((Action)SyncFocus);
    }
    void Dashboard() {
        try { Process.Start(new ProcessStartInfo("https://chatgpt.com/codex/settings/usage"){UseShellExecute=true}); }
        catch { MessageBox.Show("请访问 https://chatgpt.com/codex/settings/usage"); }
    }
    async void Poll() {
        if (running || DateTime.UtcNow<refreshAllowed) return;
        if (!HasCodexWindow()) {
            if (!InCodex()) { UpdateTip(); return; }
        }
        IntPtr requestWindow=lastCodex;
        running=true; history.Enabled=false; Invalidate();
        refreshAllowed=DateTime.UtcNow.AddSeconds(4);
        try {
            Quota fresh=local ? await Task.Run(()=>Quota.History()) : await Task.Run(()=>Quota.Fetch());
            if (IsDisposed || !HasCodexWindow()) return;
            SyncFocus();
            usage.Observe(fresh,seconds);
            if (details!=null && !details.IsDisposed && details.Visible) details.UpdateData();
            q=fresh; error=null;
            NotifyLow();
        } catch (InvalidOperationException ex) {
            usage.Gap();
            error=ex.Message.Length<22 ? ex.Message : "查询失败，请检查 Codex";
        } catch { usage.Gap(); error="读取失败，请检查 Codex 和网络"; }
        finally {
            running=false;
            if (!IsDisposed) {
                history.Enabled=true;
                next=requestWindow==lastCodex && HasCodexWindow() ? DateTime.UtcNow.AddSeconds(seconds) : DateTime.MinValue;
                UpdateTip(); Invalidate();
            }
        }
    }
    void NotifyLow() {
        if (local || q==null || error!=null || !Visible || !InCodex()) return;
        string low=(Low(q.Five)?"5 小时 ":"")+(Low(q.Week)?"每周 ":"");
        if (low!="" && low!=previous)
            tray.ShowBalloonTip(6000,"Codex 剩余额度较低",low+"剩余不超过 20%",ToolTipIcon.Warning);
        previous=low;
    }
    static bool Low(Window w) { return w!=null && !w.Expired && w.Left<=20; }
    void UpdateTip() {
        if (!HasCodexWindow()) { tray.Text="Codex 额度 · 等待打开 Codex"; return; }
        string note=error!=null ? "刷新失败" : local ? "本地记录" : "剩余";
        tray.Text=q==null ? (error??"正在查询 Codex 额度") :
            "Codex "+note+"  "+q.Stamp.ToLocalTime().ToString("MM/dd HH:mm")+"\n5 小时 "+Quota.Label(q.Five)+"   每周 "+Quota.Label(q.Week);
    }
    static void Txt(Graphics g,string s,float x,float y,float size,Color color,bool bold=false,bool right=false) {
        using (var font=new Font("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
        using (var brush=new SolidBrush(color))
        using (var format=new StringFormat(StringFormat.GenericTypographic)) {
            format.Alignment=right?StringAlignment.Far:StringAlignment.Near;
            format.LineAlignment=StringAlignment.Center;
            g.DrawString(s,font,brush,new PointF(x,y),format);
        }
    }
    static void Stroke(Graphics g,Color c,float width,float x1,float x2,float y) {
        using (var p=new Pen(c,width)) {
            p.StartCap=p.EndCap=LineCap.Round; g.DrawLine(p,x1,y,x2,y);
        }
    }
    void Row(Graphics g,int y,string name,Window value,Color accent) {
        bool ok=value!=null && !value.Expired;
        Color c=Low(value)?orange:accent;
        Txt(g,name,20,y,14,ink,true);
        Txt(g,Quota.Label(value),W-20,y-1,21,ok?c:muted,true,true);
        Stroke(g,Color.FromArgb(231,237,243),7,23,W-23,y+20);
        if (ok && value.Left>0) Stroke(g,c,7,23,23+(W-46)*(float)value.Left/100,y+20);
        string left=value==null ? (q==null?"等待额度数据":"未返回该周期") : value.Expired ? "已到重置时间，等待更新" : "未提供重置时间";
        string right="";
        if (ok && value.Reset.HasValue) {
            var reset=value.Reset.Value;
            left=reset.ToLocalTime().ToString("MM/dd HH:mm")+" 重置";
            TimeSpan d=reset-DateTime.UtcNow;
            right="还剩 "+(d.TotalDays>=1 ? d.Days+" 天 "+d.Hours+" 小时" :
                d.TotalHours>=1 ? d.Hours+" 小时 "+d.Minutes+" 分" : d.Minutes+" 分 "+Math.Max(0,d.Seconds)+" 秒");
        }
        Txt(g,left,20,y+40,12,muted);
        Txt(g,right,W-20,y+40,12,muted,false,true);
    }
    protected override void OnPaint(PaintEventArgs e) {
        Graphics g=e.Graphics;
        g.ScaleTransform(scale,scale); g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        Color border=Color.FromArgb(215,225,233);
        using(var p=new Pen(border)) g.DrawRectangle(p,0,0,W-1,H-1);
        Txt(g,"Codex",19,24,17,ink,true);
        Txt(g,preview?"演示数据":"剩余额度",84,25,13,muted);
        Txt(g,running?"查询中":"刷新",205,25,13,blue,true);
        Txt(g,"•••",268,24,13,muted,true);
        Stroke(g,muted,1.8f,312,325,25);
        Stroke(g,border,1,19,W-19,47);
        Row(g,69,"5 小时",q==null?null:q.Five,teal);
        Row(g,145,"每周",q==null?null:q.Week,blue);
        Stroke(g,border,1,19,W-19,205);
        string note=running?"正在查询…":error??"等待查询";
        if (q!=null) note=(error!=null?"失败 · 上次 ":local?"本地记录 · ":"已更新 · ")+q.Stamp.ToLocalTime().ToString("MM/dd HH:mm:ss");
        Txt(g,note,19,224,12,local||error!=null?orange:muted);
        Txt(g,"官方用量 ↗",W-20,224,12,blue,false,true);
        Stroke(g,border,1,19,W-19,242);
        var task=usage.Selected;
        string title=task==null?"等待对话运行":task.Name;
        string state=task==null?"未检测到近期任务":task.State+"  ·  "+task.Activity.ToString("HH:mm:ss");
        if(usage.TokenError!="") { title="无法读取对话"; state="请检查本地记录"; }
        else if(task!=null && !task.Available) state+="  ·  暂无 Token 记录";
        using(var font=new Font("Microsoft YaHei UI",14,FontStyle.Bold,GraphicsUnit.Pixel))
        using(var brush=new SolidBrush(ink))
        using(var format=new StringFormat { FormatFlags=StringFormatFlags.NoWrap,Trimming=StringTrimming.EllipsisCharacter,LineAlignment=StringAlignment.Center })
            g.DrawString(preview?"开发 Codex 额度悬浮窗":title,font,brush,new RectangleF(18,246,232,27),format);
        Txt(g,preview?"运行中  ·  14:30:06":state,19,285,12,task!=null && task.Running?teal:muted);
        Txt(g,"用量明细 ›",W-20,260,12,blue,true,true);
        string sum=preview?"24,600":Usage.TokensText(task==null || !task.Available?null:(long?)task.Total);
        string last=preview?"1,250":Usage.TokensText(task==null?null:task.Recent);
        using (var fill=new SolidBrush(Color.FromArgb(242,247,251))) g.FillRectangle(fill,15,305,W-30,52);
        using (var pen=new Pen(border)) g.DrawLine(pen,W/2,314,W/2,347);
        Txt(g,"Token 总数",26,318,12,muted);
        Txt(g,"最近一次",188,318,12,muted);
        Txt(g,sum,26,341,sum.Length>12?13:18,ink,true);
        Txt(g,last,188,341,last.Length>12?13:18,teal,true);
    }
    protected override void OnMouseDown(MouseEventArgs e) {
        base.OnMouseDown(e);
        if (e.Button!=MouseButtons.Left) return;
        float x=e.X/scale,y=e.Y/scale;
        if (y<47 && x>301) SetFollow(false);
        else if (y<47 && x>254) menu.Show(this,e.Location);
        else if (y<47 && x>190) Poll();
        else if (y>=242) ShowDetails();
        else if (y>=205 && x>242) Dashboard();
        else { ReleaseCapture(); SendMessage(Handle,0xA1,2,0); }
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);
        Cursor=(e.Y/scale<47 && e.X/scale>190 || e.Y/scale>=242 || e.Y/scale>=205 && e.X/scale>242)?Cursors.Hand:Cursors.Default;
    }
    static void FocusTest() {
        if (!CodexImage(@"C:\Program Files\WindowsApps\OpenAI.Codex_26.12_x64__example\app\ChatGPT.exe") ||
            !CodexImage(@"C:\Apps\Codex.exe") || CodexImage(@"C:\Apps\ChatGPT.exe") ||
            CodexImage(@"C:\Chrome\chrome.exe") || CodexImage(@"C:\Edge\msedge.exe") ||
            CodexImage(@"C:\Apps\CodexMeter.exe") || CodexImage(null)) throw new Exception("image");
        using (var m=new Meter(true)) {
            m.Location=new Point(-30000,-30000);
            m.TopMost=true;
            if (m.Visible) throw new Exception("startup");
            m.CheckSession();
            if (m.running || m.q!=null || m.HasCodexWindow()) throw new Exception("queried before launch");
            foreach (bool active in new [] { false,true,true,false,true,false,false,true }) {
                m.ApplyFocus(active);
                if (m.Visible!=active) throw new Exception("switch");
            }
            m.SetFollow(false);
            m.ApplyFocus(false); m.ApplyFocus(true);
            if (m.Visible) throw new Exception("pause");
            m.follow.Checked=true;
            m.ApplyFocus(false);
            m.lastCodex=(IntPtr)123;
            m.lastCodexPid=0;
            m.q=Quota.Test();
            m.CheckSession();
            if (m.q!=null || m.running || m.Visible) throw new Exception("stale on close");
            if (m.Visible) throw new Exception("resume off target");
            m.ApplyFocus(true);
            if (!m.Visible) throw new Exception("resume in Codex");
            m.ApplyFocus(false);
        }
    }
    [STAThread] static int Main(string[] args) {
        SetProcessDPIAware(); Application.EnableVisualStyles();
        bool auto=args.Length==1 && args[0]=="--watch";
        if (args.Length>0 && !auto) {
            try {
                if (args[0]=="--test") {
                    Usage.Test(); ThreadTotal.CheckSelection();
                    using (var m=new Meter(true)) {
                        m.q=Quota.Test();
                        using (var bmp=new Bitmap(m.Width,m.Height)) {
                            m.DrawToBitmap(bmp,m.ClientRectangle);
                            bmp.Save("sample.png",System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                } else if (args[0]=="--focus-test") FocusTest();
                else if (args[0]=="--check") Quota.Fetch().GetAwaiter().GetResult();
                else if (args[0]=="--history-check") Quota.History();
                else return 2;
                return 0;
            } catch (Exception) { return 1; }
        }
        bool first;
        using (var mutex=new Mutex(true,@"Local\CodexMeter_7D1F",out first)) {
            if (first) {
                // Run the tray loop with no initial window, even for the first frame.
                using (var meter=new Meter(false)) Application.Run();
            }
            else if (!auto) MessageBox.Show("额度工具已在运行。若正在升级，请先右键托盘中的双横线图标退出旧版，再打开新版。","Codex 额度");
        }
        return 0;
    }
}
