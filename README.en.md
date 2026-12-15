# Limity

[Русская версия](README.md)

Limity shows OmniRoute account quotas in the Windows taskbar. The taskbar strip shows remaining percentages. Click it to open a panel with each account's balance, reset time, reset credits and status. The app works with any providers and accounts that OmniRoute returns with quotas.

Screenshots use demo data.

<p>
  <img src="docs/screenshots/flyout.png" width="360" alt="Limity main panel">
  <img src="docs/screenshots/routing.png" width="520" alt="Account routing strategy menu">
</p>
<p>
  <img src="docs/screenshots/strip.png" width="360" alt="Taskbar quota strip">
  <img src="docs/screenshots/menu.png" width="230" alt="Tray menu">
</p>
<p>
  <img src="docs/screenshots/settings.png" width="460" alt="Connection and account settings">
  <img src="docs/screenshots/settings-options.png" width="460" alt="Colors, refresh, notifications and startup settings">
</p>

## Requirements

- Windows 10 or 11, 64-bit.
- An OmniRoute server reachable from the PC and an access token.
- .NET 9 Desktop Runtime on the target machine.

## Setup

1. Run `Limity.exe`.
2. Open settings from the taskbar strip context menu or the tray icon.
3. Enter the OmniRoute server URL and access token. The default URL is `http://localhost:20128`. Change it if OmniRoute runs on another machine.
4. Click Test connection. Use the RU and EN buttons at the top of settings to switch the interface language.

The token is stored in Windows Credential Manager. Settings, cached quotas and logs live in `%LOCALAPPDATA%\Limity`.

## Usage

The taskbar strip shows remaining quota for every visible account. Click it to open the panel, right-click it or use the tray icon for the menu. Settings let you hide accounts, change the refresh interval, quota colors and notifications, and manage OmniRoute routing: account selection strategy, priority and connection state. Changing routing requires an admin-scoped token; a read token allows viewing quotas only.

If the server is temporarily unavailable, the app shows the last cached values.

## Build from source

Requires .NET SDK 9. Build for Windows x64:

```bash
dotnet publish -c Release -r win-x64 -o publish
```

The ready `Limity.exe` appears in the `publish` folder. `EnableWindowsTargeting` allows building from non-Windows systems.

## Removal

Exit from the tray menu, remove the app folder and the `%LOCALAPPDATA%\Limity` folder. Delete the `Limity.Token` Credential Manager entry and the autostart entry manually if present.

## License

Apache License 2.0. See `LICENSE`.
