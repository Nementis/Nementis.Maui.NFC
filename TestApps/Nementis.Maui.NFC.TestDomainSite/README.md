# NFC test domain site (`mauitest.nementis.eu`)

Static content of `https://mauitest.nementis.eu`, the associated-domain host used by the ReferenceApp for the NFC
launch-entry tests. The `site` folder is the exact content deployed to production.

| Path | File | Purpose |
|---|---|---|
| `/` | `site/index.html` | Domain landing page |
| `/.well-known/apple-app-site-association`, `/apple-app-site-association` | `site/aasa.json` (rewrite) | iOS universal links: `H284LP5UHA.org.nementis.nfc.referenceapp`, `/nfc/*` |
| `/.well-known/assetlinks.json` | `site/.well-known/assetlinks.json` | Android App Links: `org.nementis.nfc.referenceapp`, debug keystore SHA-256 |
| `/nfc/*` | `site/nfc/index.html` (rewrite) | Fallback page shown when the app is not installed or the domain is not verified |
| - | `site/staticwebapp.config.json` | Rewrites, `application/json` content type, `X-Content-Type-Options` |

The fallback page is derived from `Examples/Nementis.Maui.NFC.ReferenceApp/Web/nfc/index.html`. The iOS app is not on
the App Store, so this version has no Smart App Banner and no App Store link; only the Google Play link remains.

`assetlinks.json` contains the fingerprint of the .NET Android debug keystore used to build the ReferenceApp Debug
APK. An APK signed with another keystore needs its SHA-256 added to `sha256_cert_fingerprints`:

```powershell
keytool -list -v -alias androiddebugkey -storepass android -keypass android `
  -keystore "$env:LOCALAPPDATA\Xamarin\Mono for Android\debug.keystore" | Select-String 'SHA256'
```

## Deployment

The site is a static site: deploy the whole `site` folder to a static host that serves the rewrites and content types
of `staticwebapp.config.json` (for example Azure Static Web Apps). A deployment replaces the whole site. Never
commit deployment tokens.

## Verification

```powershell
'/', '/.well-known/apple-app-site-association', '/.well-known/assetlinks.json', '/nfc/test' | % {
  $r = Invoke-WebRequest "https://mauitest.nementis.eu$_" -MaximumRedirection 0 -UseBasicParsing
  "$_ -> $($r.StatusCode) $($r.Headers['Content-Type'])" }
Invoke-RestMethod ("https://digitalassetlinks.googleapis.com/v1/statements:list?source.web.site=" +
  "https://mauitest.nementis.eu&relation=delegate_permission/common.handle_all_urls") | ConvertTo-Json -Depth 6
```

Expected: every URL returns 200 without redirect, the two association files as `application/json`, and the Digital
Asset Links API lists `org.nementis.nfc.referenceapp` with the published fingerprint.
