using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using InhousePhotos;

static partial class Tests {
  sealed class DriveApi:HttpMessageHandler {
    public readonly byte[][] Data;
    public int Sessions,Refreshes,Media,ListCalls;
    public bool RefreshUnavailable,OnePageUnavailable,Denied,RejectCode;
    public CancellationTokenSource CancelDuringRead;
    public bool Interrupted,Corrupt,Overflow,WrongRange,Repeat,Changed,Incomplete,OnlyFirst;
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
          if(RefreshUnavailable&&Refreshes==1)return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
          return JsonResponse(new GoogleAccess{access_token="synthetic-real-access",expires_in=3600});
        }
        Sessions++;
        if(RejectCode)return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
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
        if(Denied)return new HttpResponseMessage(HttpStatusCode.Forbidden);
        if(CancelDuringRead!=null){
          CancelDuringRead.Cancel();
          return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        }
        if(OnePageUnavailable&&page) {
          OnePageUnavailable=false;
          return new HttpResponseMessage(HttpStatusCode.RequestTimeout);
        }
        var old=Item(1,"20250201T090809Z");
        var unrelated=Item(1);unrelated.name="private.zip";
        var foreign=Item(1,"20261227T195900Z");foreign.ownedByMe=false;
        var trashed=Item(2,"20261228T120500Z");trashed.trashed=true;
        return JsonResponse(new DriveList{
          nextPageToken=!page||Repeat?"another / page":null,incompleteSearch=Incomplete,
          files=page?new[]{Item(1),foreign,trashed}:OnlyFirst?new[]{unrelated,old}:new[]{unrelated,old,Item(2)}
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

  static async Task WatchLaterParts() {
    var now=new DateTime(2026,12,24,17,0,0,DateTimeKind.Utc);
    int reads=0;
    Task Next(TimeSpan span,CancellationToken token) {
      now=now.Add(span);
      return Task.CompletedTask;
    }
    var start=now;
    Check(await DriveArrival.WaitForExtra(()=>Task.FromResult(++reads==17),default,false,Next,()=>now)&&
      now-start==TimeSpan.FromSeconds(17*45),"a later Drive part can arrive after the initial upload finished");
    start=now;reads=0;
    Check(!await DriveArrival.WaitForExtra(()=>{reads++;return Task.FromResult(false);},default,false,Next,()=>now)&&
      now-start==TimeSpan.FromHours(1)&&reads==80,"stop on time without any further parts");
    start=now;reads=0;
    Check(!await DriveArrival.WaitForExtra(()=>{reads++;return Task.FromResult(false);},default,true,Next,()=>now)&&
      now-start==TimeSpan.FromMinutes(15)&&reads==20,"a metadata-only ZIP never waits forever for photos");
    using var cancel=new CancellationTokenSource();
    reads=0;
    await Expect<OperationCanceledException>(()=>DriveArrival.WaitForExtra(
      ()=>{reads++;return Task.FromResult(false);},cancel.Token,false,
      (span,ct)=>{cancel.Cancel();return Task.CompletedTask;},()=>now),"close during wait");
    Check(reads==0,"closing the result makes no new inventory calls");
    using var midRequest=new CancellationTokenSource();
    await Expect<OperationCanceledException>(()=>DriveArrival.WaitForExtra(
      ()=>{midRequest.Cancel();return Task.FromResult(true);},midRequest.Token,false,Next,()=>now),
      "never act on a response delivered after the user closed the window");
    await Expect<IOException>(()=>DriveArrival.WaitForExtra(
      ()=>throw new IOException("changed export"),default,false,Next,()=>now),"changed export ends this watch");
    reads=0;
    Check(!await DriveArrival.WaitForExtra(()=>Task.FromResult(++reads>0),default,false,
      (span,ct)=>{now=now.AddDays(1);return Task.CompletedTask;},()=>now)&&reads==0,
      "do not resume a stale import when the PC wakes the next day");
  }

  static async Task CheckMountedDelivery(string home,string first,string second) {
    var opened=new DateTime(2026,12,24,13,21,0,DateTimeKind.Utc);
    var folder=Path.Combine(home,"Takeout");
    var delivery=new MountedTakeout(home,opened,default);
    Check(delivery.Ready(opened,default)==null,"first export has no Takeout folder yet");
    Directory.CreateDirectory(folder);
    string Part(int part,string stamp="20261224T132130Z")=>Path.Combine(folder,"takeout-"+stamp+"-3-"+part.ToString("000")+".zip");
    File.Copy(first,Part(1,"20251224T132130Z"));
    Check(delivery.Ready(opened.AddMinutes(1),default)==null,"ignore an older export that syncs later");
    var unfinished=Part(2)+".part";
    File.Copy(second,unfinished);
    File.Copy(first,Part(1));
    Check(delivery.Ready(opened.AddMinutes(2),default)==null,"wait for local streaming");
    File.Delete(unfinished);
    Check(delivery.Ready(opened.AddMinutes(3),default)==null&&delivery.Ready(opened.AddMinutes(10),default)==null,
      "keep the highest known part across directory changes");
    File.Copy(second,Part(2));
    Check(!delivery.Unchanged(default),"no previous scan for the legacy diagnostic");
    Check(delivery.Ready(opened.AddMinutes(11),default)==null,"start stable interval");
    File.SetLastWriteTimeUtc(Part(1),opened.AddMinutes(12));
    Check(delivery.Ready(opened.AddMinutes(14),default)==null,"stability resets on write");
    var files=delivery.Ready(opened.AddMinutes(17),default);
    Check(files.SequenceEqual(new[]{Part(1),Part(2)})&&!delivery.MoreParts(default),"select exactly the new complete set");
    Check(delivery.Unchanged(default),"earlier hosts can verify a completed delivery");
    using(var index=Takeout.Scan(files,default,null,true)) {
      Check(index.Matched==1&&index.Photos.Count==2&&index.Photos[0].Metadata().Favorite,"read a split mounted export");
    }
    var same=new MountedTakeout(home,opened.AddMinutes(1),default);
    Check(same.Ready(opened.AddMinutes(2),default)==null&&same.Ready(opened.AddMinutes(6),default)==null,
      "do not import an existing recent export as new");
    File.Copy(first,Part(3)+".part");
    Check(!delivery.Unchanged(default),"legacy diagnostic notices in-flight ZIPs");
    Check(delivery.MoreParts(default),"partial ZIP during upload reopens the waiting loop");
    File.Move(Part(3)+".part",Part(3));
    Check(delivery.MoreParts(default)&&delivery.Ready(opened.AddMinutes(19),default)==null,"late ZIP invalidates index");
    Check(delivery.Ready(opened.AddMinutes(22),default).Length==3&&!delivery.MoreParts(default),"wait for all three ZIPs");
    Check(delivery.Unchanged(default),"legacy diagnostic sees the newly accepted revision");
    int intervals=0;
    var checkTime=opened.AddMinutes(22);
    bool appended=await DriveArrival.WaitForExtra(()=>Task.FromResult(delivery.MoreParts(default)),default,false,
      (span,ct)=>{
        checkTime=checkTime.Add(span);
        if(++intervals==8)File.Copy(first,Part(4));
        return Task.CompletedTask;
      },()=>checkTime);
    Check(appended&&intervals==8&&delivery.MoreParts(default),"append after saving");
    Check(delivery.Ready(checkTime,default)==null&&delivery.Ready(checkTime.AddMinutes(3),default).Length==4,
      "recheck the stable prefix with the new part before uploading");
    File.SetLastWriteTimeUtc(Part(2),opened.AddMinutes(12));
    await Expect<IOException>(()=>Task.FromResult(delivery.MoreParts(default)),"never append on replacement");
    await Expect<IOException>(()=>Task.FromResult(delivery.Ready(opened.AddMinutes(24),default)),"never reuse a modified prefix");
    File.Copy(first,Part(1,"20261224T134501Z"));
    await Expect<IOException>(()=>Task.FromResult(delivery.Ready(opened.AddHours(1),default)),"do not switch series during a delivery");
    await Expect<OperationCanceledException>(()=>Task.FromResult(delivery.Ready(opened,new CancellationToken(true))),"stop folder polling");
  }

  static async Task MetadataFirst(string root,string folder,DesktopClient config) {
    var metadata=Path.Combine(root,"dates-only.zip");
    var images=Path.Combine(root,"photos-later.zip");
    var other=Path.Combine(root,"such-as-a-drive-document.zip");
    const string dir="Takeout/Google Photos/2020/";
    Part(metadata,(dir+"playa.jpg.supplemental-metadata.json",Json));
    Part(images,(dir+"playa.jpg","original bytes"));
    Part(other,(dir+"metadata.json","{\"title\":\"Vacaciones\"}"),
      ("Takeout/Drive/Google Photos/playa.jpg.json",Json));
    using(var unrelated=Takeout.Scan(new[]{other},default,null,true))
      Check(!unrelated.HasPhotoSidecars&&unrelated.Photos.Count==0,"never watch an album description or unrelated Drive folder");
    using(var mounted=Takeout.Scan(new[]{metadata},default,null,true))
      Check(mounted.Photos.Count==0&&mounted.HasPhotoSidecars,"metadata arrived before photos on Drive for desktop");
    var api=new DriveApi(File.ReadAllBytes(metadata),File.ReadAllBytes(images)){OnlyFirst=true};
    using var drive=new GooglePhotos(config,folder,api,wholeLibrary:true);
    await Browser(config,drive,"drive");
    var first=await drive.LatestTakeout(default);
    Check(first.Complete&&first.Files.Length==1,"one apparently complete archive");
    using(var copies=new DriveCopies()) {
      await drive.DownloadTakeout(first,()=>long.MaxValue,null,default,reuse:copies);
      using(var sidecars=Takeout.FromDrive(copies.Parts,default))
        Check(sidecars.HasPhotoSidecars&&sidecars.Photos.Count==0,"direct connection identifies a metadata-only ZIP");
      var now=DateTime.UtcNow;
      int checks=0;
      DriveBatch next=null;
      bool received=await DriveArrival.WaitForExtra(async ()=>{
        next=await drive.LatestTakeout(default);
        return first.HasMore(next);
      },default,true,(delay,ct)=>{
        now=now.Add(delay);
        if(++checks==11)api.OnlyFirst=false;
        return Task.CompletedTask;
      },()=>now);
      Check(received&&checks==11&&next.Complete&&next.Files.Length==2,"observe the rest of the approved export");
      await drive.DownloadTakeout(next,()=>long.MaxValue,null,default,reuse:copies);
      using var joined=Takeout.FromDrive(copies.Parts,default);
      Check(api.Media==2&&joined.Matched==1&&joined.Photos.Count==1&&
        joined.Photos[0].Metadata().Taken.Value.ToUnixTimeSeconds()==1582934400&&joined.Photos[0].Metadata().Favorite,
        "reuse the first ZIP with the new originals and their Google capture date");
      Check(!next.HasMore(next),"same export is not a new part");
      var changed=api.Item(1);changed.version="55";
      foreach(var invalid in new[]{null,first,DriveBatch.Latest(new[]{api.Item(1,"20271201T120000Z")}),
          DriveBatch.Latest(new[]{changed,api.Item(2)})})
        await Expect<StopImport>(()=>Task.FromResult(next.HasMore(invalid)),"a missing, replaced or unrelated export must stop the watch");
    }
    Check(!Directory.EnumerateFiles(folder).Any(),"release completed copies after metadata-first watch");
    await drive.Finish();
  }

  static async Task DriveChecks(string root,string first,string second) {
    var mount=Directory.CreateDirectory(Path.Combine(root,"drive-mounted")).FullName;
    var another=Directory.CreateDirectory(Path.Combine(root,"drive-other")).FullName;
    Directory.CreateDirectory(Path.Combine(mount,"private","Takeout"));
    Check(TakeoutDownloads.MountedHome(new[]{mount})==null,"do not search arbitrary folders");
    var approved=Directory.CreateDirectory(Path.Combine(mount,"Mi unidad")).FullName;
    Check(TakeoutDownloads.MountedHome(new[]{mount})==approved,"Drive for desktop, Spanish mount");
    Directory.CreateDirectory(Path.Combine(another,"My Drive","Takeout"));
    Check(TakeoutDownloads.MountedHome(new[]{mount,another})==null,"ask instead of guessing between accounts");
    Check(TakeoutDownloads.SelectedHome(mount)==approved&&TakeoutDownloads.SelectedHome(approved)==approved,
      "explicit root and account before the Takeout folder exists");
    var english=Path.Combine(another,"My Drive");
    Check(TakeoutDownloads.SelectedHome(Path.Combine(english,"Takeout"))==english,"choose a specific Drive instead of auto-detection");
    Check(TakeoutDownloads.SelectedHome(Path.Combine(mount,"private","Takeout"))==null&&
      TakeoutDownloads.SelectedHome(Path.Combine(mount,"private"))==null&&TakeoutDownloads.SelectedHome(null)==null,
      "explicit choice is limited to one account, not arbitrary folders");
    var folder=Directory.CreateDirectory(Path.Combine(root,"drive-staging")).FullName;
    var bytes=new[]{File.ReadAllBytes(first),File.ReadAllBytes(second)};
    var api=new DriveApi(bytes){Interrupted=true};
    var config=new DesktopClient{client_id="123-test.apps.googleusercontent.com",client_secret="synthetic-private-value"};
    var now=DateTime.UtcNow;
    Check(new ImportReport{Imported=210,Albums=3}.Describe()=="210 elementos nuevos · 3 álbumes","hide zero counters in the result");
    Check(new ImportReport{Duplicates=1}.Describe()=="1 ya estaba en tu biblioteca","clear result when nothing is new");
    await WatchLaterParts();
    await MetadataFirst(root,folder,config);
    await CheckMountedDelivery(approved,first,second);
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
    var waitingForRest=new DriveArrival(partTwo,true);
    Check(!waitingForRest.Ready(earlier,now)&&!waitingForRest.Ready(earlier,now.AddHours(1)),
      "an incomplete approved batch cannot revert to an older export");
    Check(!waitingForRest.Ready(partOne,now)&&!waitingForRest.Ready(partOne,now.AddHours(1)),
      "a partial inventory cannot forget a missing part");
    Check(!waitingForRest.Ready(both,now),"wait for all parts to stabilise");
    waitingForRest.Interrupted();
    Check(!waitingForRest.Ready(both,now.AddMinutes(10))&&waitingForRest.Ready(both,now.AddMinutes(13)),
      "a disconnected interval never counts as stable");
    await Expect<StopImport>(()=>Task.FromResult(new DriveArrival(earlier,true).Ready(both,now)),
      "do not silently switch exports after approval");
    var replacement=api.Item(2);replacement.version="13";
    await Expect<StopImport>(()=>Task.FromResult(waitingForRest.Ready(DriveBatch.Latest(new[]{api.Item(1),replacement}),now)),
      "refuse a replaced archive while waiting");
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
      int before=api.Media,extensions=0;
      using(var late=await drive.DownloadTakeout(partOne,()=>long.MaxValue,null,default,(fresh,ct)=>{
        extensions++;
        Check(fresh.Matches(both),"late second ZIP discovered");
        return Task.FromResult(both);
      })) {
        Check(extensions==1&&api.Media==before+2&&late.Inventory.Matches(both)&&late.Parts.Count()==2,
          "append late parts without fetching any ZIP twice");
        using var joined=Takeout.FromDrive(late.Parts,default);
        Check(joined.Matched==1&&joined.Photos[0].Metadata().Favorite,"late sidecar recognised before import");
      }
      await Expect<StopImport>(()=>drive.DownloadTakeout(partOne,()=>long.MaxValue,null,default,
        (next,ct)=>Task.FromResult(earlier)),"never append a different export");
      await Expect<StopImport>(()=>drive.DownloadTakeout(partOne,()=>long.MaxValue,null,default,
        (next,ct)=>Task.FromResult(partOne)),"do not lose a newly observed part");
      Check(!Directory.EnumerateFiles(folder).Any(),"late files cleaned on success or error");
      api.OnlyFirst=true;
      before=api.Media;
      using(var copies=new DriveCopies()) {
        await drive.DownloadTakeout(partOne,()=>long.MaxValue,null,default,reuse:copies);
        var local=new LibraryApi();
        using var library=new ImmichImports(Library,"test-session","growing",root,null,local);
        await library.VerifyAccount(default);
        var transfer=new ImmichImports.DriveTransfer(library);
        using(var single=Takeout.FromDrive(copies.Parts,default)) {
          Check(single.Matched==0&&single.Photos.Count==1,"sidecar is missing in the first ZIP");
          bool paused=false;
          Check(!await library.FromTakeout(single,new ImportReport(),null,default,transfer,
            ()=>Task.FromResult(false),()=>paused=true)&&paused&&local.Uploaded==0&&transfer.Saved.Count==0,
            "offer a short wait before sending an original without its sidecar");
          api.OnlyFirst=false;
          Check(!await library.FromTakeout(single,new ImportReport(),null,default,transfer,
            async ()=>!partOne.Matches(await drive.LatestTakeout(default)))&&local.Uploaded==0,
            "late ZIP before saving unmatched originals pauses the transfer");
        }
        await Expect<StopImport>(()=>drive.DownloadTakeout(earlier,()=>long.MaxValue,null,default,reuse:copies),
          "an earlier export cannot reuse the current files");
        var replaced=api.Item(1);replaced.version="25";
        await Expect<StopImport>(()=>drive.DownloadTakeout(DriveBatch.Latest(new[]{replaced,api.Item(2)}),
          ()=>long.MaxValue,null,default,reuse:copies),"refuse changed revisions after indexing");
        long required=1024L*1024*1024+both.Bytes-partOne.Bytes;
        await Expect<StopImport>(()=>drive.DownloadTakeout(both,()=>required-1,null,default,reuse:copies),"reserve applies to new bytes");
        await drive.DownloadTakeout(both,()=>required,null,default,reuse:copies);
        Check(api.Media==before+2&&copies.Parts.Count()==2,"keep the first stream open without downloading it again");
        using var joined=Takeout.FromDrive(copies.Parts,default);
        Check(joined.Matched==1&&joined.Photos.First().Metadata().Favorite,"re-join across late archives");
        int inspect=0;
        Check(!await library.FromTakeout(joined,new ImportReport(),null,default,transfer,()=>Task.FromResult(++inspect==2))
          &&local.Uploaded==1&&local.Created==0,"pause at unpaired boundary after a successful original");
        var summary=new ImportReport();
        using(var expanded=Takeout.FromDrive(copies.Parts,default)) {
          Check(await library.FromTakeout(expanded,summary,null,default,transfer,()=>Task.FromResult(false)),
            "finish after reopening the whole set");
          Check(summary.Imported==1&&summary.Duplicates==1&&summary.Albums==1&&local.Uploaded==2&&local.Created==1,
            "each accepted original is sent and counted once and albums use the remembered IDs");
          using var other=new ImmichImports(Library,"test-session","other",root,null,new LibraryApi());
          await Expect<ImportSignInRequired>(()=>other.FromTakeout(expanded,new ImportReport(),null,default,transfer),
            "receipts cannot cross accounts");
        }
      }
      Check(!Directory.EnumerateFiles(folder).Any(),"remove every temporary on append");
      using var cancelled=new CancellationTokenSource();
      await Expect<OperationCanceledException>(()=>drive.DownloadTakeout(both,()=>long.MaxValue,(i,n)=>cancelled.Cancel(),cancelled.Token),"cancel batch");
      await Expect<OperationCanceledException>(()=>drive.WaitForTakeout(both,null,cancelled.Token),"cancel pending export");
      await drive.Finish();
      await Expect<IOException>(()=>drive.LatestTakeout(default),"no grant after completion");
    }
    using(var picker=new GooglePhotos(config,folder,new DriveApi(bytes)))
      await Expect<InvalidOperationException>(()=>picker.LatestTakeout(default),"never reuse Picker grant");
    var reconnect=new DriveApi(bytes){RefreshUnavailable=true};
    using(var recovering=new GooglePhotos(config,folder,reconnect,wholeLibrary:true)) {
      await recovering.Connect("demo",new string('q',43),"http://127.0.0.1:7020/",default);
      var batch=await recovering.LatestTakeout(default);
      Check(batch.Matches(both)&&reconnect.Refreshes==2&&reconnect.Sessions==1,"temporary refresh outage never reuses the consent code");
      reconnect.OnePageUnavailable=true;
      using(var copy=await recovering.DownloadTakeout(batch,()=>long.MaxValue,null,default)) {
        Check(copy.Inventory.Matches(batch)&&reconnect.ListCalls==6&&reconnect.Media==2,
          "restart an interrupted inventory from page one without downloading any ZIP twice");
      }
      reconnect.Denied=true;
      await Expect<StopImport>(()=>recovering.LatestTakeout(default),"no retry on revoked permissions");
      Check(reconnect.ListCalls==7,"permission failures stop immediately");
      reconnect.Denied=false;
      using var stop=new CancellationTokenSource();
      reconnect.CancelDuringRead=stop;
      await Expect<OperationCanceledException>(()=>recovering.LatestTakeout(stop.Token),"cancel pending reconnect");
      Check(reconnect.ListCalls==8&&reconnect.Sessions==1,"cancel leaves no Drive requests running");
    }
    var refusal=new DriveApi(bytes){RejectCode=true};
    using(var unavailable=new GooglePhotos(config,folder,refusal,wholeLibrary:true)) {
      await Expect<IOException>(()=>unavailable.Connect("demo",new string('q',43),"http://127.0.0.1:7020/",default),"one-use code rejected");
      Check(refusal.Sessions==1&&refusal.Refreshes==0&&refusal.ListCalls==0,"no automatic login after consent fails");
    }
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
