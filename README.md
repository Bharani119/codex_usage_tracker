# Codex Usage Tray

A small Windows tray app for the quota windows on your Codex account. The tray badge shows the percentage used, and the flyout shows when each limit resets.

<p align="center">
  <img src="assets/Screenshot.png" alt="Codex Usage Tray showing usage and reset times">
</p>

## Setup

1. Install the [Codex CLI for Windows](https://learn.chatgpt.com/docs/codex/cli) and make sure you can run the native Windows CLI from PowerShell.
2. Run `codex login` and sign in with ChatGPT. The tray uses the CLI's existing sign-in for account quotas.
3. Build from PowerShell in this directory.

   ~~~powershell
   powershell -ExecutionPolicy Bypass -File build.ps1
   ~~~

4. Run `bin\CodexUsageTray.exe`. If the badge starts in the tray overflow, drag it onto the taskbar.

The build uses the C# compiler and .NET Framework included with Windows 10 and 11. The tray app uses WinForms and has no NuGet dependencies.

The app looks for `codex.exe` on `PATH` and also supports standard global npm installs of the Codex CLI. For a CLI installed elsewhere, set `CODEX_USAGE_TRAY_EXE` to its full executable path before starting the tray. The child process inherits `CODEX_HOME` if you use a separate Codex profile.

## Use

- **Badge** shows the percentage used in the shortest available quota window by default. It turns red at 90%.
- **Hover** shows the available windows and their reset times.
- **Left-click** opens the flyout with usage, reset times, countdowns, and the time elapsed in the first window when Codex supplies its duration and reset time.
- **Right-click** to choose a badge metric, refresh manually, change the refresh interval, or exit. The default refresh interval is three minutes. Countdowns update every minute.

The flyout keeps the last successful response visible if a refresh fails. When a reported reset time passes, that window shows **Awaiting refresh** until Codex reports the new usage.

## Data source

The app starts `codex app-server` in the background and reads the main Codex quota with the [documented account rate-limits request](https://learn.chatgpt.com/docs/app-server). The tray app does not open credential or conversation files. Codex handles authentication and the network request.

## Icon

To regenerate `assets/app.ico` after changing `tools/make-icon.ps1`, run the build with `-RegenerateIcon`.
