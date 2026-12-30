using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.FlightSimulator.SimConnect;

namespace MsfsProbe;

/// <summary>
/// Connects to MSFS (retrying until it answers), watches the standard variables and the PMDG data, logs every
/// change, and writes a summary on S and at exit.
/// </summary>
internal sealed class Probe(ProbeOptions options, PmdgLayout? layout, ProbeLog log) : IDisposable
{
    // SimConnect ids (any value; each kind has its own range).
    private const uint FirstVarId = 1;
    private const uint TitleId = 900;
    private const uint AircraftLoadedStateId = 901;
    private const uint PauseEventId = 910;
    private const uint SimEventId = 911;
    private const uint AircraftLoadedEventId = 912;
    private const uint PmdgClientDataId = 1;
    private const uint FirstChunkId = 1000;
    private const uint FirstSendEventId = 2000;
    private const uint FirstWatchEventId = 3000;
    private const uint WatchGroupId = 1;
    /// <summary>THIRD_PARTY_EVENT_ID_MIN in the PMDG SDK: PMDG event ids start here.</summary>
    private const long PmdgThirdPartyEventIdMin = 0x00011000;

    /// <summary>PMDG click parameter (MOUSE_FLAG_LEFTSINGLE in the PMDG SDK), the default for EVT_ events.</summary>
    private const uint PmdgLeftClick = 0x20000000;

    private const int RetryMs = 5000;
    private const int NoPmdgDataHintMs = 15000;
    private const int PmdgRequestRepeatMs = 10000;

    private readonly EventWaitHandle _messageReady = new(false, EventResetMode.AutoReset);
    private readonly List<SimVarSpec> _vars = [.. WatchedVars.Defaults, .. options.ExtraVars.Select(v => new SimVarSpec(v.Name, v.Units))];
    private readonly Dictionary<uint, string> _sentPackets = [];
    private readonly Dictionary<uint, Action> _onPacketFailed = [];
    private readonly List<string> _failures = [];
    private readonly List<(string Label, string SimEvent, uint Param, Id Id)> _sendEvents = [];
    private readonly List<(string Label, string SimEvent)> _watchEvents = [];
    /// <summary>PMDG event id -> its EVT_ name (from the header), to name ROTOR_BRAKE clicks.</summary>
    private readonly Dictionary<long, string> _pmdgEventNames = [];

    private TrackedValue[] _varValues = [];
    private SimConnect? _sc;
    private bool _open;
    private long _openMs;
    private string _title = "";
    private bool _pmdgHintShown;

    // PMDG data.
    private List<(int Offset, int Size)> _chunks = [];
    private bool[] _chunkReceived = [];
    private bool[] _chunkFailed = [];
    private byte[] _pmdg = [];
    private long? _firstPmdgMs;
    private long _lastPmdgRequestMs;
    private System.Text.StringBuilder? _note;
    private int _pmdgUpdates;
    private bool _pmdgSnapshotWritten;
    private TrackedValue[] _fieldValues = [];
    private readonly Dictionary<int, string> _fieldText = [];
    private (int First, int Last)[] _fieldChunks = [];
    private readonly SortedDictionary<int, TrackedValue> _rawWords = [];

    public void Run(CancellationToken stop)
    {
        PrepareTracking();
        long nextAttemptMs = 0;
        while (!stop.IsCancellationRequested)
        {
            if (_sc is null)
            {
                if (log.NowMs >= nextAttemptMs)
                {
                    TryConnect();
                    nextAttemptMs = log.NowMs + RetryMs;
                }
                if (_sc is null)
                {
                    if (HandleKeys(stop))
                        break;
                    Thread.Sleep(100);
                    continue;
                }
            }

            if (_messageReady.WaitOne(50))
            {
                try
                {
                    _sc.ReceiveMessage();
                }
                catch (COMException ex)
                {
                    log.Write($"Connection lost ({ex.Message}). Retrying every {RetryMs / 1000} s.");
                    Disconnect();
                    continue;
                }
            }

            var now = log.NowMs;
            foreach (var v in _varValues)
                v.Flush(now, log, options.FloatIntervalMs);
            foreach (var v in _fieldValues)
                v.Flush(now, log, options.FloatIntervalMs);
            foreach (var v in _rawWords.Values)
                v.Flush(now, log, options.FloatIntervalMs);

            if (_open && _firstPmdgMs is null && !_pmdgHintShown && now - _openMs > NoPmdgDataHintMs)
            {
                _pmdgHintShown = true;
                log.Write($"No PMDG data after {NoPmdgDataHintMs / 1000} s. Is the PMDG 737 loaded, and is " +
                          "EnableDataBroadcast=1 under [SDK] in 737NG3_Options.ini (see README)? Still asking every " +
                          $"{PmdgRequestRepeatMs / 1000} s.");
            }
            if (_open && _firstPmdgMs is null && now - _lastPmdgRequestMs >= PmdgRequestRepeatMs)
            {
                try
                {
                    RequestPmdgData();
                }
                catch (COMException ex)
                {
                    log.Write($"Asking for PMDG data failed ({ex.Message}).");
                }
            }

            if (HandleKeys(stop))
                break;
        }
        WriteSummary();
    }

