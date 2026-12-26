using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// Offline tests for the Mac -> Windows reverse input path (task-6).
// Built as its own exe by Build.cmd; injection goes through the reverse*Sink
// test seams, so no real mouse/keyboard/cursor input is generated.  The only
// Win32 calls that still happen are MapVirtualKey (pure lookup) and, in the
// FormClosing test, UnregisterHotKey on a form that never installed a hook.
class ReverseTestMain {
 [STAThread] static void Main(){
  try{
   Bridge.TestReverseInput();
   Console.WriteLine("REVERSE INPUT TESTS PASSED");
  }catch(Exception e){
   Console.WriteLine("REVERSE INPUT TEST FAILED: "+e.GetType().FullName+": "+e.Message);
   Console.WriteLine(e.StackTrace);
   Environment.Exit(1);
  }
 }
}

partial class Bridge {
 sealed class RevMouseRec {public uint Flags;public int Dx,Dy;public uint Data;}
 sealed class RevKeyRec {public byte Vk,Scan;public uint Flags;}
 sealed class RevLog {
  public readonly List<RevMouseRec> Mouse=new List<RevMouseRec>();
  public readonly List<RevKeyRec> Key=new List<RevKeyRec>();
  public readonly List<Point> Warps=new List<Point>();
  public void Clear(){Mouse.Clear();Key.Clear();Warps.Clear();}
 }

 static void RevCheck(bool ok,string what){if(!ok)throw new Exception("assert failed: "+what);}

 static void RevReset(Bridge app,RevLog log){
  app.online=true;app.ready=true;app.permitted=true;app.active=false;app.stop=false;
  app.side=0;app.edgeShift=0;app.allowRemote=true;app.allowFiles=true;app.invertWheel=false;
  app.ReverseAbort(false,false);
  app.ReverseInit();
  RevDrainFrames(app);
  log.Clear();
 }

 static void RevEnter(Bridge app,int macHeight,int ratio){
  app.Receive(Frame('i',macHeight,ratio),1024);
  var responses=RevDrainFrames(app);
  if(app.online&&!app.stop)RevCheck(RevHasOp(responses,app.reverseControl?'a':'z'),"enter explicitly accepted or rejected");
 }

 static List<byte[]> RevDrainFrames(Bridge app){
  var frames=new List<byte[]>();
  byte[] f;while((f=app.NextInput())!=null)frames.Add(f);
  return frames;
 }

 static bool RevHasOp(List<byte[]> frames,char op){
  foreach(var f in frames)if(f[3]==op)return true;
  return false;
 }

 static byte[] RevFrameOf(List<byte[]> frames,char op){
  foreach(var f in frames)if(f[3]==op)return f;
  return null;
 }

 static bool RevHasKey(List<RevKeyRec> keys,int vk,bool down){
  foreach(var k in keys)if(k.Vk==vk&&(((k.Flags&RevKeyUp)==0)==down))return true;
  return false;
 }

 static bool RevHasMouse(List<RevMouseRec> mouse,uint flag){
  foreach(var m in mouse)if(m.Flags==flag)return true;
  return false;
 }

 static void RevKeyStruct(IntPtr buf,int vk,int flags){
  for(int i=0;i<32;i+=4)Marshal.WriteInt32(buf,i,0);
  Marshal.WriteInt32(buf,0,vk);Marshal.WriteInt32(buf,8,flags);
 }

 static void RevMouseStruct(IntPtr buf,int x,int y,int flags){
  for(int i=0;i<32;i+=4)Marshal.WriteInt32(buf,i,0);
  Marshal.WriteInt32(buf,0,x);Marshal.WriteInt32(buf,4,y);Marshal.WriteInt32(buf,12,flags);
 }

