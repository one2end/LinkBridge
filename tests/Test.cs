using System;
using System.IO;
using System.Security.Cryptography;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
class Test {
 [STAThread] static void Main(){
  try{Bridge.TestProtocol();}
  catch(Exception e){Console.WriteLine("TEST FAILED "+e.GetType().FullName+": "+e.Message);Console.WriteLine(e.StackTrace);Environment.Exit(1);}
 }
}
partial class Bridge {
 static string TestTemp(){
  string root=Path.Combine(Path.GetDirectoryName(typeof(Test).Assembly.Location),"test-tmp");
  Directory.CreateDirectory(root);return root;
 }
 public static void TestProtocol(){
  using(Bridge app=new Bridge(8,137)){
   // Keep queue/preference files out of the real user profile for this test run.
   app.prefs=Directory.CreateDirectory(Path.Combine(TestTemp(),"prefs-"+Guid.NewGuid().ToString("N"))).FullName;
   app.inbox=Directory.CreateDirectory(Path.Combine(TestTemp(),Guid.NewGuid().ToString())).FullName;
   string scope=Directory.CreateDirectory(Path.Combine(app.inbox,"shared")).FullName;
   string local=Path.Combine(scope,"示例.txt");
   string outside=Path.Combine(app.inbox,"outside.txt");
   File.WriteAllText(local,"test");File.WriteAllText(outside,"outside");
   app.Share(scope);
   int grant=app.Grant(local);
   if(app.Resolve(grant)!=local||app.Resolve(999)!=null||Allowed(scope,outside))throw new Exception("Scope validation");
   app.Share(null);
   if(app.Resolve(grant)!=null||app.Resolve(0)!=null)throw new Exception("Revocation");
   File.Delete(local);File.Delete(outside);Directory.Delete(scope);
   Console.WriteLine("OK share scope and revocation");
   app.Receive(Frame('P',app.nonce,99),1024);
   if(app.ready||app.online)throw new Exception();
   app.Receive(Frame('H',app.nonce,99),1024);
   if(!app.online||app.ready)throw new Exception();
   app.Receive(Frame('T',app.nonce,98),1024);
   if(app.ready)throw new Exception();
   app.Receive(Frame('T',app.nonce,99),1024);
   if(!app.ready)throw new Exception();
   Console.WriteLine("OK both lanes required");
   app.ResetSession();
   app.Receive(Frame('H',app.nonce,99),1024);
   app.Receive(Frame('T',99,app.nonce),1024);
   if(!app.ready)throw new Exception("Windows peer T handshake orientation rejected");
   if(app.NextInput()!=null)throw new Exception("unexpected T echo on non-OTi path");
   app.ResetSession();app.otiCable=true;app.cableLink="OTi 2213";
   app.Receive(Frame('H',app.nonce,99),1024);
   app.Receive(Frame('T',99,app.nonce),1024);
   byte[] echoT=app.NextInput();
   if(!app.ready||echoT==null||echoT[3]!='T'||BitConverter.ToInt32(echoT,4)!=app.nonce||
      BitConverter.ToInt32(echoT,8)!=app.peer||BitConverter.ToInt32(echoT,12)!=1)
    throw new Exception("OTi Windows peer T echo missing");
   app.Receive(Frame('T',99,app.nonce),1024);
   byte[] echo2=app.NextInput();
   if(echo2==null||echo2[3]!='T'||BitConverter.ToInt32(echo2,12)!=1)
    throw new Exception("ready OTi peer did not echo a new T request");
   app.Receive(Frame('T',99,app.nonce,new byte[]{1}),1024);
   if(app.NextInput()!=null)throw new Exception("OTi Windows peer T echo looped");
   app.otiCable=false;app.cableLink="";
   Console.WriteLine("OK Windows peer T handshake accepts swapped sender/peer ids");
   int old=app.nonce;
   app.Send('M',12,5);app.Send('K',65,1);app.Queue(Frame('D'));
   app.Receive(Frame('Q',99,old),1024);
   if(!app.stop||app.ready||app.online)throw new Exception("quit not handled");
   app.ResetSession();
   if(app.stop||app.nonce!=old||app.peer!=0||app.online||app.ready||app.NextInput()!=null||app.bulk.Count!=0)throw new Exception("session not cleared");
   // File handshake with the wrong peer id and a quit frame from another session are ignored.
   app.Receive(Frame('T',app.nonce,99),1024);
   if(app.ready)throw new Exception("stale file handshake");
   app.Receive(Frame('H',app.nonce,99),1024);
   if(!app.online)throw new Exception("heartbeat not accepted");
   app.Receive(Frame('T',app.nonce,98),1024);
   if(app.ready)throw new Exception("wrong peer handshake accepted");
   app.Receive(Frame('T',app.nonce,99),1024);
   app.Receive(Frame('Q',99,app.nonce^1),1024);
   if(!app.ready||app.stop)throw new Exception("reconnect");
   Console.WriteLine("OK reconnect keeps session id, drops queued input and ignores stale frames");
   app.Receive(Frame('F',123,0,new byte[]{65}),1024);
   app.Receive(Frame('D',0,0,new byte[]{49}),1024);
   app.Receive(Frame('U'),1024);
   if(app.file!=null||File.Exists(app.partialPath))throw new Exception();
   Console.WriteLine("OK cancelled partial discarded");
   foreach(string name in new[]{"..","../outside","..\\outside","/absolute",""}){
    try{SafeLeaf(name);throw new Exception("Unsafe leaf accepted");}catch(InvalidDataException){}
   }
   app.FolderFrame('O',"目录");
   app.FolderFrame('O',"空目录");
   app.FolderFrame('Z',"");
   string outer=app.incoming.Peek();
   string orig=Path.Combine(outer,"样本.txt");
   File.WriteAllText(orig,"keep");
   if(app.Destination("样本.txt",false)!=Path.Combine(outer,"样本 (1).txt"))throw new Exception();
   app.Receive(Frame('F',3,0,new byte[]{65}),1024);
   app.Receive(Frame('U'),1024);
   if(app.incoming.Count>0||File.Exists(app.partialPath)||File.ReadAllText(orig)!="keep")throw new Exception();
   Directory.Delete(outer,true);
   Console.WriteLine("OK folder cancellation, duplicate names and traversal rejection");
   var items=new System.Collections.Specialized.StringCollection();
   items.Add(Path.GetFullPath("Test.cs"));
   var obj=new System.Windows.Forms.DataObject();obj.SetFileDropList(items);
   if(!obj.ContainsFileDropList()||obj.GetFileDropList()[0]!=items[0])throw new Exception();
    app.bindings[67|256]=86|(5<<8);
    app.MapKey(162,true);
    if((app.MapKey(67,true)>>8)!=(86|(5<<8)))throw new Exception();
    app.bindings.Clear();app.downKeys.Clear();app.nativeMode=false;app.trash=true;
    int[,] common={{67,86},{86,67},{88,88},{65,65},{83,83},{90,90},{70,70}};
    for(int i=0;i<common.GetLength(0);i++)app.bindings[common[i,0]|256]=common[i,1]|(5<<8);
    app.MapKey(162,true);
    for(int i=0;i<common.GetLength(0);i++){
     int outCode=app.MapKey(common[i,0],true);
     if((outCode>>8)!=(common[i,1]|(5<<8)))throw new Exception("common shortcut mapping");
     app.MapKey(common[i,0],false);
    }
    app.MapKey(162,false);
    app.bindings.Clear();
    app.downKeys.Clear();app.nativeMode=true;
   if(app.MapKey(46,true)!=3)throw new Exception();
    Console.WriteLine("OK Windows file drop, custom mapping and native mode");
    byte[] clip=Encoding.UTF8.GetBytes("双向剪贴板测试 · clipboard round-trip · "+new string('x',2400));
    app.txt.SetLength(0);
    for(int i=0;i<clip.Length;i+=1008){int n=Math.Min(1008,clip.Length-i);byte[] a=new byte[n];Buffer.BlockCopy(clip,i,a,0,n);app.Receive(Frame('C',i,i+n==clip.Length?1:0,a),1024);}
    if(!System.Linq.Enumerable.SequenceEqual(clip,app.txt.ToArray()))throw new Exception("clipboard text reassembly");
    Console.WriteLine("OK clipboard text multi-frame reassembly ("+clip.Length+" bytes)");
   for(int i=0;i<10000;i++)app.Send('M',1,-2);
   app.Send('B',513);app.Send('M',-5,2);
   byte[] move=app.NextInput();
   if(move[3]!='M'||BitConverter.ToInt32(move,4)!=10000||BitConverter.ToInt32(move,8)!=-20000||
      app.NextInput()[3]!='B'||BitConverter.ToInt32(app.NextInput(),4)!=-5||app.NextInput()!=null)throw new Exception();
   Console.WriteLine("OK motion sum and button order");
   foreach(int size in new[]{0,1,1008,1009,1048576}){
    byte[] a=new byte[size];new Random(size).NextBytes(a);
    app.Receive(Frame('F',size,0,System.Text.Encoding.UTF8.GetBytes("test.txt")),1024);
    for(int i=0;i<size;i+=1008){
     byte[] b=new byte[Math.Min(size-i,1008)];
     Array.Copy(a,i,b,0,b.Length);
     app.Receive(Frame('D',i/1008,0,b),1024);
    }
    using(SHA256 sha=SHA256.Create())app.Receive(Frame('E',0,0,sha.ComputeHash(a)),1024);
    if(!System.Linq.Enumerable.SequenceEqual(a,File.ReadAllBytes(app.target)))throw new Exception();
    File.Delete(app.target); Console.WriteLine("OK "+size);
   }
   app.Receive(Frame('F',0,0,new byte[]{65}),1024);
   try{app.Receive(Frame('E',0,0,new byte[32]),1024);throw new Exception();}
   catch(InvalidDataException){app.Cleanup();}
   Directory.Delete(app.inbox);Console.WriteLine("OK bad digest rejected");
   byte[] hb=LinkProtocol.Heartbeat('H',0x12345678,0x87654321,true,true,true,false,"测试设备");
   uint id,peer;byte ver,caps;string pname;
   if(!LinkProtocol.ParseHeartbeat(hb,hb[12],out id,out peer,out ver,out caps,out pname)||
      id!=0x12345678||peer!=0x87654321||ver!=2||pname!="测试设备")throw new Exception("heartbeat v2 round-trip");
   if(LinkProtocol.Coordinate(9,3,"a","b")!=true||LinkProtocol.Coordinate(3,9,"a","b")!=false||
      LinkProtocol.Coordinate(7,7,"z","a")!=true||LinkProtocol.Coordinate(7,7,"a","z")!=false)throw new Exception("coordinator election");
   app.role.Reset(9,"Windows");app.role.OnPeer(3,"Mac",2,caps);
   if(!app.role.PeerV2||!app.role.IsCoordinator)throw new Exception("role state");
   Console.WriteLine("OK peer heartbeat v2 and coordinator election");
   // Deterministic fuzz: random v2 IDs/capability combinations and names must
   // round-trip, while corrupt headers/version/name lengths are rejected
   // instead of indexing past the frame or misreading authorization bits.
   var fuzz=new Random(20261225);byte[] rnd=new byte[4];
   for(int fi=0;fi<250;fi++){
    fuzz.NextBytes(rnd);uint flid=BitConverter.ToUInt32(rnd,0);fuzz.NextBytes(rnd);uint fpid=BitConverter.ToUInt32(rnd,0);
    bool fa=fuzz.Next(2)==0,fb=fuzz.Next(2)==0,fc=fuzz.Next(2)==0,fd=fuzz.Next(2)==0;
    int fl=fuzz.Next(0,25);var chars=new char[fl];for(int fj=0;fj<fl;fj++)chars[fj]=(char)('a'+fuzz.Next(26));
    string fname=new string(chars);
    byte[] fhb=LinkProtocol.Heartbeat('H',flid,fpid,fa,fb,fc,fd,fname);
    uint oid,opeer;byte over,ocaps;string oname;
    if(!LinkProtocol.ParseHeartbeat(fhb,fhb[12],out oid,out opeer,out over,out ocaps,out oname)||
       oid!=flid||opeer!=fpid||over!=2||ocaps!=LinkProtocol.Capabilities(fa,fb,fc,fd)||oname!=fname)
     throw new Exception("heartbeat fuzz round-trip "+fi);
    if(((fhb[16]==1)!=fa)||((fhb[17]==1)!=fb))throw new Exception("heartbeat authorization bits "+fi);
    byte[] badHb=(byte[])fhb.Clone();badHb[0]=0;if(LinkProtocol.ParseHeartbeat(badHb,badHb[12],out oid,out opeer,out over,out ocaps,out oname))throw new Exception("bad heartbeat magic accepted");
    badHb=(byte[])fhb.Clone();badHb[18]=9;if(LinkProtocol.ParseHeartbeat(badHb,badHb[12],out oid,out opeer,out over,out ocaps,out oname))throw new Exception("bad heartbeat version accepted");
    badHb=(byte[])fhb.Clone();if(badHb[12]>=5)badHb[20]=(byte)(badHb[12]-4);if(LinkProtocol.ParseHeartbeat(badHb,badHb[12],out oid,out opeer,out over,out ocaps,out oname))throw new Exception("overlong heartbeat name accepted");
   }
   byte[] longName=LinkProtocol.Heartbeat('H',1,2,true,true,true,true,new string('x',220));uint li,lp;byte lv,lc;string ln;
   if(!LinkProtocol.ParseHeartbeat(longName,longName[12],out li,out lp,out lv,out lc,out ln)||ln!="device")throw new Exception("oversized heartbeat name fallback");
   Console.WriteLine("OK randomized heartbeat round-trips and malformed rejection");
   double qx,qy;int ls;double sh;
   Bridge.SnapGrid(0.2,-0.5,out qx,out qy);if(qx!=0||qy!=-1)throw new Exception("grid snap 1");
   Bridge.SnapGrid(0.1,0.05,out qx,out qy);if(qx!=1||qy!=0)throw new Exception("grid snap centre falls back to right");
   Bridge.SnapGrid(-0.8,0.9,out qx,out qy);if(qx!=-1||qy!=1)throw new Exception("grid snap diagonal");
   Bridge.LayoutGeometry(1,-1,out ls,out sh);if(ls!=0||Math.Abs(sh+0.7)>1e-9)throw new Exception("geometry up-right");
   Bridge.LayoutGeometry(-1,1,out ls,out sh);if(ls!=1||Math.Abs(sh-0.7)>1e-9)throw new Exception("geometry down-left");
   Bridge.LayoutGeometry(0,-1,out ls,out sh);if(ls!=2||sh!=0)throw new Exception("geometry up");
   Bridge.LayoutGeometry(0,1,out ls,out sh);if(ls!=3||sh!=0)throw new Exception("geometry down");
   Bridge.LayoutGeometry(1,0,out ls,out sh);if(ls!=0||sh!=0)throw new Exception("geometry right");
   app.side=0;app.edgeShift=0.7;app.returnY=app.EntryCoord(1080,1920,new System.Drawing.Point(500,800));
   if(app.returnY!=Math.Round(800-0.7*1080))throw new Exception("entry coord shifts with layout offset");
   app.edgeShift=0;
   Console.WriteLine("OK 3x3 layout snap, edge geometry and entry offset");
   // Transfer task model: progress, speed text, receive verification, retry metadata.
   int tid=app.AddTask(delegate(TransferTask t){t.Kind="send";t.Name="演示.bin";t.Total=2048;t.Done=1024;t.Status="active";t.Speed=2048;});
   var snap=app.TaskSnapshots();
   Dictionary<string,object> row=null;foreach(var r in snap)if((int)r["id"]==tid)row=r;
   if(row==null||(string)row["name"]!="演示.bin"||Math.Abs((double)row["pct"]-50)>0.01||(string)row["speed"]!="2 KB/s"||!(bool)row["canCancel"])throw new Exception("send task snapshot");
   app.BeginReceiveTask("样本.bin",1000);
   app.TaskProgress(true,500,1000,4096,50);
   int rid=app.activeRecvTaskId;
   if(rid==0)throw new Exception("receive task missing");
   var rrecv=app.FindTask(rid);
   if(rrecv.Done!=500||(int)Math.Round(rrecv.Speed)!=4096)throw new Exception("receive progress");
   app.FinishReceiveTask(true,null);
   if(rrecv.Status!="done"||!rrecv.Verified||rrecv.Done!=1000)throw new Exception("receive verified state");
   app.BeginReceiveTask("坏文件.bin",10);int bad=app.activeRecvTaskId;app.FinishReceiveTask(false,"SHA-256 校验失败");
   if(app.FindTask(bad).Status!="failed")throw new Exception("receive failure state");
   if(Bridge.FormatSize(1536)!="2 KB"||Bridge.FormatSize(2*1024*1024)!="2.0 MB")throw new Exception("format size");
    lock(app.taskLock){app.tasks.Clear();}
    Console.WriteLine("OK transfer task queue, receive verification and formatting");
    // WebView2 has no Electron-style File.path; the dropped-file transport
    // must stay on the official additional-objects API so whole-window drops
    // actually reach Files() instead of silently sending an empty path list.
    string uiHtml=app.WebHtml();
    if(uiHtml.IndexOf("postMessageWithAdditionalObjects")<0||
       uiHtml.IndexOf("f[i].path")>=0||uiHtml.IndexOf("File.path")<0)
     throw new Exception("WebView2 drop transport is not wired to additional objects");
    Console.WriteLine("OK WebView2 drag-drop uses additional objects (no File.path dependency)");
    if(uiHtml.IndexOf("id=\"linkGuide\"")<0||uiHtml.IndexOf("LINK_GUIDE")<0||
       uiHtml.IndexOf("driver-missing")<0||uiHtml.IndexOf("updateGuide(s)")<0||
       uiHtml.IndexOf("peer-auth")<0)
     throw new Exception("wired-link onboarding guide missing");
    Console.WriteLine("OK wired-link guide is embedded with all connection states");
    if(uiHtml.IndexOf("Ctrl+1")<0||uiHtml.IndexOf("e.ctrlKey")<0||uiHtml.IndexOf("tabHints")<0||uiHtml.IndexOf("lastState.give")<0)
     throw new Exception("page keyboard shortcuts missing");
    Console.WriteLine("OK Ctrl+1..4 page shortcuts are embedded");
    if(uiHtml.IndexOf("等待对端连接后即可发送")>=0||uiHtml.IndexOf("加入发送队列")<0||
       uiHtml.IndexOf("taskOpen")<0||uiHtml.IndexOf("打开位置")<0||
       uiHtml.IndexOf("data-target=\"allowRemote\"")<0)
     throw new Exception("send entry points, open-location or remote-control action missing");
    Console.WriteLine("OK file send entry points queue while disconnected");
    if(uiHtml.IndexOf("data-set=\"sync\"")>=0||uiHtml.IndexOf("id=\"keymapBtn\"")>=0||
       uiHtml.IndexOf("id=\"capKeys\"")>=0||uiHtml.IndexOf("window.updateStatIcons")<0)
     throw new Exception("device page still duplicates stat icons or shortcut entry");
    Console.WriteLine("OK device page duplicates and shortcut row removed");
    if(uiHtml.IndexOf("id=\"keyBoard\"")<0||uiHtml.IndexOf("id=\"keySrcRec\"")<0||
       uiHtml.IndexOf("id=\"keyDstRec\"")<0||uiHtml.IndexOf("id=\"keyDstMods\"")<0||
       uiHtml.IndexOf("id=\"keyEditBtn\"")>=0||uiHtml.IndexOf("id=\"keyNativeSw\"")>=0||
       uiHtml.IndexOf("send('keyRecord'")<0||uiHtml.IndexOf("window.__keyRec")<0)
     throw new Exception("keys page visual mapping or chord recorder missing");
    Console.WriteLine("OK keys page has visual mapping board and chord recorder");
    if(Bridge.DataOps!="CFDEALJNGVUTOZ[]")throw new Exception("data-lane whitelist diverged from macOS");
    Console.WriteLine("OK data-lane opcode whitelist matches macOS");
    var otiProbe=OtiBridge.Probe();
    if(otiProbe==null||(otiProbe.Found&&(otiProbe.Drive.Length<2||otiProbe.RemoteState.Length==0)))
     throw new Exception("OTi 2213 probe result invalid");
    Console.WriteLine("OK OTi 2213 read-only probe returns cable/remote state safely");
    byte[] otiRaw=new byte[OtiBridge.MaxLinkFramesPerBlock*OtiBridge.LinkFrameSize];
    for(int i=0;i<otiRaw.Length;i++)otiRaw[i]=(byte)(i*31+7);
    byte[] otiBlock=OtiBridge.EncodeLinkBridgeBlock(otiRaw,42,17);
    if(otiBlock.Length!=65536||BitConverter.ToUInt32(otiBlock,0)!=42||BitConverter.ToUInt32(otiBlock,4)!=17||
       BitConverter.ToUInt32(otiBlock,12)!=1||otiBlock[20]!=OtiBridge.LinkBridgePayloadType)
     throw new Exception("OTi tunnel block header invalid");
    for(int i=0;i<20;i++)if(otiBlock[i]!=otiBlock[0xFFEC+i])throw new Exception("OTi tunnel mirror invalid");
    byte[] otiDecoded=OtiBridge.DecodeLinkBridgeBlock(otiBlock);
    if(otiDecoded==null||otiDecoded.Length!=otiRaw.Length)throw new Exception("OTi tunnel block did not round-trip");
    for(int i=0;i<otiRaw.Length;i++)if(otiRaw[i]!=otiDecoded[i])throw new Exception("OTi tunnel payload corrupted");
    byte[] otiCorrupt=(byte[])otiBlock.Clone();otiCorrupt[0xFFEC]^=0x55;
    if(OtiBridge.DecodeLinkBridgeBlock(new byte[65536])!=null||OtiBridge.DecodeLinkBridgeBlock(otiCorrupt)!=null)
     throw new Exception("OTi tunnel accepted empty/corrupt block");
    if(Bridge.OtiPollDelayMs(true)!=1||Bridge.OtiPollDelayMs(false)!=3)
     throw new Exception("OTi input polling delay changed unexpectedly");
    Console.WriteLine("OK OTi 2213 tunnel block round-trips and rejects foreign/corrupt blocks");
    // Software & driver deployment: assemble the peer setup folder from a fake
    // current build, copy it, and refuse a recursive copy into the package.
    string fakeSrc=Directory.CreateDirectory(Path.Combine(TestTemp(),"deploy-src-"+Guid.NewGuid().ToString("N"))).FullName;
    foreach(string n in Bridge.DeployRuntimeFiles)File.WriteAllText(Path.Combine(fakeSrc,n),"stub-"+n);
    Directory.CreateDirectory(Path.Combine(fakeSrc,"web"));File.WriteAllText(Path.Combine(fakeSrc,"web","index.html"),app.WebHtml());
    app.deploySource=fakeSrc;
    string depErr=app.PreparePeerSetup();
    if(depErr!=null)throw new Exception("prepare peer setup: "+depErr);
    string depDir=app.DeployDirectory();
    if(!File.Exists(Path.Combine(depDir,"LinkBridge.exe"))||!File.Exists(Path.Combine(depDir,"Microsoft.Web.WebView2.WinForms.dll"))||!File.Exists(Path.Combine(depDir,"web","index.html")))
     throw new Exception("peer setup runtime files missing");
    string depReadme=File.ReadAllText(Path.Combine(depDir,"README-对端安装.txt"));
    if(depReadme.IndexOf("LinkBridge")<0||depReadme.IndexOf("0EA0&PID_2213")<0||depReadme.IndexOf("WinUSB")<0||depReadme.IndexOf("第三方")<0)
     throw new Exception("peer setup readme missing driver/cable guidance");
    string depTarget=Directory.CreateDirectory(Path.Combine(TestTemp(),"deploy-target-"+Guid.NewGuid().ToString("N"))).FullName;
    string copyErr=app.CopyPeerSetup(depTarget);
    if(copyErr!=null||!File.Exists(Path.Combine(depTarget,"LinkBridge-Peer-Setup","LinkBridge.exe")))
     throw new Exception("copy peer setup failed: "+copyErr);
    if(app.CopyPeerSetup(depDir)==null)throw new Exception("recursive deployment copy accepted");
    app.deploySource=null;
    Console.WriteLine("OK peer deployment package prepared, copied and guarded");
    app.allowRemote=true;app.SaveSettings();app.allowRemote=false;app.LoadSettings();
    if(!app.allowRemote)throw new Exception("allowRemote setting did not persist");
    app.allowRemote=false;app.SaveSettings();
    // Borderless window sizing and resize grips: a 125% scaled 1920x1080
    // desktop has only 1040 physical px of working height, less than the
    // 998 CSS-px design strip. Fit the first frame and keep all hit zones.
    var work=new System.Drawing.Rectangle(0,0,1920,1040);
    var fit=Bridge.FitWindowToWorkingArea(work,new System.Drawing.Size(611,1261),16,18,18);
    if(fit.Width!=611||fit.Height!=1024||fit.Left<work.Left||fit.Top<work.Top||fit.Right>work.Right||fit.Bottom>work.Bottom||fit.Bottom!=work.Bottom)
     throw new Exception("window fit on 1080p working area");
    var smallWork=new System.Drawing.Rectangle(0,0,1366,728);
    var smallFit=Bridge.FitWindowToWorkingArea(smallWork,new System.Drawing.Size(490,1010),16,18,18);
    if(smallFit.Width!=490||smallFit.Height!=712||smallFit.Right>smallWork.Right||smallFit.Bottom>smallWork.Bottom)
     throw new Exception("window fit on small laptop");
    if(Bridge.ResizeHitTest(611,1024,0,500,6)!=10||Bridge.ResizeHitTest(611,1024,605,500,6)!=11||
       Bridge.ResizeHitTest(611,1024,300,0,6)!=12||Bridge.ResizeHitTest(611,1024,300,1020,6)!=15||
       Bridge.ResizeHitTest(611,1024,0,0,6)!=13||Bridge.ResizeHitTest(611,1024,610,0,6)!=14||
       Bridge.ResizeHitTest(611,1024,0,1023,6)!=16||Bridge.ResizeHitTest(611,1024,610,1023,6)!=17||
       Bridge.ResizeHitTest(611,1024,300,500,6)!=0||Bridge.ResizeHitTest(611,1024,-1,500,6)!=0)
     throw new Exception("borderless resize hit-testing");
    Console.WriteLine("OK window fits small working areas and has 8 resize hit zones");
    if(Bridge.LinkIssueFor(true,true,true,false,false,true,false,false)!="ready"||
       Bridge.LinkIssueFor(false,false,false,true,true,true,false,false)!="occupied"||
       Bridge.LinkIssueFor(false,false,false,true,false,true,true,false)!="driver-missing"||
       Bridge.LinkIssueFor(false,false,false,false,false,true,false,true)!="multiple-cables"||
       Bridge.LinkIssueFor(true,false,false,false,false,true,false,false)!="waiting-peer"||
       Bridge.LinkIssueFor(true,true,false,false,false,true,false,false)!="handshaking"||
       Bridge.LinkIssueFor(false,false,false,false,false,false,false,false)!="no-device"||
       Bridge.LinkIssueFor(false,false,false,false,false,false,false,false,true)!="oti-2213"||
       Bridge.LinkIssueFor(false,false,false,true,false,false,false,false)!="recovering")
     throw new Exception("wired-link diagnosis priority");
    Console.WriteLine("OK wired-link issues distinguish cable, driver, occupancy, multi-cable and handshake");
    lock(app.taskLock){
     app.tasks.Clear();
     app.AddTask(delegate(TransferTask t){t.Kind="send";t.Name="a";t.Status="active";});
     app.AddTask(delegate(TransferTask t){t.Kind="recv";t.Name="b";t.Status="queued";});
     app.AddTask(delegate(TransferTask t){t.Kind="send";t.Name="c";t.Status="done";});
    }
    if(app.ActiveTransferCount()!=2||Bridge.ExitTransferWarning(2).IndexOf("2 个传输任务")<0||Bridge.ExitTransferWarning(2).IndexOf("下次启动后恢复")<0)
     throw new Exception("active-transfer exit warning");
    lock(app.taskLock){app.tasks.Clear();}
    Console.WriteLine("OK exit warning counts only in-flight transfers");
    // Offline send queue: local files can be queued before the cable/peer is
    // ready, must not touch the USB lane yet, and start in order once ready.
    app.ResetSession();
    lock(app.taskLock){app.tasks.Clear();}
    string offFile=Path.Combine(TestTemp(),"offline-queue-"+Guid.NewGuid().ToString("N")+".txt");
    File.WriteAllText(offFile,"hello wired queue");
    app.Files(new[]{offFile});
    int offId=0;
    lock(app.taskLock){foreach(var t in app.tasks)if(t.Kind=="send"&&t.Paths!=null&&t.Paths.Length==1&&t.Paths[0]==offFile)offId=t.Id;}
    if(offId==0)throw new Exception("offline send was not queued");
    TransferTask offTask=app.FindTask(offId);
    if(offTask.Status!="queued"||offTask.Detail.IndexOf("等待连接后发送")<0||app.busy||app.bulk.Count!=0)
     throw new Exception("offline task started before link ready");
    string queueFile=Path.Combine(app.prefs,"queue.txt");
    if(!File.Exists(queueFile)||File.ReadAllText(queueFile).IndexOf(offFile)<0)
     throw new Exception("offline task was not persisted to queue.txt");
    Console.WriteLine("OK local file queues while disconnected without touching USB lane");
    // Simulate an app restart: in-memory tasks disappear, disk queue survives
    // and RestoreSendQueue must rebuild one queued task (skipping a missing path).
    lock(app.taskLock){app.tasks.Clear();}
    File.AppendAllText(queueFile,Path.Combine(app.prefs,"missing-file.tmp")+"\n");
    app.RestoreSendQueue();
    int restoredCount=0;offId=0;
    lock(app.taskLock){foreach(var t in app.tasks)if(t.Kind=="send"&&t.Paths!=null&&t.Paths.Length==1&&t.Paths[0]==offFile){restoredCount++;offId=t.Id;offTask=t;}}
    if(restoredCount!=1||offTask.Status!="queued"||offTask.Detail.IndexOf("上次未发送")<0)
     throw new Exception("saved local queue not restored correctly");
    if(File.ReadAllText(queueFile).IndexOf("missing-file.tmp")>=0)throw new Exception("missing queue path was not pruned");
    Console.WriteLine("OK persisted local queue restores after restart and prunes missing paths");
    app.online=true;app.ready=true;app.StartSendWorker();
    for(int i=0;i<300&&app.FindTask(offId).Status!="done";i++)Thread.Sleep(10);
    offTask=app.FindTask(offId);
    if(offTask.Status!="done"||!offTask.Verified)throw new Exception("queued send did not auto-start after ready: "+offTask.Status+" "+offTask.Detail);
    if(File.Exists(queueFile))throw new Exception("started/completed task was left in durable queue");
    bool offCanOpen=false;foreach(var taskSnap in app.TaskSnapshots())if((int)taskSnap["id"]==offId)offCanOpen=(bool)taskSnap["canOpen"];
    if(!offCanOpen)throw new Exception("completed local send does not expose open-location action");
    app.BeginReceiveTask("saved.bin",4,offFile);app.FinishReceiveTask(true,null);
    bool recvCanOpen=false;foreach(var taskSnap in app.TaskSnapshots())if((string)taskSnap["name"]=="saved.bin")recvCanOpen=(bool)taskSnap["canOpen"];
    if(!recvCanOpen)throw new Exception("completed received file does not expose open-location action");
    byte[] qf=null,qd=null,qe=null;
    bool gotF=app.bulk.TryTake(out qf,1000),gotD=gotF&&app.bulk.TryTake(out qd,1000),gotE=gotD&&app.bulk.TryTake(out qe,1000);
    if(!gotF||!gotD||!gotE||qf[3]!='F'||qd[3]!='D'||qe[3]!='E')throw new Exception("queued send did not emit F/D/E frames");
    for(int i=0;i<100&&Interlocked.CompareExchange(ref app.producers,0,0)>0;i++)Thread.Sleep(10);
    Console.WriteLine("OK queued local file starts when link becomes ready and emits F/D/E");
    app.ResetSession();lock(app.taskLock){app.tasks.Clear();}app.PersistSendQueue();
    int failedId=app.AddTask(delegate(TransferTask t){t.Kind="send";t.Paths=new[]{offFile};t.Scope=null;t.Status="failed";t.Name="retry-me.txt";t.Detail="连接已断开";});
    app.RetryTransferTask(failedId);
    bool retryQueued=false;
    lock(app.taskLock){foreach(var t in app.tasks)if(t.Kind=="send"&&t.Status=="queued"&&t.Name=="retry-me.txt"&&t.Detail.IndexOf("重试 · 等待连接后发送")>=0)retryQueued=true;}
    if(!retryQueued||app.bulk.Count!=0)throw new Exception("offline retry was not queued for later");
    Console.WriteLine("OK failed send can be retried into the offline queue");
    // Link reset keeps only unstarted local sends. Already active work,
    // clipboard replay and remote-scoped downloads must fail explicitly.
    app.ResetSession();
    lock(app.taskLock){app.tasks.Clear();}
    app.Files(new[]{offFile});
    int clipId=app.AddTask(delegate(TransferTask t){t.Kind="send";t.Clipboard=true;t.Status="queued";t.Paths=new[]{offFile};t.Scope=null;t.Name="clip-old";});
    int scopedId=app.AddTask(delegate(TransferTask t){t.Kind="send";t.Status="queued";t.Paths=new[]{offFile};t.Scope="D:\\share";t.Name="scoped-old";});
    int activeId=app.AddTask(delegate(TransferTask t){t.Kind="send";t.Status="active";t.Paths=new[]{offFile};t.Name="active-old";});
    int recvId=app.AddTask(delegate(TransferTask t){t.Kind="recv";t.Status="active";t.Name="incoming.bin";});
    app.ResetSession();
    TransferTask keepTask=null,clipTask=null,scopedTask=null,activeTask=null,recvTask=null;
    lock(app.taskLock){foreach(var t in app.tasks){
     if(t.Kind=="send"&&t.Status=="queued"&&t.Scope==null&&!t.Clipboard)keepTask=t;
     else if(t.Id==clipId)clipTask=t;else if(t.Id==scopedId)scopedTask=t;else if(t.Id==activeId)activeTask=t;else if(t.Id==recvId)recvTask=t;
    }}
    if(keepTask==null||keepTask.Status!="queued"||keepTask.Detail.IndexOf("继续发送")<0)throw new Exception("link reset dropped unstarted local queue");
    if(clipTask.Status!="failed"||scopedTask.Status!="failed"||activeTask.Status!="failed"||recvTask.Status!="failed")
     throw new Exception("link reset replayed clipboard/scoped or kept active work alive");
    if(app.ActiveTransferCount()!=1)throw new Exception("in-flight count after reset");
    Console.WriteLine("OK link reset keeps unstarted local queue, fails active/clipboard/scoped transfers");
    app.ResetSession();lock(app.taskLock){app.tasks.Clear();}app.PersistSendQueue();try{File.Delete(offFile);}catch{}
    // v2 peer re-handshake during handshake window: new peer ids are adopted,
   // stale queued heartbeats from a previous attempt don't fail the session.
   app.ResetSession();
   byte[] hb1=LinkProtocol.Heartbeat('H',0x1111,(uint)app.nonce,true,true,true,true,"Mac");
   byte[] hb2=LinkProtocol.Heartbeat('H',0x2222,(uint)app.nonce,true,true,true,true,"Mac");
   app.Receive(hb1,1024);
   if(!app.online||app.peer!=0x1111)throw new Exception("v2 heartbeat not accepted");
   app.Receive(hb2,1024);
   if(!app.online||app.peer!=0x2222||app.ready)throw new Exception("v2 peer re-handshake not adopted");
   app.Receive(hb1,1024);
   if(app.peer!=0x1111)throw new Exception("v2 peer re-handshake reverse order");
   Console.WriteLine("OK v2 peer re-handshake adopts changed peer id while not ready");
   // The data-lane T handshake must not pile up while the cable is stalled:
   // at most one frame per second and never while a frame is still queued.
   app.ResetSession();
   long f=System.Diagnostics.Stopwatch.Frequency;
   app.Receive(Frame('H',app.nonce,99),1024);
   if(!app.ShouldSendHandshake(f))throw new Exception("handshake not offered");
   app.lastHandshake=f;
   if(app.ShouldSendHandshake(f+1)||app.ShouldSendHandshake(2*f-1))throw new Exception("handshake not throttled");
   if(!app.ShouldSendHandshake(2*f))throw new Exception("handshake not retried");
   app.Queue(Frame('T'));
   if(app.ShouldSendHandshake(3*f))throw new Exception("handshake queued on top of a stalled lane");
   Console.WriteLine("OK data-lane handshake throttled, no queue pile-up");
   // Permission bits live in the first two body bytes, independent of the
   // peer name length. A short name ("Mac", 8-byte body) used to be read as
   // unauthorized, blocking F9 and edge switching forever.
   app.ResetSession();
   uint pid=unchecked((uint)app.nonce)^0x5a5a5a5a;
   byte[] permit=LinkProtocol.Heartbeat('H',pid,(uint)app.nonce,true,true,true,true,"Mac");
   app.Receive(permit,1024);
   if(!app.online||!app.permitted||!app.peerFiles)throw new Exception("short-name v2 heartbeat drops permission bits");
   byte[] deny=LinkProtocol.Heartbeat('H',pid^0x11111111,(uint)app.nonce,false,false,true,false,"MacBook-Pro");
   app.Receive(deny,1024);
   if(app.permitted||app.peerFiles)throw new Exception("permission bits not cleared when peer denies");
   Console.WriteLine("OK v2 heartbeat permission bits independent of peer name length");
   // A v2 acceptance frame carries session ids, so it must not overwrite the
   // shared edge or the return slot chosen when the `1` request was sent.
   app.side=2;app.returnY=555;
   app.role.Reset(unchecked((uint)app.nonce),"Windows");
   app.role.OnPeer(3,"Mac",2,0);
   if(!app.role.BeginRequest(LinkDirection.ToPeer,InputStamp()))throw new Exception("control request not started");
   app.Receive(Frame('2',0x11110000,0x22222222),1024);
   if(app.side!=2||app.returnY!=555)throw new Exception("v2 accept frame overwrote layout with session ids");
   app.active=false;app.role.ClearControl();
   Console.WriteLine("OK v2 accept frame keeps shared edge and return slot");
   // Topology direction -> shared edge -> cursor anchor must agree for all four
   // sides; the anchor sits on that edge, never at the screen centre.
   var sr=new System.Drawing.Rectangle(0,0,1920,1080);
   int ds;double dsh;
   Bridge.LayoutGeometry(1,0,out ds,out dsh);
   var ar=Bridge.EntryAnchor(ds,sr,540);
   if(ds!=0||ar.X!=sr.Right-1-30||ar.Y!=540)throw new Exception("right edge anchor");
   Bridge.LayoutGeometry(-1,0,out ds,out dsh);
   var al=Bridge.EntryAnchor(ds,sr,540);
   if(ds!=1||al.X!=30||al.Y!=540)throw new Exception("left edge anchor");
   Bridge.LayoutGeometry(0,-1,out ds,out dsh);
   var at=Bridge.EntryAnchor(ds,sr,960);
   if(ds!=2||at.Y!=30||at.X!=960)throw new Exception("top edge anchor");
   Bridge.LayoutGeometry(0,1,out ds,out dsh);
   var ab=Bridge.EntryAnchor(ds,sr,960);
   if(ds!=3||ab.Y!=sr.Bottom-1-30||ab.X!=960)throw new Exception("bottom edge anchor");
   app.side=0;app.returnY=540;
   if(app.AnchorAlong(sr)!=540)throw new Exception("horizontal anchor along");
   app.side=2;app.returnY=540;
   if(app.AnchorAlong(sr)!=960)throw new Exception("vertical anchor along conversion");
   Console.WriteLine("OK topology direction matches shared-edge cursor anchor (4 sides)");
   app.ResetSession();app.ready=true;app.online=true;app.permitted=true;app.allowRemote=true;
   app.role.Reset(unchecked((uint)app.nonce),"Windows");app.role.OnPeer(99,"LINK_VEST",2,15);
   app.reverseTestWidth=1920;app.reverseTestHeight=1080;app.reverseWarpSink=delegate(int x,int y){};
   app.otiCable=true;app.cableLink="OTi 2213";app.side=2;
   app.Receive(Frame('1',(1<<16)|1080,540),1024);
   byte[] acc=app.NextInput();
   if(!app.reverseControl||acc==null||acc[3]!='2')throw new Exception("OTi Windows control request not accepted");
   Console.WriteLine("OK OTi Windows control request decodes side/height and accepts");
   app.ReverseAbort(false,false);app.otiCable=false;app.cableLink="USB";app.allowRemote=false;
  }
 }

}
