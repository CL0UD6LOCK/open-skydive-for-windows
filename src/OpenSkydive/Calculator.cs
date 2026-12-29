using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using static OpenSkydive.Native;
using UI = System.Windows.Automation.AutomationElement;

namespace OpenSkydive;

internal sealed record Calculation(string Left, char Operator, string Right, int? Places, bool WriteBack, bool Append, string Tail)
{
    const string Number = @"[0-9]+(?:\.[0-9]+)?";
    static readonly Regex Root = new($@"(?:(?:根号下?|√|开平方)\s*\(?\s*(?<a>{Number})\s*\)?|(?<a>{Number})\s*的?平方根)");
    static readonly Regex Expression = new($@"(?<a>{Number})\s*(?<op>加上?|减去?|乘以?|除以|[+*/×÷xX\-])\s*(?<b>{Number})");
    static readonly Regex Precision = new(@"(?:小数点?后?(?:保留|取)?\s*(?<places>[0-9]+|[零一二两三四五六七八九十])\s*位|(?:保留|精确到|取)?\s*(?<places>[0-9]+|[零一二两三四五六七八九十])\s*位\s*小数|(?:保留|精确到)\s*(?<places>[0-9]+|[零一二两三四五六七八九十])\s*位)");
    public static Calculation? Parse(string goal, bool selected)
    {
        var text = goal.Normalize(System.Text.NormalizationForm.FormKC).Replace('−', '-');
        bool explicitTool = Regex.IsMatch(text, @"计算器|\bcalculator\b", RegexOptions.IgnoreCase);
        if (!selected && !explicitTool) return null;
        if (Regex.IsMatch(text, @"(?:不用|不要用|无需使用|不要使用)计算器")) return null;
        var root = Root.Match(text);
        var matches = Expression.Matches(text);
        if (!root.Success && matches.Count == 0 && !text.Contains("小数") && !Regex.IsMatch(text, "算[一下出]*[0-9]|开方|根号|平方根")) return null;
        const string hint = "请写出一个平方根或两数四则算式，例如「用计算器算 10÷6，保留三位小数」。未使用模型代算。";
        if (!root.Success && matches.Count == 0) throw new InvalidOperationException(hint);
        var m = root.Success ? root : matches[0];
        var suffix = text[(m.Index + m.Length)..];
        if (Regex.IsMatch(text[..m.Index], @"(?:[\d.+\-*/×÷^%]|\d,)\s*$") ||
           Regex.IsMatch(suffix, @"^\s*(?:[.+\-*/×÷^%]|[加减乘除]\s*\d|,\d)"))
            throw new InvalidOperationException(hint);
        var a = m.Groups["a"].Value;
        var b = m.Groups["b"].Value;
        if (a.Length > 14 || b.Length > 14) throw new InvalidOperationException("单个操作数最多 14 个字符。");
        char op = root.Success ? '√' : m.Groups["op"].Value[0] switch { '+' or '加' => '+', '-' or '减' => '-', '乘' or '*' or '×' or 'x' or 'X' => '×', _ => '÷' };
        var extra = Regex.Match(suffix, @"(?:同时|接着|最后|然后|再|并且|并|[。;,])\s*(?:在后面|在末尾|加上|附上|补充|输出|追加|换行|写上|写出|列出|加上当前).*", RegexOptions.Singleline);
        var main = extra.Success ? text[..(m.Index + m.Length + extra.Index)] : text;
        if (Expression.Matches(main).Count != (root.Success ? 0 : 1) || Root.Matches(main).Count != (root.Success ? 1 : 0))
            throw new InvalidOperationException(hint);
        int? places = null;
        var fmt = Precision.Match(main);
        if (fmt.Success)
        {
            var raw = fmt.Groups["places"].Value.Replace("两", "二");
            places = int.TryParse(raw, out int n) ? n : "零一二三四五六七八九十".IndexOf(raw, StringComparison.Ordinal);
            if (places is < 0 or > 12) throw new InvalidOperationException("可保留 0 到 12 位小数。");
        }
        else if (text.Contains("小数") || text.Contains("保留")) throw new InvalidOperationException("请明确小数位数，例如「保留 3 位小数」。");
        bool write = Regex.IsMatch(text, "输入|写入|写回|写到|写进|填入|填写|追加|粘贴|输出到|记录到|放到|打到|复制到|记事本|练习场");
        return new(a, op, b, places, write, Regex.IsMatch(main, "末尾|追加|最后面|结尾"), extra.Value);
    }
    public string Format(decimal value) => Places is int p ?
        Math.Round(value, p, MidpointRounding.AwayFromZero).ToString("F" + p, CultureInfo.InvariantCulture) :
        value.ToString(CultureInfo.InvariantCulture);
    public string Formula => Operator == '√' ? "√" + Left : $"{Left} {Operator} {Right}";
    public IEnumerable<string> Buttons()
    {
        foreach (char c in Left + Operator + Right + "=")
            yield return c switch
            {
                '√' => "squareRootButton",
                '.' => "decimalSeparatorButton",
                '+' => "plusButton",
                '-' => "minusButton",
                '×' => "multiplyButton",
                '÷' => "divideButton",
                '=' => "equalButton",
                _ => $"num{c}Button"
            };
    }
}

