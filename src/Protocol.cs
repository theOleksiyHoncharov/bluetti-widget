// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Security.Cryptography;

namespace BluettiWidget;

// The protocol (registers, framing, key exchange) follows the MIT-licensed project
// https://github.com/Patrick762/bluetti-bt-lib. The constants below are the public ones from there:
// they are the same for every station and are not a secret of this one.

/// <summary>A byte pipe to the station: BLE in real life, a simulator in tests.</summary>
public interface ITransport : IDisposable
{
    event Action<byte[]>? Received;
    event Action? Lost;
    Task WriteAsync(byte[] data);
}

public static class Modbus
{
    public static ushort Crc(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (ushort)((crc & 1) != 0 ? (crc >> 1) ^ 0xA001 : crc >> 1);
        }
        return crc;
    }

    public static byte[] Frame(params byte[] body)
    {
        var crc = Crc(body);
        return [.. body, (byte)crc, (byte)(crc >> 8)];
    }

    public static byte[] Read(int address, int count) =>
        Frame(1, 3, (byte)(address >> 8), (byte)address, (byte)(count >> 8), (byte)count);

    public static byte[] Write(int address, int value) =>
        Frame(1, 6, (byte)(address >> 8), (byte)address, (byte)(value >> 8), (byte)value);

    public static bool CrcOk(ReadOnlySpan<byte> f) =>
        f.Length > 3 && Crc(f[..^2]) == (f[^2] | f[^1] << 8);
}

/// <summary>Key exchange and message encryption of newer stations.</summary>
public sealed class Cipher
{
    static readonly byte[] LocalKey = Convert.FromHexString("459FC535808941F17091E0993EE3E93D");
    static readonly byte[] SigningKey = Convert.FromHexString("4F19A16E3E87BDD9BD24D3E5495B88041511943CBC8B969ADE9641D0F56AF337");
    static readonly byte[] StationKey = Convert.FromHexString(
        "A73ABF5D2232C8C1C72E68304343C272495E3A8FD6F30EA96DE2F4B3CE60B251" +
        "EE21AC667CF8A71E18B46B664EAEFFE3C489F24F695B6411DB7E22CCC85A8594");

    readonly byte[] _trustedKey;
    byte[]? _iv, _key, _secureKey, _peer;
    ECDiffieHellman? _own;

    public Cipher(byte[]? trustedKey = null) => _trustedKey = trustedKey ?? StationKey;

    public bool Started => _key != null;
    public bool Ready => _secureKey != null;

    public static bool IsHandshake(ReadOnlySpan<byte> m) => m.Length >= 6 && m[0] == '*' && m[1] == '*';

    public static byte[] Envelope(params byte[] body)
    {
        var sum = body.Sum(b => b);
        return [(byte)'*', (byte)'*', .. body, (byte)(sum >> 8), (byte)sum];
    }

    /// <summary>Handles a handshake message and returns the answer to send, if any.</summary>
    public byte[]? Handle(byte[] m)
    {
        var body = m[2..^2];
        if (body.Sum(b => b) != (m[^2] << 8 | m[^1])) throw new InvalidDataException("handshake checksum");
        var data = body[2..];
        switch (body[0])
        {
            case 1: // challenge
                if (data.Length != 4) throw new InvalidDataException("challenge length");
                _iv = MD5.HashData(data.Reverse().ToArray());
                _key = Xor(_iv, LocalKey);
                return Envelope([2, 4, .. _iv[8..12]]);
            case 3: // challenge accepted
                return null;
            case 4: // public key of the station, signed
                if (data.Length != 128 || _iv == null) throw new InvalidDataException("station key length");
                _peer = data[..64];
                using (var check = ECDsa.Create(Public(_trustedKey)))
                    if (!check.VerifyData((byte[])[.. _peer, .. _iv], data[64..], HashAlgorithmName.SHA256))
                        throw new CryptographicException("station key signature");
                _own = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
                var q = _own.ExportParameters(false).Q;
                byte[] own = [.. q.X!, .. q.Y!];
                using (var sign = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = SigningKey }))
                {
                    var signature = sign.SignData((byte[])[.. own, .. _iv], HashAlgorithmName.SHA256);
                    return Encrypt(Envelope([5, 0x80, .. own, .. signature]));
                }
            case 6: // our key accepted
                if (data.Length != 1 || data[0] != 0 || _own == null) throw new InvalidDataException("station refused the key");
                using (var peer = ECDiffieHellman.Create(Public(_peer!)))
                    _secureKey = _own.DeriveRawSecretAgreement(peer.PublicKey);
                return null;
            default:
                throw new InvalidDataException($"handshake message {body[0]}");
        }
    }

    public byte[] Encrypt(byte[] data)
    {
        byte[] header = [(byte)(data.Length >> 8), (byte)data.Length];
        var iv = _iv!;
        if (Ready)
        {
            var seed = RandomNumberGenerator.GetBytes(4);
            iv = MD5.HashData(seed);
            header = [.. header, .. seed];
        }
        var padded = new byte[(data.Length + 15) / 16 * 16];
        data.CopyTo(padded, 0);
        using var aes = Aes.Create();
        aes.Key = _secureKey ?? _key!;
        return [.. header, .. aes.EncryptCbc(padded, iv, PaddingMode.None)];
    }

    /// <summary>Full size of an encrypted message by its first bytes, or null when it is not known yet.</summary>
    public int? ExpectedLength(List<byte> buffer) => buffer.Count < 2 ? null
        : (Ready ? 6 : 2) + ((buffer[0] << 8 | buffer[1]) + 15) / 16 * 16;

    public byte[] Decrypt(byte[] m)
    {
        var length = m[0] << 8 | m[1];
        var iv = Ready ? MD5.HashData(m[2..6]) : _iv!;
        using var aes = Aes.Create();
        aes.Key = _secureKey ?? _key!;
        return aes.DecryptCbc(m[(Ready ? 6 : 2)..], iv, PaddingMode.None)[..length];
    }

    public static ECParameters Public(byte[] xy) => new()
    {
        Curve = ECCurve.NamedCurves.nistP256,
        Q = new ECPoint { X = xy[..32], Y = xy[32..] }
    };

    public static byte[] Xor(byte[] a, byte[] b) => a.Zip(b, (x, y) => (byte)(x ^ y)).ToArray();
}

