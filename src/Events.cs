// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace BluettiWidget;

/// <summary>Two languages: Ukrainian for a Ukrainian Windows, English for everybody else.</summary>
public static class Lang
{
    public static bool Ukrainian = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "uk";
    public static string T(string english, string ukrainian) => Ukrainian ? ukrainian : english;
}

/// <summary>
/// Warning and fault bits of the newer protocol. The names and places come from the MIT-licensed project
/// https://github.com/mikemccllstr/voltkeeper (tables for single-phase portable stations).
/// </summary>
public static class Alarms
{
    // Registers from the start of the block at 100: four words of warnings, six words of faults.
    const int WarningsAt = 26, FaultsAt = 33;

    static readonly (string En, string Uk)[][] Warnings =
    [
        [
            ("Grid voltage high", "Напруга мережі висока"), ("Grid voltage low", "Напруга мережі низька"),
            ("Grid frequency high", "Частота мережі висока"), ("Grid frequency low", "Частота мережі низька"),
            ("Grid oscillation", "Коливання мережі"), ("Networking operation abnormal", "Збій роботи в мережі"),
            ("Grid connection fault", "Збій під'єднання до мережі"), ("Accessory malfunction", "Несправність аксесуара"),
            ("PV configuration error", "Помилка налаштування сонячних панелей"),
            ("Grid 2 voltage high", "Напруга мережі 2 висока"), ("Grid 2 voltage low", "Напруга мережі 2 низька"),
            ("Grid 2 frequency high", "Частота мережі 2 висока"), ("Grid 2 frequency low", "Частота мережі 2 низька"),
            ("Grid 2 oscillation", "Коливання мережі 2"), ("Grid not connected", "Мережу не під'єднано"),
        ],
        [
            ("Battery pack communication abnormal", "Збій зв'язку з батареєю"), ("IoT communication error", "Помилка зв'язку модуля IoT"),
            ("UPS input overvoltage", "Зависока напруга на вході ДБЖ"), ("UPS input undervoltage", "Занизька напруга на вході ДБЖ"),
            ("UPS input overcurrent", "Завеликий струм на вході ДБЖ"), ("UPS input overtemperature", "Перегрів входу ДБЖ"),
            ("UPS precharge fault", "Збій попереднього заряду ДБЖ"), ("UPS hardware fault", "Апаратний збій ДБЖ"),
        ],
    ];

