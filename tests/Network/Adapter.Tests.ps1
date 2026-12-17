$ErrorActionPreference='Stop'
$worker=[scriptblock]::Create((Get-Content "$PSScriptRoot/../../src/SpectraDock/NetworkIntelligence/AdapterMaintenance.ps1" -Raw))
$original=$env:LOCALAPPDATA
$env:LOCALAPPDATA=Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
$id=[guid]::NewGuid()
$script:card=[pscustomobject]@{InterfaceGuid=$id.ToString('B');DriverVersion='1';Status='Up';Name='Test'}
$script:prop=[pscustomobject]@{RegistryKeyword='*InterruptModeration';DisplayValue='Enabled';ValidDisplayValues=@('Enabled','Disabled')}
function Get-NetAdapter { param([switch]$Physical) $script:card }
function Get-NetAdapterAdvancedProperty {process { $script:prop }}
function Set-NetAdapterAdvancedProperty {
    param($InputObject,$DisplayValue,[switch]$NoRestart,$Confirm)
    if (!$NoRestart -or $InputObject -ne $script:prop) {throw 'Unsafe write'}
    $script:prop.DisplayValue=$DisplayValue
    if ($script:failWrite) {$script:failWrite=$false; throw 'Mock failure'}
}
try {
    $argsForTest=@{InterfaceGuid=$id;Confirm=$false}
    if ((& $worker @argsForTest).Current -ne 'Enabled') {throw 'Inspection failed'}
    try { & $worker @argsForTest -Action Stage; throw 'Allowed live change' }
    catch { if ($_.Exception.Message -notlike 'Maintenance requires*') {throw} }
    'PASS active adapter protected'
    $script:card.Status='Disconnected'
    $script:failWrite=$true
    try { & $worker @argsForTest -Action Stage; throw 'Missed failure' }
    catch { if ($_.Exception.Message -ne 'Mock failure') {throw} }
    if ($script:prop.DisplayValue -ne 'Enabled' -or (& $worker @argsForTest).PendingRestore) {throw 'Rollback failed'}
    'PASS automatic rollback after write failure'
    & $worker @argsForTest -Action Stage
    if ($script:prop.DisplayValue -ne 'Disabled' -or !(& $worker @argsForTest).PendingRestore) {throw 'Stage failed'}
    $script:card.DriverVersion='2'
    try { & $worker @argsForTest -Action Restore; throw 'Missed driver change' }
    catch { if ($_.Exception.Message -notlike 'Recovery mismatch*') {throw} }
    'PASS driver mismatch protected'
    $script:card.DriverVersion='1'
    & $worker @argsForTest -Action Restore
    if ($script:prop.DisplayValue -ne 'Enabled' -or (& $worker @argsForTest).PendingRestore) {throw 'Restore failed'}
    'PASS original adapter setting restored'
} finally { $env:LOCALAPPDATA=$original }
