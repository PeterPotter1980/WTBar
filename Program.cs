using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shell;

namespace WTBar;

static class Native
{
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
    public struct POINT { public int X, Y; }
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern uint SendInput(uint n, INPUT[] inp, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);

    public const int GWL_EXSTYLE = -20, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80;

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT { public uint type; public KEYBDINPUT ki; public long pad; }
    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public IntPtr extra; }

    const uint KEYUP = 2, EXTENDED = 1;

    static INPUT K(ushort vk, bool up, bool ext) => new()
    {
        type = 1,
        ki = new KEYBDINPUT { vk = vk, flags = (up ? KEYUP : 0) | (ext ? EXTENDED : 0) }
    };

    public static void Chord(ushort[] mods, ushort key, bool ext = false)
    {
        var l = new List<INPUT>();
        foreach (var m in mods) l.Add(K(m, false, false));
        l.Add(K(key, false, ext)); l.Add(K(key, true, ext));
        foreach (var m in mods.Reverse()) l.Add(K(m, true, false));
        SendInput((uint)l.Count, l.ToArray(), Marshal.SizeOf<INPUT>());
    }

    public static void TypeText(string text)
    {
        var l = new List<INPUT>();
        foreach (var c in text)
        {
            if (c == '\r') continue;
            if (c == '\n') { l.Add(K(0x0D, false, false)); l.Add(K(0x0D, true, false)); continue; }
            l.Add(new INPUT { type = 1, ki = new KEYBDINPUT { scan = c, flags = 4 } });
            l.Add(new INPUT { type = 1, ki = new KEYBDINPUT { scan = c, flags = 4 | KEYUP } });
        }
        if (l.Count > 0) SendInput((uint)l.Count, l.ToArray(), Marshal.SizeOf<INPUT>());
    }

    public static bool IsWt(IntPtr h)
    {
        if (h == IntPtr.Zero) return false;
        GetWindowThreadProcessId(h, out var pid);
        try { return Process.GetProcessById((int)pid).ProcessName == "WindowsTerminal"; }
        catch { return false; }
    }

    // Visible frame of a window in physical pixels (excludes the invisible resize border).
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);

    // Terminal's visible frame in this app's coordinates. DWM reports real pixels, but this app is
    // system-DPI aware, so on a monitor with a different scale its coordinates are stretched;
    // the window rect, read both ways, gives the factor.
    public static Rect Frame(IntPtr h)
    {
        if (DwmGetWindowAttribute(h, 9, out var d, Marshal.SizeOf<RECT>()) != 0) return Rect.Empty;
        var old = SetThreadDpiAwarenessContext(new IntPtr(-4));   // per-monitor v2: real pixels
        GetWindowRect(h, out var p);
        SetThreadDpiAwarenessContext(old);
        GetWindowRect(h, out var l);
        double pw = p.R - p.L, ph = p.B - p.T;
        if (old == IntPtr.Zero || pw <= 0 || ph <= 0) return new Rect(d.L, d.T, d.R - d.L, d.B - d.T);
        double sx = (l.R - l.L) / pw, sy = (l.B - l.T) / ph;
        return new Rect(l.L + (d.L - p.L) * sx, l.T + (d.T - p.T) * sy, (d.R - d.L) * sx, (d.B - d.T) * sy);
    }

    public static void NoActivate(Window w)
    {
        var h = new WindowInteropHelper(w).Handle;
        SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }
}

record Btn(string Glyph, string Tip, ushort[] Mods, ushort Key, bool Ext = false, string Font = "Segoe Fluent Icons");

record Theme(string Name, Color Bg, Color Fg, Color Accent);

class Settings
{
    public string Theme { get; set; } = "Neon Cyan";
    public bool Vertical { get; set; }
    public string Dock { get; set; } = "top";   // float | top | left | right
    public double Left { get; set; } = double.NaN;
    public double Top { get; set; } = double.NaN;
    public double Width { get; set; }
    public double Height { get; set; }
    public bool PaneClose { get; set; } = true;
    public string LauncherHotkey { get; set; } = "ctrl+alt+space";
    public string QuickSelectHotkey { get; set; } = "ctrl+alt+q";
    public string Side { get; set; } = "";
    public int ToastSeconds { get; set; } = 10;
    public bool OneRow { get; set; } = true;
    public bool ShowStats { get; set; } = true;
    public List<string> Hidden { get; set; } = new();
    public List<string> Order { get; set; } = new();
    public bool CheckUpdates { get; set; } = true;
    public DateTime LastUpdateCheck { get; set; }
    public bool AutoTabColor { get; set; } = true;
    public List<string> ColorRoots { get; set; } = new();
    public bool RunAsAdmin { get; set; }
    public string AiModel { get; set; } = "claude-sonnet-5-5";
    public string AiProvider { get; set; } = "auto";

    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WTBar");
    public static string File_ => Path.Combine(Dir, "settings.json");
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(File_), Opts) ?? new(); } catch { return new(); }
    }
    public void Save()
    {
        try { Directory.CreateDirectory(Dir); File.WriteAllText(File_, JsonSerializer.Serialize(this, Opts)); } catch { }
    }
}

// Snapshot of Windows Terminal state, gathered off the UI thread.
record WtState(IntPtr Fg, IntPtr Wt, Rect Frame, List<(AutomationElement El, Rect R)> Panes, List<(AutomationElement El, string Name, bool Selected)>? Tabs = null);

partial class Bar : Window
{
    const ushort CTRL = 0x11, SHIFT = 0x10, ALT = 0x12;
    const double Pad = 6;   // transparent margin around the visible bar (room for the glow)

    public static readonly Theme[] Themes =
    {
        new("Neon Cyan",  Color.FromArgb(240, 8, 14, 20),  Color.FromRgb(205, 240, 255), Color.FromRgb(0, 229, 255)),
        new("Matrix",     Color.FromArgb(240, 3, 10, 5),   Color.FromRgb(182, 255, 200), Color.FromRgb(0, 255, 65)),
        new("Synthwave",  Color.FromArgb(240, 20, 8, 30),  Color.FromRgb(255, 214, 245), Color.FromRgb(255, 43, 214)),
        new("Amber CRT",  Color.FromArgb(240, 18, 12, 2),  Color.FromRgb(255, 217, 160), Color.FromRgb(255, 176, 0)),
        new("Red Alert",  Color.FromArgb(240, 20, 4, 6),   Color.FromRgb(255, 208, 208), Color.FromRgb(255, 42, 60)),
        new("Ice",        Color.FromArgb(240, 8, 18, 24),  Color.FromRgb(224, 244, 255), Color.FromRgb(127, 219, 255)),
        new("Toxic",      Color.FromArgb(240, 10, 14, 2),  Color.FromRgb(236, 255, 190), Color.FromRgb(198, 255, 0)),
        new("Ultraviolet",Color.FromArgb(240, 12, 8, 26),  Color.FromRgb(226, 214, 255), Color.FromRgb(138, 92, 255)),
        new("Sunset",     Color.FromArgb(240, 22, 10, 6),  Color.FromRgb(255, 226, 210), Color.FromRgb(255, 106, 61)),
        new("Classic",    Color.FromArgb(235, 28, 28, 32), Color.FromRgb(230, 230, 230), Color.FromRgb(96, 156, 255)),
    };

    readonly Settings cfg = Settings.Load();
    Theme theme = Themes[0];
    Style btnStyle = null!;
    bool pinned, compact, applyingDock;
    DateTime forceShowUntil;
    public const string ShowEventName = @"Local\WTBar-show";
    static string G(int cp) => ((char)cp).ToString();
    IntPtr lastWt;
    readonly List<PaneCloser> closers = new();
    readonly CancellationTokenSource cts = new();

