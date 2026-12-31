using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace InhousePhotos {
  // Bound to a single approved machine, library and loopback port. This is
  // separate from Endpoint: a private phone connection must never enable the
  // remote administration bridge or reconfigure Caddy or the LAN.
  public sealed class PrivatePhoneConsent {
    public string Computer {get;set;}
    public string Host {get;set;}
    public string Project {get;set;}
    public string Installation {get;set;}
    public string Local {get;set;}

    internal bool Matches(Preferences p) {
      return p!=null&&p.Managed&&!String.IsNullOrWhiteSpace(Project)&&Project==p.ProjectName&&
        !String.IsNullOrWhiteSpace(Installation)&&String.Equals(Installation,p.Installation,StringComparison.OrdinalIgnoreCase)&&
        Local==p.LocalEndpoint&&PrivatePhone.IsLocalService(Local)&&
        (String.IsNullOrWhiteSpace(p.Endpoint)||PrivatePhone.IsLocalService(p.Endpoint))&&
        !String.IsNullOrWhiteSpace(Computer)&&PrivatePhone.IsPrivateHost(Host);
    }
    internal bool Same(PrivatePhoneConsent other) {
      return other!=null&&Computer==other.Computer&&Host==other.Host&&Local==other.Local&&
        Project==other.Project&&String.Equals(Installation,other.Installation,StringComparison.OrdinalIgnoreCase);
    }
  }

  enum NetworkStep { Install, Login, Https, Ready, Conflict }

  internal sealed class PrivatePhone:IDisposable {
    // Only read machine identity and eligibility. Do not enumerate peers or
    // persist the response, which may also contain account information.
    public sealed class Machine {
      public string ID {get;set;}
      public string DNSName {get;set;}
    }
    public sealed class Network {
      public string BackendState {get;set;}
      public Machine Self {get;set;}
      public string[] CertDomains {get;set;}
    }

    const string ClientStatus="status --json --peers=false";
    const string ServeStatus="serve status --json";
    static readonly Regex HostPattern=new Regex(@"\A[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.ts\.net\z",RegexOptions.CultureInvariant);
    static readonly Regex LocalPattern=new Regex(@"\Ahttp://127\.0\.0\.1:[1-9][0-9]{3,4}\z",RegexOptions.CultureInvariant);
    static JavaScriptSerializer Parser(){return new JavaScriptSerializer{RecursionLimit=24,MaxJsonLength=1024*1024};}
    internal static bool IsPrivateHost(string name) {return name!=null&&HostPattern.IsMatch(name);}
    internal static bool IsLocalService(string endpoint) {
      Uri uri;
      return endpoint!=null&&LocalPattern.IsMatch(endpoint)&&Uri.TryCreate(endpoint,UriKind.Absolute,out uri)&&uri.Port>=1024&&uri.Port<=65535;
    }
    internal static string Arguments(string endpoint) {
      if(!IsLocalService(endpoint))throw new InvalidOperationException("Comprueba la dirección local de la biblioteca.");
      return "serve --https=443 "+endpoint;
    }

    internal static NetworkStep Inspect(string status,string services,Preferences prefs,out PrivatePhoneConsent candidate) {
      candidate=null;
      var network=Parser().Deserialize<Network>(status);
      if(network==null||network.BackendState!="Running"||network.Self==null||String.IsNullOrWhiteSpace(network.Self.ID))return NetworkStep.Login;
      var host=(network.Self.DNSName??"").TrimEnd('.').ToLowerInvariant();
      if(!IsPrivateHost(host)||network.CertDomains==null||!network.CertDomains.Contains(host,StringComparer.OrdinalIgnoreCase))return NetworkStep.Https;
      // Serve reports null or {} on an unused node. A nonempty configuration
      // belongs to the user, even if it happens to target this same port.
      if(String.IsNullOrWhiteSpace(services))return NetworkStep.Conflict;
      if(services.Trim()!="null"){
        var existing=Parser().DeserializeObject(services) as Dictionary<string,object>;
        if(existing==null||existing.Count!=0)return NetworkStep.Conflict;
      }
      var proposal=new PrivatePhoneConsent{Computer=network.Self.ID,Host=host,Project=prefs.ProjectName,Installation=prefs.Installation,Local=prefs.LocalEndpoint};
      if(!proposal.Matches(prefs))return NetworkStep.Conflict;
      candidate=proposal;return NetworkStep.Ready;
    }

    static Dictionary<string,object> Only(object item,string key) {
      var map=item as Dictionary<string,object>;
      if(map==null||map.Count!=1||!map.ContainsKey(key))return null;
      return map[key] as Dictionary<string,object>;
    }
    // Accept only a single foreground HTTPS listener, private to this tailnet.
    // This also rejects extra handlers, forwarding, Funnel and background rules.
    internal static bool Serves(string configuration,PrivatePhoneConsent consent) {
      if(consent==null||!IsPrivateHost(consent.Host)||!IsLocalService(consent.Local))return false;
      var jobs=Only(Parser().DeserializeObject(configuration),"Foreground");
      if(jobs==null||jobs.Count!=1)return false;
      var session=jobs.Values.Single() as Dictionary<string,object>;
      if(session==null||session.Count!=2||!session.ContainsKey("TCP")||!session.ContainsKey("Web"))return false;
      var tcp=Only(session["TCP"],"443");
      if(tcp==null||tcp.Count!=1||!tcp.ContainsKey("HTTPS")||!Object.Equals(tcp["HTTPS"],true))return false;
      var handlers=Only(Only(session["Web"],consent.Host+":443"),"Handlers");
      var route=Only(handlers,"/");
      if(route==null||route.Count!=1||!route.ContainsKey("Proxy"))return false;
      var proxy=route["Proxy"] as string;
      return proxy==consent.Local||proxy==consent.Local+"/";
    }

    static string ProgramPath {
      get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"Tailscale\tailscale.exe");}
    }
    internal static bool Installed {get{return File.Exists(ProgramPath);}}
    static async Task VerifyProgram() {
      var program=ProgramPath;Backend.RejectLinks(Path.GetDirectoryName(program));
      if(!Path.IsPathRooted(program)||!File.Exists(program)||(File.GetAttributes(program)&FileAttributes.ReparsePoint)!=0)
        throw new IOException("Instala Tailscale desde su página oficial.");
      var status=await Backend.PowerShell("$s=Get-AuthenticodeSignature -LiteralPath "+Backend.PsString(program)+
        "; if($s.Status -eq 'Valid' -and $s.SignerCertificate.Subject -match '(^|, )CN=Tailscale Inc\\.?($|,)'){'verified'}",20);
      if(status.Trim()!="verified")throw new IOException("Windows no pudo verificar Tailscale. Actualízalo antes de continuar.");
    }
    static ProcessStartInfo StartInfo(string args) {
      return new ProcessStartInfo(ProgramPath,args){WorkingDirectory=Path.GetDirectoryName(ProgramPath),
        UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
    }
    static async Task<string> ReadCli(string args) {
      if(args!=ClientStatus&&args!=ServeStatus)throw new ArgumentException("status");
      using(var process=Process.Start(StartInfo(args))) {
        process.StandardInput.Close();
        var output=process.StandardOutput.ReadToEndAsync();var errors=process.StandardError.ReadToEndAsync();
        if(!await Task.Run(()=>process.WaitForExit(8000))) {
          try{process.Kill();}catch(InvalidOperationException){}
          throw new IOException("Tailscale no responde. Ábrelo y vuelve a intentarlo.");
        }
        await errors;var result=await output;
        if(process.ExitCode!=0||String.IsNullOrWhiteSpace(result))throw new IOException("Abre Tailscale e inicia sesión en este PC.");
        return result;
      }
    }

    internal PrivatePhoneConsent Proposal {get;private set;}
    internal async Task<NetworkStep> Check(Preferences prefs) {
      Proposal=null;
      if(!Installed)return NetworkStep.Install;
      await VerifyProgram();
      var status=await ReadCli(ClientStatus);
      var services=await ReadCli(ServeStatus);
      PrivatePhoneConsent proposal;
      var step=Inspect(status,services,prefs,out proposal);
      Proposal=proposal;
      return step;
    }

    Process child;
    SafeFileHandle job;
    PrivatePhoneConsent active;
    readonly SemaphoreSlim gate=new SemaphoreSlim(1,1);
    int epoch;
    bool closed;

    internal bool Active {get{return child!=null;}}
    static async Task VerifyLibrary(Preferences p,PrivatePhoneConsent approved) {
      Backend.ValidateManagedConfiguration(p);
      var receipt=Backend.Json.Deserialize<AdoptionReceipt>(File.ReadAllText(p.ReceiptPath));
      Backend.AssertManagedIdentity(p,receipt.Containers,await Backend.InspectServer(p));
      var mapped=(await Backend.Compose(p,"port immich-server 2283",10)).Trim();
      if("http://"+mapped!=approved.Local)throw new IOException("No se ha podido confirmar el puerto local de la biblioteca.");
    }
    internal async Task<bool> StillApproved(Preferences p) {
      if(!Running(p))return false;
      var approved=active;
      await VerifyLibrary(p,approved);
      if(!Running(p)||approved!=active)return false;
      PrivatePhoneConsent current;
      var status=await ReadCli(ClientStatus);
      var configuration=await ReadCli(ServeStatus);
      return Running(p)&&Inspect(status,"{}",p,out current)==NetworkStep.Ready&&approved.Same(current)&&Serves(configuration,approved);
    }
    internal bool Running(Preferences p) {
      return child!=null&&!child.HasExited&&active!=null&&active.Matches(p)&&active.Same(p.PrivatePhone);
    }
    internal async Task Start(Preferences p,PrivatePhoneConsent approved) {
      if(approved==null||!approved.Matches(p))throw new IOException("Vuelve a comprobar tu red privada.");
      var generation=epoch;
      await gate.WaitAsync();
      try {
        if(closed||epoch!=generation||Running(p))return;
        if(child!=null)EndProcess();
        // Never switch networks, computers, installations or ports silently.
        await VerifyLibrary(p,approved);
        if(!await Backend.Ping(p.LocalEndpoint))throw new IOException("Abre primero la biblioteca en el PC.");
        if(await Check(p)!=NetworkStep.Ready||!approved.Same(Proposal)||!approved.Matches(p))
          throw new IOException("La red ha cambiado. Compruébala de nuevo.");
        if(closed||epoch!=generation)return;
        try {
          job=CreateLifetime();
          child=Process.Start(StartInfo(Arguments(approved.Local)));
          if(!AssignProcessToJobObject(job,child.Handle))throw new IOException("Windows no pudo aislar la conexión.");
          child.StandardInput.Close();
          child.BeginOutputReadLine();child.BeginErrorReadLine();
          var elapsed=Stopwatch.StartNew();
          for(var i=0;i<15&&elapsed.Elapsed<TimeSpan.FromSeconds(22);i++) {
            await Task.Delay(450);
            if(closed||epoch!=generation)return;
            if(child.HasExited)break;
            var configuration=await ReadCli(ServeStatus);
            if(closed||epoch!=generation)return;
            if(!Serves(configuration,approved)) {
              if(configuration.Trim()=="{}"||configuration.Trim()=="null")continue;
              break;
            }
            if(await Backend.Ping("https://"+approved.Host)) {
              if(closed||epoch!=generation)return;
              PrivatePhoneConsent current;
              var status=await ReadCli(ClientStatus);
              if(closed||epoch!=generation)return;
              if(Inspect(status,"{}",p,out current)!=NetworkStep.Ready||!approved.Same(current)||child.HasExited)break;
              active=approved;return;
            }
          }
          throw new IOException("Tailscale aún no puede abrir tu biblioteca. Comprueba HTTPS y vuelve a intentarlo.");
        } catch {EndProcess();throw;}
      } finally {gate.Release();}
    }

    internal static int SelfTest() {
      var sample=new Preferences{Managed=true,ProjectName="example",Installation=@"D:\Library",
        LocalEndpoint="http://127.0.0.1:30200",Endpoint="http://127.0.0.1:30200"};
      var status=Backend.Json.Serialize(new {BackendState="Running",Self=new {ID="machine",DNSName="photos.family.ts.net."},CertDomains=new[]{"photos.family.ts.net"}});
      PrivatePhoneConsent proposal,ignored;
      if(Inspect(status,"null",sample,out proposal)!=NetworkStep.Ready||!proposal.Matches(sample))return 631;
      if(Inspect(status.Replace("Running","Stopped"),"{}",sample,out ignored)!=NetworkStep.Login)return 632;
      if(Inspect(status.Replace("CertDomains","None"),"{}",sample,out ignored)!=NetworkStep.Https)return 633;
      if(Inspect(status.Replace(".ts.net",".example.com"),"{}",sample,out ignored)!=NetworkStep.Https)return 634;
      if(Inspect(status.Replace("machine","other"),"{}",sample,out ignored)!=NetworkStep.Ready||proposal.Same(ignored))return 635;
      foreach(var value in new[]{"","[]","{\"TCP\":{}}","{\"AllowFunnel\":{}}","{\"Foreground\":{}}"})
        if(Inspect(status,value,sample,out ignored)!=NetworkStep.Conflict||ignored!=null)return 636;
      var web=new Dictionary<string,object>{{proposal.Host+":443",new {Handlers=new Dictionary<string,object>{{"/",new {Proxy=proposal.Local}}}}}};
      var tcp=new Dictionary<string,object>{{"443",new {HTTPS=true}}};
      var route=Backend.Json.Serialize(new {Foreground=new {session=new {TCP=tcp,Web=web}}});
      if(!Serves(route,proposal)||!Serves(route.Replace("30200","30200/"),proposal))return 637;
      foreach(var variant in new[]{route.Replace("30200","30201"),route.Replace("true","false"),route.Replace("TCP","AllowFunnel"),
        route.Replace("family","other"),route.Replace("Foreground","Web"),route.Replace("127.0.0.1","192.168.0.2"),route.Replace("\"TCP\":","\"AllowFunnel\":{},\"TCP\":")})
        if(Serves(variant,proposal))return 638;
      if(Arguments(proposal.Local)!="serve --https=443 http://127.0.0.1:30200")return 639;
      foreach(var endpoint in new[]{"https://127.0.0.1:30200","http://localhost:8080","http://192.168.1.2:30200","http://127.0.0.1:80","http://127.0.0.1:65536","http://127.0.0.1:30200/path","http://127.0.0.1:30200 --bg"})
        if(IsLocalService(endpoint))return 640;
      sample.ProjectName="different";
      if(proposal.Matches(sample))return 641;
      sample.ProjectName=proposal.Project;sample.Endpoint="https://photos.example.org";
      if(proposal.Matches(sample))return 642;
      // Exercise Windows job cleanup with our own short-lived idle child only.
      using(var lifetime=CreateLifetime())
      using(var probe=Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),
        "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 10; exit 27\""){UseShellExecute=false,CreateNoWindow=true})) {
        if(!AssignProcessToJobObject(lifetime,probe.Handle))return 643;
        if(probe.HasExited)return 644;
        // Closing the last handle can legitimately report exit code zero.
        // Waiting for a ten-second task to end in under three proves cleanup.
        lifetime.Dispose();
        if(!probe.WaitForExit(3000)||probe.ExitCode==27)return 645;
      }
      return 0;
    }

    void EndProcess() {
      if(job!=null){job.Dispose();job=null;}
      if(child!=null){
        try{if(!child.HasExited)child.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
        child.Dispose();child=null;
      }
      active=null;
    }
    internal void Stop(){epoch++;EndProcess();}
    public void Dispose(){closed=true;Stop();}

    // The private session is not a background Serve rule. Windows closes the
    // handle even on a crash, terminating only the CLI child created above.
    [StructLayout(LayoutKind.Sequential)]
    struct BasicLimit {
      internal long processTime,jobTime;
      internal uint flags;
      internal UIntPtr minimum,maximum;
      internal uint processes;
      internal UIntPtr affinity;
      internal uint priority,scheduling;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimit {
      internal BasicLimit basic;
      internal ulong read,write,other,readBytes,writeBytes,otherBytes;
      internal UIntPtr processLimit,jobLimit,peakProcess,peakJob;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateJobObject(IntPtr attributes,string name);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool SetInformationJobObject(SafeFileHandle job,int type,ref ExtendedLimit limits,int length);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool AssignProcessToJobObject(SafeFileHandle job,IntPtr process);
    static SafeFileHandle CreateLifetime() {
      var job=CreateJobObject(IntPtr.Zero,null);
      var limits=new ExtendedLimit();limits.basic.flags=0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
      if(job.IsInvalid||!SetInformationJobObject(job,9,ref limits,Marshal.SizeOf(typeof(ExtendedLimit)))) {
        job.Dispose();throw new IOException("No se pudo proteger la conexión. Vuelve a intentarlo.");
      }
      return job;
    }
  }
}
