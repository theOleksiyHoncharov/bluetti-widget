// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace BluettiWidget;

/// <summary>Which registers a model has. Zero means "not known", so the widget does not show or touch it.</summary>
public sealed record Model(string Name, int Protocol, int Ac, int Dc, double HoursPerUnit = 0)
{
    static readonly Model[] Known =
    [
        // Older protocol
        .. new[] { "AC200L", "AC200M", "AC200PL", "AC300", "AC500", "EB3A", "EP500", "EP500P" }.Select(n => new Model(n, 1, 3007, 3008)),
        // Newer protocol, outputs can be switched
        .. new[] { "AC180", "AC180P", "AC60", "AC60P", "AC2P" }.Select(n => new Model(n, 2, 2011, 2012)),
        new("AC70", 2, 2011, 2012), // its remaining time was seen to be wrong: 69 h at 197 W
         new("Handsfree 2", 2, 2011, 2012, 0.1),
        new("EL10", 2, 2011, 2012, 1 / 60.0), new("EL100V2", 2, 2011, 2012, 1 / 60.0), new("EL30V2", 2, 2011, 2012, 1 / 60.0),
        // Newer protocol, switching is not confirmed by anyone, so reading only
        .. new[] { "AC180T", "AC2A", "AC70P", "AP300", "PR30V2", "PR100V2", "EP600", "EP760", "EP800", "EP2000" }.Select(n => new Model(n, 2, 0, 0)),
        new("AC50B", 2, 0, 0, 0.1), new("Handsfree 1", 2, 0, 0, 0.1),
    ];

    static readonly Regex Named = new(@"^(.+?)(\d{9,})$");
    static readonly Regex Similar = new(@"^(AC|EB|EP|EL|AP|PR)\d+[A-Z]*\d*$|^Handsfree", RegexOptions.IgnoreCase);

    public static Model? Find(string name) => Known.FirstOrDefault(m => m.Name == name);

    /// <summary>"AC1802231000123456" is model AC180 and its serial number.</summary>
    public static Model? FromBluetoothName(string name)
    {
        foreach (var m in Known.OrderByDescending(m => m.Name.Length))
            if (name.StartsWith(m.Name) && Regex.IsMatch(name[m.Name.Length..], @"^\d{8,}$")) return m;
        return null;
    }

    public static bool LooksLikeStation(string name) =>
        FromBluetoothName(name) != null || name.Contains("BLUETTI", StringComparison.OrdinalIgnoreCase) ||
        Named.Match(name) is { Success: true } m && Similar.IsMatch(m.Groups[1].Value);
}

public enum Link { NoBluetooth, Searching, Choosing, Connecting, Online, Paused }

/// <summary>A station heard over Bluetooth.</summary>
public sealed record Found(ulong Address, string Name, int Signal)
{
    /// <summary>"AC70, …4567": the end of the serial number tells two equal stations apart.</summary>
    public string Title => Model.FromBluetoothName(Name) is { } m ? $"{m.Name}, …{Name[^4..]}" : Name;
}

public sealed record Status(Link Link, string? Model = null, int? Charge = null,
    int? AcIn = null, int? DcIn = null, int? AcOut = null, int? DcOut = null,
    bool? AcOn = null, bool? DcOn = null, double? Hours = null, string? Problem = null,
    double? GridVolts = null, double? GridHz = null)
{
    /// <summary>Codes of the warnings and faults that are on now, see <see cref="BluettiWidget.Alarms"/>.</summary>
    public int[] Alarms { get; init; } = [];
    /// <summary>Stations to choose from while <see cref="Link.Choosing"/>.</summary>
    public Found[] Stations { get; init; } = [];
    public int? In => AcIn == null && DcIn == null ? null : (AcIn ?? 0) + (DcIn ?? 0);
    public int? Out => AcOut == null && DcOut == null ? null : (AcOut ?? 0) + (DcOut ?? 0);
}

/// <summary>Where settings, events and the log live: next to the program if they are there already, otherwise in the user profile.</summary>
public static class Files
{
    // Not AppContext.BaseDirectory: the single-file build unpacks itself into a temporary folder.
    static readonly string Program = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
    public static readonly string Folder = Choose();
    static string Choose()
    {
        if (File.Exists(Path.Combine(Program, "settings.json"))) return Program;
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BluettiWidget");
        try { Directory.CreateDirectory(folder); return folder; }
        catch { return Program; }
    }
}

