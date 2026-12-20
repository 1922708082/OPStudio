namespace OPStudio;
record AliasBackup(string Fingerprint,string Original,string Applied,string? Pending=null);
record Adapter(string Slot,string Fingerprint,string Current,AliasBackup? Backup)
{
    public string Original=>Backup?.Original??Current;
    public bool Conflict=>Backup!=null&&(Backup.Fingerprint!=Fingerprint||
        (Current!=Backup.Applied&&Current!=Backup.Pending));
}
static class AliasPolicy
{
    public static readonly string[] Names=[
        "NVIDIA GeForce RTX 5090","NVIDIA GeForce RTX 5080","NVIDIA GeForce RTX 5070 Ti",
        "NVIDIA GeForce RTX 5070","NVIDIA GeForce RTX 5060","NVIDIA GeForce RTX 4090",
        "NVIDIA GeForce RTX 4080","NVIDIA GeForce RTX 4070","NVIDIA GeForce RTX 4060",
        "NVIDIA GeForce RTX 3090","NVIDIA GeForce RTX 3080 Ti","NVIDIA GeForce RTX 3080",
        "NVIDIA GeForce RTX 3070","NVIDIA GeForce RTX 3060","NVIDIA GeForce RTX 2080 Ti",
        "NVIDIA GeForce RTX 2060","NVIDIA GeForce GTX 1080 Ti","NVIDIA GeForce GTX 1080",
        "NVIDIA GeForce GTX 1070","NVIDIA GeForce GTX 1060"];
    public static AliasBackup Prepare(Adapter card,int index)
    {
        if(card.Conflict)throw new IOException("驱动或显示名称已变化，保留原备份并停止写入。");
        if(index< -1||index>=Names.Length||index==-1&&card.Backup==null)
            throw new IOException("请选择预设或已有的原始名称。");
        if(string.IsNullOrWhiteSpace(card.Original)||card.Original.Length>180||card.Original.Any(char.IsControl))
            throw new IOException("无法识别原始显卡名称。");
        return new(card.Fingerprint,card.Original,card.Current,index<0?card.Original:Names[index]);
    }
}

