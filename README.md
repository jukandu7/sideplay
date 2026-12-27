# Sideplay

Sideplay lets a Windows PC receive media from a paired iPhone over Bluetooth. The PC plays it alongside game audio through the Windows playback device. The phone needs no companion app.

## First use

1. Connect the headphones to the PC. Start `bin\Sideplay.exe` and check **Windows output**. Click the output name to open Windows sound settings if you want to change it. Use the same output in your game.
2. Select your phone. If it is missing, click **Pair a device**, pair in Windows and iPhone Bluetooth settings, then refresh. Close any other Bluetooth audio receiver using the phone.
3. Press **Connect**, then play a video or other media on the iPhone. If the sound stays on the phone, open Control Center, tap the playback destination in the media controls, and choose the PC. Start with a low volume.
4. Click **X** or press **Alt+F4** to hide Sideplay in the system tray. Playback continues in the background. Click the tray icon or start Sideplay again to restore the window. If the icon is hidden, click the arrow by the clock.
5. To quit completely, right-click the tray icon and choose **Exit Sideplay**. **Disconnect** stops phone playback and keeps Sideplay running.

**Reconnect if dropped** applies only after a successful connection in the current session. It retries the same phone after 3, 8, 15, then 30 seconds at a time. **Cancel**, **Disconnect**, and exiting stop retries. Sideplay starts disconnected each time.

If you hear no sound, check the iPhone playback destination, Windows volume mixer and the output named in Sideplay. Bluetooth can add delay, especially with a second wireless hop to headphones. If the phone takes over your AirPods, reconnect them to the PC and select the PC as the iPhone playback destination.

## Calls

Sideplay uses the Windows Bluetooth media receiver (A2DP). It cannot mirror an active iPhone speakerphone call or send microphone audio. **Open Phone Link** launches the separate Microsoft app. Set up your iPhone there and use **Calls** to take calls on the PC with a wired or USB headset. Phone Link does not support relaying iPhone calls to a Bluetooth headset connected to the PC.

- [Microsoft Bluetooth audio playback API](https://learn.microsoft.com/en-us/windows/apps/develop/media-playback/enable-remote-audio-playback)
- [Apple playback destinations](https://support.apple.com/en-ph/guide/iphone/iph01b6ea9a3/ios)
- [Microsoft Phone Link calls](https://support.microsoft.com/en-au/windows/apps/make-and-receive-phone-calls-from-your-pc)
- [Microsoft headset limitations](https://support.microsoft.com/en-us/windows/apps/phonelink/troubleshooting-calls-in-the-phone-link)

## Build and check

The x64 executable targets Windows 10 build 19041 or later with .NET Framework 4.8 and Bluetooth audio support. To build, install Visual Studio Build Tools with the Roslyn C# compiler and Windows SDK 10.0.19041 or later. Choose **Exit Sideplay** in the tray menu before rebuilding. From PowerShell in this folder, run

```powershell
.\build.ps1
.\build.ps1 -Check
```

The first command produces a standalone `bin\Sideplay.exe`. The check runs simulated connection tests, queries the real paired playback sources and default output, and renders the panel offscreen to `obj\preview.png`. It never opens a Bluetooth playback connection. The local preview can contain your device names. Both output folders are ignored by Git.

Sideplay stores no pairing information and makes no recordings. Windows manages pairing, playback and the default sound output.
