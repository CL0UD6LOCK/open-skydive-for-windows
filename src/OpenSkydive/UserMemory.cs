using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;

namespace OpenSkydive;

internal sealed record MemoryData(bool Enabled, string[] Notes);

internal sealed class UserMemory(string? file = null)
{
    readonly string path = file ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OpenSkydive", "memory.dat");
    internal MemoryData Data { get; private set; } = new(true, []);
    internal bool ReadFailed { get; private set; }
    internal string[] Context => Data.Enabled ? Data.Notes : [];

    internal UserMemory Load()
    {
        try
        {
            if (File.Exists(path))
            {
                var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
                Data = JsonSerializer.Deserialize<MemoryData>(bytes) ?? throw new JsonException();
                if (Data.Notes == null || Data.Notes.Any(string.IsNullOrWhiteSpace)) throw new JsonException();
            }
            ReadFailed = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            Data = new(false, []);
            ReadFailed = true;
        }
        return this;
    }

    internal void Save(bool enabled, IEnumerable<string> entries)
    {
        if (ReadFailed) throw new InvalidOperationException(UiLang.Pick("无法读取已有记忆，未覆盖原文件。", "Cannot read memory. Original file preserved."));
        string[] notes = entries.Select(s => s.Trim()).Where(s => s.Length != 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (notes.Length > 32 || notes.Any(s => s.Length > 160 || s.Any(char.IsControl)) || notes.Sum(s => s.Length) > 2400)
            throw new InvalidOperationException(UiLang.Pick("最多 32 条，每条 160 字，总计 2400 字。", "Up to 32 entries, 160 characters each and 2,400 total."));
        if (notes.Any(s => Regex.IsMatch(s, @"(?i)sk-[a-z0-9_-]{12,}|(?:密码|密钥|验证码|password|api[ _-]?key|token)\s*(?:是|为|[:=：]|\s+\S)")))
            throw new InvalidOperationException(UiLang.Pick("请勿将密码、密钥或验证码存入记忆。", "Keep passwords, keys and verification codes out of memory."));
        var next = new MemoryData(enabled, notes);
        var encrypted = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(next), null, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, encrypted);
            File.Move(temp, path, true);
            Data = next;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    // Explicit local commands do not enter model history. Edits and deletions
    // can therefore take effect on the very next request.
    internal string? Command(string goal)
    {
        var command = goal.Trim().TrimEnd('.', '。').ToLowerInvariant();
        if (command is "enable memory" or "disable memory" or "turn memory on" or "turn memory off" or "停用记忆" or "关闭记忆" or "启用记忆" or "开启记忆")
        {
            Save(command is "enable memory" or "turn memory on" or "启用记忆" or "开启记忆", Data.Notes);
            return Data.Enabled ? UiLang.Pick("已启用长期记忆。", "Memory enabled.") : UiLang.Pick("已停用长期记忆，已保存的条目仍保留。", "Memory disabled. Saved entries are retained.");
        }
        var match = Regex.Match(goal, @"(?i)^(?:(?:please\s+)?remember\b(?:\s+that\b)?|(?:请)?(?:帮我)?(?:长期)?记住)[：:,，\s]*(.+)$", RegexOptions.Singleline);
        if (!match.Success || goal.EndsWith('？') || goal.EndsWith('?') || goal is "记住了吗" or "记住了么") return null;
        string note = match.Groups[1].Value.Trim();
        if (note.Length == 0 || note is "：" or ":") throw new InvalidOperationException(UiLang.Pick("请在“记住”后面写下偏好或别称。", "Enter a preference or alias after “remember”."));
        Save(Data.Enabled, [.. Data.Notes, note]);
        return Data.Enabled ? UiLang.Pick("已记住。新对话也会随请求发给当前模型。输入“管理记忆”可修改或停用。", "Saved. Enabled memories go to the provider even in new chats. Type “manage memory” to edit or disable.") : UiLang.Pick("已保存。记忆目前已停用。", "Saved. Memory is currently off.");
    }
}

public partial class MainWindow
{
    readonly UserMemory memory = new UserMemory().Load();

    void EditMemory(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        new MemoryWindow(memory) { Owner = this }.ShowDialog();
    }

    bool LocalMemory(string goal)
    {
        if (goal.Trim().TrimEnd('.', '。').ToLowerInvariant() is "manage memory" or "my memory" or "edit memory" or "show memory" or "clear memory" or "delete memory" or "管理记忆" or "记忆管理" or "查看记忆" or "我的记忆" or "编辑记忆" or "清空记忆" or "删除记忆" or "技能库" or "管理技能" or "manage skills" or "skills")
        {
            Goal.Clear();
            EditMemory(this, new RoutedEventArgs());
            return true;
        }
        try
        {
            if (memory.Command(goal) is not { } reply) return false;
            Goal.Clear();
            ClearFailure();
            Message(reply, false);
            SetConversation(true);
        }
        catch (Exception e) { Inform(e.Message, true); }
        return true;
    }
}
