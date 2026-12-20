using System.Text.Json;
namespace OPStudio;
sealed partial class Shell
{
    List<Candidate> found=[];
    async Task Discover(JsonElement request,CancellationToken token)
    {
        var roots=Scanner.Drives();
        var selectedRoot=request.GetProperty("root").GetString();
        if(selectedRoot=="browse")
        {
            using var dlg=new FolderBrowserDialog{Description="选择游戏库或游戏文件夹",UseDescriptionForTitle=true};
            if(dlg.ShowDialog(this)!=DialogResult.OK)return;
            roots=[dlg.SelectedPath];
        }
        else if(selectedRoot!="all")
        {
            if(!roots.Contains(selectedRoot))throw new IOException("磁盘当前不可用。");
            roots=[selectedRoot!];
        }
        if(Test&&Directory.Exists(Path.Combine(Home,"TestLibrary"))) roots=[Path.Combine(Home,"TestLibrary")];
        found=[];
        await ScanRoots(roots,token);
    }
    async Task ScanRoots(string[] roots,CancellationToken token)
    {
        var known=games.Select(x=>x.Exe).ToList();
        var stats=new System.Collections.Concurrent.ConcurrentDictionary<string,Sweep>();
        var matches=new System.Collections.Concurrent.ConcurrentDictionary<string,Candidate>(StringComparer.OrdinalIgnoreCase);
        var watch=System.Diagnostics.Stopwatch.StartNew();
        var timer=new System.Windows.Forms.Timer{Interval=250};
        var lastCount=-1;
        void Publish(bool done)
        {
            var all=stats.Values.ToArray();
            var s=new Sweep(all.Sum(x=>x.Dirs),matches.Count,all.Sum(x=>x.Skipped),all.FirstOrDefault(x=>x.Path!="扫描完成")?.Path??"扫描中");
            var batch=matches.Count!=lastCount?matches.Values.Take(20).Select(x=>x.Name).ToArray():null;
            lastCount=matches.Count;
            Send(new {sweep=s,batch,done});
        }
        timer.Tick+=(_,_)=>Publish(false);
        timer.Start();
        try
        {
            await Task.Run(()=>Parallel.ForEach(roots,new ParallelOptions{MaxDegreeOfParallelism=3,CancellationToken=token},
                root=>Scanner.Find([root],known,s=>stats[root]=s,token,(key,c)=>matches[key]=c)),token);
        }
        finally
        {
            timer.Stop();timer.Dispose();
            found=matches.Values.Where(c=>Engine.CheckCandidate(c.Exe)).OrderByDescending(c=>c.Score).ThenBy(c=>c.Name).ToList();
            Publish(true);
            Log("检查 "+stats.Values.Sum(x=>x.Dirs)+" 个目录，耗时 "+watch.Elapsed.TotalSeconds.ToString("F1")+" 秒");
        }
        Log("扫描到 "+found.Count+" 个新游戏候选项。勾选后才会加入游戏库。");
    }
    void AddFound(JsonElement request)
    {
        var indexes=request.GetProperty("ids").EnumerateArray().Select(x=>x.GetInt32()).Distinct().ToArray();
        int before=games.Count;
        foreach(int i in indexes)
        {
            if(i<0||i>=found.Count)continue;
            var c=found[i];
            try{selected=Engine.AddGame(games,c.Exe);games[selected]=games[selected] with {Title=c.Name};}
            catch(Exception ex){Log("未添加 "+c.Name+" · "+ex.Message);}
        }
        Engine.Save(Library,games);
        found.RemoveAll(c=>games.Any(g=>string.Equals(Path.GetDirectoryName(c.Exe),Path.GetDirectoryName(g.Exe),StringComparison.OrdinalIgnoreCase)));
        Log("已添加 "+(games.Count-before)+" 款游戏");
    }
}
sealed partial class Engine
{
    public static bool CheckCandidate(string exe)
    {
        try {CheckRoot(exe,true);return true;}
        catch(Exception){return false;}
    }
}
