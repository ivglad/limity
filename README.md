# Limity

[Русская версия](README.ru.md)

Limity shows OmniRoute account quotas in the Windows taskbar. The taskbar strip shows remaining percentages. Click it to open a panel with each account's balance, reset time, reset credits and status. The app works with any providers and accounts that OmniRoute returns with quotas.

[![Limity overview](docs/screenshots/overview.png)](docs/screenshots/overview.png)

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

The taskbar strip shows remaining quota for every visible account. Click it to open the panel, right-click it or use the tray icon for the menu. Settings let you hide accounts, show or hide the tray icon, change the refresh interval, quota colors, notifications, interface font and text size (90–110%), and manage OmniRoute routing: account selection strategy, priority and connection state. Changing routing requires an admin-scoped token; a read token allows viewing quotas only.

In the quota panel and settings, **Fast mode** under Codex sets OmniRoute’s global Priority tier for supported models. Turning it off restores per-account defaults. An explicit tier in the request takes precedence.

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
