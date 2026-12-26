using System.Diagnostics;
using System.Runtime.InteropServices;
namespace CodexQuota;

static class ClientControl
{
    [StructLayout(LayoutKind.Sequential)]
    struct IconId { public uint Size; public nint Window; public uint Id; public Guid Guid; }
    [DllImport("shell32.dll")] static extern int Shell_NotifyIconGetRect(ref IconId icon,out Rectangle rect);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
    delegate bool Callback(nint window,nint data);
    [DllImport("user32.dll")] static extern bool EnumWindows(Callback callback,nint data);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window,out int pid);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint window,uint msg,nint w,nint l);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint window,int command);
    static readonly int session=Process.GetCurrentProcess().SessionId;
    static readonly uint created=RegisterWindowMessage("TaskbarCreated");
    static long next;
    static int misses;
    public static bool Present(){
        var id=new IconId{Size=(uint)Marshal.SizeOf<IconId>(),Guid=new("e5768d8b-6936-4f45-b1ad-4c5fb414cb35")};
        return Shell_NotifyIconGetRect(ref id,out var r)>=0 && r.Width>r.X && r.Height>r.Y;
    }
    internal static bool Verified(Process p){
        try{
            if(p.HasExited||p.SessionId!=session)return false;
            var path=p.MainModule?.FileName;
            return path!=null&&path.StartsWith(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps","OpenAI.Codex_"),StringComparison.OrdinalIgnoreCase)
                &&path.EndsWith(@"\app\ChatGPT.exe",StringComparison.OrdinalIgnoreCase);
        }catch{return false;}
    }
    public static bool ShowDesktopWindow(){
        using var scan=Terminals.Scan();
        foreach(var app in scan.Apps){
            try{
                var handle=app.MainWindowHandle;
                if(handle==0||app.HasExited)continue;
                if(IsIconic(handle))ShowWindowAsync(handle,9);
                SetForegroundWindow(handle);
                return true;
            }catch(InvalidOperationException){}
        }
        return false;
    }
    public static int Repair(){
        if(Present()||created<0xc000)return 0;
        var apps=Process.GetProcessesByName("ChatGPT");
        try{
            var ids=apps.Where(Verified).Select(p=>p.Id).ToHashSet();
            int sent=0;
            EnumWindows((h,_)=>{
                GetWindowThreadProcessId(h,out int pid);
                if(ids.Contains(pid)&&PostMessageW(h,created,0,0))sent++;
                return true;
            },0);
            return sent;
        }finally{foreach(var p in apps)p.Dispose();}
    }
    public static void Watch(){
        if(Environment.TickCount64<next)return;
        next=Environment.TickCount64+15000;
        try{
            if(Present()){misses=0;return;}
            if(++misses>=2&&Repair()>0){next=Environment.TickCount64+120000;misses=0;}
        }catch{next=Environment.TickCount64+120000;}
    }
    public static async Task Quit(CancellationToken ct){
        for(int i=0;i<4;i++){
            ct.ThrowIfCancellationRequested();
            var apps=Process.GetProcessesByName("ChatGPT");
            try{
                if(!apps.Any(Verified))return;
                foreach(var p in apps.Where(Verified)){
                    var h=p.MainWindowHandle;
                    if(h==0)continue;
                    if(IsIconic(h))ShowWindowAsync(h,9);
                    SetForegroundWindow(h);
                    await Task.Delay(200,ct);
                    GetWindowThreadProcessId(h,out int owner);
                    if(GetForegroundWindow()!=h||owner!=p.Id||!Verified(p))continue;
                    SendKeys.SendWait("^q");
                    for(int j=0;j<24;j++){
                        await Task.Delay(250,ct);
                        if(p.HasExited)return;
                    }
                    return;
                }
            }finally{foreach(var p in apps)p.Dispose();}
            await Task.Delay(400,ct);
        }
    }
}
