using System.Drawing.Drawing2D;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Cryptography;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if(args.Contains("--test")) return Checks.Run();
        new System.Windows.Application().Run(new PanelWindow(args.Contains("--wifi-only")));
        return 0;
    }
}

sealed class Pointer : Form
{
    public Pointer() {
        FormBorderStyle=FormBorderStyle.None;
        ShowInTaskbar=false; TopMost=true;
        StartPosition=FormStartPosition.Manual;
        BackColor=TransparencyKey=Color.Magenta;
        Size=new Size(40,40);
    }
    protected override bool ShowWithoutActivation=>true;
    protected override CreateParams CreateParams {
        get {var p=base.CreateParams; p.ExStyle|=0x08080020; return p;}
    }
    protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;
        using var outline=new Pen(Color.FromArgb(18,37,57),7);
        using var ring=new Pen(Color.Aquamarine,4);
        g.DrawEllipse(outline,6,6,27,27);
        g.DrawEllipse(ring,6,6,27,27);
        g.FillEllipse(Brushes.Aquamarine,18,18,4,4);
    }
}

sealed class Targets : Form
{
    public int Index;
    public bool Lost;
    public Targets(Rectangle bounds) {
        FormBorderStyle=FormBorderStyle.None;
        StartPosition=FormStartPosition.Manual;
        Bounds=bounds; TopMost=true; DoubleBuffered=true;
        BackColor=Color.FromArgb(15,25,36);
        KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Escape) Close();};
    }
    protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        var q=Mapping.Goals[Index];
        float x=q.X*ClientSize.Width,y=q.Y*ClientSize.Height;
        using var pen=new Pen(Color.Aquamarine,3);
        g.DrawEllipse(pen,x-19,y-19,38,38);
        g.FillEllipse(Brushes.White,x-5,y-5,10,10);
        var message=Lost?"Нет сигнала. Посмотрите на точку":Index<9?$"Смотрите на точку    {Index+1} / 9":$"Проверка    {Index-8} / 4";
        using var font=new Font("Segoe UI",12);
        TextRenderer.DrawText(g,message+"      Esc · отмена",font,new Rectangle(0,ClientSize.Height-44,ClientSize.Width,38),Color.White,TextFormatFlags.HorizontalCenter);
    }
}

