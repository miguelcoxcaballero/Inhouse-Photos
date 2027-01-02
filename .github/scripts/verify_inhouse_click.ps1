# Tests on the ephemeral Windows desktop only. No account or real gallery.
param([ValidateSet("fresh","offline","later")][string]$Scenario)
$ErrorActionPreference="Stop"
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows'){throw 'Only for a disposable Windows runner'}
$settings = Join-Path $env:LOCALAPPDATA 'Inhouse Photos Server'
$install = Join-Path $env:LOCALAPPDATA 'Programs\Inhouse Photos Server'
$launcher = Join-Path $install 'Inhouse Photos.exe'
if((Test-Path $settings) -or (Test-Path $install)){throw 'Only run on a new profile'}
$manifest=Get-Content -Raw -Encoding UTF8 windows-server-update.json|ConvertFrom-Json
if($manifest.Version -ne '3.1.119' -or $manifest.Sha256 -ne '0064bf344acf4a26270b26245344ac674b02754da0f8d25bcd1d9a7a3ffdec2a'){throw 'Unexpected publication'}
$work=Join-Path $env:RUNNER_TEMP 'inhouse-public'
New-Item $work -ItemType Directory|Out-Null
$setup=Join-Path $work 'Setup.exe'
Add-Type -AssemblyName WindowsBase,UIAutomationClient,UIAutomationTypes
$root = [System.Windows.Automation.AutomationElement]::RootElement
function Check-File([string]$path,[string]$digest){
  if(!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-FileHash -LiteralPath $path).Hash -ne $digest){throw "Unexpected content in $([IO.Path]::GetFileName($path))"}
}
function Download-Setup([string]$version,[string]$name,[string]$hash){
  $url = "https://github.com/miguelcoxcaballero/Inhouse-Photos/releases/download/server-v$version/$name"
  & curl.exe --max-time 240 --retry 2 --proto '=https' --proto-redir '=https' --silent --fail --show-error --location "$url" -o "$setup"
  if($LASTEXITCODE){throw 'Public download unavailable'}
  Check-File $setup $hash
  "OK verified public installer $version $name"
}
function Get-Button([int]$owner,[string]$label,[int]$seconds=35){
  $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$owner)
  $named = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,$label)
  $buttons = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Button)
  $matches = [System.Windows.Automation.AndCondition]::new($named,$buttons)
  $deadline=[DateTime]::UtcNow.AddSeconds($seconds)
  do {
    try {
      $windows=$root.FindAll([System.Windows.Automation.TreeScope]::Children,$condition)
      foreach($window in $windows){
        $button=$window.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$matches)
        if($button -and $button.Current.IsEnabled -and !$button.Current.IsOffscreen){return $button}
      }
    } catch [System.Windows.Automation.ElementNotAvailableException]{}
    Start-Sleep -Milliseconds 180
  } while([DateTime]::UtcNow -lt $deadline)
  $visible=@()
  foreach($window in $root.FindAll([System.Windows.Automation.TreeScope]::Children,$condition)){
    foreach($btn in $window.FindAll([System.Windows.Automation.TreeScope]::Descendants,$buttons)){
      $visible+=$btn.Current.Name
    }
  }
  throw "Missing $label on the test process. Buttons $($visible -join ' | ')"
}
function Press-Button($button){
  $name=$button.Current.Name
  $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
  "OK invoked '$name' using Windows UI Automation"
}
function Read-Install([string]$expected){
 $ptr=Get-Content -Raw -Encoding UTF8 (Join-Path $install 'current.json')|ConvertFrom-Json
 if($ptr.Version -ne $expected -or $ptr.RelativePath -notmatch '^versions\\[\d.]+-[a-f0-9]{12}\\Inhouse-Photos-Server\.exe$'){throw 'Invalid installation pointer'}
 $path=Join-Path $install $ptr.RelativePath
 Check-File $path $ptr.Sha256
 if($expected -eq $manifest.Version){Check-File $path '3e6d0cc6fc35fc271bc98382e44e93c42aeeed30cce9180b72b96e68940a2cb0'}
 $check=Start-Process -FilePath $launcher -ArgumentList '--verify-installed' -Wait -PassThru -NoNewWindow
 if($check.ExitCode){throw 'The stable launcher rejected the installation'}
 return $path
}
function Find-WindowProcess([string]$file,[int]$seconds=60){
  $end=[DateTime]::UtcNow.AddSeconds($seconds)
  do {
    $items=@(Get-Process -Name 'Inhouse-Photos-Server' -ErrorAction SilentlyContinue|Where-Object {$_.Path -eq $file -and $_.MainWindowHandle -ne 0})
    if($items.Count -eq 1){return $items[0]}
    Start-Sleep -Milliseconds 250
  }while([DateTime]::UtcNow -lt $end)
  throw 'No manager window from the verified installation'
}
if($Scenario -eq 'fresh'){
  Download-Setup '3.1.119' 'Inhouse-Photos-Server-Full-Setup.exe' '8ada2472115060ec79b2ef2c868f983a5d8c84b6cf5c4ff5657c8f8550f515a2'
  $first=Start-Process $setup -PassThru
  Press-Button (Get-Button $first.Id 'Instalar')
  if(!$first.WaitForExit(170000) -or $first.ExitCode -ne 0){throw 'The public installer did not finish'}
  $file=Read-Install $manifest.Version
  $new=Find-WindowProcess $file
  $null=Get-Button $new.Id 'Elegir carpeta'
  $null=Get-Button $new.Id 'Ya tengo una biblioteca'
  "OK installer closed and started the published manager at the folder chooser, including existing library"
  $dir=Join-Path $settings 'runtime-components\3.1.113'
  Check-File (Join-Path $dir 'Inhouse-Photos-Server-Runtime-3.1.113.zip') '5d402a61ad465f982530f6ab55027a9fc7d5177b0d1450f87371be8226623a35'
  Check-File (Join-Path $dir 'inhouse-server-3.1.113.tar.gz') '52e39441c5d01898016564da2f60b5475b270309a64937b68fc8710f00f51a2d'
  if(Test-Path (Join-Path $settings 'settings.json')){throw 'Unexpected configuration before choosing a location'}
  'OK cached the exact server image and package before choosing storage'
  exit 0
}
Download-Setup '3.1.118' 'Inhouse-Photos-Server-Setup.exe' 'd30834743ecd16ea887dccd2c2eb0ecd01839114948bd68fed7b9aa7d29dc0d1'
$installFirst=Start-Process $setup -ArgumentList '--install-manager-only-fixture' -NoNewWindow -Wait -PassThru
if($installFirst.ExitCode){throw 'Could not install the older manager'}
$file=Read-Install '3.1.118'
"OK installed and verified old 3.1.118 manager on a new profile"
$previousHash=(Get-FileHash (Join-Path $install 'current.json')).Hash
# Only a local synthetic ping, no Docker installation and no personal data.
$ping=Join-Path $work 'ping.py'
@'
from http.server import BaseHTTPRequestHandler,ThreadingHTTPServer
from pathlib import Path
class Health(BaseHTTPRequestHandler):
    def log_message(self,*args):pass
    def do_GET(self):
        if self.path!='/api/server/ping':
            self.send_error(404)
            return
        body=b'{"res":"pong"}'
        self.send_response(200)
        self.send_header('Content-Type','application/json')
        self.send_header('Content-Length',str(len(body)))
        self.end_headers()
        self.wfile.write(body)
