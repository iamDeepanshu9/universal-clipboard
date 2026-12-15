# Universal Clipboard

Copy plain text on a Mac and paste it on a Windows PC, or copy on Windows and paste on the Mac. The apps run in the menu bar and system tray and share one clipboard over a paired connection on your local network.

**Initial targets:** Apple silicon Mac with macOS 26 or later, and an x64 PC with Windows 11.

## Download and install

Open [GitHub Releases](https://github.com/iamDeepanshu9/universal-clipboard/releases) and choose the download that matches your computer.

| Computer | Release asset | Install |
| --- | --- | --- |
| Mac | `UniversalClipboard-macOS-arm64.dmg` | Open the disk image and drag **Universal Clipboard** into **Applications**. Launch it from Applications. |
| Windows | `UniversalClipboard-Windows-x64.exe` | Run the installer, then launch **Universal Clipboard** from Start. The installer includes the .NET runtime. |

If Releases is empty, a signed release has yet to be published. See [development builds](#development-builds) for local testing.

## Pair and use

1. Put both computers on the same local network and open Universal Clipboard on both.
2. On the Mac, click **Clipboard → Pair a Windows PC** in the menu bar. Allow local network access if macOS asks.
3. On Windows, use **Find a Mac** from the app's system-tray menu and select your Mac.
4. Compare the five groups of the code on both screens. Click **Match** on the Mac and **Yes** on Windows only when every group matches. The apps remember the connection.
5. Copy a line of text on the Mac and paste it on Windows with **Ctrl+V**. Then copy on Windows and paste on the Mac with **⌘V**. Allow clipboard access if macOS asks.

If the Mac doesn't appear, use **Manual Pairing Details** on both devices. Enter the Mac's local IPv4 address on Windows and enter each device's displayed fingerprint on the other.
Use **Pause Sync** before copying text you want to keep local. Copies made while disconnected or paused stay local. Sync resumes with the next new copy after reconnect. **Forget** removes the saved peer on that machine. To unpair fully, use it on both devices.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| Find a Mac shows nothing | Enable **Pair a Windows PC** on the Mac, allow Local Network access, and make sure both devices are on the same LAN. Discovery uses UDP port **47866**. If broadcasts are filtered, use **Manual Pairing Details**. |
| Windows says the Mac is unavailable | Check the Mac's current IPv4 address, that the Mac app is running and unpaused, and that the network and firewall allow Windows to reach TCP port **47865** on the Mac. On Windows, try `Test-NetConnection <mac-ip> -Port 47865` in PowerShell. Guest Wi-Fi often isolates devices. |
| Pairing fails | Check both fingerprints against the other device's screen. If an identity was replaced, forget the old peer on both devices and pair again. |
| Text copied on the Mac stays there | Check the app's clipboard access in macOS System Settings and allow access if prompted. Try ordinary text from TextEdit. |
| Windows reports a busy clipboard | Try copying again. The app retries a temporarily blocked write before giving up. |

The apps share plain text up to 256 KiB per copy. Images, files, and formatting are outside v0.1. A password copied as plain text can sync while sharing is active. The apps encrypt the connection and keep clipboard text out of logs and history.

To uninstall, quit the app and remove it from **Applications** on Mac or **Settings → Apps → Installed apps** on Windows. Use **Forget** on both devices first if you want to clear the pairing.

## Development builds

The [Build and test workflow](https://github.com/iamDeepanshu9/universal-clipboard/actions/workflows/build.yml) builds development downloads. On a successful run, use the **Artifacts** section. On Windows, extract the entire artifact and launch `UniversalClipboard.exe`. For a local Mac build, use the app bundle generated below. Development artifacts are intended for testing. Signed installers use the release steps below.

**Mac**, with Command Line Tools or Xcode and a macOS 26+ SDK:

```sh
bash scripts/macos-test.sh
bash scripts/macos-build.sh
open "artifacts/macos/Universal Clipboard.app"
```

**Windows**, with the .NET 10 SDK:

```powershell
dotnet run --project apps/windows/ProtocolChecks -c Release
dotnet run --project apps/windows/UniversalClipboard
```

The OS-specific apps live in `apps/macos` and `apps/windows`. The [wire protocol](protocol/README.md) has the shared message format and pairing rules.

## Preparing a release

- **macOS:** With full Xcode, a Developer ID Application signing identity, and a Keychain profile configured with `xcrun notarytool store-credentials`, run `MACOS_SIGN_IDENTITY="Developer ID Application: …" MACOS_NOTARY_PROFILE="universal-clipboard" bash scripts/macos-build.sh`. The script signs, notarizes, and staples the DMG under `artifacts/`.
- **Windows:** In PowerShell 7.4 or later, with the .NET 10 SDK, Inno Setup compiler, and Windows SDK SignTool available, run `./scripts/windows-release.ps1 -CertificateThumbprint <thumbprint> -TimestampUrl <provider-rfc3161-url>`. The certificate and signing key must be available to SignTool. The script signs and verifies the app executable and the installer under `artifacts/`.

Install on a clean Mac and Windows PC using this README. Check Unicode and multiline text both ways, rapid copies, pause, and reconnect. After verification, attach both installers to a GitHub Release tagged `v0.1.0`.
