using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shell;

namespace InhousePhotos {
  public sealed partial class ImportWindow {
    void WholeLibrary() {
      ReleaseFiles();
      Heading("Toda la biblioteca","Google Takeout conserva las fechas y ubicaciones disponibles.");
      Option("cloud","Conectar con Google","Recibir la copia en Drive",()=>{
        if(config==null)CheckMountedDrive();else DriveGuide();
      });
      body.Children.Add(Ui.Divider(new Thickness(64,0,4,0)));
      Option("folder","Usar archivos ZIP","Desde este PC",()=>TakeoutGuide());
      Choice(body,"Volver",Sources,"Link");
    }

    // A user without a developer client can use Google's own file provider.
    // A single standard Google Drive mount also works before Takeout exists.
    async void CheckMountedDrive() {
      await Run("Buscando Google Drive…",async token=>{
        string home=null;
        try {home=await Task.Run(()=>TakeoutDownloads.MountedHome(token),token);}
        catch(IOException){}catch(UnauthorizedAccessException){}
        token.ThrowIfCancellationRequested();
        MountedDriveGuide(null,home);
      });
    }
    void MountedDriveGuide(string error=null,string home=null,bool manual=false) {
      // Identify the selected account's volume without printing a profile
      // path or email. A custom sync root can be on the system drive.
      var root=home==null?null:Path.GetPathRoot(home);
      var drive=root!=null&&root.Length>=2&&root[1]==':'?" ("+root.Substring(0,2)+")":"";
      Heading("Google Drive"+drive,home==null?"Inicia sesión en Drive para ordenadores con la cuenta de Google Fotos.":
        "En Google Takeout, elige «Añadir a Drive» y pulsa «Crear exportación».");
      if(home==null)Choice(body,"Instalar Drive",InstallDrive,"Primary","external");
      else Choice(body,"Crear e importar",()=>StartMounted(home,manual),"Primary","external");
      body.Children.Add(Ui.Divider(new Thickness(0,22,0,16)));
      if(error!=null||home==null)body.Children.Add(Ui.Secondary(error??"¿Ya tienes Drive en este PC?"));
      var actions=new WrapPanel();body.Children.Add(actions);
      if(home==null)Choice(actions,"Elegir Mi unidad",SelectHome,"Secondary","folder");
      else {
        Choice(actions,"Usar una copia anterior",()=>PreviousExport(home,manual),"Secondary","folder");
        Choice(actions,"Cambiar unidad",SelectHome,"Link");
      }
      var footer=new DockPanel{Margin=new Thickness(0,20,0,0),LastChildFill=false};body.Children.Add(footer);
      DockPanel.SetDock(Choice(footer,"Volver",WholeLibrary,"Link"),Dock.Left);
      if(config==null)DockPanel.SetDock(Choice(footer,"Conexión directa",()=>Configure(true),"Link"),Dock.Right);
    }
    async void SelectHome() {
      string selected=FolderPicker.Choose(this,"Google Drive → Mi unidad",false);
      if(selected==null)return;
      await Run("Comprobando Google Drive…",async token=>{
        string home=null;
        try {home=await Task.Run(()=>TakeoutDownloads.SelectedHome(selected),token);}
        catch(IOException){}catch(UnauthorizedAccessException){}
        token.ThrowIfCancellationRequested();
        if(home==null)MountedDriveGuide("Elige «Mi unidad» dentro de Google Drive.");
        else MountedDriveGuide(null,home,true);
      });
    }
    static void VerifyHome(string home,bool manual,CancellationToken token) {
      var current=manual?TakeoutDownloads.SelectedHome(home):TakeoutDownloads.MountedHome(token);
      if(!string.Equals(home,current,StringComparison.OrdinalIgnoreCase))
        throw new StopImport("Google Drive ha cambiado. Vuelve a elegir tu unidad.");
    }
    async void InstallDrive() {
      if(!SafeOpen("https://www.google.com/drive/download/"))return;
      await Run("Instala Drive para ordenadores e inicia sesión con la cuenta de Google Fotos.",async token=>{
        // Look only for a single standard mount. A newly installed Drive is
        // never an instruction to import anything without another click.
        status.Text="Esperando a Google Drive…";
        try {
          var until=DateTime.UtcNow.AddMinutes(15);
          while(DateTime.UtcNow<until) {
            string home=null;
            try {home=await Task.Run(()=>TakeoutDownloads.MountedHome(token),token);}
            catch(IOException){}catch(UnauthorizedAccessException){}
            token.ThrowIfCancellationRequested();
            if(home!=null){MountedDriveGuide(null,home);return;}
            await Task.Delay(TimeSpan.FromSeconds(4),token);
          }
          MountedDriveGuide("Si ya tienes Drive, pulsa «Elegir Mi unidad».");
        } catch(OperationCanceledException) when(token.IsCancellationRequested) {MountedDriveGuide();}
      });
    }
    async void StartMounted(string home,bool manual) {
      string endpoint=prefs.LocalEndpoint;
      await Run("Comprobando Google Drive…",async token=>{
        using(var library=Client()) {
          await library.VerifyAccount(token);
          var delivery=await Task.Run(()=>{
            VerifyHome(home,manual,token);
            return new MountedTakeout(home,DateTime.UtcNow,token);
          },token);
          var transfer=new ImmichImports.DriveTransfer(library);
          Func<Task<bool>> more=()=>Task.Run(()=>{
            VerifyHome(home,manual,token);
            return delivery.MoreParts(token);
          },token);
          token.ThrowIfCancellationRequested();
          Open(GooglePhotos.TakeoutUrl);
          WaitingForGoogle();
          var until=DateTime.UtcNow.AddDays(7);
          while(DateTime.UtcNow<until) {
            var paths=await Task.Run(()=>{
              VerifyHome(home,manual,token);
              return delivery.Ready(DateTime.UtcNow,token);
            },token);
            if(paths==null) {
              ShowWaiting(delivery.Count,token);
              await Task.Delay(TimeSpan.FromSeconds(45),token);
              continue;
            }
            Busy("Ordenando tus fotos…");
            using(var photos=await Task.Run(()=>Takeout.Scan(paths,token,n=>Progress(n,0,"Leyendo fechas y álbumes"),true),token)) {
              if(!await SaveFromDrive(library,photos,endpoint,token,transfer,more)) {
                Busy("Comprobando los ZIP nuevos…");continue;
              }
            }
            Busy("Comprobando la copia…");
            if(await more())continue;
            DriveResult(paths.Length);
            return;
          }
          throw new StopImport("La copia aún no está disponible. Vuelve a buscarla cuando Google te avise.");
        }
      });
    }

