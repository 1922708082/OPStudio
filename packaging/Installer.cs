// SPDX-License-Identifier: MPL-2.0
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Threading.Tasks;
using Microsoft.Win32;
using Forms=System.Windows.Forms;

class Installer
{
    static Window window;
    static bool busy,done,preview;
    static string destination,previous,version;
    static T Find<T>(string key) where T:class {return (T)window.FindName(key);}
    static Button Button(string key){return Find<Button>(key);}
    static TextBlock Label(string key){return Find<TextBlock>(key);}
    static Stream Data(string name){return Assembly.GetExecutingAssembly().GetManifestResourceStream(name);}
    static string Value(string name){return Registry.GetValue(@"HKEY_CURRENT_USER\Software\OPStudio",name,null) as string;}
    static string AppPath(string dir){return Path.Combine(dir,"OP工作台.exe");}
    static string Canonical(string value){
        string raw=value.Trim();
        if(raw.Length<4||raw[1]!=':'||raw[2]!='\\'||raw.IndexOfAny(new[]{'"','\r','\n','*','?','|','<','>'})>=0)
            throw new IOException("请选择本机磁盘上的独立安装目录。");
        var path=Path.GetFullPath(raw).TrimEnd('\\');
        if(path.Length<4||path.Length>205||new DriveInfo(Path.GetPathRoot(path)).DriveType!=DriveType.Fixed)
            throw new IOException("请选择本机固定磁盘上长度合适的目录。");
        if(Directory.Exists(path)&&!path.Equals(previous,StringComparison.OrdinalIgnoreCase)&&
           Directory.GetFileSystemEntries(path).Length>0)throw new IOException("请选择空文件夹，避免覆盖其他文件。");
        return path;
    }
    static void Hint(string text){Label("Hint").Text=text;}
    static void Stage(string title,string line,string detail){
        Label("Title").Text=title;
        Label("Phase").Text=line;
        Label("Detail").Text=detail;
        Find<StackPanel>("Options").Visibility=Visibility.Collapsed;
        Find<StackPanel>("Status").Visibility=Visibility.Visible;
    }
    static string Unpack(string target)
    {
        Directory.CreateDirectory(target);
        string file=Path.Combine(target,"OPStudio.msi");
        using(var source=Data("package"))
        using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))source.CopyTo(output);
        using(var sha=SHA256.Create())
        using(var input=File.OpenRead(file))
        using(var digest=new StreamReader(Data("digest")))
            if(BitConverter.ToString(sha.ComputeHash(input)).Replace("-","")!=digest.ReadToEnd().Trim().ToUpperInvariant())
                throw new IOException("安装文件校验失败，请重新下载。");
        return file;
    }
    static int Install(string msi,string folder,bool desktop,string log)
    {
        if(preview)throw new InvalidOperationException("预览模式不会安装。");
        string arguments="/i \""+msi+"\" /qn /norestart OPFOLDER=\""+folder+"\" OPDESKTOP="+(desktop?"1":"0")+" /L*v \""+log+"\"";
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"msiexec.exe"),arguments);
        start.UseShellExecute=false;start.CreateNoWindow=true;
        using(var p=Process.Start(start)){p.WaitForExit();return p.ExitCode;}
    }
    static async void Proceed(object sender,RoutedEventArgs args)
    {
        if(busy||preview)return;
        if(done){
            if(Find<CheckBox>("Launch").IsChecked==true){
                try{Process.Start(new ProcessStartInfo(AppPath(destination)){WorkingDirectory=destination,UseShellExecute=false});}
                catch(Exception ex){Hint(ex.Message);return;}
            }
            window.Close();return;
        }
        string temp=Path.Combine(Path.GetTempPath(),"OPSetup-"+Guid.NewGuid().ToString("N"));
        try{
            destination=Canonical(Find<TextBox>("Folder").Text);
            if(Process.GetProcessesByName("OP工作台").Length!=0)throw new IOException("请退出正在运行的 OP工作台，再继续安装。");
            if(Value("Version")==version)throw new IOException("已安装相同版本，可从开始菜单打开。");
            bool desktop=Find<CheckBox>("Desktop").IsChecked==true;
            busy=true;Button("Go").IsEnabled=Button("Cancel").IsEnabled=Button("CloseWindow").IsEnabled=false;
            Hint("请保持安装窗口打开");
            Stage("正在安装","正在校验安装文件","正在检查安装包的完整性…");
            string file=await Task.Run(()=>Unpack(temp));
            Stage("正在安装","正在部署工作台","正在写入应用文件，并按你的选择创建快捷方式。");
            var logs=Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OPStudio","Logs"));
            int code=await Task.Run(()=>Install(file,destination,desktop,Path.Combine(logs.FullName,"setup.log")));
            if(code!=0&&code!=3010)throw new IOException("安装失败（"+code+"）。日志位于 "+logs.FullName);
            if(code==3010)Find<CheckBox>("Launch").IsChecked=false;
            if(!File.Exists(AppPath(destination))&&code==0)throw new IOException("安装目录验证失败，请查看安装日志。");
            done=true;
            Stage("安装完成","OP工作台已就绪",code==3010?"重启 Windows 后即可使用。":"安装位置  "+destination);
            Label("Subtitle").Text="打开工作台后，可在资源页选择需要的组件。";
            Find<ProgressBar>("Bar").IsIndeterminate=false;Find<ProgressBar>("Bar").Value=100;
            Button("Cancel").Visibility=Visibility.Collapsed;
            Button("Go").Content=Find<CheckBox>("Launch").IsChecked==true?"启动工作台":"完成";
            Hint("已完成文件校验和安装");
        }catch(Exception ex){
            Hint(ex.Message);Label("Hint").Foreground=Brushes.LightSalmon;
            Label("Title").Text="检查安装选项";
            Find<StackPanel>("Options").Visibility=Visibility.Visible;
            Find<StackPanel>("Status").Visibility=Visibility.Collapsed;
        }finally{
            busy=false;Button("Go").IsEnabled=Button("Cancel").IsEnabled=Button("CloseWindow").IsEnabled=true;
            try{if(Directory.Exists(temp)){File.Delete(Path.Combine(temp,"OPStudio.msi"));Directory.Delete(temp,false);}}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    static void Browse(object sender,RoutedEventArgs e)
    {
        using(var picker=new Forms.FolderBrowserDialog()){
            picker.Description="选择安装工作台的父目录，程序会自动创建 OP工作台 文件夹。";
            picker.SelectedPath=Find<TextBox>("Folder").Text;
            if(picker.ShowDialog()!=Forms.DialogResult.OK)return;
            string dir=picker.SelectedPath;
            Find<TextBox>("Folder").Text=Path.GetFileName(dir)=="OP工作台"?dir:Path.Combine(dir,"OP工作台");
        }
    }
    static void Snapshot(string path)
    {
        window.UpdateLayout();
        var image=new RenderTargetBitmap((int)window.Width,(int)window.Height,96,96,PixelFormats.Pbgra32);
        image.Render(window);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
        using(var f=new FileStream(path,FileMode.CreateNew))png.Save(f);
    }
    [STAThread] static int Main(string[] args)
    {
        try{
            preview=args.Length>0;
            if(preview&&(args.Length!=2||args[0]!="--preview"||!Directory.Exists(args[1])))return 2;
            using(var source=Data("layout"))window=(Window)XamlReader.Load(source);
            var brand=new BitmapImage();brand.BeginInit();brand.CacheOption=BitmapCacheOption.OnLoad;
            using(var src=Data("logo")){brand.StreamSource=src;brand.EndInit();}
            window.Icon=brand;Find<Image>("Logo").Source=brand;
            using(var reader=new StreamReader(Data("version")))version=reader.ReadToEnd().Trim();
            Label("VersionLabel").Text="v"+version+"   正式版";
            previous=(Value("InstallDir")??"").TrimEnd('\\');
            Find<TextBox>("Folder").Text=previous.Length>0?previous:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","OP工作台");
            Find<CheckBox>("Desktop").IsChecked=Value("Desktop")==null||Value("Desktop")=="1";
            string installed=Value("Version");
            if(!String.IsNullOrEmpty(installed)&&installed!=version){
                Label("Title").Text="升级 OP工作台";
                Label("Subtitle").Text="v"+installed+"  →  v"+version+"      保留你的游戏库、缓存和备份。";
                Button("Go").Content="立即升级";
            }
            Label("SizeHint").Text="工作台约需 60 MB 磁盘空间，游戏资源另计。";
            Find<Grid>("DragBar").MouseLeftButtonDown+=(s,e)=>{if(e.LeftButton==System.Windows.Input.MouseButtonState.Pressed)window.DragMove();};
            Button("Go").Click+=Proceed;Button("Cancel").Click+=(s,e)=>window.Close();
            Button("Browse").Click+=Browse;Button("Minimize").Click+=(s,e)=>window.WindowState=WindowState.Minimized;
            Button("CloseWindow").Click+=(s,e)=>window.Close();window.Closing+=(s,e)=>{if(busy)e.Cancel=true;};
            if(SystemParameters.ClientAreaAnimation)window.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(240)));
            if(preview)window.ContentRendered+=async (s,e)=>{
                await Task.Delay(520);
                Snapshot(Path.Combine(args[1],"Setup.png"));
                await Task.Run(()=>Unpack(args[1]));
                Stage("正在安装","正在部署工作台","正在写入应用文件，并按你的选择创建快捷方式。");
                Button("Go").IsEnabled=Button("Cancel").IsEnabled=false;
                await Task.Delay(400);
                Snapshot(Path.Combine(args[1],"Progress.png"));
                window.Close();
            };
            window.ShowDialog();return 0;
        }catch(Exception e){
            if(preview){Console.Error.WriteLine(e.ToString());return 1;}
            MessageBox.Show(e.Message,"OP工作台安装向导");return 1;
        }
    }
}
