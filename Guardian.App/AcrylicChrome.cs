using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
namespace Guardian.App;

// Keep a normal composited HWND (not AllowsTransparency/layered) for official DWM acrylic.
internal static class AcrylicChrome
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
    [StructLayout(LayoutKind.Sequential)] struct Rect {public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo {public int Size;public Rect Monitor,Work;public uint Flags;}
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
    [DllImport("user32.dll", CharSet=CharSet.Auto)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
    static int Attr(IntPtr hwnd,int attr,int value)=>DwmSetWindowAttribute(hwnd,attr,ref value,4);

    internal static System.Windows.Rect WorkArea(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var monitor = MonitorFromWindow(handle, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!double.IsFinite(window.Left) || !double.IsFinite(window.Top) || !GetWindowRect(handle, out var rect) ||
            monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return SystemParameters.WorkArea;
        var dpi = VisualTreeHelper.GetDpi(window);
        return new System.Windows.Rect(
            window.Left + (info.Work.Left - rect.Left) / dpi.DpiScaleX,
            window.Top + (info.Work.Top - rect.Top) / dpi.DpiScaleY,
            (info.Work.Right - info.Work.Left) / dpi.DpiScaleX,
            (info.Work.Bottom - info.Work.Top) / dpi.DpiScaleY);
    }

    internal static void Attach(Window window, System.Windows.Controls.Border surface, Action<string>? status=null)
    {
        IntPtr handle=IntPtr.Zero;
        var solid=new SolidColorBrush(Color.FromRgb(24,28,35));
        var tint=new SolidColorBrush(Color.FromArgb(72,14,19,27));
        void Apply()
        {
            if(handle==IntPtr.Zero)return;
            var chrome=WindowChrome.GetWindowChrome(window);
            bool supported=false;bool rounded=false;
            try
            {
                if(OperatingSystem.IsWindowsVersionAtLeast(10,0,22000)){Attr(handle,20,1);rounded=Attr(handle,33,2)==0;}
                // DWMWA_BORDER_COLOR=34; DWMWA_COLOR_NONE suppresses only the OS outer frame.
                if(OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))Attr(handle,34,unchecked((int)0xFFFFFFFEu));
                if(rounded&&OperatingSystem.IsWindowsVersionAtLeast(10,0,22621)&&!SystemParameters.HighContrast)
                {
                    if(chrome!=null)chrome.GlassFrameThickness=new Thickness(-1);
                    supported=Attr(handle,38,3)==0; // DWMSBT_TRANSIENTWINDOW: Desktop Acrylic
                }
                if(!supported){if(OperatingSystem.IsWindowsVersionAtLeast(10,0,22621))Attr(handle,38,1);if(chrome!=null)chrome.GlassFrameThickness=new Thickness(0);}
            }catch(Exception ex){StartupLog.Write("Acrylic unavailable: "+ex.Message);supported=false;if(chrome!=null)chrome.GlassFrameThickness=new Thickness(0);}
            if(chrome!=null)chrome.CornerRadius=new CornerRadius(supported?0:8);
            window.Background=supported?Brushes.Transparent:solid;
            if(HwndSource.FromHwnd(handle)?.CompositionTarget is HwndTarget target)target.BackgroundColor=supported?Colors.Transparent:solid.Color;
            surface.Background=supported?tint:solid;
            surface.BorderThickness=new Thickness(0);
            // The HWND defines the silhouette. A second radius here exposes the backdrop between the two arcs.
            surface.CornerRadius=new CornerRadius(0);
            StartupLog.Write($"Chrome: acrylic request={supported}; DWM round request={rounded}");
        }
        window.SourceInitialized+=(_,_)=>{handle=new WindowInteropHelper(window).Handle;Apply();};
        window.Loaded+=(_,_)=>Apply();
        // High contrast may be changed while the app is running.
        System.ComponentModel.PropertyChangedEventHandler changed=(_,e)=>{if(e.PropertyName==nameof(SystemParameters.HighContrast))window.Dispatcher.InvokeAsync(Apply);};
        SystemParameters.StaticPropertyChanged+=changed;
        window.Closed+=(_,_)=>{SystemParameters.StaticPropertyChanged-=changed;handle=IntPtr.Zero;};
    }
}
