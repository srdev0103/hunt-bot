using System.Diagnostics;
using System.Globalization;
using System.Text;
using LineageClassicHunter.Abstractions.MemoryInspection;

namespace LineageClassicHunter.MemoryLab;

/// <summary>
/// Command interpreter for MemoryLab. Every command is read-only with respect to the target process.
/// </summary>
internal sealed class MemoryLabShell : IDisposable
{
    private const int DefaultListLimit = 20;

    private readonly IProcessMemoryProvider _provider;
    private readonly IMemoryScanner _scanner;
    private readonly TextWriter _out;
    private readonly Lock _cancelLock = new();
    private IProcessMemory? _memory;
    private MemoryScanResult? _scan;
    private (ulong Address, byte[] Data)? _snapshot;
    private CancellationTokenSource? _commandCancellation;

    public MemoryLabShell(IProcessMemoryProvider provider, IMemoryScanner scanner, TextWriter output)
    {
        _provider = provider;
        _scanner = scanner;
        _out = output;
    }

    public string Prompt => _memory is null ? "memlab> " : $"memlab[{_memory.ProcessId}]> ";

    /// <summary>Runs one command line. Returns false when the user asked to exit.</summary>
    public bool Execute(string line)
    {
        // Piped/scripted input may start with a UTF-8 byte-order mark.
        var tokens = Tokenize(line.Replace("﻿", string.Empty, StringComparison.Ordinal));
        if (tokens.Count == 0)
        {
            return true;
        }

        var command = tokens[0].ToLowerInvariant();
        var args = tokens.Skip(1).ToArray();
        if (command is "exit" or "quit")
        {
            return false;
        }

        using var cancellation = new CancellationTokenSource();
        lock (_cancelLock)
        {
            _commandCancellation = cancellation;
        }

        try
        {
            Dispatch(command, args, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            _out.WriteLine("Cancelled.");
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException)
        {
            _out.WriteLine($"Error: {ex.Message}");
        }
        finally
        {
            lock (_cancelLock)
            {
                _commandCancellation = null;
            }
        }

        return true;
    }

    /// <summary>Cancels the running command. Returns true if one was running.</summary>
    public bool CancelCurrentCommand()
    {
        lock (_cancelLock)
        {
            if (_commandCancellation is null)
            {
                return false;
            }

            _commandCancellation.Cancel();
            return true;
        }
    }

    public void Dispose() => _memory?.Dispose();

    private void Dispatch(string command, string[] args, CancellationToken token)
    {
        switch (command)
        {
            case "help": Help(); break;
            case "ps": ListProcesses(args); break;
            case "attach": Attach(args); break;
            case "detach": Detach(); break;
            case "info": Info(); break;
            case "modules": Modules(args); break;
            case "regions": Regions(args); break;
            case "read": Read(args); break;
            case "dump": Dump(args); break;
            case "path": ExplainPath(args); break;
            case "scan": FirstScan(args, token); break;
            case "next": NextScan(args, token); break;
            case "results": Results(args); break;
            case "pattern": Pattern(args, token); break;
            case "pointers": Pointers(args, token); break;
            case "array": ArrayDump(args); break;
            case "snap": Snap(args); break;
            case "diff": Diff(); break;
            case "watch": Watch(args, token); break;
            default: _out.WriteLine($"Unknown command '{command}'. Type 'help'."); break;
        }
    }

    private void Help() => _out.WriteLine("""
        Process
          ps [name]                         list processes (optionally filtered by name)
          attach <pid|name>                 open a read-only session
          detach | info                     close the session | session summary
        Layout
          modules [filter]                  loaded modules (base, size)
          regions [all|private|image|mapped] committed regions (default: readable)
        Reading                             <target> = hex address or pointer path, e.g. Game.exe+1A2B3C,10,4
          read <target> <type> [len]        types: byte i16 u16 i32 u32 i64 u64 f32 f64 ptr str wstr
          dump <target> [len=256]           hex + ASCII dump
          path <pointer path>               resolve a pointer chain, showing each hop
          watch <target> <type> [ms=500]    print the value whenever it changes (Ctrl+C stops)
        Analytics
          scan <type> <value>               first scan. types: byte i16 i32 i64 f32 f64
          next <eq|ne|gt|lt|changed|unchanged|inc|dec> [value]   narrow the results
          results [n=20]                    candidates with current values
          pattern <aa bb ?? cc ...> [@module]  signature (AOB) scan
          pointers <target> [maxOffset=1000] [static]  who points at this structure?
          snap <target> <len> / diff        snapshot a block, then show which bytes changed
          array <target> <count> [ptr|inline] [stride] [slots=8]
                                            walk a table (e.g. the monster list): each element's address
                                            and its first int32/float slots, to spot ID/X/Y/HP offsets
        exit
        """);

    private void ListProcesses(string[] args)
    {
        var filter = args.Length > 0 ? args[0] : null;
        foreach (var process in Process.GetProcesses().OrderBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase))
        {
            using (process)
            {
                if (filter is null || process.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase))
                {
                    _out.WriteLine($"{process.Id,8}  {process.ProcessName}");
                }
            }
        }
    }

    private void Attach(string[] args)
    {
        Require(args, 1, "attach <pid|name>");
        if (!int.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var processId))
        {
            var name = args[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? args[0][..^4] : args[0];
            var matches = Process.GetProcessesByName(name);
            try
            {
                if (matches.Length != 1)
                {
                    _out.WriteLine(matches.Length == 0
                        ? $"No process named '{name}'."
                        : $"{matches.Length} processes named '{name}': {string.Join(", ", matches.Select(p => p.Id))}. Attach by PID.");
                    return;
                }

                processId = matches[0].Id;
            }
            finally
            {
                foreach (var match in matches)
                {
                    match.Dispose();
                }
            }
        }

        var result = _provider.Open(processId);
        if (result.Status != MemoryOpenStatus.Opened || result.Memory is null)
        {
            _out.WriteLine($"Cannot attach: {result.Status}. {result.Detail}");
            return;
        }

        Detach();
        _memory = result.Memory;
        _out.WriteLine($"Attached to {processId} ({_memory.Bitness}, {_memory.PointerSize}-byte pointers, {_memory.GetModules().Count} modules).");
    }

    private void Detach()
    {
        _memory?.Dispose();
        _memory = null;
        _scan = null;
        _snapshot = null;
    }

    private void Info()
    {
        var memory = Memory();
        var regions = memory.GetRegions();
        var readable = regions.Where(r => r.IsReadable).ToArray();
        _out.WriteLine($"PID {memory.ProcessId}  {memory.Bitness}  alive={memory.IsAlive}");
        _out.WriteLine($"Modules: {memory.GetModules().Count}");
        _out.WriteLine($"Committed regions: {regions.Count} ({Mb(regions.Sum(r => (double)r.Size))})  readable: {readable.Length} ({Mb(readable.Sum(r => (double)r.Size))})");
        foreach (var group in readable.GroupBy(r => r.Type))
        {
            _out.WriteLine($"  {group.Key,-8} {group.Count(),6} regions  {Mb(group.Sum(r => (double)r.Size)),12}  writable {Mb(group.Where(r => r.IsWritable).Sum(r => (double)r.Size))}");
        }

        if (_scan is not null)
        {
            _out.WriteLine($"Current scan: {_scan.Count} {_scan.ValueType} candidates");
        }
    }

    private void Modules(string[] args)
    {
        var filter = args.Length > 0 ? args[0] : null;
        foreach (var module in Memory().GetModules().Where(m => filter is null || m.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
        {
            _out.WriteLine($"{module.BaseAddress,16:X}  {module.Size,10:X}  {module.Name}");
        }
    }

    private void Regions(string[] args)
    {
        var mode = args.Length > 0 ? args[0].ToLowerInvariant() : "readable";
        var memory = Memory();
        var regions = memory.GetRegions().Where(r => mode switch
        {
            "all" => true,
            "private" => r.IsReadable && r.Type == MemoryRegionType.Private,
            "image" => r.IsReadable && r.Type == MemoryRegionType.Image,
            "mapped" => r.IsReadable && r.Type == MemoryRegionType.Mapped,
            _ => r.IsReadable,
        }).ToArray();

        foreach (var region in regions.Take(500))
        {
            _out.WriteLine($"{region.BaseAddress,16:X}  {region.Size,12:X}  {region.Type,-8} {region.Protection,-30} {memory.DescribeAddress(region.BaseAddress)}");
        }

        _out.WriteLine(regions.Length > 500 ? $"... {regions.Length} regions (first 500 shown)" : $"{regions.Length} regions");
    }

    private void Read(string[] args)
    {
        Require(args, 2, "read <target> <type> [len]");
        var memory = Memory();
        var address = ResolveTarget(memory, args[0]);
        var length = args.Length > 2 ? ParseInt(args[2]) : 32;
        _out.WriteLine($"{memory.DescribeAddress(address)} = {ReadValue(memory, address, args[1], length)}");
    }

    private void Dump(string[] args)
    {
        Require(args, 1, "dump <target> [len]");
        var memory = Memory();
        var address = ResolveTarget(memory, args[0]);
        var length = Math.Clamp(args.Length > 1 ? ParseInt(args[1]) : 256, 1, 64 * 1024);
        var data = new byte[length];
        var status = memory.Read(address, data, out var read);
        if (read <= 0)
        {
            _out.WriteLine($"Unreadable ({status}).");
            return;
        }

        for (var offset = 0; offset < read; offset += 16)
        {
            var row = data.AsSpan(offset, Math.Min(16, read - offset));
            var hex = string.Join(' ', row.ToArray().Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
            var ascii = new string(row.ToArray().Select(b => b is >= 32 and < 127 ? (char)b : '.').ToArray());
            _out.WriteLine($"{address + (ulong)offset,16:X}  +{offset,-5:X}  {hex,-47}  {ascii}");
        }
    }

    private void ExplainPath(string[] args)
    {
        Require(args, 1, "path <pointer path>");
        var memory = Memory();
        var path = PointerPath.Parse(string.Join(' ', args));
        var resolution = memory.Resolve(path);
        _out.WriteLine($"Path: {path}");
        var start = path.ModuleName is null ? "absolute" : $"{path.ModuleName} base + 0x{path.BaseOffset:X}";
        _out.WriteLine($"  start: {start}");
        foreach (var (hop, index) in resolution.Hops.Select((h, i) => (h, i + 1)))
        {
            var value = hop.Value is { } v ? $"0x{v:X}" : "<unreadable>";
            _out.WriteLine($"  hop {index}: [0x{hop.Address:X}] = {value}  {(hop.Offset < 0 ? "-" : "+")} 0x{Math.Abs(hop.Offset):X}");
        }

        _out.WriteLine(resolution.Succeeded
            ? $"  => 0x{resolution.Address:X} ({memory.DescribeAddress(resolution.Address)})"
            : $"  => failed: {resolution.Error}");
    }

    private void FirstScan(string[] args, CancellationToken token)
    {
        Require(args, 2, "scan <type> <value>");
        var memory = Memory();
        var type = ParseScanType(args[0]);
        var value = ParseScanValue(args[1]);
        _out.WriteLine("Scanning... (Ctrl+C to cancel)");
        _scan = _scanner.FirstScan(memory, type, value, cancellationToken: token);
        ReportScan();
    }

    private void NextScan(string[] args, CancellationToken token)
    {
        Require(args, 1, "next <comparison> [value]");
        var memory = Memory();
        var previous = _scan ?? throw new InvalidOperationException("Run 'scan' first.");
        var comparison = args[0].ToLowerInvariant() switch
        {
            "eq" or "=" => ScanComparison.Equal,
            "ne" or "!=" => ScanComparison.NotEqual,
            "gt" or ">" => ScanComparison.GreaterThan,
            "lt" or "<" => ScanComparison.LessThan,
            "changed" => ScanComparison.Changed,
            "unchanged" => ScanComparison.Unchanged,
            "inc" or "increased" => ScanComparison.Increased,
            "dec" or "decreased" => ScanComparison.Decreased,
            _ => throw new FormatException($"Unknown comparison '{args[0]}'."),
        };
        ScanValue? value = args.Length > 1 ? ParseScanValue(args[1]) : null;
        _scan = _scanner.NextScan(memory, previous, comparison, value, cancellationToken: token);
        ReportScan();
    }

    private void ReportScan()
    {
        var scan = _scan!;
        _out.WriteLine($"{scan.Count:N0} candidate(s){(scan.IsTruncated ? " (truncated)" : string.Empty)} in {scan.Elapsed.TotalMilliseconds:N0} ms; {Mb(scan.BytesScanned)} read from {scan.RegionsScanned} region(s).");
        if (scan.Count is > 0 and <= DefaultListLimit)
        {
            Results([]);
        }
    }

    private void Results(string[] args)
    {
        var memory = Memory();
        var scan = _scan ?? throw new InvalidOperationException("Run 'scan' first.");
        var limit = args.Length > 0 ? ParseInt(args[0]) : DefaultListLimit;
        var typeName = scan.ValueType switch
        {
            ScanValueType.Byte => "byte",
            ScanValueType.Int16 => "i16",
            ScanValueType.Int32 => "i32",
            ScanValueType.Int64 => "i64",
            ScanValueType.Float => "f32",
            _ => "f64",
        };

        foreach (var address in scan.Addresses.Take(limit))
        {
            _out.WriteLine($"{address,16:X}  {ReadValue(memory, address, typeName, 0),-20} {memory.DescribeAddress(address)}");
        }

        if (scan.Count > limit)
        {
            _out.WriteLine($"... {scan.Count - limit:N0} more");
        }
    }

    private void Pattern(string[] args, CancellationToken token)
    {
        Require(args, 1, "pattern <bytes> [@module]");
        var module = args.LastOrDefault(a => a.StartsWith('@'))?[1..];
        var pattern = BytePattern.Parse(string.Join(' ', args.Where(a => !a.StartsWith('@'))));
        var memory = Memory();
        var matches = _scanner.FindPattern(memory, pattern, module, cancellationToken: token);
        foreach (var address in matches)
        {
            _out.WriteLine($"{address,16:X}  {memory.DescribeAddress(address)}");
        }

        _out.WriteLine($"{matches.Count} match(es) for {pattern}");
    }

    private void Pointers(string[] args, CancellationToken token)
    {
        Require(args, 1, "pointers <target> [maxOffset] [static]");
        var memory = Memory();
        var target = ResolveTarget(memory, args[0]);
        var maxOffset = args.Length > 1 && !args[1].Equals("static", StringComparison.OrdinalIgnoreCase) ? (int)ParseHex(args[1]) : 0x1000;
        var staticOnly = args.Any(a => a.Equals("static", StringComparison.OrdinalIgnoreCase));
        _out.WriteLine($"Searching pointers to [0x{target:X} - 0x{maxOffset:X}, 0x{target:X}]...");
        var candidates = _scanner.FindPointersTo(memory, target, maxOffset, staticOnly, cancellationToken: token);
        foreach (var candidate in candidates.Take(50))
        {
            var where = candidate.IsStatic ? $"{candidate.ModuleName}+0x{candidate.ModuleOffset:X}" : $"0x{candidate.Address:X}";
            _out.WriteLine($"{where,-40} -> 0x{candidate.PointerValue:X} + 0x{candidate.Offset:X}");
        }

        _out.WriteLine($"{candidates.Count} candidate(s); static ones are the best chain bases.");
    }

    private void ArrayDump(string[] args)
    {
        Require(args, 2, "array <target> <count> [ptr|inline] [stride] [slots]");
        var memory = Memory();
        var table = ResolveTarget(memory, args[0]);
        var count = Math.Clamp(ParseInt(args[1]), 1, 1000);
        var inline = args.Length > 2 && args[2].Equals("inline", StringComparison.OrdinalIgnoreCase);
        var stride = args.Length > 3 ? (int)ParseHex(args[3]) : memory.PointerSize;
        var slots = Math.Clamp(args.Length > 4 ? ParseInt(args[4]) : 8, 1, 32);
        if (inline && args.Length <= 3)
        {
            throw new ArgumentException("The inline layout needs the structure size as stride (hex).");
        }

        var header = string.Join(' ', Enumerable.Range(0, slots).Select(s => $"+{s * 4:X2}".PadLeft(11)));
        _out.WriteLine($"  #  {"element",-18} {header}");
        for (var i = 0; i < count; i++)
        {
            var entry = table + (ulong)(i * stride);
            ulong element;
            if (inline)
            {
                element = entry;
            }
            else if (!memory.TryReadPointer(entry, out element) || element == 0)
            {
                _out.WriteLine($"{i,3}  {(element == 0 ? "null" : "<unreadable>"),-18}");
                continue;
            }

            var data = new byte[slots * 4];
            memory.Read(element, data, out var read);
            var values = Enumerable.Range(0, slots).Select(s =>
            {
                if ((s * 4) + 4 > read)
                {
                    return "??".PadLeft(11);
                }

                var integer = BitConverter.ToInt32(data, s * 4);
                var single = BitConverter.ToSingle(data, s * 4);
                // Show plausible floats as floats (coordinates are often float), everything else as int32.
                var text = float.IsFinite(single) && Math.Abs(single) is > 0.001f and < 1e7f && integer is > 0x0100_0000 or < -0x0100_0000
                    ? single.ToString("0.###", CultureInfo.InvariantCulture) + "f"
                    : integer.ToString(CultureInfo.InvariantCulture);
                return text.PadLeft(11);
            });
            _out.WriteLine($"{i,3}  {element,-18:X} {string.Join(' ', values)}");
        }
    }

    private void Snap(string[] args)
    {
        Require(args, 2, "snap <target> <len>");
        var memory = Memory();
        var address = ResolveTarget(memory, args[0]);
        var data = new byte[Math.Clamp(ParseInt(args[1]), 1, 64 * 1024)];
        memory.Read(address, data, out var read);
        _snapshot = (address, data[..Math.Max(read, 0)]);
        _out.WriteLine($"Snapshot: {read} byte(s) at 0x{address:X}. Change something in the target, then run 'diff'.");
    }

    private void Diff()
    {
        var memory = Memory();
        var (address, before) = _snapshot ?? throw new InvalidOperationException("Run 'snap' first.");
        var after = new byte[before.Length];
        memory.Read(address, after, out var read);
        var changed = 0;
        for (var offset = 0; offset + 4 <= Math.Min(read, before.Length); offset += 4)
        {
            var oldBytes = before.AsSpan(offset, 4);
            var newBytes = after.AsSpan(offset, 4);
            if (oldBytes.SequenceEqual(newBytes))
            {
                continue;
            }

            changed++;
            var oldInt = BitConverter.ToInt32(oldBytes);
            var newInt = BitConverter.ToInt32(newBytes);
            var oldFloat = BitConverter.ToSingle(oldBytes);
            var newFloat = BitConverter.ToSingle(newBytes);
            _out.WriteLine($"+0x{offset,-5:X} i32 {oldInt,12} -> {newInt,-12} f32 {oldFloat,12:G6} -> {newFloat:G6}");
        }

        _out.WriteLine($"{changed} changed 4-byte slot(s) of {before.Length / 4}. Offsets are relative to 0x{address:X}.");
        _snapshot = (address, after[..Math.Max(read, 0)]);
    }

    private void Watch(string[] args, CancellationToken token)
    {
        Require(args, 2, "watch <target> <type> [ms]");
        var memory = Memory();
        var interval = args.Length > 2 ? ParseInt(args[2]) : 500;
        string? last = null;
        _out.WriteLine("Watching (Ctrl+C to stop)...");
        while (!token.IsCancellationRequested)
        {
            var address = ResolveTarget(memory, args[0]); // Re-resolve: pointer chains can move.
            var value = ReadValue(memory, address, args[1], 32);
            if (value != last)
            {
                _out.WriteLine($"{DateTime.Now:HH:mm:ss.fff}  {memory.DescribeAddress(address)} = {value}");
                last = value;
            }

            token.WaitHandle.WaitOne(interval);
        }
    }

    private static string ReadValue(IProcessMemory memory, ulong address, string type, int length)
    {
        string Fmt<T>(bool ok, T value) => ok ? string.Format(CultureInfo.InvariantCulture, "{0}", value) : "<unreadable>";
        switch (type.ToLowerInvariant())
        {
            case "byte": { var ok = memory.TryRead<byte>(address, out var v); return Fmt(ok, v); }
            case "i16": { var ok = memory.TryRead<short>(address, out var v); return Fmt(ok, v); }
            case "u16": { var ok = memory.TryRead<ushort>(address, out var v); return Fmt(ok, v); }
            case "i32": { var ok = memory.TryRead<int>(address, out var v); return Fmt(ok, v); }
            case "u32": { var ok = memory.TryRead<uint>(address, out var v); return Fmt(ok, v); }
            case "i64": { var ok = memory.TryRead<long>(address, out var v); return Fmt(ok, v); }
            case "u64": { var ok = memory.TryRead<ulong>(address, out var v); return Fmt(ok, v); }
            case "f32": { var ok = memory.TryRead<float>(address, out var v); return Fmt(ok, v); }
            case "f64": { var ok = memory.TryRead<double>(address, out var v); return Fmt(ok, v); }
            case "ptr": { var ok = memory.TryReadPointer(address, out var v); return ok ? $"0x{v:X} ({memory.DescribeAddress(v)})" : "<unreadable>"; }
            case "str":
            case "wstr":
            {
                var wide = type.Equals("wstr", StringComparison.OrdinalIgnoreCase);
                var buffer = new byte[Math.Clamp(length, 1, 4096) * (wide ? 2 : 1)];
                memory.Read(address, buffer, out var read);
                if (read <= 0)
                {
                    return "<unreadable>";
                }

                var text = wide ? Encoding.Unicode.GetString(buffer, 0, read & ~1) : Encoding.UTF8.GetString(buffer, 0, read);
                var end = text.IndexOf('\0', StringComparison.Ordinal);
                return '"' + (end >= 0 ? text[..end] : text) + '"';
            }

            default:
                throw new FormatException($"Unknown type '{type}'.");
        }
    }

    private static ulong ResolveTarget(IProcessMemory memory, string text)
    {
        var path = PointerPath.Parse(text);
        var resolution = memory.Resolve(path);
        return resolution.Succeeded ? resolution.Address : throw new InvalidOperationException(resolution.Error);
    }

    private static ScanValueType ParseScanType(string text) => text.ToLowerInvariant() switch
    {
        "byte" => ScanValueType.Byte,
        "i16" => ScanValueType.Int16,
        "i32" => ScanValueType.Int32,
        "i64" => ScanValueType.Int64,
        "f32" => ScanValueType.Float,
        "f64" => ScanValueType.Double,
        _ => throw new FormatException($"Unknown scan type '{text}' (byte i16 i32 i64 f32 f64)."),
    };

    private IProcessMemory Memory()
    {
        if (_memory is null)
        {
            throw new InvalidOperationException("Not attached. Use 'attach <pid|name>'.");
        }

        if (!_memory.IsAlive)
        {
            Detach();
            throw new InvalidOperationException("The process has exited; session closed.");
        }

        return _memory;
    }

    private static void Require(string[] args, int count, string usage)
    {
        if (args.Length < count)
        {
            throw new ArgumentException($"Usage: {usage}");
        }
    }

    private static int ParseInt(string text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : throw new FormatException($"'{text}' is not a number.");

    private static ScanValue ParseScanValue(string text) =>
        ScanValue.TryParse(text, out var value) ? value : throw new FormatException($"'{text}' is not a number.");

    private static ulong ParseHex(string text)
    {
        var digits = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text;
        return ulong.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value) ? value : throw new FormatException($"'{text}' is not hexadecimal.");
    }

    private static string Mb(double bytes) => $"{bytes / (1024 * 1024):N1} MB";

    /// <summary>Splits on spaces but keeps "quoted strings" together.</summary>
    private static List<string> Tokenize(string line)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        foreach (var c in line)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }
}
