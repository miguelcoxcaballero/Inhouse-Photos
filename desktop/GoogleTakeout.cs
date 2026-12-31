using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace InhousePhotos {
  // Drive v3 returns integer sizes and revisions as strings. Never request
  // filenames outside the Takeout prefix or use a remote filename as a path.
  public sealed class DriveCapabilities {
    public bool canDownload {get;set;}
  }
  public sealed class DriveArchive {
    public string id {get;set;}
    public string name {get;set;}
    public string version {get;set;}
    public string size {get;set;}
    public string sha256Checksum {get;set;}
    public string md5Checksum {get;set;}
    public bool ownedByMe {get;set;}
    public bool trashed {get;set;}
    public DriveCapabilities capabilities {get;set;}
    internal long Length {get{return long.Parse(size,CultureInfo.InvariantCulture);}}
    internal string Digest {get{return string.IsNullOrEmpty(sha256Checksum)?md5Checksum:sha256Checksum;}}
    internal void Validate() {
      long bytes;
      if(!ownedByMe||trashed||capabilities==null||!capabilities.canDownload||
         !Regex.IsMatch(id??"",@"\A[A-Za-z0-9_-]{1,200}\z")||
         !Regex.IsMatch(version??"",@"\A[0-9]{1,21}\z")||
         !long.TryParse(size,NumberStyles.None,CultureInfo.InvariantCulture,out bytes)||bytes<22||bytes>64L*1024*1024*1024||
         !Regex.IsMatch(Digest??"",string.IsNullOrEmpty(sha256Checksum)?@"\A[a-fA-F0-9]{32}\z":@"\A[a-fA-F0-9]{64}\z"))
        throw new StopImport("No se puede verificar un ZIP. Espera a que Google termine o usa los archivos del PC.");
    }
  }
  public sealed class DriveList {
    public DriveArchive[] files {get;set;}
    public bool incompleteSearch {get;set;}
    public string nextPageToken {get;set;}
  }

  internal sealed class DriveBatch {
    internal readonly DateTime Created;
    internal readonly DriveArchive[] Files;
    internal readonly bool Complete;
    internal readonly long Bytes;
    DriveBatch(DateTime created,SortedDictionary<int,DriveArchive> parts) {
      Created=created;
      Files=parts.Values.ToArray();
      Complete=parts.Keys.Last()==Files.Length;
      Bytes=Files.Sum(x=>x.Length);
    }

    internal bool Matches(DriveBatch other) {
      if(other==null||other.Created!=Created||other.Files.Length!=Files.Length)return false;
      for(int i=0;i<Files.Length;i++) {
        var a=Files[i];var b=other.Files[i];
        if(a.id!=b.id||a.name!=b.name||a.size!=b.size||a.version!=b.version||a.Digest!=b.Digest)return false;
      }
      return true;
    }

    internal static DriveBatch Latest(IEnumerable<DriveArchive> archives) {
      var parts=new SortedDictionary<int,DriveArchive>();
      DateTime latest=DateTime.MinValue;
      string group=null;
      bool ambiguous=false;
      foreach(var item in archives) {
        if(item==null||item.trashed||!item.ownedByMe||string.IsNullOrEmpty(item.name)||item.name.Length>100)continue;
        var match=TakeoutDownloads.Part.Match(item.name);
        if(!match.Success||match.Groups["partial"].Success)continue;
        DateTime stamp;
        if(!DateTime.TryParseExact(match.Groups["date"].Value.ToUpperInvariant(),"yyyyMMdd'T'HHmmss'Z'",
          CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out stamp)||stamp<latest)continue;
        if(stamp>latest) {
          parts.Clear();latest=stamp;group=match.Groups["set"].Value;ambiguous=false;
        }
        int number=int.Parse(match.Groups["part"].Value,CultureInfo.InvariantCulture);
        if(match.Groups["set"].Value!=group||number<1||number>512||parts.ContainsKey(number)){ambiguous=true;continue;}
        parts.Add(number,item);
      }
      if(ambiguous||parts.Values.Select(x=>x.id).Distinct(StringComparer.Ordinal).Count()!=parts.Count)
        throw new StopImport("Hay varias copias con el mismo nombre. Usa los ZIP de una sola exportación.");
      if(parts.Count==0)return null;
      foreach(var part in parts.Values)part.Validate();
      return new DriveBatch(latest,parts);
    }
  }

  // Neither Drive nor Takeout reports a total part count. A new delivery
  // must be contiguous and unchanged across successive polls. Repeat the
  // inventory check after download and after the library accepts the photos.
  internal sealed class DriveArrival {
    readonly DateTime previous;
    DriveBatch candidate;
    DateTime unchanged;
    internal DriveArrival(DriveBatch baseline) {previous=baseline==null?DateTime.MinValue:baseline.Created;}
    internal bool Ready(DriveBatch found,DateTime now) {
      if(found==null||!found.Complete||found.Created<=previous){candidate=null;return false;}
      if(!found.Matches(candidate)){candidate=found;unchanged=now;return false;}
      return now-unchanged>=TimeSpan.FromMinutes(3);
    }
  }

  internal sealed class DriveCopies:IDisposable {
    readonly List<Stream> parts=new List<Stream>();
    internal IEnumerable<Stream> Parts {get{return parts;}}
    internal FileStream Create(string directory) {
      var path=Path.Combine(directory,Guid.NewGuid().ToString("N")+".tmp");
      var stream=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,128*1024,
        FileOptions.Asynchronous|FileOptions.DeleteOnClose);
      parts.Add(stream);return stream;
    }
    public void Dispose() {
      foreach(var part in parts)part.Dispose();
      parts.Clear();
    }
  }

  internal sealed partial class GooglePhotos {
    const string DriveFiles="https://www.googleapis.com/drive/v3/files";
    internal const string TakeoutUrl="https://takeout.google.com/settings/takeout/custom/photos";
    const long Reserve=1024L*1024*1024;

    internal async Task<DriveBatch> LatestTakeout(CancellationToken token) {
      if(!wholeLibrary)throw new InvalidOperationException("Conecta con Google Drive para importar toda la biblioteca.");
      const string query="trashed = false and 'me' in owners and name contains 'takeout-'";
      const string fields="nextPageToken,incompleteSearch,files(id,name,version,size,sha256Checksum,md5Checksum,ownedByMe,trashed,capabilities(canDownload))";
      string root=DriveFiles+"?spaces=drive&corpora=user&pageSize=100&q="+Uri.EscapeDataString(query)+"&fields="+Uri.EscapeDataString(fields);
      var pages=new HashSet<string>(StringComparer.Ordinal);
      var entries=new List<DriveArchive>();
      string cursor=null;
      do {
        token.ThrowIfCancellationRequested();
        var result=await Call<DriveList>(HttpMethod.Get,root+(cursor==null?"":"&pageToken="+Uri.EscapeDataString(cursor)),token).ConfigureAwait(false);
        if(result==null||result.files==null||result.incompleteSearch||result.files.Length>100)
          throw new StopImport("Google no pudo comprobar todos los ZIP. Vuelve a intentarlo.");
        entries.AddRange(result.files);
        cursor=result.nextPageToken;
        if(!string.IsNullOrEmpty(cursor)&&(cursor.Length>4096||pages.Count>=50||!pages.Add(cursor)))
          throw new StopImport("No se pudo identificar una copia completa. Usa los ZIP del PC.");
      } while(!string.IsNullOrEmpty(cursor));
      return DriveBatch.Latest(entries);
    }

    internal async Task<DriveBatch> WaitForTakeout(DriveBatch previous,Action<int> progress,CancellationToken token) {
      var arrival=new DriveArrival(previous);
      var until=DateTime.UtcNow.AddDays(7);
      int failures=0;
      while(DateTime.UtcNow<until) {
        token.ThrowIfCancellationRequested();
        DriveBatch next;
        try {
          next=await LatestTakeout(token).ConfigureAwait(false);
          failures=0;
        } catch(Exception ex) when(ex is HttpRequestException||ex is OperationCanceledException) {
          token.ThrowIfCancellationRequested();
          if(++failures>40)throw new StopImport("No se puede conectar con Drive. Vuelve a intentarlo cuando tengas conexión.");
          arrival=new DriveArrival(previous);
          progress?.Invoke(-1);
          await Task.Delay(TimeSpan.FromSeconds(45),token).ConfigureAwait(false);
          continue;
        }
        if(arrival.Ready(next,DateTime.UtcNow))return next;
        progress?.Invoke(next!=null&&(previous==null||next.Created>previous.Created)?next.Files.Length:0);
        await Task.Delay(TimeSpan.FromSeconds(45),token).ConfigureAwait(false);
      }
      throw new StopImport("La copia aún no está disponible. Vuelve a conectar cuando Google te avise.");
    }
internal async Task<DriveCopies> DownloadTakeout(DriveBatch batch,Func<long> freeSpace,Action<int,long> progress,CancellationToken token) {
      if(!wholeLibrary||batch==null||!batch.Complete)
        throw new StopImport("Faltan partes de la copia. Espera al aviso de Google.");
      token.ThrowIfCancellationRequested();
      if(freeSpace()-Reserve<batch.Bytes)
        throw new StopImport("No hay espacio para la descarga. Elige un disco con espacio suficiente para la copia y las fotos.");
      var local=new DriveCopies();
      try {
        long done=0;
        for(int i=0;i<batch.Files.Length;i++) {
          var part=batch.Files[i];part.Validate();
          token.ThrowIfCancellationRequested();
          var output=local.Create(staging);
          await DownloadArchive(part,output,freeSpace,n=>progress?.Invoke(i+1,done+n),token).ConfigureAwait(false);
          done+=part.Length;
        }
        if(!batch.Matches(await LatestTakeout(token).ConfigureAwait(false)))
          throw new StopImport("La copia de Google ha cambiado. Vuelve a conectar para incluir las partes nuevas.");
        return local;
      } catch {local.Dispose();throw;}
    }

    async Task DownloadArchive(DriveArchive part,FileStream output,Func<long> freeSpace,Action<long> progress,CancellationToken token) {
      var buffer=new byte[128*1024];
      for(int attempt=0;output.Length<part.Length;attempt++) {
        token.ThrowIfCancellationRequested();
        try {
          await ReadArchive(part,output,buffer,freeSpace,progress,token).ConfigureAwait(false);
        } catch(Exception error) when(error is HttpRequestException||error is OperationCanceledException||
          error is ObjectDisposedException||(error is IOException&&!(error is StopImport))) {
          token.ThrowIfCancellationRequested();
          if(attempt>=3)throw new StopImport("Descarga interrumpida. Vuelve a conectar con Google para intentarlo otra vez.");
          await Task.Delay(TimeSpan.FromSeconds(1<<attempt),token).ConfigureAwait(false);
        }
      }
      if(output.Length!=part.Length)throw new InvalidDataException("ZIP incompleto.");
      await output.FlushAsync(token).ConfigureAwait(false);
      output.Position=0;
      // Compare the Drive blob checksum. Some older exports provide only
      // md5Checksum. The transport and permissions are enforced separately.
      using(HashAlgorithm hash=string.IsNullOrEmpty(part.sha256Checksum)?(HashAlgorithm)MD5.Create():SHA256.Create()) {
        int n;
        while((n=await output.ReadAsync(buffer,0,buffer.Length,token).ConfigureAwait(false))>0)
          hash.TransformBlock(buffer,0,n,null,0);
        hash.TransformFinalBlock(new byte[0],0,0);
        if(!string.Equals(BitConverter.ToString(hash.Hash).Replace("-",""),part.Digest,StringComparison.OrdinalIgnoreCase))
          throw new StopImport("Un ZIP no coincide con la copia de Google. Vuelve a descargarlo.");
      }
      output.Position=0;
    }

    async Task ReadArchive(DriveArchive part,FileStream output,byte[] buffer,Func<long> freeSpace,Action<long> progress,CancellationToken token) {
      using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token)) {
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        long offset=output.Length;
        using(var reply=await Send(HttpMethod.Get,DriveFiles+"/"+part.id+"?alt=media",true,deadline.Token,offset).ConfigureAwait(false))
        using(deadline.Token.Register(reply.Dispose)) {
          if(reply.StatusCode==HttpStatusCode.PartialContent) {
            var range=reply.Content.Headers.ContentRange;
            if(range==null||range.Unit!="bytes"||range.From!=offset||range.To!=part.Length-1||range.Length!=part.Length)
              throw new StopImport("La descarga no coincide con la copia de Drive.");
          } else if(reply.StatusCode==HttpStatusCode.OK) {
            if(offset!=0){output.SetLength(0);offset=0;}
          } else throw new StopImport("No se pudo descargar el ZIP de Google.");
          var length=reply.Content.Headers.ContentLength;
          if(length.HasValue&&length.Value!=part.Length-offset)
            throw new StopImport("El tamaño del ZIP ha cambiado. Comprueba la copia de Drive.");
          output.Position=offset;
          long spaceCheck=offset;
          using(var input=await reply.Content.ReadAsStreamAsync().ConfigureAwait(false)) {
            while(true) {
              deadline.CancelAfter(TimeSpan.FromSeconds(90));
              var n=await input.ReadAsync(buffer,0,buffer.Length,deadline.Token).ConfigureAwait(false);
              if(n==0)break;
              if(n>part.Length-output.Position)throw new StopImport("El ZIP supera el tamaño que indicó Google.");
              if(output.Position>=spaceCheck) {
                if(freeSpace()-Reserve<part.Length-output.Position)throw new StopImport("No queda espacio para la descarga.");
                spaceCheck=output.Position+32L*1024*1024;
              }
              await output.WriteAsync(buffer,0,n,token).ConfigureAwait(false);
              progress(output.Position);
            }
            if(output.Position!=part.Length)throw new EndOfStreamException();
          }
        }
      }
    }
  }
}
