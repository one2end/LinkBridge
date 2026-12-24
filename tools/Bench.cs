using System;
using System.Threading;
using System.Diagnostics;
using System.Runtime.InteropServices;
partial class Bridge {
 static volatile bool running;
 static void Require(bool valid){
  if(!valid)throw new Exception("USB transfer failed "+Marshal.GetLastWin32Error());
 }
 public static void Bench(){
  Cable.Run(delegate(IntPtr h){
   int t=500;
   foreach(byte ep in new byte[]{8,10,137})Require(WinUsb_SetPipePolicy(h,ep,3,4,ref t));
   int frames=0;
   Thread load=new Thread(delegate(){
    byte[] fill=new byte[1024];System.Text.Encoding.ASCII.GetBytes("LBFILL02").CopyTo(fill,0);
    int n;
    while(running && WinUsb_WritePipe(h,10,fill,1024,out n,IntPtr.Zero)&&n==1024)Interlocked.Increment(ref frames);
   });
   try{
    byte[] ping=new byte[1024],reply=new byte[1024];
    System.Text.Encoding.ASCII.GetBytes("LBPING02").CopyTo(ping,0);
    for(int phase=0;phase<2;phase++){
     if(phase==1){running=true;load.Start();Thread.Sleep(100);}
     int start=frames;
     double[] ms=new double[1000];
     for(int i=0;i<ms.Length;i++){
      int n;
      BitConverter.GetBytes(i+phase*1000).CopyTo(ping,8);
      long begin=Stopwatch.GetTimestamp();
      Require(WinUsb_WritePipe(h,8,ping,1024,out n,IntPtr.Zero)&&n==1024);
      do{Require(WinUsb_ReadPipe(h,137,reply,1024,out n,IntPtr.Zero));}
      while(n!=1024||System.Text.Encoding.ASCII.GetString(reply,0,8)!="LBPING02"||BitConverter.ToInt32(reply,8)!=i+phase*1000);
      ms[i]=(Stopwatch.GetTimestamp()-begin)*1000.0/Stopwatch.Frequency;
     }
     Array.Sort(ms);
     Console.WriteLine("load frames {0} RTT ms median {1:F3} p95 {2:F3} p99 {3:F3} max {4:F3}",frames-start,ms[499],ms[949],ms[989],ms[999]);
    }
   }finally{running=false;if(load.IsAlive)load.Join();}
  });
 }
}
class BenchApp {static int Main(){try{Bridge.Bench();return 0;}catch(Exception e){Console.WriteLine(e.Message);return 1;}}}
