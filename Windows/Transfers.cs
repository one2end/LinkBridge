using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

// Transfer task queue: one sequential sender with per-task progress, speed,
// cancel and retry; receiving files are tracked as tasks too. The wire
// protocol (F/D/E/O/Z/U frames, SHA-256 digest) is unchanged.
partial class Bridge {
 sealed class TransferTask {
  public int Id;
  public string Kind="send";      // send | recv
  public string Name="",Detail="";
  public long Total,Done;
  public string Status="queued";  // queued | active | done | failed | canceled
  public string Error="";
  public bool Verified,Clipboard;
  public string[] Paths;
  public string Scope;
  public string OpenPath;
  public int Generation;
  public double Speed;
  public long RateTicks,RateBytes;
  public volatile bool CancelRequested;
 }

 readonly object taskLock=new object();
 readonly List<TransferTask> tasks=new List<TransferTask>();
 int nextTaskId=1;
 int activeSendTaskId,activeRecvTaskId;
 volatile TransferTask activeSendTask;
 bool sendWorkerActive;
 const int MaxTasks=80;
 const string QueueHeader="# LinkBridge pending local sends v1";
 readonly object queueFileLock=new object();

 string SendQueueFile(){return Path.Combine(prefs,"queue.txt");}

 // Persist only local sends that have not started. Once the worker claims a
 // task it is removed from the file, so a crash/exit can never auto-resend a
 // partially transmitted file. Clipboard batches and remote-scoped downloads
 // are intentionally excluded for privacy and authorization reasons.
 void PersistSendQueue(){
  try{
   var entries=new List<string>();
   lock(taskLock){
    foreach(var t in tasks)
     if(t.Kind=="send"&&t.Status=="queued"&&t.Scope==null&&!t.Clipboard&&t.Paths!=null&&t.Paths.Length==1&&!String.IsNullOrEmpty(t.Paths[0]))entries.Add(t.Paths[0]);
   }
   lock(queueFileLock){
    string qf=SendQueueFile();
    if(entries.Count==0){if(File.Exists(qf))File.Delete(qf);return;}
    Directory.CreateDirectory(prefs);
    var lines=new List<string>();lines.Add(QueueHeader);lines.AddRange(entries);
    string tmp=qf+".tmp";
    File.WriteAllLines(tmp,lines.ToArray(),new UTF8Encoding(false));
    if(File.Exists(qf))File.Replace(tmp,qf,null);else File.Move(tmp,qf);
   }
  }catch(Exception ex){Trace("queue persist failed: "+ex.Message);}
 }

 // Called from the shown production window (not from the constructor, so
 // offline unit tests and tools never consume a real user's pending queue).
 void RestoreSendQueue(){
  try{
   string qf=SendQueueFile();
   if(!File.Exists(qf))return;
   var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   var loaded=new List<string>();
   foreach(string raw in File.ReadAllLines(qf,Encoding.UTF8)){
    string s=raw.Trim();
    if(s.Length==0||s[0]=='#')continue;
    try{
     string p=Path.GetFullPath(s);
     if(Path.GetPathRoot(p)==p)continue;
     if(!File.Exists(p)&&!Directory.Exists(p))continue;
     if(!seen.Add(p))continue;
     loaded.Add(p);
    }catch{}
   }
   foreach(string p in loaded){
    bool dir=Directory.Exists(p);long total=0;
    if(!dir)try{total=new FileInfo(p).Length;}catch{}
    string path=p;
    AddTask(delegate(TransferTask t){
     t.Kind="send";t.Paths=new[]{path};t.Scope=null;t.OpenPath=path;t.Generation=0;
     t.Name=Path.GetFileName(path);if(String.IsNullOrEmpty(t.Name))t.Name=path;
     t.Total=dir?0:total;t.Status="queued";t.Detail="上次未发送 · 等待连接";
    });
   }
   PersistSendQueue();
   if(loaded.Count>0)Trace("queue restored count="+loaded.Count);
  }catch(Exception ex){Trace("queue restore failed: "+ex.Message);}
 }

