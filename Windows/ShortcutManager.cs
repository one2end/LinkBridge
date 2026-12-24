using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

// LB6 shortcut management: searchable rules, explicit overwrite/conflict
// feedback, single-rule reset, import/export, key recording and a non-executing
// preview.  The actual key remapper (MapKey) and keys.txt format are unchanged.
partial class Bridge {
 void ShortcutManager(){
  var rules=new Dictionary<int,int>(bindings);
  bool native=nativeMode,del=trash;
  Trace("SHORTCUT open bindings="+bindings.Count+" native="+nativeMode+" owner="+Bounds);
  using(var f=new Form(){
   Text="LinkBridge  ·  快捷键与输入方案",StartPosition=FormStartPosition.Manual,ShowInTaskbar=false,
   ClientSize=new Size(820,632),Font=UiFont(9.5f),BackColor=UiBg,ForeColor=UiText,
   FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,KeyPreview=true
  }){
   // Center on the strip, then clamp into the working area: the strip parks at
   // the right screen edge, where CenterParent used to push half the dialog off-screen.
   f.Load+=delegate{
    var wa=Screen.FromControl(this).WorkingArea;
    int x=Left+(Width-f.Width)/2,y=Top+(Height-f.Height)/2;
    if(x+f.Width>wa.Right-6)x=wa.Right-f.Width-6;
    if(y+f.Height>wa.Bottom-6)y=wa.Bottom-f.Height-6;
    if(x<wa.Left+6)x=wa.Left+6;
    if(y<wa.Top+6)y=wa.Top+6;
    f.Location=new Point(x,y);
    Trace("SHORTCUT placed at "+f.Bounds+" work="+wa);
   };
   f.Controls.Add(UiLabel("快捷键与输入方案",24,18,560,34,16,FontStyle.Bold,UiText));
   f.Controls.Add(UiLabel("按应用与设备方向保存规则；规则优先级：自定义 > 内置方案。",26,52,740,22,9,FontStyle.Regular,UiMuted));
   var scheme=new ComboBox(){DropDownStyle=ComboBoxStyle.DropDownList};
   scheme.Items.AddRange(new object[]{"Windows 习惯（推荐）","Mac 原生","自定义"});
   scheme.SetBounds(96,80,212,28);f.Controls.Add(scheme);
   f.Controls.Add(UiLabel("输入方案",26,86,68,22,9,FontStyle.Regular,UiMuted));
   var schemeHint=UiLabel("",324,86,460,22,8.5f,FontStyle.Regular,UiMuted);f.Controls.Add(schemeHint);

   var left=UiCardPanel(24,124,360,336);f.Controls.Add(left);
   var search=new TextBox(){BorderStyle=BorderStyle.FixedSingle,BackColor=UiCard,ForeColor=UiText};
   search.SetBounds(16,16,328,28);left.Controls.Add(search);
   var list=new ListBox(){BorderStyle=BorderStyle.FixedSingle,IntegralHeight=false,Font=UiFont(9.5f),ForeColor=UiText,BackColor=UiCard};
   list.SetBounds(16,56,328,188);left.Controls.Add(list);
   var delBtn=UiButton("删除所选",16,258,90,34,false,delegate{});left.Controls.Add(delBtn);
   var resetOne=UiButton("恢复此条默认",110,258,112,34,false,delegate{});left.Controls.Add(resetOne);
   var resetAll=UiButton("恢复全部默认",228,258,124,34,false,delegate{});left.Controls.Add(resetAll);
   left.Controls.Add(UiLabel("内置示例：Ctrl+C/V/X/A/S/Z/F → Cmd 对应键；Ctrl+Y → Cmd+Shift+Z；\nCtrl+←/→ → Option+←/→；Ctrl+退格 → Option+退格。自定义规则优先。",16,298,328,36,8.5f,FontStyle.Regular,UiMuted));

   var right=UiCardPanel(400,124,396,336);f.Controls.Add(right);
   right.Controls.Add(UiLabel("编辑规则",16,14,200,24,11,FontStyle.Bold,UiText));
   right.Controls.Add(UiLabel("源（Windows 按键）",16,44,180,22,9,FontStyle.Bold,UiText));
   var recordSrc=UiButton("录制",306,40,72,28,false,delegate{});right.Controls.Add(recordSrc);
   var srcBoxes=new CheckBox[4];var srcPick=new ComboBox(){DropDownStyle=ComboBoxStyle.DropDownList};
   string[] srcNames={"Ctrl","Alt","Shift","Win"};
   for(int i=0;i<4;i++){var c=new CheckBox(){Text=srcNames[i],BackColor=UiCard,ForeColor=UiText,Font=UiFont(9f)};c.SetBounds(16+i*84,76,84,24);srcBoxes[i]=c;right.Controls.Add(c);}
   srcPick.SetBounds(16,108,152,28);right.Controls.Add(srcPick);
   right.Controls.Add(UiLabel("目标（Mac 发送）",16,146,200,22,9,FontStyle.Bold,UiText));
   var recordDst=UiButton("录制",306,142,72,28,false,delegate{});right.Controls.Add(recordDst);
   var dstBoxes=new CheckBox[4];var dstPick=new ComboBox(){DropDownStyle=ComboBoxStyle.DropDownList};
   string[] dstNames={"Cmd","Option","Shift","Control"};
   for(int i=0;i<4;i++){var c=new CheckBox(){Text=dstNames[i],BackColor=UiCard,ForeColor=UiText,Font=UiFont(9f)};c.SetBounds(16+i*84,178,84,24);dstBoxes[i]=c;right.Controls.Add(c);}
   dstPick.SetBounds(16,210,152,28);right.Controls.Add(dstPick);
   var preview=UiLabel("将发送：—",16,240,360,24,10,FontStyle.Bold,UiAccent);right.Controls.Add(preview);
   var add=UiButton("添加 / 覆盖",16,270,150,34,true,delegate{});right.Controls.Add(add);
   var status=UiLabel("就绪",16,308,360,22,8.5f,FontStyle.Regular,UiMuted);right.Controls.Add(status);

   var nativeBox=new CheckBox(){Text="Mac 原生模式（Win→Command，Ctrl→Control，Alt→Option）",Checked=native,BackColor=UiBg,ForeColor=UiText};
   nativeBox.SetBounds(24,472,520,28);f.Controls.Add(nativeBox);
   var delBox=new CheckBox(){Text="Windows 习惯：Finder 前台单独 Delete 移到废纸篓",Checked=del,BackColor=UiBg,ForeColor=UiText};
   delBox.SetBounds(24,500,520,28);f.Controls.Add(delBox);

   var ids=new List<int>();
   Action updatePreview=delegate{
    if(srcPick.SelectedItem==null||dstPick.SelectedItem==null){preview.Text="将发送：—";return;}
    int k=(int)(Keys)srcPick.SelectedItem;for(int i=0;i<4;i++)if(srcBoxes[i].Checked)k|=256<<i;
    int v=(int)(Keys)dstPick.SelectedItem;for(int i=0;i<4;i++)if(dstBoxes[i].Checked)v|=256<<i;
    preview.Text="将发送："+Chord(v,true)+"   （源："+Chord(k,false)+"）";
   };
   Action refresh=delegate{
    string q=search.Text.Trim();ids.Clear();list.Items.Clear();
    var keys=new List<int>(rules.Keys);keys.Sort(delegate(int a,int b){return Chord(a,false).CompareTo(Chord(b,false));});
    foreach(int k in keys){
     string line=Chord(k,false)+"   →   "+Chord(rules[k],true);
     if(q.Length>0&&line.IndexOf(q,StringComparison.OrdinalIgnoreCase)<0)continue;
     ids.Add(k);list.Items.Add(line);
    }
    if(ids.Count==0)list.Items.Add(q.Length>0?"没有匹配的自定义规则":"内置方案生效中 · 尚无自定义规则");
   };
   Action syncScheme=delegate{
    int target=native?1:(del?0:2);if(scheme.SelectedIndex!=target)scheme.SelectedIndex=target;
    schemeHint.Text=native?"Win=Command，Ctrl=Control，Alt=Option；自定义规则仍优先。":"Ctrl→Command 等常用编辑键自动转换；可逐条覆盖。";
   };
   Action loadSelection=delegate{
    if(list.SelectedIndex<0||list.SelectedIndex>=ids.Count)return;
    int k=ids[list.SelectedIndex],v=rules[k];
    for(int i=0;i<4;i++){srcBoxes[i].Checked=(k&(256<<i))!=0;dstBoxes[i].Checked=(v&(256<<i))!=0;}
    srcPick.SelectedItem=(Keys)(k&255);dstPick.SelectedItem=(Keys)(v&255);
    updatePreview();
   };
   Func<int> readSource=delegate{
    if(srcPick.SelectedItem==null)return 0;
    int k=(int)(Keys)srcPick.SelectedItem;for(int i=0;i<4;i++)if(srcBoxes[i].Checked)k|=256<<i;return k;
   };
   Func<int> readTarget=delegate{
    if(dstPick.SelectedItem==null)return 0;
    int v=(int)(Keys)dstPick.SelectedItem;for(int i=0;i<4;i++)if(dstBoxes[i].Checked)v|=256<<i;return v;
   };
   Action<string> say=delegate(string s){status.Text=s;};

   search.TextChanged+=delegate{refresh();};
   list.SelectedIndexChanged+=delegate{loadSelection();};
   for(int i=0;i<4;i++){
    int idx=i;
    srcBoxes[i].CheckedChanged+=delegate{updatePreview();};
    dstBoxes[i].CheckedChanged+=delegate{updatePreview();};
   }
   srcPick.SelectedIndexChanged+=delegate{updatePreview();};
   dstPick.SelectedIndexChanged+=delegate{updatePreview();};
   add.Click+=delegate{
    int k=readSource(),v=readTarget();if(k==0||v==0){say("请选择源和目标按键。");return;}
    bool existed=rules.ContainsKey(k);rules[k]=v;refresh();
    say(existed?("已覆盖："+Chord(k,false)+" → "+Chord(v,true)):("已添加："+Chord(k,false)+" → "+Chord(v,true)));
   };
   delBtn.Click+=delegate{
    if(list.SelectedIndex<0||list.SelectedIndex>=ids.Count){say("请先选择一条自定义规则。");return;}
    int k=ids[list.SelectedIndex];rules.Remove(k);refresh();say("已删除该条自定义规则。");
   };
   resetOne.Click+=delegate{
    if(list.SelectedIndex<0||list.SelectedIndex>=ids.Count){say("请先选择一条自定义规则。");return;}
    int k=ids[list.SelectedIndex];rules.Remove(k);refresh();say("已移除该条自定义规则，恢复内置默认。");
   };
   resetAll.Click+=delegate{
    rules.Clear();native=false;del=true;nativeBox.Checked=false;delBox.Checked=true;syncScheme();refresh();say("已恢复全部默认规则。");
   };
   nativeBox.CheckedChanged+=delegate{native=nativeBox.Checked;if(native){delBox.Checked=false;}syncScheme();};
   delBox.CheckedChanged+=delegate{del=delBox.Checked;if(del){nativeBox.Checked=false;}syncScheme();};
   scheme.SelectedIndexChanged+=delegate{
    if(scheme.SelectedIndex==0){nativeBox.Checked=false;delBox.Checked=true;}
    else if(scheme.SelectedIndex==1){nativeBox.Checked=true;}
    syncScheme();
   };

   // Recording: capture a real key chord without executing it.
   int recording=0;
   Action<bool> startRecord=delegate(bool source){
    recording=source?1:2;say("请按下组合键…（Esc 取消；Cmd/Win 请用复选框）");f.Focus();
   };
   recordSrc.Click+=delegate{startRecord(true);};
   recordDst.Click+=delegate{startRecord(false);};
   f.KeyDown+=delegate(object s,KeyEventArgs e){
    if(recording==0)return;
    e.SuppressKeyPress=true;e.Handled=true;
    if(e.KeyCode==Keys.Escape){recording=0;say("已取消录制。");return;}
    if(e.KeyCode==Keys.ControlKey||e.KeyCode==Keys.LShiftKey||e.KeyCode==Keys.RShiftKey||e.KeyCode==Keys.Menu||e.KeyCode==Keys.LWin||e.KeyCode==Keys.RWin)return;
    int code=(int)e.KeyCode;bool wasTarget=recording==2;
    if(recording==1){
     if(e.Control)code|=1<<8;if(e.Alt)code|=2<<8;if(e.Shift)code|=4<<8;
     for(int i=0;i<4;i++)srcBoxes[i].Checked=(code&(256<<i))!=0;
     srcPick.SelectedItem=(Keys)(code&255);
    }else{
     if(e.Control)code|=8<<8;if(e.Alt)code|=2<<8;if(e.Shift)code|=4<<8;
     for(int i=0;i<4;i++)dstBoxes[i].Checked=(code&(256<<i))!=0;
     dstPick.SelectedItem=(Keys)(code&255);
    }
    recording=0;updatePreview();say("已录制："+Chord(code,wasTarget));
   };

   // Key lists (same supported key set as the LB5 editor).
   Action<ComboBox,bool> fill=delegate(ComboBox pick,bool mac){
    for(int k=1;k<223;k++)if((k>=65&&k<=90)||(k>=48&&k<=57)||(k>=112&&k<=123&&(mac||k!=120))||(k>=32&&k<=40)||Array.IndexOf(new[]{8,9,13,27,46,186,187,188,189,190,191,192,219,220,221,222},k)>=0)pick.Items.Add((Keys)k);
    pick.SelectedItem=Keys.C;
   };
   fill(srcPick,false);fill(dstPick,true);
   srcBoxes[0].Checked=true;dstBoxes[0].Checked=true;

   f.Controls.Add(UiButton("导入…",24,542,90,36,false,delegate{
    using(var dlg=new OpenFileDialog(){Filter="LinkBridge 快捷键 (*.txt)|*.txt|所有文件 (*.*)|*.*"}){
     if(dlg.ShowDialog()!=DialogResult.OK)return;
     try{
      string[] lines=File.ReadAllLines(dlg.FileName);var imported=new Dictionary<int,int>();bool n=false,d=true;
      if(lines.Length>0)n=lines[0].Trim()=="1";if(lines.Length>1)d=lines[1].Trim()=="1";
      for(int i=2;i<lines.Length;i++){var p=lines[i].Trim().Split(' ');if(p.Length!=2)continue;int a,b;if(int.TryParse(p[0],out a)&&int.TryParse(p[1],out b))imported[a]=b;}
      rules.Clear();foreach(var pair in imported)rules[pair.Key]=pair.Value;native=n;del=d;nativeBox.Checked=n;delBox.Checked=d;syncScheme();refresh();say("已导入 "+rules.Count+" 条规则（尚未保存）。");
     }catch(Exception e){say("导入失败："+e.Message);}
    }
   }));
   f.Controls.Add(UiButton("导出…",122,542,90,36,false,delegate{
    using(var dlg=new SaveFileDialog(){Filter="LinkBridge 快捷键 (*.txt)|*.txt",FileName="linkbridge-keys.txt"}){
     if(dlg.ShowDialog()!=DialogResult.OK)return;
     try{
      var lines=new List<string>{native?"1":"0",del?"1":"0"};foreach(var pair in rules)lines.Add(pair.Key+" "+pair.Value);
      File.WriteAllLines(dlg.FileName,lines.ToArray());say("已导出 "+rules.Count+" 条自定义规则。");
     }catch(Exception e){say("导出失败："+e.Message);}
    }
   }));
   f.Controls.Add(UiButton("保存并应用",568,542,116,36,true,delegate{
    try{
     var lines=new List<string>{native?"1":"0",del?"1":"0"};foreach(var pair in rules)lines.Add(pair.Key+" "+pair.Value);
     Directory.CreateDirectory(prefs);File.WriteAllLines(KeyFile,lines.ToArray());
    }catch(Exception e){MessageBox.Show(f,"保存失败："+e.Message,"LinkBridge");return;}
    Release();nativeMode=native;trash=del;bindings.Clear();foreach(var pair in rules)bindings.Add(pair.Key,pair.Value);f.Close();
   }));
   f.Controls.Add(UiButton("取消",694,542,100,36,false,delegate{f.Close();}));

   f.Shown+=delegate{Trace("SHORTCUT shown bounds="+f.Bounds);refresh();syncScheme();if(ids.Count>0)list.SelectedIndex=0;updatePreview();f.Activate();};
   f.ShowDialog(this);
   Trace("SHORTCUT closed");
  }
 }
}
