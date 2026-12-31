using System.Windows;
using Microsoft.Win32;

namespace OpenSkydive;

internal static class UiLang
{
    const string Key = @"HKEY_CURRENT_USER\Software\OpenSkydive.Win";
    internal static bool English { get; private set; }
    internal static string Pick(string zh, string en) => English ? en : zh;
    internal const string CardinalWords = "one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve";
    static readonly string[] Cardinals = CardinalWords.Split('|');
    internal static int? Cardinal(string value)
    {
        var index = Array.IndexOf(Cardinals, value.ToLowerInvariant());
        return index >= 0 ? index + 1 : null;
    }
    internal static string Tag => English ? "en-US" : "zh-CN";
    internal static string ModelInstruction => English ?
        "The interface is English. Understand instructions and follow-ups in either language. Match intent to actual controls across languages. For all user-facing answers, clarifications, summaries and evidence use English unless the user specifies another language. This overrides earlier language examples. Preserve literal text to enter, proper names, UI labels, titles, identifiers, quoted content, and JSON keys and enum values exactly. Never translate an action into an additional action." :
        "用户界面为简体中文。理解中英文指令和跨语言控件。回答、澄清、简报和结果依据使用简体中文，用户另有语言要求时遵从。保留指定输入内容、专有名称、控件原名、标识符和 JSON 字段及枚举原值。";

    internal static void Initialize(bool developer)
    {
        bool english = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "zh" && !developer;
        if (!developer)
            try { if (Registry.GetValue(Key, "Language", null) is string saved) english = saved == "en-US"; } catch (System.Security.SecurityException) { }
        Set(english, false);
    }
    internal static bool Set(bool english, bool persist)
    {
        English = english;
        if (Application.Current?.Dispatcher.CheckAccess() == true)
            foreach (var (id, zh, en) in Labels) Application.Current.Resources[id] = Pick(zh, en);
        if (persist)
            try { Registry.SetValue(Key, "Language", Tag); }
            catch { return false; }
        return true;
    }

    // Keep the original diagnostic available in the tooltip, including native messages.
    internal static string Diagnostic(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return Pick("应用没有返回错误详情，任务未完成。", "Task incomplete. The app returned no error details.");
        if (!English || !message.Any(c => c is >= '\u4e00' and <= '\u9fff')) return message;
        return message switch
        {
            "输入框已有草稿，已保留，未发送。" => "Existing draft preserved. Nothing sent.",
            "已停止，目标窗口失去焦点。" => "Stopped. The target window lost focus.",
            "已停止，前台已切换到其他窗口。" => "Foreground window changed. Stopped.",
            "目标被遮挡或裁切，尚未点击。" => "Target hidden or clipped. No click sent.",
            "无法确认控件的可见位置，请检查弹窗或遮挡。" => "Control location unverified. Check for dialogs or obstructions.",
            "未定位到指定的现有窗口，未启动新应用。" => "Existing window not found. No app launched.",
            "没找到应用，试试其他名称。" => "App not found. Try another name.",
            "无法及时检查密码框，未发送截图。" => "Password check timed out. No screenshot sent.",
            "仅剩一个标签页，关闭会退出该窗口，已保留。" => "Kept the last tab to avoid closing the window.",
            "无法完整识别算式。请按运算顺序写出数字和加减乘除，未写入。" => "Could not parse the whole expression. Use numbers and arithmetic symbols.",
            _ when message.Contains("密码") => "Unable to verify a safe input or capture. Check for password fields.",
            _ when message.Contains("超时") => "Timed out. Check the result before retrying.",
            _ when message.Contains("模型") => "Model response could not be applied. Check the model and task.",
            _ when message.Contains("收件人") => "Recipient could not be verified. Check the chat.",
            _ when message.Contains("标签") => "Could not verify the target tab. Check the tab strip.",
            _ when message.Contains("文档") => "Document state could not be verified. Check the editor.",
            _ when message.Contains("截图") || message.Contains("画面") => "Screen verification failed. Check visibility and vision settings.",
            _ when message.Contains("控件") || message.Contains("点击") => "Could not verify the control or click. Check the target.",
            _ when message.Contains("窗口") => "Window verification failed. Check focus and visibility.",
            _ when message.Contains("输入") => "Could not verify the input. Check the field before retrying.",
            _ when message.Contains("计算器") => "Check Calculator and the expression.",
            _ => "Task incomplete. Hover for diagnostic details."
        };
    }

