using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CodexQuota;

record Window(double Used, long Reset);
record Snapshot(string Key,string Mask,string Plan,Window? Five, Window? Week,bool? Allowed,bool Limited)
{
    public static Snapshot Parse(JsonNode? account,JsonNode data)
    {
        if (account?["type"]?.ToString()!="chatgpt") throw new Problem("需要登录 ChatGPT 账号");
        var email=account["email"]?.ToString()?.Trim().ToLowerInvariant()??"";
        var id=data["accountId"]?.ToString();
        if(string.IsNullOrEmpty(id) && email.Length==0) throw new Problem("无法确认账号身份");
        var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.IsNullOrEmpty(id)?email+"|"+account["workspaceName"] : id+"|"+email)));
        var at=email.IndexOf('@');
        var mask=at>0 ? email[..Math.Min(2,at)]+"•••"+email[at..] : "ChatGPT";
        var limits=data["rateLimitsByLimitId"]?["codex"]??data["rateLimits"];
        if(limits==null || limits["limitId"]?.ToString() is string name && name!="codex")
            throw new Problem("没有返回 Codex 通用额度");
        Window? Find(int minutes){
            foreach(var slot in new[]{"primary","secondary"}){
                var w=limits[slot];
                if(w?["windowDurationMins"]?.GetValue<int>()!=minutes) continue;
                if(w["usedPercent"]?.GetValue<double>() is not double used || used is <0 or >100) return null;
                var reset=w["resetsAt"]?.GetValue<long>()??0;
                return new(used,reset is >0 and <253402300800 ? reset:0);
            }
            return null;
        }
        return new(key,mask,account["planType"]?.ToString()??"",Find(300),Find(10080),
            data["ordinaryUsageAllowed"]?.GetValue<bool>(),limits["rateLimitReachedType"]!=null||limits["spendControlReached"]?.GetValue<bool>()==true);
    }
}
record LoginIdentity(string Key,string Mask,string Plan);
class Problem(string message): Exception(message);
class RpcIssue(string method,int code,string detail):Exception($"{method} · {Describe(detail)} ({code})"){
    public static string Describe(string value){
        var t=value.ToLowerInvariant();
        if(t.Contains("401")||t.Contains("unauthorized")||t.Contains("token expired")||t.Contains("not logged in"))return "登录失效，请重新授权";
        if(t.Contains("403")||t.Contains("forbidden"))return "访问被拒绝";
        if(t.Contains("429")||t.Contains("too many requests"))return "请求过于频繁";
        if(t.Contains("timeout")||t.Contains("timed out"))return "网络超时";
        if(t.Contains("proxy"))return "代理连接失败";
        if(t.Contains("dns"))return "域名解析失败";
        if(t.Contains("sending request")||t.Contains("connect")||t.Contains("network"))return "网络请求失败";
        if(t.Contains("502")||t.Contains("503")||t.Contains("504"))return "服务暂时不可用";
        return "请求失败";
    }
}
class Profile
{
    public string Id {get;set;}="default";
    public string? ReserveId {get;set;}
    public bool NeedsLogin {get;set;}
    public string Name {get;set;}="本机账号";
    public bool Auto {get;set;}=true;
    public Snapshot? Last {get;set;}
    public long Checked {get;set;}
    public string Error {get;set;}="";
    [System.Text.Json.Serialization.JsonIgnore] public string Retry="";
    public static string DesktopHome {get;internal set;}=Environment.GetEnvironmentVariable("CODEX_HOME")??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
    public string Home=>Id=="default"?DesktopHome:
        Path.Combine(Store.Root,"accounts",Guid.ParseExact(Id,"N").ToString("N"));
    [System.Text.Json.Serialization.JsonIgnore] public long Next;
    [System.Text.Json.Serialization.JsonIgnore] public string Busy="";
    [System.Text.Json.Serialization.JsonIgnore] public int Failures;
}
record Attempt(long At,string Result);
record TimerPlan(long At,bool RepeatDaily);
class Store
{
    public static string Root {get;internal set;}=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexQuotaDesk");
    public static string Work=>Path.Combine(Root,"empty");
    public static long Now=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public static string Local(long ts,string format="MM/dd HH:mm")=>ts>0?DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime.ToString(format):"—";
    static string FilePath=>Path.Combine(Root,"state.json");
    public List<Profile> Profiles {get;set;}=[new()];
    public Dictionary<string,Attempt> Attempts {get;set;}=new();
    public List<string> Events {get;set;}=[];
    public bool Paused {get;set;}
    public TimerPlan? Timer {get;set;}
    public bool AdvanceTimer(long now){
        if(Timer is not { } plan||plan.At>now)return false;
        if(!plan.RepeatDaily){Timer=null;return true;}
        var local=DateTimeOffset.FromUnixTimeSeconds(now).LocalDateTime;
        var scheduled=DateTimeOffset.FromUnixTimeSeconds(plan.At).LocalDateTime;
        var next=local.Date.Add(scheduled.TimeOfDay);
        if(next<=local)next=next.AddDays(1);
        Timer=new TimerPlan(new DateTimeOffset(next,TimeZoneInfo.Local.GetUtcOffset(next)).ToUnixTimeSeconds(),true);
        return true;
    }
    public bool TimerPaused(long now)=>Timer is { } plan&&plan.At>now&&plan.At-now<=6*60*60;
    public string TimerSummary(long now){
        if(Timer is not { } plan)return "未设置定时";
        var at=DateTimeOffset.FromUnixTimeSeconds(plan.At).LocalDateTime;
        return plan.RepeatDaily?$"永久 · 每天 {at:HH:mm}（下次 {at:MM/dd HH:mm}）":$"一次 · {at:yyyy/MM/dd HH:mm}";
    }
    public IEnumerable<Profile> Ordered(bool week,bool five){
        if(!week&&!five)return Profiles;
        static double Left(Window? w)=>w==null?-1:100-w.Used;
        double Score(Profile p){
            if(p.NeedsLogin||p.Last==null)return -1;
            var a=Left(p.Last.Week);var b=Left(p.Last.Five);
            return week&&five?Math.Min(a,b):week?a:b;
        }
        // Weekly reset takes precedence when both windows are exhausted.
        long ResetOrder(Profile p){
            if(Score(p)!=0)return 0;
            var reset=p.Last?.Week?.Used>=100?p.Last.Week.Reset:p.Last?.Five?.Reset;
            return reset is >0?reset.Value:long.MaxValue;
        }
        return Profiles.OrderByDescending(Score).ThenBy(ResetOrder)
            .ThenByDescending(p=>week&&five&&Score(p)>=0?Left(p.Last?.Week)+Left(p.Last?.Five):0);
    }
    public DesktopTransfer? Transfer {get;set;}
    public Profile MatchDesktop(Profile old,Snapshot actual){
        if(old.Id!="default"||old.Last==null||old.Last.Key==actual.Key)return old;
        // More than one saved profile may intentionally point at the same
        // identity. Keep every profile and choose one non-default row for the
        // desktop slot instead of throwing or merging the duplicates.
        var match=Profiles.FirstOrDefault(x=>x.Id!="default"&&x.Last?.Key==actual.Key)
            ?? Profiles.FirstOrDefault(x=>x.Last?.Key==actual.Key);
        if(match?.Busy.Length>0)throw new Problem("正在核对当前账号");
        if(match==null){
            var label="客户端 "+actual.Mask;
            var name=label;
            for(int n=2;Profiles.Any(x=>x.Name==name);n++)name=label+" "+n;
            match=new Profile{Name=name,Auto=false};
            Profiles.Add(match);
        }else match.ReserveId=match.Id;
        old.NeedsLogin=old.ReserveId==null;
        old.Id=old.ReserveId??Guid.NewGuid().ToString("N");
        old.ReserveId=null;
        old.Error=old.NeedsLogin?"原账号需重新授权":"正在复核独立登录";
        old.Next=0;
        match.Id="default";match.Last=actual;match.NeedsLogin=false;
        match.Checked=Now;match.Error="";match.Next=0;
        Log(match,"检测到客户端手动换号，已按身份匹配，保留 "+old.Name);
        return match;
    }
    public static Store Load(){
        if(File.Exists(FilePath))return JsonSerializer.Deserialize<Store>(File.ReadAllText(FilePath))??throw new InvalidDataException();
        using var seed=typeof(Store).Assembly.GetManifestResourceStream("profiles.json");
        if(seed==null)return new();
        var db=JsonSerializer.Deserialize<Store>(seed)??throw new InvalidDataException();
        foreach(var a in db.Profiles){
            if(a.Id!="default")a.Id=Guid.NewGuid().ToString("N");
            a.NeedsLogin=a.Id!="default"||!File.Exists(Path.Combine(a.Home,"auth.json"));
            if(a.NeedsLogin)a.Error="请在此电脑授权原账号";
        }
        db.Log(db.Profiles.Single(x=>x.Id=="default"),"已导入账号配置。请按邮箱逐个授权，首次查询后显示实时额度。");
        db.Save();
        return db;
    }
    public void Save(){
        using(var file=new FileStream(FilePath+".tmp",FileMode.Create,FileAccess.Write,FileShare.None)){
            JsonSerializer.Serialize(file,this,new JsonSerializerOptions{IgnoreReadOnlyProperties=true});
            file.Flush(true);
        }
        File.Move(FilePath+".tmp",FilePath,true);
    }
    public void Log(Profile p,string text){
        Events.Insert(0,Local(Now,"MM/dd HH:mm:ss")+"    "+p.Name+"    "+text);
        if(Events.Count>200) Events.RemoveRange(200,Events.Count-200);
    }
    public string Reason(Profile p,long now){
        if(TimerPaused(now))return "定时暂停自动刷新 · "+TimerSummary(now);
        if(p.Error!="")return p.Error;
        if(p.Retry!="")return p.Retry;
        if(p.Last is not Snapshot s)return "等待读取额度";
        if(Paused || !p.Auto)return "仅监控";
        if(now-p.Checked>120 || now<p.Checked)return "等待刷新";
        if(s.Five==null||s.Week==null)return "窗口数据不全，已跳过";
        if(s.Week.Used>=100)return "等待周额度恢复";
        if(s.Five.Used>=100)return "等待 5 小时额度恢复";
        if(s.Limited||s.Allowed==false)return "服务端限制使用";
        if(s.Five.Used>0)return "等待 5 小时额度回满";
        if(s.Allowed!=true)return "服务端未确认可用，已跳过";
        if(Attempts.TryGetValue(s.Key,out var a)&&now<a.At+18000)return "本轮已处理";
        return "";
    }
    public long Schedule(Snapshot s,long now){
        var next=now+120;
        if(Attempts.TryGetValue(s.Key,out var a)&&a.At+18000>now)next=Math.Min(next,a.At+18000);
        foreach(var w in new[]{s.Five,s.Week})
            if(w!=null&&w.Reset>now-3) next=Math.Min(next,w.Reset+4);
        return next;
    }
}