    private void PrepareTracking()
    {
        _varValues = [.. _vars.Select(v => new TrackedValue(v.Name, v.Discrete))];

        _chunks = ClientDataChunks.Split(layout?.Size ?? options.PmdgRawSize / 64 * 64);
        _chunkReceived = new bool[_chunks.Count];
        _chunkFailed = new bool[_chunks.Count];
        _pmdg = new byte[_chunks.Count == 0 ? 0 : _chunks[^1].Offset + _chunks[^1].Size];

        if (layout is not null)
        {
            _fieldValues = [.. layout.Fields.Select(f => new TrackedValue(f.Name, f.Discrete))];
            _fieldChunks = [.. layout.Fields.Select(f => (ChunkAt(f.Offset), ChunkAt(f.Offset + f.Size - 1)))];
            log.Write($"PMDG header: {layout.StructName}, {layout.Fields.Count} values, {layout.Size} bytes " +
                      $"(pack {layout.Pack}), {layout.Defines.Count} numeric defines.");
        }
        else
        {
            log.Write($"No --pmdg-header: PMDG data logged as raw 4-byte words ({_pmdg.Length} bytes).");
        }

        foreach (var (name, param) in options.SendEvents)
        {
            var id = (Id)(FirstSendEventId + (uint)_sendEvents.Count);
            if (layout is not null && layout.Defines.TryGetValue(name, out var pmdgId))
                _sendEvents.Add(($"{name} (PMDG #{pmdgId})", "#" + pmdgId.ToString(CultureInfo.InvariantCulture), param ?? PmdgLeftClick, id));
            else if (name.StartsWith("EVT_", StringComparison.Ordinal))
                log.Write($"--send-event {name}: not in the PMDG header (pass --pmdg-header); skipped.");
            else
                _sendEvents.Add((name, name, param ?? 0, id));
        }

        foreach (var name in WatchedEvents.Defaults)
            _watchEvents.Add((name, name));
        if (layout is not null)
        {
            foreach (var (name, value) in layout.Defines.Where(d => d.Key.StartsWith("EVT_", StringComparison.Ordinal)))
            {
                _pmdgEventNames.TryAdd(value, name);
                if (name.Contains("TRIM", StringComparison.Ordinal))
                    _watchEvents.Add(($"{name} (PMDG #{value})", "#" + value.ToString(CultureInfo.InvariantCulture)));
            }
        }
        foreach (var name in options.WatchEvents)
        {
            if (layout is not null && layout.Defines.TryGetValue(name, out var pmdgId))
                _watchEvents.Add(($"{name} (PMDG #{pmdgId})", "#" + pmdgId.ToString(CultureInfo.InvariantCulture)));
            else if (name.StartsWith("EVT_", StringComparison.Ordinal))
                log.Write($"--watch-event {name}: not in the PMDG header (pass --pmdg-header); skipped.");
            else
                _watchEvents.Add((name, name));
        }
        log.Write($"Watching {_watchEvents.Count} events: {string.Join(", ", _watchEvents.Select(e => e.Label))}.");
    }

    private int ChunkAt(int offset) => _chunks.FindIndex(c => offset >= c.Offset && offset < c.Offset + c.Size);

