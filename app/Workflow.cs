using System.Diagnostics;
using System.Text.Json;

namespace OPStudio;
sealed partial class Shell
{
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,string?> icons=new(StringComparer.OrdinalIgnoreCase);
    string? GameIcon(string exe)
    {
        if(icons.TryGetValue(exe,out var known))return known;
        if(!Path.IsPathFullyQualified(exe)||exe.StartsWith(@"\\")||!File.Exists(exe))return null;
        try
        {
            using var ico=Icon.ExtractAssociatedIcon(exe);
            using var bmp=ico!.ToBitmap();
            using var data=new MemoryStream();
            bmp.Save(data,System.Drawing.Imaging.ImageFormat.Png);
            return icons[exe]="data:image/png;base64,"+Convert.ToBase64String(data.ToArray());
        }
        catch{return icons[exe]=null;}
    }
    void LoadPackages()
    {
        assets=(release?.Resources==null?Asset.Builtins:Asset.Builtins.Select(a=>{
            var r=release.Resources.FirstOrDefault(x=>x.Id==a.Id);
            return r==null?a:new Asset(a.Id,r.Title,a.File,r.Download.Bytes,r.Download.Hash);
        })).Concat(engine.Custom()).ToArray();
    }
    void OpenFolder(string dir)
    {
        if(!Directory.Exists(dir))throw new DirectoryNotFoundException(dir);
        Process.Start(new ProcessStartInfo(dir){UseShellExecute=true});
    }

