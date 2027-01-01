namespace OpenSkydive;

// Compile a model program to one ordinary click at a time. No UIA reference
// survives a frame. Both ends of a transition have to be observable.
internal sealed class ControlRoutine(SkillLibrary library,string goal,Target owner,Uri? location,
    SkillCode code,string[] args)
{
    int pc;
    internal const int MaxBindings=32;
    string? role;
    Step? pending;
    bool dispatched;
    bool waited;
    int verified;
    readonly string[] instructions=code.Expand(args.Length);
    string[]? originalRoles;
    internal bool Finished {get;private set;}
    internal bool AlreadySatisfied => Finished && pc==args.Length && verified==0;
    internal bool Reused {get;private init;}
    internal static bool Eligible(string task, Snapshot view) =>
        !view.InPopup && !view.InMenu && !view.Loading && !view.CheckingSubmission && !view.TimeCritical &&
        !view.Drawing && view.Omitted==0 && view.PageCount<=1 && view.ActiveFile==null &&
        view.Baseline==null && view.Execution is not {Replans:>0} && !Agent.SensitiveTurnGoal(task) &&
        DirectMessage.Parse(task)==null;

    static bool? IsSet(ControlRef c,string instruction) => instruction switch
    {
        "selected" when c.Role is "ListItem" or "TreeItem" or "TabItem" or "RadioButton" or "DataItem"
            && c.State is "Selected" or "Unselected" => c.Selected,
        "expanded" when c.Role is "TreeItem" or "ComboBox" && c.State is "Expanded" or "Collapsed" => c.State=="Expanded",
        "focused" when c.Editable && c.Role=="Edit" && !c.KeyboardOnly => c.Focused,
        "on" when c.Role=="CheckBox" && c.State is "On" or "Off" => c.Selected,
        "off" when c.Role=="CheckBox" && c.State is "On" or "Off" => !c.Selected,
        _=>null
    };
    internal static bool Possible(Snapshot view,string op) => view.Items.Any(c=>IsSet(c,op)!=null);
    static readonly string[] Operations=["on","off","selected","expanded","focused"];
    internal static string? Transition(ControlRef item) =>
        Operations.FirstOrDefault(op=>IsSet(item,op)==false);
    // Providers may express the same program as an array of ordinary
    // actions. Only translate a homogeneous, fully grounded control plan.
    internal static Plan Normalize(Plan plan,Snapshot view)
    {
        if(plan.Routine!=null || plan.Args!=null || plan.TargetIds!=null || plan.NeedVision ||
            plan.Problem is {Length:>0} || plan.Actions is not {Length:>=2 and <=MaxBindings} list) return plan;
        var ops=new List<string>();
        foreach(var step in list)
        {
            if(step is not {Id:>0,Retry:false,Mouse:"left",Key:"",Chat:"",Recipient:"",Attach:null} ||
                view.Items.FirstOrDefault(c=>c.Id==step.Id) is not {} item) return plan;
            var op=step.Op!="click" ? step.Op : step.Purpose switch
            {
                "select"=>"selected",
                null=>Transition(item),
                _=>step.Purpose
            };
            if(op==null || IsSet(item,op)==null) return plan;
            ops.Add(op);
        }
        if(ops.Contains("on") && ops.Contains("off") &&
            list.Any(s=>s.Op=="click" && s.Purpose==null && view.Get(s.Id).Role=="CheckBox"))
            throw new ObserveAgain(Obstacle.InvalidAction,
                "选项当前状态不同，请用 routine 明确每个目标的 on 或 off，已达到的状态将自动跳过。");
        return plan with {Actions=[],Finish=false,Routine=[..ops],TargetIds=list.Select(a=>a.Id).ToArray()};
    }
    internal static ControlRoutine? Compile(SkillLibrary library,string goal,Target owner,Snapshot view,Plan proposal)
    {
        // IDs can bind synonyms to currently visible controls. Only transfer
        // the unique names into this task. The IDs expire with this frame.
        string[]? roles=null;
        if(proposal.TargetIds is {} ids)
        {
            if(ids.Length is <2 or >MaxBindings || proposal.Args!=null || ids.Any(i=>i<=0)) return null;
            var items=ids.Select(id=>view.Items.FirstOrDefault(c=>c.Id==id)).ToArray();
            if(items.Any(c=>c==null)) return null;
            roles=items.Select(c=>c!.Role).ToArray();
            proposal=proposal with {Args=items.Select(c=>c!.Name).ToArray()};
        }
        if (!Eligible(goal,view) || proposal.Finish || proposal.NeedVision || proposal.Actions is {Length:>0} ||
            proposal.Problem is {Length:>0} || proposal.Args is not {Length:>=2 and <=MaxBindings} args ||
            args.Any(a=>string.IsNullOrWhiteSpace(a) || a.Length>80 || a.Any(char.IsControl) ||
                Agent.IsSensitive(a) || roles==null && !goal.Contains(a,StringComparison.OrdinalIgnoreCase)) ||
            args.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=args.Length) return null;
        var origin=proposal.SkillId==null ? null : library.Programs("controls",c=>Possible(view,c.Steps![0]))
            .FirstOrDefault(s=>s.Id==proposal.SkillId);
        if(proposal.SkillId!=null && origin==null) return null;
        var steps=proposal.Routine;
        if(proposal.ForEach && (steps==null ? origin?.ForEach!=true :
            steps.Length is <1 or >8 || args.Length%steps.Length!=0)) return null;
        if(!proposal.ForEach && steps!=null && steps.Length!=args.Length && steps.Length!=1) return null;
        if(steps!=null && origin!=null)
        {
            var source=proposal.ForEach ? origin.Steps! : origin.Expand(args.Length);
            if(source.Length==steps.Length)
                steps=steps.Select((op,i)=>op=="use"?source[i]:op).ToArray();
        }
        // If the provider expanded an offered template instead of returning
        // its ID, intern it against the same verified code before execution.
        var generated=steps==null ? null : SkillCode.Controls(steps,proposal.ForEach);
        var cached=generated==null ? origin : library.Programs("controls",c=>c.Id==generated.Id).FirstOrDefault();
        var code=cached ?? generated;
        if(code is not {Valid:true}) return null;
        var ops=code.Expand(args.Length);
        if(ops.Length!=args.Length || roles!=null &&
            proposal.TargetIds!.Where((id,i)=>IsSet(view.Get(id),ops[i])==null).Any()) return null;
        return new(library,goal,owner,view.Location,code,args){Reused=cached!=null,originalRoles=roles};
    }
    internal void Sent(Step action) => dispatched=pending!=null && action.Op=="click" && action.Id==pending.Id;
    internal Plan? Next(string task,Target target,Snapshot view)
    {
        Plan? Stop(bool miss=false)
        {
            Finished=true;
            if(miss) library.Result(code,false);
            return null;
        }
        if(Finished || task!=goal || target.Handle!=owner.Handle || target.Pid!=owner.Pid ||
            view.Location!=location || !Eligible(task,view)) return Stop();
        Plan? AwaitState()
        {
            if(waited) return Stop(true);
            waited=true;
            var op=pending==null ? null : instructions[pc];
            var state=op switch
            {
                "on"=>"On","off"=>"Off","selected"=>"Selected","expanded"=>"Expanded",_=>null
            };
            var until=new WaitCondition(args[pc],pending==null ? originalRoles?[pc] : role,
                Focused:op=="focused",State:state){Exact=true};
            return new([new Step("wait"){WaitFor=until}],false);
        }
        while(pc<args.Length)
        {
            if(pending!=null && !dispatched) return Stop();
            var matches=view.Items.Where(c=>args[pc].Equals(c.Name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if(matches.Length==0 && (pending!=null || pc>0)) return AwaitState();
            if(matches is not [var c] || c.Menu!=null || c.Legacy!=null || c.Link!=null || c.EmbeddedAction ||
                c.Rect.Width<=0 || c.Rect.Height<=0 || originalRoles!=null && originalRoles[pc]!=c.Role ||
                pending!=null && role!=c.Role || IsSet(c,instructions[pc]) is not bool satisfied)
                return Stop();
            if(!satisfied)
            {
                // Never replay a click while the provider is acknowledging it.
                if(pending!=null) return AwaitState();
                role=c.Role;
                dispatched=waited=false;
                pending=new("click",c.Id);
                return new([pending],false,StepBudget:args.Length);
            }
            if(pending!=null) verified++;
            pending=null;
            waited=false;
            pc++;
        }
        // A pre-existing state or automatic side effect does not validate untried code.
        if(verified==args.Length) library.Result(code,true);
        return Stop();
    }
}

internal sealed partial class DeepSeek
{
    internal const string RoutineInstructions="""

        先选执行方式。多项明确可逆的控件操作优先编程，本机会逐个单击并检查每项效果，符合单步核对要求。单项或不适用才用普通 actions。只根据 goal 决策，禁止提交、危险操作、切换窗口、重复已完成动作。下列为可选 JSON 形式。
        1. 多次同类动作只写一次指令，按本次意图顺序绑定 2 至 32 个可见编号。直接复用 skills 里的匹配代码 {"skillId":"模板编号","targetIds":[5,2],"actions":[],"finish":false} 或新编 {"routine":["on"],"targetIds":[5,2],"actions":[],"finish":false}。若只需修改部分指令，可附上同长度 routine，用 use 保留对应指令，其余替换。
        2. 没有合适模板时自行编写或改写程序，2至8条指令分别对应控件编号 {"routine":["selected","on"],"targetIds":[4,7],"actions":[],"finish":false}。selected 选择列表项、标签或单选项，expanded 展开树节点，on 勾选、off 取消勾选复选框，focused 聚焦编辑框。也可用 args 代替 targetIds 依序填写用户原话中提及的控件原名。
        3. 多组操作共用一段逻辑时，写循环。例如每组第一个勾选、第二个取消，返回 {"routine":["on","off"],"forEach":true,"targetIds":[2,5,3,6],"actions":[],"finish":false}。按参数顺序分组，控件个数必须是指令数的整数倍。复用已有循环只填 skillId 和新的 targetIds。
        4. 指令表达目标状态，已满足的项本机会跳过。不要把可用转换误当成目标。单项动作或不确定后续目标则仍返回普通 actions。所有用户目标都已达成时返回 actions=[]、finish=true 和当前 evidence。
        """;
}
