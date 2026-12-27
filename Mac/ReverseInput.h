// ReverseInput.h — Mac→Windows reverse keyboard/mouse capture (protocol v1).
//
// Included from main.m after Packet/packet()/writeUSB(), screen, note() and the
// session flags (authorized/connected/ready/failed/control) exist.  It owns a
// CGHIDEventTap that only consumes events while a reverse session is active
// (Mac controlling Windows); in every other state all events are returned
// unchanged.  Reverse frames go through writeUSB(): the lowercase ops are not
// in DATAOPS, so they are routed to OUT endpoint 8 (the input channel), and
// the receiver admits them on IN endpoint 137.
//
// Threading:
//   * The tap source is installed on the main run loop.  Its callback takes
//     reverseInputLock(), updates state, sends frames and swallows the event
//     (returns NULL) only while a reverse session is active.
//   * The USB receive thread calls reverseInputHandle() for Windows' `s`/`z`
//     frames (and main.m calls reverseInputExit() on an `I` preemption); those
//     take the same recursive @synchronized lock.  Lock order:
//     eventLock -> reverseInputLock -> writeUSB's inputLock.  The tap callback
//     never takes eventLock, and note() only dispatches asynchronously.
//   * A main-queue dispatch timer sends a zero-movement `n` frame at most once
//     a second while a reverse session is active, so Windows' 5s idle timeout
//     does not fire while the user rests the mouse/keyboard.
#ifndef LINKBRIDGE_REVERSE_INPUT_H
#define LINKBRIDGE_REVERSE_INPUT_H

#include <ApplicationServices/ApplicationServices.h>
#include <stdatomic.h>
#include <stdint.h>
#include <math.h>
#include <string.h>

#define LB_REVERSE_INPUT_OPS "inovjzsa"
#define LB_REVERSE_F9_KEYCODE 101          // kVK_F9
#define LB_REVERSE_KEEPALIVE_SECONDS 1.0
#define LB_REVERSE_SCROLL_PIXELS_PER_LINE 10.0
#define LB_REVERSE_MAX_WHEEL_LINES 1000

typedef struct {
    unsigned long entries, exits, moves, buttons, wheels, keys, unmappedKeys;
    unsigned long sideFrames, enterFrames, exitFrames, keepalives, badFrames;
    unsigned long tapDisabled, tapCreateFailures, warpFailures, ackTimeouts, overflows;
    atomic_uint wheelLoopback;                 // tagged scroll wheel events seen again by our tap
} LBReverseStats;
static LBReverseStats reverseStats;

static CFMachPortRef reverseTap;
static CFRunLoopSourceRef reverseTapSource;
static dispatch_source_t reverseKeepaliveTimer;
static atomic_int reverseWindowsSide = -1;   // Windows' `s`: 0=Mac right,1=left,2=above,3=below
static atomic_bool reverseActive = false;
static atomic_bool reverseCtrlToWin = false; // Control key sends VK_LWIN instead of Ctrl
static atomic_bool reverseEdgeEnabled = true; // moving onto the shared edge enters reverse control
static CGPoint reverseSavedPos;
static atomic_bool reverseAckSupported;
static double reverseAckDeadline,reverseEdgeAfter;
static void reverseExitLocked(BOOL sendZ);
#ifndef LB_SYNTHETIC_TAG
#define LB_SYNTHETIC_TAG 0x4c423531
#endif
static double reverseAccumX, reverseAccumY;
static double reverseWheelAccumV, reverseWheelAccumH;
static BOOL reverseButtonsDown[3];
static BOOL reverseKeysDown[256];
static BOOL reverseF9Down;
static BOOL reverseCapsDown;
static BOOL reverseCtrlWinDown;
static int reverseModsSent;                  // last bits1..3 sent to Windows
static double reverseLastSend;               // CFAbsoluteTime of the last i/n/o/v/j frame
static double reverseLastTapEvent;           // systemUptime of the last real HID event

static void reverseInputStopTap(void);

static NSObject *reverseInputLock(void) {
    static NSObject *lock;
    static dispatch_once_t once;
    dispatch_once(&once, ^{ lock = [NSObject new]; });
    return lock;
}

// Windows accepts these lowercase ops on the input channel (IN 0x89 / 137).
static BOOL reverseIsInputOp(char op) {
    return op != 0 && strchr(LB_REVERSE_INPUT_OPS, op) != NULL;
}

// ---------------------------------------------------------------------------
// Pure helpers (also covered by the offline test harness in build.sh)
// ---------------------------------------------------------------------------

// macOS virtual keycode (HIToolbox Events.h) -> Windows virtual-key code.
// 0 means "no Windows equivalent"; such keys are swallowed but not sent.
// Modifier keys are normally conveyed through the `j` modifier bits; the
// entries below are only used if a modifier key ever arrives as keyDown/Up.
static const uint16_t reverseMacToVK[128] = {
    [0]=0x41,[1]=0x53,[2]=0x44,[3]=0x46,[4]=0x48,[5]=0x47,[6]=0x5A,[7]=0x58,[8]=0x43,[9]=0x56,
    [10]=0xE2,[11]=0x42,[12]=0x51,[13]=0x57,[14]=0x45,[15]=0x52,[16]=0x59,[17]=0x54,
    [18]=0x31,[19]=0x32,[20]=0x33,[21]=0x34,[22]=0x36,[23]=0x35,[24]=0xBB,[25]=0x39,
    [26]=0x37,[27]=0xBD,[28]=0x38,[29]=0x30,[30]=0xDD,[31]=0x4F,[32]=0x55,[33]=0xDB,
    [34]=0x49,[35]=0x50,[36]=0x0D,[37]=0x4C,[38]=0x4A,[39]=0xDE,[40]=0x4B,[41]=0xBA,
    [42]=0xDC,[43]=0xBC,[44]=0xBF,[45]=0x4E,[46]=0x4D,[47]=0xBE,[48]=0x09,[49]=0x20,
    [50]=0xC0,[51]=0x08,[53]=0x1B,
    [54]=0xA3,[55]=0xA2,[56]=0xA0,[57]=0x14,[58]=0xA4,[59]=0xA2,[60]=0xA1,[61]=0xA5,[62]=0xA3,
    [64]=0x80,                                  // F17
    [65]=0x6E,[67]=0x6A,[69]=0x6B,[71]=0x0C,[72]=0xAF,[73]=0xAE,[74]=0xAD,
    [75]=0x6F,[76]=0x0D,[78]=0x6D,[79]=0x81,[80]=0x82,[81]=0xBB,
    [82]=0x60,[83]=0x61,[84]=0x62,[85]=0x63,[86]=0x64,[87]=0x65,[88]=0x66,
    [89]=0x67,[90]=0x83,[91]=0x68,[92]=0x69,
    [93]=0xDC,[94]=0xE2,[95]=0x6C,             // JIS Yen / Underscore / KeypadComma
    [96]=0x74,[97]=0x75,[98]=0x76,[99]=0x72,[100]=0x77,[101]=0x78,[103]=0x7A,
    [105]=0x7C,[106]=0x7F,[107]=0x7D,[109]=0x79,[110]=0x5D,[111]=0x7B,[113]=0x7E,
    [114]=0x2D,[115]=0x24,[116]=0x21,[117]=0x2E,[118]=0x73,[119]=0x23,[120]=0x71,
    [121]=0x22,[122]=0x70,[123]=0x25,[124]=0x27,[125]=0x28,[126]=0x26,
};

