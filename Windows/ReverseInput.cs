using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;


#pragma warning disable 0414,0649 // test seams/state flags are read or assigned by ReverseInputTest.cs

// Mac -> Windows reverse keyboard/mouse input (protocol v1, docs/round-04/reverse-input-protocol.md).
//
// Only the existing input lane is used (OUT 08 -> IN 89): the reverse opcodes
// i/n/o/v/j/z are lowercase and are not in DATAOPS,
// so ReadLane already accepts them on the input lane and rejects them on the
// data lane.  Nothing here touches the Windows -> Mac state (active/downKeys,
// M/B/W/K/I/S/X/R frames) or the clipboard/file/mount protocols.
//
// Injection is done with mouse_event/keybd_event so Windows stamps every event
// with LLMHF_INJECTED / LLKHF_INJECTED; the low-level hooks ignore those events
// and only local, non-injected input steals control back (sends z, releases
// everything, then lets the local event through).
partial class Bridge {
 [DllImport("user32.dll")] static extern void mouse_event(uint dwFlags,uint dx,uint dy,uint dwData,UIntPtr dwExtraInfo);
 [DllImport("user32.dll")] static extern void keybd_event(byte bVk,byte bScan,uint dwFlags,UIntPtr dwExtraInfo);
 [DllImport("user32.dll")] static extern uint MapVirtualKey(uint uCode,uint uMapType);
 [StructLayout(LayoutKind.Sequential)] struct RevCursorInfo { public int cbSize; public int flags; public IntPtr hCursor; public int x; public int y; }
 [DllImport("user32.dll")] static extern bool GetCursorInfo(ref RevCursorInfo ci);
 [DllImport("user32.dll")] static extern int ShowCursor(bool show);
 bool RevCursorShowing(){
  RevCursorInfo ci=new RevCursorInfo();ci.cbSize=Marshal.SizeOf(typeof(RevCursorInfo));
  return !GetCursorInfo(ref ci)||(ci.flags&1)!=0;
 }
 // Best-effort safety net for a cursor that another KVM/tool left hidden before
 // the Mac -> Windows transition.  We normally never call ShowCursor; only do
 // it when Win32 reports CURSOR_SHOWING is absent at reverse entry.
 void EnsureReverseCursorVisible(){
  if(reverseTestWidth>0)return;
  if(RevCursorShowing()){ Trace("rev cursor ensure showing=True"); return; }
  int added=0;
  for(int i=0;i<4;i++){
   ShowCursor(true);added++;
   if(RevCursorShowing())break;
  }
  Trace("rev cursor ensure added="+added+" showing="+(RevCursorShowing()?"True":"False"));
 }

 // mouse_event flags
 const uint RevAbsolute=0x8000,RevMove=0x0001,RevLeftDown=0x0002,RevLeftUp=0x0004,RevRightDown=0x0008,RevRightUp=0x0010,
  RevMiddleDown=0x0020,RevMiddleUp=0x0040,RevWheel=0x0800,RevHWheel=0x1000;
 // keybd_event flags
 const uint RevKeyUp=0x0002,RevExtended=0x0001;
 // j-frame modifier bits (bit0 is press/release; bits 1..3 are shared with the wire format)
 const int RevCtrl=2,RevAlt=4,RevShift=8;
 const int RevWheelLinesMax=1000,RevMoveMax=1000000,RevMacHeightMax=100000,RevEnterRatioMax=1000000;
 // Mac target side (main.m enterForwardControl) lands the Windows->Mac cursor
 // 24px inside the shared edge so a tiny pull-back does not hand control back.
 // Mirror that inset for the Mac->Windows reverse target: landing exactly on the
 // edge made a single reversed mouse sample (or the warp settling) exit within
 // milliseconds and looked like "needs several tries to cross".
 const int RevMacPathInset=24;
 static readonly int[] ReverseModBits={RevCtrl,RevAlt,RevShift};
 static readonly int[] ReverseModVks={0x11,0x12,0x10}; // VK_CONTROL, VK_MENU, VK_SHIFT

 readonly object reverseLock=new object();
 volatile bool reverseControl;              // Mac currently owns this PC's keyboard/mouse
 int reverseMods;                           // RevCtrl | RevAlt | RevShift
 readonly HashSet<int> reverseKeys=new HashSet<int>(); // non-modifier VKs held by injection
 readonly bool[] reverseButtons=new bool[3];
 double reverseScale=1,reverseRemX,reverseRemY,reversePosX,reversePosY;
 int reverseGainPercent=100;
 int reverseSide=-1;
 bool reverseExitArmed;
 long reverseLastFrame;                     // InputStamp() of last accepted i/n/o/v/j
 int reverseLastSide=-1;long reverseLastSideSent;
 int reverseF9Tick;                         // tick of an F9 consumed by the low-level hook
 bool reverseInitialized;

