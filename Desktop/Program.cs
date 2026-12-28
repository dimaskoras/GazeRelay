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
        var app=new System.Windows.Application();
        System.Windows.Forms.Integration.WindowsFormsHost.EnableWindowsFormsInterop();
        app.Run(new PanelWindow(args.Contains("--wifi-only")));
        return 0;
    }
}

sealed class Targets : Form
{
    public int Index;
    public bool Lost;
    public readonly Plan Schedule;
    public float Progress;
    public Targets(Rectangle bounds,Plan plan) {
        Schedule=plan;
        FormBorderStyle=FormBorderStyle.None;
        StartPosition=FormStartPosition.Manual;
        Bounds=bounds; TopMost=true; DoubleBuffered=true;
        BackColor=Color.FromArgb(15,25,36);
        KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Escape) Close();};
    }
    protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        var q=Schedule.Goals[Index];
        float x=q.X*ClientSize.Width,y=q.Y*ClientSize.Height;
        float d=DeviceDpi/96f,r=21*d;
        using var track=new Pen(Color.FromArgb(71,93,111),3*d);
        using var pen=new Pen(Color.Aquamarine,3*d);
        pen.StartCap=pen.EndCap=LineCap.Round;
        g.DrawEllipse(track,x-r,y-r,2*r,2*r);
        if(!Lost && Progress>0)g.DrawArc(pen,x-r,y-r,2*r,2*r,-90,360*Progress);
        g.FillEllipse(Brushes.White,x-4*d,y-4*d,8*d,8*d);
        var phase=Index<Schedule.Train?"Смотрите на точку":"Проверка";
        var message=Lost?"Нет сигнала. Посмотрите на точку":$"{phase}    {Index+1} / {Schedule.Goals.Length}";
        using var font=new Font("Segoe UI",12);
        TextRenderer.DrawText(g,message+"      Esc · отмена",font,new Rectangle(0,y>ClientSize.Height*.65f?6:ClientSize.Height-(int)(44*d),ClientSize.Width,(int)(38*d)),Color.White,TextFormatFlags.HorizontalCenter);
    }
}

partial class PanelWindow : System.Windows.Window
{
    readonly bool wifiOnly;
    readonly Droplet pointer=new();
    readonly Profiles profiles=new(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GazeRelay","profiles.json"));
    readonly List<Vector2> history=[];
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
        calibrate.Click+=(_,_)=>StartCalibration(Plan.Basic);
        refine.Click+=(_,_)=>StartCalibration(Plan.Full);
        profile.SelectionChanged+=(_,_)=>ResetMap();
        flow.Click+=(_,_)=>pointer.Flow=flow.IsChecked==true;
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
        if(!value) {pointer.Pause();history.Clear();}
    }
    string Key(int index) {
        var screen=screens[display.SelectedIndex];
        return $"{screen.DeviceName}_{screen.Bounds.Width}x{screen.Bounds.Height}_{index}";
    }
    void ResetMap() {
        var basic=profiles.Get(Key(0));
        glasses.IsEnabled=bare.IsEnabled=basic!=null;
        if(basic==null && profile.SelectedIndex!=0){profile.SelectedIndex=0;return;}
        var saved=profiles.Get(Key(profile.SelectedIndex));
        map=saved?.Model;
        ShowDot(false);history.Clear();
        accuracy.Text=saved==null
            ?basic==null?"Сначала пройдите основную калибровку. 13 точек по 3,5 с. Затем откроются профили для очков."
                :"Для этого профиля пройдите 13 точек по 3,5 с. Настройки остальных профилей сохранятся."
            :$"Ошибка при проверке — {saved.Error:F0} пикс. Докалибровка займёт 2 мин 35 с.";
        calibrate.Content=saved==null?"Начать калибровку  ·  46 с":"Повторить калибровку  ·  46 с";
        calibrate.IsEnabled=toggle.IsEnabled=refine.IsEnabled=false;
    }
    void StartCalibration(Plan plan) {
        if(targets!=null || (plan==Plan.Full && map==null))return;
        bool resume=enabled;
        ShowDot(false);history.Clear();points.Clear();samples.Clear();
        var overlay=new Targets(BoundsForGaze,plan);
        targets=overlay;
        IsEnabled=false;
        overlay.FormClosed+=(_,_)=>{
            targets=null;
            IsEnabled=true;
            ShowDot(resume && map!=null);
        };
        overlay.Show();
        overlay.Bounds=BoundsForGaze;
        overlay.Activate();
        started=Environment.TickCount64;
    }
    void Collect(long now,Vector2 raw,Size size) {
        var overlay=targets!;
        var plan=overlay.Schedule;
        overlay.Lost=false;
        long elapsed=now-started;
        overlay.Progress=Math.Min(1f,elapsed/(float)plan.Duration);
        overlay.Invalidate();
        if(elapsed<800)return;
        samples.Add(raw);
        if(elapsed<plan.Duration || samples.Count<18)return;
        points.Add(Mapping.Median(samples));samples.Clear();started=now;
        if(points.Count<plan.Goals.Length) {
            overlay.Index=points.Count;overlay.Progress=0;overlay.Invalidate();return;
        }
        overlay.Close();
        try {
            var (best,error)=Mapping.Choose(points,size,plan,map);
            bool kept=ReferenceEquals(best,map);
            bool full=plan==Plan.Full;
            string key=Key(profile.SelectedIndex);
            var saved=new Profile(best,error,kept?profiles.Get(key)?.Full==true:full);
            bool written=profiles.Save(key,saved);
            ResetMap();
            accuracy.Text=(kept?"Прежняя настройка точнее или равноценна. ":full?"Докалибровка завершена. ":"Калибровка завершена. ")+
                $"Ошибка на {plan.Goals.Length-plan.Train} целях — {error:F0} пикс."+(written?"":" Только до закрытия.");
            ShowDot(true);
        } catch(ArgumentException e) {
            accuracy.Text=e.Message+(map!=null?" Прежняя настройка сохранена.":"");
        }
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
        refine.IsEnabled=toggle.IsEnabled && live;
        if(!live) {
            pointer.Pause(); history.Clear();
            if(targets!=null) {
                started=now;samples.Clear();targets.Progress=0;
                if(!targets.Lost) {targets.Lost=true;targets.Invalidate();}
            }
            return;
        }
        if(s==previous) return;
        previous=s;
        var raw=new Vector2(s!.X,s.Y);
        var bounds=BoundsForGaze;
        if(targets!=null){Collect(now,raw,bounds.Size);return;}
        if(map==null || !enabled)return;
        history.Add(raw);
        if(history.Count>3)history.RemoveAt(0);
        var q=map.Project(history.Count<3?raw:Mapping.Median(history));
        if(!(q.X>=-.15f && q.X<=1.15f && q.Y>=-.15f && q.Y<=1.15f)){pointer.Pause();history.Clear();return;}
        var v=Vector2.Clamp(q,Vector2.Zero,Vector2.One);
        pointer.Aim(new Vector2(bounds.Left,bounds.Top)+v*new Vector2(bounds.Width-1,bounds.Height-1));
    }
    protected override void OnClosed(EventArgs e) {
        timer.Stop(); input?.Dispose(); targets?.Close(); pointer.Pause(); pointer.Close(); base.OnClosed(e);
    }
}
