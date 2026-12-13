using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WTBar;

// Drop 2: launcher, structured workspaces, Terminal look switcher, quick select, settings.json patching.
partial class Bar
{
    // ---------- settings.json patching ----------

    static readonly JsonDocumentOptions ReadOpts = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    static readonly JsonSerializerOptions WriteOpts = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    static string BackupDir => Path.Combine(Path.GetDirectoryName(Settings.File_)!, "wt-backups");

    // Applies `change` to settings.json; backs the file up first. Returns true if anything was written.
    // Comments in settings.json are not preserved (the backup keeps them).
    static bool PatchWtSettings(Func<JsonObject, bool> change)
    {
        var path = WtSettingsPath;
        var root = JsonNode.Parse(File.ReadAllText(path), null, ReadOpts)!.AsObject();
        if (!change(root)) return false;
        Directory.CreateDirectory(BackupDir);
        File.Copy(path, Path.Combine(BackupDir, $"settings-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json"), true);
        foreach (var old in new DirectoryInfo(BackupDir).GetFiles("settings-*.json").OrderByDescending(f => f.Name).Skip(20)) old.Delete();
        File.WriteAllText(path, root.ToJsonString(WriteOpts));
        return true;
    }

    static void UndoWtSettings()
    {
        var last = Directory.Exists(BackupDir) ? new DirectoryInfo(BackupDir).GetFiles("settings-*.json").OrderByDescending(f => f.Name).FirstOrDefault() : null;
        if (last == null) return;
        File.Copy(last.FullName, WtSettingsPath, true);
        last.Delete();
    }

    static JsonObject Obj(JsonObject parent, string key)
    {
        if (parent[key] is JsonObject o) return o;
        var n = new JsonObject(); parent[key] = n; return n;
    }

    static JsonArray Arr(JsonObject parent, string key)
    {
        if (parent[key] is JsonArray a) return a;
        var n = new JsonArray(); parent[key] = n; return n;
    }

    // Adds a user action plus its key binding unless an action with that id already exists.
    static bool EnsureAction(JsonObject root, string id, JsonNode command, string keys)
    {
        var actions = Arr(root, "actions");
        if (actions.OfType<JsonObject>().Any(a => (string?)a["id"] == id)) return false;
        if (root["keybindings"] is JsonArray kb)
        {
            actions.Add(new JsonObject { ["command"] = command, ["id"] = id });
            kb.Add(new JsonObject { ["id"] = id, ["keys"] = keys });
        }
        else actions.Add(new JsonObject { ["command"] = command, ["id"] = id, ["keys"] = keys });
        return true;
    }

    static JsonObject Defaults(JsonObject root) => Obj(Obj(root, "profiles"), "defaults");

    static JsonObject? ReadWtSettingsNode()
    {
        try { return JsonNode.Parse(File.ReadAllText(WtSettingsPath), null, ReadOpts)!.AsObject(); } catch { return null; }
    }

    // ---------- global hotkeys ----------

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    const int HkLauncher = 0xB001, HkQuickSelect = 0xB002;
    readonly List<string> hotkeyErrors = new();

    void RegisterHotkeys(IntPtr h)
    {
        bool TryReg(int id, string keys)
        {
            if (!TryParseKeys(keys, out var mods, out var vk, out _)) return false;
            uint m = 0x4000;   // MOD_NOREPEAT
            foreach (var k in mods) m |= k switch { ALT => 1u, CTRL => 2u, SHIFT => 4u, _ => 8u };
            return RegisterHotKey(h, id, m, vk);
        }
        // The configured key first, then fallbacks; whatever sticks is saved so the tooltip and next start agree.
        string? Reg(int id, string wanted, params string[] fallbacks)
        {
            foreach (var k in fallbacks.Prepend(wanted)) if (TryReg(id, k)) return k;
            hotkeyErrors.Add($"{wanted} is taken by another app");
            return null;
        }
        cfg.LauncherHotkey = Reg(HkLauncher, cfg.LauncherHotkey, "ctrl+alt+shift+space", "ctrl+alt+l") ?? cfg.LauncherHotkey;
        cfg.QuickSelectHotkey = Reg(HkQuickSelect, cfg.QuickSelectHotkey, "ctrl+alt+shift+q") ?? cfg.QuickSelectHotkey;
        cfg.Save();
    }

