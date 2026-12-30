using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // No network, external chat client, or real recipient. The result is not
    // exposed to UI Automation until the search query has actually changed.
    sealed class ContactSearchProbe : IPlanner, IMessageReview
    {
        internal const string Contact = "小蓝";
        internal const string Body = "到了";
        internal int Calls;

        public Task<Plan> Next(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct)
        {
            var search = view.Items.Single(c => c.Editable && c.SearchField);
            var row = view.Items.SingleOrDefault(c => c.Role == "ListItem" && c.Name == Contact);
            Step next = ++Calls switch
            {
                1 => new("click", search.Id, Chat: "navigate"),
                2 => new("search", search.Id, Contact, Chat: "navigate"),
                3 when row != null => new("click", row.Id, Chat: "navigate"),
                4 when row?.State == "Selected" => new("type", view.Items.Single(MessageEvidence.NamedComposer).Id,
                    Body, Chat: "compose", Recipient: Contact),
                _ => throw new Exception($"Unexpected contact search plan #{Calls}, row={row?.State ?? "missing"}")
            };
            if (Calls == 4)
            {
                // A planner can return focus and type together, with the
                // name only on the first step. Bind only to the selected row.
                var focus = new Step("click", next.Id, Chat: "compose", Recipient: Contact);
                return Task.FromResult(new Plan([focus, next with { Recipient = "" }], false));
            }
            return Task.FromResult(new Plan([next], false));
        }

        // The editor, selected contact and a new self-attributed row are
        // all accessible. The real local verifier must recognise the receipt.
        public Task<MessageReceipt> ReviewMessage(DirectMessage request, string? body, Snapshot? before,
            Snapshot current, bool attempted, ComposerState composer, CancellationToken ct) =>
            throw new Exception($"Local draft or receipt not verified, attempted={attempted}, composer={composer}");
    }

    internal static int ContactSearchTest(Application app)
    {
        const string report = "contact-search-test.txt";
        const string contact = ContactSearchProbe.Contact;
        const string body = ContactSearchProbe.Body;
        var search = new TextBox { Height = 40, Text = "上次的关键词" };
        AutomationProperties.SetName(search, "搜索联系人");
        var contacts = new ListBox { Height = 88, Items = { "小青" }, SelectedIndex = 0 };
        var composer = new TextBox { Height = 50 };
        AutomationProperties.SetName(composer, "消息输入框");
        var submit = new Button { Height = 40, Content = "发送" };
        var receipt = new Button { Height = 38, Content = "本地消息记录" };
        var window = new Window
        {
            Title = "Local contact search fixture", Width = 490, Height = 350,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new StackPanel { Children = { search, contacts, composer, submit, receipt } }
        };
        int enter = 0, selections = 0, queries = 0;
        bool wrongEditor = false;
        var deliveries = new List<(string? To, string Text)>();
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            enter++;
            e.Handled = true;
        };
        search.TextChanged += (_, _) =>
        {
            if (search.Text != contact) return;
            if (++queries == 1) contacts.Items.Add(contact);
        };
        contacts.SelectionChanged += (_, _) => selections++;
        composer.TextChanged += (_, _) => wrongEditor |= contacts.SelectedItem as string != contact;
        submit.Click += (_, _) =>
        {
            deliveries.Add((contacts.SelectedItem as string, composer.Text));
            receipt.Content = "我：" + composer.Text;
            composer.Clear();
            composer.Focus();
        };
        window.ContentRendered += async (_, _) =>
        {
            if (window.Tag != null) return;
            window.Tag = true;
            var probe = new ContactSearchProbe();
            var agent = new Agent(probe, _ => { });
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var target = new Target(new WindowInteropHelper(window).Handle, Environment.ProcessId, "Demo", window.Title);
                await FocusTest(target, timeout.Token);
                await agent.Run(target, $"在聊天里给{contact}发 {body}", timeout.Token);
                if (queries != 1 || search.Text != contact || enter != 0 || selections != 1 || wrongEditor ||
                    probe.Calls != 4 || !agent.DeliveryVerified || deliveries is not [(contact, body)] || composer.Text != "")
                    throw new Exception($"queries={queries} enter={enter} selections={selections} wrongEditor={wrongEditor} " +
                        $"plans={probe.Calls} verified={agent.DeliveryVerified} deliveries={deliveries.Count}");
                File.WriteAllText(report, "ok=True queryReplaced=True enter=0 selections=1 verified=True localSubmits=1");
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                File.WriteAllText(report, $"plans={probe.Calls} queries={queries} enter={enter} localSubmits={deliveries.Count}\n{ex}");
                app.Shutdown(1);
            }
        };
        return app.Run(window);
    }
}
