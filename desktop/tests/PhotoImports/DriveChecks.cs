using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using InhousePhotos;

static partial class Tests {
  sealed class DriveApi:HttpMessageHandler {
    public readonly byte[][] Data;
    public int Sessions,Refreshes,Media,ListCalls;
    public bool Interrupted,Corrupt,Overflow,WrongRange,Repeat,Changed,Incomplete;
    public string Scope=GooglePhotos.DriveScope;
    public DriveApi(params byte[][] data) {Data=data;}
    public DriveArchive Item(int i,string date="20261224T132130Z") {
      var value=Data[i-1];
      return new DriveArchive{
        name="takeout-"+date+"-3-"+i.ToString("000")+".zip",id="archive_"+i,size=value.Length.ToString(),
        version=Changed&&Media>0?"12":"11",ownedByMe=true,capabilities=new DriveCapabilities{canDownload=true},
        sha256Checksum=i==1?Convert.ToHexString(SHA256.HashData(value)):null,
        md5Checksum=i==2?Convert.ToHexString(MD5.HashData(value)):null
      };
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) {
      var url=request.RequestUri;
      HttpResponseMessage JsonResponse<T>(T value)=>new(HttpStatusCode.OK){Content=new ByteArrayContent(ImportJson.Write(value))};
      Check(url.Scheme=="https"&&string.IsNullOrEmpty(url.UserInfo)&&!url.Query.Contains("synthetic-"),"no Drive token in URL");
      if(url.AbsoluteUri=="https://oauth2.googleapis.com/token") {
        var body=await request.Content.ReadAsStringAsync(token);
        Check(request.Method==HttpMethod.Post&&body.Contains("client_secret=synthetic-private-value"),"desktop secret only to Google");
        if(body.Contains("grant_type=refresh_token")) {
          Refreshes++;Check(body.Contains("refresh_token=synthetic-refresh"),"valid refresh from process memory");
          return JsonResponse(new GoogleAccess{access_token="synthetic-real-access",expires_in=3600});
        }
        Sessions++;
        Check(body.Contains("code_verifier=")&&body.Contains("grant_type=authorization_code"),"Drive OAuth PKCE");
        return JsonResponse(new GoogleAccess{access_token="synthetic-real-access",expires_in=30,refresh_token="synthetic-refresh",scope=Scope});
      }
      Check(request.Method==HttpMethod.Get&&url.Host=="www.googleapis.com","Drive operations are read-only");
      Check(request.Headers.Authorization?.ToString()=="Bearer synthetic-real-access","Google grant stays at Google");
      if(url.AbsolutePath=="/drive/v3/files") {
        ListCalls++;
        var query=Uri.UnescapeDataString(url.Query);
        Check(query.Contains("trashed = false and 'me' in owners and name contains 'takeout-'")&&query.Contains("spaces=drive"),"only inventory own Takeout archives");
        bool page=query.Contains("pageToken=another / page");
        var old=Item(1,"20250201T090809Z");
        var unrelated=Item(1);unrelated.name="private.zip";
        var foreign=Item(1,"20261227T195900Z");foreign.ownedByMe=false;
        var trashed=Item(2,"20261228T120500Z");trashed.trashed=true;
        return JsonResponse(new DriveList{
          nextPageToken=!page||Repeat?"another / page":null,incompleteSearch=Incomplete,
          files=page?new[]{Item(1),foreign,trashed}:new[]{unrelated,old,Item(2)}
        });
      }
      if(!url.AbsolutePath.StartsWith("/drive/v3/files/archive_"))throw new Exception("Unexpected Google endpoint");
      Check(url.Query=="?alt=media","no export link or credentials");
      var item=Data[int.Parse(url.Segments.Last().Split('_')[1])-1];
      var bytes=item.ToArray();
      if(Corrupt)bytes[0]^=1;
      Media++;
      if(Interrupted&&Media==1) {
        var partial=new StreamContent(new MemoryStream(bytes[..(bytes.Length/2)]));
        partial.Headers.ContentLength=bytes.Length;
        return new HttpResponseMessage(HttpStatusCode.OK){Content=partial};
      }
      if(Interrupted&&Media==2) {
        var start=bytes.Length/2;
        Check(request.Headers.Range?.Ranges.Single().From==start,"resume exactly at previous byte count");
        var content=new ByteArrayContent(bytes[start..]);
        content.Headers.ContentRange=new ContentRangeHeaderValue(WrongRange?0:start,bytes.Length-1,bytes.Length);
        return new HttpResponseMessage(HttpStatusCode.PartialContent){Content=content};
      }
      if(Overflow)bytes=bytes.Concat(new byte[]{1}).ToArray();
      return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)};
    }
  }

  static async Task DriveChecks(string root,string first,string second) {
    var mount=Directory.CreateDirectory(Path.Combine(root,"drive-mounted")).FullName;
    var another=Directory.CreateDirectory(Path.Combine(root,"drive-other")).FullName;
    Directory.CreateDirectory(Path.Combine(mount,"private","Takeout"));
    Check(TakeoutDownloads.MountedFolder(new[]{mount})==null,"do not search arbitrary folders");
    var approved=Directory.CreateDirectory(Path.Combine(mount,"Mi unidad","Takeout")).FullName;
    Check(TakeoutDownloads.MountedFolder(new[]{mount})==approved,"Drive for desktop, Spanish mount");
    Directory.CreateDirectory(Path.Combine(another,"My Drive","Takeout"));
    Check(TakeoutDownloads.MountedFolder(new[]{mount,another})==null,"ask instead of guessing between accounts");
    var folder=Directory.CreateDirectory(Path.Combine(root,"drive-staging")).FullName;
    var bytes=new[]{File.ReadAllBytes(first),File.ReadAllBytes(second)};
    var api=new DriveApi(bytes){Interrupted=true};
    var config=new DesktopClient{client_id="123-test.apps.googleusercontent.com",client_secret="synthetic-private-value"};
    var now=DateTime.UtcNow;
    var partOne=DriveBatch.Latest(new[]{api.Item(1)});
    var partTwo=DriveBatch.Latest(new[]{api.Item(2)});
    var both=DriveBatch.Latest(new[]{api.Item(2),api.Item(1)});
    var earlier=DriveBatch.Latest(new[]{api.Item(1,"20250201T090809Z")});
    Check(!partTwo.Complete&&!partTwo.Matches(partOne)&&both.Complete&&both.Files.First().id=="archive_1","order and detect gaps");
    var userWaiting=new DriveArrival(earlier);
    Check(!userWaiting.Ready(earlier,now)&&!userWaiting.Ready(earlier,now.AddHours(1)),"never auto-import previous export");
    Check(!userWaiting.Ready(partTwo,now)&&!userWaiting.Ready(partTwo,now.AddMinutes(10)),"do not accept gaps");
    Check(!userWaiting.Ready(partOne,now)&&!userWaiting.Ready(both,now.AddMinutes(2))&&
      !userWaiting.Ready(both,now.AddMinutes(4))&&userWaiting.Ready(both,now.AddMinutes(5)),"stability resets on late part");
    await Expect<StopImport>(()=>Task.FromResult(DriveBatch.Latest(new[]{api.Item(1),api.Item(1)})),"ambiguous copy");
    var mixed=api.Item(2);mixed.name=mixed.name.Replace("-3-002","-4-002");
    await Expect<StopImport>(()=>Task.FromResult(DriveBatch.Latest(new[]{api.Item(1),mixed})),"mixed export group");
    var unrelated=api.Item(1);unrelated.name="takeout-20261224T132130Z-001.zip/../../a";
    Check(DriveBatch.Latest(new[]{unrelated})==null,"not a Google download");
    foreach(var mutate in new Action<DriveArchive>[]{
        x=>x.id="../../../two",x=>x.id="file?alt=media",x=>x.size="-2",x=>x.size="99999999999999",
        x=>x.capabilities.canDownload=false,x=>x.version=null,x=>x.sha256Checksum=new string('g',64)}) {
      var item=api.Item(1);mutate(item);
      await Expect<StopImport>(()=>Task.FromResult(DriveBatch.Latest(new[]{item})),"invalid archive descriptor");
    }
    using(var drive=new GooglePhotos(config,folder,api,wholeLibrary:true)) {
      await Browser(config,drive,"drive");
      var selected=await drive.LatestTakeout(default);
      Check(selected.Matches(both)&&api.ListCalls==2&&api.Refreshes==1,"separate read-only login, filtered pages and refresh");
      await Expect<StopImport>(()=>drive.DownloadTakeout(partTwo,()=>long.MaxValue,null,default),"do not download missing parts");
      await Expect<StopImport>(()=>drive.DownloadTakeout(selected,()=>selected.Bytes,null,default),"leave disk headroom");
      Check(api.Media==0,"no download until checks pass");
      long done=0;
      using(var copy=await drive.DownloadTakeout(selected,()=>long.MaxValue,(part,n)=>done=n,default))
      using(var index=Takeout.FromDrive(copy.Parts,default)) {
        Check(index.Photos.Count==2&&index.Matched==1&&done==both.Bytes&&api.Media==3,"download, resume, join remote sidecar");
        Check(index.Photos[0].Metadata().Taken.Value.ToUnixTimeSeconds()==1582934400,"Drive preserves capture time");
        Check(index.Photos[0].Metadata().Favorite&&index.Photos[0].Metadata().Archived,"favorite and archive from separate ZIP");
        Check(System.Text.Encoding.UTF8.GetString(index.Photos[0].Metadata().Sidecar()).Contains("40,25.008N"),"original GPS");
        var local=new LibraryApi();
        using var library=new ImmichImports(Library,"test-session","drive-only",root,null,local);
        await library.VerifyAccount(default);
        var report=new ImportReport();
        await library.FromTakeout(index,report,null,default);
        Check(report.Imported==1&&report.Duplicates==1&&report.Albums==1&&report.Failures==0,"Drive to local library and album");
      }
      Check(!Directory.EnumerateFiles(folder).Any(),"successful download removes temporary files");
      using var cancelled=new CancellationTokenSource();
      await Expect<OperationCanceledException>(()=>drive.DownloadTakeout(both,()=>long.MaxValue,(i,n)=>cancelled.Cancel(),cancelled.Token),"cancel batch");
      await Expect<OperationCanceledException>(()=>drive.WaitForTakeout(both,null,cancelled.Token),"cancel pending export");
      await drive.Finish();
      await Expect<IOException>(()=>drive.LatestTakeout(default),"no grant after completion");
    }
    using(var picker=new GooglePhotos(config,folder,new DriveApi(bytes)))
      await Expect<InvalidOperationException>(()=>picker.LatestTakeout(default),"never reuse Picker grant");
    foreach(var denied in new[]{GooglePhotos.Scope,GooglePhotos.DriveScope+" other","https://www.googleapis.com/auth/drive"}) {
      using var rejected=new GooglePhotos(config,folder,new DriveApi(bytes){Scope=denied},wholeLibrary:true);
      await Expect<IOException>(()=>rejected.Connect("demo",new string('d',43),"http://127.0.0.1:7020/",default),"refuse non-readonly Drive scope");
    }
    foreach(var failure in new[]{new DriveApi(bytes){Corrupt=true},new DriveApi(bytes){Overflow=true},
      new DriveApi(bytes){Changed=true},new DriveApi(bytes){Interrupted=true,WrongRange=true},new DriveApi(bytes){Repeat=true},
      new DriveApi(bytes){Incomplete=true}}) {
      using var bad=new GooglePhotos(config,folder,failure,wholeLibrary:true);
      await bad.Connect("demo",new string('f',43),"http://127.0.0.1:7020/",default);
      await Expect<StopImport>(async()=>{
        var selected=await bad.LatestTakeout(default);
        using var copy=await bad.DownloadTakeout(selected,()=>long.MaxValue,null,default);
      },"reject incomplete or changed export");
      Check(!Directory.EnumerateFiles(folder).Any(),"always clean up after cancelled or broken transfer");
    }
  }
}
