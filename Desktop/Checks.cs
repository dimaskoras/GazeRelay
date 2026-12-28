using System.Net;
using System.Net.Sockets;
using System.Numerics;
static class Checks
{
    public static int Run() {
        try {
            var data=Mapping.Goals.Select(v=>new Vector2(.25f*v.Y+.05f*v.X-.14f,-.4f*v.X+.12f)).ToList();
            var model=new Mapping(data);
            if(model.Error(data,new Size(3840,2160))>.01) return 1;
            try { _=new Mapping(Enumerable.Repeat(Vector2.One,9).ToList()); return 2; }
            catch(ArgumentException) {}
            if(Mapping.Median([Vector2.One,Vector2.Zero,new Vector2(30)])!=Vector2.One) return 3;
            using var receiver=new Input(123456);
            var task=receiver.Listen(IPAddress.Loopback);
            byte[] bytes=[..BitConverter.GetBytes(123456),..BitConverter.GetBytes(7u),..BitConverter.GetBytes(.13f),
                ..BitConverter.GetBytes(-.21f),..BitConverter.GetBytes(.55f)];
            receiver.Receive(bytes[..19],"test");
            receiver.Receive(new byte[20],"test");
            if(receiver.Latest!=null) return 4;
            using var udp=new UdpClient();
            udp.Send(bytes,bytes.Length,new IPEndPoint(IPAddress.Loopback,49431));
            if(!SpinWait.SpinUntil(()=>receiver.Latest!=null,2000)) return 5;
            if(receiver.Latest is not { Seq:7,X:.13f,Y:-.21f,Distance:.55f }) return 6;
            bytes[4]=6;
            udp.Send(bytes,bytes.Length,new IPEndPoint(IPAddress.Loopback,49431));
            Thread.Sleep(80);
            if(receiver.Latest.Seq!=7) return 7;
            receiver.Dispose();
            if(!task.Wait(2000)) return 8;
            return 0;
        } catch {return 9;}
    }
}
