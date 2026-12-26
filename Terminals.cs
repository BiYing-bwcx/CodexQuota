using System.Diagnostics;
using System.ComponentModel;

namespace CodexQuota;

// Track actual process handles. Names alone cannot distinguish the desktop backend,
// interactive terminals, editor integrations and jobs belonging to other projects.
sealed class Terminals : IDisposable
{
    record LaunchSpec(Profile Account,string Directory);
    readonly Dictionary<Process,LaunchSpec> opened=new();
    LaunchSpec? previous;
    readonly Func<Profile,string,Process> launch;
    public Terminals(Func<Profile,string,Process>? start=null)=>launch=start??Start;
    static Process Start(Profile p,string directory){
        var info=Codex.StartInfo(p);
        info.WorkingDirectory=directory;
        info.ArgumentList.Add("--no-daemon");
        return Process.Start(info)??throw new Problem("无法打开终端");
    }
    public void Open(Profile p,string directory){
        Prune();
        var proc=launch(p,directory);
        opened.Add(proc,new(p,directory));
    }
    void Prune(){
        foreach(var proc in opened.Keys.Where(x=>x.HasExited).ToArray()){
            opened.Remove(proc);proc.Dispose();
        }
    }
    public int Count {get{Prune();return opened.Count;}}
    public bool Owns(Profile p){Prune();return opened.Values.Any(spec=>spec.Account==p);}
    public static bool ObserveDesktop(){
        using var scan=Scan();
        return scan.Apps.Count>0;
    }

    public sealed class Inventory:IDisposable {
        public List<Process> Apps {get;}=[];
        public List<Process> Cli {get;}=[];
        public int Total=>Apps.Count+Cli.Count;
        public void Dispose(){
            foreach(var item in Apps.Concat(Cli))item.Dispose();
        }
    }
    static readonly int session=Process.GetCurrentProcess().SessionId;
    internal static bool CliPath(string path){
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string[] roots=[Path.Combine(local,"OpenAI","Codex","bin"),Path.Combine(Store.Root,"cli-0.177.4-x64"),
            Path.Combine(roaming,"npm","node_modules","@openai","codex"),Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex","bin")];
        if(roots.Any(root=>path.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))return true;
        if(path.Contains(@"\WindowsApps\OpenAI.Codex_",StringComparison.OrdinalIgnoreCase)||
            path.Contains(@"\node_modules\@openai\codex",StringComparison.OrdinalIgnoreCase)||
            path.Contains(@"\.vscode\extensions\openai.chatgpt-",StringComparison.OrdinalIgnoreCase))return true;
        return (Environment.GetEnvironmentVariable("PATH")??"").Split(';').Where(Path.IsPathFullyQualified)
            .Any(d=>string.Equals(Path.Combine(d,"codex.exe"),path,StringComparison.OrdinalIgnoreCase));
    }
    public static Inventory Scan(){
        var result=new Inventory();
        try{
            foreach(var name in new[]{"ChatGPT","Codex","codex-cli","codex-x86_64-pc-windows-msvc","codex-aarch64-pc-windows-msvc"}){
                foreach(var proc in Process.GetProcessesByName(name)){
                    var keep=false;
                    try{
                        if(proc.HasExited||proc.SessionId!=session)continue;
                        _=proc.Handle;
                        var path=proc.MainModule?.FileName;
                        if(proc.HasExited)continue;
                        if(path==null)throw new Problem($"无法确认进程 {proc.Id} 的程序路径，已停止。");
                        if(ClientControl.Verified(proc)||
                           (name=="Codex"&&path.EndsWith(@"\app\Codex.exe",StringComparison.OrdinalIgnoreCase)&&path.Contains(@"\WindowsApps\OpenAI.Codex_",StringComparison.OrdinalIgnoreCase)))
                            result.Apps.Add(proc);
                        else if(name!="ChatGPT"&&CliPath(path))result.Cli.Add(proc);
                        else continue;
                        keep=true;
                    }catch(InvalidOperationException)when(proc.HasExited){}
                    catch(Win32Exception){if(!proc.HasExited)throw new Problem($"无法核对 {name} 进程 {proc.Id}，未换号。");}
                    finally{if(!keep)proc.Dispose();}
                }
            }
            return result;
        }catch{result.Dispose();throw;}
    }
    static async Task End(Process proc){
        if(proc.HasExited)return;
        try{
            if(proc.CloseMainWindow()){
                await Task.WhenAny(proc.WaitForExitAsync(),Task.Delay(1800));
                if(proc.HasExited)return;
            }
            if(!proc.HasExited)proc.Kill();
            await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }catch(Exception ex)when((ex is InvalidOperationException or Win32Exception)&&proc.HasExited){}
    }
    public static async Task Drain(Func<Inventory> scan,CancellationToken ct){
        // Require several clean samples, including after auto-respawn by another host.
        int quiet=0;
        for(int round=0;round<12;round++){
            ct.ThrowIfCancellationRequested();
            using var batch=scan();
            if(batch.Total==0){
                if(++quiet==3)return;
            }else{
                quiet=0;
                if(round>=9)throw new Problem("检测到 Codex 进程持续重启，已停止换号。PID "+string.Join(", ",batch.Apps.Concat(batch.Cli).Select(p=>p.Id)));
                await Task.WhenAll(batch.Apps.Concat(batch.Cli).Select(End));
            }
            await Task.Delay(400,ct);
        }
        throw new Problem("Codex 进程尚未稳定退出，未切换。");
    }
    public async Task CloseForSwitch(CancellationToken ct){
        Prune();
        foreach(var (proc,spec) in opened.ToArray()){
            ct.ThrowIfCancellationRequested();
            if(proc.HasExited)continue;
            await End(proc);
            previous=spec;
            opened.Remove(proc);proc.Dispose();
        }
    }
    public int Reopen(Profile? target,Action<Profile,string> log){
        var spec=previous;
        previous=null;
        var account=target??spec?.Account;
        if(account==null||Count!=0)return 0;
        var dir=spec?.Directory;
        if(!Directory.Exists(dir))dir=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try{Open(account,dir);return 1;}
        catch(Exception ex){log(account,"终端重开失败 · "+Engine.Explain(ex));return 0;}
    }
    public void Dispose(){
        foreach(var p in opened.Keys)p.Dispose();
        opened.Clear();
    }
}
