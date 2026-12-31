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
    Task OpenImport() {
      if(monitorBusy)throw new IOException("Estamos comprobando la biblioteca. Inténtalo en unos segundos.");
      var dialog=new ImportWindow(prefs){Owner=this};
      notice.Text="";
      dialog.ShowDialog();
      lastHealthCheck=DateTime.MinValue;
      return Render();
    }
  }

  public sealed class ImportWindow:Window {
    readonly Preferences prefs;
    readonly StackPanel body=new StackPanel{Margin=new Thickness(30,24,30,24)};
    readonly ScrollViewer scroll=new ScrollViewer{Background=Ui.Paper,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
    readonly TextBlock status=Ui.Secondary("");
    readonly ProgressBar meter=new ProgressBar{Minimum=0,Maximum=100,Height=5,Margin=new Thickness(0,18,0,12)};
    readonly Button cancel=Ui.Button("Cancelar");
    readonly bool preview;
    CancellationTokenSource operation;
    PairingSession account;
    DesktopClient config;
    Takeout index;
    ImportReport report;
    string libraryRoot;
    DateTime lastUpdate=DateTime.MinValue;

    public ImportWindow(Preferences current,bool sample=false,bool takeoutGuide=false) {
      prefs=current;preview=sample;
      Ui.Apply(this);
      Title="Importar de Google Fotos";WindowStartupLocation=WindowStartupLocation.CenterOwner;
      Width=Math.Min(650,SystemParameters.WorkArea.Width-24);Height=Math.Min(590,SystemParameters.WorkArea.Height-32);
      MinWidth=Math.Min(460,Width);MinHeight=Math.Min(400,Height);ShowInTaskbar=false;
      Content=scroll;scroll.Content=body;
      AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
      AutomationProperties.SetName(meter,"Progreso de la importación");
      cancel.Click+=(s,e)=>Stop();
      Closing+=(s,e)=>{if(operation!=null){e.Cancel=true;Stop();}};
      Closed+=(s,e)=>ReleaseFiles();
      if(sample) {
        account=new PairingSession{UserEmail="Mi biblioteca"};
        if(takeoutGuide)TakeoutGuide();else Sources();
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
    void Heading(string title,string description) {
      body.Children.Clear();scroll.ScrollToTop();
      body.Children.Add(Ui.Display(title));
      var detail=Ui.Secondary(description);detail.Margin=new Thickness(0,6,0,18);body.Children.Add(detail);
    }
    StackPanel Card(string title,string description) {
      var inside=new StackPanel();
      body.Children.Add(new Border{Background=Ui.Surface,BorderBrush=Ui.Hairline,BorderThickness=new Thickness(1),
        CornerRadius=new CornerRadius(20),Padding=new Thickness(21,17,18,19),Margin=new Thickness(0,0,0,12),Child=inside});
      inside.Children.Add(Ui.Subtitle(title));
      var text=Ui.Secondary(description);text.Margin=new Thickness(0,5,0,0);inside.Children.Add(text);
      return inside;
    }
    void Sources() {
      ReleaseFiles();report=null;
      Heading("Importar de Google Fotos","Copia tus fotos y vídeos a este PC. Los originales se quedan en Google.");
      var takeout=Card("Toda la biblioteca con Takeout","Pide una copia a Google o elige tus ZIP o la carpeta descomprimida. Recuperaremos las fechas, ubicaciones, favoritos y álbumes de los archivos JSON.");
      var actions=new WrapPanel();takeout.Children.Add(actions);
      Choice(actions,"Obtener mi copia",()=>TakeoutGuide(),"Primary");
      Choice(actions,"Elegir ZIP",PickZip,"Secondary","folder");
      Choice(actions,"Elegir carpeta",PickFolder);
      var google=Card("Elegir desde mi cuenta","Selecciona hasta 2.000 elementos por sesión en Google Fotos. La descarga es de solo lectura. Google omite la ubicación y puede convertir los vídeos.");
      var pick=new WrapPanel();google.Children.Add(pick);
      Choice(pick,"Conectar con Google",()=>{if(config==null)Configure();else StartGoogle();},"Secondary","external");
      if(config!=null)Choice(pick,"Cambiar cliente",Configure,"Link");
      var info=Ui.Caption("Destino en este PC · "+(account?.UserEmail??"Mi biblioteca"));
      info.Margin=new Thickness(0,4,0,0);body.Children.Add(info);
      var footer=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};body.Children.Add(footer);
      Choice(footer,"Cerrar",Close,"Link");
    }
    void SafeOpen(string url) {
      try {Open(url);}
      catch {MessageBox.Show(this,"No se pudo abrir el navegador. Comprueba la aplicación predeterminada de Windows.",Title);}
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
      Heading("Traer toda la biblioteca","Google prepara la copia. Inhouse Photos la guarda en este PC sin borrar los originales.");
      var first=Card("1. Pide la copia a Google","Selecciona Google Fotos y elige Exportar una vez en formato ZIP. Google te avisará cuando termine. Puedes cerrar esta ventana mientras esperas.");
      Choice(first,"Abrir Google Takeout",()=>SafeOpen("https://takeout.google.com/settings/takeout/custom/photos"),"Secondary","external");
      var second=Card("2. Descarga todos los ZIP","Guárdalos en Descargas sin cambiar sus nombres. Al pulsar Buscar solo se revisará la última exportación de Takeout. Podrás comprobarla antes de importar.");
      if(!string.IsNullOrEmpty(problem))second.Children.Add(Ui.Body(problem,Ui.Critical));
      var actions=new WrapPanel();second.Children.Add(actions);
      Choice(actions,"Buscar en Descargas",()=>Scan(null,true),"Primary","folder");
      Choice(actions,"Elegir ZIP",PickZip);
      Choice(body,"Volver",Sources,"Link");
    }
    void Configure() {
      Heading("Conectar con Google","Esta instalación necesita un cliente de escritorio de Google para abrir el selector oficial. Solo se configura una vez en este usuario de Windows.");
      var steps=Card("Configurar la conexión","En Google Cloud, activa Photos Picker API y descarga el JSON de un cliente OAuth de tipo Aplicación de escritorio. Windows lo guardará cifrado en este PC.");
      Choice(steps,"Activar Photos Picker API",()=>SafeOpen("https://console.cloud.google.com/apis/library/photospicker.googleapis.com"),"Link","external");
      Choice(steps,"Crear cliente de escritorio",()=>SafeOpen("https://console.cloud.google.com/auth/clients"),"Link","external");
      body.Children.Add(Ui.Secondary("Tu contraseña se introduce únicamente en Google. El gestor usa el permiso de lectura durante esta importación. También puedes usar Takeout sin configurar el cliente."));
      var errors=Ui.Body("",Ui.Critical);errors.Margin=new Thickness(0,12,0,0);body.Children.Add(errors);
      var actions=new WrapPanel();body.Children.Add(actions);
      Choice(actions,"Elegir JSON y conectar",()=>{
        try {
          var selected=PickerConfiguration.Choose(this);if(selected==null)return;
          config=selected;StartGoogle();
        } catch {errors.Text="No se pudo usar ese archivo. Comprueba que sea el JSON de un cliente de escritorio.";}
      },"Primary","folder");
      Choice(actions,"Volver",Sources,"Link");
    }
    void Login(string problem=null) {
      ReleaseFiles();
      Heading("Entra en tu biblioteca","Usa la cuenta de administrador de Inhouse Photos de este ordenador. Guardaremos la sesión cifrada en Windows, igual que al vincular un móvil.");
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
      meter.Value=0;meter.IsIndeterminate=true;
      body.Children.Add(meter);
      status.Text="";status.TextTrimming=TextTrimming.CharacterEllipsis;status.TextWrapping=TextWrapping.NoWrap;body.Children.Add(status);
      cancel.IsEnabled=true;cancel.Margin=new Thickness(0,20,0,0);body.Children.Add(cancel);
    }
    void Progress(int completed,int total,string detail) {
      if(DateTime.UtcNow-lastUpdate<TimeSpan.FromMilliseconds(120))return;
      lastUpdate=DateTime.UtcNow;
      Dispatcher.Invoke(()=>{
        if(operation==null||operation.IsCancellationRequested)return;
        if(total>0){meter.IsIndeterminate=false;meter.Maximum=total;meter.Value=Math.Min(total,completed);}
        status.Text=(total>0?completed+" de "+total:completed+" elementos")+" · "+detail;
      });
    }
    void Result(string headline,string message) {
      ReleaseFiles();Heading(headline,message);
      if(report!=null)body.Children.Add(Ui.Body(report.Describe()));
      var buttonRow=new WrapPanel();body.Children.Add(buttonRow);
      if(account!=null&&libraryRoot!=null) {
        Choice(buttonRow,"Abrir mis fotos",()=>SafeOpen(Backend.CanonicalEndpoint(prefs.LocalEndpoint)),"Primary","external");
        Choice(buttonRow,"Otra importación",Sources);
      }
      Choice(buttonRow,"Cerrar",Close,"Link");
    }
    async Task Run(string heading,Func<CancellationToken,Task> work) {
      if(operation!=null||preview)return;
      operation=new CancellationTokenSource();
      Busy(heading);
      try {await work(operation.Token);}
      catch(ImportSignInRequired){account=null;Login("La sesión anterior ha caducado. Vuelve a entrar para continuar.");}
      catch(OperationCanceledException){Result("Importación detenida",operation.IsCancellationRequested?"Las fotos ya copiadas se conservan. Puedes volver a importar el mismo lote.":"Se ha interrumpido la conexión o se ha cancelado el acceso.");}
      catch(InvalidDataException){Result("No se pudo leer la exportación","Comprueba que todos los archivos ZIP se hayan descargado por completo.");}
      catch(HttpRequestException){Result("Conexión interrumpida","Comprueba Internet y vuelve a intentarlo. Las fotos ya copiadas se conservan.");}
      catch(Exception ex) when(ex is IOException||ex is TimeoutException||ex is InvalidOperationException||ex is ArgumentException) {
        Result("No se pudo terminar",ex.Message);
      }
      catch {Result("No se pudo terminar","Comprueba los permisos, la conexión y el espacio libre. Puedes reintentar sin duplicar originales.");}
      finally {operation.Dispose();operation=null;}
    }
    void PickZip() {
      var dialog=new OpenFileDialog{Multiselect=true,Title="Elige todas las partes de Google Takeout",Filter="Exportaciones de Google Takeout (*.zip)|*.zip",CheckFileExists=true};
      if(dialog.ShowDialog(this)==true)Scan(dialog.FileNames);
    }
    void PickFolder() {
      using(var dialog=new System.Windows.Forms.FolderBrowserDialog{Description="Elige solo la carpeta de Google Takeout",ShowNewFolderButton=false})
        if(dialog.ShowDialog()==System.Windows.Forms.DialogResult.OK)Scan(new[]{dialog.SelectedPath});
    }
    async void Scan(string[] sources,bool automatic=false) {
      await Run("Buscando fotos, vídeos y metadatos…",async token=>{
        if(automatic) {
          try {
            sources=await Task.Run(()=>TakeoutDownloads.Latest(DownloadsDirectory(),token),token);
          } catch(IOException error) {TakeoutGuide(error.Message);return;}
          catch(UnauthorizedAccessException) {TakeoutGuide("Usa Elegir ZIP para abrir tus archivos.");return;}
        }
        index=await Task.Run(()=>Takeout.Scan(sources,token,count=>Progress(count,0,"Analizando Takeout"),automatic),token);
        token.ThrowIfCancellationRequested();
        if(index.Photos.Count==0){Result("No encontramos fotos","Elige todos los ZIP de Takeout o la carpeta donde se han descomprimido las fotos y los vídeos.");return;}
        Heading("Revisa la importación",automatic
          ? (sources.Length==1?"Hay un ZIP":"Hay "+sources.Length+" ZIP")+" de Takeout en Descargas. Comprueba que el número de archivos coincide con el que indica Google."
          : "Se copiarán las fotos y vídeos compatibles de tu selección.");
        if(automatic) {
          var source=Ui.Caption(Path.GetFileName(sources[0])+(sources.Length>1?"  …  "+Path.GetFileName(sources[sources.Length-1]):""));
          source.Margin=new Thickness(0,0,0,14);body.Children.Add(source);
        }
        var summary=Card(index.Photos.Count+" fotos y vídeos · "+Backend.Size(index.Bytes),
          index.Matched+" con metadatos de Google. Los originales conservan sus datos internos. La biblioteca detectará los archivos que ya tenga.");
        if(index.Warnings>0)summary.Children.Add(Ui.Body(index.Warnings+" avisos al analizar la exportación. Los datos ambiguos o ilegibles se omitirán.",Ui.Accent));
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
      Result(report.Failures==0?"Importación terminada":"Importación con incidencias",
        "Tu biblioteca procesará las miniaturas y los metadatos en segundo plano. Los originales de Google siguen en su sitio.");
    }
  }
}