 int AddTask(Action<TransferTask> init){
  int id;
  lock(taskLock){
   if(tasks.Count>=MaxTasks){
    for(int i=0;i<tasks.Count&&tasks.Count>=MaxTasks;i++){
     string st=tasks[i].Status;
     if(st=="done"||st=="canceled"||st=="failed"){tasks.RemoveAt(i);i--;}
    }
    if(tasks.Count>=MaxTasks)tasks.RemoveAt(0);
   }
   var t=new TransferTask{Id=nextTaskId++};
   init(t);
   tasks.Add(t);
   id=t.Id;
  }
  PersistSendQueue();
  return id;
 }
 TransferTask FindTask(int id){
  lock(taskLock){foreach(var t in tasks)if(t.Id==id)return t;}
  return null;
 }
 void UpdateTask(int id,Action<TransferTask> change){
  if(id==0)return;
  bool changed=false;
  lock(taskLock){foreach(var t in tasks)if(t.Id==id){change(t);changed=true;break;}}
  if(changed)PersistSendQueue();
 }

 static string FormatSize(long bytes){
  if(bytes>=1073741824L)return (bytes/1073741824.0).ToString("0.00",CultureInfo.InvariantCulture)+" GB";
  if(bytes>=1048576L)return (bytes/1048576.0).ToString("0.0",CultureInfo.InvariantCulture)+" MB";
  if(bytes>=1024L)return (bytes/1024.0).ToString("0",CultureInfo.InvariantCulture)+" KB";
  return bytes+" B";
 }

 // Replace the old single-shot Files() entry. Every path becomes a queue task;
 // clipboard batches stay one task wrapped in `[` ... `]`.
 void Files(string[] paths,string scope=null,bool clipboard=false){
  if(paths==null||paths.Length==0)return;
  // A wired peer is often not ready yet (cable unplugged or other machine
  // still starting). Queue local files now and let the ready path start the
  // sender; this is the file-ferry workflow the cable is best at.
  bool offline=!ready;
  var list=new List<string>();
  foreach(string path in paths){
   try{
    if(String.IsNullOrEmpty(path))continue;
    string p=Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
    if(Path.GetPathRoot(path)==path){Note("请发送具体文件夹");continue;}
    if(!File.Exists(p)&&!Directory.Exists(p)){Note("找不到文件："+Path.GetFileName(p));continue;}
    list.Add(p);
   }catch(Exception e){Note("无法发送："+e.Message);}
  }
  if(list.Count==0)return;
  if(clipboard){
   long sum=0;
   foreach(string p in list)try{if(File.Exists(p))sum+=new FileInfo(p).Length;}catch{}
   int id=AddTask(delegate(TransferTask t){
    t.Kind="send";t.Clipboard=true;t.Paths=list.ToArray();t.Scope=null;t.OpenPath=list[0];t.Generation=generation;
    t.Name=list.Count==1?Path.GetFileName(list[0]):Path.GetFileName(list[0])+" 等 "+list.Count+" 项";
    t.Total=sum;t.Status="queued";t.Detail=offline?"剪贴板文件 · 等待连接后发送":"剪贴板文件 · 等待发送";
   });
   Trace("queue clipboard send id="+id+" items="+list.Count);
  }else{
   foreach(string p in list){
    bool dir=Directory.Exists(p);
    long total=0;
    if(!dir)try{total=new FileInfo(p).Length;}catch{}
    int id=AddTask(delegate(TransferTask t){
     t.Kind="send";t.Paths=new[]{p};t.Scope=scope;t.OpenPath=p;t.Generation=scope==null?0:generation;
     t.Name=Path.GetFileName(p);
     if(String.IsNullOrEmpty(t.Name))t.Name=p;
     t.Total=dir?0:total;t.Status="queued";
     if(offline)t.Detail=dir?"文件夹 · 等待连接后发送":(FormatSize(total)+" · 等待连接后发送");
     else t.Detail=dir?"文件夹 · 等待发送":(FormatSize(total)+" · 等待发送");
    });
    Trace("queue send id="+id+" name="+Path.GetFileName(p)+" scope="+(scope!=null));
   }
  }
  if(offline)Note("已加入发送队列 · 连接就绪后自动发送");
  StartSendWorker();
  WebPush();
 }

