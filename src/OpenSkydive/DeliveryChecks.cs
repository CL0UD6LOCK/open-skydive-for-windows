using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpenSkydive;

internal static partial class Acceptance
{
    sealed class CheckTransport(Func<HttpRequestMessage,string,int,HttpResponseMessage> handler):HttpMessageHandler
    {
        internal int Requests;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct) =>
            handler(req,req.Content==null?"":await req.Content.ReadAsStringAsync(ct),++Requests);
    }

    internal static async Task<int> VerifyDelivery(bool live)
    {
        string report=live?"api-live.txt":"delivery-test.txt";
        try
        {
            using var timeout = new CancellationTokenSource(45000);
            if(live)
            {
                var real=ApiSettings.Defaults(ServiceKind.DeepSeek);
                await new DeepSeek(real.Key){Api=real}.TestConnection(timeout.Token);
                File.WriteAllText(report,"ok=True service=DeepSeek JSON=True");
                return 0;
            }
            static void Guard(bool ok)
            {
                if(!ok)throw new Exception("Verification failed");
            }
            var env=new Dictionary<string,string>{{"OPENAI_API_KEY","fake-openai"},{"DEEPSEEK_API_KEY","fake-deepseek"}};
            string? Read(string key)=>env.GetValueOrDefault(key);
            Guard(ApiSettings.Detect(Read).Service==ServiceKind.DeepSeek);
            env.Remove("DEEPSEEK_API_KEY");
            Guard(ApiSettings.Detect(Read).Key=="fake-openai");
            env["OPENSKYDIVE_BASE_URL"]="http://127.0.0.1:1234/v1/";
            env["OPENSKYDIVE_MODEL"]="test";
            var local=ApiSettings.Detect(Read);
            local.Validate();
            Guard(local.Key=="" && local.Endpoint("chat/completions").AbsolutePath=="/v1/chat/completions");
            foreach(string url in new[]{"http://example.org","https://bad@example.com","https://example.com/?key=test","file:///tmp"})
            {
                try {new ApiSettings{Service=ServiceKind.Compatible,BaseUrl=url,Key="fake",Model="test"}.Validate();throw new Exception("unsafe URL");}
                catch(InvalidOperationException){}
            }
            env["DEEPSEEK_API_KEY"]="fake-deepseek";
            foreach(ServiceKind kind in Enum.GetValues<ServiceKind>())
            {
                var api=ApiSettings.Defaults(kind,Read);
                var handler=new CheckTransport((req,body,n)=>{
                    using var json=JsonDocument.Parse(body);
                    var root=json.RootElement;
                    Guard(req.RequestUri==api.Endpoint("chat/completions") && root.GetProperty("model").GetString()==api.Model);
                    Guard((req.Headers.Authorization?.Parameter??"")==api.Key);
                    Guard(root.TryGetProperty("thinking",out _)==(kind==ServiceKind.DeepSeek));
                    Guard(root.TryGetProperty("max_completion_tokens",out _)==(kind==ServiceKind.OpenAI));
                    if(kind==ServiceKind.Compatible && n==1)return new(HttpStatusCode.BadRequest);
                    Guard(root.TryGetProperty("response_format",out _)==(n==1));
                    return new(HttpStatusCode.OK){Content=new StringContent("{\"choices\":[{\"message\":{\"content\":\"{\\\"ok\\\":true}\"}}]}")};
                });
                using var http=new HttpClient(handler);
                await new DeepSeek(api.Key,transport:http){Api=api}.TestConnection(timeout.Token);
                Guard(handler.Requests==(kind==ServiceKind.Compatible?2:1));
            }
            using var list=new HttpClient(new CheckTransport((req,_,_)=>{
                Guard(req.Method==HttpMethod.Get && req.RequestUri!.IsLoopback && req.Headers.Authorization==null);
                return new(HttpStatusCode.OK){Content=new StringContent("{\"data\":[{\"id\":\"test\"},{\"id\":\"test\"}]}")};
            }));
            Guard((await ApiSettings.Discover(ApiSettings.LocalServers[0],list)).Single()=="test");
            var path=Path.GetFullPath("test.dat");
            var test=ApiSettings.Defaults(ServiceKind.OpenAI,Read);
            test.Save(path);
            Guard(ApiSettings.Load(path).Key==test.Key && !File.ReadAllText(path).Contains(test.Key));
            File.Delete(path);
            byte[] data=[9,5,3,1];
            var digest=Convert.ToHexString(SHA256.HashData(data));
            var pkg=ReleaseUpdates.Package;
            var asset=new {name=pkg,digest="sha256:"+digest,size=data.Length,browser_download_url=$"https://github.com/{ReleaseUpdates.Repo}/releases/download/v1.2.3/{pkg}"};
            var release=new {draft=false,prerelease=false,tag_name="v1.2.3",assets=new[]{asset}};
            var old=new Version(1,2,2);
            var update=ReleaseUpdates.Parse(JsonSerializer.SerializeToElement(release),old)!;
            Guard(update.Version==new Version(1,2,3));
            Guard(ReleaseUpdates.Parse(JsonSerializer.SerializeToElement(release),update.Version)==null);
            Guard(ReleaseUpdates.Parse(JsonSerializer.SerializeToElement(release with{prerelease=true}),old)==null);
            Guard(ReleaseUpdates.Parse(JsonSerializer.SerializeToElement(release with{draft=true}),old)==null);
            try{ReleaseUpdates.Parse(JsonSerializer.SerializeToElement(release with{assets=new[]{asset with{browser_download_url="https://example.org/file"}}}),old);throw new Exception("wrong host");}
            catch(InvalidDataException){}
            using var download=new HttpClient(new CheckTransport((req,_,_)=>new(HttpStatusCode.OK){Content=new ByteArrayContent(data)}));
            var saved=await ReleaseUpdates.Download(update,"cache",timeout.Token,download);
            Guard(File.ReadAllBytes(saved).SequenceEqual(data));
            File.WriteAllBytes(saved,[0,0,0,0]);
            using var corrupt=new HttpClient(new CheckTransport((req,_,_)=>new(HttpStatusCode.OK){Content=new ByteArrayContent([1,2,3,4])}));
            try{await ReleaseUpdates.Download(update,"cache",timeout.Token,corrupt);throw new Exception("bad hash");}
            catch(InvalidDataException){}
            File.Delete(saved);
            File.WriteAllText(report,"ok=True profiles=3 discovery=True DPAPI=True stableOnly=True digest=True");
            return 0;
        }
        catch(Exception ex){File.WriteAllText(report,ex.GetType().Name+" "+ex.StackTrace);return 1;}
    }
}
