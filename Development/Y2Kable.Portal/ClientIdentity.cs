using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
namespace Y2Kable.Server;

public sealed class ClientIdentity : IDisposable
{
    public X509Certificate2 Certificate {get;}
    public string Fingerprint => Convert.ToHexString(SHA256.HashData(Certificate.RawData));
    public ClientIdentity(string folder)
    {
        ProtectFolder(folder);
        var path=Path.Combine(folder,"server-identity.pfx");
        if(!File.Exists(path))
        {
            if(File.Exists(Path.Combine(folder,"clients.json")))
                throw new InvalidDataException("The saved client certificate is missing. Restore it; paired clients were preserved.");
            using var key=RSA.Create(3072);
            var request=new CertificateRequest("CN=Y2Kable household server",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature|X509KeyUsageFlags.KeyEncipherment,true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection {new Oid("1.3.6.1.5.5.7.3.1")},true));
            var names=new SubjectAlternativeNameBuilder();names.AddDnsName(Environment.MachineName);names.AddDnsName("localhost");names.AddIpAddress(System.Net.IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            using var certificate=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddYears(10));
            var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {File.WriteAllBytes(temp,certificate.Export(X509ContentType.Pfx));File.Move(temp,path);}
            finally {if(File.Exists(temp))File.Delete(temp);}
        }
        // Windows Schannel needs a user key container. Default cleanup removes the
        // imported container on disposal; the protected PFX remains the stable identity.
        Certificate=X509CertificateLoader.LoadPkcs12FromFile(path,null,X509KeyStorageFlags.UserKeySet);
        if(!Certificate.HasPrivateKey||Certificate.NotAfter.ToUniversalTime()<=DateTime.UtcNow)
            throw new InvalidDataException("The client-connection certificate needs repair. Existing paired identities were preserved.");
    }
    internal static void ProtectFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        if(OperatingSystem.IsWindows())
        {
            var acl=new DirectorySecurity();acl.SetAccessRuleProtection(true,false);
            foreach(var sid in new[]{WindowsIdentity.GetCurrent().User!,new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null)})
                acl.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            new DirectoryInfo(folder).SetAccessControl(acl);
        }
    }
    public void Dispose()=>Certificate.Dispose();
}
