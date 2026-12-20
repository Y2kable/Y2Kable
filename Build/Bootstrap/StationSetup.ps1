param([ValidateSet('Menu','Open','UseExisting','UseBundled')][string]$Action='Menu',[string]$Target)
$ErrorActionPreference='Stop'
$stationPackage=$PSScriptRoot
. (Join-Path $stationPackage 'Station.Update.ps1')
$fullPack=Test-Path -LiteralPath (Join-Path $stationPackage '.y2kable-beta')
function Get-SelectedStation {
 # Honor a Station selected earlier through Settings before choosing a default.
 $choices=@()
 if($fullPack){foreach($kind in @('Y2Kable','Y2Kable Client')){
  $path=Join-Path $stationPackage ('Data\'+$kind+'\aux-settings.json')
  if(Test-Path -LiteralPath $path){$value=Get-Content -LiteralPath $path -Raw|ConvertFrom-Json;if($value -is [string] -and $value){$choices+=Resolve-StationExe $value}}
 }}
 $choices=@($choices|Sort-Object -Unique)
 if($choices.Count -gt 1){throw 'Host and client use different Station copies. Choose which copy this package should use with option 2.'}
 if($choices.Count -eq 1){return $choices[0]}
 $saved=Join-Path $stationPackage 'station-location.json'
 if(Test-Path -LiteralPath $saved){
  $value=Get-Content -LiteralPath $saved -Raw|ConvertFrom-Json
  if($value.Mode -eq 'bundled'){return Resolve-StationExe (Join-Path $stationPackage 'Programs\Station\Y2Kstation.exe')}
  if($value.Mode -ne 'existing'){throw 'The saved Station location is unreadable. Choose your Station folder again.'}
  return Resolve-StationExe $value.Exe
 }
 return Resolve-StationExe (Join-Path $stationPackage 'Programs\Station\Y2Kstation.exe')
}
function Connect-Station([string]$Exe,[string]$Mode){
 $writes=@{(Join-Path $stationPackage 'station-location.json')=@{Mode=$Mode;Exe=$Exe}}
 if($fullPack){foreach($kind in @('Y2Kable','Y2Kable Client')){$writes[(Join-Path $stationPackage ('Data\'+$kind+'\aux-settings.json'))]=$Exe}}
 $originals=@{}
 foreach($path in $writes.Keys){$null=Assert-StationPath $path;$originals[$path]=if(Test-Path -LiteralPath $path){[IO.File]::ReadAllBytes($path)}else{$null}}
 try{foreach($path in $writes.Keys){Write-StationJson $path $writes[$path]}}
 catch{foreach($path in $originals.Keys){if($null -ne $originals[$path]){[IO.File]::WriteAllBytes($path,[byte[]]$originals[$path])}elseif(Test-Path -LiteralPath $path){[IO.File]::Delete($path)}};throw}
 Write-Host $(if($fullPack){'Station connected to both Y2Kable viewers. AUX uses this copy.'}else{'Station location saved. Use option 1 next time.'})
}
function Choose-Station {
 Add-Type -AssemblyName System.Windows.Forms
 $picker=New-Object Windows.Forms.OpenFileDialog
 $picker.Title='Select the Y2Kstation.exe you already use'
 $picker.Filter='Y2K Station|Y2Kstation.exe'
 try{if($picker.ShowDialog() -eq [Windows.Forms.DialogResult]::OK){return $picker.FileName};return $null}finally{$picker.Dispose()}
}
function Run-StationAction([string]$Choice){
 switch($Choice){
  'Open'{
   $exe=Get-SelectedStation
   $pending=Join-Path (Split-Path $exe) '.StationUpdates\pending.json'
   if(Test-Path -LiteralPath $pending){throw 'A previous update was interrupted. Choose option 2 and this Station folder to recover it before opening.'}
   $mode=if($exe -ieq (Join-Path $stationPackage 'Programs\Station\Y2Kstation.exe')){'bundled'}else{'existing'}
   Connect-Station $exe $mode
   Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -WindowStyle Hidden
  }
  'UseExisting'{
   $selected=$Target;if(!$selected){$selected=Choose-Station};if(!$selected){return}
   $exe=Update-StationApplication $stationPackage $selected
   $mode=if($exe -ieq (Join-Path $stationPackage 'Programs\Station\Y2Kstation.exe')){'bundled'}else{'existing'}
   Connect-Station $exe $mode
  }
  'UseBundled'{
   $exe=Resolve-StationExe (Join-Path $stationPackage 'Programs\Station\Y2Kstation.exe')
   Connect-Station $exe 'bundled'
   Write-Host 'Using the copy in this package. Any other Station setup was left in place.'
  }
 }
}
if($Action -ne 'Menu'){try{Run-StationAction $Action}catch{Write-Error $_;exit 1};exit 0}
do{
 Write-Host "`nY2K STATION`n"
 try{Write-Host ('Current: '+(Get-SelectedStation))}catch{Write-Host $_.Exception.Message -ForegroundColor Yellow}
 Write-Host '1  Open Station / first-time setup'
 Write-Host '2  I already have Station - keep my setup and update it'
 Write-Host '3  Use the Station copy in this package'
 Write-Host '4  Read user manual'
 Write-Host '5  Read user manual'
 Write-Host '0  Back / close menu'
 $choice=Read-Host 'Choose'
 try{
  switch($choice){
   '1'{Run-StationAction 'Open'}
   '2'{Run-StationAction 'UseExisting'}
   '3'{Run-StationAction 'UseBundled'}
   '4'{$manual = Join-Path $stationPackage 'Y2Kable User Manual.pdf'; if (!(Test-Path -LiteralPath $manual) -and (Split-Path -Leaf $stationPackage) -eq 'Installed package') { $manual = Join-Path (Split-Path -Parent $stationPackage) 'Y2Kable User Manual.pdf' }; Start-Process -FilePath $manual}
   '5'{$manual = Join-Path $stationPackage 'Y2Kable User Manual.pdf'; if (!(Test-Path -LiteralPath $manual) -and (Split-Path -Leaf $stationPackage) -eq 'Installed package') { $manual = Join-Path (Split-Path -Parent $stationPackage) 'Y2Kable User Manual.pdf' }; Start-Process -FilePath $manual}
  }
 }catch{Write-Host $_.Exception.Message -ForegroundColor Yellow}
}while($choice -ne '0')
