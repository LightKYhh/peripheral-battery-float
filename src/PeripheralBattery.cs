using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

static class Port {
 [StructLayout(LayoutKind.Sequential)] struct Interface {public int size; public Guid id; public int flags; public IntPtr tail;}
 [StructLayout(LayoutKind.Sequential)] public struct Caps { public ushort Usage,Page,Input,Output,Feature; [MarshalAs(UnmanagedType.ByValArray, SizeConst=27)] public ushort[] rest; }
 [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid id);
 [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h,out IntPtr p);
 [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
 [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p,out Caps c);
 [DllImport("hid.dll")] static extern bool HidD_GetProductString(SafeFileHandle h,byte[] b,int n);
 [DllImport("hid.dll")] public static extern bool HidD_SetFeature(SafeFileHandle h,byte[] b,int n);
 [DllImport("hid.dll")] public static extern bool HidD_GetFeature(SafeFileHandle h,[In,Out] byte[] b,int n);
 [DllImport("hid.dll")] static extern int HidP_GetButtonCaps(int type,IntPtr buf,ref ushort count,IntPtr p);
 [DllImport("hid.dll")] static extern int HidP_GetValueCaps(int type,IntPtr buf,ref ushort count,IntPtr p);
 static string Reports(IntPtr p,Caps c,int k) {
   var ids=new SortedSet<byte>();
   for(int j=0;j<2;j++){
     ushort count=c.rest[k==0?18+j:k==1?21+j:24+j]; if(count==0||count>512)continue;
     IntPtr b=Marshal.AllocHGlobal(72*count);
     try{
       int res=j==0?HidP_GetButtonCaps(k,b,ref count,p):HidP_GetValueCaps(k,b,ref count,p);
       if(res==0x00110000)for(int i=0;i<count;i++)ids.Add(Marshal.ReadByte(b,i*72+2));
     }finally{Marshal.FreeHGlobal(b);}
   }
   return String.Join(",",ids.Select(x=>x.ToString("X2")));
 }
 [DllImport("setupapi.dll",CharSet=CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevs(ref Guid id,string e,IntPtr w,int flags);
 [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr h,IntPtr d,ref Guid id,int i,ref Interface f);
 [DllImport("setupapi.dll",CharSet=CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr h,ref Interface f,IntPtr data,int size,out int needed,IntPtr x);
 [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr h);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr sec,uint disp,uint flags,IntPtr template);
 [DllImport("kernel32.dll")] static extern bool CancelIoEx(SafeFileHandle h,IntPtr p);
 public class Dev {
   public string Path, Key, Name, Ri="",Ro="",Rf=""; public Caps C;
   public bool Mi(string n) {return Path.IndexOf("&mi_"+n,StringComparison.OrdinalIgnoreCase)>=0;}
 }
 public static SafeFileHandle Open(string p,uint a,uint f) {return CreateFile(p,a,3,IntPtr.Zero,3,f,IntPtr.Zero);}
 public static List<Dev> Enumerate() {
   Guid g; HidD_GetHidGuid(out g);
   IntPtr list=SetupDiGetClassDevs(ref g,null,IntPtr.Zero,0x12);
   if(list==new IntPtr(-1)) throw new IOException("无法读取 Windows HID 列表");
   var result=new List<Dev>();
   try { for(int i=0;;i++){
     var f=new Interface(); f.size=Marshal.SizeOf(typeof(Interface));
     if(!SetupDiEnumDeviceInterfaces(list,IntPtr.Zero,ref g,i,ref f))break;
     int n; SetupDiGetDeviceInterfaceDetail(list,ref f,IntPtr.Zero,0,out n,IntPtr.Zero);
     if(n<8||n>32768)continue;
     IntPtr p=Marshal.AllocHGlobal(n); string s;
     try {Marshal.WriteInt32(p,IntPtr.Size==8?8:6);
       if(!SetupDiGetDeviceInterfaceDetail(list,ref f,p,n,out n,IntPtr.Zero))continue;
       s=Marshal.PtrToStringUni(IntPtr.Add(p,4)).ToLowerInvariant();
     } finally {Marshal.FreeHGlobal(p);}
     string key= s.Contains("vid_5253&pid_1021")?"mouse":s.Contains("vid_3554&pid_fa09")?"keyboard":
            s.Contains("vid_35bb&pid_a00b")?"headset":s.Contains("vid_35bb&pid_a211")?"headset-usb":null;
     if(key==null)continue;
     var d=new Dev {Path=s,Key=key,Name=""}; result.Add(d);
     using(var h=Open(s,0,0)){ IntPtr pp;
       if(h.IsInvalid||!HidD_GetPreparsedData(h,out pp))continue;
       try {Caps c; if(HidP_GetCaps(pp,out c)==0x00110000){d.C=c;if(c.Page>=0xFF00){d.Ri=Reports(pp,c,0);d.Ro=Reports(pp,c,1);d.Rf=Reports(pp,c,2);}}}
       finally {HidD_FreePreparsedData(pp);}
       var name=new byte[512]; if(HidD_GetProductString(h,name,name.Length))d.Name=Encoding.Unicode.GetString(name).TrimEnd('\0');
     }
   }} finally {SetupDiDestroyDeviceInfoList(list);}
   return result;
 }
 public static Reading Exchange(Dev dev,byte[] cmd,Func<byte[],Reading> parse,int ms,Action saw=null){
   using(var h=Open(dev.Path,0xC0000000,0x40000000)){
     if(h.IsInvalid)return null;
     try {
       using(var stream=new FileStream(h,FileAccess.ReadWrite,1,true)){
         try{
           var w=stream.WriteAsync(cmd,0,cmd.Length);
           if(!w.Wait(350))return null;
           var until=System.Diagnostics.Stopwatch.StartNew();
           while(until.ElapsedMilliseconds<ms){
             var raw=new byte[dev.C.Input]; var r=stream.ReadAsync(raw,0,raw.Length);
             if(!r.Wait(Math.Max(1,ms-(int)until.ElapsedMilliseconds)))return null;
             if(r.Result<=0)return null; if(saw!=null)saw();
             if(r.Result!=raw.Length)Array.Resize(ref raw,r.Result);
             Reading value=parse(raw); if(value!=null)return value;
           }
         } finally {if(!h.IsClosed)CancelIoEx(h,IntPtr.Zero);}
       }
     }catch(IOException){}catch(AggregateException){}catch(UnauthorizedAccessException){}
   }
   return null;
 }
}
class Reading {
 public int Level=-1; public bool Charging,Seen; public string Name,Kind,Link,Detail,AliasId;
 public Reading(){}
 public Reading(int p,bool c){Level=p;Charging=c;}
}
static class MonitorEngine {
 static DateTime lastWake=DateTime.MinValue; static bool headAnswered;
 static byte Sum(byte[] b,int n){int a=0; for(int i=0;i<n;i++)a+=b[i];return (byte)a;}
 static byte[] Frame(int n,params byte[] bytes){var a=new byte[n];Array.Copy(bytes,a,bytes.Length);return a;}
 public static Reading MouseFrame(byte[] b) {
   if(b.Length<13||b[0]!=0x11||b[1]!=0xF9)return null;
   int vid=(b[2]^255)|((b[3]^255)<<8), level=b[11]^255;
   if((vid!=0x5253&&vid!=0x3837)||level>100||(b[10]&8)!=0)return null;
   return new Reading(level,(b[12]^255)==1);
 }
 public static Reading KeyFrame(byte[] b){
   if(b.Length<20||b[0]!=0x13)return null;
   if(b[1]==0x0A&&b[2]==1&&b[3]==0&&b[4]==4&&b[5]==5&&b[6]>=1&&b[6]<=100&&b[19]==Sum(b,19))
     return new Reading(b[6],(b[7]&0x10)!=0);
   if((b[1]&0x7F)!=0x4A||b[5]<1||b[5]>100||b[4]<2)return null;
   if(b[19]!=Sum(b,19)&&!(b[19]==0&&b[2]==1&&b[3]==0))return null;
   return new Reading(b[5],b[6]>>4==1);
 }
 public static Reading HeadFrame(byte[] b,byte id,byte type){
   if(b.Length<8||b[0]!=id||b[1]!=0x35||b[2]!=0xBB||b[3]<3||b[3]>b.Length-5||b[4]!=0)return null;
   if(id==0xD0&&b[5]!=1)return new Reading();
   if(b[6]<1||b[6]>100)return null;
   return new Reading(b[6],b[3]>=4&&b[7]==1);
 }
 static Reading Mouse(Port.Dev d){
   if(!d.Mi("02")||d.C.Page!=0xFF01||d.C.Usage!=1||(d.C.Feature!=21&&d.C.Feature!=65)||
         !d.Rf.Split(',').Contains("11")||d.Name.IndexOf("MCHOSE M7",StringComparison.OrdinalIgnoreCase)<0)return null;
   using(var h=Port.Open(d.Path,0xC0000000,0)){
     if(h.IsInvalid)return null;
     var q=new byte[d.C.Feature]; for(int i=1;i<21;i++)q[i]=255; q[0]=0x11;q[1]=0xF9;
     for(int k=0;k<4;k++){
       if(!Port.HidD_SetFeature(h,q,q.Length))continue;
       Thread.Sleep(95);
       var b=new byte[d.C.Feature];b[0]=0x11;
       if(Port.HidD_GetFeature(h,b,b.Length)){var v=MouseFrame(b);if(v!=null)return v;}
     }
   }
   return null;
 }
 static Reading Keyboard(Port.Dev d){
   if(!d.Mi("01")||d.C.Usage!=2||(d.C.Page!=0xFF02&&d.C.Page!=0xFF04)||d.C.Input!=20||d.C.Output!=20 ||
      !d.Ri.Split(',').Contains("13")||!d.Ro.Split(',').Contains("13")||!String.Equals(d.Name,"2.4G Wireless Receiver",StringComparison.OrdinalIgnoreCase))return null;
   var b=Frame(20,0x13,0x4A,1);b[19]=Sum(b,19);
   return Port.Exchange(d,b,KeyFrame,1300);
 }
 static bool HeadPort(Port.Dev d) {return d.C.Page==0xFF02&&d.C.Usage==2&&d.C.Input==64&&d.C.Output==64&&d.Name.IndexOf("HECATE G5 Max",StringComparison.OrdinalIgnoreCase)>=0;}
 static Reading Head(Port.Dev d){
   if(!HeadPort(d))return null;
   byte id=(byte)(d.Key=="headset-usb"?0xE0:0xD0), kind=(byte)(id==0xE0?7:10);
   string s=id.ToString("X2"); if(!d.Ri.Split(',').Contains(s)||!d.Ro.Split(',').Contains(s))return null;
   return Port.Exchange(d,Frame(64,id,0x35,0xBB,1),b=>HeadFrame(b,id,kind),850,()=>headAnswered=true);
 }
 static Reading HecateWake(List<Port.Dev> ds){
   if(DateTime.UtcNow-lastWake<TimeSpan.FromMinutes(5))return null;
   var a=ds.FirstOrDefault(d=>d.Key=="headset"&&d.Mi("03")&&HeadPort(d)&&d.Path.Contains("&col04")&&d.Ro.Split(',').Contains("ED")&&d.Name=="HECATE G5 Max无线版");
   if(a==null)return null; lastWake=DateTime.UtcNow;
   return Port.Exchange(a,Frame(64,0xED,1),x=>null,90);
 }
 static Reading Row(string kind,string name,string link,bool seen,Reading value){
   var x=value??new Reading(); x.Kind=kind;x.Name=name;x.Link=link;x.Seen=seen;x.AliasId="known:"+kind; return x;
 }
 public static Reading[] Scan(){
   var ds=Port.Enumerate();
   var m=ds.Where(d=>d.Key=="mouse").Select(Mouse).FirstOrDefault(x=>x!=null);
   var k=ds.Where(d=>d.Key=="keyboard").Select(Keyboard).FirstOrDefault(x=>x!=null);
   var hh=ds.Where(d=>d.Key.StartsWith("headset")).OrderByDescending(d=>d.Key.Length).ToList(); bool cable=false;
   Reading h=null; headAnswered=false;
   foreach(var d in hh){h=Head(d); if(h!=null){cable=d.Key=="headset-usb";break;}}
   if(h==null&&!headAnswered&&hh.Count!=0){
      var earlier=lastWake; HecateWake(hh);
      if(earlier!=lastWake){Thread.Sleep(250); h=hh.Where(d=>d.Key=="headset").Select(Head).FirstOrDefault(x=>x!=null);}
   }
   return new[]{Row("鼠标","MCHOSE M7","USB 接收器",ds.Any(d=>d.Key=="mouse"),m),
      Row("键盘","2.4G 无线键盘","USB 接收器",ds.Any(d=>d.Key=="keyboard"),k),
      Row("耳机","HECATE G5 Max",cable?"USB 线":"USB 接收器",hh.Count!=0,h)};
 }
 public static void Tests(){
   byte[] m={0x11,0xF9,0xAC,0xAD,255,255,255,255,255,255,0xF7,0xB9,0xFE};
   byte[] k={0x13,0x4A,1,0,2,0x55,1,0,0,0,0,0,0,0,0,0,0,0,0,0xB6};
   byte[] h=Frame(64,0xD0,0x35,0xBB,0x0A,0,1,73,0);
   if(MouseFrame(m)==null||MouseFrame(m).Level!=70||!MouseFrame(m).Charging||KeyFrame(k)==null||
      KeyFrame(k).Level!=85||HeadFrame(h,0xD0,10)==null||HeadFrame(h,0xD0,10).Level!=73)throw new Exception("Valid fixtures failed");
   m[10]=255;k[19]++;h[6]=101;
   if(MouseFrame(m)!=null||KeyFrame(k)!=null||HeadFrame(h,0xD0,10)!=null||KeyFrame(new byte[20])!=null)throw new Exception("Invalid fixtures accepted");
 }
}

static class StandardDevices {
 const string Address="System.Devices.Aep.DeviceAddress", Category="System.Devices.Aep.Category", Model="System.Devices.Aep.ModelName",
   Connected="System.Devices.Aep.IsConnected", Level="System.Devices.BatteryLife", Container="System.Devices.Aep.ContainerId";
 [StructLayout(LayoutKind.Sequential)] struct Key {public Guid g;public uint pid;public Key(string s,uint n){g=new Guid(s);pid=n;}}
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)] static extern int CM_Get_Device_ID_List_SizeW(out uint len,string filter,uint flags);
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)] static extern int CM_Get_Device_ID_ListW(string filter,[Out] char[] ids,uint len,uint flags);
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint dev,string id,uint flags);
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)] static extern int CM_Get_DevNode_PropertyW(uint dev,ref Key key,out uint type,[Out] byte[] buf,ref uint len,uint flags);
 static readonly Key BtBattery=new Key("104ea319-6ee2-4701-bd47-8ddbf425bbe5",2);
 static readonly Key ContainerId=new Key("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c",2);
 static IEnumerable<string> Nodes(string bus) {
   uint n;const uint flags=0x101;
   if(CM_Get_Device_ID_List_SizeW(out n,bus,flags)!=0||n<2||n>200000)return new string[0];
   var a=new char[n];if(CM_Get_Device_ID_ListW(bus,a,n,flags)!=0)return new string[0];
   return new string(a).Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries);
 }
 static byte[] Property(uint dev,Key k,out uint type) {
   byte[] b=new byte[32];uint n=(uint)b.Length;
   if(CM_Get_DevNode_PropertyW(dev,ref k,out type,b,ref n,0)!=0||n>b.Length)return null;
   Array.Resize(ref b,(int)n);return b;
 }
 class BatteryNode { public string Id; public Guid Group; public int Value; }
 static List<BatteryNode> BatteryNodes() {
   var list=new List<BatteryNode>();
   foreach(var id in new[]{"BTHENUM","BTHLE","BTHLEDEVICE"}.SelectMany(Nodes)){
     uint dev,t;if(CM_Locate_DevNodeW(out dev,id,0)!=0)continue;
     var b=Property(dev,BtBattery,out t);int v=-1;
     if(b!=null&&b.Length==1&&t==3)v=b[0];
     if(b!=null&&b.Length==4&&(t==6||t==7))v=BitConverter.ToInt32(b,0);
     if(v<0||v>100)continue;
     var c=Property(dev,ContainerId,out t); Guid group=(c!=null&&c.Length==16&&t==13)?new Guid(c):Guid.Empty;
     list.Add(new BatteryNode{Id=id,Group=group,Value=v});
   }
   return list;
 }
 static T Result<T>(Windows.Foundation.IAsyncOperation<T> op,int ms) where T:class {
   var ctl=(Windows.Foundation.IAsyncInfo)op;var watch=System.Diagnostics.Stopwatch.StartNew();
   while((int)ctl.Status==0&&watch.ElapsedMilliseconds<ms)Thread.Sleep(20);
   if((int)ctl.Status==1)return op.GetResults();
   if((int)ctl.Status==0)ctl.Cancel();return null;
 }
 static object Val(Windows.Devices.Enumeration.DeviceInformation d,string k) {
   object v;return d.Properties.TryGetValue(k,out v)?v:null;
 }
 internal static int Numeric(object v) {
   if(v is byte||v is ushort||v is uint||v is short||v is int||v is long){
     long n=Convert.ToInt64(v);if(n>=0&&n<=100)return (int)n;
   }
   return -1;
 }
 static int Gatt(string id) {
   try {
     var opt=Result(Windows.Devices.Bluetooth.BluetoothLEDevice.FromIdAsync(id),1200);
     if(opt==null)return -1;
     using(opt){
       if(opt.ConnectionStatus!=Windows.Devices.Bluetooth.BluetoothConnectionStatus.Connected)return -1;
       var sr=Result(opt.GetGattServicesForUuidAsync(new Guid("0000180f-0000-1000-8000-00805f9b34fb"),Windows.Devices.Bluetooth.BluetoothCacheMode.Cached),1200);
       if(sr==null||sr.Services==null)return -1;
       var found=new List<int>(); foreach(var s in sr.Services)using(s) {
         if(sr.Status!=Windows.Devices.Bluetooth.GenericAttributeProfile.GattCommunicationStatus.Success||found.Count>=4)continue;
         var cr=Result(s.GetCharacteristicsForUuidAsync(new Guid("00002a19-0000-1000-8000-00805f9b34fb"),Windows.Devices.Bluetooth.BluetoothCacheMode.Cached),900);
         if(cr==null||cr.Status!=Windows.Devices.Bluetooth.GenericAttributeProfile.GattCommunicationStatus.Success)continue;
         foreach(var ch in cr.Characteristics.Take(4)){
           if((ch.CharacteristicProperties&Windows.Devices.Bluetooth.GenericAttributeProfile.GattCharacteristicProperties.Read)==0)continue;
           var rr=Result(ch.ReadValueAsync(Windows.Devices.Bluetooth.BluetoothCacheMode.Cached),900);
           if(rr==null||rr.Status!=Windows.Devices.Bluetooth.GenericAttributeProfile.GattCommunicationStatus.Success||rr.Value.Length!=1)continue;
           using(var reader=Windows.Storage.Streams.DataReader.FromBuffer(rr.Value)){int k=reader.ReadByte();if(k<=100)found.Add(k);}
         }
       }
       // Do not falsely combine different batteries such as two earbuds and a charging case.
       return found.Distinct().Count()==1?found[0]:-1;
     }
   }catch{return -1;}
 }
 public static List<Reading> Bluetooth() {
   var rows=new Dictionary<string,Reading>(StringComparer.OrdinalIgnoreCase); var nodes=BatteryNodes();
   var connected=Windows.Devices.Bluetooth.BluetoothConnectionStatus.Connected;
   var selectors=new[]{Windows.Devices.Bluetooth.BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(connected),
      Windows.Devices.Bluetooth.BluetoothDevice.GetDeviceSelectorFromConnectionStatus(connected)};
   for(int i=0;i<2;i++){
     var list=Result(Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(selectors[i],new[]{Address,Category,Model,Connected,Level,Container},
          Windows.Devices.Enumeration.DeviceInformationKind.AssociationEndpoint),2600);
     if(list==null)continue;
     foreach(var d in list){
       if(Val(d,Connected) is bool&&!(bool)Val(d,Connected))continue;
       string name=String.IsNullOrWhiteSpace(d.Name)?"蓝牙设备":d.Name.Trim();
       string addr=System.Text.RegularExpressions.Regex.Replace(Convert.ToString(Val(d,Address))??"","[^0-9a-fA-F]",""); if(addr.Length!=12)addr="";
       object cv=Val(d,Container);Guid group=cv is Guid?(Guid)cv:Guid.Empty;
       string key=group!=Guid.Empty?group.ToString():(addr.Length==12?addr:d.Id);
       int v=Numeric(Val(d,Level));string source="蓝牙";
       if(v<0){
          var matching=nodes.Where(x=>(group!=Guid.Empty&&x.Group==group)||(addr.Length==12&&
             x.Id.IndexOf(addr,StringComparison.OrdinalIgnoreCase)>=0)).Select(x=>x.Value).Distinct().ToArray();
          if(matching.Length==1)v=matching[0];
       }
       if(v>=0)source="蓝牙 · Windows";
       if(v<0&&i==0&&d.Pairing.IsPaired){v=Gatt(d.Id);if(v>=0)source="蓝牙 · 标准电量服务";}
       Reading old;
       if(rows.TryGetValue(key,out old)&&old.Level>=0)continue;
       rows[key]=new Reading{Kind="蓝牙",Name=name,Level=v,Seen=true,Link=source,AliasId="bt:"+DeviceAliases.PrivateKey(key),
          Detail=v>=0?"已读取系统或设备上报的电量":"已连接，未上报可读电量"};
     }
   }
   return rows.Values.OrderBy(r=>r.Name,StringComparer.CurrentCultureIgnoreCase).ToList();
 }
 public static List<Reading> OtherUsb() {
   var groups=new Dictionary<string,List<string[]>>(StringComparer.OrdinalIgnoreCase);
   var opts=new System.Management.EnumerationOptions{Timeout=TimeSpan.FromSeconds(3),ReturnImmediately=true,Rewindable=false};
   using(var s=new System.Management.ManagementObjectSearcher("root\\CIMV2",
     "SELECT Name,PNPClass,PNPDeviceID,Service FROM Win32_PnPEntity WHERE Present = TRUE",opts))
   using(var col=s.Get())foreach(System.Management.ManagementBaseObject o in col)using(o){
     string id=Convert.ToString(o["PNPDeviceID"]),name=Convert.ToString(o["Name"]),
            cls=Convert.ToString(o["PNPClass"]), service=Convert.ToString(o["Service"]);
     if(!id.StartsWith("USB\\",StringComparison.OrdinalIgnoreCase)&&!id.StartsWith("HID\\",StringComparison.OrdinalIgnoreCase))continue;
     var m=System.Text.RegularExpressions.Regex.Match(id,@"VID_([0-9a-f]{4})&PID_([0-9a-f]{4})",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
     if(!m.Success)continue;
     string key=(m.Groups[1].Value+":"+m.Groups[2].Value).ToUpperInvariant();
     if(key=="5253:1021"||key=="3554:FA09"||key=="35BB:A00B"||key=="35BB:A211")continue;
     List<string[]> g;if(!groups.TryGetValue(key,out g))groups[key]=g=new List<string[]>();
     g.Add(new[]{cls,name,service,id.StartsWith("USB\\",StringComparison.OrdinalIgnoreCase)?"usb":""});
   }
   var rows=new List<Reading>();foreach(var kv in groups){
     var g=kv.Value;
     if(!g.Any(x=>x[3]=="usb"))continue;
     string kind=String.Join("/",new[]{
       g.Any(x=>x[0]=="Mouse")?"鼠标":null,g.Any(x=>x[0]=="Keyboard")?"键盘":null,
       g.Any(x=>x[0]=="MEDIA"&&x[2].StartsWith("usbaudio",StringComparison.OrdinalIgnoreCase))?"音频":null}.Where(x=>x!=null));
     if(kind.Length==0)continue;
     string name=g.Where(x=>x[0]=="MEDIA").Select(x=>x[1]).FirstOrDefault(x=>!String.IsNullOrWhiteSpace(x));
     rows.Add(new Reading{Kind=kind, Name=name??("USB "+kind+"设备"),Link="USB · "+kv.Key,Seen=true,AliasId="usb:"+kv.Key,
         Detail="已识别，未找到兼容的 USB 电量读取方式"});
   }
   return rows.OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToList();
 }
}
class Snapshot {
 public List<Reading> Rows=new List<Reading>(); public string Warning="";
 public static Snapshot Read(){
   var s=new Snapshot();
   try { s.Rows.AddRange(MonitorEngine.Scan().Where(r=>r.Seen)); } catch {s.Warning="部分 USB 设备扫描失败";}
   try{s.Rows.AddRange(StandardDevices.Bluetooth());}catch{s.Warning="部分设备扫描未完成";}
   try{s.Rows.AddRange(StandardDevices.OtherUsb());}catch{s.Warning="部分设备扫描未完成";}
   return s;
 }
}


