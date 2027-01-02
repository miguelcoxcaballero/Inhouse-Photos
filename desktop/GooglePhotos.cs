using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace InhousePhotos {
  // DTOs follow the Photos Picker v1 discovery document, not the retired
  // Library API. Nothing in this client grants access to edit a Google photo.
  public sealed class DesktopOAuthConfig {
    public DesktopClient installed {get;set;}
  }
  public sealed class DesktopClient {
    public string client_id {get;set;}
    public string client_secret {get;set;}
    public void Validate() {
      if(!Regex.IsMatch(client_id??"",@"\A[0-9]+-[a-zA-Z0-9_-]+\.apps\.googleusercontent\.com\z")||
        string.IsNullOrWhiteSpace(client_secret)||client_secret.Length>512||client_secret.Any(char.IsControl))
        throw new IOException("Selecciona el JSON de un cliente de Google de tipo Aplicación de escritorio.");
    }
  }
  public sealed class GoogleAccess {
    public string access_token {get;set;}
    public string refresh_token {get;set;}
    public string scope {get;set;}
    public int expires_in {get;set;}
  }
  public sealed class PickerSession {
    public string id {get;set;}
    public string pickerUri {get;set;}
    public bool mediaItemsSet {get;set;}
    public PickerPolling pollingConfig {get;set;}
  }
  public sealed class PickerPolling {
    public string timeoutIn {get;set;}
    public string pollInterval {get;set;}
  }
  public sealed class PickerPage {
    public PickerItem[] mediaItems {get;set;}
    public string nextPageToken {get;set;}
  }
  public sealed class PickerItem {
    public string id {get;set;}
    public string type {get;set;}
    public string createTime {get;set;}
    public PickerFile mediaFile {get;set;}
  }
  public sealed class PickerFile {
    public string filename {get;set;}
    public string baseUrl {get;set;}
    public string mimeType {get;set;}
  }

  internal sealed partial class GooglePhotos : IDisposable {
    internal const string Scope="https://www.googleapis.com/auth/photospicker.mediaitems.readonly";
    internal const string DriveScope="https://www.googleapis.com/auth/drive.readonly";
    internal string RequiredScope {get{return wholeLibrary?DriveScope:Scope;}}
    readonly bool wholeLibrary;
    const string Base="https://photospicker.googleapis.com/v1/";
    const string TokenUrl="https://oauth2.googleapis.com/token";
    readonly DesktopClient config;
    readonly HttpClient client;
    readonly string staging;
    GoogleAccess grant;
    DateTime expires;
    PickerSession session;
    string SessionPath {get{return Base+"sessions/"+Uri.EscapeDataString(session.id);}}
    public GooglePhotos(DesktopClient installed,string privateFolder,HttpMessageHandler handler=null,bool wholeLibrary=false) {
      this.wholeLibrary=wholeLibrary;
      config=installed;config.Validate();staging=privateFolder;
      client=new HttpClient(handler??new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}) {
        Timeout=Timeout.InfiniteTimeSpan,MaxResponseContentBufferSize=4*1024*1024
      };
    }
    public void Dispose(){grant=null;session=null;client.Dispose();}

    async Task Token(Dictionary<string,string> fields,CancellationToken token) {
      fields.Add("client_id",config.client_id);
      fields.Add("client_secret",config.client_secret);
      using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token)) {
        deadline.CancelAfter(TimeSpan.FromSeconds(18));
        using(var form=new FormUrlEncodedContent(fields))
        using(var response=await client.PostAsync(TokenUrl,form,deadline.Token).ConfigureAwait(false)) {
          // Reconnect only an existing read-only Drive session. A one-use
          // authorisation code or a declined consent must never be replayed.
          if(wholeLibrary&&fields["grant_type"]=="refresh_token"&&Transient((int)response.StatusCode))
            throw new HttpRequestException("Google no puede renovar la sesión en este momento.");
          if(!response.IsSuccessStatusCode)throw new IOException("Google no autorizó la conexión. Comprueba el cliente de escritorio e inténtalo de nuevo.");
          var next=ImportJson.Read<GoogleAccess>(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
          if(next==null||string.IsNullOrWhiteSpace(next.access_token)||next.expires_in<=0||next.expires_in>86400||
            (next.scope??grant?.scope)!=RequiredScope)throw new IOException("Google no concedió el permiso de solo lectura que se pidió.");
          next.scope=RequiredScope;
          if(string.IsNullOrEmpty(next.refresh_token))next.refresh_token=grant?.refresh_token;
          grant=next;expires=DateTime.UtcNow.AddSeconds(next.expires_in);
        }
      }
    }
    internal async Task<string> Connect(string code,string verifier,string redirect,CancellationToken token) {
      if(session!=null||grant!=null)throw new InvalidOperationException("Ya hay una selección en curso.");
      if(string.IsNullOrWhiteSpace(code)||code.Length>4096||!Regex.IsMatch(verifier??"",@"\A[A-Za-z0-9_~-]{43,128}\z"))
        throw new IOException("Google devolvió una autorización incompleta.");
      Uri target;
      if(!Uri.TryCreate(redirect,UriKind.Absolute,out target)||target.Scheme!="http"||target.Host!="127.0.0.1"||
        target.Query!=""||target.UserInfo!=""||target.Fragment!=""||target.AbsolutePath!="/")
        throw new IOException("La respuesta de Google debe volver a este PC.");
      await Token(new Dictionary<string,string>{{"grant_type","authorization_code"},{"code",code},
        {"code_verifier",verifier},{"redirect_uri",redirect}},token).ConfigureAwait(false);
      // The desktop imports an explicitly approved Takeout batch. A Drive
      // grant never creates a Picker session or grants access to Photos.
      if(wholeLibrary)return null;
      var first=await Call<PickerSession>(HttpMethod.Post,Base+"sessions",token).ConfigureAwait(false);
      if(first==null||string.IsNullOrEmpty(first.id)||first.id=="."||first.id==".."||first.id.Length>2048||first.id.Any(char.IsControl))
        throw new IOException("No se pudo preparar la selección de Google Fotos.");
      session=first;
      return PickerUrl(first.pickerUri);
    }

    internal static string PickerUrl(string address) {
      Uri uri;
      if(!Uri.TryCreate(address,UriKind.Absolute,out uri)||uri.Scheme!="https"||!uri.IsDefaultPort||uri.UserInfo!=""||
        !(uri.Host=="photos.google.com"||uri.Host.EndsWith(".photos.google.com",StringComparison.OrdinalIgnoreCase)))
        throw new IOException("La dirección del selector de Google no es válida.");
      return uri.AbsoluteUri;
    }
    internal static string MediaUrl(PickerItem item) {
      Uri uri;
      if(item?.mediaFile==null||(item.type!="PHOTO"&&item.type!="VIDEO")||
        !Uri.TryCreate(item.mediaFile.baseUrl,UriKind.Absolute,out uri)||uri.Scheme!="https"||!uri.IsDefaultPort||
        uri.UserInfo!=""||uri.Query!=""||uri.Fragment!=""||!uri.Host.EndsWith(".googleusercontent.com",StringComparison.OrdinalIgnoreCase))
        throw new IOException("Google no ha proporcionado un enlace de descarga válido.");
      return uri.AbsoluteUri+(item.type=="VIDEO"?"=dv":"=d");
    }

    static bool Transient(int code){return code==408||code==429||(code>=500&&code<=599);}
    async Task<HttpResponseMessage> Send(HttpMethod method,string url,bool stream,CancellationToken token,long offset=0) {
      if(grant==null)throw new IOException("Vuelve a conectar con Google Fotos.");
      if(wholeLibrary&&(method!=HttpMethod.Get||!url.StartsWith(DriveFiles,StringComparison.Ordinal)))
        throw new InvalidOperationException("Solo se permite leer las copias de Google Drive.");
      if(expires<=DateTime.UtcNow.AddSeconds(60)) {
        if(string.IsNullOrEmpty(grant.refresh_token))throw new StopImport("La sesión de Google ha caducado. Vuelve a conectar para continuar.");
        await Token(new Dictionary<string,string>{{"grant_type","refresh_token"},{"refresh_token",grant.refresh_token}},token).ConfigureAwait(false);
      }
      using(var request=new HttpRequestMessage(method,url)) {
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",grant.access_token);
        if(offset>0)request.Headers.Range=new RangeHeaderValue(offset,null);
        if(method==HttpMethod.Post)request.Content=new StringContent("{}",Encoding.UTF8,"application/json");
        var response=await client.SendAsync(request,stream?HttpCompletionOption.ResponseHeadersRead:HttpCompletionOption.ResponseContentRead,token).ConfigureAwait(false);
        if(response.IsSuccessStatusCode)return response;
        int code=(int)response.StatusCode;response.Dispose();
        if(code==403&&wholeLibrary)throw new StopImport("No se puede leer esta copia. Comprueba el permiso y que Google Drive API esté activada.");
        if(code==403)throw new StopImport("Google ha denegado el acceso. Comprueba el consentimiento y que Photos Picker API está activa en el proyecto.");
        if(code==401||code==410)throw new StopImport("La autorización de Google ha caducado. Vuelve a conectar tu cuenta.");
        if(wholeLibrary&&Transient(code))throw new HttpRequestException("Drive no está disponible.");
        if(code==429||code>=500)throw new StopImport("Google Fotos no está disponible ahora. Las fotos ya importadas se conservan.");
        if(wholeLibrary)throw new StopImport("No se puede leer la exportación de Drive. Vuelve a conectarte.");
        throw new IOException("Google Fotos no pudo completar esta solicitud ("+code+").");
      }
    }
    async Task<T> Call<T>(HttpMethod method,string url,CancellationToken token) {
      using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(token)) {
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using(var response=await Send(method,url,false,timeout.Token).ConfigureAwait(false))
          return ImportJson.Read<T>(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
      }
    }

    internal static double Seconds(string duration,double fallback) {
      double value;
      if(string.IsNullOrEmpty(duration)||!duration.EndsWith("s",StringComparison.Ordinal)||
        !double.TryParse(duration.Substring(0,duration.Length-1),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out value)||
        double.IsNaN(value)||double.IsInfinity(value)||value<0)return fallback;
      return value;
    }
    internal async Task WaitForSelection(CancellationToken token) {
      if(session==null)throw new IOException("Primero conecta con Google Fotos.");
      var deadline=DateTime.UtcNow.AddHours(1);
      while(!session.mediaItemsSet) {
        token.ThrowIfCancellationRequested();
        var remaining=Seconds(session.pollingConfig?.timeoutIn,3600);
        var proposed=DateTime.UtcNow.AddSeconds(Math.Min(3600,remaining));
        if(proposed<deadline)deadline=proposed;
        var delay=Math.Max(1,Seconds(session.pollingConfig?.pollInterval,3));
        if((deadline-DateTime.UtcNow).TotalSeconds<delay)throw new TimeoutException("El selector de Google ha caducado. Vuelve a abrirlo.");
        await Task.Delay(TimeSpan.FromSeconds(delay),token).ConfigureAwait(false);
        var next=await Call<PickerSession>(HttpMethod.Get,SessionPath,token).ConfigureAwait(false);
        if(next==null||next.id!=session.id)throw new IOException("No se pudo confirmar tu selección en Google Fotos.");
        session=next;
      }
    }
    internal async Task Import(ImmichImports library,ImportReport report,Action<int,string> progress,CancellationToken token) {
      if(session==null||!session.mediaItemsSet)throw new IOException("No hay una selección de Google Fotos.");
      var pages=new HashSet<string>(StringComparer.Ordinal);
      var seen=new HashSet<string>(StringComparer.Ordinal);
      string next="";
      do {
        token.ThrowIfCancellationRequested();
        if(!pages.Add(next)||pages.Count>2000)throw new IOException("Google devolvió una página repetida.");
        var query="mediaItems?sessionId="+Uri.EscapeDataString(session.id)+"&pageSize=100";
        if(next.Length>0)query+="&pageToken="+Uri.EscapeDataString(next);
        var page=await Call<PickerPage>(HttpMethod.Get,Base+query,token).ConfigureAwait(false);
        if(page==null)throw new IOException("Google no devolvió la selección.");
        foreach(var item in page.mediaItems??new PickerItem[0]) {
          token.ThrowIfCancellationRequested();
          if(string.IsNullOrEmpty(item?.id)){report.Issue("Google Fotos","Falta el identificador.");continue;}
          if(!seen.Add(item.id))continue;
          var name=Takeout.CleanName(item.mediaFile?.filename);
          if(name==null||!Takeout.Media(name)){report.Issue("Google Fotos","Formato no compatible.");continue;}
          progress?.Invoke(report.Completed,name);
          try {
            var result=await Download(item,name,library,token).ConfigureAwait(false);
            if(result.status=="duplicate")report.Duplicates++;else report.Imported++;
          } catch(IOException ex) when(!(ex is ImportSignInRequired)&&!(ex is StopImport)) {report.Issue(name,ex.Message);}
        }
        next=page.nextPageToken;
      } while(!string.IsNullOrEmpty(next));
    }
    async Task<ImportReceipt> Download(PickerItem item,string name,ImmichImports library,CancellationToken token) {
      // Use only one private temporary file at a time, with delete-on-close
      // even on process termination. Never persist a bearer token or base URL.
      var path=Path.Combine(staging,Guid.NewGuid().ToString("N")+".partial");
      using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token))
      using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,81920,
        FileOptions.Asynchronous|FileOptions.SequentialScan|FileOptions.DeleteOnClose)) {
        deadline.CancelAfter(TimeSpan.FromHours(2));
        using(var response=await Send(HttpMethod.Get,MediaUrl(item),true,deadline.Token).ConfigureAwait(false))
        using(var input=await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
        using(deadline.Token.Register(input.Dispose)) {
          var kind=response.Content.Headers.ContentType?.MediaType??"";
          if(!kind.StartsWith(item.type=="VIDEO"?"video/":"image/",StringComparison.OrdinalIgnoreCase)&&kind!="application/octet-stream")
            throw new IOException("Google no devolvió un archivo multimedia.");
          var length=response.Content.Headers.ContentLength;
          var drive=new DriveInfo(Path.GetPathRoot(path));
          const long reserve=512L*1024*1024;
          if(length.HasValue&&length.Value>drive.AvailableFreeSpace-reserve)throw new StopImport("Falta espacio temporal en el PC para este archivo.");
          var buffer=new byte[81920];long nextCheck=0;
          while(true) {
            int n=await input.ReadAsync(buffer,0,buffer.Length,deadline.Token).ConfigureAwait(false);
            if(n==0)break;
            if(file.Position>=nextCheck) {
              if(drive.AvailableFreeSpace<reserve)throw new StopImport("Falta espacio temporal en el PC para continuar.");
              nextCheck=file.Position+16L*1024*1024;
            }
            await file.WriteAsync(buffer,0,n,deadline.Token).ConfigureAwait(false);
          }
          if(file.Length==0||(length.HasValue&&file.Length!=length.Value))throw new IOException("Descarga incompleta.");
        }
        await file.FlushAsync(token).ConfigureAwait(false);
        DateTimeOffset taken;
        var metadata=new PhotoMetadata{Title=name};
        if(DateTimeOffset.TryParse(item.createTime,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out taken))
          metadata.Taken=taken;
        // Hand the very same file to the uploader. No second lookup by path.
        file.Position=0;
        var source=new PhotoSource{Name=name,Length=file.Length,FileTime=DateTimeOffset.UtcNow,ReadMetadata=()=>metadata,Open=()=>file};
        return await library.Upload(source,token).ConfigureAwait(false);
      }
    }

    internal async Task Finish() {
      if(session==null||grant==null){grant=null;return;}
      // Only the temporary picker session created by Connect is closed.
      // This endpoint has no ability to remove or modify library items.
      using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5))) {
        try {using(var reply=await Send(HttpMethod.Delete,SessionPath,false,timeout.Token).ConfigureAwait(false)){}}
        catch { /* The session also expires at Google if the PC is offline. */ }
        finally {session=null;grant=null;}
      }
    }
  }
}
