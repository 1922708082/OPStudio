using Microsoft.Win32;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OPStudio;
static class GpuNames
{
    const string ClassPath=@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
    const string History=@"SOFTWARE\OPStudio\DisplayNames";
    static string Hash(string text)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    public static string Token(Adapter a)=>Hash(JsonSerializer.Serialize(a));
    static Adapter? Read(string slot,RegistryKey key)
    {
        string Get(string field)=>key.GetValue(field,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string??"";
        string id=Get("MatchingDeviceId"),version=Get("DriverVersion"),driver=Get("DriverDesc");
        if(!id.StartsWith(@"pci\ven_10de&dev_",StringComparison.OrdinalIgnoreCase)||version==""||
           Get("ProviderName")!="NVIDIA"||driver==""||key.GetValueKind("DriverDesc")!=RegistryValueKind.String)return null;
        var fingerprint=Hash(string.Join("|",slot,id,version,Get("InfPath"),Get("NetCfgInstanceId"),Get("DriverDate"),Get("DeviceInstanceID")));
        using var saved=Registry.LocalMachine.OpenSubKey(History);
        var json=saved?.GetValue(slot) as string;
        return new(slot,fingerprint,driver,json==null?null:JsonSerializer.Deserialize<AliasBackup>(json)??throw new IOException("名称备份异常。"));
    }
    public static Adapter[] List()
    {
        var result=new List<Adapter>();
        try
        {
            using var parent=Registry.LocalMachine.OpenSubKey(ClassPath)!;
            foreach(var slot in parent.GetSubKeyNames().Where(x=>Regex.IsMatch(x,@"^[0-9]{4}$")))
            {
                using var key=parent.OpenSubKey(slot);
                if(key!=null&&Read(slot,key) is Adapter card)result.Add(card);
            }
        }
        catch(Exception){return [];}
        return result.ToArray();
    }
    // 提权操作只接受固定显示设备类中的四位编号和内置名称序号，不能指定注册表路径或值。
    public static int Apply(string[] args)
    {
        try
        {
            if(args.Length!=4||!Regex.IsMatch(args[1],@"\A[0-9]{4}\z")||!int.TryParse(args[2],out int index))return 2;
            using var gate=new Mutex(true,@"Local\OPStudio-DisplayNames",out bool acquired);
            if(!acquired)return 3;
            string slot=args[1];
            using var key=Registry.LocalMachine.OpenSubKey(ClassPath+"\\"+slot,true)!;
            var card=Read(slot,key);
            if(card==null||Token(card)!=args[3])return 4;
            var next=AliasPolicy.Prepare(card,index);
            if(MessageBox.Show("即将修改 Windows 的显卡显示名称。\n\n"+card.Current+"  →  "+next.Pending+
                "\n\n不改变硬件能力或设备 ID。可能需要重启 Windows 才能看到变化。确认继续？",
                "OP工作台 · 显卡伪装",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return 5;
            if(Read(slot,key)!=card)return 4;
            using var saved=Registry.LocalMachine.CreateSubKey(History);
            saved.SetValue(slot,JsonSerializer.Serialize(next),RegistryValueKind.String);
            saved.Flush();
            key.SetValue("DriverDesc",next.Pending!,RegistryValueKind.String);
            key.Flush();
            if(Read(slot,key)?.Current!=next.Pending)return 4;
            if(next.Pending==next.Original)saved.DeleteValue(slot);
            else saved.SetValue(slot,JsonSerializer.Serialize(next with {Applied=next.Pending!,Pending=null}),RegistryValueKind.String);
            return 0;
        }
        catch(Exception){return 1;}
    }
}
sealed partial class Shell
{
    Adapter[] cards=GpuNames.List();
    async Task ChangeName(JsonElement request)
    {
        if(Test)throw new IOException("界面自检不允许更改驱动名称。");
        var card=cards.Single(c=>c.Slot==request.GetProperty("slot").GetString());
        int index=request.GetProperty("choice").GetInt32();
        var plan=AliasPolicy.Prepare(card,index);
        var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=true,Verb="runas"};
        foreach(string arg in new[]{"--display-name",card.Slot,index.ToString(),GpuNames.Token(card)})start.ArgumentList.Add(arg);
        try
        {
            using var proc=Process.Start(start)??throw new IOException("不能启动名称管理程序。");
            await proc.WaitForExitAsync();
            if(proc.ExitCode==5)return;
            if(proc.ExitCode!=0)throw new IOException("显卡或驱动信息发生变化，或没有写入权限。请刷新后检查当前名称。");
            Log("已更新显卡显示名为 "+plan.Pending+"，部分程序需重启 Windows 后生效。");
        }
        catch(System.ComponentModel.Win32Exception ex) when(ex.NativeErrorCode==1223){Log("已取消显卡名称修改。");}
        finally{cards=GpuNames.List();}
    }
}