public sealed class Settings
{
    /// <summary>The question about starting with Windows has been answered.</summary>
    public bool AskedAutostart { get; set; }
    /// <summary>Events up to this time have been looked at, so the panel does not repeat them.</summary>
    public DateTime EventsSeen { get; set; }
    public ulong Address { get; set; }
    public string? Name { get; set; }
    public bool Encrypted { get; set; }
    /// <summary>The user disconnected by hand: stay away until they connect again, also after a restart.</summary>
    public bool Disconnected { get; set; }
    /// <summary>"en" or "uk" when chosen by hand, otherwise the language of Windows.</summary>
    public string? Language { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool Temporary { get; init; } // demo and tests

    static string PathOf => Path.Combine(Files.Folder, "settings.json");
    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(PathOf)) ?? new(); }
        catch { return new(); }
    }
    public void Save()
    {
        if (Temporary) return;
        try { File.WriteAllText(PathOf, JsonSerializer.Serialize(this)); }
        catch (Exception e) { Log.Write("settings: " + e.Message); }
    }
}

public static class Log
{
    static readonly object Gate = new();
    public static readonly string File = Path.Combine(Files.Folder, "log.txt");
    public static bool Off;
    public static void Write(string text)
    {
        if (Off) return;
        lock (Gate)
            try
            {
                if (System.IO.File.Exists(File) && new FileInfo(File).Length > 500_000) System.IO.File.Delete(File);
                System.IO.File.AppendAllText(File, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}\r\n");
            }
            catch { /* a log must never stop the widget */ }
    }
}

/// <summary>Finds a station and opens a pipe to it.</summary>
public interface IRadio
{
    Task<bool> AvailableAsync();
    /// <summary>Listens until something is found and a little longer for others nearby. Empty when nobody answers.</summary>
    Task<Found[]> ScanAsync(CancellationToken stop);
    Task<ITransport> ConnectAsync(ulong address, CancellationToken stop);
    Cipher NewCipher() => new();
}

/// <summary>Keeps the connection, polls the numbers, runs the switches.</summary>
public sealed class Station(IRadio radio, Settings settings)
{
    static readonly TimeSpan Poll = TimeSpan.FromSeconds(5);
    readonly Channel<(bool Ac, bool On, TaskCompletionSource<string?> Done)> _commands =
        Channel.CreateUnbounded<(bool, bool, TaskCompletionSource<string?>)>();
    CancellationTokenSource _round = new();
    volatile bool _paused = settings.Disconnected;

    // What this model does not have. Kept over reconnects: some stations drop the connection on an unknown address.
    readonly HashSet<int> _missing = [], _good = [];
    readonly Dictionary<int, int> _failed = [];
    Watcher _watcher = new();
    DateTime _ownAcSwitch;

    public History History { get; } = new(settings.Temporary);
    public event Action<StationEvent>? Happened;
    public event Action<Status>? Changed;
    public Status Now { get; private set; } = new(Link.Searching);

    void Set(Status s) { Now = s; Changed?.Invoke(s); }

    public bool Paused
    {
        get => _paused;
        set { _paused = settings.Disconnected = value; settings.Save(); Log.Write(value ? "disconnected by the user" : "connect by the user"); _round.Cancel(); }
    }

    public void Forget()
    {
        _paused = settings.Disconnected = false; // a search is a wish to connect
        _watcher = new(); _missing.Clear(); _good.Clear(); _failed.Clear();
        settings.Address = 0; settings.Name = null; settings.Encrypted = false; settings.Save();
        _round.Cancel();
    }

    TaskCompletionSource<Found>? _choice;
    public void Choose(Found station) => _choice?.TrySetResult(station);

    public bool AskedAutostart
    {
        get => settings.AskedAutostart;
        set { settings.AskedAutostart = value; settings.Save(); }
    }

    /// <summary>The newest event the user has not looked at yet.</summary>
    public StationEvent? NewEvent => History.Newest(1).FirstOrDefault() is { } e && e.At > settings.EventsSeen ? e : null;
    public void SeenEvents()
    {
        if (NewEvent is not { } e) return;
        settings.EventsSeen = e.At;
        settings.Save();
    }

    /// <summary>No station is remembered: this is the first start.</summary>
    public bool Fresh => settings.Address == 0;

    public void SetLanguage(bool ukrainian)
    {
        Lang.Ukrainian = ukrainian;
        settings.Language = ukrainian ? "uk" : "en";
        settings.Save();
    }