 // Offline-test seams.  Production leaves these at their defaults (null sinks ->
 // real Win32 calls, -1 -> real primary screen, default timeouts).
 internal int reverseTestWidth=-1,reverseTestHeight=-1;
 internal int reverseTimeoutMs=5000,reverseSideIntervalMs=1000;
 internal Action<int,int> reverseWarpSink;
 internal Action<uint,int,int,uint> reverseMouseSink;
 internal Action<byte,byte,uint> reverseKeySink;

 // Called once from the Bridge constructor so a fresh instance starts with a
 // fully defined reverse-input state (important after UI restarts).
 void ReverseInit(){
  lock(reverseLock){
   reverseControl=false;reverseMods=0;reverseKeys.Clear();
   for(int i=0;i<3;i++)reverseButtons[i]=false;
   reverseScale=1;reverseRemX=reverseRemY=0;reversePosX=reversePosY=0;reverseSide=-1;
   reverseLastFrame=0;reverseLastSide=-1;reverseLastSideSent=0;
   reverseF9Tick=unchecked(Environment.TickCount-100000);
   reverseInitialized=true;
  }
 }

 // If a previous Windows process was killed while it held Mac-injected keys
 // (Control mapped to VK_LWIN etc.), the logical key state can outlive it and
 // make every later keystroke act like Win/Ctrl is stuck. Release the modifier
 // set once at startup; key-ups for keys that are already up are harmless.
 void ReverseReleaseStuckModifiers(){
  byte[] mods={0x5B,0x5C,0x10,0x11,0x12,0xA0,0xA1,0xA2,0xA3,0xA4,0xA5};
  foreach(byte vk in mods){
   try{keybd_event(vk,(byte)MapVirtualKey(vk,0),RevKeyUp|((vk==0x5B||vk==0x5C)?RevExtended:0),UIntPtr.Zero);}catch{}
  }
 }
 static bool IsReverseInputOp(char op){return "inovjz".IndexOf(op)>=0;}

 // Windows -> Windows peer: source frames arrive as uppercase M/W/B/K. Reuse
 // the existing injection primitives (cursor position check, held-key cleanup,
 // edge exit) so local input can safely take control back at any time.
 void ForwardToReverse(char op,int x,int y,int len){
  if(len!=0)throw new InvalidDataException("Invalid forward input payload");
  lock(reverseLock){
   if(!reverseControl)return;
   if(op=='M'){
    if(x<-RevMoveMax||x>RevMoveMax||y<-RevMoveMax||y>RevMoveMax)throw new InvalidDataException("Invalid forward motion");
    reverseLastFrame=InputStamp();ReverseMoveLocked(x,y);
   }else if(op=='W'){
    if(x==0)return;
    int lines=x/120;if(lines==0)lines=x>0?1:-1;
    lines=Math.Max(-RevWheelLinesMax,Math.Min(RevWheelLinesMax,lines));
    reverseLastFrame=InputStamp();
    ReverseMouse(RevWheel,0,0,unchecked((uint)(lines*120)));
   }else if(op=='B'){
   int button;bool down;
    if(x==513){button=0;down=true;}else if(x==514){button=0;down=false;}
    else if(x==516){button=1;down=true;}else if(x==517){button=1;down=false;}
    else if(x==519){button=2;down=true;}else if(x==520){button=2;down=false;}
    else return;
    reverseLastFrame=InputStamp();ReverseButtonLocked(button,down);
   }else if(op=='K'){
    if(x<0||x>255)throw new InvalidDataException("Invalid forward key");
    bool down=(y&1)!=0;
    reverseLastFrame=InputStamp();
    if(down){reverseKeys.Add(x);ReverseKey(x,true);}
    else if(reverseKeys.Remove(x))ReverseKey(x,false);
   }
  }
 }