    private void TryConnect()
    {
        try
        {
            _sc = new SimConnect("ACL-SIM-2 MSFS probe", IntPtr.Zero, 0, _messageReady, 0);
        }
        catch (COMException ex)
        {
            log.Write($"MSFS not reachable (0x{ex.HResult:X8}). Is MSFS running (remote: the SimConnect.xml listener and " +
                      $"the firewall, see README)? Retrying every {RetryMs / 1000} s; Q quits.");
            _sc = null;
            return;
        }

        _sc.OnRecvOpen += OnOpen;
        _sc.OnRecvQuit += (_, _) =>
        {
            log.Write("MSFS closed the connection.");
            Disconnect();
        };
        _sc.OnRecvException += OnException;
        _sc.OnRecvSimobjectData += OnSimObjectData;
        _sc.OnRecvClientData += OnClientData;
        _sc.OnRecvEvent += OnEvent;
        _sc.OnRecvEventFilename += (_, data) => log.Write($"Aircraft loaded: {data.szFileName}");
        _sc.OnRecvSystemState += (_, data) =>
        {
            if (data.dwRequestID == AircraftLoadedStateId)
                log.Write($"Aircraft: {data.szString}");
        };
    }

    private void Disconnect()
    {
        try
        {
            _sc?.Dispose();
        }
        catch
        {
        }
        _sc = null;
        _open = false;
    }

    private void OnOpen(SimConnect sc, SIMCONNECT_RECV_OPEN data)
    {
        _open = true;
        _openMs = log.NowMs;
        log.Write($"Connected to {data.szApplicationName} {data.dwApplicationVersionMajor}.{data.dwApplicationVersionMinor} " +
                  $"build {data.dwApplicationBuildMajor}.{data.dwApplicationBuildMinor}, " +
                  $"SimConnect {data.dwSimConnectVersionMajor}.{data.dwSimConnectVersionMinor}.");

        Send($"request {nameof(SimConnect.RequestSystemState)} AircraftLoaded",
            () => sc.RequestSystemState((Id)AircraftLoadedStateId, "AircraftLoaded"));
        Send("subscribe Pause_EX1", () => sc.SubscribeToSystemEvent((Id)PauseEventId, "Pause_EX1"));
        Send("subscribe Sim", () => sc.SubscribeToSystemEvent((Id)SimEventId, "Sim"));
        Send("subscribe AircraftLoaded", () => sc.SubscribeToSystemEvent((Id)AircraftLoadedEventId, "AircraftLoaded"));

        Send("define TITLE", () => sc.AddToDataDefinition((Id)TitleId, "TITLE", null, SIMCONNECT_DATATYPE.STRING256, 0, SimConnect.SIMCONNECT_UNUSED));
        sc.RegisterDataDefineStruct<TitleString>((Id)TitleId);
        Send("request TITLE", () => sc.RequestDataOnSimObject((Id)TitleId, (Id)TitleId, SimConnect.SIMCONNECT_OBJECT_ID_USER,
            SIMCONNECT_PERIOD.SECOND, SIMCONNECT_DATA_REQUEST_FLAG.CHANGED, 0, 0, 0));

        for (var i = 0; i < _vars.Count; i++)
        {
            var v = _vars[i];
            var id = (Id)(FirstVarId + (uint)i);
            Send($"define {v.Name} ({v.Units})",
                () => sc.AddToDataDefinition(id, v.Name, v.Units, SIMCONNECT_DATATYPE.FLOAT64, 0, SimConnect.SIMCONNECT_UNUSED));
            sc.RegisterDataDefineStruct<SingleDouble>(id);
            Send($"request {v.Name}", () => sc.RequestDataOnSimObject(id, id, SimConnect.SIMCONNECT_OBJECT_ID_USER,
                SIMCONNECT_PERIOD.SIM_FRAME, SIMCONNECT_DATA_REQUEST_FLAG.CHANGED, 0, 0, 0));
        }

        Send($"map client data {options.PmdgArea}", () => sc.MapClientDataNameToID(options.PmdgArea, (Id)PmdgClientDataId));
        for (var i = 0; i < _chunks.Count; i++)
        {
            var (offset, size) = _chunks[i];
            var id = (Id)(FirstChunkId + (uint)i);
            var chunk = i;
            Send($"define PMDG bytes {offset}..{offset + size - 1}",
                () => sc.AddToClientDataDefinition(id, (uint)offset, (uint)size, 0, SimConnect.SIMCONNECT_UNUSED),
                () => _chunkFailed[chunk] = true);
            ClientDataChunks.Register(sc, id, size);
        }
        RequestPmdgData();

        foreach (var e in _sendEvents)
            Send($"map event {e.Label}", () => sc.MapClientEventToSimEvent(e.Id, e.SimEvent));

        // Watched events: not maskable, so the probe only observes them (they still reach MSFS and the aircraft).
        for (var i = 0; i < _watchEvents.Count; i++)
        {
            var (label, simEvent) = _watchEvents[i];
            var id = (Id)(FirstWatchEventId + (uint)i);
            Send($"map watched event {label}", () => sc.MapClientEventToSimEvent(id, simEvent));
            Send($"watch event {label}", () => sc.AddClientEventToNotificationGroup((Id)WatchGroupId, id, false));
        }
        if (_watchEvents.Count > 0)
            Send("watch group priority", () => sc.SetNotificationGroupPriority((Id)WatchGroupId, (uint)GroupPriority.Highest));
    }

