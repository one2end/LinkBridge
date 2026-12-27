#!/bin/bash
set -eu
cd "$(dirname "$0")"
export PATH=/usr/bin:/bin:/usr/sbin:/sbin
if ! xcrun --find clang >/dev/null 2>&1 || ! xcrun --find make >/dev/null 2>&1; then
  echo '请先运行 xcode-select --install，安装完成后重试。' >&2
  exit 1
fi
if [ "$(sysctl -in sysctl.proc_translated 2>/dev/null || true)" = 1 ]; then
  exec arch -arm64 /bin/bash ./build.sh
fi
echo 'ffaa41d741a8a3bee244ac8e54a72ea05bf2879663c098c82fc5757853441575  libusb-1.0.27.tar.bz2' | shasum -a 256 -c -
work="$(mktemp -d /tmp/linkbridge.XXXXXXXX)"
trap 'rm -rf "$work"' EXIT
prefix="$work/local"
tar -xjf libusb-1.0.27.tar.bz2 -C "$work"
(
  cd "$work/libusb-1.0.27"
  CC=clang /bin/sh ./configure --prefix="$prefix" --disable-shared --enable-static
  make -j4
  make install
)
xcrun clang -I"$prefix/include/libusb-1.0" probe.c "$prefix/lib/libusb-1.0.a" -framework IOKit -framework CoreFoundation -framework Security -lobjc -o "$work/probe"
app="$work/LinkBridge.app"
mkdir -p "$app/Contents/MacOS"
mkdir -p "$app/Contents/Resources" "$work/LinkBridge.iconset"
for n in 16 32 128 256 512; do
  sips -z "$n" "$n" LinkBridge.png --out "$work/LinkBridge.iconset/icon_${n}x${n}.png" >/dev/null
  sips -z "$((n*2))" "$((n*2))" LinkBridge.png --out "$work/LinkBridge.iconset/icon_${n}x${n}@2x.png" >/dev/null
done
iconutil -c icns "$work/LinkBridge.iconset" -o "$app/Contents/Resources/LinkBridge.icns"
cat > "$app/Contents/Info.plist" <<'EOF'
<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><dict>
<key>CFBundleExecutable</key><string>LinkBridge</string>
<key>CFBundleIdentifier</key><string>local.linkbridge.desktop</string>
<key>CFBundleName</key><string>LinkBridge</string>
<key>CFBundleIconFile</key><string>LinkBridge.icns</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleVersion</key><string>1.8.0</string>
<key>CFBundleShortVersionString</key><string>1.8.0</string>
<key>LSMinimumSystemVersion</key><string>11.0</string>
<key>NSHighResolutionCapable</key><true/>
<key>NSAppSleepDisabled</key><true/>
<key>NSDownloadsFolderUsageDescription</key><string>保存来自 Windows 的文件</string>
<key>NSDocumentsFolderUsageDescription</key><string>访问你选择共享给 Windows 的文档</string>
<key>NSDesktopFolderUsageDescription</key><string>访问你选择共享给 Windows 的桌面文件</string>
<key>NSRemovableVolumesUsageDescription</key><string>访问你选择共享给 Windows 的可移动磁盘文件</string>
</dict></plist>
EOF
xcrun clang -arch "$(uname -m)" -O2 -fobjc-arc -fblocks -framework Cocoa -framework ApplicationServices -I"$prefix/include/libusb-1.0" main.m "$prefix/lib/libusb-1.0.a" -framework IOKit -framework Security -o "$app/Contents/MacOS/LinkBridge"
# Prefer the persistent local signing identity: an ad-hoc signature yields a
# per-build cdhash requirement, so every rebuild loses the macOS Accessibility
# and Input Monitoring grants. The keychain holds a throwaway self-signed
# "code signing" certificate created once on this Mac; its requirement is
# identifier + certificate root, stable across rebuilds.
sign_keychain="$HOME/Library/Keychains/lbcodesign.keychain-db"
sign_identity="LinkBridge Local Code Signing"
sign_pass_file="$HOME/Library/Keychains/lbcodesign.pass"
if [ -f "$sign_keychain" ] && security find-identity -p codesigning "$sign_keychain" 2>/dev/null | grep -q "$sign_identity"; then
  if [ -f "$sign_pass_file" ]; then security unlock-keychain -p "$(cat "$sign_pass_file")" "$sign_keychain" >/dev/null 2>&1 || true; fi
  codesign --force --keychain "$sign_keychain" --sign "$sign_identity" "$app"
else
  codesign --force --sign - "$app"
fi
output="${LB_OUTPUT:-../dist/mac-only}"
mkdir -p "$output"
ditto -c -k --keepParent "$app" "$output/LinkBridge-Mac.zip"
file "$app/Contents/MacOS/LinkBridge"
if [ "${1:-}" = test ]; then
  xcrun clang -fobjc-arc -fblocks -framework Cocoa -framework ApplicationServices -I"$prefix/include/libusb-1.0" shortcuts.m "$prefix/lib/libusb-1.0.a" -framework IOKit -framework Security -o "$work/shortcuts"
  env -u LB_WINDOW_TEST "$work/shortcuts"
  if [ -n "${LB_WINDOW_TEST:-}" ]; then "$work/shortcuts"; fi
  # Offline reverse-input tests: synthetic CGEvents feed the tap callback; the
  # warp, writeUSB, note and session flags are capturing stubs, so no real
  # event tap is installed, no cursor is moved and no USB frame is sent.
  cat > "$work/reversetest.m" <<'REVERSE_TEST_EOF'
