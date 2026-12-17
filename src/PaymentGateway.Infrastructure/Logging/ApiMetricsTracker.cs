using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Infrastructure.Logging;

/// <summary>
/// Thread-safe, low-cardinality API HTTP performance telemetry tracker and OpenTelemetry Meter source.
/// Caps distinct tracked route templates at 256 to eliminate high-cardinality label growth.
/// </summary>
public sealed class ApiMetricsTracker : IApiMetricsTracker, IDisposable
{
    public const string HttpMeterName = "PaymentGateway.Http";
    private const int MaxEndpointBuckets = 256;

    private readonly Meter _meter;
    private readonly Counter<long> _requestCounter;
    private readonly Counter<long> _errorCounter;
    private readonly Counter<long> _slowCounter;
    private readonly Histogram<double> _durationHistogram;

    private readonly ObservabilityOptions _options;
    private readonly DateTimeOffset _collectedSinceUtc = DateTimeOffset.UtcNow;
    private readonly ConcurrentDictionary<(string Method, string Route), EndpointAccumulator> _endpoints = new();
    private readonly GlobalAccumulator _global = new();

    public ApiMetricsTracker(IOptions<ObservabilityOptions> options)
    {
        _options = options.Value;
        _meter = new Meter(HttpMeterName, "1.0.0");
        _requestCounter = _meter.CreateCounter<long>("payment_gateway.http.requests", description: "Total HTTP requests processed.");
        _errorCounter = _meter.CreateCounter<long>("payment_gateway.http.errors", description: "Total HTTP 5xx or unhandled server errors.");
        _slowCounter = _meter.CreateCounter<long>("payment_gateway.http.slow_requests", description: "Total slow HTTP requests exceeding configured threshold.");
        _durationHistogram = _meter.CreateHistogram<double>("payment_gateway.http.duration_ms", unit: "ms", description: "HTTP request duration in milliseconds.");
    }

    public void RecordRequest(string method, string routeTemplate, int statusCode, double durationMs, bool isError)
    {
        var normalizedMethod = string.IsNullOrWhiteSpace(method) ? "GET" : method.Trim().ToUpperInvariant();
        var normalizedRoute = string.IsNullOrWhiteSpace(routeTemplate) ? "/unmatched" : routeTemplate.Trim();
        var clampedDuration = Math.Max(0d, durationMs);
        var threshold = Math.Max(10d, _options.SlowRequestThresholdMs);
        var isSlow = clampedDuration >= threshold;
        var isServerError = isError || statusCode >= 500;

        var statusClass = statusCode switch
        {
            >= 200 and < 300 => "2xx",
            >= 300 and < 400 => "3xx",
            >= 400 and < 500 => "4xx",
            _ => "5xx"
        };

        KeyValuePair<string, object?>[] tags =
        [
            new("http.request.method", normalizedMethod),
            new("http.route", normalizedRoute),
            new("http.response.status_class", statusClass)
        ];

        _requestCounter.Add(1, tags);
        _durationHistogram.Record(clampedDuration, tags);
        if (isSlow)
        {
            _slowCounter.Add(1, tags);
        }
        if (isServerError)
        {
            _errorCounter.Add(1, tags);
        }

        _global.Record(statusCode, clampedDuration, isSlow, isServerError);

        if (_endpoints.Count < MaxEndpointBuckets || _endpoints.ContainsKey((normalizedMethod, normalizedRoute)))
        {
            var bucket = _endpoints.GetOrAdd(
                (normalizedMethod, normalizedRoute),
                _ => new EndpointAccumulator(normalizedMethod, normalizedRoute));
            bucket.Record(clampedDuration, isSlow, isServerError);
        }
    }

    public AdminApiPerformanceDto GetSnapshot()
    {
        var snapshot = _global.Snapshot();
        var endpoints = _endpoints.Values
            .Select(e => e.ToDto())
            .OrderByDescending(e => e.RequestCount)
            .ThenByDescending(e => e.AvgDurationMs)
            .Take(40)
            .ToArray();

        return new AdminApiPerformanceDto(
            _collectedSinceUtc,
            Math.Max(10d, _options.SlowRequestThresholdMs),
            snapshot.TotalRequests,
            snapshot.ErrorCount,
            snapshot.SlowCount,
            snapshot.AvgDurationMs,
            snapshot.P95DurationMs,
            snapshot.MaxDurationMs,
            new AdminStatusDistributionDto(
                snapshot.Status2xx,
                snapshot.Status3xx,
                snapshot.Status4xx,
                snapshot.Status5xx),
            endpoints);
    }

