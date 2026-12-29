using System.IO;
using System.Text.Json;

namespace OpenSkydive;

internal static partial class Acceptance
{
    static async Task ExcelTest(MainWindow main)
    {
        using var timeout = new CancellationTokenSource(90000);
        var ct = timeout.Token;
        const string goal = "打开Excel创建一个新表格，把布拉德皮特参演过的电影按照评分高低排名，数据要包含电影年份，但是不要保存文件";
        var model = Live();
        if (await model.Decide(goal, ct) is not { Mode: "table", App: "excel" })
            throw new InvalidOperationException("未进入新表格模式");
        var spec = await model.Table(goal, ct);
        var grid = spec.Prepare();
        if (!spec.Descending || !spec.Rank || spec.SortBy == null || !spec.Columns.Any(c => c.Contains("年")) || grid.Rows < 3)
            throw new InvalidOperationException("未按要求生成排名、评分和年份");
        int by = Array.IndexOf(spec.Columns, spec.SortBy) + 1;
        for (int i = 2; i <= grid.Rows; i++)
            if (Convert.ToDouble(grid.Cells[i - 1, by]) < Convert.ToDouble(grid.Cells[i, by])) throw new InvalidOperationException("排序错误");
        var sample = JsonSerializer.Deserialize<TableSpec>("""
            {"Columns":["名称","分值"],"Rows":[["=1+1",8],["00123",19],["普通数据",3]],"SortBy":"分值","Descending":true,"Rank":true}
            """)!.Prepare();
        if (!Equals(sample.Cells[1, 1], "00123")) throw new InvalidOperationException("数值排序错误");
        foreach (var test in new[] { sample, grid })
        {
            using var book = new ExcelBook();
            try
            {
                File.AppendAllText("excel-trace.txt", "opening\n");
                main.Show();
                var panel = new System.Windows.Interop.WindowInteropHelper(main).Handle;
                if (Native.GetForegroundWindow() != panel)
                    await Task.Run(() => System.Windows.Automation.AutomationElement.FromHandle(panel).SetFocus(), ct);
                await book.Open(ct);
                main.Hide();
                File.AppendAllText("excel-trace.txt", "opened\n");
                await book.Write(test, msg => File.AppendAllText("excel-trace.txt", msg + "\n"), ct);
                book.Verify(test);
            }
            catch (Exception ex) { File.AppendAllText("excel-trace.txt", ex.ToString()); throw; }
            finally { await Task.Delay(350); book.CloseFixture(); }
        }
        File.WriteAllText("excel-test.txt", $"ok=True route=table numericSort=True literalText=True rows={grid.Rows} columns={grid.Columns} readback=True unsaved=True");
    }
}
