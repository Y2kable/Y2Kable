using System.Buffers;
using System.Diagnostics;

namespace Y2Kable.LanStream;

public sealed class VideoFrame(byte[] bytes,int width,int height):IDisposable {
 public byte[] Bytes {get;}=bytes;public int Width {get;}=width;public int Height {get;}=height;
 public void Dispose()=>ArrayPool<byte>.Shared.Return(Bytes);
}
// AUX 3 alone uses this path. TV/On Demand/disc players remain untouched.
// At most one frame is retained by the presentation layer; no accumulating queue.
public sealed class StreamDecoder:IDisposable {
 readonly CancellationTokenSource stop=new();Process? process;AudioSink? audio;readonly string executable;readonly int port;readonly StreamProfile profile;readonly string logPath;
 public event Action<ReadOnlyMemory<byte>>? AudioSamples;
 public event Action<VideoFrame>? Frame;public event Action<string>? Status;
 public long Frames {get;private set;}public string Decoder {get;private set;}="Starting";
 public long AudioBytes=>audio?.BytesReceived??0;public double AudioPeak=>audio?.PeakAmplitude??0;
 public Task Completion {get;private set;}=Task.CompletedTask;
 float volume=1;
 public StreamDecoder(string executable,int port,StreamProfile profile,string logPath){this.executable=executable;this.port=port;this.profile=profile;this.logPath=logPath;profile.Validate();}
 public float Volume {set{volume=Math.Clamp(value,0,1);if(audio is not null)audio.Volume=volume;}}
 public void Start()=>Completion=Task.Run(Run);
 async Task Run(){foreach(bool hardware in new[]{true,false}){if(stop.IsCancellationRequested)return;Task? logging=null;try{
   var args=new List<string>{"-hide_banner","-nostdin","-y","-loglevel","verbose","-fflags","nobuffer","-flags","low_delay","-probesize","32768","-analyzeduration","0","-threads","1"};
   if(hardware)args.AddRange(["-hwaccel","d3d11va"]);
   args.AddRange(["-f","mpegts","-i",$"udp://127.0.0.1:{port}?fifo_size=1024&buffer_size=262144&overrun_nonfatal=1&timeout=4000000","-map","0:v:0","-an","-vf",$"scale={profile.Width}:{profile.Height}:flags=fast_bilinear","-enc_time_base","1:90000","-fps_mode","passthrough","-pix_fmt","bgra","-threads","1","-f","rawvideo","pipe:1"]);
   if(profile.Audio){audio=new AudioSink{Volume=volume};audio.SamplesReceived+=samples=>AudioSamples?.Invoke(samples);args.AddRange(["-map","0:a:0","-vn","-ac","2","-ar","48000","-c:a","pcm_f32le","-flush_packets","1","-f","f32le",audio.Path]);}
   process=Process.Start(MediaTools.Command(executable,args,output:true))!;Decoder=hardware?"D3D11 hardware decoding requested":"Software decoder fallback";
   logging=Log(process);
   while(!stop.IsCancellationRequested){byte[] buffer=ArrayPool<byte>.Shared.Rent(profile.Width*profile.Height*4);try{await process.StandardOutput.BaseStream.ReadExactlyAsync(buffer.AsMemory(0,profile.Width*profile.Height*4),stop.Token);}catch{ArrayPool<byte>.Shared.Return(buffer);throw;}Frames++;var frame=new VideoFrame(buffer,profile.Width,profile.Height);if(Frame is {} handler)handler(frame);else frame.Dispose();}
   await logging;
  }catch(Exception ex)when(ex is IOException or OperationCanceledException or InvalidOperationException or System.Runtime.InteropServices.COMException or System.ComponentModel.Win32Exception){
   if(stop.IsCancellationRequested)return;Status?.Invoke(hardware?"Retrying with software decoding…":"Stream disconnected. Waiting for the sender.");
  }finally{MediaTools.Stop(process);if(logging is not null)try{await logging;}catch(IOException){}process?.Dispose();process=null;audio?.Dispose();audio=null;}
 }}
 Task Log(Process p)=>MediaLog.Drain(p,logPath,null,line=>{if(line.Contains("Using hardware decoding")||line.Contains("Using D3D11VA")||line.Contains("pix_fmt: d3d11"))Decoder="D3D11 hardware decoding";});

 public void Dispose(){stop.Cancel();MediaTools.Stop(process);}
}
