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
        var language = available.FirstOrDefault(x => x.Culture.Name == UiLang.Tag)
            ?? available.FirstOrDefault(x => x.Culture.TwoLetterISOLanguageName == UiLang.Tag[..2])
            ?? throw new InvalidOperationException(UiLang.Pick("请在 Windows 语言设置中安装中文语音识别包。", "Install English speech recognition in Windows language settings."));
        var engine = new SpeechRecognitionEngine(language);
        try
        {
            engine.LoadGrammar(new DictationGrammar());
            if (language.Culture.TwoLetterISOLanguageName is "zh" or "en")
            {
                var interrupt = new GrammarBuilder { Culture = language.Culture };
                interrupt.Append(language.Culture.TwoLetterISOLanguageName == "en" ? new Choices("stop", "stop now", "pause", "cancel", "cancel task") : new Choices("停止", "停一下", "停止操作", "取消任务", "暂停"));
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
        var voice = speaker.GetInstalledVoices().Where(v => v.Enabled && v.VoiceInfo.Culture.TwoLetterISOLanguageName == UiLang.Tag[..2])
            .OrderByDescending(v => v.VoiceInfo.Culture.Name == UiLang.Tag).FirstOrDefault();
        if (voice == null) { speaker.Dispose(); throw new InvalidOperationException(); }
        speaker.SelectVoice(voice.VoiceInfo.Name);
        return speaker;
    }
    internal static bool IsStop(string text) =>
        text.Trim(' ', '。', '！', '!', '，', '.', '?', '？').ToLowerInvariant() is
            "停" or "停止" or "停下" or "停一下" or "停止操作" or "暂停" or "取消" or "取消任务" or "别动" or "stop" or "pause" or "stop now" or "cancel" or "cancel task";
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
        Mic.ToolTip = on ? UiLang.Pick("结束听写，保留文字", "Stop dictation and keep text") : UiLang.Pick("语音输入  ·  Ctrl + M", "Dictate  ·  Ctrl + M");
        Level.Value = 0;
        CancelVoice.Content = UiLang.Pick("结束", "Done");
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
        VoiceState.Text = UiLang.Pick("正在启动本机听写…", "Starting dictation…");
        var epoch = ++voiceEpoch;
        startingVoice = true;
        try
        {
            var engine = await Task.Run(Speech.Recognizer);
            if (epoch != voiceEpoch || !IsActive) { engine.Dispose(); if (epoch == voiceEpoch) EndVoice(); return; }
            Listen(engine);
            VoiceState.Text = UiLang.Pick("正在听  ·  发送后可以说“停止”或补充要求", "Listening  ·  Say “stop” or add instructions");
        }
        catch (Exception ex)
        {
            if (epoch != voiceEpoch) return;
            EndVoice();
            Inform(ex is InvalidOperationException && (ex.Message.StartsWith("请在 Windows") || ex.Message.StartsWith("Install English"))
                ? ex.Message : UiLang.Pick("无法开启听写。请检查麦克风权限、默认输入设备和 Windows 语音包。", "Check microphone access, input device and English speech pack."), true);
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
            if (Busy && !IsVisible) activeHud?.Status(UiLang.Pick("正在听  ·  ", "Listening  ·  ") + text);
            else VoiceState.Text = UiLang.Pick("正在听  ·  ", "Listening  ·  ") + text;
        });
        engine.SpeechRecognized += (_, a) => Post(() => Intervene(a.Result.Text));
        engine.SpeechRecognitionRejected += (_, _) => Post(() => VoiceState.Text = UiLang.Pick("没听清，请再说一次", "Please say that again"));
        engine.RecognizeCompleted += (_, a) => Post(() =>
        {
            EndVoice();
            if (a.Error != null) Inform(UiLang.Pick("听写中断，请检查麦克风和设备权限。", "Dictation stopped. Check microphone permissions."), true);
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
        if (room <= 0) { Inform(UiLang.Pick("输入框已满，请先精简内容。", "Input is full. Shorten the message.")); return; }
        var start = Goal.SelectionStart;
        var part = text[..Math.Min(room, text.Length)];
        Goal.SelectedText = part;
        Goal.Select(start + part.Length, 0);
        Goal.ScrollToEnd();
        spokenDraft = true;
        VoiceState.Text = UiLang.Pick("正在听  ·  确认后发送，执行中可说“停止”", "Listening  ·  Review and send. Say “stop” during tasks.");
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
            CancelVoice.Content = UiLang.Pick("停止朗读", "Stop reading");
            VoiceState.Text = UiLang.Pick("正在朗读  ·  Esc 停止", "Reading aloud  ·  Esc to stop");
            speaker.SpeakAsync(text[..Math.Min(1500, text.Length)]);
        }
        catch { StopSpeech(); Inform(UiLang.Pick("语音播放不可用，请检查 Windows 语音和输出设备。", "Check your English voice and audio output device."), true); }
    }
}
