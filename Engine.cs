namespace CodexQuota;

class Engine(Store db, Action changed, Action<string> notice)
{
    readonly CancellationTokenSource stop=new();
    public void Stop()=>stop.Cancel();
    public bool SavingFailed {get;private set;}
    public bool Switching {get;set;}
    public void ResumeMonitoring(){
        if(db.Transfer!=null)return;
        foreach(var profile in db.Profiles)profile.Next=0;
        Save();
        Tick();
    }
    public bool Save(){
        try{db.Save();SavingFailed=false;return true;}
        catch{SavingFailed=true;return false;}
    }
    public void Tick(){
        if(stop.IsCancellationRequested||Switching||db.Transfer!=null)return;
        var now=Store.Now;
        if(db.AdvanceTimer(now)){
            Save();
            notice("定时已到，恢复自动刷新");
        }
        if(db.TimerPaused(now))return;
        // Never launch a burst of app servers on refresh or wake.
        if(db.Profiles.Any(p=>p.Busy!=""&&p.Busy!="正在等待 ok…"))return;
        foreach(var p in db.Profiles.Where(p=>!p.NeedsLogin&&p.Busy==""&&p.Next<=now).OrderBy(p=>p.Next).Take(1).ToArray())
            _=Check(p);
    }
    public static string Explain(Exception ex)=>ex switch{
        OperationCanceledException=>"连接超时",
        Problem or RpcIssue=>ex.Message,
        _=>"操作失败 · "+ex.GetType().Name
    };
    public async Task Login(Profile p){
        p.Busy="请在浏览器中登录…";p.Retry="";changed();
        try{
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            limit.CancelAfter(TimeSpan.FromMinutes(5));
            using var client=new Codex(p,true);
            await client.Login(limit.Token);
            p.NeedsLogin=false;
            p.Error="正在核对授权身份";
            db.Log(p,"登录完成，正在核对身份");
            p.Next=0;
        }
        catch(Exception ex){
            p.Error=Explain(ex);
            db.Log(p,p.Error);
            p.Next=Store.Now+300;
            notice(p.Name+" · "+p.Error);
        }
        finally{p.Busy="";Save();changed();}
        Tick();
    }
    async Task Check(Profile p){
        if(db.TimerPaused(Store.Now))return;
        p.Busy="正在刷新…";changed();
        string? sentKey=null;
        try{
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(35000);
            using var client=new Codex(p);
            // Read the active identity before the quota endpoint. A desktop account
            // can change while rateLimits/read is temporarily unavailable.
            var identity=await client.Identity(p,timeout.Token);
            if(db.TimerPaused(Store.Now))return;
            if(p.Last!=null&&p.Last.Key!=identity.Key){
                if(p.Id=="default"){
                    if(Switching||db.Profiles.Any(x=>x.Last?.Key==identity.Key&&x.Busy!="")){
                        p.Error="正在核对当前账号";p.Next=Store.Now+3;return;
                    }
                    db.MatchDesktop(p,p.Last with {Key=identity.Key,Mask=identity.Mask,Plan=identity.Plan});
                    return;
                }
                p.NeedsLogin=true;
                throw new Problem("登录与原账号不符，请重新授权原账号");
            }
            var s=await client.Inspect(p,timeout.Token);
            if(db.TimerPaused(Store.Now))return;
            var previous=p.Last;
            var now=Store.Now;
            if(previous!=null&&previous.Key!=s.Key){
                if(p.Id=="default"){
                    if(Switching||db.Profiles.Any(x=>x.Last?.Key==s.Key&&x.Busy!="")){
                        p.Error="正在核对当前账号";p.Next=now+3;return;
                    }
                    db.MatchDesktop(p,s);
                    return;
                }
                p.NeedsLogin=true;
                throw new Problem("登录与原账号不符，请重新授权原账号");
            }
            if(previous?.Key!=s.Key)db.Log(p,"已识别 "+s.Mask+" · "+s.Plan);
            else if(previous.Five?.Used>0&&s.Five?.Used==0)db.Log(p,"5 小时额度已回满");
            else if(previous.Week?.Used>=100&&s.Week?.Used<100)db.Log(p,"周额度已恢复");
            if(p.Failures>0||p.Retry!="")db.Log(p,"刷新恢复正常");
            p.Last=s;p.Checked=now;p.Failures=0;p.Error="";p.Retry="";p.Next=db.Schedule(s,now);
            if(!Save()||Switching||db.Reason(p,now)!="")return;
            p.Busy="正在准备临时会话…";changed();
            var thread=await client.Prepare(timeout.Token);
            now=Store.Now;
            if(db.TimerPaused(now)||db.Reason(p,now)!=""||stop.IsCancellationRequested||Switching)return;
            // Reserve before any model request, including concurrent profiles of the same account.
            db.Attempts[s.Key]=new(now,"已提交，结果待确认");
            db.Log(p,"额度已满，发送一次 ok 请求");
            if(!Save()){
                db.Attempts.Remove(s.Key);db.Events.RemoveAt(0);return;
            }
            sentKey=s.Key;
            p.Busy="正在等待 ok…";changed();
            timeout.CancelAfter(90000);
            var result=await client.Ping(thread,timeout.Token);
            db.Attempts[s.Key]=new(now,result);
            db.Log(p,result);
            p.Next=Store.Now+15;
            notice(p.Name+" · "+result);
        }catch(Exception ex){
            var error=Explain(ex);
            if(sentKey!=null){
                error+="，本轮不重发";
                db.Attempts[sentKey]=db.Attempts[sentKey] with {Result=error};
                notice(p.Name+" · "+error);
            }
            RecordFailure(p,error,sentKey==null&&p.Busy=="正在刷新…");
        }
        finally{
            p.Busy="";
            Save();
            changed();
        }
    }
    internal void RecordFailure(Profile p,string error,bool reading){
        var failures=++p.Failures;
        var temporary=reading&&!p.NeedsLogin&&!error.Contains("请先登录")&&!error.Contains("被拒绝");
        var delay=error.Contains("过于频繁")?120:failures switch{1=>6,2=>18,3=>45,4=>90,_=>180};
        p.Next=Store.Now+delay;
        if(failures<=3||p.Error!=error)db.Log(p,$"{error} · 第 {failures} 次失败，{delay} 秒后重试");
        if(temporary&&failures<3){
            p.Retry=error+"，将重试";p.Error="";
        }else{
            p.Retry="";p.Error=error;
        }
    }
}
