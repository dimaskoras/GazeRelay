using System.Net;
using System.Net.Sockets;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;
using Windows.Devices.Radios;

record Sample(uint Seq, float X, float Y, float Distance, long Time);
sealed class Input(int pin) : IDisposable
{
    readonly CancellationTokenSource stop = new();
    readonly object gate = new();
    public volatile Sample? Latest;
    public volatile string Status = "Ожидание iPhone";
    volatile string? source;
    public string Transport=>source is "BLE"?"Bluetooth":source is "USB"?"USB":"Wi-Fi";
    public readonly Guid Service=Guid.NewGuid();
    public async Task Cable(){
        while(!stop.IsCancellationRequested){
            try{
                using var wait=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                wait.CancelAfter(3000);
                var devices=await Usb.Devices(wait.Token);
                Status=devices.Length==0?"Подключите iPhone по USB":"Кабель подключён · жду GazeRelay";
                foreach(int id in devices)await Usb.Stream(id,Service,this,stop.Token);
            }catch(SocketException){Status="Проверьте службу Apple Mobile Device";}
             catch(Exception){Status="Жду подключения USB";}
            try{await Task.Delay(1300,stop.Token);}catch(OperationCanceledException){return;}
        }
    }
    public void Receive(byte[] data, string id)
    {
        if (data.Length != 20 || stop.IsCancellationRequested) return;
        lock (gate)
        {
            var now = Environment.TickCount64;
            bool active = Latest != null && now - Latest.Time < 1200;
            if (BitConverter.ToInt32(data) != pin)
            {
                if (!active) Status = "Проверьте код на iPhone";
                return;
            }
            var s = new Sample(BitConverter.ToUInt32(data,4), BitConverter.ToSingle(data,8),
                BitConverter.ToSingle(data,12), BitConverter.ToSingle(data,16), now);
            if (!(Math.Abs(s.X)<3 && Math.Abs(s.Y)<3 && s.Distance is > .08f and < 2)) return;
            if (active && (source != id || unchecked((int)(s.Seq-Latest!.Seq)) <= 0)) return;
            source = id;
            Latest = s;
            Status = "Нет данных. Проверьте камеру и связь";
        }
    }
    public long LastPing;
    public async Task Listen(IPAddress ip)
    {
        try {
            using var udp = new UdpClient(new IPEndPoint(ip,49431));
            using var cancel = stop.Token.Register(udp.Dispose);
            while (!stop.IsCancellationRequested) {
                UdpReceiveResult msg;
                try{ msg=await udp.ReceiveAsync(stop.Token); }
                catch(SocketException e) when(e.SocketErrorCode==SocketError.ConnectionReset){continue;}
                var bytes=msg.Buffer;
                if(bytes.Length<8 || BitConverter.ToInt32(bytes)!=pin)continue;
                if(bytes.Length==8 && bytes.AsSpan(4).SequenceEqual("PING"u8)){
                    Interlocked.Exchange(ref LastPing,Environment.TickCount64);
                    byte[] pong=[..bytes[..4],.."PONG"u8.ToArray()];
                    await udp.SendAsync(pong,msg.RemoteEndPoint,stop.Token);
                    continue;
                }
                var last=Latest;
                Receive(bytes,msg.RemoteEndPoint.ToString());
                if(last!=Latest && (last==null || Latest!.Seq%10==0)){
                    byte[] ack=[..bytes[..4],.."GAZE"u8.ToArray()];
                    await udp.SendAsync(ack,msg.RemoteEndPoint,stop.Token);
                }
            }
        } catch(Exception) when(stop.IsCancellationRequested) {} catch(Exception e) { Status = e.Message; }
    }

