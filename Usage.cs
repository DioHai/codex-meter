using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Map=System.Collections.Generic.Dictionary<string,object>;

sealed class Usage {
    public sealed class Link {
        public string Id;
        public long Total,Stamp;
        public long? Last;
    }
    public sealed class Record {
        public string Key,Name;
        public long Seen;
        public double? Five,Week;
        public bool Manual;
        public List<Link> Links=new List<Link>();
        public long? Tokens { get { return Links.Count==0 ? (long?)null : Links.Sum(x=>x.Total); } }
        public long? Last { get { var l=Links.OrderByDescending(x=>x.Stamp).FirstOrDefault(); return l==null ? null : l.Last; } }
    }
    public Record Current { get { return current==null ? null : Get(current); } }
    public static string TokensText(long? value) { return value.HasValue ? value.Value.ToString("N0",CultureInfo.InvariantCulture) : "—"; }
    public List<ThreadTotal> Threads=new List<ThreadTotal>();
    public string TokenError="";
    public long Revision { get; private set; }
    DateTime focusSince=DateTime.UtcNow;
    Dictionary<string,long> high=new Dictionary<string,long>();
    bool started;
    public void BeginTracking() { started=false; high.Clear(); focusSince=DateTime.UtcNow; }
    public void Associate(Record row,IEnumerable<string> ids,bool manual) {
        var wanted=new HashSet<string>(ids);
        var chosen=Rows.SelectMany(x=>x.Links).Where(l=>wanted.Contains(l.Id)).ToList();
        foreach (var t in Threads.Where(x=>wanted.Contains(x.Id) && !chosen.Any(l=>l.Id==x.Id)))
            chosen.Add(new Link{Id=t.Id,Total=t.Total,Last=t.Last,Stamp=t.Stamp.ToUniversalTime().Ticks});
        foreach (var r in Rows) r.Links.RemoveAll(l=>wanted.Contains(l.Id));
        row.Links=chosen; row.Manual=manual; Save(); Revision++;
    }
    public void UpdateTokens(List<ThreadTotal> rows) {
        bool changed=false;
        if (rows.Count!=Threads.Count || rows.Where((x,i)=>x.Id!=Threads[i].Id || x.Activity!=Threads[i].Activity || x.State!=Threads[i].State || x.Stamp!=Threads[i].Stamp || x.Name!=Threads[i].Name).Any()) Revision++;
        Threads=rows;
        var rising=new List<ThreadTotal>();
        foreach (var t in rows) {
            long previous;
            if (!high.TryGetValue(t.Id,out previous)) previous=0;
            if (started && t.Total>previous && t.Stamp.ToUniversalTime()>=focusSince) rising.Add(t);
            high[t.Id]=Math.Max(previous,t.Total);
        }
        started=true;
        // A thread belongs to one window at a time. Never use an old snapshot,
        // overlapping updates or a focus transition as evidence for a new link.
        if (Current!=null && !Current.Manual && rising.Count==1 &&
            !Rows.Any(r=>r.Links.Any(l=>l.Id==rising[0].Id))) {
            Current.Links.Add(new Link {Id=rising[0].Id});
            changed=true;
        }
        var byId=rows.ToDictionary(t=>t.Id);
        foreach (var record in Rows) foreach (var link in record.Links) {
            ThreadTotal t;
            if (!byId.TryGetValue(link.Id,out t) || link.Stamp>t.Stamp.ToUniversalTime().Ticks) continue;
            if (link.Total==t.Total && link.Last==t.Last && link.Stamp!=0) continue;
            link.Total=t.Total; link.Last=t.Last; link.Stamp=t.Stamp.ToUniversalTime().Ticks;
            record.Seen=DateTime.Now.Ticks; changed=true;
        }
        if (changed) { Save(); Revision++; }
    }
    public List<Record> Rows=new List<Record>();
    public string Warning="";
    readonly string file;
    Quota before;
    string current,owner;
    bool dirty;
    public Usage(string path) {
        file=path;
        if (path==null || !File.Exists(path)) return;
        try {
            var data=new JavaScriptSerializer().Deserialize<List<Record>>(File.ReadAllText(path));
            if (data==null || data.Any(r=>r==null || r.Key==null || r.Name==null)) throw new InvalidDataException();
            Rows=data;
            foreach(var row in Rows) if(Regex.IsMatch(row.Name,@"^窗口\s*\d+$")) row.Name="";
        } catch { Warning="旧记录无法读取，已保留原文件。本次只在内存中记录。"; }
    }
    public static Usage Load() {
        string folder=Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (String.IsNullOrEmpty(folder)) return new Usage(null){Warning="应用目录不可用，记录仅在本次运行有效。"};
        return new Usage(Path.Combine(folder,"CodexMeter","windows.json"));
    }
    void Save() {
        if (file==null || Warning.Length!=0) return;
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string tmp=file+".new";
            File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(Rows),Encoding.UTF8);
            if (File.Exists(file)) File.Replace(tmp,file,null); else File.Move(tmp,file);
        } catch { Warning="无法保存到磁盘，本次只在内存中记录。"; }
    }
    Record Get(string key) {
        var r=Rows.Find(x=>x.Key==key);
        if (r==null) {
            r=new Record { Key=key,Name=key=="?"?"未分配":"",Seen=DateTime.Now.Ticks };
            Rows.Add(r);
        }
        return r;
    }
    readonly Dictionary<string,string> captions=new Dictionary<string,string>();
    public void Caption(string raw) {
        if (current==null) return;
        string title=Regex.Replace(raw.Trim(),@"^(Codex|ChatGPT)\s+[-–—|·]\s+|\s+[-–—|·]\s+(Codex|ChatGPT)$","",RegexOptions.IgnoreCase).Trim();
        if (Regex.IsMatch(title,@"^(ChatGPT|Codex|OpenAI Codex|ChatGPT Codex|ChatGPT Work|ChatGPT Desktop)$",RegexOptions.IgnoreCase)) title="";
        string prior;
        if (!captions.TryGetValue(current,out prior) || title!=prior) { captions[current]=title; Revision++; }
    }
    public string Title(Record r) {
        if (!String.IsNullOrWhiteSpace(r.Name)) return r.Name;
        string text;
        if (captions.TryGetValue(r.Key,out text) && !String.IsNullOrWhiteSpace(text)) return text;
        foreach (var l in r.Links.OrderByDescending(x=>x.Stamp)) {
            var t=Threads.Find(x=>x.Id==l.Id);
            if(t!=null && !String.IsNullOrWhiteSpace(t.Name) && !t.Name.StartsWith("对话 · ")) return t.Name;
        }
        if (r.Links.Count==0) return "待关联对话";
        var id=r.Links.OrderByDescending(x=>x.Stamp).First().Id;
        return "对话 · "+id.Substring(Math.Max(0,id.Length-8));
    }
    public ThreadTotal Selected {
        get {
            if(TokenError!="") return null;
            string caption;
            if(current==null || !captions.TryGetValue(current,out caption)) caption="";
            return ThreadTotal.SelectActivity(Threads,caption);
        }
    }
    public string ActiveName {
        get { return current==null ? "" : Title(Get(current)); }
    }
    public bool IsActive(Record row) { return row.Key==current; }
    public bool Rename(Record row,string name) {
        if (row.Key=="?" || name.Length>24 ||
            name=="未分配" || (name!="" && Rows.Any(r=>r!=row && r.Name==name))) return false;
        row.Name=name; Save(); return true;
    }
    public void Focus(string key) {
        if (current==key) return;
        current=key; dirty=true; focusSince=DateTime.UtcNow;
        if (key!=null) { Get(key).Seen=DateTime.Now.Ticks; Save(); }
    }
    public void Gap() { before=null; owner=null; dirty=true; }
    static double? Difference(Window a,Window b,DateTime at) {
        if (a==null || b==null || !a.Reset.HasValue || a.Reset!=b.Reset || b.Reset.Value<=at || b.Left>a.Left) return null;
        return Math.Round(a.Left-b.Left,4);
    }
    public void Observe(Quota q,int seconds) {
        if (q==null || q.Local) { Gap(); return; }
        if (before!=null && q.Stamp>before.Stamp && (q.Stamp-before.Stamp).TotalSeconds<=seconds+35) {
            double? f=Difference(before.Five,q.Five,q.Stamp), w=Difference(before.Week,q.Week,q.Stamp);
            bool shared=dirty || owner==null || owner!=current;
            if ((f.HasValue || w.HasValue) && (!shared || f>0 || w>0)) {
                Record r=Get(shared?"?":current);
                if (f.HasValue) r.Five=r.Five.GetValueOrDefault()+f.Value;
                if (w.HasValue) r.Week=r.Week.GetValueOrDefault()+w.Value;
                r.Seen=DateTime.Now.Ticks;
                Save();
            }
        }
        before=q; owner=current; dirty=false;
    }
    public static string Fmt(double? n) { return n.HasValue ? n.Value.ToString("0.##")+"%" : "—"; }
    public string Summary() {
        if (current==null) return "窗口用量";
        var r=Get(current);
        string label="估算";
        return label+"   5h "+Fmt(r.Five)+"   周 "+Fmt(r.Week);
    }
    static Quota Sample(DateTime t,int n,int a,int b) {
        return new Quota {Stamp=t.AddSeconds(n), Five=new Window {Left=a,Reset=t.AddHours(2)},
            Week=new Window {Left=b,Reset=t.AddDays(3)}};
    }
    public static void Test() {
        string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".json");
        var t=DateTime.UtcNow;
        var u=new Usage(path);
        u.Focus("A"); u.Observe(Sample(t,0,90,80),60); u.Observe(Sample(t,60,87,79),60);
        u.Focus("B"); u.Focus("A"); u.Observe(Sample(t,120,86,78),60);
        u.Focus("B"); u.Observe(Sample(t,180,86,78),60); u.Observe(Sample(t,240,82,77),60);
        var updated=Sample(t,300,81,76); updated.Five.Reset=t.AddHours(5); u.Observe(updated,60);
        u.Focus(null); u.Observe(Sample(t,360,80,75),60);
        u.Gap(); u.Focus("B"); u.Observe(Sample(t,420,70,70),60);
        u.Observe(Sample(t,3600,60,60),60);
        if (!u.Rename(u.Get("A"),"代码") || u.Rename(u.Get("B"),"代码")) throw new Exception("rename");
        var v=new Usage(path);
        if (v.Get("A").Name!="代码") throw new Exception("stored name");
        if (u.Warning!="" || v.Rows.Count!=3 || v.Get("A").Five!=3 || v.Get("A").Week!=1 ||
            v.Get("B").Five!=4 || v.Get("B").Week!=2 || v.Get("?").Five!=1 || v.Get("?").Week!=2)
            throw new Exception("usage attribution");
        v.Focus("A");
        var aa=new ThreadTotal{Id="1",Total=100,Last=20,Stamp=DateTime.Now.AddSeconds(-60)};
        v.UpdateTokens(new List<ThreadTotal>{aa});
        if (v.Current.Tokens!=null) throw new Exception("historical assignment");
        var bb=new ThreadTotal{Id="1",Total=125,Last=25,Stamp=DateTime.Now.AddSeconds(1)};
        v.UpdateTokens(new List<ThreadTotal>{bb});
        v.UpdateTokens(new List<ThreadTotal>{bb});
        if (v.Current.Tokens!=125 || v.Current.Last!=25) throw new Exception("duplicate usage");
        v.Focus("B");
        var cc=new ThreadTotal{Id="2",Total=640,Last=390,Stamp=DateTime.Now.AddSeconds(2)};
        v.UpdateTokens(new List<ThreadTotal>{cc,bb});
        if (v.Current.Tokens!=640 || v.Current.Last!=390) throw new Exception("window B");
        v.Associate(v.Current,new[]{"1","2"},true);
        var saved=new Usage(path);
        if (saved.Get("A").Tokens!=null || saved.Get("B").Tokens!=765 || saved.Get("B").Last!=390)
            throw new Exception("stored totals");
        bb.Name="旧对话"; cc.Name="新对话";
        if(v.ActiveName!="新对话" || v.Title(v.Get("A"))!="代码") throw new Exception("latest title");
        v.Caption("切换后的对话 - Codex");
        if(v.ActiveName!="切换后的对话") throw new Exception("caption");
        v.Caption("ChatGPT");
        if(v.ActiveName!="新对话") throw new Exception("generic caption");
        File.Delete(path);
    }
}

