using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
public static class Cable {
 [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
 static extern uint CM_Get_Device_Interface_List_SizeW(out uint n,ref Guid g,string id,uint flags);
 [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
 static extern uint CM_Get_Device_Interface_ListW(ref Guid g,string id,[Out] char[] data,uint n,uint flags);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
 static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr sa,uint creation,uint attr,IntPtr template);
 [DllImport("winusb.dll",SetLastError=true)]
 static extern bool WinUsb_Initialize(SafeFileHandle file,out IntPtr usb);
 [DllImport("winusb.dll")] static extern bool WinUsb_Free(IntPtr usb);
 [StructLayout(LayoutKind.Sequential,Pack=1)]
 struct Descriptor {public byte len,type,num,alt,count,cls,sub,proto,str;}
 [StructLayout(LayoutKind.Sequential)]
 struct Pipe {public int type;public byte id;public ushort size;public byte interval;}
 [DllImport("winusb.dll",SetLastError=true)]
 static extern bool WinUsb_QueryInterfaceSettings(IntPtr usb,byte alt,out Descriptor desc);
 [DllImport("winusb.dll",SetLastError=true)]
 static extern bool WinUsb_QueryPipe(IntPtr usb,byte alt,byte index,out Pipe pipe);
 [DllImport("winusb.dll",SetLastError=true)]
 static extern bool WinUsb_GetDescriptor(IntPtr usb,byte type,byte index,ushort lang,byte[] buffer,uint length,out uint transferred);
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]
 static extern uint CM_Get_Device_ID_List_SizeW(out uint len,string filter,uint flags);
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]
 static extern uint CM_Get_Device_ID_ListW(string filter,[Out] char[] list,uint len,uint flags);
 // Distinguish "no cable is plugged in" from "the supported cable is present
 // but its WinUSB sharing interface is not installed/ready". The interface
 // list only contains WinUSB-bound interfaces, so a cable without the driver
 // is invisible there even though Windows enumerated the USB device.
 public static bool PhysicalDevicePresent(){
  try{
   uint n=0;uint r=CM_Get_Device_ID_List_SizeW(out n,"USB",0x101);
   if(r!=0||n==0)return false;
   char[] a=new char[n];
   r=CM_Get_Device_ID_ListW("USB",a,n,0x101);
   if(r!=0)return false;
   foreach(string id in new string(a).Split('\0'))
    if(id.StartsWith(@"USB\VID_0EA0&PID_7301\",StringComparison.OrdinalIgnoreCase))return true;
  }catch{}
  return false;
 }
 public static string Generation(IntPtr usb){
  try{
   byte[] d=new byte[18];uint n;
   if(WinUsb_GetDescriptor(usb,1,0,0,d,18,out n)&&n>=4){
    int bcd=d[2]|(d[3]<<8);
    if(bcd>=0x0300)return "USB 3.x";
    if(bcd>=0x0200)return "USB 2.0";
    return "USB 1.x";
   }
  }catch{}
  return "USB";
 }
 static void Check(bool ok,string step){
  if(!ok){int code=Marshal.GetLastWin32Error();throw new Exception(step+" error "+code+" "+new Win32Exception(code).Message);}
 }
 public static void Run(Action<IntPtr> connected){
  Guid g=new Guid("BC103702-DD72-406f-9B28-95C868337B59");
  uint n; uint r=CM_Get_Device_Interface_List_SizeW(out n,ref g,null,0);
  if(r!=0 || n<2)throw new Exception("Device list unavailable: "+r);
  char[] a=new char[n];
  r=CM_Get_Device_Interface_ListW(ref g,null,a,n,0);
  if(r!=0)throw new Exception("Device list error "+r);
  string path=null;
  foreach(string p in new string(a).Split('\0')){
   if(!p.StartsWith(@"\\?\USB#VID_0EA0&PID_7301&MI_05#",StringComparison.OrdinalIgnoreCase))continue;
   if(path!=null)throw new Exception("Multiple matching cables");
   path=p;
  }
  if(path==null)throw new Exception("No matching cable");
  Console.WriteLine("Found 0EA0:7301 MI_05");
  using(SafeFileHandle h=CreateFileW(path,0xc0000000,0,IntPtr.Zero,3,0x40000000,IntPtr.Zero)){
   Check(!h.IsInvalid,"CreateFile");
   IntPtr u;Check(WinUsb_Initialize(h,out u),"WinUsb_Initialize");
   try{
    Descriptor d;Check(WinUsb_QueryInterfaceSettings(u,0,out d),"QueryInterface");
    Console.WriteLine("Interface {0} class {1:X2} endpoints {2}",d.num,d.cls,d.count);
    if(d.num!=5 || d.cls!=255)throw new Exception("Unexpected interface");
    for(byte i=0;i<d.count;i++){
     Pipe p;Check(WinUsb_QueryPipe(u,0,i,out p),"QueryPipe");
     Console.WriteLine("0x{0:X2} {1} {2} packet={3} interval={4}",p.id,(p.id&128)!=0?"IN":"OUT",new string[]{"Control","Iso","Bulk","Interrupt"}[p.type],p.size,p.interval);
    }
    connected(u);
   }finally{WinUsb_Free(u);}
  }
 }
}