#import <Cocoa/Cocoa.h>
#import <ApplicationServices/ApplicationServices.h>
#include <stdatomic.h>
#include <math.h>
#include <string.h>

typedef struct {char magic[3],op; int32_t x,y,n; unsigned char data[1008];} Packet;
#define DATAOPS "CFDEALJNGVUTOZ[]"
static CGRect screen;
static atomic_bool authorized,connected,ready,failed;
static _Atomic(BOOL) control;
static void note(NSString *s){(void)s;}
static Packet packet(char op,int x,int y,const void*p,int n){
 Packet b={{'L','B','5'},op,x,y,n,{0}};
 if(n&&p)memcpy(b.data,p,n);
 return b;
}
static Packet sent[4096];
static int sentCount;
static void writeUSB(Packet b){if(sentCount<4096)sent[sentCount++]=b;}
static int freezeCount,thawCount;
static BOOL cursorFrozen;
static BOOL reverseTestCursorFreeze(BOOL frozen){
 if(frozen)freezeCount++; else thawCount++;
 cursorFrozen=frozen;
 return YES;
}
static int localReturns;
static void returnForwardControl(void){localReturns++;}
#include "ReverseInput.h"

static int checks,failures;
static void check(int ok,const char *what,int line){
 checks++;
 if(!ok){failures++;printf("FAIL line %d: %s\n",line,what);}
}
#define CHECK(x) check((x)?1:0,#x,__LINE__)
static void expectFrame(int i,char op,int x,int y,int line){
 checks++;
 if(i>=sentCount||sent[i].op!=op||sent[i].x!=x||sent[i].y!=y||sent[i].n!=0||memcmp(sent[i].magic,"LB5",3)!=0){
  failures++;
  if(i<sentCount)printf("FAIL line %d: sent[%d] = %c %d %d n=%d (want %c %d %d n=0)\n",line,i,sent[i].op,sent[i].x,sent[i].y,sent[i].n,op,x,y);
  else printf("FAIL line %d: missing sent[%d] (want %c %d %d); sentCount=%d\n",line,i,op,x,y,sentCount);
 }
}
#define EXPECT_FRAME(i,op,x,y) expectFrame(i,op,x,y,__LINE__)
static void resetCapture(void){sentCount=0;freezeCount=0;thawCount=0;}
static void resetWorld(void){
 if(atomic_load(&reverseActive))reverseInputExit(NO);
 resetCapture();reverseEdgeAfter=0;
 atomic_store(&authorized,true);atomic_store(&connected,true);atomic_store(&ready,true);
 atomic_store(&failed,false);atomic_store(&control,NO);
 atomic_store(&reverseWindowsSide,-1);
 atomic_store(&reverseEdgeEnabled,true);
 reverseF9Down=NO;
}
static CGEventRef cb(CGEventType type,CGEventRef e){return reverseInputCallback(NULL,type,e,NULL);}
static CGEventRef keyEvent(CGEventType type,int kc,CGEventFlags flags,BOOL repeat){
 CGEventRef e=CGEventCreateKeyboardEvent(NULL,(CGKeyCode)kc,type==kCGEventKeyDown);
 CGEventSetType(e,type);
 CGEventSetFlags(e,flags);
 if(type==kCGEventKeyDown)CGEventSetIntegerValueField(e,kCGKeyboardEventAutorepeat,repeat?1:0);
 return e;
}
static void feedMove(double x,double y,BOOL swallow){
 CGEventRef e=CGEventCreateMouseEvent(NULL,kCGEventMouseMoved,CGPointMake(x,y),kCGMouseButtonLeft);
 CHECK(e!=NULL);
 if(reverseActive){
  CGEventSetIntegerValueField(e,kCGMouseEventDeltaX,(int)(x-500));
  CGEventSetIntegerValueField(e,kCGMouseEventDeltaY,(int)(y-400));
 }
 CGEventRef r=cb(kCGEventMouseMoved,e);
 if(swallow)CHECK(r==NULL);else CHECK(r==e);
 CFRelease(e);
}
static void feedMouse(CGEventType type,double x,double y,CGMouseButton button,BOOL swallow){
 CGEventRef e=CGEventCreateMouseEvent(NULL,type,CGPointMake(x,y),button);
 CHECK(e!=NULL);
 if(type==kCGEventLeftMouseDragged)CGEventSetIntegerValueField(e,kCGMouseEventDeltaX,(int)(x-500));
 CGEventRef r=cb(type,e);
 if(swallow)CHECK(r==NULL);else CHECK(r==e);
 CFRelease(e);
}
static void feedKey(CGEventType type,int kc,CGEventFlags flags,BOOL repeat,BOOL swallow){
 CGEventRef e=keyEvent(type,kc,flags,repeat);
 CHECK(e!=NULL);
 CGEventRef r=cb(type,e);
 if(swallow)CHECK(r==NULL);else CHECK(r==e);
 CFRelease(e);
}

