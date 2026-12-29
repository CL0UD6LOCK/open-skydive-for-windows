using System.Globalization;
using System.Text.RegularExpressions;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal sealed class Agent(IPlanner planner, Action<string> status, Func<string, bool> approve)
{
    static readonly Regex Sensitive = new("发送|发布|提交|删除|清空|移除|覆盖|确认订单|付款|支付|购买|登录|授权|安装|上传|共享|转账|保存|注销|退出|关闭|格式化|\\b(send|post|submit|delete|discard|pay|buy|purchase|upload|publish|sign in|install|save|remove|erase|share|close|reset)\\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public int Count { get; private set; }
    internal static void Validate(Plan plan, Snapshot screen, List<string> history)
    {
        if (!string.IsNullOrWhiteSpace(plan.Problem)) throw new InvalidOperationException("无法继续 · " + plan.Problem[..Math.Min(plan.Problem.Length, 140)]);
        if (plan.Actions is null || plan.Actions.Length > 10 || history.Count + plan.Actions.Length > 20 ||
           (plan.Actions.Length == 0 && (history.Count == 0 || !plan.Finish))) throw new InvalidOperationException("没有可安全执行的动作。");
        foreach (var s in plan.Actions)
        {
            if (s == null) throw new InvalidOperationException("模型动作为空。");
            switch (s.Op)
            {
                case "click": screen.Get(s.Id); break;
                case "type" when screen.Get(s.Id).Editable && s.Text is { Length: > 0 and <= 1500 } &&
                    !s.Text.Any(c => char.IsControl(c) && c != '\n' && c != '\r'):
                    break;
                case "key" when s.Key != null && Keys.ContainsKey(s.Key): break;
                default: throw new InvalidOperationException("模型返回了不支持的动作，本轮已取消。");
            }
        }
    }
    static async Task<T> Read<T>(Func<T> task, CancellationToken ct) => await Task.Run(task, ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
    internal static async Task SendText(Target target, ControlRef item, string text, CancellationToken ct)
    {
        string value = text.Replace("\r\n", "\n").Replace('\r', '\n');
        for (int i = 0; i < value.Length;)
        {
            await Read(() => { Desktop.CheckKeyboard(target, item, ct); return true; }, ct);
            target.Guard(ct);
            if (value[i] == '\n') { Key("enter"); i++; }
            else
            {
                int start = i;
                // WinUI Notepad can repeat the final VK_PACKET when a batch is queued at once.
                i += StringInfo.GetNextTextElementLength(value.AsSpan(i));
                Text(value[start..i]);
            }
            await Task.Delay(18, ct);
        }
    }
    public async Task Run(Target target, string goal, CancellationToken ct)
    {
        List<string> history = [];
        var pointer = new PointerWindow();
        try
        {
            for (int round = 0; round < 5; round++)
            {
                status("读取前台控件");
                var view = await Read(() => Desktop.Inspect(target, ct), ct);
                if (view.Items.Count == 0) throw new InvalidOperationException("没有找到可操作的控件。可先试试练习场。");
                status("DeepSeek 正在规划");
                var plan = await planner.Next(goal, target, view, history, ct);
                target.Guard(ct);
                Validate(plan, view, history);
                foreach (var s in plan.Actions)
                {
                    target.Guard(ct);
                    if (Bounds(target.Handle) != view.Bounds) throw new InvalidOperationException("窗口位置已改变，请重新下达指令。");
                    var control = s.Op == "key" ? null : view.Get(s.Id);
                    var label = control == null ? s.Key : string.IsNullOrEmpty(control.Name) ? control.Role : control.Name;
                    var msg = s.Op switch { "click" => "点按 " + label, "type" => "输入到 " + label, _ => "按键 " + label };
                    var risk = s.Op == "key" && s.Key.ToLowerInvariant() is "enter" or "ctrl+s" or "ctrl+z" or "backspace"
                        || s.Op == "click" && Sensitive.IsMatch(label) || s.Op == "type" && (s.Text.Contains('\n') || s.Text.Contains('\r'));
                    if (risk)
                    {
                        pointer.Hide();
                        if (!approve(msg)) throw new OperationCanceledException();
                        await target.Activate(ct);
                        target.Guard(ct);
                    }
                    status($"{history.Count + 1}  ·  {msg}");
                    if (control != null)
                    {
                        await pointer.Move(control.Rect.Center, view.Bounds, ct);
                        await pointer.Click(target, control, ct);
                        if (s.Op == "type") await SendText(target, control, s.Text, ct);
                    }
                    else
                    {
                        await Read(() => { Desktop.CheckKeyboard(target, null, ct); return true; }, ct);
                        target.Guard(ct); Key(s.Key);
                    }
                    Count++;
                    history.Add(msg + (s.Op == "type" ? $"（已输入 {s.Text.Length} 字符）" : ""));
                    await Task.Delay(90, ct);
                }
                if (plan.Finish) return;
                await Task.Delay(200, ct);
            }
            throw new InvalidOperationException("已达到 5 轮上限，请检查目标窗口。");
        }
        finally { pointer.Close(); }
    }
}