    static Btn[][] Groups => new[]
    {
        new[] {
            new Btn("", "New tab (Ctrl+Shift+T)", new[]{CTRL,SHIFT}, 0x54),
            new Btn("", "Duplicate tab (Ctrl+Shift+D)", new[]{CTRL,SHIFT}, 0x44),
        },
        new[] {
            new Btn("◫", "Split right (Alt+Shift++)", new[]{ALT,SHIFT}, 0xBB, Font: "Segoe UI Symbol"),
            new Btn("⬒", "Split down (Alt+Shift+-)", new[]{ALT,SHIFT}, 0xBD, Font: "Segoe UI Symbol"),
            new Btn("", "Close focused pane (Ctrl+Shift+W)", new[]{CTRL,SHIFT}, 0x57),
        },
        new[] {
            new Btn("", "Focus pane left (Alt+Left)", new[]{ALT}, 0x25, true),
            new Btn("", "Focus pane up (Alt+Up)", new[]{ALT}, 0x26, true),
            new Btn("", "Focus pane down (Alt+Down)", new[]{ALT}, 0x28, true),
            new Btn("", "Focus pane right (Alt+Right)", new[]{ALT}, 0x27, true),
        },
        new[] {
            new Btn("", "Smaller font (Ctrl+-)", new[]{CTRL}, 0xBD),
            new Btn("", "Bigger font (Ctrl+=)", new[]{CTRL}, 0xBB),
            new Btn("", "Scroll to bottom (Ctrl+Shift+End)", new[]{CTRL,SHIFT}, 0x23, true),
        },
        new[] {
            new Btn("", "Find (Ctrl+Shift+F)", new[]{CTRL,SHIFT}, 0x46),
            new Btn("", "Command palette (Ctrl+Shift+P)", new[]{CTRL,SHIFT}, 0x50),
            new Btn("", "Fullscreen (F11)", Array.Empty<ushort>(), 0x7A),
            new Btn("", "Settings (Ctrl+,)", new[]{CTRL}, 0xBC),
        },
        new[] {
            new Btn("", "Copy (Ctrl+Shift+C)", new[]{CTRL,SHIFT}, 0x43),
            new Btn("", "Paste (Ctrl+Shift+V)", new[]{CTRL,SHIFT}, 0x56),
        },
    };

