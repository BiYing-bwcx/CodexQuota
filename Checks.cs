using System.Text.Json;
using System.Text.Json.Nodes;
namespace CodexQuota;
static class Checks
{
    public static async Task<int> Run(string path,bool live){
        var lines=new List<string>();
        void Verify(bool yes,string test){
            if(!yes)throw new Problem(test);
            lines.Add("PASS "+test);
        }
        try{
            long now=Store.Now;
            var db=new Store();var p=db.Profiles[0];
            var sample=Snapshot.Parse(JsonNode.Parse("""{"type":"chatgpt","email":"demo@example.org","planType":"plus"}"""),
            JsonNode.Parse("""{"accountId":"demo","ordinaryUsageAllowed":true,"rateLimitsByLimitId":{"codex":{"secondary":{"usedPercent":0,"windowDurationMins":300,"resetsAt":0},"primary":{"usedPercent":12,"windowDurationMins":10080,"resetsAt":0}}}}""")!);
            p.Last=sample;p.Checked=now;
            bool Ready()=>db.Reason(p,now)=="";
            Verify(Ready()&&p.Last.Week?.Used==12,"reversed windows and fresh quota");
            p.Last=sample with {Week=new(100,now+50000)};
            Verify(!Ready(),"weekly exhaustion");
            p.Last=sample with {Five=new(100,now-1)};
            Verify(!Ready(),"expired local timer cannot enable usage");
            p.Last=sample with {Five=new(1,now+20)};
            Verify(!Ready()&&db.Schedule(p.Last,now)==now+24,"partially used quota and reset wakeup");
            p.Last=sample with {Allowed=null};Verify(!Ready(),"unknown permission");
            p.Last=sample with {Allowed=false};Verify(!Ready(),"denied by server");
            p.Last=sample with {Limited=true};Verify(!Ready(),"backend limit");
            p.Last=sample with {Week=null};Verify(!Ready(),"missing window");
            p.Last=sample;db.Paused=true;Verify(!Ready(),"global pause");db.Paused=false;
            p.Auto=false;Verify(!Ready(),"per account pause");p.Auto=true;
            p.Checked=now-7200;Verify(!Ready(),"sleep requires fresh read");p.Checked=now;
            db.Attempts[sample.Key]=new(now-90,"ok");
            db=JsonSerializer.Deserialize<Store>(JsonSerializer.Serialize(db,new JsonSerializerOptions{IgnoreReadOnlyProperties=true}))!;
            p=db.Profiles[0];
            Verify(!Ready(),"deduplicated after state reload");
            var other=new Profile{Id=Guid.NewGuid().ToString("N"),Last=sample,Checked=now};
            Verify(db.Reason(other,now)!=""&&other.Home!=p.Home,"duplicate login across distinct homes");
            other.Last=sample with{Key="other"};
            Verify(db.Reason(other,now)=="","independent account");
            now+=18000;p.Checked=now;Verify(Ready(),"next full window");
            var original=new Profile{Last=sample,Name="A"};
            var known=new Profile{Id=Guid.NewGuid().ToString("N"),Last=sample with{Key="B"},Name="B",Auto=false};
            var storage=known.Id;
            var manual=new Store{Profiles=[original,known]};
            Verify(manual.MatchDesktop(original,known.Last)==known&&known.Id=="default"&&original.NeedsLogin&&original.Last==sample&&!known.Auto&&manual.Profiles.Count==2,"manual switch to saved account preserves original identity");
            var unknown=manual.MatchDesktop(known,sample with{Key="C"});
            Verify(unknown.Id=="default"&&!unknown.Auto&&known.Id==storage&&manual.Profiles.Count==3,"unknown account separate, reserve restored");
            Verify(manual.MatchDesktop(unknown,sample)==original&&!original.NeedsLogin&&original.Auto&&manual.Profiles.Count(x=>x.Id=="default")==1,"manual return restores identity");
            var duplicateA=new Profile{Id=Guid.NewGuid().ToString("N"),Last=sample with{Key="D"},Name="20270123"};
            var duplicateB=new Profile{Id=Guid.NewGuid().ToString("N"),Last=sample with{Key="D"},Name="20270123_temp"};
            var duplicateStore=new Store{Profiles=[new Profile{Last=sample,Name="current"},duplicateA,duplicateB]};
            var switched=duplicateStore.MatchDesktop(duplicateStore.Profiles[0],sample with{Key="D"});
            Verify(switched.Id=="default"&&duplicateStore.Profiles.Count==3&&duplicateStore.Profiles.Count(x=>x.Last?.Key=="D")==2,"intentional duplicate identities stay separate");
            Profile Item(string label,int week,int five,long wr,long fr)=>new(){
                Name=label,Last=sample with{Week=new(100-week,now+wr),Five=new(100-five,now+fr)},Checked=now
            };
            var sorted=new Store{Profiles=[
                Item("F",50,0,108,55), Item("W",0,99,45,1), Item("Z",0,0,21,90),
                Item("A",85,10,500,200), Item("B",65,60,400,300),Item("C",45,95,500,200),
                Item("Y",0,0,67,2),Item("G",20,0,800,35),new Profile{Name="?"}
            ]};
            string Order(bool w,bool f)=>string.Concat(sorted.Ordered(w,f).Select(x=>x.Name));
            Verify(Order(true,true)=="BCAZGWFY?","dual: available first, zero uses weekly if both empty");
            Verify(Order(true,false)=="ABFCGZWY?","weekly only, zero ordered by weekly reset");
            Verify(Order(false,true)=="WCBAZGFY?","5h only, zero ordered by reset with double-zero exception");
            Verify(Order(false,false)=="FWZABCYG?","disabled preserves original order");
            var zeros=new Store{Profiles=[Item("L",80,0,500,100),Item("E",12,0,200,10)]};
            Verify(zeros.Ordered(true,true).First().Name=="E","all five exhausted, earliest reset first");
            zeros.Profiles=[Item("L",0,88,500,20),Item("E",0,4,200,10)];
            Verify(zeros.Ordered(true,true).First().Name=="E","all week exhausted, earliest weekly first");
            var timerStore=new Store{Timer=new TimerPlan(now+5*60*60,false)};
            Verify(timerStore.TimerPaused(now),"timer pauses inside six-hour window");
            Verify(!timerStore.TimerPaused(now+5*60*60),"timer resumes at one-shot time");
            Verify(timerStore.AdvanceTimer(now+5*60*60)&&timerStore.Timer==null,"one-shot timer clears at trigger");
            timerStore.Timer=new TimerPlan(now-1,true);
            Verify(timerStore.AdvanceTimer(now)&&timerStore.Timer is {At:>0,RepeatDaily:true}&&timerStore.Timer.At>now,"daily timer advances to next day");
            var failing=sorted.Profiles[3];
            var engine=new Engine(sorted,()=>{},_=>{});
            engine.RecordFailure(failing,"timeout",true);
            Verify(failing.Retry!=""&&failing.Error==""&&failing.Last!=null&&sorted.Reason(failing,now)!="","first transient preserves cache, blocks requests");
            engine.RecordFailure(failing,"timeout",true);engine.RecordFailure(failing,"timeout",true);
            Verify(failing.Error!=""&&failing.Retry=="","third consecutive failure surfaces");
            Verify(RpcIssue.Describe("401 unauthorized token example")=="登录失效，请重新授权","map errors without logging secrets");
            if(live){
                using var timer=new CancellationTokenSource(80000);
                using var client=new Codex(p);
                var s=await client.Inspect(p,timer.Token);
                lines.Add($"Live 5h={s.Five} week={s.Week} allowed={s.Allowed}");
                Verify(s.Five!=null&&s.Week!=null,"live limits");
                Verify((await client.Prepare(timer.Token)).Length>0,"ephemeral thread only, no turn");
                var registered=Store.Load().Profiles.Where(x=>x.Last!=null&&!x.NeedsLogin).ToList();
                foreach(var saved in registered){
                    await Desktop.Verify(saved,timer.Token);
                    using var poll=new Codex(saved);
                    var reading=await poll.Inspect(saved,timer.Token);
                    Verify(reading.Key==saved.Last!.Key&&reading.Week!=null&&reading.Five!=null,"verified identity and read both windows");
                }
                lines.Add($"PASS verified {registered.Count} saved profiles without changing logins");
                var temp=new Profile{Id=Guid.NewGuid().ToString("N")};
                try{
                    using var isolated=new Codex(temp);
                    try{await isolated.Inspect(temp,timer.Token);throw new Problem("isolation failed");}
                    catch(Problem ex)when(ex.Message=="请先登录 ChatGPT 账号"){lines.Add("PASS separate home is signed out");}
                }finally{
                    var dir=Path.GetFullPath(temp.Home);
                    if(Directory.Exists(dir)&&Path.GetDirectoryName(dir)==Path.Combine(Store.Root,"accounts")&&Path.GetFileName(dir)==temp.Id)Directory.Delete(dir,true);
                }
            }
            File.WriteAllLines(path,lines);return 0;
        }catch(Exception ex){
            lines.Add("FAIL "+Engine.Explain(ex));File.WriteAllLines(path,lines);return 1;
        }
    }
}
