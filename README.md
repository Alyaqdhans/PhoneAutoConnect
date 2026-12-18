<p align="center"><img src="docs/icon.png" width="64" alt="PhoneAutoConnect icon"></p>

<h1 align="center">PhoneAutoConnect</h1>

<p align="center">Play your phone's audio through your Windows PC over Bluetooth, and have it reconnect by itself.</p>

<p align="center"><a href="https://github.com/Alyaqdhans/PhoneAutoConnect/actions/workflows/build.yml"><img src="https://github.com/Alyaqdhans/PhoneAutoConnect/actions/workflows/build.yml/badge.svg" alt="Build status"></a></p>

---

Windows 10 and 11 can act as a Bluetooth speaker for your phone, but they don't turn this on or give you any way to do it. PhoneAutoConnect is a small tray app that turns it on for every phone paired with your PC, so you can play music, videos or games on your phone and hear them through the PC's speakers or headphones. It also connects your phone automatically, so you don't have to reconnect from the phone every time.

## Features

- **Use your PC as a Bluetooth speaker** for any phone paired with it, including several phones at once.
- **Connect from the phone:** tap your PC in the phone's Bluetooth list and it connects.
- **Auto-connect (per phone):**
  - when the phone turns Bluetooth on (on phones that announce themselves, such as Samsung Galaxy phones)
  - when the app starts and when the PC wakes from sleep
  - optionally, when the phone comes back in range ("Reconnect when in range")
- **Disconnects stick:** if you disconnect, from the phone or from the menu, the app doesn't reconnect behind your back.
- **Tray icon** shows the status: <img src="docs/icon.png" width="16"> a phone is connected, <img src="docs/icon-off.png" width="16"> none is.
- **Native menu** that follows the Windows dark or light mode.
- **Start with Windows** checkbox in the menu.
- **One small exe:** no installer, no files written. Settings are kept in the registry.

## Requirements

- Windows 10 version 2004 or later, or Windows 11 (tested on Windows 10 22H2)
- A PC with Bluetooth
- A phone paired with the PC (Settings → Bluetooth & other devices → Add Bluetooth or other device)

## Download and run

1. Download `PhoneAutoConnect.exe` from the [latest release](../../releases/latest).
2. Put it wherever you like, for example in `Documents`, and run it.
3. Windows may show "Windows protected your PC", because the exe isn't code-signed. Click **More info → Run anyway**.

Some antivirus apps are suspicious of new apps that aren't code-signed and may flag the exe by mistake. The full source is here, and you can [build it yourself](#build-from-source).

A gray or green phone icon appears in the notification area. It may be hidden behind the **^** arrow; drag it onto the taskbar to keep it visible.

## Using it

Right-click the tray icon:

<img src="docs/menu.png" width="249" alt="The tray menu in dark mode: a connected phone, Reconnect when in range, Start with Windows (ticked), Bluetooth settings and Exit, above the green tray icon">

- **Phones:** every paired phone is listed. A check mark means it's connected. Its submenu has **Connect** / **Disconnect** and **Auto-connect**.
- **Reconnect when in range:** checks every 15 seconds for phones with auto-connect that aren't connected, so your phone reconnects when you come back into the room. It's off by default because it keeps the PC's Bluetooth looking for the phone while it's away.
- **Start with Windows:** runs the app when you sign in. Unticking it disables the startup entry the same way Task Manager does, so it shows there as Disabled. **Exit** removes the entry completely until you open the app again, so deleting the exe leaves nothing behind. If you move the exe, the app updates its startup entry the next time it starts.
- **Double-click the icon:** connects your auto-connect phones now.

### When does it connect by itself?

| What happens | Connects? |
|---|---|
| You turn the phone's Bluetooth on near the PC | Yes, within a few seconds (phones that announce themselves, e.g. Samsung) |
| The app starts, or the PC wakes from sleep | Yes |
| You walk away and come back with Bluetooth on | Only with **Reconnect when in range** |
| You disconnect from the phone or from the menu | No, until you connect again or turn the phone's Bluetooth off and on |

## Good to know

- **Use only one app for this.** Bluetooth Tweaker's "Allow this device to connect", AudioPlaybackConnector and similar apps do the same thing. Running two of them for the same phone makes them fight over the connection.
- **Disconnect stops the audio only.** The phone may still show the PC as connected if the calls (hands-free) profile is connected too.
- **Volume:** use the phone's volume buttons and the PC's volume together.

## Uninstall

1. Right-click the icon and click **Exit**. This also takes it out of startup.
2. Delete `PhoneAutoConnect.exe`.
3. Optional: delete its settings, `HKEY_CURRENT_USER\Software\PhoneAutoConnect`, in the Registry Editor.

## How it works

- **Receiving audio:** Windows 10 version 2004 added the [AudioPlaybackConnection](https://learn.microsoft.com/uwp/api/windows.media.audio.audioplaybackconnection) API. It lets a PC receive Bluetooth audio (the A2DP sink role) from a device an app has enabled. PhoneAutoConnect enables every paired phone, which lets the phone connect, and opens the connection itself to auto-connect.
- **Noticing a phone turning Bluetooth on:** it listens passively for Bluetooth Low Energy broadcasts, which costs almost nothing. Samsung phones broadcast for about 12 seconds right after Bluetooth turns on. They also broadcast right after being disconnected from the phone, which the app recognizes so it doesn't reconnect.
- **Quirk handling:** some phones drop the first connection a few seconds after their Bluetooth comes on. When that happens to a connection the app just made, it retries.

## Build from source

You only need Windows: the C# compiler that comes with the .NET Framework is enough, with no SDK or Visual Studio.

```
build.cmd
```

This builds `PhoneAutoConnect.exe` from `PhoneAutoConnect.cs`. To change the icons, edit and run `make-icons.ps1`, then build again.

From version 2.1.2 on, the exe in each release is built on GitHub's servers from this source by [GitHub Actions](.github/workflows/build.yml), with a signed record of where it came from. To check that a downloaded exe is exactly that build, use the [GitHub CLI](https://cli.github.com/):

```
gh attestation verify PhoneAutoConnect.exe --repo Alyaqdhans/PhoneAutoConnect
```

| File | What it is |
|---|---|
| `PhoneAutoConnect.cs` | The whole app |
| `build.cmd` | Builds the exe with the Windows-included `csc.exe` |
| `app.manifest` | Windows 10 compatibility, DPI awareness, visual styles |
| `make-icons.ps1` | Draws `PhoneAutoConnect.ico` / `PhoneAutoConnect-off.ico` |
| `.github/workflows/build.yml` | Builds the exe on GitHub for every change, and attaches it to a draft release for each version tag |

## License

[MIT](LICENSE)