    public Bar()
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; ShowActivated = false;
        ResizeMode = ResizeMode.CanResize;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0, GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0),
            ResizeBorderThickness = new Thickness(Pad + 2), UseAeroCaptionButtons = false,
        });
        theme = Themes.FirstOrDefault(t => t.Name == cfg.Theme) ?? Themes[0];
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler((s, _) => CloseOnOutsideClick((ContextMenu)s)));

        Build();

        MouseRightButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && FindParent<ButtonBase>(d) != null) return;
            var m = new ContextMenu { Background = new SolidColorBrush(theme.Bg), Foreground = new SolidColorBrush(theme.Fg), BorderBrush = new SolidColorBrush(A(theme.Accent, 150)) };
            var c = Item("Customize buttons...", OpenCustomize); c.Foreground = new SolidColorBrush(theme.Fg); m.Items.Add(c);
            m.IsOpen = true; e.Handled = true;
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && FindParent<ButtonBase>(d) != null) return;
            if (e.ButtonState != MouseButtonState.Pressed) return;
            // A docked bar only turns into a floating one if it was actually moved, and dropping it
            // on Terminal's top edge docks it again.
            double x0 = Left, y0 = Top;
            dragging = true;
            try { DragMove(); } finally { dragging = false; }
            bool moved = Math.Abs(Left - x0) > 6 || Math.Abs(Top - y0) > 6;
            if (!moved) { if (cfg.Dock != "float") ApplyDock(); return; }
            if (!wtDip.IsEmpty && Math.Abs(Top + ActualHeight - Pad - wtDip.Top) < 45 && Left < wtDip.Right && Left + ActualWidth > wtDip.Left)
            { SetDock("top"); return; }
            if (cfg.Dock != "float") { cfg.Dock = "float"; cfg.Save(); Build(); }
            KeepOnScreen(); SaveGeometry();
        };
        SourceInitialized += (_, _) =>
        {
            Native.NoActivate(this);
            RegisterHotkeys(new WindowInteropHelper(this).Handle);
        CheckForUpdate();
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)!.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg == 0x0232) OnResizeEnd();   // WM_EXITSIZEMOVE
                if (msg == 0x0312) { OnHotkey(w.ToInt32()); handled = true; }   // WM_HOTKEY
                return IntPtr.Zero;
            });
        };
        Loaded += (_, _) => { RestoreGeometry(); _ = Task.Run(() => PollLoop(cts.Token)); StartBridge(cts.Token); StartShowListener(cts.Token); };
        Closed += (_, _) => { cts.Cancel(); foreach (var c in closers) c.Close(); side?.Close(); };
    }

    // The bar never takes focus, so WPF misses clicks in other windows and the menu would stay open; close it ourselves.
    static void CloseOnOutsideClick(ContextMenu m)
    {
        bool wasDown = true;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        timer.Tick += (_, _) =>
        {
            if (!m.IsOpen) { timer.Stop(); return; }
            bool down = (Native.GetAsyncKeyState(0x01) & 0x8000) != 0 || (Native.GetAsyncKeyState(0x02) & 0x8000) != 0;
            if (down && !wasDown && Native.GetCursorPos(out var p))
            {
                Native.GetWindowThreadProcessId(Native.GetAncestor(Native.WindowFromPoint(p), 2), out var pid);
                if (pid != Environment.ProcessId) { m.IsOpen = false; timer.Stop(); }
            }
            wasDown = down;
        };
        timer.Start();
    }
    static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        while (d != null) { if (d is T t) return t; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d); }
        return null;
    }

    // ---------- UI ----------

    static string Hex(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
    static Color A(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    public static Style MakeButtonStyle(Theme t, double size, double font) => (Style)XamlReader.Parse($"""
          <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ButtonBase">
            <Setter Property="Foreground" Value="{Hex(t.Fg)}"/>
            <Setter Property="FontSize" Value="{font}"/>
            <Setter Property="Width" Value="{size}"/><Setter Property="Height" Value="{size}"/>
            <Setter Property="Margin" Value="1"/><Setter Property="Cursor" Value="Hand"/>
            <Setter Property="Template"><Setter.Value>
              <ControlTemplate TargetType="ButtonBase">
                <Border x:Name="b" CornerRadius="3" Background="Transparent" BorderThickness="1" BorderBrush="Transparent">
                  <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property="IsMouseOver" Value="True">
                    <Setter TargetName="b" Property="Background" Value="{Hex(A(t.Accent, 40))}"/>
                    <Setter TargetName="b" Property="BorderBrush" Value="{Hex(A(t.Accent, 170))}"/>
                    <Setter Property="Foreground" Value="{Hex(t.Accent)}"/>
                  </Trigger>
                  <Trigger Property="IsPressed" Value="True"><Setter TargetName="b" Property="Background" Value="{Hex(A(t.Accent, 100))}"/></Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>
            </Setter.Value></Setter>
          </Style>
          """);

    // Dark menus that follow the theme: one check column, an arrow for submenus, and submenus in the same colors.
    static void ApplyMenuTheme(Theme t)
    {
        const string ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";
        string bg = Hex(A(t.Bg, 255)), fg = Hex(t.Fg), acc = Hex(t.Accent), hi = Hex(A(t.Accent, 55)), line = Hex(A(t.Accent, 150)), sep = Hex(A(t.Accent, 70));
        const string icons = "Segoe Fluent Icons, Segoe MDL2 Assets";
        const string openBinding = "{Binding IsSubmenuOpen, RelativeSource={RelativeSource TemplatedParent}}";
        var res = Application.Current.Resources;
        res[typeof(ContextMenu)] = XamlReader.Parse($$"""
          <Style {{ns}} TargetType="ContextMenu">
            <Setter Property="OverridesDefaultStyle" Value="True"/>
            <Setter Property="Foreground" Value="{{fg}}"/>
            <Setter Property="Template"><Setter.Value>
              <ControlTemplate TargetType="ContextMenu">
                <Border Background="{{bg}}" BorderBrush="{{line}}" BorderThickness="1" Padding="2">
                  <ScrollViewer VerticalScrollBarVisibility="Auto"><ItemsPresenter KeyboardNavigation.DirectionalNavigation="Cycle"/></ScrollViewer>
                </Border>
              </ControlTemplate>
            </Setter.Value></Setter>
          </Style>
          """);
        res[MenuItem.SeparatorStyleKey] = XamlReader.Parse($$"""
          <Style {{ns}} TargetType="Separator">
            <Setter Property="Template"><Setter.Value>
              <ControlTemplate TargetType="Separator"><Border Height="1" Margin="8,3" Background="{{sep}}"/></ControlTemplate>
            </Setter.Value></Setter>
          </Style>
          """);
        res[typeof(MenuItem)] = XamlReader.Parse($$"""
          <Style {{ns}} TargetType="MenuItem">
            <Setter Property="OverridesDefaultStyle" Value="True"/>
            <Setter Property="Foreground" Value="{{fg}}"/>
            <Setter Property="Template"><Setter.Value>
              <ControlTemplate TargetType="MenuItem">
                <Border x:Name="bd" Background="Transparent" CornerRadius="3" Padding="4,5,10,5" SnapsToDevicePixels="True">
                  <Grid>
                    <Grid.ColumnDefinitions><ColumnDefinition Width="24"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                    <TextBlock x:Name="chk" Text="&#xE73E;" FontFamily="{{icons}}" FontSize="12" Foreground="{{acc}}" HorizontalAlignment="Center" VerticalAlignment="Center" Visibility="Collapsed"/>
                    <ContentPresenter ContentSource="Icon" HorizontalAlignment="Center" VerticalAlignment="Center"/>
                    <ContentPresenter Grid.Column="1" ContentSource="Header" RecognizesAccessKey="True" VerticalAlignment="Center"/>
                    <TextBlock x:Name="arrow" Grid.Column="2" Text="&#xE76C;" FontFamily="{{icons}}" FontSize="9" Margin="16,0,0,0" VerticalAlignment="Center" Visibility="Collapsed"/>
                    <Popup x:Name="PART_Popup" Placement="Right" HorizontalOffset="6" VerticalOffset="-7" AllowsTransparency="True" Focusable="False" PopupAnimation="Fade"
                           IsOpen="{{openBinding}}">
                      <Border Background="{{bg}}" BorderBrush="{{line}}" BorderThickness="1" Padding="2">
                        <ScrollViewer VerticalScrollBarVisibility="Auto"><ItemsPresenter KeyboardNavigation.DirectionalNavigation="Cycle"/></ScrollViewer>
                      </Border>
                    </Popup>
                  </Grid>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property="IsChecked" Value="True"><Setter TargetName="chk" Property="Visibility" Value="Visible"/></Trigger>
                  <Trigger Property="Role" Value="SubmenuHeader"><Setter TargetName="arrow" Property="Visibility" Value="Visible"/></Trigger>
                  <Trigger Property="IsHighlighted" Value="True"><Setter TargetName="bd" Property="Background" Value="{{hi}}"/></Trigger>
                  <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.45"/></Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>
            </Setter.Value></Setter>
          </Style>
          """);
    }

    void Build()
    {
        bool vertical = cfg.Dock is "left" or "right" || (cfg.Dock == "float" && cfg.Vertical);
        double size = compact ? 28 : 32;
        btnStyle = MakeButtonStyle(theme, size, compact ? 13 : 15);
        ApplyMenuTheme(theme);
        var accent = new SolidColorBrush(theme.Accent);

        bool oneRow = !vertical && cfg.OneRow;
        Panel panel = oneRow
            ? new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(compact ? 2 : 5) }
            : new WrapPanel { Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal, Margin = new Thickness(compact ? 2 : 5) };
        UIElement Sep() => new Border
        {
            Background = new SolidColorBrush(A(theme.Accent, 70)),
            Width = vertical ? size - 8 : 1, Height = vertical ? 1 : size - 8,
            Margin = vertical ? new Thickness(4, 3, 4, 3) : new Thickness(3, 4, 3, 4),
        };

        panel.Children.Add(new TextBlock
        {
            Text = vertical ? "⋯" : "⋮", FontSize = 16, FontWeight = FontWeights.Bold, Foreground = accent,
            Width = vertical ? size : 14, Height = vertical ? 14 : size, TextAlignment = TextAlignment.Center,
            Padding = vertical ? new Thickness(0) : new Thickness(0, size / 2 - 11, 0, 0),
            Cursor = Cursors.SizeAll, ToolTip = "Drag to move (drop on Terminal's top edge to dock)", Background = Brushes.Transparent,
        });

        foreach (var g in Groups)
        {
            foreach (var b in g)
            {
                var btn = new Button { Style = btnStyle, ToolTip = b.Tip, Focusable = false, Content = Glyph(b.Glyph, b.Font) };
                btn.Click += (_, _) => Send(b);
                panel.Children.Add(btn);
            }
            panel.Children.Add(Sep());
        }

        var zoom = new Button { Style = btnStyle, ToolTip = "Zoom focused pane to fill the tab (toggle) - read full output", Focusable = false, Content = Glyph("") };
        zoom.Click += (_, _) => RunAction("togglePaneZoom", "Toggle pane zoom");
        panel.Children.Add(zoom);
        // Plain button, not a lit toggle: broadcast is per-tab inside Terminal, so a remembered on/off here would lie.
        var bc = new Button { Style = btnStyle, ToolTip = "Broadcast typing to every pane in this tab (click again to stop)", Focusable = false, Content = Glyph(G(0xE701)) };
        bc.Click += (_, _) => RunAction("toggleBroadcastInput", "Toggle broadcast input to all panes");
        panel.Children.Add(bc);
        panel.Children.Add(MenuButton(G(0xE968), "SSH hosts (prod opens in a red tab)", HostItems));
        var hist = new Button { Style = btnStyle, ToolTip = "Search command history (types it, doesn't run it)", Focusable = false, Content = Glyph(G(0xE81C)) };
        hist.Click += (_, _) => Picker.Open(this, theme, "History", HistoryEntries(), s => { if (EnsureWt()) Native.TypeText(s); });
        panel.Children.Add(hist);
        var dirs = new Button { Style = btnStyle, ToolTip = "Jump: open a new tab in a frequent directory (zoxide)", Focusable = false, Content = Glyph(G(0xE8B7)) };
        dirs.Click += (_, _) => Picker.Open(this, theme, "Jump to directory", ZoxideDirs(), d => Wt($"nt -d {WtDir(d)}"), paths: true);
        panel.Children.Add(dirs);
        var ai = new Button { Style = btnStyle, ToolTip = "Ask AI for a command (typed, never run). Right-click: AI settings", Focusable = false, Content = Glyph(G(0xE99A)) };
        ai.Click += (_, _) => AskAi();
        ai.MouseRightButtonUp += (_, e) =>
        {
            var m = new ContextMenu { Background = new SolidColorBrush(theme.Bg), Foreground = new SolidColorBrush(theme.Fg), BorderBrush = new SolidColorBrush(A(theme.Accent, 150)) };
            foreach (var i in AiItems()) { i.Foreground = new SolidColorBrush(theme.Fg); m.Items.Add(i); }
            m.PlacementTarget = ai; m.IsOpen = true; e.Handled = true;
        };
        panel.Children.Add(ai);
        var launch = new Button { Style = btnStyle, ToolTip = $"Launcher: search everything ({cfg.LauncherHotkey})", Focusable = false, Content = Glyph(G(0xE945)) };
        launch.Click += (_, _) => OpenLauncher();
        panel.Children.Add(launch);
        var qs = new Button { Style = btnStyle, ToolTip = $"Quick select: grab URLs, IPs, paths, hashes from the pane ({cfg.QuickSelectHotkey})", Focusable = false, Content = Glyph(G(0xE8B3)) };
        qs.Click += (_, _) => QuickSelect();
        panel.Children.Add(qs);
        panel.Children.Add(MenuButton(G(0xE771), "Terminal look: color scheme, opacity, acrylic, font, retro", TerminalLookItems));
        var tabsBtn = new ToggleButton { Style = btnStyle, ToolTip = "Tab sidebar: list every tab, click to jump", Focusable = false, IsChecked = cfg.Side == "tabs", Content = Glyph(G(0xE8A0)) };
        if (cfg.Side == "tabs") tabsBtn.Foreground = accent;
        tabsBtn.Click += (_, _) => { cfg.Side = cfg.Side == "tabs" ? "" : "tabs"; cfg.Save(); Build(); };
        panel.Children.Add(tabsBtn);
        panel.Children.Add(MenuButton(G(0xE8F1), "Runbooks: markdown with runnable code blocks", RunbookItems));
        panel.Children.Add(MenuButton(G(0xE8EC), "Tab: rename, color, opacity, reopen tabs on launch", TabActionItems));
        panel.Children.Add(MenuButton("", "Open profile in new tab", ProfileItems));
        panel.Children.Add(MenuButton("", "Layouts & workspaces", LayoutAndWorkspaceItems));
        panel.Children.Add(MenuButton("", "Snippets", SnippetItems));
        panel.Children.Add(Sep());
        panel.Children.Add(MenuButton("", "Dock / snap to Terminal window", DockItems));
        panel.Children.Add(MenuButton("", "Color theme", ThemeItems));
        if (cfg.Dock == "float")
        {
            var orient = new Button { Style = btnStyle, ToolTip = vertical ? "Switch to horizontal" : "Switch to vertical", Focusable = false, Content = Glyph("") };
            orient.Click += (_, _) => { cfg.Vertical = !cfg.Vertical; cfg.Width = cfg.Height = 0; Build(); cfg.Save(); };
            panel.Children.Add(orient);
        }
        var paneX = new ToggleButton { Style = btnStyle, ToolTip = "Show a close X on every pane", Focusable = false, IsChecked = cfg.PaneClose, Content = Glyph("") };
        paneX.Foreground = cfg.PaneClose ? accent : new SolidColorBrush(A(theme.Fg, 110));
        paneX.Click += (_, _) => { cfg.PaneClose = paneX.IsChecked == true; cfg.Save(); Build(); };
        panel.Children.Add(paneX);
        var pin = new ToggleButton { Style = btnStyle, ToolTip = "Pin: keep toolbar visible when Terminal isn't focused", Focusable = false, IsChecked = pinned, Content = Glyph("") };
        if (pinned) pin.Foreground = accent;
        pin.Click += (_, _) => { pinned = pin.IsChecked == true; pin.Foreground = pinned ? accent : new SolidColorBrush(theme.Fg); };
        panel.Children.Add(pin);
        if (cfg.ShowStats) panel.Children.Add(StatsWidget(size)); else statsTimer?.Stop();
        panel.Children.Add(StatusButton());
        var close = new Button { Style = btnStyle, ToolTip = "Exit toolbar", Focusable = false, Content = Glyph("", size: 11) };
        close.Click += (_, _) => Close();
        panel.Children.Add(close);
        ApplyHidden(panel);

        rowPanel = null;
        if (oneRow)
        {
            rowPanel = (StackPanel)panel;
            rowItems = panel.Children.Cast<UIElement>().ToList();
            panel.Children.Clear();
            overflowWrap = new WrapPanel { Orientation = Orientation.Horizontal, MaxWidth = 8 * (size + 4), Margin = new Thickness(4) };
            overflowBtn = new Button { Style = btnStyle, ToolTip = "More buttons", Focusable = false, Content = new TextBlock { Text = "»", FontSize = 16, FontWeight = FontWeights.Bold } };
            var pop = new Popup
            {
                PlacementTarget = overflowBtn, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true,
                Child = new Border
                {
                    CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(theme.Bg), BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(A(theme.Accent, 150)), Child = overflowWrap,
                },
            };
            overflowBtn.Click += (_, _) => pop.IsOpen = !pop.IsOpen;
            flowWidth = -1;
        }

        Content = new Border
        {
            CornerRadius = new CornerRadius(4), Margin = new Thickness(Pad),
            Background = new SolidColorBrush(theme.Bg),
            BorderBrush = new SolidColorBrush(A(theme.Accent, 150)), BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { Color = theme.Accent, BlurRadius = 12, ShadowDepth = 0, Opacity = 0.55 },
            Child = panel,
        };

        foreach (var c in closers) c.Restyle(theme);
        side?.Restyle();

        // Floating: user-chosen length, the other axis follows content so nothing is ever clipped.
        if (cfg.Dock == "float")
        {
            MaxWidth = MaxHeight = double.PositiveInfinity;
            if (vertical)
            {
                Height = cfg.Height > 0 ? cfg.Height : Math.Min(SystemParameters.WorkArea.Height - 20, 620);
                SizeToContent = SizeToContent.Width;
            }
            else
            {
                if (oneRow)
                {
                    Width = cfg.Width > 0 ? cfg.Width : SystemParameters.WorkArea.Width - 40;
                    SizeToContent = SizeToContent.Height;
                    Reflow(Width);
                }
                else if (cfg.Width > 0) { Width = cfg.Width; SizeToContent = SizeToContent.Height; } else SizeToContent = SizeToContent.WidthAndHeight;
            }
        }
        else SizeToContent = SizeToContent.WidthAndHeight;
    }

    TextBlock Glyph(string g, string font = "Segoe Fluent Icons", double size = double.NaN)
    {
        var t = new TextBlock { Text = g, FontFamily = new FontFamily(font + ", Segoe MDL2 Assets") };
        if (!double.IsNaN(size)) t.FontSize = size;
        return t;
    }

    Button MenuButton(string glyph, string tip, Func<IEnumerable<MenuItem>> items)
    {
        var btn = new Button { Style = btnStyle, ToolTip = tip, Focusable = false, Content = Glyph(glyph) };
        btn.Click += (_, _) =>
        {
            var m = new ContextMenu
            {
                PlacementTarget = btn,
                Placement = cfg.Dock == "right" ? PlacementMode.Left : (cfg.Dock == "left" || (cfg.Dock == "float" && cfg.Vertical)) ? PlacementMode.Right : PlacementMode.Bottom,
                Background = new SolidColorBrush(theme.Bg), Foreground = new SolidColorBrush(theme.Fg),
                BorderBrush = new SolidColorBrush(A(theme.Accent, 150)),
            };
            if (Window.GetWindow(btn) == null) m.Placement = PlacementMode.MousePoint;   // button lives in the » popup
            foreach (var i in items()) { i.Foreground = new SolidColorBrush(theme.Fg); m.Items.Add(i); }
            m.IsOpen = true;
        };
        return btn;
    }

    IEnumerable<MenuItem> DockItems() => new[]
    {
        Check("Float (drag anywhere)", cfg.Dock == "float", () => SetDock("float")),
        Check("Snap to top of Terminal", cfg.Dock == "top", () => SetDock("top")),
        Check("Snap to left side (vertical)", cfg.Dock == "left", () => SetDock("left")),
        Check("Snap to right side (vertical)", cfg.Dock == "right", () => SetDock("right")),
        Item("Customize buttons...", OpenCustomize),
        Check("Start with Windows", StartsWithWindows(), () => SetStartWithWindows(!StartsWithWindows())),
        Check("Tell me when a new version is out", cfg.CheckUpdates, () => { cfg.CheckUpdates = !cfg.CheckUpdates; cfg.Save(); }),
        Item($"Check for updates now (you have {typeof(Bar).Assembly.GetName().Version?.ToString(3)})", () => CheckForUpdate(true)),
        Check("Show CPU / RAM graph", cfg.ShowStats, () => { cfg.ShowStats = !cfg.ShowStats; cfg.Save(); Build(); }),
        Check("Single row (extra buttons behind »)", cfg.OneRow, () => { cfg.OneRow = !cfg.OneRow; cfg.Save(); Build(); if (cfg.Dock != "float") ApplyDock(); }),
    };

    IEnumerable<MenuItem> ThemeItems() => Themes.Select(t =>
    {
        var i = Check(t.Name, t == theme, () => { theme = t; cfg.Theme = t.Name; cfg.Save(); Build(); });
        i.Icon = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(t.Accent) };
        return i;
    });

    static MenuItem Check(string header, bool on, Action a)
    {
        var i = Item(header, a); i.IsCheckable = true; i.IsChecked = on; return i;
    }

    void SetDock(string d)
    {
        if (cfg.Dock == "float") SaveGeometry();
        cfg.Dock = d; compact = false; cfg.Save(); Build();
        if (d != "float") ApplyDock(); else RestoreGeometry();
    }

    // ---------- geometry ----------

    void OnResizeEnd()
    {
        if (applyingDock) return;
        if (cfg.Dock != "float") { cfg.Dock = "float"; Build(); }
        if (cfg.Vertical) { cfg.Height = ActualHeight; SizeToContent = SizeToContent.Width; }
        else
        {
            // Dragging the height down to about one row switches to single-row mode (extras go behind »); dragging it taller wraps again.
            double row = (compact ? 28 : 32) + 2 * Pad + 2 + 10;
            bool one = ActualHeight < row * 1.5;
            cfg.Width = ActualWidth;
            if (one != cfg.OneRow) { cfg.OneRow = one; Build(); }
            else if (cfg.OneRow) { Width = cfg.Width; SizeToContent = SizeToContent.Height; Reflow(cfg.Width); }
            else SizeToContent = SizeToContent.Height;
        }
        SaveGeometry();
    }

    void SaveGeometry()
    {
        if (cfg.Dock != "float") { cfg.Save(); return; }
        cfg.Left = Left; cfg.Top = Top; cfg.Save();
    }

    void RestoreGeometry()
    {
        if (cfg.Dock != "float") return;
        var v = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        UpdateLayout();
        if (!double.IsNaN(cfg.Left) && !double.IsNaN(cfg.Top) &&
            cfg.Left >= v.Left - 20 && cfg.Left + 60 <= v.Right && cfg.Top >= v.Top - 20 && cfg.Top + 30 <= v.Bottom)
        { Left = cfg.Left; Top = cfg.Top; KeepOnScreen(); }
        else { Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - ActualWidth) / 2; Top = SystemParameters.WorkArea.Top + 6; }
    }

    // A floating bar must stay fully on screen, or its drag grip can end up off the edge with no way to grab it.
    void KeepOnScreen()
    {
        if (cfg.Dock != "float") return;
        var v = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        Left = Math.Max(v.Left - Pad, Math.Min(Left, v.Right - ActualWidth + Pad));
        Top = Math.Max(v.Top - Pad, Math.Min(Top, v.Bottom - ActualHeight + Pad));
    }

    StackPanel? rowPanel;
    List<UIElement> rowItems = new();
    WrapPanel overflowWrap = new();
    Button overflowBtn = new();
    double flowWidth = -1;

    // Single-row mode: fill the row up to `width`, the rest goes into the » popup.
    void Reflow(double width)
    {
        if (rowPanel == null || Math.Abs(width - flowWidth) < 1) return;
        flowWidth = width;
        rowPanel.Children.Clear();
        overflowWrap.Children.Clear();
        // Measure inside the row so styles and templates are applied.
        var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
        foreach (var e in rowItems) rowPanel.Children.Add(e);
        rowPanel.Children.Add(overflowBtn);
        rowPanel.Measure(inf);
        var widths = rowItems.Select(e => e.DesiredSize.Width).ToList();
        double ofW = overflowBtn.DesiredSize.Width;
        rowPanel.Children.Clear();
        double avail = width - 2 * Pad - 2 - rowPanel.Margin.Left - rowPanel.Margin.Right;
        if (widths.Sum() <= avail) { foreach (var e in rowItems) rowPanel.Children.Add(e); return; }
        // The status and exit buttons always stay on the row; the rest overflow from the end.
        var pinned = rowItems.Select((e, k) => (e, k)).Where(x => ButtonId(x.e) is "Last command status" or "Exit toolbar").ToList();
        avail -= ofW + pinned.Sum(x => widths[x.k]);
        double used = 0; bool full = false;
        for (int i = 0; i < rowItems.Count; i++)
        {
            if (pinned.Any(x => x.k == i)) continue;
            if (!full && used + widths[i] <= avail) { rowPanel.Children.Add(rowItems[i]); used += widths[i]; }
            else { full = true; overflowWrap.Children.Add(rowItems[i]); }
        }
        rowPanel.Children.Add(overflowBtn);
        foreach (var x in pinned) rowPanel.Children.Add(x.e);
    }

    double Dpi => PresentationSource.FromVisual(this)?.CompositionTarget.TransformToDevice.M11 ?? 1.0;

    Rect wtDip = Rect.Empty;

    bool dragging;

    void ApplyDock()
    {
        if (cfg.Dock == "float" || wtDip.IsEmpty || dragging) return;
        applyingDock = true;
        try
        {
            if (compact) { compact = false; Build(); }
            var wa = WorkAreaOf(lastWt);
            var r = wtDip;
            bool fullscreen = IsFullscreen(lastWt, r);
            const double titleBar = 40;
            if (cfg.Dock == "top")
            {
                MaxHeight = double.PositiveInfinity;
                MaxWidth = Math.Max(200, r.Width + 2 * Pad);
                Reflow(MaxWidth);
                UpdateLayout();
                double h = ActualHeight - 2 * Pad;
                // The bar always sits outside Terminal: if there's no room above, push Terminal down.
                if (!fullscreen && r.Top - h < wa.Top - 1)
                {
                    var b = Native.IsZoomed(lastWt) ? wa : r;
                    r = new Rect(b.Left, wa.Top + h, b.Width, Math.Max(200, b.Bottom - wa.Top - h));
                    MoveWt(r);
                }
                Left = r.Left + (r.Width - ActualWidth) / 2;
                // Fullscreen Terminal leaves no room outside it, so the bar sits just inside its top edge.
                Top = fullscreen ? r.Top + 4 - Pad : r.Top - ActualHeight + Pad;
            }
            else
            {
                MaxWidth = double.PositiveInfinity;
                MaxHeight = Math.Max(150, r.Height - titleBar + 2 * Pad);
                UpdateLayout();
                double w = ActualWidth - 2 * Pad;
                bool left = cfg.Dock == "left";
                bool noRoom = left ? r.Left - w < wa.Left - 1 : r.Right + w > wa.Right + 1;
                if (!fullscreen && noRoom)
                {
                    var b = Native.IsZoomed(lastWt) ? wa : r;
                    double width = Math.Max(300, (left ? b.Right - wa.Left : wa.Right - b.Left) - w);
                    r = left ? new Rect(wa.Left + w, b.Top, width, b.Height) : new Rect(b.Left, b.Top, Math.Min(width, wa.Right - w - b.Left), b.Height);
                    MoveWt(r);
                }
                Top = r.Top + (fullscreen ? 4 : titleBar) - Pad;
                Left = fullscreen ? (left ? r.Left + 4 - Pad : r.Right - w - 4 - Pad) : left ? r.Left - w - Pad : r.Right - Pad;
            }
        }
        finally { applyingDock = false; }
    }

    // Moves Terminal so its visible frame lands on `frame` (DIPs); un-maximizes it first.
    void MoveWt(Rect frame)
    {
        var h = lastWt;
        if (h == IntPtr.Zero) return;
        if (Native.IsZoomed(h)) Native.ShowWindow(h, 9);   // SW_RESTORE
        double k = Dpi;
        var vis = Native.Frame(h);
        Native.GetWindowRect(h, out var wr);
        // invisible resize borders = window rect minus DWM frame
        double l = wr.L - vis.Left, t = wr.T - vis.Top, rr = wr.R - vis.Right, bb = wr.B - vis.Bottom;
        int x = (int)Math.Round(frame.Left * k + l), y = (int)Math.Round(frame.Top * k + t);
        int cx = (int)Math.Round(frame.Width * k - l + rr), cy = (int)Math.Round(frame.Height * k - t + bb);
        Native.SetWindowPos(h, IntPtr.Zero, x, y, cx, cy, 0x0014);   // SWP_NOZORDER | SWP_NOACTIVATE
        wtDip = frame;
    }

    // ---------- Terminal tracking ----------

    void PollLoop(CancellationToken ct)
    {
        var termCond = new PropertyCondition(AutomationElement.ClassNameProperty, "TermControl");
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var fg = Native.GetForegroundWindow();
                if (Native.IsWt(fg)) lastWt = fg;
                var wt = lastWt;
                var frame = wt != IntPtr.Zero && Native.IsWindowVisible(wt) && !Native.IsIconic(wt) ? Native.Frame(wt) : Rect.Empty;
                var panes = new List<(AutomationElement, Rect)>();
                if (!frame.IsEmpty && fg == wt) { CheckElevation(wt); SampleTab(wt); }
                if (!frame.IsEmpty && fg == wt && cfg.PaneClose)
                {
                    var els = AutomationElement.FromHandle(wt).FindAll(TreeScope.Descendants, termCond);
                    foreach (AutomationElement e in els)
                    {
                        var b = e.Current.BoundingRectangle;
                        if (!b.IsEmpty && b.Width > 40 && b.Height > 30) panes.Add((e, b));
                    }
                }
                var s = new WtState(fg, wt, frame, panes, !frame.IsEmpty && cfg.Side == "tabs" ? ReadTabs(wt) : null);
                Dispatcher.BeginInvoke(() => Apply(s));
            }
            catch { }
            Thread.Sleep(250);
        }
    }

    // A second launch signals this event instead of showing a dialog; keep the bar visible for a few seconds.
    void StartShowListener(CancellationToken ct)
    {
        var ev = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        new Thread(() =>
        {
            var handles = new[] { ev, ct.WaitHandle };
            while (WaitHandle.WaitAny(handles) == 0)
                Dispatcher.BeginInvoke(() => { forceShowUntil = DateTime.UtcNow.AddSeconds(10); if (!IsVisible) Show(); });
        }) { IsBackground = true }.Start();
    }

    bool IsOurs(IntPtr h)
    {
        if (h == new WindowInteropHelper(this).Handle) return true;
        foreach (var c in closers) if (h == c.Handle) return true;
        foreach (Window w in Application.Current.Windows) if (h == new WindowInteropHelper(w).Handle) return true;
        Native.GetWindowThreadProcessId(h, out var pid);
        return pid == Environment.ProcessId;   // context menus / tooltips
    }

    void Apply(WtState s)
    {
        bool wtActive = s.Fg == s.Wt && s.Wt != IntPtr.Zero;
        bool ours = IsOurs(s.Fg);
        double k = Dpi;
        wtDip = s.Frame.IsEmpty ? Rect.Empty : new Rect(s.Frame.X / k, s.Frame.Y / k, s.Frame.Width / k, s.Frame.Height / k);

        bool show = pinned || wtActive || ours || DateTime.UtcNow < forceShowUntil;
        if (cfg.Dock != "float" && wtDip.IsEmpty && !pinned && DateTime.UtcNow >= forceShowUntil) show = false;
        if (show && !IsVisible) Show();
        else if (!show && IsVisible) Hide();
        if (IsVisible && cfg.Dock != "float") ApplyDock();
        PlaceSide(s);

        // Per-pane close buttons: only with 2+ panes and Terminal (or our own UI) in front.
        var panes = (wtActive || ours) && cfg.PaneClose && s.Panes.Count > 1 ? s.Panes : new();
        if (!wtActive && ours && closers.Any(c => c.IsVisible)) return;   // keep them while clicking ours
        while (closers.Count < panes.Count) closers.Add(new PaneCloser(this, theme));
        for (int i = 0; i < closers.Count; i++)
        {
            if (i < panes.Count)
            {
                var (el, r) = panes[i];
                closers[i].Target = el;
                closers[i].Left = r.Right / k - PaneCloser.Size - 18;   // left of the scrollbar
                closers[i].Top = r.Top / k + 2;
                if (!closers[i].IsVisible) closers[i].Show();
            }
            else if (closers[i].IsVisible) closers[i].Hide();
        }
    }

    public bool EnsureWt()
    {
        var fg = Native.GetForegroundWindow();
        if (Native.IsWt(fg)) return true;
        var h = lastWt != IntPtr.Zero && Native.IsWindowVisible(lastWt) ? lastWt
            : Process.GetProcessesByName("WindowsTerminal").FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero)?.MainWindowHandle ?? IntPtr.Zero;
        if (h == IntPtr.Zero) return false;
        Native.SetForegroundWindow(h);
        Thread.Sleep(80);
        return true;
    }

    public void ClosePane(AutomationElement pane)
    {
        try
        {
            if (!EnsureWt()) return;
            pane.SetFocus();
            Thread.Sleep(60);
            Native.Chord(new[] { CTRL, SHIFT }, 0x57);
        }
        catch { }
    }

    void Send(Btn b)
    {
        if (EnsureWt()) Native.Chord(b.Mods, b.Key, b.Ext);
    }

    // ---------- Terminal settings / actions ----------

    static string WtSettingsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Packages", "Microsoft.WindowsTerminal_8wekyb3d8bbwe", "LocalState", "settings.json");

    static JsonDocument? WtSettings()
    {
        try { return JsonDocument.Parse(File.ReadAllText(WtSettingsPath), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch { return null; }
    }

    // Finds the user's key binding for a Terminal action (e.g. togglePaneZoom).
    static string? KeysFor(string command)
    {
        using var d = WtSettings();
        if (d == null) return null;
        var ids = new List<string>();
        foreach (var arr in new[] { "actions", "keybindings" })
        {
            if (!d.RootElement.TryGetProperty(arr, out var list) || list.ValueKind != JsonValueKind.Array) continue;
            foreach (var a in list.EnumerateArray())
            {
                if (!a.TryGetProperty("command", out var c)) continue;
                var name = c.ValueKind == JsonValueKind.String ? c.GetString() : c.TryGetProperty("action", out var ac) ? ac.GetString() : null;
                if (!string.Equals(name, command, StringComparison.OrdinalIgnoreCase)) continue;
                if (a.TryGetProperty("keys", out var k)) return k.ValueKind == JsonValueKind.Array ? k[0].GetString() : k.GetString();
                if (a.TryGetProperty("id", out var id)) ids.Add(id.GetString()!);
            }
        }
        foreach (var arr in new[] { "keybindings", "actions" })
        {
            if (!d.RootElement.TryGetProperty(arr, out var list) || list.ValueKind != JsonValueKind.Array) continue;
            foreach (var a in list.EnumerateArray())
                if (a.TryGetProperty("id", out var id) && ids.Contains(id.GetString()!) && a.TryGetProperty("keys", out var k))
                    return k.ValueKind == JsonValueKind.Array ? k[0].GetString() : k.GetString();
        }
        return null;
    }

    static bool TryParseKeys(string keys, out ushort[] mods, out ushort vk, out bool ext)
    {
        var m = new List<ushort>(); vk = 0; ext = false;
        foreach (var p in keys.ToLowerInvariant().Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            switch (p)
            {
                case "ctrl": m.Add(CTRL); break;
                case "shift": m.Add(SHIFT); break;
                case "alt": m.Add(ALT); break;
                case "win": m.Add(0x5B); break;
                case "plus": case "=": vk = 0xBB; break;
                case "minus": case "-": vk = 0xBD; break;
                case "comma": case ",": vk = 0xBC; break;
                case "period": case ".": vk = 0xBE; break;
                case "enter": vk = 0x0D; break;
                case "tab": vk = 0x09; break;
                case "space": vk = 0x20; break;
                case "left": vk = 0x25; ext = true; break;
                case "up": vk = 0x26; ext = true; break;
                case "right": vk = 0x27; ext = true; break;
                case "down": vk = 0x28; ext = true; break;
                case "home": vk = 0x24; ext = true; break;
                case "end": vk = 0x23; ext = true; break;
                case "pgup": vk = 0x21; ext = true; break;
                case "pgdn": vk = 0x22; ext = true; break;
                case "insert": vk = 0x2D; ext = true; break;
                case "delete": vk = 0x2E; ext = true; break;
                default:
                    if (p.Length == 1 && char.IsLetterOrDigit(p[0])) vk = char.ToUpperInvariant(p[0]);
                    else if (p.Length is 2 or 3 && p[0] == 'f' && int.TryParse(p[1..], out var f) && f is >= 1 and <= 24) vk = (ushort)(0x6F + f);
                    else { mods = Array.Empty<ushort>(); return false; }
                    break;
            }
        }
        mods = m.ToArray();
        return vk != 0;
    }

    // Runs a Terminal action via its key binding, or through the command palette if it has none.
    void RunAction(string command, string paletteName)
    {
        if (!EnsureWt()) return;
        var keys = KeysFor(command);
        if (keys != null && TryParseKeys(keys, out var mods, out var vk, out var ext)) { Native.Chord(mods, vk, ext); return; }
        Native.Chord(new[] { CTRL, SHIFT }, 0x50);
        Thread.Sleep(250);
        Native.TypeText(paletteName);
        Thread.Sleep(150);
        Native.Chord(Array.Empty<ushort>(), 0x0D);
    }

    // wt splits its command line on ";" into subcommands: escape it and drop quotes in values that come from outside.
    static string WtArg(string s) => "\"" + s.Replace("\"", "").Replace(";", "\\;") + "\"";
    // A folder for -d; the doubled trailing backslash keeps the closing quote from being escaped.
    static string WtDir(string d) => "\"" + d.TrimEnd('\\').Replace("\"", "").Replace(";", "\\;") + "\\\\\"";
    static void Wt(string args) =>
        Process.Start(new ProcessStartInfo("wt.exe", "-w 0 " + args) { UseShellExecute = true });

    static string ConfigFile => Path.Combine(Path.GetDirectoryName(Settings.File_)!, "config.json");

    static JsonElement Config()
    {
        if (!File.Exists(ConfigFile))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigFile)!);
            File.WriteAllText(ConfigFile, """
            {
              "layouts": [
                { "name": "Dev (editor | 2 stacked)", "args": "nt ; sp -V ; sp -H" },
                { "name": "Quad", "args": "nt ; sp -V ; sp -H ; mf left ; sp -H" },
                { "name": "Side by side", "args": "nt ; sp -V" }
              ],
              "snippets": [
                { "name": "git status", "text": "git status" },
                { "name": "git log (graph)", "text": "git log --oneline --graph --decorate -20" },
                { "name": "docker ps", "text": "docker ps" },
                { "name": "ipconfig /all", "text": "ipconfig /all" }
              ]
            }
            """);
        }
        return JsonDocument.Parse(File.ReadAllText(ConfigFile)).RootElement;
    }

    static MenuItem Item(string header, Action a)
    {
        var i = new MenuItem { Header = header };
        i.Click += (_, _) => { try { a(); } catch { } };
        return i;
    }

    IEnumerable<MenuItem> ProfileItems()
    {
        var found = new List<MenuItem>();
        try
        {
            using var d = WtSettings() ?? throw new Exception();
            foreach (var p in d.RootElement.GetProperty("profiles").GetProperty("list").EnumerateArray())
            {
                if (p.TryGetProperty("hidden", out var h) && h.GetBoolean()) continue;
                var name = p.GetProperty("name").GetString()!; var guid = p.GetProperty("guid").GetString()!;
                found.Add(Item(name, () => Wt($"nt -p \"{guid}\"")));
            }
        }
        catch { found.Add(Item("Could not read settings.json", () => { })); }
        return found;
    }

    IEnumerable<MenuItem> LayoutItems() =>
        Config().GetProperty("layouts").EnumerateArray().Select(e => { var a = e.GetProperty("args").GetString()!; return Item(e.GetProperty("name").GetString()!, () => Wt(a)); }).Append(Item("Edit config...", () => Process.Start(new ProcessStartInfo(ConfigFile) { UseShellExecute = true })));

    // Snippet text may hold {{name}} or {{name:default}}; those are asked for before typing.
    // "run": true presses Enter afterwards, otherwise the command is only typed.
    IEnumerable<MenuItem> SnippetItems() =>
        Config().GetProperty("snippets").EnumerateArray().Select(e =>
        {
            var t = e.GetProperty("text").GetString()!;
            var name = e.GetProperty("name").GetString()!;
            bool run = e.TryGetProperty("run", out var r) && r.ValueKind == JsonValueKind.True;
            var ps = ParamForm.Params(t);
            return Item(ps.Count > 0 ? name + "…" : name, () =>
            {
                var text = ps.Count > 0 ? ParamForm.Ask(this, theme, name, t, ps) : t;
                if (text != null && EnsureWt()) Native.TypeText(run ? text + "\n" : text);
            });
        }).Append(Item("Edit snippets...", () => Process.Start(new ProcessStartInfo(ConfigFile) { UseShellExecute = true })));

    static readonly System.Text.RegularExpressions.Regex ProdRx = new(@"(^|[^a-z])(prod|prd|production)([^a-z]|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    const string ProdRed = "#C50F1F";

    record Host(string Folder, string Name, string Target, string? Color);

    static List<Host> Hosts()
    {
        var list = new List<Host>();
        try
        {
            if (Config().TryGetProperty("hosts", out var hs))
                foreach (var h in hs.EnumerateArray())
                {
                    var name = h.GetProperty("name").GetString()!;
                    var target = h.TryGetProperty("target", out var tg) ? tg.GetString()! : name;
                    bool prod = h.TryGetProperty("prod", out var p) ? p.ValueKind == JsonValueKind.True : ProdRx.IsMatch(name + " " + target);
                    var color = h.TryGetProperty("color", out var c) ? c.GetString() : null;
                    list.Add(new(h.TryGetProperty("folder", out var f) ? f.GetString()! : "Hosts", name, target, prod ? ProdRed : color));
                }
        }
        catch { }
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "config");
            if (File.Exists(path))
                foreach (var line in File.ReadLines(path))
                {
                    var l = line.Trim();
                    if (!l.StartsWith("Host ", StringComparison.OrdinalIgnoreCase) && !l.StartsWith("Host\t", StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (var alias in l[5..].Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                        if (!alias.Contains('*') && !alias.Contains('?') && !alias.StartsWith('!') && list.All(x => x.Target != alias))
                            list.Add(new("~/.ssh/config", alias, alias, ProdRx.IsMatch(alias) ? ProdRed : null));
                }
        }
        catch { }
        return list;
    }

    static void OpenHost(Host h) =>
        Wt($"nt --title {WtArg((h.Color == ProdRed ? "PROD ⚠ " : "") + h.Name)} --suppressApplicationTitle {(h.Color != null ? $"--tabColor {WtArg(h.Color)} " : "")}ssh {WtArg(h.Target)}");

    IEnumerable<MenuItem> HostItems()
    {
        var hosts = Hosts();
        var items = new List<MenuItem>();
        foreach (var g in hosts.GroupBy(h => h.Folder))
        {
            var folder = new MenuItem { Header = g.Key, Foreground = new SolidColorBrush(theme.Fg) };
            foreach (var h in g)
            {
                var i = Item(h.Name + (h.Name != h.Target ? $"   ({h.Target})" : ""), () => OpenHost(h));
                i.Foreground = new SolidColorBrush(theme.Fg);
                if (h.Color != null) i.Icon = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(h.Color)) };
                folder.Items.Add(i);
            }
            items.Add(folder);
        }
        if (items.Count == 0) items.Add(Item("No hosts: add some to ~/.ssh/config or config.json", () => { }));
        items.Add(Item("Edit hosts...", () => Process.Start(new ProcessStartInfo(ConfigFile) { UseShellExecute = true })));
        return items;
    }

    static List<string> HistoryEntries()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "PowerShell", "PSReadLine", "ConsoleHost_history.txt");
        try
        {
            var lines = new List<string>();
            var cur = "";
            foreach (var raw in File.ReadLines(path))   // multi-line entries end each line with a backtick
            {
                if (raw.EndsWith('`')) { cur += raw[..^1] + "\n"; continue; }
                lines.Add(cur + raw); cur = "";
            }
            var seen = new HashSet<string>();
            return lines.AsEnumerable().Reverse().Select(s => s.Trim()).Where(s => s.Length > 0 && seen.Add(s)).Take(2000).ToList();
        }
        catch { return new() { "(no PSReadLine history found)" }; }
    }

    static List<string> ZoxideDirs()
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo("zoxide", "query -l") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            var dirs = p.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            p.WaitForExit(3000);
            return dirs.Concat(KnownDirs()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch { return KnownDirs(); }
    }

    // Common folders plus their immediate subfolders, so "downloads" or "documents" finds something even before zoxide has learned it.
    static List<string> KnownDirs()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new List<string>
        {
            home,
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.Combine(home, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            @"C:\Projects",
        };
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Network)) roots.Add(d.RootDirectory.FullName);
        var all = new List<string>();
        foreach (var r in roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            all.Add(r);
            try
            {
                all.AddRange(new DirectoryInfo(r).EnumerateDirectories()
                    .Where(d => (d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && !d.Name.StartsWith('.') && !d.Name.StartsWith('$'))
                    .Take(200).Select(d => d.FullName));
            }
            catch { }
        }
        return all.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    [STAThread]
    static void Main()
    {
        if (Bar.ElevateAtStartup(Settings.Load())) return;
        // One toolbar per Windows session. Wait a few seconds first: when WTBar restarts itself
        // as administrator, the old copy is still closing.
        using var single = new Mutex(false, @"Local\WTBar-single-instance");
        bool owned;
        try { owned = single.WaitOne(TimeSpan.FromSeconds(5)); } catch (AbandonedMutexException) { owned = true; }
        if (!owned)
        {
            try { using var ev = EventWaitHandle.OpenExisting(Bar.ShowEventName); ev.Set(); } catch { }
            return;
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.DispatcherUnhandledException += (_, e) =>
        {
            try { File.AppendAllText(Path.Combine(Path.GetDirectoryName(Settings.File_)!, "error.log"), $"{DateTime.Now:s} {e.Exception}\n"); } catch { }
            e.Handled = true;
        };
        app.Run(new Bar());
    }
}

// Small always-on-top "X" pinned to the top-right corner of a Terminal pane.
class PaneCloser : Window
{
    public const double Size = 22;
    public AutomationElement? Target;
    readonly Bar bar;
    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public PaneCloser(Bar bar, Theme t)
    {
        this.bar = bar;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; ShowActivated = false; ResizeMode = ResizeMode.NoResize;
        Width = Height = Size;
        SourceInitialized += (_, _) => Native.NoActivate(this);
        Restyle(t);
    }

    public void Restyle(Theme t)
    {
        var btn = new Button
        {
            Style = Bar.MakeButtonStyle(t, Size, 10), Margin = new Thickness(0), Focusable = false, ToolTip = "Close this pane",
            Content = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") },
        };
        btn.Click += (_, _) => { if (Target != null) bar.ClosePane(Target); };
        Content = new Border
        {
            CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(t.Bg),
            BorderBrush = new SolidColorBrush(Color.FromArgb(150, t.Accent.R, t.Accent.G, t.Accent.B)), BorderThickness = new Thickness(1),
            Child = btn,
        };
    }
}

// Activatable search-and-pick popup (history, directories).
class Picker : Window
{
    public static void Open(Window owner, Theme t, string title, List<string> items, Action<string> pick, bool paths = false, Action<string>? alt = null, bool center = false, string? hint = null)
    {
        var w = new Picker(t, title, items, pick, paths, alt, hint);
        if (center || !owner.IsVisible)
        {
            w.Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - w.Width) / 2;
            w.Top = SystemParameters.WorkArea.Top + SystemParameters.WorkArea.Height / 5;
            w.Show(); w.Activate();
            return;
        }
        var p = owner.PointToScreen(new Point(0, owner.ActualHeight));
        var k = PresentationSource.FromVisual(owner)?.CompositionTarget.TransformToDevice.M11 ?? 1.0;
        w.Left = Math.Min(p.X / k, SystemParameters.WorkArea.Right - w.Width);
        w.Top = Math.Min(p.Y / k, SystemParameters.WorkArea.Bottom - w.Height);
        w.Show(); w.Activate();
    }

    Picker(Theme t, string title, List<string> items, Action<string> pick, bool paths, Action<string>? alt, string? hint)
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; ResizeMode = ResizeMode.NoResize; Width = 640; Height = 420;
        var fg = new SolidColorBrush(t.Fg); var acc = new SolidColorBrush(t.Accent);
        var box = new TextBox
        {
            Background = new SolidColorBrush(Color.FromArgb(255, (byte)(t.Bg.R + 12), (byte)(t.Bg.G + 12), (byte)(t.Bg.B + 12))), Foreground = fg, CaretBrush = acc,
            BorderBrush = acc, BorderThickness = new Thickness(1), FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 14, Padding = new Thickness(6, 4, 6, 4),
        };
        var list = new ListBox
        {
            Background = Brushes.Transparent, Foreground = fg, BorderThickness = new Thickness(0), FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 13,
            Margin = new Thickness(0, 6, 0, 0),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        void Filter()
        {
            var words = box.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var hits = items.Where(i => words.All(w => i.Contains(w, StringComparison.OrdinalIgnoreCase)));
            if (paths && words.Length > 0)
            {
                // Folder name matches beat matches buried in the middle of a path; shorter paths first among equals.
                var last = words[^1];
                hits = hits.OrderBy(i =>
                {
                    var leaf = Path.GetFileName(i.TrimEnd('\\', '/'));
                    if (leaf.Equals(last, StringComparison.OrdinalIgnoreCase)) return 0;
                    if (leaf.StartsWith(last, StringComparison.OrdinalIgnoreCase)) return 1;
                    return leaf.Contains(last, StringComparison.OrdinalIgnoreCase) ? 2 : 3;
                }).ThenBy(i => i.Length);
            }
            list.ItemsSource = hits.Take(300).ToList();
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }
        void Choose(bool useAlt = false)
        {
            if (list.SelectedItem is not string s) return;
            Close();
            if (useAlt && alt != null) alt(s); else pick(s);
        }
        box.TextChanged += (_, _) => Filter();
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && list.SelectedIndex < list.Items.Count - 1) { list.SelectedIndex++; list.ScrollIntoView(list.SelectedItem); e.Handled = true; }
            else if (e.Key == Key.Up && list.SelectedIndex > 0) { list.SelectedIndex--; list.ScrollIntoView(list.SelectedItem); e.Handled = true; }
            else if (e.Key == Key.Enter) { Choose(Keyboard.Modifiers.HasFlag(ModifierKeys.Control)); e.Handled = true; }
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        list.MouseDoubleClick += (_, _) => Choose();
        Deactivated += (_, _) => { if (IsVisible) Close(); };

        var dock = new DockPanel { Margin = new Thickness(10) };
        var head = new TextBlock { Text = title.ToUpperInvariant() + "   ·   " + (hint ?? "type to filter, Enter to pick, Esc to close"), Foreground = acc, FontSize = 11, Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(head, Dock.Top); DockPanel.SetDock(box, Dock.Top);
        dock.Children.Add(head); dock.Children.Add(box); dock.Children.Add(list);
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(250, t.Bg.R, t.Bg.G, t.Bg.B)), BorderBrush = acc, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
            Margin = new Thickness(8), Effect = new DropShadowEffect { Color = t.Accent, BlurRadius = 14, ShadowDepth = 0, Opacity = 0.6 }, Child = dock,
        };
        Filter();
        Loaded += (_, _) => box.Focus();
    }
}

