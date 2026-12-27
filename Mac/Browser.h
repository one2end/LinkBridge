// All view state and the local grant table live on the main queue.
static NSButton *shareAction,*unshareAction,*sendAction,*cancelAction,*downloadAction,*parentAction,*refreshAction,*controlAction;
static NSTextField *roleLabel,*directionLabel,*peerNameLabel;
static NSBox *transferBox;
static NSTextField *emptyFiles;
static NSTextField *folderLabel,*remoteLabel,*progressLabel;
static NSProgressIndicator *meter;
static NSSwitch *tips;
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
 folderLabel.stringValue=url?[@"本机共享   " stringByAppendingString:url.path]:@"本机未共享目录";
 if(unshareAction)unshareAction.hidden=!url;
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
// ---------------------------------------------------------------------------
// 1.7.0 Mac panel UI (AppKit): neutral card surfaces, four tabs, shared
// semantics with the Windows panel.  All existing state variables and packet
// handling above are unchanged; this layer only lays out and refreshes views.
// ---------------------------------------------------------------------------
static NSColor *lbRGB(uint32_t rgb){
 return [NSColor colorWithSRGBRed:((rgb>>16)&255)/255.0 green:((rgb>>8)&255)/255.0 blue:(rgb&255)/255.0 alpha:1];
}
static NSColor *lbBG(void){return lbRGB(0x0b0c0e);}
static NSColor *lbBG2(void){return lbRGB(0x0e1013);}
static NSColor *lbPanel(void){return lbRGB(0x131518);}
static NSColor *lbPanel2(void){return lbRGB(0x181b1f);}
static NSColor *lbInk(void){return lbRGB(0xeceef2);}
static NSColor *lbInk2(void){return lbRGB(0xb3b9c4);}
static NSColor *lbMuted(void){return lbRGB(0x7d8491);}
static NSColor *lbFaint(void){return lbRGB(0x585f6b);}
static NSColor *lbAccent(void){return lbRGB(0x6c86ee);}
static NSColor *lbAccent2(void){return lbRGB(0x93a7ff);}
static NSColor *lbOk(void){return lbRGB(0x3fcb95);}
static NSColor *lbWarn(void){return lbRGB(0xe9b25e);}
static NSColor *lbDanger(void){return lbRGB(0xf27c7c);}
static NSColor *lbViolet(void){return lbRGB(0xb9a6ff);}
static NSColor *lbLine(void){return [NSColor colorWithSRGBRed:1 green:1 blue:1 alpha:0.065];}
static NSColor *lbLine2(void){return [NSColor colorWithSRGBRed:1 green:1 blue:1 alpha:0.038];}

static NSTextField *lbText(NSView *parent,NSString *s,NSRect r,CGFloat size,NSFontWeight weight,NSColor *color){
 NSTextField *t=[NSTextField labelWithString:s];
 t.frame=r;t.font=[NSFont systemFontOfSize:size weight:weight];t.textColor=color;
 t.lineBreakMode=NSLineBreakByTruncatingMiddle;t.usesSingleLineMode=YES;t.maximumNumberOfLines=1;
 [parent addSubview:t];return t;
}
static NSTextField *lbWrap(NSView *parent,NSString *s,NSRect r,CGFloat size,NSFontWeight weight,NSColor *color){
 NSTextField *t=[NSTextField labelWithString:s];
 t.frame=r;t.font=[NSFont systemFontOfSize:size weight:weight];t.textColor=color;
 t.lineBreakMode=NSLineBreakByWordWrapping;t.usesSingleLineMode=NO;t.maximumNumberOfLines=0;
 t.cell.wraps=YES;
 [parent addSubview:t];return t;
}
static NSBox *lbCard(NSView *parent,NSRect r){
 NSBox *b=[[NSBox alloc]initWithFrame:r];
 b.boxType=NSBoxCustom;b.titlePosition=NSNoTitle;b.borderType=NSNoBorder;
 b.cornerRadius=14;b.borderWidth=1;b.borderColor=lbLine();b.fillColor=lbPanel();
 [parent addSubview:b];return b;
}
static NSBox *lbInset(NSView *parent,NSRect r){
 NSBox *b=[[NSBox alloc]initWithFrame:r];
 b.boxType=NSBoxCustom;b.titlePosition=NSNoTitle;b.borderType=NSNoBorder;
 b.cornerRadius=10;b.borderWidth=1;b.borderColor=lbLine2();b.fillColor=lbBG2();
 [parent addSubview:b];return b;
}
static void lbHairline(NSView *parent,NSRect r){
 NSView *line=[[NSView alloc]initWithFrame:r];line.wantsLayer=YES;line.layer.backgroundColor=lbLine2().CGColor;
 [parent addSubview:line];
}
static NSButton *lbButton(NSView *parent,NSString *title,SEL sel,NSRect r,BOOL primary){
 NSButton *b=[NSButton buttonWithTitle:title target:parent action:sel];
 b.frame=r;b.bezelStyle=NSBezelStyleRounded;b.controlSize=NSControlSizeSmall;
 b.font=[NSFont systemFontOfSize:12 weight:primary?NSFontWeightSemibold:NSFontWeightMedium];
 if(primary){b.bezelColor=lbAccent();b.contentTintColor=[NSColor whiteColor];}
 [parent addSubview:b];return b;
}
static NSSwitch *lbSwitch(NSView *parent,SEL sel,NSRect r,BOOL on,NSString *tip){
 NSSwitch *s=[[NSSwitch alloc]initWithFrame:r];
 s.controlSize=NSControlSizeSmall;s.state=on?NSControlStateValueOn:NSControlStateValueOff;
 s.target=parent;s.action=sel;s.toolTip=tip;
 [parent addSubview:s];return s;
}
static void lbSymbol(NSView *parent,NSString *name,NSRect r,NSColor *tint){
 NSImageView *i=[[NSImageView alloc]initWithFrame:r];
 i.image=[NSImage imageWithSystemSymbolName:name accessibilityDescription:nil];
 i.contentTintColor=tint;i.imageScaling=NSImageScaleProportionallyUpOrDown;
 [parent addSubview:i];
}

