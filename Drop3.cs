using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace WTBar;

// Drop 3: shell bridge, finished-command toasts, tab sidebar, runbooks.
partial class Bar
{
    // ---------- shell bridge ----------

    record ShellEvent(string Session, int Pid, string Dir, string? Cmd, bool Ok, int? Code, long Ms, DateTime At);

    ShellEvent? lastCmd;
    string? lastDir;
    TextBlock? statusText;

    // A new random name each start, published in a file only this user can read, so no other account can predict or squat it.
    static readonly string PipeName = "WTBar-" + Guid.NewGuid().ToString("N");
    static string PipeFile => Path.Combine(Path.GetDirectoryName(Settings.File_)!, "pipe");
    static string BridgeFile => Path.Combine(Path.GetDirectoryName(Settings.File_)!, "bridge.ps1");
    static string PsProfile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PowerShell", "profile.ps1");
    const string ProfileMarker = "# WTBar shell bridge";
    static string ProfileLine => $"if (Test-Path \"$env:APPDATA\\WTBar\\bridge.ps1\") {{ . \"$env:APPDATA\\WTBar\\bridge.ps1\" }}  {ProfileMarker}";

    // Loaded from the PowerShell profile. Wraps whatever prompt is in place once the profile has finished
    // (Oh My Posh, zoxide), sends one JSON line per prompt over a named pipe, then runs the original prompt
    // with $? and $LASTEXITCODE as they were.
    const string BridgeScript = """
        # WTBar shell bridge: reports folder, last command, exit code and duration to WTBar after each command.
        # Installed by WTBar; remove the "WTBar shell bridge" line from your profile.ps1 to turn it off.
        if ($env:WT_SESSION -and -not $global:__wtbarHooked) {
            $global:__wtbarHooked = $true
            $null = Register-EngineEvent -SourceIdentifier PowerShell.OnIdle -MaxTriggerCount 1 -Action {
                $global:__wtbarPrompt = $function:prompt
                function global:prompt {
                    $ok = $?
                    $code = $global:LASTEXITCODE
                    try {
                        $msg = [ordered]@{ session = $env:WT_SESSION; pid = $PID; dir = $PWD.ProviderPath }
                        $h = Get-History -Count 1
                        if ($h -and $h.Id -ne $global:__wtbarLastId) {
                            $global:__wtbarLastId = $h.Id
                            $msg.cmd = $h.CommandLine; $msg.ok = $ok; $msg.code = $code
                            $msg.ms = [long]($h.EndExecutionTime - $h.StartExecutionTime).TotalMilliseconds
                        }
                        $n = [System.IO.File]::ReadAllText("$env:APPDATA\WTBar\pipe").Trim()
                        $c = [System.IO.Pipes.NamedPipeClientStream]::new('.', $n, [System.IO.Pipes.PipeDirection]::Out, [System.IO.Pipes.PipeOptions]::None, [System.Security.Principal.TokenImpersonationLevel]::Anonymous)
                        $c.Connect(40)
                        $b = [System.Text.Encoding]::UTF8.GetBytes(($msg | ConvertTo-Json -Compress))
                        $c.Write($b, 0, $b.Length)
                        $c.Dispose()
                    } catch { }
                    $global:LASTEXITCODE = $code
                    if (-not $ok) { Write-Error '' -ErrorAction Ignore }
                    & $global:__wtbarPrompt
                }
            }
        }

        """;

    static bool BridgeInstalled() => File.Exists(PsProfile) && File.ReadAllText(PsProfile).Contains(ProfileMarker);