static int reverseVKForMacKeycode(int kc) {
    return (kc >= 0 && kc < 128) ? (int)reverseMacToVK[kc] : 0;
}

// `j` modifier bits: bit1 Ctrl (Command, plus Control unless it is mapped to
// the Windows key), bit2 Alt (Option), bit3 Shift.  bit0 (key down) is added
// by the caller.
static int reverseModifierBitsForFlags(CGEventFlags flags) {
    int bits = 0;
    CGEventFlags ctrlFlags = kCGEventFlagMaskCommand;
    if (!atomic_load(&reverseCtrlToWin)) ctrlFlags |= kCGEventFlagMaskControl;
    if (flags & ctrlFlags) bits |= 2;
    if (flags & kCGEventFlagMaskAlternate) bits |= 4;
    if (flags & kCGEventFlagMaskShift) bits |= 8;
    return bits;
}

// `s` -> the Mac edge the cursor must leave through:
//   0 (Mac right of Windows) -> left edge, 1 -> right edge,
//   2 (Mac above Windows)    -> bottom edge, 3 -> top edge.
// Coordinates are CG global (origin top-left, y down).  At a screen edge the
// cursor is clamped, so reaching the edge also counts as "leaving" only when
// the event's delta points outward (or the point is already beyond the main
// display, e.g. another display is attached).
static BOOL reverseShouldEnter(CGRect r, int windowsSide, CGPoint p, double dx, double dy) {
    if (windowsSide < 0 || windowsSide > 3) return NO;
    if (r.size.width <= 1 || r.size.height <= 1) return NO;
    double minX = CGRectGetMinX(r), maxX = CGRectGetMaxX(r) - 1.0;
    double minY = CGRectGetMinY(r), maxY = CGRectGetMaxY(r) - 1.0;
    switch (windowsSide) {
        case 0: return p.x <= minX && (p.x < minX || dx < 0);
        case 1: return p.x >= maxX && (p.x > maxX || dx > 0);
        case 2: return p.y >= maxY && (p.y > maxY || dy > 0);
        case 3: return p.y <= minY && (p.y < minY || dy < 0);
    }
    return NO;
}

// Entry ratio along the shared edge, matching the existing Windows→Mac `R`
// frame (side<2 ? y/height : x/width).  Unknown sides use the middle (0.5),
// which lands mid-edge for either orientation (local F9 before the first `s`).
static int reverseEntryRatio(CGRect r, int windowsSide, CGPoint p) {
    double ratio = 0.5;
    if (r.size.width <= 1 || r.size.height <= 1) return 500000;
    if (windowsSide == 0 || windowsSide == 1) {
        ratio = (p.y - CGRectGetMinY(r)) / r.size.height;
    } else if (windowsSide == 2 || windowsSide == 3) {
        ratio = (p.x - CGRectGetMinX(r)) / r.size.width;
    }
    if (ratio < 0) ratio = 0;
    if (ratio > 1) ratio = 1;
    return (int)llround(ratio * 1000000.0);
}

static int reverseTakeWheelLines(double *acc) {
    if (*acc > LB_REVERSE_MAX_WHEEL_LINES) *acc = LB_REVERSE_MAX_WHEEL_LINES;
    if (*acc < -LB_REVERSE_MAX_WHEEL_LINES) *acc = -LB_REVERSE_MAX_WHEEL_LINES;
    int v = (int)*acc;
    *acc -= v;
    return v;
}

// ---------------------------------------------------------------------------
// Local cursor freeze while Mac controls Windows (Oink cursor.rs approach).
//
// The event tap hides the pointer from apps by swallowing events; it cannot
// stop the pointer itself from moving.  The old centre warp also fed the whole
// edge->centre displacement into the next event's delta and, executed inside
// the tap callback, made a synchronous WindowServer IPC from a callback the
// server is waiting on.  Instead:
//   * allow hiding the cursor from a background app (private SetsCursorInBackground),
//   * CGDisplayHideCursor + flush one display update so a quiet desktop commits it,
//   * CGAssociateMouseAndMouseCursorPosition(false) detaches the hardware so
//     the pointer stays where it entered (no warp at all during the session),
//   * on exit re-associate, show and flush.  No warp is needed because the
//     pointer never left the shared edge.
// All WindowServer calls run on the main queue AFTER the tap callback returns.
// ---------------------------------------------------------------------------
static atomic_bool reverseCursorFrozen; // hide+associate applied on the main queue
static atomic_bool reverseCursorHidden; // CGDisplayHideCursor succeeded and owes one Show

#ifdef REVERSEINPUT_TEST
static BOOL reverseTestCursorFreeze(BOOL frozen); // provided by the test harness
#endif

