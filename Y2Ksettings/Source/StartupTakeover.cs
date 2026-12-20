using System;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

internal static class StartupTakeover
{
    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Approval = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    static string Backup => Path.Combine(AppPaths.Root,"startup-takeover.json");
    sealed record Snapshot(string SettingsCommand,string RemoteCommand,string RemoteRoot,string RemoteStartup,string ShortcutBackup,string ReceiverBackup=null);
    public static void Adopt(string remoteRoot)
    {
        if(System.Diagnostics.Process.GetProcessesByName("Y2Kable.IRMapper").Length!=0)
            throw new IOException("Exit the previous Remote before transferring receiver ownership.");
        Directory.CreateDirectory(AppPaths.Root);
        using var run=Registry.CurrentUser.CreateSubKey(Run);
        var oldSettings=run.GetValue("Y2Ksettings") as string;
        var oldRemote=run.GetValue("Y2Kable Remote") as string;
        string legacy=Path.Combine(remoteRoot,"startup.json");
        var oldOptions=File.Exists(legacy)?File.ReadAllText(legacy):null;
        var receiverBackup=File.Exists(Path.Combine(remoteRoot,"receiver-recovery.txt"))?Path.Combine(AppPaths.Root,"MigrationBackups","Receiver-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"),"receiver-recovery.txt"):null;
        var snapshot=new Snapshot(oldSettings,oldRemote,remoteRoot,oldOptions,null,receiverBackup);
        File.WriteAllText(Backup,JsonSerializer.Serialize(snapshot));
        if(receiverBackup is not null)ReceiverRecoveryHandoff.Transfer(remoteRoot,AppPaths.RemoteRoot,receiverBackup);
        bool hasOwn=File.Exists(Path.Combine(AppPaths.RemoteRoot,"startup.json"));
        bool enabled=hasOwn?new StartupSettings().Load().StartWithWindows:
            oldOptions is not null&&JsonSerializer.Deserialize<StartupOptions>(oldOptions).StartWithWindows;
        using var approval=Registry.CurrentUser.OpenSubKey(Approval);
        var previous=approval?.GetValue(hasOwn?"Y2Ksettings":"Y2Kable Remote") as byte[];
        if(previous is {Length:>0} && previous[0] is 3 or 7)enabled=false;
        new StartupSettings().Save(new(enabled));
        StartupRegistration.Apply(enabled,Environment.ProcessPath);
        if(oldRemote?.Contains("Y2Kable.IRMapper.exe",StringComparison.OrdinalIgnoreCase)==true)
            run.DeleteValue("Y2Kable Remote",false);
        // Prevent a later manual launch of the retained old app from restoring its startup entry.
        if(oldOptions is not null)new StartupSettings(remoteRoot).Save(new(false));
        var shortcut=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup),"Y2Kable Remote.lnk");
        if(File.Exists(shortcut))
        {
            var type=Type.GetTypeFromProgID("WScript.Shell");
            if(type is not null)
            {
                dynamic shell=Activator.CreateInstance(type);
                dynamic link=shell.CreateShortcut(shortcut);
                if(Path.GetFileName((string)link.TargetPath).Equals("Y2Kable.IRMapper.exe",StringComparison.OrdinalIgnoreCase))
                {
                    string copy=Path.Combine(AppPaths.Root,"old-remote-startup.lnk");
                    File.Copy(shortcut,copy,true);
                    File.WriteAllText(Backup,JsonSerializer.Serialize(snapshot with{ShortcutBackup=copy}));
                    File.Delete(shortcut);
                }
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(link);
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
            }
        }
    }
    public static void Restore()
    {
        if(!File.Exists(Backup))return;
        var saved=JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(Backup));
        using var run=Registry.CurrentUser.CreateSubKey(Run);
        void Set(string name,string value){if(value is null)run.DeleteValue(name,false);else run.SetValue(name,value);}
        Set("Y2Ksettings",saved.SettingsCommand);Set("Y2Kable Remote",saved.RemoteCommand);
        if(saved.RemoteStartup is not null)File.WriteAllText(Path.Combine(saved.RemoteRoot,"startup.json"),saved.RemoteStartup);
        if(saved.ReceiverBackup is not null&&File.Exists(saved.ReceiverBackup))File.Copy(saved.ReceiverBackup,Path.Combine(saved.RemoteRoot,"receiver-recovery.txt"),true);
        if(saved.ShortcutBackup is not null && File.Exists(saved.ShortcutBackup))
            File.Copy(saved.ShortcutBackup,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup),"Y2Kable Remote.lnk"),true);
    }
}
