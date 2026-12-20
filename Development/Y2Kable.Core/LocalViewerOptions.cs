using System.Text;using System.Runtime.InteropServices;using System.Text.Json;
namespace Y2Kable.Core;
public sealed record OpticalDrive(string Path,string Identity){public override string ToString()=>Path;}
public sealed record LocalViewerOptions(string? OpticalPath=null,string? OpticalIdentity=null)
{
 public static OpticalDrive[] Drives()=>DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.CDRom).Select(d=>new OpticalDrive(d.Name,IdentityFor(d.Name))).ToArray();
 public static string IdentityFor(string path){var name=path.TrimEnd('\\');var b=new StringBuilder(1024);var dos=QueryDosDevice(name,b,b.Capacity)>0?b.ToString():"";try{using var handle=CreateFile(@"\\.\"+name,0,3,0,3,0,0);if(!handle.IsInvalid){var bytes=new byte[4096];if(DeviceIoControl(handle,0x2D1400,new byte[12],12,bytes,bytes.Length,out var returned,0)&&returned>=36){string Part(int at){var offset=BitConverter.ToInt32(bytes,at);if(offset<=0||offset>=returned)return "";var end=Array.IndexOf(bytes,(byte)0,offset);return Encoding.ASCII.GetString(bytes,offset,(end<0?returned:end)-offset).Trim();}var serial=Part(24);var hardware=Part(12)+"|"+Part(16)+"|"+Part(20);if(serial.Length>0)return hardware+"|serial:"+serial;return hardware+"|device:"+dos;}}}catch{}return dos;}
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string path,uint access,uint share,nint security,uint creation,uint flags,nint template);
 [DllImport("kernel32.dll",SetLastError=true)]static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle handle,uint control,byte[] input,int inputSize,byte[] output,int outputSize,out int returned,nint overlapped);
 public OpticalDrive? Resolve(){var drives=Drives();if(OpticalPath is not null)return drives.SingleOrDefault(d=>d.Path.Equals(OpticalPath,StringComparison.OrdinalIgnoreCase)&&d.Identity==OpticalIdentity);return drives.Length==1?drives[0]:drives.FirstOrDefault(d=>{try{return new DriveInfo(d.Path).IsReady;}catch{return false;}});}
 public static LocalViewerOptions Load(string path)=>File.Exists(path)?JsonSerializer.Deserialize<LocalViewerOptions>(File.ReadAllText(path))??new():new();
 public void Save(string path){Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path+".tmp",JsonSerializer.Serialize(this));File.Move(path+".tmp",path,true);}
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern uint QueryDosDevice(string name,StringBuilder target,int size);
}