 // Keep injection and edge decisions on the thread that owns the hooks.
 // Reject stale input rather than playing an old click after a modal stall.
 int reverseAccepted,reverseDeclined,misplacedClicks,captureLosses;
 const int LinkMouseTag=0x4c423531;
 int wheelSent;
 // Mouse utilities may synthesize WM_MOUSEWHEEL. Only our own injected
 // events must be excluded from forwarding when this PC controls the Mac.
 static bool AllowInjectedWheel(int msg,bool forward,bool reverse,long tag){
  return msg==522&&forward&&!reverse&&tag!=LinkMouseTag;
 }
 string InputSummary(){
  return "滚轮发送 "+wheelSent+"   Mac 接管 "+reverseAccepted+" 次   拒绝 "+reverseDeclined+
         "   拦截错位点击 "+misplacedClicks+"   本机光标偏移 "+captureLosses;
 }
void DispatchReverse(char op,int x,int y,int len){
  if(len!=0)throw new InvalidDataException("Invalid reverse payload");
  if(closing||stop||!online)return;
  // Apply reverse frames in order on the frame-receiving thread (both the Mac
  // path and the OTi Windows tunnel). Marshalling each frame through the UI
  // queue added latency, and its 333 ms stale guard used to abort the whole
  // reverse session when a scroll or fast-typing burst queued frames up.
  // None of ReverseFrame needs the UI thread: Note/LinkNotice already marshal.
  lock(reverseLock){
   try{ReverseFrame(op,x,y,len);}
   catch(InvalidDataException e){Fail(e.Message);}
  }
}

 // Shared by the input dispatcher and the offline test receiver.
 void ReverseFrame(char op,int x,int y,int len){
  if(op=='z'){
   if(len!=0)throw new InvalidDataException("Invalid reverse frame");
   lock(reverseLock){ReverseExitLocked(false,true);role.ClearControl();}
   return;
  }
  if(op=='i'){
   if(len!=0)throw new InvalidDataException("Invalid reverse frame");
   if(x<1||x>RevMacHeightMax||y<0||y>RevEnterRatioMax)throw new InvalidDataException("Invalid reverse enter");
   lock(reverseLock){
    if(stop||!online)return;
    if(!ready||!permitted||!allowRemote||active){reverseDeclined++;Send('z');return;}
    ReverseEnterLocked(x,y);
    if(reverseControl){reverseAccepted++;role.Direction=LinkDirection.FromPeer;role.Phase=LinkPhase.Active;}
    else{reverseDeclined++;role.ClearControl();}
    Send(role.PeerV2?(reverseControl?'2':'3'):(reverseControl?'a':'z'));
   }
   return;
  }
  if(len!=0)throw new InvalidDataException("Invalid reverse frame");
  if(op=='n'){
   if(x<-RevMoveMax||x>RevMoveMax||y<-RevMoveMax||y>RevMoveMax)throw new InvalidDataException("Invalid reverse motion");
   lock(reverseLock){
    if(!reverseControl)return;
    reverseLastFrame=InputStamp();
    ReverseMoveLocked(x,y);
   }
   return;
  }
  if(op=='o'){
   if(x<0||x>2||y<0||y>1)throw new InvalidDataException("Invalid reverse button");
   lock(reverseLock){
    if(!reverseControl)return;
    reverseLastFrame=InputStamp();
    ReverseButtonLocked(x,y==1);
   }
   return;
  }
  if(op=='v'){
   if(x<-RevWheelLinesMax||x>RevWheelLinesMax||y<-RevWheelLinesMax||y>RevWheelLinesMax)throw new InvalidDataException("Invalid reverse wheel");
   lock(reverseLock){
    if(!reverseControl)return;
    reverseLastFrame=InputStamp();
    ReverseWheelLocked(x,y);
   }
   return;
  }
  if(op=='j'){
   if(x<0||x>255||(y&~15)!=0)throw new InvalidDataException("Invalid reverse key");
   lock(reverseLock){
    if(!reverseControl)return;
    reverseLastFrame=InputStamp();
    ReverseKeyLocked(x,y);
   }
   return;
  }
  throw new InvalidDataException("Invalid reverse frame");
 }