static NSString *lbTabNames[4];
static NSView *lbPageViews[4];
static NSButton *lbTabButtons[4];
static NSView *lbTabUnderline;
static NSArray<NSString*> *lbStatTitles;
static NSBox *lbPill;
static NSTextField *lbPillText;
static NSButton *lbStatIcons[6];
static NSSwitch *lbAllowSwitch,*lbCtrlSwitch,*lbEdgeSwitch;
static NSMenuItem *lbAllowItem,*lbCtrlItem;
static NSTextField *lbShareTag,*lbDiagState,*lbDiagKey,*lbDiagClip,*lbDiagFile;
static NSTextField *lbAXState,*lbListenState,*lbDiagDetail,*lbDiagEvents;
static NSMutableArray<NSDictionary*> *lbEvents;
static NSString *lbEventSignature;
static NSInteger lbDiagCycle;
static BOOL lbTabKeysActive=YES;

static void lbStyleTab(NSInteger i,BOOL on){
 if(!lbTabButtons[i])return;
 NSFont *font=[NSFont systemFontOfSize:12.5 weight:on?NSFontWeightSemibold:NSFontWeightMedium];
 lbTabButtons[i].attributedTitle=[[NSAttributedString alloc]initWithString:lbTabNames[i] attributes:@{
  NSFontAttributeName:font,NSForegroundColorAttributeName:on?lbInk():lbMuted()}];
 lbTabButtons[i].contentTintColor=on?lbAccent2():lbMuted();
}
static void lbSelectPage(NSInteger index){
 if(index<0||index>3||!lbPageViews[index])return;
 for(NSInteger i=0;i<4;i++){
  lbPageViews[i].hidden=i!=index;
  lbStyleTab(i,i==index);
 }
 NSRect f=lbTabButtons[index].frame;
 lbTabUnderline.frame=NSMakeRect(f.origin.x,666,f.size.width,3);
}
// While either side is being controlled, number keys belong to the remote
// desktop, not to the local page tabs.
static void lbSyncTabShortcuts(void){
 BOOL want=!(control||atomic_load(&reverseActive));
 if(want==lbTabKeysActive)return;
 lbTabKeysActive=want;
 for(NSInteger i=0;i<4;i++)
  lbTabButtons[i].keyEquivalent=want?[NSString stringWithFormat:@"%ld",(long)(i+1)]:@"";
}
static void lbStyleStat(NSInteger i,BOOL on){
 NSButton *b=lbStatIcons[i];if(!b)return;
 NSFont *font=[NSFont systemFontOfSize:10 weight:NSFontWeightMedium];
 b.attributedTitle=[[NSAttributedString alloc]initWithString:lbStatTitles[i] attributes:@{
  NSFontAttributeName:font,NSForegroundColorAttributeName:on?lbOk():lbMuted()}];
 b.contentTintColor=on?lbOk():lbMuted();
 b.layer.backgroundColor=(on?[lbOk() colorWithAlphaComponent:0.10]:[NSColor clearColor]).CGColor;
}
static NSString *lbStateDescription(NSColor **toneOut){
 NSColor *tone=lbMuted();NSString *name=session.peerName.length?session.peerName:@"对端";
 NSString *s;
 if(failed||recovering){tone=lbWarn();s=lastFault.length?[@"连接中断 · " stringByAppendingString:lastFault]:@"连接中断 · 正在自动重连";}
 else if(session.requesting){tone=lbWarn();s=@"正在请求控制对端 · 等待确认";}
 else if(control){tone=lbViolet();s=[name stringByAppendingString:@" 正在控制本机"];}
 else if(atomic_load(&reverseActive)){tone=lbAccent2();s=[@"正在控制 " stringByAppendingString:name];}
 else if(ready){
  if(!authorized||!allowControl||!CGPreflightListenEventAccess()){tone=lbWarn();s=@"文件已连接 · 键鼠待授权";}
  else{tone=lbOk();s=@"键鼠与文件通道就绪";}
 }else if(connected){tone=lbWarn();s=@"文件通道握手";}
 else if(occupied){tone=lbWarn();s=@"USB 接口被外接程序占用";}
 else if(sessionOpen){s=@"已检测到对拷线 · 等待对端";}
 else{s=@"未连接";}
 if(toneOut)*toneOut=tone;
 return s;
}
static void lbAddEvent(NSString *text,NSColor *tone){
 if(!text.length)return;
 if(!lbEvents)lbEvents=[NSMutableArray array];
 static NSDateFormatter *fmt;static dispatch_once_t once;
 dispatch_once(&once,^{fmt=[NSDateFormatter new];fmt.dateFormat=@"HH:mm:ss";});
 [lbEvents addObject:@{@"t":[fmt stringFromDate:NSDate.date],@"text":text,@"tone":tone?:lbMuted()}];
 if(lbEvents.count>16)[lbEvents removeObjectAtIndex:0];
}
static void lbTrackEvents(void){
 NSColor *tone=nil;NSString *nowState=lbStateDescription(&tone);
 if(!lbEventSignature){lbEventSignature=[nowState copy];lbAddEvent(@"应用已启动",lbMuted());return;}
 if(![lbEventSignature isEqualToString:nowState]){
  lbEventSignature=[nowState copy];
  lbAddEvent(nowState,tone);
 }
}
static NSString *lbDiagnosticsBody(void){
 @synchronized(reverseInputLock()){
  NSString *owner=control?@"Windows 控制 Mac":atomic_load(&reverseActive)?@"Mac 控制 Windows":@"本机控制";
  BOOL tapOK=reverseTap&&CFMachPortIsValid(reverseTap)&&CGEventTapIsEnabled(reverseTap);
  int side=atomic_load(&reverseWindowsSide);
  NSString *sideText=(side>=0&&side<4)?@[@"右侧",@"左侧",@"上方",@"下方"][side]:@"未同步";
  return [NSString stringWithFormat:
   @"%@ · 监听%@ · 空闲睡眠%@ · Mac 在 Windows %@\n辅助功能 %@ · 输入监控 %@\n反向进入 %lu · 退出 %lu · 确认超时 %lu · 监听停用 %lu · 队列溢出 %lu\n待发送 %u · 定位失败 %lu · 未映射按键 %lu\nWindows 滚轮 收到 %u · 投递 %u · 直送 %u · 回环 %u · %@\n最近中断 %@",
   owner,tapOK?@"正常":@"未启动",lbSleepAssertion?@"已阻止":@"允许",sideText,AXIsProcessTrusted()?@"已授权":@"未授权",CGPreflightListenEventAccess()?@"已授权":@"未授权",
   reverseStats.entries,reverseStats.exits,reverseStats.ackTimeouts,reverseStats.tapDisabled,reverseStats.overflows,
   (unsigned)pendingInput.count,reverseStats.warpFailures,reverseStats.unmappedKeys,
   atomic_load(&wheelReceived),atomic_load(&wheelPosted),atomic_load(&wheelDirectCount),atomic_load(&reverseStats.wheelLoopback),
   legacyWheel?@"按行":@"像素",lastFault?:@"无"];
 }
}
static void refreshBrowserChrome(void){
 if(!lbPillText)return;
 NSString *pill=@"检测中";NSColor *tone=lbMuted();
 if(failed||recovering){pill=@"重连中";tone=lbWarn();}
 else if(ready){pill=@"已连接";tone=lbOk();}
 else if(connected){pill=@"连接中";tone=lbWarn();}
 else if(occupied){pill=@"占用中";tone=lbWarn();}
 lbPillText.stringValue=[@"●  " stringByAppendingString:pill];
 lbPillText.textColor=tone;
 lbPill.fillColor=[tone colorWithAlphaComponent:0.10];lbPill.borderColor=[tone colorWithAlphaComponent:0.32];
 BOOL tones[6]={
  syncBox.state==NSControlStateValueOn,
  fileBox.state==NSControlStateValueOn,
  atomic_load(&reverseEdgeEnabled),
  allowControl,
  shared!=nil,
  ready
 };
 for(NSInteger i=0;i<6;i++)lbStyleStat(i,tones[i]);
 if(lbAllowSwitch)lbAllowSwitch.state=allowControl?NSControlStateValueOn:NSControlStateValueOff;
 if(lbAllowItem)lbAllowItem.state=allowControl?NSControlStateValueOn:NSControlStateValueOff;
 if(lbCtrlSwitch)lbCtrlSwitch.state=atomic_load(&reverseCtrlToWin)?NSControlStateValueOn:NSControlStateValueOff;
 if(lbCtrlItem)lbCtrlItem.state=atomic_load(&reverseCtrlToWin)?NSControlStateValueOn:NSControlStateValueOff;
 if(lbEdgeSwitch)lbEdgeSwitch.state=atomic_load(&reverseEdgeEnabled)?NSControlStateValueOn:NSControlStateValueOff;
 if(lbShareTag){
  lbShareTag.stringValue=shared?@"共享中":@"未共享";
  lbShareTag.textColor=shared?lbOk():lbMuted();
  lbShareTag.layer.backgroundColor=(shared?[lbOk() colorWithAlphaComponent:0.12]:[lbMuted() colorWithAlphaComponent:0.06]).CGColor;
  lbShareTag.layer.borderColor=(shared?[lbOk() colorWithAlphaComponent:0.30]:lbLine()).CGColor;
 }
 if(shareAction)shareAction.title=shared?@"更换共享目录":@"选择共享目录";
 if(lbDiagState&&(lbDiagCycle++&3)==0){
  NSColor *stateTone=lbMuted();
  NSString *state=lbStateDescription(&stateTone);
  lbDiagState.stringValue=state;lbDiagState.textColor=stateTone;
  lbDiagKey.stringValue=control?@"对端控制本机":atomic_load(&reverseActive)?@"本机控制对端":!authorized?@"未授权":!CGPreflightListenEventAccess()?@"待授权":allowControl?@"待命":@"已禁止";
  lbDiagKey.textColor=(control||atomic_load(&reverseActive))?lbAccent2():(authorized&&allowControl&&CGPreflightListenEventAccess())?lbInk():lbWarn();
  BOOL textOn=syncBox.state==NSControlStateValueOn,fileOn=fileBox.state==NSControlStateValueOn;
  lbDiagClip.stringValue=textOn&&fileOn?@"文本 + 文件":textOn?@"文本":fileOn?@"文件":@"已关闭";
  lbDiagFile.stringValue=ready?@"已就绪":@"未连接";
  lbDiagFile.textColor=ready?lbOk():lbMuted();
  lbAXState.stringValue=AXIsProcessTrusted()?@"已授权":@"未授权";
  lbAXState.textColor=AXIsProcessTrusted()?lbOk():lbWarn();
  lbListenState.stringValue=CGPreflightListenEventAccess()?@"已授权":@"未授权";
  lbListenState.textColor=CGPreflightListenEventAccess()?lbOk():lbWarn();
  NSString *detail=lbDiagnosticsBody();
  if(![lbDiagDetail.stringValue isEqualToString:detail])lbDiagDetail.stringValue=detail;
  lbTrackEvents();
  NSMutableAttributedString *out=[[NSMutableAttributedString alloc]init];
  NSInteger start=MAX((NSInteger)0,(NSInteger)lbEvents.count-5);
  NSFont *timeFont=[NSFont monospacedDigitSystemFontOfSize:10 weight:NSFontWeightRegular];
  NSFont *textFont=[NSFont systemFontOfSize:10.5 weight:NSFontWeightRegular];
  for(NSInteger i=start;i<(NSInteger)lbEvents.count;i++){
   NSDictionary *e=lbEvents[i];
   if(i>start)[out appendAttributedString:[[NSAttributedString alloc]initWithString:@"\n"]];
   [out appendAttributedString:[[NSAttributedString alloc]initWithString:[e[@"t"] stringByAppendingString:@"  "] attributes:@{NSFontAttributeName:timeFont,NSForegroundColorAttributeName:lbFaint()}]];
   [out appendAttributedString:[[NSAttributedString alloc]initWithString:e[@"text"] attributes:@{NSFontAttributeName:textFont,NSForegroundColorAttributeName:e[@"tone"]?:lbInk2()}]];
  }
  lbDiagEvents.attributedStringValue=out;
 }
}

