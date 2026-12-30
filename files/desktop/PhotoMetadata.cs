using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

namespace InhousePhotos {
  internal static class ImportJson {
    public static T Read<T>(byte[] bytes) {
      int offset=bytes.Length>=3&&bytes[0]==0xef&&bytes[1]==0xbb&&bytes[2]==0xbf?3:0;
      using(var source=new MemoryStream(bytes,offset,bytes.Length-offset,false))
        return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(source);
    }
    public static byte[] Write<T>(T value) {
      using(var output=new MemoryStream()) {
        new DataContractJsonSerializer(typeof(T)).WriteObject(output,value);
        return output.ToArray();
      }
    }
  }

  // Google supplies seconds since the Unix epoch as a string, even before 1970.
  public sealed class TakeoutTime {
    public string timestamp {get;set;}
    public DateTimeOffset? Utc() {
      long seconds;
      if(!long.TryParse(timestamp,NumberStyles.Integer,CultureInfo.InvariantCulture,out seconds))return null;
      try {return DateTimeOffset.FromUnixTimeSeconds(seconds);}
      catch(ArgumentOutOfRangeException){return null;}
    }
  }
  public sealed class TakeoutPosition {
    public double? latitude {get;set;}
    public double? longitude {get;set;}
    public double? altitude {get;set;}
    public bool Valid() {
      return latitude.HasValue&&longitude.HasValue&&Math.Abs(latitude.Value)<=90&&Math.Abs(longitude.Value)<=180&&
        (latitude.Value!=0||longitude.Value!=0);
    }
  }
  public sealed class TakeoutPhoto {
    public string title {get;set;}
    public string description {get;set;}
    public TakeoutTime photoTakenTime {get;set;}
    public TakeoutTime creationTime {get;set;}
    public TakeoutTime photoLastModifiedTime {get;set;}
    public TakeoutPosition geoData {get;set;}
    public TakeoutPosition geoDataExif {get;set;}
    public bool? favorited {get;set;}
    public bool? isFavorite {get;set;}
    public bool? archived {get;set;}
    public bool? isArchived {get;set;}
    public string url {get;set;}

    internal PhotoMetadata Metadata(byte[] original) {
      return new PhotoMetadata {
        Taken=photoTakenTime?.Utc(),Created=creationTime?.Utc(),Modified=photoLastModifiedTime?.Utc(),
        Position=geoData?.Valid()==true?geoData:geoDataExif?.Valid()==true?geoDataExif:null,
        Favorite=favorited??isFavorite??false,Archived=archived??isArchived??false,
        Description=description,Title=title,OriginalJson=original
      };
    }
  }
  internal sealed class PhotoMetadata {
    internal DateTimeOffset? Taken,Created,Modified;
    internal TakeoutPosition Position;
    internal string Description,Title;
    internal bool Favorite,Archived;
    internal byte[] OriginalJson;
    const string RDF="http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    const string EXIF="http://ns.adobe.com/exif/1.0/";
    const string DC="http://purl.org/dc/elements/1.1/";
    const string XMP="http://ns.adobe.com/xap/1.0/";
    const string TIFF="http://ns.adobe.com/tiff/1.0/";

    static string Coordinate(double value,string positive,string negative) {
      var degrees=(int)Math.Abs(value);
      var minutes=(Math.Abs(value)-degrees)*60;
      return degrees.ToString(CultureInfo.InvariantCulture)+","+minutes.ToString("0.########",CultureInfo.InvariantCulture)+(value<0?negative:positive);
    }
    static string SafeText(string raw) {
      if(string.IsNullOrEmpty(raw))return "";
      var output=new StringBuilder(raw.Length);
      for(int i=0;i<raw.Length;i++) {
        if(XmlConvert.IsXmlChar(raw[i]))output.Append(raw[i]);
        else if(Char.IsSurrogatePair(raw,i)){output.Append(raw[i]);output.Append(raw[++i]);}
      }
      return output.ToString();
    }
    static void Text(XmlWriter xml,string key,string value) {
      xml.WriteStartElement("dc",key,DC);
      xml.WriteStartElement("rdf","Alt",RDF);
      xml.WriteStartElement("rdf","li",RDF);
      xml.WriteAttributeString("xml","lang","http://www.w3.org/XML/1998/namespace","x-default");
      xml.WriteString(value);
      xml.WriteEndElement();xml.WriteEndElement();xml.WriteEndElement();
    }
    // Embedded data stays in the untouched original. Immich gives XMP dates
    // priority, so export time and file-system time must never become EXIF dates.
    internal byte[] Sidecar() {
      if(!Taken.HasValue&&Position==null&&string.IsNullOrWhiteSpace(Description)&&string.IsNullOrWhiteSpace(Title)&&OriginalJson==null)return null;
      using(var output=new MemoryStream()) {
        using(var xml=XmlWriter.Create(output,new XmlWriterSettings{Encoding=new UTF8Encoding(false),OmitXmlDeclaration=true})) {
          xml.WriteStartElement("x","xmpmeta","adobe:ns:meta/");
          xml.WriteStartElement("rdf","RDF",RDF);
          xml.WriteStartElement("rdf","Description",RDF);xml.WriteAttributeString("rdf","about",RDF,"");
          if(Taken.HasValue) {
            var when=Taken.Value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",CultureInfo.InvariantCulture);
            xml.WriteElementString("exif","DateTimeOriginal",EXIF,when);
            xml.WriteElementString("xmp","CreateDate",XMP,when);
          }
          if(Position?.Valid()==true) {
            xml.WriteElementString("exif","GPSLatitude",EXIF,Coordinate(Position.latitude.Value,"N","S"));
            xml.WriteElementString("exif","GPSLongitude",EXIF,Coordinate(Position.longitude.Value,"E","W"));
            if(Position.altitude.HasValue&&Math.Abs(Position.altitude.Value)<100000) {
              xml.WriteElementString("exif","GPSAltitude",EXIF,Math.Round(Math.Abs(Position.altitude.Value)*1000).ToString(CultureInfo.InvariantCulture)+"/1000");
              xml.WriteElementString("exif","GPSAltitudeRef",EXIF,Position.altitude.Value<0?"1":"0");
            }
          }
          if(!string.IsNullOrWhiteSpace(Description)) {
            var label=SafeText(Description);
            Text(xml,"description",label);
            xml.WriteElementString("tiff","ImageDescription",TIFF,label);
          }
          if(!string.IsNullOrWhiteSpace(Title))Text(xml,"title",SafeText(Title));
          // Keep fields which the current library does not map (e.g. people,
          // provenance) alongside the photo. Never embed Picker access URLs.
          if(OriginalJson!=null)xml.WriteElementString("inhouse","TakeoutJsonBase64","https://inhousesoftware.com/ns/photos/1.0/",Convert.ToBase64String(OriginalJson));
          xml.WriteEndElement();xml.WriteEndElement();xml.WriteEndElement();
        }
        return output.ToArray();
      }
    }
  }
}
