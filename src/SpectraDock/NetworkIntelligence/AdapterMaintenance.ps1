# Maintenance only. Never invoked by the monitoring worker.
[CmdletBinding(SupportsShouldProcess,ConfirmImpact='High')]
param(
    [Parameter(Mandatory)][guid]$InterfaceGuid,
    [ValidateSet('Inspect','Stage','Restore')][string]$Action='Inspect',
    [ValidateSet('InterruptModeration','RSS')][string]$Setting='InterruptModeration'
)
$ErrorActionPreference='Stop'
$keyword='*'+$Setting
$desired=if ($Setting -eq 'RSS') {'Enabled'} else {'Disabled'}
$folder=Join-Path $env:LOCALAPPDATA 'SpectraDock\AdapterRecovery'
$file=Join-Path $folder "$InterfaceGuid-$Setting.json"

function Read-Setting {
    $cards=@(Get-NetAdapter -Physical | Where-Object { [guid]$_.InterfaceGuid -eq $InterfaceGuid })
    if ($cards.Count -ne 1) {throw 'Expected one physical adapter.'}
    $card=$cards[0]
    if ($Action -ne 'Inspect' -and $card.Status -ne 'Disconnected') {
        throw 'Maintenance requires a disconnected adapter. No automatic disconnect or restart.'
    }
    $props=@($card | Get-NetAdapterAdvancedProperty | Where-Object RegistryKeyword -eq $keyword)
    if ($props.Count -ne 1 -or !$props[0].DisplayValue -or
        $props[0].ValidDisplayValues -notcontains $desired -or
        $props[0].ValidDisplayValues -notcontains $props[0].DisplayValue) {
        throw 'Driver does not advertise compatible settings.'
    }
    [pscustomobject]@{Card=$card; Property=$props[0]; Value=$props[0].DisplayValue}
}
function Write-Setting($expected,$value) {
    $now=Read-Setting
    if ($now.Value -ne $expected -or $now.Card.DriverVersion -ne $driver -or
        $now.Property.ValidDisplayValues -notcontains $value) {throw 'Driver or value changed. Review manually.'}
    Set-NetAdapterAdvancedProperty -InputObject $now.Property -DisplayValue $value -NoRestart -Confirm:$false
    if ((Read-Setting).Value -ne $value) {throw 'Staged value failed readback.'}
}
$current=Read-Setting
$driver=$current.Card.DriverVersion
if ($Action -eq 'Inspect') {
    [pscustomobject]@{Adapter=$current.Card.Name; Status=$current.Card.Status; Setting=$keyword;
        Current=$current.Value; Candidate=$desired; PendingRestore=(Test-Path -LiteralPath $file); Restart='Adapter'}
    return
}
if (!$driver) {throw 'Driver identity unavailable.'}
if ($Action -eq 'Stage') {
    if (Test-Path -LiteralPath $file) {throw 'Restore the previous trial first.'}
    if ($current.Value -eq $desired) {throw 'Already configured.'}
    if (!$PSCmdlet.ShouldProcess($current.Card.Name,"Stage $keyword $($current.Value) -> $desired. Adapter restart required")) {return}
    [IO.Directory]::CreateDirectory($folder) | Out-Null
    $backup=@{Adapter=$InterfaceGuid.ToString();Driver=$driver;Keyword=$keyword;Original=$current.Value;Target=$desired} | ConvertTo-Json
    $bytes=[Text.Encoding]::UTF8.GetBytes($backup)
    $stream=[IO.File]::Open($file,'CreateNew','Write','None')
    try { $stream.Write($bytes,0,$bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
    try { Write-Setting $current.Value $desired }
    catch {
        $failure=$_
        if ((Read-Setting).Value -eq $desired) {Write-Setting $desired $current.Value}
        if ((Read-Setting).Value -eq $current.Value) {[IO.File]::Delete($file)}
        throw $failure
    }
    "Staged only. Adapter restart required. Restore with -Action Restore using the same GUID and setting. Backup $file"
} else {
    $saved=[IO.File]::ReadAllText($file) | ConvertFrom-Json
    if ($saved.Adapter -ne $InterfaceGuid.ToString() -or $saved.Keyword -ne $keyword -or $saved.Driver -ne $driver -or
        $saved.Target -ne $desired -or $saved.Original -notin $current.Property.ValidDisplayValues -or
        $current.Value -notin @($desired,$saved.Original)) {throw 'Recovery mismatch. No change.'}
    if (!$PSCmdlet.ShouldProcess($current.Card.Name,"Restore $keyword to $($saved.Original). Adapter restart required")) { return }
    if ($current.Value -ne $saved.Original) {Write-Setting $desired $saved.Original}
    if ((Read-Setting).Value -ne $saved.Original) {throw 'Restore not verified.'}
    [IO.File]::Delete($file)
    'Original setting verified. Adapter restart may be required.'
}
