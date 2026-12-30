using System.IO;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    internal static int MessagePlanTest()
    {
        const string report = "message-plan-test.txt";
        try
        {
            const string goal = "在聊天里给小蓝发 拉了";
            var request = DirectMessage.Parse(goal)!;
            foreach (var instruction in new[] { "给小蓝发个笑话", "给小蓝发 一段祝福", "send a joke to Alex" })
                if (DirectMessage.Parse(instruction)!.Literal(instruction) != null)
                    throw new Exception("Generation request treated as a literal body");
            var row = new ControlRef(1, "ListItem", "小蓝", new(0,0,150,49), null!, false, false) { State="Selected" };
            var box = new ControlRef(2, "Edit", "消息输入框", new(220,330,760,450), null!, false, true);
            var search = new ControlRef(3, "Edit", "搜索", new(15,60,200,120), null!, true, true) { SearchField=true };
            var screen = new Snapshot(new(0,0,800,500), [row,box,search], "image");
            var focus = new Step("click", 2, Chat:"compose", Recipient:"小蓝");
            var text = new Step("type", 2, "拉了", Chat:"compose", Recipient:"小蓝");
            var visual = new Step("point", X:500, Y:800, Chat:"compose", Recipient:"小蓝") { Purpose="body" };
            Step Check(Snapshot view, params Step[] steps)
            {
                var plan = Agent.NormalizeMessagePlan(goal, request, new(steps,false), view);
                Agent.Validate(plan, view, ["contact selected"], message: request);
                if (plan.Actions is not [var normalized] ||
                    normalized.Chat != "navigate" && !request.Matches(normalized)) throw new Exception("Lost recipient");
                return Agent.PrepareMessage(request, normalized, view);
            }
            foreach (var action in new[] { Check(screen,focus), Check(screen,focus,text with { Recipient="" }),
                Check(screen,text with { Chat="", Recipient="" }), Check(screen,text with { Text="",Expected="拉了" }),
                Check(screen,text,new Step("key", Key:"enter", Chat:"send", Recipient:"小蓝")) })
                if (action is not { Op:"type", Id:2, Text:"拉了", Chat:"compose" })
                    throw new Exception("Body did not resolve to one verified input");
            var painted = screen with { Items=[] };
            var hint = box with { Role="Input", Editable=false, Name="" };
            var edge = visual with { Text="消息输入区", X=500, Y=630, Expected="拉了" };
            var partial = screen with { Items=[row,hint,search] };
            Step Align(Snapshot view) => Agent.NormalizeMessagePlan(goal, request, new([edge], false), view).Actions.Single();
            if (!hint.Rect.Contains(WindowImage.PointFor(screen.Bounds, Align(partial))) ||
                Align(partial with { Items=[hint] }) != edge ||
                Align(partial with { Items=[row,hint,box] }) != edge ||
                Align(partial with { Items=[row,hint with { SearchField=true }] }) != edge ||
                Align(partial with { Items=[row,hint,search with { Rect=new(300,300,600,326) }] }) != edge)
                throw new Exception("Incorrect correction of a near-miss on an input field");
            var labeled = visual with { Text="Type a message", Label="Message", Expected="拉了" };
            if (Check(painted, labeled) != labeled) throw new Exception("Lost visual target metadata");
            foreach (var step in new[] { visual, visual with { Expected="" },
                text with { Id=0, X=500, Y=800 } })
                if (Check(painted,step) is not { Op:"point", Purpose:"body", Expected:"拉了" })
                    throw new Exception("Missing visual body");
            var query = new Step("search",3,"小蓝",Chat:"navigate");
            var legacy = search with { Editable=false, Legacy=new LegacyTarget(42,"搜索",search.Rect,"搜索") };
            foreach (var item in new[] { search, legacy })
                if (Check(screen with { Items=[row,box,item] },query) is not { Op:"type", Text:"小蓝", Chat:"navigate" })
                    throw new Exception("Search could submit a query");
            var wrong = text with { Recipient="小青" };
            var ambiguous = screen with { Items=[box,search] };
            if (Agent.NormalizeMessagePlan(goal, request,new([wrong],false),screen).Actions[0] != wrong ||
                Agent.NormalizeMessagePlan(goal,request,new([text with { Recipient="" }],false),ambiguous).Actions[0].Recipient!="" ||
                Agent.NormalizeMessagePlan(goal,request,new([query with { Text="其他人" }],false),screen).Actions[0].Op!="search")
                throw new Exception("Conflicting or ambiguous recipient was silently replaced");
            CheckMessageParsing();
            File.WriteAllText(report,"ok=True focusType=True noReplay=True painted=True search=True legacy=True mismatchBlocked=True");
            return 0;
        }
        catch (Exception ex) { File.WriteAllText(report, ex.ToString()); return 1; }
    }

    // Planning only, with a generated screenshot. No real chat window or input.
    internal static int LiveMessagePlan()
    {
        const string report = "message-plan-live.txt";
        const string goal = "在聊天里给文件传输助手发 拉了";
        File.WriteAllText(report, "");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var model = Live();
            var target = new Target(0, 0, "Demo", "Chat");
            var screen = new Box(0, 0, 800, 500);
            var image = MockChatImage(toolbar: true);
            var row = new ControlRef(2, "ListItem", "文件传输助手", new(0,0,260,68), null!, false, false) { State="Selected" };
            var field = new ControlRef(3, "Edit", "消息输入框", new(8,365,635,453), null!, true, true);
            var partial = new ControlRef(4, "Input", "", new(8,365,635,453), null!, false, false);
            var views = new Snapshot[] { new(screen,[row,field]), new(screen,[],image), new(screen,[row,partial],image) };
            var composer = new Box(0, 366, 650, 499);
            int firstMisses = 0;
            async Task VerifyRepair(Snapshot view)
            {
                var request = DirectMessage.Parse(goal)!;
                var repair = await model.LocateComposer(request,
                    view with { ReasoningRetries = 1 }, timeout.Token);
                if (repair != null) repair = Agent.NormalizeMessagePlan(goal, request, repair, view);
                if (repair?.Actions is not [{ Op:"point", Chat:"compose", Purpose:"body", Expected:"拉了" } corrected] ||
                    !composer.Contains(WindowImage.PointFor(screen, corrected)))
                    throw new Exception("Visual recovery missed the message box");
            }
            foreach (var view in views)
            {
                List<string> history = ["点按 文件传输助手"];
                var plan = model.Next(goal, target, view, history, timeout.Token).GetAwaiter().GetResult();
                File.AppendAllText(report, $"controls={view.Items.Count} image={view.Image!=null} " +
                    string.Join(" / ", plan.Actions.Select(a=>$"{a.Op} {a.Id} {a.X},{a.Y} {a.Chat} {a.Recipient} {a.Purpose} {a.Expected} {a.Text}")) + "\n");
                var request = DirectMessage.Parse(goal)!;
                plan = Agent.NormalizeMessagePlan(goal, request, plan, view);
                Agent.Validate(plan, view, history, message: request);
                if (plan.Actions is not [{ Chat:"compose" } action] || !request.Matches(action) ||
                    (action.Op == "type" ? action.Text : action.Expected) != "拉了")
                    throw new Exception("Wrong body or recipient");
                if (action.Op == "point" && !composer.Contains(WindowImage.PointFor(screen, action)))
                {
                    firstMisses++;
                    VerifyRepair(view).GetAwaiter().GetResult();
                }
            }
            if (firstMisses == 0) VerifyRepair(views[1]).GetAwaiter().GetResult();
            File.AppendAllText(report, $"ok=True desktopActions=0 initialMisses={firstMisses} correctionVerified=True");
            return 0;
        }
        catch (Exception ex) { File.AppendAllText(report, ex.ToString()); return 1; }
    }
}
