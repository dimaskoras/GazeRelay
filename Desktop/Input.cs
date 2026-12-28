using System.Net;
using System.Net.Sockets;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

record Sample(uint Seq, float X, float Y, float Distance, long Time);
sealed class Input(int pin) : IDisposable
{
    readonly CancellationTokenSource stop = new();
    readonly object gate = new();
    public volatile Sample? Latest;
    public volatile string Status = "Ожидание iPhone";
    string? source;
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
    public async Task Listen(IPAddress ip)
    {
        try {
            using var udp = new UdpClient(new IPEndPoint(ip,49431));
            using var cancel = stop.Token.Register(udp.Dispose);
            while (!stop.IsCancellationRequested) {
                var msg = await udp.ReceiveAsync(stop.Token);
                Receive(msg.Buffer,msg.RemoteEndPoint.ToString());
            }
        } catch(Exception) when(stop.IsCancellationRequested) {} catch(Exception e) { Status = e.Message; }
    }
    static readonly Guid Service = new("ED89F222-593C-46DB-A28B-578D8AB7FA60");
    static readonly Guid Value = new("ED89F223-593C-46DB-A28B-578D8AB7FA60");
    public async Task Bluetooth()
    {
        try {
            while (!stop.IsCancellationRequested) {
                Status = "Поиск iPhone по Bluetooth…";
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
                void Read(GattCharacteristic sender,GattValueChangedEventArgs args) {
                    using var reader = DataReader.FromBuffer(args.CharacteristicValue);
                    if (reader.UnconsumedBufferLength != 20) return;
                    var bytes = new byte[20];
                    reader.ReadBytes(bytes);
                    Receive(bytes,"BLE");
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
            }
        } catch(OperationCanceledException) {} catch(Exception e) { Status = e.Message; }
    }
    public void Dispose() => stop.Cancel();
}