 void StartSendWorker(){
  if(!ready||!online||stop||closing)return;
  lock(taskLock){
   if(sendWorkerActive)return;
   sendWorkerActive=true;
  }
  busy=true;cancelSend=false;
  Interlocked.Increment(ref producers);
  new Thread(delegate(){
   try{ProcessSendQueue();}
   finally{
    lock(taskLock){sendWorkerActive=false;}
    // busy means a worker is actively sending; queued local files waiting for
    // a disconnected cable must not keep the UI stuck in "transferring".
    // Read the real worker flag under the lock when the UI callback runs, so a
    // new worker started for the next queued file cannot be masked by a late
    // stale callback from the one that just finished.
    UI(delegate{lock(taskLock){busy=sendWorkerActive;}});
    Interlocked.Decrement(ref producers);
    WebPush();
   }
  }){IsBackground=true}.Start();
 }
 bool HasPendingSend(){
  lock(taskLock){foreach(var t in tasks)if(t.Kind=="send"&&(t.Status=="queued"||t.Status=="active"))return true;}
  return false;
 }

 void ProcessSendQueue(){
  while(!stop&&!closing){
   TransferTask task=null;
   lock(taskLock){
    foreach(var t in tasks)if(t.Kind=="send"&&t.Status=="queued"){task=t;break;}
    if(task==null)return;
    task.Status="active";task.Error="";task.Done=0;
    task.RateTicks=0;task.RateBytes=0;task.Speed=0;task.CancelRequested=false;
    task.Detail=task.Total>0?"发送中":"文件夹 · 准备发送";
    activeSendTask=task;activeSendTaskId=task.Id;
    cancelSend=false;
   }
   // The task has started; remove it from the durable pending queue before
   // any bytes go on the wire. Interrupted transfers are retried explicitly.
   PersistSendQueue();
   int id=task.Id;
   try{
    if(!online||stop)throw new IOException("连接已断开");
    if(task.Clipboard)Queue(Frame('['));
    foreach(string path in task.Paths){
     int v=task.Scope==null?0:task.Generation;
     SendEntry(path,task.Scope??path,v,0);
    }
    if(task.Clipboard)Queue(Frame(']'));
    UpdateTask(id,delegate(TransferTask t){
     t.Status="done";t.Speed=0;t.Verified=true;
     if(t.Total>0)t.Done=t.Total;
     t.Detail=(t.Clipboard?"剪贴板文件":"文件")+" · 已发送并校验";
    });
    string doneName=task.Name;
    UI(delegate{Note("已发送 "+doneName);});
   }catch(OperationCanceledException){
    try{if(online&&!stop&&!closing)Queue(Frame('U'));}catch{}
    UpdateTask(id,delegate(TransferTask t){t.Status="canceled";t.Detail="已取消";t.Speed=0;});
    string cn=task.Name;
    UI(delegate{Note("已取消发送 "+cn);});
   }catch(Exception e){
    if((e is IOException)&&(stop||closing||!online)){
     UpdateTask(id,delegate(TransferTask t){t.Status="failed";t.Error="连接已断开";t.Detail="连接已断开，可重试";t.Speed=0;});
    }else{
     try{if(online&&!stop&&!closing)Queue(Frame('U'));}catch{}
     string msg=e.Message;
     UpdateTask(id,delegate(TransferTask t){t.Status="failed";t.Error=msg;t.Detail="发送失败："+msg;t.Speed=0;});
     UI(delegate{Note("发送失败："+msg);});
    }
   }finally{
    lock(taskLock){
     if(activeSendTaskId==id)activeSendTaskId=0;
     activeSendTask=null;
    }
    cancelSend=false;
    Trace("send task "+id+" ended status="+(FindTask(id)!=null?FindTask(id).Status:"gone"));
    WebPush();
   }
  }
 }

