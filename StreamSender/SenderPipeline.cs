using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Y2Kable.LanStream;

namespace Y2Kable.StreamSender;
public sealed class SenderPipeline:IDisposable {
 readonly CancellationTokenSource stop=new();readonly UdpClient packets=new(new IPEndPoint(IPAddress.Loopback,0));readonly UdpClient outgoing=new(AddressFamily.InterNetwork);
 readonly StreamProfile profile;readonly CaptureSource source;readonly Message target;readonly IPAddress address;readonly string logPath;
 Process? process;SystemAudioCapture? audio;public object? AudioDiagnostics=>audio is null?null:new{audio.SentBytes,audio.Writes,audio.ElapsedSeconds,audio.MaxWriteMs};public string Encoder {get;private set;}="";public long Bytes {get;private set;}public long Packets {get;private set;}
 public Task Completion {get;private set;}=Task.CompletedTask;public event Action<string>? Changed;
 public SenderPipeline(StreamProfile profile,CaptureSource source,ReceiverAdvertisement receiver,Message target,string logPath){profile.Validate();this.profile=profile;this.source=source;this.target=target;this.logPath=logPath;address=IPAddress.Parse(receiver.Address);if(!target.Active||target.Port is <1 or >65535||!LanAddresses.Local(address))throw new IOException("The receiver is not ready.");packets.Client.ReceiveBufferSize=262144;}
 public void Start()=>Completion=Task.Run(Run);
 async Task Run(){var forwarding=Forward();try{
  var candidates=new[]{("h264_nvenc",true),("h264_nvenc",false),("h264_qsv",false),("h264_amf",true),("h264_amf",false),("libx264",false)}.Where(c=>profile.Encoder=="Auto"||profile.Encoder==c.Item1).ToArray();
  foreach(var (encoder,direct) in candidates){if(stop.IsCancellationRequested)return;long before=Packets;Task? logging=null;try{
   bool gpuDirect=direct&&ContentSize(profile,source)==(profile.Width,profile.Height);Encoder=encoder+(gpuDirect?" (GPU capture)":"");Changed?.Invoke("Starting "+Encoder+"…");
   if(profile.Audio)audio=new();
   int port=((IPEndPoint)packets.Client.LocalEndPoint!).Port;var args=Arguments(profile,source,encoder,gpuDirect,port,audio);
   process=Process.Start(MediaTools.Command(MediaTools.Executable,args,input:audio is not null))!;
   logging=Log(process,encoder);audio?.Start(process.StandardInput.BaseStream);
   var ended=process.WaitForExitAsync(stop.Token);
   while(!ended.IsCompleted&&Packets==before){var winner=await Task.WhenAny(ended,Task.Delay(5000,stop.Token));if(winner!=ended&&Packets==before)MediaTools.Stop(process);else break;}
   await ended;await logging;
   if(Packets-before>30)throw new IOException("Capture stopped. If the application changed windows, select it again or choose Entire Display.");
  }catch(OperationCanceledException)when(stop.IsCancellationRequested){return;}
  catch(Exception ex)when(Packets-before<30&&(ex is IOException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)){Changed?.Invoke(encoder+" unavailable; trying the next supported encoder.");}
  finally{MediaTools.Stop(process);if(logging is not null)try{await logging;}catch(IOException){}process?.Dispose();process=null;audio?.Dispose();audio=null;}
  }
  throw new IOException("No encoder could start. Check the selected application, or try Entire Display. Details are saved in sender.log.");
 }finally{stop.Cancel();packets.Dispose();try{await forwarding;}catch(OperationCanceledException){}}}
 Task Log(Process p,string encoder)=>MediaLog.Drain(p,logPath,DateTimeOffset.Now+" "+encoder+" "+source.Width+"x"+source.Height+" -> "+profile.Width+"x"+profile.Height,line=>{if(line.StartsWith("frame="))Changed?.Invoke(Encoder+" · "+line.Trim());});

