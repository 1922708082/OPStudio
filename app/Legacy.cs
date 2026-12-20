using System.Text.Json;
using System.Text;
using System.Security.Cryptography;

namespace OPStudio;
sealed partial class Engine
{
    static string Str(JsonElement element,string key)=>element.ValueKind==JsonValueKind.Object&&element.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()!:"";
    static bool Flag(JsonElement element,string key)=>element.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.True;
    static JsonElement[] Items(JsonElement element,string key)=>element.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.Array?v.EnumerateArray().ToArray():[];
    static string[] Strings(JsonElement el,string key)=>Items(el,key).Select(x=>x.GetString()!).ToArray();
    static string LegacyId(string root)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToLowerInvariant().Replace('/','\\'))))[..16];
    static string Norm(string path)=>path.Replace('\\','/');
    static readonly StringComparer Ignore=StringComparer.OrdinalIgnoreCase;
    static string FindBackup(string source,string root,JsonElement record)
    {
        var original=Str(record,"backup_dir");
        string folder=Path.GetFileName(Path.GetDirectoryName(original.TrimEnd('\\','/'))??"");
        var id=LegacyId(root)[..8];
        if(!folder.EndsWith("_"+id,StringComparison.OrdinalIgnoreCase))
        {
            var payloads=Safe(source,"payloads");
            folder=Path.GetFileName(Directory.EnumerateDirectories(payloads,"*_"+id).Single());
        }
        var backup=Safe(source,"payloads/"+folder+"/backup");
        if(!Directory.Exists(backup))throw new IOException("缺少原始备份 "+folder);
        return backup;
    }
    public List<string> LegacyTargets(string source)
    {
        var targets=new List<string>();
        var file=Safe(source,"records.json");
        if(File.Exists(file))targets.AddRange(Read<Dictionary<string,JsonElement>>(file).Values.Select(r=>Str(r,"game_path")));
        var library=Safe(source,"games.json");
        if(File.Exists(library))targets.AddRange(Read<JsonElement[]>(library).Select(r=>Str(r,"dir")));
        return targets.Distinct(Ignore).ToList();
    }
    public List<string> Migrate(string source,List<Game> games)
    {
        var log=new List<string>();
        var library=Safe(source,"games.json");
        var rows=File.Exists(library)?Read<JsonElement[]>(library):[];
        var file=Safe(source,"records.json");
        var records=File.Exists(file)?Read<Dictionary<string,JsonElement>>(file):new();
        var catalog=Safe(source,"packages.json");
        var packages=File.Exists(catalog)?Read<JsonElement[]>(catalog):[];
        foreach(var target in LegacyTargets(source))
        {
            try
            {
                if(!Path.IsPathFullyQualified(target)||target.StartsWith(@"\\")||!Directory.Exists(target))throw new IOException("游戏目录不可用");
                string root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
                var row=rows.FirstOrDefault(g=>Ignore.Equals(Str(g,"dir").TrimEnd('\\'),root));
                var exe=Str(row,"exe");
                if(!Path.IsPathFullyQualified(exe) || !Ignore.Equals(Root(exe),root) || !File.Exists(exe))
                {
                    var candidates=games.Where(g=>Ignore.Equals(Root(g.Exe),root)).Select(g=>g.Exe).ToArray();
                    if(candidates.Length==0)candidates=Directory.GetFiles(root,"*.exe");
                    if(candidates.Length!=1)throw new IOException("无法确定主程序，请先手动添加");
                    exe=candidates[0];
                }
                CheckRoot(exe,true);
                if(Status(exe)!=null){log.Add("已管理，跳过 "+exe);continue;}
                var pair=records.FirstOrDefault(r=>Ignore.Equals(Str(r.Value,"game_path").TrimEnd('\\'),root));
                var r=pair.Value;
                string pkg=Str(row,"pkg");
                if(pkg=="")pkg=Str(r,"package_id");
                int index=pkg=="__builtin_master__"?1:0;
                var legacyPackage=packages.FirstOrDefault(p=>Str(p,"id")==pkg);
                string zip=Str(legacyPackage,"path");
                if(zip=="")zip=Str(r,"package_path");
                if(Path.IsPathFullyQualified(zip)&& !zip.StartsWith(@"\\") && File.Exists(zip)&&Path.GetExtension(zip).Equals(".zip",StringComparison.OrdinalIgnoreCase))
                {
                    var asset=AddZip(zip,Asset.Builtins);
                    index=Array.FindIndex(Asset.Builtins.Concat(Custom()).ToArray(),a=>a.Hash==asset.Hash);
                }
                var current=AddGame(games,exe,Math.Max(0,index));
                if(r.ValueKind==JsonValueKind.Object)
                {
                    if(!Ignore.Equals(pair.Key,LegacyId(root)))throw new IOException("目录标识不匹配");
                    MigrateRecord(exe,FindBackup(source,root,r),r);
                }
                Save(Library,games);
                log.Add("已导入 "+exe+"，脚本需重新确认");
            }
            catch(Exception e){log.Add("未完全导入 "+target+" · "+e.Message);}
        }
        return log;
    }

    void MigrateRecord(string exe,string from,JsonElement r)
    {
        var root=Root(exe);
        var originals=Items(r,"backups").ToDictionary(x=>Norm(Str(x,"rel")),x=>Norm(Str(x,"backup")),Ignore);
        var tree=Items(r,"tree_snapshot").Where(x=>!Flag(x,"d")).ToDictionary(x=>Norm(Str(x,"p")),Ignore);
        var files=Strings(r,"installed_files").Select(Norm).Concat(originals.Keys).Distinct(Ignore).ToArray();
        if(files.Length==0)throw new IOException("原安装记录没有文件清单。");
        var folder=Guid.NewGuid().ToString("N");
        var backup=Directory.CreateDirectory(Path.Combine(Store(exe),folder)).FullName;
        var list=new List<Change>();
        foreach(var name in files)
        {
            var path=Safe(root,name);
            if(Ignore.Equals(path,exe))throw new IOException("旧记录试图处理主程序");
            string? original=null;
            Stamp? meta=null;
            tree.TryGetValue(name,out var snap);
            if(originals.TryGetValue(name,out var rel)||snap.ValueKind==JsonValueKind.Object)
            {
                var source=Safe(from,"files/"+(rel??name));
                if(!File.Exists(source))source=Safe(from,"tree/"+name);
                if(!File.Exists(source))throw new IOException("缺少原件 "+name);
                var dest=Path.Combine(backup,list.Count.ToString());
                File.Copy(source,dest);
                original=Digest(source);
                string expected=Str(snap,"h");
                if(original!=Digest(dest)||(expected.Length==64&&!Ignore.Equals(original,expected)))throw new IOException("备份摘要异常 "+name);
                meta=Stamp.Get(source);
            }
            list.Add(new(name,File.Exists(path)?Digest(path):"",original,meta));
        }
        var dirs=Strings(r,"created_dirs").Select(Norm).ToList();
        foreach(var d in dirs)Safe(root,d);
        Profile? profile=null;
        if(Flag(r,"fsr4lite_enabled"))
        {
            var path=Safe(root,"OptiScaler.ini");
            string? old=null;
            Stamp? meta=null;
            if(!Flag(r,"fsr4lite_backup_absent"))
            {
                var src=Safe(from,"fsr4lite/OptiScaler.ini");
                var dest=Path.Combine(backup,"fsr-original.ini");
                File.Copy(src,dest);
                old=Digest(src);meta=Stamp.Get(src);
                if(old!=Digest(dest))throw new IOException("配置备份损坏");
            }
            var current=Digest(path);
            profile=new(Str(r,"fsr4lite_profile") is "alt" or "no_fake_dlss5"?"alt":"default",old,meta,current,current);
            int i=list.FindIndex(x=>Ignore.Equals(x.Path,"OptiScaler.ini"));
            if(i>=0)list[i]=list[i] with {Hash=old??""};
        }
        var nameOfPackage=Str(r,"package_name");
        Save(Record(exe),new Journal(exe,nameOfPackage==""?"旧版数据包":nameOfPackage,list,dirs,true,folder,
            DateTimeOffset.TryParse(Str(r,"installed_at"),out var installed)?installed:null,profile,true));
    }
}
