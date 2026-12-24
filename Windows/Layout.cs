using System;
using System.Drawing;
using System.Globalization;
using System.IO;

// Relative placement of the two computers: a 3x3 grid with this machine in
// the centre cell and the peer in one of the eight surrounding cells.
//
// relX/relY are the peer's grid offset from us, each in {-1,0,1}:
// (1,0) = right, (0,-1) = above, (1,-1) = up-right diagonal, etc.
// The dominant axis picks the shared edge (side, same numbering as before:
// 0 right, 1 left, 2 top, 3 bottom); the other axis becomes the offset along
// that edge (edgeShift, fraction of our screen, +/-0.7 for diagonals so the
// two edges still overlap by 30%).
partial class Bridge {
 double relX=1,relY=0;
 double edgeShift;
 const double MaxEdgeShift=0.7;

 public static void LayoutGeometry(double rx,double ry,out int side,out double shift){
  shift=0;
  if(Math.Abs(rx)>=Math.Abs(ry)){
   side=rx>=0?0:1;
   double m=Math.Abs(rx);
   if(m<1e-9)return;
   double r=Math.Abs(ry)/m;
   if(r>MaxEdgeShift)r=MaxEdgeShift;
   shift=ry>=0?r:-r;
  }else{
   side=ry>=0?3:2;
   double m=Math.Abs(ry);
   double r=Math.Abs(rx)/m;
   if(r>MaxEdgeShift)r=MaxEdgeShift;
   shift=rx>=0?r:-r;
  }
 }

 // Snap any relative vector onto the 3x3 grid; the centre cell belongs to us.
 public static void SnapGrid(double rx,double ry,out double qx,out double qy){
  qx=rx>0.3?1:(rx<-0.3?-1:0);
  qy=ry>0.3?1:(ry<-0.3?-1:0);
  if(qx==0&&qy==0){qx=1;qy=0;}
 }

 void LoadLayout(){
  try{
   string file=Path.Combine(prefs,"layout.txt");
   if(File.Exists(file)){
    string[] p=File.ReadAllText(file).Trim().Split(',');
    double x,y;
    if(p.Length==2
      &&double.TryParse(p[0],NumberStyles.Float,CultureInfo.InvariantCulture,out x)
      &&double.TryParse(p[1],NumberStyles.Float,CultureInfo.InvariantCulture,out y)
      &&!double.IsNaN(x)&&!double.IsNaN(y)&&!double.IsInfinity(x)&&!double.IsInfinity(y)){
     double qx,qy;SnapGrid(x,y,out qx,out qy);SetLayout(qx,qy);return;
    }
   }
   // Migrate the old four-way side preference.
   int old;
   string legacy=Path.Combine(prefs,"side.txt");
   if(File.Exists(legacy)&&int.TryParse(File.ReadAllText(legacy).Trim(),out old)&&old>=0&&old<4){
    if(old==0)SetLayout(1,0);
    else if(old==1)SetLayout(-1,0);
    else if(old==2)SetLayout(0,-1);
    else SetLayout(0,1);
   }
  }catch(Exception){}
 }

 void SetLayout(double rx,double ry){
  rx=Math.Max(-1,Math.Min(1,rx));ry=Math.Max(-1,Math.Min(1,ry));
  int s;double sh;LayoutGeometry(rx,ry,out s,out sh);
  bool movedSide=s!=side;
  relX=rx;relY=ry;side=s;edgeShift=sh;
  // Tell the Mac about the new shared edge on the next tick.
  if(movedSide){reverseLastSide=-1;reverseLastSideSent=0;}
 }

 void ApplyLayout(double rx,double ry,bool save){
  if(double.IsNaN(rx)||double.IsNaN(ry)||double.IsInfinity(rx)||double.IsInfinity(ry))return;
  double qx,qy;SnapGrid(rx,ry,out qx,out qy);
  SetLayout(qx,qy);
  if(!save)return;
  try{
   Directory.CreateDirectory(prefs);
   File.WriteAllText(Path.Combine(prefs,"layout.txt"),
    ((int)relX).ToString(CultureInfo.InvariantCulture)+","+((int)relY).ToString(CultureInfo.InvariantCulture));
  }catch(IOException){}catch(UnauthorizedAccessException){}
 }

 void ResetLayout(){ApplyLayout(1,0,true);}

 // Pixel offset of the peer along our shared edge.
 double EdgeShiftPx(int width,int height){
  return side<2?edgeShift*height:edgeShift*width;
 }

 // Only the overlapping part of our edge leads to the peer.
 bool EdgeOverlapContains(Point p,Rectangle r){
  if(side<2){
   double oy=edgeShift*r.Height;
   double lo=Math.Max(0,oy),hi=Math.Min(r.Height,r.Height+oy);
   if(hi-lo<1)return false;
   double y=p.Y-r.Top;
   return y>=lo-0.5&&y<=hi+0.5;
  }else{
   double ox=edgeShift*r.Width;
   double lo=Math.Max(0,ox),hi=Math.Min(r.Width,r.Width+ox);
   if(hi-lo<1)return false;
   double x=p.X-r.Left;
   return x>=lo-0.5&&x<=hi+0.5;
  }
 }

 // Position to put the peer's cursor at when we cross into it, expressed in
 // the legacy `height` coordinate the `1`/`I` frames use (pixels for
 // horizontal neighbours, width-normalised-to-height for vertical ones).
 int EntryCoord(int height,int width,Point cursor){
  if(side<2){
   double oy=edgeShift*height;
   int y=(int)Math.Round(cursor.Y-oy);
   return Math.Max(0,Math.Min(height-1,y));
  }else{
   double ox=edgeShift*width;
   double x=Math.Max(0,Math.Min(width-1,cursor.X-ox));
   int y=(int)Math.Round(x*(height-1)/Math.Max(1,width-1));
   return Math.Max(0,Math.Min(height-1,y));
  }
 }

 // Peer ratio (0..1000000 along the peer's shared edge) -> our cursor slot
 // encoded the same way EntryCoord expects, shifted back by the overlap.
 int ReturnCoord(int ratio,int width,int height){
  double r=Math.Max(0,Math.Min(1000000,ratio))*0.000001;
  if(side<2){
   double oy=edgeShift*height;
   int y=(int)Math.Round(r*(height-1)+oy);
   return Math.Max(0,Math.Min(height-1,y));
  }else{
   double ox=edgeShift*width;
   double x=Math.Max(0,Math.Min(width-1,r*(width-1)+ox));
   int y=(int)Math.Round(x*(height-1)/Math.Max(1,width-1));
   return Math.Max(0,Math.Min(height-1,y));
  }
 }
}