 async Task Forward(){using var cipher=new MediaCipher(Convert.FromBase64String(target.Key));try{while(true){var packet=await packets.ReceiveAsync(stop.Token);if(!IPAddress.IsLoopback(packet.RemoteEndPoint.Address)||packet.Buffer.Length>1316)continue;var encrypted=cipher.Encrypt(packet.Buffer);await outgoing.SendAsync(encrypted,new IPEndPoint(address,target.Port),stop.Token);Bytes+=packet.Buffer.Length;Packets++;}}catch(Exception ex)when(ex is OperationCanceledException or ObjectDisposedException or SocketException){}finally{outgoing.Dispose();}}
 public static StreamPictureRect SourceCrop(StreamProfile p,CaptureSource source)=>StreamPictureGeometry.Crop(new StreamProfile(Width:Math.Max(1,source.Width),Height:Math.Max(1,source.Height)),p.Crop43);
 public static (int Width,int Height) ContentSize(StreamProfile p,CaptureSource source){var crop=SourceCrop(p,source);double scale=Math.Min((double)p.Width/crop.Width,(double)p.Height/crop.Height);return(Math.Clamp((int)(crop.Width*scale)/2*2,2,p.Width),Math.Clamp((int)(crop.Height*scale)/2*2,2,p.Height));}
 public static StreamProfile WithSourceSize(StreamProfile p,CaptureSource source){var size=ContentSize(p,source);return p with{ContentWidth=size.Width,ContentHeight=size.Height};}
 public static string[] Arguments(StreamProfile p,CaptureSource source,string encoder,bool direct,int port,SystemAudioCapture? audio){
  string handle=source.Mode=="Display"?"hmonitor":"hwnd";
  string graph=$"gfxcapture={handle}={(ulong)source.Handle}:width={p.Width}:height={p.Height}:resize_mode=scale_aspect:scale_mode=bilinear:max_framerate={p.Fps}:capture_cursor={(source.Mode=="Display"?1:0)}";
  if(p.Crop43){var crop=SourceCrop(p,source);graph+=$":crop_left={crop.X}:crop_top={crop.Y}:crop_right={source.Width-crop.X-crop.Width}:crop_bottom={source.Height-crop.Y-crop.Height}";}
  var (contentWidth,contentHeight)=ContentSize(p,source);bool letterbox=contentWidth!=p.Width||contentHeight!=p.Height;
  if(!direct||letterbox){graph+=",hwdownload,format=bgra";
   // WGC preserves aspect at the upper-left. Center its already-scaled pixels without another resize.
   if(letterbox)graph+=$",crop={contentWidth}:{contentHeight}:0:0,pad={p.Width}:{p.Height}:(ow-iw)/2:(oh-ih)/2";
   graph+=",format=nv12";
  }
  var args=new List<string>{"-hide_banner","-loglevel","info","-copyts","-start_at_zero","-use_wallclock_as_timestamps","1","-f","lavfi","-i",graph};
  // Raw PCM demuxing groups about 85 ms per packet. WAV permits explicit 10 ms packets.
  if(audio is not null)args.AddRange(["-use_wallclock_as_timestamps","1","-blocksize","1024","-probesize","32","-analyzeduration","0","-f","wav","-ignore_length","1","-max_size",(audio.Format.AverageBytesPerSecond/100/audio.Format.BlockAlign*audio.Format.BlockAlign).ToString(),"-i","pipe:0"]);
  args.AddRange(["-map","0:v:0","-c:v",encoder,"-bf","0","-g",(p.Fps/2).ToString(),"-b:v","4M","-maxrate","4M","-bufsize","128k"]);
  args.AddRange(encoder switch{"h264_nvenc"=>["-preset","p1","-tune","ull","-rc","cbr","-zerolatency","1","-delay","0","-rc-lookahead","0"],"h264_qsv"=>["-async_depth","1","-look_ahead","0","-low_delay_brc","1","-preset","veryfast","-scenario","gamestreaming","-max_dec_frame_buffering","1","-refs","1"],"h264_amf"=>["-usage","ultralowlatency","-quality","speed","-rc","cbr"],_=>["-preset","ultrafast","-tune","zerolatency","-threads","2"]});
  if(audio is not null)args.AddRange(["-map","1:a:0","-c:a","libopus","-application","lowdelay","-frame_duration","10","-b:a","128k","-ar","48000","-ac","2","-af","aresample=async=1"]);else args.Add("-an");
  args.AddRange(["-enc_time_base","1:90000","-fps_mode","passthrough","-f","mpegts","-muxdelay","0","-muxpreload","0","-max_interleave_delta","1000","-flush_packets","1",$"udp://127.0.0.1:{port}?pkt_size=1316"]);return args.ToArray();
 }
 public void Dispose(){stop.Cancel();MediaTools.Stop(process);packets.Dispose();}
}
