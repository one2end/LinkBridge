#import <Cocoa/Cocoa.h>
#import <CommonCrypto/CommonDigest.h>
#include <libusb.h>
#include <stdatomic.h>
#include <signal.h>
#include <fcntl.h>
#include <sys/stat.h>
#include <unistd.h>
#import <ApplicationServices/ApplicationServices.h>
#include <IOKit/pwr_mgt/IOPMLib.h>

typedef struct {char magic[3],op; int32_t x,y,n; unsigned char data[1008];} Packet;
_Static_assert(sizeof(Packet)==1024,"packet");
#include "Session.h"
static libusb_device_handle *usb;
static NSObject *inputLock,*dataLock,*eventLock;
static CGFloat scale=1,gain=1;
static CGRect screen;
static atomic_bool failed,connected,ready,cancelSend;
#define DATAOPS "CFDEALJNGVUTOZ[]"
static atomic_bool fileEnabled,peerFiles;

static NSTextField *linkState;
static _Atomic(double) last;
static atomic_int cookie,remote;
static atomic_bool quitting,sessionOpen;
static _Atomic(double) handshakeStart;
static dispatch_semaphore_t retrySignal;
static dispatch_source_t lbHeartbeatTimer;
static id lbActivity;
static IOPMAssertionID lbSleepAssertion;
static IOPMAssertionID lbDisplayAssertion;
static BOOL recovering;
static NSString *lastFault;
static double criticalUntil;
static NSWindow *window;
static NSStatusItem *tray;
static NSTextField *status;
static NSButton *retryButton;
static BOOL occupied;
static NSPanel *hud;
static NSUInteger noticeID;

