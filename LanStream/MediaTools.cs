using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.IO.Pipes;
using NAudio.Wave;
using NAudio.CoreAudioApi;

namespace Y2Kable.LanStream;

public static class MediaTools {
 public static string Executable=>Path.Combine(AppContext.BaseDirectory,"StreamTools","ffmpeg.exe");
 public static ProcessStartInfo Command(string executable,IEnumerable<string> args,bool input=false,bool output=false){if(!File.Exists(executable))throw new IOException("The AUX 3 streaming files are missing. Reinstall the complete package.");var p=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardInput=input,RedirectStandardOutput=output};foreach(var arg in args)p.ArgumentList.Add(arg);return p;}
 public static int FreeLoopbackPort(){using var u=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));return ((IPEndPoint)u.Client.LocalEndPoint!).Port;}
 public static void Stop(Process? p){if(p is null)return;try{if(!p.HasExited)p.Kill(true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){} }
}

// Bounded audio buffers keep a slow consumer from accumulating old sound.
// System loopback is explicit in the Sender UI. It does not redirect local audio.
sealed class LiveLoopbackCapture:WasapiCapture {
 readonly MMDevice device;
 public LiveLoopbackCapture():this(DefaultDevice()){}
 LiveLoopbackCapture(MMDevice device):base(device,false,20){this.device=device;}
 static MMDevice DefaultDevice(){using var devices=new MMDeviceEnumerator();return devices.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia);}
 protected override AudioClientStreamFlags GetAudioClientStreamFlags()=>base.GetAudioClientStreamFlags()|AudioClientStreamFlags.Loopback;
 public new void Dispose(){base.Dispose();device.Dispose();}
}
public sealed class SystemAudioCapture:IDisposable {
 readonly LiveLoopbackCapture capture=new();readonly LivePcmBuffer buffer;long lastData;readonly CancellationTokenSource stop=new();Task? pumping;
 public long SentBytes; public double MaxWriteMs; public long Writes; public double ElapsedSeconds;
 public WaveFormat Format=>capture.WaveFormat;
 public string SampleFormat=>Format.BitsPerSample switch{16=>"s16le",24=>"s24le",32 when Format.Encoding==WaveFormatEncoding.IeeeFloat||Format is WaveFormatExtensible extended&&extended.SubFormat==new Guid("00000003-0000-0010-8000-00aa00389b71")=>"f32le",32=>"s32le",_=>throw new IOException("The default audio device uses an unsupported format. Disable audio for this stream.")};
 public SystemAudioCapture(){buffer=new(capture.WaveFormat,60);capture.DataAvailable+=(_,e)=>{if(e.BytesRecorded==0)return;buffer.Add(e.Buffer.AsSpan(0,e.BytesRecorded));Interlocked.Exchange(ref lastData,Environment.TickCount64);};}
 public void Start(Stream destination){
  // A streaming WAV header preserves the device format and allows small demux packets.
  using(var header=new BinaryWriter(destination,System.Text.Encoding.ASCII,true)){
   header.Write("RIFF"u8);header.Write(uint.MaxValue);header.Write("WAVEfmt "u8);header.Write(16);
   header.Write((short)(SampleFormat=="f32le"?3:1));header.Write((short)Format.Channels);
   header.Write(Format.SampleRate);header.Write(Format.AverageBytesPerSecond);header.Write((short)Format.BlockAlign);header.Write((short)Format.BitsPerSample);
   header.Write("data"u8);header.Write(uint.MaxValue);header.Flush();
  }
  capture.StartRecording();pumping=Pump(destination);
 }
 async Task Pump(Stream destination){
  int chunk=Format.AverageBytesPerSecond/20/Format.BlockAlign*Format.BlockAlign;var bytes=new byte[chunk];
  var clock=Stopwatch.StartNew();long lastSilence=Environment.TickCount64;using var tick=new PeriodicTimer(TimeSpan.FromMilliseconds(5));
  try{while(await tick.WaitForNextTickAsync(stop.Token)){
   int length=buffer.Read(bytes,0,bytes.Length);long now=Environment.TickCount64;
   // WASAPI stops delivering packets when the endpoint is silent. Maintain the
   // audio track then, but never splice zeroes between ordinary capture callbacks.
   if(length==0){if(now-Interlocked.Read(ref lastData)<40||now-lastSilence<10)continue;Array.Clear(bytes);length=(int)Math.Min(bytes.Length,Math.Max(1,(now-lastSilence)*Format.SampleRate/1000)*Format.BlockAlign);lastSilence=now;}else lastSilence=now;
   var writeClock=Stopwatch.StartNew();await destination.WriteAsync(bytes.AsMemory(0,length),stop.Token);MaxWriteMs=Math.Max(MaxWriteMs,writeClock.Elapsed.TotalMilliseconds);SentBytes+=length;Writes++;ElapsedSeconds=clock.Elapsed.TotalSeconds;
  }}catch(Exception ex)when(ex is IOException or OperationCanceledException or ObjectDisposedException){}
 }
 public void Dispose(){stop.Cancel();try{capture.StopRecording();}catch(InvalidOperationException){}capture.Dispose();}
}