    static readonly (string En, string Uk)[][] Faults =
    [
        [
            ("Inverter overload", "Перевантаження інвертора"), ("Inverter over temperature", "Перегрів інвертора"),
            ("Inverter short circuit", "Коротке замикання інвертора"), ("Inverter output fault", "Збій виходу інвертора"),
            ("LLC output error", "Помилка виходу LLC"), ("Bus over voltage", "Зависока напруга шини"),
            ("Bus low voltage", "Занизька напруга шини"), ("Inverter overcurrent", "Завеликий струм інвертора"),
            ("Input overcurrent", "Завеликий вхідний струм"), ("Battery voltage high", "Зависока напруга батареї"),
            ("Battery voltage low", "Занизька напруга батареї"), ("Main relay failure", "Збій головного реле"),
            ("Grid relay failure", "Збій реле мережі"), ("Calibration fail", "Збій калібрування"),
            ("Auxiliary battery malfunction", "Несправність допоміжної батареї"), ("Fan error", "Помилка вентилятора"),
        ],
        [
            ("Multihost error", "Помилка кількох ведучих"), ("Phase loss", "Втрата фази"),
            ("Multi-machine communication abnormal", "Збій зв'язку між станціями"),
            ("Multi-machine synchronization abnormal", "Збій синхронізації станцій"),
            ("Multi-machine configuration abnormal", "Збій налаштування станцій"),
            ("Generator voltage abnormal", "Неправильна напруга генератора"), ("System initialization failure", "Збій запуску системи"),
            ("Parallel relay failure", "Збій паралельного реле"), ("Grid input overcurrent", "Завеликий струм від мережі"),
            ("System overload", "Перевантаження станції"), ("DC output overload", "Перевантаження виходу DC"),
            ("Inverter low temperature", "Інвертор переохолоджений"),
        ],
        [
            ("PV1 over voltage", "PV1: зависока напруга"), ("PV2 over voltage", "PV2: зависока напруга"), ("PV3 over voltage", "PV3: зависока напруга"),
            ("PV1 overcurrent", "PV1: завеликий струм"), ("PV2 overcurrent", "PV2: завеликий струм"), ("PV3 overcurrent", "PV3: завеликий струм"),
            ("PV1 over temperature", "PV1: перегрів"), ("PV2 over temperature", "PV2: перегрів"), ("PV3 over temperature", "PV3: перегрів"),
            ("PV precharge fault", "PV: збій попереднього заряду"),
            ("PV1 hardware error", "PV1: апаратна помилка"), ("PV2 hardware error", "PV2: апаратна помилка"), ("PV3 hardware error", "PV3: апаратна помилка"),
            ("PV insulation resistance fault", "PV: порушення ізоляції"),
        ],
        [
            ("PV4 over voltage", "PV4: зависока напруга"), ("PV4 overcurrent", "PV4: завеликий струм"),
            ("PV4 over temperature", "PV4: перегрів"), ("PV4 hardware error", "PV4: апаратна помилка"),
            ("PV1 low temperature", "PV1: переохолодження"), ("PV2 low temperature", "PV2: переохолодження"),
            ("PV3 low temperature", "PV3: переохолодження"), ("PV4 low temperature", "PV4: переохолодження"),
        ],
        [
            ("DC output short circuit", "Коротке замикання виходу DC"), ("DC output voltage high", "Зависока напруга виходу DC"),
            ("DC output current high", "Завеликий струм виходу DC"), ("DC output over temperature", "Перегрів виходу DC"),
            ("DC output failure", "Збій виходу DC"), ("BMS communication failure", "Збій зв'язку з BMS"),
            ("Inverter string communication failure", "Збій зв'язку інверторів"), ("RTC error", "Помилка годинника станції"),
            ("EEPROM error", "Помилка пам'яті станції"), ("BMS system fault", "Збій BMS"),
            ("Controller temperature too high", "Перегрів контролера"), ("Zero drift abnormal", "Збій нуля вимірювань"),
            ("DC output low temperature", "Переохолодження виходу DC"), ("Leakage current fault", "Струм витоку"),
            ("Insulation resistance fault", "Порушення ізоляції"),
        ],
    ];

    /// <summary>Codes of all set bits: warnings from 0, faults from 1000, 16 to a word.</summary>
    public static int[] Decode(int[] block)
    {
        IEnumerable<int> Bits(int at, int words, int first) =>
            from w in Enumerable.Range(0, words) from b in Enumerable.Range(0, 16)
            where (block[at + w] >> b & 1) != 0 select first + w * 16 + b;
        return [.. Bits(WarningsAt, 4, 0), .. Bits(FaultsAt, 6, 1000)];
    }

    public static string Name(int code)
    {
        var table = code < 1000 ? Warnings : Faults;
        int word = code % 1000 / 16, bit = code % 1000 % 16;
        if (word < table.Length && bit < table[word].Length) return Lang.T(table[word][bit].En, table[word][bit].Uk);
        var id = $"{(code < 1000 ? "W" : "F")}{word + 1}.{bit}";
        return Lang.T($"Unknown code {id}", $"Невідомий код {id}");
    }
}

/// <summary>Something worth telling. <paramref name="Reported"/>: the station said it itself; otherwise the widget worked it out.</summary>
public sealed record StationEvent(DateTime At, string Title, string Text, bool Reported, bool Important);

/// <summary>Turns a row of readings into events.</summary>
public sealed class Watcher
{
    const double NoVoltage = 50;
    Status? _last;
    DateTime _lastAt;
    bool _outage, _refusing;
    int _suspicious;

