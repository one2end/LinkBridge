#include <libusb.h>
#include <stdio.h>
#include <string.h>
#include <time.h>
#include <pthread.h>
static void *lane(void *arg){
 libusb_device_handle *h=arg;
 time_t end=time(NULL)+15;
 int count=0;
 while(time(NULL)<end){
  unsigned char b[1024];int n=0;
  if(!libusb_bulk_transfer(h,139,b,1024,&n,250)&&n==1024&&!memcmp(b,"LBFILL02",8))count++;
 }
 printf("load frames %d\n",count);
 return NULL;
}
int main(int argc,char **argv){
 setbuf(stdout,NULL);
 if(libusb_init(NULL))return 1;
 libusb_device_handle *h=libusb_open_device_with_vid_pid(NULL,0xea0,0x7301);
 if(!h){puts("open failed");return 2;}
 struct libusb_config_descriptor *cfg;
 if(libusb_get_active_config_descriptor(libusb_get_device(h),&cfg))return 3;
 for(int i=0;i<cfg->bNumInterfaces;i++){
  const struct libusb_interface_descriptor *d=cfg->interface[i].altsetting;
  printf("interface %d class %02x:",d->bInterfaceNumber,d->bInterfaceClass);
  for(int j=0;j<d->bNumEndpoints;j++)printf(" %02x/%d",d->endpoint[j].bEndpointAddress,d->endpoint[j].wMaxPacketSize);
  puts("");
 }
 libusb_free_config_descriptor(cfg);
 int rc=libusb_claim_interface(h,5);
 printf("claim %s\n",libusb_error_name(rc));
 if(!rc && argc==2 && !strcmp(argv[1],"reset")){
  int c1=libusb_clear_halt(h,0x0a),c2=libusb_clear_halt(h,0x8b);
  int c3=libusb_clear_halt(h,0x08),c4=libusb_clear_halt(h,0x89);
  printf("clear_halt 0a=%s 8b=%s 08=%s 89=%s\n",libusb_error_name(c1),libusb_error_name(c2),libusb_error_name(c3),libusb_error_name(c4));
  int rr=libusb_reset_device(h);
  printf("reset_device %s\n",libusb_error_name(rr));
  if(rr==0){libusb_release_interface(h,5);libusb_close(h);h=libusb_open_device_with_vid_pid(NULL,0x0ea0,0x7301);printf("reopen %s\n",h?"ok":"failed");if(h){int r2=libusb_claim_interface(h,5);printf("reclaim %s\n",libusb_error_name(r2));rc=r2;}}
 }
 if(!rc && argc==2 && !strcmp(argv[1],"bench")){
  pthread_t worker;
  pthread_create(&worker,NULL,lane,h);
  time_t end=time(NULL)+15;
  while(time(NULL)<end){
   unsigned char b[1024];int n=0;
   if(!libusb_bulk_transfer(h,137,b,1024,&n,250)&&n==1024&&!memcmp(b,"LBPING02",8))
    libusb_bulk_transfer(h,8,b,1024,&n,250);
  }
  pthread_join(worker,NULL);
 }
 if(!rc && argc==2 && !strcmp(argv[1],"echo")){
  time_t end=time(NULL)+14;
  while(time(NULL)<end)for(int ep=137;ep<=139;ep+=2){
   unsigned char data[1024]={0};int n=0;
   rc=libusb_bulk_transfer(h,ep,data,sizeof data,&n,100);
   if(rc==LIBUSB_ERROR_TIMEOUT)continue;
   if(rc){printf("read %s\n",libusb_error_name(rc));goto done;}
   printf("IN %02x bytes %d\n",ep,n);
   if(n!=1024||memcmp(data,"LBTEST01",8))continue;
   for(int out=8;out<=10;out+=2){
    unsigned char answer[1024]="LBREPLY1";
    answer[8]=data[8];answer[9]=ep;answer[10]=out;
    rc=libusb_bulk_transfer(h,out,answer,sizeof answer,&n,300);
    printf("OUT %02x %s bytes %d\n",out,libusb_error_name(rc),n);
   }
  }
 }
done:
 libusb_release_interface(h,5);libusb_close(h);libusb_exit(NULL);
}
