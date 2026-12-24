static NSString *destination(NSString *parent,NSString *name,BOOL directory){
 if(!name.length||[name isEqual:@"."]||[name isEqual:@".."]||![name.lastPathComponent isEqual:name]||
    [name containsString:@":"]||[name containsString:@"\\"]||[name rangeOfString:@"\0"].location!=NSNotFound)return nil;
 NSFileManager *fm=NSFileManager.defaultManager;
 NSString *base=inboxPath();
 if(![fm createDirectoryAtPath:base withIntermediateDirectories:YES attributes:nil error:nil])return nil;
 NSString *dir=parent?:base;
 for(NSString *p=dir;;p=p.stringByDeletingLastPathComponent){
  if(![[fm attributesOfItemAtPath:p error:nil][NSFileType] isEqual:NSFileTypeDirectory])return nil;
  if([p isEqual:base])break;
  if(p.length<=1)return nil;
 }
 NSString *suffix=directory?@"":name.pathExtension;
 NSString *stem=suffix.length?name.stringByDeletingPathExtension:name;
 for(int i=0;i<10000;i++){
  NSString *leaf=name;
  if(i){
   leaf=[NSString stringWithFormat:@"%@ (%d)",stem,i];
   if(suffix.length)leaf=[leaf stringByAppendingPathExtension:suffix];
  }
  NSString *path=[dir stringByAppendingPathComponent:leaf];
  if(![fm attributesOfItemAtPath:path error:nil])return path;
 }
 return nil;
}
static BOOL sending(int version){
 return !failed&&!cancelSend&&(!version||generation==version);
}
static BOOL sendEntry(NSURL *url,NSURL *base,int version,int depth){
 if(!sending(version)||depth>=64||!allowed(base,url))return NO;
 NSFileManager *fm=NSFileManager.defaultManager;
 NSString *type=[fm attributesOfItemAtPath:url.path error:nil][NSFileType];
 NSData *name=[url.lastPathComponent dataUsingEncoding:NSUTF8StringEncoding];
 if(!name.length||name.length>1008||[url.lastPathComponent containsString:@"\\"]||[url.path isEqual:@"/"])return NO;
 if(!depth)note([@"正在发送 " stringByAppendingString:url.lastPathComponent]);
 if([type isEqual:NSFileTypeDirectory]){
  NSArray *entries=[fm contentsOfDirectoryAtURL:url includingPropertiesForKeys:nil options:NSDirectoryEnumerationSkipsHiddenFiles error:nil];
  if(!entries)return NO;
  writeUSB(packet('O',0,0,name.bytes,(int)name.length));
  for(NSURL *entry in entries){@autoreleasepool{
   if(!sending(version))return NO;
   NSURL *child=[url URLByAppendingPathComponent:entry.lastPathComponent isDirectory:entry.hasDirectoryPath];
   if(allowed(base,child)&&!sendEntry(child,base,version,depth+1))return NO;
  }}
  if(!sending(version))return NO;
  writeUSB(packet('Z',0,0,NULL,0));return YES;
 }
 if(![type isEqual:NSFileTypeRegular])return NO;
 int fd=open(url.fileSystemRepresentation,O_RDONLY|O_NOFOLLOW);
 if(fd<0)return NO;
 NSFileHandle *f=[[NSFileHandle alloc]initWithFileDescriptor:fd closeOnDealloc:YES];
 uint64_t size=f.seekToEndOfFile;[f seekToFileOffset:0];
 writeUSB(packet('F',(int)size,(int)(size>>32),name.bytes,(int)name.length));
 CC_SHA256_CTX ctx;CC_SHA256_Init(&ctx);int i=0;uint64_t done=0;
 while(sending(version)){@autoreleasepool{
  NSData *d=[f readDataOfLength:64*1008];if(!d.length)break;
  done+=d.length;if(done>size)break;
  CC_SHA256_Update(&ctx,d.bytes,(CC_LONG)d.length);
  for(NSUInteger offset=0;offset<d.length&&sending(version);offset+=1008){
   int n=(int)MIN(1008,d.length-offset);
   writeUSB(packet('D',i++,0,(const char *)d.bytes+offset,n));
   if(i%512==0)progress(@"发送",done-d.length+offset+n,size);
  }
 }}
 [f closeFile];
 if(!sending(version)||done!=size)return NO;
 unsigned char digest[32];CC_SHA256_Final(digest,&ctx);
 writeUSB(packet('E',0,0,digest,32));progress(@"发送",size,size);return YES;
}
static void sendBatch(NSArray<NSURL*> *urls,int version,BOOL clipboard){
 if(!ready||busy){note(@"请等待连接或当前发送结束");return;}
 busy=YES;cancelSend=false;
 NSURL *scope=version?shared:nil;
 dispatch_async(upload,^{
  BOOL success=YES;
  @try{
   if(clipboard)writeUSB(packet('[',0,0,NULL,0));
   for(NSURL *url in urls){
    if(!sendEntry(url,scope?:url,version,0)){success=NO;break;}
   }
  }@catch(NSException *e){success=NO;}
  if(success&&clipboard)writeUSB(packet(']',0,0,NULL,0));
  if(!success&&!failed){
   writeUSB(packet('U',0,0,NULL,0));
   note(cancelSend?@"已取消发送":@"发送已中止，请检查共享范围、文件权限和名称");
  }
  dispatch_async(dispatch_get_main_queue(),^{busy=NO;});
 });
}
static void sendScoped(NSArray<NSURL*> *urls,int version){sendBatch(urls,version,NO);}
