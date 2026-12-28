# Sideplay

Hear your phone and your game through the same headphones. Sideplay receives Bluetooth media from an Android phone or iPhone and plays it alongside your PC audio. You can connect one phone at a time. No companion app is required.

**[Download Sideplay.exe for Windows x64](https://github.com/jukandu7/sideplay/releases/latest/download/Sideplay.exe)** · [Release notes and checksum](https://github.com/jukandu7/sideplay/releases/latest)

![Sideplay showing the Bluetooth phone and headphone controls](docs/sideplay.png)

## Install and launch

1. Use a Windows 10 (build 19041 or later) or Windows 11 x64 PC with Bluetooth and .NET Framework 4.8. Your phone must support Bluetooth media audio (A2DP).
2. Download `Sideplay.exe` from the [latest release](https://github.com/jukandu7/sideplay/releases/latest), save it in a folder you plan to keep, and double-click it. No installer is required.
3. The executable is unsigned. To check your download, run `Get-FileHash .\Sideplay.exe -Algorithm SHA256` in PowerShell from the download folder and compare it with the SHA-256 value on the release page.

## First use

1. Connect your headphones to your PC and check **Windows output** in Sideplay. Click the output name to open Windows sound settings if you want to change it. Use the same output in your game.
2. Click **Pair a device** and pair your phone in Windows Bluetooth settings. Return to Sideplay and select the phone by its Bluetooth name. If it’s missing, click refresh. Close any other Bluetooth receiver app using the phone.
3. Press **Connect** and play a video at low volume. If the sound stays on your phone, choose the PC as the playback device.
   - **Android** — Open **Settings → Connected devices → Bluetooth**, tap the gear next to the PC and enable **Media audio** if shown. Select the PC in the media output menu. Names vary by manufacturer.
   - **iPhone** — Open Control Center, tap the playback destination in the media controls and select the PC.
4. Click **X** or press **Alt+F4** to hide Sideplay in the system tray. Playback continues in the background. Click the tray icon or start Sideplay again to restore the window. If the icon is hidden, click the arrow by the clock.
5. To quit completely, right-click the tray icon and choose **Exit Sideplay**. **Disconnect** stops phone playback and keeps Sideplay running.

**Start with Windows** is off by default. Check it to start Sideplay in the system tray when you sign in to your Windows account. Click the tray icon or launch Sideplay again to open the window. Use **Connect** when you want phone audio. Uncheck the setting to stop future launches at sign-in. If Windows has separately disabled Sideplay in Startup apps, enable it there too.

If you press **Connect** right after disconnecting, Sideplay waits up to two seconds for Windows to release the old audio connection. It checks the new link for one second before showing **Connected**. If Windows reports success but the link closes during setup, Sideplay tries once more after three seconds.

**Reconnect if dropped** saves your choice immediately for your Windows account. Sideplay remembers it across restarts and updates. Once you connect, it retries the same phone if the link drops, including during setup. Sideplay waits 3, 8, then 15 seconds between attempts. After that, it waits 30 seconds between attempts with no overall timeout. Reconnecting, unchecking the box, pressing **Cancel** or **Disconnect**, or exiting Sideplay stops retries. Sideplay starts disconnected by default.

To switch phones, click **Disconnect**, select the other phone, then click **Connect**.

**Connected** means Windows opened the Bluetooth link. While the window is visible and a phone meter is available, **Receiving audio** means a signal is reaching Windows. **No signal** appears after four seconds of silence, including when playback is paused. If Windows reports an identical nonzero level for eight seconds, Sideplay shows **Connected** and lets the wave settle until the reading changes. A steady tone and a frozen meter can look alike.

When the meter falls silent or freezes, Sideplay checks for a fresh meter once without interrupting playback. Silence alone never triggers a reconnect. Every five seconds, even in the tray, Sideplay checks whether Windows has closed the Bluetooth link. If a disconnect notification was missed, **Reconnect if dropped** still applies.

If media is playing but the wave stays flat, check the phone’s playback destination. If the PC is already selected, click **Disconnect**, then **Connect**. This can briefly send audio back to the phone. If the wave is moving, check the Windows volume mixer and the output named in Sideplay.

Normal launches start disconnected. To request a one-time connection from a shortcut, launch `Sideplay.exe --connect` with the app fully closed. This only connects if Windows lists exactly one compatible source. Starting in the tray ignores this option.

Bluetooth can add delay, especially with a second wireless hop to headphones. If the phone takes over your headphones, reconnect them to the PC and select the PC as the phone’s media output.

## Phone audio wave

New beats light up the center immediately and spread outward. During steady audio, an animated ripple travels toward the headphones. The phone’s volume peaks control the height of the bars. Sideplay reads the Windows peak meter for the connected phone’s Bluetooth media input. The meter provides levels only. Sideplay does not record audio or monitor your PC’s mixed output.

The wave settles to a quiet line when the phone is silent. Metering pauses while the window is minimized or hidden in the tray. If Windows does not expose a matching meter, the original graphic stays in place and playback continues.

## Bluetooth playback resources

- [Microsoft Bluetooth audio playback API](https://learn.microsoft.com/en-us/windows/apps/develop/media-playback/enable-remote-audio-playback)
- [Android Bluetooth media settings](https://support.google.com/android/answer/9769184?hl=en)
- [Apple playback destinations](https://support.apple.com/en-ph/guide/iphone/iph01b6ea9a3/ios)

## Build and check

The x64 executable targets Windows 10 build 19041 or later with .NET Framework 4.8 and Bluetooth audio support. To build, install Visual Studio Build Tools with the Roslyn C# compiler and Windows SDK 10.0.19041 or later. Choose **Exit Sideplay** in the tray menu before rebuilding. From PowerShell in this folder, run

```powershell
.\build.ps1
.\build.ps1 -Check
```

The first command produces a standalone `bin\Sideplay.exe`. The check simulates Android and iPhone selection, switching, reconnection and tray behavior, queries the real paired playback sources and default output, and renders the panel offscreen to `obj\preview.png`. It never opens a Bluetooth playback connection. The local preview can contain your device names. Both output folders are ignored by Git.

Sideplay stores no pairing information and makes no recordings. Windows manages pairing, playback and the default sound output.
