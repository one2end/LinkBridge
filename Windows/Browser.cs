using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Text;
using System.Collections.Generic;
using System.Threading;
using System.Diagnostics;

partial class Bridge {
 sealed class Toast:Form {
  protected override bool ShowWithoutActivation{get{return true;}}
  protected override CreateParams CreateParams{
   get{var cp=base.CreateParams;cp.ExStyle|=0x08000000|0x80|0x20;return cp;}
  }
  readonly Label line=new Label(){Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleCenter,AutoEllipsis=true};
  readonly System.Windows.Forms.Timer hideTimer=new System.Windows.Forms.Timer(){Interval=1700};
  public Toast(){
   FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;TopMost=true;
   StartPosition=FormStartPosition.Manual;Size=new Size(390,48);
   BackColor=Color.FromArgb(24,48,57);ForeColor=Color.White;Opacity=.94;
   UiRound(this,12);Controls.Add(line);hideTimer.Tick+=delegate{hideTimer.Stop();Hide();};
   Disposed+=delegate{hideTimer.Dispose();};
  }
  public void Notify(string text,int duration=1700,bool warning=false){
   hideTimer.Interval=duration;
   BackColor=warning?Color.FromArgb(138,63,18):Color.FromArgb(24,48,57);

   var area=Screen.PrimaryScreen.WorkingArea;
   Location=new Point(area.Right-Width-18,area.Top+18);
   line.Text=text;hideTimer.Stop();Show();hideTimer.Start();
  }
 }
 Toast toast;
 const string DataOps="CFDEALJNGVUTOZ[]";
 readonly ListView remoteList=new ListView();
 readonly Label location=new Label(),sharedLabel=new Label(),progressText=new Label();
 readonly ProgressBar meter=new ProgressBar();
 readonly CheckBox tips=new CheckBox();
 readonly Stack<KeyValuePair<int,string>> trail=new Stack<KeyValuePair<int,string>>();
 readonly Dictionary<int,string> grants=new Dictionary<int,string>();
 readonly Dictionary<string,int> ids=new Dictionary<string,int>(StringComparer.Ordinal);
 int nextId=1,request;
 volatile string root;
 volatile bool occupied;
 volatile bool cableOpen;
 volatile bool cancelSend,ready;
 bool announced;
 string prefs=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LinkBridge");
 static bool Allowed(string baseDir,string path){
  if(String.IsNullOrEmpty(baseDir)||String.IsNullOrEmpty(path))return false;
  try{
   for(string p=path;p!=null;p=Path.GetDirectoryName(p)){
    var a=File.GetAttributes(p);
    if((a&FileAttributes.ReparsePoint)!=0)return false;
    if(p==baseDir)return true;
    if((a&(FileAttributes.Hidden|FileAttributes.System))!=0||Path.GetFileName(p).StartsWith(".")||p.EndsWith(".part",StringComparison.OrdinalIgnoreCase))return false;
   }
  }catch(Exception){}
  return false;
 }
 int Grant(string path){
  int id;
  if(!ids.TryGetValue(path,out id)){id=nextId++;grants[id]=path;ids[path]=id;}
  return id;
 }
 string Resolve(int id){
  string path=root;
  if(id!=0&&!grants.TryGetValue(id,out path))return null;
  return Allowed(root,path)?path:null;
 }
 void Share(string folder){
  Interlocked.Increment(ref generation);
  grants.Clear();ids.Clear();root=folder;
  sharedLabel.Text=folder==null?"本机未共享目录":"本机共享   "+folder;
  if(ready)Data('V');
 }
 void Data(char op,int x=0,int y=0){
  if(!online)return;
  Work(delegate{try{Queue(Frame(op,x,y));}catch(IOException){}});
 }
 void Serve(int id,int seq){
  string dir=Resolve(id),scope=root;
  if(dir==null||!Directory.Exists(dir)){Data('N',-1,seq);return;}
  Work(delegate{
   try{
    int count=0;
    foreach(string p in Directory.EnumerateFileSystemEntries(dir)){
     if(!online||scope!=root)return;
     if(!Allowed(scope,p))continue;
     long size=Directory.Exists(p)?-1:new FileInfo(p).Length;
     byte[] name=Encoding.UTF8.GetBytes(Path.GetFileName(p));
     if(name.Length>1000)continue;
     int item=0;
     Invoke((Action)delegate{if(scope==root)item=Grant(p);});
     if(item==0)return;
     byte[] data=new byte[name.Length+8];
     BitConverter.GetBytes(size).CopyTo(data,0);name.CopyTo(data,8);
     Queue(Frame('J',item,seq,data));
     if(++count==5000){Queue(Frame('N',1,seq));return;}
    }
    Queue(Frame('N',0,seq));
   }catch(Exception){Data('N',-2,seq);}
  });
 }
 void Browse(){
  remoteList.Items.Clear();request++;
  if(!ready){location.Text="等待 Mac 连接";return;}
  location.Text="正在读取 Mac…";Data('L',trail.Count==0?0:trail.Peek().Key,request);
 }
 void OpenSelected(){
  if(!ready||remoteList.SelectedItems.Count==0)return;
  var row=remoteList.SelectedItems[0];int id=(int)row.Tag;
  if(row.SubItems[1].Text=="文件夹"){trail.Push(new KeyValuePair<int,string>(id,row.Text));Browse();}
  else{Data('G',id);Note("请求下载 "+row.Text);}
 }
 void BrowserFrame(char op,int x,int y,byte[] b,int len){
  if(op=='T'){
   // Mac echoes a Windows T with (Windows id, Mac id); a Windows peer sends
   // its own T with (peer id, our id). Accept either orientation. On the OTi
   // Windows↔Windows path, echo the first accepted T once (like the Mac does),
   // so the peer cannot be left waiting if it became ready before its own T
   // was fetched. Further T frames are ignored to avoid an echo loop.
   if((x==nonce&&y==peer)||(x==peer&&y==nonce)){
    bool first=!ready;ready=true;Trace("T ready first="+first+" echo="+(len>0)+" x="+x+" y="+y+" nonce="+nonce+" peer="+peer);
    // Requests have len=0 and echoes carry a 1-byte marker. On OTi Windows,
    // answer every request even when already ready; this is what lets a peer
    // that restarted its session finish the T handshake while we stay up.
    if(otiCable&&cableLink=="OTi 2213"&&len==0){SendOtiTEcho();Trace("T echo queued local="+nonce+" peer="+peer);}
   }
   return;
  }
  if(op=='U'){MarkActiveReceive("canceled","发送方已中止");Cleanup();incoming.Clear();Note("传输已中止，保留已校验的文件");return;}
  if(op=='J'&&len<9)return;
  long size=op=='J'?BitConverter.ToInt64(b,16):0;
  string name=op=='J'?Encoding.UTF8.GetString(b,24,len-8):"";
  UI(delegate{
   if(!online)return;
   switch(op){
    case 'L':
     if(!allowFiles){Data('N',-1,y);break;}
     Serve(x,y);break;
    case 'G':
     var p=Resolve(x);
     if(!allowFiles||x<=0||p==null||(!File.Exists(p)&&!(y==1&&Directory.Exists(p)))||busy){Data('N',-3);break;}
     Files(new[]{p},root);break;
    case 'V':trail.Clear();Browse();break;
    case 'J':
     if(y==request&&remoteList.Items.Count<5000)
      remoteList.Items.Add(new ListViewItem(new[]{name,size<0?"文件夹":size.ToString("N0")+" B"}){Tag=x});
     break;
    case 'N':
     if(x==-3){info.Text="对方忙或文件不可用，请刷新后重试";return;}
     if(y!=request)return;
     location.Text=x<0?"Mac 未共享或目录不可访问":("Mac  /  "+(trail.Count==0?"共享目录":trail.Peek().Value)+"    ·    "+remoteList.Items.Count+" 项"+(x==1?"（仅前 5000 项）":""));
     break;
   }
  });
 }
 long progTicks,progBytes;double progRate;string progTitle="";
 static string RateText(double bps){
  if(bps>=1024*1024)return (bps/(1024*1024)).ToString("0.0")+" MB/s";
  if(bps>=1024)return (bps/1024).ToString("0")+" KB/s";
  return ((int)bps)+" B/s";
 }
 static string EtaText(double seconds){
  if(seconds<1)return "<1s";
  if(seconds<60)return ((int)Math.Ceiling(seconds))+"s";
  return ((int)(seconds/60))+"m "+((int)(seconds%60))+"s";
 }
void Progress(string title,long done,long total){
 int percent=total==0?100:(int)Math.Min(100,100.0*done/total);
 long now=Stopwatch.GetTimestamp();
 if(progTicks==0||title!=progTitle||done<progBytes){progTicks=now;progBytes=done;progRate=0;progTitle=title;}
 double sec=(now-progTicks)/(double)Stopwatch.Frequency;
 if(sec>=0.25){
  double inst=(done-progBytes)/sec;
  progRate=progRate<=0?inst:progRate*0.7+inst*0.3;
  progTicks=now;progBytes=done;
 }
 string extra="";
 if(progRate>512){
  extra=" · "+RateText(progRate);
  if(total>0&&progRate>1&&done<total)extra+=" · 剩余 "+EtaText((total-done)/progRate);
 }
 TaskProgress(title=="接收",done,total,progRate,percent);
 UI(delegate{meter.Value=percent;progressText.Text=title+"  "+percent+"%"+extra;});
}
 Button ActionButton(string title,int x,int y,int width,Action click){
  Button button=new Button(){Text=title,FlatStyle=FlatStyle.System};
  button.SetBounds(x,y,width,32);button.Click+=delegate{click();};Controls.Add(button);return button;
 }
 void BrowserUI(){
  Text="LinkBridge   /   Windows  →  Mac";ClientSize=new Size(690,645);
  FormBorderStyle=FormBorderStyle.FixedSingle;MaximizeBox=false;BackColor=Color.White;
  state.SetBounds(22,15,490,35);state.Font=new Font(Font.FontFamily,14,FontStyle.Bold);
  state.ForeColor=Color.FromArgb(15,95,105);state.Text="正在检测 USB 对拷线…";
  tips.Text="操作提示";tips.SetBounds(542,16,125,30);
  tips.Checked=!File.Exists(Path.Combine(prefs,"quiet"));
  tips.CheckedChanged+=delegate{
   info.Visible=tips.Checked;
   if(!tips.Checked&&toast!=null)toast.Hide();
   try{Directory.CreateDirectory(prefs);string p=Path.Combine(prefs,"quiet");if(tips.Checked)File.Delete(p);else File.WriteAllText(p,"1");}catch(IOException){}
  };
  info.Visible=tips.Checked;info.SetBounds(22,590,645,48);info.AutoEllipsis=true;
  edge.Checked=true;
  Button retry=null;
  retry=ActionButton("重新连接",532,52,130,delegate{
   if(occupied){
    if(MessageBox.Show("原厂共享和正在传输的文件会中断。暂时退出 LinkEngKM 和 SmartData？","切换到 LinkBridge",MessageBoxButtons.YesNo,MessageBoxIcon.Warning)!=DialogResult.Yes)return;
    try{
     foreach(string processName in new[]{"LinkEngKM","SmartData"})
      foreach(var proc in System.Diagnostics.Process.GetProcessesByName(processName))
       using(proc){if(proc.SessionId==System.Diagnostics.Process.GetCurrentProcess().SessionId)proc.Kill();}
    }catch(Exception e){MessageBox.Show(e.Message);}
    return;
   }
   if(ready||busy||file!=null){Note("连接仍在使用");return;}
   Release();Application.Restart();
  });
  var indicator=new System.Windows.Forms.Timer(){Interval=400};
  indicator.Tick+=delegate{retry.Text=occupied?"退出原厂共享":"重新连接";retry.Enabled=!ready;};
  indicator.Start();FormClosed+=delegate{indicator.Dispose();if(toast!=null)toast.Dispose();};
  ActionButton("打开收件箱",532,90,130,delegate{Directory.CreateDirectory(inbox);System.Diagnostics.Process.Start("explorer.exe","\""+inbox+"\"");});
  ActionButton("取消发送",532,139,130,delegate{if(busy)cancelSend=true;});
  meter.SetBounds(22,192,474,10);progressText.SetBounds(528,182,150,28);
  sharedLabel.SetBounds(22,215,370,31);sharedLabel.AutoEllipsis=true;sharedLabel.Text="本机未共享目录";
  ActionButton("选择共享目录",400,211,137,delegate{
   using(var dlg=new FolderBrowserDialog(){Description="仅共享选中的文件夹和子目录"}){
    if(dlg.ShowDialog()==DialogResult.OK&&Allowed(dlg.SelectedPath,dlg.SelectedPath))Share(dlg.SelectedPath);
   }
  });
  ActionButton("停止共享",543,211,119,delegate{Share(null);});
  location.SetBounds(22,278,330,30);location.AutoEllipsis=true;location.Text="等待 Mac 连接";
  ActionButton("上一级",355,271,91,delegate{if(trail.Count>0)trail.Pop();Browse();});
  ActionButton("刷新",452,271,80,Browse);
  ActionButton("下载所选",538,271,124,delegate{
   if(!ready||remoteList.SelectedItems.Count==0){Note("请先选择一个文件或文件夹");return;}
   var row=remoteList.SelectedItems[0];
   Data('G',(int)row.Tag,row.SubItems[1].Text=="文件夹"?1:0);Note("请求下载 "+row.Text);
  });
  remoteList.SetBounds(22,312,640,262);remoteList.View=View.Details;remoteList.FullRowSelect=true;
  remoteList.HideSelection=false;remoteList.MultiSelect=false;remoteList.Sorting=SortOrder.Ascending;
  remoteList.Columns.Add("Mac 文件 · 双击进入目录或下载",440);remoteList.Columns.Add("类型 / 大小",165);
  remoteList.ItemActivate+=delegate{OpenSelected();};
  Controls.AddRange(new Control[]{tips,sharedLabel,location,remoteList,meter,progressText});
 }
}
