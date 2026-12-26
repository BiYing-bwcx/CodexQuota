namespace CodexQuota;
static class Program
{
    [STAThread]
    static int Main(string[] args){
        ApplicationConfiguration.Initialize();
        if(args.Length==1&&args[0]=="--check-icons"){
            try{Desk.CheckIcons();return 0;}catch(Exception e){File.WriteAllText("icon-error.txt",e.ToString());return 1;}
        }
        if(args.Length==1&&args[0]=="--test-package"){
            var folder=Directory.CreateTempSubdirectory("QuotaClean-");
            try{
                Store.Root=folder.FullName;
                Profile.DesktopHome=Path.Combine(Store.Root,"isolated");
                var seed=Store.Load();
                if(seed.Profiles.Count==0||seed.Profiles.Any(p=>!p.NeedsLogin||p.Last==null||p.Last.Five!=null)||
                    seed.Profiles.Select(p=>p.Last?.Key).Distinct().Count()!=seed.Profiles.Count||seed.Profiles.Count(p=>p.Id=="default")!=1)return 4;
                if(!Store.Load().Profiles.Select(p=>p.Id).SequenceEqual(seed.Profiles.Select(p=>p.Id)))return 5;
                using var window=new Desk(seed,false,true);
                window.CreateControl();
                var path=Codex.Bundled()??throw new InvalidDataException();
                using var cli=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path,"--version"){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Store.Root});
                return cli!=null&&cli.WaitForExit(15000)&&cli.ExitCode==0?0:6;
            }finally{folder.Delete(true);}
        }
        if(args.Length==1&&args[0]=="--repair-tray"){
            if(ClientControl.Present())return 0;
            if(ClientControl.Repair()==0)return 2;
            Thread.Sleep(2500);
            return ClientControl.Present()?10:3;
        }
#if DEBUG
        if(args.Length==1&&args[0]=="--idle-terminal"){Thread.Sleep(30000);return 0;}
        if(args.Length==2&&args[0]=="--observe"){
            using var scan=Terminals.Scan();
            File.WriteAllText(args[1],$"Desktop processes={scan.Apps.Count}, CLI and services={scan.Cli.Count}");
            return 0;
        }
        if(args.Length==1&&args[0]=="--fake")return Simulation.Server();
        if(args.Length==2&&args[0]=="--simulate")return Simulation.Run(args[1]);
#endif
        if(args.Length>=2&&args[0]=="--check")return Checks.Run(args[1],args.Contains("--live")).GetAwaiter().GetResult();
        if(args.Length==2&&args[0]=="--preview"){
            var db=new Store();
            var n=Store.Now;
            db.Profiles.Add(new(){Id=Guid.NewGuid().ToString("N"),Name="备用账号"});
            db.Profiles[0].Last=new("one","ab•••@example.net","plus",new(36,n+12843),new(25,n+509321),true,false);
            db.Profiles[1].Last=new("two","cd•••@example.net","plus",new(100,n+3372),new(93,n+80254),false,true);
            db.Profiles.Add(new(){Id=Guid.NewGuid().ToString("N"),Name="备用账号 2",Last=new("three","ef•••@example.net","plus",new(70,n+3780),new(81,n+123452),true,false)});
            db.Profiles.Add(new(){Id=Guid.NewGuid().ToString("N"),Name="备用账号 3",Last=new("four","gh•••@example.net","plus",new(100,n+900),new(100,n+110000),false,true)});
            foreach(var p in db.Profiles){p.Checked=n;db.Log(p,"已识别 "+p.Last!.Mask);}
            using var window=new Desk(db,false,true);
            window.Show();Application.DoEvents();
            using var image=new Bitmap(window.Width,window.Height);
            window.DrawToBitmap(image,window.Bounds with {X=0,Y=0});
            image.Save(args[1],System.Drawing.Imaging.ImageFormat.Png);
            return 0;
        }
        using var singleton=new Mutex(true,@"Local\CodexQuotaDesk.v1",out var first);
        using var show=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\CodexQuotaDesk.show.v1");
        if(!first){show.Set();return 0;}
        try{
            Directory.CreateDirectory(Store.Root);
            Desk.RefreshPinnedIcon();
            using var window=new Desk(Store.Load(),args.Contains("--tray"));
            using var activation=new System.Windows.Forms.Timer{Interval=400};
            activation.Tick+=(_,_)=>{if(show.WaitOne(0))window.Reveal();};
            activation.Start();
            Application.Run(window);
            return 0;
        }
        catch(Exception e){
            MessageBox.Show("启动失败，未重置账号记录。\n"+Engine.Explain(e)+"\n"+Store.Root,"Codex 额度助手");
            return 1;
        }
    }
}
