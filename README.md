# Sideplay

Hear your iPhone or Android phone and your PC audio through the same headphones or audio output device.

**[Download Sideplay.exe for Windows](https://github.com/jukandu7/sideplay/releases/latest/download/Sideplay.exe)**

You only need **Sideplay.exe**. There’s no installer or phone app.

## First use

1. Double-click **Sideplay.exe** on your PC.
2. Select your phone. If it isn’t paired yet, click **Pair a device**, pair it in Windows, then return to Sideplay and click the refresh icon.
3. Click **Connect** and play something on your phone.

Click **X** to keep listening in the background. To quit, right-click the Sideplay icon near the clock and choose **Exit Sideplay**.

![Sideplay v1.0.15 showing the version in the title bar and receiving phone audio through headphones](docs/sideplay.png)

## Need help?

<details>
<summary>Can I use my PC headphones and microphone for phone calls? (beta)</summary>

Microphone selection is available in the 1.1.1 source build. The v1.0.15 download supports media playback only.

Sideplay can relay audio in both directions when Windows already has a Bluetooth hands-free connection to your phone. It can’t create that connection, answer calls, or select the PC inside WhatsApp or Discord. The app on your phone must offer your PC as a call audio destination.

1. Connect your headphones and choose them as your Windows output.
2. Select your phone in Sideplay. During the call, choose your PC in the phone’s call audio menu.
3. Expand **Call audio** and choose a **Microphone**. Select **Windows default** to follow Windows or pick a specific mic. Sideplay remembers your choice without changing other apps. Click **Start call audio with mic**. If Windows can’t find the hands-free connection, click **Check again** after the PC appears on the phone. Skip this step if another app already handles the call.
4. Click **Stop call audio** when you finish. **Hanging up on the phone alone may leave the PC mic active.** Minimizing keeps it active. Clicking **X** stops call audio and leaves ordinary media playback in the tray.

To switch mics, stop call audio first. Use the refresh icon next to **Microphone** after plugging in a device. If a saved mic is missing, Sideplay waits for you to choose another one.

Call audio is experimental. The regular **Connect** button, startup and automatic reconnect never start the microphone. Sideplay sends live microphone audio only to the selected phone while call mode is running and saves no recordings. If your phone only supports media playback on this PC, use the phone for calls.

</details>

<details>
<summary>My phone is connected but I can’t hear it</summary>

1. Connect your headphones to your PC and check **Windows output** in Sideplay. Click the output name to change it in Windows.
2. Select your PC as the audio output on your phone.
   - **iPhone** — Open Control Center, tap the playback destination in the media controls and select your PC.
   - **Android** — Select your PC in the media output menu. If needed, open Bluetooth settings, tap the gear next to your PC and enable **Media audio**.
3. If the wave stays flat while something is playing, click **Disconnect**, then **Connect**. Audio may briefly return to your phone. If the wave is moving, check the Windows volume mixer.

Bluetooth can add delay, especially when you also use wireless headphones.

</details>

<details>
<summary>My phone is missing or I want to switch phones</summary>

Close any other Bluetooth receiver app using your phone. Check that your phone is paired with Windows, then click the refresh icon next to **Pair a device**.

Sideplay plays audio from one phone at a time. To switch, click **Disconnect**, select another phone and click **Connect**.

</details>

<details>
<summary>How do I start Sideplay with Windows or reconnect automatically?</summary>

**Start with Windows** opens Sideplay in the tray when you sign in. Click its icon and press **Connect** when you want phone audio. If Windows has disabled Sideplay in Startup apps, enable it there too.

**Reconnect if dropped** retries the same phone after a dropped connection. Sideplay remembers your choice. It waits 3, 8, then 15 seconds between attempts, then retries every 30 seconds with no overall timeout. To stop, uncheck the box, click **Cancel** or **Disconnect**, or exit Sideplay. Pausing playback won’t trigger a reconnect.

If you reconnect manually, Sideplay waits up to two seconds for Windows to release the old connection. It checks the new link for one second and tries once more after three seconds if the link immediately closes.

</details>

<details>
<summary>What do the status and wave mean?</summary>

- **Connected** means the Bluetooth link is open.
- **Receiving audio** means the phone’s audio is reaching Windows.
- **No signal** appears after four seconds of silence, including when playback is paused.

The wave follows your phone’s audio level. If the reading stays exactly the same for eight seconds, the wave settles. Sideplay checks for a fresh meter if the reading freezes or falls silent. Metering pauses when the window is minimized or hidden. Sideplay still checks the Bluetooth connection every five seconds.

Sideplay makes no recordings and stores no pairing information. Windows handles pairing and playback.

</details>

<details>
<summary>Requirements, updates and download verification</summary>

Use Windows 10 (build 19041 or later) or Windows 11 on an x64 PC with Bluetooth and .NET Framework 4.8. Your phone must support Bluetooth media audio (A2DP).

To update, choose **Exit Sideplay** from the tray menu, replace the old **Sideplay.exe** with the new one and open it again.

The app is unsigned. To verify the download, compare the SHA-256 hash of **Sideplay.exe** with the checksum on the [release page](https://github.com/jukandu7/sideplay/releases/latest).

</details>

<details>
<summary>For developers</summary>

### Bluetooth playback resources

- [Microsoft Bluetooth audio playback API](https://learn.microsoft.com/en-us/windows/apps/develop/media-playback/enable-remote-audio-playback)
- [Android Bluetooth media settings](https://support.google.com/android/answer/9769184?hl=en)
- [Apple playback destinations](https://support.apple.com/en-ph/guide/iphone/iph01b6ea9a3/ios)

### Build and check

The x64 executable targets Windows 10 build 19041 or later with .NET Framework 4.8 and Bluetooth audio support. To build, install Visual Studio Build Tools with the Roslyn C# compiler and Windows SDK 10.0.19041 or later. Choose **Exit Sideplay** in the tray menu before rebuilding. From PowerShell in this folder, run

```powershell
.\build.ps1
.\build.ps1 -Check
```

The first command produces a standalone `bin\Sideplay.exe`. The check simulates Android and iPhone selection, switching, reconnection and tray behavior, queries the real paired playback sources and default output, and renders the panel offscreen to `obj\preview.png`. It never opens a Bluetooth playback connection. The local preview can contain your device names. Both output folders are ignored by Git.

</details>
