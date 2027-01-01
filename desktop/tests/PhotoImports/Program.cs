using System.IO.Compression;
using System.Net;
using System.Text;
using System.Xml.Linq;
using InhousePhotos;

static partial class Tests {
  static int checks;
  static void Check(bool ok,string message) {
    if(!ok)throw new Exception(message);
    checks++;
  }
  static async Task Expect<T>(Func<Task> action,string name) where T: Exception {
    try {await action();} catch(T){checks++;return;}
    throw new Exception("Expected "+typeof(T).Name+" for "+name);
  }
  static void Part(string path,params (string name,string data)[] entries) {
    using var zip=ZipFile.Open(path,ZipArchiveMode.Create);
    foreach(var entry in entries) {
      using var output=zip.CreateEntry(entry.name).Open();
      output.Write(Encoding.UTF8.GetBytes(entry.data));
    }
  }
  const string Json="""
  {"title":"playa.jpg","description":"Mar & arena <brisa> 🦀","photoTakenTime":{"timestamp":"1582934400"},
   "creationTime":{"timestamp":"1640995200"},"geoData":{"latitude":40.4168,"longitude":-3.7038,"altitude":-7.2},
   "geoDataExif":{"latitude":12.4,"longitude":5.1},"favorited":true,"archived":true,"people":[{"name":"A"}]}
  """;
  const string Library="http://127.0.0.1:38105";
  const string UserId="6612b04b-0513-4f9a-b5a6-e492c863aec0";
  const string AssetId="ad075c37-e1d2-4498-a6fb-ea1301a83b10";
  const string AlbumId="8354598c-57ec-4103-a47a-3440ff1055b7";

