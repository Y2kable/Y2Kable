namespace Y2Kable.Server;

public static class ClientStateDirectory
{
    // AppData can be virtualized when launched by a packaged desktop app. The
    // installation's config directory must identify the same storage for every launcher.
    public static string Resolve(string configuration,string? configured,string familyPath)
    {
        if(!string.IsNullOrWhiteSpace(configured))
        {
            if(!Path.IsPathFullyQualified(configured))throw new InvalidDataException("ClientStatePath must be an absolute path.");
            return Path.GetFullPath(configured);
        }
        var destination=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configuration))!,"ClientConnections");
        if(Directory.Exists(destination))return destination;
        var legacy=Path.Combine(Path.GetDirectoryName(familyPath)!,"ClientConnections");
        if(!Directory.Exists(legacy))return destination;
        if(File.Exists(Path.Combine(legacy,"clients.json"))&&!File.Exists(Path.Combine(legacy,"server-identity.pfx")))
            throw new InvalidDataException("The legacy client certificate is missing. Restore it before moving paired clients.");
        var staging=destination+"."+Guid.NewGuid().ToString("N")+".migrating";
        ClientIdentity.ProtectFolder(staging);
        foreach(var name in new[]{"server-identity.pfx","clients.json","clients.json.bak"})
            if(File.Exists(Path.Combine(legacy,name)))File.Copy(Path.Combine(legacy,name),Path.Combine(staging,name));
        // Publish the certificate and registry together; never overwrite a competing migration.
        Directory.Move(staging,destination);
        return destination;
    }
}
