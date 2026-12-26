using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace CodexQuota;

// Keep the login caches opaque. Record only Windows file identifiers so an interrupted
// set of same-volume renames can be completed without ever overwriting a login.
record DesktopTransfer(string Slot,string Original,string Incoming)
{
    [StructLayout(LayoutKind.Sequential)]
    struct FileInfoNative {
        public uint Attributes,CreatedLow,CreatedHigh,AccessLow,AccessHigh,WriteLow,WriteHigh,
            Volume,LengthHigh,LengthLow,Links,IndexHigh,IndexLow;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileInfoNative info);
    static string? Identity(string path){
        if(!File.Exists(path))return null;
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new Problem("登录缓存为链接，未切换。");
        using var handle=File.OpenHandle(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(!GetFileInformationByHandle(handle,out var f)||f.Links!=1)
            throw new Problem("不能确认本地登录文件，未切换。");
        return $"{f.Volume:X8}-{f.IndexHigh:X8}{f.IndexLow:X8}";
    }
    static string Cache(Profile p){
        var home=Path.GetFullPath(p.Home);
        if(!Path.IsPathFullyQualified(p.Home)||home.StartsWith(@"\\")||
           (File.GetAttributes(home)&FileAttributes.ReparsePoint)!=0)
            throw new Problem("仅支持本机独立登录目录。");
        return Path.Combine(home,"auth.json");
    }
    static string Pending(Profile p)=>Path.Combine(p.Home,"auth.quota-switch.tmp");
    public static void Begin(Store db,Profile current,Profile target){
        if(db.Transfer!=null||current.Id!="default"||target.Id=="default"||
            current.Last==null||target.Last==null||current.Last.Key==target.Last.Key)
            throw new Problem("无法区分这两个账号，请先刷新。");
        var a=Identity(Cache(current));
        var b=Identity(Cache(target));
        if(a==null||b==null||a==b||a[..8]!=b[..8]||File.Exists(Pending(target)))
            throw new Problem("需在同一磁盘上有两份独立的有效文件登录，未切换。");
        db.Transfer=new(target.Id,a,b);
        try{db.Save();}catch{db.Transfer=null;throw;}
    }
    public void Complete(Store db){
        var from=db.Profiles.Single(p=>p.Id=="default");
        var to=db.Profiles.Single(p=>p.Id==Slot);
        var a=Cache(from);var b=Cache(to);var temp=Pending(to);
        // First park the incoming profile. No rename replaces an existing file.
        for(int step=0;step<=3;step++){
            var left=Identity(a);var right=Identity(b);var parked=Identity(temp);
            if(left==Original&&right==Incoming&&parked==null)File.Move(b,temp);
            else if(left==Original&&right==null&&parked==Incoming)File.Move(a,b);
            else if(left==null&&right==Original&&parked==Incoming)File.Move(temp,a);
            else if(left==Incoming&&right==Original&&parked==null){
                (from.Id,to.Id)=(to.Id,from.Id);
                db.Transfer=null;
                try{db.Save();}
                catch{(from.Id,to.Id)=(to.Id,from.Id);db.Transfer=this;throw;}
                from.Next=to.Next=0;
                return;
            }else throw new Problem("登录缓存发生变化，已暂停。为保护原登录，未覆盖任何文件。");
        }
        throw new Problem("未能确认切换结果，监控已暂停。");
    }
}
static class Desktop
{
    static void Launch(){
        var alias=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Microsoft","WindowsApps","chatgpt-desktop.exe");
        try{
            if(File.Exists(alias)){
                using var app=Process.Start(new ProcessStartInfo(alias){UseShellExecute=true});
                // Shell activation may succeed without returning a process handle.
                return;
            }
        }catch(System.ComponentModel.Win32Exception){}
        try{
            using var app=Process.Start(new ProcessStartInfo("explorer.exe"){
                UseShellExecute=false,ArgumentList={@"shell:AppsFolder\OpenAI.Codex_2p2nqsd0c76g0!App"}
            });
        }catch(System.ComponentModel.Win32Exception){
            using var fallback=Process.Start(new ProcessStartInfo("codex://"){UseShellExecute=true});
        }
    }
    internal static async Task EnsureWindow(Func<bool> ready,Func<bool> running,Action start,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(ready())return;
        if(!running())start();
        for(int i=0;i<80;i++){
            await Task.Delay(375,ct);
            if(ready())return;
        }
        throw new Problem(running()?"客户端进程已运行，但 30 秒内未检测到主窗口":"未检测到客户端启动，请检查桌面端安装");
    }
    public static Task StartOnce(CancellationToken token)=>EnsureWindow(
        ClientControl.ShowDesktopWindow,Terminals.ObserveDesktop,Launch,token);
    public static void Open(){
        if(!ClientControl.ShowDesktopWindow())Launch();
    }
    public static async Task Verify(Profile profile,CancellationToken token){
        using var client=new Codex(profile);
        await client.VerifyLogin(profile,token);
    }
}
