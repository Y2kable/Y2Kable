$ErrorActionPreference = 'Stop'
$script:StartupTaskName = 'Y2Kable - Startup Helper'

function Write-StartupJson($Path, $Value) {
    $parent = Split-Path $Path
    [void][IO.Directory]::CreateDirectory($parent)
    $temporary = $Path + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    [IO.File]::WriteAllText($temporary, ($Value | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    if (Test-Path -LiteralPath $Path) { [IO.File]::Replace($temporary, $Path, ($Path+'.bak')) }
    else { [IO.File]::Move($temporary, $Path) }
}
function Get-StartupConfiguration([string]$Root, [string]$CandidatePath, [bool]$AllowNewDatabase=$false) {
    $path = if ($CandidatePath) { $CandidatePath } else { Join-Path $Root 'server-config.json' }
    if (-not (Test-Path -LiteralPath $path)) { throw 'Installation settings are missing. Open Startup Setup and select your Tunarr program and saved data folder.' }
    $config = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    if ($config.SchemaVersion -ne 1) { throw 'These installation settings are not supported. The existing file has been preserved.' }
    foreach ($field in @('TunarrExecutable','TunarrRoot','HouseholdServerExecutable','ClientExecutable','MediaRoot','LibraryRoot','ReserveHelper')) {
        if ([string]::IsNullOrWhiteSpace($config.$field) -or -not [IO.Path]::IsPathRooted($config.$field)) { throw "The $field location is missing or invalid. Choose the correct folder in Startup Setup." }
    }
    foreach ($field in @('TunarrBaseUrl','HouseholdServerUrl')) {
        $uri = $null
        if (-not [Uri]::TryCreate($config.$field,[UriKind]::Absolute,[ref]$uri) -or -not $uri.IsLoopback -or $uri.Scheme -ne 'http') { throw 'Startup Setup requires this computer''s local server address. Network settings were not changed.' }
    }
    foreach ($field in @('TunarrExecutable','HouseholdServerExecutable')) {
        if (-not (Test-Path -LiteralPath $config.$field -PathType Leaf)) { throw "The program is missing: $($config.$field). Open Startup Setup to locate the installed program." }
    }
    $database = Join-Path $config.TunarrRoot 'db.db'
    if (-not (Test-Path -LiteralPath $database -PathType Leaf)) {
        if($AllowNewDatabase){
            foreach($saved in @('settings.json','db.db-wal','db.db-shm')){
                if(Test-Path -LiteralPath (Join-Path $config.TunarrRoot $saved)){throw 'This folder contains saved Tunarr data but its database is missing. Choose a different empty data folder for a new server, or restore the existing database.'}
            }
            [void][IO.Directory]::CreateDirectory($config.TunarrRoot)
            return $config
        }
        throw "Your saved Tunarr database was not found in $($config.TunarrRoot). Select the folder containing db.db in Startup Setup. No empty replacement was created."
    }
    $stream = [IO.File]::Open($database,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite)
    try { $bytes = New-Object byte[] 16; $count=$stream.Read($bytes,0,16) }
    finally { $stream.Dispose() }
    if ($count -ne 16 -or [Text.Encoding]::ASCII.GetString($bytes) -ne "SQLite format 3`0") { throw 'The selected Tunarr database is not readable as a SQLite database. It was preserved; choose the correct saved data folder in Startup Setup.' }
    return $config
}
function Get-StartupProcesses([string]$Executable) {
    $name = [IO.Path]::GetFileName($Executable).Replace("'","''")
    @(Get-CimInstance Win32_Process -Filter "Name='$name'" | Where-Object { $_.ExecutablePath -and [IO.Path]::GetFullPath($_.ExecutablePath) -ieq [IO.Path]::GetFullPath($Executable) })
}
function Assert-StartupOwner($Config, $Processes) {
    foreach ($process in $Processes) {
        $match = [regex]::Match($process.CommandLine, '(?i)(?:^|\s)--database(?:=|\s+)(?:"([^"]+)"|(\S+))')
        $data = if ($match.Groups[1].Success) { $match.Groups[1].Value } else { $match.Groups[2].Value }
        if (-not $match.Success -or [IO.Path]::GetFullPath($data).TrimEnd('\') -ine [IO.Path]::GetFullPath($Config.TunarrRoot).TrimEnd('\')) {
            throw 'A Tunarr instance is using a different or unspecified database. Close that instance, then click Fix Y2Kable again. Its data was not changed.'
        }
    }
    $port = ([Uri]$Config.TunarrBaseUrl).Port
    $owners = @(Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue | Select-Object -ExpandProperty OwningProcess -Unique)
    foreach ($owner in $owners) {
        if ($owner -notin @($Processes.ProcessId)) { throw "Another program is using Tunarr's port $port. Close that program or correct the address in Startup Setup, then try again. No unrelated process was stopped." }
    }
}
function Test-StartupTunarr($Config) {
    try {
        $version = Invoke-RestMethod ($Config.TunarrBaseUrl.TrimEnd('/') + '/api/version') -TimeoutSec 2
        if (-not $version.tunarr) { return $null }
        $channels = Invoke-RestMethod ($Config.TunarrBaseUrl.TrimEnd('/') + '/api/channels') -TimeoutSec 3
        if ($channels -isnot [Array]) { return $null }
        return [pscustomobject]@{ Version=$version.tunarr; Channels=$channels.Count }
    } catch { return $null }
}
function Wait-StartupTunarr($Config, [int]$Seconds=35) {
    $deadline=[DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        $health=Test-StartupTunarr $Config
        if ($health) { return $health }
        Start-Sleep -Milliseconds 750
    } while ([DateTime]::UtcNow -lt $deadline)
    return $null
}
function Start-StartupPortal([string]$Root) {
    $registration=Join-Path $Root 'portal-service.json'
    if(-not (Test-Path -LiteralPath $registration)){return}
    $portal=Get-Content -LiteralPath $registration -Raw | ConvertFrom-Json
    foreach($field in @('Executable','Configuration')){
        if(-not [IO.Path]::IsPathRooted($portal.$field) -or -not (Test-Path -LiteralPath $portal.$field -PathType Leaf)){throw "The portal $field location is invalid. Restore its installation settings."}
    }
    if(@(Get-StartupProcesses $portal.Executable).Count -eq 0){
        Start-Process -FilePath $portal.Executable -ArgumentList '--viewer-config',('"'+$portal.Configuration+'"') -WorkingDirectory (Split-Path $portal.Executable) -WindowStyle Hidden
    }
}
function Get-StartupSettingsExecutable([string]$Root) {
    $record=Join-Path $Root 'y2kable-installation.json'
    if(Test-Path -LiteralPath $record){
        $installation=Get-Content -LiteralPath $record -Raw | ConvertFrom-Json
        if($installation.Role -ne 'Host'){throw 'Tunarr recovery requires a Host installation.'}
        if(!$installation.Components.Settings){return $null}
        $exe=Join-Path $installation.Components.Settings 'Y2Ksettings.exe'
        if(Test-Path -LiteralPath $exe){return $exe}
        return $null
    }
    foreach($relative in @('Programs/Settings/Y2Ksettings.exe','Y2Ksettings/Y2Ksettings.exe')){
        $exe=Join-Path $Root $relative
        if(Test-Path -LiteralPath $exe){return $exe}
    }
    throw 'Y2K Settings is missing. Restore Settings from the Host installation package.'
}
function Start-StartupProcesses($Config) {
    # Sign-in and explicit Start/Fix resume the persistent recovery controller.
    $root=Split-Path $Config.LibraryRoot
    $supervisor=Get-StartupSettingsExecutable $root
    Assert-StartupOwner $Config @(Get-StartupProcesses $Config.TunarrExecutable)
    if($supervisor){Start-Process -FilePath $supervisor -ArgumentList '--startup','--tunarr-start',('"'+$root+'"') -WorkingDirectory $root -WindowStyle Hidden}
    elseif(!@(Get-StartupProcesses $Config.TunarrExecutable).Count){Start-Process -FilePath $Config.TunarrExecutable -ArgumentList '--database',('"'+$Config.TunarrRoot+'"'),'--port',([uri]$Config.TunarrBaseUrl).Port -WorkingDirectory (Split-Path $Config.TunarrExecutable) -WindowStyle Hidden}
    $server=[Diagnostics.Process]::GetProcessesByName([IO.Path]::GetFileNameWithoutExtension($Config.HouseholdServerExecutable))
    try {
        # A separate portal may share the filename. Check our server's actual path.
        $ours=@($server | Where-Object { try { $_.MainModule.FileName -ieq $Config.HouseholdServerExecutable } catch { $false } })
        if ($ours.Count -eq 0) { Start-Process -FilePath $Config.HouseholdServerExecutable -WorkingDirectory (Split-Path $Config.HouseholdServerExecutable) -WindowStyle Hidden }
    } finally { foreach($process in $server){$process.Dispose()} }
    # Both services open the family settings store during startup. Let TV finish
    # its initialization before Control opens the same file on a cold Host.
    $deadline=[DateTime]::UtcNow.AddSeconds(60)
    do {
        try { $null=Invoke-RestMethod ($Config.HouseholdServerUrl+'/api/v1/health') -TimeoutSec 2; break }
        catch { if([DateTime]::UtcNow -ge $deadline){throw 'The TV service did not become ready before Control service startup.'}; Start-Sleep -Milliseconds 200 }
    } while ($true)
    Start-StartupPortal $root
    $networkRecovery=Join-Path $root 'StartupHelper\NetworkRecovery\Y2Kable.NetworkSupervisor.exe'
    if(Test-Path -LiteralPath $networkRecovery){
        $networkTask=Get-ScheduledTask -TaskName 'Y2Kable - Network Recovery' -ErrorAction SilentlyContinue
        if($networkTask -and $networkTask.State -ne 'Disabled' -and $networkTask.Actions.Execute -eq $networkRecovery){
            $enable=Start-Process -FilePath $networkRecovery -ArgumentList '--root',('"'+$root+'"'),'--enable' -WindowStyle Hidden -Wait -PassThru
            if($enable.ExitCode -ne 0){throw 'Network recovery could not be enabled.'}
            Start-ScheduledTask -TaskName 'Y2Kable - Network Recovery'
        }else{Start-Process -FilePath $networkRecovery -ArgumentList '--root',('"'+$root+'"'),'--start' -WorkingDirectory $root -WindowStyle Hidden}
    }
}
function Set-NetworkRecoveryRegistration([string]$Root,[bool]$Enabled=$true) {
    $exe=Join-Path $Root 'StartupHelper\NetworkRecovery\Y2Kable.NetworkSupervisor.exe'
    if(-not (Test-Path -LiteralPath $exe)){return}
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent().Name
    $action=New-ScheduledTaskAction -Execute $exe -Argument ('--root "'+$Root+'"') -WorkingDirectory $Root
    $trigger=New-ScheduledTaskTrigger -AtLogOn -User $identity
    $principal=New-ScheduledTaskPrincipal -UserId $identity -LogonType Interactive -RunLevel Limited
    $settings=New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero) -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -RestartCount 3 -RestartInterval ([TimeSpan]::FromMinutes(1))
    Register-ScheduledTask -TaskName 'Y2Kable - Network Recovery' -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Description 'Keeps the installed household server and client portal running. Explicit Stop Y2Kable pauses recovery.' -Force | Out-Null
    if(-not $Enabled){Disable-ScheduledTask -TaskName 'Y2Kable - Network Recovery' | Out-Null}
}
function Set-StartupRegistration([string]$Root, [bool]$Enabled=$true) {
    $backup=Join-Path $Root ('StartupHelper\Backups\'+[Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($backup)
    $old=Get-ScheduledTask -TaskName $script:StartupTaskName -ErrorAction SilentlyContinue
    $xml=if($old){Export-ScheduledTask -TaskName $script:StartupTaskName}else{$null}
    if($xml){[IO.File]::WriteAllText((Join-Path $backup 'startup-task.xml'),$xml)}
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent().Name
    $helper=Join-Path $Root 'StartupHelper\Y2Kable-Startup.ps1'
    if (-not (Test-Path -LiteralPath $helper)) { throw 'The startup helper is missing. Restore the StartupHelper folder from your installation package.' }
    $arguments='-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "'+$helper+'" -Mode Start -Headless'
    $action=New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Argument $arguments -WorkingDirectory $Root
    $trigger=New-ScheduledTaskTrigger -AtLogOn -User $identity
    $principal=New-ScheduledTaskPrincipal -UserId $identity -LogonType Interactive -RunLevel Limited
    $settings=New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero) -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
    try {
        Register-ScheduledTask -TaskName $script:StartupTaskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Description 'Starts the installed Y2Kable server and Tunarr at sign-in. No channel warming.' -Force | Out-Null
        if(-not $Enabled){Disable-ScheduledTask -TaskName $script:StartupTaskName | Out-Null}
        $saved=Get-ScheduledTask -TaskName $script:StartupTaskName
        if($saved.Actions.Arguments -ne $arguments){throw 'Windows did not save the expected startup command.'}
        Set-NetworkRecoveryRegistration $Root $Enabled
    } catch {
        if($xml){Register-ScheduledTask -TaskName $script:StartupTaskName -Xml $xml -Force | Out-Null}
        throw
    }
    return $backup
}
function Stop-StuckStartupTunarr($Config, [string]$Root) {
    $processes=@(Get-StartupProcesses $Config.TunarrExecutable)
    Assert-StartupOwner $Config $processes
    $supervisor=Get-StartupSettingsExecutable $Root
    if($supervisor -and (Test-Path -LiteralPath $supervisor)){
        $hold=Start-Process -FilePath $supervisor -ArgumentList '--tunarr-hold',('"'+$Root+'"') -WindowStyle Hidden -PassThru -Wait
        if($hold.ExitCode -ne 0){throw 'Could not pause automatic recovery before repair.'}
    }
    foreach($process in $processes) {
        # The existing shutdown script sends Ctrl+C only into a confirmed private console.
        $stop=Join-Path $Root 'Stop-Y2Kable.ps1'
        if(Test-Path -LiteralPath $stop){
            $signal=Start-Process powershell.exe -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-WindowStyle','Hidden','-File',('"'+$stop+'"'),'-SignalProcessId',$process.ProcessId,'-AllowedConsoleIds',$process.ProcessId -WindowStyle Hidden -PassThru
            if(-not $signal.WaitForExit(5000)){$signal.Kill()}
            $signal.Dispose()
        }
        $remaining=Get-Process -Id $process.ProcessId -ErrorAction SilentlyContinue
        if($remaining -and -not $remaining.WaitForExit(5000)) {
            # Recheck identity immediately before targeting a stuck process. Never kill by name.
            $exact=@(Get-StartupProcesses $Config.TunarrExecutable | Where-Object ProcessId -eq $process.ProcessId)
            Assert-StartupOwner $Config $exact
            if($exact.Count){
                & "$env:SystemRoot\System32\taskkill.exe" /PID $process.ProcessId /T /F | Out-Null
                Wait-Process -Id $process.ProcessId -Timeout 10 -ErrorAction SilentlyContinue
                if(Get-Process -Id $process.ProcessId -ErrorAction SilentlyContinue){throw 'The unresponsive Tunarr process could not be stopped. Restart Windows and use Fix Y2Kable again.'}
            }
        }
    }
    $backup=Join-Path $Config.TunarrRoot ('backups\startup-repair-'+[DateTime]::Now.ToString('yyyyMMdd-HHmmss')+'-'+[Guid]::NewGuid().ToString('N').Substring(0,6))
    [void][IO.Directory]::CreateDirectory($backup)
    foreach($file in @('db.db','db.db-wal','db.db-shm','settings.json')) {
        $source=Join-Path $Config.TunarrRoot $file
        if(Test-Path -LiteralPath $source){Copy-Item -LiteralPath $source -Destination (Join-Path $backup $file)}
    }
    return $backup
}
function Invoke-StartupRepair([string]$Root, [string]$CandidatePath, [bool]$AutoStart=$true, [scriptblock]$Progress={param($message)}, [bool]$NewServer=$false) {
    & $Progress 'Checking your saved installationâ€¦'
    $config=Get-StartupConfiguration $Root $CandidatePath $NewServer
    $processes=@(Get-StartupProcesses $config.TunarrExecutable)
    Assert-StartupOwner $config $processes
    $health=Test-StartupTunarr $config
    $restart=$false
    if(-not $health -and $processes.Count){
        & $Progress 'Giving the existing server a moment to respondâ€¦'
        $health=Wait-StartupTunarr $config 12
        if(-not $health){
            if(@($processes | Where-Object {$_.CreationDate -and ([DateTime]::Now-$_.CreationDate).TotalMinutes -lt 2}).Count){
                throw 'Tunarr is still starting. Leave it running and try Fix Y2Kable again in a minute. Its startup was not interrupted.'
            }
            & $Progress 'Restarting the unresponsive Tunarr server and preserving its databaseâ€¦'
            $null=Stop-StuckStartupTunarr $config $Root
            $restart=$true
        }
    }
    # Validate everything before replacing saved settings or Windows registrations.
    $configPath=Join-Path $Root 'server-config.json'
    $original=if(Test-Path -LiteralPath $configPath){[IO.File]::ReadAllText($configPath)}else{$null}
    if($CandidatePath){
        if($original){$backup=Join-Path $Root ('StartupHelper\Backups\config-'+[Guid]::NewGuid().ToString('N')+'.json');[void][IO.Directory]::CreateDirectory((Split-Path $backup));[IO.File]::WriteAllText($backup,$original)}
        Write-StartupJson $configPath $config
    }
    try {
        & $Progress 'Saving automatic startup for this Windows accountâ€¦'
        $null=Set-StartupRegistration $Root $AutoStart
    } catch {
        if($CandidatePath -and $original){[IO.File]::WriteAllText($configPath,$original)}
        throw
    }
    & $Progress 'Starting any missing server programsâ€¦'
    Start-StartupProcesses $config
    if(-not $health){$health=Wait-StartupTunarr $config 35}
    if(-not $health){throw 'Tunarr did not become ready. Your database is preserved. Open Details to see the repair steps, or use Startup Setup to check its program and data locations.'}
    & $Progress 'Checking Y2Kable''s connectionâ€¦'
    $serverReady=$false
    $deadline=[DateTime]::UtcNow.AddSeconds(15)
    do {
        try {$null=Invoke-RestMethod ($config.HouseholdServerUrl.TrimEnd('/')+'/api/v1/health') -TimeoutSec 2;$serverReady=$true}catch{}
        if(-not $serverReady){Start-Sleep -Milliseconds 500}
    } while(-not $serverReady -and [DateTime]::UtcNow -lt $deadline)
    if(-not $serverReady){throw 'Tunarr is ready, but the Y2Kable background server did not answer. Check the Household Server program location in Startup Setup; no library data was changed.'}
    $message='Ready. Open Y2Kable.'
    if($AutoStart){$message+=' Your server will start automatically when you sign in to Windows.'}
    else{$message+=' Automatic startup is off; use this button to start the server.'}
    if($health.Channels -eq 0){$message+=' Tunarr has no channels yet; add your first program in Admin Tools.'}
    return [pscustomobject]@{Success=$true;Message=$message;TunarrVersion=$health.Version;Channels=$health.Channels;Restarted=$restart;AutoStart=$AutoStart}
}
