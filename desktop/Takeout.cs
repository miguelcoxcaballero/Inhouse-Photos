using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace InhousePhotos {
  /// Search only on explicit request. Never recurse through the user's Downloads
  /// folder, import loose files from it, or combine unrelated Takeout exports.
  internal static class TakeoutDownloads {
    internal static readonly Regex Part=new Regex(
      @"\Atakeout-(?<date>[0-9]{8}T[0-9]{6}Z)(?:-(?<set>[0-9]{1,6}))?-(?<part>[0-9]{3,5})\.zip(?<partial>\.crdownload|\.part|\.download|\.tmp)?\z",
      RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    // Only consider the standard mounted Google Drive, on demand. Users
    // with a custom mount or several accounts choose a folder themselves.
    internal static string MountedHome(CancellationToken token) {
      var candidates=new List<string>();
      foreach(var drive in DriveInfo.GetDrives()) {
        token.ThrowIfCancellationRequested();
        try {
          if(drive.DriveType!=DriveType.Fixed||!drive.IsReady||
             !drive.VolumeLabel.Equals("Google Drive",StringComparison.OrdinalIgnoreCase))continue;
          candidates.Add(drive.RootDirectory.FullName);
        } catch(IOException){}catch(UnauthorizedAccessException){}
      }
      return MountedHome(candidates);
    }
    internal static string MountedHome(IEnumerable<string> roots) {
      string result=null;
      foreach(var root in roots)foreach(string label in new[]{"My Drive","Mi unidad"}) {
        string home=Path.Combine(root,label);
        if(!Directory.Exists(home)||(File.GetAttributes(home)&FileAttributes.ReparsePoint)!=0)continue;
        if(result!=null&&!string.Equals(result,home,StringComparison.OrdinalIgnoreCase))return null;
        result=home;
      }
      return result;
    }

    // The user may pick the mount, the account root or its Takeout folder.
    // Never enumerate another directory looking for archives.
    internal static string SelectedHome(string selected) {
      if(string.IsNullOrWhiteSpace(selected))return null;
      var folder=new DirectoryInfo(selected);
      if(!folder.Exists||(folder.Attributes&FileAttributes.ReparsePoint)!=0)return null;
      bool child=folder.Name.Equals("Takeout",StringComparison.OrdinalIgnoreCase);
      if(child)folder=folder.Parent;
      if(folder==null||!folder.Exists||(folder.Attributes&FileAttributes.ReparsePoint)!=0)return null;
      if(folder.Name.Equals("Mi unidad",StringComparison.OrdinalIgnoreCase)||
        folder.Name.Equals("My Drive",StringComparison.OrdinalIgnoreCase))return folder.FullName;
      return child?null:MountedHome(new[]{folder.FullName});
    }

    internal sealed class Delivery {
      internal DateTime Created;
      internal string Group;
      internal int LastPart;
      internal string[] Files;
      internal string Pending;
      internal string Revision;
    }
    internal static string[] Latest(string directory,CancellationToken token) {
      var delivery=Inspect(directory,token);
      if(delivery==null)throw new IOException("No hay archivos de Google Takeout en Descargas. Si los guardaste en otro lugar, usa Elegir ZIP.");
      if(delivery.Pending!=null)throw new IOException(delivery.Pending);
      return delivery.Files;
    }
    internal static Delivery Inspect(string directory,CancellationToken token,HashSet<string> existingDates=null,DateTime? since=null) {
      token.ThrowIfCancellationRequested();
      if(!Directory.Exists(directory)||(File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0)
        throw new IOException("No se puede abrir Descargas. Usa Elegir ZIP para indicar dónde están los archivos.");
      var found=new SortedDictionary<int,string>();
      Delivery latest=null;
      bool partial=false,ambiguous=false;
      foreach(var path in Directory.EnumerateFiles(directory,"takeout-*",SearchOption.TopDirectoryOnly)) {
        token.ThrowIfCancellationRequested();
        var match=Part.Match(Path.GetFileName(path));
        if(!match.Success)continue;
        var date=match.Groups["date"].Value.ToUpperInvariant();
        if(existingDates!=null&&existingDates.Contains(date))continue;
        DateTime stamp;
        if(!DateTime.TryParseExact(date,"yyyyMMdd'T'HHmmss'Z'",CultureInfo.InvariantCulture,
          DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out stamp))continue;
        if(since.HasValue&&stamp<=since.Value)continue;
        if(existingDates!=null&&latest!=null&&stamp!=latest.Created)
          throw new IOException("Hay varias copias nuevas. Pulsa «Elegir ZIP» y selecciona una sola.");
        if(latest!=null&&stamp<latest.Created)continue;
        if(latest==null||stamp>latest.Created) {
          found.Clear();latest=new Delivery{Created=stamp,Group=match.Groups["set"].Value};
          partial=false;ambiguous=false;
        }
        if(latest.Group!=match.Groups["set"].Value)ambiguous=true;
        int number=int.Parse(match.Groups["part"].Value,CultureInfo.InvariantCulture);
        latest.LastPart=Math.Max(number,latest.LastPart);
        if(number<1||number>512) {ambiguous=true;continue;}
        if(match.Groups["partial"].Success) {partial=true;continue;}
        if(found.ContainsKey(number)) {ambiguous=true;continue;}
        found[number]=path;
      }
      if(latest==null)return null;
      if(ambiguous)throw new IOException("Hay varias series o nombres repetidos. Usa Elegir ZIP y selecciona solo las partes de una misma exportación.");
      latest.Files=found.Values.ToArray();
      if(partial)latest.Pending="Google Takeout aún se está descargando. Espera a que terminen todas las partes y vuelve a buscar.";
      else if(latest.LastPart!=found.Count)
        latest.Pending="Faltan partes de la última exportación. Descarga los ZIP que faltan o usa Elegir ZIP.";
      var revision=new StringBuilder();
      foreach(var path in found.Values) {
        token.ThrowIfCancellationRequested();
        var info=new FileInfo(path);
        if(!info.Exists||(info.Attributes&FileAttributes.ReparsePoint)!=0)
          throw new IOException("Uno de los ZIP no está disponible. Comprueba que se haya descargado por completo.");
        if(info.Length==0)latest.Pending="Uno de los ZIP está vacío. Espera a que se complete la descarga.";
        revision.Append(info.Name).Append('|').Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks).Append(';');
      }
      latest.Revision=revision.ToString();
      return latest;
    }
  }

  // Drive for desktop signs in with Google's own UI. Watch only a new export
  // in the single known account the user selected. No service, saved grants
  // or background watcher survives closing the import window.
  internal sealed class MountedTakeout {
    readonly string home,directory;
    readonly DateTime after;
    readonly HashSet<string> previousDownloads;
    TakeoutDownloads.Delivery expected;
    int lastPart;
    DateTime stableSince;
    string revision,accepted;
    internal int Count {get;private set;}
    internal MountedTakeout(string home,DateTime now,CancellationToken token)
      :this(home,now,token,false) {}
    internal static MountedTakeout Browser(string folder,DateTime now,CancellationToken token) {
      return new MountedTakeout(folder,now,token,true);
    }
    MountedTakeout(string home,DateTime now,CancellationToken token,bool browser) {
      this.home=home;
      directory=browser?home:Path.Combine(home,"Takeout");
      after=now.AddMinutes(-5);
      if(!browser) {
        var old=Inspect(token);
        if(old!=null&&old.Created>after)after=old.Created;
        return;
      }
      token.ThrowIfCancellationRequested();
      // Record export dates, not file contents. Never consider an export
      // already in Downloads at launch, even if it was only partly present.
      if(!Directory.Exists(home)||(File.GetAttributes(home)&FileAttributes.ReparsePoint)!=0)
        throw new IOException("No se puede comprobar Descargas. Usa «Elegir ZIP».");
      previousDownloads=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      foreach(var path in Directory.EnumerateFiles(home,"takeout-*",SearchOption.TopDirectoryOnly)) {
        token.ThrowIfCancellationRequested();
        var match=TakeoutDownloads.Part.Match(Path.GetFileName(path));
        if(match.Success)previousDownloads.Add(match.Groups["date"].Value);
      }
    }
    TakeoutDownloads.Delivery Inspect(CancellationToken token) {
      token.ThrowIfCancellationRequested();
      if(!Directory.Exists(home)||(File.GetAttributes(home)&FileAttributes.ReparsePoint)!=0)
        throw new IOException(previousDownloads==null?"Conecta Google Drive y vuelve a buscar tu copia.":
          "No se puede comprobar Descargas. Usa «Elegir ZIP».");
      if(!Directory.Exists(directory))return null;
      return TakeoutDownloads.Inspect(directory,token,previousDownloads,previousDownloads==null?(DateTime?)null:after);
    }
    internal string[] Ready(DateTime now,CancellationToken token) {
      var next=Inspect(token);
      if(next==null||next.Created<=after){Count=0;revision=null;return null;}
      Count=next.Files.Length;
      if((expected!=null&&(next.Created!=expected.Created||next.Group!=expected.Group))||next.Created>now.AddMinutes(5))
        throw new IOException("Comprueba qué copia quieres importar. Elige los ZIP de una sola exportación.");
      if(accepted!=null&&!next.Revision.StartsWith(accepted,StringComparison.Ordinal))
        throw new IOException("Ha cambiado uno de los ZIP. Comprueba la copia de Google.");
      expected=next;
      lastPart=Math.Max(lastPart,next.LastPart);
      if(next.Pending!=null||next.Files.Length<lastPart){revision=null;return null;}
      if(revision!=next.Revision){stableSince=now;revision=next.Revision;return null;}
      var settle=previousDownloads==null?TimeSpan.FromMinutes(3):TimeSpan.FromSeconds(6);
      if(now-stableSince<settle){if(now<stableSince)stableSince=now;return null;}
      if(previousDownloads==null)accepted=revision;
      return next.Files;
    }
    internal string Offer {get{return revision;}}
    // Browsers write to a shared folder. Match the exact set shown to the
    // user again on confirmation, before opening a single archive.
    internal string[] ConfirmBrowser(string offered,DateTime now,CancellationToken token) {
      if(previousDownloads==null||offered==null)throw new InvalidOperationException();
      var files=Ready(now,token);
      if(files==null||offered!=revision)return null;
      accepted=revision;
      return files;
    }
    // A partial or out-of-order arrival is an extension only if the exact
    // previously indexed prefix is intact. Do not switch exports or accounts.
    internal bool MoreParts(CancellationToken token) {
      var next=Inspect(token);
      if(accepted==null||next==null||next.Created!=expected.Created||next.Group!=expected.Group||
        !next.Revision.StartsWith(accepted,StringComparison.Ordinal))
        throw new IOException("La copia ha cambiado. Comprueba los ZIP de Takeout.");
      if(next.LastPart<=expected.Files.Length) {
        if(next.Pending!=null||next.Revision!=accepted)throw new IOException("Comprueba los ZIP de Takeout.");
        return false;
      }
      lastPart=Math.Max(lastPart,next.LastPart);
      revision=null;
      return true;
    }
#if NET8_0_OR_GREATER
    // Integration projects shipped by Inhouse 1.0.5 and 1.0.6 still call this
    // diagnostic after a plugin-only upgrade. Windows uses MoreParts instead.
    internal bool Unchanged(CancellationToken token) {
      if(expected==null||revision==null)return false;
      var next=Inspect(token);
      return next!=null&&next.Pending==null&&next.Created==expected.Created&&next.Group==expected.Group&&next.Revision==revision;
    }
#endif
  }

  internal sealed class PhotoSource {
    internal string Name,Folder;
    // Position in the ordered ZIP entries, before the metadata-first sort.
    internal int Entry;
    internal bool ArchivedEntry;
    internal PhotoSource WithContent(Func<Stream> content) {
      var copy=(PhotoSource)MemberwiseClone();copy.Open=content;return copy;
    }
    internal long Length;
    internal DateTimeOffset FileTime;
    internal Func<Stream> Open;
    internal TakeoutAlbum Album;
    internal Func<PhotoMetadata> ReadMetadata;
    internal PhotoMetadata Metadata(){return ReadMetadata==null?new PhotoMetadata():ReadMetadata();}
  }
  internal sealed class TakeoutAlbum {
    internal string Folder,Title,Description;
  }
  // Each entry is opened on demand. The index is shared by every ZIP part so
  // a JSON in one part can describe an image in a different one.
  internal sealed class Takeout : IDisposable {
    const int MaxEntries=1000000,MaxArchives=512,MaxJson=1024*1024;
    static readonly HashSet<string> Supported=new HashSet<string>((
      "3fr ari arw cap cin cr2 cr3 crw dcr dng erf fff iiq k25 kdc mrw nef nrw orf ori pef psd raf raw rw2 rwl sr2 srf srw x3f "+
      "avif bmp gif jpeg jpg png webp heic heif hif insp jp2 jpe jxl mpo tif tiff "+
      "3gp 3gpp avi flv insv m2t m2ts m4v mkv mov mp4 mpe mpeg mpg mts mxf ts vob webm wmv").Split(' '),StringComparer.OrdinalIgnoreCase);
    static readonly Regex Numbered=new Regex(@"^(.+)(\.[a-z0-9]{2,5})(\(\d+\))$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex DuplicateSuffix=new Regex(@"(\([0-9]+\))$",RegexOptions.CultureInvariant);
    static readonly Regex PhotoRoots=new Regex(@"^(?:google photos|google fotos|fotos de google|google foto|google foton|google фотографии|google フォト|google 相册|google 相簿|google 포토|zdjęcia google)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    readonly Dictionary<string,PhotoSource> byStem=new Dictionary<string,PhotoSource>(StringComparer.Ordinal);
    readonly Dictionary<string,PhotoSource> byTitle=new Dictionary<string,PhotoSource>(StringComparer.Ordinal);
    readonly Dictionary<string,TakeoutAlbum> albums=new Dictionary<string,TakeoutAlbum>(StringComparer.Ordinal);
    readonly List<ZipArchive> parts=new List<ZipArchive>();
    readonly HashSet<string> visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly CancellationToken cancel;
    readonly bool requirePhotosRoot;
    readonly Action<int> progress;
    readonly List<PhotoSource> photos=new List<PhotoSource>();
    int entries;
    public int Warnings {get;private set;}
    public int Matched {get;private set;}
    internal bool HasPhotoSidecars {get;private set;}
    public long Bytes {get;private set;}
    public IReadOnlyList<PhotoSource> Photos {get{return photos;}}
    internal static bool Media(string name) {
      var dot=name.LastIndexOf('.');
      return dot>0&&dot+1<name.Length&&Supported.Contains(name.Substring(dot+1));
    }
    internal static string CleanName(string name) {
      if(string.IsNullOrWhiteSpace(name)||name.Length>255||name=="."||name==".."||
        name.IndexOfAny(new[]{'/','\\',':','\0'})>=0||name.Any(char.IsControl))return null;
      return name.Normalize(NormalizationForm.FormC);
    }

    Takeout(CancellationToken token,Action<int> count,bool requirePhotos){cancel=token;progress=count;requirePhotosRoot=requirePhotos;}
    public static Takeout Scan(IEnumerable<string> sources,CancellationToken token,Action<int> count=null,bool requirePhotos=false) {
      var index=new Takeout(token,count,requirePhotos);
      try {
        foreach(var path in sources) {
          token.ThrowIfCancellationRequested();
          var full=Path.GetFullPath(path);
          if(Directory.Exists(full))index.DirectorySource(full);
          else if(full.EndsWith(".zip",StringComparison.OrdinalIgnoreCase))index.Archive(full);
          else throw new IOException("Elige una carpeta de Takeout o sus archivos ZIP.");
        }
        index.Link();
        return index;
      } catch {index.Dispose();throw;}
    }

    // A browser download from photos.google.com may be a single original
    // or a ZIP of the selection. Never enumerate the rest of Downloads.
    internal static string SelectionFilter {get{
      return "Fotos, vídeos y archivos ZIP|*.zip;"+string.Join(";",Supported.OrderBy(ext=>ext,StringComparer.Ordinal).Select(ext=>"*."+ext));
    }}
    internal static Takeout Selection(IEnumerable<string> paths,CancellationToken token,Action<int> count=null) {
      var index=new Takeout(token,count,false);
      try {
        var singles=new List<PhotoSource>();
        foreach(var input in paths) {
          token.ThrowIfCancellationRequested();
          var path=Path.GetFullPath(input);
          var info=new FileInfo(path);
          if(!info.Exists||LinkAt(path))throw new IOException("Elige archivos descargados en este PC.");
          if(path.EndsWith(".zip",StringComparison.OrdinalIgnoreCase)){index.Archive(path);continue;}
          var name=CleanName(info.Name);
          if(name==null||!Media(name)||info.Length<=0)throw new IOException("Elige fotos, vídeos o un archivo ZIP.");
          if(!index.visited.Add(path))continue;
          if(++index.entries>MaxEntries)throw new IOException("Elige los archivos en varios grupos.");
          var length=info.Length;
          var modified=info.LastWriteTimeUtc;
          index.Bytes=checked(index.Bytes+length);
          singles.Add(new PhotoSource{Name=name,Length=length,FileTime=modified,Open=()=>{
            var file=new FileInfo(path);
            if(!file.Exists||LinkAt(path)||file.Length!=length||file.LastWriteTimeUtc!=modified)
              throw new IOException("El archivo ha cambiado. Vuelve a elegirlo.");
            return new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan);
          }});
        }
        // Keep a ZIP's sidecars away from unrelated loose files with the same name.
        index.Link();
        index.photos.AddRange(singles);
        return index;
      } catch {index.Dispose();throw;}
    }

    // The caller retains each private, delete-on-close handle until the
    // upload finishes. Never reopen a path supplied by a cloud response.
    internal static Takeout FromDrive(IEnumerable<Stream> archives,CancellationToken token,Action<int> count=null) {
      var index=new Takeout(token,count,true);
      try {
        foreach(var input in archives) {
          token.ThrowIfCancellationRequested();
          input.Position=0;
          index.Archive(input,true);
        }
        index.Link();
        return index;
      } catch {index.Dispose();throw;}
    }

    static bool LinkAt(string path){return (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;}
    void DirectorySource(string path) {
      if(LinkAt(path)){Warnings++;return;}
      var root=new DirectoryInfo(path);
      // The chosen directory may itself be "Takeout", one level above it,
      // or the contents of an export copied to a folder with a different name.
      // Skip Drive, Mail and other products before descending into them.
      if(!PhotoRoots.IsMatch(root.Name)) {
        var nested=Path.Combine(path,"Takeout");
        if(!root.Name.Equals("Takeout",StringComparison.OrdinalIgnoreCase)&&Directory.Exists(nested)) {
          if(LinkAt(nested)){Warnings++;return;}
          path=nested;root=new DirectoryInfo(nested);
        }
        var products=new List<string>();
        foreach(var folder in Directory.EnumerateDirectories(path)) {
          cancel.ThrowIfCancellationRequested();
          if(PhotoRoots.IsMatch(Path.GetFileName(folder)))products.Add(folder);
        }
        if(products.Count>0) {
          foreach(var product in products)DirectoryFiles(path,product,1);
          return;
        }
        if(root.Name.Equals("Takeout",StringComparison.OrdinalIgnoreCase)) {
          foreach(var archive in Directory.EnumerateFiles(path)) {
            cancel.ThrowIfCancellationRequested();
            if(archive.EndsWith(".zip",StringComparison.OrdinalIgnoreCase))Archive(archive);
          }
          return;
        }
      }
      DirectoryFiles(path,path,0);
    }
    void DirectoryFiles(string root,string folder,int depth) {
      cancel.ThrowIfCancellationRequested();
      if(depth>40||LinkAt(folder)){Warnings++;return;}
      foreach(var path in Directory.EnumerateFileSystemEntries(folder)) {
        cancel.ThrowIfCancellationRequested();
        if(LinkAt(path)){Warnings++;continue;}
        if(Directory.Exists(path)){DirectoryFiles(root,path,depth+1);continue;}
        if(depth==0&&path.EndsWith(".zip",StringComparison.OrdinalIgnoreCase)){Archive(path);continue;}
        var info=new FileInfo(path);
        var relative=path.Substring(root.Length).TrimStart('/','\\');
        Add(relative,info.Length,info.LastWriteTimeUtc,()=>{
          if(LinkAt(path))throw new IOException("El archivo ya no está en la ubicación elegida.");
          return new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan);
        });
      }
    }
    void Archive(string path) {
      if(!visited.Add(path))return;
      if(parts.Count>=MaxArchives)throw new IOException("Selecciona como máximo 512 partes de Takeout cada vez.");
      if(LinkAt(path))throw new IOException("El ZIP debe ser un archivo local, sin enlaces.");
      Archive(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read),false);
    }
    void Archive(Stream input,bool leaveOpen) {
      ZipArchive zip;
      try {
        if(parts.Count>=MaxArchives)throw new IOException("La exportación tiene demasiados ZIP. Usa lotes más pequeños.");
        zip=new ZipArchive(input,ZipArchiveMode.Read,leaveOpen);
      } catch {if(!leaveOpen)input.Dispose();throw;}
      parts.Add(zip);
      foreach(var entry in zip.Entries) {
        cancel.ThrowIfCancellationRequested();
        if(entry.Name.Length==0)continue;
        Add(entry.FullName,entry.Length,entry.LastWriteTime,entry.Open,true);
      }
    }
    static void Index(Dictionary<string,PhotoSource> map,string key,PhotoSource file) {
      PhotoSource previous;
      if(map.TryGetValue(key,out previous)&&previous!=file)map[key]=null;
      else map[key]=file;
    }
    static byte[] ReadJson(PhotoSource file) {
      var bytes=new byte[checked((int)file.Length)];
      using(var input=file.Open()) {
        int offset=0;
        while(offset<bytes.Length) {
          var n=input.Read(bytes,offset,bytes.Length-offset);
          if(n<=0)throw new InvalidDataException("El JSON está incompleto.");
          offset+=n;
        }
        if(input.ReadByte()!=-1)throw new InvalidDataException("El JSON cambió durante la importación.");
      }
      return bytes;
    }
    static string Stem(string name) {
      var stem=name.Substring(0,name.Length-5);
      // Both "image.jpg(1).supplemental-metadata" and
      // "image.jpg.supplemental-metadata(1)" occur in multipart exports.
      var duplicate=DuplicateSuffix.Match(stem);
      if(duplicate.Success)stem=stem.Substring(0,duplicate.Index);
      // Long names sometimes lose the end of ".supplemental-metadata".
      int suffix=stem.LastIndexOf(".supp",StringComparison.OrdinalIgnoreCase);
      if(suffix>0&&".supplemental-metadata".StartsWith(stem.Substring(suffix),StringComparison.OrdinalIgnoreCase))
        stem=stem.Substring(0,suffix);
      return Numbered.Replace(stem+duplicate.Value,"$1$3$2");
    }
    void Add(string relative,long length,DateTimeOffset time,Func<Stream> open,bool archivedEntry=false) {
      if(++entries>MaxEntries)throw new IOException("Hay demasiadas entradas. Importa los ZIP en varios lotes.");
      if(entries%250==0)progress?.Invoke(entries);
      var segments=relative.Replace('\\','/').Split('/');
      if(segments.Length>64||segments.Any(x=>CleanName(x)==null)){Warnings++;return;}
      var name=CleanName(segments.Last());
      var json=name.EndsWith(".json",StringComparison.OrdinalIgnoreCase);
      if(!json&&!Media(name))return;
      int product=Array.FindIndex(segments,x=>PhotoRoots.IsMatch(x));
      int takeout=Array.FindIndex(segments,x=>x.Equals("Takeout",StringComparison.OrdinalIgnoreCase));
      // A folder named "Google Photos" inside Drive isn't the Photos product.
      if(takeout>=0&&(product<0||takeout<product)&&product!=takeout+1)return;
      if(requirePhotosRoot&&product!=0&&!(takeout==0&&product==1))return;
      int start=product+1;
      if(start>=segments.Length)return;
      var folder=string.Join("/",segments.Skip(start).Take(segments.Length-start-1)).Normalize(NormalizationForm.FormC);
      if(length<=0||(json&&length>MaxJson)){Warnings++;return;}
      var source=new PhotoSource{Entry=entries,ArchivedEntry=archivedEntry,Name=name,Folder=folder,Length=length,FileTime=time,Open=open};
      if(!json) {
        photos.Add(source);
        Bytes=checked(Bytes+length);
        return;
      }
      TakeoutPhoto data;
      try {data=ImportJson.Read<TakeoutPhoto>(ReadJson(source));}
      catch(Exception ex) when(ex is IOException||ex is System.Runtime.Serialization.SerializationException||ex is FormatException||ex is System.Xml.XmlException) {Warnings++;return;}
      if(data==null){Warnings++;return;}
      if((name.Equals("metadata.json",StringComparison.OrdinalIgnoreCase)||name.Equals("album.json",StringComparison.OrdinalIgnoreCase))&&
          data.photoTakenTime==null&&!string.IsNullOrWhiteSpace(data.title)) {
        TakeoutAlbum current;
        if(!albums.TryGetValue(folder,out current)) {
          albums[folder]=new TakeoutAlbum{Folder=folder,Title=data.title,Description=data.description??""};
        } else if(current!=null&&(current.Title!=data.title||current.Description!=(data.description??""))) {
          albums[folder]=null;
          Warnings++;
        }
        return;
      }
      string stem=Stem(name);
      if(!Media(stem)&&CleanName(data.title)==null)return;
      Index(byStem,folder+"/"+stem,source);
      var title=CleanName(data.title);
      if(Media(stem)||(title!=null&&Media(title)))HasPhotoSidecars=true;
      if(title!=null&&Media(title))Index(byTitle,folder+"/"+title,source);
    }

    // Takeout ZIPs preserve case, so IMG.jpg and img.jpg can be different
    // photos. Use a case-insensitive alias only for one unambiguous original
    // in the exact same album. Exact matches always have priority.
    void AddAliases(Dictionary<string,PhotoSource> metadata,Dictionary<string,string> originals,
                    HashSet<string> variants,HashSet<PhotoSource> uncertain) {
      var aliases=new Dictionary<string,PhotoSource>(StringComparer.Ordinal);
      foreach(var pair in metadata) {
        cancel.ThrowIfCancellationRequested();
        string key;
        if(!originals.TryGetValue(pair.Key,out key))continue;
        if(key==null) {
          if(pair.Value!=null&&!variants.Contains(pair.Key))uncertain.Add(pair.Value);
          continue;
        }
        if(metadata.ContainsKey(key))continue;
        if(string.CompareOrdinal(key,0,pair.Key,0,key.LastIndexOf('/')+1)!=0)continue;
        Index(aliases,key,pair.Value);
      }
      foreach(var alias in aliases)metadata.Add(alias.Key,alias.Value);
    }

    HashSet<string> MatchNames(HashSet<PhotoSource> uncertain) {
      var originals=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
      var variants=new HashSet<string>(StringComparer.Ordinal);
      var repeated=new HashSet<string>(StringComparer.Ordinal);
      if(byStem.Count==0&&byTitle.Count==0)return repeated;
      foreach(var photo in photos) {
        cancel.ThrowIfCancellationRequested();
        var key=photo.Folder+"/"+photo.Name;
        string first;
        if(!originals.TryGetValue(key,out first))originals.Add(key,key);
        else {
          if(first!=null){variants.Add(first);originals[key]=null;}
          if(!variants.Add(key))repeated.Add(key);
        }
      }
      AddAliases(byStem,originals,variants,uncertain);
      AddAliases(byTitle,originals,variants,uncertain);
      return repeated;
    }

    void Link() {
      var uncertain=new HashSet<PhotoSource>();
      var repeated=MatchNames(uncertain);
      // A numbered duplicate can have the original file's unnumbered title.
      // Reserve exact filename matches before considering a title fallback.
      var exact=new HashSet<PhotoSource>();
      foreach(var photo in photos) {
        cancel.ThrowIfCancellationRequested();
        PhotoSource source;
        if(byStem.TryGetValue(photo.Folder+"/"+photo.Name,out source)&&source!=null)exact.Add(source);
      }
      foreach(var photo in photos) {
        cancel.ThrowIfCancellationRequested();
        albums.TryGetValue(photo.Folder,out photo.Album);
        string key=photo.Folder+"/"+photo.Name;
        PhotoSource sidecar;
        bool direct=byStem.TryGetValue(key,out sidecar);
        if(!direct&&!byTitle.TryGetValue(key,out sidecar))continue;
        if(sidecar==null||repeated.Contains(key)||(!direct&&exact.Contains(sidecar))){Warnings++;continue;}
        uncertain.Remove(sidecar);
        Matched++;
        photo.ReadMetadata=()=>{
          var bytes=ReadJson(sidecar);
          return ImportJson.Read<TakeoutPhoto>(bytes).Metadata(bytes);
        };
      }
      Warnings+=uncertain.Count;
      // A library item can also occur in multiple albums. Import a copy with
      // metadata first so the server's duplicate check preserves the best data.
      photos.Sort((a,b)=>(b.ReadMetadata!=null).CompareTo(a.ReadMetadata!=null));
      byStem.Clear();byTitle.Clear();
    }
    public void Dispose(){foreach(var part in parts)part.Dispose();parts.Clear();}
  }
}
