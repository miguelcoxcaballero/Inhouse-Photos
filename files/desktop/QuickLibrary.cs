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

    void QuickStart(int generation) {
      LocalAccount pending=null;
      try {pending=LocalAccount.Pending();} catch { /* Use the guided recovery below. */ }
      if(pending==null&&File.Exists(NewServer.PendingFile)) {
        WelcomeHeading("Termina de configurar tu biblioteca");
        WelcomeAction(content,"Continuar",OpenAdvancedSetup,true);
        return;
      }
      if(pending!=null)quickDestination=pending.Folder;
      else if(quickDestination==null)quickDestination=SuggestedDestination();

      var title=WelcomeHeading(quickDestination==null?"¿Dónde guardamos tus fotos?":"Tu carpeta de fotos");
      var destination=DestinationLabel(quickDestination??"");
      var choices=Column();content.Children.Add(choices);
      var suggestions=Column();choices.Children.Add(suggestions);
      var confirm=Column();content.Children.Add(confirm);
      bool needsEngine=!EngineSetup.Installed;
      var consent=new CheckBox{Margin=new Thickness(0,20,0,0),HorizontalAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center};
      if(needsEngine) {
        var label=Ui.Body("");
        label.Inlines.Add("Acepto las ");
        var terms=new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("condiciones de Docker Desktop")){Foreground=Ui.Accent};
        terms.Click+=(s,e)=>{
          try {Open("https://www.docker.com/legal/docker-subscription-service-agreement/");}
          catch {notice.Text="No se pudo abrir el navegador.";}
        };
        label.Inlines.Add(terms);
        consent.Content=label;
        AutomationProperties.SetName(consent,"Acepto las condiciones de Docker Desktop");
        confirm.Children.Add(consent);
        var explanation=Ui.Caption("Windows puede pedir permiso para instalarlo.");
        explanation.TextAlignment=TextAlignment.Center;explanation.Margin=new Thickness(0,6,0,0);confirm.Children.Add(explanation);
      }
      var progress=new Ui.ActivityBar{Margin=new Thickness(0,20,0,0),Width=320,Visibility=Visibility.Collapsed};
      content.Children.Add(progress);
      var status=Ui.Secondary("");status.TextAlignment=TextAlignment.Center;status.Margin=new Thickness(0,14,0,0);
      AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);content.Children.Add(status);
      var more=Column();
      void DisplaySelection() {
        var hasFolder=!String.IsNullOrEmpty(quickDestination);
        choices.Visibility=hasFolder?Visibility.Collapsed:Visibility.Visible;
        confirm.Visibility=hasFolder?Visibility.Visible:Visibility.Collapsed;
        title.Text=!hasFolder?"¿Dónde guardamos tus fotos?":pending!=null?"Continúa con tu biblioteca":"Tu carpeta de fotos";
        destination.Text=hasFolder?quickDestination:"";destination.ToolTip=quickDestination;
        destination.Visibility=hasFolder?Visibility.Visible:Visibility.Collapsed;
        AutomationProperties.SetName(destination,quickDestination??"");
        status.Visibility=Visibility.Collapsed;
      }
      async Task Prepare() {
        if(!EngineSetup.Installed&&consent.IsChecked!=true)throw new IOException("Acepta las condiciones para continuar.");
        var folder=quickDestination;
        if(pending==null) {
          if(Directory.Exists(folder)||File.Exists(folder))throw new IOException("La carpeta ya existe. Elige otra ubicación.");
          if(Welcome.Destination(Path.GetDirectoryName(folder))!=folder)throw new IOException("Vuelve a elegir una carpeta.");
          RememberDestination(folder);
        }
        var account=pending??LocalAccount.Begin(folder);
        NewServer.Validate(folder,account.Email,account.Password,"Mi biblioteca","");
        progress.Visibility=status.Visibility=Visibility.Visible;
        choices.Visibility=confirm.Visibility=more.Visibility=Visibility.Collapsed;
        title.Text="Preparando tu biblioteca";
        notice.Text="";
        Action<string> report=message=>Dispatcher.Invoke(()=>status.Text=message);
        try {
          if(!EngineSetup.Installed)await EngineSetup.Install(consent.IsChecked==true,report);
          prefs=await NewServer.Create(folder,account.Email,account.Password,"Mi biblioteca","",report);
          try {if(File.Exists(QuickChoice)&&(File.GetAttributes(QuickChoice)&FileAttributes.ReparsePoint)==0)File.Delete(QuickChoice);}catch {}
          string warning="";
          bool linked=true;
          try {account.Bind(prefs);}
          catch {linked=false;warning="Guarda tu contraseña. Windows no pudo guardar el acceso.";}
          try {await Startup.SetEnabled(prefs,true);}
          catch {warning+=" Activa el inicio automático en Ajustes.";}
          page="Inicio";lastHealthCheck=DateTime.MinValue;
          await Render();
          notice.Text=warning.Trim();
          // Don't force an extra credential page. If DPAPI binding failed the
          // user must be able to save the initial password before we return.
          if(!linked)ShowLocalAccount(account);
        } catch {
          if(File.Exists(NewServer.PendingFile)||prefs.Managed)await Render();
          else {more.Visibility=Visibility.Visible;DisplaySelection();}
          throw;
        } finally {progress.Visibility=Visibility.Collapsed;}
      }

      async Task ChooseNew() {
        var path=PickFolder();if(path==null)return;
        var nested=Path.Combine(path,"Inhouse Photos Library");
        if(ExistingLibrary(path)||ExistingLibrary(nested)) {
          await SelectExisting(ExistingLibrary(path)?path:nested);return;
        }
        quickDestination=Welcome.Destination(path);
        DisplaySelection();
        if(EngineSetup.Installed)await Prepare();
      }
      var choose=WelcomeAction(choices,"Elegir carpeta",ChooseNew,true);
      var existing=WelcomeAction(choices,"Ya tengo una biblioteca",BrowseExisting);
      var start=WelcomeAction(confirm,needsEngine?"Instalar y continuar":"Continuar",Prepare,true);
      if(needsEngine) {
        start.IsEnabled=false;
        consent.Checked+=(s,e)=>start.IsEnabled=true;
        consent.Unchecked+=(s,e)=>start.IsEnabled=false;
      }
      if(pending==null)WelcomeAction(confirm,"Cambiar carpeta",ChooseNew);
      var advanced=new StackPanel();
      var options=WelcomeAction(more,"Más opciones",()=>{
        advanced.Visibility=advanced.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
        if(advanced.Visibility==Visibility.Visible)pageScroll.ScrollToBottom();
        Ui.SetCaption((Button)more.Children[0],advanced.Visibility==Visibility.Visible?"Menos opciones":"Más opciones");
        return Task.CompletedTask;
      });
      options.Foreground=Ui.Ink2;
      advanced.Visibility=Visibility.Collapsed;
      more.Children.Add(advanced);content.Children.Add(more);
      if(pending==null) {
        WelcomeAction(advanced,"Configurar red o cuenta",OpenAdvancedSetup);
        WelcomeAction(advanced,"Discos en espejo (RAID)",()=>{
          Process.Start(new ProcessStartInfo(typeof(Program).Assembly.Location,"--storage"){
            UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Normal});
          return Task.CompletedTask;
        });
      }
      WelcomeAction(advanced,"Preparar WSL",async()=>{
        await EngineSetup.PrepareWindows();
        notice.Text="Si Windows pide reiniciar, vuelve a abrir Inhouse Photos después.";
      });
      DisplaySelection();
      if(quickDestination==null)SuggestExisting(generation,suggestions,choose,existing,title);
    }

    async Task OpenAdvancedSetup() {
      var wizard=new NewServerWindow{Owner=this};
      if(wizard.ShowDialog()==true){prefs=wizard.Result;notice.Text="Tu biblioteca está preparada.";await Render();}
    }

    void AccountSettings() {
      try {
        var account=LocalAccount.Read(prefs.Installation);
        if(account==null||(!String.IsNullOrEmpty(account.Project)&&account.Project!=prefs.ProjectName))return;
        var row=Ui.ListRow("shield","Mi cuenta",null);
        PlaceAction(row.Trailing,"Ver datos de acceso",()=>{
          ShowLocalAccount(account);
          return Task.CompletedTask;
        }).Margin=new Thickness(0);
        content.Children.Add(row.Root);
        Divide();
      } catch {content.Children.Add(Ui.Secondary("No se ha podido leer la cuenta guardada en este usuario de Windows."));}
    }

    void ShowLocalAccount(LocalAccount account) {
      var dialog=new Window{Owner=this,Title="Datos de acceso",Width=Math.Min(520,SystemParameters.WorkArea.Width-24),
        SizeToContent=SizeToContent.Height,MaxHeight=SystemParameters.WorkArea.Height-32,WindowStartupLocation=WindowStartupLocation.CenterOwner};
      Ui.Apply(dialog);
      var body=new StackPanel{Margin=new Thickness(30)};
      dialog.Content=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
      body.Children.Add(Ui.Title("Tu cuenta"));
      var info=Ui.Secondary("Usa estos datos para abrir tus fotos.");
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
