using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace InhousePhotos {
  internal sealed class PhotoSource {
    internal string Name,Folder;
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
    static readonly Regex Supplement=new Regex(@"\.supplemental-metadata$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex PhotoRoots=new Regex(@"^(?:google photos|google fotos|fotos de google|google foto|google foton|google фотографии|google フォト|google 相册|google 相簿|google 포토|zdjęcia google)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    readonly Dictionary<string,PhotoSource> byStem=new Dictionary<string,PhotoSource>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,PhotoSource> byTitle=new Dictionary<string,PhotoSource>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,TakeoutAlbum> albums=new Dictionary<string,TakeoutAlbum>(StringComparer.OrdinalIgnoreCase);
    readonly List<ZipArchive> parts=new List<ZipArchive>();
    readonly HashSet<string> visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly CancellationToken cancel;
    readonly Action<int> progress;
    readonly List<PhotoSource> photos=new List<PhotoSource>();
    int entries;
    public int Warnings {get;private set;}
    public int Matched {get;private set;}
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

    Takeout(CancellationToken token,Action<int> count){cancel=token;progress=count;}
    public static Takeout Scan(IEnumerable<string> sources,CancellationToken token,Action<int> count=null) {
      var index=new Takeout(token,count);
      try {
        foreach(var path in sources) {
          token.ThrowIfCancellationRequested();
          var full=Path.GetFullPath(path);
          if(Directory.Exists(full))index.DirectoryFiles(full,full,0);
          else if(full.EndsWith(".zip",StringComparison.OrdinalIgnoreCase))index.Archive(full);
          else throw new IOException("Elige una carpeta de Takeout o sus archivos ZIP.");
        }
        index.Link();
        return index;
      } catch {index.Dispose();throw;}
    }

    static bool LinkAt(string path){return (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;}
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
      var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
      ZipArchive zip;
      try {zip=new ZipArchive(input,ZipArchiveMode.Read,false);}
      catch {input.Dispose();throw;}
      parts.Add(zip);
      foreach(var entry in zip.Entries) {
        cancel.ThrowIfCancellationRequested();
        if(entry.Name.Length==0)continue;
        Add(entry.FullName,entry.Length,entry.LastWriteTime,entry.Open);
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
      var stem=Supplement.Replace(name.Substring(0,name.Length-5),"");
      // Long names sometimes lose the end of ".supplemental-metadata".
      int suffix=stem.LastIndexOf(".supp",StringComparison.OrdinalIgnoreCase);
      if(suffix>0&&".supplemental-metadata".StartsWith(stem.Substring(suffix),StringComparison.OrdinalIgnoreCase))
        stem=stem.Substring(0,suffix);
      return Numbered.Replace(stem,"$1$3$2");
    }
    void Add(string relative,long length,DateTimeOffset time,Func<Stream> open) {
      if(++entries>MaxEntries)throw new IOException("Hay demasiadas entradas. Importa los ZIP en varios lotes.");
      if(entries%250==0)progress?.Invoke(entries);
      var segments=relative.Replace('\\','/').Split('/');
      if(segments.Length>64||segments.Any(x=>CleanName(x)==null)){Warnings++;return;}
      var name=CleanName(segments.Last());
      var json=name.EndsWith(".json",StringComparison.OrdinalIgnoreCase);
      if(!json&&!Media(name))return;
      int start=Array.FindIndex(segments,x=>PhotoRoots.IsMatch(x))+1;
      // A combined Google export may include Drive, Mail, etc. Do not import
      // those products when the export has an explicit Takeout root.
      if(start==0&&segments.Length>=3&&segments[0].Equals("Takeout",StringComparison.OrdinalIgnoreCase))return;
      if(start>=segments.Length)return;
      var folder=string.Join("/",segments.Skip(start).Take(segments.Length-start-1)).Normalize(NormalizationForm.FormC);
      if(length<=0||(json&&length>MaxJson)){Warnings++;return;}
      var source=new PhotoSource{Name=name,Folder=folder,Length=length,FileTime=time,Open=open};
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
        albums[folder]=new TakeoutAlbum{Folder=folder,Title=data.title,Description=data.description??""};
        return;
      }
      string stem=Stem(name);
      if(!Media(stem)&&CleanName(data.title)==null)return;
      Index(byStem,folder+"/"+stem,source);
      var title=CleanName(data.title);
      if(title!=null&&Media(title))Index(byTitle,folder+"/"+title,source);
    }

    void Link() {
      foreach(var photo in photos) {
        cancel.ThrowIfCancellationRequested();
        albums.TryGetValue(photo.Folder,out photo.Album);
        string key=photo.Folder+"/"+photo.Name;
        PhotoSource sidecar;
        bool found=byStem.TryGetValue(key,out sidecar)||byTitle.TryGetValue(key,out sidecar);
        if(found&&sidecar==null){Warnings++;continue;} // Ambiguous. Never guess.
        if(!found)continue;
        Matched++;
        photo.ReadMetadata=()=>{
          var bytes=ReadJson(sidecar);
          return ImportJson.Read<TakeoutPhoto>(bytes).Metadata(bytes);
        };
      }
      // A library item can also occur in multiple albums. Import a copy with
      // metadata first so the server's duplicate check preserves the best data.
      photos.Sort((a,b)=>(b.ReadMetadata!=null).CompareTo(a.ReadMetadata!=null));
      byStem.Clear();byTitle.Clear();
    }
    public void Dispose(){foreach(var part in parts)part.Dispose();parts.Clear();}
  }
}
