namespace OpenSkydive;

// Compile a model program to one ordinary click at a time. No UIA reference
// survives a frame. Both ends of a transition have to be observable.
internal sealed class ControlRoutine(SkillLibrary library,string goal,Target owner,Uri? location,
    SkillCode code,string[] args)
{
    int pc;
    string? role;
    Step? pending;
    bool dispatched;
    readonly string[] instructions=code.Expand(args.Length);
    string[]? originalRoles;
    internal bool Finished {get;private set;}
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
    internal static bool Possible(Snapshot view,string op) => view.Items.Any(c=>IsSet(c,op)==false);
    static readonly string[] Operations=["on","off","selected","expanded","focused"];
    internal static string? Transition(ControlRef item) =>
        Operations.FirstOrDefault(op=>IsSet(item,op)==false);
    // Providers may express the same program as an array of ordinary
    // actions. Only translate a homogeneous, fully grounded control plan.
    internal static Plan Normalize(Plan plan,Snapshot view)
    {
        if(plan.Routine!=null || plan.Args!=null || plan.TargetIds!=null || plan.NeedVision ||
            plan.Problem is {Length:>0} || plan.Actions is not {Length:>=2 and <=8} list) return plan;
        var ops=new List<string>();
        foreach(var step in list)
        {
            if(step is not {Id:>0,Retry:false,Mouse:"left",Key:"",Chat:"",Recipient:"",Attach:null} ||
                view.Items.FirstOrDefault(c=>c.Id==step.Id) is not {} item ||
                Transition(item) is not {} op ||
                step.Op!=op && (step.Op!="click" || step.Purpose!=op &&
                    !(op=="selected" && step.Purpose=="select") && step.Purpose!=null)) return plan;
            ops.Add(op);
        }
        return plan with {Actions=[],Finish=false,Routine=[..ops],TargetIds=list.Select(a=>a.Id).ToArray()};
    }
    internal static ControlRoutine? Compile(SkillLibrary library,string goal,Target owner,Snapshot view,Plan proposal)
    {
        // IDs can bind synonyms to currently visible controls. Only transfer
        // the unique names into this task. The IDs expire with this frame.
        string[]? roles=null;
        if(proposal.TargetIds is {} ids)
        {
            if(ids.Length is <2 or >8 || proposal.Args!=null || ids.Any(i=>i<=0)) return null;
            var items=ids.Select(id=>view.Items.FirstOrDefault(c=>c.Id==id)).ToArray();
            if(items.Any(c=>c==null || Transition(c)==null)) return null;
            roles=items.Select(c=>c!.Role).ToArray();
            proposal=proposal with {Args=items.Select(c=>c!.Name).ToArray()};
        }
        if (!Eligible(goal,view) || proposal.Finish || proposal.NeedVision || proposal.Actions is {Length:>0} ||
            proposal.Problem is {Length:>0} || proposal.Args is not {Length:>=2 and <=8} args ||
            args.Any(a=>string.IsNullOrWhiteSpace(a) || a.Length>80 || a.Any(char.IsControl) ||
                Agent.IsSensitive(a) || roles==null && !goal.Contains(a,StringComparison.OrdinalIgnoreCase)) ||
            args.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=args.Length) return null;
        var origin=proposal.SkillId==null ? null : library.Candidates("controls",c=>Possible(view,c.Steps![0]))
            .FirstOrDefault(s=>s.Id==proposal.SkillId);
        if(proposal.SkillId!=null && origin==null) return null;
        var steps=proposal.Routine;
        if(steps!=null && steps.Length!=args.Length && steps.Length!=1) return null;
        if(steps!=null && origin!=null)
        {
            var source=origin.Expand(args.Length);
            if(source.Length==steps.Length)
                steps=steps.Select((op,i)=>op=="use"?source[i]:op).ToArray();
        }
        // If the provider expanded an offered template instead of returning
        // its ID, intern it against the same verified code before execution.
        var generated=steps==null ? null : SkillCode.Controls(steps);
        var cached=generated==null ? origin : library.Candidates("controls",c=>c.Steps!.SequenceEqual(generated.Steps!)).FirstOrDefault();
        var code=cached ?? generated;
        if(code is not {Valid:true}) return null;
        var ops=code.Expand(args.Length);
        if(ops.Length!=args.Length || roles!=null &&
            !proposal.TargetIds!.Select(id=>Transition(view.Get(id))).SequenceEqual(ops)) return null;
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
        ControlRef? Resolve() => view.Items.Where(c=>args[pc].Equals(c.Name,StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray() is [var c] && c.Menu==null && c.Legacy==null && c.Link==null && !c.EmbeddedAction &&
            c.Rect.Width>0 && c.Rect.Height>0 ? c:null;
        if(pending!=null)
        {
            if(!dispatched) return Stop();
            var after=Resolve();
            if(after==null || after.Role!=role || IsSet(after,instructions[pc])!=true) return Stop(true);
            pc++;
            if(pc==args.Length)
            {
                library.Result(code,true);
                return Stop();
            }
        }
        var next=Resolve();
        if(next==null || originalRoles!=null && originalRoles[pc]!=next.Role ||
            IsSet(next,instructions[pc])!=false) return Stop(pc>0);
        role=next.Role;
        dispatched=false;
        pending=new("click",next.Id);
        return new([pending],false,StepBudget:args.Length);
    }
}

internal sealed partial class DeepSeek
{
    internal const string RoutineInstructions="""

        先选执行方式。多项明确可逆的控件操作优先编程，本机会逐个单击并检查每项效果，符合单步核对要求。单项或不适用才用普通 actions。只根据 goal 决策，禁止提交、危险操作、切换窗口、重复已完成动作。下列为可选 JSON 形式。
        1. 复用 skills 中匹配的代码，按本次意图顺序绑定可见编号 {"skillId":"模板编号","targetIds":[5,2],"actions":[],"finish":false}。仅含一个指令表示逐项执行，次数由本轮 2 至 8 个参数决定。若只需修改部分指令，可附上同长度 routine，用 use 保留对应指令，其余替换。
        2. 没有合适模板时自行编写或改写程序，2至8条指令分别对应控件编号 {"routine":["selected","on"],"targetIds":[4,7],"actions":[],"finish":false}。selected 选择列表项、标签或单选项，expanded 展开树节点，on 勾选、off 取消勾选复选框，focused 聚焦编辑框。也可用 args 代替 targetIds 依序填写用户原话中提及的控件原名。
        3. 单项动作或不确定后续目标则仍返回普通 actions。所有用户目标都已达成时返回 actions=[]、finish=true 和当前 evidence。
        """;
}