 // ---- receive side ----
  void BeginReceiveTask(string name,long size,string savePath=null){
  string folder=null;
  if(incoming.Count>0){try{folder=Path.GetFileName(incoming.Peek());}catch{}}
  string label=folder!=null&&folder.Length>0?(folder+" / "+name):name;
  int id=AddTask(delegate(TransferTask t){
   t.Kind="recv";t.Name=label;t.Total=size;t.Done=0;t.Status="active";
   t.OpenPath=savePath;
   t.Detail=FormatSize(size)+" · 接收中";
  });
  lock(taskLock){activeRecvTaskId=id;}
 }
 void FinishReceiveTask(bool verified,string error){
  int id;
  lock(taskLock){id=activeRecvTaskId;activeRecvTaskId=0;}
  if(id==0)return;
  UpdateTask(id,delegate(TransferTask t){
   t.Speed=0;
   if(verified){t.Status="done";t.Verified=true;t.Done=t.Total;t.Detail=FormatSize(t.Total)+" · 已校验";}
   else{t.Status="failed";t.Error=error??"接收失败";t.Detail=error??"接收失败";}
  });
 }
 void MarkActiveReceive(string status,string detail){
  int id;
  lock(taskLock){id=activeRecvTaskId;activeRecvTaskId=0;}
  if(id==0)return;
  UpdateTask(id,delegate(TransferTask t){t.Status=status;t.Speed=0;t.Detail=detail;});
 }

 // Called from Progress(): map the single active stream onto its task.
 void TaskProgress(bool recv,long done,long total,double rate,int percent){
  TransferTask t=null;
  lock(taskLock){
   int id=recv?activeRecvTaskId:activeSendTaskId;
   if(id==0)return;
   foreach(var x in tasks)if(x.Id==id){t=x;break;}
   if(t==null)return;
   if(recv){
    t.Total=total;t.Done=done;t.Speed=rate;
    t.Detail=FormatSize(done)+" / "+FormatSize(total)+(rate>512?" · "+RateText(rate):"");
   }else if(t.Total>0){
    if(total>0&&total!=t.Total)t.Total=total;
    t.Done=done;t.Speed=rate;
   }else{
    // Folder sends (or multi-file batch): indeterminate overall, show the
    // current file's progress in the detail line.
    t.Done=0;t.Speed=rate;
    string baseName=t.Name;
    t.Detail="当前文件 "+percent+"%"+(rate>512?" · "+RateText(rate):"")+(t.Clipboard?" · 剪贴板":"");
    if(baseName.Length==0)t.Name="文件夹";
   }
  }
 }

