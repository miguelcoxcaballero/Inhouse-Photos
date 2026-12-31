using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace InhousePhotos {
  public sealed partial class ServerWindow {
    int browserGeneration;

    // Only a Windows user who chose a new local library gets this shortcut.
    // A previously installed library keeps its existing URL and sign-in.
    async Task OpenPhotos() {
      var normal=Backend.CanonicalEndpoint(lastEndpoint==true?prefs.Endpoint:prefs.LocalEndpoint);
      var local=prefs.LocalEndpoint;
      var generation=++browserGeneration;
      if(sampleLibrary||!prefs.Managed||!PrivatePhone.IsLocalService(local)||lastLocal!=true||lastVerified!=true) {
        Open(normal);return;
      }
      var library=prefs;
      var session=PairingClient.LoadSession(library);
      if(session==null||!(session.UserEmail??"").EndsWith("@inhouse.invalid",StringComparison.OrdinalIgnoreCase)) {
        Open(normal);return;
      }
      var account=LocalAccount.Read(library.Installation);
      if(account==null||String.IsNullOrEmpty(account.Project)||account.Project!=library.ProjectName||account.Email!=session.UserEmail){
        Open(normal);return;
      }

      await PairingClient.VerifyLibrary(library,local);
      PairingInvite request;
      try {
        request=await PairingClient.StartBrowser(library,session);
      }catch(IOException) {
        // Older engines and a signed-out manager retain ordinary sign-in.
        Open(local);
        notice.Text="Tus datos de acceso están en Ajustes.";
        return;
      }
      try {Open(PairingClient.BrowserUrl(local,request.BrowserRequest));}
      catch {
        try {await PairingClient.Cancel(library,session,request.Invite);}catch{}
        throw;
      }
      _=WaitForBrowser(library,session,request,generation);
    }

    bool BrowserActive(Preferences library,PairingSession session,int generation) {
      if(exitRequested||updatingManager||SystemUpdates.IsBusy||generation!=browserGeneration||
        !prefs.Managed||prefs.Installation!=library.Installation||prefs.ProjectName!=library.ProjectName||
        prefs.LocalEndpoint!=library.LocalEndpoint)return false;
      var current=PairingClient.LoadSession(prefs);
      return current!=null&&current.ServerKey==session.ServerKey&&current.AccessToken==session.AccessToken;
    }

    async Task WaitForBrowser(Preferences library,PairingSession session,PairingInvite request,int generation) {
      var approved=false;
      var local=library.LocalEndpoint;
      try {
        // Already signed-in browsers go straight to Photos without a prompt.
        var waiting=DateTime.UtcNow.AddSeconds(40);
        while(DateTime.UtcNow<request.ExpiresUtc&&BrowserActive(library,session,generation)) {
          await Task.Delay(1250);
          if(!BrowserActive(library,session,generation))return;
          var state=await PairingClient.Status(library,session,request.Invite);
          if(!BrowserActive(library,session,generation))return;
          if(state.Status=="pending"&&DateTime.UtcNow<waiting)continue;
          if(state.Status=="claimed")continue;
          if(state.Status!="phone-confirmed"||DateTime.UtcNow>=state.ExpiresUtc)return;
          if(!ConfirmBrowser(state)||!BrowserActive(library,session,generation))return;
          await PairingClient.VerifyLibrary(library,local);
          if(!BrowserActive(library,session,generation)||DateTime.UtcNow>=state.ExpiresUtc)return;
          var response=await PairingClient.ConfirmPc(library,session,request.Invite,state.Code);
          approved=response.Status=="ready";
          return;
        }
      } catch {
        if(generation==browserGeneration&&!exitRequested)notice.Text="Vuelve a abrir Fotos para iniciar sesión.";
      } finally {
        if(!approved&&library.LocalEndpoint==local) {
          try {await PairingClient.Cancel(library,session,request.Invite);}catch{ /* Server-side expiry remains active. */ }
        }
      }
    }

    internal static StackPanel BrowserPermission(string code,Action<bool> respond) {
      var body=new StackPanel{Margin=new Thickness(26)};
      body.Children.Add(Ui.Text("¿Ves este número en el navegador?",20));
      var number=Ui.Text(code.Substring(0,3)+" "+code.Substring(3),36);
      number.Margin=new Thickness(0,10,0,2);body.Children.Add(number);
      body.Children.Add(Ui.Secondary("Solo acepta si lo has abierto tú."));
      var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,20,0,0)};
      var cancel=Ui.Button("Cancelar","Link");
      cancel.IsCancel=true;cancel.Margin=new Thickness(0,0,10,0);
      cancel.Click+=(s,e)=>respond(false);
      var accept=Ui.Button("Sí, abrir Fotos","Primary");
      accept.Click+=(s,e)=>respond(true);
      actions.Children.Add(cancel);actions.Children.Add(accept);body.Children.Add(actions);
      return body;
    }

    bool ConfirmBrowser(PairingState state) {
      if(!IsVisible||!IsEnabled||busy||exitRequested)return false;
      var work=SystemParameters.WorkArea;
      var width=Math.Min(408,work.Width-24);
      // Keep the middle of the browser visible for comparison.
      var dialog=new Window{Owner=this,Title="Abrir Fotos",Width=width,Left=work.Right-width-12,Top=work.Top+12,
        SizeToContent=SizeToContent.Height,MaxHeight=work.Height-32,WindowStartupLocation=WindowStartupLocation.Manual,
        ShowInTaskbar=true,ResizeMode=ResizeMode.NoResize};
      Ui.Apply(dialog);
      dialog.Content=new ScrollViewer{Content=BrowserPermission(state.Code,ok=>dialog.DialogResult=ok),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
      var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
      timer.Tick+=(s,e)=>{if(DateTime.UtcNow>=state.ExpiresUtc||exitRequested||updatingManager)dialog.Close();};
      timer.Start();
      try{return dialog.ShowDialog()==true;}
      finally{timer.Stop();}
    }
  }
}
