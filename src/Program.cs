// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text;
using System.Windows;

namespace BluettiWidget;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--selftest")) return SelfTest.Run(args.Last());

        var demo = args.Contains("--demo");
        using var single = new Mutex(true, demo ? "BluettiWidget.Demo" : "BluettiWidget", out var first);
        if (!first) return 0;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => { Log.Write("error: " + e.Exception); e.Handled = true; };
        var settings = demo ? new Settings { Temporary = true } : Settings.Load();
        var language = args.Contains("--en") ? "en" : args.Contains("--uk") ? "uk" : settings.Language;
        if (language != null) Lang.Ukrainian = language == "uk";
        var fake = new FakeRadio();
        var station = demo ? new Station(fake, settings) : new Station(new BleRadio(), settings);
        if (demo && args.Contains("--outage")) _ = SelfTest.OutageAsync(fake);
        var window = new WidgetWindow(station);
        window.Show();
        using var stop = new CancellationTokenSource();
        var run = Task.Run(() => station.RunAsync(stop.Token));
        app.Exit += (_, _) => { stop.Cancel(); try { run.Wait(2000); } catch { } }; // frees the station for the phone
        if (!demo) Autostart.Refresh();
        if (args.Contains("--two")) fake.Stations = 2;
        // The first start opens the panel, so that the search and its hints are in sight.
        if (station.Fresh && (!demo || args.Contains("--setup"))) _ = Task.Delay(1000).ContinueWith(_ => window.Dispatcher.Invoke(window.BeginSetup));
        else if (args.Contains("--open")) _ = Task.Delay(2500).ContinueWith(_ => window.Dispatcher.Invoke(window.OpenFlyout));
        return app.Run();
    }
}

/// <summary>Checks the protocol against a simulated station. Bluetooth is not used.</summary>
static class SelfTest
{
    public static int Run(string reportFile)
    {
        Log.Off = true; // simulated switching must not look like real one in the log
        var report = new StringBuilder();
        var failed = 0;
        void Check(string name, bool ok) { if (!ok) failed++; report.AppendLine((ok ? "ok    " : "FAIL  ") + name); }

        Check("crc of the standard example", Modbus.Crc("123456789"u8) == 0x4B37);
        Check("name AC180", Model.FromBluetoothName("AC1802231000123456")?.Name == "AC180");
        Check("name AC200PL is not AC200L", Model.FromBluetoothName("AC200PL2231000123456")?.Name == "AC200PL");
        Check("name EL100V2", Model.FromBluetoothName("EL100V22231000123456")?.Name == "EL100V2");
        Check("headphones are not a station", !Model.LooksLikeStation("WH-1000XM4") && !Model.LooksLikeStation("ACER 5"));

        var cases = new[] { ("AC180", true), ("AC180", false), ("EB3A", true), ("EB3A", false) }
            .Select(c => Task.Run(() => TalkAsync(c.Item1, c.Item2))).ToArray();
        Task.WhenAll(cases).Wait(TimeSpan.FromSeconds(50));
        foreach (var c in cases)
            if (c.IsCompletedSuccessfully) foreach (var (name, ok) in c.Result) Check(name, ok);
            else Check(c.Exception?.InnerException?.ToString() ?? "timeout", false);

        foreach (var (name, ok) in Events()) Check(name, ok);

        report.AppendLine(failed == 0 ? "ALL OK" : $"{failed} FAILED");
        File.WriteAllText(reportFile, report.ToString());
        return failed;
    }

    /// <summary>A demonstration: the mains voltage sinks, goes away and comes back.</summary>
    public static async Task OutageAsync(FakeRadio radio)
    {
        await Task.Delay(9000);
        radio.Registers[1314] = 1720; radio.Registers[126] = 2;
        await Task.Delay(7000);
        radio.Registers[1314] = radio.Registers[1300] = radio.Registers[146] = radio.Registers[126] = 0;
        await Task.Delay(7000);
        radio.Registers[1314] = 2290; radio.Registers[1300] = 500; radio.Registers[146] = 320;
    }

