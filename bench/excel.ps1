# Windows / Excel desktop. Use a new invisible instance and an unsaved workbook.
$ErrorActionPreference = 'Stop'
if (Get-Process EXCEL -ErrorAction SilentlyContinue) { throw 'Excel is already in use. Skipping.' }
$timer = [Diagnostics.Stopwatch]::StartNew()
$excel = New-Object -ComObject Excel.Application
try {
    $excel.Visible = $false
    $excel.EnableEvents = $false
    $excel.DisplayAlerts = $false
    $excel.AutomationSecurity = 3
    $book = $excel.Workbooks.Add(-4167)
    $sheet = $book.Worksheets.Item(1)
    $startMs = $timer.ElapsedMilliseconds
    $cells = New-Object 'object[,]' 41,2
    $cells[0,0]='地区'
    $cells[0,1]='编号'
    foreach($k in 1..40) {
        $cells[$k,0]=if($k%6 -eq 1){'华东'}else{'西南'}
        $cells[$k,1]="row-$k"
    }
    $table=$sheet.Range('A1:B41')
    $table.Value2=$cells
    foreach($r in 1..5){
        $timer.Restart()
        $null=$table.AutoFilter(1,'华东')
        $apply=$timer.Elapsed.TotalMilliseconds
        $ids = foreach($i in 2..41){
            if(-not $sheet.Rows.Item($i).Hidden){$sheet.Cells.Item($i,2).Value2}
        }
        $ok= ($ids -join ',') -eq 'row-1,row-7,row-13,row-19,row-25,row-31,row-37'
        [ordered]@{round=$r; ok=$ok; startupMs=$startMs; applyMs=[math]::Round($apply,1); withVerificationMs=[math]::Round($timer.Elapsed.TotalMilliseconds,1)} | ConvertTo-Json -Compress
        if(-not $ok){throw 'Incorrect rows'}
        $sheet.AutoFilterMode=$false
    }
} finally {
    if($book){$book.Close($false)}
    $excel.Quit()
    foreach($obj in @($table,$sheet,$book,$excel)){
        if($obj){[void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($obj)}
    }
}
