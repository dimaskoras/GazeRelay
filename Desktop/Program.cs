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
        Application.Run(new PanelWindow());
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

sealed class PanelWindow : Form
{
    readonly ComboBox transport=new(), address=new(), display=new();
    readonly Label hint=new(), status=new(), accuracy=new();
    readonly Button calibrate=new(), toggle=new(), retry=new();
    readonly Pointer pointer=new();
    readonly System.Windows.Forms.Timer timer=new(){Interval=16};
    readonly int pin=RandomNumberGenerator.GetInt32(100000,1000000);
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
    static Color Ink=Color.FromArgb(19,38,54), Muted=Color.FromArgb(65,87,103), Accent=Color.FromArgb(0,104,92);
    public PanelWindow() {
        Text="GazeRelay";
        Font=new Font("Segoe UI",10);
        AutoScaleMode=AutoScaleMode.Dpi;
        AutoScaleDimensions=new SizeF(96,96);
        ClientSize=new Size(536,572);
        FormBorderStyle=FormBorderStyle.FixedSingle; MaximizeBox=false;
        StartPosition=FormStartPosition.CenterScreen;
        BackColor=Color.FromArgb(246,249,250);
        void Add(Control c,string text,int x,int y,int w,int h) {
            c.SetBounds(x,y,w,h); c.Text=text; c.ForeColor=Ink;
            if(c is ComboBox combo) {combo.DropDownStyle=ComboBoxStyle.DropDownList;combo.AccessibleName=text;}
            if(c is Button b) {b.FlatStyle=FlatStyle.Flat;b.FlatAppearance.BorderColor=Color.FromArgb(182,200,205);b.BackColor=Color.White;b.Cursor=Cursors.Hand;}
            Controls.Add(c);
        }
        void Caption(string text,int y)=>Add(new Label(),text,28,y,474,24);
        Add(new Label{Font=new Font("Segoe UI",21,FontStyle.Bold)},"GazeRelay",26,18,269,48);
        Add(new Label{TextAlign=ContentAlignment.MiddleRight},"Код iPhone",306,18,199,22);
        Add(new Label{TextAlign=ContentAlignment.MiddleRight,Font=new Font("Consolas",19,FontStyle.Bold)},pin.ToString(),305,39,200,34);
        Caption("Подключение",88);
        Add(transport,"Способ",28,114,144,32);
        transport.Items.AddRange(["Wi-Fi","USB","Bluetooth LE"]);
        Add(address,"IPv4 компьютера",182,114,326,32);
        Add(hint,"",28,153,480,56); hint.ForeColor=Muted;
        Caption("Монитор для показа взгляда",215);
        Add(display,"Монитор",28,242,480,32);
        foreach(var s in screens) display.Items.Add($"Экран {display.Items.Count+1}    ·    {s.Bounds.Width} × {s.Bounds.Height}"+(s.Primary?"    ·    Основной":""));
        display.SelectedIndex=Array.FindIndex(screens,s=>s.Primary);
        if(display.SelectedIndex<0) display.SelectedIndex=0;
        Add(status,"",28,301,478,52); status.Font=new Font("Segoe UI",12,FontStyle.Bold);status.ForeColor=Accent;
        Add(accuracy,"",28,354,478,62); accuracy.ForeColor=Muted;
        Add(calibrate,"Начать калибровку",28,422,275,48);
        calibrate.BackColor=Accent; calibrate.ForeColor=Color.White;
        Add(toggle,"Скрыть точку",315,422,193,48);
        Add(retry,"Обновить подключение",28,494,212,42);
        Add(new Label(),"Кружок пропускает клики.\nМышь работает как обычно.",257,493,260,54);
        transport.SelectedIndexChanged+=(_,_)=>RefreshAddresses();
        address.SelectedIndexChanged+=(_,_)=>Reconnect();
        retry.Click+=(_,_)=>RefreshAddresses();
        display.SelectedIndexChanged+=(_,_)=>ResetMap();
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
            0=>"Введите этот IPv4 и код на iPhone. Оба устройства должны быть в одной локальной сети.",
            1=>"Включите «Режим модема» и подключите iPhone кабелем. Выберите IPv4 адаптера Apple.",
            _=>"На iPhone выберите Bluetooth и введите код. Оставьте приложение открытым."};
        address.Enabled=mode!=2;
        if(mode!=2) {
            foreach(var n in NetworkInterface.GetAllNetworkInterfaces()
                .Where(n=>n.OperationalStatus==OperationalStatus.Up && n.NetworkInterfaceType!=NetworkInterfaceType.Loopback)
                .OrderByDescending(n=>mode==0?n.NetworkInterfaceType==NetworkInterfaceType.Wireless80211:n.Description.Contains("Apple"))
                .ThenBy(n=>System.Text.RegularExpressions.Regex.IsMatch(n.Description,"virtual|hyper-v|tunnel|vpn|tap-|wintun",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                .ThenByDescending(n=>n.GetIPProperties().GatewayAddresses.Count))
            foreach(var item in n.GetIPProperties().UnicastAddresses.Where(x=>x.Address.AddressFamily==AddressFamily.InterNetwork)) {
                ips.Add(item.Address); address.Items.Add(item.Address+"   ·   "+n.Name);
            }
        }
        if(ips.Count==0) address.Items.Add(mode==2?"Прямое соединение BLE":"Нет сетевого адреса");
        address.SelectedIndex=0;
    }
    void Reconnect() {
        if(address.SelectedIndex<0) return;
        input?.Dispose(); input=new Input(pin);
        ResetMap(); previous=null;
        var receiver=input;
        if(transport.SelectedIndex==2) _=Task.Run(receiver.Bluetooth);
        else if(address.SelectedIndex>=0 && ips.Count>0) {
            var ip=ips[address.SelectedIndex];
            _=receiver.Listen(ip);
        } else input.Status="Выберите доступный адаптер";
    }
    void ShowDot(bool value) {
        enabled=value; toggle.Text=value?"Скрыть точку":"Показать точку";
        if(!value) pointer.Hide();
    }
    void ResetMap() {
        map=null; ShowDot(false); filtered=null;
        accuracy.Text="Закрепите iPhone у экрана. Следите за 9 точками, затем за 4 проверочными. Держите голову спокойно.";
        calibrate.Enabled=toggle.Enabled=false;
    }
    void StartCalibration() {
        ShowDot(false); filtered=null; points.Clear(); samples.Clear();
        targets=new Targets(BoundsForGaze);
        targets.FormClosed+=(_,_)=>targets=null;
        started=Environment.TickCount64;
        targets.Show(this);
        targets.Bounds=BoundsForGaze;
    }
    void TickFrame() {
        var now=Environment.TickCount64;
        var s=input?.Latest;
        bool live=s!=null && now-s.Time<350;
        string label=live?$"Сигнал получен   ·   {s!.Distance*100:F0} см":input?.Status??"";
        if(status.Text!=label) status.Text=label;
        calibrate.Enabled=live && targets==null;
        toggle.Enabled=map!=null && targets==null;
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
    protected override void OnFormClosed(FormClosedEventArgs e) {
        timer.Stop(); input?.Dispose(); pointer.Dispose(); base.OnFormClosed(e);
    }
}