 // --- tests ---------------------------------------------------------------
 static void RevTestEnterAndMove(Bridge app,RevLog log){
  RevReset(app,log);
  app.side=0;
  RevEnter(app,720,500000);
  RevCheck(app.reverseControl,"i enters reverse control");
  RevCheck(app.reverseSide==0,"reverse side follows Windows side 0");
  RevCheck(Math.Abs(app.reverseScale-1.5)<1e-12,"scale = primary height 1080 / Mac height 720");
  RevCheck(log.Warps.Count==1&&log.Warps[0].X==1895&&log.Warps[0].Y==540,"enter warps 24px inside the right edge at ratio 0.5 (539.5 rounds to 540)");
  RevCheck(log.Mouse.Count==0&&log.Key.Count==0,"enter itself injects nothing");
  RevCheck(app.reverseControl,"zero-move does not leave reverse control");
  log.Clear();
  app.Receive(Frame('n',-1,1),1024);
  RevCheck(log.Mouse.Count==1&&log.Mouse[0].Flags==(RevMove|RevAbsolute)&&log.Mouse[0].Dx==AbsolutePixel(1894,1920)&&log.Mouse[0].Dy==AbsolutePixel(541,1080),"first move: floor(-1*1.5)=-1, floor(1*1.5)=1");
  RevCheck(app.reversePosX==1894&&app.reversePosY==541,"tracked position after first move");
  RevCheck(Math.Abs(app.reverseRemX+0.5)<1e-12&&Math.Abs(app.reverseRemY-0.5)<1e-12,"fractional residual -0.5 / +0.5 retained");
  app.Receive(Frame('n',-1,1),1024);
  RevCheck(log.Mouse.Count==2&&log.Mouse[1].Dx==AbsolutePixel(1892,1920)&&log.Mouse[1].Dy==AbsolutePixel(543,1080),"second move consumes residual: -1.5-0.5=-2, 1.5+0.5=2");
  RevCheck(app.reversePosX==1892&&app.reversePosY==543,"tracked position after second move");
  RevCheck(Math.Abs(app.reverseRemX)<1e-12&&Math.Abs(app.reverseRemY)<1e-12,"residual consumed exactly");
  app.Receive(Frame('n',0,0),1024);
  RevCheck(log.Mouse.Count==2&&app.reverseControl,"zero delta is a keepalive only");

  // scale below 1: moves smaller than a pixel accumulate instead of injecting 0 forever
  RevReset(app,log);app.side=0;
  RevEnter(app,2160,500000);
  RevCheck(Math.Abs(app.reverseScale-0.5)<1e-12,"scale 0.5 for Mac height 2160");
  log.Clear();
  app.Receive(Frame('n',-1,0),1024);
  RevCheck(log.Mouse.Count==0,"sub-pixel move does not inject yet");
  RevCheck(Math.Abs(app.reverseRemX+0.5)<1e-12,"sub-pixel residual -0.5 kept");
  app.Receive(Frame('n',-1,0),1024);
  RevCheck(log.Mouse.Count==1&&log.Mouse[0].Dx==AbsolutePixel(1894,1920)&&log.Mouse[0].Dy==AbsolutePixel(540,1080),"two half-pixel moves inject one pixel");
  RevCheck(app.reversePosX==1894,"sub-pixel accumulated position");
  app.Receive(Frame('n',1,0),1024);
  RevCheck(log.Mouse.Count==1&&Math.Abs(app.reverseRemX-0.5)<1e-12,"opposite half pixel is kept, not injected");
  RevCheck(app.reverseControl,"still inside after half a pixel outward");
  app.Receive(Frame('n',1,0),1024);
  RevCheck(log.Mouse.Count==2&&log.Mouse[1].Dx==AbsolutePixel(1895,1920),"half pixels accumulate to +1 outward");
  RevCheck(app.reverseControl&&app.reversePosX==1895,"one pixel outward stays inside the 24px entry inset");
  // At scale 0.5 each +1 sample adds half a pixel: 46 samples walk the 23px
  // from 1895 to the last column 1918, then two more cross the edge.
  for(int i=0;i<46;i++)app.Receive(Frame('n',1,0),1024);
  RevCheck(app.reverseControl&&app.reversePosX==1918,"outward motion accumulates through the inset to the last column");
  app.Receive(Frame('n',1,0),1024);
  RevCheck(app.reverseControl&&Math.Abs(app.reverseRemX-0.5)<1e-12,"half-pixel step before the edge does not exit");
  app.Receive(Frame('n',1,0),1024);
  RevCheck(!app.reverseControl&&app.reversePosX==1919,"outward accumulation reaches the right edge and exits");
  RevCheck(RevHasOp(RevDrainFrames(app),'z'),"sub-pixel edge exit sends z");
  Console.WriteLine("OK enter/scale/residual (scale 1.5 and 0.5)");
 }

