using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace InhousePhotos {
  public sealed partial class ImportWindow {
    void WholeLibrary() {
      ReleaseFiles();
      Heading("Toda la biblioteca","Google Takeout conserva las fechas y ubicaciones disponibles.");
      Option("cloud","Conectar con Google","Recibir la copia en Drive",()=>{
        if(config==null)MountedDriveGuide();else DriveGuide();
      });
      body.Children.Add(Ui.Divider(new Thickness(64,0,4,0)));
      Option("folder","Usar archivos ZIP","Desde este PC",()=>TakeoutGuide());
      Choice(body,"Volver",Sources,"Link");
    }

    // A user without a developer client can use Google's official Windows
    // sign-in and file provider. Only inspect a folder the user selected.
    void MountedDriveGuide(string error=null) {
      Heading("Google Drive","En Google Takeout, elige «Añadir a Drive» y crea la exportación.");
      Choice(body,"Abrir Google Takeout",()=>SafeOpen(GooglePhotos.TakeoutUrl),"Primary","external");
      body.Children.Add(Ui.Divider(new Thickness(0,22,0,16)));
      body.Children.Add(Ui.Secondary(error??"Cuando Google te avise, abre la copia con Drive para ordenadores."));
      var actions=new WrapPanel();body.Children.Add(actions);
      Choice(actions,"Buscar en Drive",SearchDrive,"Secondary","folder");
      Choice(actions,"Instalar Drive",()=>SafeOpen("https://www.google.com/drive/download/"),"Link","external");
      var footer=new DockPanel{Margin=new Thickness(0,20,0,0),LastChildFill=false};body.Children.Add(footer);
      DockPanel.SetDock(Choice(footer,"Volver",WholeLibrary,"Link"),Dock.Left);
      DockPanel.SetDock(Choice(footer,"Conexión directa",()=>Configure(true),"Link"),Dock.Right);
    }

    async void SearchDrive() {
      string path=null;
      await Run("Buscando la carpeta Takeout…",async token=>{
        try {path=await Task.Run(()=>TakeoutDownloads.MountedDrive(token),token);}
        catch(IOException){}catch(UnauthorizedAccessException){}
        token.ThrowIfCancellationRequested();
        if(path==null)path=FolderPicker.Choose(this,"Google Drive → Mi unidad → Takeout",false);
        if(path==null)MountedDriveGuide();
      });
      if(path!=null)Scan(null,true,path);
    }

    void DriveGuide() {
      Heading("Conectar con Google","Google pide permiso para leer todo tu Drive. Fotos solo busca los ZIP de Takeout y no modifica nada.");
      var actions=new WrapPanel{Margin=new Thickness(0,16,0,0)};body.Children.Add(actions);
      Choice(actions,"Continuar con Google",StartDrive,"Primary","external");
      Choice(actions,"Volver",WholeLibrary,"Link");
      Choice(body,"Usar Drive para ordenadores",()=>MountedDriveGuide(),"Link").Margin=new Thickness(0,24,0,0);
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
          return await WaitForDrive(drive,null,token);
        }
      }
      await AskDrive("Crear una copia","Elige «Añadir a Drive» y pulsa «Crear exportación». Necesitas espacio en Drive. Fotos la importará cuando esté lista.",
        "Abrir Google Takeout",null,token);
      token.ThrowIfCancellationRequested();
      Open(GooglePhotos.TakeoutUrl);
      return await WaitForDrive(drive,existing,token);
    }

    async Task<DriveBatch> WaitForDrive(GooglePhotos drive,DriveBatch previous,CancellationToken token) {
      Busy("Esperando la copia de Google. Puedes minimizar esta ventana.");
      Choice(body,"Ver Google Takeout",()=>SafeOpen(GooglePhotos.TakeoutUrl),"Link","external");
      return await drive.WaitForTakeout(previous,n=>{
        Dispatcher.Invoke(()=>{
          if(!token.IsCancellationRequested)status.Text=n<0?"Esperando conexión…":n==0?"Google puede tardar varias horas.":"Comprobando "+ZipCount(n)+"…";
        });
      },token);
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
              Busy("Descargando tu copia de Google Drive…");
              var disk=new DriveInfo(Path.GetPathRoot(folder));
              using(var copies=await Task.Run(()=>drive.DownloadTakeout(batch,()=>disk.AvailableFreeSpace,
                  (part,bytes)=>DownloadProgress(part,bytes,batch),token),token)) {
                Busy("Ordenando tus fotos…");
                using(var photos=await Task.Run(()=>Takeout.FromDrive(copies.Parts,token,n=>Progress(n,0,"Leyendo fechas y álbumes")),token)) {
                  if(photos.Photos.Count==0)throw new StopImport("La copia no incluye Google Fotos. Selecciona Google Fotos en Takeout.");
                  // A signed-in export can take days. Recheck the managed
                  // library before sending a single byte to the local service.
                  await PairingClient.VerifyLibrary(prefs,endpoint);
                  await library.VerifyAccount(token);
                  Busy("Guardando en este PC…");
                  report=new ImportReport();
                  await Task.Run(()=>library.FromTakeout(photos,report,(n,name)=>Progress(n,photos.Photos.Count,name),token),token);
                }
              }
              Busy("Comprobando la copia…");
              if(!batch.Matches(await drive.LatestTakeout(token))) {
                Result("La copia ha cambiado","Google ha actualizado los ZIP. Vuelve a importar para recoger los cambios.");return;
              }
              Result(report.Failures==0?"Importación terminada":"Importación con incidencias",
                ZipCount(batch.Files.Length)+" de Google Takeout. Los originales siguen en Google.");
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
