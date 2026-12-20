using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OPStudio;

static class Advanced
{
    public static async Task Check(string root,string? assets,Action<bool,string> assert)
    {
        string Temp(string name)=>Directory.CreateDirectory(Path.Combine(root,name)).FullName;
        string home=Temp("独立测试数据");
        var engine=new Engine(home);
        string games=Temp("模拟库");
        string Create(string name,string marker)
        {
            var folder=Temp(Path.Combine("模拟库",name));
            File.WriteAllText(Path.Combine(folder,marker),"标记");
            string path=Path.Combine(folder,Path.GetFileName(name)+".exe");
            File.WriteAllText(path,"样例");
            return path;
        }
        var exe=Create(@"steamapps\common\极光\Binaries\Win64","Aurora-Win64-Shipping.exe");
        var game2=Create("幻境","UnityPlayer.dll");
        var game3=Create("山海","steam_api64.dll");
        File.WriteAllText(Path.Combine(games,"launcher.exe"),"忽略");
        Create("Windows","steam_api.dll");
        var found=Scanner.Find([games,games],[],_=>{},default);
        assert(found.Count==3&&found.Any(c=>c.Exe.EndsWith("Shipping.exe")&&c.Name=="极光"),"优先游戏本体，跳过系统与启动器，按目录去重");
        assert(Scanner.Find([games],[game2,game3],_=>{},default).Count==1,"已添加游戏过滤");
        using var cancel=new CancellationTokenSource();
        try{Scanner.Find([games],[],_=>cancel.Cancel(),cancel.Token);throw new Exception("扫描未取消");}
        catch(OperationCanceledException){assert(true,"中途取消扫描");}
        var scriptZip=Path.Combine(root,"脚本测试.zip");
        using(var z=ZipFile.Open(scriptZip,ZipArchiveMode.Create))
        {
            var entry=z.CreateEntry("setup.cmd");
            using(var s=entry.Open())s.Write("@echo off\r\necho %1>test-result.txt\r\nexit /b 0\r\n"u8);
            using(var s=z.CreateEntry("test-result.txt").Open())s.Write("initial"u8);
        }
        var custom=engine.AddZip(scriptZip,Asset.Builtins);
        var plan=engine.Preview(exe,custom);
        assert(plan.Scripts.Single()=="setup.cmd"&&engine.Custom().Single().Id==custom.Id,"第三方 ZIP 持久化及包内脚本列表");
        engine.Install(exe,custom,plan);
        var job=engine.Script(new Game(exe,2,"auto","OP-Test"))!;
        assert(job.File.EndsWith("setup.cmd")&&engine.Script(new Game(exe,2,"none"))==null,"脚本自动识别与禁用");
        assert(await engine.RunTracked(exe,job)==0 && File.ReadAllText(Path.Combine(Path.GetDirectoryName(exe)!,"test-result.txt")).Trim()=="OP-Test","运行自编的无害 CMD 样例及参数");
        assert(engine.Restore(exe).Count==0,"还原脚本更改的已部署文件");
        string legacy=Temp("旧版");
        string dir=Path.GetDirectoryName(game2)!;
        string key=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(dir.ToLowerInvariant())))[..16];
        var backup=Temp(Path.Combine("旧版","payloads","幻境_"+key[..8],"backup"));
        Directory.CreateDirectory(Path.Combine(backup,"files"));
        File.WriteAllText(Path.Combine(backup,"files","old.ini"),"旧原件");
        File.WriteAllText(Path.Combine(dir,"old.ini"),"被覆盖");
        File.WriteAllText(Path.Combine(dir,"extra.txt"),"新文件");
        Engine.Save(Path.Combine(legacy,"games.json"),new[]{new{dir,exe=game2,pkg="__builtin_master__"}});
        var record=new {game_path=dir,backup_dir=backup,installed_files=new[]{"old.ini","extra.txt"},backups=new[]{new{rel="old.ini",backup="old.ini"}},package_name="迁移测试"};
        Engine.Save(Path.Combine(legacy,"records.json"),new Dictionary<string,object>{{key,record}});
        var library=new List<Game>();
        var messages=engine.Migrate(legacy,library);
        assert(library.Single().Pack==1&&engine.Status(game2)?.Legacy==true,"6.6.4 游戏库、备份与资源映射迁移");
        assert(engine.Restore(game2).Count==0&&File.ReadAllText(Path.Combine(dir,"old.ini"))=="旧原件"&&File.Exists(Path.Combine(backup,"files","old.ini")),"迁移恢复及旧版备份留存");
        if(assets==null)return;
        foreach(var profile in Engine.Profiles)engine.AddZip(Path.Combine(assets,profile.File),Asset.Builtins);
        string ini=Path.Combine(dir,"OptiScaler.ini");
        foreach(bool existed in new[]{true,false})
        {
            if(existed)File.WriteAllText(ini,"原配置");
            else File.Delete(ini);
            engine.Install(game2,custom,engine.Preview(game2,custom));
            engine.SetProfile(game2,"default");string first=Engine.Digest(ini);
            engine.SetProfile(game2,"alt");string second=Engine.Digest(ini);
            engine.SetProfile(game2,"default");
            assert(first!=second&&Engine.Digest(ini)==first,"FSR4Lite 双档互切，原配置存在="+existed);
            engine.SetProfile(game2,"off");
            assert(existed?File.ReadAllText(ini)=="原配置":!File.Exists(ini),"FSR4Lite 首次备份还原，原配置存在="+existed);
            engine.SetProfile(game2,"default");
            assert(engine.Restore(game2).Count==0&&(existed?File.ReadAllText(ini)=="原配置":!File.Exists(ini)),"卸载先撤档，原配置存在="+existed);
        }
        string original=Path.Combine(dir,"dxgi.dll");
        File.WriteAllText(original,"应还原的原件");
        File.SetAttributes(original,FileAttributes.ReadOnly);
        foreach(var asset in Asset.Builtins)
        {
            var other=new Engine(Path.Combine(root,"data"));
            var p=other.Preview(game2,asset);
            other.Install(game2,asset,p);
            File.WriteAllText(Path.Combine(dir,"游戏运行新增.sav"),"新存档");
            assert(other.Status(game2)!.Files.Count==p.Count,asset.Title+" 完整部署，不运行脚本或 DLL");
            other.SetProfileIfAvailable(game2,assets);
            var pending=other.Restore(game2);
            assert(pending.Count==0&&File.ReadAllText(original)=="应还原的原件"&&File.GetAttributes(original).HasFlag(FileAttributes.ReadOnly)&&File.Exists(Path.Combine(dir,"游戏运行新增.sav")),asset.Title+" 还原原件、只读属性及存档保护");
        }
        File.SetAttributes(original,FileAttributes.Normal);
    }
    static void SetProfileIfAvailable(this Engine engine,string exe,string dir)
    {
        foreach(var a in Engine.Profiles)engine.AddZip(Path.Combine(dir,a.File),Asset.Builtins);
        engine.SetProfile(exe,"default");
        engine.SetProfile(exe,"alt");
    }
}