 static void RevTestEdges(Bridge app,RevLog log){
  // side 0 = right edge
  RevReset(app,log);app.side=0;RevEnter(app,720,500000);log.Clear();
  app.Receive(Frame('n',0,10),1024);
  RevCheck(app.reverseControl&&app.reversePosY==555,"side0: vertical motion on the entry edge does not exit");
  app.Receive(Frame('n',-100,0),1024);
  RevCheck(app.reverseControl&&app.reversePosX==1745,"side0: inward (-150px) stays");
  app.Receive(Frame('n',200,0),1024);
  RevCheck(!app.reverseControl,"side0: reaching the right edge exits");
  RevCheck(RevHasOp(RevDrainFrames(app),'z'),"side0: edge exit sends z");
  log.Clear();app.Receive(Frame('n',-10,-10),1024);
  RevCheck(log.Mouse.Count==0&&log.Key.Count==0,"side0: later frames are ignored after exit");

  // Entry parks 24px inside the edge, so a small outward move at entry (the
  // Mac's first reversed sample or warp settling) must stay in control; only
  // travelling all the way back to the shared edge returns control.
  RevReset(app,log);app.side=0;RevEnter(app,1080,500000);log.Clear();
  app.Receive(Frame('n',1,0),1024);
  RevCheck(app.reverseControl&&app.reversePosX==1896,"side0: outward first move from entry stays inside the 24px inset");
  RevCheck(RevDrainFrames(app).Count==0,"side0: outward move inside the inset does not exit or send z");
  for(int i=0;i<22;i++)app.Receive(Frame('n',1,0),1024);
  RevCheck(app.reverseControl&&app.reversePosX==1918,"side0: outward motion stays in control until the last column");
  app.Receive(Frame('n',1,0),1024);
  RevCheck(!app.reverseControl,"side0: crossing the remaining inset reaches the edge and exits");
  RevCheck(RevHasOp(RevDrainFrames(app),'z'),"side0: first-move edge exit sends z");

  // side 1 = left edge
  RevReset(app,log);app.side=1;RevEnter(app,720,500000);
  RevCheck(log.Warps.Count==1&&log.Warps[0].X==24&&log.Warps[0].Y==540,"side1: enters 24px inside the left edge");
  log.Clear();
  app.Receive(Frame('n',0,-10),1024);
  RevCheck(app.reverseControl,"side1: vertical motion on left edge does not exit");
  app.Receive(Frame('n',100,0),1024);
  RevCheck(app.reverseControl&&app.reversePosX==174,"side1: inward (+150px) stays");
  app.Receive(Frame('n',-200,0),1024);
  RevCheck(!app.reverseControl,"side1: reaching the left edge exits");
  RevCheck(RevHasOp(RevDrainFrames(app),'z'),"side1: edge exit sends z");

  // side 2 = top edge, entry ratio is horizontal
  RevReset(app,log);app.side=2;RevEnter(app,720,500000);
  RevCheck(log.Warps.Count==1&&log.Warps[0].X==960&&log.Warps[0].Y==24,"side2: enters 24px inside the top edge, x from ratio (959.5 rounds to 960)");
  log.Clear();
  app.Receive(Frame('n',10,0),1024);
  RevCheck(app.reverseControl,"side2: horizontal motion on top edge does not exit");
  app.Receive(Frame('n',0,100),1024);
  RevCheck(app.reverseControl&&app.reversePosY==174,"side2: inward (+150px) stays");
  app.Receive(Frame('n',0,-200),1024);
  RevCheck(!app.reverseControl,"side2: reaching the top edge exits");
  RevCheck(RevHasOp(RevDrainFrames(app),'z'),"side2: edge exit sends z");

  // side 3 = bottom edge
  RevReset(app,log);app.side=3;RevEnter(app,720,500000);
  RevCheck(log.Warps.Count==1&&log.Warps[0].X==960&&log.Warps[0].Y==1055,"side3: enters 24px inside the bottom edge, x from ratio");
  log.Clear();
  app.Receive(Frame('n',10,0),1024);
  RevCheck(app.reverseControl,"side3: horizontal motion on bottom edge does not exit");
  app.Receive(Frame('n',0,-100),1024);
  RevCheck(app.reverseControl&&app.reversePosY==905,"side3: inward (-150px) stays");
  app.Receive(Frame('n',0,200),1024);
  RevCheck(!app.reverseControl,"side3: reaching the bottom edge exits");
  RevCheck(RevHasOp(RevDrainFrames(app),'z'),"side3: edge exit sends z");

  // edge exit while keys/buttons are held must release them before/with z
  RevReset(app,log);app.side=0;RevEnter(app,720,500000);
  app.Receive(Frame('j',0,3),1024);
  app.Receive(Frame('j',65,3),1024);
  app.Receive(Frame('o',0,1),1024);
  app.Receive(Frame('o',2,1),1024);
  log.Clear();RevDrainFrames(app);
  app.Receive(Frame('n',500,0),1024);
  RevCheck(app.reverseControl&&app.reverseButtons[0]&&app.reverseButtons[2],"drag stays with owner at edge");
  app.Receive(Frame('o',0,0),1024);app.Receive(Frame('o',2,0),1024);
  app.Receive(Frame('n',1,0),1024);
  RevCheck(!app.reverseControl&&!app.EdgeAllowed(),"edge exit after drag and cooldown");
  RevCheck(app.reverseMods==0&&app.reverseKeys.Count==0&&!app.reverseButtons[0]&&!app.reverseButtons[2],"edge exit clears all held state");
  RevCheck(RevHasKey(log.Key,65,false)&&RevHasKey(log.Key,0x11,false),"edge exit injects key+ctrl release");
  RevCheck(RevHasMouse(log.Mouse,RevLeftUp)&&RevHasMouse(log.Mouse,RevMiddleUp),"edge exit injects mouse button releases");
  RevCheck(RevHasOp(RevDrainFrames(app),'z'),"edge exit queues z after releases");
  Console.WriteLine("OK edge exit for all four sides (perpendicular entry-edge motion does not exit)");
 }