    async Task<bool> ScriptFor(Game game)
    {
        if(game.Script=="none")return false;
        var job=await Task.Run(()=>engine.Script(game));
        if(job==null){Log("未识别到安装脚本。");return false;}
        if(!Confirm("脚本会以当前用户身份运行，可能改动游戏目录以外的文件。请只运行可信程序。\n\n"+job.File+
            "\n参数 "+job.Args+"\n工作目录 "+job.Dir+"\nSHA-256 "+job.Hash+"\n\n确认执行？"))return false;
        Log("启动脚本 "+job.File);
        var code=await Task.Run(()=>engine.RunTracked(game.Exe,job));
        Log("脚本退出码 "+code);
        if(code!=0)throw new IOException("文件已部署，脚本退出码 "+code+"，请查看日志。");
        return true;
    }
    async Task ProfileFor(Game game,string mode)
    {
        string msg=mode=="off"?"关闭 FSR4Lite 并恢复首次启用前的配置":mode=="alt"?"启用 FSR4Lite 关闭伪 DLSS5 档":"启用 FSR4Lite 默认档";
        if(!Confirm(msg+"？\n"+game.Exe+"\n首次启用会保存 OptiScaler.ini，切换不会覆盖首次备份。"))return;
        await Task.Run(()=>engine.SetProfile(game.Exe,mode));
        Log(msg+" · "+game.Exe);
    }
    async Task Operate(string action,CancellationToken ct)
    {
        bool install=action.StartsWith("install"),all=action.EndsWith("All");
        var targets=(all?games:[games[selected]]).Where(g=>(engine.Status(g.Exe)==null)==install).ToList();
        if(targets.Count==0)throw new IOException("没有符合条件的游戏。");
        string label=install?"安装":"还原";
        if(all&&!Confirm("批量"+label+" "+targets.Count+" 个游戏？请先退出游戏。\n"+
            string.Join("\n",targets.Take(12).Select(g=>g.Exe))+"\n可在游戏之间取消。"))return;
        int failed=0;
        foreach(var g in targets)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                Send(new {stage=label+" · "+Path.GetFileName(g.Exe)});
                var status=engine.Status(g.Exe);
                if(install)
                {
                    var a=assets[g.Pack];
                    if(!File.Exists(engine.Zip(a)))throw new IOException("请先下载 "+a.Title);
                    var p=await Task.Run(()=>engine.Preview(g.Exe,a));
                    if(!all||p.Replace>0||a.Id.StartsWith("local-"))
                    {
                        string summary=$"{g.Exe}\n{a.Title} · {p.Bytes/1e6:N1} MB\n新增 {p.Count-p.Replace} 个，覆盖并备份 {p.Replace} 个。\n"+string.Join("\n",p.Examples.Take(8));
                        if(!Confirm(summary+"\n请关闭游戏，勿用于有反作弊限制的游戏。确认继续？"))continue;
                    }
                    ct.ThrowIfCancellationRequested();
                    await Task.Run(()=>engine.Install(g.Exe,a,p));
                    Log("已部署 "+a.Title+" · "+g.Exe);
                    if(await ScriptFor(g)&&a.Id=="master"&&File.Exists(engine.Zip(Engine.Profiles[0])))
                        await ProfileFor(g,"default");
                }
                else
                {
                    if(!all||status!.Legacy)
                    {
                        string reminder=status!.Legacy?"旧版缺少各文件安装时的完整摘要。将以导入时的内容为准，先确认这些文件属于旧版，再继续。\n":"";
                        if(!Confirm(reminder+g.Exe+"\n还原原件，移除工具新增且未修改的文件。请先关闭游戏。"))continue;
                    }
                    var pending=await Task.Run(()=>engine.Restore(g.Exe));
                    Log("还原 "+g.Exe+" · 待处理 "+pending.Count);
                    if(pending.Count>0)throw new IOException("保留冲突及备份 "+string.Join("、",pending.Take(6)));
                }
            }
            catch(Exception e) when(e is not OperationCanceledException)
            {
                failed++;
                Log(g.Exe+" · "+e.Message);
                if(!all)throw;
            }
        }
        if(all)MessageBox.Show(this,"已结束批量"+label+"，异常 "+failed+" 项。详情见操作记录。");
    }

    async Task Extra(string action,JsonElement req,Game? game,Asset pack,CancellationToken ct)
    {
        string Value(string name)=>req.TryGetProperty(name,out var s)?s.GetString()??"":"";
        void Update(Game g){games[selected]=g;Engine.Save(Library,games);}
        switch(action)
        {
            case "context":
                var target=games[req.GetProperty("index").GetInt32()];
                OpenFolder(Value("folder")=="backup"?engine.Store(target.Exe):Path.GetDirectoryName(target.Exe)!);break;
            case "refresh":cards=GpuNames.List();icons.Clear();LoadPackages();Log("已刷新游戏和资源状态");break;
            case "install" or "restore" or "installAll" or "restoreAll":await Operate(action,ct);break;
            case "paste":
                int before=games.Count;
                foreach(var path in Value("text").Split(['\r','\n'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))
                    try{selected=Engine.AddGame(games,path,Array.IndexOf(assets,pack));}
                    catch(Exception e){Log("跳过 "+path+" · "+e.Message);}
                Engine.Save(Library,games);Log("已新增 "+(games.Count-before)+" 个游戏目录");break;
            case "folder" when game!=null:OpenFolder(Path.GetDirectoryName(game.Exe)!);break;
            case "localBackup" when game!=null:OpenFolder(engine.Store(game.Exe));break;
            case "profile" when game!=null:await ProfileFor(game,Value("mode"));break;
            case "script" when game!=null:
                string name=Value("name");
                if(name=="external")
                {
                    using var dlg=new OpenFileDialog{Filter="选择可信脚本|*.bat;*.cmd;*.exe"};
                    if(dlg.ShowDialog(this)!=DialogResult.OK)return;
                    name=dlg.FileName;
                }
                else if(name is not ("none" or "auto")&&!engine.ScriptList(pack).Contains(name))throw new IOException("包内没有该脚本。");
                Update(game with {Script=name,Args=Value("args")});break;
            case "args" when game!=null:Update(game with {Args=Value("args")});break;
            case "run" when game!=null:await ScriptFor(game);break;
            case "migrate":
                using(var dlg=new FolderBrowserDialog{Description="选择旧版的 OP安装控制台_备份 文件夹",UseDescriptionForTitle=true})
                {
                    if(dlg.ShowDialog(this)!=DialogResult.OK)return;
                    var dir=dlg.SelectedPath;
                    var targets=engine.LegacyTargets(dir);
                    if(targets.Count==0)throw new IOException("未找到旧记录。");
                    if(!Confirm("请只导入自己可信的备份。将复制原件并建立新的恢复记录，不更改旧文件。请检查目录。\n"+
                        string.Join("\n",targets.Take(12))+"\n共 "+targets.Count+" 个目录。继续？"))return;
                    var lines=await Task.Run(()=>engine.Migrate(dir,games));
                    lines.ForEach(Log);LoadPackages();
                    MessageBox.Show(this,"已检查 "+lines.Count+" 项，未完全导入 "+lines.Count(l=>l.StartsWith("未完全"))+" 项。请查看操作记录。");
                }
                break;
        }
    }
}
