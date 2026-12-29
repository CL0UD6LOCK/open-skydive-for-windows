using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace OpenSkydive;

internal static partial class Acceptance
{
    sealed class InterruptPlan(MainWindow main, string words) : IPlanner
    {
        public async Task<Plan> Next(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct)
        {
            using var audio = await Task.Run(() => TestAudio(words), ct);
            var recognizer = await Task.Run(Speech.Recognizer, ct);
            main.Listen(recognizer,audio);
            await Task.Delay(5000,ct);
            throw new InvalidOperationException("未取消后续动作");
        }
    }
    static MemoryStream TestAudio(string words)
    {
        var audio = new MemoryStream();
        using (var speaker = Speech.Speaker())
        {
            speaker.SetOutputToWaveStream(audio);
            speaker.Speak(words);
            speaker.SetOutputToNull();
        }
        audio.Position = 0;
        return audio;
    }
    static async Task StreamTest(MainWindow main, Process child)
    {
        using var timeout = new CancellationTokenSource(25000);
        var ct = timeout.Token;
        if (!Speech.IsStop("停止。") || Speech.IsStop("不要停止")) throw new InvalidOperationException("停止词错误");
        var t = await App.FindPractice(child, ct);
        await FocusTest(t,ct);
        main.SelectTarget(t);
        await main.Start("测试停止",new InterruptPlan(main,"停止"));
        if (main.Completed != 0 || !main.LastNotice.Contains("已停止")) throw new InvalidOperationException(main.LastNotice);
        await main.Start("测试补充",new InterruptPlan(main,"打开记事本"));
        if (main.Completed != 0 || main.Goal.Text != "打开记事本") throw new InvalidOperationException(main.LastNotice+" "+main.Goal.Text);
        MainWindow.RenderWindow(main,"interrupt.png",2);
        main.Hide();
        var win = new Surface();
        try
        {
            win.Show();
            var handle = new WindowInteropHelper(win).Handle;
            var target = new Target(handle, Environment.ProcessId,"OpenSkydive.Win",win.Title);
            await FocusTest(target,ct);
            var view = await Task.Run(() => Desktop.Inspect(target,ct,true),ct);
            var point = new Step("point",X:500,Y:100);
            if (await Task.Run(() => FrameWatch.Changed(target,view,point,ct),ct)) throw new InvalidOperationException("静止画面误报");
            var waiting = new TaskCompletionSource<Plan>();
            var watch = FrameWatch.Monitor(target,view,waiting.Task,ct);
            await Task.Delay(420,ct);
            ((System.Windows.Controls.Canvas)win.Content).Background = Brushes.Black;
            if (!await watch.WaitAsync(TimeSpan.FromSeconds(3),ct) ||
                !await Task.Run(() => FrameWatch.Changed(target,view,point,ct),ct))
                throw new InvalidOperationException("未发现画面变化");
        }
        finally { win.Close(); }
        File.WriteAllText("stream-test.txt","ok=True stop=True correction=True sceneChange=True stalePoint=True syntheticSpeech=" + main.Goal.Text);
    }
}
