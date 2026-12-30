// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Radios;

namespace BluettiWidget;

/// <summary>The Bluetooth adapter of this PC.</summary>
public sealed class BleRadio : IRadio
{
    static readonly Guid Notify = new("0000ff01-0000-1000-8000-00805f9b34fb");
    static readonly Guid Write = new("0000ff02-0000-1000-8000-00805f9b34fb");

    public async Task<bool> AvailableAsync()
    {
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter is not { IsLowEnergySupported: true }) return false;
            return await adapter.GetRadioAsync() is { State: RadioState.On };
        }
        catch { return false; }
    }

    public async Task<Found[]> ScanAsync(CancellationToken stop)
    {
        var all = new Dictionary<ulong, Found>();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        watcher.Received += (_, e) =>
        {
            var name = e.Advertisement.LocalName;
            if (string.IsNullOrEmpty(name) || !Model.LooksLikeStation(name)) return;
            lock (all)
            {
                if (!all.ContainsKey(e.BluetoothAddress)) Log.Write($"found station, signal {e.RawSignalStrengthInDBm} dBm");
                all[e.BluetoothAddress] = new(e.BluetoothAddress, name, e.RawSignalStrengthInDBm);
            }
            first.TrySetResult();
        };
        watcher.Stopped += (_, _) => first.TrySetResult(); // Bluetooth was switched off
        watcher.Start();
        try
        {
            if (await Task.WhenAny(first.Task, Task.Delay(TimeSpan.FromSeconds(20), stop)) == first.Task)
                await Task.Delay(TimeSpan.FromSeconds(4), stop);
            stop.ThrowIfCancellationRequested();
            lock (all) return [.. all.Values.OrderByDescending(f => f.Signal)];
        }
        finally { try { watcher.Stop(); } catch { } }
    }

    /// <summary>Listens until the station with this address says anything.</summary>
    static async Task<bool> HearAsync(ulong address, TimeSpan limit, CancellationToken stop)
    {
        var heard = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        watcher.Received += (_, e) => { if (e.BluetoothAddress == address) heard.TrySetResult(true); };
        watcher.Stopped += (_, _) => heard.TrySetResult(false); // Bluetooth was switched off
        watcher.Start();
        try { return await Task.WhenAny(heard.Task, Task.Delay(limit, stop)) == heard.Task && await heard.Task; }
        finally { try { watcher.Stop(); } catch { } }
    }

    public async Task<ITransport> ConnectAsync(ulong address, CancellationToken stop)
    {
        var device = await BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask(stop);
        if (device == null)
        {
            // After a restart Windows does not know a station that is not paired until somebody hears it on the air.
            if (!await HearAsync(address, TimeSpan.FromSeconds(25), stop)) throw new IOException("station is not heard");
            device = await BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask(stop)
                ?? throw new IOException("station is out of reach");
        }
        // Windows keeps a closed link for some seconds. The station starts the key exchange only on a new one,
        // so let the old link go first. Look rarely: every look keeps the old link alive, and with one
        // each 0.3 s Windows never closed it.
        for (var i = 0; i < 5 && device.ConnectionStatus == BluetoothConnectionStatus.Connected; i++)
        {
            device.Dispose();
            await Task.Delay(3500, stop);
            device = await BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask(stop)
                ?? throw new IOException("station is out of reach");
        }
        var pipe = new BlePipe(device);
        try
        {
            await pipe.OpenAsync(Notify, Write, stop);
            return pipe;
        }
        catch { pipe.Dispose(); throw; }
    }

    sealed class BlePipe(BluetoothLEDevice device) : ITransport
    {
        readonly List<GattDeviceService> _services = [];
        GattCharacteristic? _in, _out;
        GattSession? _session;
        public event Action<byte[]>? Received;
        // The link may also break before the session listens, so keep that too.
        Action? _lostHandlers;
        bool _gone;
        public event Action? Lost
        {
            add { lock (_early) _lostHandlers += value; if (_gone) value?.Invoke(); }
            remove { lock (_early) _lostHandlers -= value; }
        }
        // The station may send its first message before the session subscribes, so keep it.
        readonly List<byte[]> _early = [];

        public async Task OpenAsync(Guid notify, Guid write, CancellationToken stop)
        {
            _session = await GattSession.FromDeviceIdAsync(device.BluetoothDeviceId).AsTask(stop);
            if (_session is { CanMaintainConnection: true }) _session.MaintainConnection = true;
            // With a weak signal most new links die within a tenth of a second and one of the next few holds,
            // so try again at once instead of reporting a failure.
            var services = await device.GetGattServicesAsync(BluetoothCacheMode.Uncached).AsTask(stop);
            for (var i = 0; i < 9 && services.Status == GattCommunicationStatus.Unreachable; i++)
            {
                await Task.Delay(700, stop);
                services = await device.GetGattServicesAsync(BluetoothCacheMode.Uncached).AsTask(stop);
            }
            if (services.Status != GattCommunicationStatus.Success) throw new IOException("station is out of reach");
            _services.AddRange(services.Services);
            foreach (var service in _services)
            {
                var list = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached).AsTask(stop);
                if (list.Status != GattCommunicationStatus.Success) continue;
                foreach (var c in list.Characteristics)
                {
                    if (c.Uuid == notify) _in = c;
                    if (c.Uuid == write) _out = c;
                }
            }
            if (_in == null || _out == null) throw new IOException("station channel not found");
            device.ConnectionStatusChanged += OnStatus;
            _in.ValueChanged += OnValue;
            var ok = await _in.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(stop);
            if (ok != GattCommunicationStatus.Success) throw new IOException("station refused notifications");
        }

        void OnValue(GattCharacteristic c, GattValueChangedEventArgs e)
        {
            var data = e.CharacteristicValue.ToArray();
            lock (_early)
            {
                if (Received == null) { _early.Add(data); return; }
                Flush();
                Received(data);
            }
        }

        void Flush()
        {
            foreach (var d in _early) Received?.Invoke(d);
            _early.Clear();
        }

        event Action<byte[]>? ITransport.Received
        {
            add { lock (_early) { Received += value; Flush(); } }
            remove => Received -= value;
        }

        void OnStatus(BluetoothLEDevice d, object _)
        {
            if (d.ConnectionStatus != BluetoothConnectionStatus.Disconnected) return;
            _gone = true;
            _lostHandlers?.Invoke();
        }

        public async Task WriteAsync(byte[] data)
        {
            var option = _out!.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Write)
                ? GattWriteOption.WriteWithResponse : GattWriteOption.WriteWithoutResponse;
            if (await _out.WriteValueAsync(data.AsBuffer(), option) != GattCommunicationStatus.Success)
                throw new IOException("station did not take the message");
        }

        public void Dispose()
        {
            device.ConnectionStatusChanged -= OnStatus;
            if (_in != null) _in.ValueChanged -= OnValue;
            foreach (var s in _services) s.Dispose();
            _session?.Dispose();
            device.Dispose();
        }
    }
}

