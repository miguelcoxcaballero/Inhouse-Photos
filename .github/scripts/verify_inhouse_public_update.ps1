# Windows PowerShell, one disposable GitHub-hosted Windows job per published manager.
param([string]$Prior, [string]$PriorSha)
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows') {throw 'Use an isolated hosted Windows runner'}
if ($Prior -notmatch '^3\.1\.\d{2,3}$' -or $PriorSha -notmatch '^[a-f0-9]{64}$') {throw 'Unknown fixture'}
if(Test-Path (Join-Path $env:LOCALAPPDATA 'Inhouse Photos Server')){throw 'The test requires a clean profile'}
$manifest=Get-Content -Raw -Encoding UTF8 windows-server-update.json|ConvertFrom-Json
$work=Join-Path $env:RUNNER_TEMP 'manager-old'
New-Item $work -ItemType Directory|Out-Null
$setup=Join-Path $work 'previous.exe'
& curl.exe --max-time 90 --retry 3 --proto '=https' --proto-redir '=https' --silent --fail --show-error --location "https://github.com/miguelcoxcaballero/Inhouse-Photos/releases/download/server-v$Prior/Inhouse-Photos-Server-Setup.exe" -o $setup
if ($LASTEXITCODE -or (Get-FileHash $setup).Hash.ToLowerInvariant() -ne $PriorSha) {throw 'Unexpected previous installer'}
$previous=[Reflection.Assembly]::LoadFile($setup)
$manager=Join-Path $work 'InhousePhotos.exe'
$payload=$previous.GetManifestResourceStream('InhousePhotos.payload.exe')
try{
 $output=[IO.File]::Open($manager,[IO.FileMode]::CreateNew)
 try{$payload.CopyTo($output)}finally{$output.Dispose()}
}finally{$payload.Dispose()}
$identity=[Reflection.AssemblyName]::GetAssemblyName($manager)
if ($identity.Version.ToString(3) -ne $Prior){throw 'Unexpected installed manager'}
"OK verified original $Prior package and embedded manager"
Add-Type -AssemblyName System.Xaml,PresentationCore,PresentationFramework,WindowsBase,System.Windows.Forms,System.Drawing,System.Web.Extensions
$original=[Reflection.Assembly]::LoadFrom($manager)
if ($original.Location -ne $manager) {throw 'Wrong assembly loaded'}
[System.Net.ServicePointManager]::SecurityProtocol=[System.Net.SecurityProtocolType]::Tls12
$updates=$original.GetType("InhousePhotos.ManagerUpdates",$true)
$result=$updates::Check($true).GetAwaiter().GetResult()
if ($result.LatestVersion -ne $manifest.Version -or $result.CurrentVersion -ne $Prior -or !$result.Available -or $result.Notes -ne $manifest.Notes) {throw "The old manager sees $($result.LatestVersion) instead of $($manifest.Version)"}
"OK $Prior reads current manifest $($result.LatestVersion), update and exact notes"
$pending=$updates.GetField('cached',[Reflection.BindingFlags]'Static,NonPublic').GetValue($null)
if ($pending.Sha256 -ne $manifest.Sha256 -or $pending.InstallerUrl -ne $manifest.InstallerUrl) {throw 'Unexpected updater target'}
$settings=[Activator]::CreateInstance($original.GetType("InhousePhotos.Preferences",$true))
$settings.Managed=$true
$settings.Installation=Join-Path $work 'test-library'
New-Item $settings.Installation -ItemType Directory |Out-Null
$settings.ProjectName='inhouse_test'
$settings.ReceiptPath=Join-Path $work 'empty-receipt.json'
$settings.LocalEndpoint='http://127.0.0.1:49142'
$settings.Endpoint='https://photos.invalid'
$library=Join-Path $settings.Installation 'example.original'
[IO.File]::WriteAllText($library,'Test file in the simulated library')
$before=(Get-FileHash $library).Hash
$system=$original.GetType('InhousePhotos.SystemUpdates',$true)
$update=$system::Check($settings,$true).GetAwaiter().GetResult()
if (!$update.Available -or $update.LatestVersion -ne $manifest.Version -or $update.Busy) {throw "Old client status: $($update.Phase) $($update.LatestVersion)"}
"OK system update $($update.LatestVersion) available on $Prior"
$windowType=$original.GetType('InhousePhotos.ServerWindow',$true)
if ($Prior -ne '3.1.99') {
$wpf=@'
using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Collections.Generic;
using System.Linq;
public static class LiveOffer {
  static IEnumerable<T> Walk<T>(DependencyObject root) where T:DependencyObject {
    var value=root as T;
    if(value!=null)yield return value;
    for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){
      foreach(var child in Walk<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
  }
  static string Name(Button b) {
    return AutomationProperties.GetName(b) + "|" + b.Content.ToString();
  }
  public static string Show(Type type, object prefs, string notes, string image) {
    var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
    var host=(Window)Activator.CreateInstance(type);
    const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    var method=type.GetMethod("OfferUpdate",hidden);
    if(method==null)throw new Exception("Missing offer");
    string fail=null;
    bool seen=false;
    var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(380)};
    int attempts=0;
    timer.Tick+=delegate {
      if(++attempts>14){timer.Stop();fail="No update dialog with the expected title";app.Shutdown();return;}
      var dialog=host.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.IsVisible&&w.Title=="Actualizar Inhouse Photos");
      if(dialog==null)return;
      timer.Stop();
      try {
        dialog.UpdateLayout();
        var buttons=Walk<Button>(dialog).ToList();
        var later=buttons.Single(b=>b.IsCancel&&b.IsEnabled);
        if(!buttons.Any(b=>Name(b).Contains("Actualizar")&&b.IsEnabled))throw new Exception("No update action");
        if(!Walk<TextBlock>(dialog).Any(t=>t.Text==notes))throw new Exception("Different notes");
        var target=new RenderTargetBitmap((int)Math.Ceiling(dialog.ActualWidth),(int)Math.Ceiling(dialog.ActualHeight),96,96,PixelFormats.Pbgra32);
        target.Render(dialog);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(target));
        using(var file=File.Create(image))encoder.Save(file);
        seen=true;
        later.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      } catch(Exception ex){fail=ex.Message;dialog.Close();}
    };
    string result=null;
    host.ContentRendered+=delegate {
      host.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(delegate {
        try {
          type.GetField("prefs",hidden).SetValue(host,prefs);
          host.Activate();
          if(!host.IsActive)throw new Exception("No interactive WPF owner");
          timer.Start();
          method.Invoke(host,null);
          timer.Stop();
          if(!seen||fail!=null)throw new Exception(fail??"Offer did not open");
          result="OK rendered live update dialog, matching notes, enabled action and dismissal";
        } catch(Exception ex) {fail=ex.GetBaseException().Message;}
        finally {app.Shutdown();}
      }));
    };
    app.Run(host);
    if(fail!=null||result==null)throw new Exception(fail??"WPF did not render");
    return result;
  }
}
'@
 $references=@('System','System.Core','System.Xaml','WindowsBase','PresentationCore','PresentationFramework')
 Add-Type -TypeDefinition $wpf -ReferencedAssemblies $references
 $img=Join-Path $env:RUNNER_TEMP 'offer.png'
 [LiveOffer]::Show($windowType,$settings,$manifest.Notes,$img)
 $reminder=Get-Content -Raw -Encoding UTF8 (Join-Path $env:LOCALAPPDATA 'Inhouse Photos Server\update-reminder.json')|ConvertFrom-Json
 $span=([long]$reminder.UntilUtc-[DateTime]::UtcNow.Ticks)/[TimeSpan]::TicksPerDay
 if($span -lt 13.99 -or $span -gt 14.001 -or $reminder.Version -ne $manifest.Version){throw 'Wrong defer period'}
 'OK one 14-day reminder for the new version only'
} else {
 if($windowType.GetMethod('OfferUpdate',[Reflection.BindingFlags]'Instance,NonPublic')) {throw 'Unexpected legacy offer'}
 if(!$windowType.GetMethod('RenderSystemUpdate',[Reflection.BindingFlags]'Instance,NonPublic')){throw 'Missing legacy update settings'}
 'OK legacy manager supports the manual update in Settings'
}
# Do not install on the runner. Prepare() downloads the compact update, validates
# its hash and version, and invokes only the installer's built-in --verify-payload.
$prepared=$updates::Prepare().GetAwaiter().GetResult()
if ((Get-FileHash $prepared).Hash.ToLowerInvariant() -ne $manifest.Sha256) {throw 'Installer hash mismatch'}
if ($updates::Status().Phase -ne 'ready') {throw 'Installer is not ready'}
if ((Get-FileHash $library).Hash -ne $before) {throw 'Original changed'}
"OK $Prior prepared $($manifest.Version) using the embedded downloader, verified hash, assembly and payload"
"OK test original unchanged. No installation triggered."