 static void RevTestModifiers(Bridge app,RevLog log){
  RevReset(app,log);app.side=0;RevEnter(app,720,500000);log.Clear();
  app.Receive(Frame('j',0,3),1024);
  RevCheck(app.reverseMods==RevCtrl,"j x=0 y=3 sets Ctrl state");
  RevCheck(log.Key.Count==1&&log.Key[0].Vk==0x11&&(log.Key[0].Flags&RevKeyUp)==0,"Ctrl 0x11 down injected");
  app.Receive(Frame('j',67,3),1024);
  RevCheck(log.Key.Count==2&&log.Key[1].Vk==67&&(log.Key[1].Flags&RevKeyUp)==0,"C down injected with Ctrl state");
  RevCheck(app.reverseKeys.Contains(67),"C tracked as held");
  app.Receive(Frame('j',67,3),1024);
  RevCheck(log.Key.Count==3&&log.Key[2].Vk==67&&(log.Key[2].Flags&RevKeyUp)==0,"repeated C down passed through as auto-repeat");
  app.Receive(Frame('j',67,2),1024);
  RevCheck(log.Key.Count==4&&log.Key[3].Vk==67&&(log.Key[3].Flags&RevKeyUp)!=0,"C up injected while Ctrl stays held");
  RevCheck(!app.reverseKeys.Contains(67)&&app.reverseMods==RevCtrl,"C untracked, Ctrl still held");
  // explicit modifier VK: VK_MENU press with Ctrl+Alt in the state bits
  app.Receive(Frame('j',0x12,7),1024);
  RevCheck(app.reverseMods==(RevCtrl|RevAlt),"VK_MENU 0x12 press sets Alt and keeps Ctrl");
  RevCheck(log.Key[log.Key.Count-1].Vk==0x12&&(log.Key[log.Key.Count-1].Flags&RevKeyUp)==0,"Alt 0x12 down injected");
  // VK_SHIFT press with Ctrl+Alt+Shift in the state bits
  app.Receive(Frame('j',0x10,15),1024);
  RevCheck(app.reverseMods==(RevCtrl|RevAlt|RevShift),"VK_SHIFT 0x10 press adds Shift");
  RevCheck(log.Key[log.Key.Count-1].Vk==0x10&&(log.Key[log.Key.Count-1].Flags&RevKeyUp)==0,"Shift 0x10 down injected");
  int before=log.Key.Count;
  app.Receive(Frame('j',0,0),1024);
  RevCheck(app.reverseMods==0,"j x=0 y=0 releases all modifiers");
  RevCheck(log.Key.Count==before+3,"three modifier-up injections issued");
  RevCheck(RevHasKey(log.Key,0x11,false)&&RevHasKey(log.Key,0x12,false)&&RevHasKey(log.Key,0x10,false),"Ctrl/Alt/Shift ups injected");

  // plain Shift+A + release, then LSHIFT-specific variant
  log.Clear();
  app.Receive(Frame('j',0,9),1024);
  RevCheck(app.reverseMods==RevShift,"Shift down via x=0 (bit0|bit3)");
  app.Receive(Frame('j',65,9),1024);
  RevCheck(app.reverseKeys.Contains(65)&&log.Key[log.Key.Count-1].Vk==65,"A down with Shift state");
  app.Receive(Frame('j',65,8),1024);
  RevCheck(!app.reverseKeys.Contains(65)&&app.reverseMods==RevShift,"A up keeps Shift held");
  app.Receive(Frame('j',0,0),1024);
  RevCheck(app.reverseMods==0&&app.reverseKeys.Count==0,"clean after Shift+A chord");
  log.Clear();
  app.Receive(Frame('j',0xA0,9),1024);
  RevCheck(app.reverseMods==RevShift&&log.Key[log.Key.Count-1].Vk==0x10,"VK_LSHIFT press maps to Shift state");
  app.Receive(Frame('j',0xA0,8),1024);
  RevCheck(app.reverseMods==0&&(log.Key[log.Key.Count-1].Flags&RevKeyUp)!=0,"VK_LSHIFT release maps to Shift up");

  // extended key flags + untracked key-up ignored
  log.Clear();
  app.Receive(Frame('j',0x25,1),1024);
  RevCheck(log.Key.Count==1&&(log.Key[0].Flags&RevExtended)!=0&&(log.Key[0].Flags&RevKeyUp)==0,"Left arrow down flagged extended");
  app.Receive(Frame('j',0x25,0),1024);
  RevCheck(log.Key.Count==2&&(log.Key[1].Flags&RevExtended)!=0&&(log.Key[1].Flags&RevKeyUp)!=0,"Left arrow up flagged extended+keyup");
  log.Clear();
  app.Receive(Frame('j',90,0),1024);
  RevCheck(log.Key.Count==0,"key-up for an untracked key is ignored");
  Console.WriteLine("OK modifier state, explicit modifier VKs, key repeat, releases, extended keys");
 }

 static void RevTestButtonsWheel(Bridge app,RevLog log){
  RevReset(app,log);app.side=0;RevEnter(app,720,500000);log.Clear();
  app.Receive(Frame('o',0,1),1024);
  RevCheck(log.Mouse.Count==1&&log.Mouse[0].Flags==RevLeftDown,"left button down");
  app.Receive(Frame('o',0,1),1024);
  RevCheck(log.Mouse.Count==1&&app.reverseButtons[0],"duplicate left-down is idempotent");
  app.Receive(Frame('o',0,0),1024);
  RevCheck(log.Mouse.Count==2&&log.Mouse[1].Flags==RevLeftUp&&!app.reverseButtons[0],"left button up");
  app.Receive(Frame('o',1,1),1024);
  app.Receive(Frame('o',2,1),1024);
  RevCheck(log.Mouse.Count==4&&log.Mouse[2].Flags==RevRightDown&&log.Mouse[3].Flags==RevMiddleDown,"right/middle down");
  RevCheck(app.reverseButtons[1]&&app.reverseButtons[2],"right/middle tracked");
  app.Receive(Frame('o',2,0),1024);
  app.Receive(Frame('o',1,0),1024);
  RevCheck(log.Mouse[4].Flags==RevMiddleUp&&log.Mouse[5].Flags==RevRightUp,"middle/right up");
  log.Clear();
  app.Receive(Frame('v',2,-3),1024);
  RevCheck(log.Mouse.Count==2&&log.Mouse[0].Flags==RevWheel&&(int)log.Mouse[0].Data==240,"vertical wheel 2 lines -> +240");
  RevCheck(log.Mouse[1].Flags==RevHWheel&&(int)log.Mouse[1].Data==-360,"horizontal wheel -3 lines -> -360");
  log.Clear();
  app.Receive(Frame('v',0,0),1024);
  RevCheck(log.Mouse.Count==0,"zero wheel injects nothing");
  Console.WriteLine("OK mouse buttons (idempotent) and vertical/horizontal wheel");
 }

