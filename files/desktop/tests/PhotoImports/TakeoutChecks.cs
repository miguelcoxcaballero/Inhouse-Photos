using InhousePhotos;

static partial class Tests {
static void DistinguishOriginals(string root) {
    var originals=Path.Combine(root,"originals.zip");
    var sidecars=Path.Combine(root,"sidecars.zip");
    const string p="Takeout/Google Fotos/Verano/";
    const string q="Takeout/Google Fotos/verano/";
    Part(originals,(p+"IMG.jpg","first"),(p+"img.jpg","second"),(p+"Solo.jpg","third"),(p+"solo.jpg","fourth"),
         (p+"Barca.JPG","fifth"),(q+"Paisaje.jpg","sixth"),(p+"Paisaje.jpg","seventh"),(p+"viento.png","eighth"));
    Part(sidecars,
         (p+"IMG.jpg.supplemental-metadata.json","{\"title\":\"IMG.jpg\",\"photoTakenTime\":{\"timestamp\":\"1000000000\"}}"),
         (p+"img.jpg.json","{\"title\":\"img.jpg\",\"photoTakenTime\":{\"timestamp\":\"1100000000\"}}"),
         (p+"solo.jpg.json","{\"title\":\"solo.jpg\",\"geoData\":{\"latitude\":42,\"longitude\":-5}}"),
         (p+"Barca.jpg.json","{\"title\":\"Barca.jpg\",\"description\":\"barca\"}"),
         (p+"Paisaje.jpg.json","{\"title\":\"Paisaje.jpg\",\"description\":\"montaña\"}"),
         (q+"Paisaje.jpg.json","{\"title\":\"Paisaje.jpg\",\"description\":\"río\"}"),
         (p+"metadata.json","{\"title\":\"Vacaciones\"}"),(q+"metadata.json","{\"title\":\"Río\"}"),
         (p+"shortened.supplemental-metadata.json","{\"title\":\"VIENTO.PNG\",\"description\":\"viento\"}"));
    foreach(var parts in new[]{new[]{originals,sidecars},new[]{sidecars,originals}}) {
      using var photos=Takeout.Scan(parts,default,null,true);
      PhotoSource Find(string name,string folder="Verano")=>photos.Photos.Single(x=>x.Folder==folder&&x.Name==name);
      Check(Find("Solo.jpg").Metadata().Position==null,"never assign GPS to a different photo with the same spelling");
      Check(Find("solo.jpg").Metadata().Position?.latitude==42,"exact lower-case GPS stays on its original");
      Check(Find("IMG.jpg").Metadata().Taken?.ToUnixTimeSeconds()==1000000000,"first photo keeps its own capture date");
      Check(Find("img.jpg").Metadata().Taken?.ToUnixTimeSeconds()==1100000000,"second photo keeps its own capture date");
      Check(Find("Barca.JPG").Metadata().Description=="barca","a single differing extension still matches");
      Check(Find("viento.png").Metadata().Description=="viento","a unique title still repairs a shortened JSON name");
      Check(Find("Paisaje.jpg").Album?.Title=="Vacaciones"&&Find("Paisaje.jpg").Metadata().Description=="montaña","keep the first album separate");
      Check(Find("Paisaje.jpg","verano").Album?.Title=="Río"&&Find("Paisaje.jpg","verano").Metadata().Description=="río","keep the second album separate");
      Check(photos.Matched==7&&photos.Photos.Count==8,"seven metadata records for eight different photos");
    }
  }

static void AmbiguousOriginals(string root) {
    var a=Path.Combine(root,"originals-ambiguous-1.zip");
    var b=Path.Combine(root,"originals-ambiguous-2.zip");
    const string p="Takeout/Google Photos/Fotos/";
    const string q="Takeout/Google Photos/fotos/";
    Part(a,(p+"same.jpg","first"),(p+"Same.jpg","other case"),(p+"Café.png","NFC"),
         (p+"espejo.mov","movie"),(p+"VIAJE.heic","one"),(p+"viaje.heic","two"),
         (p+"playa.JPG","extension"),(p+"cerrado.mp4","private"),(p+"metadata.json","{\"title\":\"A\"}"));
    Part(b,(p+"same.jpg","different bytes"),(p+"same.jpg.json","{\"title\":\"same.jpg\",\"description\":\"ambiguous\"}"),
         (p+"Same.jpg.json","{\"title\":\"Same.jpg\",\"description\":\"unique\"}"),(p+"Cafe\u0301.png","NFD"),
         (p+"Café.png.json","{\"title\":\"Café.png\",\"description\":\"ambiguous\"}"),
         (p+"Espejo.mov.json","{\"title\":\"Espejo.mov\",\"description\":\"conflict 1\"}"),
         (p+"ESPEJO.MOV.json","{\"title\":\"ESPEJO.MOV\",\"description\":\"conflict 2\"}"),
         (p+"Viaje.heic.json","{\"title\":\"Viaje.heic\",\"description\":\"ambiguous\"}"),
         (p+"playa.JPG.json","{\"title\":\"playa.JPG\",\"description\":\"exact\"}"),
         (p+"playa.jpg.json","{\"title\":\"playa.jpg\",\"description\":\"other\"}"),
         (q+"cerrado.mp4.json","{\"title\":\"cerrado.mp4\",\"description\":\"wrong album\"}"),
         (p+"album.json","{\"title\":\"B\"}"));
    foreach(var parts in new[]{new[]{a,b},new[]{b,a}}) {
      using var photos=Takeout.Scan(parts,default,null,true);
      Check(photos.Photos.Count==10&&photos.Matched==2,"no guesses on collisions or repeated paths");
      Check(photos.Photos.Where(x=>x.ReadMetadata!=null).All(x=>x.Name=="Same.jpg"||x.Name=="playa.JPG"),"only the two exact names receive metadata");
      Check(photos.Photos.Single(x=>x.Name=="Same.jpg").Metadata().Description=="unique","a unique variant is unaffected by repeated siblings");
      Check(photos.Photos.Single(x=>x.Name=="playa.JPG").Metadata().Description=="exact","an exact match wins over a case alias");
      Check(photos.Photos.All(x=>x.Album==null),"conflicting album names do not depend on archive order");
      Check(photos.Warnings>=6,"ambiguous records are reported");
    }
    var unknown=Path.Combine(root,"ambiguous-title.zip");
    Part(unknown,(p+"Granada.jpg","one"),(p+"granada.jpg","two"),
         (p+"GRANADA.JPG.json","{\"title\":\"GRANADA.JPG\",\"description\":\"ambiguous\"}"));
    using var check=Takeout.Scan(new[]{unknown},default,null,true);
    Check(check.Matched==0&&check.Warnings==1,"report ambiguous metadata once instead of applying it to both photos");
  }

