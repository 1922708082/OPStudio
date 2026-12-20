using OPStudio;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
if(args.FirstOrDefault()=="--https"){await HttpsChecks.Run(args[1],args[2],args[3]);return;}
static void Assert(bool ok,string title)
{
    if(!ok) throw new Exception(title);
    Console.WriteLine("通过 · "+title);
}
static void Reject(Action action,string title)
{
    try {action();} catch(InvalidDataException){Assert(true,title);return;}
    throw new Exception(title);
}
string dir=Path.Combine(Path.GetTempPath(),"OPStudio-test-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
try
{
    var card=new Adapter("0000","driver-a","原始显示名称",null);
    var one=AliasPolicy.Prepare(card,0);
    card=card with {Current=one.Pending!,Backup=one};
    var two=AliasPolicy.Prepare(card,1);
    Assert(two.Original=="原始显示名称"&&AliasPolicy.Prepare(card,-1).Pending==two.Original,"显卡切换保留原始显示名，允许还原");
    Assert((card with {Fingerprint="driver-b"}).Conflict&&(card with {Current="外部修改"}).Conflict,"驱动或名称变化时阻止旧备份覆盖");
    try{AliasPolicy.Prepare(card,99999);throw new Exception();}catch(IOException){Assert(true,"仅允许预设型号");}
    var engine=new Engine(Path.Combine(dir,"data"));
    var game=Directory.CreateDirectory(Path.Combine(dir,"游戏")).FullName;
    string exe=Path.Combine(game,"dummy.exe"), orig=Path.Combine(game,"config.ini"), save=Path.Combine(game,"new.sav");
    File.WriteAllText(exe,"测试");File.WriteAllText(orig,"原件");
    var zip=Path.Combine(dir,"sample.zip");
    using(var z=ZipFile.Open(zip,ZipArchiveMode.Create))
        foreach(var name in new[]{"config.ini","插件/附加.dat"})
        {
            using var w=new StreamWriter(z.CreateEntry(name).Open());
            w.Write("样本");
        }
    var asset=new Asset("stable","测试包","sample.zip",new FileInfo(zip).Length,Engine.Digest(zip));
    engine.Import(zip,[asset]);var plan=engine.Preview(exe,asset);
    Assert(plan.Count==2 && plan.Replace==1,"中文路径和替换预览");
    engine.Install(exe,asset,plan);
    engine.RemoveCache(asset);
    Assert(!File.Exists(engine.Zip(asset))&&File.ReadAllText(orig)=="样本"&&engine.Status(exe)!=null,"移除缓存不影响已部署文件和恢复记录");
    engine.Import(zip,[asset]);
    Assert(File.Exists(engine.Zip(asset)),"缓存可重新获取");
    File.WriteAllText(save,"新存档");
    Assert(File.ReadAllText(orig)=="样本" && engine.Status(exe)!.Complete,"安装及备份记录");
    File.WriteAllText(orig,"后续修改");
    Assert(engine.Restore(exe).Count==1 && File.ReadAllText(orig)=="后续修改" && engine.Status(exe)!=null,"冲突保留及备份保留");
    File.WriteAllText(orig,"样本");
    Assert(engine.Restore(exe).Count==0 && File.ReadAllText(orig)=="原件" && File.ReadAllText(save)=="新存档" &&
       !Directory.Exists(Path.Combine(game,"插件")) && engine.Status(exe)==null,"再次还原及新存档保留");
    Reject(()=>Engine.Safe(game,@"..\越界.dat"),"拒绝越界路径");
    Reject(()=>Engine.Safe(game,"file:stream"),"拒绝备用数据流");
    byte[] body="本地分片和下载测试"u8.ToArray();
    string hash=Engine.Digest(new MemoryStream(body));
    var handler=new Fake(body);
    var dl=new Delivery(new HttpClient(handler));
    string target=Path.Combine(dir,"download");
    await File.WriteAllBytesAsync(target+".part",body[..4]);
    var download=new Download(body.Length,hash,["https://bad.invalid/file","https://good.invalid/file"]);
    await dl.Fetch(download,target,(_,_)=>{},default);
    Assert(handler.Range==4 && Engine.Digest(target)==hash,"故障换源及 Range 续传");
    var parts=new[]{body[..5],body[5..]}.Select((x,i)=>new Part(x.Length,Engine.Digest(new MemoryStream(x)),["https://parts.invalid/"+i])).ToArray();
    await dl.Fetch(download with {Urls=[],Parts=parts},target+"2",(_,_)=>{},default);
    Assert(Engine.Digest(target+"2")==hash,"分片校验与合并");
    try{await dl.Fetch(download with {Hash=new string('0',64)},target+"3",(_,_)=>{},default);throw new Exception();}
    catch(IOException){Assert(!File.Exists(target+"3"),"错误摘要拒绝落盘为成品");}
    using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var release=new Release(8,DateTimeOffset.UtcNow.AddDays(1),"1.2.3",download,[]);
    var data=JsonSerializer.SerializeToUtf8Bytes(release,Engine.Json);
    var envelope=new Envelope(Convert.ToBase64String(data),Convert.ToBase64String(key.SignData(data,HashAlgorithmName.SHA256)));
    var pub=key.ExportSubjectPublicKeyInfoPem();
    Assert(Delivery.Verify(envelope,pub,7).Revision==8,"发布签名验证");
    Reject(()=>Delivery.Verify(envelope with {Payload="e30="},pub,0),"拒绝篡改清单");
    Reject(()=>Delivery.Verify(envelope,pub,9),"阻止版本序号回退");
    if(args.Length>0)
        foreach(var item in Asset.Builtins)
        {
            engine.Import(Path.Combine(args[0],item.File),[item]);
            var p=engine.Preview(exe,item);
            Assert(p.Count==(item.Id=="stable"?51:1074) && p.Replace==0,"原始 ZIP 只读预览 "+item.Title+" "+p.Count);
        }
    await Advanced.Check(dir,args.FirstOrDefault(),Assert);
}
finally
{
    if(!Path.GetFullPath(dir).StartsWith(Path.Combine(Path.GetTempPath(),"OPStudio-test-"),StringComparison.OrdinalIgnoreCase))throw new IOException();
    foreach(var f in Directory.EnumerateFiles(dir,"*",new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint}))
        File.SetAttributes(f,FileAttributes.Normal);
    Directory.Delete(dir,true);
}

sealed class Fake(byte[] body):HttpMessageHandler
{
    public long Range;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
    {
        if(req.RequestUri!.Host=="bad.invalid") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
        var bytes=req.RequestUri.Host=="parts.invalid"?(req.RequestUri.AbsolutePath=="/0"?body[..5]:body[5..]):body;
        Range=req.Headers.Range?.Ranges.First().From??0;
        var r=new HttpResponseMessage(Range>0?HttpStatusCode.PartialContent:HttpStatusCode.OK){Content=new ByteArrayContent(bytes[(int)Range..])};
        if(Range>0) r.Content.Headers.ContentRange=new(Range,bytes.Length-1,bytes.Length);
        return Task.FromResult(r);
    }
}
