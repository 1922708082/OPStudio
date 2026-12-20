using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using OPStudio;

static class HttpsChecks
{
    public static async Task Run(string msi,string zip,string folder)
    {
        Directory.CreateDirectory(folder);
        using var pair=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var sign=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req=new CertificateRequest("CN=local.op.invalid",pair,HashAlgorithmName.SHA256);
        using var generated=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddMinutes(60));
        using var cert=X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx),null,X509KeyStorageFlags.UserKeySet);
        var builder=WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();builder.Logging.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0,o=>o.UseHttps(cert)));
        await using var app=builder.Build();
        string url="https://local.op.invalid";
        var installer=new Download(new FileInfo(msi).Length,Engine.Digest(msi),[url+"/missing",url+"/upgrade"]);
        var pack=new Download(new FileInfo(zip).Length,Engine.Digest(zip),[url+"/pack"]);
        var release=new Release(9,DateTimeOffset.UtcNow.AddHours(1),"0.3.2",installer,[new Resource("stable","测试资源",pack)]);
        Envelope Box(Release r)
        {
            var payload=JsonSerializer.SerializeToUtf8Bytes(r,Engine.Json);
            return new(Convert.ToBase64String(payload),Convert.ToBase64String(sign.SignData(payload,HashAlgorithmName.SHA256)));
        }
        int missing=0,partial=0,feeds=0,active=0,peak=0,resumed=0;
        app.MapGet("/broken",()=>{Interlocked.Increment(ref feeds);return Results.Json(Box(release) with {Payload="e30="});});
        app.MapGet("/stale",()=>{Interlocked.Increment(ref feeds);return Results.Json(Box(release with {Revision=8,Version="0.3.1"}));});
        app.MapGet("/fresh",()=>{
            Interlocked.Increment(ref feeds);
            return Results.Json(new {name="stable.json",encoding="base64",content=Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(Box(release),Engine.Json))});
        });
        app.MapGet("/missing",()=>{Interlocked.Increment(ref missing);return Results.StatusCode(503);});
        app.MapGet("/upgrade",()=>Results.File(Path.GetFullPath(msi),"application/octet-stream",enableRangeProcessing:true));
        app.Use(async (ctx,next)=>{
            if(ctx.Request.Path!="/pack"){await next();return;}
            int current=Interlocked.Increment(ref active);
            lock(installer)peak=Math.Max(peak,current);
            try{await Task.Delay(35);await next();}finally{Interlocked.Decrement(ref active);}
        });
        app.MapGet("/pack",(HttpContext context)=>{
            if(context.Request.Headers.ContainsKey("Range")){
                Interlocked.Increment(ref partial);
                if(context.Request.GetTypedHeaders().Range?.Ranges.First().From%(16*1024*1024)>0)Interlocked.Increment(ref resumed);
            }
            return Results.File(Path.GetFullPath(zip),"application/zip",enableRangeProcessing:true);
        });
        app.MapGet("/plain",()=>Results.File(Path.GetFullPath(msi),"application/octet-stream",enableRangeProcessing:false));
        await app.StartAsync();
        try
        {
            var endpoint=new Uri(app.Urls.Single());
            using var handler=new SocketsHttpHandler{UseProxy=false};
            handler.ConnectCallback=async (_,ct)=>{
                var sock=new Socket(SocketType.Stream,ProtocolType.Tcp);
                await sock.ConnectAsync(IPAddress.Loopback,endpoint.Port,ct);
                return new NetworkStream(sock,true);
            };
            // 仅在本地测试进程内信任此次生成的证书，不更改系统证书库。
            handler.SslOptions=new SslClientAuthenticationOptions{
                RemoteCertificateValidationCallback=(_,remote,_,_)=>remote!=null&&remote.GetRawCertData().SequenceEqual(cert.RawData)};
            using var client=new HttpClient(handler);
            var delivery=new Delivery(client,Console.WriteLine);
            var config=new Channels(sign.ExportSubjectPublicKeyInfoPem(),new(){["A"]=url+"/stale",["B"]=url+"/broken",["C"]=url+"/fresh"});
            var latest=await delivery.Check(config,Path.Combine(folder,"feed.json"),default);
            if(latest.Revision!=9||feeds!=3||Version.Parse(latest.Version)!=new Version(0,3,2))throw new Exception("更新清单测试失败");
            Console.WriteLine("通过 · HTTPS 三源并发，拒绝损坏签名、选择新版本 "+latest.Version);
            string dest=Path.Combine(folder,Path.GetFileName(msi));
            await delivery.Fetch(latest.Installer,dest,(_,_)=>{},default);
            if(Engine.Digest(dest)!=installer.Hash||missing==0)throw new Exception("安装包换源失败");
            Console.WriteLine("通过 · 503 换源，完整下载 MSI，SHA-256 "+installer.Hash);
            string plain=Path.Combine(folder,"plain.msi");
            await delivery.Fetch(installer with {Urls=[url+"/plain"]},plain,(_,_)=>{},default);
            if(Engine.Digest(plain)!=installer.Hash)throw new IOException("整包回退失败");
            Console.WriteLine("通过 · 不支持区间请求时回退整包");
            using var cancel=new CancellationTokenSource();
            string target=Path.Combine(folder,"resource.zip");
            try{await delivery.Fetch(latest.Resources.Single().Download,target,(n,_)=>{if(n>1000000)cancel.Cancel();},cancel.Token);}
            catch(OperationCanceledException){}
            long cut=Directory.GetFiles(folder,"resource.zip.range.*").Sum(x=>new FileInfo(x).Length);
            if(cut<=0||File.Exists(target))throw new IOException("暂停失败");
            for(int n=0;n<100&&Volatile.Read(ref active)>0;n++)await Task.Delay(20);
            var samples=new List<long>();
            await delivery.Fetch(pack,target,(n,_)=>samples.Add(n),default);
            if(samples[0]!=cut||samples[^1]!=pack.Bytes||samples.Any(n=>n<0||n>pack.Bytes)||!samples.SequenceEqual(samples.Order()))
                throw new Exception("并行续传进度异常");
            Console.WriteLine("通过 · 恢复断点准确，进度不倒退、不越界");
            if(Engine.Digest(target)!=pack.Hash || partial<1||resumed==0||peak<2||peak>4)throw new IOException($"续传失败 {partial}，续段 {resumed}，峰值 {peak}，断点 {cut}");
            Console.WriteLine("通过 · 峰值 "+peak+" 路并行，HTTPS 下载中断 "+cut+" 字节，Range 续传至 "+pack.Bytes+" 字节，整包校验成功");
        }
        finally {await app.StopAsync();}
    }
}