static NSView *lbPage(NSView *root,NSInteger index){
 NSView *p=[[NSView alloc]initWithFrame:NSMakeRect(0,34,674,628)];
 p.autoresizingMask=NSViewWidthSizable;
 p.hidden=index!=0;
 [root addSubview:p];
 lbPageViews[index]=p;
 return p;
}

static void lbBuildDevicePage(NSView *p,NSView *v){
 lbCard(p,NSMakeRect(16,518,642,100));
 lbText(p,@"连接",NSMakeRect(30,596,80,16),11.5,NSFontWeightMedium,lbMuted());
 roleLabel=lbText(p,@"协议协商中",NSMakeRect(30,573,180,18),11.5,NSFontWeightRegular,lbMuted());
 directionLabel=lbText(p,@"等待对端",NSMakeRect(30,547,470,24),13.5,NSFontWeightSemibold,lbInk());
 guide=lbText(p,@"按 F9 切换键鼠控制",NSMakeRect(30,521,470,20),11.5,NSFontWeightRegular,lbMuted());
 controlAction=lbButton(p,@"请求控制对端",@selector(controlAction:),NSMakeRect(522,558,118,32),YES);
 controlAction.enabled=NO;
 retryButton=lbButton(p,@"立即重试",@selector(reconnect:),NSMakeRect(522,520,118,28),NO);

 lbCard(p,NSMakeRect(16,398,642,108));
 lbText(p,@"设备",NSMakeRect(30,486,80,16),11.5,NSFontWeightMedium,lbMuted());
 lbSymbol(p,@"desktopcomputer",NSMakeRect(42,434,36,36),lbAccent());
 lbText(p,@"本机",NSMakeRect(88,460,100,18),13,NSFontWeightSemibold,lbInk());
 NSTextField *selfName=lbText(p,deviceName(),NSMakeRect(88,434,200,18),11.5,NSFontWeightRegular,lbMuted());
 selfName.lineBreakMode=NSLineBreakByTruncatingMiddle;
 lbSymbol(p,@"arrow.left.arrow.right",NSMakeRect(298,440,40,28),lbAccent2());
 lbSymbol(p,@"desktopcomputer",NSMakeRect(400,434,36,36),lbMuted());
 lbText(p,@"对端",NSMakeRect(446,460,100,18),13,NSFontWeightSemibold,lbInk());
 peerNameLabel=lbText(p,@"等待发现",NSMakeRect(446,434,200,18),11.5,NSFontWeightRegular,lbMuted());

 lbCard(p,NSMakeRect(16,104,642,284));
 lbText(p,@"共享与控制",NSMakeRect(30,368,200,16),11.5,NSFontWeightMedium,lbMuted());
 NSTextField *trust=lbText(p,@"仅连接可信设备",NSMakeRect(444,368,200,16),10.5,NSFontWeightRegular,lbFaint());
 trust.alignment=NSTextAlignmentRight;
 lbInset(p,NSMakeRect(30,300,614,56));
 lbStatTitles=@[@"剪贴板",@"文件",@"跨屏",@"对端控",@"共享",@"滚轮"];
 NSArray<NSString*> *symbols=@[@"doc.on.clipboard",@"doc.on.doc",@"arrow.left.arrow.right",@"hand.raised",@"folder",@"arrow.up.arrow.down"];
 NSArray<NSString*> *statTips=@[@"单击：切换文本剪贴板同步",@"单击：切换文件剪贴板",@"单击：切换边缘进入跨屏",@"单击：允许或禁止对端控制本机",@"单击：前往「文件」页管理共享",@"单击：查看 Windows 滚轮设置"];
 for(NSInteger i=0;i<6;i++){
  NSButton *b=[[NSButton alloc]initWithFrame:NSMakeRect(34+i*101.3,303,98,50)];
  b.bordered=NO;b.bezelStyle=NSBezelStyleRegularSquare;
  NSImage *img=[NSImage imageWithSystemSymbolName:symbols[i] accessibilityDescription:lbStatTitles[i]];
  img.template=YES;b.image=img;b.imagePosition=NSImageAbove;b.imageHugsTitle=YES;
  b.imageScaling=NSImageScaleProportionallyDown;
  b.title=lbStatTitles[i];b.alignment=NSTextAlignmentCenter;
  b.wantsLayer=YES;b.layer.cornerRadius=9;b.layer.masksToBounds=YES;
  b.target=v;b.action=@selector(statIcon:);b.tag=i;b.toolTip=statTips[i];
  [p addSubview:b];lbStatIcons[i]=b;
 }
 id textPref=[NSUserDefaults.standardUserDefaults objectForKey:@"textSync"];
 id filePref=[NSUserDefaults.standardUserDefaults objectForKey:@"fileSync"];
 id edgePref=[NSUserDefaults.standardUserDefaults objectForKey:@"edgeEntry"];
 syncBox=lbSwitch(p,@selector(toggleTextSync:),NSMakeRect(606,259,38,22),textPref?![textPref boolValue]:YES,@"文本剪贴板同步");
 fileBox=lbSwitch(p,@selector(toggleFileClip:),NSMakeRect(606,227,38,22),filePref?[filePref boolValue]:NO,@"两端都开启后，可复制和粘贴文件");
 lbEdgeSwitch=lbSwitch(p,@selector(toggleEdge:),NSMakeRect(606,195,38,22),edgePref?[edgePref boolValue]:YES,@"鼠标移到共享屏幕边缘时自动进入对端");
 lbAllowSwitch=lbSwitch(p,@selector(toggleControlAllowed:),NSMakeRect(606,163,38,22),allowControl,@"允许对端控制本机键鼠");
 BOOL quiet=[NSUserDefaults.standardUserDefaults boolForKey:@"quiet"];
 tips=lbSwitch(p,@selector(toggleTips:),NSMakeRect(606,131,38,22),!quiet,@"显示窗口底部的操作提示");
 lbText(p,@"文本剪贴板同步",NSMakeRect(30,263,550,18),12.5,NSFontWeightRegular,lbInk2());
 lbHairline(p,NSMakeRect(30,254,614,1));
 lbText(p,@"文件剪贴板复制粘贴",NSMakeRect(30,231,550,18),12.5,NSFontWeightRegular,lbInk2());
 lbHairline(p,NSMakeRect(30,222,614,1));
 lbText(p,@"边缘进入自动跨屏",NSMakeRect(30,199,550,18),12.5,NSFontWeightRegular,lbInk2());
 lbHairline(p,NSMakeRect(30,190,614,1));
 lbText(p,@"允许对端控制本机键鼠",NSMakeRect(30,167,550,18),12.5,NSFontWeightRegular,lbInk2());
 lbHairline(p,NSMakeRect(30,158,614,1));
 lbText(p,@"操作提示",NSMakeRect(30,135,550,18),12.5,NSFontWeightRegular,lbInk2());
 lbText(p,@"共享目录在「文件」页设置；滚轮方向在「更多」菜单设置；连接时阻止 Mac 空闲睡眠。",NSMakeRect(30,110,614,16),10.5,NSFontWeightRegular,lbFaint());

 lbCard(p,NSMakeRect(16,14,642,78));
 lbText(p,@"直连提示",NSMakeRect(30,70,120,16),11.5,NSFontWeightMedium,lbMuted());
 lbWrap(p,@"只通过 USB 对拷线收发键鼠、剪贴板与文件，不经过局域网或云端；拔线会立即终止键鼠控制与进行中的传输。",NSMakeRect(30,26,614,40),11,NSFontWeightRegular,lbMuted());
}

