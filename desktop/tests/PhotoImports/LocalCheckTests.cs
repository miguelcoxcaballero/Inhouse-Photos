using InhousePhotos;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;

static partial class Tests {
  sealed class ExistingLibrary:HttpMessageHandler {
    public readonly Dictionary<string,string> Assets=new();
    public readonly HashSet<string> Trashed=new();
    public readonly HashSet<string> External=new();
    public readonly HashSet<string> Hidden=new();
    public readonly HashSet<string> Offline=new();
    public readonly List<int> Batches=new();
    public readonly List<string> Uploaded=new();
    public string Fault;
    public CancellationTokenSource Cancel;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token) {
      Check(req.RequestUri.GetLeftPart(UriPartial.Authority)==Library,"checks stay inside the local library");
      Check(req.Headers.Authorization?.ToString()=="Bearer test-session","same logged-in library user for upload and check");
      HttpResponseMessage Reply(object data)=>new(HttpStatusCode.OK){Content=JsonContent.Create(data)};
      var path=req.RequestUri.AbsolutePath;
      if(path=="/api/users/me")return Reply(new {id=UserId,email="owner@example.invalid"});
      if(req.Method==HttpMethod.Get&&path.StartsWith("/api/assets/")) {
        var id=path.Split('/').Last();
        Check(Assets.ContainsValue(id),"look up only known assets");
        return Reply(new {id,ownerId=Fault=="owner"?Guid.NewGuid().ToString():UserId,
          libraryId=External.Contains(id)?AlbumId:null,isOffline=Offline.Contains(id),
          isTrashed=Trashed.Contains(id),visibility=Hidden.Contains(id)?"locked":"timeline"});
      }
      if(req.Method==HttpMethod.Post&&path=="/api/assets/bulk-upload-check") {
        var items=ImportJson.Read<LocalAssetChecks>(await req.Content.ReadAsByteArrayAsync(token)).assets;
        Check(items.Length>0&&items.Length<=64,"bounded checksum request");
        Check(items.Select(x=>x.id).Distinct().Count()==items.Length,"one id per original");
        Check(items.All(row=>int.TryParse(row.id,out _)&&Convert.FromBase64String(row.checksum).Length==20),
          "use the documented local checksum format without paths");
        Batches.Add(items.Length);
        if(Fault=="expired")return new(HttpStatusCode.Unauthorized);
        if(Fault=="cancel") {Cancel.Cancel();token.ThrowIfCancellationRequested();}
        if(Fault=="legacy")return new(HttpStatusCode.NotFound);
        var results=items.Reverse().Select(row=>Assets.TryGetValue(row.checksum,out var id)
          ?new LocalAssetMatch{id=row.id,action="reject",reason="duplicate",assetId=id,isTrashed=Trashed.Contains(id)}
          :new LocalAssetMatch{id=row.id,action="accept"}).ToArray();
        switch(Fault) {
          case "repeated": results[0].id=results[1].id;break;
          case "missing": return Reply(new {results=results.Skip(1)});
          case "extra": return Reply(new {results=results.Append(results.First())});
          case "foreign": results[0].id="other";break;
          case "unsure": results[0].isTrashed=null;break;
          case "unknown": results[0].action="unknown";break;
          case "malformed": results[0].assetId="abc";break;
          case "empty": results[0].assetId=Guid.Empty.ToString();break;
          case "conflict": results[0].action="accept";break;
        }
        return Reply(new {results});
      }
      if(req.Method==HttpMethod.Post&&path=="/api/assets") {
        var body=(MultipartFormDataContent)req.Content;
        var file=body.Single(x=>x.Headers.ContentDisposition.Name.Trim('"')=="assetData");
        var data=await file.ReadAsByteArrayAsync(token);
        var key=Convert.ToBase64String(SHA1.HashData(data));
        Uploaded.Add(key);
        if(Assets.TryGetValue(key,out var existing)&&!External.Contains(existing))return Reply(new {id=existing,status="duplicate"});
        var id=Guid.NewGuid().ToString();
        Assets[key]=id;
        return Reply(new {id,status="created"});
      }
      throw new Exception("Unexpected local request "+path);
    }
  }

  static async Task LocalCheckTests(string root) {
    var zip=Path.Combine(root,"local-resume.zip");
    const int count=137;
    string Content(int i)=>"Test media #"+i;
    string Digest(int i)=>Convert.ToBase64String(SHA1.HashData(Encoding.UTF8.GetBytes(Content(i))));
    Part(zip,Enumerable.Range(0,count).Select(i=>("Takeout/Google Fotos/Fotos de 2024/"+i+".jpg",Content(i))).ToArray());
    using var index=Takeout.Scan(new[]{zip},default,requirePhotos:true);
    int reads=0;
    foreach(var item in index.Photos) {
      var read=item.Open;
      item.Open=()=>{reads++;return read();};
    }
    using var api=new ExistingLibrary();
    long free=long.MaxValue;
    using var library=new ImmichImports(Library,"test-session","local",root,()=>free,api);
    await library.VerifyAccount(default);
    // 10 old files, including one the user moved to Trash. The response is
    // deliberately reversed, so relying on the array order will send the wrong bytes.
    for(int i=0;i<10;i++)api.Assets[Digest(i)]=Guid.NewGuid().ToString();
    api.Trashed.Add(api.Assets[Digest(7)]);
    var mixed=new ImportReport();
    Check(await library.FromTakeout(index,mixed,null,default),"mixed upload");
    Check(mixed.Completed==count&&mixed.Imported==127&&mixed.Duplicates==9&&mixed.InTrash==1&&mixed.Failures==0,
      "new, existing and trashed photos have separate counts");
    Check(api.Batches.SequenceEqual(new[]{64,64,9})&&reads==count,"one read for each small original across bounded batches");
    Check(api.Uploaded.Count==127&&api.Uploaded.ToHashSet().SetEquals(Enumerable.Range(10,127).Select(Digest)),
      "send only missing originals, never restore trash");
    Check(mixed.Describe().Contains("1 en la papelera"),"surface trashed copies instead of claiming they are safe");
    api.Uploaded.Clear();free=0;reads=0;
    var resumed=new ImportReport();
    Check(await library.FromTakeout(index,resumed,null,default)&&api.Uploaded.Count==0&&resumed.Duplicates==136&&
      resumed.InTrash==1&&resumed.Completed==count&&reads==count,"full disk does not prevent confirming existing items");
    free=long.MaxValue;
    api.External.Add(api.Assets[Digest(2)]);
    api.Hidden.Add(api.Assets[Digest(18)]);
    api.Offline.Add(api.Assets[Digest(28)]);
    var external=new ImportReport();
    Check(await library.FromTakeout(index,external,null,default)&&external.Imported==1&&external.InTrash==1&&
      external.Duplicates==133&&external.Failures==2&&api.Uploaded.SequenceEqual(new[]{Digest(2)}),
      "copy an external original and report hidden and offline files separately");
    api.Uploaded.Clear();api.External.Clear();api.Hidden.Clear();api.Offline.Clear();
    foreach(var failure in new[]{"owner","repeated","missing","extra","foreign","unknown","malformed","empty","unsure","conflict"}) {
      api.Fault=failure;
      await Expect<StopImport>(()=>library.FromTakeout(index,new ImportReport(),null,default),"reject "+failure+" local response");
    }
    api.Fault="expired";
    await Expect<ImportSignInRequired>(()=>library.FromTakeout(index,new ImportReport(),null,default),"abort after account change");
    using var stop=new CancellationTokenSource();
    api.Cancel=stop;api.Fault="cancel";
    await Expect<OperationCanceledException>(()=>library.FromTakeout(index,new ImportReport(),null,stop.Token),"cancel local content check");
    Check(api.Uploaded.Count==0,"abort before transferring any originals on invalid checks");
    api.Fault="legacy";free=long.MaxValue;api.Batches.Clear();
    var older=new ImportReport();
    await library.FromTakeout(index,older,null,default);
    Check(older.Duplicates==count&&api.Uploaded.Count==count&&api.Batches.Count==1,"old server falls back once to normal upload");
  }
}
