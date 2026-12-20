using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
namespace Y2Kable.Uninstall;
internal static class ClientIdentity
{
    // Historical builds absent from the hash catalog may still identify their
    // own viewer assembly. This only authorizes the EXE/DLL pair; unknown helper
    // files never become owned merely because they sit beside that pair.
    internal static bool IsViewer(string exe){
        try{
            var dll=Path.ChangeExtension(exe,".dll");using var stream=File.OpenRead(dll);using var pe=new PEReader(stream);
            if(!pe.HasMetadata)return false;var metadata=pe.GetMetadataReader();if(!metadata.IsAssembly)return false;
            if(metadata.GetString(metadata.GetAssemblyDefinition().Name)!="Y2Kable.Client")return false;
            if(!metadata.TypeDefinitions.Any(h=>{var t=metadata.GetTypeDefinition(h);return metadata.GetString(t.Namespace)=="Y2Kable"&&metadata.GetString(t.Name)=="MainWindow";}))return false;
            if(!metadata.AssemblyReferences.Any(h=>metadata.GetString(metadata.GetAssemblyReference(h).Name)=="PresentationFramework"))return false;
            var end=pe.PEHeaders.SectionHeaders.Max(s=>(long)s.PointerToRawData+s.SizeOfRawData);var certificate=pe.PEHeaders.PEHeader!.CertificateTableDirectory;
            end=Math.Max(end,(long)certificate.RelativeVirtualAddress+certificate.Size);if(stream.Length!=end)return false;
            using var nativeStream=File.OpenRead(exe);using var native=new PEReader(nativeStream);
            return !native.HasMetadata&&native.PEHeaders.PEHeader is not null&&File.ReadAllBytes(exe).AsSpan().IndexOf(Encoding.UTF8.GetBytes("Y2Kable.Client.dll"))>=0;
        }catch(Exception ex) when(ex is IOException or BadImageFormatException or UnauthorizedAccessException or InvalidOperationException){return false;}
    }
}