 // ---- UI actions ----
 void CancelTransferTask(int id){
  TransferTask t=FindTask(id);if(t==null||t.Kind!="send")return;
  if(t.Status=="queued"){
   UpdateTask(id,delegate(TransferTask x){x.Status="canceled";x.Detail="已取消";});
  }else if(t.Status=="active"){
   t.CancelRequested=true;cancelSend=true;
   Trace("cancel requested task="+id);
  }
  WebPush();
 }
 void RetryTransferTask(int id){
  TransferTask src=FindTask(id);
  if(src==null||src.Kind!="send"||src.Paths==null||src.Paths.Length==0)return;
  if(src.Status!="failed"&&src.Status!="canceled")return;
  bool offline=!ready;
  string[] paths=(string[])src.Paths.Clone();
  for(int i=0;i<paths.Length;i++){if(!File.Exists(paths[i])&&!Directory.Exists(paths[i])){Note("源文件已不存在："+Path.GetFileName(paths[i]));return;}}
  bool clip=src.Clipboard;string scope=src.Scope;long total=src.Total;string name=src.Name;
  int nid=AddTask(delegate(TransferTask t){
   t.Kind="send";t.Paths=paths;t.Scope=scope;t.Generation=scope==null?0:generation;t.Clipboard=clip;
   t.OpenPath=paths.Length>0?paths[0]:null;
   t.Name=name;t.Total=total;t.Status="queued";t.Detail=offline?"重试 · 等待连接后发送":"重试 · 等待发送";
  });
  Trace("retry send task "+id+" -> "+nid);
  if(offline)Note("已重新加入发送队列 · 连接就绪后自动发送");
  StartSendWorker();
  WebPush();
 }
 void RemoveTransferTask(int id){
  lock(taskLock){
   for(int i=0;i<tasks.Count;i++){
    var t=tasks[i];
    if(t.Id==id&&t.Status!="active"&&t.Status!="queued"){tasks.RemoveAt(i);break;}
   }
  }
  PersistSendQueue();
  WebPush();
 }
 void ClearFinishedTasks(){
  lock(taskLock){tasks.RemoveAll(delegate(TransferTask t){return t.Status=="done"||t.Status=="canceled"||t.Status=="failed";});}
  PersistSendQueue();
  WebPush();
 }
 int ActiveTransferCount(){
  lock(taskLock){
   int n=0;foreach(var t in tasks)if(t.Status=="active"||t.Status=="queued")n++;
   return n;
  }
 }
 internal static string ExitTransferWarning(int count){
  return "还有 "+count+" 个传输任务尚未完成。\n退出会中断正在进行的传输；尚未开始的本机排队文件会在下次启动后恢复，其余未完成项目需要重试。\n\n仍要退出 LinkBridge 吗？";
 }
 void FailPendingTransfers(string reason){
  lock(taskLock){
   foreach(var t in tasks){
    if(t.Status=="queued"||t.Status=="active"){
     // Local files the user queued but that have not started are safe to keep
     // waiting across a link reset; the ready path starts them in order.
     // Clipboard batches are deliberately excluded: an old clipboard file list
     // must never be replayed after reconnect. Remote scoped downloads also
     // lose their grant on ResetSession and must be retried explicitly.
     if(t.Kind=="send"&&t.Status=="queued"&&t.Scope==null&&!t.Clipboard){
      t.Detail="等待连接后继续发送";continue;
     }
     t.Status="failed";t.Error=reason;t.Speed=0;t.Detail=reason;
     if(t.Kind=="recv")t.CancelRequested=true;
    }
   }
   activeSendTaskId=0;activeSendTask=null;activeRecvTaskId=0;
  }
  PersistSendQueue();
 }

 void OpenTransferTask(int id){
  TransferTask t=FindTask(id);
  if(t==null||String.IsNullOrEmpty(t.OpenPath))return;
  try{
   string p=Path.GetFullPath(t.OpenPath);
   if(!File.Exists(p)&&!Directory.Exists(p)){Note("文件位置已不存在");return;}
   Process.Start("explorer.exe","/select,\""+p+"\"");
  }catch(Exception ex){Note("无法打开文件位置："+ex.Message);}
 }

 List<Dictionary<string,object>> TaskSnapshots(){
  var outList=new List<Dictionary<string,object>>();
  lock(taskLock){
   foreach(var t in tasks){
    double pct=t.Total>0?Math.Min(100.0,100.0*t.Done/t.Total):(t.Kind=="send"&&t.Status=="active"?-1:0);
    string speed=(t.Status=="active"&&t.Speed>512)?RateText(t.Speed):"";
    string meta=t.Detail;
    if(t.Status=="active"&&t.Total>0){
     meta=FormatSize(t.Done)+" / "+FormatSize(t.Total)+(speed.Length>0?" · "+speed:"");
     if(t.Speed>1&&t.Done<t.Total)meta+=" · 剩余 "+EtaText((t.Total-t.Done)/t.Speed);
    }
    bool canOpen=false;
    if(t.Status=="done"&&!String.IsNullOrEmpty(t.OpenPath))try{canOpen=File.Exists(t.OpenPath)||Directory.Exists(t.OpenPath);}catch{}
    outList.Add(new Dictionary<string,object>{
     {"id",t.Id},{"kind",t.Kind},{"name",t.Name},{"status",t.Status},{"detail",meta},
     {"pct",Math.Round(pct,1)},{"done",t.Done},{"total",t.Total},{"speed",speed},
     {"verified",t.Verified},{"error",t.Error??""},{"clipboard",t.Clipboard},
     {"canCancel",t.Kind=="send"&&(t.Status=="active"||t.Status=="queued")},
     {"canRetry",t.Kind=="send"&&(t.Status=="failed"||t.Status=="canceled")},
     {"canOpen",canOpen},
     {"canRemove",t.Status!="active"&&t.Status!="queued"}
    });
   }
  }
  return outList;
 }
}
