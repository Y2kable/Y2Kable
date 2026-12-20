param(
    [ValidateSet('Repair','Setup','Start')][string]$Mode='Repair',
    [switch]$Headless,
    [string]$Root=(Split-Path $PSScriptRoot),
    [string]$ResultPath,
    [string]$CandidatePath,
    [switch]$ManualStartup,
    [switch]$NewServer,
    [string]$PreviewPath,
    [string]$SmokeTestResult
)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'Startup.Core.ps1')
if($Headless){
    $gate=[Threading.Mutex]::new($false,'Local\Y2Kable-Startup')
    $entered=$false
    try {
        try{$entered=$gate.WaitOne(0)}catch [Threading.AbandonedMutexException]{$entered=$true}
        if(-not $entered){throw 'Another startup, repair or shutdown is already working. Let it finish, then try again if needed.'}
        if($Mode -eq 'Start'){
            $config=Get-StartupConfiguration $Root ''
            Start-StartupProcesses $config
            $result=[pscustomobject]@{Success=$true;Message='Missing server processes launched. No startup health checks were run.'}
        } else {
            $progress={param($message)
                if($ResultPath){Write-StartupJson ($ResultPath+'.progress') @{Message=$message;Time=[DateTime]::Now.ToString('s')}}
            }
            $enableAuto=-not $ManualStartup
            $preferences=Join-Path $PSScriptRoot 'preferences.json'
            if(-not $CandidatePath -and -not $ManualStartup -and (Test-Path -LiteralPath $preferences)){
                $enableAuto=[bool](Get-Content -LiteralPath $preferences -Raw|ConvertFrom-Json).AutoStart
            }
            $result=Invoke-StartupRepair $Root $CandidatePath $enableAuto $progress ([bool]$NewServer)
            if($result.Success -and $CandidatePath){Write-StartupJson $preferences @{AutoStart=$enableAuto}}
        }
    } catch {$result=[pscustomobject]@{Success=$false;Message=$_.Exception.Message;Details=$_.ToString()+[Environment]::NewLine+$_.ScriptStackTrace}}
    finally{if($entered){$gate.ReleaseMutex()};$gate.Dispose()}
    if(-not $ResultPath){$ResultPath=Join-Path $Root 'StartupHelper\last-startup.json'}
    Write-StartupJson $ResultPath $result
    if(-not $result.Success){exit 1}
    exit 0
}

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
$script:form=New-Object Windows.Forms.Form
$form.Text=if($Mode -eq 'Setup'){'Y2Kable Startup Setup'}else{'Fix Y2Kable'}
$form.ClientSize=New-Object Drawing.Size(650,475)
$form.StartPosition='CenterScreen'
$form.FormBorderStyle='FixedDialog'
$form.MaximizeBox=$false
$form.BackColor=[Drawing.Color]::FromArgb(35,40,45)
$form.ForeColor=[Drawing.Color]::White
$form.Font=New-Object Drawing.Font('Segoe UI',10)
$icon=Join-Path $PSScriptRoot 'emergency.ico'
if(Test-Path -LiteralPath $icon){$form.Icon=New-Object Drawing.Icon($icon)}
function Add-Label($Text,$X,$Y,$Width,$Height,$Size=10){
    $label=New-Object Windows.Forms.Label
    $label.Text=$Text;$label.Location=New-Object Drawing.Point($X,$Y);$label.Size=New-Object Drawing.Size($Width,$Height)
    $label.Font=New-Object Drawing.Font('Segoe UI',$Size)
    $form.Controls.Add($label);return $label
}
function Add-Button($Text,$X,$Y,$Width,$Action){
    $button=New-Object Windows.Forms.Button
    $button.Text=$Text;$button.Location=New-Object Drawing.Point($X,$Y);$button.Size=New-Object Drawing.Size($Width,40)
    $button.FlatStyle='Flat';$button.BackColor=[Drawing.Color]::FromArgb(61,69,77)
    $button.Add_Click($Action);$form.Controls.Add($button);return $button
}
$heading=Add-Label $(if($Mode -eq 'Setup'){'Set up your Y2Kable server'}else{'FIX Y2KABLE'}) 25 20 600 45 23
$script:status=Add-Label '' 25 79 600 95 12
$script:worker=$null;$script:lastResult=$null;$script:runPath=$null
$script:fields=@{}
$script:setupControls=@()
$script:auto=$null
if($Mode -eq 'Setup'){
    $form.ClientSize=New-Object Drawing.Size(650,675)
    $status.Text='Choose the existing Tunarr program and saved database. Setup will connect them, start your server, and arrange automatic startup.'
    $configPath=Join-Path $Root 'server-config.json'
    $script:setupConfig=if(Test-Path -LiteralPath $configPath){try{Get-Content -LiteralPath $configPath -Raw|ConvertFrom-Json}catch{$null}}else{$null}
    if(-not $setupConfig){
        $script:setupConfig=[pscustomobject]@{SchemaVersion=1;TunarrBaseUrl='http://127.0.0.1:8000';HouseholdServerUrl='http://127.0.0.1:9898';MediaRoot=(Join-Path $Root 'Media');LibraryRoot=(Join-Path $Root 'Y2Kable Library');TunarrRoot=(Join-Path $Root 'Tunarr');TunarrExecutable=(Join-Path $Root 'Tunarr\tunarr-v1.3.13-win-x64.exe');ReserveHelper=(Join-Path $Root 'Tunarr\y2kable-channel-reserve.ps1');ClientExecutable=(Join-Path $Root 'Development\Y2Kable\bin\Release\net10.0-windows\Y2Kable.exe');HouseholdServerExecutable=(Join-Path $Root 'Development\Y2Kable.Server\bin\Release\net10.0-windows\Y2Kable TV Service.exe')}
    }
    # Rebase installation-owned paths when a complete Cable folder was moved.
    $oldRoot=Split-Path $setupConfig.LibraryRoot
    if($oldRoot -and $oldRoot -ine $Root){
        foreach($key in @('TunarrExecutable','TunarrRoot','HouseholdServerExecutable','ClientExecutable','LibraryRoot','ReserveHelper')){
            if($setupConfig.$key.StartsWith($oldRoot.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)){
                $setupConfig.$key=Join-Path $Root $setupConfig.$key.Substring($oldRoot.TrimEnd('\').Length+1)
            }
        }
    }
    $specs=@(@('TunarrExecutable','Tunarr program','file'),@('TunarrRoot','Saved Tunarr data folder (contains db.db)','folder'),@('HouseholdServerExecutable','Y2Kable background server program','file'),@('MediaRoot','Your media folder','folder'))
    $y=180
    foreach($spec in $specs){
        $null=Add-Label $spec[1] 25 $y 595 23
        $input=New-Object Windows.Forms.TextBox;$input.Location=New-Object Drawing.Point(25,($y+26));$input.Size=New-Object Drawing.Size(490,28);$input.Text=$setupConfig.($spec[0]);$form.Controls.Add($input)
        $fields[$spec[0]]=$input;$script:setupControls+= $input
        $browse=Add-Button 'Browse…' 525 ($y+21) 95 {
            param($sender,$eventArgs)
            $info=$sender.Tag
            if($info.Kind -eq 'file'){$dialog=New-Object Windows.Forms.OpenFileDialog;$dialog.Filter='Programs (*.exe)|*.exe';if($dialog.ShowDialog($form) -eq 'OK'){$info.Input.Text=$dialog.FileName}}
            else{$dialog=New-Object Windows.Forms.FolderBrowserDialog;$dialog.SelectedPath=$info.Input.Text;if($dialog.ShowDialog($form) -eq 'OK'){$info.Input.Text=$dialog.SelectedPath}}
            $dialog.Dispose()
        }
        $browse.Tag=@{Kind=$spec[2];Input=$input};$script:setupControls+=$browse;$y+=70
    }
    $script:auto=New-Object Windows.Forms.CheckBox
    $auto.Text='Start the server automatically when I sign in to Windows';$auto.Checked=$true;$auto.Location=New-Object Drawing.Point(25,475);$auto.Size=New-Object Drawing.Size(590,28);$form.Controls.Add($auto)
    $preferences=Join-Path $PSScriptRoot 'preferences.json'
    if(Test-Path -LiteralPath $preferences){try{$auto.Checked=[bool](Get-Content -LiteralPath $preferences -Raw|ConvertFrom-Json).AutoStart}catch{}}
    $script:setupControls+=$auto
    $script:newDatabase=New-Object Windows.Forms.CheckBox
    $newDatabase.Text='New installation only: create an empty Tunarr database';$newDatabase.Location=New-Object Drawing.Point(25,505);$newDatabase.Size=New-Object Drawing.Size(590,28);$newDatabase.Checked=$false
    $form.Controls.Add($newDatabase);$script:setupControls+=$newDatabase
}
$buttonY=if($Mode -eq 'Setup'){585}else{380}
$script:primary=Add-Button $(if($Mode -eq 'Setup'){'Set up and start'}else{'Fix again'}) 25 $buttonY 175 {Start-HelperWork}
$primary.BackColor=[Drawing.Color]::FromArgb(190,34,44)
$script:open=Add-Button 'Open Y2Kable' 210 $buttonY 155 {
    try{$config=Get-StartupConfiguration $Root '';Start-Process -FilePath $config.ClientExecutable -WorkingDirectory (Split-Path $config.ClientExecutable) -WindowStyle Normal}catch{$status.Text=$_.Exception.Message}
}
$open.Enabled=$false
$setup=Add-Button 'Startup Setup' 375 $buttonY 130 {
    Start-Process powershell.exe -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-WindowStyle','Hidden','-File',('"'+(Join-Path $PSScriptRoot 'Y2Kable-Startup.ps1')+'"'),'-Mode','Setup' -WindowStyle Hidden
}
if($Mode -eq 'Setup'){$setup.Visible=$false}
$details=Add-Button 'Details' 515 $buttonY 105 {
    if($lastResult){[Windows.Forms.MessageBox]::Show(($lastResult.Message+"`r`n`r`n"+$lastResult.Details+"`r`n`r`nResult: "+$runPath),'Y2Kable startup details')|Out-Null}
    else{[Windows.Forms.MessageBox]::Show('The helper is checking your installation. Any repair result will appear here.','Y2Kable startup details')|Out-Null}
}
$script:bar=New-Object Windows.Forms.ProgressBar
$bar.Location=New-Object Drawing.Point(25,($buttonY-40));$bar.Size=New-Object Drawing.Size(595,18);$bar.Style='Marquee';$bar.Visible=$false;$form.Controls.Add($bar)
$null=Add-Label 'Your media and saved library are preserved.' 25 ($buttonY+52) 610 25 9
$script:timer=New-Object Windows.Forms.Timer;$timer.Interval=300
function Start-HelperWork {
    if($worker -and -not $worker.HasExited){return}
    $candidate=''
    if($Mode -eq 'Setup'){
        foreach($key in $fields.Keys){$setupConfig.$key=$fields[$key].Text.Trim()}
        $candidate=Join-Path $Root ('StartupHelper\Runs\candidate-'+[Guid]::NewGuid().ToString('N')+'.json')
        Write-StartupJson $candidate $setupConfig
    }
    $script:runPath=Join-Path $Root ('StartupHelper\Runs\'+[Guid]::NewGuid().ToString('N')+'.json')
    $args=@('-NoProfile','-ExecutionPolicy','Bypass','-WindowStyle','Hidden','-File',('"'+(Join-Path $PSScriptRoot 'Y2Kable-Startup.ps1')+'"'),'-Mode','Repair','-Headless','-ResultPath',('"'+$runPath+'"'))
    if($candidate){$args+=@('-CandidatePath',('"'+$candidate+'"'))}
    if($auto -and -not $auto.Checked){$args+='-ManualStartup'}
    if($Mode -eq 'Setup' -and $newDatabase.Checked){$args+='-NewServer'}
    try{
        $script:worker=Start-Process powershell.exe -ArgumentList $args -WindowStyle Hidden -PassThru
        $primary.Enabled=$open.Enabled=$false;foreach($control in $setupControls){$control.Enabled=$false}
        $status.Text='Getting your server ready…';$bar.Visible=$true;$timer.Start()
    }catch{$status.Text='The repair could not start: '+$_.Exception.Message}
}
$timer.Add_Tick({
    if(Test-Path -LiteralPath ($runPath+'.progress')){try{$progress=Get-Content -LiteralPath ($runPath+'.progress') -Raw|ConvertFrom-Json;$status.Text=$progress.Message}catch{}}
    if($worker.HasExited){
        $timer.Stop();$bar.Visible=$false;$primary.Enabled=$true;foreach($control in $setupControls){$control.Enabled=$true}
        try{$script:lastResult=Get-Content -LiteralPath $runPath -Raw|ConvertFrom-Json;$status.Text=$lastResult.Message;$open.Enabled=[bool]$lastResult.Success}
        catch{$status.Text='The helper stopped without a result. Use Fix again, or open Startup Setup to check the installation.'}
        $worker.Dispose();$script:worker=$null
        if($SmokeTestResult){Write-StartupJson $SmokeTestResult @{Success=[bool]$lastResult.Success;Message=$status.Text;OpenButtonEnabled=$open.Enabled};$form.Close()}
    }
})
if($PreviewPath){
    if($Mode -eq 'Repair'){$status.Text='Getting your server ready…'}
    $form.StartPosition='Manual';$form.Location=New-Object Drawing.Point(-32000,-32000)
    $form.Show();[Windows.Forms.Application]::DoEvents();$form.PerformLayout()
    $bitmap=New-Object Drawing.Bitmap($form.Width,$form.Height)
    $form.DrawToBitmap($bitmap,(New-Object Drawing.Rectangle(0,0,$form.Width,$form.Height)))
    $bitmap.Save($PreviewPath,[Drawing.Imaging.ImageFormat]::Png);$bitmap.Dispose();$form.Dispose();exit 0
}
if($Mode -eq 'Repair'){$form.Add_Shown({Start-HelperWork})}
$form.Add_FormClosed({$timer.Stop();$timer.Dispose()})
[void]$form.ShowDialog()
$form.Dispose()
