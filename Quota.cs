using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

sealed class Window {
    public double Left;
    public DateTime? Reset;
    public bool Expired { get { return Reset.HasValue && Reset.Value <= DateTime.UtcNow; } }
    public string Value { get { return Expired ? "—" : Left.ToString("0.#") + "%"; } }
}

sealed class Quota {
    public Window Five, Week;
    public DateTime Stamp;
    public bool Local;
    public static string Label(Window w) { return w == null ? "—" : w.Value; }
    static object Get(Map d, string key) {
        object o;
        return d != null && d.TryGetValue(key, out o) ? o : null;
    }
    static Map Obj(Map d, string key) { return Get(d, key) as Map; }
    static Map Decode(string s) { return new JavaScriptSerializer().Deserialize<Map>(s); }
    static bool Number(object v) { return v is int || v is long || v is decimal || v is double; }
    static Quota Parse(Map bucket, bool local, DateTime stamp) {
        if (bucket == null) return null;
        string id = Get(bucket, local ? "limit_id" : "limitId") as string;
        if (!String.IsNullOrEmpty(id) && id != "codex") return null;
        var q = new Quota { Stamp = stamp, Local = local };
        foreach (string key in new [] { "primary", "secondary" }) {
            Map w = Obj(bucket, key);
            object used = Get(w, local ? "used_percent" : "usedPercent");
            object mins = Get(w, local ? "window_minutes" : "windowDurationMins");
            object reset = Get(w, local ? "resets_at" : "resetsAt");
            if (!Number(used) || !Number(mins)) continue;
            double pct = Convert.ToDouble(used), duration = Convert.ToDouble(mins);
            if (pct < 0 || Double.IsNaN(pct) || Double.IsInfinity(pct)) continue;
            Window item = new Window { Left = Math.Max(0, 100 - pct) };
            if (Number(reset)) item.Reset = DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(reset)).UtcDateTime;
            if (duration == 300) q.Five = item;
            if (duration == 10080) q.Week = item;
        }
        return q.Five == null && q.Week == null ? null : q;
    }
    static Quota FromReply(Map result) {
        Map all = Obj(result, "rateLimitsByLimitId");
        return Parse(Obj(all, "codex") ?? Obj(result, "rateLimits"), false, DateTime.UtcNow);
    }
    internal static string Home {
        get {
            string home=Environment.GetEnvironmentVariable("CODEX_HOME");
            if (!String.IsNullOrWhiteSpace(home)) return Path.GetFullPath(home);
            string profile=Environment.GetEnvironmentVariable("USERPROFILE");
            if (String.IsNullOrWhiteSpace(profile)) profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (String.IsNullOrWhiteSpace(profile)) throw new InvalidOperationException("找不到用户目录");
            return Path.Combine(profile,".codex");
        }
    }
    static string FindCli() {
        string local = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string root = Path.Combine(local, @"OpenAI\Codex\bin");
        if (Directory.Exists(root)) {
            var file = new DirectoryInfo(root).GetDirectories().Select(d => new FileInfo(Path.Combine(d.FullName,"codex.exe")))
                .Where(f => f.Exists).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (file != null) return file.FullName;
        }
        foreach (string relative in new [] { @"Programs\OpenAI\Codex\bin\codex.exe", @"OpenAI\Codex\bin\codex.exe" }) {
            string p = Path.Combine(local,relative);
            if (File.Exists(p)) return p;
        }
        string arch = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") == "ARM64" ? "arm64" : "x64";
        string vendor = (arch == "x64" ? "x86_64" : "aarch64") + @"-pc-windows-msvc\codex\codex.exe";
        string npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"npm\node_modules\@openai\codex");
        foreach (string dir in new [] { Path.Combine(npm,@"node_modules\@openai\codex-win32-" + arch, "vendor"), Path.Combine(npm,"vendor") }) {
            string p = Path.Combine(dir,vendor);
            if (File.Exists(p)) return p;
        }
        foreach (string raw in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')) {
            string dir = raw.Trim().Trim('"');
            if (dir.Length < 3 || dir[1] != ':' || dir[2] != '\\') continue;
            string p = Path.Combine(dir,"codex.exe");
            if (File.Exists(p)) return p;
        }
        throw new InvalidOperationException("未找到 Codex，请先打开桌面端");
    }
    static async Task<Quota> Exchange(Process p) {
        p.StandardInput.AutoFlush = true;
        p.StandardInput.WriteLine("{\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"codex_meter\",\"title\":\"Codex Meter\",\"version\":\"1.0.0\"}}}");
        while (true) {
            string line = await p.StandardOutput.ReadLineAsync().ConfigureAwait(false);
            if (line == null) throw new InvalidOperationException("Codex 服务未启动，请检查权限");
            if (line.Length == 0 || line[0] != '{') continue;
            Map msg = Decode(line);
            if (Get(msg,"method") != null) continue;
            if (Get(msg,"error") != null) throw new InvalidOperationException("查询失败，请检查网络和登录状态");
            string id = Convert.ToString(Get(msg, "id"));
            if (id == "1") {
                p.StandardInput.WriteLine("{\"method\":\"initialized\"}");
                p.StandardInput.WriteLine("{\"id\":2,\"method\":\"account/rateLimits/read\"}");
            } else if (id == "2") {
                Quota q = FromReply(Obj(msg,"result"));
                if (q == null) throw new InvalidOperationException("账号未返回这两项额度");
                return q;
            }
        }
    }
    public static async Task<Quota> Fetch() {
        string cli = FindCli();
        var start = new ProcessStartInfo(cli, "app-server --listen stdio://") {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(cli),
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        start.EnvironmentVariables["CODEX_HOME"] = Home;
        using (Process p = Process.Start(start)) {
            try {
                p.BeginErrorReadLine();
                Task<Quota> read = Exchange(p);
                if (await Task.WhenAny(read,Task.Delay(15000)).ConfigureAwait(false) != read)
                    throw new InvalidOperationException("连接超时，请检查网络");
                return await read.ConfigureAwait(false);
            } finally {
                try { p.StandardInput.Close(); } catch { }
                try { if (!p.WaitForExit(1200)) p.Kill(); } catch { }
            }
        }
    }
    // Optional historical mode. Only parse token_count events from recent file tails.
    static Quota Event(string line) {
        if (line.Length > 65536 || !line.Contains("\"token_count\"") || !line.Contains("\"rate_limits\"")) return null;
        Map record = Decode(line), payload = Obj(record,"payload");
        if ((string)Get(record,"type") != "event_msg" || (string)Get(payload,"type") != "token_count") return null;
        DateTime t;
        if (!DateTime.TryParse((string)Get(record,"timestamp"), CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t)) return null;
        return Parse(Obj(payload,"rate_limits"),true,t);
    }
    public static Quota History() {
        string path = Path.Combine(Home,"sessions");
        Quota latest = null;
        for (int i=0; i<8; i++) {
            string dir = Path.Combine(path,DateTime.Today.AddDays(-i).ToString("yyyy'/'MM'/'dd",CultureInfo.InvariantCulture));
            if (!Directory.Exists(dir)) continue;
            foreach (var file in new DirectoryInfo(dir).EnumerateFiles("rollout-*.jsonl").OrderByDescending(f=>f.LastWriteTimeUtc).Take(6)) {
                if (latest != null && file.LastWriteTimeUtc < latest.Stamp.AddMinutes(-2)) continue;
                try {
                    using (var stream = file.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete)) {
                        stream.Position = Math.Max(0,stream.Length-1024*1024);
                        using (var reader = new StreamReader(stream,Encoding.UTF8)) {
                            if (stream.Position > 0) reader.ReadLine();
                            string line;
                            while ((line=reader.ReadLine())!=null) {
                                try {
                                    Quota q = Event(line);
                                    if (q != null && (latest == null || q.Stamp > latest.Stamp)) latest=q;
                                } catch (Exception) { }
                            }
                        }
                    }
                } catch (IOException) { }
            }
            if (latest != null) break;
        }
        if (latest == null) throw new InvalidOperationException("近期没有可用的额度记录");
        return latest;
    }
    public static Quota Test() {
        Quota a = FromReply(Decode(@"{""rateLimitsByLimitId"":{""codex"":{""secondary"":{""usedPercent"":18,""windowDurationMins"":300},""primary"":{""usedPercent"":39,""windowDurationMins"":10080}}}}"));
        if (a.Five.Left != 82 || a.Week.Left != 61) throw new Exception("order");
        Quota b = FromReply(Decode(@"{""rateLimits"":{""primary"":{""usedPercent"":100,""windowDurationMins"":10080},""secondary"":null}}"));
        if (b.Five != null || b.Week.Left != 0) throw new Exception("weekly only");
        if (FromReply(Decode(@"{""rateLimits"":{""limitId"":""other"",""primary"":{""usedPercent"":15,""windowDurationMins"":300}}}"))!=null) throw new Exception("bucket");
        if (FromReply(Decode(@"{""rateLimits"":{""primary"":{""windowDurationMins"":300}}}")) != null) throw new Exception("null usage");
        var c = Event(@"{""timestamp"":""2026-01-01T00:00:00Z"",""type"":""event_msg"",""payload"":{""type"":""token_count"",""rate_limits"":{""primary"":{""window_minutes"":300,""resets_at"":10,""used_percent"":0}}}}");
        if (!c.Five.Expired || c.Five.Value != "—" || c.Week != null) throw new Exception("expiry");
        a.Five.Reset=DateTime.UtcNow.AddMinutes(113);
        a.Week.Reset=DateTime.UtcNow.AddHours(82);
        return a;
    }
}
