using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace InhousePhotos {
  // A separate entry point built with the manager's actual WPF sources.
  // Never open a browser, a user's Downloads folder or a hosted library.
  public sealed partial class ImportWindow {
    [STAThread] public static int Main() {
      Ui.ReduceMotion=true;
      var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
      app.Dispatcher.BeginInvoke(new Action(async ()=>{
        try {
          await CheckNavigation();
          await CheckRevisedOffer();
          await CheckPickAndCancel();
          app.Shutdown(0);
        } catch(Exception e) {
          Console.Error.WriteLine(e);
          app.Shutdown(1);
        }
      }));
      return app.Run();
    }

    static void Require(bool ok,string detail) {
      if(!ok)throw new InvalidOperationException(detail);
    }

    Button Find(string caption) {
      return body.Children.OfType<Button>()
        .Concat(body.Children.OfType<Panel>().SelectMany(row=>row.Children.OfType<Button>()))
        .FirstOrDefault(button=>AutomationProperties.GetName(button)==caption);
    }

    void Press(string caption) {
      UpdateLayout();
      var b=Find(caption);
      Require(b!=null && b.IsEnabled && b.Visibility==Visibility.Visible && b.Focusable && b.IsTabStop,"Unavailable control "+caption);
      if(IsVisible)Require(b.IsVisible && b.ActualWidth>0 && b.ActualHeight>0,"Missing keyboard target "+caption);
      b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    static async Task CheckNavigation() {
      // Preview deliberately disables background operations. Start at Sources
      // on a dispatcher, without running the unrelated Loaded/server handshake.
      var window=new ImportWindow(new Preferences());
      window.Sources();
      window.Press("Toda la biblioteca");
      window.Press("Conectar con Google");
      for(int i=0;i<100 && window.Find("Usar el navegador")==null;i++)await Task.Delay(100);
      Require(window.Find("Usar el navegador")!=null,"Browser needs to be available without any client setup");
      window.Press("Volver");
      Require(window.Find("Usar archivos ZIP")!=null,"Cannot return to local archives");
      window.Press("Volver");
      Require(window.Find("Toda la biblioteca")!=null,"Cannot return to sources");
      window.Close();
      Console.WriteLine("OK Google connection offers the browser without Drive or OAuth setup and returns to local ZIPs");
    }

    static void Part(string filename,string entry,string contents) {
      using(var zip=ZipFile.Open(filename,ZipArchiveMode.Create))
      using(var w=new StreamWriter(zip.CreateEntry("Takeout/Google Fotos/Invierno/"+entry).Open(),new UTF8Encoding(false)))
        w.Write(contents);
    }

    static async Task WaitForCount(ImportWindow window,Task<string[]> flow,int count) {
      var label="Importar "+ZipCount(count);
      for(int i=0;i<240;i++) {
        if(flow.IsCompleted){await flow;throw new Exception("Import without confirmation");}
        var b=window.Find(label);
        if(b!=null && b.IsVisible && b.IsEnabled) {
          Require(window.status.Text.Contains("total de ZIP"),"Missing count reminder");
          Require(!window.meter.IsVisible,"Indeterminate progress hid the confirmation");
          return;
        }
        await Task.Delay(100);
      }
      throw new TimeoutException(label);
    }

    static async Task CheckRevisedOffer() {
      var stage=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"photos-test-"+Guid.NewGuid().ToString("N")));
      var window=new ImportWindow(new Preferences(),true);
      try {
        window.Show();
        var now=DateTime.UtcNow;
        string Prefix(DateTime stamp)=>Path.Combine(stage.FullName,"takeout-"+stamp.ToString("yyyyMMdd'T'HHmmss'Z'",CultureInfo.InvariantCulture)+"-1-");
        var old=Prefix(now.AddMinutes(-1))+"001.zip";
        var first=Prefix(now)+"001.zip";
        var second=Prefix(now)+"002.zip";
        Part(old,"previa.jpg","must not be imported");
        var watch=MountedTakeout.Browser(stage.FullName,now,default);
        var flow=window.WaitForBrowser(watch,now.AddMinutes(2),default);
        Part(first+".crdownload","Nieve.jpg","first media");
        await Task.Delay(7100);
        Require(!flow.IsCompleted && window.Find("Importar").Visibility==Visibility.Collapsed,
          "Used an existing export or partial download");
        File.Move(first+".crdownload",first);
        await WaitForCount(window,flow,1);
        Console.WriteLine("OK previous export and incomplete browser download were not offered");
        // Finish the second part between rendering the original offer and
        // accepting it, without yielding this UI thread to the poller.
        Part(second,"Nieve.jpg.supplemental-metadata.json",
          "{\"title\":\"Nieve.jpg\",\"photoTakenTime\":{\"timestamp\":\"1641234567\"}}");
        window.Press("Importar 1 ZIP");
        await WaitForCount(window,flow,2);
        Require(!flow.IsCompleted,"A late part was imported implicitly");
        Console.WriteLine("OK a second arrival invalidated the first approval and updated the WPF count from 1 to 2");
        window.Press("Importar 2 ZIP");
        Require(await Task.WhenAny(flow,Task.Delay(5000))==flow,"Lost confirmation");
        var accepted=await flow;
        Require(accepted.SequenceEqual(new[]{first,second}),"Wrong selection");
        using(var selection=Takeout.Scan(accepted,default,null,true))
          Require(selection.Photos.Count==1 && selection.Matched==1,"Lost cross-part sidecar");
        foreach(var file in new[]{old,first,second})using(File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None)) {}
        Console.WriteLine("OK explicit confirmation matched the photo to its JSON in the other ZIP and released all files");
      } finally {window.Close();stage.Delete(true);}
    }

    static async Task CheckPickAndCancel() {
      var stage=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"photos-test-"+Guid.NewGuid().ToString("N")));
      var window=new ImportWindow(new Preferences(),true);
      try {
        window.Show();
        var watch=MountedTakeout.Browser(stage.FullName,DateTime.UtcNow,default);
        var flow=window.WaitForBrowser(watch,DateTime.UtcNow.AddMinutes(1),default);
        await Task.Delay(250);
        window.Press("Elegir ZIP");
        Require(await Task.WhenAny(flow,Task.Delay(4000))==flow && await flow==null,"Manual choice did not interrupt the wait");
        using(var stop=new CancellationTokenSource()) {
          var waiting=window.WaitForBrowser(watch,DateTime.UtcNow.AddMinutes(1),stop.Token);
          await Task.Delay(250);
          stop.Cancel();
          Require(await Task.WhenAny(waiting,Task.Delay(4000))==waiting,"Cancellation did not interrupt polling");
          try {await waiting;throw new Exception("Treated a cancellation as an import");}
          catch(OperationCanceledException) {}
        }
        Console.WriteLine("OK choose ZIP and cancel stopped the Windows wait without importing");
      } finally {window.Close();stage.Delete(true);}
    }
  }
}