static const struct {int kc,vk;} expectedMap[]={
 {0,0x41},{1,0x53},{2,0x44},{3,0x46},{4,0x48},{5,0x47},{6,0x5A},{7,0x58},{8,0x43},{9,0x56},
 {10,0xE2},{11,0x42},{12,0x51},{13,0x57},{14,0x45},{15,0x52},{16,0x59},{17,0x54},
 {18,0x31},{19,0x32},{20,0x33},{21,0x34},{22,0x36},{23,0x35},{24,0xBB},{25,0x39},{26,0x37},
 {27,0xBD},{28,0x38},{29,0x30},{30,0xDD},{31,0x4F},{32,0x55},{33,0xDB},{34,0x49},{35,0x50},
 {36,0x0D},{37,0x4C},{38,0x4A},{39,0xDE},{40,0x4B},{41,0xBA},{42,0xDC},{43,0xBC},{44,0xBF},
 {45,0x4E},{46,0x4D},{47,0xBE},{48,0x09},{49,0x20},{50,0xC0},{51,0x08},{53,0x1B},
 {54,0xA3},{55,0xA2},{56,0xA0},{57,0x14},{58,0xA4},{59,0xA2},{60,0xA1},{61,0xA5},{62,0xA3},
 {64,0x80},{65,0x6E},{67,0x6A},{69,0x6B},{71,0x0C},{72,0xAF},{73,0xAE},{74,0xAD},
 {75,0x6F},{76,0x0D},{78,0x6D},{79,0x81},{80,0x82},{81,0xBB},
 {82,0x60},{83,0x61},{84,0x62},{85,0x63},{86,0x64},{87,0x65},{88,0x66},{89,0x67},
 {90,0x83},{91,0x68},{92,0x69},{93,0xDC},{94,0xE2},{95,0x6C},
 {96,0x74},{97,0x75},{98,0x76},{99,0x72},{100,0x77},{101,0x78},{103,0x7A},{105,0x7C},
 {106,0x7F},{107,0x7D},{109,0x79},{110,0x5D},{111,0x7B},{113,0x7E},
 {114,0x2D},{115,0x24},{116,0x21},{117,0x2E},{118,0x73},{119,0x23},{120,0x71},{121,0x22},
 {122,0x70},{123,0x25},{124,0x27},{125,0x28},{126,0x26},
};

static void testMapping(void){
 puts("A. Mac keycode -> Windows VK mapping, modifier bits and known gaps");
 BOOL listed[128]={NO};
 for(unsigned i=0;i<sizeof(expectedMap)/sizeof(expectedMap[0]);i++){
  int kc=expectedMap[i].kc,vk=expectedMap[i].vk;
  CHECK(kc>=0&&kc<128);
  listed[kc]=YES;
  checks++;
  if(reverseVKForMacKeycode(kc)!=vk){failures++;printf("FAIL mapping kc=%d want 0x%x got 0x%x\n",kc,vk,reverseVKForMacKeycode(kc));}
 }
 for(int kc=0;kc<128;kc++)if(!listed[kc]){
  checks++;
  if(reverseVKForMacKeycode(kc)!=0){failures++;printf("FAIL unmapped kc=%d got 0x%x\n",kc,reverseVKForMacKeycode(kc));}
 }
 for(int kc=0;kc<128;kc++){int vk=reverseVKForMacKeycode(kc);checks++;if(vk<0||vk>255){failures++;}}
 CHECK(reverseVKForMacKeycode(-1)==0);
 CHECK(reverseVKForMacKeycode(128)==0);
 CHECK(reverseVKForMacKeycode(999)==0);
 // Representative anchors: letters, digits, return/tab/space/delete/escape,
 // arrows/navigation, F1-F20, OEM punctuation and keypad.
 CHECK(reverseVKForMacKeycode(0)==0x41&&reverseVKForMacKeycode(6)==0x5A);
 CHECK(reverseVKForMacKeycode(29)==0x30&&reverseVKForMacKeycode(25)==0x39);
 CHECK(reverseVKForMacKeycode(36)==0x0D&&reverseVKForMacKeycode(48)==0x09);
 CHECK(reverseVKForMacKeycode(49)==0x20&&reverseVKForMacKeycode(51)==0x08&&reverseVKForMacKeycode(53)==0x1B);
 CHECK(reverseVKForMacKeycode(123)==0x25&&reverseVKForMacKeycode(126)==0x26);
 CHECK(reverseVKForMacKeycode(122)==0x70&&reverseVKForMacKeycode(101)==0x78&&reverseVKForMacKeycode(111)==0x7B);
 CHECK(reverseVKForMacKeycode(24)==0xBB&&reverseVKForMacKeycode(27)==0xBD&&reverseVKForMacKeycode(33)==0xDB&&reverseVKForMacKeycode(30)==0xDD);
 CHECK(reverseVKForMacKeycode(82)==0x60&&reverseVKForMacKeycode(92)==0x69);
 // Command and Control both convey Ctrl; Option maps to Alt; Shift to Shift.
 CHECK(reverseModifierBitsForFlags(0)==0);
 CHECK(reverseModifierBitsForFlags(kCGEventFlagMaskCommand)==2);
 CHECK(reverseModifierBitsForFlags(kCGEventFlagMaskControl)==2);
 CHECK(reverseModifierBitsForFlags(kCGEventFlagMaskCommand|kCGEventFlagMaskControl)==2);
 CHECK(reverseModifierBitsForFlags(kCGEventFlagMaskAlternate)==4);
 CHECK(reverseModifierBitsForFlags(kCGEventFlagMaskShift)==8);
 CHECK(reverseModifierBitsForFlags(kCGEventFlagMaskCommand|kCGEventFlagMaskAlternate|kCGEventFlagMaskShift)==14);
 CHECK(reverseModifierBitsForFlags(kCGEventFlagMaskAlphaShift|kCGEventFlagMaskSecondaryFn)==0);
 CHECK(reverseIsInputOp('i')&&reverseIsInputOp('n')&&reverseIsInputOp('o')&&reverseIsInputOp('v')&&
       reverseIsInputOp('j')&&reverseIsInputOp('z')&&reverseIsInputOp('s'));
 CHECK(!reverseIsInputOp('I')&&!reverseIsInputOp('M')&&!reverseIsInputOp('m')&&!reverseIsInputOp('K')&&
       !reverseIsInputOp('p')&&!reverseIsInputOp('\0'));
}

