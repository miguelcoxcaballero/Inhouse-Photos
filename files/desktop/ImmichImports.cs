using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace InhousePhotos {
  public sealed class ImportReceipt {
    public string id {get;set;}
    public string status {get;set;}
  }
  public sealed class LocalAssetCheck {
    public string id {get;set;}
    public string checksum {get;set;}
  }
  public sealed class LocalAssetChecks {public LocalAssetCheck[] assets {get;set;}}
  public sealed class LocalAssetMatch {
    public string id {get;set;}
    public string action {get;set;}
    public string reason {get;set;}
    public string assetId {get;set;}
    public bool? isTrashed {get;set;}
  }
  public sealed class LocalAssetLocation {
    public string id {get;set;}
    public string ownerId {get;set;}
    public string libraryId {get;set;}
    public string visibility {get;set;}
    public bool? isTrashed {get;set;}
    public bool? isOffline {get;set;}
  }
  public sealed class LocalAssetMatches {public LocalAssetMatch[] results {get;set;}}
  public sealed class LibraryStatistics {
    public long? total {get;set;}
  }
  public sealed class ImportUser {
    public string id {get;set;}
    public string email {get;set;}
  }
  public sealed class AlbumTitleRequest {public string albumName {get;set;}}
  public sealed class AlbumReceipt {
    public int? assetCount {get;set;}
    public string id {get;set;}
    public string albumName {get;set;}
    public bool? shared {get;set;}
    public bool? hasSharedLink {get;set;}
  }
  public sealed class NewAlbumRequest {
    public string albumName {get;set;}
    public string description {get;set;}
    public string[] assetIds {get;set;}
  }
  public sealed class AlbumItemsRequest {public string[] ids {get;set;}}
  public sealed class AlbumItemReceipt {
    public bool success {get;set;}
    public string error {get;set;}
  }
  internal sealed class ImportSignInRequired : IOException {
    public ImportSignInRequired():base("Inicia sesión en tu biblioteca de este PC para continuar."){}
  }
  internal sealed class StopImport : IOException {
    internal readonly bool Temporary;
    public StopImport(string reason,bool temporary=false):base(reason){Temporary=temporary;}
  }
  internal sealed class ImportReport {
    internal int Imported,Duplicates,Failures,Albums,Warnings,InTrash;
    internal string FirstProblem;
    internal int Completed {get{return Imported+Duplicates+Failures+InTrash;}}
    internal void Issue(string file,string reason) {
      Failures++;
      if(FirstProblem==null)FirstProblem=file+" · "+reason;
    }
    internal string Describe() {
      var parts=new List<string>();
      if(Imported!=0)parts.Add(Imported+(Imported==1?" elemento nuevo":" elementos nuevos"));
      if(Duplicates!=0)parts.Add(Duplicates+(Duplicates==1?" ya estaba en tu biblioteca":" ya estaban en tu biblioteca"));
      if(InTrash!=0)parts.Add(InTrash+" en la papelera");
      if(Albums!=0)parts.Add(Albums+(Albums==1?" álbum":" álbumes"));
      if(Failures!=0)parts.Add(Failures+" sin completar");
      if(Warnings!=0)parts.Add(Warnings+(Warnings==1?" aviso":" avisos"));
      return string.Join(" · ",parts)+(FirstProblem==null?"":"\n"+FirstProblem);
    }
  }

  // HttpClient on .NET Framework otherwise buffers non-seekable ZIP streams
  // before sending a multipart form. Declare and enforce the exact byte count.
  internal sealed class OriginalContent : HttpContent {
    readonly PhotoSource source;
    readonly CancellationToken token;
    public OriginalContent(PhotoSource media,CancellationToken cancellation) {
      source=media;token=cancellation;
      Headers.ContentType=new MediaTypeHeaderValue("application/octet-stream");
    }
    protected override bool TryComputeLength(out long length){length=source.Length;return true;}
    protected override async Task SerializeToStreamAsync(Stream output,TransportContext context) {
      var buffer=new byte[81920];
      using(var input=source.Open()) {
        long left=source.Length;
        while(left>0) {
          token.ThrowIfCancellationRequested();
          int n=await input.ReadAsync(buffer,0,(int)Math.Min(left,buffer.Length),token).ConfigureAwait(false);
          if(n<=0)throw new InvalidDataException("El original está incompleto.");
          await output.WriteAsync(buffer,0,n,token).ConfigureAwait(false);
          left-=n;
        }
        if(input.ReadByte()!=-1)throw new InvalidDataException("El tamaño del original ha cambiado.");
      }
    }
  }

  // Never use the public domain or follow a redirect with a library session.
  internal sealed class ImmichImports : IDisposable {
    readonly HttpClient client;
    readonly string libraryKey;
    readonly string registry;
    readonly Func<long> freeSpace;
    string userId;
    public ImmichImports(string endpoint,string accessToken,string installation,string albumRegistry,Func<long> available,HttpMessageHandler transport=null) {
      Uri address;
      if(!Uri.TryCreate(endpoint,UriKind.Absolute,out address)||!address.IsLoopback||
        (address.Scheme!="http"&&address.Scheme!="https")||address.AbsolutePath!="/"||
        address.UserInfo!=""||address.Query!=""||address.Fragment!="")
        throw new IOException("Usa el servidor local de esta biblioteca.");
      if(string.IsNullOrWhiteSpace(accessToken))throw new ImportSignInRequired();
      client=new HttpClient(transport??new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false,UseCookies=false});
      client.BaseAddress=address;
      client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",accessToken);
      client.Timeout=Timeout.InfiniteTimeSpan;
      client.MaxResponseContentBufferSize=2*1024*1024;
      libraryKey=installation+"|"+address.GetLeftPart(UriPartial.Authority);
      registry=albumRegistry;freeSpace=available;
    }
    public void Dispose(){client.Dispose();}

    static HttpContent Json<T>(T value) {
      var content=new ByteArrayContent(ImportJson.Write(value));
      content.Headers.ContentType=new MediaTypeHeaderValue("application/json");
      return content;
    }
    async Task<T> Request<T>(HttpMethod method,string path,HttpContent body,CancellationToken token,bool allowMissing=false) where T:class {
      using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(token))
      using(var request=new HttpRequestMessage(method,path){Content=body}) {
        timeout.CancelAfter(path=="/api/assets"?TimeSpan.FromHours(2):TimeSpan.FromSeconds(45));
        try {
          using(var response=await client.SendAsync(request,timeout.Token).ConfigureAwait(false)) {
            int code=(int)response.StatusCode;
            if(code==401||code==403)throw new ImportSignInRequired();
            if(code==404&&allowMissing)return null;
            if(code==507)throw new StopImport("No queda espacio suficiente en el servidor.");
            if(code>=500||code==429)throw new StopImport("La biblioteca no está disponible ("+code+"). Inténtalo más tarde.",code==500||code==502||code==503||code==504);
            if(!response.IsSuccessStatusCode)throw new IOException("La biblioteca rechazó el elemento ("+code+").");
            var data=await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            return ImportJson.Read<T>(data)??throw new IOException("La biblioteca no confirmó la operación.");
          }
        } catch(OperationCanceledException) when(!token.IsCancellationRequested) {
          throw new StopImport("La biblioteca ha tardado demasiado en responder. Vuelve a importar para continuar.");
        } catch(HttpRequestException) {
          token.ThrowIfCancellationRequested();
          throw new StopImport("Se ha interrumpido la conexión con la biblioteca. Puedes reanudar la importación.");
        }
      }
    }
    // The home screen only needs aggregate counts, not filenames or images.
    internal async Task<bool?> HasPhotos(CancellationToken token) {
      var stats=await Request<LibraryStatistics>(HttpMethod.Get,"/api/assets/statistics?isTrashed=false",null,token).ConfigureAwait(false);
      if(!stats.total.HasValue||stats.total.Value<0)return null;
      return stats.total.Value>0;
    }
    internal async Task<string> VerifyAccount(CancellationToken token) {
      var account=await Request<ImportUser>(HttpMethod.Get,"/api/users/me",null,token).ConfigureAwait(false);
      Guid id;
      if(!Guid.TryParseExact(account.id,"D",out id)||(userId!=null&&userId!=id.ToString("D")))throw new ImportSignInRequired();
      userId=id.ToString("D");
      return account.email;
    }
    static string Iso(DateTimeOffset value) {
      return value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture);
    }
    internal async Task<ImportReceipt> Upload(PhotoSource item,CancellationToken token) {
      token.ThrowIfCancellationRequested();
      if(userId==null)throw new ImportSignInRequired();
      if(!Takeout.Media(item.Name)||Takeout.CleanName(item.Name)==null||item.Length<=0)throw new IOException("Original no válido.");
      if(freeSpace!=null&&freeSpace()-1024L*1024*1024<item.Length)
        throw new StopImport("Queda poco espacio en el disco. Libera espacio antes de continuar.");
      var data=item.Metadata();
      var xmp=data.Sidecar();
      using(var form=new MultipartFormDataContent()) {
        form.Add(new StringContent(Iso(data.Taken??data.Created??item.FileTime)),"fileCreatedAt");
        form.Add(new StringContent(Iso(data.Modified??data.Taken??data.Created??item.FileTime)),"fileModifiedAt");
        form.Add(new StringContent("false"),"storageSaver");
        if(data.Favorite)form.Add(new StringContent("true"),"isFavorite");
        if(data.Archived)form.Add(new StringContent("archive"),"visibility");
        // The explicit UTF-8 filename field carries the original name. The
        // multipart header needs only a supported, safe extension.
        var ext=item.Name.Substring(item.Name.LastIndexOf('.')).ToLowerInvariant();
        form.Add(new OriginalContent(item,token),"assetData","original"+ext);
        if(xmp!=null) {
          var sidecar=new ByteArrayContent(xmp);
          sidecar.Headers.ContentType=new MediaTypeHeaderValue("application/xml");
          form.Add(sidecar,"sidecarData","original"+ext+".xmp");
        }
        // Immich reads earlier form fields while validating each file part.
        // An early "filename" overrides even the sidecar's own .xmp extension,
        // causing a 400 for every upload with metadata. Keep the UTF-8 field
        // last so the final DTO still has the original name.
        form.Add(new StringContent(item.Name,Encoding.UTF8),"filename");
        var receipt=await Request<ImportReceipt>(HttpMethod.Post,"/api/assets",form,token).ConfigureAwait(false);
        Guid id;
        if(!Guid.TryParseExact(receipt.id,"D",out id)||(receipt.status!="created"&&receipt.status!="duplicate"))
          throw new IOException("La biblioteca no confirmó el archivo.");
        return receipt;
      }
    }
    // Store only opaque IDs of albums created by this installation, for this
    // user. Do not match unrelated albums by name, or append to shared albums.
    string AlbumRecord(TakeoutAlbum album) {
      var key=libraryKey+"\n"+userId+"\n"+album.Folder+"\n"+album.Title;
      using(var hash=SHA256.Create())return Path.Combine(registry,BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-","")+".album");
    }
    // Only a confirmed library id may be used to add photos. In particular,
    // never match an existing album by the title supplied by Google.
    static void CheckPrivate(AlbumReceipt album,string title,string known=null) {
      Guid id;
      if(album==null||!Guid.TryParseExact(album.id,"D",out id)||(known!=null&&album.id!=known)||
         album.shared!=false||album.hasSharedLink!=false||album.albumName!=title)
        throw new IOException("El álbum ha cambiado o se ha compartido. Tus fotos siguen en privado.");
    }
    static string RegistryId(string path) {
      if(!File.Exists(path))return null;
      Guid id;
      if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0||new FileInfo(path).Length>64||
         !Guid.TryParseExact(File.ReadAllText(path),"D",out id))
        throw new IOException("No se pudo comprobar el registro del álbum.");
      return id.ToString("D");
    }
    static void WriteId(string path,string id) {
      var temp=path+"."+Guid.NewGuid().ToString("N")+".new";
      try {
        File.WriteAllText(temp,id);
        if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
      } finally {if(File.Exists(temp))File.Delete(temp);}
    }
    async Task<AlbumReceipt> PrivateAlbum(TakeoutAlbum album,string file,CancellationToken token) {
      // A POST can commit even when the response is lost. Reserve a random
      // name for an empty private album, remember its id, then give it the
      // real title. Only this short creation phase ever needs a lookup.
      var draftFile=file+".creating";
      for(int attempt=0;;attempt++) {
        token.ThrowIfCancellationRequested();
        try {
          string pending=RegistryId(draftFile),known=RegistryId(file);
          string draft=pending==null?null:"Importando · "+pending;
          AlbumReceipt target=null;
          if(known!=null) {
            target=await Request<AlbumReceipt>(HttpMethod.Get,"/api/albums/"+known,null,token,true).ConfigureAwait(false);
            if(target!=null&&target.albumName==album.Title) {
              CheckPrivate(target,album.Title,known);
              if(pending!=null)File.Delete(draftFile);
              return target;
            }
            if(target!=null) {
              if(draft==null)throw new IOException("El álbum ha cambiado. Tus fotos siguen en privado.");
              CheckPrivate(target,draft,known);
            }
          }
          if(target==null) {
            if(draft!=null) {
              var existing=await Request<AlbumReceipt[]>(HttpMethod.Get,
                "/api/albums?isOwned=true&name="+Uri.EscapeDataString(draft),null,token).ConfigureAwait(false);
              if(existing.Length>1)throw new IOException("No se pudo identificar el álbum de esta importación.");
              if(existing.Length==1) {
                target=existing[0];
                CheckPrivate(target,draft);
              }
            } else {
              pending=Guid.NewGuid().ToString("D");
              WriteId(draftFile,pending);
              draft="Importando · "+pending;
            }
            if(target==null) {
              var create=new NewAlbumRequest{albumName=draft,description=album.Description,assetIds=new string[0]};
              target=await Request<AlbumReceipt>(HttpMethod.Post,"/api/albums",Json(create),token).ConfigureAwait(false);
              CheckPrivate(target,draft);
            }
            if(target.assetCount!=0)throw new IOException("El álbum de esta importación ya contiene fotos.");
            known=target.id;
            WriteId(file,known);
          }
          if(target.assetCount!=0)throw new IOException("El álbum de esta importación ya contiene fotos.");
          var rename=new AlbumTitleRequest{albumName=album.Title};
          target=await Request<AlbumReceipt>(new HttpMethod("PATCH"),"/api/albums/"+known,Json(rename),token).ConfigureAwait(false);
          CheckPrivate(target,album.Title,known);
          File.Delete(draftFile);
          return target;
        } catch(StopImport ex) when(ex.Temporary&&attempt<2) {
          await Task.Delay(attempt==0?500:1500,token).ConfigureAwait(false);
        }
      }
    }
    async Task SaveAlbum(TakeoutAlbum album,List<string> entries,CancellationToken token) {
      var ids=entries.Distinct().ToArray();
      if(ids.Length==0)return;
      var file=AlbumRecord(album);
      using(var gate=new FileStream(file+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose)) {
        var target=await PrivateAlbum(album,file,token).ConfigureAwait(false);
        for(int offset=0;offset<ids.Length;offset+=200) {
          var batch=new AlbumItemsRequest{ids=ids.Skip(offset).Take(200).ToArray()};
          for(int attempt=0;;attempt++) {
            try {
              // Recheck privacy on every subsequent batch or retry. Never
              // continue if the user has since shared or renamed the album.
              if(offset!=0||attempt!=0) {
                var current=await Request<AlbumReceipt>(HttpMethod.Get,"/api/albums/"+target.id,null,token).ConfigureAwait(false);
                CheckPrivate(current,album.Title,target.id);
              }
              var results=await Request<AlbumItemReceipt[]>(HttpMethod.Put,"/api/albums/"+target.id+"/assets",Json(batch),token).ConfigureAwait(false);
              if(results.Length!=batch.ids.Length||results.Any(x=>x==null||!x.success&&x.error!="duplicate"))
                throw new IOException("No se pudieron añadir todos los elementos al álbum.");
              break;
            } catch(StopImport ex) when(ex.Temporary&&attempt<2) {
              await Task.Delay(attempt==0?500:1500,token).ConfigureAwait(false);
            }
          }
        }
      }
    }
    // Immich uses a SHA-1 content identifier for this local API. A filename
    // or a position in an older export cannot establish that an item exists.
    // Probe only immutable entries in open ZIPs, never arbitrary local paths.
    // Nothing from these checks is written to disk or sent to Google.
    const int CheckCount=64;
    const int CheckMemory=16*1024*1024;
    sealed class PendingOriginal {
      internal string Checksum;
      internal byte[] Buffer;
      internal int Offset;
      internal ImportReceipt Existing;
      internal bool Trashed;
      internal string Problem;
      internal PhotoSource Original;
      internal PhotoSource ForUpload() {
        if(Buffer==null)return Original;
        return Original.WithContent(()=>new MemoryStream(Buffer,Offset,(int)Original.Length,false));
      }
    }
    static async Task<PendingOriginal> ReadOriginal(PhotoSource item,byte[] buffer,byte[] cache,int offset,CancellationToken token) {
      var pending=new PendingOriginal{Original=item,Buffer=cache,Offset=offset};
      using(var stream=item.Open())
      using(var hash=SHA1.Create()) {
        long left=item.Length;
        while(left>0) {
          token.ThrowIfCancellationRequested();
          int n=await stream.ReadAsync(buffer,0,(int)Math.Min(left,buffer.Length),token).ConfigureAwait(false);
          if(n<=0)throw new InvalidDataException("El original está incompleto.");
          if(pending.Buffer!=null)Buffer.BlockCopy(buffer,0,pending.Buffer,offset+(int)(item.Length-left),n);
          hash.TransformBlock(buffer,0,n,null,0);
          left-=n;
        }
        if(stream.ReadByte()!=-1)throw new InvalidDataException("El tamaño del original ha cambiado.");
        hash.TransformFinalBlock(new byte[0],0,0);
        pending.Checksum=Convert.ToBase64String(hash.Hash);
      }
      return pending;
    }
    sealed class LocalChecks {
      readonly ImmichImports library;
      readonly byte[] buffer=new byte[81920];
      // Reuse a single bounded window through the whole export. Large videos
      // are read in chunks from the original archive and never cached here.
      readonly int capacity;
      byte[] cache;
      readonly Dictionary<int,PendingOriginal> pending=new Dictionary<int,PendingOriginal>();
      bool supported=true;
      internal LocalChecks(ImmichImports client,long bytes) {
        library=client;capacity=(int)Math.Min(CheckMemory,bytes);
      }
      static StopImport InvalidReply() {
        return new StopImport("La biblioteca no pudo confirmar los duplicados. Vuelve a intentarlo.");
      }
      async Task<LocalAssetLocation> Locate(string id,CancellationToken token) {
        var item=await library.Request<LocalAssetLocation>(HttpMethod.Get,"/api/assets/"+id,null,token).ConfigureAwait(false);
        if(item.id!=id||item.ownerId!=library.userId||!item.isTrashed.HasValue||!item.isOffline.HasValue||
           string.IsNullOrEmpty(item.visibility))throw InvalidReply();
        return item;
      }
      async Task VerifyDestinations(IEnumerable<PendingOriginal> rows,CancellationToken token) {
        // The bulk endpoint also sees external libraries. Only a managed
        // original in this account can stand in for the requested PC copy.
        // Limit metadata lookups to duplicate IDs and four concurrent reads.
        var existing=rows.Where(x=>x.Existing!=null&&!x.Trashed).GroupBy(x=>x.Existing.id).ToArray();
        for(int i=0;i<existing.Length;i+=4) {
          token.ThrowIfCancellationRequested();
          var group=existing.Skip(i).Take(4).ToArray();
          var locations=await Task.WhenAll(group.Select(x=>Locate(x.Key,token))).ConfigureAwait(false);
          for(int k=0;k<locations.Length;k++) {
            var location=locations[k];
            foreach(var row in group[k]) {
              if(location.isTrashed.Value)row.Trashed=true;
              else if(location.visibility!="timeline"&&location.visibility!="archive")
                row.Problem="La foto está oculta o bloqueada. Revisa tu biblioteca.";
              else if(location.libraryId!=null)row.Existing=null;
              else if(location.isOffline.Value)row.Problem="No se puede comprobar el original. Conecta el disco de la biblioteca.";
              if(row.Existing!=null)row.Buffer=null;
            }
          }
        }
      }
      async Task Prepare(IReadOnlyList<PhotoSource> items,int start,DriveTransfer transfer,CancellationToken token) {
        pending.Clear();
        var prepared=new Dictionary<int,PendingOriginal>();
        var rows=new List<LocalAssetCheck>();
        var keys=new Dictionary<string,PendingOriginal>(StringComparer.Ordinal);
        long total=0;
        for(int i=start;i<items.Count&&rows.Count<CheckCount;i++) {
          var source=items[i];
          if(!source.ArchivedEntry||(transfer!=null&&transfer.Saved.ContainsKey(source.Entry)))continue;
          if(rows.Count>0&&(source.Length>CheckMemory-total||
            (source.ReadMetadata==null)!=(items[start].ReadMetadata==null)))break;
          token.ThrowIfCancellationRequested();
          PendingOriginal row;
          if(source.Length<=capacity&&cache==null)cache=new byte[capacity];
          try {row=await ReadOriginal(source,buffer,source.Length<=capacity?cache:null,(int)total,token).ConfigureAwait(false);}
          // Let the normal per-file error path report a bad entry in order.
          catch(Exception error) when(i!=start&&(error is IOException||error is InvalidDataException)) {break;}
          var key=source.Entry.ToString(CultureInfo.InvariantCulture);
          prepared.Add(source.Entry,row);keys.Add(key,row);
          rows.Add(new LocalAssetCheck{id=key,checksum=row.Checksum});
          total+=source.Length;
        }
        if(rows.Count==0)return;
        var results=await library.Request<LocalAssetMatches>(HttpMethod.Post,"/api/assets/bulk-upload-check",
          Json(new LocalAssetChecks{assets=rows.ToArray()}),token,true).ConfigureAwait(false);
        // Older local servers still handle duplicates during the upload.
        if(results==null){supported=false;pending.Clear();return;}
        if(results.results==null||results.results.Length!=rows.Count)throw InvalidReply();
        foreach(var result in results.results) {
          PendingOriginal row;
          if(result==null||result.id==null||!keys.TryGetValue(result.id,out row))throw InvalidReply();
          keys.Remove(result.id);
          if(result.action=="accept"&&result.reason==null&&result.assetId==null&&result.isTrashed==null)continue;
          Guid id;
          if(result.action!="reject"||result.reason!="duplicate"||!result.isTrashed.HasValue||
             !Guid.TryParseExact(result.assetId,"D",out id)||id==Guid.Empty)throw InvalidReply();
          row.Trashed=result.isTrashed.Value;
          row.Existing=new ImportReceipt{id=id.ToString("D"),status="duplicate"};
        }
        await VerifyDestinations(prepared.Values,token).ConfigureAwait(false);
        // Never reuse half a result after a failed or incomplete reply.
        foreach(var pair in prepared)pending.Add(pair.Key,pair.Value);
      }
      internal async Task<PendingOriginal> Next(IReadOnlyList<PhotoSource> items,int position,DriveTransfer transfer,CancellationToken token) {
        var item=items[position];
        if(!item.ArchivedEntry||!supported)return null;
        if(library.userId==null)throw new ImportSignInRequired();
        PendingOriginal row;
        if(!pending.TryGetValue(item.Entry,out row)) {
          await Prepare(items,position,transfer,token).ConfigureAwait(false);
          if(!supported)return null;
          if(!pending.TryGetValue(item.Entry,out row))throw InvalidReply();
        }
        pending.Remove(item.Entry);
        return row;
      }
    }
    // One operation, one local account, one append-only export. An entry
    // keeps its position even if a later JSON moves it up in the upload order.
    // Never persist the cache or reuse it for a different import.
    internal sealed class DriveTransfer {
      internal readonly ImmichImports Library;
      internal readonly Dictionary<int,ImportReceipt> Saved=new Dictionary<int,ImportReceipt>();
      internal readonly HashSet<int> WithoutMetadata=new HashSet<int>();
      internal DriveTransfer(ImmichImports library){Library=library;}
    }
    internal async Task<bool> FromTakeout(Takeout index,ImportReport report,Action<int,string> progress,CancellationToken token,
        DriveTransfer transfer=null,Func<Task<bool>> moreParts=null,Action pauseForMetadata=null) {
      if(transfer!=null&&transfer.Library!=this)throw new ImportSignInRequired();
      var grouped=new Dictionary<TakeoutAlbum,List<string>>();
      report.Warnings=index.Warnings;
      bool checkedUnpaired=false;
      var checkAt=DateTime.MinValue;
      var checks=new LocalChecks(this,index.Bytes);
      for(int position=0;position<index.Photos.Count;position++) {
        var item=index.Photos[position];
        token.ThrowIfCancellationRequested();
        // Recheck before sending originals without a JSON, then periodically
        // on long uploads. A new part can supply missing sidecars and albums.
        if(moreParts!=null&&(DateTime.UtcNow>=checkAt||(!checkedUnpaired&&item.ReadMetadata==null))) {
          if(await moreParts().ConfigureAwait(false))return false;
          checkedUnpaired=item.ReadMetadata==null;
          checkAt=DateTime.UtcNow.AddSeconds(45);
        }
        progress?.Invoke(report.Completed,item.Name);
        try {
          ImportReceipt result;
          if(transfer==null||item.Entry<=0||!transfer.Saved.TryGetValue(item.Entry,out result)) {
            var check=await checks.Next(index.Photos,position,transfer,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if(check?.Problem!=null)throw new IOException(check.Problem);
            if(check!=null&&check.Trashed) {
              // Never restore deleted content or add it to an album implicitly.
              report.InTrash++;
              continue;
            }
            // The archive may be complete before its companion ZIP arrives.
            // Pause only for a new original. Existing photos already have their
            // metadata, and the next pass will check the library again.
            if(pauseForMetadata!=null&&item.ReadMetadata==null&&check?.Existing==null) {
              pauseForMetadata();
              return false;
            }
            result=check?.Existing??await Upload(check?.ForUpload()??item,token).ConfigureAwait(false);
            if(transfer!=null&&item.Entry>0) {
              transfer.Saved[item.Entry]=result;
              if(item.ReadMetadata==null)transfer.WithoutMetadata.Add(item.Entry);
            }
          } else if(item.ReadMetadata!=null&&transfer.WithoutMetadata.Contains(item.Entry)) {
            // Never overwrite an asset already accepted by the user's library.
            report.Warnings++;
            if(report.FirstProblem==null)report.FirstProblem=item.Name+" · Los datos de Google llegaron después de la foto.";
          }
          if(result.status=="duplicate")report.Duplicates++;else report.Imported++;
          if(item.Album!=null) {
            List<string> ids;
            if(!grouped.TryGetValue(item.Album,out ids))grouped[item.Album]=ids=new List<string>();
            ids.Add(result.id);
          }
        } catch(IOException ex) when(!(ex is ImportSignInRequired)&&!(ex is StopImport)) {report.Issue(item.Name,ex.Message);}
          catch(InvalidDataException) {report.Issue(item.Name,"El archivo comprimido está incompleto.");}
      }
      if(moreParts!=null&&await moreParts().ConfigureAwait(false))return false;
      foreach(var group in grouped) {
        token.ThrowIfCancellationRequested();
        progress?.Invoke(report.Completed,"Álbum · "+group.Key.Title);
        try {await SaveAlbum(group.Key,group.Value,token).ConfigureAwait(false);report.Albums++;}
        catch(IOException ex) when(!(ex is ImportSignInRequired)&&!(ex is StopImport)) {report.Issue(group.Key.Title,ex.Message);}
      }
      return true;
    }
  }
}
