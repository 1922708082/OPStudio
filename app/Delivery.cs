using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace OPStudio;

record Channels(string PublicKey,Dictionary<string,string> Feeds);
record Part(long Bytes,string Hash,string[] Urls);
record Download(long Bytes,string Hash,string[] Urls,Part[]? Parts=null);
record Resource(string Id,string Title,Download Download);
record Release(long Revision,DateTimeOffset Expires,string Version,Download Installer,Resource[] Resources,Resource[]? Profiles=null,string? Notes=null);
record Envelope(string Payload,string Signature);

sealed class Delivery(HttpClient http,Action<string>? reportIssue=null)
{
    static Uri Https(string address)
    {
        var uri=new Uri(address,UriKind.Absolute);
        if(uri.Scheme!="https" || uri.UserInfo.Length!=0 || uri.IsLoopback) throw new InvalidDataException("更新地址无效。");
        return uri;
    }
    static bool Valid(long size,string hash) => size is >0 and <=4_000_000_000 &&
        hash.Length==64 && hash.All(char.IsAsciiHexDigit) && hash==hash.ToLowerInvariant();

    public static Release Verify(Envelope box,string publicKey,long floor,bool allowExpired=false)
    {
        using var key=ECDsa.Create();
        key.ImportFromPem(publicKey);
        var data=Convert.FromBase64String(box.Payload);
        if(!key.VerifyData(data,Convert.FromBase64String(box.Signature),HashAlgorithmName.SHA256))
            throw new InvalidDataException("发布签名不匹配。");
        var r=JsonSerializer.Deserialize<Release>(data,Engine.Json) ?? throw new InvalidDataException();
        if(r.Revision<1 || r.Revision<floor || (!allowExpired && r.Expires<=DateTimeOffset.UtcNow) || !Version.TryParse(r.Version,out _) ||
           !Valid(r.Installer.Bytes,r.Installer.Hash) || r.Resources.Any(x=>x.Id is not ("stable" or "master") ||
           !Valid(x.Download.Bytes,x.Download.Hash)) || r.Resources.Select(x=>x.Id).Distinct().Count()!=r.Resources.Length)
            throw new InvalidDataException("发布记录过期、版本回退或格式异常。");
        var profiles=r.Profiles??[];
        if(profiles.Length>2||profiles.Select(p=>p.Id).Distinct().Count()!=profiles.Length ||
           profiles.Any(p=>!Engine.Profiles.Any(x=>x.Id==p.Id&&x.Hash==p.Download.Hash&&x.Bytes==p.Download.Bytes)))
            throw new InvalidDataException("配置包与支持的档位不匹配。");
        return r;
    }

    static Envelope ParseFeed(byte[] bytes)
    {
        using var json=JsonDocument.Parse(bytes);
        var root=json.RootElement;
        if(root.TryGetProperty("content",out var content)&&root.GetProperty("name").GetString()=="stable.json"
            &&root.GetProperty("encoding").GetString()=="base64")
            bytes=Convert.FromBase64String(content.GetString()!);
        return JsonSerializer.Deserialize<Envelope>(bytes,Engine.Json)??throw new InvalidDataException();
    }