sealed class DeviceAliases {
 readonly string path; readonly Dictionary<string,string> values=new Dictionary<string,string>(StringComparer.Ordinal);
 public DeviceAliases(string p){
   path=p;
   try {
     var settings=new System.Xml.XmlReaderSettings { DtdProcessing=System.Xml.DtdProcessing.Prohibit,MaxCharactersInDocument=262144 };
     if(File.Exists(path))using(var reader=System.Xml.XmlReader.Create(path,settings)){
       var doc=System.Xml.Linq.XDocument.Load(reader);
       if(doc.Root!=null)foreach(var e in doc.Root.Elements("device")){
         string key=(string)e.Attribute("key"); string value=e.Value;
         if(!String.IsNullOrEmpty(key)&&value.Length>0&&value.Length<=24&&!value.Any(Char.IsControl))values[key]=value;
       }
     }
   }catch(IOException){}catch(UnauthorizedAccessException){}catch(System.Xml.XmlException){}
 }
 public static string Key(Reading r) {
   if(String.IsNullOrWhiteSpace(r.AliasId))return r.Kind+"|"+r.Name;
   return r.AliasId;
 }
 public string Alias(Reading r){string n;return values.TryGetValue(Key(r),out n)?n:"";}
 public string Display(Reading r){var n=Alias(r);return n.Length==0?r.Name:n;}
 public void Set(Reading r,string name){
   var key=Key(r);name=(name??"").Trim();
   if(name.Length>24||name.Any(Char.IsControl))throw new ArgumentException("昵称最多 24 个字符，不能换行。");
   var next=new Dictionary<string,string>(values,StringComparer.Ordinal);
   if(name.Length==0)next.Remove(key);else next[key]=name;
   var doc=new System.Xml.Linq.XDocument(new System.Xml.Linq.XElement("deviceNames",
      next.OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>new System.Xml.Linq.XElement("device",new System.Xml.Linq.XAttribute("key",x.Key),x.Value))));
   Directory.CreateDirectory(Path.GetDirectoryName(path));
   string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
   try {
     doc.Save(tmp);
     if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
     values.Clear(); foreach(var x in next)values.Add(x.Key,x.Value);
   }finally{if(File.Exists(tmp))File.Delete(tmp);}
 }
 public static string LocalPath(){return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PeripheralBatteryDesk","device-names.xml");}
 public static string PrivateKey(string text){
   using(var h=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-","");
 }
 public static void Test(){
   string dir=Path.Combine(Path.GetTempPath(),"PeripheralBattery-Test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
   string p=Path.Combine(dir,"device-names.xml");var a=new Reading{Name="MCHOSE M7",AliasId="mouse-test"};var b=new Reading{Name="MCHOSE M7",AliasId="other-test"};
   try {
     new DeviceAliases(p).Set(a,"我的 & 鼠标 <主>");
     var copy=new DeviceAliases(p);
     if(copy.Display(a)!="我的 & 鼠标 <主>"||copy.Display(b)!=b.Name)throw new Exception("Alias round-trip failed");
     copy.Set(a,"");
     if(new DeviceAliases(p).Display(a)!=a.Name)throw new Exception("Alias reset failed");
   }finally{if(File.Exists(p))File.Delete(p);try{Directory.Delete(dir);}catch(IOException){}}
 }
}

class FloatWindow : Form {
 static readonly Color Bg=Color.FromArgb(19,32,40), Line=Color.FromArgb(52,74,81), TextFg=Color.FromArgb(239,248,245), Dim=Color.FromArgb(154,183,181), Mint=Color.FromArgb(124,225,187);
 readonly Label title, count; readonly Button listButton,refresh,close; readonly Label[] value=new Label[4], name=new Label[4];
 readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer(), hotplug=new System.Windows.Forms.Timer();
 readonly ToolTip tip=new ToolTip();
 Snapshot data=new Snapshot(); bool busy,again,loaded,editing;
 public bool Scanned {get;private set;}
 public Snapshot Data {get{return data;}}
 public event Action DataChanged;
 public string DisplayLabel(Reading r){return aliases.Display(r);}
 public void RefreshReadings(){Reload();}
 public void OpenDevices(Form owner){ShowList(owner);}
 public void CloseDevices(){if(list!=null&&!list.IsDisposed)list.Close();}
 public void StartMonitoring(){if(loaded)return;loaded=true;Reload();timer.Start();}
 Form list; ListView view; Label listInfo; Button rename;
 readonly DeviceAliases aliases=new DeviceAliases(DeviceAliases.LocalPath());
 [DllImport("user32.dll")] static extern bool ReleaseCapture();
 [DllImport("user32.dll",CharSet=CharSet.Auto)] static extern IntPtr SendMessage(IntPtr h,int m,IntPtr a,IntPtr b);
 Label Lab(string s,int x,int y,int w,int h,int pt,Color fg,bool bold=false){
   var z=new Label{Text=s,Bounds=new Rectangle(x,y,w,h),ForeColor=fg,Font=new Font("Microsoft YaHei UI",pt,bold?FontStyle.Bold:FontStyle.Regular),
     TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,UseMnemonic=false};Controls.Add(z);return z;
 }
 Button Btn(string s,string access,int x,int w){
   var z=new Button{Text=s,AccessibleName=access,Bounds=new Rectangle(x,6,w,26),ForeColor=TextFg,BackColor=Color.FromArgb(31,50,59),
      FlatStyle=FlatStyle.Flat,Font=new Font("Microsoft YaHei UI",9),TabStop=true,UseVisualStyleBackColor=false};
   z.FlatAppearance.BorderSize=0;Controls.Add(z);return z;
 }
 public FloatWindow(){
   Text="外设电量"; Icon=System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); BackColor=Bg;ForeColor=TextFg;FormBorderStyle=FormBorderStyle.None;
   AutoScaleMode=AutoScaleMode.Dpi;AutoScaleDimensions=new SizeF(96,96);ShowInTaskbar=true;TopMost=true;StartPosition=FormStartPosition.Manual;
   ClientSize=new Size(322,155);
   title=Lab("外设电量",12,5,111,28,13,TextFg,true);
   listButton=Btn("设备列表","设备列表",140,77);refresh=Btn("刷新","刷新电量",223,48);close=Btn("×","关闭悬浮窗",278,32);
   tip.SetToolTip(title,"按住这里可拖动悬浮窗");tip.SetToolTip(refresh,"立即读取设备电量");
   close.Click+=(s,e)=>Close();refresh.Click+=(s,e)=>Reload(); listButton.Click+=(s,e)=>ShowList(this);
   title.MouseDown+=Drag;MouseDown+=Drag;
   for(int i=0;i<4;i++){
      name[i]=Lab("",13,38+i*26,220,24,10,TextFg);
      value[i]=Lab("",238,38+i*26,70,24,13,Mint,true);
      value[i].TextAlign=ContentAlignment.MiddleRight;
   }
   count=Lab("正在读取设备…",13,118,294,21,9,Dim);
   timer.Interval=120000;timer.Tick+=(s,e)=>Reload(); hotplug.Interval=1000;
   hotplug.Tick+=(s,e)=>{hotplug.Stop();Reload();};
   Shown+=(s,e)=>{ var b=Screen.FromPoint(Cursor.Position).WorkingArea;Location=new Point(b.Right-Width-18,b.Top+20);Present(); };
   FormClosed+=(s,e)=>{timer.Dispose();hotplug.Dispose();tip.Dispose();};
 }
 void Drag(object s,MouseEventArgs e){if(e.Button!=MouseButtons.Left)return;ReleaseCapture();SendMessage(Handle,0xA1,new IntPtr(2),IntPtr.Zero);}
 protected override void WndProc(ref Message m){
   if(loaded&&m.Msg==0x219&& (m.WParam.ToInt32()==0x7||m.WParam.ToInt32()==0x8000||m.WParam.ToInt32()==0x8004)){hotplug.Stop();hotplug.Start();}
   base.WndProc(ref m);
 }
 protected override void OnPaint(PaintEventArgs e){base.OnPaint(e);using(var p=new Pen(Line))e.Graphics.DrawRectangle(p,0,0,Width-1,Height-1);}
 async void Reload(){
   if(busy){again=true;return;} busy=true;refresh.Enabled=false;
   try {data=await Task.Run(()=>Snapshot.Read());if(IsDisposed)return;Scanned=true;if(!editing)Present();}
   catch {if(!IsDisposed)count.Text="读取失败，请刷新重试";}
   finally {busy=false;if(!IsDisposed){refresh.Enabled=true;if(again){again=false;Reload();}}}
 }
 void Present(){
   var compact=data.Rows.Where(x=>x.Level>=0||String.IsNullOrEmpty(x.Detail)).Take(4).ToArray();
   float scale=title.Height/28.0f;
   for(int i=0;i<4;i++){
     bool active=i<compact.Length;
     name[i].Visible=active;value[i].Visible=active;
     if(!active)continue;
     var r=compact[i];
     name[i].Text=aliases.Display(r);
     value[i].Text=r.Level<0?"—":r.Level+"%"+(r.Charging?" ⚡":"");
     value[i].ForeColor=r.Level<0?Dim:(r.Level<=20?Color.FromArgb(255,173,130):Mint);
     tip.SetToolTip(name[i],r.Name+" · "+r.Link);
     tip.SetToolTip(value[i],r.Level<0?"接收器已识别，暂未读到外设电量":r.Charging?"充电中":r.Link);
   }
   count.Top=(int)((45+26*compact.Length)*scale);
   count.Text=data.Warning.Length!=0?data.Warning:(data.Rows.Count==0?"未识别到外设 · 点刷新重试":
      "识别 "+data.Rows.Count+" · 有电量 "+data.Rows.Count(x=>x.Level>=0)+" · "+DateTime.Now.ToString("HH:mm"));
   ClientSize=new Size(ClientSize.Width,count.Bottom+(int)(7*scale));
   var b=Screen.FromControl(this).WorkingArea; if(Bottom>b.Bottom)Top=Math.Max(b.Top,b.Bottom-Height);
   FillList(); if(DataChanged!=null)DataChanged();
 }
 void ShowList(Form owner){
   if(list!=null&&!list.IsDisposed){list.Activate();return;}
   list=new Form{Text="已识别设备",Icon=this.Icon,ClientSize=new Size(665,330),MinimumSize=new Size(590,260),StartPosition=FormStartPosition.CenterParent,Font=new Font("Microsoft YaHei UI",9),BackColor=Bg,ForeColor=TextFg,TopMost=true};
   view=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,HeaderStyle=ColumnHeaderStyle.Nonclickable,
     BackColor=Bg,ForeColor=TextFg,BorderStyle=BorderStyle.None,UseCompatibleStateImageBehavior=false};
   view.Columns.Add("显示名称",142);view.Columns.Add("原设备名",146);view.Columns.Add("连接",104);view.Columns.Add("电量",58);view.Columns.Add("状态",196);
   view.MultiSelect=false;view.HideSelection=false;
   view.DoubleClick+=(s,e)=>RenameSelected();
   view.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.F2){e.Handled=true;RenameSelected();}};
   view.SelectedIndexChanged+=(s,e)=>{if(rename!=null)rename.Enabled=view.SelectedItems.Count==1;};
   var strip=new System.Windows.Forms.Panel{Dock=DockStyle.Bottom,Height=40,BackColor=Bg};
   listInfo=new Label{Dock=DockStyle.Fill,Padding=new Padding(7,0,0,0),TextAlign=ContentAlignment.MiddleLeft,ForeColor=Dim,AutoEllipsis=true};
   rename=new Button{Text="重命名",AccessibleName="重命名设备",Dock=DockStyle.Right,Width=88,FlatStyle=FlatStyle.Flat,BackColor=Color.FromArgb(31,50,59),ForeColor=TextFg,Enabled=false};
   rename.Click+=(s,e)=>RenameSelected();strip.Controls.Add(listInfo);strip.Controls.Add(rename);
   list.Controls.Add(view);list.Controls.Add(strip);FillList();if(owner!=null&&owner.Visible)list.Show(owner);else{list.StartPosition=FormStartPosition.CenterScreen;list.Show();}
 }

 void RenameSelected(){
   if(view==null||view.SelectedItems.Count!=1)return;
   var row=view.SelectedItems[0].Tag as Reading;if(row==null)return;
   using(var dialog=new Form {Text="重命名设备",Icon=this.Icon,ClientSize=new Size(363,147),StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,
        MaximizeBox=false,MinimizeBox=false,Font=new Font("Microsoft YaHei UI",9),ShowInTaskbar=false,TopMost=true}){
     var label=new Label{Text="原名："+row.Name,AutoEllipsis=true,Bounds=new Rectangle(12,10,338,24)};
     var input=new TextBox{Text=aliases.Alias(row),AccessibleName="设备昵称",MaxLength=24,Bounds=new Rectangle(12,42,338,27)};
     var hint=new Label{Text="最多 24 个字符。清空后保存可恢复原名。",Bounds=new Rectangle(12,73,338,23)};
     var ok=new Button{Text="保存",Bounds=new Rectangle(191,107,75,29)};
     var cancel=new Button{Text="取消",Bounds=new Rectangle(275,107,75,29),DialogResult=DialogResult.Cancel};
     ok.Click+=(s,e)=>{try{aliases.Set(row,input.Text);dialog.DialogResult=DialogResult.OK;}
         catch(Exception){MessageBox.Show(dialog,"没能保存昵称，请重试。","未保存",MessageBoxButtons.OK,MessageBoxIcon.Warning);}};
     dialog.Controls.AddRange(new Control[]{label,input,hint,ok,cancel});dialog.AcceptButton=ok;dialog.CancelButton=cancel;
     dialog.Shown+=(s,e)=>{input.Focus();input.SelectAll();};
     editing=true;
     try{dialog.ShowDialog(list);}
     finally{editing=false;Present();}
   }
 }

 void FillList(){
   if(list==null||list.IsDisposed)return;
   string selected=view.SelectedItems.Count==1?DeviceAliases.Key((Reading)view.SelectedItems[0].Tag):null;
   view.BeginUpdate();try{
     view.Items.Clear();
     foreach(var r in data.Rows){
        string status=r.Level>=0?(r.Charging?"充电中":"已读取"):(!String.IsNullOrEmpty(r.Detail)?r.Detail:"已识别接收器，暂未读到电量");
        var item=new ListViewItem(new[]{aliases.Display(r),r.Name,r.Link,r.Level>=0?r.Level+"%":"—",status});item.Tag=r;view.Items.Add(item);
        if(DeviceAliases.Key(r)==selected)item.Selected=true;
     }
   }finally{view.EndUpdate();}
   listInfo.Text=data.Rows.Count==0?"暂无可列出的设备。请连接设备后点「刷新」。":"选中一项即可改昵称。原名保留，昵称只存在本机。";
 }
}

