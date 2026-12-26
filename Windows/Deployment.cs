using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

// Software & driver deployment helpers. LinkBridge has always been portable,
// but a second Windows PC still needs the same app version and the right
// cable driver. These helpers build a self-contained peer setup folder from
// the currently running build; they do not bundle or redistribute third-party
// vendor drivers. The user can copy the folder to a USB disk/shared folder or
// inspect the cable's own virtual CD (OTi 2213) separately.
partial class Bridge {
 internal string deploySource=null;
 static readonly string[] DeployRuntimeFiles={
  "LinkBridge.exe",
  "Microsoft.Web.WebView2.Core.dll",
  "Microsoft.Web.WebView2.WinForms.dll",
  "WebView2Loader.dll"
 };

 string DeployRoot(){return Path.Combine(prefs,"deploy");}
 string DeployDirectory(){return Path.Combine(DeployRoot(),"LinkBridge-Peer-Setup");}
 bool DeployReady(){try{return File.Exists(Path.Combine(DeployDirectory(),"LinkBridge.exe"));}catch{return false;}}

 string AppVersionFromHtml(){
  try{
   var m=Regex.Match(WebHtml(),"class=\"ver\">v([^<]+)</span>");
   if(m.Success)return m.Groups[1].Value.Trim();
  }catch{}
  return "unknown";
 }

 string DeploymentReadme(string version){
  return "LinkBridge "+version+" - 对端 Windows 安装包\r\n"
   +"========================================\r\n\r\n"
   +"这个文件夹由本机 LinkBridge 自动生成，包含 LinkBridge.exe 和它所需的 WebView2 运行库。\r\n"
   +"在另一台 Windows 电脑上：\r\n"
   +"1. 将整个文件夹复制过去（U 盘、局域网共享、或你选择的目标文件夹）。\r\n"
   +"2. 退出对端正在运行的旧版 LinkBridge。\r\n"
   +"3. 双击运行本文件夹里的 LinkBridge.exe。\r\n"
   +"   要求 Windows 10/11 x64、.NET Framework 4.8、WebView2 Runtime（Windows 11 自带）。\r\n"
   +"4. 两端请使用同一版本；初次连接按界面「直连向导」检查线缆、驱动和授权。\r\n\r\n"
   +"对拷线说明：\r\n"
   +"- OTi VID_0EA0&PID_7301：这是 LinkBridge 原有的 WinUSB 通道。Windows 需要为接口 MI_05 安装 WinUSB 驱动；\r\n"
   +"  如果被原厂 LinkEngKM / SmartData 等程序占用，请先退出原厂程序。不要从不可信来源安装驱动。\r\n"
   +"- OTi VID_0EA0&PID_2213：这类线走 USB HID/大容量存储桥接。LinkBridge 通过专用 OTi 桥接连接两台 Windows，\r\n"
   +"  两端都需要安装同一版本（1.5.10 或更高）的 LinkBridge；不需要原厂 Go! Bridge 或额外驱动。\r\n"
   +"  若仍无法连接，可打开随线虚拟光盘查看原厂说明。本安装包不包含第三方驱动或原厂软件。\r\n\r\n"
   +"安全提示：LinkBridge 只应连接自己信任的设备和线缆，当前版本没有设备认证或传输加密。\r\n";
 }

 string PreparePeerSetup(){
  try{
   string source=String.IsNullOrEmpty(deploySource)?System.Windows.Forms.Application.StartupPath:deploySource;
   string root=DeployRoot(),stage=Path.Combine(root,".staging"),dest=DeployDirectory();
   Directory.CreateDirectory(root);
   if(Directory.Exists(stage))Directory.Delete(stage,true);
   Directory.CreateDirectory(stage);
   foreach(string name in DeployRuntimeFiles){
    string input=Path.Combine(source,name);
    if(!File.Exists(input))throw new FileNotFoundException("缺少部署文件："+name,input);
    File.Copy(input,Path.Combine(stage,name),true);
   }
   string webDir=Path.Combine(stage,"web");Directory.CreateDirectory(webDir);
   string webSource=Path.Combine(source,"web","index.html");
   if(File.Exists(webSource))File.Copy(webSource,Path.Combine(webDir,"index.html"),true);
   else File.WriteAllText(Path.Combine(webDir,"index.html"),WebHtml(),new UTF8Encoding(false));
   File.WriteAllText(Path.Combine(stage,"README-对端安装.txt"),DeploymentReadme(AppVersionFromHtml()),new UTF8Encoding(false));
   if(Directory.Exists(dest))Directory.Delete(dest,true);
   Directory.Move(stage,dest);
   Trace("deploy package prepared version="+AppVersionFromHtml());
   return null;
  }catch(Exception ex){Trace("deploy prepare failed: "+ex.Message);return ex.Message;}
 }

 string CopyPeerSetup(string targetFolder){
  try{
   if(String.IsNullOrWhiteSpace(targetFolder))throw new ArgumentException("请选择目标文件夹");
   string err=PreparePeerSetup();if(err!=null)return err;
   string source=Path.GetFullPath(DeployDirectory()).TrimEnd('\\');
   string targetRoot=Path.GetFullPath(targetFolder).TrimEnd('\\');
   string dest=Path.Combine(targetRoot,"LinkBridge-Peer-Setup");
   string destFull=Path.GetFullPath(dest);
   if(destFull.StartsWith(source,StringComparison.OrdinalIgnoreCase)||targetRoot.StartsWith(source,StringComparison.OrdinalIgnoreCase))
    throw new IOException("目标不能位于部署文件夹自身或其子目录");
   Directory.CreateDirectory(dest);
   foreach(string file in Directory.GetFiles(source,"*",SearchOption.AllDirectories)){
    string rel=file.Substring(source.Length).TrimStart('\\');
    string outPath=Path.Combine(dest,rel);
    Directory.CreateDirectory(Path.GetDirectoryName(outPath));
    File.Copy(file,outPath,true);
   }
   Trace("deploy package copied version="+AppVersionFromHtml());
   return null;
  }catch(Exception ex){Trace("deploy copy failed: "+ex.Message);return ex.Message;}
 }

 string OpenDeployFolder(){
  try{
   if(!DeployReady())return "请先准备对端安装包";
   Process.Start("explorer.exe","\""+DeployDirectory()+"\"");
   return null;
  }catch(Exception ex){return ex.Message;}
 }

 string OpenCableSoftwareFolder(){
  try{
   if(String.IsNullOrEmpty(otiDrive))return "当前未检测到 OTi 2213 随线光盘";
   Process.Start("explorer.exe","\""+otiDrive+"\"");
   return null;
  }catch(Exception ex){return ex.Message;}
 }
}
