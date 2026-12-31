using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace InhousePhotos {
  public sealed partial class ServerWindow {
    readonly Brush good=Ui.Good;
    readonly Brush surface=Ui.Surface;
    readonly Brush divider=Ui.Hairline;
    bool? lastLocal, lastEndpoint, lastVerified, lastHasPhotos;
    string ReadyTitle {get{return lastHasPhotos==true?"Tus fotos están en este PC":
      lastHasPhotos==false?"Todo listo para tus fotos":"Tu biblioteca está en este PC";}}
    void ReadyButton(Button button) {
      if(lastHasPhotos==false)Ui.SetCaption(button,"Conectar móvil","phone");
      else Ui.SetCaption(button,"Abrir Fotos","external");
    }
    DateTime lastHealthCheck=DateTime.MinValue;
    int overviewGeneration;
    int connectGeneration;
    string backupProgressText;
    TextBlock backupProgressView;
    Action<string> backupProgressStage;

    void SetBackupProgress(string text) {
      backupProgressText=text;
      // The Copias page shows progress in its own hero; elsewhere it uses the notice.
      notice.Text=page=="Protección"&&backupProgressView!=null?"":text;
      if(page=="Protección"&&backupProgressView!=null)backupProgressView.Text=text;
      if(page=="Protección"&&backupProgressStage!=null)backupProgressStage(text);
    }

    Task RenderManagedPage() {
      switch(page) {
        case "Inicio": return RenderOverview();
        case "Protección": return RenderBackupPage();
        case "Discos": return RenderStoragePage();
        case "Conectar": return RenderConnectPage();
        case "Configuración": return RenderSettingsPage();
        default: page="Inicio";return RenderOverview();
      }
    }

    Border Panel(Panel inside) {
      return new Border {Background=Brushes.Transparent,BorderThickness=new Thickness(0),Padding=new Thickness(0),
        Margin=new Thickness(0,0,0,8),Child=inside};
    }
    StackPanel Column() {return new StackPanel{Orientation=Orientation.Vertical};}
    static bool Horizontal(Panel host){var stack=host as StackPanel;return stack!=null&&stack.Orientation==Orientation.Horizontal;}
    Button PlaceAction(Panel host,string caption,Func<Task> task,bool primary=false,string icon=null) {
      var button=Action(caption,task,primary,icon);
      content.Children.Remove(button);
      button.Margin=Horizontal(host)?new Thickness(0,0,8,0):new Thickness(0,16,8,0);
      host.Children.Add(button);
      return button;
    }
    Button PlaceLink(Panel host,string caption,Func<Task> task,string icon=null) {
      var button=PlaceAction(host,caption,task,false,icon);
      Ui.SetStyle(button,"Link");
      button.Margin=Horizontal(host)?new Thickness(0,0,16,0):new Thickness(0,8,0,0);
      return button;
    }
    TextBlock Fine(string text,Brush color=null) {var block=Ui.Text(text,Ui.BodySize,color??muted);block.Margin=new Thickness(0,0,0,8);return block;}
    Task GoTo(string target) {page=target;return Render();}
    string DateLabel(string iso) {
      DateTime value;
      return DateTime.TryParse(iso,out value)?value.ToLocalTime().ToString("dd MMM yyyy · HH:mm"):"Fecha no disponible";
    }
    bool BackupAtSelectedDestination(FullBackupStatus backup) {
      if(backup==null||!backup.HasCompletedRecord||String.IsNullOrWhiteSpace(backup.BackupFolder)||
         String.IsNullOrWhiteSpace(prefs.BackupDestination))return false;
      try {
        var selected=Path.GetFullPath(Path.Combine(prefs.BackupDestination,"Inhouse Photos backup")).TrimEnd('\\');
        var completed=Path.GetFullPath(backup.BackupFolder).TrimEnd('\\');
        return String.Equals(selected,completed,StringComparison.OrdinalIgnoreCase);
      } catch {return false;}
    }
    DiskInfo LibraryDisk() {
      if(sampleLibrary)return new DiskInfo{Root=@"D:\",Name="Fotos",Total=2000000000000L,Free=1280000000000L};
      var root=Path.GetPathRoot(Backend.Library(prefs));
      return Backend.Disks().FirstOrDefault(d=>String.Equals(d.Root,root,StringComparison.OrdinalIgnoreCase));
    }
    bool LowSpace(DiskInfo disk) {
      return disk!=null && disk.Free<Math.Max(50L*1024*1024*1024,disk.Total/10);
    }
    bool LocalOnlyEndpoint(string value) {
      Uri address;
      return Uri.TryCreate(value,UriKind.Absolute,out address)&&address.IsLoopback;
    }

    // Small status pill: a dot and a short label on a tint of the same tone.
    Border Pill(string text,Tone tone) {
      var ink=tone==Tone.Good?Ui.Good:tone==Tone.Attention?Ui.Accent:tone==Tone.Critical?Ui.Critical:(Brush)Ui.Ink2;
      var tint=tone==Tone.Good?Ui.GoodTint:tone==Tone.Attention?Ui.AccentTint:tone==Tone.Critical?Ui.CriticalTint:(Brush)Ui.NeutralTint;
      var row=new StackPanel{Orientation=Orientation.Horizontal};
      row.Children.Add(new System.Windows.Shapes.Ellipse{Width=6,Height=6,Fill=ink,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)});
      var label=Ui.Text(text,Ui.CaptionSize,ink,true);label.TextWrapping=TextWrapping.NoWrap;row.Children.Add(label);
      return new Border{Background=tint,CornerRadius=new CornerRadius(10),Padding=new Thickness(8,2,10,2),Child=row,
        HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,0,0,10)};
    }
    void Divide(){content.Children.Add(Ui.Divider(new Thickness(0)));}

    // Wire a non-standard button (a whole list row) through the same guard as Action.
    void Wire(Button button,Func<Task> task) {
      button.Click+=async(s,e)=>{if(busy||SystemUpdates.BlocksOperations(prefs)||RuntimeUpdates.BlocksOperations(prefs)){notice.Text="Espera a que termine o se recupere la actualización actual.";return;}busy=true;button.IsEnabled=false;notice.Text="Trabajando…";try{await task();if(notice.Text=="Trabajando…")notice.Text="";}catch(Exception ex){notice.Text=ex.Message;}finally{busy=false;button.IsEnabled=true;}};
    }
    // Overview row that opens another page: whole row is one focusable target.
    Ui.Row NavigationRow(string icon,string title,string detail,string value,Brush valueColor,string target) {
      var row=Ui.ListRow(icon,title,detail);
      var valueText=Ui.Text(value,Ui.BodySize,valueColor??Ui.Ink,true);valueText.TextWrapping=TextWrapping.NoWrap;valueText.VerticalAlignment=VerticalAlignment.Center;
      row.Trailing.Children.Add(valueText);
      var chevron=Ui.Icon("chevron",16,Ui.Ink3);chevron.Margin=new Thickness(12,0,0,0);chevron.VerticalAlignment=VerticalAlignment.Center;row.Trailing.Children.Add(chevron);
      var button=new Button{Style=Ui.StyleOf("Row"),Content=row.Root};
      AutomationProperties.SetName(button,title+": "+value);AutomationProperties.SetHelpText(button,detail??"");
      Wire(button,()=>GoTo(target));
      content.Children.Add(button);
      return row;
    }

    // USB device detection and USB network readiness are different facts. Keep
    // both visible, and update this section rather than rebuilding the page.
    // In particular, a charging/MTP phone must never be labelled ready to upload.
    void RenderUsbConnection(string address=null) {
      var usb=Column();
      var options=new Expander{Header="Conexión por USB",Content=usb,Margin=new Thickness(0,12,0,0)};
      content.Children.Add(options);
      var parts=Ui.ListRow("usb","Detectando el móvil…","Conecta un móvil con un cable de datos. Se detectará automáticamente.");
      var section=parts.Root;var body=parts.Body;var title=parts.Heading;var detail=parts.Detail;var cableIcon=parts.Icon;
      var next=Fine("");next.Margin=new Thickness(0,4,0,0);next.Visibility=Visibility.Collapsed;body.Children.Add(next);
      var network=Fine("");network.Margin=new Thickness(0,4,0,0);network.Visibility=Visibility.Collapsed;body.Children.Add(network);
      var activity=Fine("");activity.Margin=new Thickness(0,6,0,0);activity.Visibility=Visibility.Collapsed;body.Children.Add(activity);
      var prepare=Ui.Button("Preparar red USB");prepare.Visibility=Visibility.Collapsed;prepare.Margin=new Thickness(0,0,12,0);
      AutomationProperties.SetName(prepare,"Preparar la red del móvil detectado por USB");parts.Trailing.Children.Add(prepare);
      var check=Ui.Button("Volver a detectar","Link");parts.Trailing.Children.Add(check);
      usb.Children.Add(section);
      if(!String.IsNullOrEmpty(address))
        PlaceLink(usb,"Ver conexión en la web",()=>{Open(address+"/descargas/servidor/");return Task.CompletedTask;},"external");
      var monitor=UsbDeviceMonitor.Current;string lastSignature=null;bool preparing=false;
      void Update() {
        if(!content.Children.Contains(options))return;
        var status=monitor.Snapshot;
        var signature=status.State+"|"+status.Title+"|"+status.Message+"|"+status.Action+"|"+status.DeviceName+"|"+status.LinkMbps+"|"+status.CanPrepare;
        title.Text=status.Title;detail.Text=status.Message;detail.Visibility=String.IsNullOrWhiteSpace(detail.Text)?Visibility.Collapsed:Visibility.Visible;
        title.Foreground=status.State=="ready"?good:Ui.Ink;
        Ui.IconPath(cableIcon).Stroke=status.State=="ready"?good:status.Connected?Ui.Ink:Ui.Ink3;
        next.Text=status.Action=="Volver a comprobar"||status.Action=="Preparar conexión USB"?"":status.Action??"";
        next.Visibility=String.IsNullOrWhiteSpace(next.Text)?Visibility.Collapsed:Visibility.Visible;
        network.Text=status.State=="ready"?"Red por cable disponible"+(status.LinkMbps>0?" · enlace de "+status.LinkMbps+" Mbps":""):"";
        network.Visibility=String.IsNullOrWhiteSpace(network.Text)?Visibility.Collapsed:Visibility.Visible;
        prepare.Visibility=status.CanPrepare&&status.NeedsPreparation?Visibility.Visible:Visibility.Collapsed;
        prepare.IsEnabled=status.CanPrepare&&status.NeedsPreparation&&!preparing;
        // No-device is already watched automatically. Reserve a manual retry
        // for a connected phone or a failed detection, not a required step.
        check.Visibility=status.Connected||status.State=="detection_unavailable"?Visibility.Visible:Visibility.Collapsed;
        check.IsEnabled=!preparing&&status.State!="checking";
        if(lastSignature!=null&&lastSignature!=signature&&!DisableTransitions&&SystemParameters.ClientAreaAnimation)
          body.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0.65,1,new Duration(TimeSpan.FromMilliseconds(140))){FillBehavior=FillBehavior.Stop});
        lastSignature=signature;
      }
      EventHandler changed=(s,e)=>{
        if(Dispatcher.HasShutdownStarted)return;
        try{Dispatcher.BeginInvoke(new Action(Update));}catch(InvalidOperationException){}
      };
      bool listening=false;
      section.Loaded+=(s,e)=>{if(!listening){monitor.Changed+=changed;listening=true;}Update();};
      section.Unloaded+=(s,e)=>{if(listening){monitor.Changed-=changed;listening=false;}};
      check.Click+=(s,e)=>monitor.Refresh();
      prepare.Click+=async(s,e)=>{
        if(busy||monitorBusy||updatingManager||SystemUpdates.BlocksOperations(prefs)||RuntimeUpdates.BlocksOperations(prefs)){activity.Text="Espera a que termine la operación actual antes de preparar la red USB.";activity.Foreground=accent;activity.Visibility=Visibility.Visible;return;}
        if(!monitor.Snapshot.CanPrepare){monitor.Refresh();Update();return;}
        if(!Confirm("El móvil ya está detectado. Se preparará únicamente su conexión de red USB para que el PC mantenga Internet por Ethernet o Wi-Fi. No se cambiarán DNS, fotos ni la red habitual. Windows pedirá permiso de administrador. ¿Preparar esta red USB?"))return;
        busy=true;preparing=true;prepare.IsEnabled=false;check.IsEnabled=false;
        activity.Text="Preparando la red USB…";activity.Foreground=muted;activity.Visibility=Visibility.Visible;
        try {
          await UsbNetworkSafety.PrepareWithConsent();
          activity.Text="Red USB preparada. Mantén Inhouse Photos abierto en el móvil para subir por cable.";activity.Foreground=good;
          await RefreshLocalRoutes();monitor.Refresh();
        }catch(Exception ex){activity.Text=ex.Message;activity.Foreground=accent;}
        finally{busy=false;preparing=false;Update();}
      };
      Update();
    }
    ProgressBar SpaceBar(long total,long free,bool low=false) {
      var bar=new ProgressBar{Minimum=0,Maximum=Math.Max(1,total),Value=Math.Max(0,Math.Min(total,total-free)),Height=4,
        Foreground=low?Ui.Critical:Ui.Accent};
      AutomationProperties.SetName(bar,"Espacio usado");
      return bar;
    }

    Task RenderOverview() {

      var disk=default(DiskInfo);
      string diskIssue=null;
      try {disk=LibraryDisk();if(disk==null)diskIssue="No se encuentra el disco de tu biblioteca.";}
      catch(Exception ex){diskIssue=ex.Message;}

      var hero=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,6,0,42)};
      var scene=new Grid{Width=176,Height=128,HorizontalAlignment=HorizontalAlignment.Center};
      scene.Children.Add(Welcome.Illustration(false));
      var mark=new Ui.StatusMark(46);
      mark.Set(diskIssue!=null?Tone.Attention:lastLocal==true?(lastVerified==true?Tone.Good:lastVerified==false?Tone.Attention:Tone.Busy):lastLocal==false?Tone.Attention:Tone.Busy);
      scene.Children.Add(new Border{CornerRadius=new CornerRadius(29),Background=Ui.Surface,Padding=new Thickness(4),Child=mark,
        HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom});
      hero.Children.Add(scene);
      var state=Ui.Display(diskIssue!=null?"Conecta el disco de tus fotos":lastLocal==true&&lastVerified==true?ReadyTitle:lastLocal==false?"Tu biblioteca está en pausa":lastVerified==false?"Comprueba tu biblioteca":"Comprobando tu biblioteca…");
      state.TextAlignment=TextAlignment.Center;state.Margin=new Thickness(0,18,0,24);
      AutomationProperties.SetLiveSetting(state,AutomationLiveSetting.Polite);
      hero.Children.Add(state);
      var actionHost=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center};
      hero.Children.Add(actionHost);
      var mainAction=PlaceAction(actionHost,"Comprobar servidor",async()=>{
        if(diskIssue!=null)await GoTo("Discos");
        else if(!lastLocal.HasValue||!lastVerified.HasValue){lastHealthCheck=DateTime.MinValue;await Render();}
        else if(lastVerified==false){await Backend.ReverifyExisting(prefs,text=>Dispatcher.Invoke(()=>notice.Text=text));lastVerified=true;lastHealthCheck=DateTime.MinValue;await Render();}
        else if(lastLocal!=true){await Backend.StartManaged(prefs,text=>Dispatcher.Invoke(()=>notice.Text=text));lastLocal=true;lastHealthCheck=DateTime.MinValue;await Render();}
        else if(lastHasPhotos==false)await GoTo("Conectar");
        else await OpenPhotos();
      },true);
      mainAction.Margin=new Thickness(0);mainAction.MinHeight=48;mainAction.FontSize=16;mainAction.Padding=new Thickness(26,0,26,0);
      if(diskIssue!=null)Ui.SetCaption(mainAction,"Ver almacenamiento");
      else if(lastVerified==false)Ui.SetCaption(mainAction,"Volver a verificar");
      else if(lastLocal==true&&lastVerified==true)ReadyButton(mainAction);
      else if(lastLocal==false)Ui.SetCaption(mainAction,"Reanudar");
      else mainAction.Visibility=Visibility.Collapsed;
      var browse=PlaceLink(actionHost,"Abrir Fotos",OpenPhotos,"external");
      browse.HorizontalAlignment=HorizontalAlignment.Center;
      browse.Visibility=diskIssue==null&&lastLocal==true&&lastVerified==true&&lastHasPhotos==false
        ?Visibility.Visible:Visibility.Collapsed;
      if(!sampleLibrary)try {
        var login=LocalAccount.Read(prefs.Installation);
        if(login!=null&&login.Project==prefs.ProjectName) {
          var show=PlaceLink(actionHost,"Mis datos de acceso",()=>{ShowLocalAccount(login);return Task.CompletedTask;});
          show.HorizontalAlignment=HorizontalAlignment.Center;show.Margin=new Thickness(0,10,0,0);
        }
      } catch { /* Account recovery remains available in Settings. */ }
      content.Children.Add(hero);
      var storage=NavigationRow("drive",disk==null?"Almacenamiento":"Disco "+disk.Root.TrimEnd('\\'),null,
        disk==null?"Sin conexión":Backend.Size(disk.Free)+" libres",disk!=null&&LowSpace(disk)?Ui.Critical:Ui.Ink2,"Discos");
      storage.Root.ToolTip=diskIssue??(disk==null?"":Backend.Size(disk.Total)+" en total");
      if(disk!=null) {
        var meter=SpaceBar(disk.Total,disk.Free,LowSpace(disk));meter.Margin=new Thickness(0,9,18,2);
        storage.Body.Children.Add(meter);
      }
      Divide();

      var backup=Backend.ReadFullBackupStatus(prefs);
      var backupAtSelectedDestination=BackupAtSelectedDestination(backup);
      var schedule=Backend.ReadBackupSchedule();
      DateTime completed;
      var backupOld=backup.FilesPresent&&DateTime.TryParse(backup.CompletedUtc,out completed)&&
        DateTime.UtcNow-completed.ToUniversalTime()>TimeSpan.FromDays(8);
      var backupValue=String.IsNullOrWhiteSpace(prefs.BackupDestination)?"No configurada":
        backup.HasCompletedRecord&&!backupAtSelectedDestination?"Pendiente en esta unidad":
        backup.FilesPresent?(backupOld?"Conviene renovarla":"Copia disponible"):
        backup.HasCompletedRecord?"Disco no disponible":"Pendiente de crear";
      var backupHealthy=backupAtSelectedDestination&&backup.FilesPresent&&!backupOld;
      string backupDetail=null;
      if(!String.IsNullOrWhiteSpace(schedule.LastError)){
        backupDetail=schedule.LastError;backupValue="Revisar";backupHealthy=false;
      } else if(backupHealthy)backupValue=DateLabel(backup.CompletedUtc);
      NavigationRow(backupHealthy?"check":"shield","Copia en otro disco",backupDetail,backupValue,
        backupHealthy?good:!String.IsNullOrEmpty(backupDetail)?Ui.Critical:Ui.Ink2,"Protección");
      var generation=++overviewGeneration;
      if(!sampleLibrary)RefreshOverviewHealth(generation,state,mark,mainAction,browse,diskIssue==null);
      return Task.FromResult(0);
    }

    async Task<bool?> LibraryHasPhotos() {
      // Only called for an already verified local installation. A missing or
      // expired session leaves a neutral title and never forces a login.
      try {
        var session=PairingClient.LoadSession(prefs);
        if(session==null)return null;
        using(var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(3)))
        using(var library=new ImmichImports(prefs.LocalEndpoint,session.AccessToken,
          prefs.Installation+"|"+prefs.ProjectName,PickerConfiguration.DirectoryPath,null)) {
          return await library.HasPhotos(deadline.Token);
        }
      } catch {return null;}
    }

    async void RefreshOverviewHealth(int generation,TextBlock state,Ui.StatusMark mark,Button action,Button browse,bool diskReady) {
      if(DateTime.UtcNow-lastHealthCheck<TimeSpan.FromSeconds(20)&&lastLocal.HasValue&&lastEndpoint.HasValue&&lastVerified.HasValue)return;
      try {
        var localTask=Backend.Ping(prefs.LocalEndpoint);
        var remoteTask=String.IsNullOrWhiteSpace(prefs.Endpoint)||LocalOnlyEndpoint(prefs.Endpoint)?Task.FromResult(false):Backend.Ping(prefs.Endpoint);
        var local=await localTask;var remote=await remoteTask;
        var verified=true;
        if(local)try {
          Backend.ValidateManagedConfiguration(prefs);
          var receipt=Backend.Json.Deserialize<AdoptionReceipt>(File.ReadAllText(prefs.ReceiptPath));
          Backend.AssertManagedIdentity(prefs,receipt.Containers,await Backend.InspectServer(prefs));
        }catch {verified=false;}
        if(generation!=overviewGeneration||page!="Inicio")return;
        var hasPhotos=diskReady&&local&&verified?await LibraryHasPhotos():null;
        if(generation!=overviewGeneration||page!="Inicio")return;
        lastHasPhotos=hasPhotos;
        browse.Visibility=lastHasPhotos==false?Visibility.Visible:Visibility.Collapsed;
        lastLocal=local;lastEndpoint=remote;lastVerified=verified;lastHealthCheck=DateTime.UtcNow;
        state.Text=!diskReady?"Conecta el disco de tus fotos":local?(verified?ReadyTitle:"Comprueba tu biblioteca"):"Tu biblioteca está en pausa";
        mark.Set(diskReady&&local&&verified?Tone.Good:Tone.Attention);
        action.Visibility=Visibility.Visible;
        if(!diskReady)Ui.SetCaption(action,"Ver almacenamiento");
        else if(local&&verified)ReadyButton(action);
        else Ui.SetCaption(action,local?"Volver a verificar":"Reanudar");
      } catch {if(generation==overviewGeneration&&page=="Inicio"&&diskReady){state.Text="No se pudo comprobar la biblioteca";mark.Set(Tone.Attention);browse.Visibility=Visibility.Collapsed;lastHasPhotos=null;lastLocal=null;action.Visibility=Visibility.Visible;Ui.SetCaption(action,"Reintentar");}}
    }

    Task RenderBackupPage() {
      var backup=Backend.ReadFullBackupStatus(prefs);
      var backupAtSelectedDestination=BackupAtSelectedDestination(backup);
      var noDestination=String.IsNullOrWhiteSpace(prefs.BackupDestination);
      DateTime completed;
      var backupOld=backup.FilesPresent&&DateTime.TryParse(backup.CompletedUtc,out completed)&&
        DateTime.UtcNow-completed.ToUniversalTime()>TimeSpan.FromDays(8);

      var schedule=Backend.ReadBackupSchedule();
      async Task ChooseBackupDrive() {
        var path=FolderPicker.Choose(this,"Elige otro disco para la copia");if(path==null)return;
        Backend.ValidateBackup(Backend.Library(prefs),path);
        var previous=prefs.BackupDestination;
        try {prefs.BackupDestination=path;Backend.Save(prefs);}
        catch {prefs.BackupDestination=previous;throw;}
        await Render();
        notice.Text="";
      }
      // Keep a previous backup or a broken schedule visible, even if the
      // selected drive has gone away. A first-time visitor has one decision.
      if(noDestination&&!backup.HasCompletedRecord&&!schedule.Enabled&&backupCancellation==null) {
        WelcomeHeading("Guarda una segunda copia",Welcome.BackupIllustration());
        var hint=Ui.Secondary("Conecta otro disco para copiar tus fotos y vídeos.");
        hint.TextAlignment=TextAlignment.Center;content.Children.Add(hint);
        WelcomeAction(content,"Elegir disco",ChooseBackupDrive,true);
        pageScroll.VerticalAlignment=VerticalAlignment.Center;
        return Task.CompletedTask;
      }

      Heading("Copias de seguridad",null);
      // Hero: the cloud, the state in one line, and the page's primary action.
      var hero=new Grid{Margin=new Thickness(0,0,0,8)};
      hero.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
      hero.ColumnDefinitions.Add(new ColumnDefinition());
      var cloud=new Ui.BackupCloud{VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,-8,0,0)};hero.Children.Add(cloud);
      var words=new StackPanel{Margin=new Thickness(16,8,0,0)};Grid.SetColumn(words,1);hero.Children.Add(words);
      var restingState=backup.HasCompletedRecord&&!backupAtSelectedDestination?
        backup.FilesPresent?"Copia anterior disponible":"Copia anterior no disponible":
        backup.FilesPresent?"Copia disponible":backup.HasCompletedRecord?"Disco de copia no disponible":"Tu primera copia";
      var restingCloud=noDestination&&!backup.HasCompletedRecord?Ui.CloudState.Off:
        backup.FilesPresent&&backupAtSelectedDestination&&!backupOld?Ui.CloudState.Done:
        backup.HasCompletedRecord?Ui.CloudState.Attention:Ui.CloudState.Idle;
      var stateText=Ui.Title(restingState);words.Children.Add(stateText);
      var facts=Column();words.Children.Add(facts);
      if(backup.HasCompletedRecord){
        var when=Ui.Secondary("Terminó el "+DateLabel(backup.CompletedUtc));when.Margin=new Thickness(0,2,0,0);facts.Children.Add(when);
        var folder=Ui.Caption(backup.BackupFolder);folder.Margin=new Thickness(0,2,0,0);folder.TextTrimming=TextTrimming.CharacterEllipsis;folder.TextWrapping=TextWrapping.NoWrap;folder.ToolTip=backup.BackupFolder;facts.Children.Add(folder);
        if(!backupAtSelectedDestination){var pending=Ui.Text("Queda pendiente copiar al nuevo disco.",Ui.BodySize,accent);pending.Margin=new Thickness(0,6,0,0);facts.Children.Add(pending);}
      } else {var none=Ui.Secondary(noDestination?"Elige otro disco.":"Incluye fotos, vídeos y datos de tu biblioteca.");none.Margin=new Thickness(0,2,0,0);facts.Children.Add(none);}

      // Live progress, visible only while a copy runs.
      var progress=Ui.Secondary(backupProgressText??"Copia en curso…");progress.Margin=new Thickness(0,2,0,0);
      AutomationProperties.SetLiveSetting(progress,AutomationLiveSetting.Polite);
      backupProgressView=progress;words.Children.Add(progress);
      var stageNames=new[]{"Base de datos","Fotos y vídeos","Comprobación"};
      var stages=new WrapPanel{Margin=new Thickness(0,14,0,0)};
      var stageMarks=new Ui.StepMarker[3];var stageLabels=new TextBlock[3];
      for(var i=0;i<3;i++){
        if(i>0)stages.Children.Add(new Border{Width=24,Height=1,Background=Ui.Stroke,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,10,0)});
        stageMarks[i]=new Ui.StepMarker(i+1,20);stages.Children.Add(stageMarks[i]);
        stageLabels[i]=Ui.Text(stageNames[i],Ui.BodySize,Ui.Ink2);stageLabels[i].TextWrapping=TextWrapping.NoWrap;stageLabels[i].VerticalAlignment=VerticalAlignment.Center;stageLabels[i].Margin=new Thickness(8,0,0,0);
        stages.Children.Add(stageLabels[i]);
      }
      if(!noDestination)words.Children.Add(stages);
      backupProgressStage=text=>{
        var index=text==null?-1:text.Contains("1 de 3")?0:text.Contains("2 de 3")?1:text.Contains("3 de 3")?2:-1;
        for(var i=0;i<3;i++){
          stageMarks[i].Set(index<0?Ui.StepState.Pending:i<index?Ui.StepState.Done:i==index?Ui.StepState.Current:Ui.StepState.Pending);
          stageLabels[i].Foreground=index>=0&&i<=index?Ui.Ink:Ui.Ink2;
        }
      };
      var actions=new WrapPanel{Margin=new Thickness(0,10,0,0)};words.Children.Add(actions);
      var cancel=Ui.Button("Detener copia");cancel.Margin=new Thickness(0,0,8,0);
      cancel.Click+=(s,e)=>{if(backupCancellation!=null){backupCancellation.Cancel();SetBackupProgress("Deteniendo la copia. Se conservarán los archivos ya copiados.");}};
      Button create=null,changeDrive=null,changeSchedule=null;
      void ShowRunning(bool running){
        cloud.Set(running?Ui.CloudState.Copying:restingCloud);
        stateText.Text=running?"Copiando tu biblioteca":restingState;
        facts.Visibility=running?Visibility.Collapsed:Visibility.Visible;
        progress.Visibility=running?Visibility.Visible:Visibility.Collapsed;
        stages.Visibility=running?Visibility.Visible:Visibility.Collapsed;
        cancel.Visibility=running?Visibility.Visible:Visibility.Collapsed;
        if(create!=null)create.Visibility=running?Visibility.Collapsed:Visibility.Visible;
        changeDrive.Visibility=changeSchedule.Visibility=running?Visibility.Collapsed:Visibility.Visible;
        backupProgressStage(running?backupProgressText:null);
      }
      if(!noDestination) {
        create=PlaceAction(actions,"Crear copia",async()=>{
          if(!Confirm("¿Copiar la biblioteca en "+prefs.BackupDestination+"?\n\nLos archivos que ya hay en el disco se conservarán. Evita editar fotos durante la copia."))return;
          backupCancellation=new CancellationTokenSource();ShowRunning(true);
          try {var result=await Backend.Backup(prefs,text=>Dispatcher.Invoke(()=>SetBackupProgress(text)),backupCancellation.Token);
            var scheduleUpdated=true;
            try{Backend.RecordManualBackupSuccessForSchedule();}catch{scheduleUpdated=false;}
            notice.Text="Copia terminada en "+result+". No se ha probado una restauración."+
              (scheduleUpdated?"":" Revisa la fecha de la próxima copia automática.");
          } finally {backupCancellation.Dispose();backupCancellation=null;backupProgressText=null;await Render();}
        },true);
        create.IsEnabled=backupCancellation==null;
      }
      actions.Children.Add(cancel);
      if(backup.FilesPresent)PlaceLink(actions,"Abrir carpeta",()=>{
        Process.Start(new ProcessStartInfo(backup.BackupFolder){UseShellExecute=true});return Task.FromResult(0);
      },"external").Margin=new Thickness(8,0,0,0);
      content.Children.Add(hero);

      Divide();
      var target=Ui.ListRow("drive","Disco de copia",noDestination?"Sin elegir":prefs.BackupDestination);
      target.Detail.ToolTip=prefs.BackupDestination;target.Detail.TextWrapping=TextWrapping.NoWrap;
      target.Detail.TextTrimming=TextTrimming.CharacterEllipsis;content.Children.Add(target.Root);
      changeDrive=PlaceAction(target.Trailing,noDestination?"Elegir disco":"Cambiar",ChooseBackupDrive,noDestination);
      changeDrive.Margin=new Thickness(0);
      Divide();
      var weekly=Ui.ListRow("calendar","Copia semanal",schedule.Enabled?
        "Próxima copia · "+DateLabel(schedule.NextDueUtc):"Desactivada");
      if(!String.IsNullOrWhiteSpace(schedule.LastError)){var problem=Ui.Text("Último problema: "+schedule.LastError,Ui.BodySize,accent);problem.Margin=new Thickness(0,4,0,0);weekly.Body.Children.Add(problem);}
      content.Children.Add(weekly.Root);
      changeSchedule=PlaceAction(weekly.Trailing,schedule.Enabled?"Desactivar":"Activar",async()=>{
        if(schedule.Enabled){Backend.SetBackupScheduleEnabled(false);await Render();notice.Text="Copia semanal desactivada.";return;}
        if(String.IsNullOrWhiteSpace(prefs.BackupDestination))throw new IOException("Elige primero otra unidad para la copia.");
        if(!await Startup.IsEnabled()){
          if(!Confirm("La copia semanal necesita que el gestor se inicie con Windows. ¿Activar también el inicio automático?"))return;
          await Startup.SetEnabled(prefs,true);
        }
        Backend.SetBackupScheduleEnabled(true);await Render();notice.Text="Copia semanal activada.";
      });
      AutomationProperties.SetName(changeSchedule,schedule.Enabled?"Desactivar copia semanal":"Activar copia semanal");
      changeSchedule.Margin=new Thickness(0);
      changeSchedule.IsEnabled=schedule.Enabled||!String.IsNullOrWhiteSpace(prefs.BackupDestination);

      ShowRunning(backupCancellation!=null);
      var info=Ui.Secondary("Las copias añaden archivos sin borrar los que ya hay. El PC debe estar encendido. La comprobación revisa los archivos, sin restaurarlos.");
      content.Children.Add(new Expander{Header="Cómo funcionan las copias",Content=info,Margin=new Thickness(0,8,0,0)});
      return Task.FromResult(0);
    }

    Task RenderStoragePage() {
      Heading("Almacenamiento",null);
      try {
        var disk=LibraryDisk();
        if(disk==null)throw new IOException("El disco de la biblioteca no está disponible.");
        var low=LowSpace(disk);
        var summary=new Grid();
        summary.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(40)});summary.ColumnDefinitions.Add(new ColumnDefinition());summary.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var driveIcon=Ui.Icon("drive",24,Ui.Ink2);driveIcon.VerticalAlignment=VerticalAlignment.Top;driveIcon.HorizontalAlignment=HorizontalAlignment.Left;driveIcon.Margin=new Thickness(0,2,0,0);summary.Children.Add(driveIcon);
        var names=new StackPanel();Grid.SetColumn(names,1);summary.Children.Add(names);
        names.Children.Add(Ui.Title("Disco "+disk.Root.TrimEnd('\\')));
        var role=Ui.Secondary("Guarda tu biblioteca de fotos");role.Margin=new Thickness(0,2,0,0);names.Children.Add(role);
        var free=Ui.Text(Backend.Size(disk.Free)+" libres",Ui.TitleSize,low?accent:Ui.Ink,true);free.TextWrapping=TextWrapping.NoWrap;free.VerticalAlignment=VerticalAlignment.Top;
        Grid.SetColumn(free,2);summary.Children.Add(free);
        content.Children.Add(summary);
        var bar=SpaceBar(disk.Total,disk.Free,low);bar.Height=6;bar.Margin=new Thickness(40,20,0,8);content.Children.Add(bar);
        var scale=new Grid{Margin=new Thickness(40,0,0,0)};
        var used=Math.Max(0,disk.Total-disk.Free);
        var usedText=Ui.Caption(Backend.Size(used)+" usados");scale.Children.Add(usedText);
        var totalText=Ui.Caption(Backend.Size(disk.Total)+" en total");totalText.HorizontalAlignment=HorizontalAlignment.Right;scale.Children.Add(totalText);
        content.Children.Add(scale);
        if(low){var warning=Ui.Text("Queda poco espacio. Amplía el disco antes de seguir subiendo fotos.",Ui.BodySize,accent);warning.Margin=new Thickness(40,12,0,0);content.Children.Add(warning);}
      }catch(Exception ex){content.Children.Add(EmptyState("drive",Tone.Attention,"Disco no disponible",ex.Message));}

      Rule();
      if(!String.IsNullOrWhiteSpace(prefs.BackupDestination)) {
        Ui.Row copy;
        try {var drive=new DriveInfo(Path.GetPathRoot(prefs.BackupDestination));
          copy=Ui.ListRow("drive",prefs.BackupDestination,drive.IsReady?null:"Conecta el disco antes de hacer una copia.");
          var state=Ui.Text(drive.IsReady?Backend.Size(drive.AvailableFreeSpace)+" libres":"No está conectado",Ui.BodySize,drive.IsReady?Ui.Ink:accent,true);
          state.TextWrapping=TextWrapping.NoWrap;copy.Trailing.Children.Add(state);}
        catch {copy=Ui.ListRow("drive",prefs.BackupDestination,"Conecta el disco antes de hacer una copia.");
          var state=Ui.Text("No está conectado",Ui.BodySize,accent,true);state.TextWrapping=TextWrapping.NoWrap;copy.Trailing.Children.Add(state);}
        content.Children.Add(copy.Root);
      } else {
        var copy=Ui.ListRow("shield","Copia en otro disco","Sin configurar");
        content.Children.Add(copy.Root);
        PlaceAction(copy.Trailing,"Configurar",()=>GoTo("Protección"),false,"arrow").Margin=new Thickness(0);
      }
      var advanced=Column();
      var explain=Ui.Secondary("Un espejo o RAID no sustituye una copia en otro disco.");explain.Margin=new Thickness(0,0,0,12);advanced.Children.Add(explain);
      var advancedActions=new StackPanel{Orientation=Orientation.Horizontal};advanced.Children.Add(advancedActions);
      var inventory=Column();inventory.Margin=new Thickness(0,12,0,0);advanced.Children.Add(inventory);
      PlaceAction(advancedActions,"Ver todos los discos",async()=>{inventory.Children.Add(Fine(await Task.Run(()=>Backend.PhysicalDisks())));});
      PlaceAction(advancedActions,"Configurar discos protegidos",()=>{
        Process.Start(new ProcessStartInfo(typeof(Program).Assembly.Location,"--storage"){
          UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Normal});return Task.FromResult(0);
      });
      var expander=new Expander{Header="Más opciones de disco",Content=advanced,Margin=new Thickness(0,24,0,0)};
      content.Children.Add(expander);
      return Task.FromResult(0);
    }

    Task RenderConnectPage() {return RenderPairingPage();}

    StackPanel MobileAddress(bool connect) {
      var connection=Column();
      var label=Ui.Body("Dirección de tu biblioteca");
      connection.Children.Add(label);
      var field=new Grid{Margin=new Thickness(0,8,0,0)};
      field.ColumnDefinitions.Add(new ColumnDefinition());field.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
      var endpoint=new TextBox{Text=LocalOnlyEndpoint(prefs.Endpoint)?"":prefs.Endpoint??""};
      AutomationProperties.SetName(endpoint,"Dirección HTTPS de tu biblioteca");
      field.Children.Add(endpoint);
      var placeholder=Ui.Secondary("https://");
      placeholder.Margin=new Thickness(12,0,0,0);placeholder.VerticalAlignment=VerticalAlignment.Center;placeholder.IsHitTestVisible=false;
      field.Children.Add(placeholder);
      var saveHost=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(10,0,0,0)};
      Grid.SetColumn(saveHost,1);field.Children.Add(saveHost);
      connection.Children.Add(Ui.Constrain(field,550));
      var save=PlaceAction(saveHost,connect?"Continuar":"Guardar",async()=>{
        var url=PairingClient.MobileAddress(endpoint.Text);
        if(!await Backend.Ping(url))throw new IOException("No se pudo abrir esa dirección. Comprueba que sea la de tu biblioteca.");
        if(prefs.PrivatePhone!=null&&!Confirm("¿Usar esta dirección y desconectar Tailscale de Fotos?"))return;
        var previous=prefs.Endpoint;var privatePhone=prefs.PrivatePhone;
        try{prefs.Endpoint=url;prefs.PrivatePhone=null;Backend.Save(prefs);}
        catch{prefs.Endpoint=previous;prefs.PrivatePhone=privatePhone;throw;}
        phoneNetwork.Stop();phoneSetup=null;connectGeneration++;connectInvite=null;connectState=null;
        lastHealthCheck=DateTime.MinValue;lastEndpoint=true;
        await Render();
        notice.Text=connect?"":"Dirección guardada.";
      },true);
      save.Margin=new Thickness(0);
      void UpdateEntry() {
        save.IsEnabled=!String.IsNullOrWhiteSpace(endpoint.Text);
        placeholder.Visibility=String.IsNullOrEmpty(endpoint.Text)?Visibility.Visible:Visibility.Collapsed;
      }
      endpoint.TextChanged+=(s,e)=>UpdateEntry();UpdateEntry();
      endpoint.KeyDown+=(s,e)=>{
        if(e.Key==System.Windows.Input.Key.Enter&&save.IsEnabled&&!busy){
          e.Handled=true;save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
      };
      return connection;
    }

    async Task RenderSettingsPage() {
      Heading("Ajustes",null);
      AccountSettings();
      await RenderManagement();
      var phone=Column();PrivateAccessControls(phone);phone.Children.Add(MobileAddress(false));
      content.Children.Add(new Expander{Header="Conexión del móvil",Content=phone,Margin=new Thickness(0,16,0,0)});

      var advanced=Column();
      Ui.Row TechnicalRow(string icon,string title,string detail,bool first=false){
        if(!first)advanced.Children.Add(Ui.Divider(new Thickness(0)));
        var row=Ui.ListRow(icon,title,detail);advanced.Children.Add(row.Root);return row;
      }
      var folderRow=TechnicalRow("folder","Carpeta del servidor",prefs.Installation??"Sin configurar",true);
      PlaceAction(folderRow.Trailing,"Cambiar carpeta",async()=>{
        var path=PickFolder();if(path==null)return;
        if(!File.Exists(Path.Combine(path,"docker-compose.yml"))||!File.Exists(Path.Combine(path,".env")))
          throw new InvalidOperationException("La carpeta no contiene un servidor compatible.");
        if(String.Equals(path,prefs.Installation,StringComparison.OrdinalIgnoreCase))return;
        var backupScheduled=Backend.ReadBackupSchedule().Enabled;
        if(!Confirm("¿Cambiar el servidor gestionado? Se desactivará su arranque automático hasta verificar la nueva biblioteca."+
          (backupScheduled?" También se desactivará la copia semanal.":"")+" No se moverán fotos."))return;
        await Startup.SetEnabled(prefs,false);Backend.SetBackupScheduleEnabled(false);
        phoneNetwork.Stop();prefs.PrivatePhone=null;phoneSetup=null;
        prefs.Installation=path;prefs.Managed=false;prefs.ReceiptPath=null;prefs.ProjectName=null;
        Backend.Save(prefs);page="Inicio";await Render();
      }).Margin=new Thickness(0);
      var diagnostics=TechnicalRow("wrench","Diagnóstico","El estado de los servicios se consulta solo cuando lo solicitas.");
      var serviceReport=Fine("");serviceReport.Margin=new Thickness(0,6,0,0);serviceReport.Visibility=Visibility.Collapsed;diagnostics.Body.Children.Add(serviceReport);
      PlaceAction(diagnostics.Trailing,"Abrir registro de errores",()=>{
        var path=Path.Combine(Backend.SettingsDir,"diagnostics");Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo(path){UseShellExecute=true});return Task.FromResult(0);
      });
      PlaceAction(diagnostics.Trailing,"Comprobar servicios",async()=>{
        var data=await Backend.Compose(prefs,"ps --format json",15);
        var names=new Dictionary<string,string>{{"immich-server","Galería"},{"immich-machine-learning","Análisis"},{"database","Base de datos"},{"redis","Tareas"},{"caddy","Conexión segura"}};
        var lines=data.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).Select(line=>{
          var row=Backend.Json.Deserialize<Dictionary<string,object>>(line);
          var key=Convert.ToString(row.ContainsKey("Service")?row["Service"]:"");
          var state=Convert.ToString(row.ContainsKey("State")?row["State"]:"");
          return (names.ContainsKey(key)?names[key]:key)+" · "+(state=="running"?"Activo":state);
        });
        serviceReport.Text=String.Join("\n",lines);serviceReport.Visibility=Visibility.Visible;
      }).Margin=new Thickness(0);
      var snapshotRow=TechnicalRow("drive","Instantánea de la base de datos","Una instantánea de base de datos no contiene fotos ni vídeos.");
      PlaceAction(snapshotRow.Trailing,"Guardar solo base de datos",async()=>{
        notice.Text="Instantánea de metadatos guardada: "+await Backend.Snapshot(prefs);
      }).Margin=new Thickness(0);
      var licenseRow=TechnicalRow("info","Licencias",null);
      PlaceAction(licenseRow.Trailing,"Fuente",()=>{
        using(var source=typeof(ServerWindow).Assembly.GetManifestResourceStream("InhousePhotos.OFL.txt"))
        using(var reader=new StreamReader(source))MessageBox.Show(this,reader.ReadToEnd(),"Google Sans · OFL",MessageBoxButton.OK,MessageBoxImage.Information);
        return Task.CompletedTask;
      });
      PlaceAction(licenseRow.Trailing,"Código QR",()=>{
        MessageBox.Show(this,PairingClient.QrLicense(),"QRCoder · licencia MIT",MessageBoxButton.OK,MessageBoxImage.Information);
        return Task.CompletedTask;
      }).Margin=new Thickness(0);
      content.Children.Add(new Expander{Header="Más opciones",Content=advanced});
    }
  }
}
