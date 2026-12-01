using System.Buffers;
using System.Diagnostics;
using LineageClassicHunter.Abstractions.MemoryInspection;

namespace LineageClassicHunter.MemoryInspection.Scanning;

/// <summary>
/// Default <see cref="IMemoryScanner"/>. Reads memory in large chunks (one ReadProcessMemory call per chunk,
/// not per value) and compares values in-process. Read-only.
/// </summary>
internal sealed class MemoryScanner : IMemoryScanner
{
    private const int ChunkSize = 1 << 20;        // 1 MiB per read when sweeping regions.
    private const int RescanWindowSize = 1 << 16; // 64 KiB per read when re-checking candidates.

    public MemoryScanResult FirstScan(
        IProcessMemory memory,
        ScanValueType type,
        ScanValue value,
        MemoryScanOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(memory);
        options ??= new MemoryScanOptions();

        var stopwatch = Stopwatch.StartNew();
        var size = ScanValueCodec.GetSize(type);
        var step = options.Aligned ? size : 1;
        var addresses = new List<ulong>();
        var raws = new List<ulong>();
        var truncated = false;
        var regionsScanned = 0;
        ulong bytesScanned = 0;

        var buffer = ArrayPool<byte>.Shared.Rent(ChunkSize + size);
        try
        {
            foreach (var (start, length) in SelectRanges(memory.GetRegions(), options))
            {
                regionsScanned++;
                for (ulong offset = 0; offset < length && !truncated; offset += ChunkSize)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var chunkStart = start + offset;
                    // Read size-1 extra bytes so a value straddling the chunk boundary is still seen.
                    var toRead = (int)Math.Min((ulong)ChunkSize + (ulong)size - 1, length - offset);
                    memory.Read(chunkStart, buffer.AsSpan(0, toRead), out var read);
                    if (read <= 0)
                    {
                        continue;
                    }

                    bytesScanned += (ulong)Math.Min(read, ChunkSize);
                    var firstIndex = FirstAlignedIndex(chunkStart, step);
                    for (var i = firstIndex; i + size <= read && i < ChunkSize; i += step)
                    {
                        var raw = ScanValueCodec.ReadRaw(buffer.AsSpan(i, size), size);
                        if (!ScanValueCodec.Matches(type, raw, ScanComparison.Equal, value, 0, options.FloatTolerance))
                        {
                            continue;
                        }

                        if (addresses.Count >= options.MaxResults)
                        {
                            truncated = true;
                            break;
                        }

                        addresses.Add(chunkStart + (ulong)i);
                        raws.Add(raw);
                    }
                }

                if (truncated)
                {
                    break;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return new MemoryScanResult
        {
            ValueType = type,
            Addresses = addresses,
            RawValues = raws,
            IsTruncated = truncated,
            RegionsScanned = regionsScanned,
            BytesScanned = bytesScanned,
            Elapsed = stopwatch.Elapsed,
        };
    }

    public MemoryScanResult NextScan(
        IProcessMemory memory,
        MemoryScanResult previous,
        ScanComparison comparison,
        ScanValue? value = null,
        MemoryScanOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(previous);
        if (ScanValueCodec.RequiresValue(comparison) && value is null)
        {
            throw new ArgumentException($"A value is required for {comparison}.", nameof(value));
        }

        options ??= new MemoryScanOptions();
        var stopwatch = Stopwatch.StartNew();
        var type = previous.ValueType;
        var size = ScanValueCodec.GetSize(type);
        var target = value ?? default; // Unused by the relative comparisons that allow no value.
        var regions = memory.GetRegions().Where(r => r.IsReadable).ToArray();
        var addresses = new List<ulong>();
        var raws = new List<ulong>();
        ulong bytesScanned = 0;
        Span<byte> single = stackalloc byte[8];

        var buffer = ArrayPool<byte>.Shared.Rent(RescanWindowSize);
        try
        {
            var i = 0;
            while (i < previous.Addresses.Count)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var windowStart = previous.Addresses[i];
                var region = FindRegion(regions, windowStart);
                if (region is null)
                {
                    i++; // The memory was freed since the last scan.
                    continue;
                }

                // Never read past the region end: a read crossing into unmapped memory may fail entirely.
                var windowLength = (int)Math.Min((ulong)RescanWindowSize, region.EndAddress - windowStart);
                memory.Read(windowStart, buffer.AsSpan(0, windowLength), out var read);
                bytesScanned += (ulong)Math.Max(read, 0);
                var windowEnd = windowStart + (ulong)Math.Max(read, 0);

                var consumedAny = false;
                while (i < previous.Addresses.Count && previous.Addresses[i] + (ulong)size <= windowEnd)
                {
                    var address = previous.Addresses[i];
                    var raw = ScanValueCodec.ReadRaw(buffer.AsSpan((int)(address - windowStart), size), size);
                    Keep(address, raw, previous.RawValues[i]);
                    i++;
                    consumedAny = true;
                }

                if (!consumedAny)
                {
                    // Fall back to a single-value read for this candidate.
                    var address = previous.Addresses[i];
                    if (memory.Read(address, single[..size], out var singleRead) == MemoryReadStatus.Success && singleRead == size)
                    {
                        Keep(address, ScanValueCodec.ReadRaw(single, size), previous.RawValues[i]);
                    }

                    i++;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return new MemoryScanResult
        {
            ValueType = type,
            Addresses = addresses,
            RawValues = raws,
            IsTruncated = previous.IsTruncated,
            RegionsScanned = regions.Length,
            BytesScanned = bytesScanned,
            Elapsed = stopwatch.Elapsed,
        };

        void Keep(ulong address, ulong raw, ulong previousRaw)
        {
            if (ScanValueCodec.Matches(type, raw, comparison, target, previousRaw, options.FloatTolerance))
            {
                addresses.Add(address);
                raws.Add(raw);
            }
        }
    }

    public IReadOnlyList<ulong> FindPattern(
        IProcessMemory memory,
        BytePattern pattern,
        string? moduleName = null,
        MemoryScanOptions? options = null,
        int maxResults = 100,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(pattern);

        IEnumerable<(ulong Start, ulong Length)> ranges;
        if (moduleName is not null)
        {
            var module = memory.GetModules().FirstOrDefault(m =>
                string.Equals(m.Name, moduleName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileNameWithoutExtension(m.Name), moduleName, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"Module '{moduleName}' is not loaded.", nameof(moduleName));
            ranges = ClipToReadable(memory.GetRegions(), module.BaseAddress, module.EndAddress);
        }
        else
        {
            // Signatures usually target code/static data, so include non-writable memory by default.
            ranges = SelectRanges(memory.GetRegions(), options ?? new MemoryScanOptions { WritableOnly = false });
        }

        var anchorIndex = Enumerable.Range(0, pattern.Length).First(i => pattern.Mask[i]);
        var anchor = pattern.Bytes[anchorIndex];
        var results = new List<ulong>();
        var buffer = ArrayPool<byte>.Shared.Rent(ChunkSize + pattern.Length);
        try
        {
            foreach (var (start, length) in ranges)
            {
                for (ulong offset = 0; offset < length; offset += ChunkSize)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var chunkStart = start + offset;
                    var toRead = (int)Math.Min((ulong)ChunkSize + (ulong)pattern.Length - 1, length - offset);
                    memory.Read(chunkStart, buffer.AsSpan(0, toRead), out var read);
                    var data = buffer.AsSpan(0, Math.Max(read, 0));

                    // Jump between occurrences of the first concrete byte instead of testing every position.
                    var position = 0;
                    while (position + pattern.Length <= data.Length && position < ChunkSize)
                    {
                        var next = data[(position + anchorIndex)..].IndexOf(anchor);
                        if (next < 0)
                        {
                            break;
                        }

                        position += next;
                        if (position + pattern.Length > data.Length || position >= ChunkSize)
                        {
                            break;
                        }

                        if (pattern.Matches(data[position..]))
                        {
                            results.Add(chunkStart + (ulong)position);
                            if (results.Count >= maxResults)
                            {
                                return results;
                            }
                        }

                        position++;
                    }
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return results;
    }

    public IReadOnlyList<PointerCandidate> FindPointersTo(
        IProcessMemory memory,
        ulong targetAddress,
        int maxOffset = 0x1000,
        bool staticOnly = false,
        int maxResults = 1000,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentOutOfRangeException.ThrowIfNegative(maxOffset);

        var pointerSize = memory.PointerSize;
        var low = targetAddress > (ulong)maxOffset ? targetAddress - (ulong)maxOffset : 0;
        var modules = memory.GetModules();
        var regions = memory.GetRegions();
        if (staticOnly)
        {
            regions = [.. regions.Where(r => r.Type == MemoryRegionType.Image)];
        }

        var candidates = new List<PointerCandidate>();
        var buffer = ArrayPool<byte>.Shared.Rent(ChunkSize);
        try
        {
            foreach (var (start, length) in SelectRanges(regions, new MemoryScanOptions { IncludeMapped = false, WritableOnly = false }))
            {
                for (ulong offset = 0; offset < length; offset += ChunkSize)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var chunkStart = start + offset;
                    var toRead = (int)Math.Min((ulong)ChunkSize, length - offset);
                    memory.Read(chunkStart, buffer.AsSpan(0, toRead), out var read);

                    for (var i = FirstAlignedIndex(chunkStart, pointerSize); i + pointerSize <= read; i += pointerSize)
                    {
                        var pointer = ScanValueCodec.ReadRaw(buffer.AsSpan(i, pointerSize), pointerSize);
                        if (pointer < low || pointer > targetAddress)
                        {
                            continue;
                        }

                        var address = chunkStart + (ulong)i;
                        var module = modules.FirstOrDefault(m => m.Contains(address));
                        if (staticOnly && module is null)
                        {
                            continue;
                        }

                        candidates.Add(new PointerCandidate(address, pointer, (long)(targetAddress - pointer), module?.Name, module is null ? null : address - module.BaseAddress));
                        if (candidates.Count >= maxResults * 4)
                        {
                            return Rank(candidates, maxResults);
                        }
                    }
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return Rank(candidates, maxResults);
    }

    private static List<PointerCandidate> Rank(List<PointerCandidate> candidates, int maxResults) =>
        [.. candidates.OrderByDescending(c => c.IsStatic).ThenBy(c => c.Offset).ThenBy(c => c.Address).Take(maxResults)];

    /// <summary>Readable regions filtered by options, clipped to the optional address window.</summary>
    internal static IEnumerable<(ulong Start, ulong Length)> SelectRanges(IReadOnlyList<MemoryRegion> regions, MemoryScanOptions options)
    {
        var windowStart = options.StartAddress ?? 0;
        var windowEnd = options.EndAddress ?? ulong.MaxValue;

        foreach (var region in regions)
        {
            if (!region.IsReadable || (options.WritableOnly && !region.IsWritable))
            {
                continue;
            }

            var included = region.Type switch
            {
                MemoryRegionType.Private => options.IncludePrivate,
                MemoryRegionType.Image => options.IncludeImage,
                MemoryRegionType.Mapped => options.IncludeMapped,
                _ => false,
            };
            if (!included)
            {
                continue;
            }

            var start = Math.Max(region.BaseAddress, windowStart);
            var end = Math.Min(region.EndAddress, windowEnd);
            if (end > start)
            {
                yield return (start, end - start);
            }
        }
    }

    private static IEnumerable<(ulong Start, ulong Length)> ClipToReadable(IReadOnlyList<MemoryRegion> regions, ulong start, ulong end) =>
        regions
            .Where(r => r.IsReadable && r.EndAddress > start && r.BaseAddress < end)
            .Select(r => (Math.Max(r.BaseAddress, start), Math.Min(r.EndAddress, end) - Math.Max(r.BaseAddress, start)));

    private static MemoryRegion? FindRegion(MemoryRegion[] regions, ulong address)
    {
        int low = 0, high = regions.Length - 1;
        while (low <= high)
        {
            var mid = low + ((high - low) / 2);
            var region = regions[mid];
            if (address < region.BaseAddress)
            {
                high = mid - 1;
            }
            else if (address >= region.EndAddress)
            {
                low = mid + 1;
            }
            else
            {
                return region;
            }
        }

        return null;
    }

    private static int FirstAlignedIndex(ulong chunkStart, int alignment)
    {
        var remainder = (int)(chunkStart % (ulong)alignment);
        return remainder == 0 ? 0 : alignment - remainder;
    }
}
