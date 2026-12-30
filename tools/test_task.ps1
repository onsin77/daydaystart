# Validate: daily trigger with UTC StartBoundary (Z suffix) for scheduled task
$ErrorActionPreference = 'Stop'
$name = 'daydaystart-utc-test'
try {
    $act = New-ScheduledTaskAction -Execute 'cmd.exe' -Argument '/c exit 0'
    $tr = New-ScheduledTaskTrigger -Daily -At ([datetime]'2026-01-01T00:00:00')
    $tr.StartBoundary = '2026-11-05T22:05:00Z'
    $tr.ExecutionTimeLimit = 'PT2H'
    $set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -WakeToRun
    Register-ScheduledTask -TaskName $name -Action $act -Trigger $tr -Settings $set -Force | Out-Null

    $xml = (Get-ScheduledTask -TaskName $name).Xml
    $m = [regex]::Match($xml, '<StartBoundary>([^<]+)</StartBoundary>')
    Write-Output ("StartBoundary in XML: " + $m.Groups[1].Value)

    $info = Get-ScheduledTaskInfo -TaskName $name
    Write-Output ("NextRunTime (local view): " + $info.NextRunTime)
    Write-Output 'RESULT: REGISTER-OK'
}
catch {
    Write-Output ("RESULT: FAILED - " + $_.Exception.Message)
}
finally {
    Unregister-ScheduledTask -TaskName $name -Confirm:$false -ErrorAction SilentlyContinue
    if (-not (Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue)) {
        Write-Output 'CLEANUP: test task removed'
    }
}
