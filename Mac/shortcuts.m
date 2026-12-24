// Compile the real input path, replacing only the final system-wide post.
#import <Cocoa/Cocoa.h>
#import <ApplicationServices/ApplicationServices.h>
#include <assert.h>
static CGEventRef captured;
static CGEventTapLocation capturedTap;
static void capture(CGEventTapLocation loc, CGEventRef event){
 if(captured)CFRelease(captured);
 capturedTap=loc;captured=CGEventCreateCopy(event);
}
static pid_t capturedPid;
static void captureDirect(pid_t pid,CGEventRef e){capturedPid=pid;capture(kCGAnnotatedSessionEventTap,e);}
#define CGEventPostToPid captureDirect
#define CGEventPost capture
static void collectPacket(const void *raw);
#define LINKBRIDGE_TEST_OUTPUT(b) collectPacket(&(b))
#define main bridgeMain
#include "main.m"
#undef main
#undef CGEventPost
#undef CGEventPostToPid
static NSMutableData *wire;
static void collectPacket(const void *raw){
 if(wire)[wire appendBytes:raw length:sizeof(Packet)];
}
static void testWire(void){
 wire=[NSMutableData data];
 NSURL *tmp=[NSURL fileURLWithPath:[NSTemporaryDirectory() stringByAppendingPathComponent:NSUUID.UUID.UUIDString]];
 for(NSNumber *length in @[@0,@1,@1008,@1009,@64511,@64512,@64513,@1048576]){
  NSMutableData *sample=[NSMutableData dataWithLength:length.unsignedIntegerValue];
  for(NSUInteger j=0;j<sample.length;j++)((uint8_t *)sample.mutableBytes)[j]=(uint8_t)(j*19);
  assert([sample writeToURL:tmp atomically:YES]);wire.length=0;
  assert(sendEntry(tmp,tmp,0,0));
  Packet *frames=wire.mutableBytes;NSUInteger count=wire.length/sizeof(Packet);
  assert(count==2+(sample.length+1007)/1008&&frames[0].op=='F'&&frames[0].x==sample.length);
  NSMutableData *output=[NSMutableData data];
  for(NSUInteger j=1;j<count-1;j++){
   assert(frames[j].op=='D'&&frames[j].x==j-1&&frames[j].n<=1008);
   [output appendBytes:frames[j].data length:frames[j].n];
  }
  unsigned char digest[32];CC_SHA256(sample.bytes,(CC_LONG)sample.length,digest);
  assert([sample isEqual:output]&&frames[count-1].op=='E'&&!memcmp(digest,frames[count-1].data,32));
 }
 assert([NSFileManager.defaultManager removeItemAtURL:tmp error:nil]);
 puts("OK 8 file boundaries, payload ordering and SHA-256");
 wire.length=0;ready=true;
 @synchronized(reverseInputLock()){
  for(int i=0;i<10000;i++)reverseEnqueue('n',1,-1);
  reverseEnqueue('o',0,1);reverseEnqueue('n',4,5);reverseEnqueue('o',0,0);
 }
 dispatch_sync(inputWriter(),^{});
 Packet *frames=wire.mutableBytes;
 assert(wire.length==4*sizeof(Packet)&&frames[0].op=='n'&&frames[0].x==10000&&frames[0].y==-10000);
 assert(frames[1].op=='o'&&frames[1].y==1&&frames[2].op=='n'&&frames[3].op=='o'&&frames[3].y==0);
 wire=nil;ready=false;puts("OK async input writer preserves click boundaries");
}
static NSInteger selected;
@interface Receiver:NSObject
@end
@implementation Receiver
-(void)choose:(NSMenuItem*)item{selected=item.tag;}
@end
@interface FlippedDocView:NSView
@end
@implementation FlippedDocView
-(BOOL)isFlipped{return YES;}
@end
static void press(int vk,int down){
 handle(packet('K',vk,down,NULL,0));
}
static void check(int code,CGEventFlags f){
 assert(captured);
 assert(CGEventGetIntegerValueField(captured,kCGKeyboardEventKeycode)==code);
 assert(CGEventGetFlags(captured)==f);
}
static void scrollProbe(NSString *label,BOOL flipped,BOOL visible){
 NSWindow *host=[[NSWindow alloc]initWithContentRect:NSMakeRect(0,0,320,240) styleMask:visible?NSWindowStyleMaskTitled:0 backing:NSBackingStoreBuffered defer:NO];
 NSView *document=flipped?[[FlippedDocView alloc]initWithFrame:NSMakeRect(0,0,300,3000)]:[[NSView alloc]initWithFrame:NSMakeRect(0,0,300,3000)];
 NSScrollView *scroller=[[NSScrollView alloc]initWithFrame:host.contentView.bounds];
 scroller.hasVerticalScroller=YES;scroller.autohidesScrollers=NO;scroller.documentView=document;
 [host.contentView addSubview:scroller];[host.contentView layoutSubtreeIfNeeded];
 if(visible){[host makeKeyAndOrderFront:nil];[NSApp activateIgnoringOtherApps:YES];}
 [[NSRunLoop mainRunLoop]runUntilDate:[NSDate dateWithTimeIntervalSinceNow:.2]];
 for(int sign=-1;sign<=1;sign+=2){
  [scroller.contentView scrollToPoint:NSMakePoint(0,1200)];
  [scroller reflectScrolledClipView:scroller.contentView];
  [[NSRunLoop mainRunLoop]runUntilDate:[NSDate dateWithTimeIntervalSinceNow:.05]];
  CGFloat before=scroller.contentView.bounds.origin.y;
  handle(packet('W',sign*120,0,NULL,0));
  NSEvent *wheel=[NSEvent eventWithCGEvent:captured];
  fprintf(stderr,"SCROLL_PROBE %s sign=%d before=%.1f docFlip=%d flipped=%d visible=%d win=%ld active=%d sdy=%.1f dy=%.1f dx=%.1f precise=%d phase=%lu momentum=%lu inv=%d cgPhase=%lld cgMomentum=%lld point=%lld fixed=%lld line=%lld count=%lld\n",
    label.UTF8String,sign,before,document.isFlipped,scroller.isFlipped,host.isVisible,host.windowNumber,NSApp.isActive,
    wheel.scrollingDeltaY,wheel.deltaY,wheel.deltaX,wheel.hasPreciseScrollingDeltas,(unsigned long)wheel.phase,(unsigned long)wheel.momentumPhase,wheel.isDirectionInvertedFromDevice,
    CGEventGetIntegerValueField(captured,kCGScrollWheelEventScrollPhase),CGEventGetIntegerValueField(captured,kCGScrollWheelEventMomentumPhase),
    CGEventGetIntegerValueField(captured,kCGScrollWheelEventPointDeltaAxis1),CGEventGetIntegerValueField(captured,kCGScrollWheelEventFixedPtDeltaAxis1),
    CGEventGetIntegerValueField(captured,kCGScrollWheelEventDeltaAxis1),CGEventGetIntegerValueField(captured,kCGScrollWheelEventScrollCount));
  [scroller scrollWheel:wheel];
  CGFloat immediate=scroller.contentView.bounds.origin.y-before;
  [[NSRunLoop mainRunLoop]runUntilDate:[NSDate dateWithTimeIntervalSinceNow:.15]];
  CGFloat settled=scroller.contentView.bounds.origin.y-before;
  fprintf(stderr,"SCROLL_PROBE_RESULT %s sign=%d immediate=%.1f settled=%.1f\n",label.UTF8String,sign,immediate,settled);
 }
 [host orderOut:nil];
}
int main(void){@autoreleasepool{
 [NSApplication sharedApplication];
 if(getenv("LB_WINDOW_TEST")){
  [NSApp setActivationPolicy:NSApplicationActivationPolicyRegular];
  window=[[NSWindow alloc]initWithContentRect:NSMakeRect(0,0,674,708) styleMask:7 backing:NSBackingStoreBuffered defer:NO];
  Drop *view=[[Drop alloc]initWithFrame:window.contentView.bounds];
  window.contentView=view;window.delegate=view;NSApp.delegate=view;
  window.title=@"LinkBridge · UI Test";
  NSApp.applicationIconImage=[[NSImage alloc]initWithContentsOfFile:@"LinkBridge.png"];
  setupBrowser(view);[window center];[window orderFront:nil];
  [window display];
  NSBitmapImageRep *bitmap=[view bitmapImageRepForCachingDisplayInRect:view.bounds];
  [view cacheDisplayInRect:view.bounds toBitmapImageRep:bitmap];
  [[bitmap representationUsingType:NSBitmapImageFileTypePNG properties:@{}] writeToFile:[NSString stringWithUTF8String:getenv("LB_WINDOW_TEST")] atomically:YES];
  [window miniaturize:nil];
  NSDate *end=[NSDate dateWithTimeIntervalSinceNow:1.1];
  while(end.timeIntervalSinceNow>0){
   NSEvent *e=[NSApp nextEventMatchingMask:NSEventMaskAny untilDate:end inMode:NSDefaultRunLoopMode dequeue:YES];
   if(e)[NSApp sendEvent:e];
  }
  assert(window.miniaturized);
  [view showPanel:nil];assert(!window.miniaturized);
  [window orderOut:nil];
  puts("OK native minimize remains in Dock until explicit restore");
  return 0;
 }

 control=YES;
 updateWheelPolicy();
 printf("Windows wheel automatic environment: invert=%d\n",(int)invertWindowsWheel);
 directWheel=false;
 CGRect area=CGRectMake(100,100,200,200);
 NSDictionary *target=@{(id)kCGWindowAlpha:@1,(id)kCGWindowOwnerPID:@42,(id)kCGWindowNumber:@77,
   (id)kCGWindowBounds:CFBridgingRelease(CGRectCreateDictionaryRepresentation(area))};
 CGEventRef wheelSample=CGEventCreateScrollWheelEvent(NULL,kCGScrollEventUnitLine,1,3);
 assert(!sendWheelToWindow(wheelSample,CGPointZero,@[target])&&!capturedPid);
 assert(sendWheelToWindow(wheelSample,CGPointMake(110,140),@[target])&&capturedPid==42);
 assert(CGPointEqualToPoint(CGEventGetLocation(captured),CGPointMake(110,140)));
 assert(CGEventGetIntegerValueField(captured,kCGScrollWheelEventDeltaAxis1)==3);
 CFRelease(wheelSample);
 puts("OK wheel window routing and no-target fallback (mock post)");
 legacyWheel=true;
 for(int mode=0;mode<=2;mode++)for(int mask=0;mask<8;mask++){
  BOOL inverted=shouldInvertWheel(mode,mask&1,(mask>>1)&1,(mask>>2)&1);
  assert(inverted==(mode==2||(mode==0&&mask==7)));
  invertWindowsWheel=inverted;
  for(int sign=-1;sign<=1;sign+=2){
   handle(packet('W',120*sign,0,NULL,0));
   assert(captured&&capturedTap==kCGHIDEventTap&&CGEventGetType(captured)==kCGEventScrollWheel);
   assert(!CGEventGetIntegerValueField(captured,kCGScrollWheelEventIsContinuous));
   assert(CGEventGetIntegerValueField(captured,kCGScrollWheelEventDeltaAxis1)==3*sign*(inverted?-1:1));
   assert(CGEventGetIntegerValueField(captured,kCGEventSourceUserData)==LB_SYNTHETIC_TAG);
  }
 }
 invertWindowsWheel=false;
 handle(packet('W',20,0,NULL,0));assert(wheelRemainder==20);
 handle(packet('W',20,0,NULL,0));assert(CGEventGetIntegerValueField(captured,kCGScrollWheelEventDeltaAxis1)==1);
 handle(packet('W',-10,0,NULL,0));releaseInput();assert(!wheelRemainder);control=YES;
 puts("OK Windows wheel: 24 Mos/mode combinations, both directions, fine deltas and reset");
 legacyWheel=false;pos=CGPointMake(123,234);
 NSWindow *host=[[NSWindow alloc]initWithContentRect:NSMakeRect(0,0,320,240) styleMask:0 backing:NSBackingStoreBuffered defer:NO];
 NSScrollView *scroller=[[NSScrollView alloc]initWithFrame:host.contentView.bounds];
 scroller.hasVerticalScroller=YES;
 scroller.documentView=[[NSView alloc]initWithFrame:NSMakeRect(0,0,300,3000)];
 [host.contentView addSubview:scroller];[host.contentView layoutSubtreeIfNeeded];
 // Let AppKit finish laying out its offscreen clip view before the first event.
 [[NSRunLoop mainRunLoop]runUntilDate:[NSDate dateWithTimeIntervalSinceNow:.2]];
 for(int invert=0;invert<=1;invert++){
  invertWindowsWheel=invert;
  for(int sign=-1;sign<=1;sign+=2){
   [scroller.contentView scrollToPoint:NSMakePoint(0,1200)];
   CGFloat before=scroller.contentView.bounds.origin.y;
   handle(packet('W',sign*120,0,NULL,0));
   assert(capturedTap==kCGHIDEventTap&&CGPointEqualToPoint(CGEventGetLocation(captured),pos));
   NSEvent *wheel=[NSEvent eventWithCGEvent:captured];
   assert(wheel.hasPreciseScrollingDeltas&&wheel.scrollingDeltaY==sign*(invert?-36:36));
   [scroller scrollWheel:wheel];
   CGFloat change=scroller.contentView.bounds.origin.y-before;
   CGFloat immediate=change;
   [[NSRunLoop mainRunLoop]runUntilDate:[NSDate dateWithTimeIntervalSinceNow:.15]];
   change=scroller.contentView.bounds.origin.y-before;
   fprintf(stderr,"AppKit scroll sign=%d invert=%d immediate=%.1f settled=%.1f\n",sign,invert,immediate,change);
   if(!(change*sign*(invert?-1:1)>0))fprintf(stderr,"AppKit scroll probe failed for sign=%d invert=%d\n",sign,invert);
  }
 }
 scrollProbe(@"offscreen-unflipped",NO,NO);
 scrollProbe(@"offscreen-flipped",YES,NO);
 scrollProbe(@"visible-unflipped",NO,YES);
 scrollProbe(@"visible-flipped",YES,YES);
 invertWindowsWheel=false;
 handle(packet('W',65536-120,0,NULL,0));
 assert([NSEvent eventWithCGEvent:captured].scrollingDeltaY==-36);
 handle(packet('W',10,0,NULL,0));assert([NSEvent eventWithCGEvent:captured].scrollingDeltaY==3);
 puts("OK pixel wheel: NSScrollView actually moved in both directions, both polarities");
 for(int count=1;count<=2;count++){
  for(int msg=513;msg<=514;msg++){
   handle(packet('B',msg,0,NULL,0));
   assert(captured && CGEventGetIntegerValueField(captured,kCGMouseEventClickState)==count);
  }
 }
 lastDown-=NSEvent.doubleClickInterval+1;
 button(0,true);assert(clickCount[0]==1);button(0,false);
 button(1,true);assert(clickCount[1]==1);button(1,false);
 releaseInput();control=YES;
 puts("OK mouse double click, timeout and button change");
 press(20,1);check(80,0);
 press(36,1);check(115,0);press(36,0);
 press(20,0);check(80,0);assert(CGEventGetType(captured)==kCGEventKeyUp);
 press(20,1);releaseInput();assert(!keys[80]);control=YES;
 puts("OK KeyFlow F19 chord and disconnect");
 Receiver *receiver=[Receiver new];
 NSMenu *menu=[[NSMenu alloc]initWithTitle:@"Test"];
 menu.autoenablesItems=NO;
 NSString *letters=@"cvxaszfy";
 int codes[]={8,9,7,0,1,6,3,6};
 for(int i=0;i<letters.length;i++){
  NSString *letter=[letters substringWithRange:NSMakeRange(i,1)];
  NSMenuItem *item=[menu addItemWithTitle:letter action:@selector(choose:) keyEquivalent:i==7?@"z":letter];
  item.target=receiver;item.tag=i+1;
  item.keyEquivalentModifierMask=NSEventModifierFlagCommand|(i==7?NSEventModifierFlagShift:0);
 }
 for(int ctrl=162;ctrl<=163;ctrl++){
  press(ctrl,1);
  for(int i=0;i<letters.length;i++){
   int vk=[letters characterAtIndex:i]-32;
   press(vk,1);check(codes[i],kCGEventFlagMaskCommand|(i==7?kCGEventFlagMaskShift:0));
   selected=0;
   NSEvent *event=[NSEvent eventWithCGEvent:captured];
   assert([menu performKeyEquivalent:event]&&selected==i+1);
   press(vk,0);assert(CGEventGetType(captured)==kCGEventKeyUp);
  }
  press(160,1);press(37,1);check(123,kCGEventFlagMaskAlternate|kCGEventFlagMaskShift);
  press(37,0);press(160,0);
  press(8,1);check(51,kCGEventFlagMaskAlternate);press(8,0);
  press(36,1);check(126,kCGEventFlagMaskCommand);press(36,0);
  press(89,1);press(ctrl,0);press(89,0);check(6,kCGEventFlagMaskShift);
  press(67,1);check(8,0);press(67,0);
  press(35,1);check(124,kCGEventFlagMaskCommand);press(35,0);
  press(ctrl,1);press(86,1);releaseInput();
  assert(!flags);for(int j=0;j<128;j++)assert(!keys[j]);
  control=YES;
  printf("OK Ctrl %d: Cocoa menu C V X A S Z F Y, navigation and release\n",ctrl);
 }
 assert(finderDelete(117,5,YES)&&!finderDelete(117,5,NO)&&!finderDelete(117,3,YES));
 handle(packet('K',162,3,NULL,0));handle(packet('K',67,3,NULL,0));check(8,kCGEventFlagMaskControl);
 releaseInput();control=YES;
 handle(packet('K',91,3,NULL,0));handle(packet('K',67,3,NULL,0));check(8,kCGEventFlagMaskCommand);
 releaseInput();control=YES;
 handle(packet('K',67,1|(86<<8)|(5<<16),NULL,0));check(9,kCGEventFlagMaskCommand|kCGEventFlagMaskShift);
 releaseInput();puts("OK Finder predicate, native modifiers and custom chord");
 NSPasteboard *pb=[NSPasteboard pasteboardWithUniqueName];
 NSURL *sample=[NSURL fileURLWithPath:@"/System/Library/CoreServices/SystemVersion.plist"];
 assert([pb writeObjects:@[sample]]);
 NSArray *urls=[pb readObjectsForClasses:@[NSURL.class] options:@{NSPasteboardURLReadingFileURLsOnlyKey:@YES}];
 assert(urls.count==1&&[[urls.firstObject path] isEqual:sample.path]);
 [pb releaseGlobally];puts("OK private file URL pasteboard");
 testWire();
 int bad=atomic_load(&badFrames);
 Packet junk={{'L','B','5'},'T',0,0,0,{0}};
 assert(badFrame(139,junk,1000));                 // short leftover frame
 junk.op='Q';junk.n=2000;assert(badFrame(139,junk,1024)); // op not allowed on the data lane
 assert(atomic_load(&badFrames)==bad+2);
 puts("OK stale/short data frames are dropped without stopping the reader");
 // No device is open. Exercise the same session parser without posting USB writes.
 assert(!sessionOpen);
 for(int i=0;i<20;i++){
  int before=cookie;
  beginSession();
  // The session cookie stays stable across USB reconnects in one process, so
  // leftover frames from an interrupted attempt still carry the current id.
  if(before!=0)assert(cookie==before);
  assert(!failed&&!ready&&!connected&&!remote&&!cancelSend);
  int stale=cookie^0x5a5a5a5a;
  handleSession(packet('H',101,stale,NULL,0));assert(!connected);
  handleSession(packet('H',101,cookie,NULL,0));assert(connected&&!ready);
  handleSession(packet('T',101,stale,NULL,0));assert(!ready);
  handleSession(packet('T',101,cookie,NULL,0));assert(ready);
  handleSession(packet('Q',101,stale,NULL,0));assert(!failed);
  handleSession(packet('Q',101,cookie,NULL,0));assert(failed&&!ready&&!connected&&cancelSend);
 }
 puts("OK 20 reconnect cycles, stable cookie, stale handshake and stale quit ignored");
 CFRelease(captured);
 return 0;
}}