#ifndef REVERSEINPUT_TEST
#include <dlfcn.h>
static void reverseAllowBackgroundCursorHiding(void) {
    static dispatch_once_t once;
    static BOOL ok;
    dispatch_once(&once, ^{
        typedef int (*ConnFn)(void);
        typedef int (*SetPropFn)(int, int, CFStringRef, CFTypeRef);
        ConnFn conn = (ConnFn)dlsym(RTLD_DEFAULT, "_CGSDefaultConnection");
        SetPropFn set = (SetPropFn)dlsym(RTLD_DEFAULT, "CGSSetConnectionProperty");
        if (conn && set) {
            int cid = conn();
            ok = set(cid, cid, CFSTR("SetsCursorInBackground"), kCFBooleanTrue) == 0;
        }
    });
    (void)ok;
}
// A background cursor hide can record the hidden flag without producing the
// display damage that makes WindowServer present it; submit one empty update
// region at the pointer so a quiet desktop actually commits the hidden state.
static void reverseCursorFlushDisplay(void) {
    typedef int (*ConnFn)(void);
    typedef int (*NewRegionFn)(const CGRect *, CFTypeRef *);
    typedef void *(*TransCreateFn)(int);
    typedef void (*TransUpdateFn)(void *, CFTypeRef);
    typedef void (*TransCommitFn)(void *, uint32_t);
    static dispatch_once_t once;
    static ConnFn conn; static NewRegionFn newRegion; static TransCreateFn create;
    static TransUpdateFn update; static TransCommitFn commit; static BOOL ok;
    dispatch_once(&once, ^{
        conn = (ConnFn)dlsym(RTLD_DEFAULT, "SLSMainConnectionID");
        newRegion = (NewRegionFn)dlsym(RTLD_DEFAULT, "CGSNewRegionWithRect");
        create = (TransCreateFn)dlsym(RTLD_DEFAULT, "SLSTransactionCreate");
        update = (TransUpdateFn)dlsym(RTLD_DEFAULT, "SLSTransactionUpdateRegion");
        commit = (TransCommitFn)dlsym(RTLD_DEFAULT, "SLSTransactionCommit");
        ok = conn && newRegion && create && update && commit;
    });
    if (!ok) return;
    CGEventRef ev = CGEventCreate(NULL);
    CGPoint loc = ev ? CGEventGetLocation(ev) : CGPointZero;
    if (ev) CFRelease(ev);
    CGRect rect = CGRectMake(floor(loc.x), floor(loc.y), 1.0, 1.0);
    CFTypeRef region = NULL;
    if (newRegion(&rect, &region) != 0 || !region) return;
    void *tx = create(conn());
    if (tx) { update(tx, region); commit(tx, 1); }
    CFRelease(region);
}
static void reverseApplyCursorFreeze(BOOL frozen) {
    if (frozen) {
        if (atomic_exchange(&reverseCursorFrozen, true)) return;
        reverseAllowBackgroundCursorHiding();
        // Only record a hide that the server accepted; Show must balance Hide.
        if (CGDisplayHideCursor(CGMainDisplayID()) == kCGErrorSuccess) atomic_store(&reverseCursorHidden, true);
        CGAssociateMouseAndMouseCursorPosition(false);
        reverseCursorFlushDisplay();
    } else {
        if (!atomic_exchange(&reverseCursorFrozen, false)) return;
        CGAssociateMouseAndMouseCursorPosition(true);
        if (atomic_exchange(&reverseCursorHidden, false)) CGDisplayShowCursor(CGMainDisplayID());
        CGAssociateMouseAndMouseCursorPosition(true); // flush the shown state at the same point
        CGSetLocalEventsSuppressionInterval(0.0001);
    }
}
// CGCursorIsVisible is a deprecated but still exported Quartz API.  Reading it
// lets us distinguish "we think we hid the cursor" from "the cursor is really
// invisible": a second KVM (Oink, etc.), a WindowServer focus change, or a
// dropped hide/show call can leave an invisible pointer while our own flag is
// clear.  Must run on the main queue; both calls are WindowServer IPC.
static int reverseCursorActuallyVisible(void) {
    static int (*vis)(void);
    static dispatch_once_t once;
    dispatch_once(&once, ^{ vis = (int(*)(void))dlsym(RTLD_DEFAULT, "CGCursorIsVisible"); });
    return vis ? vis() : -1;
}
static void reverseCursorEnsureVisibleNow(const char *why, int owedShow) {
    if (atomic_load(&reverseActive)) return;
    reverseAllowBackgroundCursorHiding();
    int before = reverseCursorActuallyVisible();
    int added = 0;
    if (owedShow) { CGDisplayShowCursor(CGMainDisplayID()); added++; }
    // Deprecated getter can be -1 if unavailable; in that case keep the old
    // balanced hide/show behaviour above and do not blindly over-Show.
    if (before == 0) {
        while (added < 64 && reverseCursorActuallyVisible() == 0) {
            CGDisplayShowCursor(CGMainDisplayID());
            added++;
        }
    }
    fprintf(stderr, "LB_CURSOR_VIS why=%s owed=%d before=%d added=%d after=%d\n",
            why, owedShow ? 1 : 0, before, added, reverseCursorActuallyVisible());
    fflush(stderr);
}
#endif