    static readonly Guid Value = new("ED89F223-593C-46DB-A28B-578D8AB7FA60");
    public volatile bool RadioOff;
    public async Task EnableRadio(){
        try {
            var access=await Radio.RequestAccessAsync();
            var adapter=await BluetoothAdapter.GetDefaultAsync();
            var radio=adapter==null?null:await adapter.GetRadioAsync();
            if(access!=RadioAccessStatus.Allowed || radio==null || await radio.SetStateAsync(RadioState.On)!=RadioAccessStatus.Allowed)
                Status="Включите Bluetooth в настройках Windows";
        } catch { Status="Включите Bluetooth в настройках Windows"; }
    }
    public async Task Bluetooth(bool standby=false)
    {
        while(!stop.IsCancellationRequested) {
          try {
                var adapter=await BluetoothAdapter.GetDefaultAsync();
                if(adapter==null || !adapter.IsCentralRoleSupported) {
                    if(!standby)Status="Нет адаптера с поддержкой Bluetooth LE";
                    return;
                }
                var radio=await adapter.GetRadioAsync();
                RadioOff=radio?.State==RadioState.Off;
                if(RadioOff) {
                    if(!standby)Status="Bluetooth выключен на ПК";
                    await Task.Delay(1200,stop.Token);
                    continue;
                }
                if(!standby)Status = "Поиск iPhone по Bluetooth…";
                var found = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);
                var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
                watcher.Received += (_,e) => {
                    if (e.Advertisement.ServiceUuids.Contains(Service)) found.TrySetResult(e.BluetoothAddress);
                };
                watcher.Stopped += (_,e) => found.TrySetException(new Exception("Проверьте Bluetooth на ПК"));
                ulong address;
                watcher.Start();
                try { address = await found.Task.WaitAsync(stop.Token); }
                finally { watcher.Stop(); }
                Status = "Подключение к iPhone…";
                using var device = await BluetoothLEDevice.FromBluetoothAddressAsync(address);
                if (device == null) { await Task.Delay(1000,stop.Token); continue; }
                var services = await device.GetGattServicesForUuidAsync(Service,BluetoothCacheMode.Uncached);
                using var service = services.Services?.FirstOrDefault();
                if (service == null) continue;
                var chars = await service.GetCharacteristicsForUuidAsync(Value,BluetoothCacheMode.Uncached);
                var channel = chars.Characteristics?.FirstOrDefault();
                if (channel == null) continue;
                int writing=0;
                async void Read(GattCharacteristic sender,GattValueChangedEventArgs args) {
                    using var reader = DataReader.FromBuffer(args.CharacteristicValue);
                    if (reader.UnconsumedBufferLength != 20) return;
                    var bytes = new byte[20];
                    reader.ReadBytes(bytes);
                    var before=Latest;
                    Receive(bytes,"BLE");
                    if(Latest!=before && (before==null || BitConverter.ToUInt32(bytes,4)%20==0) && Interlocked.Exchange(ref writing,1)==0){
                        try {
                            using var writer=new DataWriter();
                            writer.WriteBytes("GAZE"u8.ToArray());
                            await sender.WriteValueAsync(writer.DetachBuffer(),GattWriteOption.WriteWithResponse);
                        }catch(Exception){}finally{Interlocked.Exchange(ref writing,0);}
                    }
                }
                channel.ValueChanged += Read;
                try {
                    var result = await channel.WriteClientCharacteristicConfigurationDescriptorAsync(
                        GattClientCharacteristicConfigurationDescriptorValue.Notify);
                    if (result != GattCommunicationStatus.Success) throw new Exception("BLE недоступен. Перезапустите приём");
                    Status = "Bluetooth подключён. Жду взгляд";
                    while (device.ConnectionStatus == BluetoothConnectionStatus.Connected)
                        await Task.Delay(500,stop.Token);
                } finally { channel.ValueChanged -= Read; }
          } catch(OperationCanceledException) {return;}
            catch(Exception e) {
                if(!standby || Status.Contains("Подключение"))Status=string.IsNullOrWhiteSpace(e.Message)?"Проверьте Bluetooth на ПК":e.Message;
            }
            try{await Task.Delay(1800,stop.Token);}catch(OperationCanceledException){return;}
        }
    }
    public void Dispose() => stop.Cancel();
}