static NSInteger change;
static _Atomic(BOOL) control;
static int forwardMSamples;
static BOOL busy,buttons[3],keys[128];
static CGEventFlags flags;
static CGPoint pos;
static dispatch_queue_t upload;
static double now(void){return NSProcessInfo.processInfo.systemUptime;}
static BOOL lbPref(NSString *key,BOOL fallback){
 id v=[NSUserDefaults.standardUserDefaults objectForKey:key];
 return v?[v boolValue]:fallback;
}
// A USB session must survive the Mac's idle-sleep timer: sleep powers down
// the OTi bridge, resets both endpoints and causes a reconnect every wake.
// A user-idle system assertion has no effect once macOS enters Dark Wake (it
// may return to Maintenance Sleep even while asserted), so also keep the
// display from idling. That prevents the dark-wake -> USB reset -> assertion
// release -> sleep loop seen with the display allowed to sleep. Both
// assertions are held only while the cable is open; lid close and manual
// sleep still disconnect, and the display sleeps normally after disconnect.
static void lbKeepAwake(BOOL on){
 if(on){
  if(!lbSleepAssertion){
   IOReturn r=IOPMAssertionCreateWithName(kIOPMAssertionTypePreventUserIdleSystemSleep,
      kIOPMAssertionLevelOn,CFSTR("LinkBridge USB session"),&lbSleepAssertion);
   if(r!=kIOReturnSuccess){lbSleepAssertion=0;fprintf(stderr,"LB_SLEEP_ASSERT_FAIL %d\n",r);}
   else fprintf(stderr,"LB_SLEEP_ASSERT on\n");
  }
  if(!lbDisplayAssertion){
   IOReturn r=IOPMAssertionCreateWithName(kIOPMAssertionTypePreventUserIdleDisplaySleep,
      kIOPMAssertionLevelOn,CFSTR("LinkBridge USB session (display)"),&lbDisplayAssertion);
   if(r!=kIOReturnSuccess){lbDisplayAssertion=0;fprintf(stderr,"LB_DISPLAY_ASSERT_FAIL %d\n",r);}
   else fprintf(stderr,"LB_DISPLAY_ASSERT on\n");
  }
  fflush(stderr);
 }else{
  if(lbDisplayAssertion){
   IOPMAssertionRelease(lbDisplayAssertion);lbDisplayAssertion=0;
   fprintf(stderr,"LB_DISPLAY_ASSERT off\n");
  }
  if(lbSleepAssertion){
   IOPMAssertionRelease(lbSleepAssertion);lbSleepAssertion=0;
   fprintf(stderr,"LB_SLEEP_ASSERT off\n");
  }
  fflush(stderr);
 }
}
static void notice(NSString *s,BOOL critical){
 dispatch_async(dispatch_get_main_queue(),^{
  if(!critical&&(failed||recovering||now()<criticalUntil))return;
  if(critical)criticalUntil=now()+3;
  status.stringValue=s;
  if(!critical&&(!window.visible||window.isMiniaturized||status.hidden))return;
  if(!hud){
   hud=[[NSPanel alloc]initWithContentRect:NSMakeRect(0,0,380,42) styleMask:NSWindowStyleMaskBorderless|NSWindowStyleMaskNonactivatingPanel backing:NSBackingStoreBuffered defer:NO];
   hud.level=NSFloatingWindowLevel;hud.ignoresMouseEvents=YES;hud.hidesOnDeactivate=NO;
   hud.collectionBehavior=NSWindowCollectionBehaviorCanJoinAllSpaces|NSWindowCollectionBehaviorFullScreenAuxiliary;
   hud.backgroundColor=[NSColor colorWithWhite:.12 alpha:.94];hud.opaque=NO;
   NSTextField *text=[NSTextField labelWithString:@""];
   text.frame=NSMakeRect(14,10,352,22);text.lineBreakMode=NSLineBreakByTruncatingMiddle;text.textColor=NSColor.whiteColor;
   [hud.contentView addSubview:text];
  }
  hud.backgroundColor=critical&&recovering?[NSColor colorWithRed:.52 green:.22 blue:.07 alpha:.96]:[NSColor colorWithWhite:.12 alpha:.94];
  ((NSTextField*)hud.contentView.subviews.firstObject).stringValue=s;
  NSRect r=NSScreen.screens.firstObject.visibleFrame;
  [hud setFrameOrigin:NSMakePoint(NSMaxX(r)-400,NSMaxY(r)-62)];[hud orderFrontRegardless];
  NSUInteger tag=++noticeID;
  dispatch_after(dispatch_time(DISPATCH_TIME_NOW,(critical?4800LL:1700LL)*NSEC_PER_MSEC),dispatch_get_main_queue(),^{if(tag==noticeID)[hud orderOut:nil];});
 });
}
static void note(NSString *s){notice(s,NO);}
static void releaseInput(void);
static void reverseInputFail(void); // defined in ReverseInput.h, included below
static void fail(NSString *s){
 if(quitting||atomic_exchange(&failed,true))return;
 fprintf(stderr,"LB_FAIL %s\n",s.UTF8String?:"(null)");fflush(stderr);
 connected=ready=false;cancelSend=true;
 sessionClearControl();
 reverseInputFail();
 dispatch_async(dispatch_get_main_queue(),^{
  @synchronized(eventLock){releaseInput();}
  BOOL first=!recovering;recovering=YES;
  lastFault=[NSString stringWithFormat:@"%@  %@",[NSDateFormatter localizedStringFromDate:NSDate.date dateStyle:NSDateFormatterNoStyle timeStyle:NSDateFormatterMediumStyle],s];
  linkState.stringValue=@"连接中断 · 正在自动重连";
  linkState.textColor=NSColor.systemOrangeColor;
  tray.button.toolTip=lastFault;linkState.toolTip=lastFault;status.hidden=NO;
  status.stringValue=lastFault;
  if(first)notice([s stringByAppendingString:@" · 自动重连中"],YES);
 });
}
static Packet packet(char op,int x,int y,const void *p,int n){
 Packet b={{'L','B','5'},op,x,y,n,{0}};
 if(n)memcpy(b.data,p,n);
 return b;
}
static void writeUSB(Packet b){
#ifdef LINKBRIDGE_TEST_OUTPUT
 LINKBRIDGE_TEST_OUTPUT(b);return;
#endif
 if(failed)return;
 int outEP=strchr(DATAOPS,b.op)?10:8;
 int n=0,r=0;
 @synchronized(outEP==8?inputLock:dataLock){
  if(failed||!sessionOpen)return;
  r=libusb_bulk_transfer(usb,outEP,(unsigned char*)&b,1024,&n,600);
 }
 // A heartbeat that times out, or hits a transient I/O error, means the peer is
 // not draining endpoint 8 for a moment (wake from display sleep, interface
 // reopen, a brief scheduling/App Nap stall).  The dedicated background timer
 // will send the next heartbeat in 300 ms; do not tear the whole session down
 // over one lost control frame.  An actual unplug still returns NO_DEVICE and
 // fails immediately, and the peer's own liveness timeout bounds a dead link.
 if(r||n!=1024){
  if(outEP==8&&b.op=='H'&&r!=0&&r!=LIBUSB_ERROR_NO_DEVICE){
   static _Atomic(int) hbErrors;
   int count=atomic_fetch_add(&hbErrors,1)+1;
   if(count<=6||count%100==0){
    fprintf(stderr,"LB_HEARTBEAT_RETRY r=%s n=%d x=%d\n",libusb_error_name(r),n,count);
    fflush(stderr);
   }
   return;
  }
  fprintf(stderr,"LB_WRITE_FAIL op=%c ep=%d r=%s n=%d\n",b.op,outEP,libusb_error_name(r),n);fflush(stderr);
  NSString *why=r?[NSString stringWithUTF8String:libusb_error_name(r)]:@"short write";
  fail([NSString stringWithFormat:@"%@写入失败 · %@",outEP==10?@"文件通道":@"键鼠通道",why]);
 }
}
#define LB_SYNTHETIC_TAG 0x4c423531
static void post(CGEventRef e){
 if(!e)return;
 CGEventSetIntegerValueField(e,kCGEventSourceUserData,LB_SYNTHETIC_TAG);
 CGEventSetFlags(e,flags);CGEventPost(kCGHIDEventTap,e);CFRelease(e);
}
static int keycode(int k){
 static const int letters[]={0,11,8,2,14,3,5,4,34,38,40,37,46,45,31,35,12,15,1,17,32,9,13,7,16,6};
 static const int digits[]={29,18,19,20,21,23,22,26,28,25};
 static const int function[]={122,120,99,118,96,97,98,100,101,109,103,111};
 if(k>=65&&k<=90)return letters[k-65];
 if(k>=48&&k<=57)return digits[k-48];
 if(k>=112&&k<=123)return function[k-112];
 // PC keyboards: numeric keypad, Insert, Print Screen and Num Lock were
 // previously dropped. Keep the left/right modifier distinction untouched.
 static const int keypad[]={82,83,84,85,86,87,88,89,91,92,67,69,95,78,65,75};
 if(k>=96&&k<=111)return keypad[k-96];
 switch(k){
 case 20:return 80; // KeyFlow maps Caps Lock to F19 on this Mac
 case 44:return 105; // Print Screen -> F13
 case 45:return 114; // Insert -> Help
 case 12:case 144:return 71; // Clear / Num Lock -> Keypad Clear
 case 8:return 51;case 9:return 48;case 13:return 36;case 27:return 53;case 32:return 49;
 case 33:return 116;case 34:return 121;case 35:return 119;case 36:return 115;
 case 37:return 123;case 38:return 126;case 39:return 124;case 40:return 125;case 46:return 117;
 case 160:case 16:return 56;case 161:return 60;case 162:case 17:return 55;case 163:return 54;
 case 164:case 18:return 58;case 165:return 61;case 91:case 92:return 59;
 case 186:return 41;case 187:return 24;case 188:return 43;case 189:return 27;case 190:return 47;
 case 191:return 44;case 192:return 50;case 219:return 33;case 220:return 42;case 221:return 30;case 222:return 39;
 default:return -1;
 }
}
// Keep the physical key as the release identity even when a shortcut
// emits another key. Releasing Ctrl before Y must still release Z.
static int emitted[128];
static CGEventFlags replaceMask[128],replacement[128];
static BOOL nativeMode;
static BOOL finderDelete(int k,int spec,BOOL finder){
 return finder&&k==117&&(spec&4)&&!(spec&2)&&!flags&&!(spec>>8);
}
static void keyWithSpec(int k,bool down,int spec){
 if(k<0)return;
 bool repeat=down&&keys[k];
 if(repeat&&k==80)return;
 if(repeat&&k==117&&emitted[k]==51)return;
 if(!down&&!keys[k])return;
 if(down&&!repeat){
  emitted[k]=k;replaceMask[k]=replacement[k]=0;
  bool ctrl=keys[55]||keys[54];
  bool plain=!keys[58]&&!keys[61]&&!keys[59];
  int target=(spec>>8)&255,mask=spec>>16;
  if(k==80||keys[80]){
   // Let KeyFlow handle the original chord, including navigation keys.
  }else if(target&&keycode(target)>=0){
   emitted[k]=keycode(target);replaceMask[k]=~(CGEventFlags)0;
   replacement[k]=((mask&1)?kCGEventFlagMaskCommand:0)|((mask&2)?kCGEventFlagMaskAlternate:0)|((mask&4)?kCGEventFlagMaskShift:0)|((mask&8)?kCGEventFlagMaskControl:0);
  }else if(k==117&&finderDelete(k,spec,[NSWorkspace.sharedWorkspace.frontmostApplication.bundleIdentifier isEqual:@"com.apple.finder"])){
   emitted[k]=51;replacement[k]=kCGEventFlagMaskCommand;
  }else if(nativeMode){
   // Keep native navigation and modifier semantics.
  }else if(plain&&ctrl&&k==16&&!keys[56]&&!keys[60]){
   emitted[k]=6;replacement[k]=kCGEventFlagMaskShift;
  }else if(plain&&ctrl&&(k==123||k==124||k==51||k==117)){
   replaceMask[k]=kCGEventFlagMaskCommand;
   replacement[k]=kCGEventFlagMaskAlternate;
  }else if(plain&&(k==115||k==119)){
   emitted[k]=ctrl?(k==115?126:125):(k==115?123:124);
   replacement[k]=kCGEventFlagMaskCommand;
  }
 }
 keys[k]=down;flags=0;
 if(keys[55]||keys[54])flags|=nativeMode?kCGEventFlagMaskControl:kCGEventFlagMaskCommand;
 if(keys[56]||keys[60])flags|=kCGEventFlagMaskShift;
 if(keys[58]||keys[61])flags|=kCGEventFlagMaskAlternate;
 if(keys[59])flags|=nativeMode?kCGEventFlagMaskCommand:kCGEventFlagMaskControl;
 CGEventFlags held=flags;
 flags=(held&~replaceMask[k])|replacement[k];
 int out=emitted[k];
 if(nativeMode){if(k==55)out=59;else if(k==54)out=62;else if(k==59)out=55;}
 CGEventRef event=CGEventCreateKeyboardEvent(NULL,out,down);
 if(event&&repeat)CGEventSetIntegerValueField(event,kCGKeyboardEventAutorepeat,1);
 post(event);
 flags=held;
}
static int lastButton=-1, clickCount[3];
static CGPoint clickOrigin;
static double lastDown;
static void button(int i,bool d){
 if(buttons[i]==d)return;
 if(d){
  double now=NSProcessInfo.processInfo.systemUptime;
  BOOL repeat=i==lastButton && now-lastDown<=NSEvent.doubleClickInterval;
  clickCount[i]=repeat?clickCount[i]+1:1;
  lastDown=now;lastButton=i;clickOrigin=pos;
 }
 buttons[i]=d;
 CGEventRef e=CGEventCreateMouseEvent(NULL,i==0?(d?1:2):i==1?(d?3:4):(d?25:26),pos,i);
 if(e){
  CGEventSetIntegerValueField(e,kCGMouseEventClickState,clickCount[i]);
  post(e);
 }
}
// Only Windows W frames pass through this policy. Never modify Mos or the
// system-wide natural scrolling preference. Preferences are read off the input path.
enum { WheelAuto=0, WheelOriginal=1, WheelInvert=2 };
static NSMenu *wheelMenu;
static atomic_bool invertWindowsWheel,legacyWheel;
static atomic_uint wheelReceived,wheelPosted,wheelLoopback;
static CGEventSourceRef wheelEventSource;
static NSMenuItem *wheelCompatibility,*wheelRoute;
static atomic_bool directWheel;
static atomic_uint wheelDirectCount;

