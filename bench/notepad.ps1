# This only opens files created by this script. Never send global input or modify an existing tab.
$ErrorActionPreference = 'Stop'
if(Get-Process Notepad -ErrorAction SilentlyContinue){throw "Notepad already running. Skipping."}
Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class SkyNote {
    delegate bool Walker(IntPtr w, IntPtr unused);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr w, Walker callback, IntPtr arg);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr w, StringBuilder b, int n);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr w,int m,IntPtr p,StringBuilder s,int flags,int timeout,out IntPtr result);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr w);
    public static bool Match(IntPtr h,string expected){
        bool ok=false;
        EnumChildWindows(h,(w,u)=>{
            var c=new StringBuilder(96);
            GetClassName(w,c,c.Capacity);
            if(!c.ToString().Contains("edit",StringComparison.OrdinalIgnoreCase)||!IsWindowVisible(w))return true;
            var txt=new StringBuilder(256);
            SendMessageTimeout(w,13,(IntPtr)txt.Capacity,txt,2,200,out _);
            ok=txt.ToString().Replace("\r\n","\n").Replace("\r","\n")==expected;
            return !ok;
        },IntPtr.Zero);
        return ok;
    }
}
'@
$name="sky-test-$([Guid]::NewGuid().ToString('N'))"
$file=Join-Path $env:TEMP "$name.txt"
$sample="蓝天测试 😊$([char]10)第二行 $name"
try{
    $timer=[Diagnostics.Stopwatch]::StartNew()
    [IO.File]::WriteAllText($file,$sample,[Text.UTF8Encoding]::new($true))
    $write=$timer.Elapsed.TotalMilliseconds
    # The benchmark specifically measures a visible interactive document window.
    Start-Process -WindowStyle Normal -FilePath "$env:SystemRoot\System32\notepad.exe" -ArgumentList ('"'+$file+'"')
    $ok=$false
    while($timer.ElapsedMilliseconds -lt 8000){
        $app=Get-Process Notepad -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowTitle.Contains($name) } | Select-Object -First 1
        if($app){
            $ok=[SkyNote]::Match($app.MainWindowHandle,$sample)
            if($ok){break}
        }
        Start-Sleep -Milliseconds 30
    }
    [ordered]@{ok=$ok; writeMs=[math]::Round($write,2); visibleAndVerifiedMs=$timer.ElapsedMilliseconds; titleMatched=[bool]$app} | ConvertTo-Json -Compress
    if($app){
        $app.Refresh()
        if($app.MainWindowTitle.Contains($name) -and [SkyNote]::Match($app.MainWindowHandle,$sample)) {
            [void]$app.CloseMainWindow()
            [void]$app.WaitForExit(2000)
        }
    }
}finally{
    if($ok -and !($app -and !$app.HasExited) -and [IO.File]::Exists($file) -and [IO.File]::ReadAllText($file) -ceq $sample){Remove-Item -LiteralPath $file}
}
