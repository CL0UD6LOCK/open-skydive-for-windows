using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // Exercise routed mouse input in the actual WPF popup. Assigning SelectedItem
    // directly bypasses the floating window's drag and hit-test logic.
    internal static int DropdownTest(Application app)
    {
        const string path="dropdown-test.txt";
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        app.Startup+=async (_,_)=>{
            var panel=new MainWindow {WindowStartupLocation=WindowStartupLocation.Manual,
                Left=SystemParameters.WorkArea.Left+(SystemParameters.WorkArea.Width-416)/2,Top=SystemParameters.WorkArea.Top+40};
            var original=Native.Pointer();
            Native.Pt? last=null;
            int result=1;
            async Task Click(FrameworkElement element,bool arrow=false)
            {
                var source=(HwndSource)PresentationSource.FromVisual(element);
                var p=element.PointToScreen(new Point(arrow ? element.ActualWidth-10 : element.ActualWidth/2,element.ActualHeight/2));
                var point=new Native.Pt((int)p.X,(int)p.Y);
                bool Safe()=>source!=null && !source.IsDisposed && Native.Pid(source.Handle)==Environment.ProcessId &&
                    Native.Hit(source.Handle,point) && !Native.Held(1) && !Native.Held(2) && !Native.ModifierHeld();
                if(!Safe()) throw new Exception($"Test control obscured {element.Name} {point}");
                Native.MouseInput(1,point);
                last=point;
                await Task.Delay(85);
                if(!Safe() || Native.Pointer()!=point) throw new Exception("Pointer or window moved");
                Native.MouseClick(false);
                await Task.Delay(210);
            }
            try
            {
                panel.Settings.Visibility=Visibility.Visible;
                var service=panel.Service;
                ComboBoxItem Item(ServiceKind kind)=>service.Items.Cast<ComboBoxItem>().Single(i=>Equals(i.Tag,kind));
                service.SelectedItem=Item(ServiceKind.DeepSeek);
                panel.Show();
                Native.ShowWindowAsync(new WindowInteropHelper(panel).Handle,5);
                panel.Activate();
                await Task.Delay(1200);
                var sequence=new[]{ServiceKind.QwenIntl,ServiceKind.Qwen,ServiceKind.QwenIntl}
                    .Concat(ModelProvider.All.Select(p=>p.Kind).Where(k=>k!=ServiceKind.KimiIntl))
                    .Append(ServiceKind.KimiIntl);
                foreach(var kind in sequence)
                {
                    await Click(service);
                    if(!service.IsDropDownOpen) throw new Exception("Dropdown failed to open");
                    var item=Item(kind);
                    item.BringIntoView();
                    await Task.Delay(130);
                    await Click(item);
                    var active=panel.FixtureModel().Api;
                    File.AppendAllText(path,$"requested={kind} selected={active.Service} open={service.IsDropDownOpen}\n");
                    if(service.IsDropDownOpen || service.SelectedItem!=item || active.Service!=kind ||
                        active.BaseUrl!=ApiSettings.Defaults(kind).BaseUrl.TrimEnd('/'))
                        throw new Exception("Popup selection failed");
                }
                await Click(panel.ModelName,arrow:true);
                if(!panel.ModelName.IsDropDownOpen) throw new Exception("Model dropdown failed to open");
                await Click((ComboBoxItem)panel.ModelName.ItemContainerGenerator.ContainerFromIndex(1));
                if(panel.ModelName.IsDropDownOpen || panel.FixtureModel().Api.Model!=panel.ModelName.Items[1].ToString())
                    throw new Exception("Model selection failed");
                await Click(service);
                if(!service.IsDropDownOpen || !panel.IsActive) throw new Exception("Dropdown lost focus");
                Native.TestEscape();
                await Task.Delay(200);
                if(service.IsDropDownOpen || !panel.Settings.IsVisible) throw new Exception("Esc closed settings");
                File.AppendAllText(path,"PASS model and provider popup clicks, Esc closes dropdown only\n");
                result=0;
            }
            catch(Exception e){File.AppendAllText(path,e.Message+" "+e.StackTrace);}
            finally
            {
                if(last==Native.Pointer()) Native.MouseInput(1,original);
                panel.Close();
                app.Shutdown(result);
            }
        };
        return app.Run();
    }

    internal static int CheckSettingsWindow()
    {
        const string path="providers-test.txt";
        try
        {
            var panel=new MainWindow();
            var list=panel.Service;
            if(list.Items.Count!=ModelProvider.All.Length || panel.VisionPing==null) throw new Exception("Missing service");
            foreach(System.Windows.Controls.ComboBoxItem item in list.Items)
            {
                panel.Password.Password="temporary-dummy";
                if (list.SelectedItem==item) list.SelectedIndex=(list.SelectedIndex+1)%list.Items.Count;
                list.SelectedItem=item;
                var kind=(ServiceKind)item.Tag;
                var active=panel.FixtureModel().Api;
                if(active.Service!=kind || active.BaseUrl!=ApiSettings.Defaults(kind).BaseUrl.TrimEnd('/') ||
                    active.Model!=ApiSettings.Defaults(kind).Model || active.Key=="temporary-dummy")
                    throw new Exception("Profile switching failed "+kind);
            }
            File.WriteAllText(path,$"PASS UI profiles={list.Items.Count} keyIsolation=True");
            return 0;
        }
        catch(Exception e){ File.WriteAllText(path,e.GetType().Name+" "+e.Message+" "+e.StackTrace);return 1; }
    }

    internal static async Task<int> CheckVision(string? localModel=null)
    {
        string path=localModel==null ? "vision-live.txt" : "ollama-live.txt";
        try
        {
            var api=localModel!=null ? new ApiSettings { Service=ServiceKind.Compatible,
                Model=localModel,BaseUrl=ApiSettings.LocalServers[0] } :
                File.Exists(ApiSettings.FilePath) ? ApiSettings.Load(ApiSettings.FilePath) : ApiSettings.Detect();
            using var timeout=new CancellationTokenSource(70000);
            var client=new DeepSeek(api.Key){Api=api};
            if (localModel!=null) await client.TestConnection(timeout.Token);
            bool missed=false;
            try { await client.TestVision(timeout.Token); }
            catch(InvalidOperationException) when(localModel!=null) {missed=true;}
            // Independent frame, no control descriptions or coordinates.
            // Use the production action planner but never dispatch input.
            var sample=DeepSeek.VisionSample();
            var view=new Snapshot(new(0,0,sample.Width,sample.Height),[],sample.Image);
            var plan=await client.Next("Click the center of the red tile once.",
                new Target(0,0,"Palette","Palette"),view,[],timeout.Token);
            if(localModel!=null) File.AppendAllText("test-palette.txt",$"red={sample.Order.IndexOf('R')} (zero based) plan={JsonSerializer.Serialize(plan.Actions)}\n");
            if(missed) throw new Exception("Vision test failed");
            if (plan.Actions is not [{ Op:"point", X:>=0 and <1000, Y:>=0 and <1000 } point] ||
                point.X*sample.Order.Length/1000!=sample.Order.IndexOf('R') ||
                point.X*sample.Order.Length%1000 is <40 or >960)
                throw new Exception("Vision read the colors but did not locate the requested tile.");
            File.WriteAllText(path,$"PASS service={api.Service} randomized JPEG, correct order and JSON, planner point in target");
            return 0;
        }
        catch(Exception e){ File.WriteAllText(path,e.GetType().Name+" "+e.Message);return 1; }
    }

    static async Task CheckProviders(CancellationToken ct)
    {
        if(ModelProvider.All.Select(p=>p.Kind).Distinct().Count()!=Enum.GetValues<ServiceKind>().Length ||
            (int)ServiceKind.Compatible!=2) throw new Exception("Missing provider or changed stored ID");
        var launch=new ProcessStartInfo();
        foreach(var p in ModelProvider.All)
        {
            launch.Environment[p.KeyVariable]="dummy";
            var api=ApiSettings.Defaults(p.Kind,k=>k==p.KeyVariable?"fake":k==p.ModelVariable?"sample":
                k=="OPENSKYDIVE_BASE_URL"?"http://127.0.0.1:1234/v1":null);
            if(p.Kind!=ServiceKind.Compatible)
            {
                if(ApiSettings.Detect(k=>k==p.KeyVariable?"fake":null).Service!=p.Kind)
                    throw new Exception("Credential discovery failed "+p.Kind);
                try
                {
                    new ApiSettings{Service=p.Kind,Key="fake",Model="sample",BaseUrl="https://test.invalid"}.Validate();
                    throw new Exception("Allowed endpoint substitution");
                }
                catch(InvalidOperationException){}
            }
            var handler=new CheckTransport((req,body,n)=>{
                using var doc=JsonDocument.Parse(body);
                var messages=doc.RootElement.GetProperty("messages");
                var image=messages[messages.GetArrayLength()-1].GetProperty("content")[1];
                var base64=p.Claude?image.GetProperty("source").GetProperty("data").GetString()!:
                    image.GetProperty("image_url").GetProperty("url").GetString()!.Split(',')[1];
                using var data=new MemoryStream(Convert.FromBase64String(base64));
                var jpeg=BitmapFrame.Create(data,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
                var rgb=new FormatConvertedBitmap(jpeg,PixelFormats.Rgb24,null,0);
                var pixels=new byte[rgb.PixelWidth*rgb.PixelHeight*3];
                rgb.CopyPixels(pixels,rgb.PixelWidth*3,0);
                var order="";
                for(int i=0;i<6;i++)
                {
                    int pos=(rgb.PixelWidth*(rgb.PixelHeight/2)+(2*i+1)*rgb.PixelWidth/12)*3;
                    int mask=(pixels[pos]>128?4:0)+(pixels[pos+1]>128?2:0)+(pixels[pos+2]>128?1:0);
                    order+="KBG?R?YW"[mask];
                }
                var text=JsonSerializer.Serialize(new {order});
                return new(HttpStatusCode.OK){Content=p.Claude?
                    JsonContent.Create(new {stop_reason="end_turn",content=new[]{new{type="text",text}}}):
                    JsonContent.Create(new {choices=new[]{new {message=new{content=text}}}})};
            });
            using var http=new HttpClient(handler);
            await new DeepSeek(api.Key,transport:http){Api=api}.TestVision(ct);
            if(handler.Requests!=1) throw new Exception("Extra request");
        }
        ApiSettings.StripKeys(launch);
        if(ModelProvider.All.Any(p=>launch.Environment.ContainsKey(p.KeyVariable))) throw new Exception("Key leaked");
        using var cut=JsonDocument.Parse("""{"stop_reason":"max_tokens","content":[{"type":"text","text":"{}"}]}""");
        try {ProviderProtocol.ReadClaude(cut.RootElement);throw new Exception("Partial Claude result accepted");}
        catch(JsonException){}
    }
}