    async void PreviousExport(string home,bool manual) {
      string path=null;
      await Run("Buscando la carpeta Takeout…",async token=>{
        await Task.Run(()=>VerifyHome(home,manual,token),token);
        token.ThrowIfCancellationRequested();
        path=Path.Combine(home,"Takeout");
      });
      if(path!=null)Scan(null,true,path);
    }

    void DriveGuide() {
      Heading("Conectar con Google","Google pide permiso para leer todo tu Drive. Fotos solo busca los ZIP de Takeout y no modifica nada.");
      var actions=new WrapPanel{Margin=new Thickness(0,16,0,0)};body.Children.Add(actions);
      Choice(actions,"Continuar con Google",StartDrive,"Primary","external");
      Choice(actions,"Volver",WholeLibrary,"Link");
      Choice(body,"Usar Drive para ordenadores",CheckMountedDrive,"Link").Margin=new Thickness(0,24,0,0);
    }

    async Task<bool> AskDrive(string heading,string detail,string approve,string alternate,CancellationToken token) {
      token.ThrowIfCancellationRequested();
      Heading(heading,detail);
      var answer=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
      var actions=new WrapPanel();body.Children.Add(actions);
      Choice(actions,approve,()=>answer.TrySetResult(true),"Primary");
      if(alternate!=null)Choice(actions,alternate,()=>answer.TrySetResult(false));
      Choice(actions,"Cancelar",Stop,"Link");
      using(token.Register(()=>answer.TrySetCanceled()))return await answer.Task;
    }