    static void InstallBridge()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PsProfile)!);
        var text = File.Exists(PsProfile) ? File.ReadAllText(PsProfile) : "";
        if (text.Contains(ProfileMarker)) return;
        if (text.Length > 0) File.Copy(PsProfile, PsProfile + ".wtbar-backup", true);
        File.WriteAllText(PsProfile, text + (text.Length == 0 || text.EndsWith('\n') ? "" : Environment.NewLine) + ProfileLine + Environment.NewLine);
    }

    static void RemoveBridge()
    {
        if (!File.Exists(PsProfile)) return;
        var lines = File.ReadAllLines(PsProfile).Where(l => !l.Contains(ProfileMarker));
        File.WriteAllLines(PsProfile, lines);
    }

    void StartBridge(CancellationToken ct)
    {
        try { File.WriteAllText(BridgeFile, BridgeScript); File.WriteAllText(PipeFile, PipeName); } catch { }
        Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var sec = new PipeSecurity();
                    sec.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
                    sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
                    using var server = NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, sec);   // fails if another process already owns the name
                    await server.WaitForConnectionAsync(ct);
                    using var ms = new MemoryStream();
                    var read = server.CopyToAsync(ms, ct);
                    if (await Task.WhenAny(read, Task.Delay(2000, ct)) != read) continue;
                    var ev = ParseShellEvent(Encoding.UTF8.GetString(ms.ToArray()));
                    if (ev != null) _ = Dispatcher.BeginInvoke(() => OnShellEvent(ev));
                }
                catch (OperationCanceledException) { return; }
                catch { await Task.Delay(500); }
            }
        });
    }

    static ShellEvent? ParseShellEvent(string json)
    {
        try
        {
            var e = JsonDocument.Parse(json).RootElement;
            string? S(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            long L(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
            bool ok = !e.TryGetProperty("ok", out var o) || o.ValueKind != JsonValueKind.False;
            int? code = e.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : null;
            return new ShellEvent(S("session") ?? "", (int)L("pid"), S("dir") ?? "", S("cmd"), ok, code, L("ms"), DateTime.Now);
        }
        catch { return null; }
    }

    static string Dur(long ms) => ms < 1000 ? $"{ms}ms" : ms < 60000 ? $"{ms / 1000.0:0.0}s" : $"{ms / 60000}m{ms / 1000 % 60:00}s";

    static string StatusLine(ShellEvent e) => e.Ok ? $"✓ {Dur(e.Ms)}" : $"✗ {(e.Code is int c and not 0 ? c + " · " : "")}{Dur(e.Ms)}";

    void OnShellEvent(ShellEvent e)
    {
        lastDir = e.Dir;
        AutoTabColor(e);
        if (e.Cmd == null) { UpdateStatus(); return; }
        lastCmd = e;
        UpdateStatus();
        if (cfg.ToastSeconds > 0 && e.Ms >= cfg.ToastSeconds * 1000L) SmartToast(e);
    }

    void UpdateStatus()
    {
        if (statusText == null) return;
        statusText.Text = lastCmd != null ? StatusLine(lastCmd) : BridgeInstalled() ? "· · ·" : "bridge off";
        statusText.Foreground = lastCmd is { Ok: false } ? new SolidColorBrush(Color.FromRgb(0xFF, 0x4D, 0x5E)) : new SolidColorBrush(theme.Fg);
        var tip = lastCmd != null ? $"Last command: {lastCmd.Cmd}\n{StatusLine(lastCmd)} at {lastCmd.At:t}\nFolder: {lastDir}" : "Shell bridge: last command, exit code and duration show here";
        ((FrameworkElement)statusText.Parent).ToolTip = tip + "\nClick for options";
    }

    Button StatusButton()
    {
        statusText = new TextBlock { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
        var btn = new Button { Style = btnStyle, Focusable = false, Width = 96, Content = statusText, Tag = "Last command status" };
        btn.Click += (_, _) =>
        {
            var fg = new SolidColorBrush(theme.Fg);
            var m = new ContextMenu
            {
                PlacementTarget = btn, Placement = cfg.Dock == "right" ? PlacementMode.Left : cfg.Dock == "left" ? PlacementMode.Right : PlacementMode.Bottom,
                Background = new SolidColorBrush(theme.Bg), Foreground = fg, BorderBrush = new SolidColorBrush(A(theme.Accent, 150)),
            };
            void Add(MenuItem i) { i.Foreground = fg; m.Items.Add(i); }
            if (lastCmd?.Cmd is string cmd) Add(Item("Copy last command", () => Clipboard.SetText(cmd)));
            if (lastDir is string dir && Directory.Exists(dir))
            {
                Add(Item("Open folder in Explorer", () => Process.Start("explorer.exe", $"\"{dir}\"")));
                Add(Item("New tab in this folder", () => Wt($"nt -d {WtDir(dir)}")));
            }
            var toast = new MenuItem { Header = "Toast when a command takes longer than", Foreground = fg };
            foreach (var s in new[] { 0, 5, 10, 30, 60, 300 })
            {
                var sec = s; var i = Check(s == 0 ? "Never" : Dur(s * 1000L), cfg.ToastSeconds == s, () => { cfg.ToastSeconds = sec; cfg.Save(); });
                i.Foreground = fg; toast.Items.Add(i);
            }
            Add(toast);
            Add(Item("Show a test toast", () => new Toast(this, "Command finished", "Start-Sleep 42\n✓ 42.0s   ·   C:\\Projects", false).Show()));
            if (BridgeInstalled()) Add(Item("Remove shell bridge from PowerShell profile", () => { RemoveBridge(); UpdateStatus(); }));
            else Add(Item("Install shell bridge into PowerShell profile (new tabs pick it up)", () => { InstallBridge(); UpdateStatus(); }));
            m.IsOpen = true;
        };
        Dispatcher.BeginInvoke(UpdateStatus, DispatcherPriority.Loaded);
        return btn;
    }

    // Bottom-right notification; click to bring Terminal back.
    class Toast : Window
    {
        static readonly List<Toast> open = new();

        public Toast(Bar bar, string title, string body, bool fail, Action? onClick = null)
        {
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
            Topmost = true; ShowInTaskbar = false; ShowActivated = false; ResizeMode = ResizeMode.NoResize;
            Width = 380; SizeToContent = SizeToContent.Height;
            var t = bar.theme;
            var edge = fail ? Color.FromRgb(0xFF, 0x3B, 0x4E) : t.Accent;
            var stack = new StackPanel { Margin = new Thickness(12, 8, 12, 10) };
            stack.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), Foreground = new SolidColorBrush(edge), FontSize = 11, FontWeight = FontWeights.SemiBold });
            stack.Children.Add(new TextBlock
            {
                Text = body, Foreground = new SolidColorBrush(t.Fg), FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12,
                TextWrapping = TextWrapping.Wrap, MaxHeight = 120, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0),
            });
            Content = new Border
            {
                Margin = new Thickness(8), CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(t.Bg),
                BorderBrush = new SolidColorBrush(edge), BorderThickness = new Thickness(4, 1, 1, 1), Child = stack,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = edge, BlurRadius = 14, ShadowDepth = 0, Opacity = 0.6 },
                Cursor = Cursors.Hand,
            };
            SourceInitialized += (_, _) => Native.NoActivate(this);
            MouseLeftButtonUp += (_, _) => { Close(); if (onClick != null) onClick(); else bar.EnsureWt(); };
            // Position before showing: measure the content so the first frame is already in the corner.
            WindowStartupLocation = WindowStartupLocation.Manual;
            ((FrameworkElement)Content).Measure(new Size(Width, double.PositiveInfinity));
            var wa = SystemParameters.WorkArea;
            Left = wa.Right - Width - 4;
            Top = wa.Bottom - ((FrameworkElement)Content).DesiredSize.Height - 4 - open.Sum(o => o.ActualHeight);
            open.Add(this);
            Closed += (_, _) => open.Remove(this);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(fail ? 15 : 8) };
            timer.Tick += (_, _) => { timer.Stop(); Close(); };
            timer.Start();
        }
    }

    // ---------- side panel: tabs and runbooks ----------

    SidePanel? side;
    const double SideWidth = 260;

    static List<(AutomationElement, string, bool)> ReadTabs(IntPtr wt)
    {
        var list = new List<(AutomationElement, string, bool)>();
        try
        {
            var tabs = AutomationElement.FromHandle(wt).FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
            foreach (AutomationElement t in tabs)
            {
                bool sel = t.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var p) && ((SelectionItemPattern)p).Current.IsSelected;
                list.Add((t, t.Current.Name, sel));
            }
        }
        catch { }
        return list;
    }

    void PlaceSide(WtState s)
    {
        var r = wtDip;
        bool fullscreen = !r.IsEmpty && r.Width >= SystemParameters.PrimaryScreenWidth - 1 && r.Height >= SystemParameters.PrimaryScreenHeight - 1;
        if (cfg.Side == "" || !IsVisible || r.IsEmpty || fullscreen)
        {
            if (side?.IsVisible == true) side.Hide();
            return;
        }
        side ??= new SidePanel(this);
        if (cfg.Side == "tabs") { if (s.Tabs != null) side.ShowTabs(s.Tabs); }
        else if (cfg.Side.StartsWith("runbook:")) side.ShowRunbook(cfg.Side[8..]);

        // Like the bar, the panel always sits outside Terminal: left of it, or right when the bar owns the left side.
        var wa = SystemParameters.WorkArea;
        bool left = cfg.Dock != "left";
        double barW = cfg.Dock is "left" or "right" ? ActualWidth - 2 * Pad : 0;
        bool noRoom = left ? r.Left - SideWidth < wa.Left - 1 : r.Right + SideWidth + barW > wa.Right + 1;
        if (noRoom && !applyingDock)
        {
            var b = Native.IsZoomed(lastWt) ? wa : r;
            r = left
                ? new Rect(wa.Left + SideWidth, b.Top, Math.Max(300, b.Right - wa.Left - SideWidth), b.Height)
                : new Rect(b.Left, b.Top, Math.Max(300, wa.Right - SideWidth - barW - b.Left), b.Height);
            MoveWt(r);
        }
        side.Left = left ? r.Left - SideWidth : r.Right + barW;
        side.Top = r.Top;
        side.Height = r.Height;
        side.Width = SideWidth;
        if (!side.IsVisible) side.Show();
    }

    static string RunbookDir => Path.Combine(Path.GetDirectoryName(Settings.File_)!, "runbooks");

    IEnumerable<MenuItem> RunbookItems()
    {
        if (!Directory.Exists(RunbookDir))
        {
            Directory.CreateDirectory(RunbookDir);
            File.WriteAllText(Path.Combine(RunbookDir, "Network triage.md"), SampleRunbook);
        }
        var items = new List<MenuItem>();
        foreach (var f in Directory.GetFiles(RunbookDir, "*.md").OrderBy(f => f))
        {
            var path = f;
            items.Add(Check(Path.GetFileNameWithoutExtension(f), cfg.Side == "runbook:" + f, () => { cfg.Side = "runbook:" + path; cfg.Save(); Build(); }));
        }
        if (items.Count == 0) items.Add(Item("No runbooks yet", () => { }));
        items.Add(Item("Open runbooks folder...", () => Process.Start("explorer.exe", $"\"{RunbookDir}\"")));
        if (cfg.Side != "") items.Add(Item("Close side panel", () => { cfg.Side = ""; cfg.Save(); Build(); }));
        return items;
    }

    const string SampleRunbook = """
        # Network triage

        Quick checks when something can't reach something. **Run** types the block and presses Enter; **Type** only types it.
        Blocks with {{name:default}} placeholders ask for values first.

        ## What am I connected to
        ```powershell
        Get-NetIPConfiguration | Select-Object InterfaceAlias, IPv4Address, IPv4DefaultGateway, DNSServer
        ```

        ## Can I reach it
        ```powershell
        Test-NetConnection {{host:github.com}} -Port {{port:443}}
        ```

        ## Does it resolve
        ```powershell
        Resolve-DnsName {{host:github.com}}
        ```

        ## What is listening here
        ```powershell
        Get-NetTCPConnection -State Listen | Sort-Object LocalPort | Select-Object LocalAddress, LocalPort, OwningProcess -First 25
        ```

        """;

    class SidePanel : Window
    {
        readonly Bar bar;
        readonly StackPanel body = new();
        readonly TextBlock title = new();
        string shown = "";

        public SidePanel(Bar bar)
        {
            this.bar = bar;
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
            Topmost = true; ShowInTaskbar = false; ShowActivated = false; ResizeMode = ResizeMode.NoResize;
            SourceInitialized += (_, _) => Native.NoActivate(this);
            Restyle();
        }

        Theme T => bar.theme;

        public void Restyle()
        {
            shown = "";
            // title and body are reused; unhook them from the previous layout first.
            (title.Parent as Panel)?.Children.Remove(title);
            if (body.Parent is ScrollViewer old) old.Content = null;
            var close = new Button { Style = Bar.MakeButtonStyle(T, 22, 10), Focusable = false, ToolTip = "Close panel", Content = new TextBlock { Text = ((char)0xE711).ToString(), FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") } };
            close.Click += (_, _) => { bar.cfg.Side = ""; bar.cfg.Save(); bar.Build(); };
            title.Foreground = new SolidColorBrush(T.Accent); title.FontSize = 11; title.FontWeight = FontWeights.SemiBold; title.VerticalAlignment = VerticalAlignment.Center;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            var head = new DockPanel { Margin = new Thickness(8, 6, 4, 6) };
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
            head.Children.Add(title);
            var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
            var root = new DockPanel();
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);
            root.Children.Add(scroll);
            Content = new Border
            {
                CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(T.Bg),
                BorderBrush = new SolidColorBrush(Bar.A(T.Accent, 150)), BorderThickness = new Thickness(1), Child = root,
            };
        }

        public void ShowTabs(List<(AutomationElement El, string Name, bool Selected)> tabs)
        {
            var sig = "tabs|" + string.Join("|", tabs.Select(t => t.Name + (t.Selected ? "*" : "")));
            if (sig == shown) return;
            shown = sig;
            title.Text = $"TABS ({tabs.Count})";
            body.Children.Clear();
            int n = 0;
            foreach (var (el, name, selected) in tabs)
            {
                n++;
                var row = new Button
                {
                    Style = Bar.MakeButtonStyle(T, 26, 12), Focusable = false, Width = double.NaN, Height = double.NaN, MinHeight = 28,
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(6, 1, 6, 1),
                    Content = new TextBlock { Text = $"{n}  {name}", TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 4, 6, 4) },
                    ToolTip = name,
                };
                if (selected) { row.Foreground = new SolidColorBrush(T.Accent); row.BorderBrush = new SolidColorBrush(T.Accent); row.BorderThickness = new Thickness(2, 0, 0, 0); }
                var target = el;
                row.Click += (_, _) => Task.Run(() =>
                {
                    try { ((SelectionItemPattern)target.GetCurrentPattern(SelectionItemPattern.Pattern)).Select(); } catch { }
                    bar.Dispatcher.BeginInvoke(() => bar.EnsureWt());
                });
                body.Children.Add(row);
            }
        }

        public void ShowRunbook(string path)
        {
            var stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
            var sig = $"rb|{path}|{stamp}";
            if (sig == shown) return;
            shown = sig;
            title.Text = Path.GetFileNameWithoutExtension(path).ToUpperInvariant();
            body.Children.Clear();
            if (stamp == 0) { body.Children.Add(Para("Runbook not found: " + path)); return; }

            var edit = new Button { Style = Bar.MakeButtonStyle(T, 22, 11), Focusable = false, Width = double.NaN, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(8, 0, 8, 6), Content = new TextBlock { Text = "Edit runbook", Margin = new Thickness(6, 0, 6, 0) } };
            edit.Click += (_, _) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            body.Children.Add(edit);

            var para = new StringBuilder();
            StringBuilder? code = null;
            void Flush() { if (para.Length > 0) { body.Children.Add(Para(para.ToString().Trim())); para.Clear(); } }
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.TrimEnd();
                if (line.TrimStart().StartsWith("```"))
                {
                    if (code == null) { Flush(); code = new StringBuilder(); }
                    else { body.Children.Add(CodeBlock(code.ToString().TrimEnd('\n'))); code = null; }
                    continue;
                }
                if (code != null) { code.Append(line).Append('\n'); continue; }
                if (line.StartsWith('#'))
                {
                    Flush();
                    var level = line.TakeWhile(c => c == '#').Count();
                    body.Children.Add(new TextBlock
                    {
                        Text = line.TrimStart('#').Trim(), Foreground = new SolidColorBrush(level == 1 ? T.Accent : T.Fg), FontWeight = FontWeights.SemiBold,
                        FontSize = level == 1 ? 15 : 13, Margin = new Thickness(10, level == 1 ? 4 : 10, 10, 2), TextWrapping = TextWrapping.Wrap,
                    });
                    continue;
                }
                if (line.Trim().Length == 0) { Flush(); continue; }
                para.Append(line.Replace("**", "")).Append(' ');
            }
            Flush();
            if (code != null) body.Children.Add(CodeBlock(code.ToString().TrimEnd('\n')));
        }

        TextBlock Para(string text) => new()
        {
            Text = text, Foreground = new SolidColorBrush(Bar.A(T.Fg, 200)), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 2, 10, 4),
        };

        UIElement CodeBlock(string text)
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = text, Foreground = new SolidColorBrush(T.Fg), FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 6, 8, 4),
            });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 6, 6) };
            Button B(string label, bool run)
            {
                var b = new Button { Style = Bar.MakeButtonStyle(T, 22, 11), Focusable = false, Width = double.NaN, Margin = new Thickness(0, 0, 6, 0), Content = new TextBlock { Text = label, Margin = new Thickness(8, 0, 8, 0) } };
                b.Click += (_, _) =>
                {
                    var ps = ParamForm.Params(text);
                    var final = ps.Count > 0 ? ParamForm.Ask(bar, T, title.Text, text, ps) : text;
                    if (final != null && bar.EnsureWt()) Native.TypeText(run ? final + "\n" : final);
                };
                return b;
            }
            buttons.Children.Add(B("▶ Run", true));
            buttons.Children.Add(B("Type", false));
            stack.Children.Add(buttons);
            return new Border
            {
                Margin = new Thickness(8, 2, 8, 6), CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(Color.FromArgb(255, (byte)Math.Min(255, T.Bg.R + 14), (byte)Math.Min(255, T.Bg.G + 14), (byte)Math.Min(255, T.Bg.B + 14))),
                BorderBrush = new SolidColorBrush(Bar.A(T.Accent, 90)), BorderThickness = new Thickness(1), Child = stack,
            };
        }
    }
}