partial class PanelWindow : System.Windows.Window
{
    readonly bool wifiOnly;
    readonly Pointer pointer=new();
    readonly System.Windows.Forms.Timer timer=new(){Interval=16};
    int pin;
    readonly List<IPAddress> ips=[];
    readonly List<Vector2> points=[], samples=[];
    readonly Screen[] screens=Screen.AllScreens;
    Input? input;
    Targets? targets;
    Mapping? map;
    bool enabled;
    long started;
    Sample? previous;
    Vector2? filtered;
    Rectangle BoundsForGaze=>screens[display.SelectedIndex].Bounds;
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd,int attr,ref int value,int length);
    public PanelWindow(bool wifiOnly) {
        this.wifiOnly=wifiOnly;
        InitializeComponent();
        SourceInitialized+=(_,_)=>{
            int dark=1;
            DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(this).Handle,20,ref dark,4);
        };
        foreach(var s in screens) display.Items.Add($"Экран {display.Items.Count+1}   ·   {s.Bounds.Width} × {s.Bounds.Height}"+(s.Primary?"   ·   Основной":""));
        display.SelectedIndex=Math.Max(0,Array.FindIndex(screens,s=>s.Primary));
        power.Click+=async(_,_)=>{if(input!=null) await input.EnableRadio();};
        transport.SelectionChanged+=(_,_)=>RefreshAddresses();
        address.SelectionChanged+=(_,_)=>Reconnect();
        retry.Click+=(_,_)=>RefreshAddresses();
        display.SelectionChanged+=(_,_)=>ResetMap();
        toggle.Click+=(_,_)=>ShowDot(!enabled);
        calibrate.Click+=(_,_)=>StartCalibration();
        timer.Tick+=(_,_)=>TickFrame();
        transport.SelectedIndex=0;

        timer.Start();
    }
    void RefreshAddresses() {
        ips.Clear(); address.Items.Clear();
        int mode=transport.SelectedIndex;
        hint.Text=mode switch {
            0=>"Сканируйте код в приложении GazeRelay. Подключитесь к той же сети, что и ПК.",
            1=>"Подключите iPhone кабелем, подтвердите доверие ПК и сканируйте код.",
            _=>"Включите Bluetooth и сканируйте код в GazeRelay на iPhone."};
        address.IsEnabled=mode==0;
        if(mode==0) {
            foreach(var n in NetworkInterface.GetAllNetworkInterfaces()
                .Where(n=>n.OperationalStatus==OperationalStatus.Up && n.NetworkInterfaceType!=NetworkInterfaceType.Loopback)
                .OrderByDescending(n=>mode==0?n.NetworkInterfaceType==NetworkInterfaceType.Wireless80211:n.Description.Contains("Apple"))
                .ThenBy(n=>System.Text.RegularExpressions.Regex.IsMatch(n.Description,"virtual|hyper-v|tunnel|vpn|tap-|wintun",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                .ThenByDescending(n=>n.GetIPProperties().GatewayAddresses.Count))
            foreach(var item in n.GetIPProperties().UnicastAddresses.Where(x=>x.Address.AddressFamily==AddressFamily.InterNetwork && PairCode.Local(x.Address) && (mode!=1 || n.Description.Contains("Apple",StringComparison.OrdinalIgnoreCase)))) {
                ips.Add(item.Address); address.Items.Add(item.Address+"   ·   "+n.Name);
            }
        }
        if(ips.Count==0) address.Items.Add(mode==2?"Прямое соединение BLE":mode==1?"USB · Apple Mobile Device":"Нет локального адреса");
        address.IsEnabled=ips.Count>1;
        address.SelectedIndex=0;
    }
    void Reconnect() {
        if(address.SelectedIndex<0) return;
        input?.Dispose();
        pin=RandomNumberGenerator.GetInt32(100000,1000000);
        input=new Input(pin);
        int mode=transport.SelectedIndex;
        qr.Source=PairCode.Render(mode!=0?PairCode.Payload(mode,"",pin,input.Service):ips.Count>0?PairCode.Payload(mode,ips[address.SelectedIndex].ToString(),pin,input.Service):null);
        ResetMap(); previous=null;
        var receiver=input;
        if(mode==2) _=Task.Run(()=>receiver.Bluetooth());
        else if(mode==1) _=Task.Run(receiver.Cable);
        else if(address.SelectedIndex>=0 && ips.Count>0) {
            var ip=ips[address.SelectedIndex];
            _=Task.Run(()=>receiver.Listen(ip));
            if(!wifiOnly)_=Task.Run(()=>receiver.Bluetooth(true));
        } else input.Status="Выберите доступный адаптер";
    }
    void ShowDot(bool value) {
        enabled=value; toggle.Content=value?"Скрыть точку":"Показать точку";
        if(!value) pointer.Hide();
    }
    void ResetMap() {
        map=null; ShowDot(false); filtered=null;
        accuracy.Text="После подключения закрепите iPhone под экраном. Калибровка займёт около 20 секунд.";
        calibrate.IsEnabled=toggle.IsEnabled=false;
    }
    void StartCalibration() {
        ShowDot(false); filtered=null; points.Clear(); samples.Clear();
        targets=new Targets(BoundsForGaze);
        targets.FormClosed+=(_,_)=>targets=null;
        started=Environment.TickCount64;
        targets.Show();
        targets.Bounds=BoundsForGaze;
    }
    void TickFrame() {
        bool offer=transport.SelectedIndex==2 && input?.RadioOff==true;
        power.Visibility=offer?System.Windows.Visibility.Visible:System.Windows.Visibility.Collapsed;
        address.Visibility=offer?System.Windows.Visibility.Collapsed:System.Windows.Visibility.Visible;
        var now=Environment.TickCount64;
        var s=input?.Latest;
        bool live=s!=null && now-s.Time<350;
        string label=live?$"{input!.Transport}   ·   Сигнал получен   ·   {s!.Distance*100:F0} см":
            input!=null && now-Interlocked.Read(ref input.LastPing)<2500?"iPhone на связи · жду взгляд":input?.Status??"";

        if(!live && transport.SelectedIndex==0 && input?.RadioOff==true && label=="Ожидание iPhone")label="Ожидание iPhone · Bluetooth выключен";
        if(status.Text!=label)status.Text=label;
        string heading=live?"iPhone подключён":"Подключите iPhone";
        if(title.Text!=heading) title.Text=heading;
        status.Foreground=live?System.Windows.Media.Brushes.Aquamarine:System.Windows.Media.Brushes.LightSkyBlue;
        calibrate.IsEnabled=live && targets==null;
        toggle.IsEnabled=map!=null && targets==null;
        if(!live) {
            pointer.Hide(); filtered=null;
            if(targets!=null) {
                started=now;samples.Clear();
                if(!targets.Lost) {targets.Lost=true;targets.Invalidate();}
            }
            return;
        }
        if(s==previous) return;
        previous=s;
        var raw=new Vector2(s!.X,s.Y);
        var bounds=BoundsForGaze;
        if(targets!=null) {
            if(targets.Lost) {targets.Lost=false;targets.Invalidate();}
            if(now-started<650) return;
            samples.Add(raw);
            if(now-started<1500 || samples.Count<12) return;
            points.Add(Mapping.Median(samples));samples.Clear();started=now;
            if(points.Count<Mapping.Goals.Length) {
                targets.Index=points.Count;targets.Invalidate();return;
            }
            targets.Close();
            try {
                var fit=new Mapping(points);
                double error=fit.Error(points,bounds.Size);
                if(error>Math.Min(bounds.Width,bounds.Height)*.25)
                    throw new ArgumentException($"Ошибка {error:F0} пикс. Проверьте положение iPhone и повторите.");
                map=fit;
                accuracy.Text=$"Средняя ошибка на 4 целях — {error:F0} пикс. После перемещения камеры повторите калибровку.";
                ShowDot(true);
            } catch(ArgumentException e) { ResetMap();accuracy.Text=e.Message; }
            return;
        }
        if(map==null || !enabled) return;
        var q=map.Project(raw);
        if(q.X<-.15 || q.X>1.15 || q.Y<-.15 || q.Y>1.15) {pointer.Hide();filtered=null;return;}
        filtered=filtered is Vector2 old?Vector2.Lerp(old,q,Vector2.Distance(old,q)>.09?.52f:.17f):q;
        var v=Vector2.Clamp(filtered.Value,Vector2.Zero,Vector2.One);
        pointer.Location=new Point(bounds.Left+(int)(v.X*(bounds.Width-1))-pointer.Width/2,
            bounds.Top+(int)(v.Y*(bounds.Height-1))-pointer.Height/2);
        if(!pointer.Visible) pointer.Show();
    }
    protected override void OnClosed(EventArgs e) {
        timer.Stop(); input?.Dispose(); targets?.Close(); pointer.Dispose(); base.OnClosed(e);
    }
}
