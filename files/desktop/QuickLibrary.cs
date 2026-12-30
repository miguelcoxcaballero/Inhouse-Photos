using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace InhousePhotos {
  // Only generated local accounts use this store. The custom setup and
  // migration paths never persist an administrator's own password.
  public sealed class LocalAccount {
    public string Folder {get;set;}
    public string Email {get;set;}
    public string Password {get;set;}
    public string Project {get;set;}

    static string Location(string folder) {
      using(var hash=SHA256.Create()) {
        var bytes=hash.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(folder).TrimEnd('\\').ToUpperInvariant()));
        return Path.Combine(Backend.SettingsDir,"accounts",BitConverter.ToString(bytes).Replace("-","")+".dpapi");
      }
    }

    public static LocalAccount Read(string folder) {
      if(String.IsNullOrWhiteSpace(folder))return null;
      var path=Location(folder);
      if(!File.Exists(path))return null;
      Backend.RejectLinks(Path.GetDirectoryName(path));
      var info=new FileInfo(path);
      if((info.Attributes&FileAttributes.ReparsePoint)!=0||info.Length>32768)
        throw new IOException("No se puede comprobar la cuenta local.");
      var plain=ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
      try {
        var record=Backend.Json.Deserialize<LocalAccount>(Encoding.UTF8.GetString(plain));
        if(record==null||!String.Equals(record.Folder,folder,StringComparison.OrdinalIgnoreCase)||
          String.IsNullOrEmpty(record.Email)||String.IsNullOrEmpty(record.Password))
          throw new IOException("La cuenta guardada corresponde a otra biblioteca.");
        return record;
      } finally {Array.Clear(plain,0,plain.Length);}
    }

    public static LocalAccount Begin(string folder) {
      var existing=Read(folder);
      if(existing!=null) {
        if(!String.IsNullOrEmpty(existing.Project))throw new IOException("La ubicación ya pertenece a otra biblioteca. Elige una carpeta nueva.");
        return existing;
      }
      var account=new LocalAccount{Folder=folder,Email="casa-"+Backend.RandomHex(5)+"@inhouse.invalid",Password=Backend.RandomHex(24)};
      account.Save(false);
      return account;
    }

    public void Bind(Preferences prefs) {
      if(!prefs.Managed||String.IsNullOrEmpty(prefs.ProjectName)||!String.Equals(Folder,prefs.Installation,StringComparison.OrdinalIgnoreCase))
        throw new IOException("No se ha podido comprobar la cuenta de la biblioteca.");
      Project=prefs.ProjectName;
      Save(true);
    }

    void Save(bool replace) {
      var path=Location(Folder);
      Backend.PrivateDirectory(Path.GetDirectoryName(path));
      var bytes=Encoding.UTF8.GetBytes(Backend.Json.Serialize(this));
      var temporary=path+"."+Guid.NewGuid().ToString("N")+".new";
      try {
        File.WriteAllBytes(temporary,ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser));
        if(replace)File.Replace(temporary,path,null);else File.Move(temporary,path);
      } finally {
        Array.Clear(bytes,0,bytes.Length);
        if(File.Exists(temporary))File.Delete(temporary);
      }
    }

    public static LocalAccount Pending() {
      if(!File.Exists(NewServer.PendingFile))return null;
      var pending=Backend.Json.Deserialize<Dictionary<string,string>>(File.ReadAllText(NewServer.PendingFile));
      var account=Read(pending["Folder"]);
      return account!=null&&String.IsNullOrEmpty(account.Project)&&account.Email==pending["Email"]&&String.IsNullOrEmpty(pending["Domain"])?account:null;
    }
  }

  public sealed partial class ServerWindow {
    string quickDestination;
    static string QuickChoice {get{return Path.Combine(Backend.SettingsDir,"quick-folder.dpapi");}}

    // Docker or Windows may need to reboot before the server has created its
    // own recovery journal. Restore only a still-valid, empty destination.
    static string SuggestedDestination() {
      try {
        var info=new FileInfo(QuickChoice);
        if(!info.Exists||info.Length>32768||(info.Attributes&FileAttributes.ReparsePoint)!=0)return null;
        Backend.RejectLinks(Backend.SettingsDir);
        var bytes=ProtectedData.Unprotect(File.ReadAllBytes(QuickChoice),null,DataProtectionScope.CurrentUser);
        var folder=Encoding.UTF8.GetString(bytes);
        return Welcome.Destination(Path.GetDirectoryName(folder))==folder?folder:null;
      } catch {return null;}
    }
    static void RememberDestination(string folder) {
      Backend.PrivateDirectory(Backend.SettingsDir);
      var path=QuickChoice;
      var temp=path+"."+Guid.NewGuid().ToString("N")+".new";
      try {
        File.WriteAllBytes(temp,ProtectedData.Protect(Encoding.UTF8.GetBytes(folder),null,DataProtectionScope.CurrentUser));
        if(File.Exists(path)) {
          if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("No se pudo guardar la carpeta elegida.");
          File.Replace(temp,path,null);
        } else File.Move(temp,path);
      } finally {if(File.Exists(temp))File.Delete(temp);}
    }

    void QuickStart() {
      LocalAccount pending=null;
      try {pending=LocalAccount.Pending();} catch { /* The existing guided recovery handles unreadable setup state. */ }
      if(pending==null&&File.Exists(NewServer.PendingFile))return;
      if(pending!=null)quickDestination=pending.Folder;
      else if(quickDestination==null)quickDestination=SuggestedDestination();
      content.Children.Add(Welcome.Prints(124));
      Heading(pending==null?"¿Dónde guardamos tus fotos?":"Continúa donde lo dejaste",
        pending==null?"Elige un disco o una carpeta. Crearemos una biblioteca privada dentro, sin mover tus archivos.":"Reanudaremos la preparación en la misma carpeta.");
      var box=Column();
      content.Children.Add(new Border{Background=Ui.Surface,BorderBrush=Ui.Hairline,BorderThickness=new Thickness(1),
        CornerRadius=new CornerRadius(22),Padding=new Thickness(22,18,22,20),Child=box});
      var destination=Ui.Body(quickDestination??"Elige una ubicación con al menos 10 GB libres.");
      destination.Margin=new Thickness(0,0,0,12);
      AutomationProperties.SetLiveSetting(destination,AutomationLiveSetting.Polite);
      box.Children.Add(destination);
      var consent=new CheckBox{Content=Ui.Body("Acepto las condiciones de Docker Desktop"),Margin=new Thickness(0,8,0,4)};
      if(!EngineSetup.Installed) {
        box.Children.Add(Ui.Secondary("El motor de fotos necesita Docker Desktop y WSL. Windows podría pedir permiso o un reinicio."));
        PlaceLink(box,"Leer condiciones",()=>{Open("https://www.docker.com/legal/docker-subscription-service-agreement/");return Task.CompletedTask;},"external");
        box.Children.Add(consent);
      }
      var buttons=new WrapPanel();box.Children.Add(buttons);
      Button create=null;
      if(pending==null) {
        Button choose=null;
        choose=PlaceAction(buttons,quickDestination==null?"Elegir disco o carpeta":"Cambiar ubicación",()=>{
          var path=PickFolder();
          if(path!=null) {
            quickDestination=null;
            destination.Text="Elige una ubicación con al menos 10 GB libres.";
            create.Visibility=Visibility.Collapsed;
            Ui.SetCaption(choose,"Elegir disco o carpeta","folder");
            Ui.SetStyle(choose,"Primary");
            quickDestination=Welcome.Destination(path);
            Ui.SetCaption(choose,"Cambiar ubicación","folder");
            Ui.SetStyle(choose,"Secondary");
            destination.Text=quickDestination;
            create.Visibility=Visibility.Visible;
          }
          return Task.CompletedTask;
        },quickDestination==null,"folder");
      }
      var progress=new Ui.ActivityBar{Margin=new Thickness(0,16,0,0),Visibility=Visibility.Collapsed};
      box.Children.Add(progress);
      create=PlaceAction(buttons,pending==null?"Crear biblioteca":"Continuar",async()=>{
        if(!EngineSetup.Installed&&consent.IsChecked!=true)throw new IOException("Revisa las condiciones de Docker Desktop antes de continuar.");
        var folder=quickDestination;
        if(pending==null&&Directory.Exists(folder))throw new IOException("La carpeta ya existe. Elige otra ubicación para proteger su contenido.");
        if(pending==null) {
          if(Welcome.Destination(Path.GetDirectoryName(folder))!=folder)throw new IOException("Vuelve a seleccionar la ubicación de tu biblioteca.");
          RememberDestination(folder);
        }
        var account=pending??LocalAccount.Begin(folder);
        NewServer.Validate(folder,account.Email,account.Password,"Mi biblioteca","");
        progress.Visibility=Visibility.Visible;
        Action<string> report=message=>Dispatcher.Invoke(()=>notice.Text=message);
        try {
          if(!EngineSetup.Installed)await EngineSetup.Install(consent.IsChecked==true,report);
          prefs=await NewServer.Create(folder,account.Email,account.Password,"Mi biblioteca","",report);
          try {if(File.Exists(QuickChoice)&&(File.GetAttributes(QuickChoice)&FileAttributes.ReparsePoint)==0)File.Delete(QuickChoice);}catch {}
          var ready="Biblioteca lista. Guarda los datos de acceso de tu cuenta local.";
          try {account.Bind(prefs);}
          catch {ready="Tu biblioteca está lista. Guarda ahora los datos de acceso. Windows no pudo actualizar el vínculo con tu cuenta.";}
          try {await Startup.SetEnabled(prefs,true);}
          catch {ready+=" Activa el inicio automático en Ajustes.";}
          page="Inicio";
          await Render();
          notice.Text=ready;
          ShowLocalAccount(account);
        } catch {
          if(File.Exists(NewServer.PendingFile)||prefs.Managed)await Render();
          throw;
        } finally {progress.Visibility=Visibility.Collapsed;}
      },true);
      if(quickDestination==null)create.Visibility=Visibility.Collapsed;
      var detail=Ui.Caption("Solo en este PC. La cuenta se crea automáticamente y Windows cifra sus datos. El gestor se iniciará al entrar en Windows.");
      detail.Margin=new Thickness(0,16,0,0);box.Children.Add(detail);
      if(!EngineSetup.Installed)PlaceLink(box,"Preparar WSL si Windows lo solicita",async()=>{
        await EngineSetup.PrepareWindows();
        notice.Text="WSL preparado. Si Windows pide reiniciar, vuelve a abrir Inhouse Photos después.";
      });
      var extra=new WrapPanel();content.Children.Add(extra);
      PlaceLink(extra,"Configurar red o cuenta",OpenAdvancedSetup).Margin=new Thickness(0,8,24,0);
      PlaceLink(extra,"Preparar discos en espejo (RAID)",()=>{
        Process.Start(new ProcessStartInfo(typeof(Program).Assembly.Location,"--storage"){
          UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Normal});
        return Task.CompletedTask;
      });
      content.Children.Add(Ui.Divider(new Thickness(0,22,0,22)));
    }

    async Task OpenAdvancedSetup() {
      var wizard=new NewServerWindow{Owner=this};
      if(wizard.ShowDialog()==true){prefs=wizard.Result;notice.Text="Tu biblioteca está preparada.";await Render();}
    }

    void AccountSettings() {
      try {
        var account=LocalAccount.Read(prefs.Installation);
        if(account==null||(!String.IsNullOrEmpty(account.Project)&&account.Project!=prefs.ProjectName))return;
        var row=Ui.ListRow("shield","Tu cuenta local",account.Email);
        PlaceAction(row.Trailing,"Ver acceso inicial",()=>{
          ShowLocalAccount(account);
          return Task.CompletedTask;
        }).Margin=new Thickness(0);
        content.Children.Add(row.Root);
        Rule();
      } catch {content.Children.Add(Ui.Secondary("No se ha podido leer la cuenta guardada en este usuario de Windows."));}
    }

    void ShowLocalAccount(LocalAccount account) {
      var dialog=new Window{Owner=this,Title="Datos de acceso",Width=Math.Min(520,SystemParameters.WorkArea.Width-24),
        SizeToContent=SizeToContent.Height,MaxHeight=SystemParameters.WorkArea.Height-32,WindowStartupLocation=WindowStartupLocation.CenterOwner};
      Ui.Apply(dialog);
      var body=new StackPanel{Margin=new Thickness(30)};
      dialog.Content=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
      body.Children.Add(Ui.Title("Tu cuenta de Inhouse Photos"));
      var info=Ui.Secondary("Guarda estos datos en tu gestor de contraseñas para entrar en la galería. El correo es un identificador local. Puedes consultar la clave inicial desde este usuario de Windows.");
      info.Margin=new Thickness(0,10,0,16);body.Children.Add(info);
      foreach(var field in new[]{"Correo","Contraseña inicial"}) {
        body.Children.Add(Ui.Caption(field));
        var value=new TextBox{IsReadOnly=true,Text=field=="Correo"?account.Email:"••••••••••••••••",Margin=new Thickness(0,4,0,10)};
        AutomationProperties.SetName(value,field);body.Children.Add(value);
        if(field=="Correo")continue;
        var show=Ui.Button("Mostrar contraseña","Link");
        show.Click+=(s,e)=>{
          bool visible=value.Text==account.Password;
          value.Text=visible?"••••••••••••••••":account.Password;
          Ui.SetCaption(show,visible?"Mostrar contraseña":"Ocultar contraseña");
        };
        body.Children.Add(show);
      }
      var done=Ui.Button("Listo","Primary");done.HorizontalAlignment=HorizontalAlignment.Right;done.Margin=new Thickness(0,16,0,0);
      done.Click+=(s,e)=>dialog.Close();body.Children.Add(done);
      dialog.ShowDialog();
    }
  }
}
