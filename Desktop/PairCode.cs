using System.Net;
using QRCoder;
using System.Windows.Media.Imaging;
static class PairCode {
    public static string Payload(int mode,string ip,int pin,Guid service)=>$"GR2|{mode}|{ip}|{pin}|{service:D}";
    public static bool Local(IPAddress ip) {
        var a=ip.GetAddressBytes();
        return a.Length==4 && (a[0]==10 || a[0]==192&&a[1]==168 || a[0]==172&&a[1] is >=16 and <=31 || a[0]==169&&a[1]==254);
    }
    public static BitmapImage? Render(string? data) {
        if(data==null)return null;
        using var qr=new QRCodeGenerator();
        using var code=qr.CreateQrCode(data,QRCodeGenerator.ECCLevel.M);
        using var png=new PngByteQRCode(code);
        using var stream=new System.IO.MemoryStream(png.GetGraphic(10));
        var image=new BitmapImage();
        image.BeginInit();
        image.CacheOption=BitmapCacheOption.OnLoad;
        image.StreamSource=stream;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
