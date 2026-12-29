# Publishing OpenSkydive for Windows

[English overview](../README.md) · [中文说明](../README.zh-CN.md)

## Build

Use Windows 11 x64, PowerShell 7 and the .NET 10 SDK. Start at the repository root.

1. Set `Version` in [the project](../src/OpenSkydive/OpenSkydive.csproj) to a higher three-part version, e.g. `0.11.1`. Keep the WiX upgrade code and component GUIDs stable.
2. Build the debug client and run the offline checks in an isolated directory. Inspect the report for `ok=True`. The optional `--api-live` check sends short English and Chinese prompts to DeepSeek and can incur charges.
3. Commit the release source. Build and test the installer before publishing.

```powershell
dotnet build src/OpenSkydive -c Debug -o artifacts/dev
$run = New-Item -ItemType Directory -Path ("artifacts/check-" + [guid]::NewGuid())
Start-Process ./artifacts/dev/OpenSkydive.Win.exe -ArgumentList --delivery-test -WorkingDirectory $run.FullName -WindowStyle Hidden -Wait
Get-Content (Join-Path $run.FullName 'delivery-test.txt')
./packaging/build-msi.ps1
Get-FileHash ./dist/OpenSkydive-Setup-x64.msi -Algorithm SHA256
```

The script installs WiX 5.0.2 under `artifacts/package` and publishes a self-contained production build with developer features excluded. The MSI packages the client and license notices. Test fresh install, upgrade over the previous MSI, launching from Start, language switching and uninstall on a disposable Windows account. Check that only one product remains after upgrade. The build does not sign the MSI. If you sign it separately, compute the release hash after signing.

## Publish and check

Push the tested commit. Create a GitHub **draft release** for that commit with tag `vX.Y.Z` matching the project version. Attach only `dist/OpenSkydive-Setup-x64.msi` and include the final SHA-256 in the release notes. Publish as the latest stable release. GitHub adds source archives automatically. Use a higher version for corrections. Replacing an existing asset cannot update clients already on that version.

Installed clients query the public [latest release](https://api.github.com/repos/CL0UD6LOCK/open-skydive-for-windows/releases/latest). The updater checks the version, exact asset name, download URL, size and GitHub SHA-256 digest. It only follows HTTPS redirects to allowed GitHub asset hosts and rechecks the file before launching Windows Installer on exit. Protect repository write access and release credentials. The digest protects the download but cannot independently establish publisher identity.

To verify the public release, rerun the debug command with `--update-live` in a fresh folder and check `update-live.txt`. It downloads and verifies the public installer without running it. Compare its version and hash with the release notes. A fork must update the repository constant in [ReleaseUpdates.cs](../src/OpenSkydive/ReleaseUpdates.cs), installer identity, storage paths and download links before distributing its own builds.
