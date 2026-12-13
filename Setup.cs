using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

static class Setup {
    const string Args="--watch";
    const string Name="CodexMeter";
    const string Title="Codex 额度 · 自动启动";
    static bool Same(string a,string b) {
        return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    }
    static byte[] Payload() {
        using(var s=Assembly.GetExecutingAssembly().GetManifestResourceStream("CodexMeter.exe"))
        using(var b=new MemoryStream()) { s.CopyTo(b); return b.ToArray(); }
    }
    static bool Shortcut(string link,string target,bool create) {
        object shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
        dynamic item=null;
        try {
            item=((dynamic)shell).CreateShortcut(link);
            if (create) {
                item.TargetPath=target;
                item.WorkingDirectory=Path.GetDirectoryName(target);
                item.Description="登录后等待打开 Codex 桌面端，切回 Codex 时显示额度";
                item.Arguments=Args;
                item.Save();
            }
            return Same((string)item.TargetPath,target) && (string)item.Arguments==Args;
        } finally {
            if (item!=null) Marshal.FinalReleaseComObject((object)item);
            Marshal.FinalReleaseComObject(shell);
        }
    }
    static string Install(string folder,string startup) {
        if (String.IsNullOrEmpty(startup) || !Directory.Exists(startup)) throw new IOException("未找到 Windows 启动文件夹。");
        string exe=Path.Combine(folder,Name+".exe"), link=Path.Combine(startup,Name+".lnk");
        bool existing=File.Exists(link);
        if (existing && !Shortcut(link,exe,false)) throw new IOException("启动文件夹中已有其他同名快捷方式，已保留原文件。");
        byte[] data=Payload();
        bool installed=File.Exists(exe);
        bool update=installed && !File.ReadAllBytes(exe).SequenceEqual(data);
        if (update && !existing) throw new IOException("安装目录已有其他同名程序，已保留原文件。");
        Directory.CreateDirectory(folder);
        if (update || !installed) {
            string tmp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
            try {
                File.WriteAllBytes(tmp,data);
                if (update) File.Replace(tmp,exe,null); else File.Move(tmp,exe);
            } finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
        if (!existing) Shortcut(link,exe,true);
        if (!File.Exists(link) || !Shortcut(link,exe,false) || !File.ReadAllBytes(exe).SequenceEqual(data))
            throw new IOException("未能验证启动快捷方式或应用文件。");
        return exe;
    }
    static int SelfTest() {
        string root=Path.Combine(Path.GetTempPath(),"CodexMeterTest-"+Guid.NewGuid().ToString("N"));
        string dir=Path.Combine(root,"App"),startup=Path.Combine(root,"Startup");
        Directory.CreateDirectory(startup);
        string exe=Install(dir,startup);
        if (!Same(Install(dir,startup),exe) || Directory.GetFiles(startup).Length!=1) return 2;
        string link=Path.Combine(startup,Name+".lnk");
        File.Delete(link);
        string other=Path.Combine(dir,"Other.exe");
        Shortcut(link,other,true);
        try { Install(dir,startup); return 3; } catch(IOException) { }
        if (!Shortcut(link,other,false)) return 4;
        File.Delete(link); File.Delete(exe); Directory.Delete(dir); Directory.Delete(startup); Directory.Delete(root);
        return 0;
    }
    [STAThread] static int Main(string[] args) {
        if (args.Length>0 && args[0]=="--test") {
            try { return SelfTest(); } catch(Exception e) { Console.Error.WriteLine(e.Message); return 1; }
        }
        Application.EnableVisualStyles();
        try {
            Mutex m;
            if (Mutex.TryOpenExisting(@"Local\CodexMeter_7D1F",out m)) {
                m.Dispose();
                MessageBox.Show("额度工具正在运行。请先右键托盘中的双横线图标，选择“退出”，再重新运行安装程序。",Title);
                return 2;
            }
            string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (String.IsNullOrEmpty(local)) throw new IOException("找不到当前用户的应用目录。");
            string exe=Install(Path.Combine(local,Name),Environment.GetFolderPath(Environment.SpecialFolder.Startup));
            using (var p=Process.Start(new ProcessStartInfo(exe,Args){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)})) {
                if (p.WaitForExit(650) && p.ExitCode!=0) throw new IOException("已设置启动项，首次启动失败。请检查运行环境。");
            }
            MessageBox.Show("已启用自动启动。打开或切回 Codex 即可查看额度，无需重启电脑。\n\n下次登录 Windows 时，工具会在托盘等待。若要取消，请从 Windows 启动文件夹移除 CodexMeter 快捷方式。",Title,MessageBoxButtons.OK,MessageBoxIcon.Information);
            return 0;
        } catch(Exception e) {
            MessageBox.Show(e.Message,Title,MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return 1;
        }
    }
}
