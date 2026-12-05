# NFC Launch Evidence App

Android-only test app for verifying launch-from-tag behaviour on physical devices: it shows what the library captures
when a **real physical NFC tag** delivers `ACTION_VIEW` + `EXTRA_TAG`. It only consumes buffered launch entries: no
scan session, no RF I/O, and no payload, URI or tag identifier is shown.

The activity declares **only** `ACTION_VIEW` filters (`https://nfctest.nementis.eu/view/*` and the negative-case
`nementis-nfctest://view`). `NDEF_DISCOVERED`/`TECH_DISCOVERED` filters are intentionally absent, so the app can
receive a tag only as `ACTION_VIEW`.

Android sends `ACTION_VIEW` with the NFC extras for a tag only on **Android 16** with the NFC flag
`send_view_intent_for_url_tag_dispatch` enabled, and only for `http`/`https` URIs. On API 26-35, or with a custom
scheme, the tag is dispatched as `NDEF_DISCOVERED`/`TECH_DISCOVERED`/`TAG_DISCOVERED` to other apps (browser, system
*Tags* app). Launching this app from there is an ordinary deep link without `EXTRA_TAG`, which the library ignores
by design.

Summarized physical-device results are in [device validation](../../Documentation/reference/Device-Validation.md).

## Procedure

1. Write a single NDEF URI record `https://nfctest.nementis.eu/view/test` to a tag (no AAR).
2. Install the app (see `Documentation/Physical-Device-Testing.md`), then:
   `dotnet build TestApps\Nementis.Maui.NFC.LaunchEvidenceApp -f net10.0-android -t:Install`.
3. **Cold**: force-stop the app, tap the tag, confirm the web-link dialog/chooser if shown. On API 36 with the flag on,
   expect `Cold AndroidViewWithTag`, action `android.intent.action.VIEW`. Otherwise note "not delivered by the
   platform".
4. **Warm**: with the app open (and again in background), tap the tag. Expect `Warm AndroidViewWithTag`.
5. On API 36, repeat with the tag-intent preference allowed and disallowed (use *Open tag-intent settings*, then
   *Refresh*); disallowed must show `Restricted (android.launch.tagIntent.restricted)`.
6. Tap *Copy evidence report* to copy the device, Android version, capability, preference and captured entries for
   your test notes.