 static void RevTestCleanup(Bridge app,RevLog log){
  RevReset(app,log);app.side=0;RevEnter(app,720,500000);
  app.Receive(Frame('j',0,3),1024);
  app.Receive(Frame('j',65,3),1024);
  app.Receive(Frame('o',0,1),1024);
  app.Receive(Frame('o',2,1),1024);
  RevCheck(app.reverseControl&&app.reverseMods==RevCtrl&&app.reverseKeys.Contains(65)&&app.reverseButtons[0]&&app.reverseButtons[2],"state held before z");
  log.Clear();RevDrainFrames(app);
  app.Receive(Frame('z'),1024);
  RevCheck(!app.reverseControl,"incoming z exits reverse control");
  RevCheck(app.reverseMods==0&&app.reverseKeys.Count==0&&!app.reverseButtons[0]&&!app.reverseButtons[2],"incoming z clears buttons, keys and modifiers");
  RevCheck(RevHasKey(log.Key,65,false)&&RevHasKey(log.Key,0x11,false),"incoming z injects key+Ctrl releases");
  RevCheck(log.Mouse.Count==2&&log.Mouse[0].Flags==RevLeftUp&&log.Mouse[1].Flags==RevMiddleUp,"incoming z injects button releases");
  RevCheck(!RevHasOp(RevDrainFrames(app),'z'),"incoming z is not echoed back");
  app.Receive(Frame('z'),1024);
  RevCheck(!app.reverseControl,"repeated z is idempotent");
  log.Clear();
  app.Receive(Frame('n',-5,0),1024);
  app.Receive(Frame('o',0,1),1024);
  app.Receive(Frame('j',0,3),1024);
  app.Receive(Frame('v',1,0),1024);
  RevCheck(log.Mouse.Count==0&&log.Key.Count==0,"n/o/j/v ignored outside reverse control");
  RevCheck(app.reverseMods==0&&app.reverseKeys.Count==0&&!app.reverseButtons[0],"ignored frames keep state empty");
  RevCheck(app.reverseScale==1.5,"state stamped with last scale (1.5)");
  Console.WriteLine("OK z cleanup releases everything, idempotent, no echo, later frames ignored");
 }

 static void RevTestTimeoutAndRevocation(Bridge app,RevLog log){
  RevReset(app,log);app.side=0;RevEnter(app,720,500000);
  app.reverseTimeoutMs=250;
  app.reverseLastFrame=InputStamp()-(app.reverseTimeoutMs+50)*System.Diagnostics.Stopwatch.Frequency/1000;
  RevDrainFrames(app);
  app.ReverseTickUI();
  RevCheck(!app.reverseControl,"inactivity beyond reverseTimeoutMs exits reverse control");
  RevCheck(RevHasOp(RevDrainFrames(app),'z'),"timeout sends z");
  app.reverseTimeoutMs=5000;

  RevReset(app,log);app.side=0;RevEnter(app,720,500000);
  app.reverseTimeoutMs=250;
  app.reverseLastFrame=InputStamp()-2*System.Diagnostics.Stopwatch.Frequency; // 2s old
  app.Receive(Frame('n',0,0),1024);
  app.ReverseTickUI();
  RevCheck(app.reverseControl,"n(0,0) keepalive refreshes the inactivity timer");
  app.Receive(Frame('j',0,3),1024);
  app.reverseLastFrame=InputStamp()-2*System.Diagnostics.Stopwatch.Frequency;
  app.Receive(Frame('j',0,3),1024);
  app.ReverseTickUI();
  RevCheck(app.reverseControl,"j keepalive refreshes the inactivity timer");
  app.Receive(Frame('j',0,0),1024);
  app.permitted=false;
  RevDrainFrames(app);
  app.ReverseTickUI();
  RevCheck(!app.reverseControl&&app.reverseMods==0,"revoked accessibility permission exits and releases state");
  RevCheck(RevHasOp(RevDrainFrames(app),'z'),"revoked permission sends z");
  app.permitted=true;app.reverseTimeoutMs=5000;
  Console.WriteLine("OK inactivity timeout with keepalive refresh, permission revocation");
 }

