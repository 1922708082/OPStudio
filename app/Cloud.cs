using System.Diagnostics;

namespace OPStudio;
sealed partial class Shell
{
    readonly CancellationTokenSource closing=new();
    readonly SemaphoreSlim feedLock=new(1);
    bool startedCheck;
    string? checkedAt;
    bool Newer(Release r)=>Version.Parse(r.Version)>Version.Parse(VersionText);
    async Task<Release> ReadCloud(CancellationToken token)
    {
        await feedLock.WaitAsync(token);
        try
        {
            var current=await delivery.Check(channels,FeedPath,token);
            checkedAt=DateTime.Now.ToString("MM-dd HH:mm");
            return current;
        }
        finally{feedLock.Release();}
    }
    async Task StartupCheck()
    {
        if(startedCheck||Test||Commands.Get(Args,"--out")!=null)return;
        startedCheck=true;
        var token=closing.Token;
        try
        {
            await Task.Delay(1200,token);
            var data=await ReadCloud(token);
            while(task!=null)await Task.Delay(250,token);
            token.ThrowIfCancellationRequested();
            if(release!=null&&release.Revision>data.Revision)return;
            ApplyRelease(data);
            Log("启动检查 · 当前 "+VersionText+"，云端 "+data.Version+(Newer(data)?"，等待确认下载":"，无需下载"));
            // 不重画正在编辑的游戏配置，不关闭用户打开的对话框。
            Send(new {cloud=true,checkedAt,latest=data.Version,upgrade=Newer(data),notes=data.Notes,
                installerBytes=data.Installer.Bytes,packs=PackState()});
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
        catch(Exception) {if(!token.IsCancellationRequested)Log("自动检查暂不可用，可在设置中重试。");}
    }
    object PackState()=>assets.Select(a=>new {id=a.Id,title=a.Title,hash=a.Hash,bytes=a.Bytes,ready=File.Exists(engine.Zip(a)),
        online=release?.Resources.Any(r=>r.Id==a.Id)==true}).ToArray();
    async Task DownloadAsset(string id,CancellationToken ct)
    {
        if(release==null||release.Expires<=DateTimeOffset.UtcNow)
            ApplyRelease(await ReadCloud(ct));
        var remote=release!.Resources.Concat(release.Profiles??[]).FirstOrDefault(r=>r.Id==id)
            ??throw new IOException("发布清单中暂时没有该资源，请稍后检查更新。");
        var item=assets.Concat(Engine.Profiles).First(x=>x.Id==id);
        Send(new {stage="正在下载 "+item.Title});
        await Fetch(remote.Download,engine.Zip(item),ct);
        Log("已下载并校验 "+item.Title);
    }
    async Task InstallUpgrade(string requested,CancellationToken ct)
    {
        if(release==null||release.Expires<=DateTimeOffset.UtcNow)ApplyRelease(await ReadCloud(ct));
        var next=release!;
        if(!Newer(next)){Log("当前已是最新版本");return;}
        if(requested!=next.Version)throw new IOException("版本信息已变化，请重新确认更新。");
        string path=Path.Combine(engine.Cache,"OPStudio-"+next.Version+"-"+next.Installer.Hash+".msi");
        Log("已确认更新 "+VersionText+" → "+next.Version+"，准备下载或复用已校验的安装包");
        Send(new {stage="正在下载 OP工作台 "+next.Version});
        await Fetch(next.Installer,path,ct);
        ct.ThrowIfCancellationRequested();
        if(next.Expires<=DateTimeOffset.UtcNow||Engine.Digest(path)!=next.Installer.Hash)
            throw new IOException("更新校验失败，请重新检查版本。");
        Log("更新包校验通过 · "+next.Version+" · "+next.Installer.Bytes+" 字节");
        Send(new {stage="校验通过，正在启动安装程序"});
        if(Test)throw new InvalidOperationException("界面检查不启动安装程序。");
        var setup=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"msiexec.exe")){UseShellExecute=false};
        foreach(string arg in new[]{"/i",path,"/passive","/norestart","LAUNCHAPP=1","/L*v",Path.Combine(Home,"update.log")})
            setup.ArgumentList.Add(arg);
        using var process=Process.Start(setup)??throw new IOException("无法启动 Windows 安装程序。");
        Log("已启动 Windows Installer · "+next.Version);
        BeginInvoke(Close);
    }
}