// Startup recovery and termination safety.
// Freezing the cursor is process-balanced, but if the process is killed with
// SIGTERM/SIGKILL or crashes while Mac controls Windows, the WindowServer can
// keep the pointer hidden and/or detached from the mouse for the whole login
// session.  A fresh Windows->Mac forward session then moved that invisible
// cursor, while the keyboard still worked, and the user saw "Windows says it
// controls the Mac but the mouse does not go over" until a Mac->Windows reverse
// session happened to thaw the pointer.  Recover unconditionally on launch and
// on terminating signals.
static void reverseCursorRecoverNow(void) {
#ifndef REVERSEINPUT_TEST
    reverseAllowBackgroundCursorHiding();
    // Mouse-to-cursor association is the state that leaks if the process is
    // killed while frozen: hardware movement and synthetic absolute moves stay
    // detached, so a fresh Windows->Mac session cannot move the pointer until
    // some later reverse thaw re-associates it.  Hide counts are per-connection
    // and disappear with the process, so only re-association (idempotent) is
    // needed here; never over-Show and risk unbalancing the hide counter.
    CGAssociateMouseAndMouseCursorPosition(true);
    CGAssociateMouseAndMouseCursorPosition(true); // flush at the current location
    CGSetLocalEventsSuppressionInterval(0.0001);
    atomic_store(&reverseCursorHidden, false);
    atomic_store(&reverseCursorFrozen, false);
    reverseCursorEnsureVisibleNow("startup", 0);
    fprintf(stderr, "LB_CURSOR_RECOVER\n");
    fflush(stderr);
#endif
}
// Re-associate outside reverse control without changing reverseActive.  This
// covers a pointer left detached by the WindowServer after sleep/idle while
// the process is still alive.  Unlike startup recovery we may have an
// outstanding CGDisplayHideCursor from our own reverse session, so balance it
// before forcing the association.  Never call while reverseActive is true.
static void reverseCursorEnsureAssociated(void) {
#ifndef REVERSEINPUT_TEST
    if (atomic_load(&reverseActive)) return;
    BOOL showed=atomic_exchange(&reverseCursorHidden,false);
    CGAssociateMouseAndMouseCursorPosition(true);
    CGAssociateMouseAndMouseCursorPosition(true);
    CGSetLocalEventsSuppressionInterval(0.0001);
    atomic_store(&reverseCursorFrozen,false);
    // Visibility check and ShowCursor are WindowServer IPC; never call them
    // from the event tap callback or a USB thread. Association itself is safe
    // here (the forward entry already calls it from the USB receive thread).
    dispatch_async(dispatch_get_main_queue(), ^{
        reverseCursorEnsureVisibleNow("ensure", showed ? 1 : 0);
    });
    fprintf(stderr,"LB_CURSOR_ENSURE show=%d\n",showed?1:0);
    fflush(stderr);
#else
    reverseTestCursorFreeze(NO);
#endif
}
static void reverseCursorRestoreSignal(void) {
#ifndef REVERSEINPUT_TEST
    // Async-signal-friendly path: no dispatch_once / ObjC / allocation.
    CGAssociateMouseAndMouseCursorPosition(true);
#endif
}

// Queue the WindowServer work after the current tap callback returns.
static void reverseCursorSetFrozen(BOOL frozen) {
#ifdef REVERSEINPUT_TEST
    reverseTestCursorFreeze(frozen);
#else
    dispatch_async(dispatch_get_main_queue(), ^{ reverseApplyCursorFreeze(frozen); });
#endif
}
// Main thread only (applicationWillTerminate): restore immediately, never queue.
static void reverseCursorRestoreNow(void) {
#ifndef REVERSEINPUT_TEST
    reverseApplyCursorFreeze(NO);
    reverseCursorEnsureVisibleNow("shutdown", 0);
#endif
}

// ---------------------------------------------------------------------------
// Frame senders (caller holds reverseInputLock)
// ---------------------------------------------------------------------------

// No USB waits on the event tap. Merge only adjacent movement, never across a button.
typedef struct {char op;int x,y;} ReverseItem;
enum { reverseCapacity=128 };
typedef struct {ReverseItem items[reverseCapacity]; unsigned head,count;} ReverseFIFO;
static BOOL reversePush(ReverseFIFO *q,ReverseItem item){
    if(item.op=='n'&&q->count){
        ReverseItem *tail=&q->items[(q->head+q->count-1)%reverseCapacity];
        if(tail->op=='n'&&labs((long)tail->x+item.x)<=1000000&&labs((long)tail->y+item.y)<=1000000){
            tail->x+=item.x;tail->y+=item.y;return YES;
        }
    }
    if(q->count==reverseCapacity)return NO;
    q->items[(q->head+q->count++)%reverseCapacity]=item;
    return YES;
}
static ReverseItem reversePop(ReverseFIFO *q){
    ReverseItem v=q->items[q->head];q->head=(q->head+1)%reverseCapacity;q->count--;return v;
}
#ifdef REVERSEINPUT_TEST
static void reverseEnqueue(char op,int x,int y){writeUSB(packet(op,x,y,NULL,0));}
#else
static ReverseFIFO pendingInput;
static BOOL drainingInput;
static dispatch_queue_t inputWriter(void){
    static dispatch_queue_t queue;
    static dispatch_once_t once;
    dispatch_once(&once,^{queue=dispatch_queue_create("LinkBridge.input",DISPATCH_QUEUE_SERIAL);});
    return queue;
}
static void reverseEnqueue(char op,int x,int y){
    // Called with reverseInputLock held. Never hold it across a blocking write.
    if(failed||!ready)return;
    if(!reversePush(&pendingInput,(ReverseItem){op,x,y})){
        reverseStats.overflows++;
        pendingInput.count=0;
        reverseExitLocked(NO);
        reversePush(&pendingInput,(ReverseItem){'z',0,0});
        note(@"输入积压，已返回 Mac");
    }
    if(drainingInput)return;
    drainingInput=YES;
    dispatch_async(inputWriter(),^{
        for(;;){@autoreleasepool{
            ReverseItem item;
            @synchronized(reverseInputLock()){
                if(failed)pendingInput.count=0;
                if(!pendingInput.count){drainingInput=NO;return;}
                item=reversePop(&pendingInput);
            }
            writeUSB(packet(item.op,item.x,item.y,NULL,0));
        }}
    });
}
#endif

static void reverseSendLocked(char op, int x, int y) {
    reverseEnqueue(op,x,y);
    reverseLastSend = CFAbsoluteTimeGetCurrent();
    switch (op) {
        case 'i': reverseStats.enterFrames++; break;
        case 'n': reverseStats.moves++; break;
        case 'o': reverseStats.buttons++; break;
        case 'v': reverseStats.wheels++; break;
        case 'j': reverseStats.keys++; break;
        case 'z': reverseStats.exitFrames++; break;
        default: break;
    }
}

static void reverseSendKeyLocked(int vk, BOOL down, int bits) {
    if (vk <= 0 || vk > 255) return;
    if (down) {
        reverseKeysDown[vk] = YES;
        reverseSendLocked('j', vk, 1 | bits);
    } else {
        if (!reverseKeysDown[vk]) return;   // never tell Windows about an unseen key-up
        reverseKeysDown[vk] = NO;
        reverseSendLocked('j', vk, bits);
    }
}

