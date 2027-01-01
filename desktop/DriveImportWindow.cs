using System;
using System.Globalization;
using System.IO;
using System.Net.Http;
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
      Option("cloud","Conectar con Google","Desde Drive o el navegador",()=>{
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
      if(home==null) {
        Heading("Conectar con Google","Pide una copia de Google Fotos y descarga los ZIP en este PC.");
        Choice(body,"Usar el navegador",StartBrowserExport,"Primary","external");
        body.Children.Add(Ui.Divider(new Thickness(0,22,0,16)));
        body.Children.Add(Ui.Secondary(error??"Para importar automáticamente, usa Google Drive."));
        var connect=new WrapPanel();body.Children.Add(connect);
        Choice(connect,"Instalar Drive",InstallDrive,"Secondary","external");
        Choice(connect,"Elegir Mi unidad",SelectHome,"Link","folder");
      } else {
        Heading("Google Drive"+drive,"En Google Takeout, elige «Añadir a Drive» y pulsa «Crear exportación».");
        Choice(body,"Crear e importar",()=>StartMounted(home,manual),"Primary","external");
        body.Children.Add(Ui.Divider(new Thickness(0,22,0,16)));
        if(error!=null)body.Children.Add(Ui.Secondary(error));
        var actions=new WrapPanel();body.Children.Add(actions);
        Choice(actions,"Usar una copia anterior",()=>PreviousExport(home,manual),"Secondary","folder");
        Choice(actions,"Cambiar unidad",SelectHome,"Link");
      }
      var footer=new WrapPanel{Margin=new Thickness(0,16,0,0)};body.Children.Add(footer);
      Choice(footer,"Volver",WholeLibrary,"Link").Margin=new Thickness(0,12,24,0);
      if(home!=null)Choice(footer,"Usar el navegador",StartBrowserExport,"Link","external");
    }

    // Only the explicit browser route observes Downloads. Google still
    // controls sign-in, export and download. A new file cannot start an upload.
    Button BrowserControls(Action approve,Action pick) {
      Busy("En Takeout, pide el enlace por correo. Guarda los ZIP en Descargas.");
      var actions=new WrapPanel();
      body.Children.Insert(body.Children.Count-1,actions);
      var import=Choice(actions,"Importar",approve,"Primary");
      import.Visibility=Visibility.Collapsed;
      Choice(actions,"Elegir ZIP",pick,"Secondary","folder");
      Choice(actions,"Ver mis exportaciones",()=>SafeOpen("https://takeout.google.com/manage"),"Link","external");
      status.Text="Esperando la descarga…";
      return import;
    }
    void ShowBrowserOffer(Button import,int count) {
      var ready=count>0;
      import.Visibility=ready?Visibility.Visible:Visibility.Collapsed;
      if(ready)Ui.SetCaption(import,"Importar "+ZipCount(count));
      meter.Visibility=ready?Visibility.Collapsed:Visibility.Visible;
      Taskbar(ready?TaskbarItemProgressState.Paused:TaskbarItemProgressState.Indeterminate,ready?1:0);
      status.Text=ready?"Comprueba el total de ZIP en el correo de Google.":"Esperando la descarga…";
    }
    async Task<string[]> WaitForBrowser(MountedTakeout watch,DateTime until,CancellationToken token) {
      string offered=null;
      var quickUntil=DateTime.UtcNow.AddMinutes(1);
      var answer=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
      var import=BrowserControls(()=>{if(offered!=null)answer.TrySetResult(offered);},()=>answer.TrySetResult(null));
      while(DateTime.UtcNow<until) {
        token.ThrowIfCancellationRequested();
        var files=await Task.Run(()=>watch.Ready(DateTime.UtcNow,token),token);
        token.ThrowIfCancellationRequested();
        if(!answer.Task.IsCompleted) {
          var current=files==null?null:watch.Offer;
          if(current!=offered) {
            var first=offered==null;
            offered=current;
            ShowBrowserOffer(import,files==null?0:files.Length);
            if(first&&offered!=null&&WindowState==WindowState.Minimized&&Owner is ServerWindow)
              ((ServerWindow)Owner).ImportNotice("La copia de Google está lista para revisar.");
          }
          if(files==null)status.Text=watch.Count==0?"Esperando la descarga…":"Comprobando "+ZipCount(watch.Count)+"…";
          // An export can take days. Poll less frequently while idle. A button
          // click or cancellation still wakes the dialog immediately.
          var delay=DateTime.UtcNow<quickUntil||watch.Count>0&&files==null?3000:15000;
          await Task.WhenAny(answer.Task,Task.Delay(delay,token));
        }
        token.ThrowIfCancellationRequested();
        if(!answer.Task.IsCompleted)continue;
        var chosen=await answer.Task;
        if(chosen==null)return null;
        import.IsEnabled=false;
        var confirmed=await Task.Run(()=>watch.ConfirmBrowser(chosen,DateTime.UtcNow,token),token);
        if(confirmed!=null)return confirmed;
        // An additional ZIP may arrive between the last poll and the click.
        // Never extend a browser batch without showing the revised count.
        offered=null;ShowBrowserOffer(import,0);import.IsEnabled=true;
        answer=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
      }
      throw new StopImport("Cuando termine la descarga, pulsa «Buscar en Descargas».");
    }
    async void StartBrowserExport() {
      bool manual=false;
      string endpoint=prefs.LocalEndpoint;
      await Run("Preparando la descarga…",async token=>{
        using(var library=Client()) {
          await library.VerifyAccount(token);
          var watch=await Task.Run(()=>MountedTakeout.Browser(DownloadsDirectory(),DateTime.UtcNow,token),token);
          token.ThrowIfCancellationRequested();
          Open(GooglePhotos.TakeoutUrl);
          var until=DateTime.UtcNow.AddDays(7);
          var transfer=new ImmichImports.DriveTransfer(library);
          Func<Task<bool>> more=()=>Task.Run(()=>watch.MoreParts(token),token);
          while(true) {
            var paths=await WaitForBrowser(watch,until,token);
            token.ThrowIfCancellationRequested();
            if(paths==null){manual=true;return;}
            Busy("Ordenando tus fotos…");
            using(var photos=await Task.Run(()=>Takeout.Scan(paths,token,n=>Progress(n,0,"Leyendo fechas y álbumes"),true),token)) {
              if(!await SaveFromDrive(library,photos,endpoint,token,transfer,more))continue;
            }
            if(await more())continue;
            DriveResult(paths.Length);
            return;
          }
        }
      });
      if(manual&&operation==null){TakeoutGuide();PickZip();}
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
              if(!await SaveFromDrive(library,photos,endpoint,token,transfer,more,true)) {
                Busy("Comprobando los ZIP nuevos…");continue;
              }
            }
            Busy("Comprobando la copia…");
            if(await more()||await FollowDriveParts(paths.Length,more,token)) {
              Busy("Comprobando los ZIP nuevos…");
              continue;
            }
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
      var options=new WrapPanel{Margin=new Thickness(0,18,0,0)};body.Children.Add(options);
      Choice(options,"Usar Drive para ordenadores",CheckMountedDrive,"Link");
      Choice(options,"Usar el navegador",StartBrowserExport,"Link","external");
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

    async Task<DriveBatch> PickExport(GooglePhotos drive,Action follow,CancellationToken token) {
      Busy("Buscando la última copia en Google Drive…");
      var existing=await drive.LatestTakeout(token);
      if(existing!=null) {
        var when=existing.Created.ToLocalTime().ToString("d 'de' MMMM 'de' yyyy",CultureInfo.GetCultureInfo("es-ES"));
        var description=ZipCount(existing.Files.Length)+" · "+Backend.Size(existing.Bytes);
        if(await AskDrive("Copia del "+when,description+(existing.Complete?
          ". Comprueba el número de ZIP en el correo de Google.":". Todavía faltan partes de la copia."),
          existing.Complete?"Importar":"Esperar", "Crear otra copia",token)) {
          if(existing.Complete)return existing;
          follow();
          return await WaitForDrive(drive,existing,token,true);
        }
      }
      await AskDrive("Crear una copia","Elige «Añadir a Drive» y pulsa «Crear exportación». Necesitas espacio en Drive. Fotos la importará cuando esté lista.",
        "Abrir Google Takeout",null,token);
      token.ThrowIfCancellationRequested();
      Open(GooglePhotos.TakeoutUrl);
      follow();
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
        ImmichImports.DriveTransfer transfer,Func<Task<bool>> more,bool automatic=false) {
      if(photos.Photos.Count==0&&await more())return false;
      if(automatic&&photos.Photos.Count==0&&photos.HasPhotoSidecars) {
        // A part can contain only the JSON companions of files which are
        // still in transit. Reopen all parts together once those files arrive.
        Busy("Ya tenemos las fechas. Esperando las fotos de Google…");
        if(await DriveArrival.WaitForExtra(more,token,true))return false;
        throw new StopImport("Han llegado los datos, pero faltan las fotos. Comprueba los ZIP de Takeout.");
      }
      if(photos.Photos.Count==0)throw new StopImport("La copia no incluye Google Fotos. Selecciona Google Fotos en Takeout.");
      bool canWait=automatic;
      while(true) {
        // An export can take days. Verify both the local installation and
        // the account again after each pause before sending any bytes.
        await PairingClient.VerifyLibrary(prefs,endpoint);
        await library.VerifyAccount(token);
        Busy("Guardando en este PC…");
        report=new ImportReport();
        bool unpaired=false;
        Action pause=canWait?(Action)(()=>unpaired=true):null;
        var done=await Task.Run(()=>library.FromTakeout(photos,report,(n,name)=>Progress(n,photos.Photos.Count,name),
          token,transfer,more,pause),token);
        if(!unpaired)return done;
        if(await WaitForDates(more,token))return false;
        canWait=false;
      }
    }

    async Task<bool> WaitForDates(Func<Task<bool>> more,CancellationToken token) {
      // Originals with a known sidecar have already been saved. A user who
      // knows all ZIPs are present can skip just this wait, never validation.
      using(var waiting=CancellationTokenSource.CreateLinkedTokenSource(token)) {
        Busy("Esperando las fechas y ubicaciones de Google…");
        status.Text="Continuaremos a las "+DateTime.Now.AddMinutes(15).ToShortTimeString()+".";
        var skip=Choice(body,"Ya están todos los ZIP",()=>waiting.Cancel(),"Secondary");
        try {
          if(await DriveArrival.WaitForExtra(more,waiting.Token,true))return true;
        } catch(OperationCanceledException) when(waiting.IsCancellationRequested&&!token.IsCancellationRequested) {
          // A click can coincide with Drive returning a new revision.
        } finally {skip.IsEnabled=false;}
      }
      token.ThrowIfCancellationRequested();
      return await more();
    }
    void DriveSaved(int count) {
      Heading("Fotos guardadas en el PC",ZipCount(count)+" de Takeout. Deja esta ventana abierta una hora por si llega otro ZIP.");
      body.Children.Add(Ui.Body(report.Describe()));
      var actions=new WrapPanel();body.Children.Add(actions);
      Choice(actions,"Abrir Fotos",()=>SafeOpen(Backend.CanonicalEndpoint(prefs.LocalEndpoint)),"Primary","external");
      Choice(actions,"Cerrar",Close,"Link").IsCancel=true;
      if(!preview&&WindowState==WindowState.Minimized&&Owner is ServerWindow)
        ((ServerWindow)Owner).ImportNotice("Fotos guardadas en el PC");
    }

    // Only automatic Drive exports opt into this. Never watch the browser's
    // Downloads folder after the user has approved an explicit ZIP count.
    async Task<bool> FollowDriveParts(int count,Func<Task<bool>> more,CancellationToken token) {
      token.ThrowIfCancellationRequested();
      if(report.Failures!=0||report.Imported+report.Duplicates==0) {
        DriveResult(count);
        return false;
      }
      checkingRemainingParts=true;
      try {
        DriveSaved(count);
        if(await DriveArrival.WaitForExtra(more,token))return true;
        DriveResult(count,false);
        return false;
      } catch(Exception error) when(error is IOException||error is HttpRequestException||
        error is UnauthorizedAccessException||error is OperationCanceledException||error is TimeoutException) {
        token.ThrowIfCancellationRequested();
        Result("Fotos guardadas en el PC","No se pudo seguir comprobando Drive. Revisa el total de ZIP en el correo de Google.");
        return false;
      } finally {checkingRemainingParts=false;}
    }

    void DriveResult(int count,bool notify=true) {
      Result(report.Failures==0?"Importación terminada":"Importación con incidencias",
        ZipCount(count)+" de Takeout. Comprueba el total en el correo de Google.",notify);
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
              bool automatic=false;
              var batch=await PickExport(drive,()=>automatic=true,token);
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
                    if(!batch.HasMore(fresh))return false;
                    extra=fresh;
                    return true;
                  };
                  Busy("Ordenando tus fotos…");
                  using(var photos=await Task.Run(()=>Takeout.FromDrive(copies.Parts,token,n=>Progress(n,0,"Leyendo fechas y álbumes")),token)) {
                    await SaveFromDrive(library,photos,endpoint,token,transfer,more,automatic);
                  }
                  Busy("Comprobando la copia…");
                  if(extra==null&&!await more()) {
                    if(!automatic) {DriveResult(batch.Files.Length);return;}
                    if(!await FollowDriveParts(batch.Files.Length,more,token))return;
                  }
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