static int wheelRemainder;
static BOOL shouldInvertWheel(NSInteger mode,BOOL running,BOOL reverse,BOOL vertical){
 return mode==WheelInvert||(mode==WheelAuto&&running&&reverse&&vertical);
}
static void updateWheelPolicy(void){
 NSInteger mode=[NSUserDefaults.standardUserDefaults integerForKey:@"windowsWheelMode"];
 if(mode<WheelAuto||mode>WheelInvert)mode=WheelAuto;
 BOOL legacy=![NSUserDefaults.standardUserDefaults boolForKey:@"windowsWheelPixels"];
 wheelCompatibility.state=!legacy?NSControlStateValueOn:NSControlStateValueOff;
 BOOL mos=[NSRunningApplication runningApplicationsWithBundleIdentifier:@"com.caldis.Mos"].count>0;
 // Default to system delivery: CGEventPost(kCGHIDEventTap) reaches every app
 // (and lets Mos smooth/compensate normally), while CGEventPostToPid scroll
 // events are ignored by many apps. Per-window direct posting is opt-in.
 id routePref=[NSUserDefaults.standardUserDefaults objectForKey:@"windowsWheelSystem"];
 BOOL preferDirect=routePref?![routePref boolValue]:NO;
 BOOL direct=mos&&preferDirect;
 directWheel=direct;
 wheelRoute.state=preferDirect?NSControlStateValueOn:NSControlStateValueOff;
 BOOL running=!direct&&legacy&&mode==WheelAuto&&mos;
 BOOL reverse=NO,vertical=YES;
 if(running){
  CFStringRef app=CFSTR("com.caldis.Mos");
  Boolean hasVertical=false;
  reverse=CFPreferencesGetAppBooleanValue(CFSTR("reverse"),app,NULL);
  vertical=CFPreferencesGetAppBooleanValue(CFSTR("reverseVertical"),app,&hasVertical);
  if(!hasVertical)vertical=YES;
 }
 BOOL invert=shouldInvertWheel(mode,running,reverse,vertical);
 atomic_store(&legacyWheel,legacy);
 atomic_store(&invertWindowsWheel,invert);
 for(NSMenuItem *item in wheelMenu.itemArray)if(item!=wheelCompatibility&&!item.isSeparatorItem)item.state=item.tag==mode?NSControlStateValueOn:NSControlStateValueOff;
 [wheelMenu itemAtIndex:0].title=direct?@"自动（直送窗口）":!legacy?@"自动（像素滚动）":mode==WheelAuto&&invert?@"自动（已补偿 Mos）":@"自动（识别 Mos）";
}
// WindowServer coordinates match pos. Resolve only the window under the pointer,
// so an inactive window can scroll without taking focus.
static void directPost(CGEventRef e,CGPoint point,pid_t pid,CGEventFlags modifiers,int64_t tag){
  CGEventSetLocation(e,point);
  CGEventSetIntegerValueField(e,kCGEventSourceUserData,tag);
  CGEventSetFlags(e,modifiers);
  CGEventPostToPid(pid,e);
}
static BOOL sendWheelToWindow(CGEventRef e,CGPoint point,NSArray *windows){
 for(NSDictionary *w in windows){
  CGRect bounds;
  if([w[(id)kCGWindowAlpha] doubleValue]<=0 ||
     !CGRectMakeWithDictionaryRepresentation((__bridge CFDictionaryRef)w[(id)kCGWindowBounds],&bounds)||
     !CGRectContainsPoint(bounds,point))continue;
  pid_t pid=[w[(id)kCGWindowOwnerPID] intValue];
  CGWindowID number=[w[(id)kCGWindowNumber] unsignedIntValue];
  if(pid<=0||!number)return NO;
  directPost(e,point,pid,flags,LB_SYNTHETIC_TAG);
  return YES;
 }
 return NO;
}
// Oink's inject.rs: a shared HIDSystemState event source tagged with our
// userData and zero suppression interval. Events created with a NULL source
// (private state) are ignored or mishandled by more and more macOS apps and by
// Mos; a HID-state source behaves like hardware-originated wheel input.
static CGEventSourceRef scrollEventSource(void){
 if(!wheelEventSource){
  wheelEventSource=CGEventSourceCreate(kCGEventSourceStateHIDSystemState);
  if(wheelEventSource){
   CGEventSourceSetUserData(wheelEventSource,LB_SYNTHETIC_TAG);
   CGEventSourceSetLocalEventsSuppressionInterval(wheelEventSource,0.0);
  }
 }
 return wheelEventSource;
}
static void scrollFromWindows(int delta){
 if(delta<INT16_MIN||delta>UINT16_MAX)return;
 delta=(int16_t)delta;
 if(!delta)return;
 BOOL legacy=atomic_load(&legacyWheel),invert=atomic_load(&invertWindowsWheel);
 static int lastPolicy=-1;
 int policy=legacy*2+invert;
 if(policy!=lastPolicy){wheelRemainder=0;lastPolicy=policy;}
 // Windows reports 120 units per detent. Preserve fine deltas across frames.
 int sum=wheelRemainder+delta*(legacy?1:12);
 int amount=sum/40;wheelRemainder=sum%40;
 if(!amount)return;
 if(invert)amount=-amount;
 CGEventRef e=CGEventCreateScrollWheelEvent2(scrollEventSource(),legacy?kCGScrollEventUnitLine:kCGScrollEventUnitPixel,2,amount,0,0);
 if(!e)return;
 // Keep the native line event intact, including its system timestamp and cursor location.
 if(!legacy){
  CGEventSetIntegerValueField(e,kCGScrollWheelEventIsContinuous,1);
  CGEventSetIntegerValueField(e,kCGScrollWheelEventPointDeltaAxis1,amount);
 }
 BOOL sent=NO;
 if(directWheel){
  NSArray *windows=CFBridgingRelease(CGWindowListCopyWindowInfo(kCGWindowListOptionOnScreenOnly|kCGWindowListExcludeDesktopElements,kCGNullWindowID));
  sent=sendWheelToWindow(e,pos,windows);
 }
 if(sent){wheelDirectCount++;CFRelease(e);}
 else{
  CGEventSetLocation(e,pos);
  CGEventSetFlags(e,0);
  CGEventSetIntegerValueField(e,kCGEventSourceUserData,LB_SYNTHETIC_TAG);
  CGEventPost(kCGHIDEventTap,e);
  CFRelease(e);
 }
 wheelPosted++;
 unsigned posted=atomic_load(&wheelPosted);
 if(posted<=4){fprintf(stderr,"LB_WHEEL post=%u delta=%d amount=%d legacy=%d direct=%d src=%d\n",posted,delta,amount,legacy?1:0,sent?1:0,scrollEventSource()!=NULL);fflush(stderr);}
}
static void releaseInput(void){
 wheelRemainder=0;
 lastButton=-1;
 control=NO;
 for(int i=0;i<128;i++)if(keys[i])keyWithSpec(i,false,0);
 for(int i=0;i<3;i++)if(buttons[i])button(i,false);
}
static atomic_bool authorized;
static BOOL allowControl=YES;
static BOOL controlAllowed(void){id v=[NSUserDefaults.standardUserDefaults objectForKey:@"allowRemoteControl"];return v?[v boolValue]:YES;}
static int side;
static NSTextField *guide;
static void returnForwardControl(void);
#include "ReverseInput.h"
// A local Mac F9 also returns forward control. Never wait for USB in the event tap.
static void returnForwardControl(void){
 dispatch_async(dispatch_get_main_queue(),^{
  @synchronized(eventLock){
   if(!control||failed||!ready)return;
   releaseInput();
   @synchronized(reverseInputLock()){reverseEnqueue(session.peerV2?'3':'R',500000,0);}
  }
 });
}
static BOOL enterForwardControl(Packet b,BOOL reply){
 CGRect r=screen;
 int s=(b.x>>16)&3,h=b.x&65535;
 if(h<1||b.y<0||b.y>=h)return NO;
 side=s;scale=r.size.height/h;
 wheelRemainder=0;control=YES;forwardMSamples=0;reverseInputExit(YES); // leaving Mac→Windows reverse control first (mutual exclusion)
 pos=s<2?CGPointMake(s==0?24:r.size.width-24,b.y*scale):CGPointMake(b.y*r.size.width/h,s==2?r.size.height-24:24);
 if(status)note(session.peerName.length?[NSString stringWithFormat:@"%@ 正在控制本机 · F9 收回",session.peerName]:@"Windows 正在控制本机 · F9 收回");
 reverseCursorEnsureAssociated();
 CGError fw=CGWarpMouseCursorPosition(pos);
 fprintf(stderr,"LB_FWD_ENTER side=%d h=%d y=%d pos=(%.1f,%.1f) warp=%d\n",s,h,b.y,pos.x,pos.y,(int)fw);fflush(stderr);

 if(reply)writeUSB(packet('2',remote,cookie,NULL,0));
 return YES;
}
static void peerRequestsControl(Packet b){
 if(!session.peerV2||!ready||!authorized||!allowControl||control||atomic_load(&reverseActive)){
  fprintf(stderr,"LB_CONTROL_REJECT peer2=%d ready=%d auth=%d allow=%d control=%d reverse=%d\n",
          session.peerV2?1:0,ready?1:0,authorized?1:0,allowControl?1:0,control?1:0,atomic_load(&reverseActive)?1:0);
  fflush(stderr);
  writeUSB(packet('3',remote,cookie,NULL,0));return;
 }
 if(session.requesting){
  if(session.isCoordinator){writeUSB(packet('3',remote,cookie,NULL,0));return;}
  sessionClearControl(); // withdraw locally; the incoming `2` will confirm the peer
 }
 if(!enterForwardControl(b,YES))writeUSB(packet('3',remote,cookie,NULL,0));
}
static void requestWindowsControl(void){
 if(!session.peerV2||!ready||!authorized||control||atomic_load(&reverseActive)||session.requesting)return;
 CGEventRef cur=CGEventCreate(NULL);
 CGPoint p=cur?CGEventGetLocation(cur):CGPointMake(CGRectGetMidX(screen),CGRectGetMidY(screen));
 if(cur)CFRelease(cur);
 int h=(int)lround(screen.size.height);
 int ratio=reverseEntryRatio(screen,-1,p);
 session.requesting=YES;session.requestedAt=now();
 writeUSB(packet('1',h,ratio,NULL,0));
 note(@"正在请求控制 Windows · 等待确认");
}
static void handle(Packet b){
 if(failed)return;
 CGRect r=screen;
 if(b.op=='I'){
  if(!allowControl){writeUSB(packet('R',500000,0,NULL,0));return;}
  enterForwardControl(b,NO);return;
 }
  if(b.op=='X'){releaseInput();note(@"键鼠已返回 Windows");return;}
  if(reverseInputHandle(b))return;
  if(!control)return;
 switch(b.op){
 case 'S':gain=MAX(25,MIN(300,b.x))/100.0;break;
 case 'M':
  pos.x+=b.x*scale*gain;pos.y+=b.y*scale*gain;
  BOOL cross=side==0?pos.x<0:side==1?pos.x>=r.size.width:side==2?pos.y>=r.size.height:pos.y<0;
  if(cross&&!buttons[0]&&!buttons[1]&&!buttons[2]){
   CGFloat ratio=side<2?pos.y/r.size.height:pos.x/r.size.width;
   int y=(int)(MAX(0,MIN(1,ratio))*1000000);
   releaseInput();writeUSB(packet('R',y,0,NULL,0));return;
  }
  pos.x=MAX(0,MIN(pos.x,r.size.width-1));pos.y=MAX(0,MIN(pos.y,r.size.height-1));
  if(forwardMSamples<3){forwardMSamples++;fprintf(stderr,"LB_FWD_M n=%d d=(%d,%d) pos=(%.1f,%.1f)\n",forwardMSamples,b.x,b.y,pos.x,pos.y);fflush(stderr);}
  if(hypot(pos.x-clickOrigin.x,pos.y-clickOrigin.y)>4)lastButton=-1;
  post(CGEventCreateMouseEvent(NULL,buttons[0]?6:buttons[1]?7:buttons[2]?27:5,pos,buttons[1]?1:buttons[2]?2:0));break;
 case 'B':if(b.x>=513&&b.x<=520&&(b.x-513)%3<2)button((b.x-513)/3,(b.x-513)%3==0);break;
 case 'W':scrollFromWindows(b.x);break;
 case 'K':nativeMode=(b.y&2)!=0;keyWithSpec(keycode(b.x),(b.y&1)!=0,b.y);break;
 }
}
#include "Browser.h"
#include "Folders.h"
static void beginSession(void){
 // Keep the session cookie stable across USB reconnects in this process: old
 // heartbeat frames still in the cable then don't look like a new Mac session.
 if(cookie==0)cookie=arc4random()|1;
 remote=0;last=handshakeStart=0;
 connected=ready=peerFiles=cancelSend=false;
 sessionReset((uint32_t)cookie,deviceName());
 failed=false;
}
static BOOL handleSession(Packet b){
 if(failed)return YES;
  if(b.op=='H'){
   uint32_t pid,seen;uint8_t ver,caps;NSString *pname=nil;
   if(parseHeartbeat(b,&pid,&seen,&ver,&caps,&pname)){
    if(pid==(uint32_t)cookie)return YES;      // our own echo
    if(remote!=0&&remote!=(int32_t)pid){
     // While still handshaking this is stale traffic from a peer reconnect;
     // adopt the newest id. Once ready, a change is a real peer restart.
     if(ready){fail(@"对端会话已变更");return YES;}
     handshakeStart=now();
    }
    remote=(int32_t)pid;last=now();
    sessionOnPeer(pid,pname,ver,caps);
    if(!connected){handshakeStart=now();connected=true;dispatch_async(dispatch_get_main_queue(),^{linkState.stringValue=@"正在连接文件通道";});}
    return YES;                               // both sides send H; no reply needed
   }
   if(connected&&remote!=b.x){
    if(ready){fail(@"Windows 会话已变更");return YES;}
    handshakeStart=now();
   }
   remote=b.x;last=now();session.peerV2=NO;sessionClearControl();
   if(!connected&&b.y==cookie){handshakeStart=now();connected=true;dispatch_async(dispatch_get_main_queue(),^{linkState.stringValue=@"正在连接文件通道";});}
   unsigned char permission[]={authorized,fileEnabled};
   writeUSB(packet(connected?'H':'P',remote,cookie,permission,2));
   return YES;
  }
  if(!connected)return YES;
  if(b.op=='1'){peerRequestsControl(b);return YES;}
  if(b.op=='2'){
   reverseInputHandle(packet('a',b.x,b.y,NULL,0));
   sessionClearControl();
   return YES;
  }
  if(b.op=='3'){
   @synchronized(eventLock){if(control)releaseInput();}
   @synchronized(reverseInputLock()){if(atomic_load(&reverseActive))reverseExitLocked(NO);}
   sessionClearControl();
   note(@"已退出对端控制");
   return YES;
  }
  if(b.op=='Q'&&b.x==remote&&b.y==cookie){fail(@"Windows 已退出，等待对端启动");return YES;}
#ifdef INTEGRATION
  if(b.op=='Y'){writeUSB(b);return YES;}
#endif
  if(b.op=='T'){
   if(b.x!=remote||b.y!=cookie)return YES;
   BOOL first=!atomic_exchange(&ready,true);
   writeUSB(packet('T',remote,cookie,NULL,0));
   if(first&&!failed)dispatch_async(dispatch_get_main_queue(),^{
    if(failed||!ready)return;
    BOOL restored=recovering;recovering=NO;
    linkState.textColor=NSColor.systemGreenColor;
    guide.stringValue=authorized?@"键鼠已授权":@"请在系统设置中允许 LinkBridge 使用辅助功能";
    status.hidden=!lbShowTips;
    change=NSPasteboard.generalPasteboard.changeCount;
    linkState.stringValue=authorized?@"已连接 Windows":@"文件已连接，键鼠待授权";browse();if(restored)notice(authorized?@"已恢复连接 · 键鼠与文件通道就绪":@"文件连接已恢复 · 键鼠待授权",YES);else note(@"USB 已连接");
   });
   return YES;
  }
  return NO;
}
// A short/stale frame left in the cable by an interrupted session must not
// terminate the data reader. receive(139) runs on the main reconnect loop's
// sibling thread; once it breaks, the loop stays blocked inside receive(137)
// and never restarts it, so Windows' endpoint-10 writes time out and both
// sides enter a reconnect loop. Drop the frame and keep draining.
static _Atomic(int) badFrames;
static BOOL badFrame(int inEP,Packet b,int n){
 atomic_fetch_add(&badFrames,1);
 fprintf(stderr,"LB_RECV_BADFRAME ep=%d op=%c n=%d x=%d y=%d len=%d\n",inEP,b.op,n,b.x,b.y,b.n);
 fflush(stderr);
 return YES;
}
static void receive(int inEP){
 NSMutableArray<NSURL*> *copied=nil;
 NSMutableArray<NSString*> *folders=[NSMutableArray array];
 int count=0;
 NSMutableData *text=[NSMutableData data];
 NSFileHandle *file=nil;NSString *path=nil,*tmp=nil;
 uint64_t left=0,total=0;int part=0;CC_SHA256_CTX ctx;
 int readErrors=0;
 @try{
 while(!failed){@autoreleasepool{
  Packet b={0};int n=0;
  int err=libusb_bulk_transfer(usb,inEP,(unsigned char*)&b,1024,&n,500);
  if(failed)break;
  if(err==LIBUSB_ERROR_TIMEOUT&&!n){readErrors=0;continue;}
  if(err){
   // A single I/O hiccup (display wake, a brief endpoint stall or the peer
   // reopening its interface) must not tear down a healthy session. Retry a
   // few times; only a persistent error or a real unplug is fatal.
   if((err==LIBUSB_ERROR_IO||err==LIBUSB_ERROR_OTHER||err==LIBUSB_ERROR_INTERRUPTED)&&readErrors<2){
    readErrors++;
    fprintf(stderr,"LB_READ_RETRY ep=%d r=%s n=%d x=%d\n",inEP,libusb_error_name(err),n,readErrors);
    fflush(stderr);
    usleep(60000);
    continue;
   }
   fail(err==LIBUSB_ERROR_NO_DEVICE?@"USB 设备已断开":[NSString stringWithFormat:@"%@读取失败 · %s",inEP==139?@"文件通道":@"键鼠通道",libusb_error_name(err)]);
   break;
  }
  readErrors=0;
  if(!n)continue;
   if(n!=1024||memcmp(b.magic,"LB5",3)){if(!connected)continue;badFrame(inEP,b,n);continue;}
   if(b.n<0||b.n>1008||(inEP==139?!strchr(DATAOPS,b.op):strchr(DATAOPS,b.op)!=NULL)){badFrame(inEP,b,n);continue;}
  if(b.op=='W')wheelReceived++;
  if(handleSession(b))continue;
  if(!ready)continue;
  if(b.op=='!'){peerFiles=b.x==1;continue;}
  if(b.op=='['){copied=[NSMutableArray array];continue;}
  if(b.op==']'){
   NSArray *items=copied.copy;copied=nil;
   if(items.count)dispatch_async(dispatch_get_main_queue(),^{
    if(!lbFileClip)return;
    NSPasteboard *p=NSPasteboard.generalPasteboard;[p clearContents];
    BOOL ok=[p writeObjects:items];change=p.changeCount;
    note(ok?@"文件已就绪 · 在 Finder 按 Ctrl+V 或 ⌘V":@"请从收件箱打开文件");
   });
   continue;
  }
  if(strchr("LJNGV",b.op)){browserReceive(b);continue;}
  if(b.op=='U'){
   copied=nil;
   [file closeFile];file=nil;if(tmp)[NSFileManager.defaultManager removeItemAtPath:tmp error:nil];
   tmp=nil;[folders removeAllObjects];note(@"发送已中止，保留已校验文件");continue;
  }
  if(b.op=='O'){
   if(file||folders.count>=64)break;
   NSString *leaf=[[NSString alloc]initWithBytes:b.data length:b.n encoding:NSUTF8StringEncoding];
   NSString *dir=destination(folders.lastObject,leaf,YES);
   if(!dir||mkdir(dir.fileSystemRepresentation,0700)!=0)break;
   if(!folders.count)[copied addObject:[NSURL fileURLWithPath:dir isDirectory:YES]];
   if(!folders.count){count=0;note([@"正在接收文件夹 " stringByAppendingString:leaf]);}
   [folders addObject:dir];continue;
  }
  if(b.op=='Z'){
   if(file||!folders.count)break;
   [folders removeLastObject];
   if(!folders.count){note([NSString stringWithFormat:@"已保存文件夹 · %d 个文件",count]);writeUSB(packet('A',1,0,NULL,0));}
   continue;
  }
  if(b.op=='C'){
   if(!b.x)text.length=0;
   if(text.length!=b.x||text.length+b.n>1048576)break;
   [text appendBytes:b.data length:b.n];
   if(b.y){
    NSString *s=[[NSString alloc]initWithData:text encoding:NSUTF8StringEncoding];
    dispatch_async(dispatch_get_main_queue(),^{
     if(s.length&&lbTextSync){
      NSPasteboard *p=NSPasteboard.generalPasteboard;
      [p clearContents];[p setString:s forType:NSPasteboardTypeString];change=p.changeCount;note(@"已同步 Windows 文本");
     }
    });
   }
  }else if(b.op=='F'){
   if(file||b.y<0)break;
   NSString *name=[[NSString alloc]initWithBytes:b.data length:b.n encoding:NSUTF8StringEncoding];
   path=destination(folders.lastObject,name,NO);if(!path)break;
   if(!folders.count)[copied addObject:[NSURL fileURLWithPath:path isDirectory:NO]];
   tmp=[path.stringByDeletingLastPathComponent stringByAppendingPathComponent:[NSUUID.UUID.UUIDString stringByAppendingString:@".part"]];
   int fd=open(tmp.fileSystemRepresentation,O_CREAT|O_EXCL|O_WRONLY,0600);
   if(fd<0){tmp=nil;break;}
   file=[[NSFileHandle alloc]initWithFileDescriptor:fd closeOnDealloc:YES];
   total=left=((uint64_t)b.y<<32)|(uint32_t)b.x;part=0;CC_SHA256_Init(&ctx);
   if(!folders.count)note([@"正在接收 " stringByAppendingString:name]);
  }else if(b.op=='D'){
   if(!file||part++!=b.x||b.n>left)break;
   [file writeData:[NSData dataWithBytes:b.data length:b.n]];
   CC_SHA256_Update(&ctx,b.data,b.n);left-=b.n;
   if(part%256==0||!left)progress(@"接收",total-left,total);
  }else if(b.op=='E'){
   if(!file||left||b.n!=32)break;
   unsigned char digest[32];CC_SHA256_Final(digest,&ctx);
   if(memcmp(digest,b.data,32))break;
   [file closeFile];file=nil;
   if(![NSFileManager.defaultManager moveItemAtPath:tmp toPath:path error:nil])break;
   tmp=nil;count++;
   if(!folders.count){note([@"已保存 " stringByAppendingString:path]);writeUSB(packet('A',0,0,NULL,0));}
  }else if(b.op=='A')note(b.x?@"Windows 已保存文件夹":@"Windows 已校验并保存文件");
  else if(!testMode) @synchronized(eventLock){if(authorized)handle(b);}
 }}
 }@catch(NSException *e){fail(e.reason);}
 [file closeFile];if(tmp)[NSFileManager.defaultManager removeItemAtPath:tmp error:nil];
 fail(@"传输中断，请检查端点、磁盘权限和文件校验");
}
@interface Drop:NSView<NSApplicationDelegate,NSDraggingDestination,NSTableViewDataSource,NSWindowDelegate>
@end
@implementation Drop
-(void)drawRect:(NSRect)dirtyRect{
 [lbBG() setFill];NSRectFill(dirtyRect);
}
-(void)background:(id)sender{[self windowShouldClose:window];}
-(void)showPanel:(id)sender{
 [NSApp setActivationPolicy:NSApplicationActivationPolicyRegular];
 if(window.isMiniaturized)[window deminiaturize:nil];
 [window makeKeyAndOrderFront:nil];[NSApp activateIgnoringOtherApps:YES];
}
-(void)testWheelDelivery:(id)sender{
 static BOOL testing;
 if(testing||!window.visible||window.miniaturized)return;
 testing=YES;
 __block BOOL received=NO;
 id monitor=[NSEvent addLocalMonitorForEventsMatchingMask:NSEventMaskScrollWheel handler:^NSEvent *(NSEvent *event){
  if(event.window==window&&event.CGEvent&&CGEventGetIntegerValueField(event.CGEvent,kCGEventSourceUserData)==LB_SYNTHETIC_TAG+1){
   received=event.scrollingDeltaY!=0;
   return nil;
  }
  return event;
 }];
 NSRect frame=window.frame;
 CGPoint point=CGPointMake(NSMidX(frame),CGDisplayBounds(CGMainDisplayID()).size.height-NSMidY(frame));
 CGEventRef e=CGEventCreateScrollWheelEvent(NULL,kCGScrollEventUnitLine,1,3);
 if(e){directPost(e,point,getpid(),0,LB_SYNTHETIC_TAG+1);CFRelease(e);}
 dispatch_after(dispatch_time(DISPATCH_TIME_NOW,800*NSEC_PER_MSEC),dispatch_get_main_queue(),^{
  if(monitor)[NSEvent removeMonitor:monitor];
  testing=NO;
  NSAlert *result=[NSAlert new];
  result.messageText=received?@"本机窗口已收到滚轮":@"本机窗口未检测到带标记的滚轮";
  result.informativeText=@"仅测试 LinkBridge 自身窗口的直送路径，不经过对拷线。";
  [result beginSheetModalForWindow:window completionHandler:nil];
 });
}
-(void)toggleWheelRoute:(id)sender{
 id pref=[NSUserDefaults.standardUserDefaults objectForKey:@"windowsWheelSystem"];
 BOOL preferSystem=pref?[pref boolValue]:YES;
 // windowsWheelSystem=YES means system delivery; store the opposite to flip.
 [NSUserDefaults.standardUserDefaults setBool:!preferSystem forKey:@"windowsWheelSystem"];
 updateWheelPolicy();
}
-(void)toggleWheelCompatibility:(id)sender{
 [NSUserDefaults.standardUserDefaults setBool:atomic_load(&legacyWheel) forKey:@"windowsWheelPixels"];
 updateWheelPolicy();
}
-(void)chooseWheelMode:(NSMenuItem *)sender{
 [NSUserDefaults.standardUserDefaults setInteger:sender.tag forKey:@"windowsWheelMode"];
 updateWheelPolicy();
}
-(NSString*)diagnosticsText{return lbDiagnosticsBody();}
-(void)copyDiagnostics:(id)sender{
 NSString *v=[NSBundle.mainBundle objectForInfoDictionaryKey:@"CFBundleShortVersionString"]?:@"";
 NSString *text=[NSString stringWithFormat:@"LinkBridge %@\n%@",v,[self diagnosticsText]];
 NSPasteboard *pb=[NSPasteboard generalPasteboard];
 [pb clearContents];[pb setString:text forType:NSPasteboardTypeString];
 note(@"已复制诊断摘要");
}
-(void)inputDiagnostics:(id)sender{
 NSAlert *alert=[NSAlert new];alert.messageText=@"键鼠诊断 · 本次运行";
 alert.informativeText=[self diagnosticsText];[alert addButtonWithTitle:@"完成"];
 [alert beginSheetModalForWindow:window completionHandler:nil];
}
-(void)permission:(id)sender{
 AXIsProcessTrustedWithOptions((__bridge CFDictionaryRef)@{(__bridge NSString*)kAXTrustedCheckOptionPrompt:@YES});
 [NSWorkspace.sharedWorkspace openURL:[NSURL URLWithString:@"x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility"]];
}
-(void)reveal:(id)sender{[NSWorkspace.sharedWorkspace activateFileViewerSelectingURLs:@[NSBundle.mainBundle.bundleURL]];}
-(void)checkAccess:(id)sender{
 BOOL ok=AXIsProcessTrusted();
 if(authorized&&!ok){@synchronized(eventLock){authorized=false;releaseInput();}}
 authorized=ok;
 reverseInputSetAuthorized(ok);
 BOOL listen=CGPreflightListenEventAccess();
 if(ok&&!allowControl)guide.stringValue=@"已禁止对端控制本机，可在「更多」中重新允许";
 else if(ok&&!listen)guide.stringValue=@"请在系统设置中允许 LinkBridge 使用输入监控";
 else guide.stringValue=ok?@"按 F9 切换键鼠控制":@"请在「更多」中打开辅助功能，允许 LinkBridge。";
 if(ready&&!failed)linkState.stringValue=(ok&&listen&&allowControl)?@"已连接 Windows":@"文件已连接，键鼠待授权";
}
-(NSInteger)numberOfRowsInTableView:(NSTableView*)view{return rows.count;}
-(id)tableView:(NSTableView*)view objectValueForTableColumn:(NSTableColumn*)col row:(NSInteger)i{
 NSDictionary *entry=rows[i];long long size=[entry[@"size"] longLongValue];
 return [col.identifier isEqual:@"name"]?entry[@"name"]:(size<0?@"文件夹":[NSByteCountFormatter stringFromByteCount:size countStyle:NSByteCountFormatterCountStyleFile]);
}
 -(void)controlAction:(id)sender{
  if(control){returnForwardControl();return;}
  if(atomic_load(&reverseActive)){reverseInputExit(YES);return;}
  if(session.requesting){writeUSB(packet('3',remote,cookie,NULL,0));sessionClearControl();note(@"已取消控制请求");return;}
  requestWindowsControl();
 }