 static void RevTestWindowsForwardInput(Bridge app,RevLog log){
  // A second Windows peer sends uppercase forward frames after it accepted our
  // control request. They must map onto the same local injection/cleanup path.
  RevReset(app,log);app.side=0;RevEnter(app,720,500000);log.Clear();
  app.Receive(Frame('M',-20,0),1024);
  RevCheck(app.reverseControl&&log.Mouse.Count==1&&log.Mouse[0].Flags==(RevMove|RevAbsolute)&&
   app.reversePosX==1865,"forward M(-20,0) injects an inward absolute mouse move from the 24px inset");
  log.Clear();
  app.Receive(Frame('B',513,0),1024);app.Receive(Frame('B',514,0),1024);
  RevCheck(log.Mouse.Count==2&&log.Mouse[0].Flags==RevLeftDown&&log.Mouse[1].Flags==RevLeftUp,
   "forward B 513/514 injects left button down/up");
  log.Clear();
  app.Receive(Frame('B',516,0),1024);app.Receive(Frame('B',517,0),1024);
  RevCheck(log.Mouse.Count==2&&log.Mouse[0].Flags==RevRightDown&&log.Mouse[1].Flags==RevRightUp,
   "forward B 516/517 injects right button down/up");
  log.Clear();
  app.Receive(Frame('B',519,0),1024);app.Receive(Frame('B',520,0),1024);
  RevCheck(log.Mouse.Count==2&&log.Mouse[0].Flags==RevMiddleDown&&log.Mouse[1].Flags==RevMiddleUp,
   "forward B 519/520 injects middle button down/up");
  log.Clear();
  app.Receive(Frame('W',120,0),1024);
  RevCheck(log.Mouse.Count==1&&log.Mouse[0].Flags==RevWheel&&log.Mouse[0].Data==120,
   "forward W 120 injects one wheel notch without double inversion");
  log.Clear();
  app.Receive(Frame('K',0x41,1),1024);app.Receive(Frame('K',0x41,0),1024);
  RevCheck(log.Key.Count==2&&log.Key[0].Vk==0x41&&(log.Key[0].Flags&RevKeyUp)==0&&
   (log.Key[1].Flags&RevKeyUp)!=0,"forward K maps to local key down/up");
  app.Receive(Frame('K',0x41,0),1024);
  RevCheck(log.Key.Count==2,"duplicate key-up is ignored");
  log.Clear();app.ReverseAbort(false,false);
  RevCheck(!app.reverseControl&&app.reverseKeys.Count==0,"forward-injected state cleans up on exit");
  Console.WriteLine("OK Windows-to-Windows forward M/B/W/K injects through reverse input path");
  // OTi Windows lands 30px inside the shared edge. Small outward motion before
  // arming must not exit; moving deep into the target screen arms edge-exit,
  // after which returning to the shared edge exits naturally.
  RevReset(app,log);app.side=0;app.otiCable=true;app.cableLink="OTi 2213";
  RevEnter(app,720,500000);
  RevCheck(app.reverseControl&&app.reversePosX==1889&&app.reversePosY==540&&app.reverseScale==1.0,
   "OTi Windows reverse entry lands 30px inside the shared edge at 1:1 pixel scale");
  log.Clear();app.Receive(Frame('S',50,0),1024);app.Receive(Frame('M',20,0),1024);
  RevCheck(app.reverseControl&&app.reversePosX==1899,
   "OTi Windows S gain 50 halves motion and tiny outward move before arming does not exit");
  app.Receive(Frame('S',100,0),1024);
  app.Receive(Frame('M',-400,0),1024);
  RevCheck(app.reverseControl&&app.reverseExitArmed,"OTi Windows deep inward motion arms edge exit");
  log.Clear();app.Receive(Frame('M',100,0),1024);
  RevCheck(app.reverseControl,"armed OTi Windows target stays inside until shared edge");
  app.Receive(Frame('M',400,0),1024);
  RevCheck(!app.reverseControl,"armed OTi Windows target exits after reaching shared edge");
  app.otiCable=false;app.cableLink="";app.ReverseAbort(false,false);
 }

 static void RevTestSideSending(Bridge app,RevLog log){
  RevReset(app,log);app.side=2;
  RevDrainFrames(app);
  app.ReverseTickUI();
  var frames=RevDrainFrames(app);
  var sf=RevFrameOf(frames,'s');
  RevCheck(sf!=null,"ReverseTickUI sends s once online+ready");
  RevCheck(BitConverter.ToInt32(sf,4)==2&&BitConverter.ToInt32(sf,8)==1&&BitConverter.ToInt32(sf,12)==0,"s carries side in x, y=1, empty payload");
  RevDrainFrames(app);
  app.ReverseTickUI();
  RevCheck(!RevHasOp(RevDrainFrames(app),'s'),"s is throttled to ~1s while side is unchanged");
  app.side=3;
  app.ReverseTickUI();
  sf=RevFrameOf(RevDrainFrames(app),'s');
  RevCheck(sf!=null&&BitConverter.ToInt32(sf,4)==3,"side change produces s on the next tick");
  app.ready=false;app.ReverseTickUI();
  RevCheck(!RevHasOp(RevDrainFrames(app),'s'),"no s while not ready");
  app.ready=true;app.online=false;app.ReverseTickUI();
  RevCheck(!RevHasOp(RevDrainFrames(app),'s'),"no s while offline");
  app.ReverseTickUI();
  RevCheck(!RevHasOp(RevDrainFrames(app),'s'),"still no s while offline");
  RevCheck(app.reverseLastSide==-1&&app.reverseLastSideSent==0,"offline resets the s schedule");

  // full TickUI wiring: TickUI must call ReverseTickUI and queue s
  RevReset(app,log);app.side=1;
  app.last=InputStamp();
  app.announced=true;
  app.TickUI();
  frames=RevDrainFrames(app);
  sf=RevFrameOf(frames,'s');
  RevCheck(sf!=null&&BitConverter.ToInt32(sf,4)==1,"TickUI queues s with current side");
  Console.WriteLine("OK s periodic/on-change send and TickUI wiring");
 }