sealed class Codex : IDisposable
{
    readonly Process proc;
    int seq;
    bool initialized;
    public static string? Bundled(){
        using var stream=typeof(Codex).Assembly.GetManifestResourceStream("cli.zip");
        if(stream==null)return null;
        var dir=Path.Combine(Store.Root,"cli-0.177.4-x64");
        var exe=Path.Combine(dir,"codex.exe");
        if(!File.Exists(exe)){
            var temp=dir+"-"+Guid.NewGuid().ToString("N");
            System.IO.Compression.ZipFile.ExtractToDirectory(stream,temp);
            Directory.Move(temp,dir);
        }
        return exe;
    }
    public static ProcessStartInfo StartInfo(Profile p){
        var bin=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OpenAI","Codex","bin");
        var exe=Directory.Exists(bin)?Directory.GetFiles(bin,"codex.exe",SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault():null;
        exe??=Bundled();
        exe??=(Environment.GetEnvironmentVariable("PATH")??"").Split(';').Where(Path.IsPathFullyQualified)
            .Select(dir=>Path.Combine(dir,"codex.exe")).FirstOrDefault(File.Exists);
        if(exe==null) throw new Problem("找不到 codex.exe，请安装或添加到 PATH 后重启助手");
        var info=new ProcessStartInfo(exe){
            UseShellExecute=false,WorkingDirectory=Store.Work
        };
        foreach(var k in info.Environment.Keys.Where(k=>k.StartsWith("CODEX_",StringComparison.OrdinalIgnoreCase)&& k!="CODEX_CA_CERTIFICATE" || k is "OPENAI_API_KEY" or "OPENAI_BASE_URL").ToArray())
            info.Environment.Remove(k);
        info.Environment["CODEX_HOME"]=p.Home;
        if(p.Id!="default"){
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add("cli_auth_credentials_store=\"file\"");
        }
        return info;
    }
    public static async Task Logout(Profile p,CancellationToken ct){
        Directory.CreateDirectory(Store.Work);Directory.CreateDirectory(p.Home);
        var info=StartInfo(p);
        info.CreateNoWindow=true;info.RedirectStandardOutput=true;info.RedirectStandardError=true;
        info.ArgumentList.Add("logout");
        using var process=Process.Start(info)??throw new Problem("无法启动注销操作");
        await process.WaitForExitAsync(ct);
        if(process.ExitCode!=0)throw new Problem("注销失败，请在客户端或终端中完成退出");
    }
    public Codex(Profile p,bool login=false){
        Directory.CreateDirectory(Store.Work);
        Directory.CreateDirectory(p.Home);
        var info=StartInfo(p);
        info.CreateNoWindow=info.RedirectStandardInput=info.RedirectStandardOutput=info.RedirectStandardError=true;
        info.StandardInputEncoding=new UTF8Encoding(false);
        info.StandardOutputEncoding=Encoding.UTF8;
        info.ArgumentList.Add(login?"login":"app-server");
        if(!login)info.ArgumentList.Add("--stdio");
#if DEBUG
        if(Simulation.Active){
            info.FileName=Application.ExecutablePath;
            info.ArgumentList.Clear();info.ArgumentList.Add("--fake");
        }
#endif
        proc=Process.Start(info)??throw new Problem("无法启动 Codex");
        proc.BeginErrorReadLine();
        if(login)proc.BeginOutputReadLine();
    }
    public async Task Login(CancellationToken token){
        await proc.WaitForExitAsync(token);
        if(proc.ExitCode!=0)throw new Problem("登录失败，请在浏览器完成登录后重试");
    }
    async Task Send(object message,CancellationToken ct){
        await proc.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(),ct);
        await proc.StandardInput.FlushAsync(ct);
    }
    async Task<JsonNode> Receive(CancellationToken ct){
        while(true){
            var line=await proc.StandardOutput.ReadLineAsync(ct)??throw new Problem("Codex 已断开，请检查版本或登录");
            var msg=JsonNode.Parse(line);
            if(msg==null)continue;
            if(msg["method"]!=null&&msg["id"]!=null){
                await Send(new{id=msg["id"],error=new{code=-32601,message="Unsupported"}},ct);
                continue;
            }
            return msg;
        }
    }
    async Task<JsonNode> Call(string method,object args,CancellationToken ct){
        var id=++seq;
        await Send(new{id,method,@params=args},ct);
        while(true){
            var msg=await Receive(ct);
            if(msg["id"]?.ToString()!=id.ToString())continue;
            if(msg["result"] is JsonNode r)return r;
            throw new RpcIssue(method,msg["error"]?["code"]?.GetValue<int>()??0,msg["error"]?["message"]?.ToString()??"");
        }
    }
    async Task Initialize(Profile p,CancellationToken ct){
        if(initialized)return;
        var init=await Call("initialize",new{clientInfo=new{name="quota_desk",title="Quota Desk",version="1.2.2"},capabilities=new{experimentalApi=true}},ct);
        if(!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(p.Home)),Path.TrimEndingDirectorySeparator(init["codexHome"]?.ToString()??""),StringComparison.OrdinalIgnoreCase))
            throw new Problem("账号目录不匹配，已停止");
        await Send(new{method="initialized",@params=new{}},ct);
        initialized=true;
    }
    async Task<JsonNode?> Active(CancellationToken ct,bool single){
        var list=await Call("accountSession/list",new{refreshWorkspaceMetadata=false},ct);
        if(list["sessions"] is not JsonArray sessions||sessions.Count==0)return null;
        if(single&&sessions.Count!=1)throw new Problem("目录包含多个登录，已停止交换。");
        return sessions.SingleOrDefault(x=>x?["isActive"]?.GetValue<bool>()==true);
    }
    public async Task<LoginIdentity> Identity(Profile p,CancellationToken ct){
        await Initialize(p,ct);
        JsonNode? active=null;
        try{active=await Active(ct,false);}catch(RpcIssue){}
        JsonNode? account=null;
        var email=active?["email"]?.ToString()?.Trim().ToLowerInvariant()??"";
        var workspace=active?["selectedWorkspaceAccountId"]?.ToString()??"";
        if(string.IsNullOrWhiteSpace(email)||string.IsNullOrWhiteSpace(workspace)){
            account=(await Call("account/read",new{refreshToken=false},ct))["account"];
            if(account?["type"]?.ToString()!="chatgpt")throw new Problem("请先登录 ChatGPT 账号");
            email=account["email"]?.ToString()?.Trim().ToLowerInvariant()??"";
            workspace=account["accountId"]?.ToString()??account["id"]?.ToString()??"";
        }
        if(string.IsNullOrWhiteSpace(email)||string.IsNullOrWhiteSpace(workspace))
            throw new Problem("无法确认账号身份");
        var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(workspace+"|"+email)));
        var at=email.IndexOf('@');
        var mask=at>0?email[..Math.Min(2,at)]+"•••"+email[at..]:"ChatGPT";
        return new LoginIdentity(key,mask,account?["planType"]?.ToString()??p.Last?.Plan??"");
    }
    public async Task<Snapshot> Inspect(Profile p,CancellationToken ct){
        await Initialize(p,ct);
        JsonNode? active=null;
        try{active=await Active(ct,false);}catch(RpcIssue){}
        var email=active?["email"]?.ToString();
        var workspace=active?["selectedWorkspaceAccountId"]?.ToString();
        JsonNode? account=null;
        if(string.IsNullOrWhiteSpace(email)||string.IsNullOrWhiteSpace(workspace)){
            account=(await Call("account/read",new{refreshToken=false},ct))["account"];
            if(account?["type"]?.ToString()!="chatgpt")throw new Problem("请先登录 ChatGPT 账号");
        }
        var data=await Call("account/rateLimits/read",new{excludeResetCreditDetails=true},ct);
        var id=data["accountId"]?.ToString();
        if(string.IsNullOrWhiteSpace(id)||(!string.IsNullOrEmpty(workspace)&&workspace!=id))
            throw new Problem("登录与额度身份未同步，等待复查");
        account??=new JsonObject{["type"]="chatgpt",["email"]=email,["planType"]=data["rateLimits"]?["planType"]?.ToString()??p.Last?.Plan};
        return Snapshot.Parse(account,data);
    }
    public async Task VerifyLogin(Profile p,CancellationToken ct){
        await Initialize(p,ct);
        var active=await Active(ct,true);
        var email=active?["email"]?.ToString().Trim().ToLowerInvariant();
        var id=active?["selectedWorkspaceAccountId"]?.ToString();
        if(string.IsNullOrEmpty(email)||string.IsNullOrEmpty(id)||p.Last==null||
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id+"|"+email)))!=p.Last.Key)
            throw new Problem("账号身份未确认，请刷新或重新授权。");
    }
    public async Task<string> Prepare(CancellationToken ct){
        var thread=await Call("thread/start",new{cwd=Store.Work,ephemeral=true,modelProvider="openai",
            approvalPolicy="never",sandbox="read-only",baseInstructions="Respond with exactly ok. Never use any tools.",
            config=new{web_search="disabled",project_doc_max_bytes=0}},ct);
        return thread["thread"]?["id"]?.ToString()??throw new Problem("无法创建临时会话");
    }
    public async Task<string> Ping(string threadId,CancellationToken ct){
        var reply=await Call("turn/start",new{threadId,input=new[]{new{type="text",text="Reply only with ok. Do not use tools.",text_elements=Array.Empty<object>()}},approvalPolicy="never",serviceTierForTurn="default"},ct);
        var turnId=reply["turn"]?["id"]?.ToString();
        string answer="";
        while(true){
            var message=await Receive(ct);
            var param=message["params"];
            if(param?["threadId"]?.ToString()!=threadId)continue;
            if(message["method"]?.ToString()=="item/completed"&&param["item"]?["type"]?.ToString()=="agentMessage")
                answer=param["item"]?["text"]?.ToString()??"";
            if(message["method"]?.ToString()=="turn/completed"&&param["turn"]?["id"]?.ToString()==turnId){
                if(param["turn"]?["status"]?.ToString()!="completed")return "请求未完成，本轮不重发";
                return answer.Trim().Equals("ok",StringComparison.OrdinalIgnoreCase)?"已收到 ok":"已完成，回复与 ok 不同";
            }
        }
    }
    public void Dispose(){
        try{proc.StandardInput.Close();}catch{}
        try{if(!proc.WaitForExit(400))proc.Kill(true);}catch{}
        proc.Dispose();
    }
}