 // Called from TickUI every ~300 ms: sends `s` (side, at most once per second or
 // on change), enforces the reverse inactivity timeout and revokes control when
 // the session/authorization is gone.
 void ReverseTickUI(){
  long now=InputStamp();
  lock(reverseLock){
   if(reverseControl){
    if(!online||!ready||!permitted)ReverseExitLocked(!stop,true);
    else if(reverseTimeoutMs>0&&now-reverseLastFrame>reverseTimeoutMs*System.Diagnostics.Stopwatch.Frequency/1000){
     Trace("reverse timeout");
     ReverseExitLocked(true,true);
    }
   }
   if(online&&ready&&!stop){
    bool changed=side!=reverseLastSide;
    if(changed||reverseLastSideSent==0||now-reverseLastSideSent>=reverseSideIntervalMs*System.Diagnostics.Stopwatch.Frequency/1000){
     reverseLastSide=side;reverseLastSideSent=now;
     Send('s',side,1); // y=1 advertises explicit accept/reject
    }
   }else{reverseLastSide=-1;reverseLastSideSent=0;}
  }
 }

 // Fail/FormClosing cleanup (release everything, optionally tell the Mac with z).
 void ReverseAbort(bool sendZ){ReverseAbort(sendZ,true);}
 void ReverseAbort(bool sendZ,bool notify){
  lock(reverseLock)ReverseExitLocked(sendZ,notify);
 }

 void ReverseEnterLocked(int macHeight,int ratio){
  int w,h;ReverseScreenSize(out w,out h);
  if(w<2||h<2)return;
  if(reverseControl)ReverseReleaseLocked(); // re-entry: drop anything held from a previous entry
  double r=Math.Max(0,Math.Min(RevEnterRatioMax,(double)ratio))/RevEnterRatioMax;
  double px,py;
  int s=side;
  // Windows→Windows OTi sources park their own cursor 30 px inside the shared
  // edge and send relative motion. Land the target cursor at the same inset so
  // moving back toward the edge returns naturally; starting exactly on the edge
  // would exit on the very first outward step.
  // Mac→Windows sources also start from relative motion, and the first samples
  // after entering can point back toward the edge (warp settling or a reversed
  // flick). Keep the same 24px inset the Mac target uses for Windows→Mac.
  int maxInset=Math.Min(30,Math.Min(w,h)/4);
  int inset=cableLink=="OTi 2213"?Math.Max(0,maxInset):Math.Max(0,Math.Min(RevMacPathInset,Math.Min(w,h)/4));
  // The peer's cursor crosses from its shared edge onto ours; when the two
  // computers are offset (diagonal layout) the landing point shifts with it.
  if(s==0){px=w-1-inset;py=Math.Round(r*(h-1),MidpointRounding.AwayFromZero)+edgeShift*h;}
  else if(s==1){px=inset;py=Math.Round(r*(h-1),MidpointRounding.AwayFromZero)+edgeShift*h;}
  else if(s==2){px=Math.Round(r*(w-1),MidpointRounding.AwayFromZero)+edgeShift*w;py=inset;}
  else{px=Math.Round(r*(w-1),MidpointRounding.AwayFromZero)+edgeShift*w;py=h-1-inset;}
  px=Math.Max(0,Math.Min(w-1,px));py=Math.Max(0,Math.Min(h-1,py));
  reverseSide=s;
  reverseScale=cableLink=="OTi 2213"?1.0:(double)h/macHeight;
  reverseGainPercent=100;
  reverseRemX=reverseRemY=0;
  reversePosX=Math.Max(0,Math.Min(w-1,px));reversePosY=Math.Max(0,Math.Min(h-1,py));
  reverseControl=true;reverseLastFrame=InputStamp();
  reverseExitArmed=cableLink!="OTi 2213";
  EnsureReverseCursorVisible();
  ReverseWarp((int)reversePosX,(int)reversePosY);
  Trace("reverse enter side="+s+" macH="+macHeight+" scale="+reverseScale.ToString("0.####",System.Globalization.CultureInfo.InvariantCulture)+" gain="+reverseGainPercent);
  Note("对端正在控制 Windows · F9 或本地键鼠抢回");
 }

 // Releases everything while reverseControl is still true, so the low-level
 // hooks ignore our own injected release events.  Then clears the state; z is
 // sent after the releases (and never echoed for an incoming z).
 void ReverseExitLocked(bool sendZ,bool notify){
  if(!reverseControl)return;
  ReverseReleaseLocked();
  reverseControl=false;BlockEdge();role.ClearControl();
  reverseRemX=reverseRemY=0;reverseSide=-1;reverseLastFrame=0;reverseExitArmed=false;
  if(sendZ)Send(role.PeerV2?'3':'z',0,0);
  if(notify)Note("已退出对端控制");
 }

