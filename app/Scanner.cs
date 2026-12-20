using System.Diagnostics;
using System.Text.RegularExpressions;

namespace OPStudio;
record Candidate(string Exe,string Name,string Reason,int Score);
record Sweep(int Dirs,int Found,int Skipped,string Path);
static partial class Scanner
{
    static readonly StringComparer Eq=StringComparer.OrdinalIgnoreCase;
    static readonly HashSet<string> Skip=new(["Windows","$Recycle.Bin","System Volume Information","Recovery","Boot","WindowsApps","WinSxS","ProgramData","AppData","Common Files","Installer","Microsoft.NET","node_modules",".git","_CommonRedist","Redist","DirectX","EasyAntiCheat","BattlEye","CrashReportClient","Prereqs","Engine","ShaderCache","$Windows.~BT","System32","PerfLogs","MSOCache","Windows.old","__Installer","VCRedist","$WinREAgent"],Eq);
    static readonly HashSet<string> Marks=new(["dxgi.dll","d3d12.dll","nvngx_dlss.dll","nvngx_dlssg.dll","libxess.dll","sl.interposer.dll","steam_api64.dll","steam_api.dll","OptiScaler.dll","EOSSDK-Win64-Shipping.dll","amd_fidelityfx_dx12.dll","GameAssembly.dll","Galaxy64.dll","fmodstudio.dll","bink2w64.dll","oo2core_9_win64.dll","UnityPlayer.dll","CrySystem.dll","PlayFabMultiplayerWin.dll"],Eq);
    [GeneratedRegex(@"(crash|reporter|unins|uninstall|anti.?cheat|launcher|updater|patcher|helper|vc_redist|dxsetup|unitycrash|(^|[_-])(setup|install|benchmarktool|editor|server|tool|config|update|redist)([_\-.]|$)|eosoverlay|cefsubprocess|webhelper|prereq|ue4editor|belauncher|dotnet|bootstrapper|^steam\.|^op工作台|^opstudio|^python|^7z|^chrome\.|^msedge\.)",RegexOptions.IgnoreCase)]
    private static partial Regex Tool();
    public static string[] Drives()=>DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed && d.IsReady).Select(d=>d.RootDirectory.FullName).ToArray();
    public static List<Candidate> Find(IEnumerable<string> roots,IEnumerable<string> known,Action<Sweep> progress,CancellationToken ct,Action<string,Candidate>? discovered=null)
    {
        var results=new Dictionary<string,Candidate>(Eq);
        var visited=new HashSet<string>(Eq);
        var excluded=known.Select(Path.GetDirectoryName).ToHashSet(Eq);
        var pending=new Stack<string>();
        int errors=0;
        var watch=Stopwatch.StartNew();
        foreach(string root in roots)
        {
            string dir=Path.GetFullPath(root);
            if(!Directory.Exists(dir)||dir.StartsWith(@"\\")||!Path.IsPathFullyQualified(root))throw new IOException("仅支持可用的本地文件夹。");
            for(var p=new DirectoryInfo(dir);p!=null;p=p.Parent)
                if(p.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException("请直接选择实际目录，跳过联接和符号链接。");
            pending.Push(Path.TrimEndingDirectorySeparator(dir));
        }
        var options=new EnumerationOptions{IgnoreInaccessible=false,AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.System,RecurseSubdirectories=false};
        while(pending.TryPop(out string? dir))
        {
            ct.ThrowIfCancellationRequested();
            if(!visited.Add(dir))continue;
            if(watch.ElapsedMilliseconds>=150||visited.Count==1)
            {
                progress(new(visited.Count,results.Count,errors,dir));watch.Restart();
            }
            try
            {
                var info=new DirectoryInfo(dir);
                if((info.Attributes&FileAttributes.ReparsePoint)!=0)continue;
                List<FileInfo>? entries=null;
                HashSet<string>? markers=null;
                bool unity=false;
                foreach(var entry in info.EnumerateFileSystemInfos("*",options))
                {
                    ct.ThrowIfCancellationRequested();
                    if(entry is DirectoryInfo sub)
                    {
                        if(sub.Name.EndsWith("_Data",StringComparison.OrdinalIgnoreCase))unity=true;
                        if(!Skip.Contains(sub.Name)&&!sub.Name.StartsWith('$'))pending.Push(sub.FullName);
                    }
                    else if(entry is FileInfo file)
                    {
                        if(!file.Extension.Equals(".dll",StringComparison.OrdinalIgnoreCase)&&!file.Extension.Equals(".exe",StringComparison.OrdinalIgnoreCase))continue;
                        if(Marks.Contains(file.Name))(markers??=new(Eq)).Add(file.Name);
                        else if(file.Extension.Equals(".exe",StringComparison.OrdinalIgnoreCase)&&!Tool().IsMatch(file.Name))(entries??=[]).Add(file);
                    }
                }
                if(entries==null||excluded.Contains(dir))continue;
                markers??=new(Eq);
                bool ue=Eq.Equals(info.Parent?.Name,"Binaries") && (Eq.Equals(info.Name,"Win64")||Eq.Equals(info.Name,"Win32"));
                var parts=dir.Split(Path.DirectorySeparatorChar);
                int steam=Array.FindIndex(parts,p=>Eq.Equals(p,"steamapps"));
                int platform=Array.FindIndex(parts,p=>Eq.Equals(p,"Epic Games")||Eq.Equals(p,"GOG Games")||Eq.Equals(p,"XboxGames")||Eq.Equals(p,"Ubisoft Game Launcher"));
                string? gameRoot=steam>=0&&steam+2<parts.Length&&Eq.Equals(parts[steam+1],"common")?Path.Combine(parts.Take(steam+3).ToArray()):
                    platform>=0&&platform+1<parts.Length?Path.Combine(parts.Take(platform+2).ToArray()):null;
                bool named=parts.Any(p=>Eq.Equals(p,"Games")||Eq.Equals(p,"游戏")||Eq.Equals(p,"单机游戏")||Eq.Equals(p,"WeGameApps"));
                foreach(var exe in entries)
                {
                    string stem=Path.GetFileNameWithoutExtension(exe.Name);
                    bool shipping=stem.EndsWith("-Shipping",StringComparison.OrdinalIgnoreCase);
                    bool data=unity&&Directory.Exists(Path.Combine(dir,stem+"_Data"));
                    bool realUnity=data||markers.Contains("UnityPlayer.dll");
                    bool signals=markers.Any(m=>!Eq.Equals(m,"dxgi.dll")&&!Eq.Equals(m,"d3d12.dll"));
                    bool folder=Eq.Equals(info.Name.Replace(" ",""),stem.Replace(" ",""));
                    if(!ue&&!shipping&&!realUnity&&!signals&&gameRoot==null&&!(named&&(folder||exe.Length>=1024*1024)))continue;
                    int score=(shipping?100:0)+(ue?70:0)+(data?65:realUnity?32:0)+(signals?28:0)+(folder?12:0)+(gameRoot!=null?10:0)+(int)Math.Min(10,exe.Length/1048576);
                    string reason=shipping||ue?"Unreal Engine":realUnity?"Unity":signals?markers.First(m=>!Eq.Equals(m,"dxgi.dll")&&!Eq.Equals(m,"d3d12.dll")):steam>=0?"Steam 游戏库":gameRoot!=null?"平台游戏库":"游戏目录";
                    var key=gameRoot??(ue?info.Parent!.Parent?.FullName:null)??dir;
                    if(results.TryGetValue(key,out var last)&&last.Score>=score)continue;
                    var title=gameRoot==null?Regex.Replace(stem,@"(?i)-(win64|win32)-shipping$",""):Path.GetFileName(gameRoot);
                    results[key]=new(exe.FullName,title,reason,score);
                    discovered?.Invoke(key,results[key]);
                }
            }
            catch(Exception ex)when(ex is UnauthorizedAccessException or IOException or System.Security.SecurityException){errors++;}
        }
        ct.ThrowIfCancellationRequested();
        progress(new(visited.Count,results.Count,errors,"扫描完成"));
        return results.Values.OrderByDescending(c=>c.Score).ThenBy(c=>c.Name).ToList();
    }
}
