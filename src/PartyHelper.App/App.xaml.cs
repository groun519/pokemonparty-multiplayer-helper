using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;

namespace PartyHelper.App;

public partial class App : Application
{
    private Mutex? instance;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var capture = e.Args.Length == 2 && e.Args[0] == "--capture-ui";
        if (!capture)
        {
            instance = new Mutex(true, @"Local\PokemonPartyHelper", out var first);
            if (!first)
            {
                var window = FindWindowW(null, "파티 헬퍼");
                if (window != IntPtr.Zero) { ShowWindow(window, 9); SetForegroundWindow(window); }
                Shutdown(); return;
            }
        }
        ApplyTheme();
        SystemEvents.UserPreferenceChanged += ThemeChanged;
        var main = new MainWindow(capture);
        MainWindow = main;
        if (capture)
        {
            try
            {
                ApplyTheme(false); main.Capture(System.IO.Path.Combine(e.Args[1], "light"));
                ApplyTheme(true); main.Capture(System.IO.Path.Combine(e.Args[1], "dark"));
                Shutdown();
            }
            catch (Exception error)
            {
                System.IO.Directory.CreateDirectory(e.Args[1]);
                System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "capture-error.txt"), error.ToString());
                Shutdown(1);
            }
        }
        else main.Show();
    }

    private void ThemeChanged(object sender, UserPreferenceChangedEventArgs e) => Dispatcher.BeginInvoke(() => ApplyTheme());
    private void ApplyTheme(bool? forceDark = null)
    {
        var dark = forceDark ?? (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int value && value == 0);
        var pairs = new Dictionary<string, (string Light, string Dark)> {
            ["Surface"]=("#FAFAFA","#242424"), ["Caption"]=("#F2F2F2","#2A2A2A"), ["Ink"]=("#292929","#EDEDED"),
            ["Muted"]=("#6D6D6D","#ABABAB"), ["Line"]=("#E0E0E0","#3D3D3D"), ["Footer"]=("#F5F5F5","#282828"),
            ["Hover"]=("#EAEAEA","#363636"), ["Launch"]=("#426B9D","#7C9DC7"), ["LaunchInk"]=("#FFFFFF","#172434"),
            ["NeutralButton"]=("#252525","#E9E9E9"), ["NeutralButtonInk"]=("#FAFAFA","#242424"),
            ["StatusGray"]=("#85858D","#96969F"), ["StatusAmber"]=("#C88B13","#E9B449"),
            ["StatusGreen"]=("#219653","#53C985"), ["StatusRed"]=("#D24545","#F07676"), ["ErrorInk"]=("#AB3838","#E9A3A0") };
        foreach (var pair in pairs)
            Resources[pair.Key] = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(dark ? pair.Value.Dark : pair.Value.Light));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= ThemeChanged;
        instance?.Dispose();
        base.OnExit(e);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowW(string? className, string name);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(IntPtr window);
}