 static void RevTestHooks(Bridge app,RevLog log){
  IntPtr buf=Marshal.AllocHGlobal(32);
  try{
   // local non-injected key steals back, releases held state, sends z, passes event through
   RevReset(app,log);app.side=0;RevEnter(app,720,500000);
   app.Receive(Frame('j',0,3),1024);
   log.Clear();RevDrainFrames(app);
   RevKeyStruct(buf,0x41,0);
   IntPtr r=app.KeyEvent(0,IntPtr.Zero,buf);
   RevCheck(r==IntPtr.Zero,"local key is passed through CallNextHookEx");
   RevCheck(!app.reverseControl,"local non-injected key steals reverse control back");
   RevCheck(app.reverseMods==0&&app.reverseKeys.Count==0,"local key steal releases held state");
   RevCheck(RevHasKey(log.Key,0x11,false),"local key steal injects Ctrl release");
   RevCheck(RevHasOp(RevDrainFrames(app),'z'),"local key steal sends z");

   // injected key (LLKHF_INJECTED = 0x10) is ignored: no steal, no z, no forwarding
   RevReset(app,log);app.side=0;RevEnter(app,720,500000);
   app.Receive(Frame('j',0,3),1024);
   log.Clear();RevDrainFrames(app);
   RevKeyStruct(buf,0x41,0x10);
   r=app.KeyEvent(0,IntPtr.Zero,buf);
   RevCheck(r==IntPtr.Zero,"injected key passed through to the target app");
   RevCheck(app.reverseControl&&app.reverseMods==RevCtrl&&app.reverseKeys.Count==0,"injected key does not steal or change state");
   RevCheck(RevDrainFrames(app).Count==0,"injected key sends no z");
   RevKeyStruct(buf,120,0x10);
   r=app.KeyEvent(0,IntPtr.Zero,buf);
   RevCheck(r==IntPtr.Zero&&app.reverseControl,"injected F9 is ignored too");

   // injected mouse move (LLMHF_INJECTED = 0x01) ignored; local mouse move steals
   RevReset(app,log);app.side=0;RevEnter(app,720,500000);log.Clear();
   RevMouseStruct(buf,500,500,1);
   r=app.MouseEvent(0,(IntPtr)512,buf);
   RevCheck(r==IntPtr.Zero&&app.reverseControl,"injected mouse move ignored, no steal");
   RevCheck(RevDrainFrames(app).Count==0,"injected mouse move sends no z");
   app.Receive(Frame('j',0,3),1024);
   log.Clear();
   RevMouseStruct(buf,501,500,0);
   r=app.MouseEvent(0,(IntPtr)512,buf);
   RevCheck(r==IntPtr.Zero&&!app.reverseControl,"local non-injected mouse move steals back and is allowed through");
   RevCheck(app.reverseMods==0,"local mouse steal releases held modifiers");
   RevCheck(RevHasKey(log.Key,0x11,false),"local mouse steal injects Ctrl release");
   RevCheck(RevHasOp(RevDrainFrames(app),'z'),"local mouse steal sends z");
   log.Clear();RevMouseStruct(buf,502,500,1);
   app.MouseEvent(0,(IntPtr)512,buf);
   RevCheck(log.Mouse.Count==0&&log.Key.Count==0,"after exit injected events just pass through");

   // local F9 is swallowed and exits with z; the hotkey's WM_HOTKEY must not enter forward control
   RevReset(app,log);app.side=0;RevEnter(app,720,500000);log.Clear();
   RevKeyStruct(buf,120,0);
   r=app.KeyEvent(0,IntPtr.Zero,buf);
   RevCheck(r==(IntPtr)1,"local F9 swallowed by the keyboard hook during reverse control");
   RevCheck(!app.reverseControl,"local F9 exits reverse control");
   RevCheck(RevHasOp(RevDrainFrames(app),'z'),"local F9 sends z");
   Message wm=Message.Create(IntPtr.Zero,786,IntPtr.Zero,IntPtr.Zero);
   app.WndProc(ref wm);
   RevCheck(!app.active,"WM_HOTKEY for the same F9 is suppressed (no forward Windows->Mac control)");
  }finally{Marshal.FreeHGlobal(buf);}
  Console.WriteLine("OK hook handling: injected events ignored, local key/mouse steal, F9 exit and WM_HOTKEY suppression");
 }

 static void RevTestValidation(Bridge app,RevLog log){
  RevReset(app,log);
  byte[] one={1};
  byte[][] bad={
   Frame('n',0,0,one),Frame('i',720,500000,one),Frame('z',0,0,one),
   Frame('o',0,1,one),Frame('v',1,0,one),Frame('j',65,1,one),
   Frame('i',0,500000),Frame('i',720,-1),Frame('i',720,1000001),Frame('i',100001,0),
   Frame('o',3,1),Frame('o',-1,1),Frame('o',0,2),
   Frame('n',1000001,0),Frame('n',0,-1000001),
   Frame('v',1001,0),Frame('v',0,-1001),
   Frame('j',256,0),Frame('j',-1,0),Frame('j',0,16),Frame('j',65,-1)
  };
  int rejected=0;
  foreach(byte[] f in bad){
   try{app.Receive(f,1024);}
   catch(InvalidDataException){rejected++;continue;}
   catch(Exception e){throw new Exception("wrong exception for op="+(char)f[3]+": "+e.GetType().Name);}
   throw new Exception("malformed reverse frame accepted: op="+(char)f[3]+" x="+BitConverter.ToInt32(f,4)+" y="+BitConverter.ToInt32(f,8)+" len="+BitConverter.ToInt32(f,12));
  }
  RevCheck(rejected==bad.Length,"all malformed frames rejected with InvalidDataException");
  RevCheck(!app.reverseControl&&log.Mouse.Count==0&&log.Key.Count==0&&log.Warps.Count==0,"malformed frames have no side effects");
  // valid frames with valid parameters but no active session are silently ignored
  app.Receive(Frame('n',-10,10),1024);app.Receive(Frame('o',0,1),1024);app.Receive(Frame('v',1,0),1024);app.Receive(Frame('j',0,3),1024);app.Receive(Frame('z'),1024);
  RevCheck(log.Mouse.Count==0&&log.Key.Count==0&&!app.reverseControl,"valid frames ignored while not in reverse control");
  Console.WriteLine("OK reverse frame validation ("+rejected+" malformed frames rejected)");
 }