    public List<StationEvent> Next(Status s, DateTime now, bool ownAcSwitch)
    {
        var events = new List<StationEvent>();
        var before = _last;
        var late = before != null && now - _lastAt > TimeSpan.FromSeconds(40)
            ? Lang.T($" Noticed after a break in the connection that began at {_lastAt:HH:mm:ss}.", $" Помічено після обриву зв'язку, що почався о {_lastAt:HH:mm:ss}.") : "";
        void Add(string title, string text, bool reported, bool important = true) => events.Add(new(now, title, text + late, reported, important));

        var volts = s.GridVolts is { } v ? Lang.T($"Mains now: {v:0} V, {s.GridHz:0.0} Hz.", $"Мережа зараз: {v:0} В, {s.GridHz:0.0} Гц.") : "";
        foreach (var code in s.Alarms.Except(before?.Alarms ?? []))
            Add(Alarms.Name(code), Lang.T("Reported by the station. ", "Повідомила станція. ") + volts, true);
        // Without mains a grid warning goes out as well, and "over" would sound like good news.
        foreach (var code in (before?.Alarms ?? []).Except(s.Alarms).Where(c => c >= 16 || !(s.GridVolts < NoVoltage)))
            Add(Lang.T("Over: ", "Минуло: ") + Alarms.Name(code), volts, true, false);

        // Mains lost. With a voltage reading this is certain at once, without it the input power has to stay at zero.
        var charge = s.Charge is { } c ? Lang.T($"Charge {c}%.", $"Заряд {c}%.") : "";
        var idle = s.AcIn == 0 && s.AcOut > 20;
        var dead = s.GridVolts is { } g ? g < NoVoltage : s.AcIn == null ? _outage : idle;
        _suspicious = idle && !(s.GridVolts < NoVoltage) ? _suspicious + 1 : 0;
        if (s.GridVolts == null && dead && _suspicious < 2 && !_outage) dead = false;

        if (before == null) _outage = dead;
        else if (dead && !_outage)
        {
            _outage = true; _refusing = false;
            var last = before.GridVolts is { } was ? Lang.T($" Last voltage seen: {was:0} V.", $" Остання видима напруга: {was:0} В.") : "";
            Add(Lang.T("No mains power", "Немає напруги в мережі"), Lang.T("The station runs on its battery. ", "Станція працює від батареї. ") + charge + last, false);
        }
        else if (!dead && _outage && !idle)
        {
            _outage = false;
            Add(Lang.T("Mains power is back", "Напруга в мережі повернулася"), $"{volts} {charge}".Trim(), false);
        }

        // Voltage is there, but the station does not take it.
        if (!dead && !_outage && s.GridVolts != null && _suspicious == 2 && before != null && !_refusing)
        {
            _refusing = true;
            Add(Lang.T("The station does not take mains power", "Станція не бере напругу з мережі"),
                volts + " " + Lang.T("It runs on its battery. ", "Вона працює від батареї. ") + charge, false);
        }
        else if (_refusing && s.AcIn > 0)
        {
            _refusing = false;
            Add(Lang.T("The station takes mains power again", "Станція знову бере напругу з мережі"), volts, false);
        }

        if (before?.AcOn == true && s.AcOn == false && !ownAcSwitch)
            Add(Lang.T("AC outlets switched off", "Розетки AC вимкнулися"),
                Lang.T("Not by this widget: by the station itself, its button or the phone. ", "Не з віджета: це сама станція, її кнопка або телефон. ") + charge, false);

        _last = s; _lastAt = now;
        return events;
    }
}

/// <summary>The list of events, kept on disk next to the program.</summary>
public sealed class History(bool temporary)
{
    static string PathOf => Path.Combine(AppContext.BaseDirectory, "events.json");
    readonly List<StationEvent> _all = temporary ? [] : Load();

    static List<StationEvent> Load()
    {
        try { return JsonSerializer.Deserialize<List<StationEvent>>(File.ReadAllText(PathOf)) ?? []; }
        catch { return []; }
    }

    public StationEvent[] Newest(int count) { lock (_all) return [.. _all.AsEnumerable().Reverse().Take(count)]; }

    public void Add(StationEvent e)
    {
        lock (_all)
        {
            _all.Add(e);
            if (_all.Count > 300) _all.RemoveRange(0, _all.Count - 300);
            if (temporary) return;
            try { File.WriteAllText(PathOf, JsonSerializer.Serialize(_all)); }
            catch (Exception x) { Log.Write("events: " + x.Message); }
        }
    }
}
