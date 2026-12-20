param([ValidateSet('Menu','Initialize','Start','Admin','Watch','Client','Settings','Station','Portal','Stop','Media')][string]$Action='Menu',[switch]$TestPorts)
$ErrorActionPreference='Stop'
$root=$PSScriptRoot
function Write-Json($path,$value){
 [void][IO.Directory]::CreateDirectory((Split-Path $path))
 $text=$value|ConvertTo-Json -Depth 16
 if((Test-Path -LiteralPath $path) -and [IO.File]::ReadAllText($path).Trim() -ceq $text.Trim()){return}
 $temp=$path+'.tmp';[IO.File]::WriteAllText($temp,$text)
 if(Test-Path -LiteralPath $path){[IO.File]::Replace($temp,$path,$path+'.bak')}else{[IO.File]::Move($temp,$path)}
}
function Initialize-Beta {
 $path=Join-Path $root 'beta-options.json'
 if(Test-Path -LiteralPath $path){$script:options=Get-Content -LiteralPath $path -Raw|ConvertFrom-Json}
 else{
  $script:options=[pscustomobject]@{TunarrPort=8000;ServerPort=9898;PortalPort=9899;ClientPort=9900;DiscoveryPort=9897}
  if($TestPorts){$options.TunarrPort=18080;$options.ServerPort=19898;$options.PortalPort=19899;$options.ClientPort=19900;$options.DiscoveryPort=19897}
  Write-Json $path $options
 }
 $ports=@($options.TunarrPort,$options.ServerPort,$options.PortalPort,$options.ClientPort,$options.DiscoveryPort)
 if(@($ports|Where-Object {$_ -lt 1024 -or $_ -gt 65535}).Count -or @($ports|Sort-Object -Unique).Count -ne 5){throw 'beta-options.json needs five different ports between 1024 and 65535.'}
 $configurationPath=Join-Path $root 'server-config.json'
 $script:newInstallation=!(Test-Path -LiteralPath $configurationPath)
 if(!$script:newInstallation){
  # Admin Tools owns this file. Never reconstruct it from beta-options on startup.
  $script:config=Get-Content -LiteralPath $configurationPath -Raw|ConvertFrom-Json
 }else{
  # Legacy beta-options keep their path mapping, even if the drive is offline.
  # Fresh installs have no parent folder and no media directory is created.
  $legacy=''
  if($options.PSObject.Properties['MediaFolder'] -and $options.MediaFolder){
   $legacy=if([IO.Path]::IsPathRooted($options.MediaFolder)){$options.MediaFolder}else{Join-Path $root $options.MediaFolder}
  }
  $script:config=[pscustomobject]@{SchemaVersion=1;TunarrBaseUrl="http://127.0.0.1:$($options.TunarrPort)";HouseholdServerUrl="http://127.0.0.1:$($options.ServerPort)";MediaRoot=$legacy;ParentMediaFolder=$legacy;LibraryRoot=(Join-Path $root 'Library');TunarrRoot=(Join-Path $root 'Data\Tunarr');TunarrExecutable=(Join-Path $root 'Tools\tunarr.exe');ReserveHelper=(Join-Path $root 'Tools\DisabledReserve.ps1');ClientExecutable=(Join-Path $root 'Programs\Host\Y2Kable.exe');HouseholdServerExecutable=(Join-Path $root 'Programs\Server\Y2Kable TV Service.exe')}
  Write-Json $configurationPath $config
 }
 foreach($dir in @($config.TunarrRoot,(Join-Path $config.LibraryRoot 'Programs'),(Join-Path $root 'Data\Logs'))){[void][IO.Directory]::CreateDirectory($dir)}
 $viewer=Join-Path $root 'Data\Portal\viewer-config.json'
 if(!(Test-Path -LiteralPath $viewer)){Write-Json $viewer @{Enabled=$true;Port=$options.PortalPort;ClientConnectionsEnabled=$true;ClientPort=$options.ClientPort;DiscoveryPort=$options.DiscoveryPort;RuntimeConfigPath=(Join-Path $root 'server-config.json');FamilyPath=(Join-Path $root 'Data\Y2Kable\AdminTools\family-controls.json');ClientStatePath=(Join-Path $root 'Data\Portal\Clients');ViewingProfileId=('local-'+$env:COMPUTERNAME);PrototypeAccessCode=''}}
 if(!(Test-Path -LiteralPath (Join-Path $root 'portal-service.json'))){Write-Json (Join-Path $root 'portal-service.json') @{Executable=(Join-Path $root 'Programs\Portal\Y2Kable Control Service.exe');Configuration=$viewer}}
 Initialize-Viewer 'Host'
 # This standalone Host package does not install a separate Client.
}
function Initialize-Viewer([string]$kind){
 $folder=Join-Path $root $(if($kind -eq 'Host'){'Data\Y2Kable'}else{'Data\Y2Kable Client'})
 if(!(Test-Path -LiteralPath (Join-Path $folder 'settings-path.json'))){Write-Json (Join-Path $folder 'settings-path.json') (Join-Path $root 'Programs\Settings\Y2Ksettings.exe')}
 $aux=Join-Path $folder 'aux-settings.json'
 if(!(Test-Path -LiteralPath $aux)){
  $station=Join-Path $root 'Programs\Station\Y2Kstation.exe'
  $selection=Join-Path $root 'station-location.json'
  if(Test-Path -LiteralPath $selection){
   $chosen=Get-Content -LiteralPath $selection -Raw|ConvertFrom-Json
   if($chosen.Mode -eq 'existing'){
    # Station is optional. An unavailable saved path must not block television startup.
    $station=$chosen.Exe
   }
  }
  if(Test-Path -LiteralPath $station -PathType Leaf){Write-Json $aux $station}
 }
 else{
  $saved=Get-Content -LiteralPath $aux -Raw|ConvertFrom-Json
  if($saved -is [string] -and !(Test-Path -LiteralPath $saved) -and $saved.EndsWith('\Programs\Station\Y2Kstation.exe',[StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath (Join-Path $root 'Programs\Station\Y2Kstation.exe') -PathType Leaf)){Write-Json $aux (Join-Path $root 'Programs\Station\Y2Kstation.exe')}
 }
}
function Launch($relative,$arguments=@()){
 $exe=Join-Path $root $relative
 if(!(Test-Path -LiteralPath $exe -PathType Leaf)){throw "Missing package file: $relative. Extract the entire archive."}
 if($arguments.Count){Start-Process -FilePath $exe -ArgumentList $arguments -WorkingDirectory (Split-Path $exe) -WindowStyle Hidden}
 else{Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -WindowStyle Hidden}
}
function Check-Ports {
 $allowed=@($config.TunarrExecutable,$config.HouseholdServerExecutable,(Join-Path $root 'Programs\Portal\Y2Kable Control Service.exe'))
 foreach($port in @($options.TunarrPort,$options.ServerPort,$options.PortalPort,$options.ClientPort)){
  foreach($listener in @(Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue)){
   $owner=Get-CimInstance Win32_Process -Filter "ProcessId=$($listener.OwningProcess)"
   if(!$owner -or $owner.ExecutablePath -notin $allowed){throw "Port $port is already in use by another installation/program. Stop that server first. This beta did not touch it."}
  }
 }
 foreach($listener in @(Get-NetUDPEndpoint -LocalPort $options.DiscoveryPort -ErrorAction SilentlyContinue)){
  $owner=Get-CimInstance Win32_Process -Filter "ProcessId=$($listener.OwningProcess)"
  if(!$owner -or $owner.ExecutablePath -notin $allowed){throw 'The discovery port is already in use by another server. Stop that server first.'}
 }
}
function Start-Beta {
 Initialize-Beta
 # The graphical setup handles the optional parent-folder chapter.
 Check-Ports
 . (Join-Path $root 'StartupHelper\Startup.Core.ps1')
 $running=@(Get-StartupProcesses $config.TunarrExecutable)
 Assert-StartupOwner $config $running
 if(!$running.Count){
  $engineSettings=Join-Path $config.TunarrRoot 'settings.json'
  if(Test-Path -LiteralPath $engineSettings){$engine=Get-Content -LiteralPath $engineSettings -Raw|ConvertFrom-Json}
  else{
   $engine=Get-Content -LiteralPath (Join-Path $root 'Tools\tunarr-defaults.json') -Raw|ConvertFrom-Json
   $engine.settings.clientId=[guid]::NewGuid().ToString()
   $engine.settings.xmltv.outputPath=Join-Path $config.TunarrRoot 'xmltv.xml'
  }
  if(!(Test-Path -LiteralPath $engineSettings)){
  $engine.system.server.port=$options.TunarrPort
  $engine.system.logging.logsDirectory=Join-Path $config.TunarrRoot 'logs'
  $engine.settings.ffmpeg.ffmpegExecutablePath=Join-Path $root 'Tools\ffmpeg.exe'
  $engine.settings.ffmpeg.ffprobeExecutablePath=Join-Path $root 'Tools\ffprobe.exe'
  $engine.settings.ffmpeg.transcodeDirectory=Join-Path $config.TunarrRoot 'streams'
  }
  Write-Json $engineSettings $engine
  Write-Host 'Starting the media engine...'
  Start-Process -FilePath $config.TunarrExecutable -ArgumentList '--database',('"'+$config.TunarrRoot+'"'),'--port',$options.TunarrPort -WorkingDirectory (Join-Path $root 'Tools') -WindowStyle Hidden
 }
 if(!(Wait-StartupTunarr $config 60)){throw 'The media engine did not become ready. See Data\Tunarr\logs. Saved data was kept.'}
 # The importer registers the actual folders selected by the user.
 # A browsing preference must never register or scan its subfolders.
 Start-StartupProcesses $config
 $ready=$false
 for($i=0;$i -lt 30;$i++){
  try{$null=Invoke-RestMethod ($config.HouseholdServerUrl+'/api/v1/health') -TimeoutSec 2;$null=Invoke-RestMethod "http://127.0.0.1:$($options.PortalPort)/.well-known/y2kable" -TimeoutSec 2;$ready=$true;break}catch{Start-Sleep -Milliseconds 500}
 }
 if(!$ready){throw 'The server or portal did not become ready. See Data and StartupHelper logs. Your data was kept.'}
 Write-Host 'Server ready. Startup remains manual; automatic crash recovery is running.'
}
function Select-Viewer([string]$kind){
 Initialize-Viewer $kind
 $exe=Join-Path $root $(if($kind -eq 'Host'){'Programs\Host\Y2Kable.exe'}else{'Programs\Client\Y2Kable.Client.exe'})
 $viewerData=Join-Path $root $(if($kind -eq 'Host'){'Data\Y2Kable'}else{'Data\Y2Kable Client'})
 $settings=Get-Content -LiteralPath (Join-Path $viewerData 'settings-path.json') -Raw|ConvertFrom-Json
 if(!(Test-Path -LiteralPath $settings -PathType Leaf)){return}
 $p=Start-Process -FilePath $settings -ArgumentList '--set-viewer',('"'+$exe+'"') -WindowStyle Hidden -Wait -PassThru
 if($p.ExitCode -ne 0){throw 'Settings could not connect to the selected viewer.'}
}
function Show-ParentMediaFolder {
 $admin=Join-Path $root 'Programs\Admin\Y2Kable.AdminTools.exe'
 if(!(Test-Path -LiteralPath $admin -PathType Leaf)){
  Write-Warning 'The optional media folder step is unavailable. Continue setup; you can choose it later in Admin Tools.'
  return
 }
 try {
  $process=Start-Process -FilePath $admin -ArgumentList '--media-library-folder',('"'+(Join-Path $root 'server-config.json')+'"') -Wait -PassThru
  if($process.ExitCode -ne 0){Write-Warning 'The optional folder was not saved. Setup can continue; choose it later in Admin Tools.'}
 }catch{Write-Warning 'The optional folder window could not open. Continue setup and choose the folder later in Admin Tools.'}
 $script:config=Get-Content -LiteralPath (Join-Path $root 'server-config.json') -Raw|ConvertFrom-Json
}
function Run-Action($choice){
 switch($choice){
  'Initialize'{Initialize-Beta}
  'Start'{Start-Beta}
  'Admin'{Start-Beta;Select-Viewer 'Host';Launch 'Programs\Admin\Y2Kable.AdminTools.exe'}
  'Watch'{Start-Beta;Select-Viewer 'Host';Launch 'Programs\Host\Y2Kable.exe'}
  'Client'{Select-Viewer 'Client';Launch 'Programs\Client\Y2Kable.Client.exe'}
  'Settings'{Initialize-Viewer 'Host';$settings=Get-Content -LiteralPath (Join-Path $root 'Data\Y2Kable\settings-path.json') -Raw|ConvertFrom-Json;Start-Process -FilePath $settings -WorkingDirectory (Split-Path $settings)}
  'Station'{& (Join-Path $root 'StationSetup.ps1') -Action Open}
  'Portal'{Start-Beta;Start-Process "http://127.0.0.1:$($options.PortalPort)"}
  'Stop'{if(Test-Path -LiteralPath (Join-Path $root 'server-config.json')){& (Join-Path $root 'Stop-Y2Kable.ps1');if($LASTEXITCODE -ne 0){throw 'Shutdown needs attention; see shutdown.log.'}}else{Write-Host 'No server has been set up in this folder.'}}
  'Media'{Initialize-Beta;Show-ParentMediaFolder}
 }
}
if($Action -ne 'Menu'){try{Run-Action $Action}catch{Write-Error $_;exit 1};exit 0}
do{
 Write-Host "`nY2KABLE PORTABLE BETA`n"
 Write-Host '1  Set up / open server Admin Tools (first PC)'
 Write-Host '2  Watch TV on this server PC'
 Write-Host '3  Connect this PC as a client (another PC)'
 Write-Host '4  Settings / remote / themes'
 Write-Host '5  Y2K Station - open / set up / connect existing'
 Write-Host '6  Server web portal'
 Write-Host '7  Stop this server'
 Write-Host '8  Media Library Folder (Recommended) - choose, change or clear'
 Write-Host '9  Read user manual'
 Write-Host 'M  Read user manual'
 Write-Host '0  Close this menu'
 $selection=Read-Host 'Choose'
 try{
  $map=@{'1'='Admin';'2'='Watch';'3'='Client';'4'='Settings';'5'='Station';'6'='Portal';'7'='Stop';'8'='Media'}
  if($map.ContainsKey($selection)){Run-Action $map[$selection]}
  elseif($selection -eq '9'){$manual = Join-Path $root 'Y2Kable User Manual.pdf'; if (!(Test-Path -LiteralPath $manual) -and (Split-Path -Leaf $root) -eq 'Installed package') { $manual = Join-Path (Split-Path -Parent $root) 'Y2Kable User Manual.pdf' }; Start-Process -FilePath $manual}
  elseif($selection -eq 'M'){$manual = Join-Path $root 'Y2Kable User Manual.pdf'; if (!(Test-Path -LiteralPath $manual) -and (Split-Path -Leaf $root) -eq 'Installed package') { $manual = Join-Path (Split-Path -Parent $root) 'Y2Kable User Manual.pdf' }; Start-Process -FilePath $manual}
 }catch{Write-Host $_.Exception.Message -ForegroundColor Yellow}
}while($selection -ne '0')
