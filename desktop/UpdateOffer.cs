using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace InhousePhotos {
  // A dismissal applies only to this version and only to automatic offers.
  // The existing transaction, checksum and recovery code owns the installation.
  internal sealed class PostponedUpdate {
    public string Version {get;set;}
    public long UntilUtc {get;set;}
    static string Location {get{return Path.Combine(Backend.SettingsDir,"update-reminder.json");}}
    internal bool Suppresses(string version,DateTime now) {
      return Version==version&&UntilUtc>now.Ticks&&UntilUtc<=now.AddDays(14).Ticks;
    }
    public static bool Read(string version) {
      try {
        Backend.RejectLinks(Backend.SettingsDir);
        var info=new FileInfo(Location);
        if(!info.Exists||info.Length>1024||(info.Attributes&FileAttributes.ReparsePoint)!=0)return false;
        var record=Backend.Json.Deserialize<PostponedUpdate>(File.ReadAllText(Location));
        return record!=null&&record.Suppresses(version,DateTime.UtcNow);
      } catch {return false;}
    }
    public static void Save(string version) {
      Backend.PrivateDirectory(Backend.SettingsDir);
      var path=Location;
      if(File.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException();
      var temporary=path+"."+Guid.NewGuid().ToString("N")+".new";
      var reminder=new PostponedUpdate{Version=version,UntilUtc=DateTime.UtcNow.AddDays(14).Ticks};
      try {
        using(var output=new StreamWriter(new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)))
          output.Write(Backend.Json.Serialize(reminder));
        if(File.Exists(path))File.Replace(temporary,path,null);else File.Move(temporary,path);
      } finally {if(File.Exists(temporary))File.Delete(temporary);}
    }
  }

  public sealed partial class ServerWindow {
    bool offeringUpdate;
    string balloonVersion,deferredVersion;
    DateTime deferredUntil;

    internal static StackPanel OfferBody(string version,string notes,Action<bool> respond) {
      var body=new StackPanel{Margin=new Thickness(28)};
      body.Children.Add(Ui.Icon("refresh",34,Ui.Accent));
      var title=Ui.Title("Hay una actualización disponible");
      title.Margin=new Thickness(0,18,0,4);body.Children.Add(title);
      body.Children.Add(Ui.Caption("Inhouse Photos para Windows · "+version));
      var detail=Ui.Body(notes);detail.Margin=new Thickness(0,18,0,12);body.Children.Add(detail);
      body.Children.Add(Ui.Secondary("El gestor comprobará la descarga y se reiniciará. Tu biblioteca y tus ajustes se conservarán."));
      var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,22,0,0)};
      var later=Ui.Button("Más tarde");later.Margin=new Thickness(0,0,8,0);later.IsCancel=true;
      later.ToolTip="Recordármelo dentro de 14 días";
      later.Click+=(s,e)=>respond(false);
      var apply=Ui.Button("Actualizar","Primary");apply.Click+=(s,e)=>respond(true);
      actions.Children.Add(later);actions.Children.Add(apply);body.Children.Add(actions);
      return body;
    }

    void OfferUpdate() {
      if(offeringUpdate||exitRequested||busy||monitorBusy||updatingManager||backupCancellation!=null||
        sampleLibrary||!prefs.Managed||!IsEnabled||SystemUpdates.IsBusy)return;
      var update=SystemUpdates.Status();
      if(!update.Available||update.Busy||update.RecoveryRequired||update.RequiresLocalRecovery||
        update.Phase!="idle"||ManagerUpdates.Compare(update.LatestVersion,Backend.Version)<=0)return;
      var version=update.LatestVersion;
      if((deferredVersion==version&&DateTime.UtcNow<deferredUntil)||PostponedUpdate.Read(version))return;
      if(!IsVisible||WindowState==WindowState.Minimized) {
        if(tray!=null&&balloonVersion!=version) {
          balloonVersion=version;
          tray.ShowBalloonTip(8000,"Inhouse Photos "+version,"Abre el gestor para actualizar tu biblioteca.",System.Windows.Forms.ToolTipIcon.Info);
        }
        return;
      }
      if(!IsActive)return;
      var manager=ManagerUpdates.Status();
      if(!manager.Available||manager.LatestVersion!=version)return;
      var dialog=new Window{Owner=this,Title="Actualizar Inhouse Photos",Width=Math.Min(472,SystemParameters.WorkArea.Width-24),
        SizeToContent=SizeToContent.Height,MaxHeight=SystemParameters.WorkArea.Height-32,WindowStartupLocation=WindowStartupLocation.CenterOwner,
        ShowInTaskbar=false,ResizeMode=ResizeMode.NoResize};
      Ui.Apply(dialog);
      var body=OfferBody(version,String.IsNullOrWhiteSpace(manager.Notes)?"Esta versión incluye mejoras para tu biblioteca.":manager.Notes,
        accepted=>dialog.DialogResult=accepted);
      dialog.Content=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
      offeringUpdate=true;
      try {
        if(dialog.ShowDialog()!=true) {
          deferredVersion=version;deferredUntil=DateTime.UtcNow.AddDays(14);
          try {PostponedUpdate.Save(version);}
          catch {notice.Text="Aviso aplazado durante esta sesión. Puedes actualizar en Ajustes.";}
        } else if(SystemUpdates.Status().LatestVersion!=version||!BeginSystemUpdate(false,false)) {
          notice.Text="Comprueba la versión disponible en Ajustes cuando termine la operación actual.";
        }
      } catch(Exception ex){notice.Text=ex.Message;}
      finally {offeringUpdate=false;}
    }
  }
}
