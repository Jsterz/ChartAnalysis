using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class HourlyVolumeMergeTests
{
    private static readonly DateTime Start = new(2026, 12, 1, 0, 0, 0);

    [TestMethod]
    public void MergeHourlyCandidates_EqualLengthZeroVolumeNativePrimaryAndDerivedDonor_KeepsPrimaryOhlcFillsVolume()
    {
        var yahooBars = Enumerable.Range(0, 120)
            .Select(i => Bar(Start.AddHours(i), 100 + i, 102 + i, 99 + i, 101 + i, 0))
            .ToList();

        var fiveMinuteBars = new List<PriceBar>();
        for (var i = 0; i < 120; i++)
        {
            var hour = Start.AddHours(i);
            var open = 1000 + i;
            fiveMinuteBars.Add(Bar(hour, open, open + 5, open - 2, open + 2, 10));
            fiveMinuteBars.Add(Bar(hour.AddMinutes(5), open + 2, open + 6, open + 1, open + 4, 20));
        }

        var stitched = ChartHourlyStitcher.Stitch(fiveMinuteBars, null);
        Assert.AreEqual(120, stitched.Count);

        var merged = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Yahoo Finance", yahooBars, 98.5),
                Candidate("Eastmoney", stitched, 99.5, "5m"),
            },
            null);

        Assert.IsNotNull(merged);
        Assert.AreEqual(120, merged!.Bars.Count);
        Assert.IsTrue(merged.Bars.All(bar => bar.Volume > 0));
        for (var i = 0; i < 120; i++)
        {
            Assert.AreEqual(Start.AddHours(i), merged.Bars[i].Time);
            Assert.AreEqual(100 + i, merged.Bars[i].Open);
            Assert.AreEqual(102 + i, merged.Bars[i].High);
            Assert.AreEqual(99 + i, merged.Bars[i].Low);
            Assert.AreEqual(101 + i, merged.Bars[i].Close);
        }
        Assert.AreEqual(stitched[0].Volume, merged.Bars[0].Volume);
        Assert.AreEqual(stitched[119].Volume, merged.Bars[119].Volume);
        Assert.AreEqual("Yahoo Finance + Eastmoney 5m→60m", merged.Source);
        Assert.AreEqual(98.5, merged.PreviousClose);
    }

    [TestMethod]
    public void MergeHourlyCandidates_ShorterDerivedDonor_FillsOnlyOverlappingZeroVolumeBars_KeepsPrimaryOhlc()
    {
        var primaryBars = Enumerable.Range(0, 100)
            .Select(i => Bar(
                Start.AddHours(i),
                200 + i,
                202 + i,
                198 + i,
                201 + i,
                i < 60 ? 100 : 0))
            .ToList();
        var donorBars = Enumerable.Range(0, 30)
            .Select(i => Bar(
                Start.AddHours(70 + i).AddMinutes(30),
                400 + i,
                405 + i,
                395 + i,
                403 + i,
                50))
            .ToList();

        var merged = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Eastmoney", primaryBars, 1.5),
                Candidate("Yahoo Finance", donorBars, null, "5m"),
            },
            null);

        Assert.IsNotNull(merged);
        Assert.AreEqual(100, merged!.Bars.Count);
        for (var i = 0; i < 70; i++)
        {
            Assert.AreEqual(201 + i, merged.Bars[i].Close);
            Assert.AreEqual(i < 60 ? 100 : 0, merged.Bars[i].Volume);
        }

        for (var i = 0; i < 30; i++)
        {
            var bar = merged.Bars[70 + i];
            Assert.AreEqual(Start.AddHours(70 + i), bar.Time);
            Assert.AreEqual(200 + 70 + i, bar.Open);
            Assert.AreEqual(202 + 70 + i, bar.High);
            Assert.AreEqual(198 + 70 + i, bar.Low);
            Assert.AreEqual(201 + 70 + i, bar.Close);
            Assert.AreEqual(50, bar.Volume);
        }

        Assert.AreEqual("Eastmoney + Yahoo Finance 5m→60m", merged.Source);
        Assert.AreEqual(1.5, merged.PreviousClose);
    }

    [TestMethod]
    public void MergeHourlyCandidates_LongestVolumeBearingPrimary_KeepsPrimaryVolume()
    {
        var eastmoneyBars = Enumerable.Range(0, 120)
            .Select(i => Bar(Start.AddHours(i), 300 + i, 302 + i, 298 + i, 301 + i, 500 + i))
            .ToList();
        var yahooBars = Enumerable.Range(0, 100)
            .Select(i => Bar(Start.AddHours(i), 200 + i, 202 + i, 198 + i, 201 + i, 0))
            .ToList();
        var donorBars = Enumerable.Range(0, 80)
            .Select(i => Bar(Start.AddHours(i), 400 + i, 405 + i, 395 + i, 403 + i, 50))
            .ToList();

        var merged = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Eastmoney", eastmoneyBars, 7.5),
                Candidate("Yahoo Finance", yahooBars, 7.1),
                Candidate("Eastmoney", donorBars, 7.2),
            },
            null);

        Assert.IsNotNull(merged);
        Assert.AreEqual(120, merged!.Bars.Count);
        for (var i = 0; i < 120; i++)
        {
            Assert.AreEqual(301 + i, merged.Bars[i].Close);
            Assert.AreEqual(500 + i, merged.Bars[i].Volume);
        }

        Assert.AreEqual("Eastmoney", merged.Source);
        Assert.AreEqual(7.5, merged.PreviousClose);
    }

    [TestMethod]
    public void MergeHourlyCandidates_DonorBarsNewerThanPrimary_AreAppendedAndSorted()
    {
        var primaryBars = Enumerable.Range(0, 100)
            .Select(i => Bar(Start.AddHours(i), 300 + i, 302 + i, 298 + i, 301 + i, 500 + i))
            .ToList();
        var donorBars = Enumerable.Range(0, 7)
            .Select(i => Bar(Start.AddHours(98 + i), 400 + i, 405 + i, 395 + i, 403 + i, 50))
            .ToList();

        var merged = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Eastmoney", primaryBars),
                Candidate("Tencent", donorBars),
            },
            null);

        Assert.IsNotNull(merged);
        Assert.AreEqual(105, merged!.Bars.Count);
        CollectionAssert.AreEqual(
            Enumerable.Range(0, 105).Select(i => Start.AddHours(i)).ToList(),
            merged.Bars.Select(bar => bar.Time).ToList());
        Assert.AreEqual(301 + 99, merged.Bars[99].Close);
        Assert.AreEqual(500 + 99, merged.Bars[99].Volume);
        for (var i = 0; i < 5; i++)
        {
            var bar = merged.Bars[100 + i];
            Assert.AreEqual(403 + 2 + i, bar.Close);
            Assert.AreEqual(50, bar.Volume);
        }

        Assert.AreEqual("Eastmoney + Tencent", merged.Source);
    }

    [TestMethod]
    public void MergeHourlyCandidates_OverlappingDonors_DoNotDuplicateBucketTimestamps()
    {
        var primaryBars = Enumerable.Range(0, 10)
            .Select(i => Bar(Start.AddHours(i), 300 + i, 302 + i, 298 + i, 301 + i, 100))
            .ToList();
        var firstDonor = Enumerable.Range(0, 3)
            .Select(i => Bar(Start.AddHours(8 + i), 400 + i, 405 + i, 395 + i, 403 + i, 50))
            .ToList();
        var secondDonor = Enumerable.Range(0, 3)
            .Select(i => Bar(Start.AddHours(9 + i), 500 + i, 505 + i, 495 + i, 503 + i, 60))
            .ToList();

        var merged = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Eastmoney", primaryBars),
                Candidate("Yahoo Finance", firstDonor),
                Candidate("Tencent", secondDonor),
            },
            null);

        Assert.IsNotNull(merged);
        var buckets = merged!.Bars
            .Select(bar => ChartHourlyStitcher.SessionBucketStart(bar.Time, null))
            .ToList();
        Assert.AreEqual(buckets.Count, buckets.Distinct().Count());
        Assert.AreEqual(12, merged.Bars.Count);
        Assert.AreEqual(403 + 2, merged.Bars[10].Close);
        Assert.AreEqual(50, merged.Bars[10].Volume);
        Assert.AreEqual(503 + 2, merged.Bars[11].Close);
        Assert.AreEqual(60, merged.Bars[11].Volume);
        Assert.AreEqual("Eastmoney + Yahoo Finance + Tencent", merged.Source);
    }

    [TestMethod]
    public void MergeHourlyCandidates_LaterDonorFillsZeroVolumeBarInsertedByEarlierDonor_IncludesBothSources()
    {
        var primaryBars = Enumerable.Range(0, 10)
            .Select(i => Bar(Start.AddHours(i), 300 + i, 302 + i, 298 + i, 301 + i, 100))
            .ToList();
        var yahooBars = new[]
        {
            Bar(Start.AddHours(9), 400, 405, 395, 403, 0),
            Bar(Start.AddHours(10), 410, 415, 405, 413, 0),
        };
        var tencentBars = new[]
        {
            Bar(Start.AddHours(9), 500, 505, 495, 503, 60),
            Bar(Start.AddHours(10), 510, 515, 505, 513, 70),
        };

        var merged = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Eastmoney", primaryBars),
                Candidate("Yahoo Finance", yahooBars),
                Candidate("Tencent", tencentBars),
            },
            null);

        Assert.IsNotNull(merged);
        Assert.AreEqual(11, merged!.Bars.Count);
        Assert.AreEqual(Start.AddHours(10), merged.Bars[10].Time);
        Assert.AreEqual(413, merged.Bars[10].Close);
        Assert.AreEqual(70, merged.Bars[10].Volume);
        Assert.AreEqual("Eastmoney + Yahoo Finance + Tencent", merged.Source);
    }

    [TestMethod]
    public void MergeHourlyCandidates_PrimaryPreviousCloseNull_SkipsNullDonorAndUsesFirstNonNull()
    {
        var primaryBars = Enumerable.Range(0, 10)
            .Select(i => Bar(Start.AddHours(i), 300 + i, 302 + i, 298 + i, 301 + i, 100))
            .ToList();
        var yahooBars = Enumerable.Range(0, 5)
            .Select(i => Bar(Start.AddHours(i), 200 + i, 202 + i, 198 + i, 201 + i, 0))
            .ToList();
        var eastmoneyBars = Enumerable.Range(0, 8)
            .Select(i => Bar(Start.AddHours(i), 400 + i, 405 + i, 395 + i, 403 + i, 50))
            .ToList();

        var merged = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Tencent", primaryBars, null),
                Candidate("Yahoo Finance", yahooBars, null),
                Candidate("Eastmoney", eastmoneyBars, 99.5),
            },
            null);

        Assert.IsNotNull(merged);
        Assert.AreEqual("Tencent", merged!.Source);
        Assert.AreEqual(99.5, merged.PreviousClose);
    }

    [TestMethod]
    public void MergeHourlyCandidates_NativeZeroVolumeYahooPrimary_DerivedTencentDonor_KeepsOhlcFillsVolumeAppendsNewer()
    {
        var yahooBars = Enumerable.Range(0, 10)
            .Select(i => Bar(Start.AddHours(i), 100 + i, 102 + i, 99 + i, 101 + i, 0))
            .ToList();
        var tencentBars = Enumerable.Range(0, 8)
            .Select(i => Bar(
                Start.AddHours(5 + i),
                500 + i,
                505 + i,
                495 + i,
                503 + i,
                10 + i))
            .ToList();

        var merged = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Yahoo Finance", yahooBars, 98.5),
                Candidate("Tencent", tencentBars, null, "1m"),
            },
            null);

        Assert.IsNotNull(merged);
        Assert.AreEqual(13, merged!.Bars.Count);
        for (var i = 0; i < 10; i++)
        {
            var bar = merged.Bars[i];
            Assert.AreEqual(Start.AddHours(i), bar.Time);
            Assert.AreEqual(100 + i, bar.Open);
            Assert.AreEqual(102 + i, bar.High);
            Assert.AreEqual(99 + i, bar.Low);
            Assert.AreEqual(101 + i, bar.Close);
            Assert.AreEqual(i < 5 ? 0 : 10 + (i - 5), bar.Volume);
        }

        for (var i = 10; i < 13; i++)
        {
            var donorIndex = 5 + (i - 10);
            Assert.AreEqual(Start.AddHours(i), merged.Bars[i].Time);
            Assert.AreEqual(500 + donorIndex, merged.Bars[i].Open);
            Assert.AreEqual(503 + donorIndex, merged.Bars[i].Close);
            Assert.AreEqual(10 + donorIndex, merged.Bars[i].Volume);
        }

        Assert.AreEqual("Yahoo Finance + Tencent 1m→60m", merged.Source);
        Assert.AreEqual(98.5, merged.PreviousClose);
    }

    [TestMethod]
    public void MergeHourlyCandidates_DonorBucketsOlderThanPrimaryFirstBucket_AreIgnored()
    {
        var primaryBars = Enumerable.Range(0, 5)
            .Select(i => Bar(Start.AddHours(5 + i), 300 + i, 302 + i, 298 + i, 301 + i, 0))
            .ToList();
        var donorBars = Enumerable.Range(0, 8)
            .Select(i => Bar(Start.AddHours(2 + i), 400 + i, 405 + i, 395 + i, 403 + i, 50))
            .ToList();

        var merged = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Eastmoney", primaryBars),
                Candidate("Tencent", donorBars, null, "1m"),
            },
            null);

        Assert.IsNotNull(merged);
        Assert.AreEqual(5, merged!.Bars.Count);
        Assert.AreEqual(Start.AddHours(5), merged.Bars[0].Time);
        Assert.AreEqual(Start.AddHours(9), merged.Bars[4].Time);
        Assert.IsTrue(merged.Bars.All(bar => bar.Volume == 50));
        Assert.AreEqual("Eastmoney + Tencent 1m→60m", merged.Source);
    }

    [TestMethod]
    public void MergeHourlyCandidates_MissingInteriorBucketWithPositiveDonorVolume_IsFilled()
    {
        var primaryBars = Enumerable.Range(0, 9)
            .Select(i => Bar(
                Start.AddHours(i < 5 ? i : i + 1),
                300 + i,
                302 + i,
                298 + i,
                301 + i,
                100))
            .ToList();
        var donorBars = new[]
        {
            Bar(Start.AddHours(0), 400, 405, 395, 403, 0),
            Bar(Start.AddHours(5).AddMinutes(10), 700, 705, 695, 703, 40),
        };

        var merged = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Eastmoney", primaryBars),
                Candidate("Tencent", donorBars, null, "1m"),
            },
            null);

        Assert.IsNotNull(merged);
        Assert.AreEqual(10, merged!.Bars.Count);
        var filled = merged.Bars.Single(bar => bar.Close == 703);
        Assert.AreEqual(Start.AddHours(5).AddMinutes(10), filled.Time);
        Assert.AreEqual(700, filled.Open);
        Assert.AreEqual(40, filled.Volume);
        Assert.AreEqual("Eastmoney + Tencent 1m→60m", merged.Source);
    }

    [TestMethod]
    public void MergeHourlyCandidates_DonorWithSameLabelAsPrimary_MergesNewerBuckets_LabelStaysEastmoney()
    {
        var primaryBars = Enumerable.Range(0, 5)
            .Select(i => Bar(Start.AddHours(i), 300 + i, 302 + i, 298 + i, 301 + i, 100))
            .ToList();
        var donorBars = new[]
        {
            Bar(Start.AddHours(5), 400, 405, 395, 403, 50),
            Bar(Start.AddHours(6), 401, 406, 396, 404, 60),
        };

        var merged = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Eastmoney", primaryBars),
                Candidate("Eastmoney", donorBars),
            },
            null);

        Assert.IsNotNull(merged);
        Assert.AreEqual(7, merged!.Bars.Count);
        Assert.AreEqual("Eastmoney", merged.Source);
        Assert.AreEqual(301, merged.Bars[0].Close);
        Assert.AreEqual(100, merged.Bars[0].Volume);
        Assert.AreEqual(403, merged.Bars[5].Close);
        Assert.AreEqual(50, merged.Bars[5].Volume);
        Assert.AreEqual(404, merged.Bars[6].Close);
        Assert.AreEqual(60, merged.Bars[6].Volume);
    }

    [TestMethod]
    public void MergeHourlyCandidates_SingleDerivedCandidate_ReturnsDerivedLabel()
    {
        var bars = Enumerable.Range(0, 5)
            .Select(i => Bar(Start.AddHours(i), 300 + i, 302 + i, 298 + i, 301 + i, 100))
            .ToList();

        var merged = MarketHistoryFetcher.MergeHourlyCandidates(
            new[] { Candidate("Tencent", bars, 1.0, "1m") },
            null);

        Assert.IsNotNull(merged);
        Assert.AreEqual("Tencent 1m→60m", merged!.Source);
        Assert.AreEqual(5, merged.Bars.Count);
        Assert.AreEqual(1.0, merged.PreviousClose);
    }

    [TestMethod]
    public void MergeHourlyCandidates_PrimaryWithVolumeAndDerivedSameSourceDonor_IdenticalBuckets_KeepsEastmoney()
    {
        var primaryBars = Enumerable.Range(0, 10)
            .Select(i => Bar(Start.AddHours(i), 300 + i, 302 + i, 298 + i, 301 + i, 100))
            .ToList();
        var donorBars = Enumerable.Range(0, 10)
            .Select(i => Bar(Start.AddHours(i), 400 + i, 405 + i, 395 + i, 403 + i, 50))
            .ToList();

        var merged = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Eastmoney", primaryBars),
                Candidate("Eastmoney", donorBars, null, "5m"),
            },
            null);

        Assert.IsNotNull(merged);
        Assert.AreEqual("Eastmoney", merged!.Source);
        for (var i = 0; i < 10; i++)
        {
            Assert.AreEqual(301 + i, merged.Bars[i].Close);
            Assert.AreEqual(100, merged.Bars[i].Volume);
        }
    }

    [TestMethod]
    public void MergeHourlyCandidates_LongerDerivedDonor_NeverBeatsShorterNativePrimary()
    {
        var nativeBars = Enumerable.Range(0, 5)
            .Select(i => Bar(Start.AddHours(5 + i), 100 + i, 102 + i, 99 + i, 101 + i, 0))
            .ToList();
        var derivedBars = Enumerable.Range(0, 20)
            .Select(i => Bar(Start.AddHours(i), 500 + i, 505 + i, 495 + i, 503 + i, 50))
            .ToList();

        var merged = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Yahoo Finance", nativeBars),
                Candidate("Tencent", derivedBars, null, "1m"),
            },
            null);

        Assert.IsNotNull(merged);
        Assert.AreEqual(15, merged!.Bars.Count);
        Assert.AreEqual(Start.AddHours(5), merged.Bars[0].Time);
        for (var i = 0; i < 5; i++)
        {
            Assert.AreEqual(100 + i, merged.Bars[i].Open);
            Assert.AreEqual(101 + i, merged.Bars[i].Close);
            Assert.AreEqual(50, merged.Bars[i].Volume);
        }
        for (var i = 5; i < 15; i++)
        {
            Assert.AreEqual(Start.AddHours(5 + i), merged.Bars[i].Time);
            Assert.AreEqual(503 + 5 + i, merged.Bars[i].Close);
        }

        Assert.AreEqual("Yahoo Finance + Tencent 1m→60m", merged.Source);
    }

    [TestMethod]
    public void MergeHourlyCandidates_EqualLengthNativeVolumeBearingPicksEarlier()
    {
        var firstBars = Enumerable.Range(0, 5)
            .Select(i => Bar(Start.AddHours(i), 100 + i, 102 + i, 99 + i, 101 + i, 10))
            .ToList();
        var secondBars = Enumerable.Range(0, 5)
            .Select(i => Bar(Start.AddHours(i), 500 + i, 505 + i, 495 + i, 503 + i, 20))
            .ToList();

        var merged = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Yahoo Finance", firstBars),
                Candidate("Tencent", secondBars),
            },
            null);

        Assert.IsNotNull(merged);
        Assert.AreEqual("Yahoo Finance", merged!.Source);
        for (var i = 0; i < 5; i++)
        {
            Assert.AreEqual(101 + i, merged.Bars[i].Close);
            Assert.AreEqual(10, merged.Bars[i].Volume);
        }
    }

    [TestMethod]
    public void MergeHourlyCandidates_EqualLengthNativeZeroVolumePicksEarlier()
    {
        var firstBars = Enumerable.Range(0, 5)
            .Select(i => Bar(Start.AddHours(i), 100 + i, 102 + i, 99 + i, 101 + i, 0))
            .ToList();
        var secondBars = Enumerable.Range(0, 5)
            .Select(i => Bar(Start.AddHours(i), 500 + i, 505 + i, 495 + i, 503 + i, 0))
            .ToList();

        var merged = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Yahoo Finance", firstBars),
                Candidate("Tencent", secondBars),
            },
            null);

        Assert.IsNotNull(merged);
        Assert.AreEqual("Yahoo Finance", merged!.Source);
        for (var i = 0; i < 5; i++)
        {
            Assert.AreEqual(101 + i, merged.Bars[i].Close);
        }
    }

    [TestMethod]
    public void MergeHourlyCandidates_MultipleDerivedOnly_PicksLongestThenEarliest()
    {
        var shortBars = Enumerable.Range(0, 4)
            .Select(i => Bar(Start.AddHours(i), 100 + i, 102 + i, 99 + i, 101 + i, 10))
            .ToList();
        var longBars = Enumerable.Range(0, 6)
            .Select(i => Bar(Start.AddHours(i), 500 + i, 505 + i, 495 + i, 503 + i, 20))
            .ToList();

        var byLength = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Tencent", shortBars, null, "1m"),
                Candidate("Eastmoney", longBars, null, "5m"),
            },
            null);

        Assert.IsNotNull(byLength);
        Assert.AreEqual("Eastmoney 5m→60m", byLength!.Source);
        Assert.AreEqual(6, byLength.Bars.Count);
        Assert.AreEqual(503, byLength.Bars[0].Close);

        var byOrder = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Tencent", shortBars, null, "1m"),
                Candidate("Eastmoney", shortBars.Select(bar => bar with { Close = bar.Close + 400 }).ToList(), null, "5m"),
            },
            null);

        Assert.IsNotNull(byOrder);
        Assert.AreEqual("Tencent 1m→60m", byOrder!.Source);
        Assert.AreEqual(4, byOrder.Bars.Count);
        Assert.AreEqual(101, byOrder.Bars[0].Close);
    }

    [TestMethod]
    public void MergeHourlyCandidates_NewerBucketWithNonPositiveDonorVolume_IsAppended()
    {
        var primaryBars = Enumerable.Range(0, 5)
            .Select(i => Bar(Start.AddHours(i), 300 + i, 302 + i, 298 + i, 301 + i, 100))
            .ToList();
        var donorBars = new[]
        {
            Bar(Start.AddHours(5), 400, 405, 395, 403, 0),
            Bar(Start.AddHours(6), 401, 406, 396, 404, 0),
        };

        var merged = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Eastmoney", primaryBars),
                Candidate("Yahoo Finance", donorBars),
            },
            null);

        Assert.IsNotNull(merged);
        Assert.AreEqual(7, merged!.Bars.Count);
        Assert.AreEqual(403, merged.Bars[5].Close);
        Assert.AreEqual(0, merged.Bars[5].Volume);
        Assert.AreEqual(404, merged.Bars[6].Close);
        Assert.AreEqual(0, merged.Bars[6].Volume);
        Assert.AreEqual("Eastmoney + Yahoo Finance", merged.Source);
    }

    [TestMethod]
    public void MergeHourlyCandidates_MissingInteriorNonPositiveVolumeBucket_IsSkipped()
    {
        var primaryBars = new[] { 0, 1, 2, 4, 5 }
            .Select(i => Bar(Start.AddHours(i), 300 + i, 302 + i, 298 + i, 301 + i, 100))
            .ToList();
        var donorBars = new[]
        {
            Bar(Start.AddHours(0), 400, 405, 395, 403, 0),
            Bar(Start.AddHours(3), 500, 505, 495, 503, 0),
        };

        var merged = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Eastmoney", primaryBars),
                Candidate("Yahoo Finance", donorBars),
            },
            null);

        Assert.IsNotNull(merged);
        Assert.AreEqual(5, merged!.Bars.Count);
        Assert.IsFalse(merged.Bars.Any(bar => bar.Time == Start.AddHours(3)));
        Assert.AreEqual("Eastmoney", merged.Source);
    }

    [TestMethod]
    public void MergeHourlyCandidates_DonorBucketsAllOlderThanPrimaryFirstBucket_ExcludedFromLabel()
    {
        var primaryBars = Enumerable.Range(0, 5)
            .Select(i => Bar(Start.AddHours(5 + i), 300 + i, 302 + i, 298 + i, 301 + i, 100))
            .ToList();
        var donorBars = Enumerable.Range(0, 3)
            .Select(i => Bar(Start.AddHours(1 + i), 400 + i, 405 + i, 395 + i, 403 + i, 50))
            .ToList();

        var merged = MarketHistoryFetcher.MergeHourlyCandidates(
            new[]
            {
                Candidate("Eastmoney", primaryBars),
                Candidate("Tencent", donorBars, null, "1m"),
            },
            null);

        Assert.IsNotNull(merged);
        Assert.AreEqual(5, merged!.Bars.Count);
        Assert.AreEqual(Start.AddHours(5), merged.Bars[0].Time);
        Assert.AreEqual("Eastmoney", merged.Source);
    }

    private static ChartSourceBars Candidate(
        string source,
        IEnumerable<PriceBar> bars,
        double? previousClose = null,
        string? derivedFrom = null) =>
        new(source, bars.ToList(), false, previousClose, derivedFrom);

    private static PriceBar Bar(
        DateTime time,
        double open,
        double high,
        double low,
        double close,
        double volume) =>
        new(time, open, high, low, close, volume);
}
