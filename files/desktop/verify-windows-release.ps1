[CmdletBinding()]
param(
  [Parameter(Mandatory=$true)][ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+$')][string]$Version,
  [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$SourceCommit,
  [ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+$')][string]$PinnedRuntimeVersion,
  [string]$FullInstallerPath,
  [switch]$SkipInstallationVerification,
  [switch]$SkipHandoffVerification,
  [string]$BuildDirectory,
  [string]$ReportPath,
  [string]$ManifestPath,
  [string]$PreviousInstallerPath,
  [string]$BootstrapInstallerPath,
  [string]$PreviousProductInstallerPath,
  [string]$CurrentManagerInstallerPath,
  [string]$Manager3111InstallerPath,
  [string]$Manager3112InstallerPath,
  [string]$Manager3113InstallerPath,
  [string]$Manager3114InstallerPath,
  [string]$Manager3115InstallerPath,
  [string]$Manager3116InstallerPath,
  [string]$Manager3117InstallerPath,
  [string]$Manager3118InstallerPath
)
$ErrorActionPreference = 'Stop'
if(-not $BuildDirectory){$BuildDirectory=Join-Path $PSScriptRoot 'dist'}
if(-not $ReportPath){$ReportPath=Join-Path $PSScriptRoot 'dist\windows-release-verification.json'}
if(-not $ManifestPath){$ManifestPath=Join-Path $PSScriptRoot '..\windows-server-update.json'}
if(-not $PinnedRuntimeVersion){$PinnedRuntimeVersion=$Version}

function Get-LowerSha256([string]$Path) {
  return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Invoke-CheckedExecutable([string]$Path, [string[]]$Arguments, [int]$TimeoutSeconds = 60) {
  $start = New-Object Diagnostics.ProcessStartInfo
  $start.FileName = $Path
  $start.Arguments = $Arguments -join ' '
  $start.UseShellExecute = $false
  $start.CreateNoWindow = $true
  $start.RedirectStandardOutput = $true
  $start.RedirectStandardError = $true
  $process = New-Object Diagnostics.Process
  $process.StartInfo = $start
  try {
    if (-not $process.Start()) { throw "Could not start verification: $Path" }
    $output = $process.StandardOutput.ReadToEndAsync()
    $errors = $process.StandardError.ReadToEndAsync()
    if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
      try { $process.Kill() } catch {}
      throw "Verification timed out: $Path $($Arguments -join ' ')"
    }
    $text = $output.GetAwaiter().GetResult()
    $details = $errors.GetAwaiter().GetResult()
    if ($process.ExitCode -ne 0) {
      throw "Verification exited $($process.ExitCode): $Path $($Arguments -join ' '): $details $text"
    }
    return $text.Trim()
  } finally { $process.Dispose() }
}

function Get-EmbeddedResourceHash([Reflection.Assembly]$Assembly, [string]$Name) {
  $stream = $Assembly.GetManifestResourceStream($Name)
  if ($null -eq $stream) { throw "Required embedded resource is missing: $Name" }
  $sha = [Security.Cryptography.SHA256]::Create()
  try { return ([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-', '').ToLowerInvariant() }
  finally { $sha.Dispose(); $stream.Dispose() }
}

if ($env:OS -ne 'Windows_NT') { throw 'Windows release verification requires Windows' }
$BuildDirectory = [IO.Path]::GetFullPath($BuildDirectory)
$manager = Join-Path $BuildDirectory 'Inhouse-Photos-Server.exe'
$installer = Join-Path $BuildDirectory 'Inhouse-Photos-Server-Setup.exe'
$publicDownloads = Join-Path $BuildDirectory 'public-downloads.zip'
if (-not (Test-Path -LiteralPath $publicDownloads -PathType Leaf)) { throw 'Built public download archive is missing' }
$publicDownloadsHash = Get-LowerSha256 $publicDownloads
foreach ($binary in @($manager, $installer)) {
  if (-not (Test-Path -LiteralPath $binary -PathType Leaf)) { throw "Built executable is missing: $binary" }
  $info = [Reflection.AssemblyName]::GetAssemblyName($binary)
  if ($info.Version.ToString() -ne "$Version.0") { throw "Unexpected assembly version: $($info.Version)" }
  if ($info.ProcessorArchitecture -ne [Reflection.ProcessorArchitecture]::Amd64) { throw 'Executable must target x64' }
  if ((Get-Item -LiteralPath $binary).Length -gt 20MB) { throw 'Executable exceeds the installed updater download limit' }
  $assembly = [Reflection.Assembly]::LoadFile($binary)
  $backendVersion = $assembly.GetType('InhousePhotos.Backend').GetField('Version').GetRawConstantValue()
  $runtimeVersion = $assembly.GetType('InhousePhotos.RuntimeUpdates').GetField('LatestVersion').GetRawConstantValue()
  if ($backendVersion -ne $Version -or $runtimeVersion -ne $PinnedRuntimeVersion) {
    throw 'The Windows product must match its explicitly pinned bill of materials'
  }
  foreach ($name in @('GoogleLogin.js', 'storage.ps1', 'server-runtime-update.ps1', 'server-runtime-queue-handoff.cjs')) {
    if ((Get-EmbeddedResourceHash $assembly "InhousePhotos.$name") -ne (Get-LowerSha256 (Join-Path $PSScriptRoot $name))) {
      throw "Embedded $name does not match the verified source"
    }
  }
  if ((Get-EmbeddedResourceHash $assembly 'InhousePhotos.OFL.txt') -ne (Get-LowerSha256 (Join-Path $PSScriptRoot 'fonts\OFL.txt'))) {
    throw 'The font license must match the bundled distribution'
  }
  $packed = $assembly.GetManifestResourceStream($assembly.GetName().Name + '.g.resources')
  $fonts = New-Object System.Resources.ResourceReader($packed)
  try {
    foreach($face in @('Regular','Medium')) {
      $key = 'fonts/' + $face.ToLowerInvariant() + '.ttf'
      $entry = $fonts.GetEnumerator() | Where-Object { $_.Key -ceq $key }
      if (!$entry -or (Get-FileHash -InputStream $entry.Value -Algorithm SHA256).Hash.ToLowerInvariant() -ne (Get-LowerSha256 (Join-Path $PSScriptRoot "fonts\$face.ttf"))) {
        throw "The bundled font $face does not match the source"
      }
    }
  } finally { $fonts.Close(); $packed.Dispose() }
  if ((Get-EmbeddedResourceHash $assembly 'InhousePhotos.google-oauth.js') -ne (Get-LowerSha256 (Join-Path $PSScriptRoot '..\vendor\inhouse-services-updater\auth\google-oauth.js'))) {
    throw 'Embedded Google OAuth does not match the Inhouse module'
  }
  if ((Get-EmbeddedResourceHash $assembly 'InhousePhotos.public-downloads.zip') -ne $publicDownloadsHash) {
    throw 'Embedded public downloads do not match the verified build archive'
  }
}
$managerHash = Get-LowerSha256 $manager
$installerHash = Get-LowerSha256 $installer
$setupAssembly = [Reflection.Assembly]::LoadFile($installer)
$runtimeType = $setupAssembly.GetType('InhousePhotos.RuntimeUpdates')
$runtimePins = [ordered]@{}
foreach ($field in @('LatestVersion', 'LatestImage', 'LatestImageId', 'LatestConfigImageId', 'SourceCommit', 'SchemaSha256', 'ArchiveSha256', 'ManifestSha256', 'PackageSha256', 'PackageUrl')) {
  $runtimePins[$field] = $runtimeType.GetField($field).GetRawConstantValue()
}
if ($runtimePins.LatestImage -ne "inhouse-photos-server:v$PinnedRuntimeVersion" -or
    -not [Regex]::IsMatch($runtimePins.PackageUrl,
      '^https://github\.com/miguelcoxcaballero/Inhouse-Photos/releases/download/server-runtime-v' +
      [Regex]::Escape($PinnedRuntimeVersion) + '(?:-r[1-9][0-9]*)?/Inhouse-Photos-Server-Runtime-' + [Regex]::Escape($PinnedRuntimeVersion) + '\.zip$')) {
  throw 'The installer must pin the verified runtime release for this product version'
}
$serverVersion = (Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\server\package.json') -Raw | ConvertFrom-Json).version
if ($serverVersion -ne $PinnedRuntimeVersion) { throw 'Server package does not match the product bill of materials' }
if ((Get-EmbeddedResourceHash $setupAssembly 'InhousePhotos.payload.exe') -ne $managerHash) {
  throw 'Installer does not contain the exact built manager'
}
Invoke-CheckedExecutable $installer @('--verify-payload') | Out-Null
Invoke-CheckedExecutable $manager @('--self-test') | Out-Null
Invoke-CheckedExecutable $manager @('--verify-fonts') | Out-Null
if(-not $SkipHandoffVerification){Invoke-CheckedExecutable $manager @('--verify-runtime-handoff') | Out-Null}
Invoke-CheckedExecutable $manager @('--verify-system-update-intent') | Out-Null

# Use the installer's actual stable launcher location. Fixtures are installed
# only on a fresh Windows CI profile, never over an existing user's launcher.
$launcher = $setupAssembly.GetType('InhousePhotos.Backend').GetProperty('Launcher').GetValue($null, $null)
$fixtures = @()
if ($BootstrapInstallerPath) { $fixtures += @{ path = $BootstrapInstallerPath; version = '1.2.16'; sha256 = '9378c9b3cc1366699011b29d5a06c32451a417b6fd0ba2574981c329844be65d' } }
if ($PreviousInstallerPath) { $fixtures += @{ path = $PreviousInstallerPath; version = '1.2.17'; sha256 = 'd6eb4b2ce1331f32688f48ab87f649285a84fbe6996b6e8e1c96cb3af12e5981' } }
if ($PreviousProductInstallerPath) { $fixtures += @{ path = $PreviousProductInstallerPath; version = '3.1.96'; sha256 = '1857acdac75128fc79ab0b2628b704700beaf8dd8117936ba04ace90d8e2b016' } }
if ($CurrentManagerInstallerPath) { $fixtures += @{ path = $CurrentManagerInstallerPath; version = '3.1.99'; sha256 = '78f6d927baec28bcf1a4684adb1d9c1ff0183c5e25c6c2d791345bcc321632b3' } }
if ($Manager3111InstallerPath) { $fixtures += @{ path = $Manager3111InstallerPath; version = '3.1.111'; sha256 = '2f390cfdb1ccff98d99f3cfa3f149de7b209d301ab549d36b4787f4e518bea71' } }
if ($Manager3112InstallerPath) { $fixtures += @{ path = $Manager3112InstallerPath; version = '3.1.112'; sha256 = '6317d3e6d8664437d4a7c8f94900dede3bbcbb98a7b2d496497937ade7d0d158' } }
if ($Manager3113InstallerPath) { $fixtures += @{ path = $Manager3113InstallerPath; version = '3.1.113'; sha256 = 'ad74bf66edc928646f09c6c998fda19f05b5d5d76a257bd6f47929c479d36993' } }
if ($Manager3114InstallerPath) { $fixtures += @{ path = $Manager3114InstallerPath; version = '3.1.114'; sha256 = 'a39512cb796a420efd526eeb06a8951f8cef6854e0349e869eb24f310423ae88' } }
if ($Manager3115InstallerPath) { $fixtures += @{ path = $Manager3115InstallerPath; version = '3.1.115'; sha256 = '783634ddf3ee99d4a3f3a96b2e58a04565df7c01848516aac0c7b1becc0579f8' } }
if ($Manager3116InstallerPath) { $fixtures += @{ path = $Manager3116InstallerPath; version = '3.1.116'; sha256 = 'ead3bc32265cbb8886897ff006ce8900357941bf162a947aa0067dc449898cd0' } }
if ($Manager3117InstallerPath) { $fixtures += @{ path = $Manager3117InstallerPath; version = '3.1.117'; sha256 = 'd3d475fbb2ad82eb8b5dbfc42ee5acd8d045f2b1be7fbb57535cb118288ef979' } }
if ($Manager3118InstallerPath) { $fixtures += @{ path = $Manager3118InstallerPath; version = '3.1.118'; sha256 = 'd30834743ecd16ea887dccd2c2eb0ecd01839114948bd68fed7b9aa7d29dc0d1' } }
$verifiedPreviousVersions = @()
if ($SkipInstallationVerification -and $fixtures.Count -gt 0) {throw 'Cannot skip explicitly requested upgrade fixtures.'}
$pointer = Join-Path (Split-Path -Parent $launcher) 'current.json'
if ($fixtures.Count -gt 0 -and ((Test-Path -LiteralPath $launcher) -or (Test-Path -LiteralPath $pointer))) {
  throw 'Legacy upgrade verification requires a fresh isolated Windows profile'
}
for ($index = 0; $index -lt $fixtures.Count; $index++) {
  $fixture = $fixtures[$index]
  $fixturePath = [IO.Path]::GetFullPath($fixture.path)
  if ([Reflection.AssemblyName]::GetAssemblyName($fixturePath).Version.ToString(3) -ne $fixture.version) {
    throw "Unexpected legacy fixture version: $($fixture.version)"
  }
  $fixtureHash = Get-LowerSha256 $fixturePath
  if ($fixtureHash -ne $fixture.sha256) { throw "Fixture $($fixture.version) does not match the immutable public installer" }
  Invoke-CheckedExecutable $fixturePath @('--verify-payload') | Out-Null
  # Both recent managers support profile-isolated installation.
  # Its --install-current command would additionally download the full engine.
  $fixtureInstall = if ($fixture.version -in @('3.1.99','3.1.111','3.1.112','3.1.113','3.1.114','3.1.115','3.1.116','3.1.117','3.1.118')) { '--install-manager-only-fixture' } else { '--install-current' }
  Invoke-CheckedExecutable $fixturePath @($fixtureInstall) | Out-Null
  if (-not (Invoke-CheckedExecutable $fixturePath @('--verify-installed')).StartsWith("$($fixture.version) ")) {
    throw "The fixture did not install manager $($fixture.version)"
  }
  Invoke-CheckedExecutable $installer @('--install-manager-only-fixture') | Out-Null
  if ((Invoke-CheckedExecutable $installer @('--verify-installed')) -ne "$Version $managerHash") {
    throw "Upgrade from $($fixture.version) did not install the exact built payload"
  }
  if ((Get-LowerSha256 $launcher) -ne $fixtureHash) { throw 'The existing stable launcher was unexpectedly replaced' }
  if ((Invoke-CheckedExecutable $launcher @('--verify-installed')) -ne "$Version $managerHash") {
    throw "The $($fixture.version) launcher cannot resolve the verified $Version installation"
  }
  $verifiedPreviousVersions += $fixture.version
  if ($index -lt $fixtures.Count - 1) {
    # Remove only the exact launcher created by this fixture. Preserve all
    # version slots, configuration and library files for the next upgrade.
    if ((Get-LowerSha256 $launcher) -ne $fixtureHash) { throw 'Refusing to remove an unrecognized launcher' }
    # The next older manager enforces downgrade protection. Archive only this
    # fixture's verified active pointer before setting up its own clean slot.
    $current = Get-Content -LiteralPath $pointer -Raw | ConvertFrom-Json
    if ($current.Version -cne $Version -or $current.Sha256 -cne $managerHash) { throw 'Unexpected fixture pointer' }
    Move-Item -LiteralPath $pointer -Destination (Join-Path $BuildDirectory "verified-$($fixture.version)-pointer.json")
    Remove-Item -LiteralPath $launcher
  }
}
if ($fixtures.Count -eq 0 -and -not $SkipInstallationVerification) {
  Invoke-CheckedExecutable $installer @('--install-manager-only-fixture') | Out-Null
  if ((Invoke-CheckedExecutable $installer @('--verify-installed')) -ne "$Version $managerHash") {
    throw 'Installed manager does not match the built payload'
  }
}

$notes = 'Evita mezclar fechas y ubicaciones de Google Fotos entre archivos con nombres similares.'
$notes = [Regex]::Unescape($notes)
$manifest = [ordered]@{
  Version = $Version
  InstallerUrl = "https://github.com/miguelcoxcaballero/Inhouse-Photos/releases/download/server-v$Version/Inhouse-Photos-Server-Setup.exe"
  Sha256 = $installerHash
  Notes = $notes
}
if($FullInstallerPath) {
  $full=[IO.Path]::GetFullPath($FullInstallerPath)
  if([Reflection.AssemblyName]::GetAssemblyName($full).Version.ToString() -ne "$Version.0"){throw 'Full installer version mismatch.'}
  Invoke-CheckedExecutable $full @('--verify-full-package') -TimeoutSeconds 90|Out-Null
  $manifest.FullInstallerUrl="https://github.com/miguelcoxcaballero/Inhouse-Photos/releases/download/server-v$Version/Inhouse-Photos-Server-Full-Setup.exe"
  $manifest.FullInstallerSha256=Get-LowerSha256 $full
}
$utf8 = New-Object Text.UTF8Encoding($false)
[IO.File]::WriteAllText([IO.Path]::GetFullPath($ManifestPath), ($manifest | ConvertTo-Json).Replace("`r`n", "`n") + "`n", $utf8)
$hashLines = @(
  "$installerHash  Inhouse-Photos-Server-Setup.exe",
  "$managerHash  Inhouse-Photos-Server.exe",
  "$(Get-LowerSha256 $ManifestPath)  windows-server-update.json"
)
if($FullInstallerPath){$hashLines+="$($manifest.FullInstallerSha256)  Inhouse-Photos-Server-Full-Setup.exe"}
[IO.File]::WriteAllText((Join-Path $BuildDirectory 'SHA256SUMS.txt'), ($hashLines -join "`n") + "`n", $utf8)
$sourceHashes = [ordered]@{}
$sourceFiles = @((Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File).FullName)
$sourceFiles += @('build.ps1', 'brand.xaml', 'fonts\Regular.ttf', 'fonts\Medium.ttf', 'fonts\OFL.txt', 'GoogleLogin.js', 'storage.ps1', 'server-runtime-update.ps1', 'server-runtime-queue-handoff.cjs', 'package-public-downloads.ps1') | ForEach-Object { Join-Path $PSScriptRoot $_ }
foreach ($source in ($sourceFiles | Sort-Object)) { $sourceHashes[[IO.Path]::GetFileName($source)] = Get-LowerSha256 $source }
$report = [ordered]@{
  version = $Version
  productInstallationChecked = (-not $SkipInstallationVerification)
  sourceCommit = $SourceCommit
  verifiedAt = [DateTime]::UtcNow.ToString('o')
  installerSha256 = $installerHash
  managerSha256 = $managerHash
  assemblyVersion = "$Version.0"
  serverPackageVersion = $serverVersion
  serverPackageSha256 = Get-LowerSha256 (Join-Path $PSScriptRoot '..\server\package.json')
  runtimePins = $runtimePins
  sourceSha256 = $sourceHashes
  embeddedRuntimeHelpersMatchSource = $true
  publicDownloadsZipSha256 = $publicDownloadsHash
  embeddedPublicDownloadsMatchArchive = $true
  managerSelfTest = $true
  runtimeHelperProcessVerified = (-not $SkipHandoffVerification)
  systemUpdateIntentVerified = $true
  installerPayloadVerified = $true
  installationVerified = (-not $SkipInstallationVerification)
  fullInstallerVerified = [bool]$FullInstallerPath
  fullInstallerSha256 = if($FullInstallerPath){$manifest.FullInstallerSha256}else{''}
  bootstrapFromManager1216Verified = $verifiedPreviousVersions -contains '1.2.16'
  upgradeFromManager1217Verified = $verifiedPreviousVersions -contains '1.2.17'
  verifiedFromManager3111 = $verifiedPreviousVersions -contains '3.1.111'
  verifiedFromManager3114 = $verifiedPreviousVersions -contains '3.1.114'
  verifiedFromManager3115 = $verifiedPreviousVersions -contains '3.1.115'
  verifiedFromManager3116 = $verifiedPreviousVersions -contains '3.1.116'
  verifiedFromManager3117 = $verifiedPreviousVersions -contains '3.1.117'
  verifiedFromManager3118 = $verifiedPreviousVersions -contains '3.1.118'
  verifiedFromManager3113 = $verifiedPreviousVersions -contains '3.1.113'
  verifiedFromManager3112 = $verifiedPreviousVersions -contains '3.1.112'
  verifiedFromManager3199 = $verifiedPreviousVersions -contains '3.1.99'
  verifiedFromManager3196 = $verifiedPreviousVersions -contains '3.1.96'
  verifiedPreviousManagerVersions = @($verifiedPreviousVersions)
  authenticodeSigned = $false
}
[IO.File]::WriteAllText([IO.Path]::GetFullPath($ReportPath), ($report | ConvertTo-Json -Depth 5).Replace("`r`n", "`n") + "`n", $utf8)
[IO.File]::AppendAllText((Join-Path $BuildDirectory 'SHA256SUMS.txt'), "$(Get-LowerSha256 $ReportPath)  windows-release-verification.json`n", $utf8)
Write-Output ($report | ConvertTo-Json -Depth 5)