static void lbBuildFilesPage(NSView *p,NSView *v){
 lbCard(p,NSMakeRect(16,526,642,92));
 lbText(p,@"我的共享",NSMakeRect(30,598,120,16),11.5,NSFontWeightMedium,lbMuted());
 lbShareTag=lbText(p,@"未共享",NSMakeRect(120,594,74,22),10.5,NSFontWeightMedium,lbMuted());
 lbShareTag.alignment=NSTextAlignmentCenter;lbShareTag.wantsLayer=YES;
 lbShareTag.layer.cornerRadius=11;lbShareTag.layer.masksToBounds=YES;lbShareTag.layer.borderWidth=1;
 folderLabel=lbText(p,@"本机未共享目录",NSMakeRect(30,566,430,22),12,NSFontWeightRegular,lbInk2());
 shareAction=lbButton(p,@"选择共享目录",@selector(choose:),NSMakeRect(478,570,160,30),NO);
 unshareAction=lbButton(p,@"停止共享",@selector(unshare:),NSMakeRect(478,534,160,30),NO);
 unshareAction.hidden=YES;

 transferBox=lbCard(p,NSMakeRect(16,398,642,116));
 lbText(p,@"发送到对端",NSMakeRect(30,488,200,16),11.5,NSFontWeightMedium,lbMuted());
 lbText(p,@"拖放文件或文件夹到窗口",NSMakeRect(30,466,360,18),11.5,NSFontWeightRegular,lbMuted());
 lbButton(p,@"打开收件箱",@selector(inbox:),NSMakeRect(30,424,118,30),NO);
 sendAction=lbButton(p,@"选择文件",@selector(pick:),NSMakeRect(158,424,118,30),NO);
 cancelAction=lbButton(p,@"取消发送",@selector(cancelTransfer:),NSMakeRect(286,424,118,30),NO);
 cancelAction.hidden=YES;
 meter=[[NSProgressIndicator alloc]initWithFrame:NSMakeRect(416,446,220,8)];
 meter.indeterminate=NO;meter.maxValue=100;[p addSubview:meter];
 progressLabel=lbText(p,@"",NSMakeRect(416,414,220,20),11.5,NSFontWeightRegular,lbMuted());
 progressLabel.alignment=NSTextAlignmentRight;

 lbCard(p,NSMakeRect(16,14,642,372));
 lbText(p,@"对端文件",NSMakeRect(30,356,80,18),11.5,NSFontWeightMedium,lbMuted());
 remoteLabel=lbText(p,@"等待对端连接",NSMakeRect(110,356,270,18),11.5,NSFontWeightRegular,lbMuted());
 parentAction=lbButton(p,@"上一级",@selector(up:),NSMakeRect(390,348,82,26),NO);
 refreshAction=lbButton(p,@"刷新",@selector(refresh:),NSMakeRect(478,348,72,26),NO);
 downloadAction=lbButton(p,@"下载所选",@selector(saveSelection:),NSMakeRect(556,348,92,26),NO);
 NSScrollView *scroll=[[NSScrollView alloc]initWithFrame:NSMakeRect(30,26,614,302)];
 scroll.hasVerticalScroller=YES;scroll.borderType=NSNoBorder;scroll.drawsBackground=NO;
 scroll.wantsLayer=YES;scroll.layer.cornerRadius=10;scroll.layer.masksToBounds=YES;
 table=[[NSTableView alloc]initWithFrame:scroll.bounds];
 table.backgroundColor=lbBG2();table.usesAlternatingRowBackgroundColors=NO;
 table.gridStyleMask=NSTableViewGridNone;table.rowHeight=32;table.intercellSpacing=NSMakeSize(8,3);
 for(NSString *key in @[@"name",@"size"]){
  NSTableColumn *c=[[NSTableColumn alloc]initWithIdentifier:key];
  c.width=[key isEqual:@"name"]?430:160;c.title=[key isEqual:@"name"]?@"名称":@"类型 / 大小";[table addTableColumn:c];
 }
 table.dataSource=(id)v;table.target=v;table.doubleAction=@selector(download:);
 scroll.documentView=table;[p addSubview:scroll];
 emptyFiles=lbText(p,@"连接后可浏览对端共享的文件",NSMakeRect(30,170,614,24),12,NSFontWeightRegular,lbMuted());
 emptyFiles.alignment=NSTextAlignmentCenter;
 sendAction.enabled=downloadAction.enabled=parentAction.enabled=refreshAction.enabled=NO;
 sendAction.keyEquivalent=@"o";parentAction.keyEquivalent=[NSString stringWithFormat:@"%C",(unichar)NSUpArrowFunctionKey];
 refreshAction.keyEquivalent=@"r";
 for(NSButton *b in @[sendAction,parentAction,refreshAction])b.keyEquivalentModifierMask=NSEventModifierFlagCommand;
}