 static void RevTestGating(Bridge app,RevLog log){
  RevReset(app,log);app.permitted=false;RevEnter(app,720,500000);
  RevCheck(!app.reverseControl,"i ignored without Mac accessibility permission");
  RevReset(app,log);app.ready=false;RevEnter(app,720,500000);
  RevCheck(!app.reverseControl,"i ignored before both lanes are ready");
  RevReset(app,log);app.online=false;RevEnter(app,720,500000);
  RevCheck(!app.reverseControl,"i ignored before the handshake is online");
  RevReset(app,log);app.active=true;RevEnter(app,720,500000);
  RevCheck(!app.reverseControl,"i ignored while Windows->Mac forward control is active");
  app.active=false;

  RevReset(app,log);app.side=0;RevEnter(app,720,500000);log.Clear();
  RevCheck(Math.Abs(app.reverseScale-1.5)<1e-12,"first enter scale 1.5");
  RevEnter(app,2160,100000);
  RevCheck(app.reverseControl&&Math.Abs(app.reverseScale-0.5)<1e-12,"re-entry while active recomputes scale");
  RevCheck(log.Warps.Count==1&&log.Warps[0].X==1895&&log.Warps[0].Y==108,"re-entry re-warps 24px inside the edge to new ratio (0.1*1079=107.9 -> 108)");
  Console.WriteLine("OK gating (permission/ready/online/forward-control) and re-entry");
 }

 static void RevTestFailAndClose(Bridge app,RevLog log){
  // Fail(): releases everything, does not queue z (link is down)
  RevReset(app,log);app.side=0;RevEnter(app,720,500000);
  app.Receive(Frame('j',0,3),1024);
  app.Receive(Frame('j',65,3),1024);
  app.Receive(Frame('o',0,1),1024);
  RevCheck(app.reverseControl&&app.reverseMods==RevCtrl&&app.reverseKeys.Contains(65)&&app.reverseButtons[0],"state held before Fail");
  log.Clear();RevDrainFrames(app);
  app.Fail("reverse cleanup test");
  RevCheck(!app.reverseControl&&app.reverseMods==0&&app.reverseKeys.Count==0&&!app.reverseButtons[0],"Fail releases all reverse state");
  RevCheck(RevHasKey(log.Key,65,false)&&RevHasKey(log.Key,0x11,false),"Fail injects key and Ctrl releases");
  RevCheck(log.Mouse.Count==1&&log.Mouse[0].Flags==RevLeftUp,"Fail injects left-button release");
  RevCheck(!RevHasOp(RevDrainFrames(app),'z'),"Fail does not queue z (the link is down)");
  RevCheck(app.stop&&!app.online&&!app.ready,"Fail stopped the session");

  // FormClosing: reverse cleanup runs before the existing Q shutdown handshake
  RevReset(app,log);app.side=0;RevEnter(app,720,500000);
  app.Receive(Frame('j',0,3),1024);
  app.Receive(Frame('o',1,1),1024);
  log.Clear();RevDrainFrames(app);
  var mi=typeof(Form).GetMethod("OnFormClosing",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
  RevCheck(mi!=null,"Form.OnFormClosing found via reflection");
  mi.Invoke(app,new object[]{new FormClosingEventArgs(CloseReason.UserClosing,false)});
  RevCheck(!app.reverseControl&&app.reverseMods==0&&!app.reverseButtons[1],"FormClosing releases reverse state");
  RevCheck(RevHasKey(log.Key,0x11,false)&&RevHasMouse(log.Mouse,RevRightUp),"FormClosing injects modifier/button releases");
  var frames=RevDrainFrames(app);
  int zi=-1,qi=-1;
  for(int i=0;i<frames.Count;i++){if(frames[i][3]=='z'&&zi<0)zi=i;if(frames[i][3]=='Q'&&qi<0)qi=i;}
  RevCheck(zi>=0,"FormClosing queues z for the Mac");
  RevCheck(qi>=0,"FormClosing still queues the existing Q handshake");
  RevCheck(zi<qi,"z is queued before Q");
  RevCheck(app.stop,"FormClosing stopped the session");
  Console.WriteLine("OK Fail and FormClosing cleanup (releases injected state; FormClosing sends z before Q)");
 }

 public static void TestReverseInput(){
  var log=new RevLog();
  using(Bridge app=new Bridge(8,137)){
   RevCheck(app.reverseInitialized,"Bridge constructor ran ReverseInit");
   RevCheck(!app.reverseControl&&app.reverseMods==0&&app.reverseKeys.Count==0&&
    !app.reverseButtons[0]&&!app.reverseButtons[1]&&!app.reverseButtons[2],"fresh instance has empty reverse state");
   RevCheck(app.reverseTimeoutMs==5000&&app.reverseSideIntervalMs==1000,"default timeout/side intervals");
   app.reverseTestWidth=1920;app.reverseTestHeight=1080;
   app.reverseWarpSink=delegate(int x,int y){log.Warps.Add(new Point(x,y));};
   app.reverseMouseSink=delegate(uint f,int x,int y,uint data){log.Mouse.Add(new RevMouseRec{Flags=f,Dx=x,Dy=y,Data=data});};
   app.reverseKeySink=delegate(byte vk,byte scan,uint f){log.Key.Add(new RevKeyRec{Vk=vk,Scan=scan,Flags=f});};
   Console.WriteLine("OK constructor state and offline injection seams");

   RevTestEnterAndMove(app,log);
   RevTestEdges(app,log);
   RevTestModifiers(app,log);
   RevTestButtonsWheel(app,log);
   RevTestCleanup(app,log);
   RevTestTimeoutAndRevocation(app,log);
   RevTestSideSending(app,log);
   RevTestHooks(app,log);
    RevTestValidation(app,log);
    RevTestGating(app,log);
    RevTestWindowsForwardInput(app,log);
    RevTestFailAndClose(app,log); // must run last: queues Q, sets stop
  }
 }
}
