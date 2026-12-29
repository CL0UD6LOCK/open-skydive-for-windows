using System.Globalization;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using System.Windows;
using System.Windows.Media;

namespace OpenSkydive;

internal static class Speech
{
    internal static SpeechRecognitionEngine Recognizer()
    {
        var available = SpeechRecognitionEngine.InstalledRecognizers();
        var language = available.FirstOrDefault(x => x.Culture.Name == "zh-CN")
            ?? available.FirstOrDefault(x => x.Culture.TwoLetterISOLanguageName == CultureInfo.CurrentUICulture.TwoLetterISOLanguageName)
            ?? available.FirstOrDefault() ?? throw new InvalidOperationException("请在 Windows 语言设置中安装语音识别包。");
        var engine = new SpeechRecognitionEngine(language);
        try
        {
            engine.LoadGrammar(new DictationGrammar());
            if (language.Culture.TwoLetterISOLanguageName == "zh")
            {
                var interrupt = new GrammarBuilder { Culture = language.Culture };
                interrupt.Append(new Choices("停止", "停一下", "停止操作", "取消任务", "暂停"));
                engine.LoadGrammar(new Grammar(interrupt));
            }
            engine.EndSilenceTimeout = TimeSpan.FromMilliseconds(520);
            engine.EndSilenceTimeoutAmbiguous = TimeSpan.FromMilliseconds(780);
            return engine;
        }
        catch { engine.Dispose(); throw; }
    }
    internal static SpeechSynthesizer Speaker()
    {
        var speaker = new SpeechSynthesizer();
        var chinese = speaker.GetInstalledVoices().FirstOrDefault(v => v.Enabled && v.VoiceInfo.Culture.Name == "zh-CN");
        if (chinese != null) speaker.SelectVoice(chinese.VoiceInfo.Name);
        return speaker;
    }
    internal static bool IsStop(string text) =>
        text.Trim(' ', '。', '！', '!', '，', '.', '?', '？').ToLowerInvariant() is
            "停" or "停止" or "停下" or "停一下" or "停止操作" or "暂停" or "取消" or "取消任务" or "别动" or "stop";
}