static void testGeometry(void){
 puts("B. edge detection, entry ratio and wheel line accumulation");
 CGRect r=CGRectMake(0,0,1000,800);
 // side 0: Mac left edge; side 1: right; side 2: bottom; side 3: top.
 CHECK(reverseShouldEnter(r,0,CGPointMake(0,400),-1,0));
 CHECK(!reverseShouldEnter(r,0,CGPointMake(0,400),1,0));
 CHECK(!reverseShouldEnter(r,0,CGPointMake(0,400),0,0));
 CHECK(!reverseShouldEnter(r,0,CGPointMake(1,400),-1,0));
 CHECK(reverseShouldEnter(r,0,CGPointMake(-2,400),0,0));
 CHECK(reverseShouldEnter(r,1,CGPointMake(999,400),1,0));
 CHECK(!reverseShouldEnter(r,1,CGPointMake(999,400),-1,0));
 CHECK(!reverseShouldEnter(r,1,CGPointMake(998,400),1,0));
 CHECK(reverseShouldEnter(r,1,CGPointMake(1002,400),0,0));
 CHECK(reverseShouldEnter(r,2,CGPointMake(300,799),0,1));
 CHECK(!reverseShouldEnter(r,2,CGPointMake(300,799),0,-1));
 CHECK(!reverseShouldEnter(r,2,CGPointMake(300,798),0,1));
 CHECK(reverseShouldEnter(r,2,CGPointMake(300,802),0,0));
 CHECK(reverseShouldEnter(r,3,CGPointMake(300,0),0,-1));
 CHECK(!reverseShouldEnter(r,3,CGPointMake(300,0),0,1));
 CHECK(!reverseShouldEnter(r,3,CGPointMake(300,1),0,-1));
 CHECK(reverseShouldEnter(r,3,CGPointMake(300,-3),0,0));
 CHECK(!reverseShouldEnter(r,0,CGPointMake(500,400),-1,0));
 CHECK(!reverseShouldEnter(r,99,CGPointMake(0,400),-1,0));
 CHECK(!reverseShouldEnter(r,-1,CGPointMake(0,400),-1,0));
 // Non-zero main-display origin must be honoured.
 CGRect off=CGRectMake(100,50,1000,800);
 CHECK(reverseShouldEnter(off,0,CGPointMake(100,450),-1,0)&&!reverseShouldEnter(off,0,CGPointMake(200,450),-1,0));
 CHECK(reverseShouldEnter(off,1,CGPointMake(1099,450),1,0)&&!reverseShouldEnter(off,1,CGPointMake(1000,450),1,0));
 CHECK(reverseShouldEnter(off,2,CGPointMake(600,849),0,1)&&!reverseShouldEnter(off,2,CGPointMake(600,800),0,1));
 CHECK(reverseShouldEnter(off,3,CGPointMake(600,50),0,-1)&&!reverseShouldEnter(off,3,CGPointMake(600,100),0,-1));
 // Entry ratio follows the shared edge, like the existing R frame.
 CHECK(reverseEntryRatio(r,0,CGPointMake(0,0))==0);
 CHECK(reverseEntryRatio(r,0,CGPointMake(0,400))==500000);
 CHECK(reverseEntryRatio(r,1,CGPointMake(999,600))==750000);
 CHECK(reverseEntryRatio(r,2,CGPointMake(250,799))==250000);
 CHECK(reverseEntryRatio(r,3,CGPointMake(900,0))==900000);
 CHECK(reverseEntryRatio(off,0,CGPointMake(100,450))==500000);
 CHECK(reverseEntryRatio(off,2,CGPointMake(600,849))==500000);
 CHECK(reverseEntryRatio(r,-1,CGPointMake(123,456))==500000);
 CHECK(reverseEntryRatio(r,0,CGPointMake(0,-10))==0);
 CHECK(reverseEntryRatio(r,0,CGPointMake(0,2000))==1000000);
 CHECK(reverseEntryRatio(r,2,CGPointMake(5000,799))==1000000);
 CHECK(reverseEntryRatio(r,2,CGPointMake(-50,799))==0);
 double acc=12.7;
 CHECK(reverseTakeWheelLines(&acc)==12&&fabs(acc-0.7)<1e-9);
 CHECK(reverseTakeWheelLines(&acc)==0&&fabs(acc-0.7)<1e-9);
 acc=-2.5;
 CHECK(reverseTakeWheelLines(&acc)==-2&&fabs(acc+0.5)<1e-9);
 acc=0.4;
 CHECK(reverseTakeWheelLines(&acc)==0);
 acc=5000.0;
 CHECK(reverseTakeWheelLines(&acc)==1000);
 acc=-5000.0;
 CHECK(reverseTakeWheelLines(&acc)==-1000);
}

