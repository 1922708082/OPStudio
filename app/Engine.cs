using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OPStudio;

record Game(string Exe,int Pack=0,string Script="none",string Args="",string? Title=null);
record Change(string Path, string Hash, string? Original, Stamp? Meta=null);
record Journal(string Exe, string Package, List<Change> Files, List<string> Dirs, bool Complete, string Folder, DateTimeOffset? Installed=null, Profile? Fsr=null, bool Legacy=false);
record Plan(int Count, int Replace, long Bytes, string[] Examples,string[] Paths,string[] Scripts);
record Asset(string Id, string Title, string File, long Bytes, string Hash)
{
    public static readonly Asset[] Builtins =
    [
        new("stable","正式版 0.9.5","payload.zip",191252869,"655bbbc76445d73edc2a7cbd42b39c439e276fd2ab075eb30b0db4241d175db7"),
        new("master","Master 加强版 11-27","payload_master.zip",1188953253,"c3ef51f6db4d9cd1a7daf8a7aef886fca19913d7d3a90e6663a881c9fef9fb8a")
    ];
}

sealed partial class Engine(string home)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public string Cache => Directory.CreateDirectory(Path.Combine(home,"cache")).FullName;
    public string Zip(Asset asset) => Path.Combine(Cache,asset.Hash+".zip");
    public void RemoveCache(Asset item)
    {
        if(item.Id is not ("stable" or "master" or "default" or "alt") ||
           item.Hash.Length!=64||!item.Hash.All(char.IsAsciiHexDigit))throw new IOException("只能移除云端缓存。");
        var path=Safe(home,"cache/"+item.Hash+".zip");
        if(!File.Exists(path))throw new IOException("缓存文件已不存在，请刷新。");
        File.Delete(path);
    }
    public static string Digest(Stream s) => Convert.ToHexStringLower(SHA256.HashData(s));
    public static string Digest(string path) { using var s = File.OpenRead(path); return Digest(s); }
    public static T Read<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllBytes(path),Json) ?? throw new InvalidDataException("记录为空");
    public static void Save<T>(string path,T item)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path+"."+Guid.NewGuid().ToString("N")+".tmp";
        using(var fs = new FileStream(tmp,FileMode.CreateNew,FileAccess.Write))
        {
            JsonSerializer.Serialize(fs,item,Json);
            fs.Flush(true);
        }
        File.Move(tmp,path,true);
    }

    public Asset Import(string source,IEnumerable<Asset> accepted)
    {
        using var file = File.OpenRead(source);
        var asset = accepted.FirstOrDefault(a=>a.Bytes==file.Length && Digest(file)==a.Hash)
            ?? throw new InvalidDataException("文件与受支持的版本不一致。请导入原始完整 ZIP。");
        var dest = Zip(asset);
        if(string.Equals(dest,source,StringComparison.OrdinalIgnoreCase)) return asset;
        var tmp = dest+".import";
        file.Position=0;
        try
        {
            using(var output=File.Create(tmp)) file.CopyTo(output);
            if(Digest(tmp)!=asset.Hash) throw new IOException("缓存校验失败");
            File.Move(tmp,dest,true);
        }
        finally { File.Delete(tmp); }
        return asset;
    }

    static string Root(string exe) => Path.GetDirectoryName(Path.GetFullPath(exe))!;
    public string Store(string exe) => Path.Combine(home,"backups",Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes(Root(exe).ToUpperInvariant()))));
    internal string Record(string exe) => Path.Combine(Store(exe),"record.json");
    public Journal? Status(string exe) => File.Exists(Record(exe)) ? Read<Journal>(Record(exe)) : null;

    static void CheckRoot(string exe,bool installing)
    {
        var root=Root(exe);
        if(!Directory.Exists(root) || root.StartsWith(@"\\") || Path.GetPathRoot(root)==root ||
           !exe.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) || (installing && !File.Exists(exe)))
            throw new IOException("请选择本地游戏子目录中的 EXE。");
        for(var d=new DirectoryInfo(root);d!=null;d=d.Parent)
            if(d.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("不支持链接目录。");
        foreach(var folder in new[]{Environment.SpecialFolder.Windows,Environment.SpecialFolder.System})
        {
            var path=Environment.GetFolderPath(folder);
            if(path.Length>0 && (root+"\\").StartsWith(path+"\\",StringComparison.OrdinalIgnoreCase))
                throw new IOException("不允许写入系统目录。");
        }
    }

    internal static string Safe(string root,string name)
    {
        var path=root;
        foreach(var part in name.Replace('\\','/').Split('/'))
        {
            if(part.Length==0 || part.EndsWith('.') || part.EndsWith(' ') ||
               part.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || part.Contains(':') ||
               System.Text.RegularExpressions.Regex.IsMatch(part,@"^(CON|AUX|NUL|PRN|COM[0-9]|LPT[0-9])(\.|$)",
               System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                throw new InvalidDataException("无效的资源路径 "+name);
            path=Path.Combine(path,part);
            try
            {
                if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("不支持链接路径 "+path);
            }
            catch(FileNotFoundException) {}
            catch(DirectoryNotFoundException) {}
        }
        return path;
    }

    static List<ZipArchiveEntry> Entries(ZipArchive zip,string root)
    {
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files=new List<ZipArchiveEntry>();
        long bytes=0;
        foreach(var e in zip.Entries)
        {
            if(e.Name=="") continue;
            var full=Safe(root,e.FullName);
            if(!seen.Add(full) || Directory.Exists(full) || (e.ExternalAttributes>>16 & 0xf000)==0xa000 ||
               files.Count>=20000 || e.Length>4_000_000_000 || (bytes+=e.Length)>8_000_000_000)
                throw new InvalidDataException("资源包结构异常 "+e.FullName);
            files.Add(e);
        }
        if(files.Count==0) throw new InvalidDataException("资源包为空");
        return files;
    }

    static ZipArchive Open(Stream file,Asset asset)
    {
        if(file.Length!=asset.Bytes || Digest(file)!=asset.Hash) throw new InvalidDataException("资源校验失败，请重新导入或下载。");
        file.Position=0;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return new ZipArchive(file,ZipArchiveMode.Read,true,Encoding.GetEncoding(936));
    }
    public Plan Preview(string exe,Asset asset)
    {
        CheckRoot(exe,true);
        using var file=File.OpenRead(Zip(asset));
        using var zip=Open(file,asset);
        var files=Entries(zip,Root(exe));
        var existing=files.Where(e=>File.Exists(Safe(Root(exe),e.FullName))).ToList();
        return new(files.Count,existing.Count,files.Sum(x=>x.Length),existing.Select(x=>x.FullName).ToArray(),files.Select(x=>x.FullName).ToArray(),Scripts(files));
    }

    static void Replace(Stream data,string path,string hash,string? expected)
    {
        var tmp=path+".op-"+Guid.NewGuid().ToString("N");
        try
        {
            using(var fs=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write))
            {
                data.CopyTo(fs);
                fs.Flush(true);
            }
            if(Digest(tmp)!=hash) throw new IOException("写入校验失败 "+path);
            if(expected!=null && (!File.Exists(path) || Digest(path)!=expected)) throw new IOException("文件已变动 "+path);
            var readOnly=expected!=null && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly);
            if(readOnly)File.SetAttributes(path,File.GetAttributes(path)&~FileAttributes.ReadOnly);
            try { File.Move(tmp,path,expected!=null); }
            catch { if(readOnly&&File.Exists(path))File.SetAttributes(path,File.GetAttributes(path)|FileAttributes.ReadOnly);throw; }
        }
        finally { File.Delete(tmp); }
    }

    public void Install(string exe,Asset asset,Plan approved,long maxBackup=0)
    {
        CheckRoot(exe,true);
        if(Status(exe)!=null) throw new IOException("此目录已有备份，请先还原。");
        using var file=File.OpenRead(Zip(asset));
        using var zip=Open(file,asset);
        var root=Root(exe);
        var files=Entries(zip,root);
        var backup=Path.Combine(Store(exe),Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(backup);
        var changes=new List<Change>();
        var dirs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var e in files)
        {
            var path=Safe(root,e.FullName);
            if(path.Equals(exe,StringComparison.OrdinalIgnoreCase)) throw new IOException("拒绝替换游戏主程序");
            for(var dir=Path.GetDirectoryName(path)!;!Directory.Exists(dir);dir=Path.GetDirectoryName(dir)!)
                dirs.Add(Path.GetRelativePath(root,dir));
            string? old=null;
            if(File.Exists(path))
            {
                if(maxBackup>0 && new FileInfo(path).Length>maxBackup) throw new IOException("原文件超过备份限制，已中止覆盖 "+path);
                var copy=Path.Combine(backup,changes.Count.ToString());
                File.Copy(path,copy);
                old=Digest(path);
                if(Digest(copy)!=old) throw new IOException("备份校验失败 "+path);
            }
            using var data=e.Open();
            changes.Add(new(e.FullName,Digest(data),old,old==null?null:Stamp.Get(path)));
        }
        if(changes.Count!=approved.Count || changes.Count(c=>c.Original!=null)!=approved.Replace ||
            !changes.Where(c=>c.Original!=null).Select(c=>c.Path).SequenceEqual(approved.Examples))
            throw new IOException("目录与预览不一致，请重新预览。");
        var record=new Journal(exe,asset.Title,changes,dirs.ToList(),false,Path.GetFileName(backup),DateTimeOffset.Now);
        Save(Record(exe),record);
        try
        {
            foreach(var d in dirs) Directory.CreateDirectory(Safe(root,d));
            for(int i=0;i<files.Count;i++)
            {
                using var input=files[i].Open();
                var c=changes[i];
                Replace(input,Safe(root,c.Path),c.Hash,c.Original);
            }
            Save(Record(exe),record with { Complete=true });
        }
        catch(Exception ex)
        {
            var conflicts=Restore(exe);
            throw new IOException("安装失败，已尝试回滚。待检查 "+conflicts.Count+" 项。"+ex.Message,ex);
        }
    }

    

    public List<string> Restore(string exe)
    {
        CheckRoot(exe,false);
        if(Status(exe)?.Fsr!=null) SetProfile(exe,"off");
        var record=Read<Journal>(Record(exe));
        if(!Root(record.Exe).Equals(Root(exe),StringComparison.OrdinalIgnoreCase) ||
           !Guid.TryParseExact(record.Folder,"N",out _)) throw new IOException("备份记录无效");
        var root=Root(exe);
        var backup=Safe(Store(exe),record.Folder);
        var pending=new List<string>();
        for(int i=record.Files.Count-1;i>=0;i--)
        {
            var c=record.Files[i];
            try
            {
                var path=Safe(root,c.Path);
                var current=File.Exists(path)?Digest(path):null;
                if(Directory.Exists(path)){pending.Add(c.Path);continue;}
                if(current==c.Original){if(current!=null)c.Meta?.Apply(path);continue;}
                if(current!=null && current!=c.Hash){pending.Add(c.Path);continue;}
                if(c.Original==null) RemoveFile(path);
                else
                {
                    using var input=File.OpenRead(Safe(backup,i.ToString()));
                    if(Digest(input)!=c.Original){pending.Add(c.Path);continue;}
                    input.Position=0;
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    Replace(input,path,c.Original,current);
                    c.Meta?.Apply(path);
                }
            }
            catch(Exception){pending.Add(c.Path);}
        }
        foreach(var dir in record.Dirs.OrderByDescending(d=>d.Length))
        {
            var path=Safe(root,dir);
            if(Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                try {Directory.Delete(path,false);} catch(IOException){}
        }
        if(pending.Count==0) File.Move(Record(exe),Path.Combine(backup,"restored.json"));
        return pending;
    }
}
