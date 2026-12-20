using System.Text.Json;

namespace OPStudio;
static class Commands
{
    public static string? Get(string[] args,string key)
    {
        var pos=Array.FindIndex(args,x=>x.Equals(key,StringComparison.OrdinalIgnoreCase));
        return pos>=0 && pos+1<args.Length?args[pos+1]:null;
    }
    public static bool IsCli(string[] args)=>args.Any(x=>x is "--selfcheck" or "--install" or "--uninstall" or "--preview" or "--fsr4lite" or "--add-package" or "--packages" or "--list" or "--import-legacy" or "--import-original");
    public static async Task<int> Run(string[] args,string home,Action<string> output)
    {
        var e=new Engine(home);
        string? Arg(string k)=>Get(args,k);
        bool Has(string k)=>args.Contains(k);
        var games=File.Exists(e.Library)?Engine.Read<List<Game>>(e.Library):[];
        var packages=Asset.Builtins.Concat(e.Custom()).ToArray();
        if(Has("--selfcheck"))
        {
            output("OP工作台 · "+home);
            foreach(var a in packages.Concat(Engine.Profiles))
                output(a.Title+" · "+(!File.Exists(e.Zip(a))?"未缓存":Engine.Digest(e.Zip(a))==a.Hash?"校验通过":"校验失败"));
            return 0;
        }
        if(Arg("--import-original") is string original){e.ImportOriginal(original,output);return 0;}
        if(Arg("--import-legacy") is string old)
        {
            var results=e.Migrate(old,games);
            results.ForEach(output);
            return results.Any(x=>x.StartsWith("未完全"))?2:0;
        }
        if(Has("--list")){foreach(var g in games)output(g.Exe+" · "+(e.Status(g.Exe)?.Package??"未安装"));return 0;}
        if(Has("--packages")){foreach(var p in packages)output(p.Id+" · "+p.Title);return 0;}
        if(Arg("--add-package") is string file){output(e.AddZip(file,packages).Id);return 0;}
        var target=Arg("--fsr4-game")??Arg("--install")??Arg("--preview")??Arg("--uninstall")??throw new IOException("缺少游戏路径。");
        var exe=Path.GetFullPath(target);
        if(Directory.Exists(exe))
        {
            var dir=Path.TrimEndingDirectorySeparator(exe);
            exe=games.FirstOrDefault(g=>string.Equals(Path.GetDirectoryName(g.Exe),dir,StringComparison.OrdinalIgnoreCase))?.Exe
                ??Directory.GetFiles(dir,"*.exe").SingleOrDefault()??throw new IOException("需要明确的游戏 EXE。");
        }
        if(Arg("--fsr4lite") is string mode)
        {
            if(mode=="on")e.SetProfile(exe,Arg("--fsr4-profile")??"default");
            else if(mode=="off")e.SetProfile(exe,"off");
            else if(mode!="status")throw new IOException("参数应为 on / off / status");
            output(e.Status(exe)?.Fsr?.Mode??"off");return 0;
        }
        if(Has("--uninstall"))
        {
            var pending=e.Restore(exe);
            output("还原待处理 "+pending.Count);pending.ForEach(output);
            return pending.Count==0?0:2;
        }
        var id=Arg("--package") switch {"__builtin_master__"=>"master","__builtin__" or null=>"stable",var s=>s};
        var asset=Arg("--payload") is string path?e.AddZip(path,packages):packages.First(x=>x.Id==id);
        if(Engine.Profiles.Any(p=>p.Id==asset.Id))throw new IOException("请用 --fsr4lite 切换配置。");
        var plan=e.Preview(exe,asset);
        output(JsonSerializer.Serialize(plan,Engine.Json));
        if(Has("--preview"))return 0;
        int index=Engine.AddGame(games,exe);
        int pack=Array.FindIndex(Asset.Builtins.Concat(e.Custom()).ToArray(),p=>p.Hash==asset.Hash);
        string script=Has("--no-run-bat")?"none":Arg("--script")??"none";
        var game=games[index] with {Pack=pack,Script=script,Args=Arg("--script-args")??""};
        if(e.Status(exe)==null)
        {
            games[index]=game;
            Engine.Save(e.Library,games);
            e.Install(exe,asset,plan,long.TryParse(Arg("--max-backup-mb"),out var limit)?checked(limit*1048576):0);
        }
        if(e.Script(game) is ScriptJob job)
        {
            output("运行 "+job.File);
            int code=await e.RunTracked(game.Exe,job);
            output("退出码 "+code);return code;
        }
        output("已安装 "+asset.Title);
        return 0;
    }
}