    static string ZipCount(int count){return count==1?"1 ZIP":count+" ZIP";}
    void DownloadProgress(int part,long downloaded,DriveBatch batch) {
      if(DateTime.UtcNow-lastUpdate<TimeSpan.FromMilliseconds(150)&&downloaded<batch.Bytes)return;
      lastUpdate=DateTime.UtcNow;
      Dispatcher.Invoke(()=>{
        if(operation==null||operation.IsCancellationRequested)return;
        meter.IsIndeterminate=false;meter.Maximum=batch.Bytes;meter.Value=downloaded;
        Taskbar(TaskbarItemProgressState.Normal,meter.Value/batch.Bytes);
        status.Text="ZIP "+part+" de "+batch.Files.Length+" · "+Backend.Size(downloaded)+" de "+Backend.Size(batch.Bytes);
      });
    }

    async Task<DriveBatch> PickExport(GooglePhotos drive,CancellationToken token) {
      Busy("Buscando la última copia en Google Drive…");
      var existing=await drive.LatestTakeout(token);
      if(existing!=null) {
        var when=existing.Created.ToLocalTime().ToString("d 'de' MMMM 'de' yyyy",CultureInfo.GetCultureInfo("es-ES"));
        var description=ZipCount(existing.Files.Length)+" · "+Backend.Size(existing.Bytes);
        if(await AskDrive("Copia del "+when,description+(existing.Complete?
          ". Comprueba el número de ZIP en el correo de Google.":". Todavía faltan partes de la copia."),
          existing.Complete?"Importar":"Esperar", "Crear otra copia",token)) {
          if(existing.Complete)return existing;
          return await WaitForDrive(drive,existing,token,true);
        }
      }
      await AskDrive("Crear una copia","Elige «Añadir a Drive» y pulsa «Crear exportación». Necesitas espacio en Drive. Fotos la importará cuando esté lista.",
        "Abrir Google Takeout",null,token);
      token.ThrowIfCancellationRequested();
      Open(GooglePhotos.TakeoutUrl);
      return await WaitForDrive(drive,existing,token);
    }

    void ShowWaiting(int n,CancellationToken token) {
      Dispatcher.Invoke(()=>{
        if(token.IsCancellationRequested)return;
        meter.IsIndeterminate=true;
        Taskbar(TaskbarItemProgressState.Indeterminate);
        status.Text=n<0?"Esperando conexión…":n==0?"Google puede tardar varias horas.":"Comprobando "+ZipCount(n)+"…";
      });
    }

    void WaitingForGoogle() {
      Busy("Puedes minimizar esta ventana mientras llega la copia.");
      status.Text="Esperando a Google…";
      var help=new WrapPanel();body.Children.Add(help);
      Choice(help,"Ver mis exportaciones",()=>SafeOpen("https://takeout.google.com/manage"),"Link","external");
      Choice(help,"Ver los pasos",()=>SafeOpen("https://inhouse.miguelcoxcaballero.com/fotos/google/#copia"),"Link","external");
    }
    async Task<DriveBatch> WaitForDrive(GooglePhotos drive,DriveBatch previous,CancellationToken token,bool sameExport=false) {
      WaitingForGoogle();
      return await drive.WaitForTakeout(previous,n=>ShowWaiting(n,token),token,sameExport);
    }

