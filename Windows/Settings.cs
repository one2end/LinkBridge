using System;
using System.IO;

// Local authorization and input preferences, persisted next to layout.txt.
// These only gate what this machine allows the peer to do; the wire protocol
// keeps its existing shape.
partial class Bridge {
 // Reverse control (peer taking over this PC) is not a product feature; keep
 // the gate off by default. The field stays for protocol compatibility and the
 // integration tests, but there is no UI switch and no persisted setting.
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
   }
  }catch(Exception){}
 }
 void SaveSettings(){
  try{
   Directory.CreateDirectory(prefs);
   File.WriteAllText(Path.Combine(prefs,"settings.txt"),
    "allowFiles="+(allowFiles?"1":"0")+"\r\ninvertWheel="+(invertWheel?"1":"0")+"\r\n");
  }catch(Exception){}
 }
}