static void testEdgeEntryAndMotion(void){
 puts("C. s-frame side, edge entry i-frame, HID deltas without per-event warping");
 screen=CGRectMake(0,0,1000,800);
 resetWorld();
 CHECK(reverseInputHandle(packet('s',0,0,NULL,0))==YES);
 CHECK(atomic_load(&reverseWindowsSide)==0);
 resetCapture();
 atomic_store(&reverseEdgeEnabled,false);
 feedMove(-1,400,NO);
 CHECK(!atomic_load(&reverseActive));
 CHECK(sentCount==0);
 atomic_store(&reverseEdgeEnabled,true);
 resetCapture();
 feedMove(-1,400,YES);
 CHECK(atomic_load(&reverseActive));
 EXPECT_FRAME(0,'i',800,500000);
 CHECK(sentCount==1);
 CHECK(freezeCount==1&&cursorFrozen);
 // No warp on entry: the pointer stays at the edge and is only hidden and
 // detached (CGAssociate(false)). Every move sample forwards its HID delta.
 resetCapture();
 feedMove(520,410,YES);
 EXPECT_FRAME(0,'n',20,10);
 CHECK(sentCount==1);
 feedMove(530,415,YES);
 EXPECT_FRAME(1,'n',30,15);
 CHECK(sentCount==2);
 CHECK(freezeCount==0);
 resetCapture();
 CGEventRef stationary=CGEventCreateMouseEvent(NULL,kCGEventMouseMoved,CGPointMake(0,0),0);
 CGEventSetIntegerValueField(stationary,kCGMouseEventDeltaX,-7);
 CGEventSetIntegerValueField(stationary,kCGMouseEventDeltaY,3);
 CHECK(cb(kCGEventMouseMoved,stationary)==NULL);
 EXPECT_FRAME(0,'n',-7,3);
 CGEventSetIntegerValueField(stationary,kCGEventSourceUserData,LB_SYNTHETIC_TAG);
 CHECK(cb(kCGEventMouseMoved,stationary)==stationary);
 CHECK(sentCount==1&&freezeCount==0);CFRelease(stationary);
 // Dragging sends n frames too.
 resetCapture();
 feedMouse(kCGEventLeftMouseDown,500,400,kCGMouseButtonLeft,YES);
 EXPECT_FRAME(0,'o',0,1);
 feedMouse(kCGEventLeftMouseDragged,515,400,kCGMouseButtonLeft,YES);
 EXPECT_FRAME(1,'n',15,0);
 feedMouse(kCGEventLeftMouseUp,515,400,kCGMouseButtonLeft,YES);
 EXPECT_FRAME(2,'o',0,0);
 CHECK(sentCount==3);
 // Right/secondary and middle buttons; duplicate downs are ignored.
 resetCapture();
 feedMouse(kCGEventRightMouseDown,500,400,kCGMouseButtonRight,YES);
 feedMouse(kCGEventRightMouseDown,500,400,kCGMouseButtonRight,YES);
 feedMouse(kCGEventRightMouseUp,500,400,kCGMouseButtonRight,YES);
 EXPECT_FRAME(0,'o',1,1);EXPECT_FRAME(1,'o',1,0);
 CHECK(sentCount==2);
 resetCapture();
 feedMouse(kCGEventOtherMouseDown,500,400,kCGMouseButtonCenter,YES);
 feedMouse(kCGEventOtherMouseUp,500,400,kCGMouseButtonCenter,YES);
 EXPECT_FRAME(0,'o',2,1);EXPECT_FRAME(1,'o',2,0);
 CHECK(sentCount==2);
 // Wheel: positive is up; horizontal positive is right.
 resetCapture();
 CGEventRef e=CGEventCreateScrollWheelEvent(NULL,kCGScrollEventUnitLine,1,3);
 CHECK(e!=NULL);CHECK(cb(kCGEventScrollWheel,e)==NULL);CFRelease(e);
 EXPECT_FRAME(0,'v',3,0);
 e=CGEventCreateScrollWheelEvent(NULL,kCGScrollEventUnitLine,2,-2,1);
 CHECK(e!=NULL);CHECK(cb(kCGEventScrollWheel,e)==NULL);CFRelease(e);
 EXPECT_FRAME(1,'v',-2,1);
 CHECK(sentCount==2);
 // Continuous scrolling: point delta / 10 with fractional carry.  Synthetic
 // CGEvent fields may be read-only; check the conversion only when settable.
 e=CGEventCreateScrollWheelEvent(NULL,kCGScrollEventUnitPixel,1,15);
 CGEventSetIntegerValueField(e,kCGScrollWheelEventIsContinuous,1);
 CGEventSetIntegerValueField(e,kCGScrollWheelEventPointDeltaAxis1,15);
 BOOL settable=CGEventGetIntegerValueField(e,kCGScrollWheelEventIsContinuous)==1&&
               CGEventGetIntegerValueField(e,kCGScrollWheelEventPointDeltaAxis1)==15;
 if(settable){
  resetCapture();
  CHECK(cb(kCGEventScrollWheel,e)==NULL);
  EXPECT_FRAME(0,'v',1,0);
  CHECK(cb(kCGEventScrollWheel,e)==NULL);
  EXPECT_FRAME(1,'v',2,0);
  CHECK(sentCount==2);
 } else puts("SKIP continuous-scroll synthetic fields (read-only on this SDK)");
 CFRelease(e);
 // z exits, restores the pre-entry point and is not echoed; idle events pass.
 resetCapture();
 CHECK(reverseInputHandle(packet('z',0,0,NULL,0))==YES);
 CHECK(!atomic_load(&reverseActive));
 CHECK(sentCount==0);
 CHECK(thawCount==1&&!cursorFrozen); // exit re-associates and shows the cursor where it stayed
 resetCapture();
 feedMove(500,400,NO);
 CHECK(sentCount==0);
}

