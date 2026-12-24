setbuf(stdout,NULL);
fixture=[NSTemporaryDirectory() stringByAppendingPathComponent:NSUUID.UUID.UUIDString];
NSString *base=[fixture stringByAppendingPathComponent:@"out"];
NSString *child=[base stringByAppendingPathComponent:@"Mac子目录"];
NSFileManager *fm=NSFileManager.defaultManager;
[fm createDirectoryAtPath:child withIntermediateDirectories:YES attributes:nil error:nil];
NSMutableData *sample=[NSMutableData dataWithLength:8388611];
memset(sample.mutableBytes,77,sample.length);
[fm createDirectoryAtPath:[child stringByAppendingPathComponent:@"层/空目录"] withIntermediateDirectories:YES attributes:nil error:nil];
[sample writeToFile:[child stringByAppendingPathComponent:@"层/苹果.bin"] atomically:YES];
[[NSData data] writeToFile:[child stringByAppendingPathComponent:@"空.txt"] atomically:YES];
[fm createSymbolicLinkAtPath:[child stringByAppendingPathComponent:@"skip"] withDestinationPath:fixture error:nil];
[fm createSymbolicLinkAtPath:[base stringByAppendingPathComponent:@"skip"] withDestinationPath:fixture error:nil];
share([NSURL fileURLWithPath:base]);
double started=now();
__block int step=0;
__block double finished=0;
[NSTimer scheduledTimerWithTimeInterval:.15 repeats:YES block:^(NSTimer *timer){
 if(failed||now()-started>28||finished){
  if(finished&&!failed&&now()-finished<12)return;
  printf("Mac step %d %s %s\n",step,linkState.stringValue.UTF8String,status.stringValue.UTF8String);
  [fm removeItemAtPath:fixture error:nil];
  exit(finished?0:1);
 }
 if(!ready)return;
 if(step==0&&table.numberOfRows==1&&rows.count==1){
  printf("Mac browse %s\n",[rows[0][@"name"] UTF8String]);
  [table selectRowIndexes:[NSIndexSet indexSetWithIndex:0] byExtendingSelection:NO];
  [drop saveSelection:nil];step++;
 }
 if(step==1){
  for(NSString *name in [fm contentsOfDirectoryAtPath:inboxPath() error:nil]){
   if(![name isEqual:@"Windows子目录"])continue;
   NSString *dir=[inboxPath() stringByAppendingPathComponent:name];
   if(![fm fileExistsAtPath:[dir stringByAppendingPathComponent:@"层/空目录"]]||![fm fileExistsAtPath:[dir stringByAppendingPathComponent:@"空.txt"]])return;
   if([fm fileExistsAtPath:[dir stringByAppendingPathComponent:@".skip"]])return;
   NSData *d=[NSData dataWithContentsOfFile:[dir stringByAppendingPathComponent:@"层/视窗.bin"]];
   if(d.length!=8388611)return;
   const unsigned char *p=d.bytes;
   for(int i=0;i<d.length;i++)if(p[i]!=87)return;
   puts("PASS Mac received nested folder, empty items and 8388611 verified bytes");step++;finished=now();
  }
 }
}];
