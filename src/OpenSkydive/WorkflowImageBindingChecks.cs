namespace OpenSkydive;

internal static class WorkflowImageBindingChecks
{
    internal const string LocationRequest = "打开obs录屏，在画图作画（随便什么都行），然后把画好的图片发送到微信的文件传输助手里面，再关闭录屏";
    internal const string Request = "打开obs录屏，然后在画图里面画一只简笔画的猪头，然后打开微信，把这个图像发送到微信里的文件传输助手，最后关闭录屏";
    internal static void Run()
    {
        const string request = Request;
        WorkPhase[] plan = [
            new("start", App:"OBS Studio", Mention:"obs", Through:1),
            new("operate", App:"Paint", Mention:"画图", Drawing:true, Through:2),
            new("deliver", App:"WeChat", Mention:"微信", Through:4, From:2, Kind:"image", Recipient:"文件传输助手"),
            new("stop", Reuse:1, Through:5)
        ];
        static WorkPhase[] Bind(string goal, WorkPhase[] proposal)
        {
            var parts=WorkPhase.Bind(goal,proposal);
            if (!WorkPhase.Bind(goal,parts).SequenceEqual(parts))
                throw new Exception("Lost image reference on workflow revalidation");
            return parts;
        }
        static void Reject(string goal, WorkPhase[] proposal)
        {
            try { WorkPhase.Bind(goal,proposal); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Unexpected image delivery authorization: "+goal);
        }
        if (Bind(request,plan) is not [{ Op:"start" },{ ProducesDrawing:true, Visual:true },
            { Op:"deliver", Kind:"image", From:2, Recipient:"文件传输助手" },{ Op:"stop", Reuse:1 }])
            throw new Exception("Recording overshadowed a drawing");
        WorkPhase[] located=[plan[0],plan[1],plan[2] with {Through=3},plan[3] with {Through=4}];
        Bind(LocationRequest,located);
        foreach(var target in new[]{"文件传输助手二号里面","文件传输助手里面的联系人","文件传输助手和老王里面",
            "“文件传输助手里面”","“文件传输助手二号”里面"})
            Reject(LocationRequest.Replace("文件传输助手里面",target),located);
        Reject(LocationRequest.Replace("发送到","不要发送到"),located);
        Reject(LocationRequest.Replace("画好的图片","之前的图片"),located);
        Reject(LocationRequest,[located[0],located[1],located[2] with {From=1},located[3]]);
        WorkPhase[] split = [
            plan[0],plan[1],new("open", App:"WeChat", Mention:"微信", Through:3),
            plan[2] with { App="", Mention=null, Reuse=3 },plan[3]
        ];
        Bind(request,split);
        Bind(request,[plan[0] with {Kind="video"},plan[1] with {Kind="image"},plan[2],plan[3]]);
        const string ordinary="打开录制台开始录屏，打开消息台给小蓝发一个当前的时间戳，最后停止录屏";
        WorkPhase[] annotated=[
            new("start",App:"录制台",Through:1,Kind:"video"),
            new("operate",App:"消息台",Through:2,Kind:"text",Recipient:"小蓝"),new("stop",Reuse:1,Through:3)
        ];
        if (Bind(ordinary,annotated)[1] is not { Recipient:null,Kind:null }) throw new Exception("Metadata leaked");
        Reject(ordinary,[annotated[0],annotated[1] with {Recipient="其他人"},annotated[2]]);
        Bind(request.Replace("这个图像","它"),split);
        Bind("Draw a mountain in Canvas, then send the sketch to Alex via Messenger", [
            new("operate", App:"Canvas", Drawing:true, Through:1),
            new("deliver", App:"Messenger", From:1, Kind:"image", Recipient:"Alex", Through:2)
        ]);
        WorkPhase[] shortPlan=[
            new("operate", App:"current", Drawing:true, Through:1),
            new("deliver", App:"消息台", From:1, Kind:"image", Recipient:"小蓝", Through:2)
        ];
        Bind("在当前窗口画圆，然后用消息台给小蓝发送这张图",shortPlan);
        Bind("在当前窗口画圆，然后把它发到消息台里面的「小蓝」里",shortPlan);
        Bind("在当前窗口画圆，然后把图片传到消息台中的小蓝里面",shortPlan);
        Bind("在当前窗口画圆，然后把图片发到消息台的“万里”里面",
            [shortPlan[0],shortPlan[1] with {Recipient="万里"}]);
        Reject("在当前窗口画圆，然后把图片发到消息台的万里",
            [shortPlan[0],shortPlan[1] with {Recipient="万"}]);
        Reject("在当前窗口画圆，然后把之前的图片发给消息台的之前",
            [shortPlan[0],shortPlan[1] with {Recipient="之前"}]);
        const string literal="在当前窗口画圆，然后用消息台给小蓝发送“这张图”";
        Reject(literal,shortPlan);
        Bind(literal,[shortPlan[0],new("operate",App:"消息台",Through:2)]);
        foreach (var other in new[] { "这段录像", "之前的图片", "截图", "文档", "这个图像和音频", "通知" })
            Reject(request.Replace("这个图像",other),plan);
        Reject(request.Replace("把这个","别把这个"),plan);
        Reject(request.Replace("文件传输助手","文件传输助手二号"),plan);
        Reject(request,[plan[0],plan[1] with { Drawing=false },plan[2],plan[3]]);
        Reject(request,[plan[0],plan[1],new("operate",App:"WeChat",Mention:"微信",Through:4),plan[3]]);
        foreach (var wrong in new[] { plan[2] with { From=1 }, plan[2] with { Kind="video" },
            plan[2] with { From=0 }, plan[2] with { Recipient="其他收件人" } })
            Reject(request,[plan[0],plan[1],wrong,plan[3]]);

        const string stopped="开始录制台录屏，在当前窗口画圆，停止录屏，打开消息台把这幅画发给小蓝";
        WorkPhase[] afterStop=[
            new("start",App:"录制台",Through:1),new("operate",App:"current",Drawing:true,Through:2),
            new("stop",Reuse:1,Through:3),new("deliver",App:"消息台",From:2,Kind:"image",Recipient:"小蓝",Through:4)
        ];
        Bind(stopped,afterStop);
        Reject(stopped.Replace("这幅画","它"),afterStop);
        afterStop[3]=afterStop[3] with { From=1, Kind="video" };
        Reject(stopped,afterStop);
        Bind(stopped.Replace("这幅画","这段视频"),afterStop);
    }
}
