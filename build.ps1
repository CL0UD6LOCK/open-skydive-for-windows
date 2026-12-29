$ErrorActionPreference='Stop'
$project=Join-Path $PSScriptRoot 'src\OpenSkydive\OpenSkydive.csproj'
$dest=Join-Path $PSScriptRoot 'dist'
dotnet publish $project -c Release -p:DevTools=false -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o $dest --nologo
if($LASTEXITCODE -ne 0){throw 'Publish failed. Close the running app and try again.'}
Get-Item -LiteralPath (Join-Path $dest 'OpenSkydive.Win.exe') | Select-Object FullName, Length
