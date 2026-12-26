using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

// OTi 0EA0:2213 ("Android+Mac" / MacKMLink / GO! Bridge) is a different
// bridge class from LinkBridge's original 0EA0:7301 WinUSB cable. Its vendor
// commands tunnel through the virtual CD-ROM (USB Mass Storage, LUN 1) on the
// Windows side. This first slice intentionally uses read-only probe commands:
// identify the device, its function type and whether the remote host is
// online. It does not run vendor binaries or alter driver bindings.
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

 internal sealed class ProbeResult {
  public bool Found; public string Drive="",Model="OTi Android+Mac",Firmware="";
  public byte FunctionType; public byte RemoteStatus; public string RemoteState="未知";
  public string Error="";
 }

 static byte[] Scsi(IntPtr h,byte[] cdb,int dataLength,bool dataIn,out int winError,out int scsiStatus,out byte[] sense){
  winError=0;scsiStatus=0;sense=new byte[32];
  int structSize=Marshal.SizeOf(typeof(ScsiPassThroughDirect));
  int total=structSize+dataLength+32;
  IntPtr buffer=Marshal.AllocHGlobal(total);
  try{
   for(int i=0;i<total;i++)Marshal.WriteByte(buffer,i,0);
   var s=new ScsiPassThroughDirect();
   s.Length=(ushort)structSize;s.CdbLength=16;s.SenseInfoLength=32;s.DataIn=(byte)(dataIn?1:2);
   s.DataTransferLength=(uint)dataLength;s.TimeOutValue=5;
   s.DataBuffer=new IntPtr(buffer.ToInt64()+structSize);s.SenseInfoOffset=(uint)(structSize+dataLength);
   s.Cdb=cdb;
   Marshal.StructureToPtr(s,buffer,false);
   uint returned;bool ok=DeviceIoControl(h,IoctlScsiPassThroughDirect,buffer,(uint)structSize,buffer,(uint)total,out returned,IntPtr.Zero);
   winError=ok?0:Marshal.GetLastWin32Error();
   s=(ScsiPassThroughDirect)Marshal.PtrToStructure(buffer,typeof(ScsiPassThroughDirect));
   scsiStatus=s.ScsiStatus;
   Marshal.Copy(new IntPtr(buffer.ToInt64()+structSize+dataLength),sense,0,32);
   byte[] data=new byte[dataLength];
   Marshal.Copy(new IntPtr(buffer.ToInt64()+structSize),data,0,dataLength);
   return data;
  }finally{Marshal.FreeHGlobal(buffer);}
 }

 static string RemoteText(byte status){
  if(status==0x07||status==0x06)return "在线";
  if(status==0x05)return "有待接收数据";
  if(status==0x01)return "对端离线";
  return "未知 (0x"+status.ToString("X2")+")";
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