    string DriveTemporaryFolder() {
      // Prefer the chosen data disk over the Windows profile volume. Use an
      // independent directory beside the library, never inside its media tree.
      var folder=Path.Combine(Path.GetDirectoryName(Backend.Library(prefs).TrimEnd('\\')),
        "Inhouse-import-"+Guid.NewGuid().ToString("N"));
      try {
        Backend.PrivateDirectory(folder);
        return folder;
      } catch(Exception error) when(error is IOException||error is UnauthorizedAccessException||
        error is NotSupportedException) {
        return PickerConfiguration.DirectoryPath;
      }
    }

    async Task<bool> SaveFromDrive(ImmichImports library,Takeout photos,string endpoint,CancellationToken token,
        ImmichImports.DriveTransfer transfer,Func<Task<bool>> more) {
      if(photos.Photos.Count==0&&await more())return false;
      if(photos.Photos.Count==0)throw new StopImport("La copia no incluye Google Fotos. Selecciona Google Fotos en Takeout.");
      // An export can take days. Recheck both the local installation and the
      // account before sending a single byte to the library.
      await PairingClient.VerifyLibrary(prefs,endpoint);
      await library.VerifyAccount(token);
      Busy("Guardando en este PC…");
      report=new ImportReport();
      return await Task.Run(()=>library.FromTakeout(photos,report,(n,name)=>Progress(n,photos.Photos.Count,name),token,transfer,more),token);
    }
    void DriveResult(int count) {
      Result(report.Failures==0?"Importación terminada":"Importación con incidencias",
        ZipCount(count)+" de Takeout. Comprueba el total en el correo de Google.");
    }

    async void StartDrive() {
      string endpoint=prefs.LocalEndpoint;
      await Run("Conecta tu cuenta en el navegador…",async token=>{
        var folder=DriveTemporaryFolder();
        try {
          using(var library=Client())
          using(var drive=new GooglePhotos(config,folder,wholeLibrary:true)) {
            await PairingClient.VerifyLibrary(prefs,endpoint);
            await library.VerifyAccount(token);
            try {
              await Task.Run(()=>new GoogleLogin(config,drive,Open).Run(token),token);
              var batch=await PickExport(drive,token);
              token.ThrowIfCancellationRequested();
              var disk=new DriveInfo(Path.GetPathRoot(folder));
              var transfer=new ImmichImports.DriveTransfer(library);
              using(var copies=new DriveCopies()) {
                while(true) {
                  Busy("Descargando tu copia de Google Drive…");
                  await Task.Run(()=>drive.DownloadTakeout(batch,()=>disk.AvailableFreeSpace,
                    (part,bytes)=>DownloadProgress(part,bytes,batch),token,async (fresh,ct)=>{
                      batch=await drive.WaitForTakeout(fresh,n=>ShowWaiting(n,ct),ct,true);
                      return batch;
                    },copies),token);
                  batch=copies.Inventory;
                  DriveBatch extra=null;
                  Func<Task<bool>> more=async ()=>{
                    var fresh=await drive.LatestTakeout(token).ConfigureAwait(false);
                    if(batch.Matches(fresh))return false;
                    if(fresh==null||!fresh.Includes(batch))
                      throw new StopImport("La copia ha cambiado. Comprueba los ZIP en Drive.");
                    extra=fresh;
                    return true;
                  };
                  Busy("Ordenando tus fotos…");
                  using(var photos=await Task.Run(()=>Takeout.FromDrive(copies.Parts,token,n=>Progress(n,0,"Leyendo fechas y álbumes")),token)) {
                    await SaveFromDrive(library,photos,endpoint,token,transfer,more);
                  }
                  Busy("Comprobando la copia…");
                  if(extra==null&&!await more()) {DriveResult(batch.Files.Length);return;}
                  batch=await WaitForDrive(drive,extra,token,true);
                }
              }
            } finally {await drive.Finish();}
          }
        } finally {
          if(folder!=PickerConfiguration.DirectoryPath) {
            try {Directory.Delete(folder,false);}catch(IOException){}catch(UnauthorizedAccessException){}
          }
        }
      });
    }
  }
}
