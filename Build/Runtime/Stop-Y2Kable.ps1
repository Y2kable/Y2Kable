param(
    [switch]$Preview,
    [switch]$TunarrOnly,
    [int]$SignalProcessId = 0,
    [string]$AllowedConsoleIds = ''
)
$ErrorActionPreference = 'Stop'

# Console services use Ctrl+C for their normal shutdown and database cleanup.
# Run this branch in a separate process so the shutdown window keeps its console.
if ($SignalProcessId -gt 0) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class Y2KableConsoleStop {
    [DllImport("kernel32.dll", SetLastError=true)] public static extern bool FreeConsole();
    [DllImport("kernel32.dll", SetLastError=true)] public static extern bool AttachConsole(uint id);
    [DllImport("kernel32.dll", SetLastError=true)] public static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
    [DllImport("kernel32.dll", SetLastError=true)] public static extern uint GetConsoleProcessList([Out] uint[] ids, uint size);
    [DllImport("kernel32.dll", SetLastError=true)] public static extern bool GenerateConsoleCtrlEvent(uint type, uint group);
}
'@
    [void][Y2KableConsoleStop]::FreeConsole()
    if (-not [Y2KableConsoleStop]::AttachConsole([uint32]$SignalProcessId)) { exit 2 }
    try {
        [void][Y2KableConsoleStop]::SetConsoleCtrlHandler([IntPtr]::Zero, $true)
        $ids = New-Object uint32[] 256
        $count = [Y2KableConsoleStop]::GetConsoleProcessList($ids, $ids.Length)
        if ($count -eq 0 -or $count -gt $ids.Length) { exit 3 }
        $allowed = @($AllowedConsoleIds.Split(',') | ForEach-Object { [int]$_ }) + @($PID)
        for ($i = 0; $i -lt $count; $i++) {
            # Never send Ctrl+C into an unrelated/shared terminal.
            if ([int]$ids[$i] -notin $allowed) { exit 4 }
        }
        if (-not [Y2KableConsoleStop]::GenerateConsoleCtrlEvent(0, 0)) { exit 5 }
        Start-Sleep -Milliseconds 700
    } finally { [void][Y2KableConsoleStop]::FreeConsole() }
    exit 0
}

. (Join-Path $PSScriptRoot 'Y2Kable-Configuration.ps1')
$config = Get-Y2KableInstallConfiguration -InstallRoot $PSScriptRoot
$adminPath = Join-Path $PSScriptRoot 'Development\Y2Kable.AdminTools\bin\Release\net10.0-windows\Y2Kable.AdminTools.exe'
$installedPaths = @($config.ClientExecutable, $adminPath, $config.HouseholdServerExecutable, $config.TunarrExecutable)
$portalPath=$null
$portalRegistration=Join-Path $PSScriptRoot 'portal-service.json'
if(Test-Path -LiteralPath $portalRegistration){
    $portalPath=(Get-Content -LiteralPath $portalRegistration -Raw | ConvertFrom-Json).Executable
    if(-not [IO.Path]::IsPathRooted($portalPath)){throw 'The registered portal executable path is invalid.'}
    $installedPaths+=@($portalPath)
}
if($TunarrOnly){$installedPaths=@($config.TunarrExecutable)}
$logPath = Join-Path $PSScriptRoot 'shutdown.log'
$launchLock = [Threading.Mutex]::new($false, 'Local\Y2Kable-Startup')
$locked = $false

