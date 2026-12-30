using System.Text.RegularExpressions;

namespace OpenSkydive;

// Scope is derived from this turn only. A message on screen, prior turns
// and a planner-supplied name cannot grant permission to send.
internal sealed record DirectMessage(string To, string Content)
{
    // The category is part of the user's request, not a property of the
    // picker button (many apps put stickers and emoji behind the same icon).
    public string Kind => Content.StartsWith('“') || Content.StartsWith('"') || Content.StartsWith('「') ? "text" :
        Regex.IsMatch(Content, @"表情包|贴纸|貼圖|\bstickers?\b", RegexOptions.IgnoreCase) ? "sticker" :
        Regex.IsMatch(Content, @"表情|\bemojis?\b|\bemoticons?\b", RegexOptions.IgnoreCase) ? "emoji" : "text";

    internal static bool IsSubmitFollowup(string goal) => Regex.IsMatch(goal.Trim(),
        @"^(?:(?:请|帮我|直接|现在|继续)?(?:点击?|按下?)?(?:发送|发出去|发出)(?:按钮)?[啊呀吧呢]?|(?:please )?(?:(?:click|press) )?send(?: it)?(?: now)?)[!！。.]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal string Body(string proposed, DateTimeOffset now)
    {
        // Resolve a clock request at composition, not at task planning time.
        var stamp = (Content.Contains("毫秒") ? now.ToUnixTimeMilliseconds() : now.ToUnixTimeSeconds()).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (Regex.IsMatch(Content, @"^(?:一个|个|一条)?(?:当前|现在|此刻)?的?(?:毫秒(?:级)?)?时间戳$|^(?:(?:a|the) )?(?:current )?(?:unix )?timestamp$", RegexOptions.IgnoreCase))
            return stamp;
        if (Regex.IsMatch(Content, @"^(?:一个|个|一条)?(?:当前|现在|此刻)的?(?:本地)?时间$|^(?:the )?current time$", RegexOptions.IgnoreCase))
            return now.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        if (Content is ['“', .., '”'] or ['"', .., '"'] or ['「', .., '」']) proposed = Content[1..^1];
        else proposed = proposed.Replace("{{timestamp}}", stamp).Replace("{{time}}", now.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
        if (string.IsNullOrWhiteSpace(proposed) || proposed.Length > 4096 || proposed.Any(char.IsControl))
            throw new InvalidOperationException(UiLang.Pick("消息正文必须是单行，未按回车。", "Message must be a single line. No Enter key sent."));
        return proposed;
    }

    internal bool CanPick(Step action, string label)
    {
        if (Kind == "text" || action.Op is not ("click" or "point") || IsSendLabel(label) || IsSendLabel(action.Text)) return false;
        var name = label + " " + action.Text;
        if (Kind == "sticker" && Regex.IsMatch(name, @"emojis?|普通表情|系统表情|默认表情|表情符号|^\s*(?:[\ud83c-\ud83e][\udc00-\udfff]\s*)+$", RegexOptions.IgnoreCase))
            return false;
        if (action.Purpose != null) return action.Purpose == Kind;
        return Regex.IsMatch(name, Kind == "sticker" ? @"表情包|贴纸|貼圖|\bstickers?\b" : @"表情(?!包)|\bemojis?\b", RegexOptions.IgnoreCase);
    }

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

    // Use an explicitly separated payload only to repair a missing field.
    // Requests for generated text still need a proposed body.
    internal string? Literal(string goal)
    {
        if (Content is ['“', .., '”'] or ['"', .., '"'] or ['「', .., '」']) return Content;
        var match = Request.Match(goal);
        var start = match.Groups["body"].Index;
        if (start == 0 || Content.Length > 4096 || Content.Any(char.IsControl)) return null;
        var prefix = goal[..start].TrimEnd();
        if (prefix.EndsWith('：') || prefix.EndsWith(':')) return Content;
        return char.IsWhiteSpace(goal[start - 1]) && Regex.IsMatch(prefix, @"(?:发送|发|传送)$") &&
            !Regex.IsMatch(Content, @"^(?:一个|一条|一段|一篇|一首|个|随便|随机|帮我|写个)") ? Content : null;
    }

    internal bool Matches(Step step) => To.Equals(step.Recipient?.Trim(), StringComparison.OrdinalIgnoreCase);
    internal static bool IsSendLabel(string? label) => label != null &&
        Regex.IsMatch(label.Trim(), @"^&?(?:发[送出]|傳送|發送|发送消息|send(?:\s*message)?)(\s*[(（].{1,18}[)）])?$", RegexOptions.IgnoreCase);

    // A native provider can expose a keyboard mnemonic that UIA omits.
    // Do not relax target identity for any other action or for unrelated labels.
    internal static bool SameSubmitLabel(Step step, string a, string b) =>
        step is { Chat: "send", Purpose: "submit" } && IsSendLabel(a) && IsSendLabel(b) &&
        Caption(a).Equals(Caption(b), StringComparison.OrdinalIgnoreCase);

    static string Caption(string value) =>
        Regex.Replace(value.Trim().TrimStart('&'), @"\s*[(（][^()（）]{1,18}[)）]$", "");

    internal bool Allows(Step step, string label)
    {
        if (step.Chat is not ("navigate" or "compose" or "send")) return false;
        if (step.Chat != "navigate" && !Matches(step)) return false;
        if (step.Op is "click" or "point") return !IsSendLabel(label) || step.Chat == "send";
        if (step.Op == "key") return step.Chat == "send" && step.Key.Equals("enter", StringComparison.OrdinalIgnoreCase);
        return false;
    }
}