static class LocalTitles {
    const string Lib="winsqlite3.dll";
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_open_v2(byte[] file,out IntPtr db,int flags,IntPtr vfs);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_prepare_v2(IntPtr db,byte[] sql,int size,out IntPtr stmt,IntPtr tail);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr sqlite3_column_text16(IntPtr stmt,int i);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);
    static void Query(string path,string query,Action<string,string,string,string> take) {
        IntPtr db=IntPtr.Zero,stmt=IntPtr.Zero;
        try {
            if(!File.Exists(path) || sqlite3_open_v2(Encoding.UTF8.GetBytes(path+"\0"),out db,1,IntPtr.Zero)!=0) return;
            if(sqlite3_prepare_v2(db,Encoding.UTF8.GetBytes(query+"\0"),-1,out stmt,IntPtr.Zero)!=0) return;
            while(sqlite3_step(stmt)==100) {
                Func<int,string> col=i=>Marshal.PtrToStringUni(sqlite3_column_text16(stmt,i))??"";
                take(col(0),col(1),col(2),col(3));
            }
        } catch(Exception) { /* Optional desktop data source. */ }
        finally { if(stmt!=IntPtr.Zero) sqlite3_finalize(stmt); if(db!=IntPtr.Zero) sqlite3_close(db); }
    }
    public static void Desktop(string home,Dictionary<string,ThreadTotal> rows) {
        string file=Path.Combine(home,"sqlite","codex.db");
        Action<string,string,string,string> add=(id,title,seconds,state)=>{
            long unix;
            if(id=="" || !long.TryParse(seconds,out unix) || unix<=0) return;
            DateTime at=DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime;
            if(at>DateTime.Now.AddMinutes(2) || at<DateTime.Now.AddHours(-1)) return;
            ThreadTotal t;
            if(!rows.TryGetValue(id,out t)) rows[id]=t=new ThreadTotal{Id=id,Name="对话 · "+id.Substring(Math.Max(0,id.Length-8))};
            if(!String.IsNullOrWhiteSpace(title)) t.Name=Regex.Replace(title,@"\s+"," ").Trim();
            if(state=="active" || state=="in_progress" || state=="running") {
                if(at>=t.End) t.Start=at;
            } else if(state=="completed" && at>t.End) t.End=at;
            if(at>t.Catalog) t.Catalog=at;
        };
        Query(file,"SELECT thread_id,display_title,CAST(COALESCE(source_recency_at,source_updated_at) AS INTEGER),chatgpt_async_status FROM local_thread_catalog WHERE COALESCE(missing_candidate,0)=0 ORDER BY source_recency_at DESC LIMIT 100",add);
        Query(file,"SELECT thread_id,'',CAST(observed_at_ms/1000 AS INTEGER),'active' FROM active_chat_turns",add);
    }
    public static void Add(string home,Dictionary<string,string> titles) {
        IntPtr db=IntPtr.Zero,stmt=IntPtr.Zero;
        try {
            if(!Directory.Exists(home)) return;
            string path=Directory.GetFiles(home,"state_*.sqlite").OrderByDescending(x=>File.GetLastWriteTimeUtc(x)).FirstOrDefault();
            if(path==null || sqlite3_open_v2(Encoding.UTF8.GetBytes(path+"\0"),out db,1,IntPtr.Zero)!=0) return;
            byte[] sql=Encoding.UTF8.GetBytes("SELECT id,title FROM threads WHERE title<>'' ORDER BY updated_at DESC LIMIT 1000\0");
            if(sqlite3_prepare_v2(db,sql,-1,out stmt,IntPtr.Zero)!=0) return;
            while(sqlite3_step(stmt)==100) {
                string id=Marshal.PtrToStringUni(sqlite3_column_text16(stmt,0));
                string title=Marshal.PtrToStringUni(sqlite3_column_text16(stmt,1));
                if(!String.IsNullOrEmpty(id) && !String.IsNullOrWhiteSpace(title) && !titles.ContainsKey(id)) titles[id]=title;
            }
        } catch(Exception) { /* Optional on older Windows or different Codex schemas. */ }
        finally { if(stmt!=IntPtr.Zero) sqlite3_finalize(stmt); if(db!=IntPtr.Zero) sqlite3_close(db); }
    }
}