// Asks for the {{placeholders}} in a snippet and returns the filled-in text (null if cancelled).
class ParamForm : Window
{
    static readonly System.Text.RegularExpressions.Regex Rx = new(@"\{\{\s*([^}:]+?)\s*(?::([^}]*))?\}\}");

    public static List<(string Name, string Default)> Params(string text) =>
        Rx.Matches(text).Select(m => (m.Groups[1].Value, m.Groups[2].Value)).GroupBy(p => p.Item1).Select(g => g.First()).ToList();

    public static string? Ask(Window owner, Theme t, string title, string text, List<(string Name, string Default)> ps)
    {
        var f = new ParamForm(t, title, ps);
        if (f.ShowDialog() != true) return null;
        return Rx.Replace(text, m => f.values[m.Groups[1].Value].Text);
    }

    readonly Dictionary<string, TextBox> values = new();

    ParamForm(Theme t, string title, List<(string Name, string Default)> ps)
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; ResizeMode = ResizeMode.NoResize; SizeToContent = SizeToContent.Height; Width = 460;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var fg = new SolidColorBrush(t.Fg); var acc = new SolidColorBrush(t.Accent);
        var stack = new StackPanel { Margin = new Thickness(14) };
        stack.Children.Add(new TextBlock { Text = title, Foreground = acc, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });
        foreach (var (name, def) in ps)
        {
            stack.Children.Add(new TextBlock { Text = name, Foreground = fg, FontSize = 12, Margin = new Thickness(0, 4, 0, 2) });
            var box = new TextBox
            {
                Text = def, Background = new SolidColorBrush(Color.FromArgb(255, (byte)(t.Bg.R + 12), (byte)(t.Bg.G + 12), (byte)(t.Bg.B + 12))), Foreground = fg, CaretBrush = acc,
                BorderBrush = acc, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 14, Padding = new Thickness(5, 3, 5, 3),
            };
            box.GotKeyboardFocus += (_, _) => box.SelectAll();
            values[name] = box;
            stack.Children.Add(box);
        }
        var ok = new Button { Content = "Type it", IsDefault = true, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 12, 8, 0), Foreground = Brushes.Black, Background = acc, BorderThickness = new Thickness(0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 12, 0, 0), Foreground = fg, Background = Brushes.Transparent, BorderBrush = acc };
        ok.Click += (_, _) => DialogResult = true;
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        row.Children.Add(ok); row.Children.Add(cancel);
        stack.Children.Add(row);
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(250, t.Bg.R, t.Bg.G, t.Bg.B)), BorderBrush = acc, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
            Margin = new Thickness(8), Effect = new DropShadowEffect { Color = t.Accent, BlurRadius = 14, ShadowDepth = 0, Opacity = 0.6 }, Child = stack,
        };
        Loaded += (_, _) => { Activate(); var first = values.Values.FirstOrDefault(); first?.Focus(); };
    }
}
