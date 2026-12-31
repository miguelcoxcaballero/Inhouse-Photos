# Run the Windows manager's inventory and selection rules against synthetic
# objects only. No disk cmdlet (even a read) is allowed to reach the host.
$ErrorActionPreference = 'Stop'
$source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '../../desktop/storage.ps1'))
$tokens = $null
$errors = $null
$tree = [System.Management.Automation.Language.Parser]::ParseInput($source, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw $errors[0] }

$readOnly = @('Get-SafeInventory','Where-Object','ForEach-Object','ConvertTo-Json','ConvertFrom-Json','Select-Object','Get-Date')
$mocked = @('Get-PhysicalDisk','Get-Disk','Get-StoragePool','Get-StorageSubSystem','New-StoragePool',
            'New-VirtualDisk','Initialize-Disk','New-Partition','Format-Volume','Add-PhysicalDisk')
$commands = $tree.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] }, $true)
foreach ($node in ($commands | Sort-Object { $_.Extent.StartOffset } -Descending)) {
  $name = $node.GetCommandName()
  if ($name -in $readOnly) { continue }
  if ($name -notin $mocked) { throw "Unexpected command in inventory test: $name" }
  $command = $node.CommandElements[0].Extent
  if ($command.Text -cne $name) { throw 'Only literal fixture names are allowed' }
  $source = $source.Insert($command.StartOffset, 'Stub-')
}
$fixture = [scriptblock]::Create($source)
function Check($ok, $label) {
  if (!$ok) { throw "FAILED $label" }
  Write-Host "OK $label"
}
function Reset-Fixture {
  $script:events = [Collections.Generic.List[string]]::new()
  $script:phys = @(1..3 | ForEach-Object {
    [pscustomobject]@{
      DeviceId = "$_"; UniqueId = "drive-$_"; SerialNumber = "sample-$_"; CanPool = $true
      HealthStatus = 'Healthy'; FriendlyName = "Test $_"; Size = 32GB
    }
  })
  $script:disks = @(1..3 | ForEach-Object {
    [pscustomobject]@{
      Number = $_; UniqueId = "disk-$_"; SerialNumber = "sample-$_"
      IsBoot = $false; IsSystem = $false; IsOffline = $false; IsReadOnly = $false
      PartitionStyle = 'RAW'; NumberOfPartitions = 0
    }
  })
  $script:group = [pscustomobject]@{
    UniqueId = 'old'; FriendlyName = 'Inhouse Photos test'; HealthStatus = 'Healthy'
    IsPrimordial = $false; Size = 100GB; AllocatedSize = 60GB
  }
  $script:virtualDisk = [pscustomobject]@{
    Number = 42; IsBoot = $false; IsSystem = $false; PartitionStyle = 'RAW'; NumberOfPartitions = 0
  }
}
function Stub-Get-PhysicalDisk { $script:phys }
function Stub-Get-Disk {
  [CmdletBinding()]
  param([int]$Number=-1, [Parameter(ValueFromPipeline=$true)]$InputObject)
  process {
    if ($Number -gt 0) { $script:disks | Where-Object Number -EQ $Number }
    elseif ($InputObject.UniqueId -eq 'new-virtual') { $script:virtualDisk }
    else { throw 'Invalid source for Get-Disk' }
  }
}
function Stub-Get-StoragePool { param($IsPrimordial) $script:group }
function Stub-Get-StorageSubSystem { [pscustomobject]@{ FriendlyName='Windows Storage Test'; UniqueId='fake' } }
function Stub-New-StoragePool {
  param($FriendlyName, $StorageSubSystemUniqueId, $PhysicalDisks, $ResiliencySettingNameDefault)
  $script:events.Add("pool/$ResiliencySettingNameDefault/$($PhysicalDisks.Count)")
  if ($StorageSubSystemUniqueId -ne 'fake') { throw 'Unexpected subsystem' }
  [pscustomobject]@{ UniqueId='new-group' }
}
function Stub-New-VirtualDisk {
  param($InputObject, $FriendlyName, $ResiliencySettingName, $ProvisioningType, [switch]$UseMaximumSize)
  if ($InputObject.UniqueId -ne 'new-group') { throw 'Wrong pool' }
  $script:events.Add("virtual/$ResiliencySettingName")
  [pscustomobject]@{ UniqueId='new-virtual' }
}
function Stub-Initialize-Disk {
  param($InputObject, $PartitionStyle, [switch]$PassThru)
  $script:events.Add("init/$($InputObject.Number)/$PartitionStyle")
  $InputObject
}
function Stub-New-Partition {
  param($DiskNumber, [switch]$AssignDriveLetter, [switch]$UseMaximumSize)
  $script:events.Add("partition/$DiskNumber")
  [pscustomobject]@{ DiskNumber=$DiskNumber }
}
function Stub-Format-Volume {
  param($FileSystem, $NewFileSystemLabel, [switch]$Confirm)
  process {
    $script:events.Add("format/$($_.DiskNumber)/$FileSystem")
    [pscustomobject]@{ DriveLetter='T' }
  }
}
function Stub-Add-PhysicalDisk {
  param($StoragePool, $PhysicalDisks)
  $script:events.Add("add/$($StoragePool.UniqueId)/$($PhysicalDisks.Count)")
}
function Inventory { & $fixture -Action Inspect | ConvertFrom-Json }
function Request($mode, $selected) {
  @{ Mode=$mode; PoolId='old'; Disks=@($selected); Confirmation='CREAR' }
}
function Run-Fixture($payload, $action='Create') {
  $bytes = [Text.Encoding]::UTF8.GetBytes(($payload | ConvertTo-Json -Depth 8))
  & $fixture -Action $action -RequestBase64 ([Convert]::ToBase64String($bytes)) | ConvertFrom-Json
}
function Reject($label, $payload, $action='Create', $expected='') {
  $failed = $false
  try { $null = Run-Fixture $payload $action } catch { $failed = $true }
  Check ($failed -and (($script:events -join ',') -ceq $expected)) $label
}