 void ReverseReleaseLocked(){
  for(int i=0;i<3;i++){
   if(!reverseButtons[i])continue;
   reverseButtons[i]=false;
   ReverseMouse(ReverseButtonFlag(i,false),0,0,0);
  }
  if(reverseKeys.Count>0){
   var held=new List<int>(reverseKeys);
   reverseKeys.Clear();
   for(int i=held.Count-1;i>=0;i--)ReverseKey(held[i],false);
  }
  ReverseApplyModsLocked(0);
  // Defensive: Windows/Super injected for Mac Control→Win must never survive a
  // handoff even if its key-up frame was lost or never tracked.
  ReverseKey(0x5B,false);ReverseKey(0x5C,false);
 }

 void ReverseApplyModsLocked(int mods){
  mods&=14;
  for(int i=0;i<3;i++){
   int bit=ReverseModBits[i];bool want=(mods&bit)!=0,have=(reverseMods&bit)!=0;
   if(want==have)continue;
   if(want)reverseMods|=bit;else reverseMods&=~bit;
   ReverseKey(ReverseModVks[i],want);
  }
 }

 void ReverseMoveLocked(int dx,int dy){
  int w,h;ReverseScreenSize(out w,out h);
  double maxStep=Math.Max(w,h)*4.0;
  double scale=reverseScale*reverseGainPercent/100.0;
  double fx=dx*scale+reverseRemX,fy=dy*scale+reverseRemY;
  if(fx>maxStep)fx=maxStep;else if(fx<-maxStep)fx=-maxStep;
  if(fy>maxStep)fy=maxStep;else if(fy<-maxStep)fy=-maxStep;
  int ix=(int)Math.Truncate(fx),iy=(int)Math.Truncate(fy);
  reverseRemX=fx-ix;reverseRemY=fy-iy;
  if(ix==0&&iy==0)return;
  double nx=reversePosX+ix,ny=reversePosY+iy;
  // Only motion that actually heads into/through the exit edge ends the session.
  // Entry lands inside that edge (24px on the Mac path, 30px on OTi), so small
  // moves near the edge or pure perpendicular motion stay; the owner has to
  // travel back across the inset to reach the shared edge and return.
  // OTi Windows relative motion starts only 30px inside the target edge.
  // Arm edge-exit only after the cursor has genuinely travelled into the
  // target screen; this gives the whole remote screen range and avoids the
  // first small outward move returning control immediately.
  if(cableLink=="OTi 2213"&&!reverseExitArmed){
   double inward=reverseSide==0?w-1-nx:reverseSide==1?nx:reverseSide==2?ny:h-1-ny;
   double arm=Math.Max(120.0,(reverseSide<2?w:h)*0.08);
   if(inward>=arm)reverseExitArmed=true;
  }
  bool exit=reverseExitArmed&&(reverseSide==0?(ix>0&&nx>=w-1):
           reverseSide==1?(ix<0&&nx<=0):
           reverseSide==2?(iy<0&&ny<=0):
                        (iy>0&&ny>=h-1));
  reversePosX=Math.Max(0,Math.Min(w-1,nx));reversePosY=Math.Max(0,Math.Min(h-1,ny));
  ReverseAbsolute((int)reversePosX,(int)reversePosY,w,h);
  if(exit&&!reverseButtons[0]&&!reverseButtons[1]&&!reverseButtons[2]){
   Trace("reverse edge exit side="+reverseSide+" x="+reversePosX+" y="+reversePosY);
   ReverseExitLocked(true,true);
  }
 }

 bool ReversePositionMatches(){
  if(reverseTestWidth>0)return true;
  Point actual;
  return GetCursorPos(out actual)&&Math.Abs(actual.X-reversePosX)<=2&&Math.Abs(actual.Y-reversePosY)<=2;
 }

 void ReverseButtonLocked(int button,bool down){
  Point actual;GetCursorPos(out actual);
  if(reverseButtons[button]==down)return;
  Trace("rev button b="+button+" down="+down+" pos="+(int)reversePosX+","+(int)reversePosY+" actual="+actual.X+","+actual.Y);
  if(down&&!ReversePositionMatches()){
   if(cableLink=="OTi 2213"){
    // Relative motion can lag the injected absolute cursor by more than the
    // strict Mac-path tolerance. The user clicks what is actually under the
    // cursor, so accept and resync our tracked position instead of dropping
    // the control session on a normal move-then-click.
    reversePosX=actual.X;reversePosY=actual.Y;
   }else{
   Trace("rev button rejected mismatch planned="+(int)reversePosX+","+(int)reversePosY+" actual="+actual.X+","+actual.Y);
   misplacedClicks++;
   ReverseExitLocked(true,false);
   UI(delegate{LinkNotice("Windows 光标位置不一致，已拦截点击并归还控制",true);});
   return;
   }
  }
  reverseButtons[button]=down;
  ReverseMouse(ReverseButtonFlag(button,down),0,0,0);
 }

void ReverseWheelLocked(int vertical,int horizontal){
  if(invertWheel){vertical=-vertical;horizontal=-horizontal;}
  if(vertical!=0)ReverseMouse(RevWheel,0,0,unchecked((uint)(vertical*120)));
  if(horizontal!=0)ReverseMouse(RevHWheel,0,0,unchecked((uint)(horizontal*120)));
}

