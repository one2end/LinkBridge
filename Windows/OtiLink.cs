using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

// LinkBridge over the OTi 2213 opaque SCSI tunnel. Both Windows clients run
// this same pump; no vendor Go! Bridge login/XML protocol is used. Existing
// LB5/LB6 frames are packed verbatim into a private one-block OTi payload.
partial class Bridge {
 [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint milliseconds);
 [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint milliseconds);
 internal static int OtiPollDelayMs(bool activeOrReverse){return activeOrReverse?1:3;}

 bool OtiConnect(string root){
  OtiBridge.Session session=null;
  bool opened=false;
  bool fastTimer=false;
  try{
   OtiBridge.LogSink=Trace;
   session=OtiBridge.Session.Open(root);
   opened=true;
   // Default Windows Sleep granularity measured here was ~15.6 ms even for
   // Sleep(1); requesting 1 ms shortens the input loop's idle wait, and during
   // control both ends run with a 1 ms poll delay.
   fastTimer=timeBeginPeriod(1)==0;
   occupied=false;multipleCables=false;driverMissing=false;deviceSeen=true;cableOpen=true;
   cableLink="OTi 2213";otiCable=true;otiDrive=root;otiFunctionType=session.FunctionType;
   otiRemoteState=session.LastState;
   Trace("OTi Connect: opened drive="+root+" function=0x"+session.FunctionType.ToString("X2")+" state="+session.LastState);
   UI(delegate{state.Text="OTi 2213 桥接已打开 · 等待对端";});
   // The cable's HID interfaces are deliberately left to the OS. LinkBridge's
   // own input frames travel through this SCSI tunnel and are injected by the
   // peer's existing input path (no D9 hardware HID reports are sent here).
   var heartbeat=Stopwatch.StartNew();
   bool txProven=false;
   while(!stop&&!closing){
    List<byte[]> received=session.PollAndRead();
    UpdateOtiRemote(session);
    foreach(byte[] raw in received){
     DispatchOtiPayload(raw);
     if(stop||closing)return opened;
    }
    if(session.LastStatus==0x06||session.LastStatus==0x07){
     byte[] batch=BuildOtiBatch(heartbeat,txProven);
     if(batch!=null){
      bool sent=session.TrySend(batch,delegate(byte[] raw){DispatchOtiPayload(raw);});
      UpdateOtiRemote(session);
      if(sent)txProven=true;
      else if(txProven&&online)throw new IOException("对端 OTi 桥接写入持续失败");
     }
    }
   Thread.Sleep(OtiPollDelayMs(active||reverseControl));
   }
   return opened;
  }catch(Exception ex){
   Trace("OTi Connect error: "+ex.Message);
   if(opened&&!closing&&!stop)Fail("OTi 2213 连接失败 · "+ex.Message);
   return opened;
  }finally{
   if(fastTimer)timeEndPeriod(1);
   if(session!=null)session.Dispose();
  }
 }

 void UpdateOtiRemote(OtiBridge.Session session){
  string text=session.LastState;
  if(otiRemoteState==text)return;
  otiRemoteState=text;
  bool onlineAtCable=session.LastStatus==0x06||session.LastStatus==0x07;
  UI(delegate{
   if(!stop&&!online)state.Text=onlineAtCable?"OTi 2213 桥接在线 · 等待对端心跳":"OTi 2213 桥接已打开 · "+text;
  });
 }

 byte[] BuildOtiBatch(Stopwatch heartbeat,bool includeData){
  var frames=new List<byte[]>();
  if(heartbeat.ElapsedMilliseconds>=300){
   frames.Add(LinkProtocol.Heartbeat('H',unchecked((uint)nonce),unchecked((uint)peer),true,true,sync.Checked,fileSync.Checked,Environment.MachineName));
   heartbeat.Restart();
  }
  if(!includeData){if(frames.Count==0)return null;return packOtiFrames(frames);}
  while(frames.Count<OtiBridge.MaxLinkFramesPerBlock){
   byte[] urgent=NextInput();if(urgent==null)break;
   if(urgent[3]=='T')Trace("OTi batch includes T local="+BitConverter.ToInt32(urgent,4)+" peer="+BitConverter.ToInt32(urgent,8));
   frames.Add(urgent);
  }
  while(frames.Count<OtiBridge.MaxLinkFramesPerBlock){
   byte[] data;if(!bulk.TryTake(out data))break;if(data!=null)frames.Add(data);
  }
  if(frames.Count==0)return null;
  return packOtiFrames(frames);
 }

 byte[] packOtiFrames(List<byte[]> frames){
  byte[] batch=new byte[frames.Count*OtiBridge.LinkFrameSize];
  for(int i=0;i<frames.Count;i++)Buffer.BlockCopy(frames[i],0,batch,i*OtiBridge.LinkFrameSize,OtiBridge.LinkFrameSize);
  return batch;
 }

 void DispatchOtiPayload(byte[] raw){
  if(raw==null||raw.Length==0||raw.Length%OtiBridge.LinkFrameSize!=0)throw new InvalidDataException("OTi 载荷长度无效");
  for(int offset=0;offset+OtiBridge.LinkFrameSize<=raw.Length;offset+=OtiBridge.LinkFrameSize){
   byte[] b=new byte[OtiBridge.LinkFrameSize];
   Buffer.BlockCopy(raw,offset,b,0,b.Length);
   if(b[0]!=76||b[1]!=66||b[2]!=53)throw new InvalidDataException("OTi 隧道中的 LinkBridge 帧头无效");
   int x=BitConverter.ToInt32(b,4),y=BitConverter.ToInt32(b,8),len=BitConverter.ToInt32(b,12);
   char op=(char)b[3];
   if(IsReverseInputOp(op))DispatchReverse(op,x,y,len);else Receive(b,b.Length);
   if(stop||closing)return;
  }
 }
}
