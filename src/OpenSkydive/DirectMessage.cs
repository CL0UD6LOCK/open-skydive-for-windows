using System.Text.RegularExpressions;

namespace OpenSkydive;

// Scope is derived from this turn only. A message on screen, prior turns
// and a planner-supplied name cannot grant permission to send.
internal sealed record DirectMessage(string To, string Content)
{
    // Keep quoted names literal, including words that could start a verb phrase.
    const string Name = """(?<to>“[^“”\r\n]{1,40}”|「[^「」\r\n]{1,40}」|"[^"\r\n]{1,40}"|[^“”「」"，,。！!？?、：:\r\n]{1,40}?)""";
    const string SendVerb = @"\s*(?:(?:[，,]\s*)?(?:随便|随机|随意|任意)地?\s*)?(?:发送|发|传送)";
    static readonly Regex Request = new(
        @"(?:给|向|对着|对)\s*" + Name + SendVerb + @"\s*[:：]?\s*(?<body>.+)$" +
        @"|(?:发送给|发给|发送到|发到)\s*" + Name + @"(?:[：:,，\s]+)(?<body>.+)$" +
        @"|(?:把|将)(?<body>.+?)(?:发送给|发给|发到)" + Name + @"[。！!]*$" +
        @"|\bsend\s+(?<body>.+?)\s+to\s+" + Name + @"[.!]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Exclude = new(@"不要|不发|禁止|别发|先别|暂不|草稿|如何|怎么|能否|群发|转账|红包|付款|支付|删除|密码|验证码|附件|上传|转发|\b(don't|not|never|avoid|cancel|draft|delete|pay|password|upload|forward|how|why|attachment|passcode|secret|verification code)\b", RegexOptions.IgnoreCase);

    internal static DirectMessage? Parse(string goal)
    {
        if (Exclude.IsMatch(goal) || Regex.IsMatch(goal, @"别给|别向|不想|不许|不可以|不必|不用发|请问|能不能|该不该|^[^，。]*[？?]")) return null;
        var match = Request.Match(goal);
        if (!match.Success) return null;
        var to = match.Groups["to"].Value.Trim(' ', '“', '”', '"', '「', '」');
        var body = match.Groups["body"].Value.Trim(' ', '。', '！', '!');
        if (Regex.IsMatch(to, @"(?i)^(?:them|her|him|everyone|all|anyone|somebody|a friend)$") || to is "" or "联系人" or "他" or "她" or "他们" or "对方" or "所有人" or "朋友" ||
            body.Length == 0 || Regex.IsMatch(body, @"^(?:个|一个|一条)?(?:消息|信息|文件|附件)$|文件|文档|压缩包|通讯录|银行卡|私钥|密钥")) return null;
        return new(to, body);
    }

    internal bool Matches(Step step) => To.Equals(step.Recipient?.Trim(), StringComparison.OrdinalIgnoreCase);
    internal static bool IsSendLabel(string label) =>
        Regex.IsMatch(label.Trim(), @"^(发送|发出|send)(\s*[(（].{1,18}[)）])?$", RegexOptions.IgnoreCase);

    internal bool Allows(Step step, string label)
    {
        if (step.Chat is not ("navigate" or "compose" or "send")) return false;
        if (step.Chat != "navigate" && !Matches(step)) return false;
        if (step.Op is "click" or "point") return !IsSendLabel(label) || step.Chat == "send";
        if (step.Op == "key") return step.Chat == "send" && step.Key.Equals("enter", StringComparison.OrdinalIgnoreCase);
        return false;
    }
}
