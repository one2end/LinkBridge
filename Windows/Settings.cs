using System;
using System.IO;

// Local authorization and input preferences, persisted next to layout.txt.
// These only gate what this machine allows the peer to do; the wire protocol
// keeps its existing shape.
partial class Bridge {
 // Peer control is opt-in and must be enabled explicitly on the machine that
 // will be controlled. The choice persists with the other local settings.
 volatile bool allowRemote=false;
 volatile bool allowFiles=true;    // let the peer browse/download the shared folder
 volatile bool invertWheel=false;  // invert wheel deltas crossing the link (both directions)

 void LoadSettings(){
  try{
   string f=Path.Combine(prefs,"settings.txt");
   if(!File.Exists(f))return;
   foreach(string line in File.ReadAllLines(f)){
    int eq=line.IndexOf('=');if(eq<=0)continue;
    string k=line.Substring(0,eq).Trim(),v=line.Substring(eq+1).Trim();
    if(k=="allowFiles")allowFiles=v=="1";
    else if(k=="invertWheel")invertWheel=v=="1";
    else if(k=="allowRemote")allowRemote=v=="1";
   }
  }catch(Exception){}
 }
 void SaveSettings(){
  try{
   Directory.CreateDirectory(prefs);
   File.WriteAllText(Path.Combine(prefs,"settings.txt"),
     "allowFiles="+(allowFiles?"1":"0")+"\r\ninvertWheel="+(invertWheel?"1":"0")+
     "\r\nallowRemote="+(allowRemote?"1":"0")+"\r\n");
  }catch(Exception){}
 }
}