function Write-Status([string]$Message) {
    Write-Host $Message
    if (-not $Preview) { Add-Content -LiteralPath $logPath -Value ('{0:yyyy-MM-dd HH:mm:ss zzz} {1}' -f (Get-Date), $Message) }
}
function Get-InstalledProcesses {
    @(Get-CimInstance Win32_Process | Where-Object {
        $_.ProcessId -ne $PID -and (
            $_.ExecutablePath -in $installedPaths -or
            (-not $TunarrOnly -and $_.Name -in @('powershell.exe', 'pwsh.exe') -and
             $_.CommandLine -match ('(?i)-File\s+"?' + [regex]::Escape($config.ReserveHelper) + '(?:"|\s|$)'))
        )
    })
}
function Get-SameProcess($Snapshot) {
    $live = Get-CimInstance Win32_Process -Filter "ProcessId=$($Snapshot.ProcessId)"
    if ($live -and $live.CreationDate -eq $Snapshot.CreationDate -and $live.ExecutablePath -eq $Snapshot.ExecutablePath) { $live }
}
function Wait-ForExit($Snapshots, [int]$Seconds) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    do {
        $remaining = @($Snapshots | Where-Object { Get-SameProcess $_ })
        if (-not $remaining.Count) { return $true }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $deadline)
    return $false
}
function Get-Descendants($Roots) {
    $all = @(Get-CimInstance Win32_Process)
    $known = @($Roots)
    do {
        $new = @($all | Where-Object {
            $candidate = $_
            $parent = $known | Where-Object { $_.ProcessId -eq $candidate.ParentProcessId } | Select-Object -First 1
            $parent -and $candidate.ProcessId -notin @($known.ProcessId) -and $candidate.CreationDate -ge $parent.CreationDate
        })
        $known += $new
    } while ($new.Count)
    @($known | Where-Object { $_.ProcessId -notin @($Roots.ProcessId) })
}
function Stop-ConsoleService($Service) {
    if (-not (Get-SameProcess $Service)) { return }
    $children = @(Get-Descendants @($Service))
    $allowed = (@($Service.ProcessId) + @($children.ProcessId)) -join ','
    Write-Status "Asking $($Service.Name) to shut down normally..."
    $signal = Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -WindowStyle Hidden -PassThru -Wait -ArgumentList @(
        '-NoProfile', '-ExecutionPolicy', 'RemoteSigned', '-File', ('"' + $PSCommandPath + '"'),
        '-SignalProcessId', $Service.ProcessId, '-AllowedConsoleIds', $allowed
    )
    if ($signal.ExitCode -eq 2 -and $Service.ExecutablePath -in @($config.HouseholdServerExecutable,$portalPath)) {
        # The current household server is a windowless WinExe with no shutdown
        # endpoint or console. Its local admin clients have already been closed.
        # Allow outstanding requests to finish before stopping this exact process.
        Write-Status 'Y2Kable Server has no normal shutdown interface; allowing requests to finish before stopping it...'
        if (-not (Wait-ForExit @($Service) 5)) {
            if (Get-SameProcess $Service) { Stop-Process -Id $Service.ProcessId -ErrorAction Stop }
        }
    }
    if (-not (Wait-ForExit @($Service) 25)) {
        throw "$($Service.Name) did not close normally (signal result $($signal.ExitCode)). It was left running to protect its data."
    }
    # Only clean up media workers positively identified as children of this service.
    foreach ($child in $children) {
        if ($child.Name -in @('ffmpeg.exe', 'ffprobe.exe') -and (Get-SameProcess $child)) {
            Write-Status "Stopping leftover $($child.Name) worker $($child.ProcessId)..."
            Stop-Process -Id $child.ProcessId -ErrorAction SilentlyContinue
        }
    }
    foreach ($search in @($children | Where-Object Name -eq 'meilisearch.exe')) {
        if (-not (Wait-ForExit @($search) 5)) { Stop-ConsoleService $search }
    }
}