    public async Task<Release> Check(Channels config,string cache,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(config.PublicKey) || !config.Feeds.Values.Any(x=>!string.IsNullOrWhiteSpace(x)))
            throw new InvalidOperationException("尚未配置发布仓库和签名公钥。");
        long floor=0;
        if(File.Exists(cache))
        {
            var old=Engine.Read<Envelope>(cache);
            try {floor=Verify(old,config.PublicKey,0,true).Revision;}
            catch(CryptographicException){throw new InvalidDataException("本地更新签名异常");}
        }
        var attempts=config.Feeds.Values.Where(v=>!string.IsNullOrWhiteSpace(v)).Select(async url=>{
            try
            {
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(15));
                using var response=await http.GetAsync(Https(url),HttpCompletionOption.ResponseHeadersRead,limit.Token);
                response.EnsureSuccessStatusCode();
                await response.Content.LoadIntoBufferAsync(1024*1024,limit.Token);
                var box=ParseFeed(await response.Content.ReadAsByteArrayAsync(limit.Token));
                return (release:Verify(box,config.PublicKey,floor),box);
            }
            catch(Exception ex) when(!ct.IsCancellationRequested){reportIssue?.Invoke(ex.GetBaseException().Message);return (release:(Release?)null,box:(Envelope?)null);}
        });
        var best=(await Task.WhenAll(attempts)).Where(x=>x.release!=null).OrderByDescending(x=>x.release!.Revision).FirstOrDefault();
        ct.ThrowIfCancellationRequested();
        if(best.release==null) throw new IOException("所有更新源均不可用或未通过签名、有效期和版本检查。");
        Engine.Save(cache,best.box);
        return best.release;
    }

    const int Workers=4;
    const long Block=16*1024*1024;
    public async Task Fetch(Download item,string dest,Action<long,long> report,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(!Valid(item.Bytes,item.Hash))throw new InvalidDataException("无效的文件摘要或大小。");
        if(File.Exists(dest)&&new FileInfo(dest).Length==item.Bytes&&Engine.Digest(dest)==item.Hash){report(item.Bytes,item.Bytes);return;}
        string tmp=dest+".part";
        // 传输阶段只上报有效数据量，提交成品后才发出最终完成消息。
        long highest=0;
        void Progress(long bytes,long total)
        {
            bytes=Math.Clamp(bytes,0,total);
            if(bytes<=highest)return;
            highest=bytes;
            report(bytes,total);
        }
        bool ready=false;
        // 区间响应必须严格匹配请求。服务器不支持分段时改用完整文件或签名分片。
        if(item.Bytes>=4*1024*1024 && item.Urls.Length>0 && !File.Exists(tmp))
        {
            long block=Math.Min(Block,(item.Bytes+Workers-1)/Workers);
            int count=(int)((item.Bytes+block-1)/block);
            ready=await ParallelFetch(count,i=>Math.Min(block,item.Bytes-i*block),
                (i,path,notify,token)=>Range(item,i*block,Math.Min(item.Bytes,(i+1)*block)-1,path,notify,token),
                item,dest,"range",Progress,ct);
        }
        if(!ready&&highest>0){highest=0;report(0,item.Bytes);}
        if(!ready && item.Parts is {Length:>0} parts && parts.Length<=512 &&
           parts.All(p=>Valid(p.Bytes,p.Hash))&&parts.Sum(p=>p.Bytes)==item.Bytes)
            ready=await ParallelFetch(parts.Length,i=>parts[i].Bytes,
                (i,path,notify,token)=>Transfer(parts[i].Urls,path,parts[i].Bytes,parts[i].Hash,notify,token),
                item,dest,"piece",Progress,ct);
        if(!ready&&highest>0){highest=0;report(0,item.Bytes);}
        if(!ready)ready=await Transfer(item.Urls,tmp,item.Bytes,item.Hash,n=>Progress(n,item.Bytes),ct);
        ct.ThrowIfCancellationRequested();
        if(!ready)throw new IOException("所有下载源均不可用或校验失败，已保留可续传的数据。");
        File.Move(tmp,dest,true);
        foreach(var kind in new[]{"range","piece"})
            foreach(var p in Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(dest))!,Path.GetFileName(dest)+"."+kind+".???"))
                if(Path.GetExtension(p).Skip(1).All(char.IsAsciiDigit))
                    try{File.Delete(p);}catch(IOException){}
        report(item.Bytes,item.Bytes);
    }
    static async Task<bool> ParallelFetch(int count,Func<int,long> length,
        Func<int,string,Action<long>,CancellationToken,Task<bool>> fetch,Download item,string dest,string kind,
        Action<long,long> report,CancellationToken ct)
    {
        string tmp=dest+".part";
        string[] paths=Enumerable.Range(0,count).Select(i=>$"{dest}.{kind}.{i:D3}").ToArray();
        long[] sizes=paths.Select((p,i)=>File.Exists(p)?Math.Min(length(i),new FileInfo(p).Length):0L).ToArray();
        long done=sizes.Sum();
        if(done>0)report(done,item.Bytes);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            await Parallel.ForEachAsync(Enumerable.Range(0,count),new ParallelOptions{MaxDegreeOfParallelism=Workers,CancellationToken=stop.Token},
                async (i,token)=>{
                    if(!await fetch(i,paths[i],n=>{
                        lock(sizes){done+=n-sizes[i];sizes[i]=n;report(done,item.Bytes);}
                    },token))stop.Cancel();
                });
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){return false;}
        ct.ThrowIfCancellationRequested();
        if(stop.IsCancellationRequested)return false;
        // 只有所有区间合并后的 SHA-256 和已签名清单一致才允许替换成品。
        bool complete=false;
        try
        {
            using(var output=File.Create(tmp))
                foreach(var p in paths)
                {
                    using var stream=File.OpenRead(p);
                    await stream.CopyToAsync(output,ct);
                }
            ct.ThrowIfCancellationRequested();
            complete=new FileInfo(tmp).Length==item.Bytes&&Engine.Digest(tmp)==item.Hash;
            foreach(var p in paths)File.Delete(p);
            return complete;
        }
        finally{if(!complete)File.Delete(tmp);}
    }
    async Task<bool> Range(Download d,long first,long end,string path,Action<long> report,CancellationToken ct)
    {
        long size=end-first+1;
        foreach(var address in d.Urls)
        for(int retry=0;retry<2;retry++)
        {
            ct.ThrowIfCancellationRequested();
            long offset=File.Exists(path)?new FileInfo(path).Length:0;
            if(offset==size)return true;
            if(offset>size){File.Delete(path);offset=0;}
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                using var request=new HttpRequestMessage(HttpMethod.Get,Https(address));
                request.Headers.Range=new(first+offset,end);
                using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
                var range=response.Content.Headers.ContentRange;
                if(response.StatusCode!=HttpStatusCode.PartialContent||range?.Unit!="bytes"||range.From!=first+offset||
                   range.To!=end||range.Length!=d.Bytes||
                   (response.Content.Headers.ContentLength is long len && len!=size-offset))break;
                using var input=await response.Content.ReadAsStreamAsync(timeout.Token);
                using var file=new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.None,131072,true);
                byte[] buffer=new byte[131072];
                int n;
                while((n=await input.ReadAsync(buffer,timeout.Token))>0)
                {
                    if(file.Position+n>size)return false;
                    timeout.CancelAfter(TimeSpan.FromSeconds(20));
                    await file.WriteAsync(buffer.AsMemory(0,n),ct);
                    report(file.Position);
                }
                if(file.Position==size)return true;
            }
            catch(Exception e) when(!ct.IsCancellationRequested && e is HttpRequestException or IOException or OperationCanceledException or UriFormatException or InvalidDataException){}
        }
        return false;
    }

    async Task<bool> Transfer(string[] urls,string tmp,long bytes,string hash,Action<long> progress,CancellationToken ct)
    {
        if(File.Exists(tmp) && new FileInfo(tmp).Length==bytes && Engine.Digest(tmp)==hash) return true;
        foreach(var address in urls)
        {
            for(int retry=0;retry<2;retry++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    long start=File.Exists(tmp)?new FileInfo(tmp).Length:0;
                    if(start>=bytes) {File.Delete(tmp);start=0;}
                    using var request=new HttpRequestMessage(HttpMethod.Get,Https(address));
                    if(start>0) request.Headers.Range=new(start,null);
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(40));
                    using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
                    if(response.StatusCode==HttpStatusCode.OK) start=0;
                    else if(response.StatusCode!=HttpStatusCode.PartialContent ||
                            response.Content.Headers.ContentRange?.From!=start || response.Content.Headers.ContentRange?.Length!=bytes)
                    {
                        if(response.StatusCode==HttpStatusCode.RequestedRangeNotSatisfiable) File.Delete(tmp);
                        continue;
                    }
                    if(response.Content.Headers.ContentLength is long len && len!=bytes-start) continue;
                    using(var input=await response.Content.ReadAsStreamAsync(timeout.Token))
                    using(var file=new FileStream(tmp,start==0?FileMode.Create:FileMode.Append,FileAccess.Write,FileShare.None))
                    {
                        byte[] buf=new byte[131072];
                        int n;
                        while((n=await input.ReadAsync(buf,timeout.Token))>0)
                        {
                            timeout.CancelAfter(TimeSpan.FromSeconds(40));
                            if(file.Length+n>bytes) throw new InvalidDataException();
                            await file.WriteAsync(buf.AsMemory(0,n),ct);
                            progress(file.Position);
                        }
                    }
                    if(new FileInfo(tmp).Length==bytes)
                    {
                        if(Engine.Digest(tmp)==hash) return true;
                        File.Delete(tmp);
                    }
                }
                catch(Exception ex) when(!ct.IsCancellationRequested && ex is HttpRequestException or IOException or OperationCanceledException or UriFormatException or InvalidDataException) {}
            }
        }
        return false;
    }
}
