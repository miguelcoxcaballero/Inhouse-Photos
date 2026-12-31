using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace InhousePhotos {
  public sealed partial class ServerWindow {
    PairingSession connectSession;
    PairingInvite connectInvite;
    PairingState connectState;
    string connectError;
    bool connectAutoStart=true;
    bool connectStarting;
    internal bool DisablePairingRequests {get;set;}

    Task RenderPairingPage() {
      var generation=++connectGeneration;
      string address=null;
      try {
        if(!String.IsNullOrWhiteSpace(prefs.Endpoint))address=PairingClient.MobileAddress(prefs.Endpoint);
      } catch(ArgumentException) {}
      Heading("Conectar móvil",null);
      if(address==null) {
        content.Children.Add(MobileAddress(true));
        var help=Column();
        help.Children.Add(Ui.Secondary("Para mostrar el QR, tu biblioteca debe tener una dirección HTTPS que puedas abrir desde el móvil."));
        PlaceLink(help,"Cómo conseguir una dirección",()=>{Open("https://github.com/miguelcoxcaballero/Inhouse-Photos/blob/main/desktop/CONEXION.md");return Task.CompletedTask;},"external");
        content.Children.Add(new Expander{Header="¿Dónde encuentro la dirección?",Content=help,Margin=new Thickness(0,28,0,0)});
        RenderUsbConnection();
        return Task.CompletedTask;
      }

      StackPanel account=null;
      if(DisablePairingRequests) {
        RenderQr(address,new PairingInvite{Invite=new string('A',43),ExpiresUtc=DateTime.UtcNow.AddMinutes(3)});
        content.Children.Add(Fine("QR de ejemplo"));
      } else {
        var stored=PairingClient.LoadSession(prefs);
        if(stored==null||connectSession==null||connectSession.AccessToken!=stored.AccessToken||connectSession.ServerKey!=stored.ServerKey) {
          connectSession=stored;connectInvite=null;connectState=null;connectStarting=false;connectAutoStart=true;
        }
        if(connectSession==null) {
          RenderPairingLogin();
        } else {
          if(connectInvite==null) {
            if(connectStarting) {
              Waiting("Creando un código seguro…");
            } else if(connectAutoStart) {
              connectStarting=true;
              Waiting("Creando un código seguro…");
              _=StartConnectInvite(connectSession);
            } else {
              var ready=Ui.Subtitle("Listo para conectar otro móvil");content.Children.Add(ready);
              Action("Crear un nuevo QR",async()=>{connectAutoStart=true;await Render();},true);
            }
          } else {
            if(DateTime.UtcNow>=connectInvite.ExpiresUtc&&!IsTerminal(connectState==null?"pending":connectState.Status))
              connectState=new PairingState{Status="expired",ExpiresUtc=connectInvite.ExpiresUtc};
            RenderCurrentInvite(address);
            if(!IsTerminal(connectState==null?"pending":connectState.Status))_=PollConnectInvite(generation,connectSession,connectInvite);
          }
          account=Column();
          var email=Ui.Body(connectSession.UserEmail);email.Margin=new Thickness(0,2,0,0);account.Children.Add(email);
          PlaceLink(account,"Cerrar sesión en este PC",async()=>{
            if(connectInvite!=null&&!IsTerminal(connectState==null?"pending":connectState.Status)) {
              await PairingClient.Cancel(prefs,connectSession,connectInvite.Invite);
            }
            PairingClient.ForgetSession();connectSession=null;connectInvite=null;connectState=null;connectAutoStart=false;
            await Render();notice.Text="La sesión guardada se eliminó de este PC.";
          });
        }
        if(!String.IsNullOrWhiteSpace(connectError)){var error=Ui.Text(connectError,Ui.BodySize,Ui.Critical);error.Margin=new Thickness(0,16,0,0);content.Children.Add(error);}
      }

      RenderManualAddress(address);
      RenderUsbConnection(address);
      if(account!=null)content.Children.Add(new Expander{Header="Cuenta de administrador",Content=account,Margin=new Thickness(0,12,0,0)});
      return Task.CompletedTask;
    }

    void Waiting(string text) {
      var row=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,4,0,0)};
      row.Children.Add(new Ui.Spinner(20,2,Ui.Hairline,Ui.Brand){VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,12,0)});
      var label=Ui.Secondary(text);label.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(label);
      content.Children.Add(row);
    }

    void RenderPairingLogin() {
      var login=Column();
      login.Children.Add(Ui.Subtitle("Entra como administrador"));
      var why=Ui.Secondary("Usa tu cuenta de Inhouse Photos para crear el QR.");why.Margin=new Thickness(0,4,0,16);login.Children.Add(why);
      var email=new TextBox{Margin=new Thickness(0,6,0,14)};
      email.SetValue(System.Windows.Automation.AutomationProperties.NameProperty,"Correo de administrador");
      var password=new PasswordBox{Margin=new Thickness(0,6,0,0)};
      password.SetValue(System.Windows.Automation.AutomationProperties.NameProperty,"Contraseña de administrador");
      login.Children.Add(Ui.Text("Correo de administrador",Ui.BodySize,Ui.Ink));login.Children.Add(email);
      login.Children.Add(Ui.Text("Contraseña",Ui.BodySize,Ui.Ink));login.Children.Add(password);
      PlaceAction(login,"Crear QR",async()=>{
        connectError=null;
        connectSession=await PairingClient.Login(prefs,email.Text,password.Password);
        password.Clear();connectInvite=null;connectState=null;connectAutoStart=true;
        await Render();
      },true).Margin=new Thickness(0,20,0,0);
      try{
        var saved=LocalAccount.Read(prefs.Installation);
        if(saved!=null&&saved.Project==prefs.ProjectName){
          email.Text=saved.Email;
          PlaceLink(login,"Usar mi cuenta de este PC",async()=>{
            connectError=null;password.Clear();
            connectSession=await PairingClient.Login(prefs,saved.Email,saved.Password);
            connectInvite=null;connectState=null;connectAutoStart=true;
            await Render();
          });
        }
      }catch{ /* Password entry remains available. */ }
      content.Children.Add(Ui.Constrain(login,420));
    }

    void RenderQr(string address,PairingInvite invite) {
      var qr=Column();
      // The bitmap has 5 px per module. Four DIPs per module keeps every module
      // a whole number of device pixels at 100, 125, 150 and 200 % scaling.
      var code=PairingClient.QrImage(PairingClient.Link(address,invite.Invite));
      var side=Math.Round(code.PixelWidth/5.0)*4;
      var image=new Image{Source=code,Width=side,Height=side,Stretch=Stretch.Fill};
      RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.NearestNeighbor);
      AutomationProperties.SetName(image,"Código QR de vinculación");
      qr.Children.Add(new Border{Child=image,Background=Brushes.White,Padding=new Thickness(8),
        BorderBrush=Ui.Hairline,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(8),HorizontalAlignment=HorizontalAlignment.Left});
      var steps=Column();steps.VerticalAlignment=VerticalAlignment.Center;
      steps.Children.Add(Ui.Title("Escanea el código"));
      var hint=Ui.Secondary("Abre Inhouse Photos en el móvil y pulsa «Escanear QR».");
      hint.Margin=new Thickness(0,10,0,0);steps.Children.Add(hint);
      var expiry=Ui.Caption("Caduca a las "+invite.ExpiresUtc.ToLocalTime().ToString("HH:mm"));
      expiry.Margin=new Thickness(0,8,0,0);steps.Children.Add(expiry);
      PlaceLink(steps,"Descargar la app",()=>{Open("https://inhouse.miguelcoxcaballero.com/fotos/");return Task.CompletedTask;},"external");
      content.Children.Add(Ui.Columns(qr,steps,side+20,28,side+248));
    }

    void RenderCurrentInvite(string address) {
      var status=connectState==null?"pending":connectState.Status;
      if(DateTime.UtcNow>=connectInvite.ExpiresUtc&&!IsTerminal(status))status="expired";
      if(status=="pending") {
        RenderQr(address,connectInvite);
      } else if(status=="claimed"||status=="phone-confirmed"||status=="pc-confirmed") {
        var match=Column();
        match.Children.Add(Ui.Title("¿Ves este número en tu móvil?"));
        var device=Ui.Secondary(String.IsNullOrWhiteSpace(connectState.DeviceName)?"Móvil sin nombre":connectState.DeviceName);device.Margin=new Thickness(0,2,0,0);match.Children.Add(device);
        var code=Ui.Text(connectState.Code??"------",40,Ui.Ink,true);code.LineHeight=52;code.Margin=new Thickness(0,12,0,8);
        AutomationProperties.SetName(code,"Código de confirmación "+(connectState.Code??""));match.Children.Add(code);
        match.Children.Add(Fine("Autoriza solo si reconoces el móvil y coincide el número."));
        if(status=="claimed"||status=="phone-confirmed") {
          PlaceAction(match,"Sí, autorizar móvil",async()=>{
            var result=await PairingClient.ConfirmPc(prefs,connectSession,connectInvite.Invite,connectState.Code);
            connectState=result;connectError=null;await Render();
          },true).Margin=new Thickness(0,8,0,0);
        } else match.Children.Add(Fine("Confirmado en este PC. Falta la confirmación del móvil."));
        if(status=="phone-confirmed"){var phone=Fine("Confirmado en el móvil.");phone.Margin=new Thickness(0,12,0,0);match.Children.Add(phone);}
        content.Children.Add(match);
      } else if(status=="ready") {
        content.Children.Add(Pill("Ambos dispositivos confirmados",Tone.Good));
        Waiting("Esperando a que el móvil termine de iniciar sesión…");
      } else if(status=="redeemed") {
        content.Children.Add(new Ui.StatusMark(44){HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,0,0,16)});
        ((Ui.StatusMark)content.Children[content.Children.Count-1]).Set(Tone.Good);
        content.Children.Add(Ui.Subtitle("Móvil conectado"));
        Action("Conectar otro móvil",async()=>{connectInvite=null;connectState=null;connectAutoStart=true;await Render();},true).Margin=new Thickness(0,20,0,0);
      } else {
        var mark=new Ui.StatusMark(44){HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,0,0,16)};mark.Set(Tone.Attention);content.Children.Add(mark);
        content.Children.Add(Ui.Subtitle(status=="expired"?"El QR ha caducado":status=="cancelled"?"Vinculación cancelada":"No se pudo completar la vinculación"));
        Action("Crear otro QR",async()=>{connectInvite=null;connectState=null;connectError=null;connectAutoStart=true;await Render();},true).Margin=new Thickness(0,20,0,0);
      }
      if(!IsTerminal(status)) {
        PlaceLink(content,"Cancelar conexión",async()=>{
          await PairingClient.Cancel(prefs,connectSession,connectInvite.Invite);
          connectState=new PairingState{Status="cancelled",ExpiresUtc=connectInvite.ExpiresUtc};connectAutoStart=false;
          await Render();
        }).Margin=new Thickness(0,20,0,0);
      }
    }

    void RenderManualAddress(string address) {
      var manual=Column();
      var why=Ui.Secondary("Introduce esta dirección en la app e inicia sesión.");why.Margin=new Thickness(0,0,0,12);manual.Children.Add(why);
      var row=new Grid();
      row.ColumnDefinitions.Add(new ColumnDefinition());row.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
      var field=new TextBox{Text=address,IsReadOnly=true,TextWrapping=TextWrapping.Wrap};
      AutomationProperties.SetName(field,"Dirección del servidor");row.Children.Add(field);
      var copyHost=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(8,0,0,0)};Grid.SetColumn(copyHost,1);row.Children.Add(copyHost);
      manual.Children.Add(Ui.Constrain(row,640));
      PlaceAction(copyHost,"Copiar dirección",()=>{Clipboard.SetText(address);notice.Text="Dirección copiada. Pégala en la app e inicia sesión con tu cuenta.";return Task.CompletedTask;}).Margin=new Thickness(0);
      content.Children.Add(new Expander{Header="Conectar con contraseña",Content=manual,Margin=new Thickness(0,18,0,0)});
      var reach=Ui.Caption("Puedes comprobar el acceso con los datos móviles.");reach.Margin=new Thickness(0,4,0,0);manual.Children.Add(reach);
    }

    static bool IsTerminal(string status) {
      return status=="redeemed"||status=="cancelled"||status=="expired"||status=="failed";
    }
    async Task StartConnectInvite(PairingSession session) {
      bool showResult=false;
      try {
        var invite=await PairingClient.Start(prefs,session);
        if(connectSession!=session)return;
        connectInvite=invite;connectState=new PairingState{Status="pending",ExpiresUtc=invite.ExpiresUtc};connectError=null;
        showResult=true;
      } catch(PairingAuthenticationException ex) {
        if(connectSession==session) {
          PairingClient.ForgetSession();connectSession=null;connectInvite=null;connectError=ex.Message;
          showResult=true;
        }
      } catch(Exception ex) {
        if(connectSession==session){connectError=ex.Message;connectAutoStart=false;showResult=true;}
      } finally {
        if(showResult){connectStarting=false;if(page=="Conectar")await Render();}
      }
    }
    async Task PollConnectInvite(int generation,PairingSession session,PairingInvite invite) {
      while(generation==connectGeneration&&page=="Conectar") {
        await Task.Delay(1800);
        if(generation!=connectGeneration||page!="Conectar"||connectInvite!=invite)return;
        if(DateTime.UtcNow>=invite.ExpiresUtc) {
          connectState=new PairingState{Status="expired",ExpiresUtc=invite.ExpiresUtc};
          await Render();return;
        }
        try {
          var state=await PairingClient.Status(prefs,session,invite.Invite);
          if(generation!=connectGeneration||page!="Conectar"||connectInvite!=invite)return;
          if(connectState==null||state.Status!=connectState.Status||state.Code!=connectState.Code||state.DeviceName!=connectState.DeviceName||connectError!=null) {
            connectState=state;connectError=null;
            await Render();return;
          }
          if(IsTerminal(state.Status))return;
        } catch(PairingAuthenticationException ex) {
          if(generation!=connectGeneration||connectInvite!=invite)return;
          PairingClient.ForgetSession();connectSession=null;connectInvite=null;connectState=null;connectError=ex.Message;
          await Render();return;
        } catch(Exception ex) {
          if(generation!=connectGeneration||connectInvite!=invite)return;
          if(connectError!=ex.Message){connectError=ex.Message;await Render();return;}
        }
      }
    }
  }
}
