// All view state and the local grant table live on the main queue.
static NSButton *shareAction,*unshareAction,*sendAction,*cancelAction,*downloadAction,*parentAction,*refreshAction,*controlAction;
static NSTextField *roleLabel,*directionLabel,*peerNameLabel;
static NSBox *transferBox;
static NSTextField *emptyFiles;
static NSTextField *folderLabel,*remoteLabel,*progressLabel;
static NSProgressIndicator *meter;
static NSButton *tips;
static NSTableView *table;
static NSMutableArray<NSDictionary*> *rows,*trail;
static NSMutableDictionary<NSNumber*,NSURL*> *grants;
static NSMutableDictionary<NSURL*,NSNumber*> *indexByURL;
static NSURL *shared;
static int serialID,requestID;
static atomic_int generation;
static dispatch_queue_t browserIO;
#ifdef INTEGRATION
static const BOOL testMode=YES;
static NSString *fixture;
static NSString *inboxPath(void){return [fixture stringByAppendingPathComponent:@"in"];}
#else
static const BOOL testMode=NO;
static NSString *inboxPath(void){return [@"~/Downloads/LinkBridge" stringByExpandingTildeInPath];}
#endif
static void share(NSURL *url);
static void applyLaunchOptions(NSArray<NSString*> *args){
 NSString *directory=nil;
 for(NSUInteger i=0;i<args.count;i++){
  NSString *arg=args[i];
  if([arg isEqualToString:@"--share-dir"]){if(i+1<args.count)directory=args[++i];}
 }
 if(directory){
  BOOL isDir=NO;
  BOOL ok=directory.isAbsolutePath&&[NSFileManager.defaultManager fileExistsAtPath:directory isDirectory:&isDir]&&isDir;
  if(ok)share([NSURL fileURLWithPath:directory]);
  else if(!failed)note(@"--share-dir 需要已存在的绝对目录路径，已忽略");
 }
}
static BOOL allowed(NSURL *base,NSURL *item){
 if(!base||!item)return NO;
 NSString *root=base.path,*p=item.path;
 while(p.length){
  NSDictionary *a=[NSFileManager.defaultManager attributesOfItemAtPath:p error:nil];
  NSString *type=a[NSFileType];
  if(![type isEqual:NSFileTypeRegular]&&![type isEqual:NSFileTypeDirectory])return NO;
  if([p isEqual:root])return YES;
  if([p.lastPathComponent hasPrefix:@"."]||[p hasSuffix:@".part"]||[p isEqual:@"/"])return NO;
  p=p.stringByDeletingLastPathComponent;
 }
 return NO;
}
static void dataPacket(Packet b){
 if(!ready)return;
 dispatch_async(browserIO,^{writeUSB(b);});
}
static void browse(void){
 emptyFiles.stringValue=@"正在读取共享目录…";
 requestID++;[rows removeAllObjects];[table reloadData];
 remoteLabel.stringValue=ready?@"正在读取 Windows…":@"等待 Windows 连接";
 dataPacket(packet('L',[trail.lastObject[@"id"] intValue],requestID,NULL,0));
}
static void share(NSURL *url){
 generation++;shared=url.URLByResolvingSymlinksInPath;[grants removeAllObjects];[indexByURL removeAllObjects];
 [shareAction setFrameOrigin:NSMakePoint(url?385:509,441)];
 folderLabel.stringValue=url?[@"本机共享   " stringByAppendingString:url.path]:@"本机未共享目录";
 dataPacket(packet('V',0,0,NULL,0));
}
static void progress(NSString *action,uint64_t done,uint64_t total){
 double value=total?100.0*done/total:100;
 dispatch_async(dispatch_get_main_queue(),^{
  meter.doubleValue=value;progressLabel.stringValue=[NSString stringWithFormat:@"%@ %.0f%%",action,value];
 });
}
static void serve(int token,int seq){
 NSURL *base=shared,*dir=token?grants[@(token)]:base;
 if(testMode)printf("Serve %d allowed=%d\n",token,allowed(base,dir));
 if(!allowed(base,dir)){dataPacket(packet('N',-1,seq,NULL,0));return;}
 int version=generation;
 dispatch_async(browserIO,^{
  NSArray *entries=[NSFileManager.defaultManager contentsOfDirectoryAtURL:dir includingPropertiesForKeys:nil options:NSDirectoryEnumerationSkipsHiddenFiles error:nil];
  int count=0;
  for(NSURL *entry in entries){@autoreleasepool{
   if(failed||generation!=version)return;
   NSURL *url=[dir URLByAppendingPathComponent:entry.lastPathComponent isDirectory:entry.hasDirectoryPath];
   if(testMode)printf("Entry %s allowed=%d\n",url.lastPathComponent.UTF8String,allowed(base,url));
   if(!allowed(base,url))continue;
   NSDictionary *attr=[NSFileManager.defaultManager attributesOfItemAtPath:url.path error:nil];
   if(!attr)continue;
   int64_t size=[attr[NSFileType] isEqual:NSFileTypeDirectory]?-1:[attr[NSFileSize] longLongValue];
   NSData *name=[url.lastPathComponent dataUsingEncoding:NSUTF8StringEncoding];
   if(!name.length||name.length>1000)continue;
   __block int item=0;
   dispatch_sync(dispatch_get_main_queue(),^{
    if(version!=generation)return;
    NSNumber *key=indexByURL[url];
    if(!key){key=@(++serialID);indexByURL[url]=key;grants[key]=url;}
    item=key.intValue;
   });
   if(!item)return;
   Packet b=packet('J',item,seq,NULL,0);
   memcpy(b.data,&size,8);memcpy(b.data+8,name.bytes,name.length);b.n=(int)name.length+8;
   writeUSB(b);if(++count==5000)break;
  }}
  if(generation==version)writeUSB(packet('N',entries?(count==5000?1:0):-2,seq,NULL,0));
 });
}
static void sendScoped(NSArray<NSURL*> *urls,int version);
static void browserReceive(Packet b){
 dispatch_async(dispatch_get_main_queue(),^{
  if(!ready||failed)return;
  switch(b.op){
   case 'L':serve(b.x,b.y);break;
   case 'G':{
    NSURL *url=grants[@(b.x)];
    if(!allowed(shared,url)||busy||(url.hasDirectoryPath&&b.y!=1)){dataPacket(packet('N',-3,0,NULL,0));return;}
    sendScoped(@[url],generation);break;
   }
   case 'V':[trail removeAllObjects];browse();break;
   case 'J':{
    if(b.y!=requestID||b.n<9||rows.count>=5000)return;
    int64_t size;memcpy(&size,b.data,8);
    NSString *name=[[NSString alloc]initWithBytes:b.data+8 length:b.n-8 encoding:NSUTF8StringEncoding];
    if(name)[rows addObject:@{@"name":name,@"id":@(b.x),@"size":@(size)}];break;
   }
   case 'N':
    if(b.x==-3){note(@"对方忙或文件不可用，请刷新");return;}
    if(b.y!=requestID)return;
    [rows sortUsingDescriptors:@[[NSSortDescriptor sortDescriptorWithKey:@"name" ascending:YES selector:@selector(localizedStandardCompare:)]]];
    [table reloadData];
    emptyFiles.hidden=rows.count>0;
    emptyFiles.stringValue=b.x<0?@"请先在 Windows 的「文件与共享」中选择目录":@"这个文件夹是空的";
    remoteLabel.stringValue=b.x<0?@"Windows 未共享或目录不可访问":[NSString stringWithFormat:@"Windows / %@  ·  %lu 项%@",trail.lastObject[@"name"]?:@"共享目录",(unsigned long)rows.count,b.x==1?@"（前 5000 项）":@""];
    break;
  }
 });
}
static NSTextField *label(NSView *parent,NSString *s,int x,int y,int w){
 NSTextField *v=[NSTextField labelWithString:s];v.frame=NSMakeRect(x,y,w,24);
 v.lineBreakMode=NSLineBreakByTruncatingMiddle;[parent addSubview:v];return v;
}
static NSButton *action(NSView *parent,NSString *s,SEL selector,int x,int y,int w){
 NSButton *v=[NSButton buttonWithTitle:s target:parent action:selector];
 if(selector==@selector(reconnect:))retryButton=v;
 if(selector==@selector(pick:)){sendAction=v;v.keyEquivalent=@"o";}
 if(selector==@selector(cancelTransfer:))cancelAction=v;
 if(selector==@selector(saveSelection:))downloadAction=v;
 if(selector==@selector(up:)){parentAction=v;v.keyEquivalent=[NSString stringWithFormat:@"%C",(unichar)NSUpArrowFunctionKey];}
 if(selector==@selector(refresh:)){refreshAction=v;v.keyEquivalent=@"r";}
 if(selector==@selector(controlAction:))controlAction=v;
 if(v.keyEquivalent.length)v.keyEquivalentModifierMask=NSEventModifierFlagCommand;
 v.frame=NSMakeRect(x,y,w,32);[parent addSubview:v];return v;
}
static void setupBrowser(NSView *v){
 browserIO=dispatch_queue_create("LinkBridge.browser",DISPATCH_QUEUE_SERIAL);
 rows=[NSMutableArray array];trail=[NSMutableArray array];grants=[NSMutableDictionary dictionary];indexByURL=[NSMutableDictionary dictionary];
 // Status header
 NSImageView *logo=[[NSImageView alloc]initWithFrame:NSMakeRect(20,730,56,56)];
 logo.image=NSApp.applicationIconImage;[v addSubview:logo];
 linkState=label(v,@"正在检测对拷线…",86,752,360);
 linkState.font=[NSFont systemFontOfSize:19 weight:NSFontWeightSemibold];
 guide=label(v,@"按 F9 切换键鼠控制",86,724,440);
 guide.textColor=NSColor.secondaryLabelColor;
 action(v,@"立即重试",@selector(reconnect:),450,750,110);
 NSPopUpButton *more=[[NSPopUpButton alloc]initWithFrame:NSMakeRect(570,750,80,32) pullsDown:YES];
 [more addItemWithTitle:@"更多"];
 // Grouped like the Windows panel's settings sections: 连接与授权 → 键鼠 → 诊断 → 界面
 NSMenuItem *wheel=[more.menu addItemWithTitle:@"允许对端控制本机" action:@selector(toggleControlAllowed:) keyEquivalent:@""];
 allowControl=controlAllowed();wheel.target=v;wheel.state=allowControl?NSControlStateValueOn:NSControlStateValueOff;
 [more.menu addItemWithTitle:@"打开辅助功能权限…" action:@selector(permission:) keyEquivalent:@""].target=v;
 [more.menu addItemWithTitle:@"打开输入监控权限…" action:@selector(permissionInput:) keyEquivalent:@""].target=v;
 [more.menu addItemWithTitle:@"重新检测权限" action:@selector(checkAccess:) keyEquivalent:@""].target=v;
 [more.menu addItem:NSMenuItem.separatorItem];
 NSMenuItem *ctrlWinItem=[more.menu addItemWithTitle:@"Control 键作为 Windows 键（Win）" action:@selector(toggleCtrlAsWin:) keyEquivalent:@""];
 ctrlWinItem.target=v;ctrlWinItem.state=atomic_load(&reverseCtrlToWin)?NSControlStateValueOn:NSControlStateValueOff;
 NSMenuItem *wheelItem=[more.menu addItemWithTitle:@"Windows 鼠标滚轮" action:nil keyEquivalent:@""];
 wheelMenu=[[NSMenu alloc]initWithTitle:@"Windows 鼠标滚轮"];wheelItem.submenu=wheelMenu;
 for(NSString *title in @[@"自动（识别 Mos）",@"原始方向",@"反转方向"]){
  NSMenuItem *item=[wheelMenu addItemWithTitle:title action:@selector(chooseWheelMode:) keyEquivalent:@""];
  item.target=v;item.tag=wheelMenu.numberOfItems-1;
 }
 [wheelMenu addItem:NSMenuItem.separatorItem];
 wheelRoute=[wheelMenu addItemWithTitle:@"Mos 运行时直接发送到指针下的窗口" action:@selector(toggleWheelRoute:) keyEquivalent:@""];
 wheelRoute.target=v;
 wheelCompatibility=[wheelMenu addItemWithTitle:@"像素滚动（可选）" action:@selector(toggleWheelCompatibility:) keyEquivalent:@""];
 wheelCompatibility.target=v;
 [wheelMenu addItemWithTitle:@"测试本机滚轮直送" action:@selector(testWheelDelivery:) keyEquivalent:@""].target=v;
 updateWheelPolicy();
 [more.menu addItem:NSMenuItem.separatorItem];
 [more.menu addItemWithTitle:@"键鼠诊断…" action:@selector(inputDiagnostics:) keyEquivalent:@""].target=v;
 [more.menu addItemWithTitle:@"复制诊断摘要" action:@selector(copyDiagnostics:) keyEquivalent:@""].target=v;
 [more.menu addItemWithTitle:@"在 Finder 中显示应用" action:@selector(reveal:) keyEquivalent:@""].target=v;
 [more.menu addItem:NSMenuItem.separatorItem];
 [more.menu addItemWithTitle:@"隐藏到菜单栏" action:@selector(background:) keyEquivalent:@""].target=v;
 [v addSubview:more];
 // Peer role strip
 NSBox *roleBar=[[NSBox alloc]initWithFrame:NSMakeRect(24,682,626,36)];
 roleBar.boxType=NSBoxCustom;roleBar.titlePosition=NSNoTitle;roleBar.cornerRadius=10;roleBar.borderWidth=0;
 roleBar.fillColor=[NSColor.controlAccentColor colorWithAlphaComponent:.07];[v addSubview:roleBar];
 roleLabel=label(v,@"协议协商中",36,690,170);roleLabel.textColor=NSColor.secondaryLabelColor;
 directionLabel=label(v,@"等待对端",210,690,320);
 directionLabel.font=[NSFont systemFontOfSize:13 weight:NSFontWeightSemibold];
 action(v,@"请求控制",@selector(controlAction:),540,684,100);
 // Relationship canvas: two device tiles joined by a direction arc
 NSBox *peerCard=[[NSBox alloc]initWithFrame:NSMakeRect(24,584,626,94)];
 peerCard.boxType=NSBoxCustom;peerCard.titlePosition=NSNoTitle;peerCard.cornerRadius=16;peerCard.borderWidth=1;
 peerCard.borderColor=[NSColor separatorColor];[v addSubview:peerCard];
 NSImageView *selfIcon=[[NSImageView alloc]initWithFrame:NSMakeRect(40,608,40,40)];
 selfIcon.image=[NSImage imageWithSystemSymbolName:@"desktopcomputer" accessibilityDescription:@"本机"];
 selfIcon.contentTintColor=NSColor.controlAccentColor;[v addSubview:selfIcon];
 label(v,@"本机",90,626,80).font=[NSFont systemFontOfSize:14 weight:NSFontWeightSemibold];
 NSTextField *selfName=label(v,deviceName(),90,606,200);selfName.font=[NSFont systemFontOfSize:11];selfName.textColor=NSColor.secondaryLabelColor;
 NSTextField *link=label(v,@"⇢",300,610,30);link.frame=NSMakeRect(300,610,30,36);link.font=[NSFont systemFontOfSize:26 weight:NSFontWeightLight];link.textColor=NSColor.controlAccentColor;link.alignment=NSTextAlignmentCenter;
 NSImageView *peerIcon=[[NSImageView alloc]initWithFrame:NSMakeRect(410,608,40,40)];
 peerIcon.image=[NSImage imageWithSystemSymbolName:@"desktopcomputer" accessibilityDescription:@"对端"];
 peerIcon.contentTintColor=NSColor.secondaryLabelColor;[v addSubview:peerIcon];
 label(v,@"对端",460,626,80).font=[NSFont systemFontOfSize:14 weight:NSFontWeightSemibold];
 peerNameLabel=label(v,@"等待发现",460,606,180);peerNameLabel.font=[NSFont systemFontOfSize:11];peerNameLabel.textColor=NSColor.secondaryLabelColor;
 // Capability row
 tips=[NSButton checkboxWithTitle:@"操作提示" target:v action:@selector(toggleTips:)];
 tips.frame=NSMakeRect(558,586,100,26);[v addSubview:tips];
 tips.state=[NSUserDefaults.standardUserDefaults boolForKey:@"quiet"]?0:1;
 status=label(v,@"双击文件下载，双击文件夹打开",24,13,626);
 status.textColor=NSColor.secondaryLabelColor;status.font=[NSFont systemFontOfSize:12];status.hidden=!tips.state;
 label(v,@"剪贴板同步",24,586,100).font=[NSFont systemFontOfSize:13 weight:NSFontWeightMedium];
 syncBox=[NSButton checkboxWithTitle:@"文本" target:v action:@selector(toggleTextSync:)];
 syncBox.frame=NSMakeRect(132,586,75,26);[v addSubview:syncBox];
 fileBox=[NSButton checkboxWithTitle:@"文件" target:v action:@selector(toggleFileClip:)];
 fileBox.frame=NSMakeRect(214,586,87,26);[v addSubview:fileBox];
 fileBox.toolTip=@"两端都开启后，可复制和粘贴文件";
  id textPref=[NSUserDefaults.standardUserDefaults objectForKey:@"textSync"];
  id filePref=[NSUserDefaults.standardUserDefaults objectForKey:@"fileSync"];
  syncBox.state=textPref?([textPref boolValue]?NSControlStateValueOn:NSControlStateValueOff):NSControlStateValueOn;
  fileBox.state=filePref?([filePref boolValue]?NSControlStateValueOn:NSControlStateValueOff):NSControlStateValueOff;
 // Transfer card
 transferBox=[[NSBox alloc]initWithFrame:NSMakeRect(24,452,626,120)];
 transferBox.boxType=NSBoxCustom;transferBox.titlePosition=NSNoTitle;
 transferBox.cornerRadius=16;transferBox.borderWidth=0;transferBox.fillColor=[NSColor.controlAccentColor colorWithAlphaComponent:.065];
 [v addSubview:transferBox];
 NSImageView *icon=[[NSImageView alloc]initWithFrame:NSMakeRect(46,510,38,38)];
 icon.image=[NSImage imageWithSystemSymbolName:@"arrow.up.doc" accessibilityDescription:@"发送"];
 icon.imageScaling=NSImageScaleProportionallyUpOrDown;icon.contentTintColor=NSColor.controlAccentColor;[v addSubview:icon];
 label(v,@"发送到对端",100,530,262).font=[NSFont systemFontOfSize:16 weight:NSFontWeightSemibold];
 label(v,@"拖放文件或文件夹到窗口",100,504,300).textColor=NSColor.secondaryLabelColor;
 action(v,@"打开收件箱",@selector(inbox:),383,511,118);
 action(v,@"选择文件",@selector(pick:),510,511,120);
 sendAction.bezelColor=NSColor.controlAccentColor;
 action(v,@"取消发送",@selector(cancelTransfer:),510,511,120);cancelAction.hidden=YES;
 meter=[[NSProgressIndicator alloc]initWithFrame:NSMakeRect(46,475,452,12)];
 meter.indeterminate=NO;meter.maxValue=100;[v addSubview:meter];
 progressLabel=label(v,@"",510,466,120);progressLabel.alignment=NSTextAlignmentRight;
 progressLabel.font=[NSFont monospacedDigitSystemFontOfSize:12 weight:NSFontWeightRegular];
 // Share + remote list
 folderLabel=label(v,@"本机未共享目录",24,418,360);
 folderLabel.textColor=NSColor.secondaryLabelColor;
 shareAction=action(v,@"选择共享目录",@selector(choose:),509,414,141);
 unshareAction=action(v,@"停止共享",@selector(unshare:),536,414,114);
 NSBox *divider=[[NSBox alloc]initWithFrame:NSMakeRect(24,398,626,1)];divider.boxType=NSBoxSeparator;[v addSubview:divider];
 remoteLabel=label(v,@"对端文件",24,356,328);
 remoteLabel.font=[NSFont systemFontOfSize:15 weight:NSFontWeightSemibold];
 action(v,@"上一级",@selector(up:),348,352,86);
 action(v,@"刷新",@selector(refresh:),444,352,76);
 action(v,@"下载所选",@selector(saveSelection:),530,352,120);
 NSScrollView *scroll=[[NSScrollView alloc]initWithFrame:NSMakeRect(24,80,626,258)];
 scroll.hasVerticalScroller=YES;scroll.borderType=NSNoBorder;scroll.wantsLayer=YES;scroll.layer.cornerRadius=10;scroll.layer.masksToBounds=YES;
 table=[[NSTableView alloc]initWithFrame:scroll.bounds];table.usesAlternatingRowBackgroundColors=NO;
 for(NSString *key in @[@"name",@"size"]){
  NSTableColumn *c=[[NSTableColumn alloc]initWithIdentifier:key];
  c.width=[key isEqual:@"name"]?430:160;c.title=[key isEqual:@"name"]?@"名称":@"类型 / 大小";[table addTableColumn:c];
 }
  table.rowHeight=32;table.intercellSpacing=NSMakeSize(8,3);
  table.dataSource=(id)v;table.target=v;table.doubleAction=@selector(download:);scroll.documentView=table;[v addSubview:scroll];
  emptyFiles=label(v,@"连接后可浏览对端共享的文件",48,200,578);
  emptyFiles.alignment=NSTextAlignmentCenter;emptyFiles.textColor=NSColor.secondaryLabelColor;
  sendAction.enabled=downloadAction.enabled=parentAction.enabled=refreshAction.enabled=NO;
  unshareAction.hidden=YES;
  change=NSPasteboard.generalPasteboard.changeCount;
}
