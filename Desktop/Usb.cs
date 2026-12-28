using System.IO;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;

static class Usb
{
    static async Task<XElement> Request(NetworkStream stream,string command,string args,CancellationToken token) {
        var xml=Encoding.UTF8.GetBytes($"<plist version=\"1.0\"><dict><key>MessageType</key><string>{command}</string><key>ProgName</key><string>GazeRelay</string><key>kLibUSBMuxVersion</key><integer>3</integer>{args}</dict></plist>");
        byte[] packet=[..BitConverter.GetBytes(16+xml.Length),..BitConverter.GetBytes(1),..BitConverter.GetBytes(8),..BitConverter.GetBytes(1),..xml];
        await stream.WriteAsync(packet,token);
        byte[] header=new byte[16];
        await stream.ReadExactlyAsync(header,token);
        int size=BinaryPrimitives.ReadInt32LittleEndian(header)-16;
        if(size is <=0 or >1048576 || BitConverter.ToInt32(header,8)!=8)throw new IOException("Apple Mobile Device");
        var response=new byte[size];
        await stream.ReadExactlyAsync(response,token);
        return XElement.Parse(Encoding.UTF8.GetString(response)).Element("dict")??throw new InvalidDataException();
    }
    static XElement? Field(XElement? dict,string key)=>dict?.Elements("key").FirstOrDefault(x=>x.Value==key)?.ElementsAfterSelf().FirstOrDefault();
    public static async Task<int[]> Devices(CancellationToken stop,int port=27015) {
        using var mux=new TcpClient();
        await mux.ConnectAsync(IPAddress.Loopback,port,stop);
        var result=await Request(mux.GetStream(),"ListDevices","",stop);
        var devices=Field(result,"DeviceList")??throw new IOException("ListDevices");
        return devices.Elements("dict")
            .Where(x=>Field(Field(x,"Properties"),"ConnectionType")?.Value=="USB")
            .Select(x=>(int?)Field(x,"DeviceID")??-1).Where(x=>x>=0).ToArray();
    }
    public static async Task Stream(int device,Guid session,Input input,CancellationToken stop,int port=27015) {
        using var mux=new TcpClient{NoDelay=true};
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(4000);
        await mux.ConnectAsync(IPAddress.Loopback,port,limit.Token);
        var stream=mux.GetStream();
        int networkPort=BinaryPrimitives.ReverseEndianness((ushort)49432);
        var reply=await Request(stream,"Connect",$"<key>DeviceID</key><integer>{device}</integer><key>PortNumber</key><integer>{networkPort}</integer>",limit.Token);
        if((int?)Field(reply,"Number")!=0)return;
        await stream.WriteAsync(Encoding.ASCII.GetBytes(session.ToString("D")),limit.Token);
        var data=new byte[20];
        bool first=true;
        while(!stop.IsCancellationRequested){
            await stream.ReadExactlyAsync(data,first?limit.Token:stop);
            var before=input.Latest;
            input.Receive(data,"USB");
            if(input.Latest==before)continue;
            if(first||BitConverter.ToUInt32(data,4)%10==0)await stream.WriteAsync("GAZE"u8.ToArray(),stop);
            first=false;
        }
    }
}