// ---------------------------------------------------------------------------
// Enter / exit state (caller holds reverseInputLock)
// ---------------------------------------------------------------------------

static void reverseEnterLocked(int windowsSide, CGPoint cursor) {
    CGRect r = screen;
    if (r.size.width < 2 || r.size.height < 2) return;
    double minX = CGRectGetMinX(r), maxX = CGRectGetMaxX(r) - 1.0;
    double minY = CGRectGetMinY(r), maxY = CGRectGetMaxY(r) - 1.0;
    CGPoint saved = cursor;
    if (saved.x < minX) saved.x = minX;
    if (saved.x > maxX) saved.x = maxX;
    if (saved.y < minY) saved.y = minY;
    if (saved.y > maxY) saved.y = maxY;
    if (windowsSide < 0 || windowsSide > 3) windowsSide = -1;

    reverseSavedPos = saved;
    reverseAccumX = reverseAccumY = 0;
    reverseWheelAccumV = reverseWheelAccumH = 0;
    for (int i = 0; i < 3; i++) reverseButtonsDown[i] = NO;
    memset(reverseKeysDown, 0, sizeof(reverseKeysDown));
    reverseF9Down = NO;
    reverseCtrlWinDown = NO;

    // Modifier bits are sent with every key event; remember what the user is
    // already holding so the first flagsChanged only reports real changes.
    CGEventFlags current = CGEventSourceFlagsState(kCGEventSourceStateCombinedSessionState);
    reverseCapsDown = (current & kCGEventFlagMaskAlphaShift) != 0;
    reverseModsSent = reverseModifierBitsForFlags(current);

    int height = (int)lround(r.size.height);
    int ratio = reverseEntryRatio(r, windowsSide, saved);
    atomic_store(&reverseActive, true);
    reverseStats.entries++;
    // `i` first: Windows places its cursor at its adjacent edge and starts
    // injecting.  Our own pointer stays where it entered, hidden and detached
    // from the hardware (see reverseCursorSetFrozen); no warp is issued.
    reverseAckDeadline=reverseAckSupported?NSProcessInfo.processInfo.systemUptime+1.5:0;
    reverseSendLocked('i', height, ratio);
    reverseCursorSetFrozen(YES);
    fprintf(stderr, "LB_REVERSE_ENTER side=%d height=%d ratio=%d\n", windowsSide, height, ratio);
    fflush(stderr);
    note(reverseAckDeadline?@"正在请求控制 Windows · 等待确认":@"正在控制 Windows · F9 返回 Mac");
}

static void reverseExitLocked(BOOL sendZ) {
    if (!atomic_load(&reverseActive)) return;
    atomic_store(&reverseActive, false);
    reverseAckDeadline=0;
    reverseEdgeAfter=NSProcessInfo.processInfo.systemUptime+.25;
#ifndef REVERSEINPUT_TEST
    // Never replay a pending click after the user or peer has taken back control.
    pendingInput.count=0;
    // Tell Windows about keys still held (e.g. Control mapped to VK_LWIN) before
    // z, so no key can remain logically down there if z is lost or reordered.
    for (int vk = 1; vk < 256; vk++) {
        if (reverseKeysDown[vk]) {
            reverseKeysDown[vk] = NO;
            reverseEnqueue('j', vk, 0);
        }
    }
#endif
    reverseF9Down = NO;
    reverseCtrlWinDown = NO;
    for (int i = 0; i < 3; i++) reverseButtonsDown[i] = NO;
    memset(reverseKeysDown, 0, sizeof(reverseKeysDown));
    reverseAccumX = reverseAccumY = 0;
    reverseWheelAccumV = reverseWheelAccumH = 0;
    reverseModsSent = 0;
    reverseStats.exits++;
    reverseCursorSetFrozen(NO);
    BOOL canSend = sendZ && atomic_load(&connected) && atomic_load(&ready) && !atomic_load(&failed);
    if (canSend) {
        reverseEnqueue('z',0,0);
        reverseLastSend = CFAbsoluteTimeGetCurrent();
        reverseStats.exitFrames++;
    }
    fprintf(stderr, "LB_REVERSE_EXIT sendZ=%d\n", canSend ? 1 : 0);
    fflush(stderr);
    note(@"键鼠已返回本机");
}

// Keepalive: Windows releases the reverse session after 5s without an
// i/n/o/v/j frame.  A zero-delta `n` keeps the session alive while idle and is
// ignored for movement by Windows.
static void reverseInputKeepaliveTick(void) {
    @synchronized(reverseInputLock()) {
        if (!atomic_load(&reverseActive)) return;
        if (!atomic_load(&authorized) || !atomic_load(&ready) || !atomic_load(&connected) ||
            atomic_load(&failed) || atomic_load(&control)) return;
        if(reverseAckDeadline&&NSProcessInfo.processInfo.systemUptime>=reverseAckDeadline){
            reverseStats.ackTimeouts++;reverseExitLocked(YES);note(@"Windows 未确认接管，已返回 Mac");return;
        }
        double t = CFAbsoluteTimeGetCurrent();
        if (t - reverseLastSend >= LB_REVERSE_KEEPALIVE_SECONDS) {
            reverseSendLocked('n', 0, 0);
            reverseStats.keepalives++;
        }
    }
}

// ---------------------------------------------------------------------------
// Entry points called from main.m
// ---------------------------------------------------------------------------

