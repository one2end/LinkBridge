using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Web.Script.Serialization;

// WebView2 front-end. The WinForms controls created by ProductUI remain alive as
// the data model and event surface; this layer only renders their state in HTML
// and routes UI actions back to the existing methods. No wire protocol changes.
partial class Bridge {
 [DllImport("user32.dll")] static extern bool ReleaseCapture();
 [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h,int msg,IntPtr w,IntPtr l);
 WebView2 web;
 bool webReady;
 int webSelIndex=-1;
 bool webSized;
 // The page lays out a 368x768 design canvas and scales it by UiScale so the
 // whole window and every font stay comfortably readable; width stays fixed.
 const double UiScale=1.3;
 const double StripCssWidth=368*UiScale,StripCssHeight=768*UiScale;
 const double MinCssWidth=356,MinCssHeight=560;
 readonly JavaScriptSerializer json=new JavaScriptSerializer();

 string WebHtml(){
  // index.html is embedded as a resource named LinkBridge.web.index.html
  foreach(string name in Assembly.GetExecutingAssembly().GetManifestResourceNames()){
   if(name.EndsWith("index.html",StringComparison.OrdinalIgnoreCase)){
    using(var s=Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
    using(var r=new StreamReader(s,Encoding.UTF8))return r.ReadToEnd();
   }
  }
  // Fallback: next to the executable
  string p=Path.Combine(Application.StartupPath,"web","index.html");
  return File.Exists(p)?File.ReadAllText(p,Encoding.UTF8):"<html><body>UI resource missing</body></html>";
 }

 bool webNavigated,webLoaded,webNavListener;
 float WebScale(){
  try{using(var g=CreateGraphics()){float s=g.DpiX/96f;if(s>0.1f)return s;}}catch{}
  return 1f;
 }
 void WebUIInit(){
  try{
   float scale=WebScale();
   // Borderless strip: no title bar, so the page's hit-testing matches the
   // pixels (a standard frame shifted WebView2 mouse input by the caption
   // height), and the strip looks like a slim floating panel.
   FormBorderStyle=FormBorderStyle.None;
   MaximizeBox=false;
   ShowInTaskbar=true;
   // We size in physical pixels ourselves; keep WinForms from rescaling it.
   AutoScaleMode=AutoScaleMode.None;
   MinimumSize=new Size((int)Math.Round(MinCssWidth*scale),(int)Math.Round(MinCssHeight*scale));
   ClientSize=new Size((int)Math.Round(StripCssWidth*scale),(int)Math.Round(StripCssHeight*scale));
   Trace("WEB strip init scale="+scale+" client="+ClientSize+" min="+MinimumSize);
   StartPosition=FormStartPosition.Manual;
   var wa=Screen.PrimaryScreen.WorkingArea;
   int px=(int)Math.Round(wa.Right-Width-18*scale/1.25f),py=wa.Top+18;
   if(px<wa.Left)px=wa.Left;
   if(py<wa.Top)py=wa.Top;
   Location=new Point((int)px,(int)py);

   web=new WebView2(){Dock=DockStyle.Fill};
   Controls.Add(web);web.BringToFront();
   // Hide the WinForms layer right away: the docked sidebar would otherwise
   // reserve its width and squeeze the browser until navigation completes.
   foreach(Control ctl in Controls)if(ctl!=web)ctl.Visible=false;
   web.CoreWebView2InitializationCompleted+=delegate(object s,CoreWebView2InitializationCompletedEventArgs e){
    if(!e.IsSuccess){Trace("WEB init failed: "+e.InitializationException);web.Dispose();web=null;return;}
    webReady=true;
    var c=web.CoreWebView2;
    c.Settings.IsStatusBarEnabled=false;
    c.Settings.AreDefaultContextMenusEnabled=false;
    c.Settings.AreDevToolsEnabled=false;
    c.WebMessageReceived+=WebMessage;
    c.ProcessFailed+=delegate(object ps,CoreWebView2ProcessFailedEventArgs pe){
     Trace("WEB process failed kind="+pe.ProcessFailedKind+" reason="+pe.Reason);
    };
    c.NavigationCompleted+=delegate(object s2,CoreWebView2NavigationCompletedEventArgs e2){
     Trace("WEB nav ok="+e2.IsSuccess+" err="+e2.WebErrorStatus);
     if(e2.IsSuccess){WebLoadedNow();return;}
     // The event can report an abort for a navigation that actually rendered.
     // Ask the DOM directly before deciding to fall back.
     BeginInvoke((Action)delegate{
      try{
       c.ExecuteScriptAsync("(document.body&&document.body.innerText?document.body.innerText:'') + '|rows=' + (document.querySelectorAll('*').length)").ContinueWith(t=>{
        string dom=t.IsCompleted&&!t.IsFaulted?(t.Result??""):"";
        Trace("WEB probe dom="+(dom.Length>240?dom.Substring(0,240):dom));
        bool ok=dom.IndexOf("rows=",StringComparison.Ordinal)>=0&&!dom.StartsWith("\"|rows=0");
        if(ok)BeginInvoke((Action)WebLoadedNow);
        else BeginInvoke((Action)WebFallback);
       });
      }catch(Exception ex){Trace("WEB probe exception: "+ex.Message);BeginInvoke((Action)WebFallback);}
     });
    };
    webNavListener=true;
    Text="LinkBridge";
   };
   string ud=Path.Combine(Path.GetTempPath(),"LinkBridgeWV2");
   var opts=new CoreWebView2EnvironmentOptions("--no-sandbox --disable-gpu --disable-gpu-compositing --disable-features=RendererCodeIntegrity");
   CoreWebView2Environment.CreateAsync(null,ud,opts).ContinueWith(t=>{
    if(t.IsFaulted){Trace("WEB env failed: "+t.Exception);return;}
    BeginInvoke((Action)delegate{
     try{web.EnsureCoreWebView2Async(t.Result);}catch(Exception ex){Trace("WEB ensure2: "+ex.Message);}
    });
   });
  }catch(Exception ex){Trace("WEB init exception: "+ex.Message);web=null;webReady=false;}
 }
 // Navigate once, only after CoreWebView2 is ready. No script injection before
 // completion (that aborts navigation), and no retry storm on failure.
 void WebNavigate(){
  if(webNavigated||!webReady||!webNavListener||web==null||web.CoreWebView2==null)return;
  webNavigated=true;
  try{
   string html=WebHtml();
   // The redesigned UI is dark-first; keep the attribute for CSS hooks.
   html=html.Replace("<html lang=\"zh-CN\">","<html lang=\"zh-CN\" data-theme=\"dark\">");
   web.CoreWebView2.NavigateToString(html);
   Trace("WEB nav issued len="+html.Length);
  }catch(Exception ex){Trace("WEB nav exception: "+ex.Message);}
 }

 void WebShot(string path){
  if(String.IsNullOrEmpty(path))return;
  try{
   var fs=File.Create(path);
   web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,fs).ContinueWith(t=>{
    try{fs.Dispose();}catch{}
    Trace(t.IsFaulted?"WEB shot failed: "+t.Exception.Message:"WEB shot saved "+path);
   });
  }catch(Exception ex){Trace("WEB shot failed: "+ex.Message);}
 }
 void WebLoadedNow(){
  if(webLoaded)return;
  webLoaded=true;
  Trace("WEB loaded confirmed");
  UI(delegate{foreach(Control ctl in Controls)if(ctl!=web)ctl.Visible=false;web.Visible=true;web.BringToFront();});
  string shot=Environment.GetEnvironmentVariable("LB_SHOT");
  if(!String.IsNullOrEmpty(shot)){
   BeginInvoke((Action)delegate{WebShot(shot);});
   if(Environment.GetEnvironmentVariable("LB_MOCK")=="1"){
    string mj=@"window.__state({state:'本机键鼠 → MacBook-Pro · F9 返回',online:true,ready:true,cable:true,recovering:false,occupied:false,selfName:'DESKTOP-7F3K',peerName:'MacBook-Pro',peerRole:'对等设备',peerV2:true,selfActive:true,peerActive:false,connected:true,direction:'toPeer',flowLabel:'本机键鼠 → MacBook-Pro',controlText:'收回控制',controlEnabled:true,give:true,capKey:'本机 → 对端',capFile:'双向对等',keymap:'Windows 习惯 · 2 条自定义',keymapCount:2,nativeMode:false,trashDefault:true,gain:110,sync:true,fileSync:true,edge:true,allowRemote:true,allowFiles:true,invertWheel:false,sharePath:'D:\共享\项目资料',sharing:true,shareActive:true,peerAuthorized:true,peerFileClip:true,diagState:'状态：已连接 · 双通道就绪',diagLink:'USB 链路：USB 3.x',diagProto:'LB6 · 对等心跳 v2',coord:'本机',fault:'本次运行暂无中断',inputSummary:'滚轮发送 24   Mac 接管 2 次   拒绝 0   过期输入 0   拦截错位点击 0   本机光标偏移 0',retryCount:0,relX:1,relY:-1,busy:true,tasks:[{id:1,kind:'send',name:'设计规范-2026.pdf',status:'active',detail:'8.4 MB / 24.0 MB · 3.2 MB/s · 剩余 5s',pct:35,verified:false,canCancel:true,canRetry:false,canRemove:false,clipboard:false},{id:2,kind:'send',name:'素材文件夹',status:'queued',detail:'文件夹 · 等待发送',pct:0,verified:false,canCancel:true,canRetry:false,canRemove:false,clipboard:false},{id:3,kind:'recv',name:'会议纪要.docx',status:'done',detail:'182 KB · 已校验',pct:100,verified:true,canCancel:false,canRetry:false,canRemove:true,clipboard:false},{id:4,kind:'send',name:'大文件备份.zip',status:'failed',detail:'发送失败：连接已断开',pct:0,verified:false,canCancel:false,canRetry:true,canRemove:true,clipboard:false}]});window.__files({path:'Mac / 共享目录 · 3 项',list:[{name:'项目资料',dir:true,size:''},{name:'设计规范-2026.pdf',dir:false,size:'24.0 MB'},{name:'会议纪要.docx',dir:false,size:'182 KB'}]});";
    string clientShot=shot.Replace(".png","-client.png");
    string filesShot=shot.Replace(".png","-files.png");
    string diagShot=shot.Replace(".png","-diag.png");
    BeginInvoke((Action)delegate{
     web.CoreWebView2.ExecuteScriptAsync(mj).ContinueWith(t=>BeginInvoke((Action)delegate{
      BeginInvoke((Action)delegate{WebShot(clientShot);});
      var pause=new System.Windows.Forms.Timer(){Interval=700};
      pause.Tick+=delegate{
       pause.Stop();pause.Dispose();
       web.CoreWebView2.ExecuteScriptAsync("document.querySelector('[data-page=\"files\"]').click();").ContinueWith(_=>BeginInvoke((Action)delegate{
        WebShot(filesShot);
        var p2=new System.Windows.Forms.Timer(){Interval=700};
        p2.Tick+=delegate{
         p2.Stop();p2.Dispose();
         web.CoreWebView2.ExecuteScriptAsync("document.querySelector('[data-page=\"diag\"]').click();").ContinueWith(__=>BeginInvoke((Action)delegate{WebShot(diagShot);}));
        };
        p2.Start();
       }));
      };
      pause.Start();
     }));
     });
   }
  }
  // Test hook: LB_SHORTCUT=1 opens the mapping editor right after load so the
  // dialog can be verified without driving the mouse (like LB_SHOT for the page).
  if(Environment.GetEnvironmentVariable("LB_SHORTCUT")=="1"){
   BeginInvoke((Action)delegate{
    var t=new System.Windows.Forms.Timer(){Interval=500};
    t.Tick+=delegate{t.Stop();t.Dispose();ShortcutManager();};
    t.Start();
   });
  }
 }
 void WebFallback(){
  if(webLoaded)return;
  Trace("WEB falling back to native UI");
  UI(delegate{
   if(web!=null)web.Visible=false;
   FormBorderStyle=FormBorderStyle.Sizable;MaximizeBox=true;
   MinimumSize=Size.Empty;
   ClientSize=new Size(1012,720);
   MinimumSize=Size;
   foreach(Control ctl in Controls)if(ctl!=web)ctl.Visible=true;
  });
 }

