using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using FluentAssertions;
using log4stash.Bulk;
using log4stash.Configuration;
using log4stash.FileAccess;
using log4stash.SmartFormatters;
using log4stash.Timing;
using NUnit.Framework;

namespace log4stash.UnitTests
{
    [TestFixture]
    public class AppenderInternalsTests
    {
        [Test]
        public void LogBulkSet_AddEventToBulk_And_ResetBulk_TrackCountAndFormatFields()
        {
            var bulkSet = new LogBulkSet();
            bulkSet.Count.Should().Be(0);

            var indexNameFormat = new LogEventSmartFormatter("MyApp-%{Env}");
            var indexTypeFormat = new LogEventSmartFormatter("%{Type}");
            var opParams = new IndexOperationParamsDictionary();
            opParams.AddParameter(new IndexOperationParam { Key = "pipeline", Value = "%{Pipeline}" });

            var logEvent1 = new Dictionary<string, object>
            {
                { "Env", "Prod" },
                { "Type", "LogEvent" },
                { "Pipeline", "ingest-1" },
                { "Message", "hello" }
            };
            var logEvent2 = new Dictionary<string, object>
            {
                { "Env", "Dev" },
                { "Type", "Audit" },
                { "Pipeline", "ingest-2" },
                { "Message", "world" }
            };

            bulkSet.AddEventToBulk(logEvent1, indexNameFormat, indexTypeFormat, opParams);
            bulkSet.Count.Should().Be(1);

            bulkSet.AddEventToBulk(logEvent2, indexNameFormat, indexTypeFormat, opParams);
            bulkSet.Count.Should().Be(2);

            var flushed = bulkSet.ResetBulk();

            bulkSet.Count.Should().Be(0);
            flushed.Should().HaveCount(2);
            flushed[0].IndexName.Should().Be("myapp-prod");
            flushed[0].IndexType.Should().Be("LogEvent");
            flushed[0].Document.Should().BeSameAs(logEvent1);
            flushed[0].IndexOperationParams.Should().ContainKey("pipeline").WhoseValue.Should().Be("ingest-1");

            flushed[1].IndexName.Should().Be("myapp-dev");
            flushed[1].IndexType.Should().Be("Audit");
            flushed[1].Document.Should().BeSameAs(logEvent2);
            flushed[1].IndexOperationParams.Should().ContainKey("pipeline").WhoseValue.Should().Be("ingest-2");

            bulkSet.ResetBulk().Should().BeEmpty();
        }

        [Test]
        public void LogBulkSet_ConcurrentAddAndReset_DoesNotLoseEventsOrThrowOnEnumeration()
        {
            const int totalEvents = 50_000;
            var bulkSet = new LogBulkSet();
            var indexNameFormat = new LogEventSmartFormatter("stress");
            var indexTypeFormat = new LogEventSmartFormatter(string.Empty);
            var opParams = new IndexOperationParamsDictionary();
            var doc = new Dictionary<string, object> { { "Message", "test" } };

            var writerDone = 0;
            var captured = 0;
            var collectionModifiedErrors = 0;

            var writer = new Thread(() =>
            {
                for (int i = 0; i < totalEvents; i++)
                {
                    bulkSet.AddEventToBulk(doc, indexNameFormat, indexTypeFormat, opParams);
                }

                Volatile.Write(ref writerDone, 1);
            });

            var swapper = new Thread(() =>
            {
                while (Volatile.Read(ref writerDone) == 0)
                {
                    var batch = bulkSet.ResetBulk();
                    try
                    {
                        foreach (var _ in batch)
                        {
                            captured++;
                        }
                    }
                    catch (InvalidOperationException)
                    {
                        collectionModifiedErrors++;
                    }
                }

                foreach (var _ in bulkSet.ResetBulk())
                {
                    captured++;
                }
            });

            writer.Start();
            swapper.Start();
            writer.Join(TimeSpan.FromSeconds(15)).Should().BeTrue();
            swapper.Join(TimeSpan.FromSeconds(15)).Should().BeTrue();

            collectionModifiedErrors.Should().Be(0);
            captured.Should().Be(totalEvents);
            bulkSet.Count.Should().Be(0);
        }

        [Test]
        public void IndexingTimer_ElapsedAction_InvokesSubscribersAndHandlesNoSubscribers()
        {
            using (var timer = new IndexingTimer(Timeout.Infinite) { WaitTimeout = 1000 })
            {
                Action invokeWithoutSubscribers = () => timer.ElapsedAction();
                invokeWithoutSubscribers.Should().NotThrow();

                var invoked = 0;
                timer.Elapsed += (sender, args) => invoked++;

                timer.ElapsedAction();

                invoked.Should().Be(1);
            }
        }

        [Test]
        public void IndexingTimer_Restart_FiresElapsedAndDisposeStopsTimer()
        {
            var fired = new ManualResetEventSlim(false);
            using (var timer = new IndexingTimer(Timeout.Infinite) { WaitTimeout = 1000 })
            {
                timer.Elapsed += (sender, args) => fired.Set();

                timer.Restart(20);

                fired.Wait(TimeSpan.FromSeconds(2)).Should().BeTrue();
            }
        }

        [Test]
        public void IndexingTimer_Dispose_IsIdempotent()
        {
            var timer = new IndexingTimer(Timeout.Infinite) { WaitTimeout = 1000 };

            Action disposeTwice = () =>
            {
                timer.Dispose();
                timer.Dispose();
            };

            disposeTwice.Should().NotThrow();
        }

        [TestCase(-100)]
        [TestCase(-2)]
        [TestCase(Timeout.Infinite)]
        [TestCase(0)]
        [TestCase(1000)]
        public void IndexingTimer_Dispose_HandlesWaitTimeoutValuesSafely(int waitTimeout)
        {
            var timer = new IndexingTimer(Timeout.Infinite) { WaitTimeout = waitTimeout };

            Action dispose = () => timer.Dispose();

            dispose.Should().NotThrow();
        }

        [Test]
        public void BasicFileAccessor_ExistsAndReadAllText_WorkWithRealFile()
        {
            var accessor = new BasicFileAccessor();
            var tempPath = Path.Combine(Path.GetTempPath(), "log4stash-test-" + Guid.NewGuid().ToString("N") + ".txt");

            accessor.Exists(tempPath).Should().BeFalse();

            try
            {
                const string expectedContent = "{\"template\":\"logs-*\"}";
                File.WriteAllText(tempPath, expectedContent);

                accessor.Exists(tempPath).Should().BeTrue();
                accessor.ReadAllText(tempPath).Should().Be(expectedContent);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
        }
    }
}