// `s`: remember Windows' side (accepted even while Windows controls this Mac,
// so F9/edge entry works right after it releases).  `z`: Windows ended the
// reverse session; restore the cursor and stop capturing, without echoing z.
// Returns YES when the frame was a reverse-input frame and must not fall
// through to the existing Windows→Mac `control` switch.
static BOOL reverseInputHandle(Packet b) {
    if(b.op=='a'||b.op=='2'){
        @synchronized(reverseInputLock()){
            if(reverseActive&&reverseAckDeadline)note(@"正在控制 Windows · F9 返回 Mac");
            reverseAckDeadline=0;
        }
        return YES;
    }
    if (b.op == 's') {
        reverseAckSupported=b.y==1;
        if (b.x < 0 || b.x > 3) {
            reverseStats.badFrames++;
            return YES;
        }
        int old = atomic_load(&reverseWindowsSide);
        atomic_store(&reverseWindowsSide, b.x);
        reverseStats.sideFrames++;
        if (old != b.x) {
            fprintf(stderr, "LB_REVERSE_SIDE side=%d\n", b.x);
            fflush(stderr);
        }
        return YES;
    }
    if (b.op == 'z') {
        @synchronized(reverseInputLock()) {
            if (atomic_load(&reverseActive)) reverseExitLocked(NO);
        }
        return YES;
    }
    return NO;
}

static void reverseInputExit(BOOL sendZ) {
    @synchronized(reverseInputLock()) {
        reverseExitLocked(sendZ);
    }
}

// fail(): exit locally; the USB path is already dying, so never send z.
static void reverseInputFail(void) {
    @synchronized(reverseInputLock()) {
        reverseAckSupported=false;
        atomic_store(&reverseWindowsSide, -1);
        reverseExitLocked(NO);
    }
}

// applicationWillTerminate: tell Windows to release injected state before the
// existing Q frame, then tear the tap down.
static void reverseInputShutdown(void) {
    reverseInputExit(YES);
    reverseCursorRestoreNow(); // main thread; never leave the cursor hidden
    reverseInputStopTap();
}

// ---------------------------------------------------------------------------
// Event tap callback
// ---------------------------------------------------------------------------

