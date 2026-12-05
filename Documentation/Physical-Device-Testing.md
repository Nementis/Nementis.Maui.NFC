# Physical device testing

**Purpose:** build, install and run the sample apps (for example `Examples/Nementis.Maui.NFC.SimpleApp`) on a
physical Android device and on an iPhone through a build Mac. **Platforms:** Android, iOS.
**Status:** stable.

Commands run from the repository root in PowerShell on a Windows development machine. Replace every
`<placeholder>` with the values of your own devices, Mac and Apple developer team.

> **Secrets:** never store passwords, device identifiers or signing details in the repository, in scripts or
> in logs that you commit. Pass credentials through environment variables of a short-lived shell only.

## Toolchain constraints

| Item | Pinned value | Rule |
|---|---|---|
| .NET SDK (root `global.json`) | **10.0.115** | Do not change the pin without a maintainer decision; see [toolchain and release validation](Toolchain-and-Release-Validation.md#toolchain-configuration). |
| Workload set / iOS workload | **10.0.105** / **26.2.10217** | The maintainers' build Mac runs Xcode 26.2, so only Xcode 26.2-compatible workloads are used. Do not run `dotnet workload update` and do not roll forward to iOS 27.x workloads (they need a newer Xcode). |
| Build Mac | Xcode 26.2 | Use the same Xcode version, or validate a newer one before proposing a pin change. |

If SDK 10.0.115 is missing, install exactly that version with the official installer, then install the pinned
workloads from the repository root, as described in
[set up a development machine](Toolchain-and-Release-Validation.md#set-up-a-development-machine). A newer
10.0.1xx SDK (for example from a Visual Studio update) can replace 10.0.115, and `global.json` then refuses to
build: reinstall 10.0.115 instead of moving the pin.

## Android

| Item | Value |
|---|---|
| Device | Any Android device with NFC, API 26 or later; find its serial with `adb devices` |
| Application id | `org.nementis.nfc.simpleapp` |

```powershell
$env:ANDROID_SERIAL = '<device serial>'
dotnet build Examples\Nementis.Maui.NFC.SimpleApp -f net10.0-android -t:Install
adb shell monkey -p org.nementis.nfc.simpleapp 1     # launch
adb shell pidof org.nementis.nfc.simpleapp           # running?
adb logcat -d -s AndroidRuntime:E                    # crash details
```

The debugger often shows only `Android.Runtime.JavaProxyThrowable`; the real
exception is in `adb logcat`.

### Known issue: corrupted global NuGet cache

Symptom: every MAUI app (even a new template) crashes at startup with
`ArgumentException: Cannot bind to the target method...` from
`MauiWindowInsetListener` / `WindowInsetsAnimationCompat.Callback`.
Cause: DLLs in the global packages folder had been overwritten in place by trimmed copies
(`Microsoft.Maui.Core`, `Xamarin.AndroidX.*`, ...). Confirm by building with an isolated cache
(`$env:NUGET_PACKAGES = "$env:TEMP\nuget-clean"`); if that works, move the
affected package folders out of the global cache and restore again. Never run
trimming/linking tools that write into the global packages folder.

## iOS (remote build through a Mac)

| Item | Value |
|---|---|
| Mac host / user | `<Mac address>` / `<Mac user>`, reachable over SSH from the Windows machine |
| Pair to Mac .NET | `/Users/<Mac user>/Library/Caches/maui/PairToMac/SDKs/dotnet/` |
| Apple team | `<team id>` with an iOS development certificate on the Mac |
| iPhone | iPhone 7 or later with NFC, paired with the Mac and in Developer Mode; find its identifier with `xcrun devicectl list devices` |
| SimpleApp bundle id | `org.nementis.nfc.simpleapp`; to sign with your own team, change the bundle id or register it in your team |

From Visual Studio: Pair to Mac, then select the iPhone as the target. The command-line equivalent follows.

### 1. Remote device build (signed)

```powershell
$env:MAC_HOST = '<Mac address>'
$env:MAC_USER = '<Mac user>'
$env:MAC_PASSWORD = '<Mac password>'   # current shell only
dotnet build Examples\Nementis.Maui.NFC.SimpleApp -f net10.0-ios `
  -p:RuntimeIdentifier=ios-arm64 `
  -p:ServerAddress=$env:MAC_HOST -p:ServerUser=$env:MAC_USER `
  -p:ServerPassword="$env:MAC_PASSWORD" `
  -p:_DotNetRootRemoteDirectory=/Users/$env:MAC_USER/Library/Caches/maui/PairToMac/SDKs/dotnet/ `
  -v:n > "$env:TEMP\ios-build.log"
```

The ReferenceApp builds the same way (`Examples\Nementis.Maui.NFC.ReferenceApp`,
bundle id `org.nementis.nfc.referenceapp`). If restore fails with `NU1507` or an
unreachable private feed, pass a NuGet config outside the repository that lists
only nuget.org: `-p:RestoreConfigFile=<path>\nuget.config`.

Redirect the output to a file outside the repository, inspect only the
errors/warnings, and delete the log afterwards (it contains the password).
The signed app is left on the Mac under
`~/Library/Caches/maui/PairToMac/Builds/Nementis.Maui.NFC.SimpleApp/<hash>/bin/Debug/net10.0-ios/ios-arm64/Nementis.Maui.NFC.SimpleApp.app`.
Simulator builds also need the provisioning profile because of the NFC
entitlements.

### 2. Install and launch on the iPhone

Run on the Mac (for example over SSH):

```bash
APP=$(ls -dt ~/Library/Caches/maui/PairToMac/Builds/Nementis.Maui.NFC.SimpleApp/*/bin/Debug/net10.0-ios/ios-arm64/Nementis.Maui.NFC.SimpleApp.app | head -1)
DEV='<device identifier>'
codesign -d --entitlements - --xml "$APP" | plutil -p -   # must contain nfc.readersession.formats
xcrun devicectl device install app --device "$DEV" "$APP"
xcrun devicectl device process launch --device "$DEV" --terminate-existing org.nementis.nfc.simpleapp
sleep 8; xcrun devicectl device info processes --device "$DEV" | grep -i simpleapp
```

The iPhone must be unlocked. A build warning saying that the NFC entitlements
are "not in the list of allowed entitlements" is harmless as long as the
`codesign` check above shows `com.apple.developer.nfc.readersession.formats`.

### Provisioning profile missing or expired

Symptom: the remote build fails with "No provisioning profile ... for
`org.nementis.nfc.simpleapp`" (development profiles expire after about a year,
or a new bundle id is introduced). The simplest fix is to open Xcode on the Mac
with the team account. From the command line:

1. Unlock the login keychain (otherwise `xcodebuild` reports "No Accounts"):
   `security unlock-keychain ~/Library/Keychains/login.keychain-db`.
2. Create a throw-away Xcode iOS app project in `/tmp` with the same bundle id,
   `DEVELOPMENT_TEAM=<team id>`, automatic signing and an entitlements file
   containing `com.apple.developer.nfc.readersession.formats = [TAG]`.
3. Run `xcodebuild -project <proj> -scheme <scheme> -destination 'generic/platform=iOS' -allowProvisioningUpdates build`.
   Xcode registers the App ID/device and stores the team profile in
   `~/Library/Developer/Xcode/UserData/Provisioning Profiles`.
4. Delete the throw-away project and rerun the remote build.

## Running device checklists

Keep the device unlocked while you run a checklist: the iOS lock screen or a tag left resting on the phone ends
Core NFC sessions with `SystemEnded`, which leads to `IoFailure` or `TagLost`. Repeat the step if this happens.
Record results without tag UIDs, keys or payload contents. The results recorded for the library are
summarized in [device validation](reference/Device-Validation.md), which also lists the fields of a record.

## Cleanup

Delete build logs and any temporary project on the Mac. Do not leave passwords in files, scripts or
environment variables of long-lived shells.