    /// <summary>Returns null on success or a text of what went wrong.</summary>
    public Task<string?> SwitchAsync(bool ac, bool on)
    {
        if (Now.Link != Link.Online) return Task.FromResult<string?>(Lang.T("The station is not connected.", "Станція не на зв'язку."));
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _commands.Writer.TryWrite((ac, on, done));
        return done.Task;
    }

    public async Task RunAsync(CancellationToken stop)
    {
        int failures = 0, silent = 0;
        DateTime? online = null, lost = null;
        while (!stop.IsCancellationRequested)
        {
            _round = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var token = _round.Token;
            try
            {
                if (_paused) { Set(new(Link.Paused, Now.Model)); await Task.Delay(Timeout.Infinite, token); }
                if (!await radio.AvailableAsync()) { Set(new(Link.NoBluetooth)); await Task.Delay(5000, token); continue; }
                if (settings.Address == 0)
                {
                    Set(new(Link.Searching, Problem: silent > 0 ? "nobody answers" : null));
                    var found = await radio.ScanAsync(token);
                    if (found.Length == 0) { silent++; continue; }
                    silent = 0;
                    var one = found[0];
                    if (found.Length > 1)
                    {
                        _choice = new(TaskCreationOptions.RunContinuationsAsynchronously);
                        Set(new(Link.Choosing) { Stations = found });
                        one = await _choice.Task.WaitAsync(token);
                    }
                    (settings.Address, settings.Name) = (one.Address, one.Name);
                    settings.Save();
                }
                Set(new(Link.Connecting, Now.Model, Now.Charge, Problem: Now.Problem));
                await TalkAsync(token, () => { failures = 0; online ??= DateTime.UtcNow; lost = null; });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception e)
            {
                failures++;
                if (online is { } since) Log.Write($"link lost after {(DateTime.UtcNow - since).TotalMinutes:0.0} min");
                online = null;
                lost ??= DateTime.UtcNow;
                Log.Write($"connection: {e.GetType().Name} {e.Message}");
                // A short loss keeps the last charge on screen, a long one does not pretend to know it.
                Set(new(Link.Connecting, Now.Model, DateTime.UtcNow - lost < TimeSpan.FromMinutes(3) ? Now.Charge : null, Problem: e.Message));
                try { await Task.Delay(Math.Min(5, failures) * 1000, token); } catch (OperationCanceledException) { }
            }
            finally
            {
                while (_commands.Reader.TryRead(out var c)) c.Done.TrySetResult(Lang.T("The connection to the station was lost.", "Зв'язок зі станцією перервано."));
            }
        }
    }