Reset-Fixture
$baseline = Inventory
Check ($baseline.Disks.Count -eq 3 -and $baseline.Pools.Count -eq 1 -and $baseline.Pools[0].Free -eq 40GB) 'inventory and available pool space'
Check (($baseline.Disks | Where-Object { !$_.Eligible }).Count -eq 0 -and $script:events.Count -eq 0) 'read-only inventory'
$protected = [ordered]@{
  'already in a pool' = { $script:phys[0].CanPool = $false }
  'missing identity' = { $script:phys[0].DeviceId = 'missing' }
  'empty serial' = { $script:phys[0].SerialNumber = ' ' }
  'mismatched serial' = { $script:disks[0].SerialNumber = 'other' }
  'boot disk' = { $script:disks[0].IsBoot = $true }
  'system disk' = { $script:disks[0].IsSystem = $true }
  'partitioned' = { $script:disks[0].PartitionStyle = 'GPT' }
  'existing partitions' = { $script:disks[0].NumberOfPartitions = 1 }
  'offline' = { $script:disks[0].IsOffline = $true }
  'read only' = { $script:disks[0].IsReadOnly = $true }
  'poor health' = { $script:phys[0].HealthStatus = 'Warning' }
  'small capacity' = { $script:phys[0].Size = 8GB }
}
foreach ($case in $protected.GetEnumerator()) {
  Reset-Fixture
  & $case.Value
  $snapshot = Inventory
  Check (!$snapshot.Disks[0].Eligible -and $snapshot.Disks[1].Eligible -and $script:events.Count -eq 0) $case.Key
}

# Retain the program's unmodified Windows principal check. GitHub-hosted
# Windows workers run elevated. Other systems can still check inventory.
if ($env:OS -ne 'Windows_NT') {
  Write-Host 'Only inventory runs outside Windows'
  return
}
$principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
$elevated = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
Reset-Fixture
$pair = @($baseline.Disks[0], $baseline.Disks[1])
if (!$elevated) {
  Reject 'declined administrator permission' (Request Mirror $pair)
  if ($env:GITHUB_ACTIONS) { throw 'Elevated Windows test worker required for the remaining fixture tests' }
  return
}
foreach ($case in $protected.GetEnumerator()) {
  Reset-Fixture
  & $case.Value
  Reject ("re-check " + $case.Key) (Request Mirror $pair)
}
Reset-Fixture
$unconfirmed = Request Mirror $pair
$unconfirmed.Confirmation = 'crear'
Reject 'confirmation is explicit and case sensitive' $unconfirmed
Reject 'duplicate selection' (Request Mirror @($pair[0],$pair[0]))
Reject 'one disk mirror' (Request Mirror $pair[0])
Reject 'two disk parity' (Request Parity $pair)
Reject 'no redundancy' (Request Simple $pair)
$script:disks[0].UniqueId = 'replacement'
Reject 'different drive since selection' (Request Mirror $pair)
Reset-Fixture
$script:group.HealthStatus = 'Warning'
Reject 'unhealthy target' (Request Mirror $pair) Add
Reset-Fixture
$script:group.FriendlyName = 'Unrelated'
Reject 'unrelated target' (Request Mirror $pair) Add
Reset-Fixture
$script:virtualDisk.NumberOfPartitions = 1
Reject 'stop before initializing an existing virtual volume' (Request Mirror $pair) Create 'pool/Mirror/2,virtual/Mirror'

foreach ($mode in 'Mirror','Parity') {
  Reset-Fixture
  $chosen = if ($mode -eq 'Mirror') { $pair } else { $baseline.Disks }
  $reply = Run-Fixture (Request $mode $chosen)
  $wanted = "pool/$mode/$($chosen.Count),virtual/$mode,init/42/GPT,partition/42,format/42/NTFS"
  Check ($reply.Drive -eq 'T' -and $reply.PoolId -eq 'new-group' -and ($script:events -join ',') -ceq $wanted) "$mode targets only the new virtual disk"
}
Reset-Fixture
$null = Run-Fixture (Request Mirror $pair[0]) Add
Check (($script:events -join ',') -ceq 'add/old/1') 'extend eligible pool without formatting'
