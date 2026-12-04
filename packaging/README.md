# Packaging

Manifests for distributing MediaPill through package managers. Both use the
**standalone** zip, so users don't need the .NET runtime installed.

## Scoop

`scoop/mediapill.json` can be installed directly:

```powershell
scoop install https://raw.githubusercontent.com/JorgeB12/MediaPill/main/packaging/scoop/mediapill.json
```

It has `checkver` / `autoupdate`, so it can also be added to a Scoop bucket
(your own, or submitted to the `extras` bucket).

## winget

`winget/manifests/j/JorgeB12/MediaPill/<version>/` follows the layout of
[microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs). To publish:

1. Validate locally: `winget validate --manifest packaging/winget/manifests/j/JorgeB12/MediaPill/1.0.0`
2. Test install: `winget install --manifest packaging/winget/manifests/j/JorgeB12/MediaPill/1.0.0`
3. Submit with `wingetcreate submit <folder>` (or open a PR to winget-pkgs with the same folder).

## New release checklist

Each release uploads `SHA256SUMS.txt`. For a new version:

1. Copy the winget folder to the new version, bump `PackageVersion`, `ReleaseDate`,
   `InstallerUrl`, `InstallerSha256` and `ReleaseNotesUrl`.
2. Bump `version`, `url` and `hash` in the Scoop manifest
   (or run Scoop's `checkver -u` script, which does it automatically).