public sealed class AudioSink:IDisposable {
 readonly NamedPipeServerStream pipe;readonly WasapiOut output;readonly LivePcmBuffer buffer=new(WaveFormat.CreateIeeeFloatWaveFormat(48000,2),60);
 readonly CancellationTokenSource stop=new();public string Path {get;}
 public event Action<ReadOnlyMemory<byte>>? SamplesReceived;
 public long BytesReceived {get;private set;}public double PeakAmplitude {get;private set;}
 public AudioSink(){string name="Y2Kable-Aux3-Audio-"+Guid.NewGuid().ToString("N");Path="\\\\.\\pipe\\"+name;pipe=new(name,PipeDirection.In,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,8192,8192);output=new(AudioClientShareMode.Shared,20);try{output.Init(new LiveFloatPlayback(buffer));_ = Read();}catch{pipe.Dispose();output.Dispose();throw;}}
 public float Volume {set{var channels=output.AudioStreamVolume;channels.SetAllVolumes(Enumerable.Repeat(Math.Clamp(value,0,1),channels.ChannelCount).ToArray());}}
 async Task Read(){try{await pipe.WaitForConnectionAsync(stop.Token);var bytes=new byte[3840];output.Play();while(true){int read=await pipe.ReadAsync(bytes,stop.Token);if(read==0)break;BytesReceived+=read;SamplesReceived?.Invoke(bytes.AsMemory(0,read));for(int i=0;i+4<=read;i+=32){float sample=BitConverter.ToSingle(bytes,i);if(float.IsFinite(sample))PeakAmplitude=Math.Max(PeakAmplitude,Math.Abs(sample));}buffer.Add(bytes.AsSpan(0,read));}}catch(Exception ex)when(ex is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException){} }
 public void Dispose(){stop.Cancel();pipe.Dispose();output.Stop();output.Dispose();}
}

// Diagnostics must never leave a child process blocked on an unread stderr pipe.
public static class MediaLog {
 public static async Task Drain(Process process,string path,string? heading,Action<string>? lineReceived=null){
  StreamWriter? writer=null;
  try{Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);writer=new StreamWriter(new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.ReadWrite)){AutoFlush=true};}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
  async Task Write(string line){if(writer is null)return;try{if(writer.BaseStream.Length<2_000_000)await writer.WriteLineAsync(line);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){try{writer.Dispose();}catch(IOException){}writer=null;}}
  try{if(heading is not null)await Write(heading);while(await process.StandardError.ReadLineAsync() is {} line){lineReceived?.Invoke(line);await Write(line);}}
  catch(IOException){}
  finally{try{writer?.Dispose();}catch(IOException){}}
 }
}
