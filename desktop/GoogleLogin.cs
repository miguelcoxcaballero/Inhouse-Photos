using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace InhousePhotos {
  // The OS browser performs consent. The listener lives on a random loopback
  // port only during the flow. Neither real Google token nor the client secret
  // is returned to JavaScript. There is no URL reservation or administrator ACL.
  internal sealed class GoogleLogin {
    readonly DesktopClient client;
    readonly GooglePhotos photos;
    readonly string proof,launch,nonce;
    string host;
    string Origin {get{return "http://"+host;}}
    readonly Action<string> browse;

    static string Random() {
      var bytes=new byte[32];
      using(var rng=RandomNumberGenerator.Create())rng.GetBytes(bytes);
      return BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();
    }
    internal GoogleLogin(DesktopClient configuration,GooglePhotos picker,Action<string> open) {
      client=configuration;client.Validate();photos=picker;browse=open;
      proof=Random();launch="/connect/"+Random();nonce=Random();
    }
    static string Resource(string name) {
      using(var stream=typeof(GoogleLogin).Assembly.GetManifestResourceStream("InhousePhotos."+name)) {
        if(stream==null)throw new IOException("No se ha podido cargar el inicio de sesión de Inhouse.");
        using(var reader=new StreamReader(stream,Encoding.UTF8))return reader.ReadToEnd();
      }
    }
    string Page(bool start) {
      // Values are restricted by DesktopClient.Validate, Random and Scope.
      var options="{clientId:'"+client.client_id+"',scope:'"+GooglePhotos.Scope+"',proof:'"+(start?proof:"")+"'}";
      var script=Resource("google-oauth.js")+"\n"+Resource("GoogleLogin.js").Replace("INHOUSE_OPTIONS",options);
      return "<!doctype html><html lang=es><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'>"+
        "<title>Inhouse Photos · Conectar con Google</title><style nonce='"+nonce+"'>body{background:#fffcf8;color:#292824;font:18px/1.5 system-ui;margin:14vh auto;max-width:31em;padding:2em}b{color:#b2460f}h1{font-size:1.7em;letter-spacing:-.04em}</style>"+
        "<b>Inhouse Photos</b><h1>Importar de Google Fotos</h1><p id=message>Conectando con Google…</p>"+
        "<p>La selección se copiará a tu PC. Tus fotos de Google se quedan como están.</p><script nonce='"+nonce+"'>"+script+"</script></html>";
    }

    void Reply(NetworkStream stream,int code,string type,string text) {
      var body=Encoding.UTF8.GetBytes(text);
      var headers="HTTP/1.1 "+code+(code==200?" OK":" Error")+"\r\nContent-Type: "+type+"; charset=utf-8\r\n"+
        "Content-Security-Policy: default-src 'none'; script-src 'nonce-"+nonce+"'; style-src 'nonce-"+nonce+"'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'\r\n"+
        "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\n"+
        "Content-Length: "+body.Length.ToString(CultureInfo.InvariantCulture)+"\r\nConnection: close\r\n\r\n";
      var bytes=Encoding.ASCII.GetBytes(headers);
      stream.Write(bytes,0,bytes.Length);stream.Write(body,0,body.Length);stream.Flush();
    }
    static string Line(StreamReader input,int limit) {
      var text=new StringBuilder();
      while(text.Length<=limit) {
        int c=input.Read();
        if(c<0)throw new EndOfStreamException();
        if(c=='\r'&&input.Read()=='\n')return text.ToString();
        if(c<32||c>126)throw new InvalidDataException();
        text.Append((char)c);
      }
      throw new InvalidDataException();
    }
    static Dictionary<string,string> Fields(string form) {
      var fields=new Dictionary<string,string>(StringComparer.Ordinal);
      foreach(var entry in form.Split('&')) {
        var pair=entry.Split(new[]{'='},2);
        if(pair.Length!=2||fields.ContainsKey(pair[0]))throw new InvalidDataException();
        fields.Add(pair[0],WebUtility.UrlDecode(pair[1]));
      }
      return fields;
    }

    // Called on a worker thread. Only this particular browser tab can post the
    // canonical verifier together with the random proof from the launch URL.
    async Task<bool> Process(TcpClient connection,CancellationToken token) {
      connection.ReceiveTimeout=3000;connection.SendTimeout=5000;
      using(var stream=connection.GetStream())
      using(var input=new StreamReader(stream,Encoding.ASCII,false,4096,true)) {
        Dictionary<string,string> form;
        try {
          var request=Line(input,12288).Split(' ');
          var headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
          for(int i=0;i<65;i++) {
            var line=Line(input,8192);if(line.Length==0)break;
            int colon=line.IndexOf(':');
            if(i==64||colon<1||headers.ContainsKey(line.Substring(0,colon)))throw new InvalidDataException();
            headers.Add(line.Substring(0,colon),line.Substring(colon+1).Trim());
          }
          string Get(string key){string value;return headers.TryGetValue(key,out value)?value:"";}
          if(request.Length!=3||request[2]!="HTTP/1.1"||Get("Host")!=host||headers.ContainsKey("Transfer-Encoding"))
            throw new InvalidDataException();
          string path=request[1];
          if(request[0]=="GET"&&(path==launch||path.StartsWith("/?",StringComparison.Ordinal))) {
            Reply(stream,200,"text/html",Page(path==launch));return false;
          }
          if(request[0]!="POST"||(path!="/exchange"&&path!="/cancel")||Get("Origin")!=Origin||Get("X-Inhouse-OAuth")!=proof) {
            Reply(stream,404,"text/plain","");return false;
          }
          if(path=="/cancel") {
            Reply(stream,200,"application/json","{}");
            throw new OperationCanceledException("No se ha completado el acceso a Google.");
          }
          int size;
          if(!int.TryParse(Get("Content-Length"),NumberStyles.None,CultureInfo.InvariantCulture,out size)||size<=0||size>16384||
            !Get("Content-Type").StartsWith("application/x-www-form-urlencoded",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
          var buffer=new char[size];
          if(input.ReadBlock(buffer,0,size)!=size)throw new InvalidDataException();
          form=Fields(new string(buffer));
          if(form.Count!=5||!form.ContainsKey("code")||!form.ContainsKey("code_verifier")||!form.ContainsKey("redirect_uri")||
            !form.ContainsKey("client_id")||!form.ContainsKey("grant_type")||form["client_id"]!=client.client_id||
            form["grant_type"]!="authorization_code"||form["redirect_uri"]!=Origin+"/")throw new InvalidDataException();
        } catch(Exception error) when(error is InvalidDataException||error is IOException||error is SocketException) {
          try {Reply(stream,400,"text/plain","");}catch(IOException){}
          return false;
        }
        try {
          var picker=await photos.Connect(form["code"],form["code_verifier"],form["redirect_uri"],token).ConfigureAwait(false);
          var response=new BrowserGrant{scope=GooglePhotos.Scope,access_token="local-picker",expires_in=120,pickerUri=picker};
          Reply(stream,200,"application/json",Encoding.UTF8.GetString(ImportJson.Write(response)));
          return true;
        } catch {
          try {Reply(stream,400,"application/json","{\"error\":\"authorization_failed\"}");}catch(IOException){}
          throw;
        }
      }
    }

    public async Task Run(CancellationToken token) {
      var listener=new TcpListener(IPAddress.Loopback,0);
      listener.ExclusiveAddressUse=true;
      listener.Start(8);
      using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token))
      using(deadline.Token.Register(listener.Stop)) {
        deadline.CancelAfter(TimeSpan.FromMinutes(10));
        try {
          host="127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
          browse(Origin+launch);
          while(true) {
            deadline.Token.ThrowIfCancellationRequested();
            using(var connection=await listener.AcceptTcpClientAsync().ConfigureAwait(false))
            using(deadline.Token.Register(connection.Close)) {
              if(await Process(connection,deadline.Token).ConfigureAwait(false))return;
            }
          }
        } catch(Exception) when(deadline.IsCancellationRequested) {
          token.ThrowIfCancellationRequested();
          throw new TimeoutException("El inicio de sesión ha caducado. Vuelve a conectar con Google.");
        } finally {listener.Stop();}
      }
    }
  }
  public sealed class BrowserGrant {
    public string access_token {get;set;}
    public string scope {get;set;}
    public int expires_in {get;set;}
    public string pickerUri {get;set;}
  }
}
