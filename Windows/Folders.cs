using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Diagnostics;

partial class Bridge {
 readonly Stack<string> incoming=new Stack<string>();
 long incomingCount;
 int generation;
 static string SafeLeaf(string value){
  if(String.IsNullOrWhiteSpace(value)||value=="."||value==".."||value.IndexOfAny(new[]{'/','\\','\0'})>=0)throw new InvalidDataException("无效文件名");
  foreach(char c in Path.GetInvalidFileNameChars())value=value.Replace(c,'_');
  value=value.TrimEnd(' ','.');
  if(value.Length==0)value="_";
  string stem=value.Split('.')[0].TrimEnd().ToUpperInvariant();
  if(stem=="CON"||stem=="NUL"||stem=="PRN"||stem=="AUX"||System.Text.RegularExpressions.Regex.IsMatch(stem,@"^(COM|LPT)[0-9]$"))value="_"+value;
  return value;
 }
 string Destination(string name,bool folder){
  string parent=incoming.Count==0?inbox:incoming.Peek();
  Directory.CreateDirectory(inbox);
  if(!Allowed(inbox,parent))throw new IOException("收件路径不可用");
  string leaf=SafeLeaf(name);
  string ext=folder?"":Path.GetExtension(leaf);
  string stem=leaf.Substring(0,leaf.Length-ext.Length);
  for(int i=0;i<10000;i++){
   string suffix=i==0?"":" ("+i+")";
   string p=Path.Combine(parent,stem+suffix+ext);
   if(!File.Exists(p)&&!Directory.Exists(p))return p;
  }
  throw new IOException("同名文件过多");
 }
 void FolderFrame(char op,string name){
  if(file!=null)throw new InvalidDataException();
  if(op=='O'){
   if(incoming.Count>=64)throw new InvalidDataException("目录过深");
   string p=Destination(name,true);
   if(copied!=null&&incoming.Count==0)copied.Add(p);
   Directory.CreateDirectory(p);
   if(incoming.Count==0){incomingCount=0;Note("接收文件夹 "+name);}
   incoming.Push(p);
  }else{
   if(incoming.Count==0)throw new InvalidDataException("目录未开始");
   string p=incoming.Pop();
   if(incoming.Count==0){Data('A',1);Note("文件夹已保存 · "+incomingCount+" 个文件 · "+p);}
  }
 }
void CheckSending(int version){
 TransferTask t=activeSendTask;
 if(cancelSend||(t!=null&&t.CancelRequested)||stop||(version!=0&&generation!=version))throw new OperationCanceledException();
}
 void SendEntry(string p,string scope,int version,int depth){
  CheckSending(version);
  if(depth>=64)throw new IOException("目录超过 64 层");
  if(!Allowed(scope,p))throw new IOException("路径不在允许范围");
  byte[] name=Encoding.UTF8.GetBytes(Path.GetFileName(p));
  if(name.Length==0)throw new IOException("请发送具体文件夹");
  if(Directory.Exists(p)){
   if(depth==0)Note("发送文件夹 "+p);
   Queue(Frame('O',0,0,name));
   foreach(string child in Directory.EnumerateFileSystemEntries(p)){
    CheckSending(version);
    if(Allowed(scope,child))SendEntry(child,scope,version,depth+1);
   }
   Queue(Frame('Z'));return;
  }
  using(FileStream f=new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan))
  using(SHA256 sha=SHA256.Create()){
   if(depth==0)Note("发送 "+p);
   long size=f.Length;
   Queue(Frame('F',(int)size,(int)(size>>32),name));
   byte[] buf=new byte[1008];int i=0,n;
   while((n=f.Read(buf,0,buf.Length))>0){
    CheckSending(version);
    sha.TransformBlock(buf,0,n,null,0);Queue(Frame('D',i++,0,buf,n));
    if(i%512==0)Progress("发送",f.Position,size);
   }
   CheckSending(version);
   if(f.Position!=size)throw new IOException("源文件大小发生变化");
   sha.TransformFinalBlock(new byte[0],0,0);Queue(Frame('E',0,0,sha.Hash));
   Progress("发送",size,size);
  }
 }
}
