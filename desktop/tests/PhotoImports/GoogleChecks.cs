using System.Diagnostics;
using System.Net;
using System.Text;
using InhousePhotos;

static partial class Tests {
  sealed class GoogleApi:HttpMessageHandler {
    public int Closed,Tokens,Items,Downloads;
    public bool ExtraScope;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) {
      var url=request.RequestUri;
      var method=request.Method;
      HttpResponseMessage JsonResponse(string data)=>new(HttpStatusCode.OK){Content=new StringContent(data,Encoding.UTF8,"application/json")};
      Check(url.Scheme=="https"&&!url.AbsoluteUri.Contains("synthetic-"),"no tokens in URL");
      if(url.AbsoluteUri=="https://oauth2.googleapis.com/token") {
        var data=await request.Content.ReadAsStringAsync(token);
        Check(method==HttpMethod.Post&&data.Contains("client_secret=synthetic-private-value")&&data.Contains("code_verifier=")&&data.Contains("grant_type=authorization_code"),"desktop code exchange");
        Tokens++;
        return JsonResponse("{\"access_token\":\"synthetic-real-access\",\"expires_in\":3600,\"refresh_token\":\"synthetic-refresh\",\"scope\":\""+GooglePhotos.Scope+(ExtraScope?" another":"")+"\"}");
      }
      Check(request.Headers.Authorization?.ToString()=="Bearer synthetic-real-access","use only Google token for Google");
      if(url.Host=="photospicker.googleapis.com") {
        if(url.AbsolutePath=="/v1/sessions"&&method==HttpMethod.Post)
          return JsonResponse("{\"id\":\"session123\",\"pickerUri\":\"https://photos.google.com/picker/demo\",\"pollingConfig\":{\"pollInterval\":\"1s\",\"timeoutIn\":\"10s\"}}");
        if(url.AbsolutePath=="/v1/sessions/session123"&&method==HttpMethod.Get)
          return JsonResponse("{\"id\":\"session123\",\"mediaItemsSet\":true}");
        if(url.AbsolutePath=="/v1/sessions/session123"&&method==HttpMethod.Delete) {
          Closed++;
          return JsonResponse("{}");
        }
        if(url.AbsolutePath=="/v1/mediaItems"&&method==HttpMethod.Get) {
          Check(url.Query.Contains("sessionId=session123")&&url.Query.Contains("pageSize=100"),"poll picker pages");
          Items++;
          if(!url.Query.Contains("pageToken="))return JsonResponse("""
            {"mediaItems":[{"id":"photo","type":"PHOTO","createTime":"2020-02-29T00:00:00Z","mediaFile":{"filename":"playa.jpg","baseUrl":"https://lh3.googleusercontent.com/a/abc","mimeType":"image/jpeg"}}],"nextPageToken":"page 2"}
            """);
          return JsonResponse("""
            {"mediaItems":[{"id":"video","type":"VIDEO","createTime":"2020-02-29T00:00:00Z","mediaFile":{"filename":"mar.mp4","baseUrl":"https://lh3.googleusercontent.com/a/def","mimeType":"video/mp4"}},{"id":"photo"}]}
            """);
        }
      }
      if(url.Host=="lh3.googleusercontent.com"&&method==HttpMethod.Get) {
        Check(url.AbsolutePath=="/a/abc=d"||url.AbsolutePath=="/a/def=dv","original photo or video download parameter");
        Downloads++;
        var response=new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(Encoding.UTF8.GetBytes("original bytes"))};
        response.Content.Headers.ContentType=new System.Net.Http.Headers.MediaTypeHeaderValue(url.AbsolutePath.EndsWith("dv")?"video/mp4":"image/jpeg");
        return response;
      }
      throw new Exception("Unexpected Google endpoint or operation");
    }
  }

  static async Task Browser(DesktopClient config,GooglePhotos picker,string mode) {
    using var browser=new Process();
    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
    var login=new GoogleLogin(config,picker,url=>{
      browser.StartInfo=new ProcessStartInfo("node"){UseShellExecute=false};
      browser.StartInfo.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory,"browser.cjs"));
      browser.StartInfo.ArgumentList.Add(url);browser.StartInfo.ArgumentList.Add(mode);
      browser.Start();
    });
    if(mode=="cancel")await Expect<OperationCanceledException>(()=>login.Run(timeout.Token),"state mismatch");
    else await login.Run(timeout.Token);
    await browser.WaitForExitAsync(timeout.Token);
    Check(browser.ExitCode==0,"browser sign-in flow ("+mode+")");
  }
  static async Task GoogleChecks(string root) {
    var config=new DesktopClient{client_id="123-test.apps.googleusercontent.com",client_secret="synthetic-private-value"};
    await Expect<IOException>(()=>Task.FromResult(GooglePhotos.PickerUrl("https://photos.google.com.invalid/test")),"picker host");
    foreach(var url in new[]{"http://lh3.googleusercontent.com/a","https://googleusercontent.com.invalid/a","https://lh3.googleusercontent.com/a?t=1","https://user@lh3.googleusercontent.com/a"})
      await Expect<IOException>(()=>Task.FromResult(GooglePhotos.MediaUrl(new PickerItem{type="PHOTO",mediaFile=new PickerFile{baseUrl=url}})),"untrusted host");
    Check(GooglePhotos.Seconds("2.5s",1)==2.5&&GooglePhotos.Seconds("0s",1)==0,"honor Google poll hints");
    var denied=new GoogleApi{ExtraScope=true};
    using(var invalid=new GooglePhotos(config,root,denied))
      await Expect<IOException>(()=>invalid.Connect("test",new string('s',43),"http://127.0.0.1:9000/",default),"reject broad scope");
    var stopped=new GoogleApi();
    using(var cancelled=new GooglePhotos(config,root,stopped))await Browser(config,cancelled,"cancel");
    Check(stopped.Tokens==0,"mismatched state does not exchange a grant");
    var api=new GoogleApi();var local=new LibraryApi{FromGoogle=true};
    using var library=new ImmichImports(Library,"test-session","local",root,null,local);
    await library.VerifyAccount(default);
    using var picker=new GooglePhotos(config,root,api);
    await Browser(config,picker,"success");
    await picker.WaitForSelection(default);
    var report=new ImportReport();
    await picker.Import(library,report,null,default);
    await picker.Finish();
    Check(api.Tokens==1&&api.Items==2&&api.Downloads==2&&api.Closed==1,"OAuth, polling, pagination, cleanup");
    Check(report.Imported==1&&report.Duplicates==1&&report.Failures==0,"Google import via library API");
    Check(!Directory.EnumerateFiles(root,"*.partial").Any(),"no temporary original left on disk");
  }
}