    public void Dispose() => _meter.Dispose();

    private struct TagList
    {
        private readonly List<KeyValuePair<string, object?>> _items = [];
        public TagList() { }
        public void Add(string key, object? value) => _items.Add(new KeyValuePair<string, object?>(key, value));
        public static implicit operator KeyValuePair<string, object?>[](TagList list) => list._items.ToArray();
    }

    private sealed class GlobalAccumulator
    {
        private readonly Lock _lock = new();
        private long _total;
        private long _errors;
        private long _slow;
        private long _s2xx;
        private long _s3xx;
        private long _s4xx;
        private long _s5xx;
        private double _sumMs;
        private double _maxMs;
        private readonly double[] _recentSamples = new double[256];
        private int _sampleCursor;
        private int _sampleCount;

        public void Record(int statusCode, double durationMs, bool isSlow, bool isError)
        {
            lock (_lock)
            {
                _total++;
                if (isError) _errors++;
                if (isSlow) _slow++;
                switch (statusCode)
                {
                    case >= 200 and < 300: _s2xx++; break;
                    case >= 300 and < 400: _s3xx++; break;
                    case >= 400 and < 500: _s4xx++; break;
                    default: _s5xx++; break;
                }
                _sumMs += durationMs;
                if (durationMs > _maxMs) _maxMs = durationMs;
                _recentSamples[_sampleCursor] = durationMs;
                _sampleCursor = (_sampleCursor + 1) % _recentSamples.Length;
                if (_sampleCount < _recentSamples.Length) _sampleCount++;
            }
        }

        public (long TotalRequests, long ErrorCount, long SlowCount, long Status2xx, long Status3xx, long Status4xx, long Status5xx, double AvgDurationMs, double P95DurationMs, double MaxDurationMs) Snapshot()
        {
            lock (_lock)
            {
                var avg = _total > 0 ? Math.Round(_sumMs / _total, 2) : 0d;
                var p95 = ComputePercentile(_recentSamples, _sampleCount, 0.95);
                return (_total, _errors, _slow, _s2xx, _s3xx, _s4xx, _s5xx, avg, p95, Math.Round(_maxMs, 2));
            }
        }
    }

    private sealed class EndpointAccumulator(string method, string route)
    {
        private readonly Lock _lock = new();
        private long _count;
        private long _errors;
        private long _slow;
        private double _sumMs;
        private double _maxMs;
        private readonly double[] _recentSamples = new double[128];
        private int _cursor;
        private int _sampleCount;

        public void Record(double durationMs, bool isSlow, bool isError)
        {
            lock (_lock)
            {
                _count++;
                if (isError) _errors++;
                if (isSlow) _slow++;
                _sumMs += durationMs;
                if (durationMs > _maxMs) _maxMs = durationMs;
                _recentSamples[_cursor] = durationMs;
                _cursor = (_cursor + 1) % _recentSamples.Length;
                if (_sampleCount < _recentSamples.Length) _sampleCount++;
            }
        }

        public AdminEndpointPerformanceDto ToDto()
        {
            lock (_lock)
            {
                var avg = _count > 0 ? Math.Round(_sumMs / _count, 2) : 0d;
                var p95 = ComputePercentile(_recentSamples, _sampleCount, 0.95);
                return new AdminEndpointPerformanceDto(
                    method,
                    route,
                    _count,
                    _errors,
                    _slow,
                    avg,
                    p95,
                    Math.Round(_maxMs, 2));
            }
        }
    }

    private static double ComputePercentile(double[] buffer, int count, double percentile)
    {
        if (count == 0) return 0d;
        var sorted = new double[count];
        Array.Copy(buffer, sorted, count);
        Array.Sort(sorted);
        var idx = (int)Math.Ceiling(percentile * count) - 1;
        idx = Math.Clamp(idx, 0, count - 1);
        return Math.Round(sorted[idx], 2);
    }
}
