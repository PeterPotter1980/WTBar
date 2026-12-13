using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace WTBar;

// Elevation on demand, start with Windows, and the folder list for automatic tab colors.
partial class Bar
{
    // ---------- run as admin only when Terminal does ----------

    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr token, int cls, out int info, int len, out int retLen);

    static readonly bool selfElevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    static bool elevationTried;

    // True when the process runs elevated, or when we may not even look at its token (it is above us).
    static bool ProcessElevated(uint pid)
    {
        var p = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
        if (p == IntPtr.Zero) return true;
        try
        {
            if (!OpenProcessToken(p, 0x0008, out var tok)) return true;   // TOKEN_QUERY
            try { return GetTokenInformation(tok, 20, out int elevated, 4, out _) && elevated != 0; }   // TokenElevation
            finally { CloseHandle(tok); }
        }
        finally { CloseHandle(p); }
    }

    static bool RelaunchElevated()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch { return false; }   // the user said no to the UAC prompt
    }

    // At startup: if Terminal ran as admin last time, go straight to admin.
    public static bool ElevateAtStartup(Settings s) => !selfElevated && s.RunAsAdmin && RelaunchElevated();

    // Called while Terminal is in front: an elevated Terminal can't be driven from a normal process.
    void CheckElevation(IntPtr wt)
    {
        if (selfElevated || elevationTried) return;
        GetWindowThreadProcessId(wt, out var pid);
        if (pid == 0 || !ProcessElevated(pid)) return;
        elevationTried = true;
        Dispatcher.BeginInvoke(() =>
        {
            cfg.RunAsAdmin = true; cfg.Save();
            if (RelaunchElevated()) Application.Current.Shutdown();
            else new Toast(this, "Terminal is running as administrator", "WTBar needs administrator rights too, or its buttons can't reach Terminal. Restart WTBar and accept the prompt.", true).Show();
        });
    }

    // ---------- start with Windows ----------

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    static bool StartsWithWindows()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue("WTBar") is string;
    }

    static void SetStartWithWindows(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue("WTBar", $"\"{Environment.ProcessPath}\"");
        else k.DeleteValue("WTBar", false);
    }

    // ---------- folders that get automatic tab colors ----------

    IEnumerable<MenuItem> FolderColorItems()
    {
        yield return Check("Color tabs by project folder", cfg.AutoTabColor, () => { cfg.AutoTabColor = !cfg.AutoTabColor; cfg.Save(); });
        foreach (var root in cfg.ColorRoots.ToList())
            yield return Item($"Stop coloring {root}", () => { cfg.ColorRoots.Remove(root); cfg.Save(); });
        yield return Item("Add a projects folder...", () =>
        {
            var d = new OpenFolderDialog { Title = "Each folder inside this one gets its own tab color" };
            if (d.ShowDialog() != true) return;
            if (!cfg.ColorRoots.Contains(d.FolderName, StringComparer.OrdinalIgnoreCase)) cfg.ColorRoots.Add(d.FolderName);
            cfg.AutoTabColor = true; cfg.Save();
        });
    }
}