static void testKeysAndModifiers(void){
 puts("D. keyboard j-frames, modifier bits, Caps Lock, repeats, unmapped keys and F9");
 screen=CGRectMake(0,0,1000,800);
 resetWorld();
 CHECK(reverseInputHandle(packet('s',0,0,NULL,0))==YES);
 feedMove(-1,400,YES);
 CHECK(atomic_load(&reverseActive));
 reverseModsSent=0; // isolate from whatever modifiers the test shell really holds
 // Plain key down/up.
 resetCapture();
 feedKey(kCGEventKeyDown,8,0,NO,YES);
 EXPECT_FRAME(0,'j',0x43,1);
 feedKey(kCGEventKeyUp,8,0,NO,YES);
 EXPECT_FRAME(1,'j',0x43,0);
 CHECK(sentCount==2);
 // Auto-repeat downs are forwarded as key downs.
 resetCapture();
 feedKey(kCGEventKeyDown,8,0,YES,YES);
 feedKey(kCGEventKeyDown,8,0,YES,YES);
 feedKey(kCGEventKeyUp,8,0,NO,YES);
 EXPECT_FRAME(0,'j',0x43,1);EXPECT_FRAME(1,'j',0x43,1);EXPECT_FRAME(2,'j',0x43,0);
 CHECK(sentCount==3);
 // Key-up for a key never seen down is swallowed but not sent.
 resetCapture();
 feedKey(kCGEventKeyUp,2,0,NO,YES);
 CHECK(sentCount==0);
 // Shift: flagsChanged -> x=0 with bit3; keys carry the modifier bits.
 resetCapture();
 feedKey(kCGEventFlagsChanged,56,kCGEventFlagMaskShift,NO,YES);
 EXPECT_FRAME(0,'j',0,8);
 feedKey(kCGEventKeyDown,8,kCGEventFlagMaskShift,NO,YES);
 EXPECT_FRAME(1,'j',0x43,9);
 feedKey(kCGEventKeyUp,8,kCGEventFlagMaskShift,NO,YES);
 EXPECT_FRAME(2,'j',0x43,8);
 feedKey(kCGEventFlagsChanged,56,0,NO,YES);
 EXPECT_FRAME(3,'j',0,0);
 CHECK(sentCount==4);
 // Command and Control both count as Ctrl; Option as Alt.
 resetCapture();
 feedKey(kCGEventFlagsChanged,55,kCGEventFlagMaskCommand,NO,YES);
 EXPECT_FRAME(0,'j',0,2);
 feedKey(kCGEventKeyDown,9,kCGEventFlagMaskCommand,NO,YES);
 EXPECT_FRAME(1,'j',0x56,3);
 feedKey(kCGEventKeyUp,9,kCGEventFlagMaskCommand,NO,YES);
 EXPECT_FRAME(2,'j',0x56,2);
 // Pressing Control while Command is held keeps the aggregate Ctrl bit set;
 // releasing either one while the other stays down sends no redundant frame.
 resetCapture();
 feedKey(kCGEventFlagsChanged,59,kCGEventFlagMaskControl|kCGEventFlagMaskCommand,NO,YES);
 feedKey(kCGEventFlagsChanged,55,kCGEventFlagMaskControl,NO,YES);
 CHECK(sentCount==0);
 feedKey(kCGEventFlagsChanged,59,0,NO,YES);
 EXPECT_FRAME(0,'j',0,0);
 feedKey(kCGEventFlagsChanged,58,kCGEventFlagMaskAlternate,NO,YES);
 EXPECT_FRAME(1,'j',0,4);
 feedKey(kCGEventFlagsChanged,58,0,NO,YES);
 EXPECT_FRAME(2,'j',0,0);
 CHECK(sentCount==3);
 // Caps Lock: VK_CAPITAL down+up on each toggle; no modifier-bits frame.
 BOOL capsOn=(CGEventSourceFlagsState(kCGEventSourceStateCombinedSessionState)&kCGEventFlagMaskAlphaShift)!=0;
 CHECK(reverseCapsDown==capsOn);
 resetCapture();
 feedKey(kCGEventFlagsChanged,57,capsOn?0:kCGEventFlagMaskAlphaShift,NO,YES);
 EXPECT_FRAME(0,'j',0x14,1);EXPECT_FRAME(1,'j',0x14,0);
 CHECK(sentCount==2);
 // Control as Windows key: a Control press sends VK_LWIN (0x5B) and does not
 // set the Ctrl bit; Command keeps providing Ctrl.
 resetCapture();
 BOOL savedModsSent=reverseModsSent;
 reverseModsSent=0;
 atomic_store(&reverseCtrlToWin,true);
 feedKey(kCGEventFlagsChanged,59,kCGEventFlagMaskControl,NO,YES);
 EXPECT_FRAME(0,'j',0x5B,1);
 feedKey(kCGEventKeyDown,8,kCGEventFlagMaskControl,NO,YES);
 EXPECT_FRAME(1,'j',0x43,1);
 feedKey(kCGEventKeyUp,8,kCGEventFlagMaskControl,NO,YES);
 EXPECT_FRAME(2,'j',0x43,0);
 feedKey(kCGEventFlagsChanged,59,0,NO,YES);
 EXPECT_FRAME(3,'j',0x5B,0);
 CHECK(sentCount==4);
 // Right Control maps to VK_RWIN (0x5C); releasing clears the tracked Win key.
 resetCapture();
 feedKey(kCGEventFlagsChanged,62,kCGEventFlagMaskControl,NO,YES);
 EXPECT_FRAME(0,'j',0x5C,1);
 feedKey(kCGEventFlagsChanged,62,0,NO,YES);
 EXPECT_FRAME(1,'j',0x5C,0);
 CHECK(sentCount==2);
 atomic_store(&reverseCtrlToWin,false);
 reverseModsSent=savedModsSent;
 reverseCtrlWinDown=NO;
 // Unmapped keys are swallowed silently.
 resetCapture();
 feedKey(kCGEventKeyDown,63,0,NO,YES);
 feedKey(kCGEventKeyUp,63,0,NO,YES);
 CHECK(sentCount==0);
 CHECK(reverseStats.unmappedKeys>0);
 // F9 auto-repeat while active must not toggle; a fresh F9 down exits with z.
 resetCapture();
 feedKey(kCGEventKeyDown,101,0,YES,YES);
 CHECK(atomic_load(&reverseActive));
 CHECK(sentCount==0);
 feedKey(kCGEventKeyDown,101,0,NO,YES);
 CHECK(!atomic_load(&reverseActive));
 EXPECT_FRAME(0,'z',0,0);
 CHECK(sentCount==1);
 CHECK(thawCount>=1&&!cursorFrozen);
 CHECK(reverseF9Down);
 // The F9 key-up after exiting is swallowed, then a repeat is ignored too.
 resetCapture();
 feedKey(kCGEventKeyUp,101,0,NO,YES);
 CHECK(!reverseF9Down);
 feedKey(kCGEventKeyDown,101,0,YES,NO); // stray repeat without a held F9 passes through
 CHECK(!atomic_load(&reverseActive));
 CHECK(sentCount==0);
 feedKey(kCGEventKeyUp,101,0,NO,NO);
 // F9 while idle enters (with centre ratio when no s was received yet).
 resetWorld();
 resetCapture();
 feedKey(kCGEventKeyDown,101,0,NO,YES);
 CHECK(atomic_load(&reverseActive));
 EXPECT_FRAME(0,'i',800,500000);
 CHECK(sentCount==1);
 feedKey(kCGEventKeyUp,101,0,NO,YES);
 CHECK(sentCount==1);
 resetCapture();
 feedKey(kCGEventKeyDown,101,0,NO,YES);
 CHECK(!atomic_load(&reverseActive));
 EXPECT_FRAME(0,'z',0,0);
 feedKey(kCGEventKeyUp,101,0,NO,YES);
 // Enter via F9 with a known side: ratio follows the shared edge.
 resetWorld();
 CHECK(reverseInputHandle(packet('s',2,0,NULL,0))==YES);
 CGEventRef cur=CGEventCreate(NULL);
 CGPoint real=cur?CGEventGetLocation(cur):CGPointMake(0,0);
 if(cur)CFRelease(cur);
 double clampedX=fmax(0,fmin(999,real.x));
 resetCapture();
 feedKey(kCGEventKeyDown,101,0,NO,YES);
 CHECK(atomic_load(&reverseActive));
 EXPECT_FRAME(0,'i',800,(int)llround(clampedX/1000.0*1000000.0));
 feedKey(kCGEventKeyUp,101,0,NO,YES);
 CHECK(reverseInputHandle(packet('z',0,0,NULL,0))==YES);
}

