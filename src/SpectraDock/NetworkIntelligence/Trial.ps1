# Only a random, journaled SpectraDock policy can be removed.
$ErrorActionPreference = 'Stop'
$name = 'SpectraDockTrial-' + ([guid]::ParseExact($env:SD_ID,'N')).ToString('N')
function Find-Trial {
    Get-NetQosPolicy -PolicyStore ActiveStore | Where-Object { $_.Name -eq $name }
}
function Undo-Trial {
    $candidate = Find-Trial
    if ($candidate) {
        $recover = $env:SD_PROTOCOL -eq 'Recover'
        $protocol = if ($recover) { $env:SD_EXPECTED } else { $env:SD_PROTOCOL }
        if ($protocol -notin 'TCP','UDP' -or $candidate.AppPathName -ne $env:SD_APP -or
            [string]$candidate.IPProtocol -ne $protocol -or ($recover -and $candidate.DSCPValue -ne 34)) {
            throw 'Policy ownership mismatch or incomplete legacy journal. Preserved for manual review.'
        }
        Remove-NetQosPolicy -Name $name -PolicyStore ActiveStore -Confirm:$false
        if (Find-Trial) { throw 'Policy removal failed' }
    }
}
if ($env:SD_PROTOCOL -eq 'Recover') { Undo-Trial; return }
if ($env:SD_PROTOCOL -notin 'TCP','UDP' -or $env:SD_APP -notmatch '^[a-z0-9_][a-z0-9_. -]{0,100}\.exe$') {
    throw 'Invalid trial request'
}
try {
    $existing = Get-NetQosPolicy -PolicyStore ActiveStore
    foreach ($item in $existing) {
        if ($item.Name -eq $name -or ($item.AppPathName -and
            [IO.Path]::GetFileName($item.AppPathName) -eq $env:SD_APP)) {
            Write-Output 'Skipped existing application policy'
            return
        }
    }
} catch {
    Write-Output ('Skipped QoS access unavailable. ' + $_.Exception.Message)
    return
}
function Assert-Trial {
    $policy = Find-Trial
    if (!$policy -or $policy.DSCPValue -ne 34 -or $policy.AppPathName -ne $env:SD_APP -or
        [string]$policy.IPProtocol -ne $env:SD_PROTOCOL) { throw 'Policy did not match request' }
}
$createdByTrial = $false
$owner = Get-Process -Id ([int]$env:SD_OWNER)
$stop = [Threading.EventWaitHandle]::OpenExisting($name)
$extend = [Threading.EventWaitHandle]::OpenExisting("$name-renew")
try {
    if ($owner.HasExited -or $stop.WaitOne(0)) { return }
    New-NetQosPolicy -Name $name -PolicyStore ActiveStore -AppPathNameMatchCondition $env:SD_APP -IPProtocolMatchCondition $env:SD_PROTOCOL -DSCPAction 34 -Confirm:$false | Out-Null
    $createdByTrial = $true
    Assert-Trial
    Write-Output 'Verified'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $next = 5
    $deadline = 60
    while ($clock.Elapsed.TotalSeconds -lt $deadline -and !$owner.HasExited -and !$stop.WaitOne(500)) {
        if ($extend.WaitOne(0)) {
            $deadline = $clock.Elapsed.TotalSeconds + 60
        }
        if ($clock.Elapsed.TotalSeconds -ge $next) {
            Assert-Trial
            $next += 5
        }
    }
} finally {
    if ($createdByTrial) { Undo-Trial }
    $stop.Dispose()
    $extend.Dispose()
}