static void lbBuildKeysPage(NSView *p,NSView *v){
 lbCard(p,NSMakeRect(16,330,642,288));
 lbText(p,@"Mac 键盘 → 对端",NSMakeRect(30,598,300,16),11.5,NSFontWeightMedium,lbMuted());
 lbText(p,@"Mac 侧按键与修饰键如何送往对端",NSMakeRect(30,578,614,18),11.5,NSFontWeightRegular,lbMuted());
 lbText(p,@"Control 键作为 Windows 键（Win）",NSMakeRect(30,542,520,20),12.5,NSFontWeightRegular,lbInk2());
 lbCtrlSwitch=lbSwitch(p,@selector(toggleCtrlAsWin:),NSMakeRect(606,540,38,22),atomic_load(&reverseCtrlToWin),@"Control 发 VK_LWIN / VK_RWIN；Command 仍发 Ctrl");
 lbText(p,@"关闭后 Control 恢复为 Ctrl；Command 始终发送 Ctrl。",NSMakeRect(30,518,614,16),10.5,NSFontWeightRegular,lbFaint());
 lbHairline(p,NSMakeRect(30,508,614,1));
 NSArray<NSString*> *macRows=@[@"⌘ Command → Ctrl（复制、粘贴、撤销等）",
  @"⌥ Option → Alt    ⇧ Shift → Shift",
  @"方向键 / 功能键 / 数字小键盘 → 对应 Windows 键",
  @"Caps Lock → Caps Lock（按本机 KeyFlow 规则）",
  @"左 / 右 Control → 左 / 右 Windows 键"];
 CGFloat y=484;
 for(NSString *row in macRows){
  lbText(p,row,NSMakeRect(30,y,614,18),12,NSFontWeightRegular,lbInk2());
  lbHairline(p,NSMakeRect(30,y-8,614,1));
  y-=30;
 }
 lbText(p,@"F9 保留用于返回本机，不会发送到对端。",NSMakeRect(30,342,614,16),10.5,NSFontWeightRegular,lbFaint());

 lbCard(p,NSMakeRect(16,14,642,304));
 lbText(p,@"Windows 键盘 → Mac",NSMakeRect(30,298,300,16),11.5,NSFontWeightMedium,lbMuted());
 lbText(p,@"由 Windows 的「按键」页统一配置",NSMakeRect(30,278,614,18),11.5,NSFontWeightRegular,lbMuted());
 NSArray<NSString*> *winRows=@[@"默认：Ctrl → ⌘，Win → ⌃，Alt → ⌥",
  @"Mac 原生模式：Ctrl → ⌃，Win → ⌘，Alt → ⌥",
  @"内置：Ctrl+C/V/X/A/S/Z/F → ⌘ 对应键；Ctrl+Y → ⇧⌘Z",
  @"Ctrl + ← / → → ⌥ + ← / →；Ctrl + 退格 → ⌥ + 退格",
  @"Finder 前台单按 Delete 移到废纸篓（Windows 端可关闭）",
  @"自定义规则优先；保存在 Windows 的 keys.txt，仅影响 Windows → Mac"];
 y=244;
 for(NSString *row in winRows){
  lbText(p,row,NSMakeRect(30,y,614,18),12,NSFontWeightRegular,lbInk2());
  lbHairline(p,NSMakeRect(30,y-8,614,1));
  y-=30;
 }
 lbText(p,@"在 Windows 面板的「按键」页修改；F9 两端都保留为控制切换键。",NSMakeRect(30,34,614,16),10.5,NSFontWeightRegular,lbFaint());
}