/// <summary>A made-up station for tests and for looking at the widget without Bluetooth.</summary>
public sealed class FakeRadio(string model = "AC180", bool encrypted = true) : IRadio
{
    readonly ECDsa _signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public readonly Dictionary<int, int> Registers = [];
    public int Writes;

    public Task<bool> AvailableAsync() => Task.FromResult(true);

    public int Stations = 1;

    public async Task<Found[]> ScanAsync(CancellationToken stop)
    {
        await Task.Delay(300, stop);
        return [.. Enumerable.Range(1, Stations).Select(i => new Found((ulong)i, model + "230000000" + 1111 * i, -50 - 10 * i))];
    }

    byte[] SignerKey { get { var q = _signer.ExportParameters(false).Q; return [.. q.X!, .. q.Y!]; } }
    public Cipher NewCipher() => new(SignerKey);

    public Task<ITransport> ConnectAsync(ulong address, CancellationToken stop)
    {
        if (Registers.Count == 0)
        {
            var v2 = BluettiWidget.Model.Find(model)?.Protocol != 1;
            var type = Encoding.ASCII.GetBytes(model.PadRight(12, '\0'));
            for (var i = 0; i < 6; i++)
                Registers[(v2 ? 110 : 10) + i] = v2 ? type[2 * i + 1] << 8 | type[2 * i] : type[2 * i] << 8 | type[2 * i + 1];
            if (v2) { for (var i = 100; i < 162; i++) Registers.TryAdd(i, 0); for (var i = 1300; i < 1331; i++) Registers[i] = 0; Registers[1300] = 499; Registers[1314] = 2287; }
            foreach (var (a, v) in v2
                ? new[] { (102, 87), (140, 12), (142, 145), (144, 0), (146, 320), (2011, 1), (2012, 0) }
                : new[] { (43, 87), (36, 0), (37, 320), (38, 145), (39, 12), (3007, 1), (3008, 0) }) Registers[a] = v;
        }
        return Task.FromResult<ITransport>(new Pipe(this, encrypted));
    }

