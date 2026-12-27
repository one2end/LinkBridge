using System;
using System.IO;
using System.Drawing;
using System.ComponentModel;
using System.Windows.Forms;
using System.Text;
using System.Threading;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32;

partial class Bridge:Form {
 protected override CreateParams CreateParams{
  get{var cp=base.CreateParams;cp.ClassStyle|=0x20000;return cp;} // CS_DROPSHADOW for the borderless strip
 }
 [DllImport("winusb.dll",SetLastError=true)] static extern bool WinUsb_ReadPipe(IntPtr h,byte ep,byte[] data,int n,out int count,IntPtr ov);
 [DllImport("winusb.dll",SetLastError=true)] static extern bool WinUsb_WritePipe(IntPtr h,byte ep,byte[] data,int n,out int count,IntPtr ov);
 [DllImport("winusb.dll",SetLastError=true)] static extern bool WinUsb_SetPipePolicy(IntPtr h,byte ep,int policy,int size,ref int value);
 [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
 delegate IntPtr Hook(int code,IntPtr msg,IntPtr data);
 [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id,Hook hook,IntPtr mod,int thread);
 [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
 [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h,int code,IntPtr msg,IntPtr data);
 [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);
 [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
 [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h,int id,uint mods,uint key);
 [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h,int id);
 Hook keyboard,mouse;
 IntPtr kh,mh;
 byte input,output;
 volatile bool stop,online,closing;
 readonly AutoResetEvent retryNow=new AutoResetEvent(false);
 int producers,faulted;
 bool recovering;
 string lastFault="";
 volatile int retryCount;
 long noticeUntil;
 long handshakeStarted,lastHandshake;
 volatile string cableLink="USB";
 volatile bool deviceSeen,driverMissing,multipleCables,hotkeyAvailable;
 volatile bool otiCable;
 volatile string otiDrive="",otiRemoteState="";
 volatile int otiFunctionType;
 volatile bool active;
 bool busy;
 long edgeBlockedUntil;
 int forwardEpoch;
 int forwardMSamples;
 bool keyRecording,keyRecCaptured;
 int keyRecStartedTick;
 readonly HashSet<int> keyRecDown=new HashSet<int>();
 static Rectangle InputScreen(){return Screen.PrimaryScreen.Bounds;}
 static long InputStamp(){return System.Diagnostics.Stopwatch.GetTimestamp();}
 void BlockEdge(){
  lastSample=null;
  edgeBlockedUntil=InputStamp()+System.Diagnostics.Stopwatch.Frequency/4;
 }
 bool EdgeAllowed(){return InputStamp()>=edgeBlockedUntil;}
 bool ShouldSendHandshake(long stamp){
  return online&&!ready&&stamp-lastHandshake>=System.Diagnostics.Stopwatch.Frequency&&bulk.Count==0;
 }
 bool ForwardCursorSafe(){
  Point p;
  return ready&&online&&permitted&&!stop&&!reverseControl&&GetCursorPos(out p)&&p==center;
 }
 bool ParkForwardCursor(){
  if(!ready||!online||!permitted||stop||reverseControl)return false;
  Point p;
  for(int i=0;i<20;i++){
   Cursor.Position=center;
   if(GetCursorPos(out p)&&p==center)return true;
   Thread.Sleep(1);
  }
  return false;
 }
 // While forwarding relative motion the local cursor is parked on the shared
 // edge: that is where it visually leaves this screen. Using the screen centre
 // made entry look unrelated to the topology for every direction.
 const int AnchorInset=30;
 internal static Point EntryAnchor(int side,Rectangle r,int along){
  int x=r.Left+r.Width/2,y=r.Top+r.Height/2;
  if(side==0)x=r.Right-1-AnchorInset;
  else if(side==1)x=r.Left+AnchorInset;
  else if(side==2)y=r.Top+AnchorInset;
  else y=r.Bottom-1-AnchorInset;
  if(side<2)y=r.Top+Math.Max(AnchorInset,Math.Min(r.Height-1-AnchorInset,along));
  else x=r.Left+Math.Max(AnchorInset,Math.Min(r.Width-1-AnchorInset,along));
  return new Point(x,y);
 }
 // returnY is stored in the legacy height-normalised coordinate; convert it to
 // pixels along the shared edge before parking the cursor.
 int AnchorAlong(Rectangle r){
  return side<2?returnY:(int)(returnY*(double)(r.Width-1)/Math.Max(1,r.Height-1));
 }
 void LoseForwardCapture(string why=""){
  Point p;GetCursorPos(out p);
  Trace("forward capture lost why="+why+" cursor="+p.X+","+p.Y+" center="+center.X+","+center.Y+" ready="+ready+" online="+online+" permitted="+permitted+" reverse="+reverseControl+" active="+active);
  captureLosses++;Release();
  UI(delegate{LinkNotice("鼠标位置已改变，已停止向对端转发输入",true);});
 }

 readonly List<string> sendFilesOnce=new List<string>();bool sendFileDone;
 int nonce=Guid.NewGuid().GetHashCode();
 readonly LinkRoleState role=new LinkRoleState();
 volatile int peer;
 long last;
 uint clip;
 Point center;
 readonly System.Collections.Generic.Queue<byte[]> urgent=new System.Collections.Generic.Queue<byte[]>();
  int dx,dy;
 readonly NumericUpDown gain=new NumericUpDown(){Minimum=25,Maximum=300,Increment=5,Value=100};
 int returnY;
 int side;
 volatile bool permitted,peerFiles;
 System.Collections.Specialized.StringCollection copied;
 int filePreference=-1;
 NotifyIcon tray;
 void RestorePanel(){Show();WindowState=FormWindowState.Normal;Activate();}
 void DesktopUI(){
  var menu=new ContextMenuStrip();
  menu.Items.Add("显示 LinkBridge",null,delegate{RestorePanel();});
  menu.Items.Add("退出共享",null,delegate{Close();});
  tray=new NotifyIcon(){Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath),Text="LinkBridge",ContextMenuStrip=menu,Visible=true};
  tray.DoubleClick+=delegate{RestorePanel();};
  Resize+=delegate{if(WindowState==FormWindowState.Minimized)Hide();};
  FormClosed+=delegate{tray.Visible=false;tray.Dispose();menu.Dispose();};
 }
 BlockingCollection<byte[]> bulk=new BlockingCollection<byte[]>(256);
 AutoResetEvent wake=new AutoResetEvent(false);
 readonly ManualResetEvent goodbye=new ManualResetEvent(false);
 Label state=new Label(), info=new Label();
 CheckBox sync=new CheckBox(),edge=new CheckBox();
 string inbox=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"LinkBridge");
 FileStream file;
 SHA256 hash;
 string target,partialPath;
 long left,totalIn;
 int part;
 MemoryStream txt=new MemoryStream();
 internal static byte[] Frame(char op,int x=0,int y=0,byte[] body=null,int n=-1){
  byte[] b=new byte[1024]; b[0]=76;b[1]=66;b[2]=53;b[3]=(byte)op;
  if(n<0)n=body==null?0:body.Length;
  if(n>1008)throw new InvalidDataException();
  Buffer.BlockCopy(new int[]{x,y,n},0,b,4,12);
  if(n>0)Buffer.BlockCopy(body,0,b,16,n);
  return b;
 }
 void FlushMotion(){
  if(dx==0&&dy==0)return;
  urgent.Enqueue(Frame('M',dx,dy));dx=dy=0;
 }
 void Send(char op,int x=0,int y=0){
  lock(urgent){
   if(op=='M'){dx+=x;dy+=y;}
   else{FlushMotion();urgent.Enqueue(Frame(op,x,y));}
  }
  wake.Set();
 }
 void SendOtiTEcho(){
  // A T echo carries a one-byte body so it is never itself echoed (avoids a
  // ping-pong loop while still allowing a ready peer to answer a reconnecting
  // peer's fresh T request).
  byte[] f=Frame('T',nonce,peer,new byte[]{1});
  lock(urgent){FlushMotion();urgent.Enqueue(f);}
  wake.Set();
 }
 byte[] NextInput(){
  lock(urgent){
   if(urgent.Count==0)FlushMotion();
   return urgent.Count==0?null:urgent.Dequeue();
  }
 }
 void Queue(byte[] b){
  while(!stop && online){if(bulk.TryAdd(b,100)){wake.Set();return;}}
  throw new IOException("Disconnected");
 }
 void UI(Action a){if(!IsDisposed && IsHandleCreated)BeginInvoke(a);}
 void Note(string s){Trace("NOTE "+s);UI(delegate{
  if(stop||recovering||System.Diagnostics.Stopwatch.GetTimestamp()<noticeUntil)return;
  info.Text=s;
#if !INTEGRATION
  if(tips.Checked&&!stop&&!IsDisposed){if(toast==null)toast=new Toast(){Font=Font};toast.Notify(s);}
  WebToast(s);
#endif
 });}
 void Work(ThreadStart action){
  if(stop||closing)return;
  Interlocked.Increment(ref producers);
  new Thread(delegate(){
   try{if(!stop&&!closing)action();}
   finally{Interlocked.Decrement(ref producers);}
  }){IsBackground=true}.Start();
 }
 void LinkNotice(string text,bool warning){
  noticeUntil=System.Diagnostics.Stopwatch.GetTimestamp()+3*System.Diagnostics.Stopwatch.Frequency;
  info.Visible=true;info.Text=text;
#if !INTEGRATION
  if(toast==null)toast=new Toast(){Font=Font};
  toast.Notify(text,warning?5200:3200,warning);
  WebToast(text);
#endif
 }
 void Fail(string msg){
  if(closing||Interlocked.Exchange(ref faulted,1)!=0)return;
  Trace("Fail: "+msg);
  stop=true;online=ready=cableOpen=false;cancelSend=true;wake.Set();
  if(!IsHandleCreated||!InvokeRequired)ReverseAbort(false,false);
  UI(delegate{
   if(closing)return;
   ReverseAbort(false,false);
   FailPendingTransfers("连接中断，可重试");
   Release();remoteList.Items.Clear();location.Text="连接已中断";meter.Value=0;progressText.Text="";
   lastFault=DateTime.Now.ToString("HH:mm:ss")+"  "+msg;
   bool first=!recovering;
   recovering=true;
   state.Text="连接中断 · 正在恢复";
   if(first)LinkNotice(msg+" · 正在自动重连",true);
  });
 }
 void ResetSession(){
  // Both USB readers, writers and file producers have exited before this point.
  lock(urgent){urgent.Clear();dx=dy=0;}
  byte[] stale;while(bulk.TryTake(out stale)){}
  incoming.Clear();copied=null;txt.SetLength(0);
  trail.Clear();grants.Clear();ids.Clear();request++;generation++;
  busy=announced=active=permitted=peerFiles=cancelSend=online=ready=cableOpen=false;
  FailPendingTransfers("连接已断开，可重试");
  lock(taskLock){sendWorkerActive=false;activeSendTask=null;activeSendTaskId=0;activeRecvTaskId=0;}
  downKeys.Clear();filePreference=-1;lastSample=null;
  // Keep our session id stable across USB reconnects in the same process:/n  // stale H frames still queued in the cable then carry the current id
  // instead of looking like a brand new Windows session to the peer.
  peer=0;last=0;handshakeStarted=0;lastHandshake=0;
  role.Reset(unchecked((uint)nonce),Environment.MachineName);
  goodbye.Reset();faulted=0;stop=closing;
 }
 void ConnectionLoop(){
  while(!closing){
   bool opened=false;
   try{Cable.Run(delegate(IntPtr h){if(!closing){opened=true;Connect(h);}});}
   catch(Exception e){
    if(closing)return;
    if(opened)Fail(e.Message);
    else{
     occupied=e.Message.IndexOf("CreateFile",StringComparison.OrdinalIgnoreCase)>=0;
     multipleCables=e.Message.IndexOf("Multiple matching cables",StringComparison.OrdinalIgnoreCase)>=0;
     driverMissing=false;
     try{deviceSeen=occupied||multipleCables||Cable.PhysicalDevicePresent();}catch{deviceSeen=occupied||multipleCables;}
     // If Windows sees the composite device but Cable.Run could not open the
     // WinUSB interface, the cable/driver state is actionable rather than
     // "no cable". Interface-list errors or WinUsb_Initialize failures count.
     if(!occupied&&!multipleCables&&(deviceSeen||e.Message.IndexOf("Interface",StringComparison.OrdinalIgnoreCase)>=0||e.Message.IndexOf("WinUsb",StringComparison.OrdinalIgnoreCase)>=0))driverMissing=true;
     // The other supported OTi cable class (0EA0:2213) is a HID + USB Mass
     // Storage bridge, not a WinUSB interface. Probe it read-only so the UI can
     // distinguish "nothing is wired" from "this specific cable needs its own
     // bridge path/software". No driver is installed or changed here.
     OtiBridge.ProbeResult oti=null;
     if(!occupied&&!multipleCables&&!deviceSeen)oti=OtiBridge.Probe();
     otiCable=oti!=null&&oti.Found;
     if(otiCable){otiDrive=oti.Drive;otiRemoteState=oti.RemoteState;otiFunctionType=oti.FunctionType;}
     else{otiDrive="";otiRemoteState="";otiFunctionType=0;}
     string msg=occupied?"接口被占用 · 请退出原厂程序":multipleCables?"检测到多根对拷线 · 请只保留一根":otiCable?"已识别 OTi 2213 对拷线 · 正在打开桥接":driverMissing?"已识别对拷线 · 驱动接口未就绪":"未检测到对拷线 · 自动重试中";
     Trace("link scan: "+msg+" ("+e.Message+") oti="+otiCable+" remote="+otiRemoteState+" drive="+otiDrive);
     UI(delegate{state.Text=msg;});
     // 2213 is a different transport. Once the probe found its virtual CD,
     // enter the private LinkBridge-over-OTi pump. It stays here waiting for
     // the peer app to come online instead of rescanning WinUSB every second.
     if(otiCable&&!closing&&!stop&&OtiConnect(otiDrive))opened=true;
    }
   }
   if(closing)return;
   if(opened){
    while(!closing&&Interlocked.CompareExchange(ref producers,0,0)>0)Thread.Sleep(25);
    if(closing)return;
    try{Invoke((Action)ResetSession);}catch(InvalidOperationException){return;}
   }
   if(closing)return;
   int delay=Math.Min(8,1<<Math.Min(3,retryCount++));
   retryNow.WaitOne(delay*1000);
  }
 }
 void Connect(IntPtr h){
  occupied=false;multipleCables=false;driverMissing=false;deviceSeen=true;cableOpen=true;
  otiCable=false;otiDrive="";otiRemoteState="";otiFunctionType=0;
  Trace("Connect: opened interface");
  cableLink=Cable.Generation(h);
  Trace("link "+cableLink);
  int t=600;
  foreach(byte ep in new byte[]{input,output,139,10})if(!WinUsb_SetPipePolicy(h,ep,3,4,ref t))throw new Win32Exception();
  UI(delegate{state.Text="已检测到对拷线 · 等待对端";});
  Thread writer=new Thread(delegate(){
   try{
    var heartbeat=System.Diagnostics.Stopwatch.StartNew();
    byte[] pending=null; int stalls=0;
    while(!stop){
     byte[] b=pending; pending=null; int n;
     if(b==null){
      // Heartbeats must survive modal UI, slow clipboard owners and file pickers.
      if(heartbeat.ElapsedMilliseconds>=300){
       b=LinkProtocol.Heartbeat('H',unchecked((uint)nonce),unchecked((uint)peer),
         true,true,sync.Checked,fileSync.Checked,Environment.MachineName);
       heartbeat.Restart();
      }else b=NextInput();
     }
     if(b==null){wake.WaitOne(100);continue;}
     if(!WinUsb_WritePipe(h,output,b,1024,out n,IntPtr.Zero)){
      int err=Marshal.GetLastWin32Error();
      if(err==121&&!stop){
       if(!online)continue;
       // A brief stall on endpoint 8 usually means the Mac reader is busy
       // (display wake, interface reopen, a scheduling hiccup). Retry the SAME
       // frame instead of tearing down both lanes. Four attempts stay below
       // the 5 s peer liveness timeout; a persistent stall still fails over.
       pending=b; stalls++;
       if(stalls==1||stalls>=4)Trace("input lane stalled, peer not draining ep8 x"+stalls);
       if(stalls>=4)throw new Win32Exception(err);
       Thread.Sleep(60);continue;
      }
      throw new Win32Exception(err);
     }
     stalls=0;
     if(n!=1024)throw new IOException("Short write");
     if(b[3]=='Q'){goodbye.Set();break;}
    }
   }catch(Exception e){Fail("键鼠通道写入失败 · "+e.Message);}
  }){IsBackground=true};
  Thread files=new Thread(delegate(){
   // ERROR_SEM_TIMEOUT (121) only means the peer has not drained endpoint 10
   // yet (its data reader is restarting, or the cable buffer is full). Tearing
   // down the whole connection here killed the healthy keyboard/mouse lane and
   // made both sides restart out of phase forever. Retry the SAME frame instead.
   try{
    byte[] pending=null;int stalls=0;
    while(!stop){
     byte[] b=pending;pending=null;
     if(b==null){if(!bulk.TryTake(out b,20))continue;if(b==null)continue;}
     int n;
     if(!WinUsb_WritePipe(h,10,b,1024,out n,IntPtr.Zero)){
      int err=Marshal.GetLastWin32Error();
      if(err==121&&!stop){
       pending=b;
       if(++stalls>=20)throw new Win32Exception(err); // ~13 s with no consumer: real fault
       if(stalls==1||stalls%5==0)Trace("data lane stalled, peer not draining ep10 x"+stalls);
       Thread.Sleep(60);continue;
      }
      throw new Win32Exception(err);
     }
     if(n!=1024)throw new IOException("Short data write");
     stalls=0;
    }
   }catch(Exception e){Fail("文件通道写入失败 · "+e.Message);}
  }){IsBackground=true};
  Thread reader=new Thread(delegate(){
   try{ReadLane(h,139);}catch(Exception e){Fail("文件通道读取失败 · "+e.Message);}
  }){IsBackground=true};
  writer.Start();files.Start();reader.Start();
  Trace("Connect: writer/files/reader started");
  // Keep the host awake while the USB session is open; idle sleep powers the
  // port down and makes the peer see a lane timeout/reconnect cycle. Display
  // sleep is still allowed and manual sleep still disconnects.
  const uint ES_CONTINUOUS=0x80000000,ES_SYSTEM_REQUIRED=0x00000001;
  if(SetThreadExecutionState(ES_CONTINUOUS|ES_SYSTEM_REQUIRED)!=0)Trace("system sleep assertion on");
  try{
   ReadLane(h,input);
  }catch(Exception e){Fail("键鼠通道读取失败 · "+e.Message);
  }finally{stop=true;wake.Set();writer.Join();files.Join();reader.Join();Cleanup();
   SetThreadExecutionState(ES_CONTINUOUS);Trace("system sleep assertion off");
  }
 }
 void ReadLane(IntPtr h,byte ep){
   byte[] b=new byte[1024];
   while(!stop){
    int n;
    if(!WinUsb_ReadPipe(h,ep,b,1024,out n,IntPtr.Zero)){
     int err=Marshal.GetLastWin32Error();if(err==121)continue;throw new Win32Exception(err);
    }
    if(stop)return;
    if(n==0)continue;
    if(n!=1024||b[0]!=76||b[1]!=66||b[2]!=53){if(!online)continue;throw new InvalidDataException("需要两端均使用 LB5");}
    if((DataOps.IndexOf((char)b[3])>=0)!=(ep==139))throw new InvalidDataException("Unexpected endpoint");
    if(ep==input&&IsReverseInputOp((char)b[3])){
     DispatchReverse((char)b[3],BitConverter.ToInt32(b,4),BitConverter.ToInt32(b,8),BitConverter.ToInt32(b,12));
    }else Receive(b,n);
   }
 }
 void Cleanup(){
  if(file!=null){
   MarkActiveReceive("failed","接收中断");
   file.Dispose();File.Delete(partialPath);file=null;
  }
  if(hash!=null){hash.Dispose();hash=null;}
 }
 void Receive(byte[] b,int n){
  int x=BitConverter.ToInt32(b,4),y=BitConverter.ToInt32(b,8),len=BitConverter.ToInt32(b,12);
  if(n!=1024||b[0]!=76||b[1]!=66||b[2]!=53||len<0||len>1008)throw new InvalidDataException("Invalid USB frame");
  char op=(char)b[3];
#if INTEGRATION
  if(op=='Y'){CheckPing(x);return;}
#endif
  if(op=='Q'&&online&&x==peer&&y==nonce){Fail("对端已退出，等待对端启动");return;}
  if(op=='P'&&x==nonce){
   if(online&&y!=peer){
    if(ready){Fail("对端正在重新建立连接");return;}
    peer=y;handshakeStarted=0;role.OnLegacy();
   }else if(!online)peer=y;
   return;
  }
  if(op=='H'){
   uint pid,cpeer;byte ver,caps;string pname;
   if(LinkProtocol.ParseHeartbeat(b,len,out pid,out cpeer,out ver,out caps,out pname)){
    // A v2 echo of our own id is the old reply path; ignore it when both
    // sides already advertise version 2 and send heartbeats independently.
    if(pid==unchecked((uint)nonce))return;
    // The v2 heartbeat body is 5 + UTF-8 name bytes; permission bits are its
    // first two bytes (frame offsets 16/17). Never gate them on name length:
    // short peer names used to make Windows think the Mac was unauthorized.
    permitted=len>=1&&b[16]==1;peerFiles=len>=2&&b[17]==1;
    if(peer!=0&&pid!=(uint)peer){
     // While still handshaking, a changed peer id is usually stale queued
     // traffic from a peer reconnect. Adopt the newest id instead of failing
     // the whole USB session in a loop; once ready, a change is a real restart.
     if(ready){Fail("对端会话已变更");return;}
     Trace("H2 peer re-handshake old="+peer+" new="+pid);
     peer=x;handshakeStarted=0;role.OnPeer(pid,pname,ver,caps);
     Interlocked.Exchange(ref last,System.Diagnostics.Stopwatch.GetTimestamp());online=true;return;
    }
    peer=x;role.OnPeer(pid,pname,ver,caps);
    Interlocked.Exchange(ref last,System.Diagnostics.Stopwatch.GetTimestamp());online=true;return;
   }
   if(x==nonce){
    Trace("H x="+x+" nonce="+nonce+" y="+y+" peer="+peer+" len="+len);
    permitted=len>=1&&b[16]==1;peerFiles=len>=2&&b[17]==1;
    if(peer!=0&&peer!=y){
     if(ready)throw new IOException("对端已重新启动");
     Trace("H1 peer re-handshake old="+peer+" new="+y);
     handshakeStarted=0;
    }
    peer=y;role.OnLegacy();
    Interlocked.Exchange(ref last,System.Diagnostics.Stopwatch.GetTimestamp());online=true;return;
   }
   return;
  }
  if(!online)return;
  if(op=='S'){
   if(len==0&&x>=25&&x<=300){lock(reverseLock){reverseGainPercent=x;}Trace("reverse gain="+x);}
   return;
  }
  if(op=='1'){PeerWantsControl(x,y,len);return;}
  if(op=='2'){PeerAcceptedControl(x,y,len);return;}
  if(op=='3'){PeerReleasedControl(x,y,len);return;}
  // Windows -> Windows forward input (OTi 2213 tunnel). The accepting Windows
  // peer already entered reverseControl from the `1` request; map the source's
  // forward M/W/B/K frames onto the same local-injection primitives used for
  // reverse input instead of dropping them as Mac-only frames.
  if(reverseControl&&"MBWK".IndexOf(op)>=0){ForwardToReverse(op,x,y,len);return;}
  if(IsReverseInputOp(op)){ReverseFrame(op,x,y,len);return;}
  if(op=='['){copied=new System.Collections.Specialized.StringCollection();return;}
  if(op==']'){
   var items=copied;copied=null;
   Trace("clipboard recv files count="+(items!=null?items.Count:0));
   if(items!=null&&items.Count>0)UI(delegate{
    if(fileSync.Checked)try{Clipboard.SetFileDropList(items);clip=GetClipboardSequenceNumber();Note("文件已就绪 · 在资源管理器按 Ctrl+V");}
    catch(Exception){Note("剪贴板忙，文件已保存到收件箱");}
   });return;
  }
  if(op=='U')copied=null;
  if("LJNGVUT".IndexOf(op)>=0){BrowserFrame(op,x,y,b,len);return;}
  if(op=='R'){
   int epoch=Volatile.Read(ref forwardEpoch);
   UI(delegate{if(!active||epoch!=forwardEpoch)return;returnY=ReturnCoord(x,Screen.PrimaryScreen.Bounds.Width,Screen.PrimaryScreen.Bounds.Height);Release();});return;
  }
  if(op=='O'||op=='Z'){FolderFrame(op,Encoding.UTF8.GetString(b,16,len));return;}
  if(op=='C'){
   if(x==0)txt.SetLength(0);
   if(x!=txt.Length||x+len>1048576)throw new InvalidDataException();
   txt.Write(b,16,len);
   if(y==1){
    string s=Encoding.UTF8.GetString(txt.ToArray());
    Trace("clipboard recv text len="+s.Length);
    UI(delegate{if(sync.Checked && s.Length>0)try{Clipboard.SetText(s);clip=GetClipboardSequenceNumber();Note("已同步对端文本");}catch{info.Text="剪贴板忙";}});
   }
  }
  if(op=='F'){
   left=((long)y<<32)|(uint)x;part=0;
   if(file!=null||left<0)throw new InvalidDataException();
   string name=Encoding.UTF8.GetString(b,16,len);


   target=Destination(name,false);
   if(copied!=null&&incoming.Count==0)copied.Add(target);
   partialPath=Path.Combine(Path.GetDirectoryName(target),Guid.NewGuid().ToString("N")+".part");
   file=new FileStream(partialPath,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.SequentialScan);
   totalIn=left;hash=SHA256.Create();if(incoming.Count==0)Note("接收 "+name);
   BeginReceiveTask(name,left,target);
  }
  if(op=='D'){
   if(file==null||part++!=x||len>left)throw new InvalidDataException();
   file.Write(b,16,len);hash.TransformBlock(b,16,len,null,0);left-=len;
   if(part%256==0||left==0)Progress("接收",totalIn-left,totalIn);
  }
  if(op=='E'){
   if(file==null||left!=0||len!=32)throw new InvalidDataException();
   hash.TransformFinalBlock(new byte[0],0,0);
   if(BitConverter.ToString(hash.Hash)!=BitConverter.ToString(b,16,32)){
    MarkActiveReceive("failed","SHA-256 校验失败");
    throw new InvalidDataException("SHA256 mismatch");
   }
   file.Dispose();File.Move(partialPath,target);file=null;Cleanup();incomingCount++;FinishReceiveTask(true,null);
   if(incoming.Count==0){Data('A');Note("已保存并校验 "+target);}
  }
  if(op=='A')Note(x==1?"对端已保存文件夹":"对端已校验并保存文件");
 }
 // Unified control handshake. `1` asks, `2` accepts, `3` rejects or releases.
 // Legacy i/a/z/X/R frames stay on the old path.
 void PeerWantsControl(int x,int y,int len){
  if(len!=0)return;
  if(!allowRemote||!role.PeerV2||!ready||!permitted||active||reverseControl){Send('3');return;}
  if(role.Phase==LinkPhase.Requesting){
   if(role.IsCoordinator){Send('3');return;} // we win; keep our own request
   role.ClearControl();                      // we yield; the peer's 1/2 pair completes
  }
  if(cableLink=="OTi 2213"){
   // Windows peers encode `1` like Windows→Mac: x=(side<<16)|height and
   // y=pixel along that edge. ReverseFrame('i') expects (height, ratio 0..1e6).
   int h=x&65535;
   if(h<1||y<0||y>=h){Send('3');return;}
   int ratio=(int)Math.Round(1000000.0*y/Math.Max(1,h-1));
   ratio=Math.Max(0,Math.Min(1000000,ratio));
   lock(reverseLock)ReverseFrame('i',h,ratio,0);
  }else lock(reverseLock)ReverseFrame('i',x,y,0);
 }
 void PeerAcceptedControl(int x,int y,int len){
  if(len!=0||role.Phase!=LinkPhase.Requesting||role.Direction!=LinkDirection.ToPeer)return;
  if(active||reverseControl){role.ClearControl();Send('3');return;}
  Rectangle r=InputScreen();
  // A v2 acceptance is packet('2',remote,cookie,NULL,0): x/y are session ids,
  // NOT the h|side<<16 / returnY layout fields of our `1` request. Keep the
  // side and return slot chosen in EnterMac; parsing them here used to replace
  // the shared edge with two random bits and warp the cursor on release.
  center=EntryAnchor(side,r,AnchorAlong(r));
  if(!ParkForwardCursor()){
   // The mouse may still be moving toward the edge while acceptance arrives.
   // Enter active anyway: the hook is then installed and its next MouseEvent
   // will repark and swallow the transition instead of failing the handshake.
   Cursor.Position=center;Trace("forward accept park unstable; entering active for hook repark");
  }
  role.Phase=LinkPhase.Active;
  Interlocked.Increment(ref forwardEpoch);active=true;forwardMSamples=0;
  // The peer already entered control when it accepted `1`; only sync gain.
  Send('S',(int)gain.Value);
  Note("正在控制 "+(role.PeerName.Length>0?role.PeerName:"对端")+" · F9 返回 Windows");
 }
 void PeerReleasedControl(int x,int y,int len){
  if(len!=0)return;
  if(role.Phase==LinkPhase.Requesting){role.ClearControl();return;}
  if(reverseControl)ReverseAbort(true,false);
  if(active){
   Release(false);
   if(cableLink=="OTi 2213"){
    // The peer just returned us at its edge. Park 120px further inside and
    // block edge-entry for 350ms so the still-moving mouse does not immediately
    // re-enter and make it look like returning control did not work.
    Rectangle r=InputScreen();
    Point p=EntryAnchor(side,r,AnchorAlong(r));
    if(side==0)p.X=Math.Max(r.Left,p.X-120);
    else if(side==1)p.X=Math.Min(r.Right-1,p.X+120);
    else if(side==2)p.Y=Math.Min(r.Bottom-1,p.Y+120);
    else p.Y=Math.Max(r.Top,p.Y-120);
    Cursor.Position=p;
    edgeBlockedUntil=InputStamp()+System.Diagnostics.Stopwatch.Frequency*35/100;
   }
  }
  UI(delegate{Note("键鼠控制已释放");});
 }
 void Release(){Release(true);}
 void Release(bool tellPeer){
  if(!active)return;
  active=false;BlockEdge();downKeys.Clear();role.ClearControl();
  lock(urgent){
   dx=dy=0;
   int pending=urgent.Count;
   while(pending-- > 0){
    var frame=urgent.Dequeue();
    if("IMSBWK".IndexOf((char)frame[3])<0)urgent.Enqueue(frame);
   }
   if(tellPeer)Send(role.PeerV2?'3':'X');
  }
  Rectangle r=Screen.PrimaryScreen.Bounds;
  Cursor.Position=EntryAnchor(side,r,AnchorAlong(r));
  if(!stop)Note("键鼠已返回 Windows");
 }
 void RefreshInputHooks(){
  if(keyboard==null||mouse==null)return;
  IntPtr nk=SetWindowsHookEx(13,keyboard,GetModuleHandle(null),0);
  IntPtr nm=SetWindowsHookEx(14,mouse,GetModuleHandle(null),0);
  if(nk==IntPtr.Zero||nm==IntPtr.Zero){
   Trace("input hook refresh failed err="+Marshal.GetLastWin32Error());
   if(nk!=IntPtr.Zero)UnhookWindowsHookEx(nk);
   if(nm!=IntPtr.Zero)UnhookWindowsHookEx(nm);
   return;
  }
  IntPtr ok=kh,om=mh;
  kh=nk;mh=nm;
  if(ok!=IntPtr.Zero)UnhookWindowsHookEx(ok);
  if(om!=IntPtr.Zero)UnhookWindowsHookEx(om);
  Trace("input hooks refreshed");
 }
 static bool KeyRecModifier(int vk){
  return vk==16||vk==17||vk==18||vk==91||vk==92||vk==160||vk==161||vk==162||vk==163||vk==164||vk==165;
 }
 int KeyRecMods(){
  int mods=0;
  if(keyRecDown.Contains(17)||keyRecDown.Contains(162)||keyRecDown.Contains(163))mods|=1;
  if(keyRecDown.Contains(18)||keyRecDown.Contains(164)||keyRecDown.Contains(165))mods|=2;
  if(keyRecDown.Contains(16)||keyRecDown.Contains(160)||keyRecDown.Contains(161))mods|=4;
  if(keyRecDown.Contains(91)||keyRecDown.Contains(92))mods|=8;
  return mods;
 }
 void StopKeyRecording(string why){
  if(!keyRecording)return;
  keyRecording=false;keyRecCaptured=false;keyRecDown.Clear();
  Trace("KEYREC stop "+why);
 }
 void StartKeyRecording(string mode){
  if(keyRecording)StopKeyRecording("restart");
  if(active)Release();
  if(reverseControl)ReverseAbort(true);
  RefreshInputHooks();
  keyRecDown.Clear();keyRecCaptured=false;keyRecStartedTick=Environment.TickCount;keyRecording=true;
  Trace("KEYREC start mode="+mode);
  WebPost("__keyRec",new Dictionary<string,object>{{"started",true}});
 }
 void EnterMac(){
  if(keyRecording||!ready||active||reverseControl||stop||Control.MouseButtons!=MouseButtons.None||Control.ModifierKeys!=Keys.None)return;
  if(role.Phase==LinkPhase.Requesting)return; // cursor on an edge must not re-request every tick
  if(!permitted){Note("对端未授权远程控制");return;}
  // A low-level hook can be dropped silently after the session has been
  // idle. Refresh both hooks for every entry, but defer it when this path was
  // reached from inside a hook callback; installing/unhooking a low-level
  // hook inside its own callback is not a safe place to do it.
  BeginInvoke((Action)RefreshInputHooks);
  Rectangle r=Screen.PrimaryScreen.Bounds;
  returnY=EntryCoord(r.Height,r.Width,Cursor.Position);
  center=EntryAnchor(side,r,AnchorAlong(r));
  if(role.PeerV2){
   if(!role.BeginRequest(LinkDirection.ToPeer,InputStamp())){Note("正在等待对端确认控制请求");return;}
   Send('1',r.Height|(side<<16),returnY);
   Note("正在请求控制 "+(role.PeerName.Length>0?role.PeerName:"对端")+" · 等待确认");
   return;
  }
  Point actual;
  Cursor.Position=center;
  if(!GetCursorPos(out actual)||actual!=center){Note("当前窗口限制了鼠标移动");return;}
  Interlocked.Increment(ref forwardEpoch);active=true;forwardMSamples=0;Send('I',r.Height|(side<<16),returnY);Send('S',(int)gain.Value);
  Note("正在控制对端 · F9 返回 Windows");
 }
 IntPtr KeyEvent(int c,IntPtr m,IntPtr d){
  if(c>=0){
   if(keyRecording){
    int rvk=Marshal.ReadInt32(d),rflags=Marshal.ReadInt32(d,8);
    { // While recording, accept injected input too (on-screen keyboards, accessibility tools, automation).
     bool rdown=(rflags&128)==0;
     if(rdown){
      if(rvk==27){StopKeyRecording("esc");WebPost("__keyRec",new Dictionary<string,object>{{"cancel",true}});return (IntPtr)1;}
      if(!keyRecDown.Add(rvk))return (IntPtr)1;
      if(KeyRecModifier(rvk)){WebPost("__keyRec",new Dictionary<string,object>{{"mods",KeyRecMods()}});return (IntPtr)1;}
      if(!keyRecCaptured){
       int rmods=KeyRecMods();keyRecCaptured=true;Trace("KEYREC capture vk="+rvk+" mods="+rmods);
       WebPost("__keyRec",new Dictionary<string,object>{{"code",rvk|(rmods<<8)},{"vk",rvk},{"mods",rmods}});
      }
      return (IntPtr)1;
     }
     if(keyRecDown.Remove(rvk)){
      if(keyRecCaptured&&keyRecDown.Count==0)StopKeyRecording("released");
      else if(!keyRecCaptured)WebPost("__keyRec",new Dictionary<string,object>{{"mods",KeyRecMods()}});
      return (IntPtr)1;
     }
    }
   }
   if(reverseControl){
    int vk=Marshal.ReadInt32(d),flags=Marshal.ReadInt32(d,8);
    if((flags&16)!=0)return CallNextHookEx(IntPtr.Zero,c,m,d); // LLKHF_INJECTED: ignore our own injection
    if(vk==120){Interlocked.Exchange(ref reverseF9Tick,Environment.TickCount);ReverseAbort(true);return (IntPtr)1;}
    ReverseAbort(true); // local key: take back (z) and let the key reach the local app
    return CallNextHookEx(IntPtr.Zero,c,m,d);
   }
   if(active){
    int k=Marshal.ReadInt32(d);
    if(k==120){Interlocked.Exchange(ref reverseF9Tick,Environment.TickCount);if((Marshal.ReadInt32(d,8)&128)==0)Release();return (IntPtr)1;}
    if(!ForwardCursorSafe()&&!ParkForwardCursor()){LoseForwardCapture("key");return (IntPtr)1;}
    Send('K',k,MapKey(k,(Marshal.ReadInt32(d,8)&128)==0));return (IntPtr)1;
   }
  }
  return CallNextHookEx(IntPtr.Zero,c,m,d);
 }
 [DllImport("user32.dll")] static extern bool GetCursorPos(out Point position);
 Point? lastSample;
 void CheckEdge(){
  Point p;
  if(active){if(!stop&&!ForwardCursorSafe()&&!ParkForwardCursor())LoseForwardCapture("tick");return;}
  if(keyRecording||!EdgeAllowed()||reverseControl||stop||!ready||!permitted||!edge.Checked||!GetCursorPos(out p)){lastSample=null;return;}
  Point? previous=lastSample;lastSample=p;
  if(!previous.HasValue||previous.Value==p||Control.MouseButtons!=MouseButtons.None||Control.ModifierKeys!=Keys.None)return;
  Rectangle r=Screen.PrimaryScreen.Bounds;
  bool hit=side==0?p.X==r.Right-1:side==1?p.X==r.Left:side==2?p.Y==r.Top:p.Y==r.Bottom-1;
  if(!hit||!r.Contains(p)||!EdgeOverlapContains(p,r))return;
  IntPtr replacement=SetWindowsHookEx(14,mouse,GetModuleHandle(null),0);
  if(replacement==IntPtr.Zero)return;
  UnhookWindowsHookEx(mh);mh=replacement;
  EnterMac();
 }
 IntPtr MouseEvent(int c,IntPtr m,IntPtr d){
  if(c>=0){
   int x=Marshal.ReadInt32(d),y=Marshal.ReadInt32(d,4),msg=m.ToInt32(),flags=Marshal.ReadInt32(d,12);
   // Never turn an injected warp or a delayed injected move into a new edge entry.
    if((flags&1)!=0&&!AllowInjectedWheel(msg,active,reverseControl,Marshal.ReadIntPtr(d,IntPtr.Size==8?24:20).ToInt64()))
    return CallNextHookEx(IntPtr.Zero,c,m,d);
   if(reverseControl){
    ReverseAbort(true); // local mouse input takes back (z) and is then allowed through
    return CallNextHookEx(IntPtr.Zero,c,m,d);
   }
   if(!keyRecording&&!active&&ready&&permitted&&edge.Checked&&msg==512&&EdgeAllowed()){
    Rectangle r=Screen.PrimaryScreen.Bounds;
    bool hit=side==0?x>=r.Right-1:side==1?x<=r.Left:side==2?y<=r.Top:y>=r.Bottom-1;
    bool along=EdgeOverlapContains(new Point(x,y),r);
    if(hit&&along&&Control.MouseButtons==MouseButtons.None&&Control.ModifierKeys==Keys.None){
     Point before;
     if(GetCursorPos(out before)&&r.Contains(before)){EnterMac();if(active)return (IntPtr)1;}
    }
   }
   if(active){
    // The hook swallows the proposed move. The actual cursor must remain parked.
    if(!ForwardCursorSafe()){
     // Cursor.Position/Cursor warp is asynchronous. Re-park instead of
     // treating a still-settling warp as a stolen capture; swallow this event
     // so its coordinates are not interpreted against the new anchor.
     if(ParkForwardCursor())return (IntPtr)1;
     LoseForwardCapture("mouse");return (IntPtr)1;
    }
    if(msg==512){
     int mx=x-center.X,my=y-center.Y;
     if(mx!=0||my!=0){
      if(Interlocked.Increment(ref forwardMSamples)<=3)Trace("fwd M tx d="+mx+","+my);
      Send('M',mx,my);
     }
    }else if(msg==522){
     int delta=Marshal.ReadInt16(d,10);
     if(delta!=0){int outDelta=invertWheel?-delta:delta;Send('W',outDelta);wheelSent++;Trace("wheel tx raw="+delta+" out="+outDelta);}
    }
    else if(msg>=513&&msg<=520)Send('B',msg);
    return (IntPtr)1;
   }
  }
  return CallNextHookEx(IntPtr.Zero,c,m,d);
 }
 protected override void WndProc(ref Message m){
  if(m.Msg==786){
   if(keyRecording)return;
   int f9Age=unchecked(Environment.TickCount-reverseF9Tick);
   if(f9Age>=0&&f9Age<500)return; // F9 already consumed by the low-level hook for reverse control
   if(reverseControl){ReverseAbort(true);return;}
   if(active)Release();else{RefreshInputHooks();EnterMac();}
  }
  if(m.Msg==0x84&&!webFallbackActive&&webLoaded&&FormBorderStyle==FormBorderStyle.None&&WindowState==FormWindowState.Normal){
   base.WndProc(ref m);
   if(m.Result==(IntPtr)1){
    long lp=m.LParam.ToInt64();
    int sx=unchecked((short)(lp&0xFFFF)),sy=unchecked((short)((lp>>16)&0xFFFF));
    Point pt=PointToClient(new Point(sx,sy));
    int grip=Math.Max(4,(int)Math.Round(WindowGripPx*WebScale()));
    int hit=ResizeHitTest(ClientSize.Width,ClientSize.Height,pt.X,pt.Y,grip);
    if(hit!=0)m.Result=(IntPtr)hit;
   }
   return;
  }
  base.WndProc(ref m);
 }
  void TickUI(){
  if(stop)return;
  if(keyRecording&&unchecked(Environment.TickCount-keyRecStartedTick)>60000){
   StopKeyRecording("timeout");WebPost("__keyRec",new Dictionary<string,object>{{"cancel",true}});
  }
  if(cableOpen&&(DateTime.UtcNow-lastTickTrace).TotalSeconds>=1){lastTickTrace=DateTime.UtcNow;Trace("tick online="+online+" ready="+ready+" permitted="+permitted+" edge="+edge.Checked+" peer="+peer+" nonce="+nonce+" active="+active);}
  long stamp=System.Diagnostics.Stopwatch.GetTimestamp();
  if(!recovering&&!tips.Checked&&stamp>=noticeUntil)info.Visible=false;
  if(online && stamp-Interlocked.Read(ref last)>5*System.Diagnostics.Stopwatch.Frequency){Fail("对端超过 5 秒未响应");return;}
  if(online&&!ready){
   if(handshakeStarted==0)handshakeStarted=stamp;
   // Do NOT tear down a healthy keyboard/mouse lane just because the peer has
   // not answered the data-lane T handshake yet. Heartbeat loss (5 s) and a
   // genuinely stuck data writer (~13 s of write timeouts) already recover a
   // real fault; this timeout used to restart both sides forever out of phase.
   if(stamp-handshakeStarted>10*System.Diagnostics.Stopwatch.Frequency&&!recovering)
    state.Text="键鼠通道已连接 · 等待对端文件通道";
  }
  ReverseTickUI();
  if(role.Expired(stamp)){
   Send('3');role.ClearControl();
   Note(role.PeerName.Length>0?role.PeerName+" 未确认控制请求":"对端未确认控制请求");
  }
  if(online&&!ready){
   state.Text="键鼠通道已连接 · 检查文件通道";
   // One T frame per second, and never pile more up while the data lane is
   // stalled: the handshake frame is idempotent and a full bulk queue used to
   // wedge the retry loop on the next reconnect.
   if(ShouldSendHandshake(stamp)){
    lastHandshake=stamp;Data('T',nonce,peer);
   }
  }
  if(ready){
   if(!announced){announced=true;retryCount=0;Browse();
    if(recovering){recovering=false;LinkNotice(permitted?"已恢复连接 · F9 切换键鼠":"文件连接已恢复 · 对端待授权",false);}
    else Note(permitted?"双通道已就绪 · F9 切换":"文件已连接，请在对端窗口按引导授权键鼠");}
   if(!permitted&&active)Release();
   string peerLabel=role.PeerName.Length>0?role.PeerName:"对端";
   state.Text=role.PeerV2
    ? (role.Phase==LinkPhase.Requesting?(role.Direction==LinkDirection.ToPeer?"正在请求控制 "+peerLabel:"等待 "+peerLabel+" 确认接管"):
        reverseControl?peerLabel+" 键鼠 → 本机 · F9 收回":
        !permitted?"已连接 · 对端待授权辅助功能":
        active?"本机键鼠 → "+peerLabel+" · F9 返回":
        hotkeyAvailable?"对等连接 · F9 请求控制":"对等连接 · 点击按钮或移到边缘")
     : (reverseControl?"对端正在控制 Windows · F9 收回":!permitted?"文件已连接 · 对端待授权远程控制":active?"正在控制对端 · F9 返回":hotkeyAvailable?"USB 已连接 · F9 切换到对端":"USB 已连接 · 点击按钮或移到边缘");
    if(sendFilesOnce.Count>0&&!sendFileDone&&!busy&&ready){sendFileDone=true;var auto=sendFilesOnce.ToArray();sendFilesOnce.Clear();Files(auto);}
   }
   // Queued local files may have been waiting for the cable/peer. Starting
   // the worker only here means a disconnect never sends partial frames.
   if(ready&&online&&!stop&&!closing&&HasPendingSend())StartSendWorker();
   uint id=GetClipboardSequenceNumber();
  int pref=fileSync.Checked?1:0;
  if(ready&&pref!=filePreference){Send('!',pref);filePreference=pref;clip=id;}
  if(!ready||(!sync.Checked&&!fileSync.Checked)){clip=id;return;}
  if(id==clip)return;
  try{
   if(Clipboard.ContainsFileDropList()){
    clip=id;
    if(!fileSync.Checked)return;
   if(!peerFiles){Note("请在对端也勾选文件剪贴板，再复制");return;}
    if(busy){Note("文件发送中，完成后请重新复制");return;}
    var list=Clipboard.GetFileDropList();var paths=new string[list.Count];list.CopyTo(paths,0);
    if(paths.Length>0)Files(paths,null,true);
    return;
   }
   if(!sync.Checked){clip=id;return;}
   string s=Clipboard.GetText();clip=id;
   byte[] bytes=Encoding.UTF8.GetBytes(s);
   if(bytes.Length>1048576){info.Text="文本超过 1 MiB";return;}
   if(bulk.Count>32){info.Text="发送队列忙，稍后重试同步";clip=unchecked(id-1);return;}
   Trace("clipboard send text bytes="+bytes.Length);
   Work(delegate{try{lock(txtSend){
   for(int i=0;i<bytes.Length;i+=1008){
    int n=Math.Min(1008,bytes.Length-i);byte[] a=new byte[n];Buffer.BlockCopy(bytes,i,a,0,n);
    Queue(Frame('C',i,i+n==bytes.Length?1:0,a));
   }
   }}catch(Exception e){Fail(e.Message);}});
  }catch{}
 }
 readonly object txtSend=new object();
 Bridge(byte o,byte i){
  ReverseInit();ReverseReleaseStuckModifiers();
  role.Reset(unchecked((uint)nonce),Environment.MachineName);
  output=o;input=i;Text="LinkBridge  /  Windows";ClientSize=new Size(510,275);Font=new Font("Microsoft YaHei UI",10);
  string[] startupArgs=Environment.GetCommandLineArgs();
  for(int ai=0;ai<startupArgs.Length-1;ai++)if(startupArgs[ai]=="--send-file"){try{sendFilesOnce.Add(Path.GetFullPath(startupArgs[ai+1]));}catch{}}
  state.SetBounds(20,15,470,30);info.SetBounds(20,193,470,80);
  sync.Text="同步新复制的纯文本";edge.Text="主屏右缘进入对端";
  sync.SetBounds(20,50,220,32);edge.SetBounds(250,50,230,32);
  Button drop=new Button(){Text="拖入文件或文件夹，点击选择文件",AllowDrop=true};
 Label speed=new Label(){Text="对端鼠标速度 (%) · 100 默认（OTi Windows 像素 1:1）"};
  speed.SetBounds(20,91,360,30);gain.SetBounds(390,88,100,30);
  string settings=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LinkBridge");
  string speedFile=Path.Combine(settings,"speed.txt");
  try{
   int saved;
   if(File.Exists(speedFile)&&int.TryParse(File.ReadAllText(speedFile),out saved)&&saved>=25&&saved<=300)gain.Value=saved;
  }catch(IOException){}catch(UnauthorizedAccessException){}
  gain.ValueChanged+=delegate{
   if(active)Send('S',(int)gain.Value);
   try{Directory.CreateDirectory(settings);File.WriteAllText(speedFile,((int)gain.Value).ToString());}
   catch(IOException){info.Text="未能保存鼠标速度";}catch(UnauthorizedAccessException){info.Text="未能保存鼠标速度";}
  };
  Controls.AddRange(new Control[]{speed,gain});
  drop.SetBounds(20,128,470,55);
  drop.DragEnter+=(s,e)=>{if(e.Data.GetDataPresent(DataFormats.FileDrop))e.Effect=DragDropEffects.Copy;};
  drop.DragDrop+=(s,e)=>Files((string[])e.Data.GetData(DataFormats.FileDrop));
  drop.Click+=delegate{using(OpenFileDialog dlg=new OpenFileDialog(){Multiselect=true})if(dlg.ShowDialog()==DialogResult.OK)Files(dlg.FileNames);};
  Controls.AddRange(new Control[]{state,info,sync,edge,drop});
  LoadLayout();
  LoadSettings();
  ProductUI(drop,speed);
#if !INTEGRATION
  DesktopUI();
#endif
  var timer=new System.Windows.Forms.Timer(){Interval=300};
  timer.Tick+=delegate{TickUI();
#if !INTEGRATION
   WebNavigate();
   WebPush();
#endif
  };
  Shown+=delegate{
#if INTEGRATION
   edge.Checked=false;SetupTest();
#else
   WebUIInit();
   var edgeTimer=new System.Windows.Forms.Timer(){Interval=80};
   edgeTimer.Tick+=delegate{CheckEdge();};
   FormClosed+=delegate{edgeTimer.Dispose();};
   keyboard=KeyEvent;mouse=MouseEvent;
   kh=SetWindowsHookEx(13,keyboard,GetModuleHandle(null),0);mh=SetWindowsHookEx(14,mouse,GetModuleHandle(null),0);
   if(kh==IntPtr.Zero||mh==IntPtr.Zero){state.Text="键鼠监听启动失败";LinkNotice("无法启动全局键鼠监听 · 请检查安全软件是否拦截后重启 LinkBridge",true);return;}
   // F9 is an emergency shortcut, not a prerequisite for the rest of the app.
   // Another app may already own it; keep hooks, edge entry and the panel alive.
   hotkeyAvailable=RegisterHotKey(Handle,1,16384,120);
   if(!hotkeyAvailable){Trace("hotkey F9 unavailable");LinkNotice("F9 已被其他程序占用 · 可用界面按钮或移到屏幕边缘切换",true);}
   edgeTimer.Start();
   RestoreSendQueue();
#endif
   timer.Start();new Thread(ConnectionLoop){IsBackground=true}.Start();
  };
  FormClosing+=delegate(object fs,FormClosingEventArgs fe){
   if(closing)return;
   if(!fe.Cancel&&fe.CloseReason==CloseReason.UserClosing){
    int activeTransfers=ActiveTransferCount();
    if(activeTransfers>0&&MessageBox.Show(this,ExitTransferWarning(activeTransfers),"LinkBridge · 传输未完成",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes){
     fe.Cancel=true;return;
    }
   }
   closing=true;retryNow.Set();
   ReverseAbort(online&&!stop,false);
   timer.Stop();Release();
   if(online&&!stop){Send('Q',nonce,peer);goodbye.WaitOne(180);}
   stop=true;wake.Set();UnregisterHotKey(Handle,1);UnhookWindowsHookEx(kh);UnhookWindowsHookEx(mh);
  };
 }
 [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
 static bool TraceOn=Array.IndexOf(Environment.GetCommandLineArgs(),"--trace")>=0;
 static DateTime lastTickTrace=DateTime.MinValue;
 internal static string LinkIssueFor(bool cable,bool on,bool ready,bool recovering,bool occupied,bool deviceSeen,bool driverMissing,bool multiple,bool oti=false){
  if(ready)return "ready";
  if(occupied)return "occupied";
  if(multiple)return "multiple-cables";
  if(oti&&!cable&&!on&&!ready)return "oti-2213";
  if(driverMissing)return "driver-missing";
  if(on)return "handshaking";
  if(cable)return "waiting-peer";
  if(deviceSeen)return "device-detected";
  if(recovering)return "recovering";
  return "no-device";
 }
 static void Trace(string s){
  if(!TraceOn)return;
  try{
   string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LinkBridge");
   Directory.CreateDirectory(dir);
   File.AppendAllText(Path.Combine(dir,"trace.log"),DateTime.Now.ToString("HH:mm:ss.fff")+" "+s+"\r\n");
  }catch{}
 }
 static void LogCrash(Exception ex){
  try{
   string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LinkBridge");
   Directory.CreateDirectory(dir);
   File.AppendAllText(Path.Combine(dir,"crash.log"),DateTime.Now.ToString("o")+" "+ex+"\r\n");
  }catch{}
 }
 [STAThread] static void Main(string[] args){
  try{
   bool dark=false;
   for(int i=0;i<args.Length;i++){
    if(args[i]=="--theme"&&i+1<args.Length)dark=String.Equals(args[i+1],"dark",StringComparison.OrdinalIgnoreCase);
   }
   if(Array.IndexOf(args,"--theme")<0){
    try{object v=Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1);dark=(v is int)&&((int)v)==0;}catch{}
   }
   UiTokens.UseTheme(dark);
   if(Array.IndexOf(args,"--ui-dump")>=0){Console.WriteLine("UI dump start");using(var app=new Bridge(8,137)){app.DumpUi();}Console.WriteLine("UI dump done");return;}
   SetProcessDPIAware();
   Application.EnableVisualStyles();
   Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
   Application.ThreadException+=delegate(object s,ThreadExceptionEventArgs e){LogCrash(e.Exception);};
   AppDomain.CurrentDomain.UnhandledException+=delegate(object s,UnhandledExceptionEventArgs e){LogCrash(e.ExceptionObject as Exception);};
   Application.Run(new Bridge(8,137));
  }catch(Exception ex){LogCrash(ex);Console.Error.WriteLine(ex);}
 }
}
