using System;
using System.IO;
using System.Net;
using System.Text.Json;
public sealed record SavedConnectionPreferences(string? ServerId = null, string? Address = null, bool? DirectPlay = null)
{
    public static string FilePath(string root) => Path.Combine(root, "connection-preferences.json");
    public static SavedConnectionPreferences Load(string root) => File.Exists(FilePath(root)) ? JsonSerializer.Deserialize<SavedConnectionPreferences>(File.ReadAllText(FilePath(root))) ?? new() : new();
    public static SavedConnectionPreferences ReadFor(string root, string serverId)
    {
        try { var p = Load(root); if(p.Address != null && (p.ServerId == null || !IPAddress.TryParse(p.Address,out _)))return new(); return p.ServerId == null || p.ServerId == serverId ? p : new(); }
        catch (Exception ex) when (ex is IOException or JsonException) { return new(); }
    }
    public void Save(string root)
    {
        if (Address != null && (!IPAddress.TryParse(Address, out _) || ServerId == null)) throw new ArgumentException("Enter the saved server's IP address, or leave it blank for automatic connection.");
        Directory.CreateDirectory(root); var file=FilePath(root); var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllText(temp,JsonSerializer.Serialize(this)); File.Move(temp,file,true); }
        finally { if(File.Exists(temp))File.Delete(temp); }
    }
}
