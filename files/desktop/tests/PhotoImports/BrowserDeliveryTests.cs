using InhousePhotos;

static partial class Tests {
  static async Task BrowserDeliveryTests(string root) {
    var downloads=Directory.CreateDirectory(Path.Combine(root,"navegador")).FullName;
    var now=new DateTime(2026,12,31,20,0,0,DateTimeKind.Utc);
    string FileAt(string name)=>Path.Combine(downloads,name);
    string BrowserPart(int n)=>FileAt("takeout-20261231T200105Z-1-"+n.ToString("000")+".zip");
    const string album="Takeout/Google Fotos/Invierno/";
    File.WriteAllText(FileAt("ajena.jpg"),"unrelated");
    File.WriteAllText(FileAt("takeout-20261231T195958Z-2-001.zip.crdownload"),"old");
    var sub=Directory.CreateDirectory(FileAt("otros")).FullName;
    File.WriteAllText(Path.Combine(sub,"takeout-20261231T200108Z-1-001.zip"),"sub");
    var job=MountedTakeout.Browser(downloads,now,default);
    File.Move(FileAt("takeout-20261231T195958Z-2-001.zip.crdownload"),FileAt("takeout-20261231T195958Z-2-001.zip"));
    File.WriteAllText(FileAt("takeout-20261001T120000Z-001.zip"),"late old");
    Check(job.Ready(now.AddMinutes(2),default)==null&&job.Count==0,"ignore old, previously partial, nested and unrelated downloads");
    Part(BrowserPart(2),(album+"playa.jpg.supplemental-metadata.json",Json));
    Check(job.Ready(now.AddSeconds(125),default)==null&&job.Count==1,"browser waits for first ZIP");
    File.Move(BrowserPart(2),Path.Combine(sub,"moved.zip"));
    Check(job.Ready(now.AddSeconds(126),default)==null&&job.Count==0,"a removed download is no longer counted");
    File.Move(Path.Combine(sub,"moved.zip"),BrowserPart(2));
    Part(BrowserPart(1)+".crdownload",(album+"playa.jpg","media"),("Takeout/Drive/privada.jpg","wrong product"));
    Check(job.Ready(now.AddSeconds(130),default)==null,"never read a partial download");
    File.Move(BrowserPart(1)+".crdownload",BrowserPart(1));
    Check(job.Ready(now.AddSeconds(133),default)==null&&job.Ready(now.AddSeconds(138),default)==null,"ZIPs must finish writing");
    var pair=job.Ready(now.AddSeconds(139),default);
    Check(pair.SequenceEqual(new[]{BrowserPart(1),BrowserPart(2)}),"only new ZIPs in part order");
    string pairOffer=job.Offer;
    await Expect<IOException>(()=>Task.FromResult(job.MoreParts(default)),"browser files not accepted without confirmation");
    Part(BrowserPart(3),(album+"estación.jpg","more"));
    Check(job.ConfirmBrowser(pairOffer,now.AddSeconds(141),default)==null,"new arrival invalidates confirmation");
    Check(job.Ready(now.AddSeconds(147),default).Length==3,"show updated part count");
    Check(job.ConfirmBrowser(pairOffer,now.AddSeconds(148),default)==null,"stale button never approves a larger set");
    var approved=job.ConfirmBrowser(job.Offer,now.AddSeconds(149),default);
    Check(approved.Length==3&&!job.MoreParts(default),"approve only the displayed inventory");
    using(var index=Takeout.Scan(approved,default,requirePhotos:true)) {
      Check(index.Photos.Count==2&&index.Matched==1&&index.Photos.First().Name=="playa.jpg"&&
        index.Photos.First().Metadata().Taken.Value.ToUnixTimeSeconds()==1582934400,
        "browser ZIPs link cross-part metadata with strict product boundaries");
      Part(BrowserPart(4),(album+"estación.jpg.json",Json));
      Check(job.MoreParts(default),"notice arrivals even during upload");
    }
    Check(job.Ready(now.AddSeconds(150),default)==null&&job.Ready(now.AddSeconds(157),default).Length==4,
      "wait once more for additional downloads");
    var last=job.ConfirmBrowser(job.Offer,now.AddSeconds(158),default);
    using(var index=Takeout.Scan(last,default,requirePhotos:true))
      Check(index.Matched==2&&index.Photos.Count==2,"previously missing metadata now available");
    File.AppendAllText(BrowserPart(2),"changed");
    await Expect<IOException>(()=>Task.FromResult(job.MoreParts(default)),"reject a modified accepted ZIP");
    var cancel=new CancellationToken(true);
    await Expect<OperationCanceledException>(()=>Task.FromResult(job.Ready(now,cancel)),"cancel download detection");
    await Expect<OperationCanceledException>(()=>Task.FromResult(MountedTakeout.Browser(downloads,now,cancel)),"cancel baseline");
    var mixed=MountedTakeout.Browser(downloads,now,default);
    File.WriteAllText(FileAt("takeout-20261231T200202Z-001.zip"),"one");
    File.WriteAllText(FileAt("takeout-20261231T200203Z-001.zip"),"two");
    await Expect<IOException>(()=>Task.FromResult(mixed.Ready(now.AddMinutes(3),default)),"two new exports require manual selection");
    var extra=MountedTakeout.Browser(downloads,now,default);
    await Expect<IOException>(()=>Task.FromResult(MountedTakeout.Browser(FileAt("missing"),now,default)),"no unselected fallback");
    File.WriteAllText(FileAt("takeout-20271231T200205Z-001.zip"),"wrong clock");
    await Expect<IOException>(()=>Task.FromResult(extra.Ready(now.AddMinutes(3),default)),"ignore invalid future export");
  }
}
