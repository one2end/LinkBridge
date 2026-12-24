using System;
using System.Runtime.InteropServices;
partial class Bridge {
 public static void EchoTest(){
  Cable.Run(delegate(IntPtr h){
   int t=250;
   foreach(byte ep in new byte[]{8,10,137,139})
    if(!WinUsb_SetPipePolicy(h,ep,3,4,ref t))throw new System.ComponentModel.Win32Exception();
   for(int i=0;i<4;i++){
    byte o=(byte)(8+(i%2)*2);
    byte[] b=new byte[1024];int n;
    System.Text.Encoding.ASCII.GetBytes("LBTEST01").CopyTo(b,0);b[8]=o;
    bool ok=WinUsb_WritePipe(h,o,b,1024,out n,IntPtr.Zero);
    Console.WriteLine("OUT {0:X2} bytes {1} error {2}",o,n,ok?0:Marshal.GetLastWin32Error());
    foreach(byte input in new byte[]{137,139}){
     byte[] a=new byte[1024];
     if(!WinUsb_ReadPipe(h,input,a,1024,out n,IntPtr.Zero)){
      Console.WriteLine("IN {0:X2} error {1}",input,Marshal.GetLastWin32Error());continue;
     }
     if(n==1024 && System.Text.Encoding.ASCII.GetString(a,0,8)=="LBREPLY1")
      Console.WriteLine("WIN {0:X2} -> MAC {1:X2}, MAC {2:X2} -> WIN {3:X2}",a[8],a[9],a[10],input);
     else Console.WriteLine("Unexpected bytes "+n);
    }
   }
  });
 }
}
class Echo {static void Main(){Bridge.EchoTest();}}