static void testGatingMutexAndKeepalive(void){
 puts("E. authorization/failed/control gating, I preemption, keepalive, disabled tap");
 screen=CGRectMake(0,0,1000,800);
 resetWorld();
 CHECK(reverseInputHandle(packet('s',0,0,NULL,0))==YES);
 // Windows owns the Mac: ordinary events pass through, local F9 requests release.
 atomic_store(&control,true);
 resetCapture();
 feedMove(-1,400,NO);
 CHECK(!atomic_load(&reverseActive));
 CHECK(sentCount==0);
 feedKey(kCGEventKeyDown,101,0,NO,YES);CHECK(localReturns==1);
 CHECK(!atomic_load(&reverseActive));
 CHECK(sentCount==0);
 feedKey(kCGEventKeyUp,101,0,NO,YES);
 // s frames are still remembered while Windows controls the Mac.
 CHECK(reverseInputHandle(packet('s',2,0,NULL,0))==YES);
 CHECK(atomic_load(&reverseWindowsSide)==2);
 atomic_store(&control,NO);
 // Enter, then emulate main.m's I handling: control=YES, then exit sending z.
 CHECK(reverseInputHandle(packet('s',0,0,NULL,0))==YES);
 feedMove(-1,400,YES);
 CHECK(atomic_load(&reverseActive));
 resetCapture();
 atomic_store(&control,true);
 reverseInputExit(YES);
 CHECK(!atomic_load(&reverseActive));
 EXPECT_FRAME(0,'z',0,0);
 CHECK(sentCount==1);
 CHECK(thawCount==1&&!cursorFrozen);
 atomic_store(&control,NO);
 // Every eligibility flag gates the callback and the event passes through.
 resetWorld();
 CHECK(reverseInputHandle(packet('s',0,0,NULL,0))==YES);
 feedMove(-1,400,YES);
 CHECK(atomic_load(&reverseActive));
 resetCapture();
 atomic_store(&authorized,false);feedMove(520,400,NO);CHECK(sentCount==0);
 atomic_store(&authorized,true);
 atomic_store(&failed,true);feedMove(520,400,NO);CHECK(sentCount==0);
 atomic_store(&failed,false);
 atomic_store(&ready,false);feedMove(520,400,NO);CHECK(sentCount==0);
 atomic_store(&ready,true);
 atomic_store(&connected,false);feedMove(520,400,NO);CHECK(sentCount==0);
 atomic_store(&connected,true);
 feedMove(520,400,YES); // first move that reaches the active branch forwards its delta
 EXPECT_FRAME(0,'n',20,0);
 CHECK(sentCount==1);
 // Keepalive n(0,0) after a quiet second; not repeated while still fresh;
 // never sent after z.
 resetCapture();
 double savedLast=reverseLastSend;
 reverseLastSend-=5.0;
 reverseInputKeepaliveTick();
 EXPECT_FRAME(0,'n',0,0);
 CHECK(sentCount==1);
 resetCapture();
 reverseInputKeepaliveTick();
 CHECK(sentCount==0);
 CHECK(reverseInputHandle(packet('z',0,0,NULL,0))==YES);
 CHECK(!atomic_load(&reverseActive));
 resetCapture();
 reverseLastSend-=5.0;
 reverseInputKeepaliveTick();
 CHECK(sentCount==0);
 reverseLastSend=savedLast;
 // Tap-disabled notifications are acknowledged (tap is NULL in tests, so just
 // verify the event passes through and the counter moves).
 unsigned long before=reverseStats.tapDisabled;
 CGEventRef e=CGEventCreate(NULL);
 if(e){CHECK(cb(kCGEventTapDisabledByTimeout,e)==e);CFRelease(e);}
 CHECK(reverseStats.tapDisabled==before+1);
 // Failed reverseInputFail resets the remembered side and never sends z.
 resetWorld();
 CHECK(reverseInputHandle(packet('s',1,0,NULL,0))==YES);
 feedMove(1002,600,YES);
 CHECK(atomic_load(&reverseActive));
 resetCapture();
 atomic_store(&failed,true);
 reverseInputFail();
 CHECK(!atomic_load(&reverseActive));
 CHECK(sentCount==0);
 CHECK(atomic_load(&reverseWindowsSide)==-1);
 atomic_store(&failed,false);
}