static void lbBuildDiagPage(NSView *p,NSView *v){
 lbCard(p,NSMakeRect(16,486,642,132));
 lbText(p,@"连接状态",NSMakeRect(30,598,120,16),11.5,NSFontWeightMedium,lbMuted());
 lbDiagState=lbText(p,@"等待连接",NSMakeRect(30,570,614,22),14,NSFontWeightSemibold,lbInk());
 NSArray<NSString*> *titles=@[@"键鼠控制",@"剪贴板",@"文件通道"];
 for(NSInteger i=0;i<3;i++){
  lbInset(p,NSMakeRect(30+i*212,508,190,46));
  lbText(p,titles[i],NSMakeRect(40+i*212,532,170,14),10.5,NSFontWeightRegular,lbFaint());
 }
 lbDiagKey=lbText(p,@"—",NSMakeRect(40,512,170,18),12,NSFontWeightSemibold,lbInk());
 lbDiagClip=lbText(p,@"—",NSMakeRect(252,512,170,18),12,NSFontWeightSemibold,lbInk());
 lbDiagFile=lbText(p,@"—",NSMakeRect(464,512,170,18),12,NSFontWeightSemibold,lbInk());

 lbCard(p,NSMakeRect(16,370,642,104));
 lbText(p,@"权限",NSMakeRect(30,448,120,16),11.5,NSFontWeightMedium,lbMuted());
 lbText(p,@"辅助功能",NSMakeRect(30,418,100,18),12.5,NSFontWeightRegular,lbInk2());
 lbAXState=lbText(p,@"未授权",NSMakeRect(140,418,180,18),12,NSFontWeightSemibold,lbWarn());
 lbButton(p,@"打开设置",@selector(permission:),NSMakeRect(496,412,138,28),NO);
 lbHairline(p,NSMakeRect(30,404,614,1));
 lbText(p,@"输入监控",NSMakeRect(30,382,100,18),12.5,NSFontWeightRegular,lbInk2());
 lbListenState=lbText(p,@"未授权",NSMakeRect(140,382,180,18),12,NSFontWeightSemibold,lbWarn());
 lbButton(p,@"打开设置",@selector(permissionInput:),NSMakeRect(496,376,138,28),NO);

 lbCard(p,NSMakeRect(16,244,642,114));
 lbText(p,@"诊断工具",NSMakeRect(30,338,120,16),11.5,NSFontWeightMedium,lbMuted());
 lbButton(p,@"键鼠诊断…",@selector(inputDiagnostics:),NSMakeRect(30,290,130,30),NO);
 lbButton(p,@"复制诊断摘要",@selector(copyDiagnostics:),NSMakeRect(170,290,140,30),NO);
 lbButton(p,@"重新检测权限",@selector(checkAccess:),NSMakeRect(320,290,120,30),NO);
 lbButton(p,@"在 Finder 中显示应用",@selector(reveal:),NSMakeRect(450,290,180,30),NO);
 lbText(p,@"摘要只含状态与计数，不含按键内容、文件名或剪贴板内容。",NSMakeRect(30,262,614,16),10.5,NSFontWeightRegular,lbFaint());

 lbCard(p,NSMakeRect(16,14,642,218));
 lbText(p,@"本次运行",NSMakeRect(30,212,120,16),11.5,NSFontWeightMedium,lbMuted());
 lbDiagDetail=lbWrap(p,@"",NSMakeRect(30,126,614,80),10.5,NSFontWeightRegular,lbInk2());
 lbText(p,@"最近事件",NSMakeRect(30,102,120,14),10.5,NSFontWeightMedium,lbMuted());
 lbDiagEvents=lbWrap(p,@"",NSMakeRect(30,22,614,74),10.5,NSFontWeightRegular,lbInk2());
}

