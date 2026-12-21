# Auto VPN Connect
[![Release](https://img.shields.io/github/v/release/sergiye/AutoVPNConnect)](https://github.com/sergiye/AutoVPNConnect/releases/latest)
![Downloads](https://img.shields.io/github/downloads/sergiye/AutoVPNConnect/total?color=ff4f42)
![Last commit](https://img.shields.io/github/last-commit/sergiye/AutoVPNConnect?color=00AD00)

AutoVPNConnect - is free software that can auto reconnect your VPN if it was disconnected.

----

## Features

### What can it do?

 - Shows the state of the VPN connection (Connected / Disconnected / Busy) and connects or disconnects it with one button.
 - Reconnects automatically when the VPN is lost: the connection is restored when the network configuration changes (the `Restore lost connection` option). The option only permits restoring, ticking it does not dial; the app still connects at startup when it is ticked.
 - Keeps a manual disconnect: after `Disconnect` (`Force disconnect` in the tray menu) the VPN is not redialled until you connect again, even with `Restore lost connection` ticked. A VPN connected from outside the app (the network flyout, `rasphone`) ends the manual disconnect too.
 - Reconnects with the saved user/password (the Windows RAS API is used, `rasdial` as a fallback).
 - Reconnects without the saved user/password: the credentials stored in the Windows VPN connection are used for the dial only (they are not copied into the app settings), and if there are none, the standard VPN connection dialog (`rasphone`) is displayed.
 - Recovers from the Windows error 633 ("port already in use"): the leftovers of previous dials are hung up and the dial is repeated. As the last resort the Remote Access Connection Manager service (`RasMan`) is restarted (the UAC prompt appears, no more than once in 10 minutes). The restart drops every VPN and dial-up connection of the machine, so it can be switched off with the `Fix stuck VPN port` option (on by default); the hang-up of the leftovers and the repeated dial stay.
 - Retries a failed reconnect on its own: after 30 s, then after a delay doubling up to 10 min, until the VPN is up (with `Restore lost connection` ticked). Retries never open the `rasphone` dialog: without saved credentials they pause until the VPN connects or the settings are saved. A manual disconnect stops them.
 - Shows why the last connection attempt failed, in the window under the settings.
 - Writes the connection history to a log in the standard JSON Lines format, see below.
 - Detects a VPN that reads as connected but carries no traffic (`Check that the VPN carries traffic`): a host behind the VPN is pinged every 30 s, and after three misses the VPN is reconnected if `Restore lost connection` is ticked, otherwise you are notified once. If the host still does not answer after one reconnect, the app stops reconnecting for it and says so; the check acts again once the host answers.
 - Shows tray notifications (`Show notifications`) when the VPN is lost, restored (with the outage duration) or fails to reconnect. They belong to the tray icon, so they need `Run in background`.
 - Runs as a background application with a tray icon. The colour of the icon shows the state: green - connected, red - disconnected, yellow - busy.
 - Can start with Windows (`Start application with system`) and start hidden in the tray (`Run in background`, closing the window then only hides it).
 - Checks for updates and opens the project site from the app. A new version is only offered: nothing is installed without asking.
 - No installation required, just save the executable file anywhere on your computer and run it.

### How to use it

1. Connect to your VPN the usual way, then start the app and choose the connection in the `Connection` list (the list contains the VPN connections that are active now; if there are none, the app offers to open the Windows network connections).
2. Enter the user name and password if the VPN connection has no saved credentials, then press `Save`.
3. Switch on `Restore lost connection` to reconnect automatically, `Start application with system` and `Run in background` if the app should work unattended.
4. Optional: to detect a tunnel that is up but dead, tick `Check that the VPN carries traffic` and enter in `Ping host` a host that answers only through the VPN, such as an internal server. `Test` checks it, and warns if the host also answers with the VPN down.

The password is protected with Windows DPAPI: it is tied to your Windows user account, and a copy of the settings taken to another account or machine cannot decrypt it. A password saved by an earlier version, which used a key built into the app, is converted on the first read.

### Tray and system menu

 - Tray menu: Show/Hide, Connect/Force disconnect, Start with system, Restore lost connection, Connection log, Site, Check for updates, About, Exit. A double click on the tray icon shows or hides the window.
 - The system menu of the window (click on the icon of the title) has the extra items: Always on top, Site, Check for updates, About.
 - The window snaps to the edges of the screen.
 - Only one instance of the app can run at the same time.

### Connection log

Events are appended to `%LOCALAPPDATA%\AutoVPNConnect\connection.jsonl`, in [JSON Lines](https://jsonlines.org): one JSON object per line, readable by `jq`, PowerShell's `ConvertFrom-Json` or a log collector. `Connection log` in the tray menu opens it. The file rotates at 1 MB into `connection.1.jsonl`.

Every line has `time` (RFC 3339, local time with offset), `level` (`info`, `warning`, `error`) and `event`; other fields depend on the event:

```json
{"time":"2026-09-24T09:12:03.412+04:00","level":"warning","event":"connection_lost","connection":"Office VPN"}
{"time":"2026-09-24T09:12:34.020+04:00","level":"warning","event":"connect_failed","connection":"Office VPN","attempt":1,"error":"Error 800: ...","retryInSeconds":30}
{"time":"2026-09-24T09:13:05.871+04:00","level":"info","event":"connected","connection":"Office VPN","outageSeconds":62}
```

Events: `app_started`, `connected`, `disconnected` (manual or by the health check), `connection_lost`, `connect_failed`, `retries_suspended`, `health_check_failed`, `health_check_recovered`, `tunnel_unresponsive`, `health_check_inconclusive`.

```powershell
Get-Content $env:LOCALAPPDATA\AutoVPNConnect\connection.jsonl | ConvertFrom-Json |
  Where-Object event -eq connection_lost | Format-Table time, connection
```

### Requirements

 - Windows with .NET Framework 4.7.2 or newer.
 - A VPN connection that is created in Windows (PPP/RAS based: PPTP, L2TP, SSTP, IKEv2).

### UI example 

Main app window:

[<img src="https://github.com/sergiye/AutoVPNConnect/raw/master/preview.png" alt="Preview" width="300"/>](https://raw.githubusercontent.com/sergiye/AutoVPNConnect/master/preview.png)

Extended app system menu:

[<img src="https://github.com/sergiye/AutoVPNConnect/raw/master/sysMenu.png" alt="Preview" width="300"/>](https://raw.githubusercontent.com/sergiye/AutoVPNConnect/master/sysMenu.png)

System tray integration with menu:

[<img src="https://github.com/sergiye/AutoVPNConnect/raw/master/sysTray.png" alt="Preview" width="300"/>](https://raw.githubusercontent.com/sergiye/AutoVPNConnect/master/sysTray.png)

## Download

The published version can be obtained from [releases](https://github.com/sergiye/AutoVPNConnect/releases).

## How can I help improve it?
The AutoVPNConnect team welcomes feedback and contributions!<br/>
You can check if it works properly on your PC. If you notice any inaccuracies, please send us a pull request. 
If you have any suggestions or improvements, don't hesitate to create an issue.

Also, don't forget to star the repository to help other people find it.

## Donate!
Every [cup of coffee](https://patreon.com/SergiyE) you donate will help this app become better and let me know that this project is in demand.

## License

This program is free to use for **personal, home and other non-commercial purposes only**.

Any commercial use is not allowed without prior written permission from the author. This includes use inside a company or organization, bundling it with or into commercial products or services, and selling it or charging for access to it. For commercial licensing, please contact the author through [GitHub issues](https://github.com/sergiye/AutoVPNConnect/issues).

You may share unmodified copies of the program free of charge, as long as they are used under the same terms.

This program is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.
