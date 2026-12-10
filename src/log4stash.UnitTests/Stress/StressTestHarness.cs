using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using log4net.Core;
using log4stash.Authentication;
using log4stash.Bulk;
using log4stash.Configuration;
using log4stash.ElasticClient;
using log4stash.ErrorHandling;
using log4stash.Extensions;
using log4stash.FileAccess;
using log4stash.LogEvent;
using log4stash.Timing;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace log4stash.UnitTests.Stress
{
    internal static class StressScale
    {
        public static int Multiplier
        {
            get
            {
                var raw = Environment.GetEnvironmentVariable("STRESS_MULTIPLIER");
                if (int.TryParse(raw, out var parsed) && parsed >= 1)
                {
                    return parsed;
                }

                return 1;
            }
        }
    }

    internal readonly struct FaultDecision
    {
        public static FaultDecision None => default;

        public bool IsFault { get; }
        public Exception Exception { get; }
        public HttpResponseMessage Response { get; }

        private FaultDecision(bool isFault, Exception exception, HttpResponseMessage response)
        {
            IsFault = isFault;
            Exception = exception;
            Response = response;
        }

        public static FaultDecision Throw(Exception exception) => new FaultDecision(true, exception, null);

        public static FaultDecision Return(HttpResponseMessage response) => new FaultDecision(true, null, response);
    }

    internal sealed class StressHandlerOptions
    {
        public int LatencyMs { get; set; }
        public bool YieldAsync { get; set; } = true;
        public TaskCompletionSource<bool> Gate { get; set; }
        public bool GateAppliesToSync { get; set; }
        public Action OnGateEntered { get; set; }
        public Action OnRequestFinally { get; set; }
        public Func<int, FaultDecision> FaultSelector { get; set; }
    }

    internal sealed class StressMetricsSink
    {
        private int _totalRequests;
        private int _currentInFlight;
        private int _peakInFlight;
        private int _totalDocuments;
        private int _malformedLines;
        private int _failedRequests;
        private int _timedOutRequests;
        private int _minBatchSize = int.MaxValue;
        private int _maxBatchSize;
        private int _requestSeq;
        private int _handlersCreated;
        private int _handlersDisposed;

        public int TotalRequests => Volatile.Read(ref _totalRequests);
        public int CurrentInFlight => Volatile.Read(ref _currentInFlight);
        public int PeakInFlight => Volatile.Read(ref _peakInFlight);
        public int TotalDocuments => Volatile.Read(ref _totalDocuments);
        public int MalformedLines => Volatile.Read(ref _malformedLines);
        public int FailedRequests => Volatile.Read(ref _failedRequests);
        public int TimedOutRequests => Volatile.Read(ref _timedOutRequests);
        public int MinBatchSize => Volatile.Read(ref _minBatchSize) == int.MaxValue ? 0 : Volatile.Read(ref _minBatchSize);
        public int MaxBatchSize => Volatile.Read(ref _maxBatchSize);
        public int HandlersCreated => Volatile.Read(ref _handlersCreated);
        public int HandlersDisposed => Volatile.Read(ref _handlersDisposed);

        public ConcurrentQueue<int> SucceededEventIds { get; } = new ConcurrentQueue<int>();
        public ConcurrentQueue<int> FailedEventIds { get; } = new ConcurrentQueue<int>();
        public ConcurrentDictionary<string, int> RequestsByHost { get; } = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public ConcurrentDictionary<string, int> RequestsByScheme { get; } = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public ConcurrentQueue<string> InspectorViolations { get; } = new ConcurrentQueue<string>();

        public Action<HttpRequestMessage, string> RequestInspector { get; set; }
        public Action<JObject, JObject> DocumentInspector { get; set; }

        public void RecordHandlerCreated() => Interlocked.Increment(ref _handlersCreated);
        public void RecordHandlerDisposed() => Interlocked.Increment(ref _handlersDisposed);

        public int EnterRequest()
        {
            Interlocked.Increment(ref _totalRequests);
            var inFlight = Interlocked.Increment(ref _currentInFlight);
            UpdateMax(ref _peakInFlight, inFlight);
            return inFlight;
        }

        public void ExitRequest()
        {
            Interlocked.Decrement(ref _currentInFlight);
        }

        public int NextRequestSequence() => Interlocked.Increment(ref _requestSeq);

        public void RecordTimeout() => Interlocked.Increment(ref _timedOutRequests);

        public void RecordSucceeded(List<int> ids)
        {
            foreach (var id in ids)
            {
                SucceededEventIds.Enqueue(id);
            }
        }

        public void RecordFailed(List<int> ids)
        {
            Interlocked.Increment(ref _failedRequests);
            foreach (var id in ids)
            {
                FailedEventIds.Enqueue(id);
            }
        }

        public List<int> ParseAndValidateBulkNdjson(string body, HttpRequestMessage request)
        {
            var uri = request?.RequestUri;
            if (uri != null)
            {
                var hostKey = $"{uri.Host}:{uri.Port}";
                RequestsByHost.AddOrUpdate(hostKey, 1, (_, existing) => existing + 1);
                RequestsByScheme.AddOrUpdate(uri.Scheme, 1, (_, existing) => existing + 1);
            }

            if (RequestInspector != null && request != null)
            {
                try
                {
                    RequestInspector(request, body);
                }
                catch (Exception ex)
                {
                    InspectorViolations.Enqueue($"RequestInspector threw {ex.GetType().Name}: {ex.Message}");
                }
            }

            var ids = new List<int>();
            if (string.IsNullOrEmpty(body))
            {
                return ids;
            }

            var lines = body.Split('\n');
            var effectiveCount = lines.Length;
            if (effectiveCount > 0 && lines[effectiveCount - 1].Length == 0)
            {
                effectiveCount--;
            }

            if (effectiveCount % 2 != 0)
            {
                Interlocked.Increment(ref _malformedLines);
            }

            var batchDocs = 0;
            for (int i = 0; i + 1 < effectiveCount; i += 2)
            {
                try
                {
                    var meta = JObject.Parse(lines[i]);
                    var doc = JObject.Parse(lines[i + 1]);
                    batchDocs++;

                    if (doc.TryGetValue("StressEventId", out var idToken) && idToken.Type == JTokenType.Integer)
                    {
                        ids.Add(idToken.Value<int>());
                    }

                    if (DocumentInspector != null)
                    {
                        try
                        {
                            DocumentInspector(meta, doc);
                        }
                        catch (Exception ex)
                        {
                            InspectorViolations.Enqueue($"DocumentInspector threw {ex.GetType().Name}: {ex.Message}");
                        }
                    }
                }
                catch (JsonException)
                {
                    Interlocked.Increment(ref _malformedLines);
                }
            }

            if (batchDocs > 0)
            {
                Interlocked.Add(ref _totalDocuments, batchDocs);
                UpdateMin(ref _minBatchSize, batchDocs);
                UpdateMax(ref _maxBatchSize, batchDocs);
            }

            return ids;
        }

        private static void UpdateMax(ref int target, int value)
        {
            int current;
            while (value > (current = Volatile.Read(ref target)))
            {
                if (Interlocked.CompareExchange(ref target, value, current) == current)
                {
                    break;
                }
            }
        }

        private static void UpdateMin(ref int target, int value)
        {
            int current;
            while (value < (current = Volatile.Read(ref target)))
            {
                if (Interlocked.CompareExchange(ref target, value, current) == current)
                {
                    break;
                }
            }
        }
    }

    internal sealed class StressHttpMessageHandler : HttpMessageHandler
    {
        private readonly StressMetricsSink _sink;
        private readonly StressHandlerOptions _options;
        private int _disposed;

        public StressHttpMessageHandler(StressMetricsSink sink, StressHandlerOptions options)
        {
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
            _options = options ?? new StressHandlerOptions();
            _sink.RecordHandlerCreated();
        }

        public static HttpResponseMessage CreateOkBulkResponse()
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"took\":1,\"errors\":false,\"items\":[]}", Encoding.UTF8, "application/json")
            };
        }

        public static HttpResponseMessage CreatePartialErrorBulkResponse()
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"took\":1,\"errors\":true,\"items\":[{\"index\":{\"status\":400,\"error\":{\"type\":\"mapper_parsing_exception\"}}}]}", Encoding.UTF8, "application/json")
            };
        }

        public static HttpResponseMessage CreateServerErrorResponse()
        {
            return new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("{\"error\":\"internal_server_error\"}", Encoding.UTF8, "application/json")
            };
        }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _sink.EnterRequest();
            try
            {
                if (_options.LatencyMs > 0)
                {
                    if (cancellationToken.WaitHandle.WaitOne(_options.LatencyMs))
                    {
                        throw new OperationCanceledException(cancellationToken);
                    }
                }

                if (_options.Gate != null && _options.GateAppliesToSync)
                {
                    _options.OnGateEntered?.Invoke();
                    _options.Gate.Task.Wait(cancellationToken);
                }

                string body = string.Empty;
                if (request.Content != null)
                {
                    using var stream = request.Content.ReadAsStream(cancellationToken);
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    body = reader.ReadToEnd();
                }

                var parsedIds = _sink.ParseAndValidateBulkNdjson(body, request);
                var seq = _sink.NextRequestSequence();

                if (_options.FaultSelector != null)
                {
                    var fault = _options.FaultSelector(seq);
                    if (fault.IsFault)
                    {
                        _sink.RecordFailed(parsedIds);
                        if (fault.Exception != null)
                        {
                            throw fault.Exception;
                        }

                        return fault.Response;
                    }
                }

                _sink.RecordSucceeded(parsedIds);
                return CreateOkBulkResponse();
            }
            catch (OperationCanceledException)
            {
                _sink.RecordTimeout();
                throw;
            }
            finally
            {
                _sink.ExitRequest();
                _options.OnRequestFinally?.Invoke();
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _sink.EnterRequest();
            try
            {
                if (_options.LatencyMs > 0)
                {
                    await Task.Delay(_options.LatencyMs, cancellationToken).ConfigureAwait(false);
                }
                else if (_options.YieldAsync)
                {
                    await Task.Yield();
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (_options.Gate != null)
                {
                    _options.OnGateEntered?.Invoke();
                    await _options.Gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                }

                var body = request.Content != null
                    ? await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)
                    : string.Empty;

                var parsedIds = _sink.ParseAndValidateBulkNdjson(body, request);
                var seq = _sink.NextRequestSequence();

                if (_options.FaultSelector != null)
                {
                    var fault = _options.FaultSelector(seq);
                    if (fault.IsFault)
                    {
                        _sink.RecordFailed(parsedIds);
                        if (fault.Exception != null)
                        {
                            throw fault.Exception;
                        }

                        return fault.Response;
                    }
                }

                _sink.RecordSucceeded(parsedIds);
                return CreateOkBulkResponse();
            }
            catch (OperationCanceledException)
            {
                _sink.RecordTimeout();
                throw;
            }
            finally
            {
                _sink.ExitRequest();
                _options.OnRequestFinally?.Invoke();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _sink.RecordHandlerDisposed();
            }

            base.Dispose(disposing);
        }
    }

    internal sealed class StressElasticClientFactory : IElasticClientFactory
    {
        private readonly StressMetricsSink _sink;
        private readonly StressHandlerOptions _options;

        public StressElasticClientFactory(StressMetricsSink sink, StressHandlerOptions options = null)
        {
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
            _options = options ?? new StressHandlerOptions();
        }

        public IElasticsearchClient CreateClient(
            IServerDataCollection servers,
            int timeout,
            bool ssl,
            bool allowSelfSignedServerCert,
            IExternalEventWriter eventWriter,
            IAuthenticationMethod authenticationMethod)
        {
            var handler = new StressHttpMessageHandler(_sink, _options);
            return new WebElasticClient(
                servers,
                timeout,
                ssl,
                allowSelfSignedServerCert,
                authenticationMethod,
                handler,
                new RequestFactory(),
                new ResponseValidator(),
                eventWriter);
        }
    }

    internal sealed class RecordedLogEntry
    {
        public Type Source { get; init; }
        public string Message { get; init; }
        public Exception Exception { get; init; }

        public string Describe()
        {
            if (Exception == null)
            {
                return $"{Source?.Name}: {Message}";
            }

            var inner = Exception.InnerException != null
                ? $" -> {Exception.InnerException.GetType().Name}: {Exception.InnerException.Message}"
                : string.Empty;
            return $"{Source?.Name}: {Message} [{Exception.GetType().Name}: {Exception.Message}{inner}]";
        }
    }

    internal sealed class RecordingEventWriter : IExternalEventWriter
    {
        private int _debugCount;

        public ConcurrentQueue<RecordedLogEntry> Errors { get; } = new ConcurrentQueue<RecordedLogEntry>();
        public ConcurrentQueue<RecordedLogEntry> Warnings { get; } = new ConcurrentQueue<RecordedLogEntry>();
        public int DebugCount => Volatile.Read(ref _debugCount);

        public void Error(Type type, string message) =>
            Errors.Enqueue(new RecordedLogEntry { Source = type, Message = message });

        public void Error(Type type, string message, Exception ex) =>
            Errors.Enqueue(new RecordedLogEntry { Source = type, Message = message, Exception = ex });

        public void Warn(Type type, string message) =>
            Warnings.Enqueue(new RecordedLogEntry { Source = type, Message = message });

        public void Warn(Type type, string message, Exception ex) =>
            Warnings.Enqueue(new RecordedLogEntry { Source = type, Message = message, Exception = ex });

        public void Debug(Type type, string message) => Interlocked.Increment(ref _debugCount);
        public void Debug(Type type, string message, Exception ex) => Interlocked.Increment(ref _debugCount);
    }

    internal sealed class RecordedAppendError
    {
        public string Message { get; init; }
        public Exception Exception { get; init; }
        public ErrorCode ErrorCode { get; init; }

        public string Describe() =>
            Exception == null
                ? $"[{ErrorCode}] {Message}"
                : $"[{ErrorCode}] {Message} ({Exception.GetType().Name}: {Exception.Message})";
    }

    internal sealed class RecordingErrorHandler : IErrorHandler
    {
        public ConcurrentQueue<RecordedAppendError> Errors { get; } = new ConcurrentQueue<RecordedAppendError>();

        public void Error(string message, Exception e, ErrorCode errorCode) =>
            Errors.Enqueue(new RecordedAppendError { Message = message, Exception = e, ErrorCode = errorCode });

        public void Error(string message, Exception e) =>
            Errors.Enqueue(new RecordedAppendError { Message = message, Exception = e, ErrorCode = ErrorCode.GenericFailure });

        public void Error(string message) =>
            Errors.Enqueue(new RecordedAppendError { Message = message, ErrorCode = ErrorCode.GenericFailure });
    }

    internal sealed class UnobservedExceptionScope : IDisposable
    {
        private readonly ConcurrentQueue<Exception> _captured = new ConcurrentQueue<Exception>();
        private int _disposed;

        public UnobservedExceptionScope()
        {
            ForceFullGc();
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        }

        private void OnUnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs e)
        {
            _captured.Enqueue(e.Exception);
            e.SetObserved();
        }

        public List<Exception> Collect()
        {
            ForceFullGc();
            var list = new List<Exception>();
            while (_captured.TryDequeue(out var ex))
            {
                list.Add(ex);
            }

            return list;
        }

        public static void ForceFullGc()
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
            }
        }
    }

    internal static class StressProducers
    {
        public static void RunDedicatedThreads(int threadCount, Action<int> worker, TimeSpan joinTimeout)
        {
            using var barrier = new Barrier(threadCount);
            var exceptions = new ConcurrentQueue<Exception>();
            var threads = new Thread[threadCount];

            for (int t = 0; t < threadCount; t++)
            {
                var threadIndex = t;
                threads[t] = new Thread(() =>
                {
                    try
                    {
                        barrier.SignalAndWait(joinTimeout);
                        worker(threadIndex);
                    }
                    catch (Exception ex)
                    {
                        exceptions.Enqueue(ex);
                    }
                })
                {
                    IsBackground = true,
                    Name = $"StressProducer-{threadIndex}"
                };
            }

            foreach (var thread in threads)
            {
                thread.Start();
            }

            var sw = Stopwatch.StartNew();
            foreach (var thread in threads)
            {
                var remaining = joinTimeout - sw.Elapsed;
                if (remaining < TimeSpan.FromMilliseconds(100))
                {
                    remaining = TimeSpan.FromMilliseconds(100);
                }

                if (!thread.Join(remaining))
                {
                    throw new TimeoutException($"Producer thread '{thread.Name}' did not finish within {joinTimeout}.");
                }
            }

            if (!exceptions.IsEmpty)
            {
                throw new AggregateException("One or more stress producer threads threw an exception.", exceptions);
            }
        }
    }

    internal static class StressEventFactory
    {
        private static readonly LocationInfo SyntheticLocation =
            new LocationInfo("StressClass", "StressMethod", "StressFile.cs", "42");

        public static LoggingEvent CreatePlainEvent(int id, string message, bool includeLocation = false, string tenant = null)
        {
            var props = new log4net.Util.PropertiesDictionary
            {
                ["StressEventId"] = id
            };
            if (tenant != null)
            {
                props["Tenant"] = tenant;
            }

            var data = new LoggingEventData
            {
                LoggerName = "StressLogger",
                Level = Level.Info,
                Message = message,
                TimeStampUtc = DateTime.UtcNow,
                Domain = "StressDomain",
                ThreadName = Thread.CurrentThread.Name ?? "StressThread",
                Identity = "stress-id",
                UserName = "stress-user",
                Properties = props,
                LocationInfo = includeLocation ? SyntheticLocation : null
            };

            return new LoggingEvent(data);
        }

        public static LoggingEvent CreateObjectEvent(
            int id,
            object messageObject,
            Exception exception = null,
            Type callerStackBoundary = null,
            string tenant = null)
        {
            var evt = new LoggingEvent(
                callerStackBoundary,
                null,
                "StressLogger",
                exception != null ? Level.Error : Level.Info,
                messageObject,
                exception);
            evt.Properties["StressEventId"] = id;
            if (tenant != null)
            {
                evt.Properties["Tenant"] = tenant;
            }

            return evt;
        }

        public static ElasticSearchAppender CreateRealAppender(
            StressMetricsSink sink,
            StressHandlerOptions handlerOptions,
            RecordingEventWriter eventWriter,
            RecordingErrorHandler errorHandler,
            string indexName = "stress-index")
        {
            var appender = new ElasticSearchAppender(
                new StressElasticClientFactory(sink, handlerOptions),
                indexName,
                string.Empty,
                new IndexingTimer(Timeout.Infinite) { WaitTimeout = 5000 },
                new TolerateCallsFactory(),
                new LogBulkSet(),
                new BasicLogEventConverterFactory(),
                new ElasticAppenderFilters(),
                new BasicFileAccessor(),
                eventWriter)
            {
                IndexAsync = true,
                ErrorHandler = errorHandler
            };

            return appender;
        }
    }

    internal readonly struct EventAccountingResult
    {
        public int ExpectedCount { get; init; }
        public int ReceivedCount { get; init; }
        public int MissingCount { get; init; }
        public int DuplicateCount { get; init; }
        public int OutOfRangeCount { get; init; }
        public int[] SampleMissing { get; init; }
        public int[] SampleDuplicates { get; init; }

        public bool IsExact => MissingCount == 0 && DuplicateCount == 0 && OutOfRangeCount == 0 && ReceivedCount == ExpectedCount;

        public string Summary()
        {
            var parts = new List<string>
            {
                $"expected={ExpectedCount}",
                $"received={ReceivedCount}",
                $"missing={MissingCount}",
                $"duplicates={DuplicateCount}",
                $"outOfRange={OutOfRangeCount}"
            };
            if (SampleMissing != null && SampleMissing.Length > 0)
            {
                parts.Add($"sampleMissing=[{string.Join(",", SampleMissing)}]");
            }

            if (SampleDuplicates != null && SampleDuplicates.Length > 0)
            {
                parts.Add($"sampleDuplicates=[{string.Join(",", SampleDuplicates)}]");
            }

            return string.Join(", ", parts);
        }
    }

    internal static class StressAssertions
    {
        public static EventAccountingResult AnalyzeEventIds(IEnumerable<int> receivedIds, int expectedCount)
        {
            var counts = new int[expectedCount];
            var outOfRange = 0;
            var totalReceived = 0;

            foreach (var id in receivedIds)
            {
                totalReceived++;
                if (id < 0 || id >= expectedCount)
                {
                    outOfRange++;
                }
                else
                {
                    counts[id]++;
                }
            }

            var missing = 0;
            var duplicates = 0;
            var sampleMissing = new List<int>(5);
            var sampleDuplicates = new List<int>(5);

            for (int i = 0; i < expectedCount; i++)
            {
                if (counts[i] == 0)
                {
                    missing++;
                    if (sampleMissing.Count < 5)
                    {
                        sampleMissing.Add(i);
                    }
                }
                else if (counts[i] > 1)
                {
                    duplicates += counts[i] - 1;
                    if (sampleDuplicates.Count < 5)
                    {
                        sampleDuplicates.Add(i);
                    }
                }
            }

            return new EventAccountingResult
            {
                ExpectedCount = expectedCount,
                ReceivedCount = totalReceived,
                MissingCount = missing,
                DuplicateCount = duplicates,
                OutOfRangeCount = outOfRange,
                SampleMissing = sampleMissing.ToArray(),
                SampleDuplicates = sampleDuplicates.ToArray()
            };
        }

        public static string ComputeSha256HexLower(string content)
        {
            var bytes = Encoding.UTF8.GetBytes(content ?? string.Empty);
            var hash = SHA256.HashData(bytes);
            var sb = new StringBuilder(hash.Length * 2);
            foreach (var b in hash)
            {
                sb.Append(b.ToString("x2"));
            }

            return sb.ToString();
        }

        public static bool WaitUntil(Func<bool> predicate, TimeSpan timeout, int pollMs = 15)
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < timeout)
            {
                if (predicate())
                {
                    return true;
                }

                Thread.Sleep(pollMs);
            }

            return predicate();
        }
    }
}
