using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace InhousePhotos {
  public sealed partial class ServerWindow {
    readonly PrivatePhone phoneNetwork=new PrivatePhone();
    NetworkStep? phoneSetup;
    bool connectingPrivate;
    DateTime nextPrivateAttempt=DateTime.MinValue;

    async Task CheckPrivateAccess() {
      if(connectingPrivate)return;
      connectingPrivate=true;
      try {
        notice.Text="Comprobando Tailscale…";
        phoneSetup=await phoneNetwork.Check(prefs);
        await Render();notice.Text="";
      } finally {connectingPrivate=false;}
    }

    async Task EnablePrivateAccess(PrivatePhoneConsent approval) {
      if(connectingPrivate)return;
      connectingPrivate=true;
      try{
        notice.Text="Conectando con tu red privada…";
        await phoneNetwork.Start(prefs,approval);
        var previous=prefs.PrivatePhone;
        try{
          prefs.PrivatePhone=approval;
          if(!phoneNetwork.Running(prefs))throw new IOException("Vuelve a comprobar la conexión privada.");
          Backend.Save(prefs);
        }catch{prefs.PrivatePhone=previous;phoneNetwork.Stop();throw;}
        phoneSetup=null;notice.Text="";await Render();
      }finally{connectingPrivate=false;}
    }

    async Task DisablePrivateAccess() {
      if(!Confirm("¿Desconectar Tailscale de Fotos? Tus fotos se conservarán. El móvil dejará de acceder por esta vía."))return;
      var previous=prefs.PrivatePhone;
      prefs.PrivatePhone=null;
      try {Backend.Save(prefs);}catch{prefs.PrivatePhone=previous;throw;}
      phoneNetwork.Stop();phoneSetup=null;
      if(connectSession!=null&&connectInvite!=null&&!IsTerminal(connectState==null?"pending":connectState.Status)){
        try{await PairingClient.Cancel(prefs,connectSession,connectInvite.Invite);}catch{ /* QR also expires automatically. */ }
      }
      connectInvite=null;connectState=null;connectGeneration++;await Render();
    }

    // Passive checks are only for an approved machine. Never set up
    // Tailscale, change tailnets, or bind a new port on a background tick.
    async Task RestorePrivateAccess(bool online) {
      var approval=prefs.PrivatePhone;
      if(connectingPrivate||exitRequested||sampleLibrary)return;
      if(approval==null||!approval.Matches(prefs)||!online){
        if(phoneNetwork.Active)phoneNetwork.Stop();
        return;
      }
      if(phoneNetwork.Running(prefs)) {
        var verified=false;
        try {verified=await phoneNetwork.StillApproved(prefs);}catch{}
        if(!verified&&phoneNetwork.Running(prefs)&&prefs.PrivatePhone==approval)phoneNetwork.Stop();
        return;
      }
      if(DateTime.UtcNow<nextPrivateAttempt||busy||updatingManager)return;
      connectingPrivate=true;
      nextPrivateAttempt=DateTime.UtcNow.AddMinutes(2);
      try {
        await phoneNetwork.Start(prefs,approval);
        if(page=="Conectar"&&IsVisible&&!busy&&phoneSetup==null&&phoneNetwork.Running(prefs))await Render();
      } catch { /* An unavailable phone must not interrupt local photos or backups. */ }
      finally {connectingPrivate=false;}
    }

    void PrivateAccessControls(Panel panel) {
      if(prefs.PrivatePhone==null)return;
      var running=phoneNetwork.Running(prefs);
      var row=Ui.ListRow("phone",running?"Tailscale conectado":"Tailscale en pausa",prefs.PrivatePhone.Host);
      row.Detail.TextTrimming=TextTrimming.CharacterEllipsis;row.Detail.TextWrapping=TextWrapping.NoWrap;
      panel.Children.Add(row.Root);
      PlaceLink(row.Trailing,"Desconectar",DisablePrivateAccess).Margin=new Thickness(0);
    }

    void PhoneSetupPage() {
      var privatePossible=PrivatePhone.IsLocalService(prefs.LocalEndpoint)&&
        (String.IsNullOrEmpty(prefs.Endpoint)||LocalOnlyEndpoint(prefs.Endpoint));
      if(privatePossible) {
        var panel=Column();
        var step=phoneSetup;
        Button Primary(string caption,Func<Task> run,string icon=null) {
          var action=PlaceAction(panel,caption,run,true,icon);
          action.MinHeight=44;action.Margin=new Thickness(0,18,0,0);
          return action;
        }
        void Hint(string heading,string detail) {
          panel.Children.Add(Ui.Title(heading));
          var description=Ui.Secondary(detail);
          description.Margin=new Thickness(0,6,0,0);panel.Children.Add(description);
        }
        void Retry() {PlaceLink(panel,"Volver a comprobar",CheckPrivateAccess);}
        if(step==NetworkStep.Install||step==NetworkStep.Login) {
          Hint("Usa la misma cuenta","Abre Tailscale en el PC y en el móvil. Inicia sesión en ambos.");
          if(step==NetworkStep.Install) {
            Primary("Descargar Tailscale",()=>{Open("https://tailscale.com/download");return Task.CompletedTask;},"external");
            Retry();
          }else Primary("Ya he iniciado sesión",CheckPrivateAccess);
        }else if(step==NetworkStep.Https) {
          Hint("Activa HTTPS en Tailscale","En los ajustes de DNS, activa MagicDNS y los certificados HTTPS. El nombre del PC aparecerá en el registro público de certificados.");
          Primary("Abrir Tailscale",()=>{Open("https://login.tailscale.com/admin/dns");return Task.CompletedTask;},"external");
          Retry();
        }else if(step==NetworkStep.Ready&&phoneNetwork.Proposal!=null) {
          var approval=phoneNetwork.Proposal;
          Hint("¿Activar el acceso privado?","Los dispositivos autorizados en tu red Tailscale podrán abrir el inicio de sesión de Fotos mientras el gestor esté abierto.");
          var domain=Ui.Body(approval.Host);domain.Margin=new Thickness(0,10,0,0);panel.Children.Add(domain);
          Primary("Activar y conectar",()=>EnablePrivateAccess(approval));
        }else if(step==NetworkStep.Conflict) {
          Hint("Tailscale ya está en uso","Se conserva la configuración que ya tienes. Puedes usar una dirección de tu biblioteca.");
          Retry();
        }else if(prefs.PrivatePhone!=null){
          Hint("Recuperar la conexión","Abre Tailscale en este PC y en el móvil.");
          if(prefs.PrivatePhone.Matches(prefs)){
            Primary("Reconectar",()=>EnablePrivateAccess(prefs.PrivatePhone));
            PlaceLink(panel,"Comprobar otra red",CheckPrivateAccess);
          }else Primary("Comprobar red",CheckPrivateAccess);
          PrivateAccessControls(panel);
        }else{
          Hint("Conexión privada","Usa Tailscale para acceder a tus fotos desde el móvil.");
          Primary("Usar Tailscale",CheckPrivateAccess);
        }
        if(step!=null)PlaceLink(panel,"Volver",async()=>{phoneSetup=null;await Render();});
        var help=Column();
        help.Children.Add(Ui.Secondary("Tailscale conecta tus dispositivos. Necesitas la app y una cuenta gratuita."));
        PlaceLink(help,"Ver instrucciones",()=>{Open("https://github.com/miguelcoxcaballero/Inhouse-Photos/blob/main/desktop/CONEXION.md");return Task.CompletedTask;},"external");
        content.Children.Add(Ui.Constrain(panel,530));
        content.Children.Add(new Expander{Header="Ayuda con Tailscale",Content=help,Margin=new Thickness(0,32,0,0)});
        content.Children.Add(new Expander{Header="Ya tengo una dirección HTTPS",Content=MobileAddress(true),Margin=new Thickness(0,12,0,0)});
      } else {
        content.Children.Add(MobileAddress(true));
      }
      RenderUsbConnection();
    }
  }
}