-(void)selectPage:(id)sender{if([sender isKindOfClass:NSButton.class])lbSelectPage(((NSButton*)sender).tag);}
-(void)statIcon:(id)sender{
 NSInteger i=((NSView*)sender).tag;
 switch(i){
  case 0:[self toggleTextSync:nil];break;
  case 1:[self toggleFileClip:nil];break;
  case 2:[self toggleEdge:nil];break;
  case 3:[self toggleControlAllowed:nil];break;
  case 4:lbSelectPage(1);break;
  case 5:note(@"Windows 滚轮方向在「更多 → Windows 鼠标滚轮」设置");break;
 }
 if(i!=4)refreshBrowserChrome();
}
 -(void)toggleTips:(id)sender{
  lbShowTips=!lbShowTips;
  status.hidden=!lbShowTips;
  if(status.hidden)[hud orderOut:nil];
  [NSUserDefaults.standardUserDefaults setBool:!lbShowTips forKey:@"quiet"];
  refreshBrowserChrome();
 }
 -(void)toggleTextSync:(id)sender{lbTextSync=!lbTextSync;[NSUserDefaults.standardUserDefaults setBool:lbTextSync forKey:@"textSync"];refreshBrowserChrome();}
 -(void)toggleFileClip:(id)sender{lbFileClip=!lbFileClip;atomic_store(&fileEnabled,lbFileClip);[NSUserDefaults.standardUserDefaults setBool:lbFileClip forKey:@"fileSync"];refreshBrowserChrome();}