sealed class ThreadTotal {
    public ThreadTotal CopyWithName(string title) {
        var copy=(ThreadTotal)MemberwiseClone(); copy.Name=title; return copy;
    }
    public string Id,Name;
    public long Total,Input,Output,Cached;
    public long? Last;
    public DateTime Stamp,Start,End,Catalog;
    public bool Aborted,Archived;
    public DateTime Activity { get { return new[]{Stamp,Start,End,Catalog}.Max(); } }
    public bool Running { get { return !Archived && Start>End && Activity>DateTime.Now.AddMinutes(-30); } }
    public string State { get {
        if(Running) return "运行中";
        if(End!=DateTime.MinValue && End>=Start && Catalog<=End.AddSeconds(5)) return Aborted?"已中止":"已完成";
        return "最近活动";
    } }
    public bool Available { get { return Stamp!=DateTime.MinValue && (Catalog==DateTime.MinValue || Catalog<=Stamp.AddSeconds(5) || Start!=DateTime.MinValue && Catalog<=Start); } }
    public long? Recent { get { return Available && Stamp>=Start ? Last : null; } }
    public static ThreadTotal SelectActivity(IEnumerable<ThreadTotal> all,string caption) {
        var candidates=all.Where(x=>!x.Archived && x.Activity>=DateTime.Now.AddMinutes(-30)).ToList();
        var live=candidates.Where(x=>x.Running).ToList();
        if(live.Count>0) return live.OrderByDescending(x=>caption!="" && x.Name==caption).ThenByDescending(x=>x.Activity).First();
        return candidates.Where(x=>x.State!="已中止" && x.Activity>=DateTime.Now.AddMinutes(-10))
            .OrderByDescending(x=>x.Activity).FirstOrDefault();
    }
    public static void CheckSelection() {
        DateTime now=DateTime.Now;
        var a=new ThreadTotal{Id="a",Name="A",Start=now.AddMinutes(-1),Stamp=now.AddMinutes(-2),Total=321,Last=18};
        var b=new ThreadTotal{Id="b",Name="B",Start=now.AddSeconds(-40),Stamp=now.AddSeconds(-2),Total=123,Last=10};
        var list=new[]{a,b};
        if(SelectActivity(list,"A")!=a || a.Recent!=null || SelectActivity(list,"")!=b) throw new Exception("parallel");
        b.End=now.AddSeconds(-1);
        if(SelectActivity(list,"B")!=a) throw new Exception("running first");
        a.End=now;
        if(SelectActivity(list,"B")!=a || b.Recent!=10) throw new Exception("finished");
        a.Aborted=true;
        if(SelectActivity(list,"A")!=b) throw new Exception("aborted");
        var stale=new ThreadTotal{Stamp=now.AddHours(-3)};
        if(SelectActivity(new[]{stale},"")!=null) throw new Exception("expired");
    }
    static object Field(Map m,string key) { object o; return m!=null && m.TryGetValue(key,out o)?o:null; }
    static long Num(Map m,string key) { return Convert.ToInt64(Field(m,key)); }
    static IEnumerable<string> Tail(string path) {
        using(var s=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
            s.Position=Math.Max(0,s.Length-2097152);
            using(var r=new StreamReader(s,Encoding.UTF8)) {
                if (s.Position>0) r.ReadLine();
                string line;
                while ((line=r.ReadLine())!=null) if (line.Length<65536) yield return line;
            }
        }
    }
    sealed class CachedRow {
        public long Size,Time;
        public ThreadTotal Row;
    }
    static Dictionary<string,CachedRow> cache=new Dictionary<string,CachedRow>();
    public static List<ThreadTotal> Read(string home) {
        lock(cache) { return Scan(home); }
    }
    static List<ThreadTotal> Scan(string home) {
        var js=new JavaScriptSerializer();
        var titles=new Dictionary<string,string>();
        string index=Path.Combine(home,"session_index.jsonl");
        if (File.Exists(index)) foreach (var line in Tail(index)) {
            try {
                var row=js.Deserialize<Map>(line);
                string id=Field(row,"id") as string, name=Field(row,"thread_name") as string;
                if (!String.IsNullOrEmpty(id) && !String.IsNullOrWhiteSpace(name)) titles[id]=name;
            } catch { }
        }
        LocalTitles.Add(home,titles);
        var byId=new Dictionary<string,ThreadTotal>();
        foreach (var sub in new []{"sessions","archived_sessions"}) {
            string dir=Path.Combine(home,sub);
            if (!Directory.Exists(dir)) continue;
            var files=new DirectoryInfo(dir).EnumerateFiles("rollout-*.jsonl",SearchOption.AllDirectories)
                .OrderByDescending(x=>x.LastWriteTimeUtc).Take(100);
            foreach (var f in files) {
                string stem=Path.GetFileNameWithoutExtension(f.Name);
                string id=stem.Substring(Math.Max(0,stem.Length-36));
                string title;
                if (!titles.TryGetValue(id,out title)) title="对话 · "+id.Substring(Math.Max(0,id.Length-8));
                title=Regex.Replace(title,@"\s+"," ").Trim();
                try {
                    CachedRow hit;
                    if (cache.TryGetValue(f.FullName,out hit) && hit.Size==f.Length && hit.Time==f.LastWriteTimeUtc.Ticks) {
                        ThreadTotal seen;
                        if (hit.Row!=null && (!byId.TryGetValue(id,out seen) || hit.Row.Stamp>seen.Stamp)) {
                            byId[id]=hit.Row.CopyWithName(title);
                        }
                        continue;
                    }
                    ThreadTotal latest=null;
                    foreach (var line in Tail(f.FullName)) {
                        if (!line.Contains("\"event_msg\"") || !(line.Contains("\"token_count\"") || line.Contains("\"task_started\"") ||
                            line.Contains("\"task_complete\"") || line.Contains("\"turn_aborted\"") || line.Contains("\"turn_started\"") || line.Contains("\"turn_completed\""))) continue;
                        try {
                            Map m=js.Deserialize<Map>(line), p=Field(m,"payload") as Map;
                            if ((string)Field(m,"type")!="event_msg") continue;
                            string kind=(string)Field(p,"type");
                            if(kind!="token_count") {
                                bool begin=kind=="task_started" || kind=="turn_started";
                                if(!begin && kind!="task_complete" && kind!="turn_aborted" && kind!="turn_completed") continue;
                                DateTime at=DateTime.Parse((string)Field(m,"timestamp"),CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind).ToLocalTime();
                                if(latest==null) latest=new ThreadTotal{Id=id,Name=title};
                                if(begin && at>latest.Start) latest.Start=at;
                                if(!begin && at>=latest.End) {latest.End=at;latest.Aborted=kind=="turn_aborted";}
                                continue;
                            }
                            var info=Field(p,"info") as Map;
                            var usage=Field(info,"total_token_usage") as Map;
                            if (Field(usage,"total_tokens")==null) continue;
                            DateTime stamp=DateTime.Parse((string)Field(m,"timestamp"),CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind).ToLocalTime();
                            if (latest!=null && latest.Stamp>stamp) continue;
                            long total=Num(usage,"total_tokens");
                            var last=Field(info,"last_token_usage") as Map;
                            long? recent=Field(last,"total_tokens")==null?(long?)null:Num(last,"total_tokens");
                            if (latest!=null && latest.Total==total && (recent==null || latest.Last==recent)) continue;
                            latest=new ThreadTotal {Id=id,Name=title,Stamp=stamp,Total=total,Last=recent,Start=latest==null?DateTime.MinValue:latest.Start,End=latest==null?DateTime.MinValue:latest.End,Aborted=latest!=null && latest.Aborted,
                                Input=Num(usage,"input_tokens"),Output=Num(usage,"output_tokens"),Cached=Num(usage,"cached_input_tokens")};
                        } catch { }
                    }
                    if(latest!=null) latest.Archived=sub=="archived_sessions";
                    cache[f.FullName]=new CachedRow{Size=f.Length,Time=f.LastWriteTimeUtc.Ticks,Row=latest};
                    ThreadTotal saved;
                    if (latest!=null && (!byId.TryGetValue(id,out saved) || latest.Stamp>saved.Stamp)) byId[id]=latest.CopyWithName(title);
                } catch(IOException) { }
            }
        }
        LocalTitles.Desktop(home,byId);
        return byId.Values.OrderByDescending(x=>x.Running).ThenByDescending(x=>x.Activity).ToList();
    }
}