static CGEventRef reverseInputCallback(CGEventTapProxy proxy, CGEventType type,
                                       CGEventRef event, void *refcon) {
    (void)proxy;
    (void)refcon;
    if (type == kCGEventTapDisabledByTimeout || type == kCGEventTapDisabledByUserInput) {
        reverseStats.tapDisabled++;
        reverseInputExit(YES);
        if (reverseTap) CGEventTapEnable(reverseTap, true);
        return event;
    }
    if(event&&CGEventGetIntegerValueField(event,kCGEventSourceUserData)==LB_SYNTHETIC_TAG){
        if(type==kCGEventScrollWheel)atomic_fetch_add(&reverseStats.wheelLoopback,1);
        return event;
    }
    double idleNow=NSProcessInfo.processInfo.systemUptime;
    if(reverseLastTapEvent>0&&idleNow-reverseLastTapEvent>30.0&&
       atomic_load(&ready)&&atomic_load(&connected)&&!atomic_load(&reverseActive)){
        double idleGap=idleNow-reverseLastTapEvent;
        // WindowServer work must run after this tap callback returns.
        dispatch_async(dispatch_get_main_queue(), ^{
            if(atomic_load(&reverseActive))return;
            fprintf(stderr,"LB_CURSOR_IDLE_RECOVER gap=%.1f\n",idleGap);
            fflush(stderr);
            reverseCursorEnsureAssociated();
        });
    }
    reverseLastTapEvent=idleNow;
    if(atomic_load(&control)&&type==kCGEventKeyUp&&reverseF9Down&&
       CGEventGetIntegerValueField(event,kCGKeyboardEventKeycode)==LB_REVERSE_F9_KEYCODE){
        reverseF9Down=NO;return NULL;
    }
    if(atomic_load(&control)&&type==kCGEventKeyDown&&
       CGEventGetIntegerValueField(event,kCGKeyboardEventKeycode)==LB_REVERSE_F9_KEYCODE){
        if(!CGEventGetIntegerValueField(event,kCGKeyboardEventAutorepeat)){
            reverseF9Down=YES;
            returnForwardControl();
        }
        return NULL;
    }
    if (!atomic_load(&authorized) || !atomic_load(&ready) || !atomic_load(&connected) ||
        atomic_load(&failed) || atomic_load(&control)) return event;

    @synchronized(reverseInputLock()) {
        if (!atomic_load(&authorized) || !atomic_load(&ready) || !atomic_load(&connected) ||
            atomic_load(&failed) || atomic_load(&control)) return event;

        if (!atomic_load(&reverseActive)) {
            // Idle: pass everything through except the two ways to enter.
            if (type == kCGEventMouseMoved) {
                if(NSProcessInfo.processInfo.systemUptime<reverseEdgeAfter)return event;
                int ws = atomic_load(&reverseWindowsSide);
                if (ws >= 0 && ws <= 3 && atomic_load(&reverseEdgeEnabled)) {
                    CGPoint p = CGEventGetLocation(event);
                    double dx = CGEventGetDoubleValueField(event, kCGMouseEventDeltaX);
                    double dy = CGEventGetDoubleValueField(event, kCGMouseEventDeltaY);
                    if (reverseShouldEnter(screen, ws, p, dx, dy)) {
                        reverseEnterLocked(ws, p);
                        return NULL;
                    }
                }
                return event;
            }
            if (type == kCGEventKeyDown) {
                int kc = (int)CGEventGetIntegerValueField(event, kCGKeyboardEventKeycode);
                if (kc == LB_REVERSE_F9_KEYCODE) {
                    BOOL repeat = CGEventGetIntegerValueField(event, kCGKeyboardEventAutorepeat) != 0;
                    if (repeat) return reverseF9Down ? NULL : event;
                    reverseF9Down = YES;
                    CGPoint p;
                    CGEventRef cur = CGEventCreate(NULL);
                    if (cur) {
                        p = CGEventGetLocation(cur);
                        CFRelease(cur);
                    } else {
                        p = CGPointMake(CGRectGetMidX(screen), CGRectGetMidY(screen));
                    }
                    // With a known Windows side, map the Mac cursor's position
                    // along the shared edge; otherwise land mid-edge (0.5).
                    reverseEnterLocked(atomic_load(&reverseWindowsSide), p);
                    return NULL;
                }
            }
            if (type == kCGEventKeyUp) {
                int kc = (int)CGEventGetIntegerValueField(event, kCGKeyboardEventKeycode);
                if (kc == LB_REVERSE_F9_KEYCODE && reverseF9Down) {
                    reverseF9Down = NO;     // swallow the key-up of the F9 that exited
                    return NULL;
                }
            }
            return event;
        }

        // Active reverse session: swallow every event in our mask and send it.
        switch (type) {
            case kCGEventMouseMoved:
            case kCGEventLeftMouseDragged:
            case kCGEventRightMouseDragged:
            case kCGEventOtherMouseDragged: {
                // HID deltas remain available while the pointer is detached
                // (CGAssociate(false)) and the tap swallows the move.
                reverseAccumX += CGEventGetDoubleValueField(event,kCGMouseEventDeltaX);
                reverseAccumY += CGEventGetDoubleValueField(event,kCGMouseEventDeltaY);
                if (reverseAccumX > 1000000.0) reverseAccumX = 1000000.0;
                if (reverseAccumX < -1000000.0) reverseAccumX = -1000000.0;
                if (reverseAccumY > 1000000.0) reverseAccumY = 1000000.0;
                if (reverseAccumY < -1000000.0) reverseAccumY = -1000000.0;
                int ix = (int)reverseAccumX;
                int iy = (int)reverseAccumY;
                reverseAccumX -= ix;
                reverseAccumY -= iy;
                if (ix || iy) reverseSendLocked('n', ix, iy);
                return NULL;
            }
            case kCGEventLeftMouseDown:
            case kCGEventLeftMouseUp:
            case kCGEventRightMouseDown:
            case kCGEventRightMouseUp:
            case kCGEventOtherMouseDown:
            case kCGEventOtherMouseUp: {
                int idx = -1;
                BOOL down = NO;
                if (type == kCGEventLeftMouseDown || type == kCGEventLeftMouseUp) {
                    idx = 0;
                    down = (type == kCGEventLeftMouseDown);
                } else if (type == kCGEventRightMouseDown || type == kCGEventRightMouseUp) {
                    idx = 1;
                    down = (type == kCGEventRightMouseDown);
                } else {
                    int number = (int)CGEventGetIntegerValueField(event, kCGMouseEventButtonNumber);
                    if (number == 2) {          // middle; other buttons have no protocol op
                        idx = 2;
                        down = (type == kCGEventOtherMouseDown);
                    }
                }
                if (idx >= 0 && reverseButtonsDown[idx] != down) {
                    reverseButtonsDown[idx] = down;
                    reverseSendLocked('o', idx, down ? 1 : 0);
                }
                return NULL;
            }
            case kCGEventScrollWheel: {
                BOOL continuous = CGEventGetIntegerValueField(event, kCGScrollWheelEventIsContinuous) != 0;
                double dv, dh;
                if (continuous) {
                    dv = CGEventGetIntegerValueField(event, kCGScrollWheelEventPointDeltaAxis1) /
                         LB_REVERSE_SCROLL_PIXELS_PER_LINE;
                    dh = CGEventGetIntegerValueField(event, kCGScrollWheelEventPointDeltaAxis2) /
                         LB_REVERSE_SCROLL_PIXELS_PER_LINE;
                } else {
                    dv = CGEventGetIntegerValueField(event, kCGScrollWheelEventDeltaAxis1);
                    dh = CGEventGetIntegerValueField(event, kCGScrollWheelEventDeltaAxis2);
                }
                reverseWheelAccumV += dv;
                reverseWheelAccumH += dh;
                int iv = reverseTakeWheelLines(&reverseWheelAccumV);
                int ih = reverseTakeWheelLines(&reverseWheelAccumH);
                if (iv || ih) reverseSendLocked('v', iv, ih);
                return NULL;
            }
            case kCGEventKeyDown: {
                int kc = (int)CGEventGetIntegerValueField(event, kCGKeyboardEventKeycode);
                if (kc == LB_REVERSE_F9_KEYCODE) {
                    BOOL repeat = CGEventGetIntegerValueField(event, kCGKeyboardEventAutorepeat) != 0;
                    if (repeat) return NULL;
                    reverseExitLocked(YES);
                    reverseF9Down = YES;    // swallow the following F9 key-up
                    return NULL;
                }
                int bits = reverseModifierBitsForFlags(CGEventGetFlags(event));
                if (bits != reverseModsSent) {
                    reverseModsSent = bits;
                    reverseSendLocked('j', 0, bits);
                }
                int vk = reverseVKForMacKeycode(kc);
                if (!vk) {
                    reverseStats.unmappedKeys++;
                    if (reverseStats.unmappedKeys <= 8) {
                        fprintf(stderr, "LB_REVERSE_UNMAPPED_KEY kc=%d\n", kc);
                        fflush(stderr);
                    }
                } else {
                    reverseSendKeyLocked(vk, YES, bits);   // repeat downs are allowed
                }
                return NULL;
            }
            case kCGEventKeyUp: {
                int kc = (int)CGEventGetIntegerValueField(event, kCGKeyboardEventKeycode);
                if (kc == LB_REVERSE_F9_KEYCODE) {
                    reverseF9Down = NO;
                    return NULL;
                }
                int bits = reverseModifierBitsForFlags(CGEventGetFlags(event));
                if (bits != reverseModsSent) {
                    reverseModsSent = bits;
                    reverseSendLocked('j', 0, bits);
                }
                int vk = reverseVKForMacKeycode(kc);
                if (vk) reverseSendKeyLocked(vk, NO, bits);
                return NULL;
            }
            case kCGEventFlagsChanged: {
                int kc = (int)CGEventGetIntegerValueField(event, kCGKeyboardEventKeycode);
                CGEventFlags f = CGEventGetFlags(event);
                int bits = reverseModifierBitsForFlags(f);
                if (kc == 57) {             // Caps Lock: send VK_CAPITAL down+up on each toggle
                    BOOL caps = (f & kCGEventFlagMaskAlphaShift) != 0;
                    if (caps != reverseCapsDown) {
                        reverseCapsDown = caps;
                        reverseSendKeyLocked(0x14, YES, bits);
                        reverseSendKeyLocked(0x14, NO, bits);
                    }
                }
                // Optional: Control sends the Windows/Super key (VK_LWIN)
                // instead of Ctrl, so Win+E / Win+R / Win+D work from a Mac
                // keyboard; Command still provides Ctrl for copy/paste.
                if (atomic_load(&reverseCtrlToWin) && (kc == 59 || kc == 62)) {
                    BOOL down = (f & kCGEventFlagMaskControl) != 0;
                    if (down) {
                        int vk = kc == 62 ? 0x5C : 0x5B; // right Control -> VK_RWIN
                        if (!reverseKeysDown[vk]) reverseSendKeyLocked(vk, YES, bits);
                    } else {
                        // Control flag cleared: release every tracked Win key,
                        // so neither Ctrl side can stay logically held.
                        if (reverseKeysDown[0x5B]) reverseSendKeyLocked(0x5B, NO, bits);
                        if (reverseKeysDown[0x5C]) reverseSendKeyLocked(0x5C, NO, bits);
                    }
                }
                // Modifier-only change: x=0, Windows derives Ctrl/Alt/Shift from bits.
                if (bits != reverseModsSent) {
                    reverseModsSent = bits;
                    reverseSendLocked('j', 0, bits);
                }
                return NULL;
            }
            default:
                return event;
        }
    }
}

