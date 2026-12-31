using InhousePhotos;

static partial class Tests {
  static async Task AlbumChecks(Takeout index,string root) {
    foreach(var fault in new[]{"before","created","renamed","add","share","foreign","ambiguous","cancel","full","unavailable"}) {
      var folder=Directory.CreateDirectory(Path.Combine(root,"album-"+fault)).FullName;
      using var cancel=new CancellationTokenSource();
      var api=new LibraryApi{Fault=fault,Cancel=cancel};
      using var client=new ImmichImports(Library,"test-session","local",folder,()=>long.MaxValue,api);
      await client.VerifyAccount(default);
      var report=new ImportReport();
      if(fault=="unavailable"||fault=="full") {
        await Expect<StopImport>(()=>client.FromTakeout(index,report,null,default),"abort persistent or capacity errors");
        Check(api.Attempts==(fault=="full"?1:3)&&api.Created==0&&api.Added==0,"bounded attempts and no repeat on low storage");
        continue;
      }
      if(fault=="cancel") {
        await Expect<OperationCanceledException>(()=>client.FromTakeout(index,report,null,cancel.Token),"cancel after album creation");
        Check(api.Created==1&&api.Added==0&&Directory.EnumerateFiles(folder,"*.creating").Count()==1,"pending operation persists on cancel");
        api.Fault=null;
        report=new ImportReport();
      }
      await client.FromTakeout(index,report,null,default);
      if(fault=="foreign"||fault=="ambiguous"||fault=="share") {
        Check(report.Failures==1&&report.Albums==0&&api.Added==(fault=="share"?1:0),"stop on identity or privacy change: "+fault);
      } else {
        Check(report.Albums==1&&report.Failures==0&&api.Created==1&&api.Added==(fault=="add"?2:1),"recover exactly once: "+fault);
        Check(Directory.EnumerateFiles(folder).Count()==1&&File.ReadAllText(Directory.EnumerateFiles(folder,"*.album").Single())==AlbumId,
          "completed records are backward compatible: "+fault);
      }
    }
  }
}