 static int ReverseModBitForVk(int vk){
  switch(vk){
   case 0x10:case 0xA0:case 0xA1:return RevShift;
   case 0x11:case 0xA2:case 0xA3:return RevCtrl;
   case 0x12:case 0xA4:case 0xA5:return RevAlt;
   default:return 0;
  }
 }

 void ReverseKeyLocked(int vk,int y){
  int mods=y&14;bool down=(y&1)!=0;
  Trace("rev key vk="+vk+" y="+y);
  if(vk==0){ReverseApplyModsLocked(mods);return;}
  int own=ReverseModBitForVk(vk);
  if(own!=0){
   // Real modifier VK (e.g. Mac sent VK_LCONTROL): its own bit follows bit0,
   // the other modifier bits describe the state of the rest of the modifiers.
   ReverseApplyModsLocked((mods&~own)|(down?own:0));
   return;
  }
  ReverseApplyModsLocked(mods);
  if(down){
   reverseKeys.Add(vk);
   ReverseKey(vk,true); // repeats are passed through as key repeats
  }else if(reverseKeys.Remove(vk))ReverseKey(vk,false);
 }

 static uint ReverseButtonFlag(int button,bool down){
  return button==0?(down?RevLeftDown:RevLeftUp):button==1?(down?RevRightDown:RevRightUp):(down?RevMiddleDown:RevMiddleUp);
 }

 static bool ReverseIsExtended(int vk){
  switch(vk){
   case 0x21:case 0x22:case 0x23:case 0x24:case 0x25:case 0x26:case 0x27:case 0x28: // PgUp/PgDn/End/Home/arrows
   case 0x2C:case 0x2D:case 0x2E:case 0x90:case 0x6F: // PrintScreen/Insert/Delete/NumLock/Divide
   case 0x5B:case 0x5C:case 0x5D:case 0xA3:case 0xA5: // Win/Apps/RCtrl/RAlt
    return true;
   default:return false;
  }
 }

 void ReverseMouse(uint flags,int dx,int dy,uint data){
  var sink=reverseMouseSink;
  if(sink!=null){sink(flags,dx,dy,data);return;}
  mouse_event(flags,unchecked((uint)dx),unchecked((uint)dy),data,new UIntPtr(LinkMouseTag));
 }

 void ReverseKey(int vk,bool down){
  uint flags=down?0u:RevKeyUp;
  if(ReverseIsExtended(vk))flags|=RevExtended;
  var sink=reverseKeySink;
  if(sink!=null){sink((byte)vk,0,flags);return;}
  byte scan=unchecked((byte)MapVirtualKey((uint)vk,0));
  keybd_event((byte)vk,scan,flags,UIntPtr.Zero);
 }

 // Map the pixel centre into Win32's absolute range. Relative mouse_event
 // would apply Windows pointer acceleration again and invalidate hit testing.
 static int AbsolutePixel(int pixel,int extent){
  return (int)(((2L*pixel+1)*32768L)/extent);
 }
 void ReverseAbsolute(int x,int y,int width,int height){
  ReverseMouse(RevMove|RevAbsolute,AbsolutePixel(x,width),AbsolutePixel(y,height),0);
 }
 void ReverseWarp(int x,int y){
  var sink=reverseWarpSink;
  if(sink!=null){sink(x,y);return;}
  int w,h;ReverseScreenSize(out w,out h);ReverseAbsolute(x,y,w,h);
 }

 void ReverseScreenSize(out int w,out int h){
  if(reverseTestWidth>0&&reverseTestHeight>0){w=reverseTestWidth;h=reverseTestHeight;return;}
  Rectangle r=InputScreen();w=r.Width;h=r.Height;
 }
}

#pragma warning restore 0414,0649
