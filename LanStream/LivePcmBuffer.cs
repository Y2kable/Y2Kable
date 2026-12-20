using NAudio.Wave;
namespace Y2Kable.LanStream;

// A byte pipe can split a float or a stereo frame anywhere. Only complete frames
// enter/leave this queue, including when dropping stale audio after a stall.
public sealed class LivePcmBuffer {
 readonly object gate=new();readonly byte[] ring,partial;readonly int align;int head,size,partialCount;
 public long DroppedFrames {get;private set;}
 public int BufferedBytes {get{lock(gate)return size;}}
 public LivePcmBuffer(WaveFormat format,int milliseconds){align=format.BlockAlign;ring=new byte[Math.Max(align,format.AverageBytesPerSecond*milliseconds/1000/align*align)];partial=new byte[align];}
 public void Add(ReadOnlySpan<byte> bytes){lock(gate){
  if(partialCount>0){int take=Math.Min(align-partialCount,bytes.Length);bytes[..take].CopyTo(partial.AsSpan(partialCount));partialCount+=take;bytes=bytes[take..];if(partialCount==align){Append(partial);partialCount=0;}}
  int complete=bytes.Length/align*align;if(complete>0)Append(bytes[..complete]);bytes=bytes[complete..];
  if(bytes.Length>0){bytes.CopyTo(partial);partialCount=bytes.Length;}
 }}
 void Append(ReadOnlySpan<byte> bytes){
  if(bytes.Length>ring.Length){int skip=bytes.Length-ring.Length;DroppedFrames+=skip/align;bytes=bytes[skip..];}
  int drop=Math.Max(0,size+bytes.Length-ring.Length);head=(head+drop)%ring.Length;size-=drop;DroppedFrames+=drop/align;
  int tail=(head+size)%ring.Length,first=Math.Min(bytes.Length,ring.Length-tail);bytes[..first].CopyTo(ring.AsSpan(tail));bytes[first..].CopyTo(ring);size+=bytes.Length;
 }
 public int Read(byte[] destination,int offset,int count){lock(gate){int take=Math.Min(size,count/align*align),first=Math.Min(take,ring.Length-head);ring.AsSpan(head,first).CopyTo(destination.AsSpan(offset));ring.AsSpan(0,take-first).CopyTo(destination.AsSpan(offset+first));head=(head+take)%ring.Length;size-=take;return take;}}
}

public sealed class LiveFloatPlayback:IWaveProvider {
 public WaveFormat WaveFormat {get;}=WaveFormat.CreateIeeeFloatWaveFormat(48000,2);
 readonly LivePcmBuffer queue;bool primed,recovering=true;long dropped;
 public long Underruns {get;private set;}
 public LiveFloatPlayback(LivePcmBuffer queue)=>this.queue=queue;
 public int Read(byte[] bytes,int offset,int count){
  if(!primed){if(queue.BufferedBytes<WaveFormat.AverageBytesPerSecond/50){Array.Clear(bytes,offset,count);return count;}primed=true;}
  int got=queue.Read(bytes,offset,count),frames=got/8;bool discontinuity=dropped!=queue.DroppedFrames;dropped=queue.DroppedFrames;
  for(int frame=0;frame<frames;frame++){
   float gain=1;if(recovering||discontinuity)gain=Math.Min(1,(frame+1)/96f);
   if(got<count)gain=Math.Min(gain,(frames-frame-1)/96f);
   for(int channel=0;channel<2;channel++){int at=offset+frame*8+channel*4;float sample=BitConverter.ToSingle(bytes,at);BitConverter.TryWriteBytes(bytes.AsSpan(at,4),float.IsFinite(sample)?Math.Clamp(sample,-1,1)*Math.Max(0,gain):0);}
  }
  Array.Clear(bytes,offset+got,count-got);recovering=got<count;if(recovering){Underruns++;primed=false;}return count;
 }
}