try {
    try { $locked = $launchLock.WaitOne(10000) }
    catch [Threading.AbandonedMutexException] { $locked = $true }
    if (-not $locked) { throw 'Y2Kable is starting up. Wait for startup to finish, then run this again.' }
    $targets = @(Get-InstalledProcesses)
    if ($Preview) {
        Write-Host 'PREVIEW ONLY - no processes will be stopped.'
        $targets | Select-Object ProcessId, Name, ExecutablePath | Format-Table -AutoSize
        Write-Host 'Related child processes:'
        Get-Descendants $targets | Select-Object ProcessId, ParentProcessId, Name | Format-Table -AutoSize
        exit 0
    }
    . (Join-Path $PSScriptRoot 'StartupHelper\Startup.Core.ps1')
    $supervisor=Get-StartupSettingsExecutable $PSScriptRoot
    if($supervisor -and (Test-Path -LiteralPath $supervisor)){
        $hold=Start-Process -FilePath $supervisor -ArgumentList '--tunarr-hold',('"'+$PSScriptRoot+'"') -WindowStyle Hidden -Wait -PassThru
        if($hold.ExitCode -ne 0){throw 'Automatic recovery could not be paused. Shutdown was not started.'}
    }
    if(-not $TunarrOnly){
        $networkRecovery=Join-Path $PSScriptRoot 'StartupHelper\NetworkRecovery\Y2Kable.NetworkSupervisor.exe'
        if(Test-Path -LiteralPath $networkRecovery){
            $networkHold=Start-Process -FilePath $networkRecovery -ArgumentList '--root',('"'+$PSScriptRoot+'"'),'--hold' -WindowStyle Hidden -Wait -PassThru
            if($networkHold.ExitCode -ne 0){throw 'Network recovery could not be paused. Shutdown was not started.'}
        }
    }
    Write-Status $(if($TunarrOnly){'Stopping Tunarr; automatic recovery will remain paused.'}else{'Closing Y2Kable and Tunarr...'})
    if (-not $targets.Count) { Write-Status 'Everything is already stopped.'; exit 0 }

    $apps = @($targets | Where-Object { $_.ExecutablePath -in @($config.ClientExecutable, $adminPath) })
    foreach ($app in $apps) {
        if (Get-SameProcess $app) {
            Write-Status "Closing $($app.Name). Please respond to any save prompts."
            $process = Get-Process -Id $app.ProcessId -ErrorAction SilentlyContinue
            if ($process) { [void]$process.CloseMainWindow() }
        }
    }
    if (-not (Wait-ForExit $apps 60)) {
        throw 'An app is busy or has an unanswered save prompt. Background services were left running. Finish or save your work, close the app, and run this again.'
    }
    $targets = @(Get-InstalledProcesses)
    foreach ($helper in @($targets | Where-Object { $_.ExecutablePath -notin $installedPaths })) {
        if (Get-SameProcess $helper) {
            Write-Status 'Stopping the channel-warming helper...'
            Stop-Process -Id $helper.ProcessId -ErrorAction Stop
        }
    }
    $tunarrProcesses = @($targets | Where-Object ExecutablePath -eq $config.TunarrExecutable)
    if ($tunarrProcesses.Count) {
        try {
            $uri = [uri]$config.TunarrBaseUrl
            if (-not $uri.IsLoopback) { throw 'Only the local Tunarr instance may be stopped.' }
            $channels = Invoke-RestMethod -Uri "$($config.TunarrBaseUrl)/api/channels" -TimeoutSec 5
            foreach ($channel in $channels) {
                Invoke-RestMethod -Method Delete -Uri "$($config.TunarrBaseUrl)/api/channels/$($channel.id)/sessions" -TimeoutSec 5 | Out-Null
            }
            Write-Status 'Tunarr streaming sessions ended.'
        } catch { Write-Status "Stream cleanup was unavailable; continuing with normal server shutdown. $($_.Exception.Message)" }
    }
    foreach ($server in @($targets | Where-Object { $_.ExecutablePath -in @($config.HouseholdServerExecutable,$portalPath) })) { Stop-ConsoleService $server }
    foreach ($tunarr in $tunarrProcesses) { Stop-ConsoleService $tunarr }
    $remaining = @(Get-InstalledProcesses)
    if ($remaining.Count) { throw ('Still running: ' + (($remaining.Name | Sort-Object -Unique) -join ', ')) }
    Write-Status $(if($TunarrOnly){'Tunarr is stopped. Use Start Tunarr to resume.'}else{'Y2Kable, Tunarr, and their background helpers are stopped.'})
} catch {
    Write-Status ('Shutdown incomplete: ' + $_.Exception.Message)
    exit 1
} finally {
    if ($locked) { $launchLock.ReleaseMutex() }
    $launchLock.Dispose()
}
