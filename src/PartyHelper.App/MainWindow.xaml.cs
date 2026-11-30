using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PartyHelper.Core;

namespace PartyHelper.App;

public partial class MainWindow : Window
{
    private readonly SessionLog log = new();
    private readonly ObservableCollection<LogEntry> displayedLogs = [];
    private readonly SettingsStore settingsStore = new(SettingsStore.DefaultDirectory);
    private AppSettings settings;
    private HostingSession? session;
    private GameRuntime? runtime;
    private string? activeFolder;
    private SessionState state = new(SessionPhase.Idle);
    private bool closing;
    private bool closed;
    private readonly bool captureOnly;

    public MainWindow(bool captureOnly = false)
    {
        InitializeComponent();
        this.captureOnly = captureOnly;
        settings = captureOnly ? new AppSettings() : settingsStore.Load();
        LogItems.ItemsSource = displayedLogs;
        log.Added += entry => {
            if (Dispatcher.CheckAccess()) AppendLog(entry);
            else Dispatcher.BeginInvoke(() => { if (!closed) AppendLog(entry); });
        };
        UpdateFolder();
        UpdateLogExpansion();
    }

    private void AppendLog(LogEntry entry)
    {
        var follow = LogScroll.ScrollableHeight - LogScroll.VerticalOffset < 24;
        displayedLogs.Add(entry);
        while (displayedLogs.Count > 500) displayedLogs.RemoveAt(0);
        CopyLogsButton.IsEnabled = displayedLogs.Count > 0;
        if (follow && settings.LogsOpen) Dispatcher.BeginInvoke(LogScroll.ScrollToEnd);
    }

    private async void RunOrStop(object sender, RoutedEventArgs e)
    {
        try
        {
            if (state.Busy) { if (session is not null) await session.StopAsync(); return; }
            if (settings.GameFolder is null && !SelectFolder()) return;
            var installation = GameInstallation.Inspect(settings.GameFolder!);
            if (session is null || activeFolder != installation.Folder)
            {
                if (session is not null) await session.DisposeAsync();
                runtime?.Dispose();
                runtime = new GameRuntime(installation, log);
                var provider = new PortalRelayProvider(log, Path.Combine(SettingsStore.DefaultDirectory, "portal"));
                session = new HostingSession(runtime, provider, installation.Port, log);
                session.Changed += next => Dispatcher.BeginInvoke(() => { if (!closed) UpdateState(next); });
                activeFolder = installation.Folder;
            }
            HelpPane.Visibility = Visibility.Collapsed;
            UpdateState(new(SessionPhase.Starting, "서버 준비 중"));
            await session.StartAsync();
        }
        catch (Exception error)
        {
            log.Write("오류", error.Message, true);
            UpdateState(new(SessionPhase.Failed, error.Message));
        }
    }

