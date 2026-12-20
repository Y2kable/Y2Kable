using System;
using System.IO;
internal static class ReceiverRecoveryHandoff
{
    internal static void Transfer(string oldRoot,string newRoot,string backup)
    {
        var oldFile=Path.Combine(oldRoot,"receiver-recovery.txt");
        if(!File.Exists(oldFile))return;
        var state=File.ReadAllText(oldFile).Trim();
        if(state is not ("0" or "1"))throw new IOException("The previous receiver recovery record is invalid; it was preserved.");
        var newFile=Path.Combine(newRoot,"receiver-recovery.txt");
        if(File.Exists(newFile)&&File.ReadAllText(newFile).Trim()!=state)
            throw new IOException("The two receiver recovery records disagree; both were preserved.");
        Directory.CreateDirectory(Path.GetDirectoryName(backup));
        Directory.CreateDirectory(newRoot);
        File.WriteAllText(newFile,state);
        // The new receiver restores this exact journal before opening raw capture.
        // Keep the old journal in the backup, rather than treating it as completed.
        File.Move(oldFile,backup,true);
        if(File.Exists(oldFile)||!File.Exists(backup))throw new IOException("Receiver journal transfer did not finish.");
    }
}
