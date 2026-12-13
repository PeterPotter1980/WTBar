# WTBar

A toolbar for [Windows Terminal](https://github.com/microsoft/terminal) that sits just outside the Terminal window and gives you one-click buttons for splits, panes, tabs, fonts, SSH hosts, history, workspaces, snippets, runbooks, an AI command helper and more. Every button can be hidden or shown at any time.

Most buttons are shortcuts to features Windows Terminal already has. WTBar makes them one click instead of a key combo you have to remember, and adds extras like SSH hosts, workspaces, runbooks and an AI helper. `WTBar.exe` is about 400 KB because it uses the .NET runtime already on your PC; `WTBar-standalone.exe` bundles .NET and is about 62 MB. Either way it uses no CPU while you're not clicking it.

![WTBar docked on top of Windows Terminal](docs/hero.png)

## Install

1. Download from the [latest release](../../releases/latest):
   - `WTBar.exe` (under 1 MB) if you have the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64), or
   - `WTBar-standalone.exe` (about 60 MB) if you don't want to install anything else.
2. Run it. It is a single file; put it anywhere.
3. Optional: **Dock → Start with Windows**.

The exe is not code-signed yet, so Windows SmartScreen may say it "protected your PC" the first time. Click **More info → Run anyway**.

## Requirements