    private void UpdateState(SessionState next)
    {
        state = next;
        StatusPanel.Visibility = next.Phase == SessionPhase.Idle ? Visibility.Collapsed : Visibility.Visible;
        StatusText.Text = next.Phase switch {
            SessionPhase.Starting => "준비 중", SessionPhase.Hosting => "호스팅 중", SessionPhase.Failed => "연결 실패",
            SessionPhase.Stopping => "종료 중", SessionPhase.Stopped => "종료됨", _ => "" };
        StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, next.Phase switch {
            SessionPhase.Starting or SessionPhase.Stopping => "StatusAmber", SessionPhase.Hosting => "StatusGreen",
            SessionPhase.Failed => "StatusRed", _ => "StatusGray" });
        ActionText.Text = next.Phase switch {
            SessionPhase.Starting => "취소", SessionPhase.Hosting => "호스팅 종료", SessionPhase.Stopping => "종료 중",
            SessionPhase.Failed => "다시 시도", _ => "게임 실행" };
        ActionIcon.Text = next.Phase == SessionPhase.Hosting ? "\uE71A" : "\uE768";
        ActionIcon.Visibility = next.Phase is SessionPhase.Starting or SessionPhase.Stopping or SessionPhase.Failed ? Visibility.Collapsed : Visibility.Visible;
        var launch = next.Phase is SessionPhase.Idle or SessionPhase.Stopped;
        ActionButton.SetResourceReference(BackgroundProperty, launch ? "Launch" : next.Phase == SessionPhase.Failed ? "NeutralButton" : "Surface");
        ActionButton.SetResourceReference(ForegroundProperty, launch ? "LaunchInk" : next.Phase == SessionPhase.Failed ? "NeutralButtonInk" : "Ink");
        ActionButton.BorderThickness = next.Phase is SessionPhase.Starting or SessionPhase.Hosting ? new Thickness(1) : new Thickness(0);
        ActionButton.IsEnabled = next.Phase != SessionPhase.Stopping && !closing;
        CancelButton.Visibility = next.Phase == SessionPhase.Failed ? Visibility.Visible : Visibility.Collapsed;
        FolderButton.IsEnabled = !next.Busy && !closing;
        Code.Text = next.Address ?? "—";
        Code.SetResourceReference(ForegroundProperty, next.Address is null ? "Muted" : "Ink");
        CopyCodeButton.IsEnabled = next.Phase == SessionPhase.Hosting && next.Address is not null;
        Message.Text = next.Phase == SessionPhase.Failed ? next.Detail : "";
        Message.ToolTip = string.IsNullOrEmpty(next.Detail) ? null : next.Detail;
    }

    private void CancelFailure(object sender, RoutedEventArgs e) => UpdateState(new(SessionPhase.Idle));

    private void ChooseFolder(object sender, RoutedEventArgs e) => SelectFolder();
    private bool SelectFolder()
    {
        if (state.Busy) return false;
        if (runtime?.GameRunning == true) { Message.Text = "게임을 종료한 뒤 폴더를 변경하세요."; return false; }
        var dialog = new OpenFolderDialog { Title = "포켓몬 파티 게임 폴더 선택" };
        if (Directory.Exists(settings.GameFolder)) dialog.InitialDirectory = settings.GameFolder;
        if (dialog.ShowDialog(this) != true) return false;
        settings = settings with { GameFolder = dialog.FolderName };
        SaveSettings(); UpdateFolder();
        log.Write("폴더", "게임 폴더 등록");
        return true;
    }

    private void UpdateFolder()
    {
        FolderPath.Text = settings.GameFolder ?? "게임 폴더 선택";
        FolderPath.ToolTip = settings.GameFolder;
        FolderButton.Content = settings.GameFolder is null ? "선택" : "변경";
    }

    private void SaveSettings()
    {
        if (captureOnly) return;
        try { settingsStore.Save(settings); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { log.Write("설정", "설정을 저장하지 못했습니다.", true); }
    }

    private void ToggleLogs(object sender, RoutedEventArgs e)
    {
        settings = settings with { LogsOpen = !settings.LogsOpen };
        UpdateLogExpansion(); SaveSettings();
    }

    private void UpdateLogExpansion()
    {
        LogPane.Visibility = settings.LogsOpen ? Visibility.Visible : Visibility.Collapsed;
        LogsRow.Height = new GridLength(settings.LogsOpen ? 184 : 0);
        Height = settings.LogsOpen ? 438 : 254;
        LogsArrow.Text = settings.LogsOpen ? "⌄" : "›";
        System.Windows.Automation.AutomationProperties.SetName(LogsButton, settings.LogsOpen ? "실행 로그 접기" : "실행 로그 펼치기");
        if (settings.LogsOpen) LogScroll.ScrollToEnd();
    }

    private void CopyCode(object sender, RoutedEventArgs e)
    {
        if (state.Phase != SessionPhase.Hosting || state.Address is null) return;
        Copy(state.Address, "복사됨");
    }
    private void CopyLogs(object sender, RoutedEventArgs e) => Copy(string.Join(Environment.NewLine, log.Entries), "로그 복사됨");
    private void Copy(string value, string message)
    {
        try { Clipboard.SetText(value); Message.Text = message; }
        catch (ExternalException) { Message.Text = "복사하지 못했습니다. 다시 시도하세요."; }
    }

    private void ToggleHelp(object sender, RoutedEventArgs e)
    {
        if (HelpPane.Visibility == Visibility.Visible) HideHelp();
        else { HelpPane.Visibility = Visibility.Visible; HelpClose.Focus(); }
    }
    private void HideHelp() { HelpPane.Visibility = Visibility.Collapsed; HelpButton.Focus(); }
    private void WindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && HelpPane.Visibility == Visibility.Visible) { HideHelp(); e.Handled = true; }
        else if (e.Key == Key.F1) { ToggleHelp(sender, e); e.Handled = true; }
    }
    private void WindowPointerDown(object sender, MouseButtonEventArgs e)
    {
        if (HelpPane.Visibility == Visibility.Visible && !HelpPane.IsMouseOver && !HelpButton.IsMouseOver)
            HelpPane.Visibility = Visibility.Collapsed;
    }
    private void MinimizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();

    private async void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (closed) return;
        e.Cancel = true;
        if (closing) return;
        closing = true; ActionButton.IsEnabled = false; FolderButton.IsEnabled = false;
        try { if (session is not null) await session.DisposeAsync(); }
        catch (Exception error) { log.Write("정리", error.Message, true); }
        finally { runtime?.Dispose(); closed = true; Close(); }
    }

    public void Capture(string directory)
    {
        Directory.CreateDirectory(directory);
        var layout = new List<object>();
        var actionOrigin = new Point();
        foreach (var phase in Enum.GetValues<SessionPhase>())
        {
            UpdateState(new(phase, phase == SessionPhase.Failed ? "연결 검증 예시" : "", phase == SessionPhase.Hosting ? "203.0.113.42:24186" : null));
            ArrangeFrame();
            var origin = ActionButton.TranslatePoint(new Point(), Frame);
            if (phase == SessionPhase.Idle) actionOrigin = origin;
            if (Height != 254 || Math.Abs(origin.X - actionOrigin.X) > .1 || Math.Abs(origin.Y - actionOrigin.Y) > .1)
                throw new InvalidOperationException("State transition changed the native window layout.");
            layout.Add(new { phase = phase.ToString(), width = Width, height = Height, buttonX = origin.X, buttonY = origin.Y, canCopy = CopyCodeButton.IsEnabled });
        }
        UpdateState(new(SessionPhase.Idle));
        SaveImage(Path.Combine(directory, "idle.png"));
        log.Write("검증", "화면 렌더링 확인 · 실제 호스팅 실행 아님");
        LogsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        if (Height != 438 || LogPane.Visibility != Visibility.Visible) throw new InvalidOperationException("Log expansion failed.");
        SaveImage(Path.Combine(directory, "logs.png"));
        HelpButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        if (Height != 438 || HelpPane.Visibility != Visibility.Visible) throw new InvalidOperationException("Help changed the window layout.");
        SaveImage(Path.Combine(directory, "help.png"));
        HelpClose.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        LogsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        if (Height != 254 || HelpPane.Visibility != Visibility.Collapsed) throw new InvalidOperationException("Help/log collapse failed.");
        File.WriteAllText(Path.Combine(directory, "checks.json"), JsonSerializer.Serialize(new { passed = true, states = layout, logToggle = true, helpToggle = true }, new JsonSerializerOptions { WriteIndented = true }));
    }
    private void ArrangeFrame()
    {
        Frame.Measure(new Size(Width, Height));
        Frame.Arrange(new Rect(0, 0, Width, Height));
        Frame.UpdateLayout();
    }
    private void SaveImage(string path)
    {
        ArrangeFrame();
        var image = new RenderTargetBitmap((int)Width, (int)Height, 96, 96, PixelFormats.Pbgra32);
        image.Render(Frame);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var output = File.Create(path); encoder.Save(output);
    }
}