    /// <summary>
    /// Asks for every PMDG chunk (again: a request made before the aircraft created its data area may never deliver,
    /// so the loop repeats it until data arrives).
    /// </summary>
    private void RequestPmdgData()
    {
        _lastPmdgRequestMs = log.NowMs;
        for (var i = 0; i < _chunks.Count; i++)
        {
            var (offset, size) = _chunks[i];
            var id = (Id)(FirstChunkId + (uint)i);
            var chunk = i;
            Send($"request PMDG bytes {offset}..{offset + size - 1}",
                () => _sc!.RequestClientData((Id)PmdgClientDataId, id, id, SIMCONNECT_CLIENT_DATA_PERIOD.ON_SET,
                    SIMCONNECT_CLIENT_DATA_REQUEST_FLAG.CHANGED, 0, 0, 0),
                () => _chunkFailed[chunk] = true);
        }
    }

    /// <summary>Makes one SimConnect call and remembers its packet id, so a later exception can name it.</summary>
    private void Send(string what, Action call, Action? onFailed = null)
    {
        call();
        var packetId = _sc!.GetLastSentPacketID();
        _sentPackets[packetId] = what;
        if (onFailed is not null)
            _onPacketFailed[packetId] = onFailed;
    }

    private void OnException(SimConnect sc, SIMCONNECT_RECV_EXCEPTION data)
    {
        var what = _sentPackets.GetValueOrDefault(data.dwSendID, $"packet {data.dwSendID}");
        var line = $"SimConnect error {(SIMCONNECT_EXCEPTION)data.dwException} on {what}";
        _failures.Add(line);
        log.Write(line);
        if (_onPacketFailed.TryGetValue(data.dwSendID, out var failed))
            failed();
    }

    private void OnSimObjectData(SimConnect sc, SIMCONNECT_RECV_SIMOBJECT_DATA data)
    {
        if (data.dwRequestID == TitleId)
        {
            var title = ((TitleString)data.dwData[0]).Value ?? "";
            if (title != _title)
            {
                log.Write($"Aircraft title: {title}");
                _title = title;
            }
            return;
        }
        var index = (int)(data.dwRequestID - FirstVarId);
        if (index >= 0 && index < _varValues.Length)
            _varValues[index].Observe(((SingleDouble)data.dwData[0]).Value, log.NowMs, log, options.FloatIntervalMs);
    }

    private void OnEvent(SimConnect sc, SIMCONNECT_RECV_EVENT data)
    {
        switch (data.uEventID)
        {
            case PauseEventId:
                log.Write($"Pause_EX1 = {data.dwData} (0 running, 1 full pause, 4 active pause, 8 sim paused)");
                break;
            case SimEventId:
                log.Write($"Sim = {data.dwData} (1 running, 0 stopped)");
                break;
            case var id when id >= FirstWatchEventId && id < FirstWatchEventId + _watchEvents.Count:
                LogWatchedEvent(_watchEvents[(int)(id - FirstWatchEventId)].Label, data.dwData);
                break;
        }
    }

    private void LogWatchedEvent(string label, uint param)
    {
        var text = $"EVENT {label} param {param} (0x{param:X8})";
        if (label == "ROTOR_BRAKE")
        {
            var (pmdgEvent, action) = WatchedEvents.DecodeRotorBrake(param, PmdgThirdPartyEventIdMin);
            var name = _pmdgEventNames.GetValueOrDefault(pmdgEvent, $"PMDG #{pmdgEvent}");
            text += $" = {name}, mouse action {action}";
        }
        log.Write(text);
    }

