using Microsoft.Win32;

namespace CodexQuota;
class Desk:Form
{
    readonly Store db;
    readonly Engine engine;
    readonly Terminals terminals=new();
    readonly NotifyIcon tray=new();
    readonly System.Windows.Forms.Timer timer=new(){Interval=1000};
    readonly Panel list=new(){AutoScroll=true};
    readonly List<(Profile profile,Row row)> rows=[];
    readonly Button pause,refresh,add,timerButton;
    readonly CheckBox weekSort,fiveSort;
    CheckBox SortButton(string title,int left){
        var b=new CheckBox{Appearance=Appearance.Button,Checked=true,FlatStyle=FlatStyle.Flat,Font=Face(13,true),
            Cursor=Cursors.Hand,TextAlign=ContentAlignment.MiddleCenter,AccessibleName=title};
        b.SetBounds(left,24,115,34);
        b.FlatAppearance.CheckedBackColor=Color.FromArgb(220,242,237);
        void PaintState(){
            b.Text=(b.Checked?"✓ ":"")+title;
            b.ForeColor=b.Checked?teal:muted;
            b.BackColor=Color.White;
            b.FlatAppearance.BorderColor=b.Checked?teal:Color.LightGray;
        }
        PaintState();
        b.CheckedChanged+=(_,_)=>{PaintState();list.AutoScrollPosition=Point.Empty;LayoutRows();};
        Controls.Add(b);
        return b;
    }
    readonly Button cancel;
    CancellationTokenSource? switching;
    string switchStatus="";
    readonly CheckBox startup;
    readonly Label summary,status;
    readonly ListBox log;
    readonly bool preview;
    bool exiting;
    const string runPath=@"Software\Microsoft\Windows\CurrentVersion\Run";
    const string appName="CodexQuotaDesk";
    static readonly Color ink=Color.FromArgb(26,40,55), muted=Color.FromArgb(88,103,120), teal=Color.FromArgb(0,112,93), bg=Color.FromArgb(243,246,248);
    static Font Face(float size,bool bold=false)=>new("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
    static Label Caption(Control parent,string text,int x,int y,int w,int h,int size=13,bool bold=false){
        var label=new Label{Text=text,ForeColor=bold?ink:muted,Font=Face(size,bold),TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
        label.SetBounds(x,y,w,h);parent.Controls.Add(label);return label;
    }
    static Button ActionButton(Control parent,string text,int x,int y,int w,Action click,bool solid=false){
        var b=new Button{Text=text,FlatStyle=FlatStyle.Flat,BackColor=solid?teal:Color.White,ForeColor=solid?Color.White:ink,Cursor=Cursors.Hand,Font=Face(13,true)};
        b.FlatAppearance.BorderColor=solid?teal:Color.FromArgb(211,220,227);
        b.SetBounds(x,y,w,34);b.Click+=(_,_)=>click();parent.Controls.Add(b);return b;
    }
    static readonly Icon appIcon=LoadIcon(SystemInformation.IconSize);
    [System.Runtime.InteropServices.DllImport("shell32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern void SHChangeNotify(int change,uint flags,string item,nint unused);
    internal static void RefreshPinnedIcon(){
        // Keep the existing pin and target. Do not replace a user's custom icon.
        try{
            var exe=Application.ExecutablePath;
            var pin=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar",Path.GetFileNameWithoutExtension(exe)+".lnk");
            if(!File.Exists(pin)||(File.GetAttributes(pin)&FileAttributes.ReparsePoint)!=0)return;
            var type=Type.GetTypeFromProgID("WScript.Shell");
            if(type==null)return;
            dynamic shell=Activator.CreateInstance(type)!;
            dynamic link=shell.CreateShortcut(pin);
            if(!string.Equals((string)link.TargetPath,exe,StringComparison.OrdinalIgnoreCase))return;
            var file=Path.Combine(Store.Root,"CodexQuota-clock.ico");
            string current=link.IconLocation;
            if(current.Length!=0&&current!=",0"&&!current.Equals(exe+",0",StringComparison.OrdinalIgnoreCase)
                &&!current.Equals(file+",0",StringComparison.OrdinalIgnoreCase))return;
            using var source=typeof(Desk).Assembly.GetManifestResourceStream("CodexQuota.ico")!;
            using var data=new MemoryStream();
            source.CopyTo(data);
            if(!File.Exists(file)||!File.ReadAllBytes(file).AsSpan().SequenceEqual(data.ToArray())){
                var temp=file+"."+Guid.NewGuid().ToString("N");
                File.WriteAllBytes(temp,data.ToArray());
                File.Move(temp,file,true);
            }
            if(!current.Equals(file+",0",StringComparison.OrdinalIgnoreCase)){
                link.IconLocation=file+",0";
                link.Save();
            }
            SHChangeNotify(0x2000,5,file,0);
            SHChangeNotify(0x2000,5,pin,0);
        }catch(Exception e){System.Diagnostics.Debug.WriteLine(e.GetType().Name);}
    }
    static readonly Icon trayIcon=LoadIcon(SystemInformation.SmallIconSize);
    static Icon LoadIcon(Size size){
        using var stream=typeof(Desk).Assembly.GetManifestResourceStream("CodexQuota.ico")
            ?? throw new InvalidDataException("程序缺少图标资源");
        return new Icon(stream,size);
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern nint SendMessageW(nint window,uint msg,nint param,nint data);
    internal static void CheckIcons(){
        using var form=new Desk(new Store(),demo:true);
        form.Show();
        try{
            form.tray.Visible=true;
            Application.DoEvents();
            if(!form.ShowInTaskbar||!form.tray.Visible||form.tray.Icon==null||
               SendMessageW(form.Handle,0x7f,0,0)==0||SendMessageW(form.Handle,0x7f,1,0)==0)
                throw new Problem($"窗口或托盘图标加载失败 {form.ShowInTaskbar} {form.tray.Visible} {SendMessageW(form.Handle,0x7f,0,0)} {SendMessageW(form.Handle,0x7f,1,0)}");
            using var shell=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            foreach(var icon in new[]{shell,form.Icon,form.tray.Icon}){
                using var bitmap=icon!.ToBitmap();
                int green=0,white=0,area=bitmap.Width*bitmap.Height;
                for(int y=0;y<bitmap.Height;y++)for(int x=0;x<bitmap.Width;x++){
                    var c=bitmap.GetPixel(x,y);
                    if(c.A<200)continue;
                    if(c.R<50&&c.G is >90 and <140&&c.B is >70 and <120)green++;
                    if(c.R>220&&c.G>220&&c.B>220)white++;
                }
                if(green<area/4||white<area/30)
                    throw new Problem($"图标内容与绿色时钟不符 {bitmap.Width} {green}/{white}");
            }
        }finally{form.Quit();}
    }
    public Desk(Store store,bool hidden=false,bool demo=false){
        preview=demo;db=store;engine=new(db,UpdateView,Notify);
        Text="Codex 额度助手";Icon=appIcon;ShowIcon=true;ShowInTaskbar=true;BackColor=bg;Font=Face(13);
        StartPosition=FormStartPosition.CenterScreen;
        AutoScaleMode=AutoScaleMode.None;
        ClientSize=new(864,598);MinimumSize=new(880,500);
        Caption(this,"Codex 额度助手",24,15,210,38,24,true);
        weekSort=SortButton("按周额度排",245);
        fiveSort=SortButton("按 5h 额度排",370);
        summary=Caption(this,"",25,58,350,24);
        timerButton=ActionButton(this,"定时",390,54,108,ConfigureTimer);
        refresh=ActionButton(this,"立即刷新",507,24,100,RefreshAll);
        pause=ActionButton(this,"暂停自动",617,24,100,Toggle);
        add=ActionButton(this,"＋ 添加账号",727,24,112,AddAccount,true);
        foreach(var b in new[]{refresh,pause,add})b.Anchor=AnchorStyles.Top|AnchorStyles.Right;
        list.SetBounds(24,91,816,302);list.Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Right|AnchorStyles.Bottom;
        Controls.Add(list);
        Caption(this,"最近活动",24,402,170,28,15,true).Anchor=AnchorStyles.Left|AnchorStyles.Bottom;
        startup=new CheckBox{Text="登录 Windows 后在托盘启动",ForeColor=muted,Font=Face(13),TextAlign=ContentAlignment.MiddleLeft};
        startup.SetBounds(620,402,220,28);startup.Anchor=AnchorStyles.Bottom|AnchorStyles.Right;
        Controls.Add(startup);
        try{using var reg=Registry.CurrentUser.OpenSubKey(runPath);startup.Checked=reg?.GetValue(appName)!=null;}catch{startup.Enabled=false;}
        startup.Click+=(_,_)=>{
            try{
                using var reg=Registry.CurrentUser.CreateSubKey(runPath);
                if(startup.Checked)reg.SetValue(appName,"\""+Application.ExecutablePath+"\" --tray");
                else reg.DeleteValue(appName,false);
            }catch{startup.Checked=!startup.Checked;MessageBox.Show(this,"无法修改当前用户的启动项。");}
        };
        log=new ListBox{BorderStyle=BorderStyle.None,IntegralHeight=false,Font=Face(13),ForeColor=muted,ItemHeight=22,DrawMode=DrawMode.OwnerDrawFixed};
        log.DrawItem+=(_,e)=>{
            if(e.Index<0)return;
            e.DrawBackground();
            TextRenderer.DrawText(e.Graphics,log.Items[e.Index]?.ToString(),log.Font,new Rectangle(10,e.Bounds.Top,log.Width-20,e.Bounds.Height),e.ForeColor,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
        };
        log.SetBounds(24,436,816,110);log.Anchor=AnchorStyles.Left|AnchorStyles.Right|AnchorStyles.Bottom;
        Controls.Add(log);
        status=Caption(this,"",24,552,730,35);status.Anchor=AnchorStyles.Bottom|AnchorStyles.Left|AnchorStyles.Right;
        cancel=ActionButton(this,"取消切换",650,554,105,()=>switching?.Cancel());
        cancel.Anchor=AnchorStyles.Bottom|AnchorStyles.Right;cancel.Visible=false;cancel.BringToFront();
        var exit=ActionButton(this,"退出",765,554,75,Quit);
        exit.Anchor=AnchorStyles.Bottom|AnchorStyles.Right;
        var menu=new ContextMenuStrip();
        menu.Items.Add("打开额度助手",null,(_,_)=>Reveal());
        menu.Items.Add("恢复 ChatGPT 托盘图标",null,async (_,_)=>{
            if(Locked)return;
            try{
                ClientControl.Repair();await Task.Delay(1800);
                Notify(ClientControl.Present()?"已检测到官方图标，请查看任务栏或隐藏图标区。":"未检测到图标，请确认客户端正在运行。");
            }catch{Notify("暂时无法刷新托盘。");}
        });
        menu.Items.Add("刷新所有账号",null,(_,_)=>RefreshAll());
        menu.Items.Add("暂停 / 恢复自动请求",null,(_,_)=>Toggle());
        menu.Items.Add("设置定时自动刷新",null,(_,_)=>ConfigureTimer());
        menu.Items.Add("退出",null,(_,_)=>Quit());
        tray.Icon=trayIcon;tray.ContextMenuStrip=menu;tray.DoubleClick+=(_,_)=>Reveal();
        if(!preview)tray.Visible=true;
        FormClosing+=(_,e)=>{
            if(!exiting&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();}
            else{switching?.Cancel();timer.Stop();engine.Stop();terminals.Dispose();tray.Visible=false;tray.Dispose();}
        };
        list.Resize+=(_,_)=>LayoutRows();
        Rebuild();
        timer.Tick+=(_,_)=>{engine.Tick();UpdateView();if(!Locked)ClientControl.Watch();};
        // Keep the original three-row height even when more profiles are saved.
        if(db.Profiles.Count>2)Height=Math.Min(Height+152,Screen.FromControl(this).WorkingArea.Height-25);
        if(!preview)Shown+=(_,_)=>{
            if(hidden&&db.Transfer==null)Hide();timer.Start();engine.Tick();
            if(db.Transfer!=null){Reveal();_=Switch(null);}
        };
        if(hidden)WindowState=FormWindowState.Minimized;
    }
    void Notify(string text){
        if(!preview&&!exiting)tray.ShowBalloonTip(4000,Text,text,ToolTipIcon.Info);
    }
    public void Reveal(){Show();WindowState=FormWindowState.Normal;Activate();}
    void Quit(){
        if(engine.Switching){switching?.Cancel();return;}
        exiting=true;Close();
    }
    bool Locked=>engine.Switching||db.Transfer!=null;
    void Toggle(){if(Locked)return;db.Paused=!db.Paused;engine.Save();RefreshAll();}
    void RefreshAll(){
        if(Locked)return;
        foreach(var p in db.Profiles)if(p.Busy=="")p.Next=0;
        engine.Tick();UpdateView();
    }
    void ConfigureTimer(){
        if(Locked)return;
        var now=DateTime.Now;
        var existing=db.Timer;
        var form=new Form{Text="定时自动刷新",ClientSize=new(430,236),StartPosition=FormStartPosition.CenterParent,
            FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,Font=Face(13),BackColor=bg};
        Caption(form,"设置自动刷新定时",20,12,380,28,16,true);
        Caption(form,"模式",20,48,55,28);
        var kind=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Font=Face(13)};
        kind.Items.AddRange(["明天（一次）","指定日期（一次）","每天永久"]);kind.SetBounds(78,47,180,29);form.Controls.Add(kind);
        Caption(form,"日期",20,86,55,28);
        var date=new DateTimePicker{Format=DateTimePickerFormat.Custom,CustomFormat="yyyy年MM月dd日",Font=Face(13),MinDate=now.Date};date.SetBounds(78,85,180,29);form.Controls.Add(date);
        Caption(form,"时间",20,124,55,28);
        var time=new DateTimePicker{Format=DateTimePickerFormat.Custom,CustomFormat="HH:mm",ShowUpDown=true,Font=Face(13)};time.SetBounds(78,123,100,29);form.Controls.Add(time);
        var hint=Caption(form,"到点前 6 小时停止自动刷新，到点后恢复。",20,157,390,25);
        var save=ActionButton(form,"保存定时",220,192,100,()=>form.DialogResult=DialogResult.OK,true);
        var clear=ActionButton(form,"关闭定时",326,192,84,()=>{db.Timer=null;engine.Save();UpdateView();form.DialogResult=DialogResult.Cancel;});
        form.CancelButton=clear;
        if(existing is { } plan){
            var at=DateTimeOffset.FromUnixTimeSeconds(plan.At).LocalDateTime;
            kind.SelectedIndex=plan.RepeatDaily?2:at.Date==now.Date.AddDays(1)?0:1;
            date.Value=at.Date<date.MinDate?date.MinDate:at.Date;
            time.Value=DateTime.Today.Add(at.TimeOfDay);
        }else{kind.SelectedIndex=0;date.Value=now.Date.AddDays(1);time.Value=DateTime.Today.AddHours(6);}
        void UpdateMode(){date.Enabled=kind.SelectedIndex==1;hint.Text=kind.SelectedIndex==2?"每天在设定时间恢复，其他时间正常监测。":"到点前 6 小时停止自动刷新，到点后恢复。";}
        kind.SelectedIndexChanged+=(_,_)=>UpdateMode();UpdateMode();
        if(form.ShowDialog(this)!=DialogResult.OK)return;
        var targetDate=kind.SelectedIndex==0?now.Date.AddDays(1):date.Value.Date;
        var target=targetDate.Add(time.Value.TimeOfDay);
        if(kind.SelectedIndex==2&&target<=now)target=target.AddDays(1);
        if(kind.SelectedIndex!=2&&target<=now){MessageBox.Show(this,"定时时间必须晚于当前时间。","定时自动刷新");return;}
        db.Timer=new TimerPlan(new DateTimeOffset(target,TimeZoneInfo.Local.GetUtcOffset(target)).ToUnixTimeSeconds(),kind.SelectedIndex==2);
        db.Log(db.Profiles.FirstOrDefault(p=>p.Id=="default")??db.Profiles[0],"已设置 "+db.TimerSummary(Store.Now));
        engine.Save();Notify("已设置 "+db.TimerSummary(Store.Now));UpdateView();
    }
    async Task Switch(Profile? target){
        if(Locked&&target!=null||engine.Switching||exiting)return;
        if(target?.Id=="default"){
            try{Desktop.Open();}catch(Exception ex){MessageBox.Show(this,"无法打开客户端 · "+Engine.Explain(ex));}
            return;
        }
        var current=db.Profiles.Single(p=>p.Id=="default");
        if(target!=null&&(!db.Profiles.Contains(target)||target.NeedsLogin))return;
        using var cts=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        switching=cts;engine.Switching=true;
        var ct=cts.Token;
        void ShowStep(string text){switchStatus=text;UpdateView();}
        bool finished=false,relaunch=false;
        async Task VerifyPair(Profile other){
            using var verify=CancellationTokenSource.CreateLinkedTokenSource(ct);
            verify.CancelAfter(30000);
            await Desktop.Verify(current,verify.Token);
            await Desktop.Verify(other,verify.Token);
            ct.ThrowIfCancellationRequested();
        }
        try{
            if(target!=null){
                for(int left=3;left>0;left--){
                    ShowStep($"切换到 {target.Name} · {left} 秒后关闭客户端和 Codex 终端，未保存的任务可能丢失");
                    await Task.Delay(1000,ct);
                }
            }
            ShowStep("正在结束后台额度查询…");
            while(db.Profiles.Any(p=>p.Busy!=""))await Task.Delay(250,ct);
            ct.ThrowIfCancellationRequested();
            if(target!=null){
                ShowStep("正在核对两个账号的登录状态…");
                await VerifyPair(target);
            }
            if(target!=null){
                if(Terminals.ObserveDesktop()){
                    ShowStep("正在退出 ChatGPT，请勿切换窗口…");
                    relaunch=true;
                    await ClientControl.Quit(ct);
                }
                ShowStep("正在关闭 Codex 终端并复查后台进程…");
                await terminals.CloseForSwitch(ct);
                await Terminals.Drain(Terminals.Scan,ct);
                ShowStep("正在复核客户端退出后的登录身份…");
                await VerifyPair(target);
            }else{
                ShowStep("正在恢复中断的切换，请退出客户端和 CLI…");
                while(true){
                    using var waiting=Terminals.Scan();
                    if(waiting.Total==0)break;
                    await Task.Delay(800,ct);
                }
            }
            ct.ThrowIfCancellationRequested();
            using(var final=Terminals.Scan())if(final.Total!=0)throw new Problem("客户端或 CLI 已重新启动，未切换。请再试一次。");
            if(target!=null)DesktopTransfer.Begin(db,current,target);
            var operation=db.Transfer??throw new Problem("没有待恢复的操作。");
            target=db.Profiles.Single(p=>p.Id==operation.Slot);
            operation.Complete(db);
            finished=true;
            db.Log(target,"已切为客户端默认账号");engine.Save();
            // A switch only changes profile IDs. Keep all row controls alive.
            cancel.Enabled=false;
            ShowStep("账号已切换，正在等待客户端主窗口…");
            await Desktop.StartOnce(CancellationToken.None);
            db.Log(target,"已检测到客户端主窗口");
            Notify("客户端默认账号已切换为 "+target.Name);
        }catch(Exception ex){
            if(exiting)return;
            var hint=finished?"已切换账号 · "+Engine.Explain(ex)+"。可点「打开客户端」重试。":
                db.Transfer!=null?"切换尚未完成，已暂停监控。请退出客户端并重启助手以恢复。\n"+Engine.Explain(ex):
                ex is OperationCanceledException?"已取消或等待超时，原登录保持不变。":Engine.Explain(ex);
            db.Log(target??current,hint);engine.Save();
            if(ex is not OperationCanceledException||db.Transfer!=null)Notify(hint);
        }finally{
            if(!exiting){
                if(db.Transfer==null&&!finished&&relaunch){
                    try{cancel.Enabled=false;ShowStep("正在重新打开原账号的客户端…");await Desktop.StartOnce(CancellationToken.None);}
                    catch(Exception ex){db.Log(current,"恢复客户端失败 · "+Engine.Explain(ex));}
                }
                switching=null;engine.Switching=false;switchStatus="";cancel.Enabled=true;
                if(db.Transfer==null){
                    if(finished)db.Log(target!,"已恢复后台额度监测");
                    engine.ResumeMonitoring();
                }
                UpdateView();
            }
        }
    }
    void AddAccount(){
        var p=new Profile{Id=Guid.NewGuid().ToString("N"),Name="账号 "+(db.Profiles.Count+1)};
        using var form=new Form{Text="添加 ChatGPT 账号",ClientSize=new(396,194),StartPosition=FormStartPosition.CenterParent,
            FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,Font=Face(13),BackColor=bg};
        Caption(form,"给账号取个名字",20,12,350,26,15,true);
        var name=new TextBox{Text=p.Name,MaxLength=16,Font=Face(15)};name.SetBounds(20,45,356,30);form.Controls.Add(name);
        Caption(form,"请在浏览器选择另一个账号。登录后默认启用自动 ok，\n每个账号每 5 小时最多一次，会消耗少量额度。",20,79,360,48);
        form.AcceptButton=ActionButton(form,"浏览器登录",250,140,126,()=>form.DialogResult=DialogResult.OK,true);
        if(form.ShowDialog(this)!=DialogResult.OK)return;
        var label=name.Text.Trim().Replace("&","").Trim();
        if(label.Length==0||db.Profiles.Any(a=>a.Name==label)){MessageBox.Show(this,"请使用未重复的账号名称。");return;}
        p.Name=label;db.Profiles.Add(p);engine.Save();Rebuild();
        list.ScrollControlIntoView(rows.Single(x=>x.profile==p).row);
        _=engine.Login(p);
    }
    void Remove(Profile p){
        if(p.Busy!=""||p.Id=="default")return;
        if(terminals.Owns(p)){MessageBox.Show(this,"该账号还有由助手打开的终端，暂时无法移除。");return;}
        if(MessageBox.Show(this,"从监控列表移除 "+p.Name+"？\n仅移除监控记录，Codex 的登录目录将保留在本机。\n"+p.Home,"移除账号",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
        db.Profiles.Remove(p);db.Log(p,"已从监控列表移除");engine.Save();Rebuild();
    }
#if DEBUG
    internal static void TestRows(){
        var data=new Store();
        for(int i=1;i<4;i++)data.Profiles.Add(new Profile{Id=Guid.NewGuid().ToString("N"),Name="test"+i});
        using var form=new Desk(data,demo:true);
        form.Show();
        try{
            for(int i=0;i<12;i++){
                var old=data.Profiles.Single(p=>p.Id=="default");
                var next=data.Profiles[(i+1)%4];
                if(i%2!=0)form.list.ScrollControlIntoView(form.rows[^1].row);
                (old.Id,next.Id)=(next.Id,old.Id);
                if(i==4){
                    form.rows[1].row.Dispose();
                    form.UpdateView();
                }else if(i==6){
                    var removed=data.Profiles[^1];
                    data.Profiles.Remove(removed);form.Rebuild();
                    data.Profiles.Add(removed);form.Rebuild();
                }else if(i%3==0)form.Rebuild();
                else form.UpdateView();
                Application.DoEvents();
                if(form.list.Controls.Count!=4||form.rows.Any(x=>x.row.IsDisposed||x.row.Parent!=form.list)||
                   !form.rows.Any(x=>x.row.Visible&&x.row.Bounds.IntersectsWith(form.list.ClientRectangle)))
                    throw new Exception("account rows missing");
            }
        }finally{form.Quit();}
    }
#endif
    bool arranging;
    void Rebuild(){
        // A scrollbar disappearing raises Resize synchronously, even during Dispose.
        if(arranging)return;
        arranging=true;
        list.SuspendLayout();
        try{
            foreach(var pair in rows.ToArray()){
                if(!pair.row.IsDisposed&&pair.row.Parent==list&&db.Profiles.Contains(pair.profile))continue;
                rows.Remove(pair);
                pair.row.Dispose();
            }
            foreach(var p in db.Profiles){
                if(rows.Any(x=>x.profile==p))continue;
                var row=new Row(this,p);rows.Add((p,row));list.Controls.Add(row);
            }
        }finally{try{list.ResumeLayout();}finally{arranging=false;}}
        LayoutRows();UpdateView();
    }
    void LayoutRows(){
        if(arranging||exiting||IsDisposed||Disposing||rows.Count==0||rows.Count!=db.Profiles.Count)return;
        var ordered=db.Ordered(weekSort.Checked,fiveSort.Checked).ToList();
        rows.Sort((a,b)=>ordered.IndexOf(a.profile).CompareTo(ordered.IndexOf(b.profile)));
        arranging=true;
        try{
            for(int pass=0;pass<2;pass++){
                int width=list.ClientSize.Width,y=list.AutoScrollPosition.Y;
                list.SuspendLayout();
                try{
                    for(int i=0;i<rows.Count;i++)
                        rows[i].row.SetBounds(0,y+152*i,Math.Max(755,width-2),143);
                }finally{list.ResumeLayout();}
                if(width==list.ClientSize.Width&&y==list.AutoScrollPosition.Y)break;
            }
        }finally{arranging=false;}
    }
    void UpdateView(){
        if(exiting||IsDisposed||arranging)return;
        if(rows.Count!=db.Profiles.Count||rows.Any(x=>x.row.IsDisposed||x.row.Parent!=list||!db.Profiles.Contains(x.profile))){Rebuild();return;}
        if(!rows.Select(x=>x.profile).SequenceEqual(db.Ordered(weekSort.Checked,fiveSort.Checked)))LayoutRows();
        var now=Store.Now;
        refresh.Enabled=pause.Enabled=!Locked;
        cancel.Visible=engine.Switching;
        add.Enabled=!Locked&&!db.Profiles.Any(p=>p.Busy.StartsWith("请在浏览器"));
        pause.Text=db.Paused?"恢复自动":"暂停自动";
        timerButton.Text=db.Timer==null?"定时":db.TimerPaused(now)?"定时暂停":"定时中";
        summary.Text=$"{db.Profiles.Count} 个登录配置   /   {(db.Paused?"自动请求已暂停":db.Profiles.Count(p=>p.Auto)+" 个启用自动 ok")}   /   "+db.TimerSummary(now);
        foreach(var pair in rows)pair.row.RefreshData(now);
        // RefreshData can change a profile's quota and therefore its sort key.
        // Re-evaluate after painting the new values, not only before polling.
        if(!rows.Select(x=>x.profile).SequenceEqual(db.Ordered(weekSort.Checked,fiveSort.Checked)))
            LayoutRows();
        var first=db.Profiles.FirstOrDefault(p=>p.Id=="default"&&p.Last!=null&&p.Error=="");
        tray.Text=first==null?"Codex 额度助手":$"Codex  ·  {first.Name}   5h {LeftText(first.Last!.Five)}   周 {LeftText(first.Last.Week)}";
        if(log.Items.Count!=Math.Max(1,db.Events.Count)||db.Events.Count>0&&(string?)log.Items[0]!=db.Events[0]){
            log.BeginUpdate();log.Items.Clear();log.Items.AddRange(db.Events.Count==0?["  暂无记录"]:db.Events.ToArray());log.EndUpdate();
        }
        status.Text=engine.Switching?switchStatus:db.Transfer!=null?"登录切换待恢复，监控已暂停。请关闭客户端并重启助手。":
            engine.SavingFailed?"本地记录写入失败，已阻止新的自动请求。":db.TimerPaused(now)?"定时窗口内已停止自动刷新，等待 "+db.TimerSummary(now)+"。":"换号会关闭客户端及 Codex 终端，请先保存。自动 ok 会消耗额度。关闭窗口后继续托盘监测。";
        status.ForeColor=engine.SavingFailed||db.Transfer!=null?Color.Firebrick:engine.Switching?teal:db.TimerPaused(now)?teal:muted;
    }
    static string LeftText(Window? w)=>w==null?"—":$"{100-w.Used:0.#}%";
    class Row:Panel
    {
        readonly Profile p;
        readonly Desk desk;
        readonly Label name,account,info,last;
        readonly Gauge five,week;
        readonly CheckBox enabled;
        readonly Button login,more,open;
        public Row(Desk form,Profile profile){
            desk=form;p=profile;
            Width=810;Height=143;BackColor=Color.White;DoubleBuffered=true;
            name=Caption(this,p.Name+(p.Id=="default"?"  ·  当前":""),17,12,177,26,16,true);
            account=Caption(this,"",17,41,175,25);
            enabled=new CheckBox{Text="自动 ok",Checked=p.Auto,Font=Face(13),ForeColor=teal};
            enabled.SetBounds(18,71,87,25);Controls.Add(enabled);
            open=ActionButton(this,"开终端",109,68,74,OpenTerminal);
            open.Height=29;
            enabled.Click+=(_,_)=>{p.Auto=enabled.Checked;desk.engine.Save();if(p.Busy=="")p.Next=0;desk.UpdateView();};
            five=new Gauge("5 小时剩余",teal){Location=new(202,11)};
            week=new Gauge("周额度剩余",Color.FromArgb(67,97,177)){Location=new(450,11)};
            Controls.AddRange([five,week]);
            login=ActionButton(this,"一键换号",690,14,108,()=>{
                if(p.NeedsLogin){
                    if(p.Busy!="")return;
                    if(p.Id=="default"&&File.Exists(Path.Combine(p.Home,"auth.json"))){
                        p.NeedsLogin=false;p.Next=0;desk.engine.Tick();return;
                    }
                    _=desk.engine.Login(p);
                }
                else _=desk.Switch(p);
            },true);
            var menu=new ContextMenuStrip();
            menu.Items.Add("浏览器重新授权",null,(_,_)=>{if(desk.add.Enabled&&p.Busy=="")_=desk.engine.Login(p);});
            var remove=menu.Items.Add("移除监控",null,(_,_)=>{if(!desk.Locked)desk.Remove(p);});
            var logout=menu.Items.Add("注销此账号",null,async (_,_)=>{
                if(desk.Locked||p.Busy!="")return;
                if(MessageBox.Show(desk,$"注销 {p.Name} 的本机 Codex 登录？\n这不会删除额度助手中的历史记录。","注销账号",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning)!=DialogResult.OK)return;
                p.Busy="正在注销…";desk.UpdateView();
                try{
                    await Codex.Logout(p,CancellationToken.None);
                    p.NeedsLogin=true;p.Error="已注销，请重新授权";p.Next=0;
                    desk.db.Log(p,"已注销本机登录");desk.engine.Save();
                }catch(Exception ex){desk.db.Log(p,"注销失败 · "+Engine.Explain(ex));}
                finally{p.Busy="";desk.UpdateView();}
            });
            menu.Opening+=(_,_)=>{
                remove.Enabled=p.Id!="default";
                logout.Enabled=p.Busy==""&&!desk.Locked;
            };
            more=ActionButton(this,"更多  ▾",690,56,108,()=>menu.Show(this,login.Left,90));
            Disposed+=(_,_)=>menu.Dispose();
            login.Anchor=more.Anchor=AnchorStyles.Top|AnchorStyles.Right;
            more.Visible=true;
            info=Caption(this,"",17,104,462,31);last=Caption(this,"",483,104,310,31);
            last.Anchor=AnchorStyles.Top|AnchorStyles.Right;last.TextAlign=ContentAlignment.MiddleRight;
        }
        void OpenTerminal(){
            using var dialog=new FolderBrowserDialog{Description="选一个工作目录，用 "+p.Name+" 打开 Codex CLI",UseDescriptionForTitle=true};
            if(dialog.ShowDialog(desk)!=DialogResult.OK)return;
            try{
                if(!desk.Locked)desk.terminals.Open(p,dialog.SelectedPath);
            }catch(Exception ex){MessageBox.Show(desk,Engine.Explain(ex));}
        }
        public void RefreshData(long now){
            var s=p.Last;
            var current=p.Id=="default";
            name.Text=p.Name+(current?(p.Error==""?"  ·  当前":"  ·  核对中"):"");
            login.Text=p.NeedsLogin?"重新授权":current?"打开客户端":"一键换号";
            more.Visible=true;
            var timerPaused=desk.db.TimerPaused(now);
            enabled.Checked=timerPaused?false:p.Auto;
            enabled.Enabled=!desk.Locked&&!timerPaused;
            open.Enabled=!desk.Locked&&s!=null&&p.Error==""&&!p.Busy.StartsWith("请在浏览器");
            account.Text=s==null?"等待登录":s.Mask+" · "+s.Plan;
            login.Enabled=desk.add.Enabled&&(current||(p.NeedsLogin?p.Busy=="":s!=null&&p.Error==""&&desk.db.Profiles.Any(a=>a.Id=="default"&&a.Last!=null&&a.Error=="")));
            more.Enabled=desk.add.Enabled&&p.Busy=="";
            five.Set(p.NeedsLogin?null:s?.Five,now);week.Set(p.NeedsLogin?null:s?.Week,now);
            var reason=desk.db.Reason(p,now);
            info.Text=timerPaused?"定时暂停自动刷新 · "+desk.db.TimerSummary(now):p.Busy!=""?p.Busy:reason==""?"已回满，等待发送":reason;
            info.ForeColor=timerPaused?teal:p.Error!=""?Color.Firebrick:p.Retry!=""?Color.DarkGoldenrod:teal;
            var stale=p.Error!=""||p.Retry!="";
            if(!timerPaused&&!stale&&p.Busy==""&&s!=null&&(s.Week?.Used>=100||s.Five?.Used>=100)){
                var weekly=s.Week?.Used>=100;
                var reset=(weekly?s.Week:s.Five)!.Reset;
                info.Text=(weekly?"周额度":"5h 额度")+"已用完   ·   "+(reset>now?Store.Local(reset)+" 重置":"等待复查");
            }else if(!stale&&s!=null&&desk.db.Attempts.TryGetValue(s.Key,out var a))info.Text+="   ·   "+Store.Local(a.At,"HH:mm")+" "+a.Result;
            last.Text=(stale?"上次成功 ":"更新于 ")+Store.Local(p.Checked,"MM/dd HH:mm:ss");
            if(stale&&p.Next>now&&p.Busy==""&&!p.NeedsLogin)last.Text+=$" · {p.Next-now} 秒后重试";
        }
        protected override void OnPaint(PaintEventArgs e){
            base.OnPaint(e);using var pen=new Pen(bg,1);e.Graphics.DrawLine(pen,17,101,Width-17,101);
        }
    }
    class Gauge:Control
    {
        readonly string title;readonly Color color;
        readonly Font normal=Face(13),large=Face(20,true);
        Window? data;string time="";
        public Gauge(string text,Color c){title=text;color=c;Size=new(222,86);DoubleBuffered=true;}
        public void Set(Window? w,long now){
            var span=TimeSpan.FromSeconds(Math.Max(0,(w?.Reset??0)-now));
            var desc=span.TotalDays>=1?$"{span.Days}天{span.Hours}时":$"{span.Hours:00}:{span.Minutes:00}:{span.Seconds:00}";
            var line=w is not {Reset:>0}?"暂无重置时间":span.TotalSeconds<=0?"重置时间已到，等待复查":Store.Local(w.Reset)+"  ·  "+desc;
            if(w==data&&line==time)return;
            data=w;time=line;Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;
            var c=data?.Used>=90?Color.FromArgb(179,79,25):color;
            TextRenderer.DrawText(g,title,normal,new Point(0,8),muted);
            TextRenderer.DrawText(g,LeftText(data),large,new Rectangle(112,0,110,33),c,TextFormatFlags.Right|TextFormatFlags.VerticalCenter);
            using var b=new SolidBrush(c);using var track=new SolidBrush(bg);
            g.FillRectangle(track,3,40,216,8);
            if(data!=null)g.FillRectangle(b,3,40,(int)Math.Round(216*(100-data.Used)/100),8);
            TextRenderer.DrawText(g,time,normal,new Point(0,59),muted);
        }
        protected override void Dispose(bool disposing){if(disposing){normal.Dispose();large.Dispose();}base.Dispose(disposing);}
    }
}