/// <summary>Requests and answers over one connection. One request at a time.</summary>
public sealed class Session : IDisposable
{
    readonly ITransport _pipe;
    readonly Cipher _cipher;
    readonly object _gate = new();
    readonly List<byte> _encrypted = [], _answer = [];
    readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource _lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TaskCompletionSource<byte[]>? _waiting;
    int _expected;

    public bool Encrypted => _cipher.Started;

    public Session(ITransport pipe, Cipher? cipher = null)
    {
        _pipe = pipe;
        _cipher = cipher ?? new Cipher();
        _pipe.Received += OnReceived;
        _pipe.Lost += OnLost;
    }

    void OnLost() => _lost.TrySetException(new IOException("connection lost"));

    /// <summary>Stations with encryption speak first; silence means an older one without it.</summary>
    public async Task OpenAsync(TimeSpan silence, bool mustEncrypt)
    {
        await Task.WhenAny(_ready.Task, _lost.Task, Task.Delay(silence));
        if (_lost.Task.IsCompleted) await _lost.Task;
        if (_ready.Task.IsCompleted) await _ready.Task;
        else if (_cipher.Started) await _ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
        else if (mustEncrypt) throw new IOException("station did not start the key exchange");
    }

    async void OnReceived(byte[] data)
    {
        byte[]? reply = null;
        try
        {
            lock (_gate)
            {
                if (_encrypted.Count == 0 && !_cipher.Ready && Cipher.IsHandshake(data)) reply = _cipher.Handle(data);
                else if (_cipher.Started)
                {
                    _encrypted.AddRange(data);
                    while (_cipher.ExpectedLength(_encrypted) is { } n && _encrypted.Count >= n)
                    {
                        var plain = _cipher.Decrypt([.. _encrypted.Take(n)]);
                        _encrypted.RemoveRange(0, n);
                        if (!_cipher.Ready && Cipher.IsHandshake(plain))
                        {
                            reply = _cipher.Handle(plain);
                            if (_cipher.Ready) _ready.TrySetResult();
                        }
                        else Collect(plain);
                    }
                }
                else Collect(data);
            }
            if (reply != null) await _pipe.WriteAsync(reply);
        }
        catch (Exception e)
        {
            _ready.TrySetException(e);
            lock (_gate) _waiting?.TrySetException(e);
        }
    }

    void Collect(byte[] data)
    {
        if (_waiting == null) return;
        _answer.AddRange(data);
        var failed = _answer.Count >= 2 && (_answer[1] & 0x80) != 0;
        if (_answer.Count >= (failed ? 5 : _expected)) _waiting.TrySetResult([.. _answer]);
    }

    async Task<byte[]> AskAsync(byte[] request, int expected)
    {
        var source = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[] raw;
        lock (_gate)
        {
            _answer.Clear();
            _encrypted.Clear();
            _expected = expected;
            _waiting = source;
            raw = _cipher.Ready ? _cipher.Encrypt(request) : request;
        }
        try
        {
            await _pipe.WriteAsync(raw).WaitAsync(TimeSpan.FromSeconds(12));
            await await Task.WhenAny(source.Task, _lost.Task).WaitAsync(TimeSpan.FromSeconds(12));
            var answer = await source.Task;
            if (!Modbus.CrcOk(answer)) throw new InvalidDataException("answer checksum");
            if ((answer[1] & 0x80) != 0) throw new RegisterException(answer[2]);
            if (answer[1] != request[1] || answer.Length != expected) throw new InvalidDataException("unexpected answer");
            return answer;
        }
        finally { lock (_gate) _waiting = null; }
    }

    public async Task<byte[]> ReadAsync(int address, int count = 1)
    {
        var a = await AskAsync(Modbus.Read(address, count), 2 * count + 5);
        return a[3..^2];
    }

    public async Task<int> ReadNumberAsync(int address)
    {
        var d = await ReadAsync(address);
        return d[0] << 8 | d[1];
    }

    public async Task WriteAsync(int address, int value)
    {
        var request = Modbus.Write(address, value);
        var answer = await AskAsync(request, 8);
        if (!answer.SequenceEqual(request)) throw new InvalidDataException("station did not confirm the write");
    }

    public void Dispose()
    {
        _pipe.Received -= OnReceived;
        _pipe.Lost -= OnLost;
        _pipe.Dispose();
    }
}

/// <summary>The station answered that it does not have this register.</summary>
public sealed class RegisterException(int code) : Exception($"register error {code}");
