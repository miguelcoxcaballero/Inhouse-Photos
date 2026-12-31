using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace InhousePhotos {
  public sealed partial class ServerWindow {
    int welcomeGeneration;

    TextBlock WelcomeHeading(string text,Image picture=null) {
      content.Children.Add(picture??Welcome.Illustration(true));
      var title=Ui.Display(text);
      title.TextAlignment=TextAlignment.Center;
      title.Margin=new Thickness(0,22,0,14);
      content.Children.Add(title);
      return title;
    }

    TextBlock DestinationLabel(string path) {
      var label=Ui.Secondary(path);
      label.TextAlignment=TextAlignment.Center;
      label.TextTrimming=TextTrimming.CharacterEllipsis;label.TextWrapping=TextWrapping.NoWrap;
      label.ToolTip=path;
      AutomationProperties.SetName(label,path);
      content.Children.Add(label);
      return label;
    }

    Button WelcomeAction(Panel panel,string label,Func<Task> run,bool primary=false) {
      var button=primary?PlaceAction(panel,label,run,true):PlaceLink(panel,label,run);
      button.HorizontalAlignment=HorizontalAlignment.Center;
      button.MinHeight=primary?48:40;
      button.Padding=new Thickness(primary?26:12,0,primary?26:12,0);
      button.Margin=new Thickness(0,primary?16:6,0,0);
      button.FontSize=primary?16:14;
      return button;
    }

    static bool ExistingLibrary(string folder) {
      return !String.IsNullOrWhiteSpace(folder)&&
        File.Exists(Path.Combine(folder,"docker-compose.yml"))&&File.Exists(Path.Combine(folder,".env"));
    }

    async Task SelectExisting(string folder) {
      if(!ExistingLibrary(folder))throw new IOException("Elige la carpeta de la biblioteca de Inhouse Photos.");
      Backend.RejectLinks(folder);
      quickDestination=null;
      prefs.Installation=folder;Backend.Save(prefs);
      await Render();
    }

    async Task BrowseExisting() {
      var selected=FolderPicker.Choose(this,"Elige tu biblioteca de Inhouse Photos",false);
      if(selected==null)return;
      var nested=Path.Combine(selected,"Inhouse Photos Library");
      await SelectExisting(!ExistingLibrary(selected)&&ExistingLibrary(nested)?nested:selected);
    }

    // Look for recognised Docker installations without blocking the first
    // frame. Discovery never selects a project or modifies preferences.
    async void SuggestExisting(int generation,StackPanel host,Button newLibrary,Button lookup,TextBlock title) {
      if(DisableTransitions||!EngineSetup.Installed)return;
      try {
        var matches=await Backend.DiscoverExistingInstallations();
        if(matches.Count==0||generation!=welcomeGeneration||busy||host.Parent==null||!String.IsNullOrEmpty(prefs.Installation)||quickDestination!=null)return;
        title.Text=matches.Count==1?"Encontramos tu biblioteca":"Elige tu biblioteca";
        foreach(var match in matches) {
          var folder=match;
          var suggestion=WelcomeAction(host,folder,()=>SelectExisting(folder),matches.Count==1);
          suggestion.Content=new TextBlock{Text=folder,TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=360,VerticalAlignment=VerticalAlignment.Center};
          suggestion.ToolTip=folder;
        }
        Ui.SetCaption(newLibrary,"Crear otra biblioteca");Ui.SetStyle(newLibrary,"Link");
        Ui.SetCaption(lookup,"Buscar otra biblioteca");
      } catch { /* Manual folder selection is always available. */ }
    }

    Task RenderSimpleHome() {
      int generation=++welcomeGeneration;
      if(String.IsNullOrEmpty(prefs.Installation)) {
        QuickStart(generation);
        return Task.CompletedTask;
      }

      // Adoption still verifies a separate copy and checks the active server
      // before writing the receipt. Only surface the step currently underway.
      var heading=WelcomeHeading("Conecta tu biblioteca");
      DestinationLabel(prefs.Installation);
      var detail=Ui.Secondary("Tus fotos y cuentas se quedarán donde están.");
      detail.Margin=new Thickness(0,8,0,0);detail.TextAlignment=TextAlignment.Center;
      AutomationProperties.SetLiveSetting(detail,AutomationLiveSetting.Polite);content.Children.Add(detail);
      var progress=new ProgressBar{Minimum=0,Maximum=5,Margin=new Thickness(0,18,0,8),Visibility=Visibility.Collapsed,MaxWidth=360};
      AutomationProperties.SetName(progress,"Progreso de la comprobación");content.Children.Add(progress);
      var actions=Column();content.Children.Add(actions);
      WelcomeAction(actions,"Conectar",async()=>{
        actions.Visibility=Visibility.Collapsed;
        progress.Visibility=Visibility.Visible;
        heading.Text="Comprobando tu biblioteca";
        notice.Text="";
        Action<int,string> milestone=(index,message)=>Dispatcher.Invoke(()=>{
          progress.Value=index;detail.Text=message;
        });
        try {
          await Backend.Adopt(prefs,text=>Dispatcher.Invoke(()=>detail.Text=text),true,milestone);
          detail.Text="Abriendo tu biblioteca…";
          await Backend.StartManaged(prefs,text=>Dispatcher.Invoke(()=>detail.Text=text));
          progress.Value=5;
          await Render();notice.Text="";
        } catch(Exception ex) {
          actions.Visibility=Visibility.Visible;progress.Visibility=Visibility.Collapsed;
          heading.Text="No se pudo conectar";
          detail.Text="Se conservan tus fotos y cuentas.";
          if(prefs.Managed)await Render();
          notice.Text=ex.Message;
        }
      },true);
      WelcomeAction(actions,"Cambiar carpeta",BrowseExisting);
      WelcomeAction(actions,File.Exists(NewServer.PendingFile)?"Reanudar instalación":"Crear otra biblioteca",OpenAdvancedSetup);
      return Task.CompletedTask;
    }
  }
}
