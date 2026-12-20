using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
namespace Y2Kstation {
public static class GameRelocation {
 // Full content hashes for small files; length plus beginning/middle/end samples
 // for large disc images. Never match by title alone or while the old file exists.
 public static string Stamp(string file){try{
  using(var stream=File.OpenRead(file))using(var sha=SHA256.Create()){
   if(stream.Length<=16*1024*1024)return stream.Length+":"+Convert.ToBase64String(sha.ComputeHash(stream));
   using(var sample=new MemoryStream()){byte[] buffer=new byte[65536];foreach(long offset in new[]{0L,stream.Length/2,stream.Length-buffer.Length}){stream.Position=offset;int n=stream.Read(buffer,0,buffer.Length);sample.Write(buffer,0,n);}sample.Position=0;return "sample:"+stream.Length+":"+Convert.ToBase64String(sha.ComputeHash(sample));}
  }
 }catch{return "";}}
}
}
