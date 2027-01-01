using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Win32;

namespace InhousePhotos {
  internal static class PickerConfiguration {
    internal static string DirectoryPath {get{return Path.Combine(Backend.SettingsDir,"imports");}}
    static string ClientPath {get{return Path.Combine(DirectoryPath,"picker-client.dpapi");}}
    static byte[] Limited(string path) {
      var info=new FileInfo(path);
      if(info.Length>65536||(info.Attributes&FileAttributes.ReparsePoint)!=0)
        throw new IOException("Selecciona el archivo JSON descargado de Google Cloud.");
      return File.ReadAllBytes(path);
    }
    internal static DesktopClient Load() {
      if(!File.Exists(ClientPath))return null;
      Backend.RejectLinks(DirectoryPath);
      var raw=ProtectedData.Unprotect(Limited(ClientPath),null,DataProtectionScope.CurrentUser);
      try {
        var config=ImportJson.Read<DesktopClient>(raw);
        if(config==null)throw new IOException("El cliente de escritorio no es válido.");
        config.Validate();return config;
      } finally {Array.Clear(raw,0,raw.Length);}
    }
    internal static DesktopClient Choose(Window owner) {
      var picker=new OpenFileDialog{Title="Cliente de Google para escritorio",Filter="Cliente de escritorio de Google (*.json)|*.json",CheckFileExists=true};
      if(picker.ShowDialog(owner)!=true)return null;
      var source=Limited(picker.FileName);
      DesktopClient config;
      try {
        config=ImportJson.Read<DesktopOAuthConfig>(source)?.installed;
        if(config==null)throw new IOException("Elige el JSON de un cliente de tipo Aplicación de escritorio, no una cuenta de servicio.");
        config.Validate();
      } finally {Array.Clear(source,0,source.Length);}
      Backend.PrivateDirectory(DirectoryPath);
      var data=ImportJson.Write(config);
      var temp=ClientPath+"."+Guid.NewGuid().ToString("N")+".new";
      try {
        File.WriteAllBytes(temp,ProtectedData.Protect(data,null,DataProtectionScope.CurrentUser));
        if(File.Exists(ClientPath)) {
          if((File.GetAttributes(ClientPath)&FileAttributes.ReparsePoint)!=0)throw new IOException("La configuración no puede ser un enlace.");
          File.Replace(temp,ClientPath,null);
        } else File.Move(temp,ClientPath);
      } finally {
        Array.Clear(data,0,data.Length);
        if(File.Exists(temp))File.Delete(temp);
      }
      return config;
    }
  }

  public sealed partial class ServerWindow {
    internal void ImportNotice(string headline) {
      if(tray==null)return;
      try {tray.ShowBalloonTip(6000,"Inhouse Photos",headline,System.Windows.Forms.ToolTipIcon.Info);}
      catch(InvalidOperationException){}
    }
    Task OpenImport() {
      if(monitorBusy)throw new IOException("Estamos comprobando la biblioteca. Inténtalo en unos segundos.");
      var dialog=new ImportWindow(prefs){Owner=this};
      notice.Text="";
      var previous=TaskbarItemInfo;
      try {
        TaskbarItemInfo=new TaskbarItemInfo();
        dialog.ShowDialog();
      } finally {TaskbarItemInfo=previous;}
      lastHealthCheck=DateTime.MinValue;
      return Render();
    }
  }

