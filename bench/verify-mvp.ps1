param([switch]$Live,[switch]$Notepad)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$app=Join-Path $root 'dist\OpenSkydive.Win.exe'
if(!(Test-Path -LiteralPath $app)){throw 'Run ./build.ps1 first.'}
if($Live -and !$env:DEEPSEEK_API_KEY){throw 'Set DEEPSEEK_API_KEY for the live test.'}
$out=Join-Path $root ('artifacts\verify-'+[Guid]::NewGuid().ToString('N').Substring(0,8))
New-Item -ItemType Directory -Path $out | Out-Null
$items=@('esc-test','focus-test')
if($Live){$items+='smoke'}
if($Notepad){$items+='notepad-test'}
foreach($mode in $items){
    $test=Start-Process -FilePath $app -ArgumentList "--$mode" -WindowStyle Hidden -WorkingDirectory $out -Wait -PassThru
    $line=Get-Content -LiteralPath (Join-Path $out "$mode.txt") -Raw
    "$mode   $line"
    if($test.ExitCode -ne 0 -or !$line.StartsWith('ok=True')){throw "$mode failed. Results in $out"}
}
"Results in $out"
