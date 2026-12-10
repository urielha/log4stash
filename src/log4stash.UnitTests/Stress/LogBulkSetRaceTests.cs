using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using log4stash.Bulk;
using log4stash.Configuration;
using log4stash.SmartFormatters;
using NUnit.Framework;

namespace log4stash.UnitTests.Stress
{
    [TestFixture]
    [Category("Stress")]
    [NonParallelizable]
    public class LogBulkSetRaceTests
    {
        [Test]
        [Category("RaceProbe")]
        [Property("Bug", "#1")]
        public void AddEventToBulk_vs_ResetBulk_NoLateAdds()
        {
            var totalEvents = 1_000_000 * StressScale.Multiplier;
            var bulk = new LogBulkSet();
            var indexName = new LogEventSmartFormatter("stress");
            var indexType = new LogEventSmartFormatter(string.Empty);
            var opParams = new IndexOperationParamsDictionary();
            var sampleDoc = new Dictionary<string, object> { ["Message"] = "race" };

            var writerDone = 0;
            long swaps = 0;
            long capturedAtSwap = 0;
            long lateAdds = 0;
            long finalSum = 0;
            long collectionModifiedErrors = 0;
            Exception firstException = null;

            // Fixed-size ring holds recently swapped lists long enough for any late Add to complete,
            // without retaining millions of empty lists in memory.
            const int ringSize = 256;
            var ring = new (List<InnerBulkOperation> Batch, int SnapshotCount)[ringSize];
            var ringIndex = 0;

            var sw = Stopwatch.StartNew();
            using var startBarrier = new Barrier(2);

            var writer = new Thread(() =>
            {
                startBarrier.SignalAndWait(TimeSpan.FromSeconds(5));
                for (int i = 0; i < totalEvents; i++)
                {
                    bulk.AddEventToBulk(sampleDoc, indexName, indexType, opParams);
                }

                Volatile.Write(ref writerDone, 1);
            })
            {
                IsBackground = true,
                Name = "LogBulkSet-Writer"
            };

            var swapper = new Thread(() =>
            {
                startBarrier.SignalAndWait(TimeSpan.FromSeconds(5));
                while (Volatile.Read(ref writerDone) == 0)
                {
                    var batch = bulk.ResetBulk();
                    swaps++;

                    var snapshotCount = batch.Count;
                    capturedAtSwap += snapshotCount;

                    if (snapshotCount > 0)
                    {
                        try
                        {
                            // Mimics RequestFactory.PrepareBulk enumerating immediately after ResetBulk().
                            foreach (var _ in batch)
                            {
                            }
                        }
                        catch (InvalidOperationException ex)
                        {
                            collectionModifiedErrors++;
                            firstException ??= ex;
                        }
                    }

                    var slot = ringIndex % ringSize;
                    var evicted = ring[slot];
                    if (evicted.Batch != null)
                    {
                        var postCount = evicted.Batch.Count;
                        finalSum += postCount;
                        if (postCount > evicted.SnapshotCount)
                        {
                            lateAdds += postCount - evicted.SnapshotCount;
                        }
                    }

                    ring[slot] = (batch, snapshotCount);
                    ringIndex++;
                }

                // Drain remaining ring entries and any final buffered items.
                for (int i = 0; i < ringSize; i++)
                {
                    var entry = ring[i];
                    if (entry.Batch != null)
                    {
                        var postCount = entry.Batch.Count;
                        finalSum += postCount;
                        if (postCount > entry.SnapshotCount)
                        {
                            lateAdds += postCount - entry.SnapshotCount;
                        }
                    }
                }

                var tail = bulk.ResetBulk();
                capturedAtSwap += tail.Count;
                finalSum += tail.Count;
            })
            {
                IsBackground = true,
                Name = "LogBulkSet-Swapper"
            };

            writer.Start();
            swapper.Start();

            Assert.That(writer.Join(TimeSpan.FromSeconds(30)), Is.True, "Writer thread timed out.");
            Assert.That(swapper.Join(TimeSpan.FromSeconds(30)), Is.True, "Swapper thread timed out.");
            sw.Stop();

            var raceHit = lateAdds > 0 || collectionModifiedErrors > 0 || capturedAtSwap != totalEvents;
            TestContext.Progress.WriteLine(
                $"[0.1 LogBulkSetRace] {(raceHit ? "RACE HIT" : "RACE NOT HIT")} | events={totalEvents}, swaps={swaps}, " +
                $"capturedAtSwap={capturedAtSwap}, finalSum={finalSum}, lateAdds={lateAdds}, " +
                $"collectionModified={collectionModifiedErrors}, elapsedMs={sw.ElapsedMilliseconds}" +
                (firstException != null ? $", firstEx={firstException.GetType().Name}: {firstException.Message}" : string.Empty));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(collectionModifiedErrors, Is.EqualTo(0),
                    $"Expected 0 CollectionModified errors during enumeration after ResetBulk, saw {collectionModifiedErrors}.");
                Assert.That(lateAdds, Is.EqualTo(0),
                    $"Expected 0 late adds landing in already-swapped lists, saw {lateAdds}.");
                Assert.That(capturedAtSwap, Is.EqualTo(totalEvents),
                    $"Expected capturedAtSwap == {totalEvents}, saw {capturedAtSwap} (finalSum={finalSum}, lost={totalEvents - capturedAtSwap}).");
                Assert.That(finalSum, Is.EqualTo(totalEvents),
                    $"Expected finalSum == {totalEvents}, saw {finalSum}.");
            }
        }
    }
}
