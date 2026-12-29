using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal sealed record TableSpec(string[] Columns, JsonElement[][] Rows, string? SortBy = null,
    bool Descending = false, bool Rank = false, string? Note = null, string? Problem = null)
{
    static object? Scalar(JsonElement cell) => cell.ValueKind switch
    {
        JsonValueKind.Number when cell.TryGetDouble(out var number) && double.IsFinite(number) => number,
        JsonValueKind.Null => null,
        JsonValueKind.True or JsonValueKind.False => cell.GetBoolean() ? "是" : "否",
        JsonValueKind.String when cell.GetString() is { Length: <= 1000 } s => s,
        _ => throw new InvalidOperationException("表格中存在无法处理的单元格，未写入。")
    };

    public PreparedTable Prepare()
    {
        if (!string.IsNullOrWhiteSpace(Problem)) throw new InvalidOperationException(Problem);
        if (Columns == null || Rows == null || Columns.Length > 20 || Rows.Length > 100 ||
            Columns.Any(c => string.IsNullOrWhiteSpace(c) || c.Length > 100) || Columns.Distinct().Count() != Columns.Length ||
            Rows.Any(r => r == null || r.Length != Columns.Length || r.Length == 0) || Note?.Length > 500)
            throw new InvalidOperationException("表格列名、行数或列数不合要求，未写入。");
        int by = string.IsNullOrWhiteSpace(SortBy) ? -1 : Array.IndexOf(Columns, SortBy);
        if (by < 0 && (Rank || !string.IsNullOrWhiteSpace(SortBy)))
            throw new InvalidOperationException("未找到对应的排序列，未写入。");
        var data = Rows.Select(row => row.Select(Scalar).ToArray()).ToArray();
        if (by >= 0)
        {
            object? Key(object?[] row)
            {
                var v = row[by];
                return v is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? n : v;
            }
            if (data.Select(Key).Where(x => x != null).Select(x => x!.GetType()).Distinct().Count() > 1)
                throw new InvalidOperationException("排序列混用了文字和数值，未写入。");
            var present = data.OrderBy(r => Key(r) == null);
            data = (Descending ? present.ThenByDescending(Key) : present.ThenBy(Key)).ToArray();
        }
        var headers = Rank ? (string[])["排名", .. Columns] : Columns;
        object?[,] cells = new object?[data.Length + 1, headers.Length];
        for (int j = 0; j < headers.Length; j++) cells[0, j] = headers[j];
        for (int i = 0; i < data.Length; i++)
        {
            if (Rank) cells[i + 1, 0] = (double)(i + 1);
            for (int j = 0; j < Columns.Length; j++) cells[i + 1, j + (Rank ? 1 : 0)] = data[i][j];
        }
        var note = Note?.Trim() ?? "";
        if (data.Length > 0)
            note = ("参考草稿，外部事实及完整性未联网核验。 " + note).TrimEnd();
        return new PreparedTable(cells, note);
    }
}

internal sealed record PreparedTable(object?[,] Cells, string Note)
{
    internal int Rows => Cells.GetLength(0) - 1;
    internal int Columns => Cells.GetLength(1);
    internal string Report => (Columns == 0 ? UiLang.Pick("已新建空白 Excel 工作簿，未保存。", "Created a blank Excel workbook. Unsaved.") :
        UiLang.Pick($"已在 Excel 新建表格，核对了 {Rows} 行数据、{Columns} 列，未保存。", $"Created an unsaved Excel workbook. Verified {Rows} rows and {Columns} columns.")) +
        (Note.Length == 0 ? "" : "\n" + Note);
}

// Own only a fresh, visible workbook. No clipboard, active-workbook lookup, Save or SaveAs.
internal sealed class ExcelBook : IDisposable
{
    readonly Stack<object> objects = new();
    dynamic Keep(object value) { objects.Push(value); return value; }
    dynamic app = null!, book = null!, sheet = null!;
    Target target = null!;
    public async Task<Target> Open(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var caller = GetForegroundWindow();
        var type = Type.GetTypeFromProgID("Excel.Application") ??
            throw new InvalidOperationException("未检测到 Windows 桌面版 Excel。");
        app = Keep(Activator.CreateInstance(type)!);
        app.Visible = true;
        dynamic books = Keep(app.Workbooks);
        book = Keep(books.Add(-4167)); // xlWBATWorksheet
        sheet = Keep(book.ActiveSheet);
        dynamic window = Keep(book.Windows[1]);
        var hwnd = GetAncestor((nint)(int)window.Hwnd, 2);
        target = new Target(hwnd, Pid(hwnd), "EXCEL", Title(hwnd));
        if (target.Pid == 0) throw new InvalidOperationException("未能定位新工作簿。");
        await Task.Delay(400, ct);
        if (!target.Active && caller == GetForegroundWindow() && Pid(caller) == Environment.ProcessId)
        {
            await Task.Run(() => System.Windows.Automation.AutomationElement.FromHandle(hwnd).SetFocus(), ct)
                .WaitAsync(TimeSpan.FromSeconds(3), ct);
        }
        await target.Activate(ct);
        await Task.Delay(250, ct);
        return target;
    }

