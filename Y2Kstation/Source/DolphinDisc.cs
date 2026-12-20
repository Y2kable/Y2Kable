using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Y2Kstation {
public static class DolphinDisc {
 // Read only the disc header. RVZ/WIA retain it uncompressed; CISO maps block zero.
 // Format references: Dolphin docs/WiaAndRvz.md and DiscIO/CISOBlob.h.
 static uint BigEndian(byte[] bytes,int offset){return ((uint)bytes[offset]<<24)|((uint)bytes[offset+1]<<16)|((uint)bytes[offset+2]<<8)|bytes[offset+3];}
 static byte[] Read(FileStream stream,long offset,int count){
  if(offset<0||offset>stream.Length-count)throw new EndOfStreamException();
  var bytes=new byte[count];stream.Position=offset;
  int total=0;while(total<count){int n=stream.Read(bytes,total,count-total);if(n==0)throw new EndOfStreamException();total+=n;}
  return bytes;
 }
 public static string GameId(string path){
  try {
   string extension=Path.GetExtension(path).ToLowerInvariant();
   if(extension!=".iso"&&extension!=".gcm"&&extension!=".ciso"&&extension!=".rvz"&&extension!=".wia")return "";
   using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
    byte[] header=Read(stream,0,32);
    if(extension==".rvz"||extension==".wia"){
     string signature=Encoding.ASCII.GetString(header,0,3);
     if(signature!=(extension==".rvz"?"RVZ":"WIA")||header[3]!=1||BigEndian(header,8)>0x01000000)return "";
     uint size=BigEndian(header,12);
     if(size<0x90||size>1024*1024||stream.Length<0x48L+size)return "";
     // The four 32-bit disc settings precede the 128-byte original disc header.
     header=Read(stream,0x58,32);
    }else if(extension==".ciso"){
     if(Encoding.ASCII.GetString(header,0,4)!="CISO"||BitConverter.ToUInt32(header,4)<32||header[8]!=1)return "";
     header=Read(stream,0x8000,32);
    }
    if(BigEndian(header,24)!=0x5D1C9EA3&&BigEndian(header,28)!=0xC2339F3D)return "";
    string id=Encoding.ASCII.GetString(header,0,6);
    return Regex.IsMatch(id,"^[A-Z0-9]{6}$")?id:"";
   }
  }catch {return "";}
 }
}
}
