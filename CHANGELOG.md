# Changelog

## 0.2.6 (2026-12-14)

- Starting WTBar while a copy is already running now brings the existing toolbar into view for a few seconds instead of showing a message box.
- WTBar has an icon.

## 0.2.5 (2026-12-13)

- The toolbar now lines up with Terminal on a second monitor that uses a different display scale (for example 100% next to a 125% laptop screen).

## 0.2.4 (2026-12-13)

- Only one copy of WTBar runs at a time; starting a second one says it's already running instead of drawing a second toolbar.

## 0.2.3 (2026-12-13)

- Clicking the toolbar no longer undocks it; it only floats if you actually drag it somewhere.
- Drop a floating toolbar on Terminal's top edge to dock it again.

## 0.2.2 (2026-12-13)

- When Terminal goes fullscreen, a docked toolbar now stays on screen, just inside the top (or side) edge, so you can always switch back.
- Fullscreen is detected on the monitor Terminal is on, not only the primary one.

## 0.2.1 (2026-12-13)

- Menus and submenus use the toolbar theme: dark background, one checkmark column, an arrow on items that open a submenu.
- Clicking outside an open menu now closes it.

## 0.2.0 (2026-12-13)

- Reorder buttons: drag them (or use the arrows) in **Customize buttons**. **Default order** puts them back.
- Update check: a toast tells you when a newer release is out, at most once a day. Turn it off, or check by hand, in the Dock menu.
- New download, `WTBar-standalone.exe`, with .NET bundled, for machines without the .NET 10 Desktop Runtime.
- Release notes on GitHub now come from this changelog.

## 0.1.0 (2026-12-12)

First public release.

- Toolbar that snaps outside the Terminal window (top by default, or left, right or floating) and fits a maximized Terminal on whichever monitor it is on.
- Single-row layout with a » overflow; status and exit stay visible.
- Customize buttons: hide or show any button at any time.
- Buttons for tabs, splits, pane focus, font size, find, palette, fullscreen, copy and paste.
- Pane zoom, broadcast typing, per-pane close buttons.
- SSH hosts with red tabs for production, PowerShell history search, jump to frequent folders.
- Launcher (Ctrl+Alt+Space) that searches every action and menu.
- Workspaces, layouts and snippets with placeholders.
- Terminal look switcher (schemes, opacity, acrylic, font, retro effect) with backup and undo.
- Quick select for URLs, IPs, paths, hashes and GUIDs.
- Shell bridge: last command status, toasts for long commands that jump back to their tab, automatic tab colors per project folder.
- Tab sidebar and markdown runbooks with runnable code blocks.
- Tab actions: rename, color, opacity, reopen tabs on launch.
- CPU and RAM graph.
- AI command helper using an Anthropic API key, Claude Code, Codex CLI or Gemini CLI.
- Runs as administrator only when Terminal does. Optional start with Windows.