sealed class Details : Form {
    readonly Usage usage;
    readonly TabControl tabs=new TabControl {Dock=DockStyle.Fill};
    readonly Label note=new Label {Dock=DockStyle.Bottom,Height=70,Padding=new Padding(12,8,12,4)};
    readonly ListView windows=Grid(), threads=Grid();
    readonly Button assign=new Button{Text="关联对话…",Dock=DockStyle.Right,Width=112};
    readonly Label guide=new Label{Text="选中窗口可指定一个或多个对话。双击可自定义名称，留空恢复对话标题。",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft};
    void Assign() {
        if (windows.SelectedItems.Count!=1) return;
        var record=(Usage.Record)windows.SelectedItems[0].Tag;
        if (record.Key=="?") return;
        using (var f=new Form{Text="关联对话 · "+usage.Title(record),ClientSize=new Size(595,388),StartPosition=FormStartPosition.CenterParent,
            Font=Font,MinimizeBox=false,MaximizeBox=false,FormBorderStyle=FormBorderStyle.FixedDialog}) {
            var text=new Label{Text="选中的对话将计入这个窗口。已关联其他窗口的对话会转移到这里。",Left=15,Top=14,Width=568,Height=25};
            var list=new CheckedListBox {Left=15,Top=45,Width=565,Height=264,CheckOnClick=true,HorizontalScrollbar=true};
            var ids=new List<string>();
            foreach (var t in usage.Threads.Where(x=>x.Available)) {
                var owner=usage.Rows.Find(r=>r.Links.Any(l=>l.Id==t.Id));
                ids.Add(t.Id);
                list.Items.Add(t.Name+"  ·  "+Usage.TokensText(t.Total)+"  ·  "+t.Stamp.ToString("MM/dd HH:mm")+
                    (owner==null?"":"  ·  "+usage.Title(owner)),owner==record);
            }
            foreach (var l in record.Links.Where(x=>!ids.Contains(x.Id))) {
                ids.Add(l.Id); list.Items.Add("已保存 · "+l.Id+"  ·  "+Usage.TokensText(l.Total),true);
            }
            if (ids.Count==0) text.Text="未发现有 Token 记录的本地对话，请稍后再试。";
            var auto=new CheckBox{Text="自动关联此窗口在前台时唯一更新的对话",Left=15,Top=311,Width=520,Checked=!record.Manual};
            list.ItemCheck+=(s,e)=>auto.Checked=false;
            var ok=new Button{Text="保存",Left=480,Top=343,Width=98,Height=32,DialogResult=DialogResult.OK};
            f.Controls.AddRange(new Control[]{text,list,auto,ok}); f.AcceptButton=ok;
            if (f.ShowDialog(this)==DialogResult.OK) {
                usage.Associate(record,list.CheckedIndices.Cast<int>().Select(i=>ids[i]),!auto.Checked);
                UpdateData();
            }
        }
    }
    void RenameSelected() {
        if (windows.SelectedItems.Count!=1) return;
        var row=(Usage.Record)windows.SelectedItems[0].Tag;
        if (row.Key=="?") return;
        using(var form=new Form {Text="自定义名称（留空恢复对话标题）",StartPosition=FormStartPosition.CenterParent,
            FormBorderStyle=FormBorderStyle.FixedDialog,ClientSize=new Size(340,105),Font=Font,
            MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false}) {
            var input=new TextBox {Left=16,Top=14,Width=308,MaxLength=24,Text=row.Name};
            var ok=new Button {Text="保存",Left=238,Top=56,Width=86,Height=32};
            form.Controls.Add(input); form.Controls.Add(ok); form.AcceptButton=ok;
            ok.Click+=(s,e)=>{
                if (usage.Rename(row,input.Text.Trim())) form.DialogResult=DialogResult.OK;
                else MessageBox.Show(form,"请输入不重复的窗口名称。");
            };
            if (form.ShowDialog(this)==DialogResult.OK) UpdateData();
        }
    }
    static ListView Grid() {
        return new ListView {View=View.Details,FullRowSelect=true,GridLines=true,Dock=DockStyle.Fill,
            BorderStyle=BorderStyle.None,ShowItemToolTips=true,HeaderStyle=ColumnHeaderStyle.Nonclickable};
    }
    public Details(Usage u) {
        usage=u;
        Text="Codex · 用量明细"; Font=new Font("Microsoft YaHei UI",9.5f);
        BackColor=Color.White; ForeColor=Color.FromArgb(24,40,62);
        StartPosition=FormStartPosition.CenterScreen; ClientSize=new Size(1010,420);
        MinimumSize=new Size(640,330);
        tabs.TabPages.Add("窗口历史（估算）"); tabs.TabPages.Add("对话 Token（本地）"); tabs.SelectedIndex=1;
        tabs.TabPages[0].Controls.Add(windows); tabs.TabPages[1].Controls.Add(threads);
        var bar=new Panel{Dock=DockStyle.Top,Height=46,Padding=new Padding(10,6,10,6),BackColor=Color.White};
        bar.Controls.Add(guide); bar.Controls.Add(assign); tabs.TabPages[0].Controls.Add(bar);
        assign.Enabled=false;
        assign.Click+=(s,e)=>Assign();
        windows.SelectedIndexChanged+=(s,e)=>assign.Enabled=windows.SelectedItems.Count==1 && ((Usage.Record)windows.SelectedItems[0].Tag).Key!="?";
        windows.MultiSelect=false;
        windows.Columns.Add("对话标题",255); windows.Columns.Add("Token 总数",125); windows.Columns.Add("最近一次",110);
        windows.Columns.Add("关联对话",104); windows.Columns.Add("5 小时估算",105); windows.Columns.Add("每周估算",100); windows.Columns.Add("最近记录",168);
        windows.ItemActivate+=(s,e)=>RenameSelected();
        threads.Columns.Add("对话",180); threads.Columns.Add("Token 总数",110); threads.Columns.Add("最近一次",100);
        threads.Columns.Add("输入",95); threads.Columns.Add("其中缓存",94); threads.Columns.Add("输出",90); threads.Columns.Add("最近记录",120);
        threads.Columns.Add("状态",125);
        Controls.Add(tabs); Controls.Add(note);
        tabs.SelectedIndexChanged+=(s,e)=>UpdateData();
        Shown+=(s,e)=>UpdateData();
    }
    public void UpdateData() {
        if (IsDisposed) return;
        if (tabs.SelectedIndex==0) {
            object selected=windows.SelectedItems.Count==1?windows.SelectedItems[0].Tag:null;
            windows.BeginUpdate(); windows.Items.Clear();
            foreach (var r in usage.Rows.OrderByDescending(x=>x.Seen)) {
                bool active=usage.IsActive(r);
                var item=windows.Items.Add(new ListViewItem(new []{usage.Title(r)+(active?"（当前）":""),Usage.TokensText(r.Tokens),
                    Usage.TokensText(r.Last),r.Key=="?"?"—":(r.Manual?"手动 ":"自动 ")+r.Links.Count,Usage.Fmt(r.Five),
                    Usage.Fmt(r.Week),new DateTime(r.Seen).ToString("yyyy/MM/dd HH:mm")}));
                item.Tag=r; item.ToolTipText=usage.Title(r);
                item.Selected=selected==r;
                if (active) item.ForeColor=Color.Teal;
            }
            windows.EndUpdate();
            note.Text=usage.Warning!=""?usage.Warning:usage.TokenError!=""?usage.TokenError:
              "总数包含关联对话的历史 Token。最近一次取最后更新的对话中单次模型调用的消耗。无记录显示“—”。\n自动关联可能受后台任务影响。额度按账号降幅估算，切换窗口或后台期间的变化归入“未分配”。";
            return;
        }
            var rows=usage.Threads;
            threads.BeginUpdate(); threads.Items.Clear();
            foreach (var r in rows) {
                string state=r.Archived?"已归档":r.State;
                var item=threads.Items.Add(new ListViewItem(new []{r.Name,Usage.TokensText(r.Available?(long?)r.Total:null),Usage.TokensText(r.Recent),r.Available?r.Input.ToString("N0"):"—",
                    r.Available?r.Cached.ToString("N0"):"—",r.Available?r.Output.ToString("N0"):"—",r.Activity.ToString("MM/dd HH:mm"),state}));
                if(r==usage.Selected) item.ForeColor=Color.Teal;
                item.ToolTipText=r.Name+"\n"+r.Id;
            }
            threads.EndUpdate();
            note.Text=usage.TokenError!=""?usage.TokenError:(rows.Count==0?"未发现含 Token 统计的本地对话。":"输入已包含缓存。最近一次指单次模型调用，一条消息可能有多次调用。")+
                "\n没有对应 Token 日志时显示“—”。Token 数不能直接换算为账号额度。";
    }
}
