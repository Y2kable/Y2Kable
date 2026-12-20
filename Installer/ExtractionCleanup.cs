using System.Diagnostics;
using static Y2Kable.Installer.PackagePaths;
namespace Y2Kable.Installer;

public sealed record CleanupFile(string Path,string Sha256);
public sealed record CleanupPlan(string Root,int ParentId,long ParentStartedUtcTicks,string Report,CleanupFile[] Files);
public static class ExtractionCleanup
{
    public static bool Disposable(string source)
    {
        source=Full(source);NoLinks(source);
        if(source.StartsWith("\\\\"))return false;
        var drive=new DriveInfo(Path.GetPathRoot(source)!);
        if(drive.DriveType!=DriveType.Fixed||!Path.GetPathRoot(source)!.Equals(Path.GetPathRoot(Environment.SystemDirectory),StringComparison.OrdinalIgnoreCase))return false;
        // Only local download/temp extractions are automatically disposable. USB,
        // network shares and other reusable folders are retained, even if writable.
        return Inside(source,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads"))||Inside(source,Path.GetTempPath());
    }
    public static CleanupPlan Plan(string source,ReleasePackage package,string report)
    {
        if(!Disposable(source))throw new IOException("This source is reusable and will be kept.");
        var files=package.Files.Select(f=>new CleanupFile(Child(source,"Payload/"+f.Sha256.ToLowerInvariant()),f.Sha256.ToLowerInvariant())).DistinctBy(f=>f.Path,StringComparer.OrdinalIgnoreCase)
            .Append(new(Child(source,"release.json"),Hash(Child(source,"release.json"))))
            .Append(new(Child(source,LauncherName(package.Role)),package.LauncherHash)).ToArray();
        return new(Full(source),Environment.ProcessId,Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks,report,files);
    }
    public static void Schedule(CleanupPlan plan)
    {
        var helper=Path.Combine(Path.GetTempPath(),"Y2Kable-cleanup-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(helper);
        var data=Path.Combine(helper,"plan.json");Write(data,plan);
        var script=Path.Combine(helper,"cleanup.ps1");
        File.WriteAllText(script,"""
param([string]$PlanFile)
$ErrorActionPreference='Stop'
$plan=Get-Content -LiteralPath $PlanFile -Raw|ConvertFrom-Json
$root=[IO.Path]::GetFullPath($plan.Root).TrimEnd('\')
function NoLinks([string]$path){for($at=$path;$at;$at=[IO.Path]::GetDirectoryName($at)){if((Test-Path -LiteralPath $at) -and ([IO.File]::GetAttributes($at) -band [IO.FileAttributes]::ReparsePoint)){throw 'Linked cleanup path was preserved.'}}}
function Hash([string]$path){$s=[IO.File]::OpenRead($path);$h=[Security.Cryptography.SHA256]::Create();try{return [BitConverter]::ToString($h.ComputeHash($s)).Replace('-','').ToLowerInvariant()}finally{$s.Dispose();$h.Dispose()}}
while($true){$p=Get-Process -Id $plan.ParentId -ErrorAction SilentlyContinue;if(!$p -or $p.StartTime.ToUniversalTime().Ticks -ne $plan.ParentStartedUtcTicks){break};Start-Sleep -Milliseconds 250}
$removed=0;$kept=0;$dirs=New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
foreach($entry in $plan.Files){
 $path=[IO.Path]::GetFullPath($entry.Path)
 if(!$path.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetExtension($path) -ieq '.zip'){throw 'Unsafe cleanup path was preserved.'}
 NoLinks $path
 if(Test-Path -LiteralPath $path -PathType Leaf){
  if((Hash $path) -eq $entry.Sha256){Remove-Item -LiteralPath $path -Force;$removed++}else{$kept++}
 }
 $at=Split-Path $path
 while($at -and ($at -ieq $root -or $at.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase))){[void]$dirs.Add($at);$at=Split-Path $at}
}
foreach($dir in @($dirs | Sort-Object Length -Descending)){NoLinks $dir;if((Test-Path -LiteralPath $dir -PathType Container) -and @(Get-ChildItem -LiteralPath $dir -Force).Count -eq 0){[IO.Directory]::Delete($dir,$false)}}
@{RemovedFiles=$removed;ChangedFilesKept=$kept;DownloadedZipsDeleted=0;Completed=(Get-Date).ToString('o')}|ConvertTo-Json|Set-Content -LiteralPath $plan.Report
# These two helper files were created by this setup process and contain no user data.
Remove-Item -LiteralPath $PlanFile -Force
$self=$PSCommandPath;$parent=Split-Path $self;Remove-Item -LiteralPath $self -Force
if(@(Get-ChildItem -LiteralPath $parent -Force).Count -eq 0){[IO.Directory]::Delete($parent,$false)}
""");
        var start=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"WindowsPowerShell/v1.0/powershell.exe")){UseShellExecute=false,CreateNoWindow=true};
        foreach(var arg in new[]{"-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",script,"-PlanFile",data})start.ArgumentList.Add(arg);
        Process.Start(start)?.Dispose();
    }
}
