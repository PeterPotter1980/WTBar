using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace WTBar;

// Customizable buttons, smarter toasts, per-folder tab colors, AI command helper.
partial class Bar
{
    // ---------- work area of the monitor Terminal is on ----------

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref MonitorInfo mi);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public Native.RECT Monitor, Work; public uint Flags; }

    // In DIPs; falls back to the primary work area.
    Rect WorkAreaOf(IntPtr hwnd)
    {
        var mi = new MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>() };
        if (hwnd == IntPtr.Zero || !GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref mi)) return SystemParameters.WorkArea;
        double k = Dpi;
        return new Rect(mi.Work.L / k, mi.Work.T / k, (mi.Work.R - mi.Work.L) / k, (mi.Work.B - mi.Work.T) / k);
    }

    // True when Terminal's frame (DIPs) covers its whole monitor, taskbar included.
    bool IsFullscreen(IntPtr hwnd, Rect frame)
    {
        var mi = new MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>() };
        if (hwnd == IntPtr.Zero || !GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref mi))
            return frame.Width >= SystemParameters.PrimaryScreenWidth - 1 && frame.Height >= SystemParameters.PrimaryScreenHeight - 1;
        double k = Dpi;
        return frame.Width >= (mi.Monitor.R - mi.Monitor.L) / k - 2 && frame.Height >= (mi.Monitor.B - mi.Monitor.T) / k - 2;
    }
    // ---------- customize buttons ----------

    readonly List<(string Id, string Glyph, string Font)> allButtons = new();

    static string? ButtonId(UIElement e)
    {
        if (e is not FrameworkElement f) return null;
        var s = f.Tag as string ?? f.ToolTip as string;
        if (string.IsNullOrWhiteSpace(s) || f.ToolTip?.ToString()?.StartsWith("Drag to move") == true) return null;
        foreach (var cut in new[] { " (", ":" }) { var i = s.IndexOf(cut, StringComparison.Ordinal); if (i > 0) s = s[..i]; }
        return s.Trim();
    }

    // Puts the buttons in the user's order and drops the hidden ones, then tidies separators left with nothing between them.
    void ApplyHidden(Panel panel)
    {
        var items = panel.Children.Cast<UIElement>().ToList();
        bool IsSep(UIElement e) => e is Border b && b.Child == null;
        if (cfg.Order.Count > 0)
        {
            // A custom order has no groups, so separators go; anything without an id (the grip) stays in front.
            int Rank(UIElement e, int i) { var id = ButtonId(e); var k = id == null ? -1 : cfg.Order.IndexOf(id); return id == null ? -1 : k >= 0 ? k : cfg.Order.Count + i; }
            items = items.Where(e => !IsSep(e)).Select((e, i) => (e, r: Rank(e, i))).OrderBy(x => x.r).Select(x => x.e).ToList();
            panel.Children.Clear();
            foreach (var e in items) panel.Children.Add(e);
        }
        allButtons.Clear();
        foreach (var e in items)
        {
            var id = ButtonId(e);
            if (id == null) continue;
            var tb = (e as ContentControl)?.Content as TextBlock;
            if (!allButtons.Any(b => b.Id == id)) allButtons.Add((id, tb?.Text ?? "▦", tb?.FontFamily.Source ?? "Segoe UI"));
            if (cfg.Hidden.Contains(id)) panel.Children.Remove(e);
        }
        UIElement? prev = null;
        foreach (var e in panel.Children.Cast<UIElement>().ToList())
        {
            if (IsSep(e) && (prev == null || IsSep(prev) || prev is TextBlock)) panel.Children.Remove(e);
            else prev = e;
        }
    }

    Window? customizeWin;

    void MoveButton(string id, string? beforeId)
    {
        var order = allButtons.Select(b => b.Id).ToList();
        order.Remove(id);
        int at = beforeId == null ? order.Count : Math.Max(0, order.IndexOf(beforeId));
        order.Insert(at, id);
        cfg.Order = order; cfg.Save(); Build(); if (cfg.Dock != "float") ApplyDock();
    }

    void OpenCustomize()
    {
        if (customizeWin != null) { customizeWin.Activate(); return; }
        var fg = new SolidColorBrush(theme.Fg); var acc = new SolidColorBrush(theme.Accent);
        var list = new StackPanel { Margin = new Thickness(10, 4, 10, 10) };

        Button Arrow(string text, string tip) => new() { Content = text, ToolTip = tip, Width = 24, Margin = new Thickness(2, 0, 0, 0), Padding = new Thickness(0),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = acc, Cursor = System.Windows.Input.Cursors.Hand };

        void Fill()
        {
            list.Children.Clear();
            var ids = allButtons.Select(b => b.Id).ToList();
            foreach (var (id, glyph, font) in allButtons)
            {
                var key = id;
                var grip = new TextBlock { Text = "⠿", Foreground = acc, FontSize = 14, Width = 18, VerticalAlignment = VerticalAlignment.Center, Cursor = System.Windows.Input.Cursors.SizeAll, ToolTip = "Drag to reorder" };
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily(font + ", Segoe MDL2 Assets"), FontSize = 15, Width = 28, Foreground = acc, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new TextBlock { Text = id, Foreground = fg, VerticalAlignment = VerticalAlignment.Center });
                var cb = new CheckBox { Content = row, IsChecked = !cfg.Hidden.Contains(id), Margin = new Thickness(0, 3, 0, 3), Foreground = fg, VerticalContentAlignment = VerticalAlignment.Center };
                void Changed(object? s, RoutedEventArgs a)
                {
                    bool hidden = cfg.Hidden.Contains(key);
                    if (cb.IsChecked == true && hidden) cfg.Hidden.Remove(key);
                    else if (cb.IsChecked != true && !hidden) cfg.Hidden.Add(key);
                    else return;
                    cfg.Save(); Build(); if (cfg.Dock != "float") ApplyDock();
                }
                cb.Checked += Changed; cb.Unchecked += Changed;
                int i = ids.IndexOf(key);
                var up = Arrow("▲", "Move up"); var down = Arrow("▼", "Move down");
                up.Visibility = i > 0 ? Visibility.Visible : Visibility.Hidden; down.Visibility = i < ids.Count - 1 ? Visibility.Visible : Visibility.Hidden;
                up.Click += (_, _) => { MoveButton(key, ids[i - 1]); Fill(); };
                down.Click += (_, _) => { MoveButton(key, i + 2 < ids.Count ? ids[i + 2] : null); Fill(); };
                var line = new DockPanel { AllowDrop = true, Background = Brushes.Transparent, Tag = key };
                DockPanel.SetDock(grip, Dock.Left); DockPanel.SetDock(down, Dock.Right); DockPanel.SetDock(up, Dock.Right);
                line.Children.Add(grip); line.Children.Add(down); line.Children.Add(up); line.Children.Add(cb);
                grip.MouseMove += (_, e) => { if (e.LeftButton == System.Windows.Input.MouseButtonState.Pressed) DragDrop.DoDragDrop(grip, key, DragDropEffects.Move); };
                line.DragOver += (_, e) => { e.Effects = DragDropEffects.Move; e.Handled = true; };
                line.Drop += (_, e) =>
                {
                    if (e.Data.GetData(typeof(string)) is not string moved || moved == key) return;
                    // Dropping on the lower half of a row puts the button after it.
                    bool after = e.GetPosition(line).Y > line.ActualHeight / 2;
                    int j = ids.IndexOf(key) + (after ? 1 : 0);
                    MoveButton(moved, j < ids.Count ? ids[j] : null);
                    Dispatcher.BeginInvoke(Fill);
                };
                list.Children.Add(line);
            }
        }
        Fill();

        var showAll = new Button { Content = "Show all", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 8, 0) };
        var resetOrder = new Button { Content = "Default order", Padding = new Thickness(10, 3, 10, 3) };
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 10) };
        bottom.Children.Add(showAll); bottom.Children.Add(resetOrder);
        var root = new DockPanel();
        var head = new TextBlock { Text = "CUSTOMIZE BUTTONS   ·   untick to hide, drag ⠿ or use ▲▼ to reorder; right-click the bar to get back here", Foreground = acc, FontSize = 11, Margin = new Thickness(10, 10, 10, 4), TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(head, Dock.Top); DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(head); root.Children.Add(bottom);
        root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        customizeWin = new Window
        {
            Title = "WTBar: customize buttons", Width = 440, Height = Math.Min(720, SystemParameters.WorkArea.Height - 80), Topmost = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = new SolidColorBrush(theme.Bg), Content = root, ShowInTaskbar = true,
        };
        showAll.Click += (_, _) => { cfg.Hidden.Clear(); cfg.Save(); Build(); if (cfg.Dock != "float") ApplyDock(); Fill(); };
        resetOrder.Click += (_, _) => { cfg.Order.Clear(); cfg.Save(); Build(); if (cfg.Dock != "float") ApplyDock(); Fill(); };
        customizeWin.Closed += (_, _) => customizeWin = null;
        customizeWin.Show();
    }
    // ---------- tab history, for toasts that know which tab ran the command ----------

    // One stretch of time during which a given tab was the one in front.
    record TabSample(DateTime From, DateTime At, IntPtr Wt, string Rid, AutomationElement El, string Name);
    readonly List<TabSample> tabSamples = new();
    DateTime lastTabSample;

    // Called from the poll thread while Terminal is in front.
    void SampleTab(IntPtr wt)
    {
        if ((DateTime.Now - lastTabSample).TotalMilliseconds < 700) return;
        lastTabSample = DateTime.Now;
        foreach (var (el, name, sel) in ReadTabs(wt))
        {
            if (!sel) continue;
            string rid;
            try { rid = string.Join(".", el.GetRuntimeId()); } catch { return; }
            lock (tabSamples)
            {
                var last = tabSamples.LastOrDefault();
                if (last != null && last.Rid == rid && last.Wt == wt) tabSamples[^1] = last with { At = DateTime.Now };
                else tabSamples.Add(new TabSample(DateTime.Now, DateTime.Now, wt, rid, el, name));
                tabSamples.RemoveAll(s => s.At < DateTime.Now.AddHours(-2));
            }
            return;
        }
    }

    // The tab that was in front when the user started a command is the one they typed it in.
    TabSample? TabAt(DateTime t)
    {
        lock (tabSamples)
        {
            TabSample? best = null;
            foreach (var s in tabSamples) if (s.From <= t.AddSeconds(1) && s.At >= t.AddSeconds(-2)) best = s;
            return best;
        }
    }

    void SmartToast(ShellEvent e)
    {
        var started = TabAt(e.At.AddMilliseconds(-e.Ms));
        bool wtFront = Native.IsWt(Native.GetForegroundWindow());
        TabSample? now;
        lock (tabSamples) now = tabSamples.LastOrDefault();
        bool sameTabInFront = wtFront && (started == null || (now != null && now.Rid == started.Rid && (DateTime.Now - now.At).TotalSeconds < 2));
        if (sameTabInFront) return;
        var where = started != null ? $"tab \"{started.Name}\"" : e.Dir;
        new Toast(this, e.Ok ? "Command finished" : "Command failed", $"{e.Cmd}\n{StatusLine(e)}   ·   {where}", !e.Ok, () =>
        {
            if (started != null)
                Task.Run(() =>
                {
                    try { ((SelectionItemPattern)started.El.GetCurrentPattern(SelectionItemPattern.Pattern)).Select(); } catch { }
                    Native.SetForegroundWindow(started.Wt);
                });
            else EnsureWt();
        }).Show();
    }

    // ---------- tab color per project folder ----------

    readonly Dictionary<string, string?> sessionColor = new();
    static readonly string[] FolderPalette = { "Amber", "Green", "Cyan", "Purple", "Blue" };

    string? FolderColor(string dir)
    {
        foreach (var root in cfg.ColorRoots)
        {
            var r = root.TrimEnd('\\') + "\\";
            if (!dir.StartsWith(r, StringComparison.OrdinalIgnoreCase)) continue;
            var project = dir[r.Length..].Split('\\')[0];
            if (project.Length == 0) return null;
            int h = 0;
            foreach (var c in project.ToLowerInvariant()) h = h * 31 + c;
            return FolderPalette[Math.Abs(h % FolderPalette.Length)];
        }
        return null;
    }

    void AutoTabColor(ShellEvent e)
    {
        if (!cfg.AutoTabColor || cfg.ColorRoots.Count == 0 || e.Dir.Length == 0) return;
        var color = FolderColor(e.Dir);
        sessionColor.TryGetValue(e.Session, out var had);
        if (color == had || (color == null && !sessionColor.ContainsKey(e.Session))) return;
        // Only recolor when the user is at this prompt right now, so the chord hits the right tab.
        if (!Native.IsWt(Native.GetForegroundWindow()) || (e.Cmd != null && e.Ms > 3000)) return;
        sessionColor[e.Session] = color;
        var (name, hex, keys) = TabColors.First(c => c.Name == (color ?? "Default"));
        RunBound("User.WTBarTabColor" + name, new JsonObject { ["action"] = "setTabColor", ["color"] = hex }, keys);
    }

    // ---------- AI command helper ----------
    // Providers: an Anthropic API key (saved encrypted per Windows user, or ANTHROPIC_API_KEY),
    // or an AI CLI the user is already signed in to with their subscription (Claude Code, Codex, Gemini).

    static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60) };
    static readonly string KeyFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WTBar", "anthropic.key");
    const string AiSystem = "You turn a request into ONE PowerShell 7 command for Windows. Reply with the command only: no explanation, no markdown, no code fences. " +
                            "Use a single line (join steps with ';' or pipes). Prefer safe, read-only commands; never add -Force or deletions unless explicitly asked.";

    static readonly (string Id, string Label, string Exe)[] AiClis =
    {
        ("claude", "Claude Code (Claude Pro / Max sign-in)", "claude"),
        ("codex", "Codex CLI (ChatGPT sign-in)", "codex"),
        ("gemini", "Gemini CLI (Google sign-in)", "gemini"),
    };

    static string? SavedKey()
    {
        try
        {
            if (!File.Exists(KeyFile)) return null;
            var raw = System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(KeyFile), null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(raw);
        }
        catch { return null; }
    }

    static void SaveKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) { File.Delete(KeyFile); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(KeyFile)!);
        File.WriteAllBytes(KeyFile, System.Security.Cryptography.ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), null, System.Security.Cryptography.DataProtectionScope.CurrentUser));
    }

    static string? ApiKey() =>
        SavedKey()
        ?? Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY", EnvironmentVariableTarget.User)
        ?? Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")
        ?? Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY", EnvironmentVariableTarget.Machine);

    static string? FindExe(string name)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dirs = new List<string> { Path.Combine(home, ".local", "bin"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm") };
        foreach (var scope in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
            dirs.AddRange((Environment.GetEnvironmentVariable("PATH", scope) ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries));
        foreach (var d in dirs)
            foreach (var ext in new[] { ".exe", ".cmd" })
            {
                var p = Path.Combine(d.Trim(), name + ext);
                if (File.Exists(p)) return p;
            }
        return null;
    }

    // Resolves "auto" to the first provider that is set up.
    string? AiProvider()
    {
        if (cfg.AiProvider == "anthropic") return ApiKey() != null ? "anthropic" : null;
        if (cfg.AiProvider != "auto") return FindExe(AiClis.First(c => c.Id == cfg.AiProvider).Exe) != null ? cfg.AiProvider : null;
        if (ApiKey() != null) return "anthropic";
        foreach (var c in AiClis) if (FindExe(c.Exe) != null) return c.Id;
        return null;
    }

    IEnumerable<MenuItem> AiItems()
    {
        yield return Item("Ask for a command...", AskAi);
        var key = ApiKey() != null;
        yield return Check("Auto (first one that is set up)", cfg.AiProvider == "auto", () => SetAi("auto"));
        yield return Check("Anthropic API key" + (key ? "" : "  (not set)"), cfg.AiProvider == "anthropic", () => SetAi("anthropic"));
        foreach (var c in AiClis)
            yield return Check(c.Label + (FindExe(c.Exe) == null ? "  (not installed)" : ""), cfg.AiProvider == c.Id, () => SetAi(c.Id));
        yield return Item("Set Anthropic API key...", SetKeyDialog);
        if (File.Exists(KeyFile)) yield return Item("Forget saved API key", () => { SaveKey(null); new Toast(this, "API key removed", "The saved key was deleted from this PC.", false).Show(); });
    }

    void SetAi(string p) { cfg.AiProvider = p; cfg.Save(); }

    void SetKeyDialog()
    {
        var fg = new SolidColorBrush(theme.Fg);
        var box = new PasswordBox { Margin = new Thickness(0, 6, 0, 10), Padding = new Thickness(4) };
        var ok = new Button { Content = "Save", IsDefault = true, Padding = new Thickness(14, 3, 14, 3), Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(14, 3, 14, 3) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        var root = new StackPanel { Margin = new Thickness(14) };
        root.Children.Add(new TextBlock { Text = "Anthropic API key (from console.anthropic.com).\nIt is stored encrypted for your Windows account only.", Foreground = fg, TextWrapping = TextWrapping.Wrap });
        root.Children.Add(box); root.Children.Add(buttons);
        var w = new Window { Title = "WTBar: API key", Width = 420, SizeToContent = SizeToContent.Height, Topmost = true, ResizeMode = ResizeMode.NoResize,
                             WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = new SolidColorBrush(theme.Bg), Content = root };
        ok.Click += (_, _) => { w.DialogResult = true; };
        w.Loaded += (_, _) => { w.Activate(); Native.SetForegroundWindow(new System.Windows.Interop.WindowInteropHelper(w).Handle); box.Focus(); };
        if (w.ShowDialog() == true && box.Password.Trim().Length > 0)
        {
            SaveKey(box.Password);
            new Toast(this, "API key saved", "The AI helper will use it from now on.", false).Show();
        }
    }

    async void AskAi()
    {
        var provider = AiProvider();
        if (provider == null)
        {
            new Toast(this, "AI helper is not set up", "Right-click the AI button: set an Anthropic API key, or pick an AI CLI you are signed in to (Claude Code, Codex, Gemini).", true).Show();
            return;
        }
        var ask = ParamForm.Ask(this, theme, "Ask AI for a command", "{{describe what you want}}", new() { ("describe what you want", "") });
        if (string.IsNullOrWhiteSpace(ask)) return;
        var request = $"Current folder: {lastDir ?? "unknown"}\nRequest: {ask}";
        var busy = new Toast(this, $"Asking {provider}…", ask, false);
        busy.Show();
        try
        {
            var text = provider == "anthropic" ? await AskAnthropic(request) : await AskCli(provider, request);
            busy.Close();
            var cmd = string.Join(" ; ", text.Replace("```powershell", "").Replace("```pwsh", "").Replace("```", "")
                .Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
            if (cmd.Length == 0) new Toast(this, "AI helper", "No command came back.", true).Show();
            else if (EnsureWt()) Native.TypeText(cmd);   // typed, never run
        }
        catch (Exception ex)
        {
            busy.Close();
            new Toast(this, "AI helper error", ex.Message, true).Show();
        }
    }

    async Task<string> AskAnthropic(string request)
    {
        var body = new JsonObject
        {
            ["model"] = cfg.AiModel,
            ["max_tokens"] = 500,
            ["system"] = AiSystem,
            ["messages"] = new JsonArray { new JsonObject { ["role"] = "user", ["content"] = request } },
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        req.Headers.Add("x-api-key", ApiKey());
        req.Headers.Add("anthropic-version", "2023-06-01");
        using var res = await http.SendAsync(req);
        var json = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode)
            throw new Exception($"({(int)res.StatusCode}) " + (JsonNode.Parse(json)?["error"]?["message"]?.ToString() ?? json));
        return JsonNode.Parse(json)?["content"]?.AsArray().FirstOrDefault(c => (string?)c?["type"] == "text")?["text"]?.ToString() ?? "";
    }

    // Runs the CLI headless from a scratch folder, prompt on stdin, no tools, and returns its answer.
    async Task<string> AskCli(string id, string request)
    {
        var exe = FindExe(AiClis.First(c => c.Id == id).Exe) ?? throw new Exception($"{id} is not installed.");
        var work = Path.Combine(Path.GetTempPath(), "wtbar-ai");
        Directory.CreateDirectory(work);
        var psi = new System.Diagnostics.ProcessStartInfo(exe)
        {
            WorkingDirectory = work, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        switch (id)
        {
            case "claude":
                foreach (var a in new[] { "-p", "--model", cfg.AiModel, "--tools", "", "--no-session-persistence", "--system-prompt", AiSystem }) psi.ArgumentList.Add(a);
                break;
            case "codex":
                foreach (var a in new[] { "exec", "--skip-git-repo-check", "-s", "read-only", "-" }) psi.ArgumentList.Add(a);
                break;
            case "gemini":
                foreach (var a in new[] { "-p", " ", "-o", "text" }) psi.ArgumentList.Add(a);
                break;
        }
        using var p = System.Diagnostics.Process.Start(psi)!;
        await p.StandardInput.WriteAsync(id == "claude" ? request : AiSystem + "\n\n" + request);
        p.StandardInput.Close();
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw new Exception($"{id} took longer than 2 minutes."); }
        var output = (await outTask).Trim();
        if (p.ExitCode != 0 || output.Length == 0)
        {
            var err = (await errTask).Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && !l.StartsWith("at ")) ?? "";
            throw new Exception($"{id} failed (exit {p.ExitCode}). {err}");
        }
        return output;
    }
}