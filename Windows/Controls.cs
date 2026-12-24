using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
partial class Bridge {
 readonly CheckBox fileSync=new CheckBox(){Text="文件剪贴板"};
 readonly Dictionary<int,int> bindings=new Dictionary<int,int>();
 readonly HashSet<int> downKeys=new HashSet<int>();
 bool nativeMode,trash=true;
 int MapKey(int k,bool down){
  if(down)downKeys.Add(k);else downKeys.Remove(k);
  int mods=0;
  foreach(int key in downKeys){
   if(key==162||key==163||key==17)mods|=1;
   if(key==164||key==165||key==18)mods|=2;
   if(key==160||key==161||key==16)mods|=4;
   if(key==91||key==92)mods|=8;
  }
  int target;
  if(!bindings.TryGetValue(k|(mods<<8),out target))target=0;
  return (down?1:0)|(nativeMode?2:0)|(trash&&!nativeMode&&mods==0?4:0)|(target<<8);
 }
 string KeyFile{get{return Path.Combine(prefs,"keys.txt");}}
 static string Chord(int code,bool mac){
  string[] names=mac?new[]{"Cmd","Option","Shift","Control"}:new[]{"Ctrl","Alt","Shift","Win"};
  string s="";
  for(int i=0;i<4;i++)if((code&(256<<i))!=0)s+=names[i]+" + ";
  return s+((Keys)(code&255)).ToString();
 }
 void EditKeys(){
  using(var f=new Form(){Text="LinkBridge   /   快捷键",StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(590,482),Font=Font,BackColor=Color.White,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false}){
   var rules=new Dictionary<int,int>(bindings);
   var native=new CheckBox(){Text="原生 Mac 模式  ·  Win = Command，Ctrl = Control，Alt = Option",Checked=nativeMode};
   var del=new CheckBox(){Text="Windows 模式   /   Finder 中 Delete 移到废纸篓",Checked=trash};
   native.SetBounds(20,12,550,30);del.SetBounds(20,43,550,30);
   var help=new Label(){Text="默认：Ctrl → Command，Win → Control，Ctrl+Y → 重做。\n自定义规则优先。F9 保留给跨屏切换。"};
   help.SetBounds(22,80,550,52);f.Controls.AddRange(new Control[]{native,del,help});
   var boxes=new CheckBox[8];var picks=new ComboBox[2];
   for(int i=0;i<2;i++){
    int y=140+i*36;
    var label=new Label(){Text=i==0?"Windows":"Mac"};label.SetBounds(20,y,90,26);f.Controls.Add(label);
    for(int j=0;j<4;j++){
     var c=new CheckBox(){Text=(i==0?new[]{"Ctrl","Alt","Shift","Win"}:new[]{"Cmd","Option","Shift","Control"})[j]};
     c.SetBounds(112+76*j,y,78,26);boxes[i*4+j]=c;f.Controls.Add(c);
    }
    var pick=new ComboBox(){DropDownStyle=ComboBoxStyle.DropDownList};
    for(int k=1;k<223;k++)if((k>=65&&k<=90)||(k>=48&&k<=57)||(k>=112&&k<=123&&(i==1||k!=120))||(k>=32&&k<=40)||Array.IndexOf(new[]{8,9,13,27,46,186,187,188,189,190,191,192,219,220,221,222},k)>=0)pick.Items.Add((Keys)k);
    pick.SetBounds(428,y,138,30);pick.SelectedItem=Keys.C;picks[i]=pick;f.Controls.Add(pick);
   }
   var list=new ListBox();list.SetBounds(22,222,542,145);f.Controls.Add(list);
   var ids=new List<int>();
   Action refresh=delegate{ids.Clear();list.Items.Clear();foreach(var pair in rules){ids.Add(pair.Key);list.Items.Add(Chord(pair.Key,false)+"      →      "+Chord(pair.Value,true));}};
   list.SelectedIndexChanged+=delegate{
    if(list.SelectedIndex<0)return;
    int id=ids[list.SelectedIndex];
    for(int i=0;i<2;i++){int code=i==0?id:rules[id];picks[i].SelectedItem=(Keys)(code&255);
     for(int j=0;j<4;j++)boxes[i*4+j].Checked=(code&(256<<j))!=0;}
   };
   refresh();
   Func<int,int> read=i=>{int code=(int)(Keys)picks[i].SelectedItem;for(int j=0;j<4;j++)if(boxes[i*4+j].Checked)code|=256<<j;return code;};
   Action<string,int,int,Action> button=(title,x,y,a)=>{var b=new Button(){Text=title};b.SetBounds(x,y,126,35);b.Click+=delegate{a();};f.Controls.Add(b);};
   button("添加 / 覆盖",20,370,delegate{rules[read(0)]=read(1);refresh();});
   button("删除所选",155,370,delegate{if(list.SelectedIndex>=0)rules.Remove(ids[list.SelectedIndex]);refresh();});
   button("恢复默认",290,370,delegate{rules.Clear();native.Checked=false;del.Checked=true;refresh();});
   button("保存并应用",440,427,delegate{
    var lines=new List<string>{native.Checked?"1":"0",del.Checked?"1":"0"};
    foreach(var pair in rules)lines.Add(pair.Key+" "+pair.Value);
    try{Directory.CreateDirectory(prefs);File.WriteAllLines(KeyFile,lines.ToArray());}
    catch(Exception e){MessageBox.Show(e.Message);return;}
    Release();nativeMode=native.Checked;trash=del.Checked;bindings.Clear();foreach(var pair in rules)bindings.Add(pair.Key,pair.Value);f.Close();
   });
   f.ShowDialog(this);
  }
 }
 void StylePanel(Button drop,Label speed){
  Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
  try{if(File.Exists(KeyFile)){
   var lines=File.ReadAllLines(KeyFile);nativeMode=lines[0]=="1";trash=lines[1]=="1";
   for(int i=2;i<lines.Length;i++){var pair=lines[i].Split(' ');bindings[int.Parse(pair[0])]=int.Parse(pair[1]);}
  }}catch(Exception){bindings.Clear();nativeMode=false;trash=true;}
  var navy=Color.FromArgb(18,36,66);var accent=Color.FromArgb(0,111,106);
  BackColor=Color.FromArgb(244,248,251);ForeColor=navy;
  ClientSize=new Size(700,750);
  foreach(Control c in Controls)c.Top+=98;
  var header=new Panel(){BackColor=navy};header.SetBounds(0,0,700,142);Controls.Add(header);
  var brand=new Label(){Text="LinkBridge",ForeColor=Color.White,Font=new Font("Segoe UI",17,FontStyle.Bold)};
  brand.SetBounds(78,12,210,40);header.Controls.Add(brand);
  var logo=new PictureBox(){Image=Icon.ToBitmap(),SizeMode=PictureBoxSizeMode.Zoom};logo.SetBounds(22,12,42,42);header.Controls.Add(logo);
  state.Parent=header;state.SetBounds(24,62,530,34);state.Font=new Font(Font.FontFamily,11,FontStyle.Bold);state.ForeColor=Color.FromArgb(102,240,212);
  tips.Parent=header;tips.ForeColor=Color.White;tips.SetBounds(552,59,120,30);
  var keys=ActionButton("快捷键设置",0,0,132,EditKeys);keys.Parent=header;keys.SetBounds(535,14,132,36);
  keys.FlatStyle=FlatStyle.Flat;keys.ForeColor=Color.White;keys.FlatAppearance.BorderColor=Color.SlateGray;
  sync.Text="文本同步";sync.Width=108;fileSync.SetBounds(130,112,118,32);Controls.Add(fileSync);
  speed.Text="鼠标速度   /   100% 匹配两屏高度";
  remoteList.BorderStyle=BorderStyle.None;remoteList.ForeColor=navy;
  remoteList.Font=new Font(Font.FontFamily,10);
  foreach(Control c in Controls){
   Button b=c as Button;if(b==null)continue;
   b.FlatStyle=FlatStyle.Flat;b.FlatAppearance.BorderSize=0;
   bool primary=b==drop||b.Text=="下载所选";
   b.BackColor=primary?accent:Color.FromArgb(224,234,241);
   b.ForeColor=primary?Color.White:navy;b.Cursor=Cursors.Hand;
  }
  drop.Font=new Font(Font.FontFamily,11,FontStyle.Bold);
 }
}
