using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace OPStudio;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if(args.FirstOrDefault()=="--display-name")return GpuNames.Apply(args);
        if(args.Contains("--ui-test")&&Commands.Get(args,"--backup-dir")==null)return 4;
        using var gate=new Mutex(true,@"Local\OPStudio-Preview-DA9C324F"+(args.Contains("--ui-test")?"-Checks":""),out var first);
        if(!first){if(!Commands.IsCli(args))MessageBox.Show("OP工作台 已经在运行。");return 3;}
        bool command=Commands.IsCli(args);
        var output=Commands.Get(args,"--out");
        void Write(string line)
        {
            if(output!=null)File.AppendAllText(output,line+Environment.NewLine);
            else Console.WriteLine(line);
        }
        try
        {
            if(command)
            {
                if(output!=null)File.WriteAllText(output,"");
                return Commands.Run(args,Shell.Home,Write).GetAwaiter().GetResult();
            }
            Application.Run(new Shell());
            return Environment.ExitCode;
        }
        catch(Exception e)
        {
            if(command)Write(e.Message);
            else if(Shell.Test)File.WriteAllText(Path.Combine(Shell.Home,"error.txt"),e.ToString());
            else MessageBox.Show(e.Message,"OP工作台");
            return 1;
        }
    }
}
sealed partial class Shell : Form
{
    const string VersionText="0.3.2";
    static readonly string[] Args=Environment.GetCommandLineArgs();
    public static readonly bool Test=Args.Contains("--ui-test");
    public static readonly string Home=Path.GetFullPath(Commands.Get(Args,"--backup-dir")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OPStudio","Data"));
    static readonly string Library=Path.Combine(Home,"games.json");
    static readonly string FeedPath=Path.Combine(Home,"release.json");
    static readonly string Preferences=Path.Combine(Home,"appearance.json");
    record Appearance(int Theme);
    Appearance look=File.Exists(Preferences)?Engine.Read<Appearance>(Preferences):new(0);
    static readonly HttpClient Client=new(){Timeout=TimeSpan.FromMinutes(3)};
    readonly Engine engine=new(Home);
    readonly Delivery delivery=new(Client);
    readonly WebView2 view=new(){Dock=DockStyle.Fill,DefaultBackgroundColor=Color.FromArgb(10,25,39)};
    readonly Channels channels=JsonSerializer.Deserialize<Channels>(TextOf("channels.json"),Engine.Json)!;
    readonly List<Game> games=File.Exists(Library)?Engine.Read<List<Game>>(Library):[];
    readonly List<string> logs=[];
    Release? release;
    Asset[] assets=Asset.Builtins;
    CancellationTokenSource? task;
    int selected;
    string logPath=Path.Combine(Home,"activity.log");
    static string TextOf(string resource)
    {
        using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("OPStudio."+resource)!;
        using var reader=new StreamReader(stream);
        return reader.ReadToEnd();
    }
    public Shell()
    {
        ConfigureWindow();
        Text="OP工作台   ·   安装控制台   /   0.3.2 正式版";
        Icon=Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        StartPosition=FormStartPosition.CenterScreen;
        AutoScaleMode=AutoScaleMode.Dpi;
        ClientSize=new Size(1210,780);
        MinimumSize=new Size(820,620);
        Controls.Add(view);
        FormClosing+=(_,e)=>{if(task!=null){task.Cancel();e.Cancel=true;MessageBox.Show(this,"请等待当前任务停止后再退出。");}};
        FormClosed+=(_,_)=>closing.Cancel();
        Shown+=async (_,_)=>{
            try
            {
                Directory.CreateDirectory(Home);
                LoadPackages();
                if(File.Exists(logPath)) logs.AddRange(File.ReadLines(logPath).TakeLast(100).Reverse());
                if(File.Exists(FeedPath) && channels.PublicKey.Length>0)
                    try { ApplyRelease(Delivery.Verify(Engine.Read<Envelope>(FeedPath),channels.PublicKey,0)); }
                    catch(Exception){ Log("上次的更新清单已失效，请重新检查更新。"); }
                var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(Home,"WebView"));
                await view.EnsureCoreWebView2Async(env);
                var core=view.CoreWebView2;
                core.Settings.AreDevToolsEnabled=false;
                core.Settings.AreDefaultContextMenusEnabled=false;
                core.Settings.AreHostObjectsAllowed=false;
                core.NewWindowRequested+=(_,e)=>e.Handled=true;
                bool firstDocument=true;
                core.NavigationStarting+=(_,e)=>{
                    if(Test)File.AppendAllText(Path.Combine(Home,"navigation.txt"),e.Uri[..Math.Min(e.Uri.Length,68)]+"\n");
                    e.Cancel=!firstDocument || !(e.Uri.StartsWith("data:text/html;",StringComparison.OrdinalIgnoreCase)||e.Uri=="about:blank");
                    firstDocument=false;
                };
                if(Test)await core.AddScriptToExecuteOnDocumentCreatedAsync("window.addEventListener('error',e=>window.err=[e.message,e.lineno]);");
                core.AddWebResourceRequestedFilter("https://art.op.invalid/*",CoreWebView2WebResourceContext.Image);
                core.WebResourceRequested+=(_,ev)=>{
                    var asset=new Uri(ev.Request.Uri).AbsolutePath.TrimStart('/');
                    if(asset!="brand.png")return;
                    var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("OPStudio."+asset)!;
                    ev.Response=env.CreateWebResourceResponse(stream,200,"OK","Content-Type: image/png\r\nCache-Control: no-cache");
                };
                core.WebMessageReceived+=Receive;
                core.NavigateToString(TextOf("index.html").Replace("/*APP_STYLE*/",TextOf("app.css")+"\n"+TextOf("workbench.css")));
                if(Test)await InspectUi();
                else if(Commands.Get(Args,"--out")!=null)await DumpLayout();
            }
            catch(Exception e){if(Test){File.WriteAllText(Path.Combine(Home,"error.txt"),e.ToString());Environment.ExitCode=1;Close();return;}MessageBox.Show(this,"启动失败，请确认已安装 Microsoft Edge WebView2 运行时。\n"+e.Message);Close();}
        };
    }