    private void OnClientData(SimConnect sc, SIMCONNECT_RECV_CLIENT_DATA data)
    {
        var chunk = (int)(data.dwRequestID - FirstChunkId);
        if (chunk < 0 || chunk >= _chunks.Count || ClientDataChunks.BytesOf(data.dwData[0]) is not { } bytes)
            return;
        var now = log.NowMs;
        if (_firstPmdgMs is null)
        {
            _firstPmdgMs = now;
            log.Write($"PMDG data arriving from {options.PmdgArea}.");
        }
        _pmdgUpdates++;
        var (offset, size) = _chunks[chunk];
        var before = _chunkReceived[chunk] ? _pmdg[offset..(offset + size)] : null;
        Array.Copy(bytes, 0, _pmdg, offset, size);
        _chunkReceived[chunk] = true;

        if (layout is null)
            ObserveRawWords(offset, size, before, now);
        else
            ObserveFields(chunk, now);
    }

    private void ObserveFields(int chunk, long now)
    {
        if (!_pmdgSnapshotWritten && Enumerable.Range(0, _chunks.Count).All(i => _chunkReceived[i] || _chunkFailed[i]))
        {
            _pmdgSnapshotWritten = true;
            log.WriteBlock("PMDG snapshot (first full read)", layout!.Fields.Select((f, i) => FieldReadable(i)
                ? $"{f.Offset,5}  {f.Name,-44} {FieldDisplay(i)}"
                : $"{f.Offset,5}  {f.Name,-44} (not received)"));
        }

        for (var i = 0; i < _fieldValues.Length; i++)
        {
            var (first, last) = _fieldChunks[i];
            if (chunk < first || chunk > last || !FieldReadable(i))
                continue;
            var field = layout!.Fields[i];
            if (field.Kind == PmdgFieldKind.Text)
            {
                var text = field.ReadText(_pmdg);
                var old = _fieldText.GetValueOrDefault(i);
                if (old != text)
                {
                    if (old is not null)
                        log.Write($"{field.Name} \"{old}\" -> \"{text}\"");
                    _fieldText[i] = text;
                    _fieldValues[i].Observe(_fieldValues[i].Updates + 1, now, log, options.FloatIntervalMs, logInitial: false);
                }
                continue;
            }
            // Starting values are in the snapshot, not logged one by one.
            _fieldValues[i].Observe(field.ReadNumber(_pmdg), now, log, options.FloatIntervalMs, logInitial: false);
        }
    }

    private bool FieldReadable(int i)
    {
        var (first, last) = _fieldChunks[i];
        for (var c = first; c <= last; c++)
        {
            if (c < 0 || !_chunkReceived[c])
                return false;
        }
        return true;
    }

    private string FieldDisplay(int i)
    {
        var field = layout!.Fields[i];
        return field.Kind == PmdgFieldKind.Text ? $"\"{field.ReadText(_pmdg)}\"" : TrackedValue.FormatNumber(field.ReadNumber(_pmdg));
    }

    private void ObserveRawWords(int offset, int size, byte[]? before, long now)
    {
        if (before is null)
        {
            log.WriteBlock($"PMDG raw bytes {offset}..{offset + size - 1}", HexLines(offset, size));
            return;
        }
        for (var w = 0; w + 4 <= size; w += 4)
        {
            if (before.AsSpan(w, 4).SequenceEqual(_pmdg.AsSpan(offset + w, 4)))
                continue;
            if (!_rawWords.TryGetValue(offset + w, out var word))
            {
                word = new TrackedValue($"raw +{offset + w} (0x{offset + w:X4})", false, FormatWord);
                _rawWords[offset + w] = word;
                word.Observe(BitConverter.ToUInt32(before, w), now, log, options.FloatIntervalMs, logInitial: false);
            }
            word.Observe(BitConverter.ToUInt32(_pmdg, offset + w), now, log, options.FloatIntervalMs);
        }
    }

    private IEnumerable<string> HexLines(int offset, int size)
    {
        for (var line = offset; line < offset + size; line += 16)
        {
            var count = Math.Min(16, offset + size - line);
            yield return $"{line,5} 0x{line:X4}  {Convert.ToHexString(_pmdg, line, count)}";
        }
    }

