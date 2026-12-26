using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

// OTi 0EA0:2213 ("Android+Mac" / MacKMLink class) is a different bridge class
// from LinkBridge's original 0EA0:7301 WinUSB cable. Its vendor commands tunnel
// through the virtual CD-ROM (USB Mass Storage, LUN 1) on the Windows side.
// LinkBridge uses an opaque, private 64 KiB tunnel between two LinkBridge
// Windows clients; it does not implement or depend on the vendor Go! Bridge
// XML/UPipe application protocol. No vendor binaries are executed and no
// driver bindings are changed.
static class OtiBridge {
 [StructLayout(LayoutKind.Sequential)]
 struct ScsiPassThroughDirect {
  public ushort Length; public byte ScsiStatus,PathId,TargetId,Lun,CdbLength,SenseInfoLength,DataIn;
  public uint DataTransferLength,TimeOutValue; public IntPtr DataBuffer; public uint SenseInfoOffset;
  [MarshalAs(UnmanagedType.ByValArray,SizeConst=16)] public byte[] Cdb;
 }
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
 static extern IntPtr CreateFileW(string name,uint access,uint share,IntPtr sa,uint disp,uint flags,IntPtr tmpl);
 [DllImport("kernel32.dll",SetLastError=true)]
 static extern bool DeviceIoControl(IntPtr h,uint code,IntPtr inbuf,uint inlen,IntPtr outbuf,uint outlen,out uint ret,IntPtr ov);
 [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
 const uint IoctlScsiPassThroughDirect=0x4D014;
 const uint GenericReadWrite=0xC0000000;
 internal const byte LinkBridgePayloadType=0x7B;
 internal const int FrameSize=0x10000;
 internal const int LinkFrameSize=1024;
 internal const int MaxLinkFramesPerBlock=60;
 static readonly byte[] ZeroBlock=new byte[FrameSize];
 internal static Action<string> LogSink;
 static void Log(string text){var sink=LogSink;if(sink!=null)try{sink(text);}catch{}}
 static readonly Random Jitter=new Random();
 internal static int NextJitter(int min,int max){lock(Jitter)return Jitter.Next(min,max);}

 internal sealed class ProbeResult {
  public bool Found; public string Drive="",Model="OTi Android+Mac",Firmware="";
  public byte FunctionType; public byte RemoteStatus; public string RemoteState="未知";
  public string Error="";
 }

 static byte[] Scsi(IntPtr h,byte[] cdb,int dataLength,bool dataIn,out int winError,out int scsiStatus,out byte[] sense,byte[] sendData=null){
  winError=0;scsiStatus=0;sense=new byte[32];
  int structSize=Marshal.SizeOf(typeof(ScsiPassThroughDirect));
  // The data phase can be a 64 KiB direct DMA. Keep the SPTD header small but
  // page-align the direct data buffer; some Windows storage miniports return
  // zero-filled success for unaligned large SPTD transfers.
  int total=structSize+dataLength+32+4096;
  IntPtr buffer=Marshal.AllocHGlobal(total);
  try{
   for(int i=0;i<total;i++)Marshal.WriteByte(buffer,i,0);
   IntPtr dataPtr=new IntPtr((buffer.ToInt64()+structSize+4095)&~4095L);
   int senseRelative=(int)(dataPtr.ToInt64()-buffer.ToInt64())+dataLength;
   var s=new ScsiPassThroughDirect();
   s.Length=(ushort)structSize;s.CdbLength=16;s.SenseInfoLength=32;s.DataIn=(byte)(dataIn?1:0);
   s.DataTransferLength=(uint)dataLength;s.TimeOutValue=5;
   s.DataBuffer=dataPtr;s.SenseInfoOffset=(uint)senseRelative;
   s.Cdb=cdb;
   Marshal.StructureToPtr(s,buffer,false);
   if(!dataIn&&sendData!=null)Marshal.Copy(sendData,0,dataPtr,Math.Min(sendData.Length,dataLength));
   uint returned;bool ok=DeviceIoControl(h,IoctlScsiPassThroughDirect,buffer,(uint)structSize,buffer,(uint)total,out returned,IntPtr.Zero);
   winError=ok?0:Marshal.GetLastWin32Error();
   s=(ScsiPassThroughDirect)Marshal.PtrToStructure(buffer,typeof(ScsiPassThroughDirect));
   scsiStatus=s.ScsiStatus;
   Marshal.Copy(new IntPtr(buffer.ToInt64()+senseRelative),sense,0,32);
   byte[] data=new byte[dataLength];
   Marshal.Copy(dataPtr,data,0,dataLength);
   return data;
  }finally{Marshal.FreeHGlobal(buffer);}
 }

 internal static string RemoteText(byte status){
  if(status==0x07||status==0x06)return "在线";
  if(status==0x05)return "有待接收数据";
  if(status==0x01)return "对端未运行桥接";
  if(status==0x00||status==0x08||status==0x10)return "对端未连接";
  if(status==0x09)return "对端请求重发";
  if(status==0x0A)return "对端请求丢弃";
  return "未知 (0x"+status.ToString("X2")+")";
 }

 static uint U32(byte[] b,int offset){return BitConverter.ToUInt32(b,offset);}
 static void PutU32(byte[] b,int offset,uint value){b[offset]=(byte)value;b[offset+1]=(byte)(value>>8);b[offset+2]=(byte)(value>>16);b[offset+3]=(byte)(value>>24);}
 static string Hex(byte[] b,int count){
  var sb=new StringBuilder();
  for(int i=0;i<count&&i<b.Length;i++){if(i>0)sb.Append(' ');sb.Append(b[i].ToString("X2"));}
  return sb.ToString();
 }

 // One opaque LinkBridge stream chunk inside an OTi 64 KiB block. Layout is
 // compatible with the documented OTi packet header/mirror used by the cable:
 //   u32 blockSequence,u32 messageSequence,u32 fragmentIndex,u32 totalFragments,
 //   u32 payloadLength, then payload [0x7B][raw LinkBridge stream bytes],
 //   mirrored first 20 bytes at 0xFFEC. One message is always one block.
 internal static byte[] EncodeLinkBridgeBlock(byte[] raw,uint blockSequence,uint messageSequence){
  if(raw==null||raw.Length==0||raw.Length>0xFFD8-1)throw new ArgumentException("OTi payload must be 1..65495 bytes");
  byte[] block=new byte[FrameSize];
  PutU32(block,0,blockSequence);PutU32(block,4,messageSequence);PutU32(block,8,0);PutU32(block,12,1);
  PutU32(block,16,(uint)(1+raw.Length));block[20]=LinkBridgePayloadType;
  Buffer.BlockCopy(raw,0,block,21,raw.Length);
  Buffer.BlockCopy(block,0,block,0xFFEC,20);
  return block;
 }
 internal static byte[] DecodeLinkBridgeBlock(byte[] block){
  if(block==null||block.Length!=FrameSize||block[20]!=LinkBridgePayloadType)return null;
  uint length=U32(block,16);
  if(length<2||length>0xFFD8||U32(block,8)!=0||U32(block,12)!=1)return null;
  for(int i=0;i<20;i++)if(block[i]!=block[0xFFEC+i])return null;
  byte[] raw=new byte[length-1];Buffer.BlockCopy(block,21,raw,0,raw.Length);return raw;
 }

 // Bidirectional SCSI tunnel. All methods are called from one pump thread;
 // only the poll/fetch/send vendor commands are issued. No vendor login/XML
 // commands are needed because both peers run LinkBridge.
 internal sealed class Session : IDisposable {
  IntPtr handle;bool disposed;byte lastStatus;byte functionType;uint blockSequence=1,messageSequence=1;
  public byte FunctionType{get{return functionType;}}
  public byte LastStatus{get{return lastStatus;}}
  public string LastState{get{return RemoteText(lastStatus);}}
  Session(IntPtr h){handle=h;}
  public static Session Open(string root){
   if(root==null||root.Length<2)throw new IOException("OTi 虚拟光驱路径无效");
   string path="\\\\.\\"+root.Substring(0,2);
   IntPtr h=CreateFileW(path,GenericReadWrite,3,IntPtr.Zero,3,0,IntPtr.Zero);
   if(h==new IntPtr(-1))throw new IOException("无法打开 OTi 虚拟光驱 "+root+"（Win32 "+Marshal.GetLastWin32Error()+"）");
   var session=new Session(h);
   try{session.Initialize();return session;}catch{session.Dispose();throw;}
  }
  void Initialize(){
   int we,ss;byte[] sense;
   byte[] bus={0xF0,0x00,0x02,0,0,0,0,0,0,0,0,0,0,0,0x4F,0x54};
   Check(Scsi(handle,bus,64,true,out we,out ss,out sense),we,ss,sense,"OTi 总线握手");
   byte[] ver={0xF0,0x00,0x00,0,0,0,0,0,0,0,0,0,0,0,0x4F,0x54};
   Check(Scsi(handle,ver,12,true,out we,out ss,out sense),we,ss,sense,"OTi 版本读取");
   byte[] info=Scsi(handle,ver,64,true,out we,out ss,out sense);Check(info,we,ss,sense,"OTi 设备信息");
   if(info[2]!=0x22||info[3]!=0x13)throw new IOException("虚拟光驱不是受支持的 OTi 2213 设备");
   functionType=info[0x20];
   byte[] license={0xE0,0x15,0x01,0,0,0,0,0,0,0,0,0,0,0,0x4F,0x54};
   Check(Scsi(handle,license,512,true,out we,out ss,out sense),we,ss,sense,"OTi 能力握手");
   PollRaw(0);
  }
  static void Check(byte[] data,int winError,int scsiStatus,byte[] sense,string what){
   if(winError!=0||scsiStatus!=0)throw new IOException(what+"失败（Win32 "+winError+"，SCSI "+scsiStatus+"，sense "+Hex(sense,18)+"）");
  }
  byte[] PollRaw(byte txBlocks){
   byte[] cdb=new byte[16];cdb[0]=0xD8;cdb[2]=0x03;cdb[4]=txBlocks;cdb[5]=0x7F;cdb[8]=0x01;cdb[14]=0x4F;cdb[15]=0x54;
   int we,ss;byte[] sense;byte[] status=Scsi(handle,cdb,16,true,out we,out ss,out sense);
   Check(status,we,ss,sense,"OTi 状态轮询");lastStatus=status[0];return status;
  }
  byte[] ReadRawBlock(){
   byte[] cdb={0xD9,0x28,0x64,0,0,0,0,0,0,0,0,0,0,0,0x4F,0x54};
   int we,ss;byte[] sense;byte[] block=Scsi(handle,cdb,FrameSize,true,out we,out ss,out sense);
   Check(block,we,ss,sense,"OTi 数据读取");return block;
  }
  void WriteRawBlock(byte[] block){
   byte[] cdb={0xD9,0x2A,0xFF,0,0,0,0,0,0,0,0,0,0,0,0x4F,0x54};
   int we,ss;byte[] sense;Scsi(handle,cdb,FrameSize,false,out we,out ss,out sense,block);
   Check(block,we,ss,sense,"OTi 数据写入");
  }
  void DrainPending(int count,Action<byte[]> onRaw){
   if(count>256)count=256;
   for(int i=0;i<count;i++){
    byte[] raw=DecodeLinkBridgeBlock(ReadRawBlock());
    if(raw!=null&&onRaw!=null)onRaw(raw);
   }
  }
  // Read pending LinkBridge payloads. At most a few rounds so a noisy peer
  // cannot starve our outgoing heartbeat/input pump.
  public List<byte[]> PollAndRead(){
   return PollAndRead(0);
  }
  public List<byte[]> PollAndRead(byte announceTxBlocks){
   var received=new List<byte[]>();
   Action<byte[]> sink=delegate(byte[] raw){received.Add(raw);};
   for(int round=0;round<4;round++){
    byte[] status=PollRaw(announceTxBlocks);
    if(status[0]!=0x05)break;
    int count=(status[1]<<8)|status[2];
    if(count>0)DrainPending(count,sink);else break;
   }
   return received;
  }
  byte WaitTx(byte txBlocks,Action<byte[]> onRaw){
   for(int i=0;i<40;i++){
    byte[] status=PollRaw(txBlocks);
    byte state=status[0];
    if(state==0x05){int count=(status[1]<<8)|status[2];if(count>0)DrainPending(count,onRaw);continue;}
    if(state==0x07||state==0x06||state==0x01||state==0x00||state==0x08||state==0x10)return state;
    System.Threading.Thread.Sleep(5);
   }
   return lastStatus;
  }
  // Sends one LinkBridge stream chunk as one 64 KiB block followed by the OTi
  // zero companion block. Returns false if the peer app is offline. RX blocks
  // observed while waiting for TX readiness are appended to received.
  public bool TrySend(byte[] raw,Action<byte[]> onRaw){
   byte[] block=EncodeLinkBridgeBlock(raw,blockSequence++,messageSequence++);
   string lastError="";byte lastState=lastStatus;
   for(int attempt=0;attempt<6;attempt++){
    try{
     byte state=WaitTx(2,onRaw);
     lastState=state;
     if(state==0x07||state==0x06){
      if(state==0x06){
       state=WaitTx(1,onRaw);
       if(state!=0x07&&state!=0x06)return false;
      }
      WriteRawBlock(block);
      if(state==0x06){
       state=WaitTx(1,onRaw);
       if(state!=0x07&&state!=0x06)return false;
      }
      WriteRawBlock(ZeroBlock);
      return true;
     }
     if(state==0x01||state==0x00||state==0x08||state==0x10)return false;
    }catch(IOException ex){lastError=ex.Message;Log("OTi TX failed attempt="+(attempt+1)+" state=0x"+lastState.ToString("X2")+" err="+ex.Message);System.Threading.Thread.Sleep(NextJitter(120,480));}
   }
   if(lastError.Length>0)Log("OTi TX deferred state=0x"+lastState.ToString("X2")+" "+lastError);
   return false;
  }
  public void Dispose(){
   if(disposed)return;disposed=true;
   if(handle!=IntPtr.Zero&&handle!=new IntPtr(-1))CloseHandle(handle);
   handle=IntPtr.Zero;
  }
 }

 internal static ProbeResult Probe(){
  var result=new ProbeResult();
  try{
   foreach(DriveInfo drive in DriveInfo.GetDrives()){
    if(drive.DriveType!=DriveType.CDRom)continue;
    string root;
    try{root=drive.RootDirectory.FullName;}catch{continue;}
    if(root.Length<2)continue;
    string path="\\\\.\\"+root.Substring(0,2);
    IntPtr h=CreateFileW(path,GenericReadWrite,3,IntPtr.Zero,3,0,IntPtr.Zero);
    if(h==new IntPtr(-1))continue;
    try{
     int winError,scsiStatus;byte[] sense;
     byte[] cdb=new byte[16];cdb[0]=0xF0;cdb[2]=0;cdb[14]=0x4F;cdb[15]=0x54;
     byte[] info=Scsi(h,cdb,64,true,out winError,out scsiStatus,out sense);
     if(winError!=0||scsiStatus!=0||info.Length<64||info[2]!=0x22||info[3]!=0x13)continue;
     result.Found=true;result.Drive=root;result.FunctionType=info[0x20];
     result.Firmware=Encoding.ASCII.GetString(info,6,6).TrimEnd('\0',' ');
     byte[] poll=new byte[16];poll[0]=0xD8;poll[2]=0x03;poll[4]=0;poll[5]=0x7F;poll[8]=0x01;poll[14]=0x4F;poll[15]=0x54;
     byte[] status=Scsi(h,poll,16,true,out winError,out scsiStatus,out sense);
     if(winError==0&&scsiStatus==0&&status.Length>=1){result.RemoteStatus=status[0];result.RemoteState=RemoteText(status[0]);}
     else result.RemoteState="状态读取失败";
     return result;
    }finally{CloseHandle(h);}
   }
  }catch(Exception ex){result.Error=ex.Message;}
  return result;
 }
}