public partial class MainWindow
{
    SpeechRecognitionEngine? listener;
    SpeechSynthesizer? speaker;
    bool startingVoice, spokenDraft, voiceTurn;
    int voiceEpoch;
    Hud? activeHud;
    bool Listening => listener != null;
    void ShowVoice(bool on)
    {
        VoiceBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Mic.Background = on ? (Brush)FindResource("Blue") : new SolidColorBrush(Color.FromArgb(165,255,255,255));
        Mic.Foreground = on ? Brushes.White : Brushes.RoyalBlue;
        Mic.ToolTip = on ? "结束听写，保留文字" : "语音输入  ·  Ctrl + M";
        Level.Value = 0;
        CancelVoice.Content = "结束";
        Level.Visibility = Visibility.Visible;
    }
    async void Voice_Click(object sender, RoutedEventArgs e)
    {
        if (Listening || startingVoice) { EndVoice(); return; }
        if (Busy) PauseForEdit();
        StopSpeech();
        Goal.Focus();
        Settings.Visibility = Visibility.Collapsed;
        ClearFailure();
        Notice.Visibility = Visibility.Collapsed;
        ShowVoice(true);
        VoiceState.Text = "正在启动本机听写…";
        var epoch = ++voiceEpoch;
        startingVoice = true;
        try
        {
            var engine = await Task.Run(Speech.Recognizer);
            if (epoch != voiceEpoch || !IsActive) { engine.Dispose(); if (epoch == voiceEpoch) EndVoice(); return; }
            Listen(engine);
            VoiceState.Text = "正在听  ·  发送后可以说“停止”或补充要求";
        }
        catch (Exception ex)
        {
            if (epoch != voiceEpoch) return;
            EndVoice();
            Inform(ex is InvalidOperationException && ex.Message.StartsWith("请在 Windows")
                ? ex.Message : "无法开启听写。请检查麦克风权限、默认输入设备和 Windows 语音包。", true);
        }
        finally { if (epoch == voiceEpoch) startingVoice = false; }
    }
    internal void Listen(SpeechRecognitionEngine engine, System.IO.Stream? sample = null)
    {
        listener = engine;
        void Post(Action action) => Dispatcher.InvokeAsync(() => { if (listener == engine) action(); });
        engine.AudioLevelUpdated += (_, a) => Post(() => Level.Value = a.AudioLevel);
        engine.SpeechHypothesized += (_, a) => Post(() =>
        {
            var text = a.Result.Text;
            if (Busy && Speech.IsStop(text)) { Intervene(text); return; }
            if (Busy && !IsVisible) activeHud?.Status("正在听  ·  " + text);
            else VoiceState.Text = "正在听  ·  " + text;
        });
        engine.SpeechRecognized += (_, a) => Post(() => Intervene(a.Result.Text));
        engine.SpeechRecognitionRejected += (_, _) => Post(() => VoiceState.Text = "没听清，请再说一次");
        engine.RecognizeCompleted += (_, a) => Post(() =>
        {
            EndVoice();
            if (a.Error != null) Inform("听写中断，请检查麦克风和设备权限。", true);
        });
        if (sample == null) engine.SetInputToDefaultAudioDevice();
        else engine.SetInputToWaveStream(sample);
        engine.RecognizeAsync(RecognizeMode.Multiple);
    }
    void Intervene(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        if (Speech.IsStop(text))
        {
            if (Busy || revisions.Count > 0) Stop();
            EndVoice();
            return;
        }
        if (Busy)
        {
            SubmitUpdate(text);
            return;
        }
        if (revisions.Count > 0 && Goal.Text.Length == 0 && !startingVoice)
        {
            Goal.Text = Limit(text);
            _ = Start();
            return;
        }
        var room = Goal.MaxLength - Goal.Text.Length + Goal.SelectionLength;
        if (room <= 0) { Inform("输入框已满，请先精简内容。"); return; }
        var start = Goal.SelectionStart;
        var part = text[..Math.Min(room, text.Length)];
        Goal.SelectedText = part;
        Goal.Select(start + part.Length, 0);
        Goal.ScrollToEnd();
        spokenDraft = true;
        VoiceState.Text = "正在听  ·  确认后发送，执行中可说“停止”";
    }
    string Limit(string text) => text[..Math.Min(text.Length, Goal.MaxLength)];
    void EndVoice()
    {
        voiceEpoch++;
        startingVoice = false;
        var old = listener;
        listener = null;
        ShowVoice(false);
        if (old == null) return;
        try { old.RecognizeAsyncCancel(); }
        catch (InvalidOperationException) { }
        old.Dispose();
    }
    void CancelVoice_Click(object sender, RoutedEventArgs e) { EndVoice(); StopSpeech(); }
    void StopSpeech()
    {
        var old = speaker;
        speaker = null;
        if (old == null) return;
        old.SpeakAsyncCancelAll();
        old.Dispose();
        VoiceBar.Visibility = Visibility.Collapsed;
    }
    void ReadReply(string text)
    {
        if (!voiceTurn || ReadAloud.IsChecked != true) return;
        EndVoice();
        try
        {
            speaker = Speech.Speaker();
            speaker.SetOutputToDefaultAudioDevice();
            speaker.SpeakCompleted += (s, _) => Dispatcher.InvokeAsync(() => { if (speaker == s) StopSpeech(); });
            VoiceBar.Visibility = Visibility.Visible;
            Level.Visibility = Visibility.Collapsed;
            CancelVoice.Content = "停止朗读";
            VoiceState.Text = "正在朗读  ·  Esc 停止";
            speaker.SpeakAsync(text[..Math.Min(1500, text.Length)]);
        }
        catch { StopSpeech(); Inform("语音播放不可用，请检查 Windows 语音和输出设备。", true); }
    }
}
