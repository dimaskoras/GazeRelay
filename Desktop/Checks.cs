using System.Net;
using System.Net.Sockets;
using System.Numerics;
static class Checks
{
    public static int Run() {
        try {
            var data=Plan.Basic.Goals.Select(v=>new Vector2(.25f*v.Y+.05f*v.X-.14f,-.4f*v.X+.12f)).ToList();
            var model=Mapping.Fit(data,Plan.Basic);
            if(model.Error(data,new Size(3840,2160),Plan.Basic)>.01) return 1;
            try { _=Mapping.Fit(Enumerable.Repeat(Vector2.One,9).ToList(),Plan.Basic); return 2; }
            catch(ArgumentException) {}
            if(Mapping.Median([Vector2.One,Vector2.Zero,new Vector2(30)])!=Vector2.One) return 3;
            if(!CalibrationChecks(model))return 14;
            using var receiver=new Input(123456);
            var task=receiver.Listen(IPAddress.Loopback);
            byte[] bytes=[..BitConverter.GetBytes(123456),..BitConverter.GetBytes(7u),..BitConverter.GetBytes(.13f),
                ..BitConverter.GetBytes(-.21f),..BitConverter.GetBytes(.55f)];
            receiver.Receive(bytes[..19],"test");
            receiver.Receive(new byte[20],"test");
            if(receiver.Latest!=null) return 4;
            using var udp=new UdpClient();
            udp.Client.ReceiveTimeout=2000;
            var peer=new IPEndPoint(IPAddress.Loopback,49431);
            byte[] ping=[..bytes[..4],.."PING"u8.ToArray()];
            udp.Send(ping,ping.Length,peer);
            if(!udp.Receive(ref peer).AsSpan(4).SequenceEqual("PONG"u8))return 10;
            udp.Send(bytes,bytes.Length,new IPEndPoint(IPAddress.Loopback,49431));
            if(!SpinWait.SpinUntil(()=>receiver.Latest!=null,2000)) return 5;
            if(receiver.Latest is not { Seq:7,X:.13f,Y:-.21f,Distance:.55f }) return 6;
            if(!udp.Receive(ref peer).AsSpan(4).SequenceEqual("GAZE"u8))return 11;
            bytes[4]=6;
            udp.Send(bytes,bytes.Length,new IPEndPoint(IPAddress.Loopback,49431));
            Thread.Sleep(80);
            if(receiver.Latest.Seq!=7) return 7;
            receiver.Dispose();
            if(!task.Wait(2000)) return 8;
            for(int mode=0;mode<3;mode++){
                var code=PairCode.Payload(mode,mode==0?"192.168.1.74":"",123456,receiver.Service);
                if(PairCode.Render(code)?.PixelWidth is not >200)return 12;
            }
            if(!MockUsb().GetAwaiter().GetResult())return 13;
            return 0;
        } catch {return 9;}
    }

    static bool CalibrationChecks(Mapping original){
        if(Plan.Basic.Goals.Length!=13 || Plan.Basic.Duration!=3500 ||
           Plan.Full.Goals.Length!=31 || Plan.Full.Duration!=5000 || Plan.Full.Goals.Distinct().Count()!=31)return false;
        var screen=new Size(1920,1080);
        var distorted=Plan.Full.Goals.Select(p=>new Vector2(p.X+.19f*(p.Y-.5f)*(p.Y-.5f),p.Y)).ToList();
        var linear=Mapping.Fit(distorted,Plan.Full);
        var improved=Mapping.Choose(distorted,screen,Plan.Full,linear);
        if(improved.Error>=linear.Error(distorted,screen,Plan.Full)*.25)return false;
        var biased=Plan.Full.Goals.Select((v,i)=>new Vector2(.25f*v.Y+.05f*v.X-.14f+(i<25?.01f:0),-.4f*v.X+.12f)).ToList();
        var retained=Mapping.Choose(biased,screen,Plan.Full,original);
        if(!ReferenceEquals(retained.Model,original))return false;
        var path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),Guid.NewGuid()+".json");
        try{
            var profiles=new Profiles(path);
            if(!profiles.Save("screen1_0",new(original,12,false)) ||
               !profiles.Save("screen1_1",new(improved.Model,improved.Error,true)) ||
               !profiles.Save("screen1_2",new(linear,23,false)))return false;
            var reload=new Profiles(path);
            return reload.Get("screen1_0")?.Error==12 && reload.Get("screen1_2")?.Error==23 &&
                reload.Get("screen2_0")==null && reload.Get("screen1_1") is {Full:true} result &&
                Math.Abs(result.Model.Error(distorted,screen,Plan.Full)-improved.Error)<.001;
        }finally{System.IO.File.Delete(path);}
    }
    static async Task<bool> MockUsb(){
        using var timer=new CancellationTokenSource(5000);
        var token=timer.Token;
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        var port=((IPEndPoint)listener.LocalEndpoint).Port;
        using var receiver=new Input(123456);
        var server=Task.Run(async()=>{
            foreach(bool stream in new[]{false,true}){
                using var client=await listener.AcceptTcpClientAsync(token);
                var io=client.GetStream();
                byte[] header=new byte[16];
                await io.ReadExactlyAsync(header,token);
                var request=new byte[BitConverter.ToInt32(header,0)-16];
                await io.ReadExactlyAsync(request,token);
                var text=System.Text.Encoding.UTF8.GetString(request);
                if(!text.Contains(stream?"Connect":"ListDevices") || (stream&&!text.Contains($"<integer>{System.Buffers.Binary.BinaryPrimitives.ReverseEndianness((ushort)49432)}</integer>")))return false;
                var inner=stream?"<key>Number</key><integer>0</integer>":"<key>DeviceList</key><array><dict><key>DeviceID</key><integer>42</integer><key>Properties</key><dict><key>ConnectionType</key><string>USB</string></dict></dict></array>";
                var xml=System.Text.Encoding.UTF8.GetBytes("<plist><dict>"+inner+"</dict></plist>");
                BitConverter.GetBytes(16+xml.Length).CopyTo(header,0);
                await io.WriteAsync(header,token);
                await io.WriteAsync(xml,token);
                if(stream){
                    var id=new byte[36];
                    await io.ReadExactlyAsync(id,token);
                    if(System.Text.Encoding.ASCII.GetString(id)!=receiver.Service.ToString())return false;
                    byte[] packet=[..BitConverter.GetBytes(123456),..BitConverter.GetBytes(8u),..BitConverter.GetBytes(.25f),..BitConverter.GetBytes(.01f),..BitConverter.GetBytes(.55f)];
                    await io.WriteAsync(packet.AsMemory(0,7),token);
                    await io.WriteAsync(packet.AsMemory(7),token);
                    var ack=new byte[4];
                    await io.ReadExactlyAsync(ack,token);
                    return ack.SequenceEqual("GAZE"u8.ToArray());
                }
            }
            return false;
        });
        if(!(await Usb.Devices(token,port)).SequenceEqual(new[]{42}))return false;
        try {await Usb.Stream(42,receiver.Service,receiver,token,port);}
        catch(System.IO.EndOfStreamException){}
        return await server && receiver.Latest?.Seq==8;
    }
}