    async Task TalkAsync(CancellationToken token, Action connected)
    {
        // Windows sometimes never answers while it opens a link, so do not wait for it forever.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(45));
        ITransport pipe;
        try { pipe = await radio.ConnectAsync(settings.Address, limit.Token).WaitAsync(limit.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new TimeoutException("no link in 45 s"); }
        using var session = new Session(pipe, radio.NewCipher());
        // Once a station has used encryption, silence means a bad connection and not an older protocol.
        await session.OpenAsync(TimeSpan.FromSeconds(settings.Encrypted ? 4 : 8), settings.Encrypted).WaitAsync(token);
        var model = Model.FromBluetoothName(settings.Name ?? "") ?? await RecognizeAsync(session);
        Log.Write($"online: {model.Name}, protocol {model.Protocol}, encrypted {session.Encrypted}");

        while (true)
        {
            token.ThrowIfCancellationRequested();
            var status = await PollAsync(session, model);
            foreach (var e in _watcher.Next(status, DateTime.Now, DateTime.UtcNow - _ownAcSwitch < TimeSpan.FromSeconds(60)))
            {
                Log.Write($"event: {e.Title}. {e.Text}");
                History.Add(e);
                Happened?.Invoke(e);
            }
            Set(status);
            connected();
            if (session.Encrypted && !settings.Encrypted) { settings.Encrypted = true; settings.Save(); }

            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            wait.CancelAfter(Poll);
            try { await _commands.Reader.WaitToReadAsync(wait.Token); }
            catch (OperationCanceledException) { token.ThrowIfCancellationRequested(); continue; }

            while (_commands.Reader.TryRead(out var c))
            {
                if (c.Ac) _ownAcSwitch = DateTime.UtcNow;
                try { c.Done.TrySetResult(await SwitchAsync(session, model, c.Ac, c.On)); }
                catch (RegisterException) { c.Done.TrySetResult(Lang.T("The station refused the command.", "Станція відхилила команду.")); }
                catch (Exception e) { c.Done.TrySetResult(Lang.T("No confirmation from the station: ", "Немає підтвердження від станції: ") + e.Message); throw; }
            }
        }
    }

    static async Task<string?> SwitchAsync(Session session, Model model, bool ac, bool on)
    {
        var register = ac ? model.Ac : model.Dc;
        if (register == 0) return Lang.T("Switching is not confirmed for this model.", "Для цієї моделі керування не підтверджене.");
        Log.Write($"switch {(ac ? "AC" : "DC")} {(on ? "on" : "off")}");
        await session.WriteAsync(register, on ? 1 : 0);
        for (var i = 0; i < 6; i++) // the station needs a moment to switch
        {
            await Task.Delay(500);
            if (await session.ReadNumberAsync(register) == 1 == on) return null;
        }
        return Lang.T("The station took the command, but the output did not change.", "Станція прийняла команду, але стан виходу не змінився.");
    }

    static async Task<Model> RecognizeAsync(Session s)
    {
        foreach (var (address, protocol) in new[] { (110, 2), (10, 1) })
            try
            {
                var raw = await s.ReadAsync(address, 6);
                if (protocol == 2)
                    for (var i = 0; i < raw.Length; i += 2) (raw[i], raw[i + 1]) = (raw[i + 1], raw[i]);
                var name = Encoding.ASCII.GetString(raw).TrimEnd('\0', ' ');
                if (Model.Find(name) is { } known) return known;
                if (Regex.IsMatch(name, @"^[A-Za-z]{2}[A-Za-z0-9 ]{1,10}$")) return new Model(name, protocol, 0, 0);
            }
            catch (RegisterException) { }
        throw new InvalidDataException("unknown station model");
    }

    /// <summary>Reads neighbouring registers at once; null when the station does not have them.</summary>
    async Task<int[]?> BlockAsync(Session s, int address, int count)
    {
        if (address == 0 || _missing.Contains(address)) return null;
        try
        {
            var raw = await s.ReadAsync(address, count);
            _good.Add(address);
            return [.. Enumerable.Range(0, count).Select(i => raw[2 * i] << 8 | raw[2 * i + 1])];
        }
        catch (RegisterException) { _missing.Add(address); return null; }
        catch when (!_good.Contains(address))
        {
            _failed[address] = _failed.GetValueOrDefault(address) + 1;
            if (_failed[address] >= 3) { _missing.Add(address); Log.Write($"register {address} is skipped from now on"); }
            throw;
        }
    }

    async Task<Status> PollAsync(Session s, Model m)
    {
        async Task<int?> Get(int address) => (await BlockAsync(s, address, 1))?[0];
        static int? Percent(int? v) => v is >= 0 and <= 100 ? v : null;

        var v2 = m.Protocol == 2;
        // Home systems (EP600 and similar) keep power elsewhere, so nothing is shown for them.
        var home = v2 && m.Name.StartsWith("EP");
        Status status;
        // One request instead of many matters a lot when the signal is weak.
        if (v2 && !home && await BlockAsync(s, 100, 62) is { } all)
            status = new Status(Link.Online, m.Name, Percent(all[2]), DcOut: all[40], AcOut: all[42], DcIn: all[44], AcIn: all[46],
                Hours: m.HoursPerUnit > 0 && all[4] > 0 ? all[4] * m.HoursPerUnit : null) { Alarms = Alarms.Decode(all) };
        else
            status = new Status(Link.Online, m.Name, Percent(await Get(v2 ? 102 : 43)),
                DcIn: home ? null : await Get(v2 ? 144 : 36), AcIn: home ? null : await Get(v2 ? 146 : 37),
                AcOut: home ? null : await Get(v2 ? 142 : 38), DcOut: home ? null : await Get(v2 ? 140 : 39));

        if (v2 && !home && await BlockAsync(s, 1300, 15) is { } grid)
            status = status with { GridHz = grid[0] / 10.0, GridVolts = grid[14] / 10.0 };

        if (m.Ac != 0 && m.Dc == m.Ac + 1)
            return await BlockAsync(s, m.Ac, 2) is { } sw ? status with { AcOn = sw[0] == 1, DcOn = sw[1] == 1 } : status;
        return status with { AcOn = await Get(m.Ac) is { } a ? a == 1 : null, DcOn = await Get(m.Dc) is { } d ? d == 1 : null };
    }
}