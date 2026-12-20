using System.IO.Compression;
using System.Diagnostics;
using System.Text;

namespace OPStudio;

record Stamp(DateTime Created,DateTime Written,FileAttributes Attributes)
{
    public static Stamp Get(string p)=>new(File.GetCreationTimeUtc(p),File.GetLastWriteTimeUtc(p),File.GetAttributes(p));
    public void Apply(string p)
    {
        File.SetAttributes(p,FileAttributes.Normal);
        File.SetCreationTimeUtc(p,Created);
        File.SetLastWriteTimeUtc(p,Written);
        File.SetAttributes(p,Attributes & (FileAttributes.ReadOnly|FileAttributes.Hidden|FileAttributes.Archive|FileAttributes.System|FileAttributes.Normal));
    }
}
record Profile(string Mode,string? Original,Stamp? Meta,string Hash,string? Previous=null);
record ScriptJob(string File,string Args,string Dir,string Hash);
sealed partial class Engine
{
    public static readonly Asset[] Profiles=[
        new("default","FSR4Lite 默认档","payload_fsr4lite.zip",35785,"9466e5ab2f89840f8145934aed88d28aa057fa636ae2e293f24f6e4801ca643f"),
        new("alt","FSR4Lite 关闭伪 DLSS5","payload_fsr4lite_alt.zip",35780,"b344f9a95e803f10cd6290ecbf7798bd3a18c0ef7f17704ea99d2db05a02f412")
    ];
    public string Library=>Path.Combine(home,"games.json");
    string Catalog=>Path.Combine(home,"packages.json");
    public List<Asset> Custom()=> File.Exists(Catalog)?Read<List<Asset>>(Catalog):[];
    public Asset AddZip(string source,Asset[] known,bool allowUnknown=true)
    {
        var size=new FileInfo(source).Length;
        var hash=Digest(source);
        var item=known.Concat(Profiles).Concat(Custom()).FirstOrDefault(x=>x.Hash==hash);
        if(item==null)
        {
            if(!allowUnknown)throw new InvalidDataException("不是已知的完整资源包。");
            item=new("local-"+hash,Path.GetFileNameWithoutExtension(source),Path.GetFileName(source),size,hash);
            using var file=File.OpenRead(source);
            using var zip=Open(file,item);
            Entries(zip,Path.Combine(Cache,"inspect"));
        }
        Import(source,[item]);
        if(item.Id.StartsWith("local-"))
        {
            var list=Custom();
            if(list.All(a=>a.Hash!=hash)){list.Add(item);Save(Catalog,list);}
        }
        return item;
    }

    public void ImportOriginal(string path,Action<string> log)
    {
        using var src=File.OpenRead(path);
        if(src.Length!=1525730067 || Digest(src)!="a98c7a849caff91be2599d7cb9154fc8ac67093cbae9f12826bbaaf627e2b447")
            throw new InvalidDataException("仅支持核验过的 v6.6.4 将军加强版 Plus 原始 EXE。");
        long[] offsets=[9907084,201159964,1390113228,1390149020];
        int n=0;
        foreach(var item in Asset.Builtins.Concat(Profiles))
        {
            src.Position=offsets[n++];
            string tmp=Zip(item)+".extract";
            try
            {
                using(var output=File.Create(tmp))
                {
                    var buf=new byte[1024*1024];
                    for(long left=item.Bytes;left>0;)
                    {
                        int count=src.Read(buf,0,(int)Math.Min(buf.Length,left));
                        if(count==0)throw new EndOfStreamException();
                        output.Write(buf,0,count);left-=count;
                    }
                }
                if(Digest(tmp)!=item.Hash)throw new InvalidDataException("内置包校验失败");
                File.Move(tmp,Zip(item),true);log("已导入 "+item.Title);
            }
            finally{File.Delete(tmp);}
        }
    }
    static void RemoveFile(string path)
    {
        File.SetAttributes(path,File.GetAttributes(path)&~FileAttributes.ReadOnly);
        File.Delete(path);
    }
    public void SetProfile(string exe,string mode)
    {
        CheckRoot(exe,false);
        var j=Status(exe)??throw new InvalidOperationException("请先安装组件。");
        if(!j.Complete && mode!="off")throw new InvalidOperationException("请先处理未完成的恢复。");
        string path=Safe(Root(exe),"OptiScaler.ini"), backup=Safe(Store(exe),j.Folder+"/fsr-original.ini");
        string? current=File.Exists(path)?Digest(path):null;
        var old=j.Fsr;
        if(mode=="off")
        {
            if(old==null)return;
            if(current!=old.Original)
            {
                if(current!=old.Hash && current!=old.Previous)throw new IOException("配置已被外部修改，保留当前文件与首次备份。");
                if(old.Original!=null)
                {
                    using var file=File.OpenRead(backup);
                    Replace(file,path,old.Original,current);
                }
                else if(current!=null)RemoveFile(path);
            }
            if(old.Original!=null)old.Meta?.Apply(path);
            Save(Record(exe),j with {Fsr=null});
            if(File.Exists(backup))RemoveFile(backup);
            return;
        }
        if(mode=="no_fake_dlss5")mode="alt";
        var profile=Profiles.FirstOrDefault(x=>x.Id==mode)??throw new InvalidDataException("档位无效。");
        if(!File.Exists(Zip(profile)))throw new IOException("请在资源页下载 "+profile.Title+"。");
        using var raw=File.OpenRead(Zip(profile));
        using var zip=Open(raw,profile);
        using var ini=zip.GetEntry("OptiScaler.ini")!.Open();
        using var bytes=new MemoryStream();
        ini.CopyTo(bytes);bytes.Position=0;
        var hash=Digest(bytes);bytes.Position=0;
        if(old!=null && current!=old.Hash && current!=old.Previous)throw new IOException("档位配置已被其他程序修改，请保留修改后再处理。");
        if(old==null && current!=null)
        {
            if(File.Exists(backup))File.Move(backup,backup+"."+Guid.NewGuid().ToString("N"));
            File.Copy(path,backup);
            if(Digest(backup)!=current)throw new IOException("原配置备份未通过校验");
        }
        var next=old==null?new Profile(mode,current,current==null?null:Stamp.Get(path),hash,current)
            :old with {Mode=mode,Hash=hash,Previous=current};
        Save(Record(exe),j with {Fsr=next});
        Replace(bytes,path,hash,current);
        Save(Record(exe),j with {Fsr=next with {Previous=hash}});
    }