-(void)toggleEdge:(id)sender{
 BOOL on=[sender isKindOfClass:NSSwitch.class]?((NSSwitch*)sender).state==NSControlStateValueOn:!atomic_load(&reverseEdgeEnabled);
 atomic_store(&reverseEdgeEnabled,on);
 [NSUserDefaults.standardUserDefaults setBool:on forKey:@"edgeEntry"];
 note(on?@"已开启边缘跨屏":@"已关闭边缘跨屏，仍可按 F9 请求控制");
 refreshBrowserChrome();
}
-(void)toggleControlAllowed:(id)sender{
 allowControl=!allowControl;
 [NSUserDefaults.standardUserDefaults setBool:allowControl forKey:@"allowRemoteControl"];
 if(sender)[sender setState:allowControl?NSControlStateValueOn:NSControlStateValueOff];

 if(lbAllowItem)lbAllowItem.state=allowControl?NSControlStateValueOn:NSControlStateValueOff;
 if(!allowControl){
  @synchronized(eventLock){if(control)releaseInput();}
  @synchronized(reverseInputLock()){if(atomic_load(&reverseActive))reverseInputExit(YES);}
  writeUSB(packet('3',remote,cookie,NULL,0));
  sessionClearControl();
 }
 note(allowControl?@"已允许对端控制本机":@"已禁止对端控制本机");
}
-(void)toggleCtrlAsWin:(id)sender{
 BOOL on=!atomic_load(&reverseCtrlToWin);
 atomic_store(&reverseCtrlToWin,on);
 [NSUserDefaults.standardUserDefaults setBool:on forKey:@"ctrlAsWinKey"];
 if([sender isKindOfClass:NSMenuItem.class])
  ((NSMenuItem*)sender).state=on?NSControlStateValueOn:NSControlStateValueOff;
 if(lbCtrlSwitch)lbCtrlSwitch.state=on?NSControlStateValueOn:NSControlStateValueOff;

 note(on?@"Control 键现在发送 Windows 键":@"Control 键恢复为 Ctrl");
 refreshBrowserChrome();
}
-(void)permissionInput:(id)sender{
 CGRequestListenEventAccess();
 [[NSWorkspace sharedWorkspace] openURL:[NSURL URLWithString:@"x-apple.systempreferences:com.apple.preference.security?Privacy_ListenEvent"]];
}
-(void)choose:(id)sender{
 NSOpenPanel *p=NSOpenPanel.openPanel;p.canChooseDirectories=YES;p.canChooseFiles=NO;
 if(p.runModal==NSModalResponseOK)share(p.URL.URLByResolvingSymlinksInPath);
}
-(void)unshare:(id)sender{share(nil);}
-(void)pick:(id)sender{
 NSOpenPanel *p=NSOpenPanel.openPanel;p.allowsMultipleSelection=YES;p.canChooseDirectories=YES;
 if(p.runModal==NSModalResponseOK){lbSelectPage(1);sendScoped(p.URLs,0);}
}
-(void)inbox:(id)sender{
 [NSFileManager.defaultManager createDirectoryAtPath:inboxPath() withIntermediateDirectories:YES attributes:nil error:nil];
 [NSWorkspace.sharedWorkspace openURL:[NSURL fileURLWithPath:inboxPath()]];
}
-(void)cancelTransfer:(id)sender{if(busy)cancelSend=true;}
-(void)reconnect:(id)sender{
 if(occupied){
  NSAlert *a=[NSAlert new];a.messageText=@"切换到 LinkBridge？";
  a.informativeText=@"将暂时退出原厂 U3MacKMLink 和 GoBridgeDemonU3，会中断共享和文件传输。";
  [a addButtonWithTitle:@"取消"];[a addButtonWithTitle:@"退出原厂共享"];
  if(a.runModal==NSAlertSecondButtonReturn){
   NSString *base=[@"~/Library/MacKMLink/U3MacKMLink.app/Contents/" stringByExpandingTildeInPath];
   for(NSRunningApplication *app in NSWorkspace.sharedWorkspace.runningApplications){
    NSString *path=app.executableURL.path;
    if([path hasPrefix:base]&&[@[@"U3MacKMLink",@"GoBridgeDemonU3"] containsObject:path.lastPathComponent])[app terminate];
   }
  }
  return;
 }
  if(busy||ready){note(@"连接仍在使用");return;}
 if(sessionOpen&&!failed)fail(@"手动重新连接");
 dispatch_semaphore_signal(retrySignal);
}
-(void)up:(id)sender{if(trail.count)[trail removeLastObject];browse();}
-(void)saveSelection:(id)sender{
 NSInteger i=table.selectedRow;
 if(!ready||i<0||i>=rows.count){note(@"请先选择一个文件或文件夹");return;}
 NSDictionary *row=rows[i];
 dataPacket(packet('G',[row[@"id"] intValue],[row[@"size"] longLongValue]<0,NULL,0));
 note(@"已请求下载");
}
-(void)refresh:(id)sender{browse();}
-(void)download:(id)sender{
 NSInteger i=table.selectedRow;if(!ready||i<0||i>=rows.count)return;
 NSDictionary *row=rows[i];
 if([row[@"size"] longLongValue]<0){[trail addObject:row];browse();}
 else{dataPacket(packet('G',[row[@"id"] intValue],0,NULL,0));note(@"正在请求文件");}
}
-(NSDragOperation)draggingEntered:(id<NSDraggingInfo>)sender{
 if(!ready||busy)return NSDragOperationNone;
 transferBox.borderColor=NSColor.controlAccentColor;transferBox.borderWidth=2;
 return NSDragOperationCopy;
}
-(void)draggingExited:(id<NSDraggingInfo>)sender{transferBox.borderWidth=0;}
-(void)draggingEnded:(id<NSDraggingInfo>)sender{transferBox.borderWidth=0;}
-(BOOL)performDragOperation:(id<NSDraggingInfo>)sender{
 transferBox.borderWidth=0;
 lbSelectPage(1);
 sendScoped([sender.draggingPasteboard readObjectsForClasses:@[NSURL.class] options:@{NSPasteboardURLReadingFileURLsOnlyKey:@YES}],0);return YES;
}
-(BOOL)applicationShouldTerminateAfterLastWindowClosed:(NSApplication*)app{return NO;}
-(BOOL)windowShouldClose:(NSWindow*)w{
 [w orderOut:nil];[NSApp setActivationPolicy:NSApplicationActivationPolicyAccessory];return NO;
}
-(BOOL)applicationShouldHandleReopen:(NSApplication*)app hasVisibleWindows:(BOOL)visible{
 [self showPanel:nil];return NO;
}
-(void)applicationWillTerminate:(NSNotification*)n{
   quitting=true;dispatch_semaphore_signal(retrySignal);
   lbKeepAwake(NO);
   if(lbActivity){[NSProcessInfo.processInfo endActivity:lbActivity];lbActivity=nil;}
   reverseInputShutdown();
   if(connected&&!failed)writeUSB(packet('Q',cookie,remote,NULL,0));
  @synchronized(eventLock){failed=true;releaseInput();}
}
@end
static void lbCursorSignalHandler(int sig){
 reverseCursorRestoreSignal();
 signal(sig,SIG_DFL);raise(sig);
}
int main(int argc,char **argv){@autoreleasepool{
  inputLock=[NSObject new];dataLock=[NSObject new];eventLock=[NSObject new];
  screen=CGDisplayBounds(CGMainDisplayID());
  cookie=arc4random()|1;
  signal(SIGTERM,lbCursorSignalHandler);signal(SIGINT,lbCursorSignalHandler);signal(SIGHUP,lbCursorSignalHandler);
  [NSApplication sharedApplication];[NSApp setActivationPolicy:NSApplicationActivationPolicyRegular];
  // The panel is often hidden in the menu bar; App Nap throttles its timers and I/O.
  // This activity opts out of App Nap/priority throttling but still allows idle sleep.
  lbActivity=[NSProcessInfo.processInfo beginActivityWithOptions:
    (NSActivityUserInitiatedAllowingIdleSystemSleep|NSActivityLatencyCritical) reason:@"USB link input and heartbeat"];
  reverseCursorRecoverNow();
  void (^lbScreenWake)(NSNotification *n)=^(NSNotification *note){
   (void)note;
   if(atomic_load(&reverseActive))return;
   fprintf(stderr,"LB_CURSOR_WAKE\n");fflush(stderr);
   reverseCursorEnsureAssociated();
  };
  [[NSWorkspace sharedWorkspace].notificationCenter addObserverForName:NSWorkspaceScreensDidWakeNotification object:nil queue:NSOperationQueue.mainQueue usingBlock:lbScreenWake];
  [[NSWorkspace sharedWorkspace].notificationCenter addObserverForName:NSWorkspaceDidWakeNotification object:nil queue:NSOperationQueue.mainQueue usingBlock:lbScreenWake];
  id ctrlWinPref=[NSUserDefaults.standardUserDefaults objectForKey:@"ctrlAsWinKey"];
  atomic_store(&reverseCtrlToWin,ctrlWinPref?[ctrlWinPref boolValue]:YES);
  id edgePref=[NSUserDefaults.standardUserDefaults objectForKey:@"edgeEntry"];
  atomic_store(&reverseEdgeEnabled,edgePref?[edgePref boolValue]:YES);
  if(!testMode)NSApp.appearance=[NSAppearance appearanceNamed:NSAppearanceNameDarkAqua];
  window=[[NSWindow alloc]initWithContentRect:NSMakeRect(0,0,674,780) styleMask:7 backing:NSBackingStoreBuffered defer:NO];
 window.title=@"LinkBridge";window.releasedWhenClosed=NO;
 window.titlebarAppearsTransparent=YES;window.titleVisibility=NSWindowTitleHidden;
 window.backgroundColor=lbBG();
 Drop *drop=[[Drop alloc]initWithFrame:window.contentView.bounds];window.contentView=drop;NSApp.delegate=drop;
 [drop registerForDraggedTypes:@[NSPasteboardTypeFileURL]];
 setupBrowser(drop);
 if(!testMode){[window center];[window makeKeyAndOrderFront:nil];[NSApp activateIgnoringOtherApps:YES];}
 upload=dispatch_queue_create("files",DISPATCH_QUEUE_SERIAL);
 if(!testMode){
  NSMenu *bar=[[NSMenu alloc]initWithTitle:@"LinkBridge"];
  NSMenuItem *appItem=[[NSMenuItem alloc]init];[bar addItem:appItem];
  NSMenu *appMenu=[[NSMenu alloc]initWithTitle:@"LinkBridge"];appItem.submenu=appMenu;
  [appMenu addItemWithTitle:@"关于 LinkBridge" action:@selector(orderFrontStandardAboutPanel:) keyEquivalent:@""];
  [appMenu addItem:NSMenuItem.separatorItem];
  [appMenu addItemWithTitle:@"隐藏 LinkBridge" action:@selector(hide:) keyEquivalent:@"h"];
  [appMenu addItemWithTitle:@"关闭窗口" action:@selector(performClose:) keyEquivalent:@"w"];
  [appMenu addItem:NSMenuItem.separatorItem];
  [appMenu addItemWithTitle:@"退出 LinkBridge" action:@selector(terminate:) keyEquivalent:@"q"];
  NSApp.mainMenu=bar;
  window.delegate=drop;
  tray=[NSStatusBar.systemStatusBar statusItemWithLength:NSVariableStatusItemLength];
  NSImage *symbol=[NSImage imageWithSystemSymbolName:@"link" accessibilityDescription:@"LinkBridge"];
  symbol.template=YES;tray.button.image=symbol;tray.button.title=@" LB";tray.button.imagePosition=NSImageLeft;
  tray.menu=[[NSMenu alloc]initWithTitle:@"LinkBridge"];
  [tray.menu addItemWithTitle:@"显示 LinkBridge" action:@selector(showPanel:) keyEquivalent:@""].target=drop;
  [tray.menu addItemWithTitle:@"打开收件箱" action:@selector(inbox:) keyEquivalent:@""].target=drop;
  [tray.menu addItemWithTitle:@"停止共享目录" action:@selector(unshare:) keyEquivalent:@""].target=drop;
  [tray.menu addItem:NSMenuItem.separatorItem];
  [tray.menu addItemWithTitle:@"退出共享" action:@selector(terminate:) keyEquivalent:@""].target=NSApp;
  [drop checkAccess:nil];
  [NSTimer scheduledTimerWithTimeInterval:1 repeats:YES block:^(NSTimer *t){updateWheelPolicy();if(authorized!=AXIsProcessTrusted())[drop checkAccess:nil];
   else if(authorized&&reverseTap&&(!CFMachPortIsValid(reverseTap)||!CGEventTapIsEnabled(reverseTap))){
    reverseInputExit(YES);reverseInputCreateTap();
   }}];
 }
 retrySignal=dispatch_semaphore_create(0);
 // Heartbeats must not be tied to the main run loop: modal panels, menu
 // tracking, window dragging and App Nap all pause or delay main-queue timers.
 NSString *heartbeatName=deviceName();
 dispatch_queue_t hbQueue=dispatch_queue_create("LinkBridge.heartbeat",DISPATCH_QUEUE_SERIAL);
 lbHeartbeatTimer=dispatch_source_create(DISPATCH_SOURCE_TYPE_TIMER,0,0,hbQueue);
 dispatch_source_set_timer(lbHeartbeatTimer,dispatch_time(DISPATCH_TIME_NOW,300*NSEC_PER_MSEC),
   300*NSEC_PER_MSEC,50*NSEC_PER_MSEC);
 dispatch_source_set_event_handler(lbHeartbeatTimer,^{
  @autoreleasepool{
   if(quitting||failed||!sessionOpen)return;
   writeUSB(heartbeatPacket('H',(uint32_t)cookie,(uint32_t)remote,
     atomic_load(&authorized)&&lbPref(@"allowRemoteControl",YES),fileEnabled,
     lbPref(@"textSync",YES),lbPref(@"fileSync",NO),heartbeatName));
  }
 });
 dispatch_resume(lbHeartbeatTimer);
 dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED,0),^{
  int delay=1;
  while(!quitting&&libusb_init(NULL)){
   dispatch_async(dispatch_get_main_queue(),^{linkState.stringValue=@"USB 初始化失败 · 正在重试";});
   dispatch_semaphore_wait(retrySignal,dispatch_time(DISPATCH_TIME_NOW,3*NSEC_PER_SEC));
  }
  while(!quitting){@autoreleasepool{
   libusb_device_handle *device=libusb_open_device_with_vid_pid(NULL,0x0ea0,0x7301);
   int r=device?libusb_claim_interface(device,5):LIBUSB_ERROR_NO_DEVICE;
   if(r){
    if(device)libusb_close(device);
    dispatch_async(dispatch_get_main_queue(),^{
     occupied=r==LIBUSB_ERROR_ACCESS||r==LIBUSB_ERROR_BUSY;
     retryButton.title=occupied?@"退出原厂共享":@"立即重试";
     linkState.stringValue=r==LIBUSB_ERROR_NO_DEVICE?@"未检测到对拷线":@"USB 接口暂不可用";
    });
   }else{
    usb=device;beginSession();sessionOpen=true;lbKeepAwake(YES);
    dispatch_async(dispatch_get_main_queue(),^{
     occupied=NO;retryButton.title=@"立即重试";
     linkState.stringValue=@"等待 Windows 启动";
    });
    dispatch_group_t readers=dispatch_group_create();
    dispatch_group_async(readers,dispatch_get_global_queue(QOS_CLASS_UTILITY,0),^{receive(139);});
    receive(137);
    dispatch_group_wait(readers,DISPATCH_TIME_FOREVER);
    sessionOpen=false;connected=ready=false;lbKeepAwake(NO);
    // Drain producers before replacing the device. Browser work can synchronously call the main queue.
    dispatch_sync(dispatch_get_main_queue(),^{
     generation++;requestID++;[rows removeAllObjects];[trail removeAllObjects];[table reloadData];
     remoteLabel.stringValue=@"等待 Windows 重新连接";
    });
    dispatch_sync(inputWriter(),^{});dispatch_sync(upload,^{});dispatch_sync(browserIO,^{});
    dispatch_sync(dispatch_get_main_queue(),^{
     [grants removeAllObjects];[indexByURL removeAllObjects];
     meter.doubleValue=0;progressLabel.stringValue=@"";busy=NO;
    });
    @synchronized(inputLock){@synchronized(dataLock){
     libusb_release_interface(device,5);libusb_close(device);usb=NULL;
    }}
    delay=1;
   }
   if(!quitting)dispatch_semaphore_wait(retrySignal,dispatch_time(DISPATCH_TIME_NOW,(int64_t)delay*NSEC_PER_SEC));
   delay=MIN(8,delay*2);
  }}
 });
 [NSTimer scheduledTimerWithTimeInterval:0.25 repeats:YES block:^(NSTimer *t){
  if(!testMode){
   BOOL available=ready&&!failed;
   sendAction.enabled=available&&!busy;
   cancelAction.enabled=available&&busy&&!cancelSend;
   downloadAction.enabled=available&&table.selectedRow>=0;
   parentAction.enabled=available&&trail.count>0;
   refreshAction.enabled=available;
   retryButton.hidden=available;
   retryButton.enabled=!available&&!busy;
   sendAction.hidden=busy;cancelAction.hidden=!busy;
   unshareAction.hidden=!shared;
   emptyFiles.hidden=rows.count>0;
   if(!available)emptyFiles.stringValue=@"连接后可浏览对端共享的文件";
   if(!available)linkState.textColor=(recovering||occupied)?lbWarn():lbInk2();
   if(!available&&recovering)guide.stringValue=@"正在自动重连，未完成的文件需要重新发送。";
   if(available&&authorized&&(!reverseTap||!CGEventTapIsEnabled(reverseTap))){
    guide.stringValue=@"反向控制未启动，请检查辅助功能和输入监控，在「更多」中重新检测";
   }else if(available&&authorized){
    NSString *peer=session.peerName.length?session.peerName:@"Windows";
    if(session.peerV2){
     guide.stringValue=session.requesting?[NSString stringWithFormat:@"正在请求控制 %@ · 等待确认",peer]:
       control?[NSString stringWithFormat:@"%@ 正在控制本机 · F9 收回",peer]:
       atomic_load(&reverseActive)?[NSString stringWithFormat:@"正在控制 %@ · F9 返回 Mac",peer]:
       [NSString stringWithFormat:@"对等连接 · F9 请求控制 %@",peer];
    }else{
     int sideIndex=atomic_load(&reverseWindowsSide);
     NSString *where=(sideIndex>=0&&sideIndex<4)?@[@"右侧",@"左侧",@"上方",@"下方"][sideIndex]:nil;
     NSString *layout=where?[@"Mac 在 Windows " stringByAppendingString:where]:@"键鼠已授权";
     guide.stringValue=control?@"Windows 正在控制本机 · F9 收回":atomic_load(&reverseActive)?@"正在控制 Windows · F9 返回 Mac":[layout stringByAppendingString:@" · F9 切换键鼠"];
    }
    peerNameLabel.stringValue=ready?(session.peerName.length?session.peerName:@"Windows"):@"等待发现";
    if(session.peerV2){
     roleLabel.stringValue=session.isCoordinator?@"本机为协调端":@"对端为协调端";
     directionLabel.stringValue=session.requesting?@"等待对端确认":
       control?[NSString stringWithFormat:@"%@ 键鼠 → 本机",peer]:
       atomic_load(&reverseActive)?[NSString stringWithFormat:@"本机键鼠 → %@",peer]:
       @"等待请求";
    }else{
     roleLabel.stringValue=@"旧协议";
     directionLabel.stringValue=control?@"Windows 键鼠 → 本机":atomic_load(&reverseActive)?@"本机键鼠 → Windows":@"USB 已连接";
    }
    controlAction.title=control||atomic_load(&reverseActive)?@"收回控制":session.requesting?@"取消请求":@"请求控制对端";
    controlAction.enabled=available&&authorized&&CGPreflightListenEventAccess();
   }
   refreshBrowserChrome();
   lbSyncTabShortcuts();
  }
  if(failed)return;
  if(session.requesting&&now()-session.requestedAt>5){
   writeUSB(packet('3',remote,cookie,NULL,0));sessionClearControl();
   note(@"Windows 未确认控制请求");
  }
  if(connected&&now()-atomic_load(&last)>5){fail(@"Windows 超过 5 秒未响应");return;}
  if(connected&&!ready&&now()-handshakeStart>10){fail(@"文件通道握手超时");return;}
  if(testMode)return;
  NSPasteboard *p=NSPasteboard.generalPasteboard;
  if(fileEnabled!=lbFileClip){atomic_store(&fileEnabled,lbFileClip);change=p.changeCount;}
  if(change==p.changeCount)return;
  change=p.changeCount;
  if(!ready||(!lbTextSync&&!fileEnabled))return;
  NSDictionary *opts=@{NSPasteboardURLReadingFileURLsOnlyKey:@YES};
  if([p canReadObjectForClasses:@[NSURL.class] options:opts]){
   if(!fileEnabled)return;
   if(!peerFiles){note(@"请在 Windows 也勾选文件剪贴板，再复制");return;}
   NSArray *urls=[p readObjectsForClasses:@[NSURL.class] options:opts];
   if(urls.count)sendBatch(urls,0,YES);
   return;
  }
  if(!lbTextSync)return;
  NSData *d=[[p stringForType:NSPasteboardTypeString] dataUsingEncoding:NSUTF8StringEncoding];
  if(d.length>1048576){note(@"文本超过 1 MiB");return;}
  dispatch_async(upload,^{
   static NSObject *lock;static dispatch_once_t once;dispatch_once(&once,^{lock=[NSObject new];});
   @synchronized(lock){
    for(int i=0;i<d.length;i+=1008){
     int n=(int)MIN(1008,d.length-i);writeUSB(packet('C',i,i+n==d.length,(const char*)d.bytes+i,n));
    }
   }
  });
 }];
#ifdef INTEGRATION
 #include "integration.h"
#endif
 NSArray<NSString*> *launchArguments=NSProcessInfo.processInfo.arguments;
 dispatch_async(dispatch_get_main_queue(),^{applyLaunchOptions(launchArguments);});
 [NSApp run];return 0;
}}
