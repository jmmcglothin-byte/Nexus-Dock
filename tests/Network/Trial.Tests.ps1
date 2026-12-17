$ErrorActionPreference = 'Stop'
$worker = [scriptblock]::Create((Get-Content "$PSScriptRoot/../../src/SpectraDock/NetworkIntelligence/Trial.ps1" -Raw))
$env:SD_ID = [guid]::NewGuid().ToString('N')
$env:SD_OWNER = $PID
$env:SD_APP = 'example.exe'
$signal = [Threading.EventWaitHandle]::new($false, 'ManualReset', "SpectraDockTrial-$env:SD_ID")
$extendSignal = [Threading.EventWaitHandle]::new($false, 'AutoReset', "SpectraDockTrial-$env:SD_ID-renew")
$script:policy = $null
function Get-NetQosPolicy { param($PolicyStore) $script:policy }
function New-NetQosPolicy {
    param($Name,$PolicyStore,$AppPathNameMatchCondition,$IPProtocolMatchCondition,$DSCPAction,$Confirm)
    if ($PolicyStore -ne 'ActiveStore') { throw 'Persistent store requested' }
    $script:policy = [pscustomobject]@{Name=$Name;AppPathName=$AppPathNameMatchCondition;IPProtocol=$IPProtocolMatchCondition;DSCPValue=$DSCPAction}
    if ($bad) { $script:policy.DSCPValue = 0 }
    $null = $signal.Set()
}
function Remove-NetQosPolicy {
    param($Name,$PolicyStore,$Confirm)
    if ($Name -ne $script:policy.Name -or $PolicyStore -ne 'ActiveStore') { throw 'Wrong policy' }
    $script:policy = $null
}
try {
    foreach ($env:SD_PROTOCOL in @('UDP','TCP')) {
        $null = $signal.Reset()
        if ((& $worker) -ne 'Verified' -or $script:policy) { throw 'Rollback failed' }
        "PASS $env:SD_PROTOCOL cancellation"
    }
    $bad = $true
    $null = $signal.Reset()
    try { & $worker; throw 'Verification accepted invalid policy' }
    catch { if ($_.Exception.Message -ne 'Policy did not match request') { throw } }
    if ($script:policy) { throw 'Failed verification left policy behind' }
    'PASS verification rollback'
    $script:policy = [pscustomobject]@{Name='Existing';AppPathName='C:\Games\example.exe'}
    if ((& $worker) -ne 'Skipped existing application policy' -or $script:policy.Name -ne 'Existing') {
        throw 'Failed to protect existing QoS policy'
    }
    'PASS existing application policy protected'
    $env:SD_PROTOCOL = 'Recover'
    $env:SD_EXPECTED = 'UDP'
    $script:policy = [pscustomobject]@{Name="SpectraDockTrial-$env:SD_ID";AppPathName='other.exe';IPProtocol='UDP';DSCPValue=34}
    try { & $worker; throw 'Ownership not checked' }
    catch { if ($_.Exception.Message -notlike 'Policy ownership mismatch*') { throw } }
    if (!$script:policy) { throw 'Removed unrelated policy' }
    'PASS same-name ownership mismatch protected'
    $script:policy.AppPathName = $env:SD_APP
    & $worker
    if ($script:policy) { throw 'Recovery failed' }
    $script:policy = [pscustomobject]@{Name='Unrelated'}
    & $worker
    if (!$script:policy) { throw 'Removed unrelated policy' }
    'PASS selective recovery'
} finally { $signal.Dispose(); $extendSignal.Dispose() }
