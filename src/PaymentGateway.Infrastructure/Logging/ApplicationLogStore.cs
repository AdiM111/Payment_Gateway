using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Application.Validators;

namespace PaymentGateway.Infrastructure.Logging;

/// <summary>
/// Thread-safe bounded ring buffer and local rolling-NDJSON reader for sanitized application logs.
/// Reads recent entries safely without ever accessing raw secrets or modifying audit tables.
/// </summary>
public sealed class ApplicationLogStore : IApplicationLogStore
{
    private readonly ConcurrentQueue<AdminApplicationLogEntryDto> _entries = new();
    private readonly ConcurrentDictionary<string, byte> _seenIds = new(StringComparer.Ordinal);
    private readonly int _maxEntries;
    private readonly ObservabilityOptions _options;

    public ApplicationLogStore(IOptions<ObservabilityOptions> options)
    {
        _options = options.Value;
        _maxEntries = Math.Clamp(_options.MaxBufferedLogEntries, 100, 10_000);
    }

    public void Add(AdminApplicationLogEntryDto entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!_seenIds.TryAdd(entry.Id, 0))
        {
            return;
        }

        _entries.Enqueue(entry);
        while (_entries.Count > _maxEntries && _entries.TryDequeue(out var evicted))
        {
            _seenIds.TryRemove(evicted.Id, out _);
        }
    }

    public PagedResult<AdminApplicationLogEntryDto> Query(AdminListApplicationLogsQuery query)
    {
        var pageSize = Math.Clamp(query.PageSize, 1, PageRequestValidator.MaxPageSize);
        var offset = DecodeOffsetCursor(query.Cursor);

        IEnumerable<AdminApplicationLogEntryDto> merged = MergeWithLocalRollingFiles();

        if (!string.IsNullOrWhiteSpace(query.Level))
        {
            var level = query.Level.Trim();
            merged = merged.Where(e => string.Equals(e.Level, level, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(query.CorrelationId))
        {
            var corr = query.CorrelationId.Trim();
            merged = merged.Where(e =>
                !string.IsNullOrWhiteSpace(e.CorrelationId) &&
                e.CorrelationId.Contains(corr, StringComparison.OrdinalIgnoreCase));
        }

        if (query.FromUtc.HasValue)
        {
            var from = query.FromUtc.Value;
            merged = merged.Where(e => e.TimestampUtc >= from);
        }

        if (query.ToUtc.HasValue)
        {
            var to = query.ToUtc.Value;
            merged = merged.Where(e => e.TimestampUtc <= to);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            merged = merged.Where(e =>
                e.Message.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                e.Category.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                e.Application.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (e.CorrelationId != null && e.CorrelationId.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                (e.ExceptionSummary != null && e.ExceptionSummary.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        var ascending = string.Equals(query.SortDirection, "asc", StringComparison.OrdinalIgnoreCase);
        var ordered = (ascending
                ? merged.OrderBy(e => e.TimestampUtc).ThenBy(e => e.Id, StringComparer.Ordinal)
                : merged.OrderByDescending(e => e.TimestampUtc).ThenByDescending(e => e.Id, StringComparer.Ordinal))
            .Skip(offset)
            .Take(pageSize + 1)
            .ToList();

        var hasMore = ordered.Count > pageSize;
        var items = hasMore ? ordered.Take(pageSize).ToArray() : ordered.ToArray();
        var nextCursor = hasMore ? EncodeOffsetCursor(offset + pageSize) : null;

        return new PagedResult<AdminApplicationLogEntryDto>(items, pageSize, nextCursor, hasMore);
    }

    public (int RecentErrors, int RecentWarnings) CountRecentSeverities(DateTimeOffset sinceUtc)
    {
        var items = MergeWithLocalRollingFiles()
            .Where(e => e.TimestampUtc >= sinceUtc)
            .ToList();

        var errors = items.Count(e =>
            string.Equals(e.Level, "Error", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(e.Level, "Critical", StringComparison.OrdinalIgnoreCase));
        var warnings = items.Count(e =>
            string.Equals(e.Level, "Warning", StringComparison.OrdinalIgnoreCase));

        return (errors, warnings);
    }

    private IReadOnlyCollection<AdminApplicationLogEntryDto> MergeWithLocalRollingFiles()
    {
        var map = new Dictionary<string, AdminApplicationLogEntryDto>(StringComparer.Ordinal);
        foreach (var buffered in _entries)
        {
            map[buffered.Id] = buffered;
        }

        if (!_options.EnableFileLogging || string.IsNullOrWhiteSpace(_options.LogDirectory))
        {
            return map.Values;
        }

        try
        {
            var dir = Path.IsPathRooted(_options.LogDirectory)
                ? _options.LogDirectory
                : Path.Combine(Directory.GetCurrentDirectory(), _options.LogDirectory);

            if (!Directory.Exists(dir))
            {
                return map.Values;
            }

            var files = Directory.GetFiles(dir, "*.ndjson")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Take(4);

            foreach (var file in files)
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var fileLines = new List<string>();
                while (reader.ReadLine() is { } line)
                {
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        fileLines.Add(line);
                    }
                }

                // Read most recent tail lines cleanly without unbounded memory
                foreach (var line in fileLines.TakeLast(250))
                {
                    if (TryParseCompactJsonLine(line, out var parsed) && parsed is not null)
                    {
                        map.TryAdd(parsed.Id, parsed);
                    }
                }
            }
        }
        catch
        {
            // Never fail Admin monitoring endpoint if local log file is locked or rotating
        }

        return map.Values;
    }

    private static bool TryParseCompactJsonLine(string line, out AdminApplicationLogEntryDto? entry)
    {
        entry = null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("@t", out var tsEl) ||
                !DateTimeOffset.TryParse(tsEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ts))
            {
                return false;
            }

            var level = root.TryGetProperty("@l", out var lvlEl) ? NormalizeLevel(lvlEl.GetString()) : "Information";
            var msg = root.TryGetProperty("@mt", out var mtEl) ? (mtEl.GetString() ?? string.Empty) : string.Empty;
            if (root.TryGetProperty("@m", out var mEl) && !string.IsNullOrWhiteSpace(mEl.GetString()))
            {
                msg = mEl.GetString()!;
            }

            var app = root.TryGetProperty("Application", out var appEl) ? (appEl.GetString() ?? "PaymentGateway") : "PaymentGateway";
            var env = root.TryGetProperty("Environment", out var envEl) ? (envEl.GetString() ?? "Unknown") : "Unknown";
            var corr = root.TryGetProperty("CorrelationId", out var corrEl) ? corrEl.GetString() : null;
            var category = root.TryGetProperty("SourceContext", out var scEl) ? (scEl.GetString() ?? "Application") : "Application";
            var exceptionSummary = root.TryGetProperty("@x", out var exEl)
                ? DiagnosticSanitizer.SanitizeText(exEl.GetString(), 400)
                : null;

            var sanitizedMsg = DiagnosticSanitizer.SanitizeText(msg, 500) ?? "(empty)";
            var deterministicId = $"f_{ts.UtcTicks}_{Math.Abs(StringComparer.Ordinal.GetHashCode($"{app}|{level}|{corr}|{sanitizedMsg}"))}";

            entry = new AdminApplicationLogEntryDto(
                deterministicId,
                ts.ToUniversalTime(),
                level,
                app,
                env,
                DiagnosticSanitizer.SanitizeText(corr, 64),
                ShortCategory(category),
                sanitizedMsg,
                exceptionSummary);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static string NormalizeLevel(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "verbose" or "trace" => "Trace",
        "debug" => "Debug",
        "warning" or "warn" => "Warning",
        "error" => "Error",
        "fatal" or "critical" => "Critical",
        _ => "Information"
    };

    internal static string ShortCategory(string? category)
    {
        if (string.IsNullOrWhiteSpace(category)) return "Application";
        var idx = category.LastIndexOf('.');
        return idx >= 0 && idx < category.Length - 1 ? category[(idx + 1)..] : category;
    }

    private static string EncodeOffsetCursor(int offset) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"log|{offset}"));

    private static int DecodeOffsetCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor)) return 0;
        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            var parts = decoded.Split('|');
            if (parts.Length == 2 && parts[0] == "log" && int.TryParse(parts[1], out var offset) && offset >= 0)
            {
                return offset;
            }
        }
        catch
        {
            // Fallback cleanly
        }
        return 0;
    }
}
