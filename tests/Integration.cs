using System;
using System.IO;
using System.Windows.Forms;
partial class Bridge {
 readonly System.Collections.Generic.List<double> rtt=new System.Collections.Generic.List<double>();
 long pingTime;
 volatile int pending;
 int serial;
 void CheckPing(int id){
  if(id!=pending)return;
  double ms=(System.Diagnostics.Stopwatch.GetTimestamp()-pingTime)*1000.0/System.Diagnostics.Stopwatch.Frequency;
  lock(rtt)rtt.Add(ms);
  pending=0;
 }
 void SetupTest(){
  string fixture=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString())).FullName;
  string scope=Path.Combine(fixture,"out");
  string child=Directory.CreateDirectory(Path.Combine(scope,"Windows子目录")).FullName;
  inbox=Directory.CreateDirectory(Path.Combine(fixture,"in")).FullName;
  byte[] data=new byte[8388611];for(int i=0;i<data.Length;i++)data[i]=87;
  Directory.CreateDirectory(Path.Combine(child,"层","空目录"));
  File.WriteAllBytes(Path.Combine(child,"层","视窗.bin"),data);
  File.WriteAllBytes(Path.Combine(child,"空.txt"),new byte[0]);
  File.WriteAllText(Path.Combine(child,".skip"),"ignored");
  File.WriteAllText(Path.Combine(scope,".skip"),"ignored");
  Share(scope);
  int step=0;string previous="";
  var start=DateTime.UtcNow;
  var timer=new Timer(){Interval=150};
  var probe=new System.Threading.Timer(delegate{
   if(!ready||stop||pending!=0||file==null)return;
   pingTime=System.Diagnostics.Stopwatch.GetTimestamp();
   pending=++serial;Send('Y',serial);
  },null,20,15);
  timer.Tick+=delegate{
   if(location.Text!=previous){previous=location.Text;Console.WriteLine("Remote: "+previous+" "+remoteList.Items.Count);}
   if(stop||(DateTime.UtcNow-start).TotalSeconds>23||step>2){
    if(step!=4)Console.WriteLine("Windows step "+step+" "+state.Text+" "+info.Text);
    if(step==3&&!stop){step++;start=DateTime.UtcNow;return;}
    if(step==4&&!stop&&(DateTime.UtcNow-start).TotalSeconds<1.5)return;
    timer.Stop();probe.Dispose();
    lock(rtt){
     rtt.Sort();int n=rtt.Count;
     if(n>0)Console.WriteLine("Input queue + USB RTT ms: count={0}, median={1:F3}, p95={2:F3}, max={3:F3}",n,rtt[n/2],rtt[(n-1)*95/100],rtt[n-1]);
    }
    Close();
    if(file==null&&!busy)Directory.Delete(fixture,true);
    Environment.ExitCode=step>=3?0:1;return;
   }
   if(!ready)return;
   if(step==0&&remoteList.Items.Count==1&&location.Text.StartsWith("Mac")){
    Console.WriteLine("Windows browse "+remoteList.Items[0].Text);
    remoteList.Items[0].Selected=true;Data('G',(int)remoteList.Items[0].Tag,1);step=2;return;
   }
   if(step==2)foreach(string p in Directory.GetFiles(inbox,"*苹果.bin",SearchOption.AllDirectories)){
    string folder=Path.Combine(inbox,"Mac子目录");
    if(!Directory.Exists(Path.Combine(folder,"层","空目录"))||!File.Exists(Path.Combine(folder,"空.txt"))||Directory.Exists(Path.Combine(folder,"skip")))return;
    byte[] b=File.ReadAllBytes(p);
    if(b.Length!=8388611)return;
    foreach(byte v in b)if(v!=77)return;
    Console.WriteLine("PASS Windows received nested folder, empty items and 8388611 verified bytes");step++;
   }
  };
  timer.Start();
 }
}