    internal static readonly (string Id, string Chinese, string English)[] Labels = [
        ("UiModel", "模型服务", "Model service"),
        ("UiCollapseSettings", "收起设置", "Hide settings"),
        ("UiFindLocal", "查找本机模型", "Find local models"),
        ("UiService", "API 服务", "API provider"),
        ("UiCompatible", "OpenAI 兼容服务 / 本机", "OpenAI-compatible / Local"),
        ("UiUrlHelp", "Base URL，通常以 /v1 结尾", "Base URL, usually ending in /v1"),
        ("UiModelId", "模型 ID", "Model ID"),
        ("UiTest", "测试连接", "Test connection"),
        ("UiVisionTest", "测试视觉", "Test vision"),
        ("UiVisionTestHelp", "只发送随机色块图，不截屏，可能计费。", "Sends a synthetic color chart, never a screenshot. May incur charges."),
        ("UiTestHelp", "发送一条简短的 JSON 测试请求，可能计费", "Send a small JSON test request. Your provider may charge for it."),
        ("UiSaveProfile", "保存到本机", "Save locally"),
        ("UiSaveHelp", "将当前配置和密钥用 Windows 用户账户加密保存", "Encrypt the profile and key with your Windows account"),
        ("UiClearProfile", "清除保存", "Clear saved profile"),
        ("UiVision", "控件不足时自动看图", "Use screenshots when controls are insufficient"),
        ("UiHide", "操作期间隐藏浮窗", "Hide the bar during tasks"),
        ("UiHideHelp", "默认避开操作点，连续操作时避开整个目标窗口。勾选后全程隐藏。按 Ctrl + Alt + Space 暂停并唤回。语音监听时仅避开操作点。", "The bar avoids individual actions or the entire window for continuous play. Enable to hide throughout. Press Ctrl + Alt + Space to pause and recall. During dictation only individual actions are cleared."),
        ("UiSystemDrag", "拖动与画布落笔时借用主鼠标 · 记住选择", "Use primary mouse for drags and canvas marks"),
        ("UiDragHelp", "用于拖动、画笔点按和单击填色。松开后归位，移动鼠标或按 Esc 可打断。", "Applies to drags, brush taps and fills. This setting persists. The pointer returns after release. Move it or press Esc to interrupt."),
        ("UiSystemMouse", "系统鼠标兼容模式 · 本次启动", "Full mouse compatibility · This session"),
        ("UiMouseHelp", "悬停展开菜单、拖动、双击、右键和滚轮可借用主鼠标，正常结束后归位。手动移动或按 Esc 会打断。", "Use the primary mouse for hovering, drags, double-clicks, right-clicks and scrolling. Move it or press Esc to interrupt."),
        ("UiAloud", "朗读语音提问的回复", "Read voice replies aloud"),
        ("UiManage", "管理记忆   ·   偏好与别称", "Manage memory   ·   Preferences and aliases"),
        ("UiPrivacy", "听写在本机完成。当前服务会收到近期对话、已启用的记忆和控件信息。自动视觉可能发送目标窗口截图。", "Dictation runs locally. The provider receives recent messages, enabled memories and control details. Vision can send window images."),
        ("UiAutoUpdate", "自动更新", "Auto-update"),
        ("UiUpdatesHelp", "后台检查并下载正式版，退出时安装。", "Download stable releases in the background and install on exit."),
        ("UiCheck", "检查更新", "Check for updates"),
        ("UiShortcuts", "Ctrl + Alt + Space  唤出或收起     ·     Esc  停止", "Ctrl + Alt + Space  Show or hide     ·     Esc  Stop"),
        ("UiChat", "对话", "Chat"),
        ("UiNew", "新对话", "New chat"),
        ("UiClearHelp", "清空本次对话", "Clear this conversation"),
        ("UiCollapse", "收起对话", "Hide chat"),
        ("UiEmpty", "还没有对话", "No messages yet"),
        ("UiIssue", "操作异常", "Task error"),
        ("UiPrompt", "指令或问题", "Instruction or question"),
        ("UiHint", "想让我做什么？", "What would you like me to do?"),
        ("UiMenuHelp", "对话、设置与窗口选项", "Chat, settings and window options"),
        ("UiMore", "更多选项", "More options"),
        ("UiVoiceHelp", "语音输入  ·  Ctrl + M", "Dictate  ·  Ctrl + M"),
        ("UiVoice", "语音输入", "Dictate"),
        ("UiSendHelp", "发送  ·  Enter    换行  ·  Shift + Enter", "Enter  Send    ·    Shift + Enter  New line"),
        ("UiSend", "发送", "Send"),
        ("UiAutoVision", "自动视觉", "Auto vision"),
        ("UiVisionHelp", "自动定位窗口，控件不足时才向当前服务 发送目标窗口截图。可在设置关闭。", "Choose windows automatically. Screenshots can be sent to your provider when needed. Change this in Settings."),
        ("UiChatHelp", "对话记录  ·  Ctrl + H", "Chat history  ·  Ctrl + H"),
        ("UiSettings", "设置", "Settings"),
        ("UiMinimize", "最小化", "Minimize"),
        ("UiQuit", "退出", "Quit"),
        ("UiCancel", "取消", "Cancel"),
        ("UiMemoryTitle", "OpenSkydive · 记忆管理", "OpenSkydive · Memory"),
        ("UiMemory", "长期记忆", "Long-term memory"),
        ("UiUseMemory", "在对话和操作中使用记忆", "Use memory in conversations and tasks"),
        ("UiMemoryPrivacy", "每行一条，可直接修改或删行。保存在本机，用 Windows 账户加密。启用后，全部条目会随任务发给当前模型。请勿填写敏感信息。", "One entry per line. Your Windows account encrypts these notes. When enabled, all entries go to your provider with requests. Avoid sensitive details."),
        ("UiExample", "例如\n我说的小蓝指的是 Microsoft Edge\n默认用中文简短回复", "Examples\nWhen I say “Blue”, I mean Microsoft Edge.\nKeep answers short and in English."),
        ("UiNotes", "长期记忆，每行一条", "Long-term memory, one entry per line"),
        ("UiClear", "清空内容", "Clear all"),
        ("UiSave", "保存", "Save"),
        ("UiStop", "Esc  停止", "Esc  Stop"),
    ];
}
