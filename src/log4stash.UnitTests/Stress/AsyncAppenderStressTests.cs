using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using log4net.Core;
using log4stash.Authentication;
using log4stash.Configuration;
using log4stash.Filters;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace log4stash.UnitTests.Stress
{
    [TestFixture]
    [Category("Stress")]
    [NonParallelizable]
    public class AsyncAppenderStressTests
    {
        public sealed class AsyncPermutationCase
        {
            public string Name { get; init; }
            public int BulkSize { get; init; }
            public int BulkIdleTimeout { get; init; }
            public int ServerCount { get; init; } = 1;
            public bool UseFilters { get; init; }
            public bool SerializeObjects { get; init; }
            public bool IncludeExceptions { get; init; }
            public FixFlags FixedFields { get; init; } = FixFlags.Partial;
            public bool UseSsl { get; init; }
            public string AuthMode { get; init; } = "None";
            public bool DynamicIndexAndId { get; init; }
            public bool PaceProducers { get; init; }
            public bool AssertPeakInFlightGreaterThanOne { get; init; }
            public int EventsPerThread { get; init; } = 500;

            public override string ToString() => Name;
        }

        private static IEnumerable<TestCaseData> AsyncPermutations()
        {
            yield return new TestCaseData(new AsyncPermutationCase
            {
                Name = "1.1_TinyBulk_NoTimer",
                BulkSize = 1,
                BulkIdleTimeout = -1,
                EventsPerThread = 250,
                AssertPeakInFlightGreaterThanOne = true
            }).SetName("1.1_TinyBulk_NoTimer");

            yield return new TestCaseData(new AsyncPermutationCase
            {
                Name = "1.2_SmallBulk_AggressiveTimer",
                BulkSize = 25,
                BulkIdleTimeout = 2,
                PaceProducers = true
            }).SetName("1.2_SmallBulk_AggressiveTimer");

            yield return new TestCaseData(new AsyncPermutationCase
            {
                Name = "1.3_MediumBulk_Objects_Exceptions",
                BulkSize = 200,
                BulkIdleTimeout = 50,
                SerializeObjects = true,
                IncludeExceptions = true
            }).SetName("1.3_MediumBulk_Objects_Exceptions");

            yield return new TestCaseData(new AsyncPermutationCase
            {
                Name = "1.4_LargeBulk_FastTimer",
                BulkSize = 2000,
                BulkIdleTimeout = 25,
                SerializeObjects = true
            }).SetName("1.4_LargeBulk_FastTimer");

            yield return new TestCaseData(new AsyncPermutationCase
            {
                Name = "1.5_ZeroBulk_TimerOnly",
                BulkSize = 0,
                BulkIdleTimeout = 15
            }).SetName("1.5_ZeroBulk_TimerOnly");

            yield return new TestCaseData(new AsyncPermutationCase
            {
                Name = "1.6_FullPipeline_MultiServer_Filters_DynamicIndex",
                BulkSize = 50,
                BulkIdleTimeout = 20,
                ServerCount = 3,
                UseFilters = true,
                SerializeObjects = true,
                IncludeExceptions = true,
                FixedFields = FixFlags.All,
                UseSsl = true,
                AuthMode = "Basic",
                DynamicIndexAndId = true
            }).SetName("1.6_FullPipeline_MultiServer_Filters_DynamicIndex");

            yield return new TestCaseData(new AsyncPermutationCase
            {
                Name = "1.7_AwsSigV4_ConcurrentSigning",
                BulkSize = 50,
                BulkIdleTimeout = 20,
                AuthMode = "Aws"
            }).SetName("1.7_AwsSigV4_ConcurrentSigning");
        }

        // =====================================================================
        // Group 1 — High-Concurrency Async Permutation Matrix
        // =====================================================================

        [Test]
        [TestCaseSource(nameof(AsyncPermutations))]
        public void Group1_AsyncPermutation_ExactAccountingAndNoErrors(AsyncPermutationCase config)
        {
            const int threadCount = 8;
            var eventsPerThread = config.EventsPerThread * StressScale.Multiplier;
            var totalEvents = threadCount * eventsPerThread;

            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();
            var handlerOptions = new StressHandlerOptions { YieldAsync = true };

            var configuredHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (config.AuthMode == "Aws")
            {
                sink.RequestInspector = (req, body) =>
                {
                    if (!req.Headers.TryGetValues("Authorization", out var authValues) ||
                        !authValues.Any(v => v.StartsWith("AWS4-HMAC-SHA256 ", StringComparison.Ordinal)))
                    {
                        sink.InspectorViolations.Enqueue("Missing or invalid AWS4-HMAC-SHA256 Authorization header.");
                    }

                    if (!req.Headers.Contains("X-Amz-Date"))
                    {
                        sink.InspectorViolations.Enqueue("Missing X-Amz-Date header.");
                    }

                    if (!req.Headers.TryGetValues("X-Amz-Content-SHA256", out var hashValues))
                    {
                        sink.InspectorViolations.Enqueue("Missing X-Amz-Content-SHA256 header.");
                    }
                    else
                    {
                        var expectedHash = StressAssertions.ComputeSha256HexLower(body);
                        var actualHash = hashValues.FirstOrDefault();
                        if (!string.Equals(expectedHash, actualHash, StringComparison.Ordinal))
                        {
                            sink.InspectorViolations.Enqueue($"SHA256 mismatch: expected={expectedHash}, actual={actualHash}");
                        }
                    }
                };
            }
            else if (config.AuthMode == "Basic")
            {
                sink.RequestInspector = (req, _) =>
                {
                    if (req.Headers.Authorization == null ||
                        !string.Equals(req.Headers.Authorization.Scheme, "Basic", StringComparison.Ordinal))
                    {
                        sink.InspectorViolations.Enqueue("Missing Basic Authorization header.");
                    }
                };
            }

            if (config.DynamicIndexAndId)
            {
                sink.DocumentInspector = (meta, doc) =>
                {
                    var indexObj = meta["index"] as JObject;
                    var idx = indexObj?["_index"]?.Value<string>();
                    var docId = indexObj?["_id"]?.Value<string>();
                    var expectedId = doc["StressEventId"]?.Value<string>();

                    if (string.IsNullOrEmpty(idx) || idx.Contains("%{") || idx != idx.ToLowerInvariant())
                    {
                        sink.InspectorViolations.Enqueue($"Unresolved or non-lowercased _index: '{idx}'");
                    }

                    if (!string.Equals(docId, expectedId, StringComparison.Ordinal))
                    {
                        sink.InspectorViolations.Enqueue($"Mismatched _id: meta='{docId}', doc='{expectedId}'");
                    }
                };
            }

            using var unobservedScope = new UnobservedExceptionScope();

            var indexName = config.DynamicIndexAndId ? "Stress-%{Tenant}-%{+yyyy.MM.dd}" : "stress-index";
            var appender = StressEventFactory.CreateRealAppender(sink, handlerOptions, eventWriter, errorHandler, indexName);
            appender.BulkSize = config.BulkSize;
            appender.BulkIdleTimeout = config.BulkIdleTimeout;
            appender.SerializeObjects = config.SerializeObjects;
            appender.FixedFields = config.FixedFields;
            appender.Ssl = config.UseSsl;
            appender.DropEventsOverBulkLimit = false;

            for (int s = 0; s < config.ServerCount; s++)
            {
                var host = $"server-{s}.local";
                var port = 9200 + s;
                appender.Servers.Add(new ServerData { Address = host, Port = port });
                configuredHosts.Add($"{host}:{port}");
            }

            if (config.DynamicIndexAndId)
            {
                appender.IndexOperationParams.AddParameter(new IndexOperationParam("_id", "%{StressEventId}"));
            }

            if (config.UseFilters)
            {
                appender.ElasticFilters.AddAdd(new AddValueFilter { Key = "TempTag", Value = "Tagged-%{Tenant}" });
                appender.ElasticFilters.AddRename(new RenameKeyFilter { Key = "TempTag", RenameTo = "RenamedTag" });
                appender.ElasticFilters.AddAdd(new AddValueFilter { Key = "DropMe", Value = "discard" });
                appender.ElasticFilters.AddRemove(new RemoveKeyFilter { Key = "DropMe" });
                appender.ElasticFilters.AddKv(new KvFilter());
                appender.ElasticFilters.AddGrok(new GrokFilter { Pattern = "evt=%{INT:grokId}" });
            }

            if (config.AuthMode == "Basic")
            {
                appender.AuthenticationMethod.AddBasic(new BasicAuthenticationMethod { Username = "elastic", Password = "secret" });
            }
            else if (config.AuthMode == "Aws")
            {
                appender.AuthenticationMethod.AddAws(new AwsAuthenticationMethod
                {
                    Aws4SignerAccessKey = "AKIAIOSFODNN7EXAMPLE",
                    Aws4SignerSecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
                    Aws4SignerRegion = "us-east-1"
                });
            }

            var sw = Stopwatch.StartNew();
            appender.ActivateOptions();

            try
            {
                StressProducers.RunDedicatedThreads(threadCount, threadIndex =>
                {
                    var baseId = threadIndex * eventsPerThread;
                    var tenant = $"Tenant{threadIndex % 3}";

                    for (int i = 0; i < eventsPerThread; i++)
                    {
                        var id = baseId + i;
                        LoggingEvent evt;
                        if (config.SerializeObjects)
                        {
                            Exception ex = config.IncludeExceptions && (i % 10 == 0)
                                ? new InvalidOperationException($"StressEx-{id}", new ArgumentException("inner"))
                                : null;
                            var payload = new StressPayload
                            {
                                Id = id,
                                Tenant = tenant,
                                Text = $"evt={id} k1=v{id % 7}"
                            };
                            evt = StressEventFactory.CreateObjectEvent(id, payload, ex, callerStackBoundary: null, tenant: tenant);
                            if (config.FixedFields.HasFlag(FixFlags.LocationInfo))
                            {
                                // Also exercise plain location-rich events on alternating items.
                                if (i % 2 == 1)
                                {
                                    evt = StressEventFactory.CreatePlainEvent(id, $"evt={id} k1=v{id % 7}", includeLocation: true, tenant: tenant);
                                }
                            }
                        }
                        else
                        {
                            evt = StressEventFactory.CreatePlainEvent(id, $"evt={id} k1=v{id % 7}", includeLocation: config.FixedFields.HasFlag(FixFlags.LocationInfo), tenant: tenant);
                        }

                        appender.DoAppend(evt);

                        if (config.PaceProducers && (i % 20 == 0))
                        {
                            Thread.Sleep(1);
                        }
                    }
                }, TimeSpan.FromSeconds(60));
            }
            finally
            {
                appender.Close();
            }

            sw.Stop();
            var unobserved = unobservedScope.Collect();
            var accounting = StressAssertions.AnalyzeEventIds(sink.SucceededEventIds, totalEvents);
            var rate = sw.Elapsed.TotalSeconds > 0 ? totalEvents / sw.Elapsed.TotalSeconds : 0;

            TestContext.Progress.WriteLine(
                $"[{config.Name}] events={totalEvents}, rate={rate:F0}/s, batches={sink.TotalRequests}, " +
                $"min/maxBatch={sink.MinBatchSize}/{sink.MaxBatchSize}, peakInFlight={sink.PeakInFlight}, " +
                $"errors={eventWriter.Errors.Count}, warnings={eventWriter.Warnings.Count}, " +
                $"appendErrors={errorHandler.Errors.Count}, unobserved={unobserved.Count}, elapsedMs={sw.ElapsedMilliseconds}");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(accounting.IsExact, Is.True, $"Event accounting mismatch: {accounting.Summary()}");
                Assert.That(sink.MalformedLines, Is.EqualTo(0), "Malformed NDJSON lines detected.");
                Assert.That(sink.InspectorViolations, Is.Empty,
                    $"Inspector violations: {string.Join("; ", sink.InspectorViolations.Take(5))}");
                Assert.That(eventWriter.Errors, Is.Empty,
                    $"Unexpected event writer errors: {string.Join("; ", eventWriter.Errors.Take(5).Select(e => e.Describe()))}");
                Assert.That(errorHandler.Errors, Is.Empty,
                    $"Unexpected swallowed append errors: {string.Join("; ", errorHandler.Errors.Take(5).Select(e => e.Describe()))}");
                Assert.That(unobserved, Is.Empty,
                    $"Unexpected UnobservedTaskException(s): {string.Join("; ", unobserved.Take(3).Select(e => e.Message))}");

                if (config.AssertPeakInFlightGreaterThanOne)
                {
                    Assert.That(sink.PeakInFlight, Is.GreaterThan(1),
                        "Expected PeakInFlight > 1 to confirm genuine async fan-out.");
                }

                if (config.ServerCount > 1)
                {
                    foreach (var host in sink.RequestsByHost.Keys)
                    {
                        Assert.That(configuredHosts.Contains(host), Is.True, $"Request routed to unconfigured host '{host}'.");
                    }
                }

                if (config.UseSsl)
                {
                    Assert.That(sink.RequestsByScheme.Keys, Is.EquivalentTo(new[] { "https" }),
                        "Expected all requests to use https when Ssl = true.");
                }
            }
        }

        [Test]
        [Category("Characterization")]
        [Property("Bug", "#7")]
        public void Group1_8_RealBoundaryType_StackWalkCost()
        {
            const int threadCount = 4;
            var eventsPerThread = 500 * StressScale.Multiplier;
            var totalEvents = threadCount * eventsPerThread;

            // Warm up JIT before timing so cold compilation does not skew the nullBoundary baseline.
            RunBoundaryBenchmark(1, 50, callerBoundary: null, out _);
            RunBoundaryBenchmark(1, 50, callerBoundary: typeof(log4net.Repository.Hierarchy.Logger), out _);

            var baselineMs = RunBoundaryBenchmark(threadCount, eventsPerThread, callerBoundary: null, out var baselineOk);
            var realBoundaryMs = RunBoundaryBenchmark(threadCount, eventsPerThread, callerBoundary: typeof(log4net.Repository.Hierarchy.Logger), out var realOk);

            var baselineRate = totalEvents / Math.Max(baselineMs / 1000.0, 0.001);
            var realRate = totalEvents / Math.Max(realBoundaryMs / 1000.0, 0.001);
            var slowdownRatio = baselineRate / Math.Max(realRate, 0.001);

            TestContext.Progress.WriteLine(
                $"[1.8_RealBoundaryType_StackWalkCost] events={totalEvents}, nullBoundary={baselineRate:F0}/s ({baselineMs}ms), " +
                $"realBoundary={realRate:F0}/s ({realBoundaryMs}ms), slowdown={slowdownRatio:F2}x (Bug #7: unconditional LocationInformation capture)");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(baselineOk, Is.True, "Baseline null-boundary run failed accounting/error checks.");
                Assert.That(realOk, Is.True, "Real-boundary run failed accounting/error checks.");
            }
        }

        // =====================================================================
        // Group 2 — DropEventsOverBulkLimit & Timer Edge Cases
        // =====================================================================

        [Test]
        public void Group2_1_DropOverflow_AggressiveTimer_NoThrottle()
        {
            const int threadCount = 8;
            const int bulkSize = 50;
            var eventsPerThread = 500 * StressScale.Multiplier;
            var totalEvents = threadCount * eventsPerThread;

            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();
            using var unobservedScope = new UnobservedExceptionScope();

            var appender = StressEventFactory.CreateRealAppender(sink, new StressHandlerOptions(), eventWriter, errorHandler);
            appender.Servers.Add(new ServerData { Address = "localhost", Port = 9200 });
            appender.BulkSize = bulkSize;
            appender.BulkIdleTimeout = 5;
            appender.DropEventsOverBulkLimit = true;
            appender.TolerateLogLogInSec = 0;

            var sw = Stopwatch.StartNew();
            appender.ActivateOptions();

            try
            {
                StressProducers.RunDedicatedThreads(threadCount, threadIndex =>
                {
                    var baseId = threadIndex * eventsPerThread;
                    for (int i = 0; i < eventsPerThread; i++)
                    {
                        appender.DoAppend(StressEventFactory.CreatePlainEvent(baseId + i, "drop-test"));
                        if (i % 100 == 0)
                        {
                            Thread.Sleep(6);
                        }
                    }
                }, TimeSpan.FromSeconds(30));
            }
            finally
            {
                appender.Close();
            }

            sw.Stop();
            var unobserved = unobservedScope.Collect();
            var delivered = sink.SucceededEventIds.Count;
            var warnings = eventWriter.Warnings.Count;

            TestContext.Progress.WriteLine(
                $"[2.1_DropOverflow_NoThrottle] total={totalEvents}, delivered={delivered}, warnings={warnings}, " +
                $"batches={sink.TotalRequests}, maxBatch={sink.MaxBatchSize}, errors={eventWriter.Errors.Count}, " +
                $"appendErrors={errorHandler.Errors.Count}, elapsedMs={sw.ElapsedMilliseconds}");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(sink.TotalRequests, Is.GreaterThan(1), "Expected multiple timer flushes during overflow.");
                Assert.That(sink.MaxBatchSize, Is.LessThanOrEqualTo(bulkSize), $"Batch exceeded BulkSize={bulkSize}.");
                Assert.That(delivered, Is.GreaterThan(0), "Expected some events delivered.");
                Assert.That(warnings, Is.GreaterThan(0), "Expected some events dropped with warnings.");
                Assert.That(delivered + warnings, Is.EqualTo(totalEvents),
                    $"Expected delivered ({delivered}) + warnings ({warnings}) == total ({totalEvents}).");
                Assert.That(eventWriter.Errors, Is.Empty);
                Assert.That(errorHandler.Errors, Is.Empty);
                Assert.That(unobserved, Is.Empty);
            }
        }

        [Test]
        public void Group2_2_DropOverflow_TolerateLogLog_ThrottlesWarnings()
        {
            const int threadCount = 8;
            const int bulkSize = 50;
            var eventsPerThread = 500 * StressScale.Multiplier;
            var totalEvents = threadCount * eventsPerThread;

            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();
            using var unobservedScope = new UnobservedExceptionScope();

            var appender = StressEventFactory.CreateRealAppender(sink, new StressHandlerOptions(), eventWriter, errorHandler);
            appender.Servers.Add(new ServerData { Address = "localhost", Port = 9200 });
            appender.BulkSize = bulkSize;
            appender.BulkIdleTimeout = 20;
            appender.DropEventsOverBulkLimit = true;
            appender.TolerateLogLogInSec = 1;

            var sw = Stopwatch.StartNew();
            appender.ActivateOptions();

            try
            {
                StressProducers.RunDedicatedThreads(threadCount, threadIndex =>
                {
                    var baseId = threadIndex * eventsPerThread;
                    for (int i = 0; i < eventsPerThread; i++)
                    {
                        appender.DoAppend(StressEventFactory.CreatePlainEvent(baseId + i, "drop-throttled"));
                    }
                }, TimeSpan.FromSeconds(30));
            }
            finally
            {
                appender.Close();
            }

            sw.Stop();
            var unobserved = unobservedScope.Collect();
            var delivered = sink.SucceededEventIds.Count;
            var dropped = totalEvents - delivered;
            var warnings = eventWriter.Warnings.Count;

            TestContext.Progress.WriteLine(
                $"[2.2_DropOverflow_Throttled] total={totalEvents}, delivered={delivered}, dropped={dropped}, " +
                $"warnings={warnings}, batches={sink.TotalRequests}, elapsedMs={sw.ElapsedMilliseconds}");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(dropped, Is.GreaterThan(100), "Expected substantial drops to test throttling.");
                Assert.That(warnings, Is.GreaterThanOrEqualTo(1), "Expected at least one overflow warning.");
                Assert.That(warnings, Is.LessThan(dropped / 10),
                    $"Expected TolerateLogLogInSec=1 to heavily throttle warnings (warnings={warnings}, dropped={dropped}).");
                Assert.That(eventWriter.Errors, Is.Empty);
                Assert.That(errorHandler.Errors, Is.Empty);
                Assert.That(unobserved, Is.Empty);
            }
        }

        [Test]
        [Category("Characterization")]
        [Property("Bug", "#6")]
        public void Group2_3_DropOverflow_DisabledTimer_CapsAtBulkSize()
        {
            const int threadCount = 4;
            const int bulkSize = 25;
            var eventsPerThread = 500 * StressScale.Multiplier;
            var totalEvents = threadCount * eventsPerThread;

            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();
            using var unobservedScope = new UnobservedExceptionScope();

            var appender = StressEventFactory.CreateRealAppender(sink, new StressHandlerOptions(), eventWriter, errorHandler);
            appender.Servers.Add(new ServerData { Address = "localhost", Port = 9200 });
            appender.BulkSize = bulkSize;
            appender.BulkIdleTimeout = -1;
            appender.DropEventsOverBulkLimit = true;
            appender.TolerateLogLogInSec = 0;
            appender.ActivateOptions();

            try
            {
                StressProducers.RunDedicatedThreads(threadCount, threadIndex =>
                {
                    var baseId = threadIndex * eventsPerThread;
                    for (int i = 0; i < eventsPerThread; i++)
                    {
                        appender.DoAppend(StressEventFactory.CreatePlainEvent(baseId + i, "disabled-timer-drop"));
                    }
                }, TimeSpan.FromSeconds(30));

                Assert.That(sink.TotalRequests, Is.EqualTo(0),
                    "With DropEventsOverBulkLimit=true and BulkIdleTimeout=-1, nothing flushes before Close().");
            }
            finally
            {
                appender.Close();
            }

            var unobserved = unobservedScope.Collect();
            TestContext.Progress.WriteLine(
                $"[2.3_DropOverflow_DisabledTimer] total={totalEvents}, delivered={sink.SucceededEventIds.Count}, " +
                $"warnings={eventWriter.Warnings.Count}, batches={sink.TotalRequests}");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(sink.SucceededEventIds.Count, Is.EqualTo(bulkSize));
                Assert.That(eventWriter.Warnings.Count, Is.EqualTo(totalEvents - bulkSize));
                Assert.That(eventWriter.Errors, Is.Empty);
                Assert.That(errorHandler.Errors, Is.Empty);
                Assert.That(unobserved, Is.Empty);
            }
        }

        [Test]
        [Category("Characterization")]
        [Property("Bug", "#6")]
        public void Group2_4_DropOverflow_ZeroBulkSize_DropsEverything()
        {
            const int totalEvents = 200;
            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();
            using var unobservedScope = new UnobservedExceptionScope();

            var appender = StressEventFactory.CreateRealAppender(sink, new StressHandlerOptions(), eventWriter, errorHandler);
            appender.Servers.Add(new ServerData { Address = "localhost", Port = 9200 });
            appender.BulkSize = 0;
            appender.BulkIdleTimeout = 20;
            appender.DropEventsOverBulkLimit = true;
            appender.TolerateLogLogInSec = 0;
            appender.ActivateOptions();

            try
            {
                for (int i = 0; i < totalEvents; i++)
                {
                    appender.DoAppend(StressEventFactory.CreatePlainEvent(i, "zero-bulk-drop"));
                }
            }
            finally
            {
                appender.Close();
            }

            var unobserved = unobservedScope.Collect();
            TestContext.Progress.WriteLine(
                $"[2.4_DropOverflow_ZeroBulkSize] total={totalEvents}, delivered={sink.SucceededEventIds.Count}, warnings={eventWriter.Warnings.Count}");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(sink.SucceededEventIds.Count, Is.EqualTo(0));
                Assert.That(eventWriter.Warnings.Count, Is.EqualTo(totalEvents));
                Assert.That(eventWriter.Errors, Is.Empty);
                Assert.That(errorHandler.Errors, Is.Empty);
                Assert.That(unobserved, Is.Empty);
            }
        }

        [Test]
        [Category("Characterization")]
        [Property("Bug", "#8")]
        public void Group2_5_ZeroIdleTimeout_DropMode_TimerNeverRepeats()
        {
            const int bulkSize = 50;
            const int totalEvents = 600;
            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();
            using var unobservedScope = new UnobservedExceptionScope();

            var appender = StressEventFactory.CreateRealAppender(sink, new StressHandlerOptions(), eventWriter, errorHandler);
            appender.Servers.Add(new ServerData { Address = "localhost", Port = 9200 });
            appender.BulkSize = bulkSize;
            appender.BulkIdleTimeout = 0;
            appender.DropEventsOverBulkLimit = true;
            appender.TolerateLogLogInSec = 0;
            appender.ActivateOptions();

            // Let the single immediate dueTime=0 tick fire before starting paced production.
            Thread.Sleep(30);

            try
            {
                for (int i = 0; i < totalEvents; i++)
                {
                    appender.DoAppend(StressEventFactory.CreatePlainEvent(i, "zero-idle-drop"));
                    if (i % 50 == 49)
                    {
                        Thread.Sleep(25);
                    }
                }
            }
            finally
            {
                appender.Close();
            }

            var unobserved = unobservedScope.Collect();
            TestContext.Progress.WriteLine(
                $"[2.5_ZeroIdleTimeout_DropMode] total={totalEvents}, delivered={sink.SucceededEventIds.Count}, " +
                $"warnings={eventWriter.Warnings.Count}, batches={sink.TotalRequests} (Bug #8: Timer.Change(0,0) never repeats)");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(sink.SucceededEventIds.Count, Is.LessThanOrEqualTo(bulkSize),
                    "With BulkIdleTimeout=0, Timer.Change(0,0) disables periodic firing, so only Close() flushes after the immediate tick.");
                Assert.That(eventWriter.Warnings.Count, Is.EqualTo(totalEvents - sink.SucceededEventIds.Count));
                Assert.That(eventWriter.Errors, Is.Empty);
                Assert.That(errorHandler.Errors, Is.Empty);
                Assert.That(unobserved, Is.Empty);
            }
        }

        [Test]
        [Category("Characterization")]
        [Property("Bug", "#8")]
        public void Group2_6_ZeroIdleTimeout_ZeroBulk_BuffersUntilClose()
        {
            var totalEvents = 2000 * StressScale.Multiplier;
            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();
            using var unobservedScope = new UnobservedExceptionScope();

            var appender = StressEventFactory.CreateRealAppender(sink, new StressHandlerOptions(), eventWriter, errorHandler);
            appender.Servers.Add(new ServerData { Address = "localhost", Port = 9200 });
            appender.BulkSize = 0;
            appender.BulkIdleTimeout = 0;
            appender.DropEventsOverBulkLimit = false;
            appender.ActivateOptions();

            Thread.Sleep(30);
            UnobservedExceptionScope.ForceFullGc();
            var heapBefore = GC.GetTotalMemory(forceFullCollection: false);
            int requestsBeforeClose;
            long heapDelta;

            try
            {
                for (int i = 0; i < totalEvents; i++)
                {
                    appender.DoAppend(StressEventFactory.CreatePlainEvent(i, new string('x', 256)));
                }

                Thread.Sleep(100);
                requestsBeforeClose = sink.TotalRequests;
                heapDelta = GC.GetTotalMemory(forceFullCollection: false) - heapBefore;
            }
            finally
            {
                appender.Close();
            }

            var unobserved = unobservedScope.Collect();
            var accounting = StressAssertions.AnalyzeEventIds(sink.SucceededEventIds, totalEvents);

            TestContext.Progress.WriteLine(
                $"[2.6_ZeroIdleTimeout_ZeroBulk] total={totalEvents}, requestsBeforeClose={requestsBeforeClose}, " +
                $"requestsAfterClose={sink.TotalRequests}, heapDeltaKB={heapDelta / 1024.0:F1} (Bug #8: unbounded buffer until Close)");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(requestsBeforeClose, Is.EqualTo(0),
                    "With BulkSize=0 and BulkIdleTimeout=0, no timer ticks repeat so nothing flushes before Close().");
                Assert.That(accounting.IsExact, Is.True, accounting.Summary());
                Assert.That(eventWriter.Errors, Is.Empty);
                Assert.That(errorHandler.Errors, Is.Empty);
                Assert.That(unobserved, Is.Empty);
            }
        }

        // =====================================================================
        // Group 3 — Backpressure, Slow Downstream, Timeouts & Fault Injection
        // =====================================================================

        [Test]
        public void Group3_1_SlowDownstream_PeakInFlight_DrainsOnClose()
        {
            const int threadCount = 4;
            var eventsPerThread = 250 * StressScale.Multiplier;
            var totalEvents = threadCount * eventsPerThread;

            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();
            var handlerOptions = new StressHandlerOptions { LatencyMs = 50 };
            using var unobservedScope = new UnobservedExceptionScope();

            var appender = StressEventFactory.CreateRealAppender(sink, handlerOptions, eventWriter, errorHandler);
            appender.Servers.Add(new ServerData { Address = "localhost", Port = 9200 });
            appender.BulkSize = 20;
            appender.BulkIdleTimeout = 25;
            appender.ElasticSearchTimeout = 10_000;

            UnobservedExceptionScope.ForceFullGc();
            var heapBefore = GC.GetTotalMemory(forceFullCollection: false);
            var sw = Stopwatch.StartNew();
            appender.ActivateOptions();

            try
            {
                StressProducers.RunDedicatedThreads(threadCount, threadIndex =>
                {
                    var baseId = threadIndex * eventsPerThread;
                    for (int i = 0; i < eventsPerThread; i++)
                    {
                        appender.DoAppend(StressEventFactory.CreatePlainEvent(baseId + i, "slow-downstream"));
                    }
                }, TimeSpan.FromSeconds(30));
            }
            finally
            {
                appender.Close();
            }

            sw.Stop();
            var heapDelta = GC.GetTotalMemory(forceFullCollection: false) - heapBefore;
            var unobserved = unobservedScope.Collect();
            var accounting = StressAssertions.AnalyzeEventIds(sink.SucceededEventIds, totalEvents);

            TestContext.Progress.WriteLine(
                $"[3.1_SlowDownstream] events={totalEvents}, batches={sink.TotalRequests}, peakInFlight={sink.PeakInFlight}, " +
                $"heapDeltaKB={heapDelta / 1024.0:F1}, errors={eventWriter.Errors.Count}, elapsedMs={sw.ElapsedMilliseconds}");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(accounting.IsExact, Is.True, accounting.Summary());
                Assert.That(sink.PeakInFlight, Is.GreaterThan(1), "Expected multiple concurrent in-flight requests under 50ms latency.");
                Assert.That(sink.CurrentInFlight, Is.EqualTo(0));
                Assert.That(eventWriter.Errors, Is.Empty);
                Assert.That(errorHandler.Errors, Is.Empty);
                Assert.That(unobserved, Is.Empty);
            }
        }

        [Test]
        [Category("Characterization")]
        [Property("Bug", "#3")]
        public void Group3_2_SlowDrain_Exceeds5sDisposeWindow()
        {
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var gateEntered = new ManualResetEventSlim(false);
            var handlerFinished = new ManualResetEventSlim(false);

            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();
            var handlerOptions = new StressHandlerOptions
            {
                Gate = gate,
                GateAppliesToSync = false,
                OnGateEntered = () => gateEntered.Set(),
                OnRequestFinally = () => handlerFinished.Set()
            };

            using var unobservedScope = new UnobservedExceptionScope();

            var appender = StressEventFactory.CreateRealAppender(sink, handlerOptions, eventWriter, errorHandler);
            appender.Servers.Add(new ServerData { Address = "localhost", Port = 9200 });
            appender.BulkSize = 10;
            appender.BulkIdleTimeout = -1;
            appender.ElasticSearchTimeout = 30_000;
            appender.ActivateOptions();

            long closeElapsedMs = 0;
            long blockedProducerMs = 0;

            try
            {
                for (int i = 0; i < 10; i++)
                {
                    appender.DoAppend(StressEventFactory.CreatePlainEvent(i, "gated-slow-drain"));
                }

                Assert.That(gateEntered.Wait(TimeSpan.FromSeconds(5)), Is.True, "Async bulk request never reached handler gate.");

                // Start a concurrent producer ~200ms after Close() starts to measure AppenderSkeleton lock blocking time.
                var producerStarted = new ManualResetEventSlim(false);
                var blockedProducer = new Thread(() =>
                {
                    Thread.Sleep(200);
                    var psw = Stopwatch.StartNew();
                    producerStarted.Set();
                    appender.DoAppend(StressEventFactory.CreatePlainEvent(999, "blocked-during-close"));
                    psw.Stop();
                    Volatile.Write(ref blockedProducerMs, psw.ElapsedMilliseconds);
                })
                { IsBackground = true, Name = "CloseBlockMeasurer" };

                blockedProducer.Start();

                var closeSw = Stopwatch.StartNew();
                appender.Close();
                closeSw.Stop();
                closeElapsedMs = closeSw.ElapsedMilliseconds;

                Assert.That(blockedProducer.Join(TimeSpan.FromSeconds(5)), Is.True, "Blocked producer thread did not return.");

                // Wait for the post-Dispose async continuation to complete (catch + finally) before asserting counts.
                Assert.That(handlerFinished.Wait(TimeSpan.FromSeconds(3)), Is.True, "Gated handler did not unwind after HttpClient.Dispose().");
                StressAssertions.WaitUntil(() => !eventWriter.Errors.IsEmpty && sink.CurrentInFlight == 0, TimeSpan.FromSeconds(2));
            }
            finally
            {
                gate.TrySetResult(true);
                gateEntered.Dispose();
                handlerFinished.Dispose();
            }

            var unobserved = unobservedScope.Collect();
            var errorSummary = string.Join("; ", eventWriter.Errors.Select(e => e.Describe()));

            TestContext.Progress.WriteLine(
                $"[3.2_SlowDrain_5sCutoff] closeElapsedMs={closeElapsedMs}, blockedProducerMs={blockedProducerMs}, " +
                $"succeededDocs={sink.SucceededEventIds.Count}, currentInFlight={sink.CurrentInFlight}, " +
                $"errors={eventWriter.Errors.Count} ({errorSummary}), appendErrors={errorHandler.Errors.Count}");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(closeElapsedMs, Is.InRange(4500, 8000),
                    $"Expected WebElasticClient.Dispose() 5s SpinWait cutoff (~5000ms), observed {closeElapsedMs}ms.");
                Assert.That(blockedProducerMs, Is.GreaterThanOrEqualTo(3500),
                    $"Expected concurrent DoAppend to be blocked by Close() holding AppenderSkeleton lock, observed {blockedProducerMs}ms.");
                Assert.That(sink.CurrentInFlight, Is.EqualTo(0), "In-flight count did not return to 0 after cancellation.");
                Assert.That(eventWriter.Errors, Is.Not.Empty, "Expected aborted in-flight batch to log an Error.");
                Assert.That(sink.SucceededEventIds, Is.Empty, "Expected gated batch to be aborted/lost after 5s cutoff.");
                Assert.That(errorHandler.Errors.Count, Is.EqualTo(1),
                    "Expected the blocked post-Close DoAppend to be rejected once via ErrorHandler.");
                Assert.That(unobserved, Is.Empty);
            }
        }

        [Test]
        [Category("Characterization")]
        public void Group3_3_Timeout_DoesNotLeakInFlight()
        {
            const int threadCount = 4;
            var eventsPerThread = 50 * StressScale.Multiplier;
            var totalEvents = threadCount * eventsPerThread;

            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();
            var handlerOptions = new StressHandlerOptions { LatencyMs = 400 };
            using var unobservedScope = new UnobservedExceptionScope();

            var appender = StressEventFactory.CreateRealAppender(sink, handlerOptions, eventWriter, errorHandler);
            appender.Servers.Add(new ServerData { Address = "localhost", Port = 9200 });
            appender.BulkSize = 20;
            appender.BulkIdleTimeout = 25;
            appender.ElasticSearchTimeout = 100;
            appender.ActivateOptions();

            long closeMs;
            try
            {
                StressProducers.RunDedicatedThreads(threadCount, threadIndex =>
                {
                    var baseId = threadIndex * eventsPerThread;
                    for (int i = 0; i < eventsPerThread; i++)
                    {
                        appender.DoAppend(StressEventFactory.CreatePlainEvent(baseId + i, "timeout-test"));
                    }
                }, TimeSpan.FromSeconds(15));
            }
            finally
            {
                var closeSw = Stopwatch.StartNew();
                appender.Close();
                closeSw.Stop();
                closeMs = closeSw.ElapsedMilliseconds;
            }

            var unobserved = unobservedScope.Collect();
            TestContext.Progress.WriteLine(
                $"[3.3_Timeout_NoLeak] events={totalEvents}, requests={sink.TotalRequests}, timedOut={sink.TimedOutRequests}, " +
                $"errors={eventWriter.Errors.Count}, currentInFlight={sink.CurrentInFlight}, closeMs={closeMs}, unobserved={unobserved.Count}");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(sink.TimedOutRequests, Is.GreaterThan(0), "Expected handler requests to be cancelled by ElasticSearchTimeout=100ms.");
                Assert.That(eventWriter.Errors, Is.Not.Empty, "Expected timeout errors logged via IExternalEventWriter.");
                Assert.That(sink.CurrentInFlight, Is.EqualTo(0), "In-flight count leaked after timeouts.");
                Assert.That(closeMs, Is.LessThan(2500),
                    $"Expected prompt Close() well under the 5s SpinWait timeout, took {closeMs}ms.");
                Assert.That(errorHandler.Errors, Is.Empty);
                Assert.That(unobserved, Is.Empty);
            }
        }

        [Test]
        public void Group3_4_FlakyDownstream_MixedFaults()
        {
            const int threadCount = 4;
            var eventsPerThread = 250 * StressScale.Multiplier;
            var totalEvents = threadCount * eventsPerThread;

            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();
            var handlerOptions = new StressHandlerOptions
            {
                YieldAsync = true,
                FaultSelector = seq =>
                {
                    // Deterministic 20-request cycle: 3 exceptions (15%), 3 HTTP 500 (15%), 3 partial errors (15%), 11 OK (55%).
                    var mod = seq % 20;
                    if (mod < 3)
                    {
                        return FaultDecision.Throw(new HttpRequestException($"Injected network error #{seq}"));
                    }

                    if (mod < 6)
                    {
                        return FaultDecision.Return(StressHttpMessageHandler.CreateServerErrorResponse());
                    }

                    if (mod < 9)
                    {
                        return FaultDecision.Return(StressHttpMessageHandler.CreatePartialErrorBulkResponse());
                    }

                    return FaultDecision.None;
                }
            };

            using var unobservedScope = new UnobservedExceptionScope();

            var appender = StressEventFactory.CreateRealAppender(sink, handlerOptions, eventWriter, errorHandler);
            appender.Servers.Add(new ServerData { Address = "localhost", Port = 9200 });
            appender.BulkSize = 25;
            appender.BulkIdleTimeout = 20;
            appender.ActivateOptions();

            var sw = Stopwatch.StartNew();
            try
            {
                StressProducers.RunDedicatedThreads(threadCount, threadIndex =>
                {
                    var baseId = threadIndex * eventsPerThread;
                    for (int i = 0; i < eventsPerThread; i++)
                    {
                        appender.DoAppend(StressEventFactory.CreatePlainEvent(baseId + i, "flaky-downstream"));
                    }
                }, TimeSpan.FromSeconds(30));
            }
            finally
            {
                appender.Close();
            }

            sw.Stop();
            var unobserved = unobservedScope.Collect();
            var unionIds = sink.SucceededEventIds.Concat(sink.FailedEventIds);
            var accounting = StressAssertions.AnalyzeEventIds(unionIds, totalEvents);

            TestContext.Progress.WriteLine(
                $"[3.4_FlakyDownstream] events={totalEvents}, batches={sink.TotalRequests}, failedBatches={sink.FailedRequests}, " +
                $"succeededDocs={sink.SucceededEventIds.Count}, failedDocs={sink.FailedEventIds.Count}, " +
                $"eventWriterErrors={eventWriter.Errors.Count}, appendErrors={errorHandler.Errors.Count}, elapsedMs={sw.ElapsedMilliseconds}");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(accounting.IsExact, Is.True, $"Union accounting mismatch: {accounting.Summary()}");
                Assert.That(sink.FailedRequests, Is.GreaterThan(0), "Expected faulted requests.");
                Assert.That(sink.SucceededEventIds.Count, Is.GreaterThan(0), "Expected healthy batches to succeed.");
                Assert.That(eventWriter.Errors.Count, Is.EqualTo(sink.FailedRequests),
                    $"Expected 1 Error per failed request (errors={eventWriter.Errors.Count}, failedRequests={sink.FailedRequests}).");
                Assert.That(errorHandler.Errors, Is.Empty);
                Assert.That(unobserved, Is.Empty);
            }
        }

        [Test]
        [Category("KnownBug")]
        [Property("Bug", "#2")]
        public void Group3_5_SerializationFailure_AsyncBatch()
        {
            RunSerializationFailureScenario(indexAsync: true, label: "3.5_SerializationFailure_Async");
        }

        [Test]
        [Category("Characterization")]
        [Property("Bug", "#2")]
        public void Group3_6_SerializationFailure_SyncControl()
        {
            RunSerializationFailureScenario(indexAsync: false, label: "3.6_SerializationFailure_SyncControl");
        }

        // =====================================================================
        // Group 4 — Lifecycle, Reconfiguration & Timer Overlap Hazards
        // =====================================================================

        [Test]
        [Category("RaceProbe")]
        [Property("Bug", "#3")]
        [Property("Bug", "#4")]
        public void Group4_1a_HotReconfiguration_RotatingServers_DuringLoad()
        {
            const int threadCount = 4;
            var eventsPerThread = 400 * StressScale.Multiplier;
            var totalEvents = threadCount * eventsPerThread;

            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();
            var handlerOptions = new StressHandlerOptions { YieldAsync = true, LatencyMs = 5 };
            using var unobservedScope = new UnobservedExceptionScope();

            var appender = StressEventFactory.CreateRealAppender(sink, handlerOptions, eventWriter, errorHandler);
            appender.Server = "server-0.local";
            appender.Port = 9200;
            appender.BulkSize = 20;
            appender.BulkIdleTimeout = 15;
            appender.ActivateOptions();

            var producersDone = 0;
            var reconfigCount = 0;
            Exception reconfigException = null;

            var reconfigThread = new Thread(() =>
            {
                try
                {
                    for (int r = 1; r <= 10 && Volatile.Read(ref producersDone) == 0; r++)
                    {
                        Thread.Sleep(15);
                        appender.Server = $"server-{r}.local";
                        appender.Port = 9200 + r;
                        appender.ActivateOptions();
                        Interlocked.Increment(ref reconfigCount);
                    }
                }
                catch (Exception ex)
                {
                    reconfigException = ex;
                }
            })
            { IsBackground = true, Name = "HotReconfigThread" };

            var sw = Stopwatch.StartNew();
            try
            {
                reconfigThread.Start();

                StressProducers.RunDedicatedThreads(threadCount, threadIndex =>
                {
                    var baseId = threadIndex * eventsPerThread;
                    for (int i = 0; i < eventsPerThread; i++)
                    {
                        appender.DoAppend(StressEventFactory.CreatePlainEvent(baseId + i, "hot-reconfig"));
                        if (i % 25 == 0)
                        {
                            Thread.Sleep(2);
                        }
                    }
                }, TimeSpan.FromSeconds(30));

                Volatile.Write(ref producersDone, 1);
                Assert.That(reconfigThread.Join(TimeSpan.FromSeconds(10)), Is.True, "Reconfig thread did not exit.");

                // Emit one final batch after the final ActivateOptions() to observe stale-host routing (#4).
                var postReconfigHostsBefore = new Dictionary<string, int>(sink.RequestsByHost);
                for (int i = 0; i < 40; i++)
                {
                    appender.DoAppend(StressEventFactory.CreatePlainEvent(totalEvents + i, "post-reconfig"));
                }

                appender.Close();

                var postReconfigHostsDelta = sink.RequestsByHost
                    .Select(kv => (Host: kv.Key, Delta: kv.Value - (postReconfigHostsBefore.TryGetValue(kv.Key, out var prev) ? prev : 0)))
                    .Where(x => x.Delta > 0)
                    .ToList();

                sw.Stop();
                var unobserved = unobservedScope.Collect();
                var accounting = StressAssertions.AnalyzeEventIds(sink.SucceededEventIds, totalEvents + 40);
                var raceHit = !accounting.IsExact || !eventWriter.Errors.IsEmpty || reconfigException != null;

                TestContext.Progress.WriteLine(
                    $"[4.1a_HotReconfig_Rotating] {(raceHit ? "RACE HIT" : "RACE NOT HIT")} | reconfigs={reconfigCount}, " +
                    $"serversCount={appender.Servers.Count}, handlersCreated/Disposed={sink.HandlersCreated}/{sink.HandlersDisposed}, " +
                    $"errors={eventWriter.Errors.Count}, accounting=({accounting.Summary()}), " +
                    $"postReconfigTraffic=[{string.Join(", ", postReconfigHostsDelta.Select(x => $"{x.Host}:{x.Delta}"))}], " +
                    $"elapsedMs={sw.ElapsedMilliseconds}");

                using (Assert.EnterMultipleScope())
                {
                    Assert.That(reconfigException, Is.Null, $"ActivateOptions threw: {reconfigException}");
                    Assert.That(accounting.IsExact, Is.True, accounting.Summary());
                    Assert.That(eventWriter.Errors, Is.Empty,
                        $"Errors during hot reconfig: {string.Join("; ", eventWriter.Errors.Take(5).Select(e => e.Describe()))}");
                    Assert.That(errorHandler.Errors, Is.Empty);
                    Assert.That(unobserved, Is.Empty);
                    Assert.That(sink.HandlersDisposed, Is.EqualTo(sink.HandlersCreated), "Expected all created handlers to be disposed.");
                }
            }
            catch
            {
                Volatile.Write(ref producersDone, 1);
                appender.Close();
                throw;
            }
        }

        [Test]
        public void Group4_1b_HotReconfiguration_SameServer_DoesNotDuplicate()
        {
            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();

            var appender = StressEventFactory.CreateRealAppender(sink, new StressHandlerOptions(), eventWriter, errorHandler);
            appender.Server = "elastic.local";
            appender.Port = 9200;
            appender.Path = "/es";
            appender.BulkIdleTimeout = -1;

            try
            {
                for (int i = 0; i < 10; i++)
                {
                    appender.ActivateOptions();
                }

                TestContext.Progress.WriteLine(
                    $"[4.1b_HotReconfig_SameServerDedup] activateCalls=10, serversCount={appender.Servers.Count}, " +
                    $"handlersCreated/Disposed={sink.HandlersCreated}/{sink.HandlersDisposed}");

                Assert.That(appender.Servers.Count, Is.EqualTo(1),
                    $"Expected AddOptionalServer() to deduplicate identical Server/Port/Path, saw {appender.Servers.Count} entries.");
            }
            finally
            {
                appender.Close();
            }
        }

        [Test]
        public void Group4_2a_Close_RespectsTimeoutToWaitForTimer()
        {
            var enteredPrepare = new ManualResetEventSlim(false);
            var releasePrepare = new ManualResetEventSlim(false);

            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();
            using var unobservedScope = new UnobservedExceptionScope();

            var appender = StressEventFactory.CreateRealAppender(sink, new StressHandlerOptions(), eventWriter, errorHandler);
            appender.Servers.Add(new ServerData { Address = "localhost", Port = 9200 });
            appender.BulkSize = 0;
            appender.BulkIdleTimeout = 10;
            appender.TimeoutToWaitForTimer = 100;
            appender.SerializeObjects = true;
            appender.ActivateOptions();

            long closeMs;
            try
            {
                var blockingPayload = new BlockingPropertyPayload(enteredPrepare, releasePrepare);
                appender.DoAppend(StressEventFactory.CreateObjectEvent(0, blockingPayload));

                Assert.That(enteredPrepare.Wait(TimeSpan.FromSeconds(5)), Is.True,
                    "Timer callback did not enter RequestFactory.PrepareRequest.");

                var sw = Stopwatch.StartNew();
                appender.Close();
                sw.Stop();
                closeMs = sw.ElapsedMilliseconds;
            }
            finally
            {
                releasePrepare.Set();
                // Wait briefly for the unblocked timer continuation to settle before exiting UnobservedExceptionScope.
                StressAssertions.WaitUntil(() => !eventWriter.Errors.IsEmpty || !sink.SucceededEventIds.IsEmpty, TimeSpan.FromSeconds(2));
                enteredPrepare.Dispose();
                releasePrepare.Dispose();
            }

            var unobserved = unobservedScope.Collect();
            TestContext.Progress.WriteLine(
                $"[4.2a_Close_TimeoutToWaitForTimer] configuredWaitMs=100, closeElapsedMs={closeMs}, " +
                $"errors={eventWriter.Errors.Count}, unobserved={unobserved.Count}");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(closeMs, Is.LessThan(1000),
                    $"Expected Close() to honor TimeoutToWaitForTimer=100ms (and NOT stall ~5000ms), took {closeMs}ms.");
                Assert.That(unobserved, Is.Empty);
            }
        }

        [Test]
        [Category("KnownBug")]
        [Property("Bug", "#3")]
        public void Group4_2b_Close_DuringTimerPrepareRequest_LosesBatch()
        {
            var enteredPrepare = new ManualResetEventSlim(false);
            var releasePrepare = new ManualResetEventSlim(false);

            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();
            using var unobservedScope = new UnobservedExceptionScope();

            var appender = StressEventFactory.CreateRealAppender(sink, new StressHandlerOptions(), eventWriter, errorHandler);
            appender.Servers.Add(new ServerData { Address = "localhost", Port = 9200 });
            appender.BulkSize = 0;
            appender.BulkIdleTimeout = 10;
            appender.TimeoutToWaitForTimer = 100;
            appender.SerializeObjects = true;
            appender.ActivateOptions();

            try
            {
                var blockingPayload = new BlockingPropertyPayload(enteredPrepare, releasePrepare);
                appender.DoAppend(StressEventFactory.CreateObjectEvent(0, blockingPayload));

                Assert.That(enteredPrepare.Wait(TimeSpan.FromSeconds(5)), Is.True,
                    "Timer callback did not enter RequestFactory.PrepareRequest.");

                // Close() times out waiting for timer (~100ms) and disposes _client while _inFlight == 0.
                appender.Close();
            }
            finally
            {
                releasePrepare.Set();
                StressAssertions.WaitUntil(
                    () => eventWriter.Errors.Any(e => e.Exception is ObjectDisposedException) || !sink.SucceededEventIds.IsEmpty,
                    TimeSpan.FromSeconds(3));
                enteredPrepare.Dispose();
                releasePrepare.Dispose();
            }

            var unobserved = unobservedScope.Collect();
            var disposedErrors = eventWriter.Errors.Count(e => e.Exception is ObjectDisposedException);

            TestContext.Progress.WriteLine(
                $"[4.2b_Close_PrepareRequestRace] delivered={sink.SucceededEventIds.Count}, " +
                $"objectDisposedErrors={disposedErrors}, totalErrors={eventWriter.Errors.Count}, unobserved={unobserved.Count}");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(sink.SucceededEventIds.Count, Is.EqualTo(1),
                    $"Expected batch to be delivered rather than lost to premature Dispose() (ObjectDisposedException errors={disposedErrors}).");
                Assert.That(eventWriter.Errors, Is.Empty,
                    $"Unexpected errors: {string.Join("; ", eventWriter.Errors.Select(e => e.Describe()))}");
                Assert.That(unobserved, Is.Empty);
            }
        }

        [Test]
        [Category("KnownBug")]
        [Property("Bug", "#3")]
        public void Group4_3_ActivateOptions_DuringTimerPrepareRequest_LosesBatch()
        {
            var enteredPrepare = new ManualResetEventSlim(false);
            var releasePrepare = new ManualResetEventSlim(false);

            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();
            using var unobservedScope = new UnobservedExceptionScope();

            var appender = StressEventFactory.CreateRealAppender(sink, new StressHandlerOptions(), eventWriter, errorHandler);
            appender.Servers.Add(new ServerData { Address = "localhost", Port = 9200 });
            appender.BulkSize = 0;
            appender.BulkIdleTimeout = 10;
            appender.SerializeObjects = true;
            appender.ActivateOptions();

            try
            {
                var blockingPayload = new BlockingPropertyPayload(enteredPrepare, releasePrepare);
                appender.DoAppend(StressEventFactory.CreateObjectEvent(0, blockingPayload));

                Assert.That(enteredPrepare.Wait(TimeSpan.FromSeconds(5)), Is.True,
                    "Timer callback did not enter RequestFactory.PrepareRequest.");

                // ActivateOptions() is NOT under AppenderSkeleton lock and immediately disposes oldClient while _inFlight == 0.
                appender.ActivateOptions();
            }
            finally
            {
                releasePrepare.Set();
                StressAssertions.WaitUntil(
                    () => eventWriter.Errors.Any(e => e.Exception is ObjectDisposedException) || !sink.SucceededEventIds.IsEmpty,
                    TimeSpan.FromSeconds(3));
                appender.Close();
                enteredPrepare.Dispose();
                releasePrepare.Dispose();
            }

            var unobserved = unobservedScope.Collect();
            var disposedErrors = eventWriter.Errors.Count(e => e.Exception is ObjectDisposedException);

            TestContext.Progress.WriteLine(
                $"[4.3_ActivateOptions_PrepareRequestRace] delivered={sink.SucceededEventIds.Count}, " +
                $"objectDisposedErrors={disposedErrors}, totalErrors={eventWriter.Errors.Count}, unobserved={unobserved.Count}");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(sink.SucceededEventIds.Count, Is.EqualTo(1),
                    $"Expected batch to be delivered rather than lost to premature oldClient.Dispose() (ObjectDisposedException errors={disposedErrors}).");
                Assert.That(eventWriter.Errors, Is.Empty,
                    $"Unexpected errors: {string.Join("; ", eventWriter.Errors.Select(e => e.Describe()))}");
                Assert.That(unobserved, Is.Empty);
            }
        }

        [Test]
        public void Group4_4_RapidCreateBurstCloseCycles()
        {
            const int cycles = 20;
            const int threadCount = 4;
            var eventsPerThread = 50 * StressScale.Multiplier;
            var eventsPerCycle = threadCount * eventsPerThread;

            using var unobservedScope = new UnobservedExceptionScope();
            var totalSw = Stopwatch.StartNew();
            long maxCycleMs = 0;
            var failedCycles = new List<string>();

            for (int c = 0; c < cycles; c++)
            {
                var cycleSw = Stopwatch.StartNew();
                var sink = new StressMetricsSink();
                var eventWriter = new RecordingEventWriter();
                var errorHandler = new RecordingErrorHandler();

                var appender = StressEventFactory.CreateRealAppender(sink, new StressHandlerOptions { YieldAsync = true }, eventWriter, errorHandler);
                appender.Servers.Add(new ServerData { Address = "localhost", Port = 9200 });
                appender.BulkSize = 25;
                appender.BulkIdleTimeout = 15;
                appender.TimeoutToWaitForTimer = 500;
                appender.ActivateOptions();

                try
                {
                    StressProducers.RunDedicatedThreads(threadCount, threadIndex =>
                    {
                        var baseId = threadIndex * eventsPerThread;
                        for (int i = 0; i < eventsPerThread; i++)
                        {
                            appender.DoAppend(StressEventFactory.CreatePlainEvent(baseId + i, $"cycle-{c}"));
                        }
                    }, TimeSpan.FromSeconds(10));
                }
                finally
                {
                    appender.Close();
                }

                cycleSw.Stop();
                if (cycleSw.ElapsedMilliseconds > maxCycleMs)
                {
                    maxCycleMs = cycleSw.ElapsedMilliseconds;
                }

                var accounting = StressAssertions.AnalyzeEventIds(sink.SucceededEventIds, eventsPerCycle);
                if (!accounting.IsExact || !eventWriter.Errors.IsEmpty || !errorHandler.Errors.IsEmpty ||
                    sink.HandlersDisposed != sink.HandlersCreated || cycleSw.ElapsedMilliseconds > 5000)
                {
                    failedCycles.Add($"cycle={c} ({accounting.Summary()}, errors={eventWriter.Errors.Count}, appendErrors={errorHandler.Errors.Count}, ms={cycleSw.ElapsedMilliseconds})");
                }
            }

            totalSw.Stop();
            var unobserved = unobservedScope.Collect();

            TestContext.Progress.WriteLine(
                $"[4.4_RapidCreateBurstClose] cycles={cycles}, eventsPerCycle={eventsPerCycle}, " +
                $"maxCycleMs={maxCycleMs}, totalMs={totalSw.ElapsedMilliseconds}, failedCycles={failedCycles.Count}, unobserved={unobserved.Count}");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(failedCycles, Is.Empty, string.Join("; ", failedCycles.Take(5)));
                Assert.That(unobserved, Is.Empty);
            }
        }

        [Test]
        [Category("RaceProbe")]
        [Property("Bug", "#1")]
        public void Group4_5_OverlappingTimerTicks_SlowClient()
        {
            const int threadCount = 4;
            var durationMs = 500 * StressScale.Multiplier;

            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();
            var handlerOptions = new StressHandlerOptions { LatencyMs = 30 };
            using var unobservedScope = new UnobservedExceptionScope();

            var appender = StressEventFactory.CreateRealAppender(sink, handlerOptions, eventWriter, errorHandler);
            appender.Servers.Add(new ServerData { Address = "localhost", Port = 9200 });
            appender.BulkSize = 0;
            appender.BulkIdleTimeout = 5;
            appender.ActivateOptions();

            var nextId = -1;
            var sw = Stopwatch.StartNew();

            try
            {
                // Producers stop and join BEFORE Close() so post-close rejections don't cause false failures.
                StressProducers.RunDedicatedThreads(threadCount, _ =>
                {
                    while (sw.ElapsedMilliseconds < durationMs)
                    {
                        var id = Interlocked.Increment(ref nextId);
                        appender.DoAppend(StressEventFactory.CreatePlainEvent(id, "overlapping-timer"));
                        Thread.Sleep(1);
                    }
                }, TimeSpan.FromSeconds(15));
            }
            finally
            {
                appender.Close();
            }

            sw.Stop();
            var totalProduced = Volatile.Read(ref nextId) + 1;
            var unobserved = unobservedScope.Collect();
            var accounting = StressAssertions.AnalyzeEventIds(sink.SucceededEventIds, totalProduced);
            var raceHit = !accounting.IsExact || !eventWriter.Errors.IsEmpty || unobserved.Count > 0;

            TestContext.Progress.WriteLine(
                $"[4.5_OverlappingTimerTicks] {(raceHit ? "RACE HIT" : "RACE NOT HIT")} | produced={totalProduced}, " +
                $"batches={sink.TotalRequests}, peakInFlight={sink.PeakInFlight}, accounting=({accounting.Summary()}), " +
                $"errors={eventWriter.Errors.Count}, unobserved={unobserved.Count}, elapsedMs={sw.ElapsedMilliseconds}");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(totalProduced, Is.GreaterThan(0));
                Assert.That(accounting.IsExact, Is.True, accounting.Summary());
                Assert.That(eventWriter.Errors, Is.Empty);
                Assert.That(errorHandler.Errors, Is.Empty);
                Assert.That(unobserved, Is.Empty);
            }
        }

        [Test]
        [Property("Bug", "#9")]
        public void Group4_6_ConcurrentCloseDuringAppend_AccountsForAllEvents()
        {
            const int threadCount = 4;
            var eventsPerThread = 500 * StressScale.Multiplier;
            var totalEvents = threadCount * eventsPerThread;

            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();
            using var unobservedScope = new UnobservedExceptionScope();

            var appender = StressEventFactory.CreateRealAppender(sink, new StressHandlerOptions { YieldAsync = true }, eventWriter, errorHandler);
            appender.Servers.Add(new ServerData { Address = "localhost", Port = 9200 });
            appender.BulkSize = 25;
            appender.BulkIdleTimeout = 20;
            appender.ActivateOptions();

            var closeThread = new Thread(() =>
            {
                Thread.Sleep(15);
                appender.Close();
            })
            { IsBackground = true, Name = "ConcurrentCloser" };

            closeThread.Start();

            StressProducers.RunDedicatedThreads(threadCount, threadIndex =>
            {
                var baseId = threadIndex * eventsPerThread;
                for (int i = 0; i < eventsPerThread; i++)
                {
                    appender.DoAppend(StressEventFactory.CreatePlainEvent(baseId + i, "concurrent-close"));
                    if (i % 20 == 0)
                    {
                        Thread.Sleep(1);
                    }
                }
            }, TimeSpan.FromSeconds(30));

            Assert.That(closeThread.Join(TimeSpan.FromSeconds(10)), Is.True, "Concurrent close thread timed out.");

            var unobserved = unobservedScope.Collect();
            var delivered = sink.SucceededEventIds.Count;
            var closedRejections = errorHandler.Errors.Count(e =>
                e.Message != null && e.Message.IndexOf("closed", StringComparison.OrdinalIgnoreCase) >= 0);
            var otherAppendErrors = errorHandler.Errors.Count - closedRejections;

            TestContext.Progress.WriteLine(
                $"[4.6_ConcurrentCloseDuringAppend] total={totalEvents}, delivered={delivered}, " +
                $"rejectedAfterClose={closedRejections}, otherAppendErrors={otherAppendErrors}, " +
                $"eventWriterErrors={eventWriter.Errors.Count}, unobserved={unobserved.Count}");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(otherAppendErrors, Is.EqualTo(0),
                    $"Unexpected non-closed append errors: {string.Join("; ", errorHandler.Errors.Where(e => e.Message == null || e.Message.IndexOf("closed", StringComparison.OrdinalIgnoreCase) < 0).Take(5).Select(e => e.Describe()))}");
                Assert.That(delivered + closedRejections, Is.EqualTo(totalEvents),
                    $"Expected delivered ({delivered}) + closedRejections ({closedRejections}) == total ({totalEvents}).");
                Assert.That(eventWriter.Errors, Is.Empty);
                Assert.That(unobserved, Is.Empty);
            }
        }

        // =====================================================================
        // Private Helpers
        // =====================================================================

        private static long RunBoundaryBenchmark(int threadCount, int eventsPerThread, Type callerBoundary, out bool ok)
        {
            var totalEvents = threadCount * eventsPerThread;
            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();
            using var unobservedScope = new UnobservedExceptionScope();

            var appender = StressEventFactory.CreateRealAppender(sink, new StressHandlerOptions { YieldAsync = true }, eventWriter, errorHandler);
            appender.Servers.Add(new ServerData { Address = "localhost", Port = 9200 });
            appender.BulkSize = 200;
            appender.BulkIdleTimeout = 50;
            appender.FixedFields = FixFlags.Partial;
            appender.SerializeObjects = true;
            appender.ActivateOptions();

            var sw = Stopwatch.StartNew();
            try
            {
                StressProducers.RunDedicatedThreads(threadCount, threadIndex =>
                {
                    var baseId = threadIndex * eventsPerThread;
                    for (int i = 0; i < eventsPerThread; i++)
                    {
                        var id = baseId + i;
                        var evt = StressEventFactory.CreateObjectEvent(
                            id,
                            new StressPayload { Id = id, Tenant = "T", Text = "bench" },
                            exception: null,
                            callerStackBoundary: callerBoundary);
                        appender.DoAppend(evt);
                    }
                }, TimeSpan.FromSeconds(60));
            }
            finally
            {
                appender.Close();
            }

            sw.Stop();
            var unobserved = unobservedScope.Collect();
            var accounting = StressAssertions.AnalyzeEventIds(sink.SucceededEventIds, totalEvents);
            ok = accounting.IsExact && eventWriter.Errors.IsEmpty && errorHandler.Errors.IsEmpty && unobserved.Count == 0;
            return sw.ElapsedMilliseconds;
        }

        private static void RunSerializationFailureScenario(bool indexAsync, string label)
        {
            var sink = new StressMetricsSink();
            var eventWriter = new RecordingEventWriter();
            var errorHandler = new RecordingErrorHandler();
            using var unobservedScope = new UnobservedExceptionScope();

            var appender = StressEventFactory.CreateRealAppender(sink, new StressHandlerOptions { YieldAsync = true }, eventWriter, errorHandler);
            appender.Servers.Add(new ServerData { Address = "localhost", Port = 9200 });
            appender.BulkSize = 10;
            appender.BulkIdleTimeout = -1;
            appender.IndexAsync = indexAsync;
            appender.SerializeObjects = true;
            appender.ActivateOptions();

            try
            {
                // Batch 1: 9 healthy events + 1 poison object (safe ToString, throwing getter during JsonConvert.SerializeObject).
                for (int i = 0; i < 9; i++)
                {
                    appender.DoAppend(StressEventFactory.CreatePlainEvent(i, "healthy-in-poison-batch"));
                }

                appender.DoAppend(StressEventFactory.CreateObjectEvent(9, new ThrowingGetterPayload()));

                // Batch 2: 10 healthy events to verify the appender is not wedged after Batch 1 fails.
                for (int i = 10; i < 20; i++)
                {
                    appender.DoAppend(StressEventFactory.CreatePlainEvent(i, "healthy-batch-2"));
                }
            }
            finally
            {
                appender.Close();
            }

            var unobserved = unobservedScope.Collect();
            var receivedSet = new HashSet<int>(sink.SucceededEventIds);
            var batch1Delivered = Enumerable.Range(0, 10).Count(receivedSet.Contains);
            var batch2Delivered = Enumerable.Range(10, 10).Count(receivedSet.Contains);

            TestContext.Progress.WriteLine(
                $"[{label}] indexAsync={indexAsync}, batch1Delivered={batch1Delivered}/10 (9 healthy lost with 1 poison), " +
                $"batch2Delivered={batch2Delivered}/10, eventWriterErrors={eventWriter.Errors.Count}, " +
                $"appendErrors={errorHandler.Errors.Count}, unobserved={unobserved.Count}");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(batch2Delivered, Is.EqualTo(10), "Batch 2 healthy events should still be delivered.");
                Assert.That(eventWriter.Errors.Count, Is.GreaterThanOrEqualTo(1),
                    "Expected serialization failure to be reported via IExternalEventWriter.Error.");
                Assert.That(errorHandler.Errors, Is.Empty);
                Assert.That(unobserved, Is.Empty,
                    $"Expected 0 UnobservedTaskException(s), observed {unobserved.Count}: {string.Join("; ", unobserved.Select(e => e.GetBaseException().Message))}");
            }
        }

        private sealed class StressPayload
        {
            public int Id { get; init; }
            public string Tenant { get; init; }
            public string Text { get; init; }

            public override string ToString() => Text;
        }

        private sealed class ThrowingGetterPayload
        {
            public string ExplodingProperty => throw new InvalidOperationException("Boom during JSON serialization");

            public override string ToString() => "safe-rendered-message";
        }

        private sealed class BlockingPropertyPayload
        {
            private readonly ManualResetEventSlim _entered;
            private readonly ManualResetEventSlim _release;

            public BlockingPropertyPayload(ManualResetEventSlim entered, ManualResetEventSlim release)
            {
                _entered = entered;
                _release = release;
            }

            public string BlockingProperty
            {
                get
                {
                    _entered.Set();
                    _release.Wait(TimeSpan.FromSeconds(10));
                    return "unblocked";
                }
            }

            public override string ToString() => "blocking-payload";
        }
    }
}