    static string[] Scripts(IEnumerable<ZipArchiveEntry> files)=>files.Select(e=>e.FullName)
        .Where(IsScript).OrderBy(n=>n.Length).ToArray();
    static bool IsScript(string name)=>Path.GetExtension(name).ToLowerInvariant() is ".bat" or ".cmd" or ".exe";
    public string[] ScriptList(Asset asset)
    {
        if(!File.Exists(Zip(asset)))return [];
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var zip=ZipFile.Open(Zip(asset),ZipArchiveMode.Read,Encoding.GetEncoding(936));
        return Scripts(zip.Entries);
    }
    public ScriptJob? Script(Game game)
    {
        if(game.Script is "none" or "")return null;
        CheckRoot(game.Exe,false);
        var j=Status(game.Exe)??throw new IOException("未安装");
        if(!j.Complete)throw new IOException("安装未完成");
        var root=Root(game.Exe);
        var name=game.Script;
        bool external=Path.IsPathFullyQualified(name);
        if(name=="auto")
        {
            var items=j.Files.Where(x=>IsScript(x.Path)).Select(x=>x.Path).ToArray();
            name=items.FirstOrDefault(x=>System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(x),"安装|setup|install",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                ??items.FirstOrDefault(x=>!x.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))??"";
            if(name=="")return null;
        }
        if(!IsScript(name))throw new IOException("请选择 BAT、CMD 或 EXE。");
        string path=external?Path.GetFullPath(name):Safe(root,name);
        if(!File.Exists(path)||path.StartsWith(@"\\") || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("所选脚本不可用。");
        var hash=Digest(path);
        if(!external && !j.Files.Any(c=>c.Path.Equals(name,StringComparison.OrdinalIgnoreCase)&&c.Hash==hash))
            throw new IOException("包内脚本缺失或内容已变更。");
        return new(path,game.Args,external?Path.GetDirectoryName(path)!:root,hash);
    }

    public async Task<int> RunTracked(string exe,ScriptJob job)
    {
        var j=Status(exe)!;
        var root=Root(exe);
        var existing=j.Files.Where(c=>{
            var path=Safe(root,c.Path);
            return File.Exists(path)&&Digest(path)==c.Hash;
        }).ToHashSet();
        var result=await RunScript(job);
        // 只跟踪部署清单内由此次脚本修改的文件，避免接管游戏存档。
        for(int i=0;i<j.Files.Count;i++)
        {
            var c=j.Files[i];
            if(!existing.Contains(c))continue;
            var path=Safe(root,c.Path);
            if(File.Exists(path))j.Files[i]=c with {Hash=Digest(path)};
        }
        Save(Record(exe),j);
        return result;
    }
    public static async Task<int> RunScript(ScriptJob job)
    {
        if(Digest(job.File)!=job.Hash)throw new IOException("脚本已变动。");
        bool cmd=!job.File.EndsWith(".exe",StringComparison.OrdinalIgnoreCase);
        if(cmd&&(job.File.IndexOfAny(['%','"','\n','\r'])>=0 || job.Args.IndexOfAny(['%','!','&','|','<','>','^','\n','\r'])>=0))
            throw new IOException("批处理路径或参数含命令控制符。");
        var start=new ProcessStartInfo
        {
            FileName=cmd?Path.Combine(Environment.SystemDirectory,"cmd.exe"):job.File,
            WorkingDirectory=job.Dir,UseShellExecute=false,
            Arguments=cmd?"/d /v:off /s /c \"\""+job.File+"\" "+job.Args+"\"":job.Args
        };
        using var p=Process.Start(start)??throw new IOException("未能启动脚本");
        await p.WaitForExitAsync();
        return p.ExitCode;
    }
    public static int AddGame(List<Game> games,string path,int pack=0)
    {
        string full=Path.GetFullPath(path.Trim().Trim('"'));
        CheckRoot(full,true);
        int existing=games.FindIndex(x=>Root(x.Exe).Equals(Root(full),StringComparison.OrdinalIgnoreCase));
        if(existing>=0)return existing;
        games.Add(new(full,pack));return games.Count-1;
    }
}
