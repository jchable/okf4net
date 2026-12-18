# Native AOT release archives

Each `okf` and `okf-render` release archive contains the executable at its
root alongside `NOTICE`, `LICENSE` and `LICENSE.GPL-3.0`. Both include these
files under `licenses/`, with `<version>` set to the linked runtime pack version.

- `dotnet-runtime-<version>-LICENSE.txt`
- `dotnet-runtime-<version>-THIRD-PARTY-NOTICES.txt`

The `okf-render` archive also includes `OFL-Inter.txt`, `OFL-InterTight.txt`,
`OFL-SpaceMono.txt` and `marked-LICENSE.md` under `licenses/`.

Windows archives are ZIPs. Linux and macOS archives are `.tar.gz` files that
preserve the executable bit. On Linux and macOS, `install.sh` copies the
licences to `<prefix>/share/doc/<bin>` for a `<prefix>/bin` destination or to
`<dir>/<bin>-licenses` for any other destination. Portable winget packages
install only the executable. The GitHub Release ZIPs contain the licence files.

## Refreshing the runtime texts

The release and CI publish jobs use the floating .NET `10.0.x` SDK.
A servicing SDK bump that resolves a different runtime pack intentionally
fails those jobs until the two files and version constant are refreshed.
Replace both files in [`licenses/`](licenses/)
with `LICENSE.txt` and `THIRD-PARTY-NOTICES.txt` from that pack, using LF line
endings. Name them with the resolved version and update `$RuntimePackVersion`
in [`New-ReleaseArchive.ps1`](New-ReleaseArchive.ps1) to match.

Run the stand-in archive check without publishing. Use a RID for your host,
such as `win-x64` on Windows.

```powershell
pwsh -NoProfile -File tests/packaging/Test-ReleaseArchives.ps1 -Rid win-x64
```
