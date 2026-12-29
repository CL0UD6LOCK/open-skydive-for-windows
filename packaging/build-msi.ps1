# Run from a Windows PowerShell 7 terminal with .NET 10 SDK installed.
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    $project = 'src/OpenSkydive/OpenSkydive.csproj'
    $version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version
    $work = (New-Item -ItemType Directory -Force 'artifacts/package').FullName
    $stage = Join-Path $work $version
    $wix = Join-Path $work 'wix/wix.exe'
    if (!(Test-Path -LiteralPath $wix)) {
        dotnet tool install wix --version 5.0.2 --tool-path (Split-Path $wix) --allow-roll-forward
        if ($LASTEXITCODE) { throw 'Failed to install WiX' }
    }
    dotnet publish $project -c Release -r win-x64 --self-contained true -p:DevTools=false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -p:UseSharedCompilation=false -o $stage --nologo
    if ($LASTEXITCODE) { throw 'Client build failed' }
    $binary = Join-Path $stage 'OpenSkydive.Win.exe'
    if ((Get-Item $binary).VersionInfo.ProductVersion.Split('+')[0] -ne $version) { throw 'Version mismatch' }
    $assets = Get-Content 'src/OpenSkydive/obj/project.assets.json' -Raw | ConvertFrom-Json -AsHashtable
    $dependencies = $assets.project.frameworks.Values.downloadDependencies | Where-Object name -Match '^Microsoft\.(NETCore|WindowsDesktop)\.App\.Runtime\.win-x64$'
    $folders = @($dependencies | ForEach-Object { "$($_.name)/$($_.version.Trim('[',']').Split(',')[0])" }) + @($assets.libraries.Keys)
    $notices = Join-Path $stage 'LICENSES.txt'
    Get-Content -LiteralPath 'LICENSE' -Raw | Set-Content -LiteralPath $notices -Encoding utf8
    foreach ($dep in $folders) {
        $folder = $assets.packageFolders.Keys | ForEach-Object {Join-Path $_ $dep} | Where-Object {Test-Path $_} | Select-Object -First 1
        if (!$folder) { throw "Package not found: $dep" }
        Get-ChildItem $folder -File | Where-Object Name -Match '^(LICENSE|THIRD-PARTY-NOTICES)(\.TXT)?$' | ForEach-Object {
            Add-Content -LiteralPath $notices -Value ("`n" + $dep + " / " + $_.Name + "`n" + (Get-Content $_.FullName -Raw))
        }
    }
    $out = (New-Item -ItemType Directory -Force 'dist').FullName
    $installer = Join-Path $out 'OpenSkydive-Setup-x64.msi'
    & $wix build packaging/Setup.wxs -arch x64 -d "Version=$version" -d "Binary=$binary" -d "Notices=$notices" -intermediateFolder "$work/obj" -pdbtype none -o $installer
    if ($LASTEXITCODE) { throw 'MSI build failed' }
    Get-FileHash -Algorithm SHA256 -LiteralPath $installer | Format-List Path,Hash
}
finally { Pop-Location }
