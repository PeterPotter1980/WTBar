using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace WTBar;

// Tab quick-actions, session restore, CPU/RAM sparkline.
partial class Bar
{
    // ---------- tab quick-actions ----------

    // Terminal actions that need arguments get their own binding (added once, on first use) and are fired by chord.
    async void RunBound(string id, JsonObject command, string keys)
    {
        bool added = false;
        try { added = PatchWtSettings(r => EnsureAction(r, id, command, keys)); } catch { }
        if (added) await Task.Delay(1500);   // let Terminal hot-reload the new binding
        if (!EnsureWt()) return;
        if (TryParseKeys(keys, out var mods, out var vk, out var ext)) Native.Chord(mods, vk, ext);
    }

    static readonly (string Name, string? Hex, string Keys)[] TabColors =
    {
        ("Red", "#C50F1F", "ctrl+alt+shift+f4"), ("Amber", "#C19C00", "ctrl+alt+shift+f5"), ("Green", "#13A10E", "ctrl+alt+shift+f6"),
        ("Cyan", "#00B7C3", "ctrl+alt+shift+f7"), ("Purple", "#881798", "ctrl+alt+shift+f8"), ("Blue", "#0037DA", "ctrl+alt+shift+f12"), ("Default", null, "ctrl+alt+shift+f3"),
    };

    IEnumerable<MenuItem> TabActionItems()
    {
        var fg = new SolidColorBrush(theme.Fg);
        var items = new List<MenuItem>
        {
            Item("Rename this tab...", () => RunBound("User.WTBarRenameTab", new JsonObject { ["action"] = "openTabRenamer" }, "ctrl+alt+shift+f1")),
            Item("Pick a tab color...", () => RunBound("User.WTBarTabColorPicker", new JsonObject { ["action"] = "openTabColorPicker" }, "ctrl+alt+shift+f2")),
        };
        var colors = new MenuItem { Header = "Tab color" };
        foreach (var (name, hex, keys) in TabColors)
        {
            var cmd = new JsonObject { ["action"] = "setTabColor", ["color"] = hex };
            var k = keys; var id = "User.WTBarTabColor" + name;
            var i = Item(name, () => RunBound(id, cmd, k)); i.Foreground = fg;
            if (hex != null) i.Icon = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)) };
            colors.Items.Add(i);
        }
        items.Add(colors);
        items.Add(Item("More see-through (opacity -10%)", () => RunBound("User.WTBarOpacityDown", new JsonObject { ["action"] = "adjustOpacity", ["opacity"] = -10, ["relative"] = true }, "ctrl+alt+shift+f10")));
        items.Add(Item("Less see-through (opacity +10%)", () => RunBound("User.WTBarOpacityUp", new JsonObject { ["action"] = "adjustOpacity", ["opacity"] = 10, ["relative"] = true }, "ctrl+alt+shift+f11")));

        var folders = new MenuItem { Header = "Folder tab colors", Foreground = fg };
        foreach (var i in FolderColorItems()) { i.Foreground = fg; folders.Items.Add(i); }
        items.Add(folders);

        bool restore = (string?)ReadWtSettingsNode()?["firstWindowPreference"] == "persistedWindowLayouts";
        items.Add(Check("Reopen my tabs and panes when Terminal starts", restore,
            () => PatchWtSettings(r => { r["firstWindowPreference"] = restore ? "defaultProfile" : "persistedWindowLayouts"; return true; })));
        return items;
    }

    // ---------- CPU / RAM sparkline ----------

    [StructLayout(LayoutKind.Sequential)] struct FILETIME { public uint Lo, Hi; public ulong V => ((ulong)Hi << 32) | Lo; }
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);
    [StructLayout(LayoutKind.Sequential)] struct MEMSTATUS { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirt, AvailVirt, AvailExt; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMSTATUS m);

    readonly List<double> cpuHist = new(), ramHist = new();
    ulong lastIdle, lastTotal;
    DispatcherTimer? statsTimer;
    Action? statsRedraw;

    void SampleStats()
    {
        if (GetSystemTimes(out var idle, out var k, out var u))
        {
            ulong total = k.V + u.V, dTotal = total - lastTotal, dIdle = idle.V - lastIdle;
            if (lastTotal != 0 && dTotal > 0) Push(cpuHist, 100.0 * (dTotal - dIdle) / dTotal);
            lastTotal = total; lastIdle = idle.V;
        }
        var m = new MEMSTATUS { Length = (uint)Marshal.SizeOf<MEMSTATUS>() };
        if (GlobalMemoryStatusEx(ref m)) Push(ramHist, m.Load);
        statsRedraw?.Invoke();
    }

    static void Push(List<double> h, double v) { h.Add(v); if (h.Count > 40) h.RemoveAt(0); }

    UIElement StatsWidget(double size)
    {
        statsTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => SampleStats(), Dispatcher);
        statsTimer.Start();
        const double w = 54;
        double h = size - 12;
        var grid = new Grid { Tag = "CPU / RAM graph", Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var cpuLine = new Polyline { Stroke = new SolidColorBrush(theme.Accent), StrokeThickness = 1.3 };
        var ramLine = new Polyline { Stroke = new SolidColorBrush(A(theme.Fg, 140)), StrokeThickness = 1 };
        var canvas = new Canvas { Width = w, Height = h, ClipToBounds = true, Background = new SolidColorBrush(A(theme.Accent, 18)) };
        canvas.Children.Add(ramLine); canvas.Children.Add(cpuLine);
        var label = new TextBlock { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 9.5, Foreground = new SolidColorBrush(theme.Fg), Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Width = 50 };
        Grid.SetColumn(label, 1);
        grid.Children.Add(canvas); grid.Children.Add(label);

        static PointCollection Pts(List<double> hist, double w, double h)
        {
            var pc = new PointCollection();
            for (int i = 0; i < hist.Count; i++) pc.Add(new Point(w - (hist.Count - 1 - i) * (w / 39.0), h - Math.Clamp(hist[i], 0, 100) / 100 * (h - 2) - 1));
            return pc;
        }
        statsRedraw = () =>
        {
            cpuLine.Points = Pts(cpuHist, w, h);
            ramLine.Points = Pts(ramHist, w, h);
            double cpu = cpuHist.LastOrDefault(), ram = ramHist.LastOrDefault();
            label.Text = $"CPU {cpu,3:0}%\nRAM {ram,3:0}%";
            grid.ToolTip = $"CPU {cpu:0}% (bright line)  ·  RAM {ram:0}% (dim line)  ·  last 40 seconds";
        };
        statsRedraw();
        return grid;
    }
}