    private static string FormatWord(double value)
    {
        var u = (uint)value;
        var b = BitConverter.GetBytes(u);
        return $"0x{u:X8}(i{(int)u} f{BitConverter.UInt32BitsToSingle(u):G5} b{b[0]},{b[1]},{b[2]},{b[3]})";
    }

    /// <returns>True to quit.</returns>
    private bool HandleKeys(CancellationToken stop)
    {
        if (Console.IsInputRedirected)
            return stop.IsCancellationRequested;
        while (Console.KeyAvailable)
        {
            var key = Console.ReadKey(intercept: true);
            if (_note is not null)
            {
                // Typing a note: read key by key so SimConnect messages keep being handled meanwhile.
                EditNote(key);
                continue;
            }
            switch (char.ToUpperInvariant(key.KeyChar))
            {
                case 'Q':
                    return true;
                case 'S':
                    WriteSummary();
                    break;
                case 'M':
                    _note = new();
                    log.PauseConsole();
                    Console.Write("Note for the log (Enter saves, Esc cancels): ");
                    break;
                case 'E':
                    SendEvents();
                    break;
            }
        }
        return stop.IsCancellationRequested;
    }

    private void EditNote(ConsoleKeyInfo key)
    {
        switch (key.Key)
        {
            case ConsoleKey.Enter:
                var note = _note!.ToString();
                _note = null;
                Console.WriteLine();
                log.ResumeConsole();
                log.Write($"---- NOTE: {note} ----");
                break;
            case ConsoleKey.Escape:
                _note = null;
                Console.WriteLine(" (cancelled)");
                log.ResumeConsole();
                break;
            case ConsoleKey.Backspace:
                if (_note!.Length > 0)
                {
                    _note.Length--;
                    Console.Write("\b \b");
                }
                break;
            default:
                if (!char.IsControl(key.KeyChar))
                {
                    _note!.Append(key.KeyChar);
                    Console.Write(key.KeyChar);
                }
                break;
        }
    }

    private void SendEvents()
    {
        if (_sc is null || !_open)
        {
            log.Write("Not connected: no event sent.");
            return;
        }
        if (_sendEvents.Count == 0)
            log.Write("No --send-event given.");
        foreach (var e in _sendEvents)
        {
            Send($"transmit {e.Label}", () => _sc.TransmitClientEvent(SimConnect.SIMCONNECT_OBJECT_ID_USER, e.Id, e.Param,
                GroupPriority.Highest, SIMCONNECT_EVENT_FLAG.GROUPID_IS_PRIORITY));
            log.Write($"Sent {e.Label} param 0x{e.Param:X8}.");
        }
    }

    private void WriteSummary()
    {
        var lines = new List<string> { $"Aircraft title: {_title}", "", "Standard variables (interval = time between updates while changing):" };
        lines.AddRange(_varValues.Select((v, i) => v.SummaryLine(_vars[i].Replaces.Length > 0 ? "<- " + _vars[i].Replaces : null)));

        lines.Add("");
        if (_firstPmdgMs is null)
        {
            lines.Add($"PMDG data: none received from {options.PmdgArea}.");
        }
        else
        {
            var received = _chunkReceived.Count(r => r);
            var failed = _chunkFailed.Count(f => f);
            lines.Add($"PMDG data: {_pmdgUpdates} chunk updates, {received}/{_chunks.Count} chunks received" +
                      (failed > 0 ? $", {failed} refused (beyond the end of the area?)" : "") + ".");
            if (layout is not null)
            {
                var changed = _fieldValues.Where(v => v.Changes > 0).ToList();
                lines.Add($"PMDG values that changed ({changed.Count} of {_fieldValues.Length}):");
                lines.AddRange(changed.Select(v => v.SummaryLine()));
            }
            else
            {
                lines.Add($"PMDG raw words that changed ({_rawWords.Count}):");
                lines.AddRange(_rawWords.Values.Select(v => v.SummaryLine()));
            }
        }

        if (_failures.Count > 0)
        {
            lines.Add("");
            lines.Add("SimConnect errors:");
            lines.AddRange(_failures);
        }
        log.WriteBlock("Summary", lines);
    }

    public void Dispose()
    {
        Disconnect();
        _messageReady.Dispose();
    }
}
