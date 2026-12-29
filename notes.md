**[Download Sideplay-Setup.exe for Windows](https://github.com/jukandu7/sideplay/releases/download/v1.5.0/Sideplay-Setup.exe)**

**New since v1.4.19**

- **Sideplay now has a setup.** Open the file, pick your shortcuts and click **Install**. No administrator prompt. You uninstall it from Windows Settings like any other app.
- **Updates show up in the app.** When a new version is out, a button appears in Sideplay. It downloads the new setup in your browser, and your settings stay. For this, Sideplay asks GitHub for the newest version number once a day. It sends nothing about you, your phone or your PC.
- **Help when a Windows update blocks calls.** The Windows update from December 8, 2026 can stop Bluetooth calls. Sideplay now tells you which update fixes that and opens Windows Update.
- **Better recovery from silent phone sound.** Sideplay keeps looking when Windows is slow to show the phone in its volume mixer.

**Moving from an older Sideplay.exe?**

1. Right-click the Sideplay icon near the clock and choose **Exit Sideplay**.
2. Run the setup and open Sideplay from there.
3. If you use calls, click **Set up calls** once more.
4. Pin the new Sideplay to your taskbar again and delete the old file.

**Tested on a real PC with an iPhone:** install, install over a running Sideplay, uninstall, music, and a call that moved to the PC.

**Not tested yet:** your mic in an answered call on this version, the start after a PC restart, the move from an older version, and Android phones.

**Known issues**

- Discord voice channels on an iPhone don’t play through Sideplay. Join the channel in Discord on your PC instead.
- Sideplay can’t always bring stuck phone sound back by itself. If it stays silent while something is playing, click **Disconnect**, then **Connect**.
- With call setup on, Windows once removed a phone’s pairing after a PC restart. The cause isn’t confirmed. If your phone goes missing, forget this PC in your phone’s Bluetooth settings and pair it again.
- Call support is experimental and installs an **unsigned** Windows package. Music works without it.

[Setup and troubleshooting](https://github.com/jukandu7/sideplay#first-use)

<details>
<summary>Windows warnings, requirements and file verification</summary>

This build is unsigned, so Windows may show **Windows protected your PC**. If you downloaded it from this page, click **More info**, then **Run anyway**. If Windows Security says it found a threat, leave the file blocked and report it.

Windows 10 (build 19041 or later) or Windows 11 on an x64 PC with Bluetooth and .NET Framework 4.8. Phone calls need Windows 11.

**Sideplay.exe** is the app without the setup. You don’t need it if you use the setup.

The SHA-256 checksums are also in **SHA256SUMS.txt**.

```text
89553565bdf598ebe0f3215429b8c3cce8e637f00f8944f85316c38e749e7fd0  Sideplay-Setup.exe
cf138831f7663d4f56856af0aa17fd06a5f01de624b8bdce30760b22d4e2d37e  Sideplay.exe
```

</details>