static void setupBrowser(NSView *v){
 allowControl=controlAllowed();
 browserIO=dispatch_queue_create("LinkBridge.browser",DISPATCH_QUEUE_SERIAL);
 rows=[NSMutableArray array];trail=[NSMutableArray array];grants=[NSMutableDictionary dictionary];indexByURL=[NSMutableDictionary dictionary];

 // Header
 NSImageView *logo=[[NSImageView alloc]initWithFrame:NSMakeRect(16,728,34,34)];
 logo.image=NSApp.applicationIconImage;logo.imageScaling=NSImageScaleProportionallyUpOrDown;[v addSubview:logo];
 lbText(v,@"LinkBridge",NSMakeRect(60,749,86,18),14.5,NSFontWeightSemibold,lbInk());
 NSString *version=[NSBundle.mainBundle objectForInfoDictionaryKey:@"CFBundleShortVersionString"];
 if(version.length)lbText(v,[@"v" stringByAppendingString:version],NSMakeRect(148,751,70,16),10.5,NSFontWeightRegular,lbFaint());
 linkState=lbText(v,@"正在检测对拷线…",NSMakeRect(60,728,340,16),11.5,NSFontWeightMedium,lbInk2());
 lbPill=[[NSBox alloc]initWithFrame:NSMakeRect(454,731,112,26)];
 lbPill.boxType=NSBoxCustom;lbPill.titlePosition=NSNoTitle;lbPill.borderType=NSNoBorder;
 lbPill.cornerRadius=13;lbPill.borderWidth=1;lbPill.borderColor=lbLine();lbPill.fillColor=lbBG2();
 [v addSubview:lbPill];
 lbPillText=lbText(v,@"●  检测中",NSMakeRect(454,735,112,18),11,NSFontWeightMedium,lbMuted());
 lbPillText.alignment=NSTextAlignmentCenter;
 NSPopUpButton *more=[[NSPopUpButton alloc]initWithFrame:NSMakeRect(576,730,84,28) pullsDown:YES];
 [more addItemWithTitle:@"更多"];
 lbAllowItem=[more.menu addItemWithTitle:@"允许对端控制本机" action:@selector(toggleControlAllowed:) keyEquivalent:@""];
 lbAllowItem.target=v;lbAllowItem.state=allowControl?NSControlStateValueOn:NSControlStateValueOff;
 [more.menu addItemWithTitle:@"打开辅助功能权限…" action:@selector(permission:) keyEquivalent:@""].target=v;
 [more.menu addItemWithTitle:@"打开输入监控权限…" action:@selector(permissionInput:) keyEquivalent:@""].target=v;
 [more.menu addItemWithTitle:@"重新检测权限" action:@selector(checkAccess:) keyEquivalent:@""].target=v;
 [more.menu addItem:NSMenuItem.separatorItem];
 lbCtrlItem=[more.menu addItemWithTitle:@"Control 键作为 Windows 键（Win）" action:@selector(toggleCtrlAsWin:) keyEquivalent:@""];
 lbCtrlItem.target=v;lbCtrlItem.state=atomic_load(&reverseCtrlToWin)?NSControlStateValueOn:NSControlStateValueOff;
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
 lbHairline(v,NSMakeRect(0,714,674,1));

 // Tabs
 NSArray<NSString*> *tabs=@[@"设备",@"文件",@"按键",@"诊断"];
 NSArray<NSString*> *symbols=@[@"desktopcomputer",@"folder",@"keyboard",@"waveform.path.ecg"];
 for(NSInteger i=0;i<4;i++){
  lbTabNames[i]=tabs[i];
  NSButton *b=[NSButton buttonWithTitle:tabs[i] target:v action:@selector(selectPage:)];
  b.tag=i;b.bordered=NO;b.bezelStyle=NSBezelStyleRegularSquare;
  b.frame=NSMakeRect(16+i*160.5,670,160.5,34);
  NSImage *img=[NSImage imageWithSystemSymbolName:symbols[i] accessibilityDescription:tabs[i]];
  img.template=YES;b.image=img;b.imagePosition=NSImageLeading;b.imageHugsTitle=YES;b.alignment=NSTextAlignmentCenter;
  b.keyEquivalent=[NSString stringWithFormat:@"%ld",(long)(i+1)];
  b.keyEquivalentModifierMask=NSEventModifierFlagCommand;
  b.toolTip=[NSString stringWithFormat:@"%@（⌘%ld）",tabs[i],(long)i+1];
  [v addSubview:b];lbTabButtons[i]=b;
 }
 lbHairline(v,NSMakeRect(16,668,642,1));
 lbTabUnderline=[[NSView alloc]initWithFrame:NSMakeRect(16,666,160.5,3)];
 lbTabUnderline.wantsLayer=YES;lbTabUnderline.layer.backgroundColor=lbAccent().CGColor;[v addSubview:lbTabUnderline];

 // Pages
 NSView *device=lbPage(v,0);lbBuildDevicePage(device,v);
 NSView *files=lbPage(v,1);lbBuildFilesPage(files,v);
 NSView *keys=lbPage(v,2);lbBuildKeysPage(keys,v);
 NSView *diag=lbPage(v,3);lbBuildDiagPage(diag,v);
 for(NSInteger i=0;i<4;i++)lbStyleTab(i,i==0);
 lbSelectPage(0);

 // Always-visible operation hint (shown only while "操作提示" is on)
 status=lbText(v,@"双击文件下载，双击文件夹打开",NSMakeRect(16,9,642,20),11.5,NSFontWeightRegular,lbMuted());
 status.hidden=!tips.state;
 change=NSPasteboard.generalPasteboard.changeCount;
 refreshBrowserChrome();
}