with ThreadingHTTPServer(('127.0.0.1',0),Health) as s:
    Path(__file__).with_suffix('.port').write_text(str(s.server_port))
    s.serve_forever()
'@ | Set-Content -Encoding ASCII $ping
$server=Start-Process -FilePath 'python' -ArgumentList ('"'+$ping+'"') -NoNewWindow -PassThru
$info=Join-Path $work 'ping.port'
for($i=0;$i -lt 100 -and !(Test-Path $info);$i++){ Start-Sleep -Milliseconds 120 }
$port=[int](Get-Content -Raw $info)
if($port -lt 1024){throw 'Invalid loopback port'}
$synthetic=Join-Path $work 'Synthetic library'
New-Item $synthetic -ItemType Directory|Out-Null
$sample=Join-Path $synthetic 'Original.png'
[IO.File]::WriteAllBytes($sample,[Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII='))
$original=(Get-FileHash $sample).Hash
$endpoint="http://127.0.0.1:$port"
$pref=[ordered]@{Managed=$true;Installation=$synthetic;Endpoint=$endpoint;LocalEndpoint=$endpoint;ProjectName='inhouse_test';BackupDestination='';ReceiptPath=(Join-Path $work 'missing.json')}
$prefPath=Join-Path $settings 'settings.json'
$null=New-Item $settings -ItemType Directory -Force
$pref|ConvertTo-Json|Set-Content -Encoding UTF8 $prefPath
$prefHash=(Get-FileHash $prefPath).Hash
$old=Start-Process -FilePath $file -WorkingDirectory $install -PassThru
$target=Get-Button $old.Id 'Actualizar' 75
$null=Get-Button $old.Id ('M'+[char]0xe1+'s tarde') 5
'OK real old manager offered the update without manual navigation'
if($Scenario -eq 'later'){
  Press-Button (Get-Button $old.Id ('M'+[char]0xe1+'s tarde') 5)
  Start-Sleep -Seconds 1
  $reminder=Get-Content -Raw (Join-Path $settings 'update-reminder.json')|ConvertFrom-Json
  $period=([long]$reminder.UntilUtc-[DateTime]::UtcNow.Ticks)/[TimeSpan]::TicksPerDay
  if($period -lt 13.99 -or $period -gt 14.001 -or $reminder.Version -ne $manifest.Version){throw 'Wrong snooze period'}
  Check-File (Join-Path $install 'current.json') $previousHash
  'OK retained 3.1.118 and deferred only 3.1.119 for 14 days'
}else{
  $server.Kill()
  $server.WaitForExit()
  Press-Button $target
  if(!$old.WaitForExit(90000)){throw 'Previous manager did not hand off'}
  'OK the old manager closed after downloading the update'
  $deadline=[DateTime]::UtcNow.AddSeconds(115)
  do{
    $current=Get-Content -Raw (Join-Path $install 'current.json')|ConvertFrom-Json
    if($current.Version -eq $manifest.Version){break}
    Start-Sleep -Milliseconds 240
  }while([DateTime]::UtcNow -lt $deadline)
  $newfile=Read-Install $manifest.Version
  $new=Find-WindowProcess $newfile 90
  if($new.Id -eq $old.Id){throw 'The manager did not restart'}
  Check-File (Join-Path $install 'previous.json') $previousHash
  'OK the 3.1.119 manager opened automatically with the 3.1.118 pointer preserved'
  $state=Get-Content -Raw (Join-Path $settings 'system-update.json')|ConvertFrom-Json
  if($state.State -eq 'completed' -or $state.TargetVersion -ne $manifest.Version -or $state.Installation -ne $synthetic -or $state.Project -ne 'inhouse_test'){
    throw 'The server is absent, update must remain recoverable for this installation'
  }
  if(!(Test-Path (Join-Path $settings 'last-manager-update-error.txt'))){throw 'No record of interrupted completion'}
  'OK missing engine leaves a recovery record for this library without claiming success'
}
Check-File $sample $original
Check-File $prefPath $prefHash
'OK synthetic original and library settings retained byte-for-byte'
