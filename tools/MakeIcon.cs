using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
class MakeIcon {
 static void Main(){
  using(var b=new Bitmap(1024,1024))
  using(var g=Graphics.FromImage(b)){
   g.SmoothingMode=SmoothingMode.AntiAlias;
   var shape=new GraphicsPath();
   shape.AddArc(16,16,450,450,180,90);shape.AddArc(558,16,450,450,270,90);
   shape.AddArc(558,558,450,450,0,90);shape.AddArc(16,558,450,450,90,90);shape.CloseFigure();
   g.FillPath(new LinearGradientBrush(new Rectangle(0,0,1024,1024),Color.FromArgb(23,80,149),Color.FromArgb(12,27,59),55f),shape);
   g.TranslateTransform(512,512);g.RotateTransform(-40);
   foreach(int sign in new[]{-1,1}){
    var pen=new Pen(sign<0?Color.White:Color.FromArgb(53,239,205),104){StartCap=LineCap.Round,EndCap=LineCap.Round};
    var p=new GraphicsPath();p.AddLine(-55,-156,-252,-156);p.AddArc(-408,-156,312,312,270,-180);p.AddLine(-252,156,-55,156);
    g.DrawPath(pen,p);g.RotateTransform(180);
   }
   g.DrawLine(new Pen(Color.White,88){StartCap=LineCap.Round,EndCap=LineCap.Round},-146,0,146,0);
   b.Save("Mac/LinkBridge.png",System.Drawing.Imaging.ImageFormat.Png);
   using(var f=new BinaryWriter(File.Create("Windows/LinkBridge.ico"))){
    int[] sizes={16,24,32,48,64,128,256};
    f.Write((short)0);f.Write((short)1);f.Write((short)sizes.Length);
    int offset=6+16*sizes.Length;
    foreach(int n in sizes){
     using(var m=new MemoryStream())using(var small=new Bitmap(b,n,n)){
      small.Save(m,System.Drawing.Imaging.ImageFormat.Png);
      f.Write((byte)n);f.Write((byte)n);f.Write((short)0);f.Write((short)1);f.Write((short)32);f.Write((int)m.Length);f.Write(offset);
      long pos=f.BaseStream.Position;f.BaseStream.Position=offset;f.Write(m.ToArray());offset+=(int)m.Length;f.BaseStream.Position=pos;
     }
    }
   }
  }
 }
}