    sealed class Pipe : ITransport
    {
        static readonly byte[] LocalKey = Convert.FromHexString("459FC535808941F17091E0993EE3E93D");
        readonly FakeRadio _owner;
        readonly ECDiffieHellman _dh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        readonly byte[] _iv = [], _key = [];
        byte[]? _secure;
        Action<byte[]>? _received;
        public event Action? Lost { add { } remove { } }

        public event Action<byte[]>? Received
        {
            add { _received += value; if (_iv.Length > 0) Later(Cipher.Envelope(1, 4, 9, 8, 7, 6)); }
            remove => _received -= value;
        }

        public Pipe(FakeRadio owner, bool encrypted)
        {
            _owner = owner;
            if (!encrypted) return;
            _iv = MD5.HashData([6, 7, 8, 9]);
            _key = Cipher.Xor(_iv, LocalKey);
        }

        // Real stations cut long messages into pieces, so this one does as well.
        void Later(byte[] data) => Task.Run(() => { foreach (var part in data.Chunk(20)) if (data[0] == '*') { _received?.Invoke(data); return; } else _received?.Invoke(part); });

        byte[] Seal(byte[] plain)
        {
            byte[] seed = _secure == null ? [] : [1, 2, 3, 4];
            var padded = new byte[(plain.Length + 15) / 16 * 16];
            plain.CopyTo(padded, 0);
            using var aes = Aes.Create();
            aes.Key = _secure ?? _key;
            return [(byte)(plain.Length >> 8), (byte)plain.Length, .. seed,
                .. aes.EncryptCbc(padded, _secure == null ? _iv : MD5.HashData(seed), PaddingMode.None)];
        }

        byte[] Unseal(byte[] m)
        {
            using var aes = Aes.Create();
            aes.Key = _secure ?? _key;
            var skip = _secure == null ? 2 : 6;
            return aes.DecryptCbc(m[skip..], _secure == null ? _iv : MD5.HashData(m[2..6]), PaddingMode.None)[..(m[0] << 8 | m[1])];
        }

        public Task WriteAsync(byte[] data)
        {
            if (_iv.Length == 0) { Later(Answer(data)); return Task.CompletedTask; }
            if (_secure != null) { Later(Seal(Answer(Unseal(data)))); return Task.CompletedTask; }
            if (data[0] == '*')
            {
                if (!data.SequenceEqual(Cipher.Envelope([2, 4, .. _iv[8..12]]))) throw new InvalidDataException("bad challenge answer");
                var q = _dh.ExportParameters(false).Q;
                byte[] own = [.. q.X!, .. q.Y!];
                Later(Seal(Cipher.Envelope([4, 0x80, .. own, .. _owner._signer.SignData((byte[])[.. own, .. _iv], HashAlgorithmName.SHA256)])));
                return Task.CompletedTask;
            }
            var m = Unseal(data);
            var accepted = Seal(Cipher.Envelope(6, 1, 0));
            using var peer = ECDiffieHellman.Create(Cipher.Public(m[4..68]));
            _secure = _dh.DeriveRawSecretAgreement(peer.PublicKey);
            Later(accepted);
            return Task.CompletedTask;
        }

        byte[] Answer(byte[] r)
        {
            if (!Modbus.CrcOk(r)) throw new InvalidDataException("bad request");
            int address = r[2] << 8 | r[3], value = r[4] << 8 | r[5];
            if (r[1] == 6) { _owner.Registers[address] = value; _owner.Writes++; return r; }
            var body = new List<byte> { 1, 3, (byte)(2 * value) };
            for (var i = address; i < address + value; i++)
            {
                if (!_owner.Registers.TryGetValue(i, out var v)) return Modbus.Frame(1, 0x83, 2);
                body.Add((byte)(v >> 8)); body.Add((byte)v);
            }
            return Modbus.Frame([.. body]);
        }

        public void Dispose() => _dh.Dispose();
    }
}