// ---------------------------------------------------------------------------
// Tap lifecycle (main thread)
// ---------------------------------------------------------------------------

static CGEventMask reverseEventMask(void) {
    return CGEventMaskBit(kCGEventMouseMoved) |
           CGEventMaskBit(kCGEventLeftMouseDown) | CGEventMaskBit(kCGEventLeftMouseUp) |
           CGEventMaskBit(kCGEventRightMouseDown) | CGEventMaskBit(kCGEventRightMouseUp) |
           CGEventMaskBit(kCGEventOtherMouseDown) | CGEventMaskBit(kCGEventOtherMouseUp) |
           CGEventMaskBit(kCGEventLeftMouseDragged) | CGEventMaskBit(kCGEventRightMouseDragged) |
           CGEventMaskBit(kCGEventOtherMouseDragged) |
           CGEventMaskBit(kCGEventScrollWheel) |
           CGEventMaskBit(kCGEventKeyDown) | CGEventMaskBit(kCGEventKeyUp) |
           CGEventMaskBit(kCGEventFlagsChanged);
}

static BOOL reverseInputCreateTap(void) {
    if(reverseTap&&CFMachPortIsValid(reverseTap)){
        if(!CGEventTapIsEnabled(reverseTap))CGEventTapEnable(reverseTap,true);
        return CGEventTapIsEnabled(reverseTap);
    }
    if(reverseTap)reverseInputStopTap();
    CFMachPortRef tap = CGEventTapCreate(kCGHIDEventTap, kCGHeadInsertEventTap,
                                         kCGEventTapOptionDefault, reverseEventMask(),
                                         reverseInputCallback, NULL);
    if (!tap) {
        reverseStats.tapCreateFailures++;
        fprintf(stderr, "LB_REVERSE_TAP_FAILED ax=%d listen=%d\n",
                AXIsProcessTrusted() ? 1 : 0, CGPreflightListenEventAccess() ? 1 : 0);
        fflush(stderr);
        return NO;
    }
    CFRunLoopSourceRef source = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, tap, 0);
    if (!source) {
        reverseStats.tapCreateFailures++;
        CFRelease(tap);
        fprintf(stderr, "LB_REVERSE_TAP_FAILED source\n");
        fflush(stderr);
        return NO;
    }
    CFRunLoopAddSource(CFRunLoopGetMain(), source, kCFRunLoopCommonModes);
    CGEventTapEnable(tap, true);
    reverseTap = tap;
    reverseTapSource = source;
    reverseLastTapEvent = NSProcessInfo.processInfo.systemUptime;

    // Minimise the post-warp local-event suppression window as well.
    CGEventSourceRef sourceState = CGEventSourceCreate(kCGEventSourceStateHIDSystemState);
    if (sourceState) {
        CGEventSourceSetLocalEventsSuppressionInterval(sourceState, 0.0);
        CFRelease(sourceState);
    }

    dispatch_source_t timer = dispatch_source_create(DISPATCH_SOURCE_TYPE_TIMER, 0, 0,
                                                     dispatch_get_main_queue());
    if (timer) {
        uint64_t interval = (uint64_t)(0.25 * (double)NSEC_PER_SEC);
        dispatch_source_set_timer(timer,
                                  dispatch_time(DISPATCH_TIME_NOW, (int64_t)(0.1 * NSEC_PER_SEC)),
                                  interval, (uint64_t)(0.05 * (double)NSEC_PER_SEC));
        dispatch_source_set_event_handler(timer, ^{ reverseInputKeepaliveTick(); });
        dispatch_resume(timer);
        reverseKeepaliveTimer = timer;
    }
    fprintf(stderr, "LB_REVERSE_TAP_READY ax=%d listen=%d\n",
            AXIsProcessTrusted() ? 1 : 0, CGPreflightListenEventAccess() ? 1 : 0);
    fflush(stderr);
    return YES;
}

static void reverseInputStopTap(void) {
    if (reverseKeepaliveTimer) {
        dispatch_source_cancel(reverseKeepaliveTimer);
        reverseKeepaliveTimer = nil;
    }
    if (reverseTap) CGEventTapEnable(reverseTap, false);
    if (reverseTapSource) {
        CFRunLoopRemoveSource(CFRunLoopGetMain(), reverseTapSource, kCFRunLoopCommonModes);
        CFRelease(reverseTapSource);
        reverseTapSource = NULL;
    }
    if (reverseTap) {
        CFMachPortInvalidate(reverseTap);
        CFRelease(reverseTap);
        reverseTap = NULL;
    }
}

// Called by checkAccess: on the main thread whenever AX trust changes (and
// from the 重新检测 button).  The tap exists only while authorized; events are
// additionally gated on ready/connected/!/failed/!control in the callback.
static void reverseInputSetAuthorized(BOOL ok) {
    if (ok) {
        if (!reverseInputCreateTap()) note(@"反向键鼠需要辅助功能与输入监控权限");
    } else {
        reverseInputExit(YES);
        reverseInputStopTap();
    }
}

#endif // LINKBRIDGE_REVERSE_INPUT_H
