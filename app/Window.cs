using System.Runtime.InteropServices;
namespace OPStudio;
sealed partial class Shell
{
    [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr h,int attr,ref int value,int size);
    [DllImport("user32.dll")]static extern bool ReleaseCapture();
    [DllImport("user32.dll")]static extern IntPtr SendMessage(IntPtr h,int msg,IntPtr wp,IntPtr lp);
    void ConfigureWindow()
    {
        FormBorderStyle=FormBorderStyle.None;
        BackColor=Color.FromArgb(14,17,28);
        HandleCreated+=(_,_)=>{
            int round=2,none=-2;
            DwmSetWindowAttribute(Handle,33,ref round,4);
            DwmSetWindowAttribute(Handle,34,ref none,4);
        };
        Resize+=(_,_)=>{
            if(view.CoreWebView2!=null)
                Send(new {maximized=WindowState==FormWindowState.Maximized});
        };
    }
    void WindowCommand(string op)
    {
        switch(op)
        {
            case "close":BeginInvoke(Close);break;
            case "min":WindowState=FormWindowState.Minimized;break;
            case "max":
                if(WindowState==FormWindowState.Maximized)WindowState=FormWindowState.Normal;
                else
                {
                    var display=Screen.FromHandle(Handle);
                    var work=display.WorkingArea;
                    work.Offset(-display.Bounds.Left,-display.Bounds.Top);
                    MaximizedBounds=work;
                    WindowState=FormWindowState.Maximized;
                }
                break;
            case "drag":
                if(WindowState==FormWindowState.Maximized)
                {
                    var at=Cursor.Position;
                    double ratio=(double)(at.X-Left)/Width;
                    WindowState=FormWindowState.Normal;
                    Location=new(at.X-(int)(ratio*Width),at.Y-18);
                }
                ReleaseCapture();SendMessage(Handle,0xA1,2,0);break;
            default:
                if(WindowState==FormWindowState.Normal&&int.TryParse(op,out int edge)&&edge is >=1 and <=8)
                {
                    ReleaseCapture();
                    SendMessage(Handle,0x112,0xF000+edge,0);
                }
                break;
        }
    }
}