int main(void){@autoreleasepool{
 setbuf(stdout,NULL);
 ReverseFIFO queue={0};
 double started=NSProcessInfo.processInfo.systemUptime;
 for(int i=0;i<100000;i++)if(!reversePush(&queue,(ReverseItem){'n',1,-1}))abort();
 CHECK(queue.count==1);
 CHECK(reversePush(&queue,(ReverseItem){'o',0,1}));
 CHECK(reversePush(&queue,(ReverseItem){'n',2,3}));
 ReverseItem first=reversePop(&queue);
 CHECK(first.x==100000&&first.y==-100000&&queue.count==2);
 CHECK(reversePop(&queue).op=='o');
 CHECK(reversePop(&queue).x==2);
 printf("Motion queue synthetic burst: 100000 moves, %.3f ms\n",1000*(NSProcessInfo.processInfo.systemUptime-started));
 for(int i=0;i<reverseCapacity;i++)if(!reversePush(&queue,(ReverseItem){'j',65,1}))abort();
 CHECK(!reversePush(&queue,(ReverseItem){'o',0,1}));
 testMapping();
 testGeometry();
 testEdgeEntryAndMotion();
 testKeysAndModifiers();
 testGatingMutexAndKeepalive();
 resetWorld();screen=CGRectMake(0,0,1000,800);
 reverseInputHandle(packet('s',0,1,NULL,0));feedMove(-1,400,YES);
 CHECK(reverseAckDeadline>0);reverseAckDeadline=0.001;
 reverseInputKeepaliveTick();CHECK(!reverseActive);EXPECT_FRAME(1,'z',0,0);
 resetCapture();feedMove(-1,400,NO);CHECK(!reverseActive);
 reverseEdgeAfter=0;feedMove(-1,400,YES);reverseInputHandle(packet('a',0,0,NULL,0));
 CHECK(reverseActive&&reverseAckDeadline==0);
 cb(kCGEventTapDisabledByTimeout,NULL);CHECK(!reverseActive);EXPECT_FRAME(1,'z',0,0);
 resetWorld();localReturns=0;atomic_store(&control,true);
 feedKey(kCGEventKeyDown,101,0,NO,YES);CHECK(localReturns==1);
 atomic_store(&control,false);feedKey(kCGEventKeyUp,101,0,NO,YES);
 // Informational environment probe: this CLI test process is intentionally not
 // granted Accessibility, so an active HID tap is normally unavailable here.
 // No source is installed on a run loop and a created tap is immediately disabled.
 BOOL ax=AXIsProcessTrusted();
 BOOL listen=CGPreflightListenEventAccess();
 CFMachPortRef probe=CGEventTapCreate(kCGHIDEventTap,kCGHeadInsertEventTap,kCGEventTapOptionDefault,
                                      CGEventMaskBit(kCGEventKeyDown),reverseInputCallback,NULL);
 printf("ENV AXIsProcessTrusted=%d CGPreflightListenEventAccess=%d CGEventTapCreate=%s\n",ax?1:0,listen?1:0,probe?"ok":"null");
 if(probe){CGEventTapEnable(probe,false);CFMachPortInvalidate(probe);CFRelease(probe);}
 printf("%s reverse input: %d checks, %d failures\n",failures?"FAIL":"PASS",checks,failures);
 return failures?1:0;
}}
REVERSE_TEST_EOF
  xcrun clang -DREVERSEINPUT_TEST -fobjc-arc -fblocks -I. -framework Cocoa -framework ApplicationServices "$work/reversetest.m" -o "$work/reversetest"
  "$work/reversetest"
  xcrun clang -DINTEGRATION -fobjc-arc -fblocks -framework Cocoa -framework ApplicationServices -I"$prefix/include/libusb-1.0" main.m "$prefix/lib/libusb-1.0.a" -framework IOKit -framework Security -o "$work/Integration"
fi
