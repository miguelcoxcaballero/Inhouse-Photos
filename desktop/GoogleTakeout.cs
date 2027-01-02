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
    internal bool SameFile(DriveArchive other) {
      return other!=null&&id==other.id&&name==other.name&&size==other.size&&
        version==other.version&&Digest==other.Digest;
    }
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

    // Reuse downloaded parts only when each one is still in this exact
    // export, including its Drive object ID, revision, name and checksum.
    internal bool Includes(DriveBatch other) {
      if(other==null||other.Created!=Created||other.Files.Length>Files.Length)return false;
      var inventory=Files.ToDictionary(x=>x.id,StringComparer.Ordinal);
      foreach(var a in other.Files) {
        DriveArchive b;
        if(!inventory.TryGetValue(a.id,out b)||!a.SameFile(b))return false;
      }
      return true;
    }
    internal bool Matches(DriveBatch other) {
      return other!=null&&Files.Length==other.Files.Length&&Includes(other);
    }
    internal bool HasMore(DriveBatch fresh) {
      if(Matches(fresh))return false;
      if(fresh==null||!fresh.Includes(this))
        throw new StopImport("La copia ha cambiado. Comprueba los ZIP en Drive.");
      return true;
    }
    internal DriveBatch Remember(DriveBatch other) {
      var known=Files.ToDictionary(x=>x.id,StringComparer.Ordinal);
      foreach(var item in other.Files) {
        DriveArchive original;
        if(known.TryGetValue(item.id,out original)&&!original.SameFile(item))
          throw new StopImport("Google ha cambiado la copia. Vuelve a conectar para comprobarla.");
        known[item.id]=item;
      }
      return Latest(known.Values);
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
    DriveBatch expected,candidate;
    DateTime unchanged;
    internal DriveArrival(DriveBatch baseline,bool sameExport=false) {
      previous=baseline==null||sameExport?DateTime.MinValue:baseline.Created;
      if(sameExport)expected=baseline??throw new ArgumentNullException(nameof(baseline));
    }

    // Drive does not expose a total for split Takeout exports. Stay with the
    // approved set for up to an hour while the result is open. The caller
    // must revalidate every earlier part before appending anything.
    internal static async Task<bool> WaitForExtra(Func<Task<bool>> changed,CancellationToken token,
        bool waitingForPair=false,Func<TimeSpan,CancellationToken,Task> wait=null,Func<DateTime> clock=null) {
      if(changed==null)throw new ArgumentNullException(nameof(changed));
      if(wait==null)wait=Task.Delay;
      if(clock==null)clock=()=>DateTime.UtcNow;
      var interval=TimeSpan.FromSeconds(45);
      var limit=waitingForPair?20:80;
      var until=clock().AddMinutes(waitingForPair?15:60);
      for(int attempt=0;attempt<limit;attempt++) {
        token.ThrowIfCancellationRequested();
        var remaining=until-clock();
        if(remaining<=TimeSpan.Zero)return false;
        await wait(remaining<interval?remaining:interval,token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if(clock()>until)return false;
        bool more=await changed().ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if(more)return true;
      }
      return false;
    }

    internal void Interrupted(){candidate=null;}
    internal bool Relevant(DriveBatch found) {
      return found!=null&&found.Created>previous&&(expected==null||found.Created==expected.Created);
    }
    internal bool Ready(DriveBatch found,DateTime now) {
      if(expected!=null&&found!=null&&found.Created>expected.Created)
        throw new StopImport("Hay una copia más reciente. Vuelve a conectar para elegirla.");
      if(!Relevant(found)){Interrupted();return false;}
      // A poll can miss a part or even return an older export. Never shrink
      // the set we have seen, including after a network interruption.
      if(expected!=null&&!found.Includes(expected)) {
        expected=expected.Remember(found);
        Interrupted();return false;
      }
      expected=found;
      if(!found.Complete){Interrupted();return false;}
      if(!found.Matches(candidate)){candidate=found;unchanged=now;return false;}
      return now-unchanged>=TimeSpan.FromMinutes(3);
    }
  }

  internal sealed class DriveCopies:IDisposable {
    readonly List<Stream> parts=new List<Stream>();
    internal DriveBatch Inventory {get;set;}
    internal IEnumerable<Stream> Parts {get{return parts;}}
    internal FileStream Create(string directory) {
      var path=Path.Combine(directory,Guid.NewGuid().ToString("N")+".tmp");
      var stream=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,128*1024,
        FileOptions.Asynchronous|FileOptions.DeleteOnClose);
      parts.Add(stream);return stream;
    }
    public void Dispose() {
      foreach(var part in parts)part.Dispose();
      parts.Clear();Inventory=null;
    }
  }

  internal sealed partial class GooglePhotos {
    const string DriveFiles="https://www.googleapis.com/drive/v3/files";
    internal const string TakeoutUrl="https://takeout.google.com/settings/takeout/custom/photos";
    const long Reserve=1024L*1024*1024;

    // A listing can fail after hours of copying. Retry the read from page
    // one, never the uploads or login, and never combine two inventories.
    internal async Task<DriveBatch> LatestTakeout(CancellationToken token) {
      for(int attempt=0;;attempt++) {
        token.ThrowIfCancellationRequested();
        try {return await ReadInventory(token).ConfigureAwait(false);}
        catch(Exception error) when(error is HttpRequestException||error is OperationCanceledException) {
          token.ThrowIfCancellationRequested();
          if(attempt>=3)throw;
          await Task.Delay(TimeSpan.FromSeconds(1<<attempt),token).ConfigureAwait(false);
        }
      }
    }

    async Task<DriveBatch> ReadInventory(CancellationToken token) {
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

    internal async Task<DriveBatch> WaitForTakeout(DriveBatch previous,Action<int> progress,CancellationToken token,bool sameExport=false) {
      var arrival=new DriveArrival(previous,sameExport);
      var until=DateTime.UtcNow.AddDays(7);
      int failures=0;
      while(DateTime.UtcNow<until) {
        token.ThrowIfCancellationRequested();
        DriveBatch next;
        try {
          next=await ReadInventory(token).ConfigureAwait(false);
          failures=0;
        } catch(Exception ex) when(ex is HttpRequestException||ex is OperationCanceledException) {
          token.ThrowIfCancellationRequested();
          if(++failures>40)throw new StopImport("No se puede conectar con Drive. Vuelve a intentarlo cuando tengas conexión.");
          arrival.Interrupted();
          progress?.Invoke(-1);
          await Task.Delay(TimeSpan.FromSeconds(45),token).ConfigureAwait(false);
          continue;
        }
        if(arrival.Ready(next,DateTime.UtcNow))return next;
        progress?.Invoke(arrival.Relevant(next)?next.Files.Length:0);
        await Task.Delay(TimeSpan.FromSeconds(45),token).ConfigureAwait(false);
      }
      throw new StopImport("La copia aún no está disponible. Vuelve a conectar cuando Google te avise.");
    }

    internal async Task<DriveCopies> DownloadTakeout(DriveBatch batch,Func<long> freeSpace,Action<int,long> progress,
      CancellationToken token,Func<DriveBatch,CancellationToken,Task<DriveBatch>> waitForMore=null,DriveCopies reuse=null) {
      if(!wholeLibrary||batch==null||!batch.Complete)
        throw new StopImport("Faltan partes de la copia. Espera al aviso de Google.");
      token.ThrowIfCancellationRequested();
      var local=reuse??new DriveCopies();
      var previous=local.Inventory;
      if(previous!=null&&(!previous.Complete||!batch.Includes(previous)||local.Parts.Count()!=previous.Files.Length))
        throw new StopImport("La copia de Google ha cambiado. Comprueba los ZIP en Drive.");
      long done=previous==null?0:previous.Bytes;
      if(freeSpace()-Reserve<batch.Bytes-done)
        throw new StopImport("No hay espacio para la descarga. Elige un disco con espacio suficiente para la copia y las fotos.");
      try {
        for(int i=previous==null?0:previous.Files.Length;;) {
          for(;i<batch.Files.Length;i++) {
            var part=batch.Files[i];part.Validate();
            token.ThrowIfCancellationRequested();
            var output=local.Create(staging);
            await DownloadArchive(part,output,freeSpace,n=>progress?.Invoke(i+1,done+n),token).ConfigureAwait(false);
            done+=part.Length;
          }
          var fresh=await LatestTakeout(token).ConfigureAwait(false);
          if(batch.Matches(fresh)) {
            local.Inventory=batch;
            return local;
          }
          if(waitForMore==null||fresh==null||!fresh.Includes(batch))
            throw new StopImport("La copia de Google ha cambiado. Vuelve a conectar para comprobarla.");
          // A later ZIP arrived while earlier ones were downloading. The
          // original contiguous prefix stays open and is never fetched twice.
          var expanded=await waitForMore(fresh,token).ConfigureAwait(false);
          if(expanded==null||!expanded.Complete||!expanded.Includes(fresh))
            throw new StopImport("Faltan partes de la copia. Espera al aviso de Google.");
          if(freeSpace()-Reserve<expanded.Bytes-done)
            throw new StopImport("No hay espacio para el resto de la copia de Google.");
          batch=expanded;
        }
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