  sealed class LibraryApi:HttpMessageHandler {
    public int Uploaded,Created,Added,Attempts;
    public string Fault,Draft,CurrentTitle;
    public CancellationTokenSource Cancel;
    public string Statistics="{}";
    public bool Shared,SignIn,Redirect,FromGoogle;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) {
      Check(request.RequestUri.GetLeftPart(UriPartial.Authority)==Library,"library requests stay local");
      Check(request.Headers.Authorization?.ToString()=="Bearer test-session","use authenticated local session");
      var path=request.RequestUri.AbsolutePath;
      HttpResponseMessage Response(string json)=>new(HttpStatusCode.OK){Content=new StringContent(json,Encoding.UTF8,"application/json")};
      if(SignIn)return new HttpResponseMessage(HttpStatusCode.Unauthorized);
      if(path=="/api/assets/bulk-upload-check")return new HttpResponseMessage(HttpStatusCode.NotFound);
      if(Redirect)return new HttpResponseMessage(HttpStatusCode.Found);
      string Album()=>System.Text.Json.JsonSerializer.Serialize(new {
        id=AlbumId,albumName=CurrentTitle,assetCount=Added>0?1:0,shared=Shared,hasSharedLink=false
      });
      HttpResponseMessage Failed()=>new(HttpStatusCode.InternalServerError);
      if(request.Method==HttpMethod.Get&&path=="/api/assets/statistics") {
        Check(request.RequestUri.Query=="?isTrashed=false","home excludes trash and requests no personal files");
        return Response(Statistics);
      }
      if(request.Method==HttpMethod.Get&&path=="/api/users/me")return Response("{\"id\":\""+UserId+"\",\"email\":\"local@example.test\"}");
      if(request.Method==HttpMethod.Get&&path=="/api/albums/"+AlbumId)return Response(Album());
      if(request.Method==HttpMethod.Get&&path=="/api/albums") {
        Check(Draft!=null&&request.RequestUri.Query=="?isOwned=true&name="+Uri.EscapeDataString(Draft),
          "recover only the exact reserved private album name");
        if(Fault=="ambiguous")return Response("["+Album()+","+Album()+"]");
        return Response(CurrentTitle==Draft?"["+Album()+"]":"[]");
      }
      if(request.Method==HttpMethod.Post&&path=="/api/albums") {
        var body=ImportJson.Read<NewAlbumRequest>(await request.Content.ReadAsByteArrayAsync(token));
        Check(body.assetIds.Length==0&&body.albumName.StartsWith("Importando · ")&&
          Guid.TryParseExact(body.albumName["Importando · ".Length..],"D",out _)&&
          (Draft==null||Draft==body.albumName),"reserve empty album before linking any photos");
        Draft=body.albumName;
        Attempts++;
        if(Fault=="before"&&Attempts==1||Fault=="unavailable")return Failed();
        if(Fault=="full")return new HttpResponseMessage(HttpStatusCode.InsufficientStorage);
        Created++;
        CurrentTitle=Draft;
        if(Fault=="cancel") {Cancel.Cancel();token.ThrowIfCancellationRequested();}
        if(Fault=="foreign") {CurrentTitle="Vacaciones";return Response(Album());}
        if(Fault=="ambiguous"||Fault=="created")return Failed();
        return Response(Album());
      }
      if(request.Method==HttpMethod.Patch&&path=="/api/albums/"+AlbumId) {
        var name=ImportJson.Read<AlbumTitleRequest>(await request.Content.ReadAsByteArrayAsync(token));
        Check(!Shared&&CurrentTitle==Draft&&name.albumName=="Vacaciones","only rename our own private pending album");
        CurrentTitle=name.albumName;
        if(Fault=="renamed")return Failed();
        return Response(Album());
      }
      if(request.Method==HttpMethod.Put&&path=="/api/albums/"+AlbumId+"/assets") {
        var body=ImportJson.Read<AlbumItemsRequest>(await request.Content.ReadAsByteArrayAsync(token));
        Check(!Shared&&CurrentTitle=="Vacaciones"&&body.ids.Single()==AssetId,"append to the confirmed private album");Added++;
        if(Fault=="add"&&Added==1)return Failed();
        if(Fault=="share") {Shared=true;return Failed();}
        return Response("[{\"success\":false,\"error\":\"duplicate\"}]");
      }
      if(request.Method==HttpMethod.Post&&path=="/api/assets") {
        var content=(MultipartFormDataContent)request.Content;
        Check(content.Headers.ContentLength>0,"stream multipart with deterministic size");
        // Match the file filter of the runtime embedded in the installer.
        string incomingName=null;
        foreach(var field in content) {
          var part=field.Headers.ContentDisposition;
          var key=part.Name.Trim('"');
          if(key=="filename")incomingName=await field.ReadAsStringAsync(token);
          if(key=="sidecarData")Check((incomingName??part.FileName.Trim('"')).EndsWith(".xmp"),"server sees XMP extension");
          if(key=="assetData")Check(Takeout.Media(incomingName??part.FileName.Trim('"')),"server sees media extension");
        }
        Check(!string.IsNullOrEmpty(incomingName),"preserve UTF-8 name after file parts");
        var fields=content.ToDictionary(x=>x.Headers.ContentDisposition.Name.Trim('"'));
        Check(await fields["storageSaver"].ReadAsStringAsync(token)=="false","preserve full quality");
        Check(await fields["assetData"].ReadAsStringAsync(token)=="original bytes","unchanged media");
        if(fields.ContainsKey("sidecarData")) {
          Check(await fields["fileCreatedAt"].ReadAsStringAsync(token)=="2020-02-29T00:00:00.000Z","actual recorded timestamp");
          if(FromGoogle) {
            var xmp=await fields["sidecarData"].ReadAsStringAsync(token);
            Check(xmp.Contains("DateTimeOriginal")&&!xmp.Contains("googleusercontent.com")&&!xmp.Contains("TakeoutJsonBase64"),"only Picker metadata");
          } else {
          Check(await fields["isFavorite"].ReadAsStringAsync(token)=="true"&&await fields["visibility"].ReadAsStringAsync(token)=="archive","favorite and archive");
          Check((await fields["sidecarData"].ReadAsStringAsync(token)).Contains("TakeoutJsonBase64"),"send xmp");
          }
        }
        var result=Uploaded++==0?"created":"duplicate";
        return Response("{\"status\":\""+result+"\",\"id\":\""+AssetId+"\"}");
      }
      throw new Exception("Unexpected request "+path);
    }
  }
  static async Task Main(string[] args) {
    var root=Directory.CreateTempSubdirectory("photos-import-").FullName;
    try {
      await TakeoutChecks(root);
      await LocalCheckTests(root);
      await BrowserDeliveryTests(root);
      var a=Path.Combine(root,"parte-01.zip");var b=Path.Combine(root,"parte-02.zip");
      const string dir="Takeout/Google Fotos/Vacaciones/";
      Part(a,(dir+"playa(1).jpg","original bytes"),(dir+"metadata.json","{\"title\":\"Vacaciones\",\"description\":\"Marzo\"}"),
          ("Takeout/Drive/unrelated.png","ignore"),("../evil.jpg","ignore"),("/absolute.png","ignore"));
      Part(b,(dir+"playa.jpg(1).supplemental-metadata.json",Json),("Takeout/Google Fotos/2020/playa.jpg","original bytes"));
      using(var index=Takeout.Scan(new[]{a,b,a},default)) {
        Check(index.Photos.Count==2&&index.Bytes==28,"two files, multiple parts, duplicate archive selection");
        Check(index.Matched==1&&index.Warnings==2,"match split metadata and reject unsafe paths");
        var photo=index.Photos.First();
        Check(photo.Album.Title=="Vacaciones"&&photo.Name=="playa(1).jpg","album info");
        var metadata=photo.Metadata();
        Check(metadata.Taken.Value.ToUnixTimeSeconds()==1582934400,"photoTakenTime wins");
        Check(metadata.Favorite&&metadata.Archived,"archive and favorite");
        var xmp=metadata.Sidecar();
        if(args.Length==1)File.WriteAllBytes(args[0],xmp);
        var xml=XDocument.Parse(Encoding.UTF8.GetString(xmp));
        string Tag(string key)=>xml.Descendants().First(x=>x.Name.LocalName==key).Value;
        Check(Tag("DateTimeOriginal")=="2020-02-29T00:00:00Z","date format");
        Check(Tag("GPSLongitude")=="3,42.228W"&&Tag("GPSLatitude")=="40,25.008N","GPS edit and invariant decimal");
        Check(Tag("GPSAltitudeRef")=="1"&&Tag("GPSAltitude")=="7200/1000","negative altitude");
        Check(Tag("description")=="Mar & arena <brisa> 🦀","Unicode and escaped XML");
        Check(Encoding.UTF8.GetString(Convert.FromBase64String(Tag("TakeoutJsonBase64")))==Json,"raw Takeout metadata preserved");
        Check(index.Photos.Last().Metadata().Sidecar()==null,"no metadata leaves EXIF alone");
        await AlbumChecks(index,root);
        var api=new LibraryApi();
        long available=long.MaxValue;
        using var client=new ImmichImports(Library,"test-session","local",root,()=>available,api);
        Check(await client.VerifyAccount(default)=="local@example.test","verify local account");
        Check(await client.HasPhotos(default)==null,"missing statistics do not imply a backup");
        api.Statistics="{\"total\":-1}";
        Check(await client.HasPhotos(default)==null,"invalid counts leave the home page neutral");
        api.Statistics="{\"total\":0}";
        Check(await client.HasPhotos(default)==false,"new library offers phone setup");
        api.Statistics="{\"total\":1}";
        Check(await client.HasPhotos(default)==true,"only a populated account shows the stored-photos message");
        var report=new ImportReport();
        await client.FromTakeout(index,report,null,default);
        Check(report.Imported==1&&report.Duplicates==1&&report.Albums==1&&api.Created==1,"server dedup and album assignment");
        var next=new ImportReport();
        await client.FromTakeout(index,next,null,default);
        Check(next.Imported==0&&next.Duplicates==2&&next.Failures==0&&api.Created==1&&api.Added==2,"safe resume");
        api.Shared=true;
        var shared=new ImportReport();
        await client.FromTakeout(index,shared,null,default);
        Check(api.Added==2&&shared.Failures==1,"never append to shared albums");
        available=10;
        await Expect<StopImport>(()=>client.Upload(photo,default),"free space");
        api.SignIn=true;
        await Expect<ImportSignInRequired>(()=>client.VerifyAccount(default),"expired session");
        api.SignIn=false;api.Redirect=true;
        await Expect<IOException>(()=>client.VerifyAccount(default),"redirects");
        await Expect<OperationCanceledException>(()=>client.Upload(photo,new CancellationToken(true)),"upload cancellation");
      }
      using(var free=File.Open(a,FileMode.Open,FileAccess.ReadWrite,FileShare.None))Check(free.CanWrite,"archive handles released");
      var loose=Directory.CreateDirectory(Path.Combine(root,"Fotos")).FullName;
      void Add(string name,string contents)=>File.WriteAllText(Path.Combine(loose,name),contents);
      Add("fácil.heic","bytes");Add("fácil.heic.supplemental-meta.json","{\"creationTime\":{\"timestamp\":\"123\"},\"geoData\":{\"latitude\":0,\"longitude\":0},\"geoDataExif\":{\"latitude\":-12,\"longitude\":0}}");
      Add("abc.MOV","abc");Add("crop.json","{\"title\":\"abc.MOV\",\"photoTakenTime\":{\"timestamp\":\"-1\"}}");
      Add("other.jpg","other");Add("x.json","{\"title\":\"other.jpg\"}");Add("y.json","{\"title\":\"other.jpg\"}");
      Add("bad.mp4","bad");Add("bad.mp4.json","not-json");
      using(var index=Takeout.Scan(new[]{loose},default)) {
        Check(index.Photos.Count==4&&index.Matched==2&&index.Warnings==2,"folder, truncated suffix, bad JSON and ambiguous title");
        var byName=index.Photos.ToDictionary(p=>p.Name,p=>p.Metadata());
        Check(byName["abc.MOV"].Taken.Value.ToUnixTimeSeconds()==-1,"timestamps before 1970");
        Check(byName["fácil.heic"].Position.longitude==0&&byName["fácil.heic"].Position.latitude==-12,"EXIF fallback, zero longitude");
        Check(byName["fácil.heic"].Taken==null&&!Encoding.UTF8.GetString(byName["fácil.heic"].Sidecar()).Contains("DateTimeOriginal"),"do not override EXIF with export date");
        Check(byName["other.jpg"].OriginalJson==null,"do not guess ambiguous metadata");
      }
      await Expect<OperationCanceledException>(()=>Task.FromResult(Takeout.Scan(new[]{a},new CancellationToken(true))),"cancel scan");
      foreach(var invalid in new[]{"https://example.test","http://127.0.0.1/path","http://user@127.0.0.1/","http://127.0.0.1/?x=1"})
        await Expect<IOException>(()=>Task.FromResult(new ImmichImports(invalid,"session","local",root,null)),"local only");
      var shortSource=new PhotoSource{Length=8,Open=()=>new MemoryStream(new byte[7])};
      await Expect<InvalidDataException>(()=>new OriginalContent(shortSource,default).CopyToAsync(Stream.Null),"truncated original");
      var longSource=new PhotoSource{Length=7,Open=()=>new MemoryStream(new byte[8])};
      await Expect<InvalidDataException>(()=>new OriginalContent(longSource,default).CopyToAsync(Stream.Null),"unexpected extra bytes");
      await GoogleChecks(root);
      await DriveChecks(root,a,b);
      Console.WriteLine("Verified "+checks+" import checks.");
    } finally {Directory.Delete(root,true);}
  }
}
