# Guyanonymous' Sluice

Cap the download and upload speed of any one app on Windows, switch the cap on and off when you like, and see what each app is using. Nothing is changed inside the app being capped.

## What it does

- **Per-app caps.** A separate download and upload limit for each program, in KB/s, MB/s or Mbit/s.
- **Block.** One tick cuts an app off from the network completely; another gives it back.
- **On and off.** A tick box for each limit, and one button that switches every limit and block off.
- **Saved rules.** Limits are remembered. Add, change or remove them at any time, including for apps that are not running.
- **Live view.** Which apps are on the network, their speed right now, their open connections and who they are talking to.
- **Usage report.** Downloaded and uploaded totals per app for today, 7 days, 30 days or everything, with CSV export.
- **Lets go cleanly.** Caps exist only while Sluice is running. Exit it and nothing stays limited.
- **Out of the way.** The X button tucks it into the icon by the clock with your caps still on; **Exit** on that icon quits. It can also start with Windows, so your caps come back after a restart.

## What you need

- Windows 10 or 11, 64-bit. (Tested on Windows 11 only.)
- The [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).
- The [Windows Packet Filter](https://github.com/wiresock/ndisapi/releases/tag/v3.6.2) driver, version 3.6.2, by NT KERNEL. It is free for personal, non-commercial use and is not included with Sluice.

## Quick start

1. Install the driver (once). See [Installing the driver](docs/GUIDE.md#installing-the-driver).
2. Unzip the release anywhere and run `Sluice.exe`.
3. Click an app, type a download and/or upload limit, and press **Save limit**.

The full instructions are in the [guide](docs/GUIDE.md).

## Before you install

While the driver is installed, **any program on the PC can use it to watch or change network traffic, without administrator rights**. That comes from the driver, not from Sluice. If that is not acceptable on your PC, do not install it, and remove it when you no longer need it.

## Building from source

Needs the .NET 10 SDK. There are no packages to download.

```powershell
dotnet publish src\Sluice.csproj -c Release -o out
```

## Licence

[PolyForm Noncommercial 1.0.0](LICENSE.md). The driver is a separate product with its own terms.