// On Windows 11 the top-level frame often belongs to ApplicationFrameHost.
// Identify the calculator by the owner of its result element, not its localized title.
internal static class Calculator
{
    static UI? Field(Target t, string id) => UI.FromHandle(t.Handle).FindFirst(TreeScope.Descendants,
        new PropertyCondition(UI.AutomationIdProperty, id));
    public static bool Candidate(Target t) => t.Process.ToLowerInvariant() is "applicationframehost" or "calculatorapp" or "calculator";
    public static bool IsCalculator(Target t)
    {
        if (!Candidate(t) || Pid(t.Handle) != t.Pid) return false;
        var display = Field(t, "CalculatorResults");
        if (display == null) return false;
        using var owner = Process.GetProcessById(display.Current.ProcessId);
        return owner.ProcessName.ToLowerInvariant() is "calculatorapp" or "calculator";
    }
    public static async Task<Target> Launch(CancellationToken ct)
    {
        var before = Native.Windows().Select(t => t.Handle).ToHashSet();
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "calc.exe")) { UseShellExecute = false };
        info.Environment.Remove("DEEPSEEK_API_KEY");
        using var proc = Process.Start(info);
        for (int i = 0; i < 50; i++)
        {
            await Task.Delay(110, ct);
            foreach (var w in Native.Windows().Where(t => !before.Contains(t.Handle) && Candidate(t)))
            {
                if (await Task.Run(() => IsCalculator(w), ct).WaitAsync(TimeSpan.FromSeconds(2), ct)) return w;
            }
        }
        throw new InvalidOperationException("没有找到新开的 Windows 计算器，请先切到标准模式。");
    }

    static string Clean(string text) => Regex.Replace(text, @"[\s\p{Cf}]", "").Replace('−', '-')
        .Replace("Minus(", "-", StringComparison.OrdinalIgnoreCase).Replace("Minus", "-", StringComparison.OrdinalIgnoreCase)
        .Replace("负", "-").Replace("减", "-");
    static decimal ParseDisplay(string text)
    {
        var number = Regex.Match(Clean(text), @"[-+]?[0-9][0-9.,']*(?:[Ee][+-]?[0-9]+)?$");
        if (!number.Success || !decimal.TryParse(number.Value, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.CurrentCulture, out var result)
            || result == 0 && Regex.IsMatch(number.Value.Split('E', 'e')[0], "[1-9]"))
            throw new InvalidOperationException("计算器未显示有效数字，请检查算式。未写入。");
        return result;
    }
    static decimal? Result(Target t, Calculation task)
    {
        var expression = Clean(Field(t, "CalculatorExpression")?.Current.Name ?? "");
        if (!expression.EndsWith('=')) return null;
        if (task.Operator == '√')
        {
            var sqrt = Regex.Match(expression, @"√\((?<value>[0-9.,']+)\)=$");
            if (!sqrt.Success || ParseDisplay(sqrt.Groups["value"].Value) != decimal.Parse(task.Left, CultureInfo.InvariantCulture))
                throw new InvalidOperationException("计算器中的根号算式与要求不同，未写入。");
            return ParseDisplay(Field(t, "CalculatorResults")?.Current.Name ?? "");
        }
        var parts = expression[..^1].Split(task.Operator);
        if (parts.Length != 2 || ParseDisplay(parts[0]) != decimal.Parse(task.Left, CultureInfo.InvariantCulture) ||
            ParseDisplay(parts[1]) != decimal.Parse(task.Right, CultureInfo.InvariantCulture))
            throw new InvalidOperationException("计算器显示的算式与指令不同，未写入。");
        return ParseDisplay(Field(t, "CalculatorResults")?.Current.Name ?? "");
    }
    public static async Task<string> Execute(Target t, Calculation task, PointerWindow pointer, Action<string> status, Action pressed, CancellationToken ct)
    {
        t.Guard(ct);
        var (view, buttons) = await Task.Run(() =>
        {
            if (!IsCalculator(t)) throw new InvalidOperationException("无法验证 Windows 计算器。");
            var screen = Desktop.Inspect(t, ct);
            var map = screen.Items.Where(x => x.Role == "Button").GroupBy(x => x.Element.Current.AutomationId)
                .ToDictionary(g => g.Key, g => g.First());
            return (screen, map);
        }, ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
        var keys = task.Buttons().Prepend("clearButton").ToArray();
        if (!buttons.ContainsKey("percentButton") || keys.Any(k => !buttons.ContainsKey(k)))
            throw new InvalidOperationException("请把 Windows 计算器切换到标准模式，确保按键可见。");
        status("计算器 · " + task.Formula);
        foreach (var key in keys)
        {
            t.Guard(ct);
            if (Bounds(t.Handle) != view.Bounds) throw new InvalidOperationException("计算器窗口移动，已停止。");
            var button = buttons[key];
            await pointer.Move(button.Rect.Center, view.Bounds, ct);
            await pointer.Click(t, button, ct);
            pressed();
        }
        for (int i = 0; i < 10; i++)
        {
            t.Guard(ct);
            var value = await Task.Run(() => Result(t, task), ct).WaitAsync(TimeSpan.FromSeconds(2), ct);
            t.Guard(ct);
            if (value.HasValue) return task.Format(value.Value);
            await Task.Delay(80, ct);
        }
        throw new InvalidOperationException("计算器未返回已完成的算式，请检查是否除以零。未写入。");
    }
    internal static void CloseTestWindow(Target t)
    {
        if (IsCalculator(t) && UI.FromHandle(t.Handle).TryGetCurrentPattern(WindowPattern.Pattern, out var p))
            ((WindowPattern)p).Close();
    }
}