  static async Task TakeoutChecks(string root) {
    DistinguishOriginals(root);
    AmbiguousOriginals(root);
    const string photos="Takeout/Google Fotos/Familia/";
    var folder=Directory.CreateDirectory(Path.Combine(root,"Descargas")).FullName;
    string Item(string name)=>Path.Combine(folder,name);
    string[] Find()=>TakeoutDownloads.Latest(folder,default);
    Task Fail(string purpose)=>Expect<IOException>(()=>Task.FromResult(Find()),purpose);
    await Fail("empty downloads");
    File.WriteAllText(Item("factura.jpg"),"unrelated");
    File.WriteAllText(Item("otro.zip"),"not an archive");
    File.WriteAllText(Item("takeout-20261347T305577Z-001.zip"),"invalid");
    File.WriteAllText(Item("takeout-20251231T011245Z-1-001.zip"),"older");
    var first=Item("takeout-20260318T010101Z-1-001.zip");
    var second=Item("takeout-20260318T010101Z-1-002.zip");
    Part(second,(photos+"playa.jpg.supplemental-metadata(1).json",Json),
         ("Takeout/Drive/Google Photos/privada.jpg","another product"),
         ("Takeout/Mail/foto.jpg","mail"),("documento.png","loose root"));
    await Fail("first part missing");
    Part(first,(photos+"playa(1).jpg","original"),(photos+"metadata.json","{\"title\":\"Familia\"}"));
    Check(Find().SequenceEqual(new[]{first,second}),"latest complete batch in part order");
    using(var export=Takeout.Scan(Find(),default,requirePhotos:true)) {
      Check(export.Photos.Count==1&&export.Matched==1,"only Photos from automatically selected archives");
      var photo=export.Photos.Single();
      Check(photo.Metadata().Taken?.ToUnixTimeSeconds()==1582934400&&photo.Album.Title=="Familia",
            "number after the supplemental suffix and metadata across parts");
    }
    File.WriteAllText(Item("takeout-20260318T010101Z-1-004.zip"),"partial set");
    await Fail("non-contiguous parts");
    File.WriteAllText(Item("takeout-20260318T010101Z-1-003.zip"),"also present");
    File.WriteAllText(Item("takeout-20260318T010101Z-1-005.zip.crdownload"),"download in progress");
    await Fail("active Chrome download");
    File.WriteAllText(Item("takeout-20260418T010101Z-001.zip"),"");
    await Fail("empty file");
    File.WriteAllText(Item("takeout-20260418T010101Z-001.zip"),"one");
    Check(Find().Length==1,"standard filename without group");
    File.WriteAllText(Item("takeout-20260418T010101Z-2-002.zip"),"another set");
    await Fail("never mix sets with equal dates");
    await Expect<OperationCanceledException>(()=>Task.FromResult(TakeoutDownloads.Latest(folder,new CancellationToken(true))),
                                             "cancel latest export lookup");
    var parent=Directory.CreateDirectory(Path.Combine(root,"extraído")).FullName;
    var top=Directory.CreateDirectory(Path.Combine(parent,"Takeout")).FullName;
    var product=Directory.CreateDirectory(Path.Combine(top,"Google Fotos")).FullName;
    var other=Directory.CreateDirectory(Path.Combine(top,"Drive","Google Fotos")).FullName;
    File.WriteAllText(Path.Combine(other,"privada.jpg"),"drive");
    File.WriteAllText(Path.Combine(parent,"privada.jpg"),"unrelated");
    File.WriteAllText(Path.Combine(product,"playa(2).jpg"),"photo");
    File.WriteAllText(Path.Combine(product,"playa.jpg.supplemental-meta(2).json"),Json);
    foreach(var selected in new[]{parent,top,product}) {
      using var export=Takeout.Scan(new[]{selected},default);
      Check(export.Photos.Count==1&&export.Matched==1&&export.Photos[0].Name=="playa(2).jpg",
            "unpacked mixed export respects the product boundary");
    }
    var driveOnly=Directory.CreateDirectory(Path.Combine(root,"missing","Takeout","Drive")).FullName;
    File.WriteAllText(Path.Combine(driveOnly,"privada.jpg"),"drive");
    using var empty=Takeout.Scan(new[]{Directory.GetParent(driveOnly)!.FullName},default);
    Check(empty.Photos.Count==0,"mixed export without the Photos product");
    File.WriteAllText(Path.Combine(product,"playa.jpg"),"original");
    using var numbered=Takeout.Scan(new[]{product},default);
    Check(numbered.Photos.Count==2&&numbered.Matched==1&&numbered.Photos.Single(x=>x.Name=="playa.jpg").Metadata().Taken==null,
          "a duplicate's unnumbered title cannot change the original's date");

    var file=Item("Viaje de Ana.jpg");
    File.WriteAllText(file,"download");
    var archive=Item("Photos-001.zip");
    Part(archive,("Viaje de Ana.jpg","archived"),("Viaje de Ana.jpg.supplemental-metadata.json",Json),
                 ("Verano.mp4","video"),("Takeout/Drive/otro.jpg","unrelated"));
    using(var selection=Takeout.Selection(new[]{file,archive,file,archive},default)) {
      Check(selection.Photos.Count==3&&selection.Matched==1&&selection.Bytes==21,
        "explicit individual photo plus a ZIP of selected photos and videos, without unselected downloads");
      Check(selection.Photos.Count(x=>x.Name=="Viaje de Ana.jpg"&&x.Metadata().Taken!=null)==1,
        "ZIP sidecar cannot change a separate file with the same name");
      var local=selection.Photos.Single(x=>x.Name=="Viaje de Ana.jpg"&&x.Metadata().Taken==null);
      using(var stream=new StreamReader(local.Open()))Check(stream.ReadToEnd()=="download","open exactly the chosen file");
      File.WriteAllText(file,"changed after confirmation");
      await Expect<IOException>(()=>Task.FromResult(local.Open()),"decline changed download");
    }
    Check(Takeout.SelectionFilter.Contains("*.zip")&&Takeout.SelectionFilter.Contains("*.mp4")&&
      Takeout.SelectionFilter.Contains("*.heic")&&!Takeout.SelectionFilter.Contains("*.*"),"file picker only offers supported downloads");
    var invalid=Item("documento.txt"); File.WriteAllText(invalid,"unrelated");
    foreach(var name in new[]{folder,invalid,Item("missing.jpg")})
      await Expect<IOException>(()=>Task.FromResult(Takeout.Selection(new[]{name},default)),"no folder, unrelated file or missing selection");
    await Expect<OperationCanceledException>(()=>Task.FromResult(Takeout.Selection(new[]{file},new CancellationToken(true))),
      "cancel explicit file selection");
    await Expect<IOException>(()=>Task.FromResult(Takeout.Scan(new[]{file},default,requirePhotos:true)),"whole Drive mode refuses loose media");
  }
}
