param([switch]$Live,[switch]$Notepad,[switch]$Edge,[switch]$Vision,[switch]$Calculator)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$app=Join-Path $root 'artifacts\dev\OpenSkydive.Win.exe'
if(!(Test-Path -LiteralPath $app)){throw 'Run dotnet build src/OpenSkydive -c Debug -o artifacts/dev first.'}
if(($Live -or $Edge -or $Vision) -and !$env:DEEPSEEK_API_KEY){throw 'Set DEEPSEEK_API_KEY for the live test.'}
$out=Join-Path $root ('artifacts\verify-'+[Guid]::NewGuid().ToString('N').Substring(0,8))
New-Item -ItemType Directory -Path $out | Out-Null
$items=@('preview','esc-test','focus-test','retry-test','transport-test')
if($Live){$items+=@('smoke','compose-test')}
if($Notepad){$items+=@('notepad-test','multiline-test')}
if($Notepad -and $Live){$items+='transfer-test'}
if($Calculator){
    $items+='math-test'
    if($Notepad){
        $items+='calc-test'
        if($Live){$items+='calc-live'}
    }
}
if($Edge){$items+=@('edge-test','web-test')}
if($Vision){$items+='vision-test'}
foreach($mode in $items){
    $test=Start-Process -FilePath $app -ArgumentList "--$mode" -WindowStyle Hidden -WorkingDirectory $out -Wait -PassThru
    $line=Get-Content -LiteralPath (Join-Path $out "$mode.txt") -Raw
    "$mode   $line"
    if($test.ExitCode -ne 0 -or !$line.StartsWith('ok=True')){throw "$mode failed. Results in $out"}
}
"Results in $out"