    static List<(string, bool)> Events()
    {
        Lang.Ukrainian = false;
        var ok = new Status(Link.Online, "AC70", 100, AcIn: 190, AcOut: 190, AcOn: true, GridVolts: 229, GridHz: 50);
        var dead = ok with { AcIn = 0, GridVolts = 0, GridHz = 0 };
        List<StationEvent> Play(params Status[] row)
        {
            var w = new Watcher(); var now = DateTime.Today;
            return [.. row.SelectMany(s => w.Next(s, now = now.AddSeconds(5), false))];
        }
        string Titles(params Status[] row) => string.Join("|", Play(row).Select(e => e.Title));
        var block = new int[62]; block[26] = 0b11; block[33] = 1;
        var old = ok with { GridVolts = null, GridHz = null };
        var results = new List<(string, bool)>
        {
            ("alarm bits", Alarms.Decode(block).Select(Alarms.Name).SequenceEqual(["Grid voltage high", "Grid voltage low", "Inverter overload"])),
            ("unknown bit has a code", Alarms.Name(1000 + 5 * 16 + 3) == "Unknown code F6.3"),
            ("calm mains, no events", Titles(ok, ok, ok) == ""),
            ("outage told once, then the return", Titles(ok, dead, dead, dead, ok, ok) == "No mains power|Mains power is back"),
            ("outage keeps the last voltage", Play(ok with { GridVolts = 171 }, dead)[0].Text.Contains("171 V")),
            ("low voltage by the station", Titles(ok, ok with { GridVolts = 170, Alarms = [1] }, ok) == "Grid voltage low|Over: Grid voltage low"),
            ("voltage there but not taken", Titles(ok, ok with { AcIn = 0 }, ok with { AcIn = 0 }, ok with { AcIn = 0 }, ok) == "The station does not take mains power|The station takes mains power again"),
            ("one empty reading is no event", Titles(ok, ok with { AcIn = 0 }, ok) == ""),
            ("no voltage reading: input power decides", Titles(old, old with { AcIn = 0 }, old with { AcIn = 0 }, old) == "No mains power|Mains power is back"),
            ("AC off by itself", Titles(ok, ok with { AcOn = false, AcOut = 0, AcIn = 0 }) == "AC outlets switched off"),
            ("AC off by the widget is silent", new Watcher() is var w && w.Next(ok, DateTime.Now, false).Count == 0 && w.Next(ok with { AcOn = false, AcOut = 0, AcIn = 0 }, DateTime.Now, true).Count == 0),
        };
        return results;
    }

    static async Task<List<(string, bool)>> TalkAsync(string model, bool encrypted)
    {
        var at = $"{model} {(encrypted ? "encrypted" : "plain")}: ";
        var results = new List<(string, bool)>();
        var radio = new FakeRadio(model, encrypted);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var settings = new Settings { Temporary = true, Address = 1, Name = "renamed" };
        var station = new Station(radio, settings); // the model must come from registers
        var online = new TaskCompletionSource<Status>(TaskCreationOptions.RunContinuationsAsynchronously);
        station.Changed += s => { if (s.Link == Link.Online) online.TrySetResult(s); };
        var run = station.RunAsync(stop.Token);
        var s = await online.Task.WaitAsync(stop.Token);
        var fresh = new Settings { Temporary = true };
        var newcomer = new Station(new FakeRadio(model, encrypted), fresh);
        var alone = newcomer.RunAsync(stop.Token);
        for (var i = 0; i < 100 && newcomer.Now.Link != Link.Online; i++) await Task.Delay(100);
        fresh.EventsSeen = default;
        newcomer.History.Add(new(DateTime.Now, "t", "", true, true));
        var shown = newcomer.NewEvent != null; newcomer.SeenEvents(); var hidden = newcomer.NewEvent == null;
        newcomer.History.Add(new(DateTime.Now.AddSeconds(1), "t2", "", true, true));
        results.Add((at + "an event is new until seen, the next one is new again", shown && hidden && newcomer.NewEvent?.Title == "t2" && newcomer.History.Newest(9).Length >= 2));
        results.Add((at + "one station nearby is taken without questions", newcomer.Now.Link == Link.Online && fresh.Address == 1));
        var many = new Settings { Temporary = true };
        var chooser = new Station(new FakeRadio(model, encrypted) { Stations = 2 }, many);
        var choosing = chooser.RunAsync(stop.Token);
        for (var i = 0; i < 100 && chooser.Now.Link != Link.Choosing; i++) await Task.Delay(100);
        results.Add((at + "two stations wait for a choice", chooser.Now is { Link: Link.Choosing, Stations.Length: 2 } && many.Address == 0));
        if (chooser.Now.Stations.Length == 2) chooser.Choose(chooser.Now.Stations[1]);
        for (var i = 0; i < 100 && chooser.Now.Link != Link.Online; i++) await Task.Delay(100);
        results.Add((at + "the chosen one is remembered", chooser.Now.Link == Link.Online && many.Address == 2));
        results.Add((at + "model from registers", s.Model == model));
        results.Add((at + "numbers", s is { Charge: 87, AcIn: 320, DcIn: 0, AcOut: 145, DcOut: 12, AcOn: true, DcOn: false }));
        results.Add((at + "reading writes nothing", radio.Writes == 0));
        results.Add((at + "DC on", await station.SwitchAsync(false, true) == null && radio.Writes == 1));
        results.Add((at + "AC off", await station.SwitchAsync(true, false) == null && radio.Writes == 2));
        station.Paused = true;
        await Task.Delay(300);
        results.Add((at + "pause", station.Now.Link == Link.Paused && await station.SwitchAsync(true, true) != null && radio.Writes == 2));
        var again = new Station(radio, settings);
        var second = again.RunAsync(stop.Token);
        await Task.Delay(300);
        results.Add((at + "stays disconnected after a restart", again.Now.Link == Link.Paused));
        again.Paused = false;
        for (var i = 0; i < 100 && again.Now.Link != Link.Online; i++) await Task.Delay(100);
        results.Add((at + "connects again by hand", again.Now.Link == Link.Online && radio.Writes == 2));
        stop.Cancel();
        await run; await second;
        return results;
    }
}