  public sealed partial class ImportWindow:Window {
    readonly Preferences prefs;
    readonly StackPanel body=new StackPanel{Margin=new Thickness(30,24,30,24)};
    readonly ScrollViewer scroll=new ScrollViewer{Background=Ui.Paper,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
    readonly TextBlock status=Ui.Secondary("");
    readonly ProgressBar meter=new ProgressBar{Minimum=0,Maximum=100,Height=5,Margin=new Thickness(0,18,0,12)};
    readonly Button cancel=Ui.Button("Cancelar");
    readonly bool preview;
    CancellationTokenSource operation;
    bool checkingRemainingParts,closeAfterCheck;
    PairingSession account;
    DesktopClient config;
    Takeout index;
    ImportReport report;
    string libraryRoot;
    DateTime lastUpdate=DateTime.MinValue;

    public ImportWindow(Preferences current,bool sample=false,bool takeoutGuide=false,string sampleStep=null) {
      prefs=current;preview=sample;
      Ui.Apply(this);
      Title="Importar de Google Fotos";WindowStartupLocation=WindowStartupLocation.CenterOwner;
      Width=Math.Min(560,SystemParameters.WorkArea.Width-24);Height=Math.Min(398,SystemParameters.WorkArea.Height-32);
      MinWidth=Math.Min(460,Width);MinHeight=Math.Min(360,Height);ShowInTaskbar=false;
      Content=scroll;scroll.Content=body;
      AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
      AutomationProperties.SetName(meter,"Progreso de la importación");
      cancel.Click+=(s,e)=>Stop();
      Closing+=(s,e)=>{
        if(operation==null)return;
        e.Cancel=true;
        // The photos already arrived. Stop this optional observation and
        // close in one click, after the temporary archives have been released.
        if(checkingRemainingParts)closeAfterCheck=true;
        Stop();
      };
      Closed+=(s,e)=>ReleaseFiles();
      if(sample) {
        account=new PairingSession{UserEmail="Mi biblioteca"};
        if(sampleStep=="choice")WebSelection();
        else if(sampleStep=="downloaded")WebSelection(true);
        else if(sampleStep=="whole")WholeLibrary();
        else if(sampleStep=="drive")DriveGuide();
        else if(sampleStep=="mounted")MountedDriveGuide(null,@"G:\Mi unidad");
        else if(sampleStep=="drivepc")MountedDriveGuide();
        else if(sampleStep=="waiting")WaitingForGoogle();
        else if(sampleStep=="watch"){report=new ImportReport{Imported=210,Albums=3};DriveSaved(3);}
        else if(sampleStep=="saved"){report=new ImportReport{Imported=168,Albums=2};Completed();}
        else if(sampleStep=="inbox")BrowserControls(()=>{},()=>{});
        else if(sampleStep=="inboxready")ShowBrowserOffer(BrowserControls(()=>{},()=>{}),3);
        else if(takeoutGuide)TakeoutGuide();else Sources();
      }
      else {
        Busy("Comprobando tu biblioteca…");
        Loaded+=async(s,e)=>await Run("Comprobando tu biblioteca…",async token=>{
          Backend.ValidateManagedConfiguration(prefs);
          var receipt=Backend.Json.Deserialize<AdoptionReceipt>(File.ReadAllText(prefs.ReceiptPath));
          Backend.AssertManagedIdentity(prefs,receipt.Containers,await Backend.InspectServer(prefs));
          if(!await Backend.Ping(prefs.LocalEndpoint))throw new IOException("Inicia la biblioteca antes de importar.");
          libraryRoot=Path.GetPathRoot(Backend.Library(prefs));
          Backend.PrivateDirectory(PickerConfiguration.DirectoryPath);
          token.ThrowIfCancellationRequested();
          try {config=PickerConfiguration.Load();}catch {config=null;}
          account=PairingClient.LoadSession(prefs);
          if(account==null){Login();return;}
          using(var local=Client())await local.VerifyAccount(token);
          Sources();
        });
      }
    }
    void Stop() {
      if(operation==null)return;
      status.Text="Deteniendo la importación…";cancel.IsEnabled=false;operation.Cancel();
    }
    void ReleaseFiles(){index?.Dispose();index=null;}
    ImmichImports Client() {
      return new ImmichImports(prefs.LocalEndpoint,account?.AccessToken,prefs.Installation+"|"+prefs.ProjectName,
        PickerConfiguration.DirectoryPath,()=>new DriveInfo(libraryRoot).AvailableFreeSpace);
    }
    static void Open(string url){Process.Start(new ProcessStartInfo(url){UseShellExecute=true});}
    static Button Choice(Panel panel,string label,Action action,string style="Secondary",string icon=null) {
      var button=Ui.Button(label,style,icon);button.Margin=new Thickness(0,12,10,0);
      button.Click+=(s,e)=>action();panel.Children.Add(button);return button;
    }
    void Taskbar(TaskbarItemProgressState state,double progress=0) {
      if(preview||Owner==null||Owner.TaskbarItemInfo==null)return;
      var info=Owner.TaskbarItemInfo;
      info.ProgressValue=Math.Min(1,Math.Max(0,progress));
      info.ProgressState=state;
    }
    void Heading(string title,string description,Action settings=null) {
      Taskbar(TaskbarItemProgressState.None);
      body.Children.Clear();scroll.ScrollToTop();
      var heading=Ui.Text(title,26);heading.Margin=new Thickness(0,6,0,8);
      if(settings==null)body.Children.Add(heading);
      else {
        var top=new DockPanel();
        var button=Ui.Button("Configurar la conexión directa","Link");
        button.Content=Ui.Icon("tune",22);button.ToolTip="Configurar la conexión directa";
        button.Width=40;button.Height=40;button.Padding=new Thickness(0);
        button.VerticalAlignment=VerticalAlignment.Top;
        button.Click+=(s,e)=>settings();
        DockPanel.SetDock(button,Dock.Right);top.Children.Add(button);
        top.Children.Add(heading);body.Children.Add(top);
      }
      if(!String.IsNullOrEmpty(description)) {
        var detail=Ui.Secondary(description);detail.Margin=new Thickness(0,0,0,18);body.Children.Add(detail);
      }
    }
    void Option(string icon,string title,string detail,Action pick) {
      var row=Ui.ListRow(null,title,detail);
      var mark=new Border{Background=Ui.AccentTint,CornerRadius=new CornerRadius(22),Width=44,Height=44,Child=Ui.Icon(icon,23,Ui.Accent),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left};
      row.Root.ColumnDefinitions[0].Width=new GridLength(60);
      row.Root.Children.Add(mark);row.Heading.FontSize=16;row.Heading.LineHeight=22;
      row.Trailing.Children.Add(Ui.Icon("chevron",20,Ui.Ink2));
      row.Root.Margin=new Thickness(4,17,4,17);
      var button=new Button{Content=row.Root,Style=Ui.StyleOf("Row")};
      AutomationProperties.SetName(button,title);AutomationProperties.SetHelpText(button,detail);
      button.Click+=(s,e)=>pick();body.Children.Add(button);
    }
    void Sources() {
      ReleaseFiles();report=null;
      Heading("Importar de Google Fotos","Los originales se quedan en Google.",Configure);
      Option("folder","Toda la biblioteca","Con Google o archivos ZIP",WholeLibrary);
      body.Children.Add(Ui.Divider(new Thickness(64,0,4,0)));
      Option("photo","Elegir fotos y vídeos",config==null?"Desde Google Fotos o este PC":"Con el selector de Google Fotos",()=>{
        if(config==null)WebSelection();else ConfirmSelection();
      });
      var footer=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,20,0,0)};
      body.Children.Add(footer);
      Choice(footer,"Cerrar",Close,"Link").IsCancel=true;
    }
    void WebSelection(bool opened=false) {
      Heading("Elegir fotos y vídeos",opened
        ?"Cuando termine la descarga, elige las fotos, los vídeos o el ZIP."
        :"En Google Fotos, selecciona lo que quieras y pulsa «Descargar».");
      if(!opened) {
        Choice(body,"Abrir Google Fotos",()=>{if(SafeOpen("https://photos.google.com/"))WebSelection(true);},"Primary","external");
        body.Children.Add(Ui.Divider(new Thickness(0,22,0,16)));
        body.Children.Add(Ui.Secondary("¿Ya los tienes en este PC?"));
      }
      Choice(body,"Elegir archivos",PickSelection,opened?"Primary":"Secondary","folder");
      if(opened)Choice(body,"Volver a Google Fotos",()=>SafeOpen("https://photos.google.com/"),"Link","external");
      Choice(body,"Volver",Sources,"Link").Margin=new Thickness(0,24,0,0);
    }
    void PickSelection() {
      var dialog=new OpenFileDialog{
        Multiselect=true,Title="Elige fotos, vídeos o un archivo ZIP",Filter=Takeout.SelectionFilter,
        CheckFileExists=true,DereferenceLinks=false,RestoreDirectory=true
      };
      try {dialog.InitialDirectory=DownloadsDirectory();}catch(IOException){}
      if(dialog.ShowDialog(this)==true)Scan(dialog.FileNames,selection:true);
    }
    void ConfirmSelection() {
      Heading("Elegir fotos y vídeos","Selecciona hasta 2.000 elementos en Google Fotos.");
      body.Children.Add(Ui.Secondary("Google omite la ubicación y puede convertir los vídeos."));
      var controls=new WrapPanel();body.Children.Add(controls);
      Choice(controls,"Conectar con Google",StartGoogle,"Primary","external");
      Choice(controls,"Volver",Sources,"Link");
      Choice(body,"Usar archivos descargados",()=>WebSelection(true),"Link");
    }
    bool SafeOpen(string url) {
      try {Open(url);return true;}
      catch {MessageBox.Show(this,"No se pudo abrir el navegador. Comprueba la aplicación predeterminada de Windows.",Title);return false;}
    }
    [DllImport("shell32.dll",ExactSpelling=true)]
    static extern int SHGetKnownFolderPath(ref Guid folder,uint flags,IntPtr token,out IntPtr value);
    static string DownloadsDirectory() {
      var downloads=new Guid("374DE290-123F-4565-9164-39C4925E467B");
      IntPtr path;
      int result=SHGetKnownFolderPath(ref downloads,0,IntPtr.Zero,out path);
      try {
        if(result!=0||path==IntPtr.Zero)throw new IOException("No se pudo abrir Descargas. Usa Elegir ZIP.");
        return Marshal.PtrToStringUni(path);
      } finally {if(path!=IntPtr.Zero)Marshal.FreeCoTaskMem(path);}
    }
    void TakeoutGuide(string problem=null) {
      ReleaseFiles();
      Heading("Google Takeout","Descarga todos los ZIP de Google Fotos sin descomprimirlos.");
      Choice(body,"Obtener mi copia",StartBrowserExport,"Link","external").Margin=new Thickness(0,0,0,18);
      body.Children.Add(Ui.Divider(new Thickness(0,6,0,20)));
      body.Children.Add(Ui.Subtitle("¿Ya los tienes?"));
      if(!string.IsNullOrEmpty(problem))body.Children.Add(Ui.Body(problem,Ui.Critical));
      var actions=new WrapPanel();body.Children.Add(actions);
      Choice(actions,"Buscar en Descargas",()=>Scan(null,true),"Primary");
      Choice(actions,"Elegir ZIP",PickZip);Choice(actions,"Elegir carpeta",PickFolder);
      Choice(body,"Volver",WholeLibrary,"Link").Margin=new Thickness(0,22,0,0);
    }
    void Configure() {
      Heading("Conexión directa","Solo si tienes un cliente de Google Cloud para Windows.");
      var steps=new StackPanel{Margin=new Thickness(2,0,0,12)};
      steps.Children.Add(Ui.Secondary("Descarga el JSON de un cliente de escritorio con la API que quieras usar."));
      Choice(steps,"Activar Drive API",()=>SafeOpen("https://console.cloud.google.com/apis/library/drive.googleapis.com"),"Link","external");
      Choice(steps,"Activar Photos Picker API",()=>SafeOpen("https://console.cloud.google.com/apis/library/photospicker.googleapis.com"),"Link","external");
      Choice(steps,"Crear cliente de escritorio",()=>SafeOpen("https://console.cloud.google.com/auth/clients"),"Link","external");
      steps.Children.Add(Ui.Caption("El archivo se cifra en Windows. La contraseña se introduce solo en Google."));
      body.Children.Add(new Expander{Header="Cómo obtener el archivo",Content=steps});
      var errors=Ui.Body("",Ui.Critical);errors.Margin=new Thickness(0,12,0,0);body.Children.Add(errors);
      var actions=new WrapPanel();body.Children.Add(actions);
      Choice(actions,"Elegir archivo",()=>{
        try {
          var selected=PickerConfiguration.Choose(this);if(selected==null)return;
          config=selected;Sources();
        } catch {errors.Text="No se pudo usar ese archivo. Comprueba que sea el JSON de un cliente de escritorio.";}
      },"Primary","folder");
      Choice(actions,"Volver",Sources,"Link");
    }
    void Login(string problem=null) {
      ReleaseFiles();
      Heading("Entra en tu biblioteca","Usa la cuenta de Inhouse Photos de este PC.");
      var email=new TextBox{Margin=new Thickness(0,4,0,12)};
      var password=new PasswordBox{Margin=new Thickness(0,4,0,8)};
      AutomationProperties.SetName(email,"Correo de Inhouse Photos");AutomationProperties.SetName(password,"Contraseña de Inhouse Photos");
      body.Children.Add(Ui.Caption("Correo de Inhouse Photos"));body.Children.Add(email);
      body.Children.Add(Ui.Caption("Contraseña de Inhouse Photos"));body.Children.Add(password);
      if(!string.IsNullOrEmpty(problem))body.Children.Add(Ui.Body(problem,Ui.Critical));
      async void SignIn(string address,string key) {
        password.Clear();
        await Run("Abriendo tu biblioteca…",async token=>{
          try {account=await PairingClient.Login(prefs,address,key);}
          catch(IOException ex){Login(ex.Message);return;}
          token.ThrowIfCancellationRequested();Sources();
        });
      }
      var buttons=new WrapPanel();body.Children.Add(buttons);
      Choice(buttons,"Entrar",()=>SignIn(email.Text,password.Password),"Primary");
      try {
        var saved=LocalAccount.Read(prefs.Installation);
        if(saved!=null&&saved.Project==prefs.ProjectName) {
          email.Text=saved.Email;
          Choice(buttons,"Usar la cuenta local",()=>SignIn(saved.Email,saved.Password));
        }
      } catch {}
      Choice(buttons,"Cerrar",Close,"Link");
    }
    void Busy(string text) {
      Heading("Importar de Google Fotos",text);
      Taskbar(TaskbarItemProgressState.Indeterminate);
      meter.Visibility=Visibility.Visible;meter.Value=0;meter.IsIndeterminate=true;
      body.Children.Add(meter);
      status.Text="";status.TextTrimming=TextTrimming.CharacterEllipsis;status.TextWrapping=TextWrapping.NoWrap;body.Children.Add(status);
      cancel.IsEnabled=true;cancel.Margin=new Thickness(0,20,0,0);body.Children.Add(cancel);
    }
    void Progress(int completed,int total,string detail) {
      if(DateTime.UtcNow-lastUpdate<TimeSpan.FromMilliseconds(120))return;
      lastUpdate=DateTime.UtcNow;
      Dispatcher.Invoke(()=>{
        if(operation==null||operation.IsCancellationRequested)return;
        if(total>0) {
          meter.IsIndeterminate=false;meter.Maximum=total;meter.Value=Math.Min(total,completed);
          Taskbar(TaskbarItemProgressState.Normal,meter.Value/total);
        }
        status.Text=(total>0?completed+" de "+total:completed+" elementos")+" · "+detail;
      });
    }
    bool HasSavedPhotos {
      get{return report!=null&&report.Failures==0&&report.Imported+report.Duplicates>0;}
    }
    void SavedPhotos(string detail,bool watching=false,bool notify=true) {
      ReleaseFiles();
      Taskbar(TaskbarItemProgressState.None);
      body.Children.Clear();scroll.ScrollToTop();
      bool review=report.Warnings!=0||report.InTrash!=0;
      var scene=new Grid{Width=134,Height=96,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,5,0,14)};
      var computer=Welcome.Illustration(false);
      computer.Width=126;computer.Height=93;scene.Children.Add(computer);
      var mark=new Ui.StatusMark(34);
      mark.Set(review?Tone.Attention:Tone.Good);
      scene.Children.Add(new Border{CornerRadius=new CornerRadius(22),Background=Ui.Surface,Padding=new Thickness(3),Child=mark,
        HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom});
      body.Children.Add(scene);
      var title=Ui.Text(review?"Revisa la importación":"Fotos guardadas en el PC",26);
      title.TextAlignment=TextAlignment.Center;
      AutomationProperties.SetLiveSetting(title,AutomationLiveSetting.Polite);
      body.Children.Add(title);
      var summary=Ui.Body(report.Describe());
      summary.TextAlignment=TextAlignment.Center;summary.Margin=new Thickness(0,8,0,3);body.Children.Add(summary);
      var hint=Ui.Secondary(detail);hint.TextAlignment=TextAlignment.Center;body.Children.Add(hint);
      var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,13,0,0)};
      body.Children.Add(actions);
      Choice(actions,"Abrir Fotos",()=>SafeOpen(Backend.CanonicalEndpoint(prefs.LocalEndpoint)),"Primary","external");
      if(!watching)Choice(actions,"Otra importación",Sources);
      Choice(actions,"Cerrar",Close,"Link").IsCancel=true;
      if(notify&&!preview&&WindowState==WindowState.Minimized&&Owner is ServerWindow)
        ((ServerWindow)Owner).ImportNotice(title.Text);
    }
    void Result(string headline,string message,bool notify=true) {
      ReleaseFiles();Heading(headline,message);
      if(notify&&!preview&&Owner is ServerWindow&&WindowState==WindowState.Minimized) {
        // Only a generic outcome goes in the Windows notification. Never
        // expose file or account names on the lock screen.
        ((ServerWindow)Owner).ImportNotice(headline);
      }
      if(report!=null)body.Children.Add(Ui.Body(report.Describe()));
      var buttonRow=new WrapPanel();body.Children.Add(buttonRow);
      if(account!=null&&libraryRoot!=null) {
        Choice(buttonRow,"Abrir Fotos",()=>SafeOpen(Backend.CanonicalEndpoint(prefs.LocalEndpoint)),"Primary","external");
        Choice(buttonRow,"Otra importación",Sources);
      }
      Choice(buttonRow,"Cerrar",Close,"Link");
    }
    Task Run(string heading,Func<CancellationToken,Task> work) {
      if(operation!=null||preview)return Task.CompletedTask;
      return RunImport(heading,work);
    }
    async Task RunImport(string heading,Func<CancellationToken,Task> work) {
      operation=new CancellationTokenSource();
      Busy(heading);
      try {await work(operation.Token);}
      catch(OperationCanceledException) when(closeAfterCheck&&operation.IsCancellationRequested){}
      catch(ImportSignInRequired){account=null;Login("La sesión anterior ha caducado. Vuelve a entrar para continuar.");}
      catch(OperationCanceledException){Result("Importación detenida",operation.IsCancellationRequested?"Las fotos ya copiadas se conservan. Puedes volver a importar el mismo lote.":"Se ha interrumpido la conexión o se ha cancelado el acceso.");}
      catch(InvalidDataException){Result("No se pudo leer la exportación","Comprueba que todos los archivos ZIP se hayan descargado por completo.");}
      catch(HttpRequestException){Result("Conexión interrumpida","Comprueba Internet y vuelve a intentarlo. Las fotos ya copiadas se conservan.");}
      catch(Exception ex) when(ex is IOException||ex is TimeoutException||ex is InvalidOperationException||ex is ArgumentException) {
        Result("No se pudo terminar",ex.Message);
      }
      catch {Result("No se pudo terminar","Comprueba los permisos, la conexión y el espacio libre. Puedes reintentar sin duplicar originales.");}
      finally {
        operation.Dispose();operation=null;
        if(closeAfterCheck)_=Dispatcher.BeginInvoke(new Action(Close));
      }
    }
    void PickZip() {
      var dialog=new OpenFileDialog{Multiselect=true,Title="Elige todas las partes de Google Takeout",Filter="Exportaciones de Google Takeout (*.zip)|*.zip",CheckFileExists=true};
      if(dialog.ShowDialog(this)==true)Scan(dialog.FileNames);
    }
    void PickFolder() {
      var path=FolderPicker.Choose(this,"Elige la carpeta de Google Takeout",false);
      if(path!=null)Scan(new[]{path});
    }
    async void Scan(string[] sources,bool automatic=false,string driveFolder=null,bool selection=false) {
      await Run("Buscando fotos y vídeos…",async token=>{
        if(automatic) {
          try {
            sources=await Task.Run(()=>TakeoutDownloads.Latest(driveFolder??DownloadsDirectory(),token),token);
          } catch(IOException error) {
            if(driveFolder!=null)MountedDriveGuide("Aún no hay una copia completa en esta unidad.",Path.GetDirectoryName(driveFolder),true);
            else TakeoutGuide(error.Message);
            return;
          }
          catch(UnauthorizedAccessException) {TakeoutGuide("Usa Elegir ZIP para abrir tus archivos.");return;}
        }
        index=await Task.Run(()=>selection
          ?Takeout.Selection(sources,token,count=>Progress(count,0,"Leyendo los archivos"))
          :Takeout.Scan(sources,token,count=>Progress(count,0,"Analizando Takeout"),automatic),token);
        token.ThrowIfCancellationRequested();
        if(index.Photos.Count==0){Result("No encontramos fotos",selection
          ?"Elige las fotos, los vídeos o el ZIP que descargaste."
          :"Elige los ZIP de Google Fotos o la carpeta de Takeout.");return;}
        var size=Backend.Size(index.Bytes);
        var number=index.Photos.Count;
        Heading(number==1?"Importar 1 archivo":"Importar "+number.ToString("N0",System.Globalization.CultureInfo.GetCultureInfo("es-ES"))+" archivos",
          size+" · Se omitirán los duplicados.");
        if(automatic) {
          var parts=sources.Length+" ZIP";
          var source=Ui.Secondary(parts+" · Comprueba el número en el correo de Google.");
          source.Margin=new Thickness(0,0,0,14);body.Children.Add(source);
        }
        if(index.Warnings>0)body.Children.Add(Ui.Body("Hay datos que no se han podido leer. Revisa la copia de Google.",Ui.Critical));
        body.Children.Add(Ui.Caption("Destino · "+account.UserEmail+" · "+libraryRoot));
        var actions=new WrapPanel();body.Children.Add(actions);
        Choice(actions,"Importar",StartTakeout,"Primary");
        Choice(actions,"Volver",Sources);
      });
    }
    async void StartTakeout() {
      report=new ImportReport();
      await Run("Copiando a tu biblioteca de este PC…",async token=>{
        using(var library=Client()) {
          await library.VerifyAccount(token);
          await Task.Run(()=>library.FromTakeout(index,report,(n,name)=>Progress(n,index.Photos.Count,name),token),token);
        }
        Completed();
      });
    }
    async void StartGoogle() {
      report=new ImportReport();
      await Run("Elige tus fotos y vídeos en el navegador…",async token=>{
        using(var library=Client())
        using(var picker=new GooglePhotos(config,PickerConfiguration.DirectoryPath)) {
          await library.VerifyAccount(token);
          try {
            await Task.Run(()=>new GoogleLogin(config,picker,Open).Run(token),token);
            await picker.WaitForSelection(token);
            Busy("Copiando la selección a este PC…");
            await Task.Run(()=>picker.Import(library,report,(n,name)=>Progress(n,0,name),token),token);
          } finally {await picker.Finish();}
        }
        Completed();
      });
    }
    void Completed() {
      if(HasSavedPhotos)SavedPhotos("Los originales siguen en Google.");
      else Result(report.Failures==0?"Importación terminada":"Importación con incidencias",
        "Los originales siguen en Google.");
    }
  }
}
