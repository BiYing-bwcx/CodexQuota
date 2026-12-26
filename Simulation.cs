#if DEBUG
using System.Text.Json;
using System.Text.Json.Nodes;
namespace CodexQuota;
static class Simulation
{
    public static bool Active;
    public static int Server(){
        var home=Environment.GetEnvironmentVariable("CODEX_HOME")!;
        if(!File.Exists(Path.Combine(home,"fake-id")))return 1;
        var key=File.ReadAllText(Path.Combine(home,"fake-id"));
        void Write(object data){Console.WriteLine(JsonSerializer.Serialize(data));Console.Out.Flush();}
        void Expect(bool ok){if(!ok)throw new InvalidDataException();}
        while(Console.ReadLine() is string line){
            var m=JsonNode.Parse(line)!;
            var id=m["id"]?.GetValue<int>();
            var args=m["params"];
            var threadId="thread-"+key;
            var turn=new{id="turn-"+key,status="completed"};
            switch(m["method"]?.ToString()){
                case "initialize":Write(new{id,result=new{codexHome=home}});break;
                case "initialized":break;
                case "accountSession/list":
                    Write(new{id,result=new{sessions=new[]{new{isActive=true,email=key+"@test.invalid",selectedWorkspaceAccountId=key}}}});break;
                case "account/read":Write(new{id,result=new{account=new{type="chatgpt",email=key+"@test.invalid",planType="plus"}}});break;
                case "account/rateLimits/read":
                    Expect(args?["excludeResetCreditDetails"]?.GetValue<bool>()==true);
                    Write(new{id,result=new{accountId=key,ordinaryUsageAllowed=true,rateLimits=new{
                        limitId="codex", primary=new{windowDurationMins=300,usedPercent=0,resetsAt=Store.Now+18000},
                        secondary=new{windowDurationMins=10080,usedPercent=key=="blocked"?100:25,resetsAt=Store.Now+123456}}}});
                    break;
                case "thread/start":
                    Expect(args?["ephemeral"]?.GetValue<bool>()==true&&args["sandbox"]?.ToString()=="read-only");
                    Write(new{id,result=new{thread=new{id=threadId}}});break;
                case "turn/start":
                    Expect(args?["threadId"]?.ToString()==threadId&&args["input"]?[0]?["text"]?.ToString()?.Contains("ok")==true);
                    File.AppendAllText(Path.Combine(home,"requests"),"x");
                    Write(new{id,result=new{turn}});
                    Write(new{method="item/completed",@params=new{threadId,item=new{type="agentMessage",text="ok"}}});
                    Write(new{method="turn/completed",@params=new{threadId,turn}});
                    break;
                default:return 2;
            }
        }
        return 0;
    }
    static async Task Test(){
        Desk.TestRows();
        var db=new Store();db.Profiles.Clear();
        foreach(var key in new[]{"a","b","a","blocked"}){
            var p=new Profile{Id=Guid.NewGuid().ToString("N"),Name=key};
            Directory.CreateDirectory(p.Home);
            File.WriteAllText(Path.Combine(p.Home,"fake-id"),key);
            db.Profiles.Add(p);
        }
        for(int i=0;i<2;i++){
            var engine=new Engine(db,()=>{},_=>{});
            var end=Store.Now+18;
            do{
                engine.Tick();await Task.Delay(80);
                if(Store.Now>end)throw new TimeoutException();
            }while(db.Profiles.Any(p=>p.Busy!=""||p.Checked==0));
            db=Store.Load();
            if(db.Attempts.Count!=2||db.Attempts.Values.Any(a=>a.Result!="已收到 ok")||db.Profiles.Any(p=>p.Error!=""))
                throw new Exception(string.Join("\n",db.Events));
            foreach(var group in db.Profiles.GroupBy(p=>p.Name)){
                int count=group.Select(p=>Path.Combine(p.Home,"requests")).Where(File.Exists).Sum(f=>File.ReadAllText(f).Length);
                if(count!=(group.Key=="blocked"?0:1))throw new Exception("unexpected request count for "+group.Key);
            }
        }
        await VerifyTerminals(db);
        VerifyDesktop();
    }
    static async Task VerifyTerminals(Store db){
        var launched=new List<(Profile Profile,string Path,System.Diagnostics.Process Process)>();
        System.Diagnostics.Process Start(Profile p,string path){
            var proc=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath){
                Arguments="--idle-terminal",UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=path
            })!;
            launched.Add((p,path,proc));
            return proc;
        }
        using var manager=new Terminals(Start);
        var profile=db.Profiles[0];
        var dir=profile.Home;
        var unrelated=Start(profile,dir);
        try{
            var engine=new Engine(db,()=>{},_=>{}){Switching=true};
            foreach(var p in db.Profiles){p.Next=Store.Now+200;p.Checked=0;}
            engine.Tick();
            manager.Open(profile,dir);
            manager.Open(profile,dir);
            if(manager.Count!=2||!manager.Owns(profile))throw new Exception("ownership");
            var managed=launched[^1].Process;
            using var watch=System.Diagnostics.Process.GetProcessById(managed.Id);
            _=watch.Handle;
            try{await manager.CloseForSwitch(new CancellationToken(true));throw new Exception("cancel");}
            catch(OperationCanceledException){}
            if(watch.HasExited)throw new Exception("canceled switch closed terminal");
            await manager.CloseForSwitch(CancellationToken.None);
            if(!watch.HasExited||unrelated.HasExited||manager.Count!=0)throw new Exception("wrong terminal closed");
            var next=db.Profiles[1];
            int launches=0,checks=0;
            await Desktop.EnsureWindow(()=>++checks>=3,()=>false,()=>launches++,CancellationToken.None);
            await Desktop.EnsureWindow(()=>true,()=>true,()=>launches++,CancellationToken.None);
            checks=0;
            await Desktop.EnsureWindow(()=>++checks>=2,()=>true,()=>launches++,CancellationToken.None);
            if(launches!=1||launched.Count!=3||manager.Count!=0)
                throw new Exception("expected one desktop window, no interactive CLI");
            int scans=0;
            Terminals.Inventory FakeScan(){
                var batch=new Terminals.Inventory();
                if(++scans is 1 or 3){
                    batch.Apps.Add(Start(profile,dir));batch.Cli.Add(Start(next,dir));
                }
                return batch;
            }
            await Terminals.Drain(FakeScan,CancellationToken.None);
            if(scans!=6||unrelated.HasExited||manager.Count!=0)throw new Exception("rescan after respawn");
            if(db.Profiles.Any(p=>p.Checked!=0||p.Busy!=""))throw new Exception("poll during switch");
            engine.Switching=false;
            engine.ResumeMonitoring();
            var end=Store.Now+18;
            while(db.Profiles.Any(p=>p.Checked==0||p.Busy!="")){
                if(Store.Now>end)throw new Exception("refresh failed");
                engine.Tick();await Task.Delay(80);
            }
            if(db.Profiles.Any(p=>p.Error!="")||db.Attempts.Count!=2)throw new Exception("bad monitoring result");
        }finally{
            foreach(var item in launched){
                try{if(!item.Process.HasExited){item.Process.Kill();item.Process.WaitForExit(2000);}}catch(InvalidOperationException){}
                item.Process.Dispose();
            }
        }
    }
    static void VerifyDesktop(){
        // Test a clean transfer and recovery after every possible rename.
        for(int interrupted=0;interrupted<=3;interrupted++){
            Profile.DesktopHome=Directory.CreateDirectory(Path.Combine(Store.Root,"demo-"+interrupted)).FullName;
            var db=new Store();
            var original=db.Profiles[0];
            var extra=new Profile{Id=Guid.NewGuid().ToString("N"),Name="extra",Auto=false};
            db.Profiles.Add(extra);
            Directory.CreateDirectory(extra.Home);
            original.Last=new("first","a","plus",null,null,true,false);
            extra.Last=original.Last with{Key="second"};
            var a=Path.Combine(original.Home,"auth.json");
            var b=Path.Combine(extra.Home,"auth.json");
            var park=Path.Combine(extra.Home,"auth.quota-switch.tmp");
            File.WriteAllText(a,"demo-A");File.WriteAllText(b,"demo-B");
            DesktopTransfer.Begin(db,original,extra);
            if(interrupted>0)File.Move(b,park);
            if(interrupted>1)File.Move(a,b);
            if(interrupted>2)File.Move(park,a);
            db=Store.Load();
            db.Transfer!.Complete(db);
            db=Store.Load();
            if(db.Transfer!=null||db.Profiles[1].Id!="default"||db.Profiles[1].Auto||File.ReadAllText(a)!="demo-B"||
                File.ReadAllText(b)!="demo-A"||File.Exists(park))throw new Exception("transfer recovery");
            DesktopTransfer.Begin(db,db.Profiles[1],db.Profiles[0]);
            db.Transfer!.Complete(db);
            if(File.ReadAllText(a)!="demo-A"||File.ReadAllText(b)!="demo-B"||db.Profiles[0].Id!="default")
                throw new Exception("reverse transfer");
            DesktopTransfer.Begin(db,db.Profiles[0],db.Profiles[1]);
            File.Move(b,b+".old");
            File.WriteAllText(b,"unknown");
            try{db.Transfer!.Complete(db);throw new Exception("foreign file accepted");}catch(Problem){}
            if(File.ReadAllText(b)!="unknown"||File.ReadAllText(a)!="demo-A")throw new Exception("foreign file overwritten");
        }
    }
    public static int Run(string output){
        Active=true;
        var dir=Directory.CreateTempSubdirectory("quota-sim-");
        Store.Root=dir.FullName;
        int result=1;
        using var t=new System.Windows.Forms.Timer{Interval=20};
        t.Tick+=async(_,_)=>{
            t.Stop();
            try{
                await Test();
                File.WriteAllText(output,"PASS: separate replies, duplicate, exhausted week, restart. Desktop: 4 recovery points, reverse, file collision guard, four profile display and scrolling, one desktop launch, no interactive CLI, delayed window, drain respawns, preserve unrelated process, resume monitoring.");
                result=0;
            }catch(Exception e){File.WriteAllText(output,e.ToString());}
            finally{Application.ExitThread();}
        };
        t.Start();Application.Run();
        dir.Delete(true);
        return result;
    }
}
#endif
