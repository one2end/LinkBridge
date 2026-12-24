// Peer-to-peer session state, mirror of Windows/Session.cs.
// Included from main.m after Packet/packet()/writeUSB() are defined.
#ifndef LINKBRIDGE_SESSION_H
#define LINKBRIDGE_SESSION_H

#define LB_PROTOCOL_VERSION 2
#define LB_CAP_KEYBOARD 1
#define LB_CAP_FILES 2
#define LB_CAP_TEXT_CLIP 4
#define LB_CAP_FILE_CLIP 8

static Packet packet(char op,int x,int y,const void *p,int n);

typedef struct {
    uint32_t localId, peerId;
    NSString *localName, *peerName;
    uint8_t version, caps;
    BOOL peerV2, isCoordinator;
    BOOL requesting;          // we sent `1` to Windows, waiting for `2`/`3`
    double requestedAt;
} LinkSession;
static LinkSession session;

static NSString *deviceName(void) {
    NSString *n = NSHost.currentHost.localizedName;
    if (n.length) return n;
    n = NSProcessInfo.processInfo.hostName;
    return n.length ? n : @"Mac";
}

static void sessionReset(uint32_t id, NSString *name) {
    session.localId = id;
    session.localName = name ?: @"Mac";
    session.peerId = 0;
    session.peerName = @"";
    session.version = 0;
    session.caps = 0;
    session.peerV2 = NO;
    session.isCoordinator = NO;
    session.requesting = NO;
    session.requestedAt = 0;
}

static BOOL sessionCoordinate(uint32_t local, uint32_t peer, NSString *ln, NSString *pn) {
    if (local != peer) return local > peer;
    return [(ln ?: @"") compare:(pn ?: @"") options:NSLiteralSearch] == NSOrderedDescending;
}

static void sessionOnPeer(uint32_t id, NSString *name, uint8_t version, uint8_t caps) {
    session.peerId = id;
    session.peerName = name ?: @"";
    session.version = version;
    session.caps = caps;
    session.peerV2 = YES;
    session.isCoordinator = sessionCoordinate(session.localId, session.peerId,
                                              session.localName, session.peerName);
}

static void sessionClearControl(void) {
    session.requesting = NO;
    session.requestedAt = 0;
}

// b.n is the payload length; b.data[0..] are frame bytes 16..
static BOOL parseHeartbeat(Packet b, uint32_t *id, uint32_t *peer,
                           uint8_t *version, uint8_t *caps, NSString **name) {
    if (b.n < 5 || b.data[2] != LB_PROTOCOL_VERSION) return NO;
    *id = (uint32_t)b.x;
    *peer = (uint32_t)b.y;
    *version = b.data[2];
    *caps = b.data[3];
    int n = b.data[4];
    if (n < 0 || n > 200 || 5 + n > b.n) return NO;
    *name = [[NSString alloc] initWithBytes:b.data + 5 length:n encoding:NSUTF8StringEncoding] ?: @"";
    return YES;
}

static Packet heartbeatPacket(char op, uint32_t local, uint32_t peer,
                              BOOL input, BOOL files, BOOL text, BOOL fileClip,
                              NSString *name) {
    NSData *utf = [name dataUsingEncoding:NSUTF8StringEncoding] ?: [NSData data];
    if (utf.length > 200) utf = [@"device" dataUsingEncoding:NSUTF8StringEncoding];
    unsigned char body[5 + 200];
    body[0] = input ? 1 : 0;
    body[1] = files ? 1 : 0;
    body[2] = LB_PROTOCOL_VERSION;
    body[3] = (input ? LB_CAP_KEYBOARD : 0) | (files ? LB_CAP_FILES : 0) |
              (text ? LB_CAP_TEXT_CLIP : 0) | (fileClip ? LB_CAP_FILE_CLIP : 0);
    body[4] = (unsigned char)utf.length;
    if (utf.length) memcpy(body + 5, utf.bytes, utf.length);
    return packet(op, (int32_t)local, (int32_t)peer, body, 5 + (int)utf.length);
}

#endif