- Windows 10 or 11 with Windows Terminal (Store or MSI version)
- [.NET 10 SDK](https://dotnet.microsoft.com/download) to build from source
- Optional: PowerShell 7 (for the shell bridge), [zoxide](https://github.com/ajeetdsouza/zoxide) (for Jump), an Anthropic API key or a signed-in AI CLI (for the AI helper)

## Build from source

```powershell
git clone https://github.com/PeterPotter1980/WTBar.git
cd WTBar
dotnet build -c Release
.\bin\Release\net10.0-windows\WTBar.exe
```

WTBar runs as a normal program. It sends keystrokes to Terminal and reads its panes through UI Automation, and Windows only allows that between programs at the same level, so if it finds a Terminal running as administrator it restarts itself as administrator (one UAC prompt) and remembers to start that way from then on.

By default the toolbar snaps to the top of the Terminal window, outside it, and is as wide as the window. It follows the window when you move, resize, maximize or snap it (Win+arrow keys or snap layouts). If there's no room above Terminal, for example when it's maximized or snapped, WTBar shrinks the window just enough to fit the toolbar above it, on whichever monitor Terminal is on. When Terminal goes fullscreen (F11), the toolbar sits just inside its top edge so you can always switch back.

Use **Dock** to snap it to the left or right side instead. To give it a custom spot, drag it by the ⋮ grip or any empty space: it floats there and remembers the position. A plain click never undocks it. To dock it again, drop it on Terminal's top edge or choose **Dock → Snap to top of Terminal**.

The toolbar shows itself whenever a Terminal window is in front and hides otherwise (use **Pin** to keep it visible).

## The buttons

![Numbered toolbar](docs/bar-numbered.png)

The picture shows every button on two rows (**Dock → Single row** off).

| # | Button | What it does |
|---|--------|--------------|
| ⋮ | Grip | Drag the toolbar anywhere. Right-click any empty spot to open **Customize buttons**. |
| 1 | New tab | Opens a new tab (Ctrl+Shift+T). |
| 2 | Duplicate tab | Duplicates the current tab (Ctrl+Shift+D). |
| 3 | Split right | Splits the focused pane side by side (Alt+Shift+Plus). |
| 4 | Split down | Splits the focused pane top and bottom (Alt+Shift+Minus). |
| 5 | Close pane | Closes the focused pane (Ctrl+Shift+W). |
| 6–9 | Focus pane | Moves focus to the pane on the left, above, below or right (Alt+Arrow). |
| 10 | Smaller font | Ctrl+Minus. |
| 11 | Bigger font | Ctrl+Equals. |
| 12 | Scroll to bottom | Jumps to the end of the output (Ctrl+Shift+End). |
| 13 | Find | Opens Terminal's search box (Ctrl+Shift+F). |
| 14 | Command palette | Ctrl+Shift+P. |
| 15 | Fullscreen | F11. |
| 16 | Settings | Opens Terminal settings (Ctrl+Comma). |
| 17 | Copy | Ctrl+Shift+C. |
| 18 | Paste | Ctrl+Shift+V. |
| 19 | Zoom pane | Makes the focused pane fill the tab so you can read all of its output. Click again to restore. |
| 20 | Broadcast | Types into every pane of the tab at once. Click again to stop. |
| 21 | SSH hosts | Lists hosts from `~/.ssh/config` and from `hosts` in `config.json`. Hosts with "prod" in the name open in a red tab titled `PROD ⚠`. |
| 22 | History | Searches your PowerShell history and types the chosen command without running it. |
| 23 | Jump | Opens a new tab in a frequent folder. Short names such as "downloads" or "documents" work, and so does anything zoxide knows. |
| 24 | AI helper | Describe what you want ("find files over 1GB changed this week") and it types one PowerShell command at the prompt. It never presses Enter. Right-click for AI settings (see below). |
| 25 | Launcher | One search box for every action, menu item, snippet, host, workspace and history entry. Hotkey Ctrl+Alt+Space; if another app already uses it, Ctrl+Alt+Shift+Space or Ctrl+Alt+L. |
| 26 | Quick select | Finds URLs, IPs, paths, hashes and GUIDs in the focused pane; pick one to copy it. Hotkey Ctrl+Alt+Q. |
| 27 | Terminal look | Color scheme (including WTBar neon schemes), opacity, acrylic, font, font size and the retro CRT effect. Every change backs up your Terminal settings first and can be undone from the same menu. |
| 28 | Tab sidebar | A panel beside the window that lists every tab. Click one to jump to it. |
| 29 | Runbooks | Markdown files from `%APPDATA%\WTBar\runbooks` shown in the side panel. Code blocks get **Run** and **Type** buttons. |
| 30 | Tab | Rename the tab, set a tab color, change opacity in 10% steps, choose project folders for automatic tab colors, and turn "reopen my tabs and panes when Terminal starts" on or off. |
| 31 | Profiles | Opens any of your Terminal profiles in a new tab. |
| 32 | Layouts & workspaces | Opens a saved pane layout or workspace (see `config.json` below). |
| 33 | Snippets | Types a saved command. `{{name}}` or `{{name:default}}` placeholders are asked for first. |
| 34 | Dock | Float, or snap to the top, left or right outside edge of the Terminal window. Also: Customize buttons, Start with Windows, update check, CPU/RAM graph on or off, single-row mode. |
| 35 | Color theme | Ten toolbar themes. |
| 36 | Pane close X | Shows a small X on every pane so you can close panes with the mouse. |
| 37 | Pin | Keeps the toolbar visible when Terminal is not in front. |
| — | CPU / RAM | A live 40-second graph. Turn it off from the Dock menu. |
| 38 | Status | With the shell bridge installed, shows the last command's result and duration. Click for the folder actions, the toast threshold and installing or removing the bridge. |
| 39 | Exit | Closes WTBar. |

The toolbar stays on one row: buttons that don't fit move behind a **»** button, while the status and exit buttons always stay visible. Untick **Dock → Single row** to let it wrap onto more rows instead.

## Customize the toolbar

Right-click an empty spot on the toolbar (or use **Dock → Customize buttons...**). Untick the buttons you don't want, and drag the ⠿ handle (or use ▲ ▼) to put them in your own order. Changes apply immediately and are remembered. **Show all** and **Default order** undo them.

![Customize buttons](docs/customize.png)

## AI command helper

Right-click the AI button to choose where answers come from:

![AI settings](docs/menu-ai.png)

| Provider | What you need |
|----------|---------------|
| **Anthropic API key** | Use **Set Anthropic API key...** and paste a key from [console.anthropic.com](https://console.anthropic.com). It is stored encrypted for your Windows account (DPAPI) in `%APPDATA%\WTBar\anthropic.key`. The `ANTHROPIC_API_KEY` environment variable also works. |
| **Claude Code** | Install [Claude Code](https://docs.claude.com/en/docs/claude-code) and sign in with your Claude Pro or Max plan. WTBar runs it headless with no tools. |
| **Codex CLI** | Install the [Codex CLI](https://github.com/openai/codex) and sign in with ChatGPT. WTBar runs it in read-only mode. |
| **Gemini CLI** | Install the [Gemini CLI](https://github.com/google-gemini/gemini-cli) and sign in or set `GEMINI_API_KEY`. |

**Auto** uses the first one that is set up, in that order. The model for the API and for Claude Code is `AiModel` in `settings.json` (default `claude-sonnet-5-5`). The CLIs run in a scratch folder under `%TEMP%`, never in your project.

## Toasts and the shell bridge

Click the status button (38) and choose **Install shell bridge**. This adds one line to your PowerShell profile that reports each command's exit code, duration and folder to WTBar over a local named pipe. With it:

- The status button shows the last result (`✓ 1.2s`, `✗ exit 1`).
- A toast appears when a command that took longer than 10 seconds finishes and you are in another app or another tab. Click the toast to jump back to the tab that ran it.
- Tabs can get an automatic color per project. Under **Tab → Folder tab colors**, add a projects folder (for example `C:\Projects`); every folder inside it then gets its own tab color whenever you `cd` into it.

![Toast](docs/toast.png)

## Menus

Menus follow the toolbar's color theme. A ✓ marks the current choice, and › marks an item that opens a submenu.

| Terminal look | Tab | Layouts & workspaces | Dock |
|---|---|---|---|
| ![](docs/menu-look.png) | ![](docs/menu-tab.png) | ![](docs/menu-layouts.png) | ![](docs/menu-dock.png) |

The launcher searches all of them at once:

![Launcher](docs/launcher.png)

## Pane close buttons and the tab sidebar

![Panes with close buttons](docs/panes.png)

![Tab sidebar](docs/sidepanel.png)

## Configuration files

All in `%APPDATA%\WTBar`:

| File | Contents |
|------|----------|
| `settings.json` | Toolbar state: theme, dock, size, hidden buttons (`Hidden`), button order (`Order`), update check (`CheckUpdates`), hotkeys, toast threshold (`ToastSeconds`), project folders for tab colors (`ColorRoots`), AI provider and model. |
| `config.json` | Your layouts, workspaces, snippets and SSH hosts. Created with examples on first run. |
| `runbooks\*.md` | Runbooks for the side panel. |
| `wt-backups\` | A copy of Terminal's `settings.json` from before each change WTBar made. |
| `error.log` | Unexpected errors. |

Example `config.json`:

```json
{
  "layouts": [
    { "name": "Side by side", "args": "nt ; sp -V" }
  ],
  "workspaces": [
    {
      "name": "Project",
      "panes": [
        { "dir": "C:\\Projects\\app", "title": "editor" },
        { "split": "right", "size": 0.4, "dir": "C:\\Projects\\app", "title": "git", "command": "git status" },
        { "split": "down", "title": "monitor", "color": "#0037DA", "command": "btop" }
      ]
    }
  ],
  "snippets": [
    { "name": "git log (graph)", "text": "git log --oneline --graph --decorate -20" },
    { "name": "Ping host", "text": "Test-Connection {{host:8.8.8.8}} -Count {{count:4}}" }
  ],
  "hosts": [
    { "name": "web-prod", "target": "admin@10.0.0.5", "folder": "Servers" },
    { "name": "build box", "target": "me@build.local", "color": "#16C60C" }
  ]
}
```

Layout `args` are passed to `wt -w 0` as they are; see the [wt command line docs](https://learn.microsoft.com/windows/terminal/command-line-arguments).

## Changes to Windows Terminal settings

Some features add actions and key bindings to Terminal's `settings.json` the first time you use them: tab rename, tab color and opacity use Ctrl+Alt+Shift+F1 to F12, and Terminal look changes schemes, fonts and opacity. WTBar backs up the file before every change, and **Terminal look → Undo last Terminal settings change** puts the previous version back.

## Known limitations

- The exe is not code-signed, so SmartScreen warns on first run.
- Tested on Windows 11 with a 125% laptop screen and a 100% second monitor. On a monitor whose scale differs from the main one, Windows stretches the toolbar, so it can look slightly soft there. Windows 10 should work but has not been tested yet.
- The shell bridge, history search and snippets with placeholders assume PowerShell 7. Other shells get every other feature.
- Buttons work by sending Terminal's default key bindings. If you have rebound one of them (for example Ctrl+Shift+T), that button sends the old keys.

## License

[MIT](LICENSE)