    void Log(string message)
    {
        var text=DateTime.Now.ToString("MM-dd HH:mm:ss")+"   "+message;
        logs.Insert(0,text);
        try {File.AppendAllText(logPath,text+Environment.NewLine);}catch(IOException){}
    }
    void Send(object state)=>view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(state,Engine.Json));
    void RefreshPage(string? notice=null)
    {
        Send(new {
            cards=cards.Select(c=>new {c.Slot,c.Original,c.Current,c.Conflict,backed=c.Backup!=null}),aliases=AliasPolicy.Names,
            notice,checkedAt,notes=release?.Notes,installerBytes=release?.Installer.Bytes,drives=Scanner.Drives(),
            candidates=found.Select(c=>new {name=c.Name,exe=c.Exe,reason=c.Reason}),
            selected,initial=Commands.Get(Args,"--page") switch {"2"=>4,"3"=>5,_=>0},
            profiles=Engine.Profiles.Select(x=>File.Exists(engine.Zip(x))),
            profileFiles=Engine.Profiles.Select(x=>new {x.Id,x.Title,x.Hash,x.Bytes}),
            scripts=games.Count>0?AvailableScripts(games[selected]):[],
            theme=look.Theme==1?1:0,version=VersionText,latest=release?.Version,
            upgrade=release!=null && Version.Parse(release.Version)>Version.Parse(VersionText),
            games=games.Select(g=>{
                var j=engine.Status(g.Exe);
                return new {exe=Path.GetFileName(g.Exe),pack=Math.Clamp(g.Pack,0,assets.Length-1),name=g.Title??Path.GetFileNameWithoutExtension(g.Exe),
                    script=g.Script,args=g.Args,profile=j?.Fsr?.Mode,
                    date=j?.Installed?.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),replaced=j?.Files.Count(f=>f.Original!=null),
                    dir=Path.GetDirectoryName(g.Exe),installed=j!=null,package=j?.Package,complete=j?.Complete,files=j?.Files.Count};
            }),
            packs=PackState(),
            logs=logs.Take(100)
        });
    }
    void ApplyRelease(Release data)
    {
        release=data;
        LoadPackages();
    }
    string[] AvailableScripts(Game g)
    {
        try {return engine.ScriptList(assets[g.Pack]);}catch{return [];}
    }
    bool Confirm(string msg)=>MessageBox.Show(this,msg,"OP工作台 · 请确认",MessageBoxButtons.YesNo,
        MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    async Task Fetch(Download item,string path,CancellationToken token)
    {
        long current=0,previous=0,last=0;
        double speed=0;
        var watch=Stopwatch.StartNew();
        using var timer=new System.Windows.Forms.Timer {Interval=160};
        void Tick()
        {
            var bytes=Math.Clamp(Interlocked.Read(ref current),0,item.Bytes);
            long now=watch.ElapsedMilliseconds;
            if(now-last>=500)
            {
                var delta=bytes-previous;
                var rate=delta*1000.0/(now-last);
                speed=previous==0||delta<=0?0:speed==0?rate:speed*.65+rate*.35;
                previous=bytes;last=now;
            }
            Send(new {progress=Math.Min(99,100*bytes/item.Bytes),current=bytes,total=item.Bytes,speed,verifying=bytes==item.Bytes});
        }
        timer.Tick+=(_,_)=>Tick();
        Tick();timer.Start();
        try
        {
            await Task.Run(()=>delivery.Fetch(item,path,(n,_)=>Interlocked.Exchange(ref current,n),token),token);
        }
        finally{timer.Stop();}
        token.ThrowIfCancellationRequested();
        Send(new {progress=100,current=item.Bytes,total=item.Bytes,speed=0,complete=true});
        await Task.Delay(260);
    }
    async void Receive(object? sender,CoreWebView2WebMessageReceivedEventArgs args)
    {
        if(Test)File.AppendAllText(Path.Combine(Home,"navigation.txt"),"消息 "+args.Source[..Math.Min(args.Source.Length,64)]+"\n");
        if(args.Source!="about:blank")return;
        using var data=JsonDocument.Parse(args.WebMessageAsJson);
        var request=data.RootElement;
        var action=request.GetProperty("action").GetString()??"";
        if(action=="icons")
        {
            bool candidates=request.GetProperty("candidates").GetBoolean();
            var names=candidates?found.Select(c=>c.Exe).ToArray():games.Select(g=>g.Exe).ToArray();
            var ids=request.GetProperty("ids").EnumerateArray().Select(x=>x.GetInt32()).Where(i=>i>=0&&i<names.Length).Distinct().Take(24).ToArray();
            try
            {
                var items=await Task.Run(()=>ids.Select(id=>new {id,exe=names[id],image=GameIcon(names[id])}).ToArray());
                if(!IsDisposed)Send(new {iconBatch=items,candidates});
            }
            catch(Exception){ /* 图标不可用时保留名称缩写。 */ }
            return;
        }
        if(action=="window"){WindowCommand(request.GetProperty("op").GetString()??"");return;}
        if(action=="cancel"){task?.Cancel();return;}
        if(action=="appearance")
        {
            look=new(Math.Clamp(request.GetProperty("theme").GetInt32(),0,1));
            try {Engine.Save(Preferences,look);}catch(IOException){Log("未能保存外观设置。");}
            return;
        }
        if(task!=null)return;
        task=new();
        var ct=task.Token;
        bool afterPreview=false;string? notice=null;
        try
        {
            var index=request.TryGetProperty("index",out var prop)?prop.GetInt32():0;
            var pack=assets[request.TryGetProperty("pack",out var packProp)?packProp.GetInt32():0];
            var game=games.ElementAtOrDefault(selected);
            if(action is not ("ready" or "pick" or "choose" or "backup"))
                Send(new {busy=true,checking=action=="check",downloading=action is "get" or "update",canCancel=action is "get" or "check" or "update" or "installAll" or "restoreAll" or "scan"});
            void SelectPack(Asset item)
            {
                if(game==null || engine.Status(game.Exe)!=null)return;
                games[selected]=game with {Pack=Array.IndexOf(assets,item),Script="none",Args=""};
                Engine.Save(Library,games);
            }
            switch(action)
            {
                case "scan":await Discover(request,ct);break;
                case "addFound":AddFound(request);break;
                case "ready":_ = StartupCheck();break;
                case "choose":SelectPack(pack);break;
                case "pick":if(index>=0 && index<games.Count)selected=index;break;
                case "add":
                    using(var dialog=new OpenFileDialog{Filter="游戏程序 (*.exe)|*.exe",Multiselect=true,Title="选择游戏主程序，不会运行所选文件"})
                    {
                        if(dialog.ShowDialog(this)!=DialogResult.OK)break;
                        foreach(var path in dialog.FileNames)
                        {
                            selected=games.FindIndex(x=>string.Equals(Path.GetDirectoryName(x.Exe),Path.GetDirectoryName(path),StringComparison.OrdinalIgnoreCase));
                            if(selected<0){selected=Engine.AddGame(games,path,Array.IndexOf(assets,pack));}
                        }
                        Engine.Save(Library,games);
                        Log("已更新游戏库。");
                    }
                    break;
                case "remove" when game!=null:
                    if(engine.Status(game.Exe)!=null)throw new IOException("请先还原当前目录。");
                    if(Confirm("仅从列表移除 "+game.Exe+"？"))
                    {
                        games.RemoveAt(selected);selected=0;Engine.Save(Library,games);
                    }
                    break;
                case "preview" when game!=null:
                    var preview=await Task.Run(()=>engine.Preview(game.Exe,pack));
                    afterPreview=true;
                    Send(new {preview});return;
                case "check":
                    ApplyRelease(await ReadCloud(ct));
                    Log("手动检查 · 当前 "+VersionText+"，云端 "+release!.Version+(Newer(release)?"，等待确认下载":"，无需下载"));
                    notice=Newer(release)?"update":"current";
                    break;
                case "gpuAlias":await ChangeName(request);break;
                case "removeCache":
                    var cached=assets.Concat(Engine.Profiles).Single(x=>x.Id==request.GetProperty("id").GetString());
                    if(cached.Hash!=request.GetProperty("hash").GetString())throw new IOException("资源已更新，请重新确认。");
                    engine.RemoveCache(cached);
                    Log("已移除下载缓存 · "+cached.Title+"，未改动游戏与备份");
                    break;
                case "get":
                    await DownloadAsset(request.TryGetProperty("id",out var rid)?rid.GetString()!:pack.Id,ct);
                    break;
                case "update":
                    await InstallUpgrade(request.GetProperty("version").GetString()!,ct);
                    break;
                case "backup":
                    Process.Start(new ProcessStartInfo(Directory.CreateDirectory(Path.Combine(Home,"backups")).FullName){UseShellExecute=true});
                    break;
                default:await Extra(action,request,game,pack,ct);break;
            }
        }
        catch(OperationCanceledException) when(action=="update" && ct.IsCancellationRequested)
        {
            Log("已暂停工作台更新，保留可续传的下载数据。");
            notice="paused";
        }
        catch(OperationCanceledException){Log("已取消或连接超时，未完成的下载可继续。");}
        catch(Exception e){Log(e.Message);if(Test){File.WriteAllText(Path.Combine(Home,"failure.txt"),e.ToString());return;}MessageBox.Show(this,e.Message,"OP工作台",MessageBoxButtons.OK,MessageBoxIcon.Information);}
        finally
        {
            task.Dispose();task=null;
            try{if(!afterPreview)RefreshPage(notice);}catch(Exception e){MessageBox.Show(this,"无法读取本地记录，请保留备份。\n"+e.Message);}
        }
    }
}
