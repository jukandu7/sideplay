# Sideplay

Hear your iPhone or Android phone and your PC audio through the same headphones or audio output device.

**[Download Sideplay for Windows](https://github.com/jukandu7/sideplay/releases/latest/download/Sideplay-Setup.exe)**

Your phone needs no app.

## First use

1. Open **Sideplay-Setup.exe** and click through the setup. You choose there if you want a desktop shortcut and if Sideplay starts with Windows.
2. Select your phone. If it isn’t paired yet, open the phone list, click **Pair a device** and pair it in Windows. It then appears in Sideplay by itself.
3. Click **Connect** and play something on your phone.

Click **X** to keep listening in the background. To quit, right-click the Sideplay icon near the clock and choose **Exit Sideplay**.

<img src="docs/sideplay.png" width="480" alt="Sideplay v1.4.19 receiving audio from an iPhone, with headphones as the Windows output and calls ready">

## Need help?

<details>
<summary>Can I use my PC headphones and microphone for phone calls?</summary>

Yes, on Windows 11. Regular calls, FaceTime calls and TikTok calls from an iPhone have worked in tests. Calls need a one-time setup. Music works without it.

1. If you use Microsoft’s **Phone Link**, turn off its **Calls** setting. Only one app can handle your phone’s calls.
2. In Sideplay, expand **Call audio** and click **Set up calls**. Approve the Windows prompt, which needs an administrator account. Sideplay then reopens.
3. Connect your phone. When **Ready for calls** appears, Sideplay asks Windows to play each call on your PC, a few times if needed. If a call stays on your phone after about ten seconds, choose your PC in the phone’s audio list. If you move a call back to your phone, Sideplay leaves it there.

- Call setup installs a small Windows package that points to the folder with Sideplay. Updates don’t need it again. If you used a loose **Sideplay.exe** before, click **Set up calls** once more after installing.
- **The call package is unsigned.** Microsoft intends unsigned packages for testing, so treat call support as experimental.
- To undo setup, click **Remove call setup** under **Call audio**. Sideplay closes and reopens, and music still works. Setting up calls again needs the Windows prompt.
- Calls from Android phones haven’t been tested.
- **Discord voice channels on iPhone don’t work.** The iPhone ends the call within a second and keeps the audio. Join the channel in Discord on your PC instead. Your phone’s music still plays through Sideplay.
- To change your mic, expand **Call audio** in Sideplay and pick one from the list. **This changes the default mic for all your Windows apps**, and Windows remembers it. The list also follows changes you make in Windows sound settings.
- **Call audio** shows whether a call is on this PC or on the phone. The tray tooltip shows **Call active**. During a call on this PC, the main sound wave also follows the other person’s voice.
- To check your mic, click **Test mic** under **Call audio** and speak. The bars light up when your mic hears you, and Sideplay tells you whether it hears you. Click **Stop** when you’re done, or wait 15 seconds, and Sideplay plays your voice back once. Hiding the window or getting a call ends the test without playback. During a call on this PC, the bars show your mic level by themselves.
- If **Call audio** says **Needs attention**, the text below it says what to try. If it shows **Open Windows Update**, install the update it names, restart your PC and reconnect. A Windows update from December 8, 2026 [can stop calls while the phone still connects](https://learn.microsoft.com/en-us/windows/release-health/resolved-issues-windows-11-26h2). Updates from December 11 or later fix that.
- Use headphones to avoid echo.

Windows carries the call and uses its default mic. Sideplay opens your mic only while you run **Test mic**. The test keeps up to 15 seconds in memory, plays them back once and then deletes them. Nothing is saved to disk or sent anywhere. During a call, Sideplay only reads the mic’s loudness.

</details>

<details>
<summary>My phone is connected but I can’t hear it</summary>

1. Connect your headphones to your PC and check **Windows output** in Sideplay. Click the output name to change it in Windows.
2. Select your PC as the audio output on your phone.
   - **iPhone** — Open Control Center, tap the playback destination in the media controls and select your PC.
   - **Android** — Select your PC in the media output menu. If needed, open Bluetooth settings, tap the gear next to your PC and enable **Media audio**.
3. Windows can get stuck passing on your phone’s sound. Sideplay notices and briefly mutes and unmutes your phone in the Windows volume mixer, which usually brings the sound back within a few seconds. If the wave still stays flat while something is playing, click **Disconnect**, then **Connect**. Audio may briefly return to your phone. If the wave is moving, check the Windows volume mixer.

Bluetooth can add delay, especially when you also use wireless headphones.

</details>

<details>
<summary>My phone is missing or I want to switch phones</summary>

Close any other Bluetooth receiver app using your phone. Paired phones appear by themselves. If Sideplay shows **No phone found**, the text above it says why. Opening the list looks again.

Windows can show an iPhone as connected even though its audio pairing is gone. If that happens, forget this PC in the phone’s Bluetooth settings, then click **Pair a device** and pair it again.

Sideplay plays audio from one phone at a time. To switch, open the phone list and pick another phone. If one is connected, Sideplay disconnects it and connects the new one.

</details>

<details>
<summary>How do I start Sideplay with Windows or reconnect automatically?</summary>

**Start with Windows** opens Sideplay in the tray when you sign in. The box also shows whether Windows has turned Sideplay off in Startup apps.

Whenever Sideplay opens, it reconnects the last phone if that phone was still connected when Sideplay last closed. It waits for Bluetooth and your phone to appear in Windows, then tries for about 30 seconds. If you clicked **Disconnect** or picked another phone, it leaves the last one alone.

The phone list shows the name set on your phone. If Windows doesn’t know it, you may see a general name such as **iPhone**.

If the connection drops, Sideplay reconnects to the same phone by itself. It waits 3, 8, then 15 seconds between attempts, then retries every 30 seconds with no overall timeout. To stop, click **Cancel** or **Disconnect**, or exit Sideplay. Pausing playback won’t trigger a reconnect.

When Sideplay restarts itself while connected, such as after call setup, it keeps trying to restore the connection for about 30 seconds. Click **Cancel** to stop it.

If you reconnect manually, Sideplay waits up to two seconds for Windows to release the old connection. It checks the new link for one second and tries once more after three seconds if the link immediately closes.

</details>

<details>
<summary>What do the status and wave mean?</summary>

- **Connected** means the Bluetooth link is open.
- **Receiving audio** means the phone’s audio is reaching Windows.
- **No signal** appears after four seconds of silence, including when playback is paused.

The wave follows your phone’s real audio level. Louder sound makes it taller. New sound starts beside the phone and travels to the headphones in about two seconds. A still row of dots means silence. If the reading stays exactly the same for eight seconds, the wave settles. Sideplay checks for a fresh meter if the reading freezes or falls silent. Metering pauses when the window is minimized or hidden. Sideplay still checks the Bluetooth connection every five seconds.

Sideplay makes no recordings. It remembers the last phone you used, only on this PC, so it can reconnect. It also keeps a short list of recent connection steps in `%LOCALAPPDATA%\Sideplay\steps.log` for troubleshooting, with the Windows build and error codes but without names, phone numbers or addresses. Once a day while it runs, Sideplay asks GitHub for the newest version number. It sends nothing about you, your phone or your PC. Windows handles pairing and playback.

</details>

<details>
<summary>Requirements, updates and download verification</summary>

Use Windows 10 (build 19041 or later) or Windows 11 on an x64 PC with Bluetooth and .NET Framework 4.8. Phone calls need Windows 11. Your phone must support Bluetooth media audio (A2DP).

When a new version is out, Sideplay shows a button. Click it to download the new setup file in your browser, then open the file. The setup closes Sideplay first. If you update from 1.5.0 or older, finish your call before you start. From 1.5.1 or later, the setup warns you if a call is playing on this PC. Your phone, settings and call setup stay.

To uninstall, open **Settings > Apps > Installed apps** in Windows. This also removes call setup and Sideplay’s settings.

If you used a loose **Sideplay.exe** before, right-click its icon near the clock and choose **Exit Sideplay** before you run the setup. If the old file starts with Windows or is pinned to your taskbar, the setup offers to delete it. Otherwise delete it yourself. Afterwards, unpin the old Sideplay and pin the installed one.

The app is unsigned, so Windows may show **Windows protected your PC** when you open the setup. If you downloaded it from this page, click **More info**, then **Run anyway**. If Windows Security says it found a threat, leave the file blocked and [report it](https://github.com/jukandu7/sideplay/issues). To verify the download, compare the SHA-256 hash of **Sideplay-Setup.exe** with the checksum on the [release page](https://github.com/jukandu7/sideplay/releases/latest).

</details>

<details>
<summary>For developers</summary>

### Bluetooth playback resources

- [Microsoft Bluetooth audio playback API](https://learn.microsoft.com/en-us/windows/apps/develop/media-playback/enable-remote-audio-playback)
- [Android Bluetooth media settings](https://support.google.com/android/answer/9769184?hl=en)
- [Apple playback destinations](https://support.apple.com/en-ph/guide/iphone/iph01b6ea9a3/ios)

### Build and check

The x64 executable targets Windows 10 build 19041 or later with .NET Framework 4.8 and Bluetooth audio support. To build, install Visual Studio Build Tools with the Roslyn C# compiler and Windows SDK 10.0.22000 or later, including its app packaging tools (makeappx). Choose **Exit Sideplay** in the tray menu before rebuilding. From PowerShell in this folder, run

```powershell
.\build.ps1
.\build.ps1 -Check
.\build.ps1 -Setup
```

The first command produces `bin\Sideplay.exe`. The last one also makes `bin\Sideplay-Setup.exe` and needs [Inno Setup 6](https://jrsoftware.org/isinfo.php). The check simulates Android and iPhone selection, switching, late or missing phones, reconnection, tray behavior, taskbar grouping, call setup, call handling and the mic test. It also reads the real paired playback sources, default output, microphone list and Windows call state, sets the default microphone to the one already in use, and renders the panel offscreen to `obj\preview.png` and sample waves to `obj\waves.png`. It never opens a Bluetooth playback connection or a microphone, installs the call package, registers for calls or asks for administrator rights. The local preview can contain your device names. Both output folders are ignored by Git.

</details>
