// Cross-platform harness. Compile together with the shipping ReverseInput.cs.
// Only the OS, UI and link adapters below are simulated.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Text;
partial class Bridge {
 bool online=true, ready=true, permitted=true, closing=false, stop=false, active=false;
 int nonce=17, side;
 double edgeShift=0;
 volatile bool allowRemote=true, invertWheel=false;
 LinkRoleState role=new LinkRoleState();
 long stamp=1;
 long InputStamp(){return stamp;}
 bool blocked;
 void BlockEdge(){blocked=true;}
 Point actual;
 bool GetCursorPos(out Point p){p=actual;return true;}
 Rectangle InputScreen(){return new Rectangle(0,0,1920,1080);}
 List<char> replies=new List<char>();
 void Send(char op,int x=0,int y=0){replies.Add(op);}
 void Note(string text){}
 void Trace(string text){}
 void LinkNotice(string text,bool warning){}
 Queue<Action> jobs=new Queue<Action>();
 void BeginInvoke(Action job){jobs.Enqueue(job);}
 void Fail(string text){throw new Exception(text);}
 int clicks,ups,keyUps,checks;
 void Check(bool ok,string why){if(!ok)throw new Exception(why);checks++;}
 void Run(){
  role.Reset(unchecked((uint)nonce),"Windows");
  ReverseInit();
  Check(AllowInjectedWheel(522,true,false,0),"driver wheel forwarded");
  Check(!AllowInjectedWheel(522,true,false,LinkMouseTag),"no wheel echo");
  Check(!AllowInjectedWheel(522,false,true,0),"reverse not forwarded");
  Check(!AllowInjectedWheel(512,true,false,0),"no injected move echo");
  reverseMouseSink=delegate(uint f,int x,int y,uint data){
   if(f==(RevAbsolute|RevMove))actual=new Point((int)((long)x*1920/65536),(int)((long)y*1080/65536));
   if(f==RevLeftDown)clicks++;
   if(f==RevLeftUp)ups++;
  };
  reverseKeySink=delegate(byte key,byte scan,uint f){if((f&RevKeyUp)!=0)keyUps++;};
  foreach(int n in new[]{720,1080,1440,1920,2160,2560,3840,5120,7680})
   for(int i=0;i<n;i++)Check((long)AbsolutePixel(i,n)*n/65536==i,"absolute pixel round trip");
  int[] dx={-10,10,0,0},dy={0,0,10,-10};
  for(side=0;side<4;side++){
   blocked=false;
   ReverseFrame('i',1080,500000,0);
   Check(reverseControl&&replies[replies.Count-1]=='a',"enter");
   ReverseFrame('n',dx[side],dy[side],0);
   Check(actual.X==reversePosX&&actual.Y==reversePosY,"position");
   ReverseFrame('o',0,1,0);
   ReverseFrame('n',-2*dx[side],-2*dy[side],0);
   Check(reverseControl&&reverseButtons[0],"drag retained");
   ReverseFrame('o',0,0,0);
   ReverseFrame('n',-dx[side],-dy[side],0);
   Check(!reverseControl&&blocked&&replies[replies.Count-1]=='z',"edge exit");
  }
  Check(clicks==4&&ups==4,"paired clicks");
  side=0;ReverseFrame('i',1080,500000,0);
  actual=Point.Empty;ReverseFrame('o',0,1,0);
  Check(clicks==4&&!reverseControl,"misplaced click rejected");
  active=true;ReverseFrame('i',1080,500000,0);
  Check(!reverseControl&&replies[replies.Count-1]=='z',"simultaneous entry rejected");active=false;
  ReverseFrame('i',1080,500000,0);ReverseFrame('j',65,3,0);
  DispatchReverse('o',0,1,0);
  Check(reverseControl&&clicks==5&&ups==4,"DispatchReverse applies frames in order without UI queue");
  online=false;DispatchReverse('o',0,0,0);
  Check(reverseControl&&reverseButtons[0],"DispatchReverse ignores frames while offline");online=true;
  ReverseFrame('o',0,0,0);ReverseFrame('j',65,2,0);ReverseFrame('j',0,0,0);
  Check(ups==5&&keyUps==2&&reverseKeys.Count==0,"button and key releases paired");
  ReverseFrame('i',1080,500000,0);ReverseFrame('n',-500,0,0);
  var sw=Stopwatch.StartNew();
  for(int i=0;i<100000;i++)ReverseFrame('n',(i&1)==0?-1:1,0,0);
  sw.Stop();Check(actual.X==1395&&reverseControl,"motion burst");
  stamp+=6*Stopwatch.Frequency;ReverseTickUI();Check(!reverseControl,"timeout");
  byte[] hb=LinkProtocol.Heartbeat('H',0x12345678,0x87654321,true,true,true,false,"测试设备");
  uint sid,speer;byte ver,caps;string sname;
  Check(LinkProtocol.ParseHeartbeat(hb,hb[12],out sid,out speer,out ver,out caps,out sname),"heartbeat parse");
  Check(sid==0x12345678&&speer==0x87654321&&ver==2&&sname=="测试设备","heartbeat fields");
  Check(LinkProtocol.Coordinate(9,3,"a","b")&&!LinkProtocol.Coordinate(3,9,"a","b"),"coordinator by id");
  Check(LinkProtocol.Coordinate(7,7,"z","a")&&!LinkProtocol.Coordinate(7,7,"a","z"),"coordinator by name");
  role.Reset(9,"Windows");role.OnPeer(3,"Mac",2,caps);
  Check(role.PeerV2&&role.IsCoordinator,"v2 role state");
  Console.WriteLine("PASS C# reverse core: {0} checks, 100000 synthetic moves in {1:F2} ms (no OS/USB)",checks,sw.Elapsed.TotalMilliseconds);
 }
 static void Main(){new Bridge().Run();}
}