 void WebPost(string call,object arg){
  if(!webLoaded||web==null||web.CoreWebView2==null||IsDisposed)return;
  try{web.BeginInvoke((Action)delegate{
   if(web.CoreWebView2==null)return;
   web.ExecuteScriptAsync(call+"("+json.Serialize(arg)+");");
  });}catch{}
 }
 void WebToast(string msg){WebPost("__toast",msg);}

 void WebMessage(object sender,CoreWebView2WebMessageReceivedEventArgs e){
  try{
   // WebMessageAsJson works for every message shape; TryGetWebMessageAsString
   // returns null for objects, which silently dropped every UI action before.
   string raw=e.WebMessageAsJson;
   if(String.IsNullOrEmpty(raw))return;
   Dictionary<string,object> m;
   try{m=json.DeserializeObject(raw) as Dictionary<string,object>;}catch(Exception ex){Trace("WEB bad message: "+ex.Message+" raw="+raw);return;}
   if(m==null)return;
   object v;m.TryGetValue("value",out v);
   string type=m.ContainsKey("type")?(m["type"] as string):"";
   switch(type){
    case "ui": {
      // Page reports its CSS viewport; make the window match the strip size.
      var d=v as Dictionary<string,object>;
      if(d==null)break;
      double iw=ToD(d,"w"),ih=ToD(d,"h"),dpr=ToD(d,"dpr");
      Trace("WEB ui iw="+iw+" ih="+ih+" dpr="+dpr+" client="+ClientSize+" bounds="+Bounds);
      if(webSized||iw<50||ih<50)break;
      webSized=true;
      if(dpr<=0.1)dpr=1;
      int addW=(int)Math.Round((StripCssWidth-iw)*dpr);
      int addH=(int)Math.Round((StripCssHeight-ih)*dpr);
      if(Math.Abs(addW)>1||Math.Abs(addH)>1){
       Trace("WEB viewport "+iw+"x"+ih+" -> resize "+addW+","+addH);
       var wa=Screen.FromControl(this).WorkingArea;
       int right=Right;
       ClientSize=new Size(ClientSize.Width+addW,ClientSize.Height+addH);
       // Keep the strip anchored to the right edge if it was parked there.
       if(right>=wa.Right-80)Left=wa.Right-Width-18;
      }
      break;
    }
    case "layout": {
      var d=v as Dictionary<string,object>;if(d==null)break;
      double rx=ToD(d,"rx"),ry=ToD(d,"ry");
      UI(delegate{ApplyLayout(rx,ry,true);WebPush();});
      break;
    }
    case "resetLayout": UI(delegate{ResetLayout();WebPush();}); break;
    case "dragwin": Trace("WEB dragwin"); UI(delegate{try{ReleaseCapture();SendMessage(Handle,0xA1,(IntPtr)2,IntPtr.Zero);Trace("WEB dragwin sent");}catch(Exception ex){Trace("WEB dragwin ex "+ex.Message);}}); break;
    case "minwin": UI(delegate{WindowState=FormWindowState.Minimized;}); break;
    case "closewin": UI(delegate{Close();}); break;
    case "control": UI(delegate{
      if(reverseControl)ReverseAbort(true);
      else if(active)Release();
      else EnterMac();
    }); break;
    case "retry": UI(delegate{
      if(occupied){
       if(MessageBox.Show("原厂共享和正在传输的文件会中断。暂时退出 LinkEngKM 和 SmartData？","切换到 LinkBridge",MessageBoxButtons.YesNo,MessageBoxIcon.Warning)==DialogResult.Yes)
        try{foreach(string n in new[]{"LinkEngKM","SmartData"})foreach(var p in Process.GetProcessesByName(n))using(p){if(p.SessionId==Process.GetCurrentProcess().SessionId)p.Kill();}}catch{}
       return;
      }
      if(ready||busy||file!=null){WebToast("连接仍在使用");return;}
      if(cableOpen)Fail("手动重置连接");
      retryNow.Set();
    }); break;
    case "shortcut": Trace("WEB shortcut requested"); UI(delegate{ShortcutManager();WebPush();}); break;
    case "toggle": {
      var d=v as Dictionary<string,object>;if(d==null)break;
      string key=d.ContainsKey("key")?(d["key"] as string):"";
      bool on=d.ContainsKey("on")&&((bool)d["on"]);
      Trace("WEB toggle "+key+"="+on);
      UI(delegate{
       if(key=="sync")sync.Checked=on;
       else if(key=="fileSync")fileSync.Checked=on;
       else if(key=="edge")edge.Checked=on;
       else if(key=="allowFiles"){
        allowFiles=on;SaveSettings();
        if(!on){Interlocked.Increment(ref generation);grants.Clear();ids.Clear();}
        else if(ready)Data('V');
       }else if(key=="invertWheel"){invertWheel=on;SaveSettings();}
       else return;
       Trace("WEB toggle applied sync="+sync.Checked+" fileSync="+fileSync.Checked+" edge="+edge.Checked+" allowFiles="+allowFiles+" invertWheel="+invertWheel+" ready="+ready);
       WebPush();
      });
      break;
    }
    case "gain": {
      int delta=Convert.ToInt32(v);
      UI(delegate{int n=(int)gain.Value+delta;if(n>=25&&n<=300)gain.Value=n;WebPush();});
      break;
    }
    case "share": UI(delegate{
      using(var dlg=new FolderBrowserDialog(){Description="仅共享选中的文件夹和子目录"})
       if(dlg.ShowDialog()==DialogResult.OK&&Allowed(dlg.SelectedPath,dlg.SelectedPath)){Share(dlg.SelectedPath);WebPush();}
    }); break;
    case "unshare": UI(delegate{Share(null);WebPush();}); break;
    case "up": UI(delegate{if(trail.Count>0)trail.Pop();Browse();}); break;
    case "refresh": UI(Browse); break;
    case "filesel": webSelIndex=Convert.ToInt32(v); break;
    case "fileopen": {
      var d=v as Dictionary<string,object>;if(d==null)break;
      int idx=d.ContainsKey("index")?Convert.ToInt32(d["index"]):-1;
      bool isDir=d.ContainsKey("dir")&&((bool)d["dir"]);
      UI(delegate{
       if(idx<0||idx>=remoteList.Items.Count)return;
       var row=remoteList.Items[idx];int id=(int)row.Tag;
       if(isDir){trail.Push(new KeyValuePair<int,string>(id,row.Text));Browse();}
       else{Data('G',id);Note("请求下载 "+row.Text);}
      });
      break;
    }
    case "download": UI(delegate{
      if(!ready||webSelIndex<0||webSelIndex>=remoteList.Items.Count){Note("请先选择一个文件或文件夹");return;}
      var row=remoteList.Items[webSelIndex];
      Data('G',(int)row.Tag,row.SubItems[1].Text=="文件夹"?1:0);Note("请求下载 "+row.Text);
    }); break;
    case "pick": UI(delegate{
      using(var dlg=new OpenFileDialog(){Multiselect=true})if(dlg.ShowDialog()==DialogResult.OK)Files(dlg.FileNames);
    }); break;
    case "dropfiles": {
      var arr=v as object[];if(arr==null)break;
      var paths=new List<string>();foreach(var o in arr)if(o!=null&&o.ToString().Length>0)paths.Add(o.ToString());
      if(paths.Count>0)Files(paths.ToArray());
      break;
    }
    case "taskCancel": {
      int id=0;
      var d=v as Dictionary<string,object>;if(d!=null&&d.ContainsKey("id"))id=Convert.ToInt32(d["id"]);
      if(id>0)CancelTransferTask(id);
      break;
    }
    case "taskRetry": {
      int id=0;
      var d=v as Dictionary<string,object>;if(d!=null&&d.ContainsKey("id"))id=Convert.ToInt32(d["id"]);
      if(id>0)RetryTransferTask(id);
      break;
    }
    case "taskRemove": {
      int id=0;
      var d=v as Dictionary<string,object>;if(d!=null&&d.ContainsKey("id"))id=Convert.ToInt32(d["id"]);
      if(id>0)RemoveTransferTask(id);
      break;
    }
    case "taskClear": ClearFinishedTasks(); break;
    case "copyDiag": UI(delegate{
      try{Clipboard.SetText("LinkBridge LB6 · "+state.Text+" · online="+online+" ready="+ready+" · "+InputSummary()+" 协调端="+(role.PeerV2?(role.IsCoordinator?"本机":"对端"):"旧协议")+" 最近中断="+lastFault+" · "+DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));WebToast("已复制诊断摘要");}catch{WebToast("剪贴板忙，无法复制");}
    }); break;
    case "openLog": UI(delegate{
      try{string d=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LinkBridge");Directory.CreateDirectory(d);System.Diagnostics.Process.Start("explorer.exe","\""+d+"\"");}catch(Exception ex){WebToast(ex.Message);}
    }); break;
    case "openInbox": UI(UiOpenInbox); break;
   }
  }catch(Exception ex){Trace("WEB message exception: "+ex);}
 }
 static double ToD(Dictionary<string,object> d,string key){
  object o;if(d==null||!d.TryGetValue(key,out o)||o==null)return 0;
  try{return Convert.ToDouble(o);}catch{return 0;}
 }

 void WebPush(){
  if(!webLoaded||web==null||IsDisposed)return;
  if(Environment.GetEnvironmentVariable("LB_MOCK")=="1")return; // UI preview mode
  try{
   string peerLabel=role.PeerName.Length>0?role.PeerName:"对端";
   string flow;string direction="toPeer";
   bool connected=false,selfActive=false,peerActive=false;
   if(role.PeerV2){
    if(role.Phase==LinkPhase.Requesting)flow=role.Direction==LinkDirection.ToPeer?("正在请求控制 "+peerLabel):("等待 "+peerLabel+" 确认接管");
    else if(reverseControl)flow=peerLabel+" 键鼠 → 本机";
    else if(active)flow="本机键鼠 → "+peerLabel;
    else flow=ready?"对等连接 · F9 请求控制":"等待对端";
   }else{
    flow=reverseControl?"对端键鼠 → 本机":active?"本机键鼠 → 对端":ready?"USB 已连接 · F9 切换":"等待对端";
   }
   if(reverseControl){direction="toSelf";connected=true;peerActive=true;}
   else if(active){direction="toPeer";connected=true;selfActive=true;}
   else if(ready)connected=true;
   string control=active||reverseControl?"收回控制":role.Phase==LinkPhase.Requesting?"等待确认":"请求控制对端";
   string capKey=reverseControl?"对端 → 本机":active?"本机 → 对端":"未接管";
   bool enable=ready&&!busy&&role.Phase!=LinkPhase.Requesting&&!recovering;
   string keymap=nativeMode?"Mac 原生":(bindings.Count>0?("Windows 习惯 · "+bindings.Count+" 条自定义"):"Windows 习惯");
   var stateObj=new Dictionary<string,object>{
    {"state",state.Text},
    {"online",online},{"ready",ready},{"cable",cableOpen},
    {"recovering",recovering},{"occupied",occupied},
    {"selfName",Environment.MachineName},{"peerName",ready?peerLabel:"对端"},
    {"peerRole",ready?(role.PeerV2?"对等设备":"旧协议设备"):"等待发现"},
    {"peerV2",role.PeerV2},{"selfActive",selfActive},{"peerActive",peerActive},
    {"connected",connected},{"direction",direction},{"flowLabel",flow},
    {"controlText",control},{"controlEnabled",enable},{"give",active||reverseControl},
    {"capKey",capKey},{"capFile",ready?"双向对等":"等待连接"},
    {"gain",(int)gain.Value},
    {"sync",sync.Checked},{"fileSync",fileSync.Checked},{"edge",edge.Checked},
    {"allowFiles",allowFiles},{"invertWheel",invertWheel},
    {"sharePath",sharedLabel.Text},{"sharing",root!=null},{"shareActive",root!=null&&allowFiles},
    {"peerAuthorized",permitted},{"peerFileClip",peerFiles},
    {"diagState",diagStateText()},
    {"diagLink","USB 链路："+cableLink+"  ·  物理接口由线材决定（Type-C / USB-A 软件不可区分）"},
    {"diagProto",role.PeerV2?"LB6 · 对等心跳 v2":"LB5 · 兼容协议"},
    {"coord",role.PeerV2?(role.IsCoordinator?"本机":"对端"):"旧协议"},
    {"fault",lastFault.Length==0?"本次运行暂无中断":"最近中断  "+lastFault},
    {"inputSummary",InputSummary()},
    {"retryCount",retryCount},
    {"keymap",keymap},{"keymapCount",bindings.Count},{"nativeMode",nativeMode},{"trashDefault",trash},
    {"relX",Math.Round(relX,3)},{"relY",Math.Round(relY,3)},
    {"busy",busy},{"transferring",busy||file!=null},
    {"tasks",TaskSnapshots()}
   };
   WebPost("__state",stateObj);
   WebPushFiles();
  }catch(Exception ex){Trace("WEB push exception: "+ex.Message);}
 }
 string diagStateText(){
  if(cableOpen&&online&&ready)return "状态：已连接 · 双通道就绪";
  if(cableOpen&&online)return "状态：键鼠通道已连接，文件通道检查中";
  if(cableOpen)return "状态：已检测到对拷线，等待对端";
  return "状态：正在检测对拷线";
 }
 void WebPushFiles(){
  var list=new List<Dictionary<string,object>>();
  foreach(ListViewItem it in remoteList.Items)
   list.Add(new Dictionary<string,object>{{"name",it.Text},{"dir",it.SubItems.Count>1&&it.SubItems[1].Text=="文件夹"},{"size",it.SubItems.Count>1?it.SubItems[1].Text:""}});
  string path=ready?location.Text:"等待对端连接";
  WebPost("__files",new Dictionary<string,object>{{"list",list},{"path",path}});
 }
}
