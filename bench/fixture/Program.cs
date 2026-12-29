using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;

class ProbeWindow : Form
{
    [DllImport("user32.dll")] static extern bool ShowWindow(nint hwnd,int mode);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern nint GetWindow(nint hwnd,int cmd);
    [DllImport("user32.dll")] static extern int GetWindowLongW(nint hwnd,int index);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint hwnd,int key,out int value,int size);
    protected override bool ShowWithoutActivation => true;
    readonly Label status = new() { Text = "Ready", Dock = DockStyle.Top, Height = 32 };
    readonly TextBox input = new() { AccessibleName = "Sample text", Dock = DockStyle.Top };
    int count;
    public ProbeWindow(string id)
    {
        Text = "SkyBench " + id;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(40, 60);
        ClientSize = new Size(410, 210);
        var button = new Button { Text = "Count sample", Dock = DockStyle.Top, Height = 48 };
        var decoy = new Button { Text = "Reset sample", Dock = DockStyle.Top, Height = 32 };
        Controls.AddRange([decoy, button, input, status]);
        button.Click += (_,_) => {
            status.Text = $"Count {++count}";
            Console.WriteLine(JsonSerializer.Serialize(new {count, text=input.Text}));
        };
        decoy.Click += (_,_) => Console.WriteLine("{\"wrong\":true}");
        Shown += (_,_) => {
            ShowWindow(Handle, 4);
            if(Environment.GetEnvironmentVariable("SKY_DIAG")=="1"){
                DwmGetWindowAttribute(Handle,14,out int cloak,4);
                Console.Error.WriteLine($"pid={Environment.ProcessId} hwnd={Handle} owner={GetWindow(Handle,4)} visible={IsWindowVisible(Handle)} style={GetWindowLongW(Handle,-20):x} cloaked={cloak}");
            }
            Console.WriteLine(JsonSerializer.Serialize(new {ready=true, hwnd=Handle.ToInt64()}));
            _ = Task.Run(() => {
                var command=Console.ReadLine();
                if (!IsDisposed) BeginInvoke(() => {
                    if(command=="verify")Console.WriteLine(JsonSerializer.Serialize(new {final=count}));
                    Close();
                });
            });
        };
    }
    [STAThread]
    static void Main(string[] args)
    {
        if(args.Length!=1 || !Guid.TryParse(args[0],out _))return;
        Console.OutputEncoding = new UTF8Encoding(false);
        ApplicationConfiguration.Initialize();
        Application.Run(new ProbeWindow(args[0]));
    }
}
