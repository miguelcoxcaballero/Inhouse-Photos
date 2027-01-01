using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace InhousePhotos {
  // Compiled as a separate test program from the same sources as the
  // manager. No server, real account, storage selection or network access.
  public sealed partial class ImportWindow {
    [STAThread] public static int Main() {
      Ui.ReduceMotion=true;
      var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
      app.Dispatcher.BeginInvoke(new Action(async ()=>{
        try {
          await CheckWait();
          await CheckClose(false);
          await CheckClose(true);
          app.Shutdown(0);
        } catch(Exception error) {
          Console.Error.WriteLine(error);
          app.Shutdown(1);
        }
      }));
      return app.Run();
    }

    static async Task CheckWait() {
      var window=new ImportWindow(new Preferences(),true);
      window.Show();
      int checks=0;
      var pending=window.WaitForDates(()=>Task.FromResult(++checks==1),default);
      if(pending.IsCompleted)throw new Exception("No chance to wait for the remaining dates");
      var button=window.body.Children.OfType<Button>().Last();
      button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      if(!await pending||checks!=1)throw new Exception("Ignoring a new ZIP on resume");
      window.Close();
      Console.WriteLine("OK recheck after explicit confirmation");
    }

    static async Task CheckClose(bool useButton) {
      var window=new ImportWindow(new Preferences(),true);
      bool closed=false,cleaned=false;
      int requests=0;
      var done=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
      var path=Path.GetTempFileName();
      try {
        window.Closed+=(s,e)=>{closed=true;done.TrySetResult(cleaned&&window.operation==null);};
        window.Show();
        var run=window.RunImport("Test",async token=>{
          window.report=new ImportReport{Imported=210,Albums=3};
          using(var part=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None)) {
            try {await window.FollowDriveParts(3,()=>Task.FromResult(++requests>0),token);}
            finally {cleaned=token.IsCancellationRequested;}
          }
        });
        if(!window.checkingRemainingParts||run.IsCompleted)throw new Exception("Did not enter observation");
        if(useButton) {
          var button=window.body.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().Last();
          if(!button.IsCancel)throw new Exception("Missing close action");
          button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        } else window.Close();
        if(await Task.WhenAny(done.Task,Task.Delay(5000))!=done.Task||!await done.Task||!closed)
          throw new Exception("The first close must release the optional watch and the window");
        await run;
        if(requests!=0||window.checkingRemainingParts)throw new Exception("Polling survived close");
        using(var verify=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None)) {}
        Console.WriteLine(useButton?"OK close using the button":"OK close using the title bar");
      } finally {File.Delete(path);}
    }
  }
}