sealed class TrayPreferences {
 readonly string path;
 public TrayPreferences(string p){path=p;}
 public bool FloatEnabled {get {try{return File.Exists(path)&&File.ReadAllText(path).Trim()=="float=on";}catch{return false;}}}
 public void Save(bool on){
   Directory.CreateDirectory(Path.GetDirectoryName(path));
   string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
   try{File.WriteAllText(tmp,on?"float=on":"float=off");if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);}
   finally{if(File.Exists(tmp))File.Delete(tmp);}
 }
 public static string LocalPath(){return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PeripheralBatteryDesk","tray-preferences.txt");}
}
sealed class ShellIcon:NativeWindow,IDisposable {
 const int Callback=0x824B;
 const uint IconId=47;
 readonly Icon image;
 readonly int taskbar;
 internal static readonly int OpenMsg=RegisterWindowMessage("PeripheralBatteryFloat.OpenSettings.23");
 bool added,modern;
 public event Action Open,Hover,Leave,Motion;
 public event Action<Point> Menu;
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct Data {
   public uint size;public IntPtr hwnd;public uint id,flags,message;public IntPtr icon;
   [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string tip;
   public uint state,mask;
   [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)]public string info;
   public uint version;
   [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)]public string infoTitle;
   public uint infoFlags;public Guid guid;public IntPtr balloon;
 }
 [StructLayout(LayoutKind.Sequential)] struct Identifier {public uint size;public IntPtr hwnd;public uint id;public Guid guid;}
 [StructLayout(LayoutKind.Sequential)] struct Rect {public int l,t,r,b;}
 [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern bool Shell_NotifyIcon(uint code,ref Data data);
 [DllImport("shell32.dll")] static extern int Shell_NotifyIconGetRect(ref Identifier id,out Rect rect);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int RegisterWindowMessage(string s);
 [DllImport("user32.dll")] static extern bool PostMessage(IntPtr w,int m,IntPtr a,IntPtr b);
 [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr w);
 public ShellIcon(Icon i){
   image=i;taskbar=RegisterWindowMessage("TaskbarCreated"); CreateHandle(new CreateParams{Caption="PeripheralBattery.Tray",Style=0});
 }
 Data Item() {return new Data{size=(uint)Marshal.SizeOf(typeof(Data)),hwnd=Handle,id=IconId,flags=7,message=Callback,icon=image.Handle,tip="外设电量",info="",infoTitle=""};}
 public bool Ensure(){
   if(added)return true;var data=Item();added=Shell_NotifyIcon(0,ref data);
   if(added){data.version=4;modern=Shell_NotifyIcon(4,ref data);}
   return added;
 }
 public Rectangle Bounds() {
   var id=new Identifier{size=(uint)Marshal.SizeOf(typeof(Identifier)),hwnd=Handle,id=IconId};
   Rect r;
   return added&&Shell_NotifyIconGetRect(ref id,out r)==0&&r.r>r.l&&r.b>r.t?Rectangle.FromLTRB(r.l,r.t,r.r,r.b):Rectangle.Empty;
 }
 public static void RequestSettings() {PostMessage(new IntPtr(0xFFFF),OpenMsg,IntPtr.Zero,IntPtr.Zero);}
 public void Foreground() {SetForegroundWindow(Handle);}
 public void ResetFocus(){var a=Item();if(added)Shell_NotifyIcon(3,ref a);}
 protected override void WndProc(ref Message m){
   if(m.Msg==taskbar){added=false;Ensure();}
   else if(m.Msg==OpenMsg){if(Open!=null)Open();}
   else if(m.Msg==Callback){
     int e=(int)((ulong)m.LParam.ToInt64()&0xFFFF);
     if(e==0x406){if(Hover!=null)Hover();}
     else if(e==0x407){if(Leave!=null)Leave();}
     else if(e==0x200){if(Motion!=null)Motion();}
     else if((modern&&(e==0x400||e==0x401))||(!modern&&e==0x202)){if(Open!=null)Open();}
     else if((modern&&e==0x7B)||(!modern&&e==0x205)){
       if(Menu!=null){
         long a=m.WParam.ToInt64();Point p=modern?new Point(unchecked((short)(a&0xFFFF)),unchecked((short)((a>>16)&0xFFFF))):Cursor.Position;
         if(!Screen.AllScreens.Any(z=>z.Bounds.Contains(p)))p=Cursor.Position;
         Menu(p);
       }
     }
   }else base.WndProc(ref m);
 }
 public void Dispose(){if(added){var a=Item();Shell_NotifyIcon(2,ref a);added=false;}if(Handle!=IntPtr.Zero)DestroyHandle();}
}
static class TrayTheme {
 internal static readonly Color Bg=Color.FromArgb(22,36,45), Card=Color.FromArgb(32,51,59), Line=Color.FromArgb(62,83,89),
 High=Color.FromArgb(238,248,244), Dim=Color.FromArgb(169,193,190), Green=Color.FromArgb(124,225,187), Low=Color.FromArgb(255,175,125);
 public static Label Label(string text,int x,int y,int w,int h,int size,Color fg,bool bold=false){
   return new Label{Text=text,Bounds=new Rectangle(x,y,w,h),ForeColor=fg,Font=new Font("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular),TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,UseMnemonic=false};
 }
 public static Button Button(string text,int x,int y,int w,int h){
   var b=new Button{Text=text,Bounds=new Rectangle(x,y,w,h),ForeColor=High,BackColor=Card,FlatStyle=FlatStyle.Flat,Font=new Font("Microsoft YaHei UI",9),UseVisualStyleBackColor=false};
   b.FlatAppearance.BorderColor=Line;b.FlatAppearance.MouseOverBackColor=Color.FromArgb(43,69,74);return b;
 }
}
sealed class HoverCard:Form {
 readonly Label[] names=new Label[4], levels=new Label[4];
 readonly Meter[] meters=new Meter[4];
 readonly Label footer, empty;
 readonly System.Windows.Forms.Timer fade=new System.Windows.Forms.Timer{Interval=18};
 public int ShownRows {get;private set;} public string FirstReading {get{return levels[0].Text;}}
 public HoverCard(){
   Text="外设电量预览";FormBorderStyle=FormBorderStyle.None;TopMost=true;ShowInTaskbar=false;StartPosition=FormStartPosition.Manual;
   BackColor=TrayTheme.Bg;ClientSize=new Size(302,122);AutoScaleMode=AutoScaleMode.Dpi;AutoScaleDimensions=new SizeF(96,96);
   Controls.Add(TrayTheme.Label("外设电量",15,10,245,29,14,TrayTheme.High,true));
   empty=TrayTheme.Label("正在读取设备…",16,42,268,30,10,TrayTheme.Dim);Controls.Add(empty);
   footer=TrayTheme.Label("点图标打开设置",15,84,272,23,9,TrayTheme.Dim);Controls.Add(footer);
   for(int i=0;i<4;i++){
     names[i]=TrayTheme.Label("",16,44+i*34,208,21,9,TrayTheme.High);
     levels[i]=TrayTheme.Label("",225,44+i*34,58,22,11,TrayTheme.Green,true);levels[i].TextAlign=ContentAlignment.MiddleRight;
     meters[i]=new Meter{Bounds=new Rectangle(16,68+i*34,267,4)};
     Controls.Add(names[i]);Controls.Add(levels[i]);Controls.Add(meters[i]);
   }
   fade.Tick+=(s,e)=>{if(!Visible){fade.Stop();return;}Opacity=Math.Min(.98,Opacity+.16);if(Opacity>=.98)fade.Stop();};
 }
 protected override bool ShowWithoutActivation {get{return true;}}
 protected override CreateParams CreateParams {get{var p=base.CreateParams;p.ExStyle|=0x08000080;return p;}}
 protected override void WndProc(ref Message m){if(m.Msg==0x84){m.Result=new IntPtr(-1);return;}base.WndProc(ref m);}
 protected override void OnPaint(PaintEventArgs e){base.OnPaint(e);using(var p=new Pen(TrayTheme.Line))e.Graphics.DrawRectangle(p,0,0,Width-1,Height-1);}
 protected override void Dispose(bool b){if(b)fade.Dispose();base.Dispose(b);}
 public void Render(Snapshot snapshot,Func<Reading,string> label,bool scanned){
   var rows=snapshot.Rows.OrderByDescending(r=>r.Level>=0).Take(4).ToArray();ShownRows=rows.Length;
   float scale=names[0].Height/21.0f;
   for(int i=0;i<4;i++){
      bool active=i<rows.Length;
      names[i].Visible=active;levels[i].Visible=active;meters[i].Visible=active;
      if(!active)continue;
      var a=rows[i];names[i].Text=label(a);levels[i].Text=a.Level<0?"—":a.Level+"%"+(a.Charging?" ⚡":"");
      levels[i].ForeColor=a.Level<0?TrayTheme.Dim:a.Level<=20?TrayTheme.Low:TrayTheme.Green;
      meters[i].Level=a.Level;meters[i].Invalidate();
   }
   empty.Visible=rows.Length==0;
   empty.Text=!scanned?"正在读取设备…":snapshot.Warning!=""?snapshot.Warning:"未识别到可展示的设备";
   footer.Top=(int)((rows.Length==0?78:48+rows.Length*34)*scale);
   footer.Text=snapshot.Rows.Count>4?"另有 "+(snapshot.Rows.Count-4)+" 台 · 点击查看设备列表":"点图标打开设置";
   ClientSize=new Size(ClientSize.Width,footer.Bottom+8);
 }
 internal static Point Place(Rectangle anchor,Rectangle work,Size size) {
   int x=Math.Max(work.Left+4,Math.Min(anchor.Right-size.Width,work.Right-size.Width-4));
   int y=anchor.Top-size.Height-7;
   if(y<work.Top+4)y=anchor.Bottom+7;
   y=Math.Max(work.Top+4,Math.Min(y,work.Bottom-size.Height-4));
   return new Point(x,y);
 }
 public void DisplayAt(Rectangle anchor){
   Location=Place(anchor,Screen.FromRectangle(anchor).WorkingArea,Size);
   if(Visible)return;
   Opacity=.65;Show();Location=Place(anchor,Screen.FromRectangle(anchor).WorkingArea,Size);fade.Start();
 }
 sealed class Meter:Control {
   public int Level=-1;
   protected override void OnPaint(PaintEventArgs e){
      e.Graphics.Clear(TrayTheme.Line);
      if(Level>=0)using(var b=new SolidBrush(Level<=20?TrayTheme.Low:TrayTheme.Green))
        e.Graphics.FillRectangle(b,0,0,(int)(Width*Level/100.0),Height);
   }
 }
}
sealed class TrayController:ApplicationContext {
 readonly TrayPreferences prefs; readonly bool diagnostic;
 readonly FloatWindow panel=new FloatWindow();
 readonly HoverCard card=new HoverCard();
 readonly ShellIcon icon;
 readonly Icon appIcon;
 readonly System.Windows.Forms.Timer delay=new System.Windows.Forms.Timer{Interval=380},watch=new System.Windows.Forms.Timer{Interval=130},
   reconnect=new System.Windows.Forms.Timer{Interval=3000};
 readonly ContextMenuStrip menu=new ContextMenuStrip();
 readonly ToolStripMenuItem overlay;
 Rectangle anchor;bool firstIdle=true,shutting,settingsWrite;Form settings;CheckBox visible;Label summary;
 public TrayController(bool probe=false){
   diagnostic=probe; prefs=new TrayPreferences(probe?Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"tray-probe-settings.txt"):TrayPreferences.LocalPath());
   appIcon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
   icon=new ShellIcon(appIcon??SystemIcons.Application);
   icon.Open+=OpenSettings;
   icon.Hover+=()=>{delay.Stop();ShowCard();};
   icon.Motion+=()=>{if(!delay.Enabled&&!card.Visible&&!menu.Visible)delay.Start();};
   icon.Leave+=HideCard;
   icon.Menu+=p=>{HideCard();overlay.Checked=panel.Visible;icon.Foreground();menu.Show(p);};
   menu.Items.Add("设置",null,(s,e)=>OpenSettings());
   overlay=new ToolStripMenuItem("显示悬浮窗",null,(s,e)=>SetOverlay(!panel.Visible,true));menu.Items.Add(overlay);
   menu.Items.Add("设备列表",null,(s,e)=>ShowDevices());
   menu.Items.Add("刷新电量",null,(s,e)=>panel.RefreshReadings());
   menu.Items.Add(new ToolStripSeparator());
   menu.Items.Add("退出",null,(s,e)=>ExitThread());menu.Closed+=(s,e)=>icon.ResetFocus();
   delay.Tick+=(s,e)=>{delay.Stop();ShowCard();};
   watch.Tick+=(s,e)=>{
     if(!card.Visible)return;
     var actual=icon.Bounds();if(actual!=Rectangle.Empty)anchor=actual;
     var a=anchor;a.Inflate(5,5);
     if(!a.Contains(Cursor.Position))HideCard();
   };
   reconnect.Tick+=(s,e)=>{if(icon.Ensure())reconnect.Stop();};
   panel.DataChanged+=()=>{
      UpdateSettings();if(card.Visible){card.Render(panel.Data,panel.DisplayLabel,panel.Scanned);card.DisplayAt(anchor);}
   };
   panel.FormClosing+=(s,e)=>{
      if(!shutting&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;SetOverlay(false,true);}
   };
   Application.Idle+=Start;
 }
 void Start(object s,EventArgs e){
   if(!firstIdle)return;firstIdle=false;Application.Idle-=Start;
   var handle=panel.Handle;
   if(!icon.Ensure()){reconnect.Start();OpenSettings();}
   panel.StartMonitoring();
   if(!diagnostic&&prefs.FloatEnabled)SetOverlay(true,false);
   if(diagnostic)Probe();
 }
 async void Probe(){
   string log=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"tray-check.txt");
   try {
     if(!icon.Ensure()||panel.Visible)throw new Exception("Tray startup or overlay default failed");
     for(int i=0;i<80&&!panel.Scanned;i++)await Task.Delay(100);
     if(!panel.Scanned)throw new Exception("No scan result");
     var work=Screen.PrimaryScreen.WorkingArea;
     var rect=new Rectangle(work.Right-36,work.Bottom,24,24);
     card.Render(panel.Data,panel.DisplayLabel,panel.Scanned);
     if(card.ShownRows!=Math.Min(4,panel.Data.Rows.Count))throw new Exception("Wrong preview rows");
     var pos=HoverCard.Place(rect,work,card.Size);
     if(!work.Contains(new Rectangle(pos,card.Size)))throw new Exception("Hover card outside work area");
     card.DisplayAt(rect);
     if(!card.Visible||card.ShowInTaskbar)throw new Exception("Hover card window state");
     HideCard();
     SetOverlay(true,true);
     if(!panel.Visible||!prefs.FloatEnabled)throw new Exception("Overlay preference did not turn on");
     SetOverlay(false,true);
     if(panel.Visible||prefs.FloatEnabled)throw new Exception("Overlay preference did not turn off");
     OpenSettings();
     if(!settings.Visible||visible.Checked)throw new Exception("Settings did not reflect overlay state");
     settings.Close();
     File.WriteAllText(log,"PASS tray registration, initial hidden overlay, card rendering and placement, settings, toggle persistence, rows="
       +card.ShownRows+", first="+card.FirstReading);
   }catch(Exception e){Environment.ExitCode=1;File.WriteAllText(log,e.ToString());}
   finally{try{File.Delete(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"tray-probe-settings.txt"));}catch{}ExitThread();}
 }
 void ShowCard(){
   if(shutting||menu.Visible)return;
   anchor=icon.Bounds();Point p=Cursor.Position;
   if(anchor==Rectangle.Empty)anchor=new Rectangle(p.X-8,p.Y-8,16,16);
   var hit=anchor;hit.Inflate(5,5);if(!hit.Contains(p))return;
   card.Render(panel.Data,panel.DisplayLabel,panel.Scanned);card.DisplayAt(anchor);watch.Start();
 }
 void HideCard(){delay.Stop();watch.Stop();if(card.Visible)card.Hide();}
 void SetOverlay(bool show,bool persist) {
   if(persist)try{prefs.Save(show);}catch{if(summary!=null&&!summary.IsDisposed)summary.Text="设置未能保存，下次将沿用原设置。";}
   if(show){if(!panel.Visible)panel.Show();}
   else if(panel.Visible)panel.Hide();
   if(visible!=null&&!visible.IsDisposed){settingsWrite=true;visible.Checked=show;settingsWrite=false;}
 }
 void ShowDevices(){HideCard();panel.OpenDevices(settings!=null&&!settings.IsDisposed?settings:null);}
 void UpdateSettings(){
   if(summary==null||summary.IsDisposed)return;
   if(!panel.Scanned){summary.Text="正在读取设备…";return;}
   var s=panel.Data;
   summary.Text=s.Rows.Count+" 台已识别，"+s.Rows.Count(r=>r.Level>=0)+" 台有电量";
   if(s.Warning!="")summary.Text+="  ·  "+s.Warning;
 }
 void OpenSettings(){
   HideCard();
   if(settings!=null&&!settings.IsDisposed){settings.Show();settings.Activate();return;}
   settings=new Form{Text="外设电量设置",Icon=appIcon,FormBorderStyle=FormBorderStyle.FixedSingle,MinimizeBox=false,MaximizeBox=false,
      StartPosition=FormStartPosition.CenterScreen,ClientSize=new Size(405,271),BackColor=TrayTheme.Bg,ForeColor=TrayTheme.High,
      AutoScaleMode=AutoScaleMode.Dpi,AutoScaleDimensions=new SizeF(96,96)};
   settings.Controls.Add(TrayTheme.Label("外设电量",19,12,365,39,20,TrayTheme.High,true));
   settings.Controls.Add(TrayTheme.Label("平时留在托盘，需要时再看。",21,55,352,23,10,TrayTheme.Dim));
   var section=new Panel{Bounds=new Rectangle(20,92,365,77),BackColor=TrayTheme.Card}; settings.Controls.Add(section);
   visible=new CheckBox{Text="显示桌面悬浮窗",Bounds=new Rectangle(13,11,325,26),ForeColor=TrayTheme.High,
      Font=new Font("Microsoft YaHei UI",11,FontStyle.Bold),Checked=panel.Visible,UseVisualStyleBackColor=false,BackColor=TrayTheme.Card};
   section.Controls.Add(visible);visible.CheckedChanged+=(s,e)=>{if(!settingsWrite)SetOverlay(visible.Checked,true);};
   section.Controls.Add(TrayTheme.Label("始终置顶，可拖动；关闭它不会退出程序。",15,43,330,24,9,TrayTheme.Dim));
   summary=TrayTheme.Label("",21,176,360,23,9,TrayTheme.Dim);settings.Controls.Add(summary);
   var devices=TrayTheme.Button("设备列表",20,215,110,34);devices.Click+=(s,e)=>ShowDevices();settings.Controls.Add(devices);
   var refresh=TrayTheme.Button("立即刷新",139,215,110,34);refresh.Click+=(s,e)=>panel.RefreshReadings();settings.Controls.Add(refresh);
   var quit=TrayTheme.Button("关闭设置",275,215,110,34);quit.Click+=(s,e)=>settings.Close();settings.Controls.Add(quit);
   UpdateSettings();settings.Show();settings.Activate();
 }
 protected override void ExitThreadCore(){
   if(!shutting){
     shutting=true;Application.Idle-=Start;HideCard();delay.Dispose();watch.Dispose();reconnect.Dispose();menu.Dispose();
     icon.Dispose();card.Dispose();if(settings!=null&&!settings.IsDisposed)settings.Dispose();panel.CloseDevices();panel.Dispose();
     if(appIcon!=null)appIcon.Dispose();
   }
   base.ExitThreadCore();
 }
}

static class PortableProgram {
 [STAThread] static void Main(string[] args) {
   if(args.Length>0&&args[0]=="--check"){
     try {
       MonitorEngine.Tests(); DeviceAliases.Test();
       if(StandardDevices.Numeric((byte)0)!=0||StandardDevices.Numeric("42")!=-1||StandardDevices.Numeric(101)!=-1)throw new Exception("Range test failed");
       var output=new List<string>{"Parser and alias round-trip tests passed."};
       var s=Snapshot.Read();output.Add("Warning: "+s.Warning);
       output.AddRange(s.Rows.Select(x=>x.Kind+" | "+x.Name+" | "+x.Link+" | level="+x.Level+" | "+x.Detail));
       File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"check-v2.txt"),output,new UTF8Encoding(true));
     }catch(Exception e){File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"check-v2.txt"),e.ToString());Environment.ExitCode=1;}
     return;
   }
   bool first;using(var one=new Mutex(true,@"Local\PeripheralBatteryFloatV3",out first)){
      if(!first){ShellIcon.RequestSettings();return;}
      Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
      Application.Run(new TrayController(args.Length>0&&args[0]=="--tray-check"));
   }
 }
}




