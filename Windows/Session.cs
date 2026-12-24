using System;
using System.Text;

// Peer-to-peer session state shared by the transport and the UI.
// Protocol v2 keeps the LB5 frame header and only appends fields to H frames.
static class LinkProtocol {
 public const byte Version=2;
 public const byte CapKeyboard=1,CapFiles=2,CapTextClip=4,CapFileClip=8;

 public static byte Capabilities(bool input,bool files,bool text,bool fileClip){
  byte v=0;
  if(input)v|=CapKeyboard;
  if(files)v|=CapFiles;
  if(text)v|=CapTextClip;
  if(fileClip)v|=CapFileClip;
  return v;
 }

 // One deterministic rule on both sides. Unsigned comparison first; the
 // device name breaks the extremely unlikely full id collision.
 public static bool Coordinate(uint local,uint peer,string localName,string peerName){
  if(local!=peer)return local>peer;
  return String.CompareOrdinal(localName??"",peerName??"")>0;
 }

 // b is a full LB5 frame; len is the payload length (b[12]).
 public static bool ParseHeartbeat(byte[] b,int len,out uint id,out uint peer,out byte version,out byte caps,out string name){
  id=0;peer=0;version=0;caps=0;name="";
  if(b==null||len<5||b[0]!=76||b[1]!=66||b[2]!=53)return false;
  if(b[18]!=Version)return false;
  id=BitConverter.ToUInt32(b,4);peer=BitConverter.ToUInt32(b,8);
  version=b[18];caps=b[19];
  int n=b[20];
  if(n<0||n>200||5+n>len)return false;
  name=Encoding.UTF8.GetString(b,21,n);
  return true;
 }

 public static byte[] Heartbeat(char op,uint local,uint peer,bool input,bool files,bool text,bool fileClip,string name){
  byte[] utf=Encoding.UTF8.GetBytes(name??"");
  if(utf.Length>200)utf=Encoding.UTF8.GetBytes("device");
  byte[] body=new byte[5+utf.Length];
  body[0]=(byte)(input?1:0);
  body[1]=(byte)(files?1:0);
  body[2]=Version;
  body[3]=Capabilities(input,files,text,fileClip);
  body[4]=(byte)utf.Length;
  Buffer.BlockCopy(utf,0,body,5,utf.Length);
  // Same wire layout as Bridge.Frame, kept local so the cross-platform input
  // harness can compile this module without the WinForms-dependent Bridge.cs.
  byte[] frame=new byte[1024];
  frame[0]=76;frame[1]=66;frame[2]=53;frame[3]=(byte)op;
  Buffer.BlockCopy(new int[]{unchecked((int)local),unchecked((int)peer),body.Length},0,frame,4,12);
  Buffer.BlockCopy(body,0,frame,16,body.Length);
  return frame;
 }
}

enum LinkDirection { None, ToPeer, FromPeer }
enum LinkPhase { Idle, Requesting, Active }

// Control direction is about the current keyboard/mouse owner, not the
// machine. A coordinator only arbitrates simultaneous requests.
class LinkRoleState {
 public uint LocalId,PeerId;
 public string LocalName="",PeerName="";
 public byte Version,Capabilities;
 public bool PeerV2,IsCoordinator;
 public LinkDirection Direction;
 public LinkPhase Phase;
 public int Epoch;
 public long RequestedAt;

 public void Reset(uint id,string name){
  LocalId=id;LocalName=name??"";
  PeerId=0;PeerName="";Version=0;Capabilities=0;
  PeerV2=false;IsCoordinator=false;
  Direction=LinkDirection.None;Phase=LinkPhase.Idle;Epoch=0;RequestedAt=0;
 }
 public void OnPeer(uint id,string name,byte version,byte caps){
  PeerId=id;PeerName=name??"";Version=version;Capabilities=caps;
  PeerV2=true;
  IsCoordinator=LinkProtocol.Coordinate(LocalId,PeerId,LocalName,PeerName);
 }
 public void OnLegacy(){
  PeerV2=false;IsCoordinator=false;
  Direction=LinkDirection.None;Phase=LinkPhase.Idle;
 }
 public void ClearControl(){
  Direction=LinkDirection.None;Phase=LinkPhase.Idle;RequestedAt=0;
 }
 public bool BeginRequest(LinkDirection dir,long now){
  if(Phase!=LinkPhase.Idle)return false;
  Direction=dir;Phase=LinkPhase.Requesting;Epoch++;RequestedAt=now;
  return true;
 }
 public bool Expired(long now){
  return Phase==LinkPhase.Requesting &&
         now-RequestedAt>5*System.Diagnostics.Stopwatch.Frequency;
 }
}
