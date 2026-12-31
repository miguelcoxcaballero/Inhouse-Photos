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
  public sealed class LibraryStatistics {
    public long? total {get;set;}
  }
  public sealed class ImportUser {
    public string id {get;set;}
    public string email {get;set;}
  }
  public sealed class AlbumReceipt {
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
    public StopImport(string reason):base(reason){}
  }
  internal sealed class ImportReport {
    internal int Imported,Duplicates,Failures,Albums,Warnings;
    internal string FirstProblem;
    internal int Completed {get{return Imported+Duplicates+Failures;}}
    internal void Issue(string file,string reason) {
      Failures++;
      if(FirstProblem==null)FirstProblem=file+" · "+reason;
    }
    internal string Describe() {
      var summary=Imported+(Imported==1?" nuevo":" nuevos")+" · "+Duplicates+
        (Duplicates==1?" ya estaba en tu biblioteca":" ya estaban en tu biblioteca");
      if(Albums!=0)summary+=" · "+Albums+(Albums==1?" álbum":" álbumes");
      if(Failures!=0)summary+=" · "+Failures+" sin completar";
      if(Warnings!=0)summary+=" · "+Warnings+(Warnings==1?" aviso":" avisos");
      return summary+(FirstProblem==null?"":"\n"+FirstProblem);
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
            if(code>=500||code==429)throw new StopImport("La biblioteca no está disponible ("+code+"). Inténtalo más tarde.");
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
      if(!Guid.TryParseExact(account.id,"D",out id))throw new ImportSignInRequired();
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
    async Task SaveAlbum(TakeoutAlbum album,List<string> entries,CancellationToken token) {
      var ids=entries.Distinct().ToArray();
      if(ids.Length==0)return;
      var file=AlbumRecord(album);
      AlbumReceipt target=null;
      if(File.Exists(file)) {
        if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0||new FileInfo(file).Length>64)
          throw new IOException("No se puede comprobar el registro del álbum.");
        Guid known;
        if(Guid.TryParseExact(File.ReadAllText(file),"D",out known)) {
          target=await Request<AlbumReceipt>(HttpMethod.Get,"/api/albums/"+known.ToString("D"),null,token,true).ConfigureAwait(false);
          if(target!=null&&(target.id!=known.ToString("D")||target.shared!=false||target.hasSharedLink!=false||target.albumName!=album.Title))
            throw new IOException("El álbum ha cambiado o se ha compartido. Sus fotos se han importado en privado.");
        }
      }
      int offset=0;
      if(target==null) {
        var create=new NewAlbumRequest{albumName=album.Title,description=album.Description,assetIds=ids.Take(200).ToArray()};
        target=await Request<AlbumReceipt>(HttpMethod.Post,"/api/albums",Json(create),token).ConfigureAwait(false);
        Guid created;
        if(!Guid.TryParseExact(target.id,"D",out created)||target.shared!=false||target.hasSharedLink!=false)
          throw new IOException("No se pudo confirmar el álbum privado.");
        var temp=file+"."+Guid.NewGuid().ToString("N")+".new";
        try {
          File.WriteAllText(temp,created.ToString("D"));
          if(File.Exists(file))File.Replace(temp,file,null);else File.Move(temp,file);
        } finally {if(File.Exists(temp))File.Delete(temp);}
        offset=create.assetIds.Length;
      }
      for(;offset<ids.Length;offset+=200) {
        var batch=new AlbumItemsRequest{ids=ids.Skip(offset).Take(200).ToArray()};
        var results=await Request<AlbumItemReceipt[]>(HttpMethod.Put,"/api/albums/"+target.id+"/assets",Json(batch),token).ConfigureAwait(false);
        if(results.Length!=batch.ids.Length||results.Any(x=>x==null||!x.success&&x.error!="duplicate"))
          throw new IOException("No se pudieron añadir todos los elementos al álbum.");
      }
    }
    internal async Task FromTakeout(Takeout index,ImportReport report,Action<int,string> progress,CancellationToken token) {
      var grouped=new Dictionary<TakeoutAlbum,List<string>>();
      report.Warnings=index.Warnings;
      foreach(var item in index.Photos) {
        token.ThrowIfCancellationRequested();
        progress?.Invoke(report.Completed,item.Name);
        try {
          var result=await Upload(item,token).ConfigureAwait(false);
          if(result.status=="duplicate")report.Duplicates++;else report.Imported++;
          if(item.Album!=null) {
            List<string> ids;
            if(!grouped.TryGetValue(item.Album,out ids))grouped[item.Album]=ids=new List<string>();
            ids.Add(result.id);
          }
        } catch(IOException ex) when(!(ex is ImportSignInRequired)&&!(ex is StopImport)) {report.Issue(item.Name,ex.Message);}
          catch(InvalidDataException) {report.Issue(item.Name,"El archivo comprimido está incompleto.");}
      }
      foreach(var group in grouped) {
        token.ThrowIfCancellationRequested();
        progress?.Invoke(report.Completed,"Álbum · "+group.Key.Title);
        try {await SaveAlbum(group.Key,group.Value,token).ConfigureAwait(false);report.Albums++;}
        catch(IOException ex) when(!(ex is ImportSignInRequired)&&!(ex is StopImport)) {report.Issue(group.Key.Title,ex.Message);}
      }
    }
  }
}
