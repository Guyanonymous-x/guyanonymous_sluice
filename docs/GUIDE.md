# Sluice guide

## Installing the driver

Sluice needs the Windows Packet Filter driver. Download `Windows.Packet.Filter.3.6.2.1.x64.msi` from its [official release page](https://github.com/wiresock/ndisapi/releases/tag/v3.6.2), then pick one way. The network drops for a few seconds either way.

**Driver only (recommended).** Open PowerShell as administrator in the Sluice folder and run:

```powershell
.\tools\Install-Driver.ps1 -Msi "$HOME\Downloads\Windows.Packet.Filter.3.6.2.1.x64.msi"
```

This checks the file, then adds only the driver, which is signed by Microsoft. If PowerShell will not run the script, unblock the downloaded files and allow local scripts for that window only, then run it again:

```powershell
Unblock-File .\tools\*.ps1; Set-ExecutionPolicy -Scope Process RemoteSigned
```

**The official installer.** Double-click the MSI. It installs the same driver, and also adds the developer's code-signing certificate to Windows' Trusted Publishers list, which Sluice does not need.

## Setting a limit

1. Start `Sluice.exe`. It does not need administrator rights. Apps appear as they use the network. (If Windows says .NET is missing, install the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).)
2. Click the app. To limit one that is not listed, press **Add an app...** and pick its program file.
3. Type the download and upload limits and choose the unit. `0` means no limit in that direction.
4. Press **Save limit**.

A capped app's row turns blue, and its speed settles at about the limit within a couple of seconds. **Cap** only switches a saved limit on and off.

## Blocking an app

Tick **Block** on its row. All its network access stops at once, both ways, including downloads already under way. Its row turns red and its speeds read **blocked**. Untick to give the network back.

- A block lasts only while Sluice is running, like a limit. For a block that stays without Sluice, use Windows Firewall.
- `ping` still works, because Windows does not say which program a ping belongs to.
- A blocked app can still look up names, since Windows' own service does that for it, but it cannot connect.
- Helper programs with a different file name are separate apps: block them too. Apps that do their networking in the shared Edge WebView2 component are covered.

| To do this | Do this |
|---|---|
| Pause one limit | Untick **Cap** on its row |
| Switch every limit and block off | Press **Rules are ON** |
| Change a limit | Click the app, change the numbers, **Save limit** |
| Forget a limit | Click the app, **Remove limit** |
| Keep it running out of the way | Press **X** or minimise: Sluice moves to the icon by the clock, caps still on |
| Bring the window back | Double-click that icon, or start Sluice again |
| Have caps back after a restart | Tick **Start with Windows**: Sluice then starts by the clock when you sign in. Started by you, it opens its window |
| Stop completely | Right-click the icon by the clock and choose **Exit**. All limits and blocks are lifted |

Windows often puts new icons under the **^** arrow beside the clock. Drag Sluice's icon out onto the taskbar to keep it in view. From a script, `Sluice.exe --exit` quits it the same way.

A limit belongs to a program file, so every process of that program shares it. If an app updates itself into a new folder, its limit follows it by file name.

## Usage report

The **Usage report** tab totals what each app downloaded and uploaded, for today, the last 7 or 30 days, or everything kept (about 13 months). **Export CSV** saves it for a spreadsheet. Only traffic that passed while Sluice was running is counted.

## Where your settings are

`settings.json` (your limits) and `usage.json` (the totals) are beside `Sluice.exe`. If that folder cannot be written to, they are in `%LOCALAPPDATA%\Guyanonymous\Sluice`. Delete them to start over.

## Removing everything

1. Untick **Start with Windows** if you ticked it, choose **Exit** from the icon by the clock, and delete Sluice's folder.
2. To remove the driver, run PowerShell as administrator and use `.\tools\Uninstall-Driver.ps1`. If you used the official installer, remove **Windows Packet Filter** in Settings > Apps instead.

## Checking that nothing is being held

```powershell
.\Sluice.exe --check check.txt
```

`check.txt` lists each adapter. `mode Off` means the driver is not touching its traffic. `Listen` means Sluice is only watching copies, and `Tunnel` means a limit or block is switched on.

## Good to know

- Limits count whole packets, so the file data itself arrives a few percent slower than the limit.
- Acknowledgements are never held back and do not count against a limit (TCP ones with no data, and very small UDP datagrams). Otherwise a low upload limit would choke your downloads. So an app that is downloading fast can show more upload than its limit; the window shows that part as **(+... acks)**.
- Traffic between programs on the same PC (`localhost`) is not seen or capped.
- Only Ethernet and Wi-Fi adapters are handled. VPN setups have not been tested.
- A connection that opens and closes in an instant can be listed as **(unidentified)**.
- Windows services share `svchost.exe`, so they share one row and one limit.
- While a limit or block is switched on, all network traffic passes through Sluice to be sorted. If Sluice crashes, the driver lets the traffic flow again by itself.
- Some anti-cheat systems dislike network filter drivers.
