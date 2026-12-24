using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;
using System.Windows.Forms;

// Peer-first layout: device cards, explicit direction, capability rows.
// Only reorganises existing controls; no new product capability is added.
partial class Bridge {
 static Color UiBg{get{return UiTokens.IsDark?Color.FromArgb(22,25,32):Color.FromArgb(244,246,250);}}
 static Color UiCard{get{return UiTokens.IsDark?Color.FromArgb(32,36,45):Color.White;}}
 static Color UiText{get{return UiTokens.IsDark?Color.FromArgb(238,242,250):Color.FromArgb(26,36,54);}}
 static Color UiMuted{get{return UiTokens.IsDark?Color.FromArgb(172,181,199):Color.FromArgb(91,105,125);}}
 static Color UiAccent{get{return UiTokens.IsDark?Color.FromArgb(144,182,255):UiPrimary;}}
 static Color UiAccentSoft(){return UiTokens.IsDark?Color.FromArgb(36,54,82):Color.FromArgb(228,239,255);}
 static Color UiAccentStrong{get{return UiTokens.ColorAccentEmphasis;}}
 static Color UiBorder{get{return UiTokens.IsDark?Color.FromArgb(51,58,71):Color.FromArgb(226,231,239);}}
 static Color UiSoft{get{return UiTokens.IsDark?Color.FromArgb(46,52,65):Color.FromArgb(239,243,249);}}
 static Color UiSoftHover{get{return UiTokens.IsDark?Color.FromArgb(56,65,83):Color.FromArgb(225,234,248);}}
 static Color UiAmber{get{return UiTokens.ColorAttentionFg;}}
 static Color UiGreen{get{return UiTokens.ColorSuccessFg;}}
 static Color UiDanger{get{return UiTokens.ColorDangerFg;}}
 static Color UiPrimary{get{return Color.FromArgb(37,99,215);}}
 static Color UiPrimaryHover{get{return Color.FromArgb(27,78,184);}}
 static Color UiFocus{get{return UiTokens.ColorFocusRing;}}
 static Color UiSidebar{get{return UiCard;}}
 static Color UiSidebarFg{get{return UiText;}}
 static Color UiSidebarMuted{get{return UiMuted;}}
 static Color UiSidebarActive{get{return UiTokens.IsDark?Color.FromArgb(36,54,82):Color.FromArgb(228,239,255);}}
 static Color UiSidebarBorder{get{return UiBorder;}}
 static Color UiOnEmphasis{get{return UiTokens.ColorFgOnEmphasis;}}
 static int Snap(int v){return ((v+2)/4)*4;}
 static Font UiFont(float size,FontStyle style=FontStyle.Regular){
  float px=size>=16?UiTokens.H1Px:size>=13?UiTokens.H2Px:size>=11?UiTokens.H3Px:size>=9.4f?UiTokens.BodyPx:UiTokens.CaptionPx;
  return new Font(UiTokens.FontFamily,px,style,GraphicsUnit.Pixel);
 }
 static GraphicsPath UiRoundPath(Rectangle r,int radius){
  var p=new GraphicsPath();int d=radius*2;
  if(d<=0||r.Width<=d||r.Height<=d){p.AddRectangle(r);return p;}
  p.AddArc(r.X,r.Y,d,d,180,90);p.AddArc(r.Right-d,r.Y,d,d,270,90);
  p.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);p.AddArc(r.X,r.Bottom-d,d,d,90,90);p.CloseFigure();return p;
 }
 static void UiRound(Control c,int radius){
  Action apply=delegate{
   if(c.Width<=0||c.Height<=0)return;
   using(var path=UiRoundPath(new Rectangle(0,0,c.Width,c.Height),radius))c.Region=new Region(path);
  };
  apply();c.SizeChanged+=delegate{apply();};
 }
 Label roleBadge=new Label(),directionLabel=new Label(),keyStatus=new Label(),fileStatus=new Label(),peerRole=new Label();
 Button controlButton;
 Panel relCanvas;
 int animPhase;

 public void DumpUi(){
  var sb=new StringBuilder();
  DumpControl(this,sb,0);
  File.WriteAllText(Path.Combine(Application.StartupPath,"ui-dump.txt"),sb.ToString());
 }
 void DumpControl(Control c,StringBuilder sb,int depth){
  sb.Append(new string(' ',depth*2)).Append(c.GetType().Name).Append(" text=\"").Append(c.Text).Append("\" bounds=").Append(c.Bounds).Append(" visible=").Append(c.Visible).Append(" fore=").Append(c.ForeColor.ToArgb().ToString("X8")).Append(" back=").Append(c.BackColor.ToArgb().ToString("X8")).Append("\n");
  foreach(Control child in c.Controls)DumpControl(child,sb,depth+1);
 }
 Label UiLabel(string text,int x,int y,int w,int h,float size,FontStyle style,Color color){
  var l=new Label(){Text=text,AutoEllipsis=true,BackColor=Color.Transparent,ForeColor=color,Font=UiFont(size,style),UseMnemonic=false};
  l.SetBounds(Snap(x),Snap(y),Snap(w),Snap(h));return l;
 }
 Panel UiCardPanel(int x,int y,int w,int h){
  var p=new Panel(){BackColor=UiCard};
  p.SetBounds(Snap(x),Snap(y),Snap(w),Snap(h));
  p.Paint+=delegate(object s,PaintEventArgs e){
   e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
   using(var pen=new Pen(UiBorder))using(var path=UiRoundPath(new Rectangle(0,0,p.Width-1,p.Height-1),12))e.Graphics.DrawPath(pen,path);
  };
  UiRound(p,12);
  return p;
 }
 Button UiButton(string text,int x,int y,int w,int h,bool primary,Action click){
  var b=new Button(){Text=text,FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand};
  b.FlatAppearance.BorderSize=1;
  Color normal=primary?UiPrimary:UiSoft;Color hover=primary?UiPrimaryHover:UiSoftHover;
  b.BackColor=normal;b.ForeColor=primary?UiOnEmphasis:UiText;b.FlatAppearance.BorderColor=normal;
  b.Font=UiFont(9.5f,primary?FontStyle.Bold:FontStyle.Regular);
  b.SetBounds(Snap(x),Snap(y),Snap(w),Snap(h));b.Click+=delegate{click();};
  b.MouseEnter+=delegate{b.BackColor=hover;b.FlatAppearance.BorderColor=hover;};
  b.MouseLeave+=delegate{b.BackColor=normal;b.FlatAppearance.BorderColor=b.Focused?UiFocus:normal;};
  b.Enter+=delegate{b.FlatAppearance.BorderColor=UiFocus;};
  b.Leave+=delegate{b.FlatAppearance.BorderColor=normal;};
  UiRound(b,8);
  return b;
 }
 void UiOpenInbox(){
  try{Directory.CreateDirectory(inbox);Process.Start("explorer.exe","\""+inbox+"\"");}catch(Exception e){Note("无法打开收件箱："+e.Message);}
 }

 void ProductUI(Button drop,Label speed){
  Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
  try{if(File.Exists(KeyFile)){
   var lines=File.ReadAllLines(KeyFile);nativeMode=lines[0]=="1";trash=lines[1]=="1";
   for(int i=2;i<lines.Length;i++){var pair=lines[i].Split(' ');bindings[int.Parse(pair[0])]=int.Parse(pair[1]);}
  }}catch(Exception){bindings.Clear();nativeMode=false;trash=true;}
  Text="LinkBridge";BackColor=UiBg;ForeColor=UiText;Font=UiFont(10);
  FormBorderStyle=FormBorderStyle.Sizable;MaximizeBox=true;MinimizeBox=true;
  ClientSize=new Size(1012,720);MinimumSize=Size;
  Controls.Clear();DoubleBuffered=true;

  var sidebar=new Panel(){Dock=DockStyle.Left,Width=224,BackColor=UiSidebar};Controls.Add(sidebar);
  var content=new Panel(){Dock=DockStyle.Fill,BackColor=UiBg};Controls.Add(content);content.BringToFront();

  var logo=new PictureBox(){Image=Icon.ToBitmap(),SizeMode=PictureBoxSizeMode.Zoom};
  logo.SetBounds(24,24,44,44);sidebar.Controls.Add(logo);
  var brand=new Label(){Text="LinkBridge",ForeColor=UiSidebarFg,BackColor=UiSidebar,Font=UiFont(14.5f,FontStyle.Bold),AutoSize=false,UseMnemonic=false};
  brand.SetBounds(76,20,144,36);sidebar.Controls.Add(brand);
  sidebar.Controls.Add(UiLabel("对等连接",77,53,130,22,9,FontStyle.Regular,UiSidebarMuted));
  var rule=new Panel(){BackColor=UiSidebarBorder};rule.SetBounds(20,92,180,1);sidebar.Controls.Add(rule);

  Panel[] pages=new Panel[3];
  string[] titles={"设备","文件","诊断"};
  string[] subs={
   "两台电脑地位相同；键鼠控制权按需请求、确认和收回。",
   "双向浏览、发送文件；拖放和剪贴板保持对等。",
   "链路状态、组件版本与诊断入口。"
  };
  int selectedPage=0;
  var nav=new Button[3];
  for(int i=0;i<3;i++){
   int idx=i;
   var b=new Button(){Text=titles[i],FlatStyle=FlatStyle.Flat,TextAlign=ContentAlignment.MiddleLeft,Cursor=Cursors.Hand};
   b.FlatAppearance.BorderSize=0;b.SetBounds(14,112+i*52,196,44);
   b.Padding=new Padding(46,0,0,0);UiRound(b,10);b.Font=UiFont(10,FontStyle.Regular);
   b.BackColor=UiSidebar;b.ForeColor=UiSidebarMuted;
   b.Paint+=delegate(object sender,PaintEventArgs ev){
    string[] symbols={"\uE80F","\uE8B7","\uE9D9"};
    using(var iconFont=new Font("Segoe MDL2 Assets",18,GraphicsUnit.Pixel))
     TextRenderer.DrawText(ev.Graphics,symbols[idx],iconFont,new Rectangle(12,0,28,b.Height),b.ForeColor,TextFormatFlags.VerticalCenter|TextFormatFlags.HorizontalCenter);
   };
   b.Click+=delegate{
    selectedPage=idx;
    for(int j=0;j<pages.Length;j++)pages[j].Visible=(j==idx);
    for(int j=0;j<nav.Length;j++){
     nav[j].BackColor=j==idx?UiSidebarActive:UiSidebar;
     nav[j].ForeColor=j==idx?UiAccent:UiSidebarMuted;
    }
   };
   b.MouseEnter+=delegate{if(idx!=selectedPage)b.BackColor=UiSoft;};
   b.MouseLeave+=delegate{if(idx!=selectedPage)b.BackColor=UiSidebar;};
   sidebar.Controls.Add(b);nav[i]=b;
   pages[i]=new Panel(){BackColor=UiBg};
   pages[i].SetBounds(0,0,788,680);pages[i].Anchor=AnchorStyles.Top|AnchorStyles.Left;
   pages[i].Visible=false;content.Controls.Add(pages[i]);
   pages[i].Controls.Add(UiLabel(titles[i],32,20,440,36,17,FontStyle.Bold,UiText));
   pages[i].Controls.Add(UiLabel(subs[i],32,56,700,24,9.5f,FontStyle.Regular,UiMuted));
  }

  tips.Text="显示操作提示";tips.FlatStyle=FlatStyle.Flat;tips.ForeColor=UiSidebarFg;
  tips.BackColor=UiSidebar;tips.Font=UiFont(9);tips.SetBounds(24,612,176,28);
  sidebar.Controls.Add(tips);
  sidebar.Controls.Add(UiLabel("USB 直连",24,650,180,22,8.5f,FontStyle.Regular,UiSidebarMuted));
  var linkLabel=UiLabel("Windows  ·  USB 链路检测中",24,672,190,22,8.5f,FontStyle.Regular,UiSidebarMuted);
  sidebar.Controls.Add(linkLabel);

  // ---------------- Device page: relationship canvas ----------------
  var ov=pages[0];
  var devices=UiCardPanel(32,96,724,300);ov.Controls.Add(devices);
  relCanvas=new Panel(){BackColor=Color.Transparent,Dock=DockStyle.Fill};devices.Controls.Add(relCanvas);
  state.Parent=relCanvas;state.SetBounds(24,18,470,36);
  state.Font=UiFont(15,FontStyle.Bold);state.ForeColor=UiAccent;state.BackColor=Color.Transparent;state.Text="正在检测对拷线…";
  Button retry=UiButton("立即重试",566,16,140,34,false,delegate{});
  relCanvas.Controls.Add(retry);
  roleBadge=UiLabel("协议协商中",520,52,186,22,9,FontStyle.Regular,UiMuted);
  roleBadge.TextAlign=ContentAlignment.MiddleRight;relCanvas.Controls.Add(roleBadge);
  relCanvas.Controls.Add(UiLabel("本机",96,152,204,28,15,FontStyle.Bold,UiText));
  relCanvas.Controls.Add(UiLabel(Environment.MachineName,96,182,202,22,10,FontStyle.Regular,UiMuted));
  var localStatus=UiLabel("正在检测对拷线",96,212,232,22,9,FontStyle.Regular,UiMuted);
  relCanvas.Controls.Add(localStatus);
  relCanvas.Controls.Add(UiLabel("对端",500,152,192,28,15,FontStyle.Bold,UiText));
  peerRole=UiLabel("等待发现",500,182,210,22,10,FontStyle.Regular,UiMuted);
  relCanvas.Controls.Add(peerRole);
  var peerStatus=UiLabel("等待连接",500,212,214,22,9,FontStyle.Regular,UiMuted);
  relCanvas.Controls.Add(peerStatus);
  relCanvas.Paint+=delegate(object sender,PaintEventArgs ev){
   var g=ev.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
   using(var hairline=new Pen(UiBorder))g.DrawLine(hairline,24,82,700,82);
   // connection arc between the two device tiles
   Color lineColor=ready?UiGreen:UiMuted;
   using(var pathPen=new Pen(lineColor,2.5f)){
    pathPen.DashStyle=ready?DashStyle.Solid:DashStyle.Dot;
    g.DrawBezier(pathPen,296,176,360,120,418,120,482,176);
   }
   // flowing pulse dot along the arc (only when a control direction is active)
   if(active||reverseControl){
    float t=(animPhase%60)/60f;
    if(reverseControl)t=1-t;
    float u=1-t;
    float x=u*u*u*296+3*u*u*t*360+3*u*t*t*418+t*t*t*482;
    float y=u*u*u*176+3*u*u*t*120+3*u*t*t*120+t*t*t*176;
    using(var glow=new SolidBrush(UiAccent))g.FillEllipse(glow,x-6,y-6,12,12);
   }
   foreach(int x in new[]{24,428}){
    bool hi=(x==24&&active)||(x==428&&reverseControl);
    using(var fill=new SolidBrush(hi?UiAccentSoft():UiSidebarActive))
    using(var tile=UiRoundPath(new Rectangle(x,116,72,72),16))g.FillPath(fill,tile);
    using(var line=new Pen(hi?UiAccent:UiMuted,2)){
     using(var screen=UiRoundPath(new Rectangle(x+16,136,40,26),4))g.DrawPath(line,screen);
     if(x==24){g.DrawLine(line,x+36,162,x+36,169);g.DrawLine(line,x+26,169,x+46,169);}
     else g.DrawLine(line,x+14,169,x+58,169);
    }
   }
  };
  directionLabel=UiLabel("等待对端",32,408,540,36,14,FontStyle.Bold,UiAccent);ov.Controls.Add(directionLabel);
  controlButton=UiButton("请求控制对端",588,404,168,44,true,delegate{
   if(reverseControl){ReverseAbort(true);return;}
   if(active){Release();return;}
   EnterMac();
  });
  ov.Controls.Add(controlButton);

  var cap=UiCardPanel(32,456,724,148);ov.Controls.Add(cap);
  cap.Controls.Add(UiLabel("能力与共享",20,10,200,22,11,FontStyle.Bold,UiText));
  keyStatus=UiLabel("键鼠  未接管",20,38,220,22,9.5f,FontStyle.Regular,UiText);cap.Controls.Add(keyStatus);
  fileStatus=UiLabel("文件  双向对等",20,64,220,22,9.5f,FontStyle.Regular,UiText);cap.Controls.Add(fileStatus);
  sync.Text="剪贴板文本";sync.Checked=true;sync.SetBounds(258,34,150,26);sync.Font=UiFont(9.5f);sync.ForeColor=UiText;sync.BackColor=UiCard;cap.Controls.Add(sync);
  fileSync.Text="文件剪贴板";fileSync.SetBounds(418,34,150,26);fileSync.Font=UiFont(9.5f);fileSync.ForeColor=UiText;fileSync.BackColor=UiCard;cap.Controls.Add(fileSync);
  edge.Text="边缘进入";edge.SetBounds(258,66,150,26);edge.Font=UiFont(9.5f);edge.ForeColor=UiText;edge.BackColor=UiCard;edge.Checked=true;cap.Controls.Add(edge);
  cap.Controls.Add(UiButton("快捷键",418,64,150,28,false,ShortcutManager));
  speed.SetBounds(20,98,520,24);speed.Font=UiFont(9.5f);speed.ForeColor=UiText;speed.BackColor=Color.Transparent;cap.Controls.Add(speed);
  gain.AutoSize=false;gain.SetBounds(580,96,112,30);gain.Font=UiFont(10);cap.Controls.Add(gain);

  var recent=UiCardPanel(32,612,724,62);ov.Controls.Add(recent);
  recent.Controls.Add(UiLabel("传输进度",16,8,180,20,10,FontStyle.Bold,UiText));
  var cancelButton=UiButton("取消发送",574,6,134,26,false,delegate{if(busy)cancelSend=true;});
  cancelButton.Visible=false;recent.Controls.Add(cancelButton);
  var overviewStatus=UiLabel("暂无传输任务",16,28,514,20,9,FontStyle.Regular,UiMuted);recent.Controls.Add(overviewStatus);
  var transferBar=new ProgressBar(){Minimum=0,Maximum=100,Style=ProgressBarStyle.Continuous};
  transferBar.SetBounds(574,34,134,8);recent.Controls.Add(transferBar);

  // ---------------- File page ----------------
  var fp=pages[1];
  var shareCard=UiCardPanel(32,96,724,96);fp.Controls.Add(shareCard);
  shareCard.Controls.Add(UiLabel("我的共享",20,14,200,24,11,FontStyle.Bold,UiText));
  sharedLabel.SetBounds(20,44,432,28);sharedLabel.AutoEllipsis=true;sharedLabel.Font=UiFont(9.5f,FontStyle.Bold);sharedLabel.ForeColor=UiText;sharedLabel.BackColor=Color.Transparent;sharedLabel.Text="本机未共享目录";
  shareCard.Controls.Add(sharedLabel);
  shareCard.Controls.Add(UiButton("选择共享目录",454,38,138,34,false,delegate{
   using(var dlg=new FolderBrowserDialog(){Description="仅共享选中的文件夹和子目录"}){
    if(dlg.ShowDialog()==DialogResult.OK&&Allowed(dlg.SelectedPath,dlg.SelectedPath))Share(dlg.SelectedPath);
   }
  }));
  shareCard.Controls.Add(UiButton("停止共享",600,38,104,34,false,delegate{Share(null);}));

  var remoteCard=UiCardPanel(32,208,724,456);fp.Controls.Add(remoteCard);
  remoteCard.Controls.Add(UiLabel("对端文件",20,14,160,24,11,FontStyle.Bold,UiText));
  location.SetBounds(20,44,412,28);location.AutoEllipsis=true;location.Font=UiFont(9.5f);location.ForeColor=UiText;location.BackColor=Color.Transparent;location.Text="等待对端连接";
  remoteCard.Controls.Add(location);
  remoteCard.Controls.Add(UiButton("上一级",438,38,72,32,false,delegate{if(trail.Count>0)trail.Pop();Browse();}));
  remoteCard.Controls.Add(UiButton("刷新",518,38,68,32,false,Browse));
  remoteCard.Controls.Add(UiButton("下载所选",594,38,110,32,true,delegate{
   if(!ready||remoteList.SelectedItems.Count==0){Note("请先选择一个文件或文件夹");return;}
   var row=remoteList.SelectedItems[0];
   Data('G',(int)row.Tag,row.SubItems[1].Text=="文件夹"?1:0);Note("请求下载 "+row.Text);
  }));
  remoteList.SetBounds(20,80,684,284);remoteList.View=View.Details;remoteList.FullRowSelect=true;
  remoteList.HideSelection=false;remoteList.MultiSelect=false;remoteList.Sorting=SortOrder.Ascending;
  remoteList.BorderStyle=BorderStyle.None;remoteList.BackColor=UiCard;remoteList.ForeColor=UiText;
  remoteList.Font=UiFont(9.5f);
  remoteList.Columns.Add("名称",490);remoteList.Columns.Add("类型 / 大小",170);
  remoteList.ItemActivate+=delegate{OpenSelected();};
  remoteList.KeyDown+=delegate(object sender,KeyEventArgs e){
   if(e.KeyCode==Keys.F5)Browse();
   else if(e.KeyCode==Keys.Back||(e.Alt&&e.KeyCode==Keys.Up)){
    if(trail.Count>0){trail.Pop();Browse();}
   }else return;
   e.SuppressKeyPress=true;
  };
  remoteCard.Controls.Add(remoteList);
  meter.SetBounds(20,376,412,12);remoteCard.Controls.Add(meter);
  progressText.SetBounds(440,368,264,28);progressText.AutoEllipsis=true;progressText.Font=UiFont(9);progressText.ForeColor=UiMuted;progressText.BackColor=Color.Transparent;remoteCard.Controls.Add(progressText);
  drop.SetBounds(20,404,684,44);drop.Font=UiFont(10,FontStyle.Bold);drop.ForeColor=UiOnEmphasis;drop.BackColor=UiPrimary;drop.FlatStyle=FlatStyle.Flat;drop.FlatAppearance.BorderSize=0;drop.Cursor=Cursors.Hand;
  drop.Text="拖放到这里，或点击选择文件发送到对端";UiRound(drop,9);remoteCard.Controls.Add(drop);

  // ---------------- Diagnostics page ----------------
  var dp=pages[2];
  var diagCard=UiCardPanel(32,96,724,192);dp.Controls.Add(diagCard);
  diagCard.Controls.Add(UiLabel("连接与组件",20,14,260,24,11,FontStyle.Bold,UiText));
  var diagState=UiLabel("状态：等待连接",20,48,680,26,10,FontStyle.Bold,UiAccent);diagCard.Controls.Add(diagState);
  var diagLink=UiLabel("USB 链路：检测中",20,76,680,22,9,FontStyle.Regular,UiMuted);diagCard.Controls.Add(diagLink);
  diagCard.Controls.Add(UiLabel("USB 对拷线：OTI 0EA0:7301 · 接口 5 · 1024 字节帧\n键鼠/心跳通道：08 → 89  ·  数据通道：0A → 8B\n支持键鼠控制、剪贴板同步和文件传输",20,104,680,80,9,FontStyle.Regular,UiMuted));
  var diagTools=UiCardPanel(32,304,724,144);dp.Controls.Add(diagTools);
  diagTools.Controls.Add(UiLabel("诊断工具",20,14,200,24,11,FontStyle.Bold,UiText));
  diagTools.Controls.Add(UiButton("复制诊断摘要",20,48,160,36,false,delegate{
   try{Clipboard.SetText("LinkBridge LB6 · "+state.Text+" · online="+online+" ready="+ready+" · "+InputSummary()+" 协调端="+(role.PeerV2?(role.IsCoordinator?"本机":"对端"):"旧协议")+" 最近中断="+lastFault+" · "+DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));Note("已复制诊断摘要");}catch{Note("剪贴板忙，无法复制");}
  }));
  diagTools.Controls.Add(UiButton("打开日志目录",192,48,150,36,false,delegate{
   try{string d=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LinkBridge");Directory.CreateDirectory(d);Process.Start("explorer.exe","\""+d+"\"");}catch(Exception e){Note(e.Message);}
  }));
  diagTools.Controls.Add(UiButton("打开收件箱",354,48,130,36,false,UiOpenInbox));
  var limits=UiCardPanel(32,464,724,152);dp.Controls.Add(limits);
  limits.Controls.Add(UiLabel("共享与隐私",20,14,300,24,11,FontStyle.Bold,UiText));
  limits.Controls.Add(UiLabel("连接未经身份验证或加密，请仅连接可信设备。\n共享后，对端可以浏览和下载所选目录中的文件。\n使用完毕后，请在「文件」中停止共享。",20,46,680,100,9,FontStyle.Regular,UiMuted));
  var matrix=UiCardPanel(32,624,724,56);dp.Controls.Add(matrix);
  var inputSummary=UiLabel(InputSummary(),24,16,676,24,9,FontStyle.Regular,UiMuted);matrix.Controls.Add(inputSummary);

  // ---------------- Global status bar ----------------
  info.Padding=new Padding(28,0,12,0);info.TextAlign=ContentAlignment.MiddleLeft;info.Parent=content;info.SetBounds(0,680,788,40);info.AutoEllipsis=true;info.BackColor=UiSoft;info.ForeColor=UiMuted;info.Font=UiFont(9);info.Text="";info.Visible=tips.Checked;
  info.Anchor=AnchorStyles.Left|AnchorStyles.Right|AnchorStyles.Bottom;

  // ---------------- Wiring ----------------
  tips.Checked=!File.Exists(Path.Combine(prefs,"quiet"));
  info.Visible=tips.Checked;
  tips.CheckedChanged+=delegate{
   info.Visible=tips.Checked;
   if(!tips.Checked&&toast!=null)toast.Hide();
   try{Directory.CreateDirectory(prefs);string p=Path.Combine(prefs,"quiet");if(tips.Checked)File.Delete(p);else File.WriteAllText(p,"1");}catch(IOException){}
  };
  var history=UiLabel("本次运行暂无中断",20,98,680,36,9,FontStyle.Regular,UiMuted);
  diagTools.Controls.Add(history);
  Action reconnect=delegate{
   if(occupied){
    if(MessageBox.Show("原厂共享和正在传输的文件会中断。暂时退出 LinkEngKM 和 SmartData？","切换到 LinkBridge",MessageBoxButtons.YesNo,MessageBoxIcon.Warning)!=DialogResult.Yes)return;
    try{
     foreach(string processName in new[]{"LinkEngKM","SmartData"})
      foreach(var proc in Process.GetProcessesByName(processName))
       using(proc){if(proc.SessionId==Process.GetCurrentProcess().SessionId)proc.Kill();}
    }catch(Exception e){MessageBox.Show(e.Message);}
    return;
   }
   if(ready||busy||file!=null){Note("连接仍在使用");return;}
   if(cableOpen)Fail("手动重置连接");
   retryNow.Set();
  };
  retry.Click+=delegate{reconnect();};
  bool paintedReady=false;
  var uiTimer=new Timer(){Interval=120};
  uiTimer.Tick+=delegate{
   if(IsDisposed)return;
   if(paintedReady!=ready){paintedReady=ready;devices.Invalidate();}
   if((active||reverseControl)&&relCanvas!=null){animPhase++;relCanvas.Invalidate();}
   transferBar.Value=busy||file!=null?meter.Value:0;
   string peerLabel=role.PeerName.Length>0?role.PeerName:"对端";
   roleBadge.Text=role.PeerV2?(role.IsCoordinator?"本机为协调端":"对端为协调端"):"旧协议";
   peerRole.Text=ready?peerLabel:"等待发现";
   peerStatus.Text=ready?"已连接":"等待连接";
   peerStatus.ForeColor=ready?UiGreen:UiMuted;
    directionLabel.Text=role.PeerV2?
     (role.Phase==LinkPhase.Requesting?(role.Direction==LinkDirection.ToPeer?"正在请求控制 "+peerLabel:"等待 "+peerLabel+" 确认接管"):
      reverseControl?peerLabel+" 键鼠 → 本机":active?"本机键鼠 → "+peerLabel:(hotkeyAvailable?"对等连接 · F9 请求控制":"对等连接 · 点击按钮或移到边缘")):
     (reverseControl?"对端键鼠 → 本机":active?"本机键鼠 → 对端":ready?(hotkeyAvailable?"USB 已连接 · F9 切换":"USB 已连接 · 点击按钮或移到边缘"):"等待对端");
   keyStatus.Text=role.PeerV2?
    (reverseControl?"键鼠  对端 → 本机":active?"键鼠  本机 → 对端":"键鼠  未接管"):
    (active?"键鼠  本机 → 对端":reverseControl?"键鼠  对端 → 本机":"键鼠  未接管");
   fileStatus.Text=ready?"文件  双向对等":"文件  等待连接";
   controlButton.Text=active||reverseControl?"收回控制":role.Phase==LinkPhase.Requesting?"等待确认":"请求控制";
   controlButton.Enabled=ready&&!busy&&role.Phase!=LinkPhase.Requesting;
   retry.Visible=!ready;
   inputSummary.Text=InputSummary();
   history.Text=lastFault.Length==0?"本次运行暂无中断":"最近中断   "+lastFault;
   linkLabel.Text=recovering?"正在自动重连":cableOpen?"Windows  ·  "+cableLink:"等待 USB 连接";
   state.ForeColor=recovering?UiAmber:ready?UiGreen:UiAccent;
   if(recovering)info.Visible=true;
   diagLink.Text="USB 链路："+cableLink+"  ·  物理接口由线材决定（Type-C / USB-A 软件不可区分）";
   retry.Text=occupied?"退出原厂共享":ready?"已连接":"立即重试";retry.Enabled=!ready;
   if(cableOpen&&online&&ready){
    localStatus.Text="对拷线已连接";localStatus.ForeColor=UiGreen;
    diagState.Text="状态：已连接 · 双通道就绪";
   }else if(cableOpen&&online){
    localStatus.Text="对拷线已连接";localStatus.ForeColor=UiGreen;
    diagState.Text="状态：键鼠通道已连接，文件通道检查中";
   }else if(cableOpen){
    localStatus.Text="对拷线已检测 · 等待对端";localStatus.ForeColor=UiAmber;
    diagState.Text="状态：已检测到对拷线，等待对端";
   }else{
    localStatus.Text="正在检测对拷线";localStatus.ForeColor=UiAmber;
    diagState.Text="状态：正在检测对拷线";
   }
   cancelButton.Visible=busy;cancelButton.Enabled=!cancelSend;
   overviewStatus.Text=recovering?"连接恢复后，请重新发送未完成的文件":(busy?("正在传输"+(progressText.Text.Length>0?" · "+progressText.Text:"")):file!=null?"正在接收 · "+progressText.Text:"暂无传输任务");
  };
  uiTimer.Start();
  FormClosed+=delegate{try{uiTimer.Stop();uiTimer.Dispose();}catch{}};

  content.Resize+=delegate{
   foreach(var page in pages)page.Location=new Point(Math.Max(0,(content.Width-788)/2),0);
  };
  nav[0].BackColor=UiSidebarActive;nav[0].ForeColor=UiAccent;
  pages[0].Visible=true;
  ActiveControl=nav[0];
 }
}