    void Guard(CancellationToken ct)
    {
        target.Guard(ct);
        if (GetAncestor((nint)(int)app.Hwnd, 2) != target.Handle || !ReferenceEquals((object)app.ActiveWorkbook, (object)book) ||
            !ReferenceEquals((object)app.ActiveSheet, (object)sheet) || (string)book.Path != "")
            throw new InvalidOperationException("新工作簿的状态已改变，已停止。");
    }

    public async Task Write(PreparedTable grid, Action<string> status, CancellationToken ct)
    {
        Guard(ct);
        if (grid.Columns == 0) return;
        var last = (char)('A' + grid.Columns - 1);
        dynamic range = Keep(sheet.Range["A1", $"{last}{grid.Rows + 1}"]);
        dynamic header = Keep(sheet.Range["A1", $"{last}1"]);
        if ((double)app.WorksheetFunction.CountA(sheet.UsedRange) != 0)
            throw new InvalidOperationException("新工作表已有数据，未覆盖。");
        status(UiLang.Pick($"Excel · 正在写入 {grid.Rows} 行数据", $"Excel · Writing {grid.Rows} rows"));
        using var cursor = new TableCursor();
        await cursor.PointAt(target, app, header, ct);
        Guard(ct);
        // Text format is applied before Value2 to keep formula-looking text inert.
        header.NumberFormat = "@";
        for (int j = 0; j < grid.Columns && grid.Rows > 0; j++)
        {
            if (Enumerable.Range(1, grid.Rows).All(i => grid.Cells[i, j] is null or double)) continue;
            var col = (char)('A' + j);
            dynamic text = Keep(sheet.Range[$"{col}2", $"{col}{grid.Rows + 1}"]);
            text.NumberFormat = "@";
        }
        Guard(ct);
        if ((double)app.WorksheetFunction.CountA(sheet.UsedRange) != 0)
            throw new InvalidOperationException("表格内容已变化，未写入。");
        range.Value2 = grid.Cells;
        await Task.Delay(100, ct);
        Guard(ct);
        header.Font.Bold = true;
        header.Font.Color = 0xFFFFFF;
        header.Interior.Color = 0xD75520;
        header.RowHeight = 27;
        if (grid.Rows > 0)
        {
            range.AutoFilter();
            for (int i = 3; i <= grid.Rows + 1; i += 2)
            {
                Guard(ct);
                dynamic stripe = Keep(sheet.Range[$"A{i}", $"{last}{i}"]);
                stripe.Interior.Color = 0xFFF5EA;
            }
        }
        range.Columns.AutoFit();
        for (int j = 0; j < grid.Columns; j++)
        {
            dynamic column = Keep(range.Columns[j + 1]);
            column.ColumnWidth = Math.Clamp((double)column.ColumnWidth + 4, 12, 58);
        }
        range.WrapText = true;
        range.Rows.AutoFit();
        header.RowHeight = 27;
        if (grid.Note.Length > 0)
        {
            Guard(ct);
            var row = grid.Rows + 3;
            dynamic note = Keep(sheet.Range[$"A{row}", $"{(char)Math.Max((int)last, 'D')}{row}"]);
            note.Merge();
            note.NumberFormat = "@";
            note.Value2 = grid.Note;
            note.WrapText = true;
            note.RowHeight = 48;
            note.Font.Color = 0x694E35;
        }
        status(UiLang.Pick("Excel · 正在回读核对", "Excel · Verifying data"));
        Guard(ct);
        Verify(grid);
    }

    public void Verify(PreparedTable grid)
    {
        if ((string)book.Path != "") throw new InvalidOperationException("工作簿已发生变化。");
        if (grid.Columns == 0) return;
        var last = (char)('A' + grid.Columns - 1);
        dynamic area = Keep(sheet.Range["A1", $"{last}{grid.Rows + 1}"]);
        object actual = area.Value2;
        if (area.HasFormula is not false) throw new InvalidOperationException("检测到意外公式，已停止。");
        for (int i = 0; i <= grid.Rows; i++)
            for (int j = 0; j < grid.Columns; j++)
            {
                object? cell = actual is Array cells ? cells.GetValue(i + 1, j + 1) : actual;
                if (!Equals(cell ?? "", grid.Cells[i, j] ?? ""))
                    throw new InvalidOperationException($"Excel 第 {i + 1} 行第 {j + 1} 列与预期不符，已停止，未重复写入。");
            }
    }

    internal void CloseFixture()
    {
        if (book == null) return;
        if ((string)book.Path == "" && (int)app.Workbooks.Count == 1) book.Close(false);
        if ((int)app.Workbooks.Count == 0) app.Quit();
    }
    public void Dispose()
    {
        while (objects.TryPop(out var item)) if (Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
    }

    sealed class TableCursor : IDisposable
    {
        readonly PointerWindow pointer = new();
        public async Task PointAt(Target t, object application, object header, CancellationToken ct)
        {
            dynamic window = ((dynamic)application).ActiveWindow, cells = header;
            var p = new Pt((int)window.PointsToScreenPixelsX((int)cells.Left + 12),
                (int)window.PointsToScreenPixelsY((int)cells.Top + 9));
            var frame = Bounds(t.Handle);
            if (frame.Contains(p) && Hit(t.Handle, p)) await pointer.Move(p, frame, ct);
        }
        public void Dispose() => pointer.Close();
    }
}