    void OnHotkey(int id)
    {
        if (id == HkLauncher) OpenLauncher();
        else if (id == HkQuickSelect) QuickSelect();
    }

    // ---------- launcher ----------

    void OpenLauncher()
    {
        var map = new Dictionary<string, Action>();
        void Add(string label, Action a) { if (!map.ContainsKey(label)) map[label] = a; }
        void AddMenu(string cat, IEnumerable<MenuItem> items, string prefix = "")
        {
            foreach (var mi in items)
            {
                var header = mi.Header?.ToString() ?? "";
                if (mi.Items.Count > 0) { AddMenu(cat, mi.Items.OfType<MenuItem>().ToList(), prefix + header + " › "); continue; }
                if (header.StartsWith("Edit ") || header.StartsWith("No hosts") || header.StartsWith("Could not")) continue;
                var item = mi;
                Add($"{cat,-9} {prefix}{header}", () => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item)));
            }
        }

        foreach (var b in Groups.SelectMany(g => g)) Add($"{"Action",-9} {b.Tip}", () => Send(b));
        Add($"{"Action",-9} Zoom focused pane (toggle)", () => RunAction("togglePaneZoom", "Toggle pane zoom"));
        Add($"{"Action",-9} Broadcast typing to all panes (toggle)", () => RunAction("toggleBroadcastInput", "Toggle broadcast input to all panes"));
        Add($"{"Action",-9} Quick select", QuickSelect);
        Add($"{"Action",-9} Ask AI for a command", AskAi);
        Add($"{"Action",-9} Customize buttons", OpenCustomize);
        AddMenu("Profile", ProfileItems());
        AddMenu("Layout", LayoutAndWorkspaceItems());
        AddMenu("Snippet", SnippetItems());
        AddMenu("Host", HostItems());
        AddMenu("Look", TerminalLookItems());
        AddMenu("Tab", TabActionItems());
        AddMenu("AI", AiItems().Skip(1));
        AddMenu("Dock", DockItems());
        AddMenu("Bar", ThemeItems());
        foreach (var d in ZoxideDirs()) { var dir = d; Add($"{"Dir",-9} {dir}", () => Wt($"nt -d \"{dir.TrimEnd('\\')}\\\\\"")); }
        foreach (var h in HistoryEntries().Take(500)) { var cmd = h; Add($"{"History",-9} {cmd.Replace("\n", " ⏎ ")}", () => { if (EnsureWt()) Native.TypeText(cmd); }); }

        var hint = hotkeyErrors.Count > 0 ? "hotkey problem: " + string.Join("; ", hotkeyErrors) : "type to filter, Enter to run, Esc to close";
        Picker.Open(this, theme, "Launcher", map.Keys.ToList(), s => { try { map[s](); } catch { } }, center: true, hint: hint);
    }

    // ---------- structured workspaces ----------

    // config.json "workspaces": [{ "name": ..., "panes": [{ "split": "right|down", "move": "left|right|up|down",
    //   "size": 0.5, "profile": ..., "dir": ..., "title": ..., "color": ..., "command": ... }] }]
    static string WorkspaceArgs(JsonElement ws)
    {
        var parts = new List<string>();
        int i = 0;
        foreach (var p in ws.GetProperty("panes").EnumerateArray())
        {
            string S(string k) => p.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            var sb = new StringBuilder();
            if (i > 0 && S("move") != "") parts.Add($"mf {S("move")}");
            sb.Append(i == 0 ? "nt" : S("split") == "down" ? "sp -H" : "sp -V");
            if (i > 0 && p.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number)
                sb.Append($" -s {size.GetDouble().ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            if (S("profile") != "") sb.Append($" -p \"{S("profile")}\"");
            if (S("dir") != "") sb.Append($" -d \"{Environment.ExpandEnvironmentVariables(S("dir")).TrimEnd('\\')}\\\\\"");
            if (S("title") != "") sb.Append($" --title \"{S("title")}\" --suppressApplicationTitle");
            if (S("color") != "") sb.Append($" --tabColor \"{S("color")}\"");
            if (S("command") != "")   // encoded so quotes and semicolons survive wt's own parser
                sb.Append(" pwsh -NoExit -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(S("command"))));
            parts.Add(sb.ToString());
            i++;
        }
        return string.Join(" ; ", parts);
    }

    IEnumerable<MenuItem> LayoutAndWorkspaceItems()
    {
        var cfgJson = Config();
        var items = new List<MenuItem>();
        if (cfgJson.TryGetProperty("workspaces", out var wss))
            foreach (var ws in wss.EnumerateArray())
            {
                var args = WorkspaceArgs(ws);
                items.Add(Item("▣ " + ws.GetProperty("name").GetString(), () => Wt(args)));
            }
        foreach (var e in cfgJson.GetProperty("layouts").EnumerateArray())
        {
            var a = e.GetProperty("args").GetString()!;
            items.Add(Item(e.GetProperty("name").GetString()!, () => Wt(a)));
        }
        items.Add(Item("Edit config...", () => Process.Start(new ProcessStartInfo(ConfigFile) { UseShellExecute = true })));
        return items;
    }

    // ---------- Terminal look ----------

    static readonly string[] BuiltInSchemes =
        { "Campbell", "Campbell Powershell", "Vintage", "One Half Dark", "One Half Light", "Solarized Dark", "Solarized Light",
          "Tango Dark", "Tango Light", "Dark+", "CGA", "IBM 5153", "Dimidium", "Ottosson" };

    static string H(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    // A Terminal color scheme built from a bar theme: its background, text and accent over a neon ANSI palette.
    static JsonObject SchemeFor(Theme t) => new()
    {
        ["name"] = "WTBar " + t.Name,
        ["background"] = H(Color.FromRgb((byte)(t.Bg.R * 0.8), (byte)(t.Bg.G * 0.8), (byte)(t.Bg.B * 0.8))),
        ["foreground"] = H(t.Fg),
        ["cursorColor"] = H(t.Accent),
        ["selectionBackground"] = H(t.Accent),
        ["black"] = "#0C0C10", ["red"] = "#FF3B5C", ["green"] = "#3BFF8A", ["yellow"] = "#FFD23B",
        ["blue"] = "#3B8BFF", ["purple"] = "#C23BFF", ["cyan"] = "#3BE8FF", ["white"] = "#D0D0D8",
        ["brightBlack"] = "#5A5A6A", ["brightRed"] = "#FF6E86", ["brightGreen"] = "#7DFFB0", ["brightYellow"] = "#FFE27A",
        ["brightBlue"] = "#7AB0FF", ["brightPurple"] = "#DA7AFF", ["brightCyan"] = "#7AF2FF", ["brightWhite"] = "#FFFFFF",
    };

    static void SetScheme(string name, Theme? generated)
    {
        PatchWtSettings(root =>
        {
            if (generated != null)
            {
                var schemes = Arr(root, "schemes");
                var existing = schemes.OfType<JsonObject>().FirstOrDefault(s => (string?)s["name"] == name);
                if (existing != null) schemes.Remove(existing);
                schemes.Add(SchemeFor(generated));
            }
            Defaults(root)["colorScheme"] = name;
            return true;
        });
    }

    static void SetDefault(string key, JsonNode? value) => PatchWtSettings(root => { Defaults(root)[key] = value; return true; });

    IEnumerable<MenuItem> TerminalLookItems()
    {
        var root = ReadWtSettingsNode();
        var d = root?["profiles"]?["defaults"] as JsonObject;
        string cur = (string?)d?["colorScheme"] ?? "Campbell";
        var fg = new SolidColorBrush(theme.Fg);
        MenuItem Sub(string header) => new() { Header = header, Foreground = fg };

        var schemes = Sub("Color scheme");
        var match = Item($"Match the bar (WTBar {theme.Name})", () => SetScheme("WTBar " + theme.Name, theme));
        match.Foreground = fg; schemes.Items.Add(match);
        var neon = Sub("WTBar neon schemes");
        foreach (var t in Themes) { var tt = t; var i = Check("WTBar " + t.Name, cur == "WTBar " + t.Name, () => SetScheme("WTBar " + tt.Name, tt)); i.Foreground = fg; neon.Items.Add(i); }
        schemes.Items.Add(neon);
        var userSchemes = (root?["schemes"] as JsonArray)?.OfType<JsonObject>().Select(s => (string?)s["name"]).Where(n => n != null && !n.StartsWith("WTBar ")).Select(n => n!) ?? Enumerable.Empty<string>();
        foreach (var n in userSchemes.Concat(BuiltInSchemes).Distinct())
        {
            var name = n; var i = Check(name, cur == name, () => SetScheme(name, null)); i.Foreground = fg; schemes.Items.Add(i);
        }

        var opacity = Sub("Opacity");
        int curOp = d?["opacity"] is JsonValue ov && ov.TryGetValue(out int o) ? o : 100;
        foreach (var v in new[] { 100, 95, 90, 85, 80, 70, 60 })
        {
            var val = v; var i = Check($"{v}%", curOp == v, () => SetDefault("opacity", val)); i.Foreground = fg; opacity.Items.Add(i);
        }

        bool acrylic = d?["useAcrylic"] is JsonValue av && av.TryGetValue(out bool a) && a;
        var acr = Check("Acrylic blur (needs opacity under 100%)", acrylic, () => SetDefault("useAcrylic", !acrylic)); acr.Foreground = fg;

        var font = Sub("Font");
        string curFont = (string?)d?["font"]?["face"] ?? "Cascadia Mono";
        var installed = Fonts.SystemFontFamilies.Select(f => f.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in new[] { curFont, "CaskaydiaCove NF", "CaskaydiaCove Nerd Font", "Cascadia Mono", "Cascadia Code", "Consolas", "Lucida Console", "JetBrainsMono NF", "FiraCode NF" }
                     .Distinct().Where(f => f == curFont || installed.Contains(f)))
        {
            var face = f;
            var i = Check(face, face == curFont, () => PatchWtSettings(r => { Obj(Defaults(r), "font")["face"] = face; return true; }));
            i.Foreground = fg; font.Items.Add(i);
        }
        var size = Sub("Font size");
        double curSize = d?["font"]?["size"] is JsonValue sv && sv.TryGetValue(out double s) ? s : 12;
        foreach (var v in new[] { 9, 10, 11, 12, 13, 14, 16 })
        {
            var val = v; var i = Check($"{v} pt", Math.Abs(curSize - v) < 0.1, () => PatchWtSettings(r => { Obj(Defaults(r), "font")["size"] = val; return true; }));
            i.Foreground = fg; size.Items.Add(i);
        }

        bool retro = d?["experimental.retroTerminalEffect"] is JsonValue rv && rv.TryGetValue(out bool rr) && rr;
        var ret = Check("Retro CRT effect (scanlines + glow)", retro, () => SetDefault("experimental.retroTerminalEffect", !retro)); ret.Foreground = fg;

        var undo = Item("Undo last Terminal settings change", UndoWtSettings); undo.Foreground = fg;
        return new[] { schemes, opacity, acr, font, size, ret, undo };
    }

    // ---------- quick select ----------

    static readonly (string Kind, Regex Rx)[] Grabbers =
    {
        ("url",  new(@"\bhttps?://[^\s""'<>`\]\)]+", RegexOptions.IgnoreCase)),
        ("guid", new(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b")),
        ("ip",   new(@"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?::\d{1,5})?(?![\d.])")),
        ("path", new(@"\b[A-Za-z]:\\[^\s""'<>|*?]*")),
        ("path", new(@"(?<![\w/:.])(?:~|\.{1,2})?/(?:[\w.@-]+/)+[\w.@-]+")),
        ("hash", new(@"\b(?=[0-9a-f]*[a-f])(?=[0-9a-f]*\d)[0-9a-f]{7,40}\b")),
    };

    static List<(string Kind, string Value)> Grab(IEnumerable<string> lines)
    {
        var found = new List<(string, string)>();
        var seen = new HashSet<string>();
        foreach (var line in lines.Reverse())   // newest output first
        {
            var taken = new List<(int, int)>();
            foreach (var (kind, rx) in Grabbers)
                foreach (Match m in rx.Matches(line))
                {
                    if (taken.Any(t => m.Index < t.Item2 && m.Index + m.Length > t.Item1)) continue;   // inside a URL/path already grabbed
                    var v = m.Value.TrimEnd('.', ',', ';', ':', ')', ']', '}', '>', '\'', '"');
                    if (v.Length < 4) continue;
                    taken.Add((m.Index, m.Index + m.Length));
                    if (seen.Add(v)) found.Add((kind, v));
                }
        }
        return found;
    }

    const string ExportId = "User.WTBarExportBuffer", ExportKeys = "ctrl+alt+shift+f9";
    static string ExportPath => Path.Combine(Path.GetTempPath(), "wtbar-buffer.txt");

    async void QuickSelect()
    {
        if (!EnsureWt()) return;
        bool added = false;
        try { added = PatchWtSettings(r => EnsureAction(r, ExportId, new JsonObject { ["action"] = "exportBuffer", ["path"] = ExportPath }, ExportKeys)); } catch { }
        if (added) await Task.Delay(1500);   // let Terminal hot-reload the new binding
        try { File.Delete(ExportPath); } catch { }
        // The hotkey fires while its own modifiers are still down; wait for them to come up so the export chord is clean.
        for (int i = 0; i < 20 && new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C }.Any(k => (GetAsyncKeyState(k) & 0x8000) != 0); i++) await Task.Delay(50);
        if (!EnsureWt()) return;
        TryParseKeys(ExportKeys, out var mods, out var vk, out var ext);
        Native.Chord(mods, vk, ext);

        string text = "";
        for (int i = 0; i < 30 && text.Length == 0; i++)
        {
            await Task.Delay(100);
            try { if (File.Exists(ExportPath)) text = File.ReadAllText(ExportPath); } catch { }
        }
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var hits = Grab(lines.Skip(Math.Max(0, lines.Count - 1500)));
        if (hits.Count == 0) hits.Add(("", text.Length == 0 ? "(Terminal didn't export the buffer; try again)" : "(nothing grabbable in this pane)"));
        var labels = hits.ToDictionary(h => $"{h.Kind,-5} {h.Value}", h => h);
        Picker.Open(this, theme, "Quick select", labels.Keys.ToList(),
            s => { var (kind, v) = labels[s]; if (kind != "") try { Clipboard.SetText(v); } catch { } },
            alt: s =>
            {
                var (kind, v) = labels[s];
                if (kind == "") return;
                if (kind == "url") Process.Start(new ProcessStartInfo(v) { UseShellExecute = true });
                else if (kind == "path" && (Directory.Exists(v) || File.Exists(v))) Process.Start("explorer.exe", Directory.Exists(v) ? $"\"{v}\"" : $"/select,\"{v}\"");
                else if (EnsureWt()) Native.TypeText(v);
            },
            center: !IsVisible, hint: "Enter copies · Ctrl+Enter opens (URL/path) or types it · Esc closes");
    }
}
