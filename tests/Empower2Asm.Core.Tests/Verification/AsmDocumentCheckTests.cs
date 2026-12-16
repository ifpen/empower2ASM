using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Empower2Asm.Core.Mapping;
using Empower2Asm.Core.Snapshots;
using Empower2Asm.Core.Source;
using Empower2Asm.Core.Verification;
using Xunit;

namespace Empower2Asm.Core.Tests.Verification
{
    public class AsmDocumentCheckTests
    {
        private static readonly string Snapshots = Path.Combine(AppContext.BaseDirectory, "Fixtures", "snapshots");

        private static readonly Injection Demo = Snapshot.Load(Path.Combine(Snapshots, "Demo", "1001.json"));

        private const string DemoPeak = "DEMODB/Demo/1001/2001/3001/1";

        public static IEnumerable<object[]> Recorded() =>
            new[] { 1751, 1783, 2443, 2763, 4194 }.Select(id => new object[] { id });

        // A recorded snapshot keeps every peak but only part of each Channel: a peak outside that part breaks the
        // time range, and nothing else may break.
        [Theory]
        [MemberData(nameof(Recorded))]
        public void A_recorded_snapshot_breaks_only_the_time_range_of_the_peaks_outside_its_recorded_part(int injectionId)
        {
            var injection = new SnapshotSource(Snapshots, "EMPOWER").LoadInjection(new InjectionKey("EMPOWER", "Fixtures", injectionId));

            var broken = Check(AsmJson.Serialize(InjectionMapper.Map(injection)));

            Assert.All(broken, b => Assert.Equal(BrokenInvariant.PeakInsideTimeRange, b.Invariant));
            Assert.Equal(
                PeaksOutsideTheRecordedPart(injection).OrderBy(p => p, StringComparer.Ordinal),
                broken.Select(b => b.Location).OrderBy(p => p, StringComparer.Ordinal));
        }

        [Fact]
        public void The_cut_snapshots_have_peaks_outside_their_recorded_part()
        {
            var injection = new SnapshotSource(Snapshots, "EMPOWER").LoadInjection(new InjectionKey("EMPOWER", "Fixtures", 2443));

            Assert.NotEmpty(PeaksOutsideTheRecordedPart(injection));
        }

        [Fact]
        public void A_document_true_to_its_chromatogram_breaks_nothing()
        {
            Assert.Empty(Check(DemoJson()));
        }

        [Fact]
        public void A_shifted_time_axis_puts_the_peak_outside_the_Measurement_s_time_range()
        {
            var document = JsonNode.Parse(DemoJson())!;
            var times = Chromatogram(document)["data"]!["dimensions"]![0]!.AsArray();
            for (var i = 0; i < times.Count; i++)
            {
                times[i] = times[i]!.GetValue<double>() + 60;
            }

            var broken = Assert.Single(Check(document.ToJsonString()));

            Assert.Equal(DemoPeak, broken.Location);
            Assert.Equal(BrokenInvariant.PeakInsideTimeRange, broken.Invariant);
            Assert.Equal("start 0.499998 s, retention time 1.000002 s, end 1.5 s; time range 60 s to 62 s", broken.Values);
        }

        [Fact]
        public void Dropped_points_no_longer_match_the_sampling_rate()
        {
            var document = JsonNode.Parse(DemoJson())!;
            var data = Chromatogram(document)["data"]!;
            data["dimensions"]![0]!.AsArray().RemoveAt(3);
            data["measures"]![0]!.AsArray().RemoveAt(3);

            var broken = Assert.Single(Check(document.ToJsonString()));

            Assert.Equal("DEMODB/Demo/1001/2001", broken.Location);
            Assert.Equal(BrokenInvariant.PointsMatchSamplingRate, broken.Invariant);
            Assert.StartsWith("4 points from 0 s to 2 s, where 3 intervals at 2 Hz span 1.5 s ± ", broken.Values);
        }

        // As Empower gives a Waters 2998 PDA Channel's times: its interval added spectrum after spectrum in float32
        // minutes, which ends a 30-minute 5 Hz Channel at 30.00269 min rather than 30.
        [Fact]
        public void Times_added_up_in_float32_still_match_the_sampling_rate()
        {
            var document = JsonNode.Parse(DemoJson())!;
            var measurement = Measurement(document);
            measurement["device control aggregate document"]!["device control document"]![0]!
                ["detector sampling rate setting"]!["value"] = 5;
            var times = new JsonArray();
            var values = new JsonArray();
            var minutes = 0f;
            for (var i = 0; i < 9001; i++)
            {
                times.Add((decimal)minutes * 60);
                values.Add(0);
                minutes += 1f / 300;
            }

            var data = Chromatogram(document)["data"]!;
            data["dimensions"]![0] = times;
            data["measures"]![0] = values;

            Assert.Equal(1800.1614, times[9000]!.GetValue<decimal>() is var last ? (double)Math.Round(last, 4) : 0);
            Assert.Empty(Check(document.ToJsonString()));
        }

        [Fact]
        public void A_retention_time_before_its_peak_s_start_is_reported()
        {
            var document = JsonNode.Parse(DemoJson())!;
            Peaks(document)[0]!["peak start"]!["value"] = 1.2;

            var broken = Assert.Single(Check(document.ToJsonString()));

            Assert.Equal(DemoPeak, broken.Location);
            Assert.Equal(BrokenInvariant.RetentionTimeBetweenStartAndEnd, broken.Invariant);
        }

        [Fact]
        public void A_changed_peak_area_no_longer_matches_its_relative_area()
        {
            var document = JsonNode.Parse(DemoJson(threePeaks: true))!;
            Assert.Empty(Check(document.ToJsonString()));
            var area = Peaks(document)[1]!["peak area"]!["value"]!;
            area.ReplaceWith(area.GetValue<double>() * 1.001);

            var broken = Assert.Single(Check(document.ToJsonString()));

            Assert.Equal("DEMODB/Demo/1001/2001/3001/2", broken.Location);
            Assert.Equal(BrokenInvariant.RelativeAreaMatchesAreas, broken.Invariant);
        }

        [Fact]
        public void A_changed_peak_height_no_longer_matches_its_relative_height()
        {
            var document = JsonNode.Parse(DemoJson(threePeaks: true))!;
            var height = Peaks(document)[2]!["peak height"]!["value"]!;
            height.ReplaceWith(height.GetValue<double>() * 0.999);

            var broken = Assert.Single(Check(document.ToJsonString()));

            Assert.Equal("DEMODB/Demo/1001/2001/3001/3", broken.Location);
            Assert.Equal(BrokenInvariant.RelativeHeightMatchesHeights, broken.Invariant);
        }

        // Every non-Missing peak of a written Result with a time outside its Channel's recorded times, as its identifier.
        private static List<string> PeaksOutsideTheRecordedPart(Injection injection)
        {
            var outside = new List<string>();
            foreach (var result in injection.Results)
            {
                var channel = injection.Channels.Single(c => c.ChannelId == result.ChannelId);
                var times = channel.Trace?.Times ?? channel.Spectra!.Times;
                var measurement = InjectionMapper.MeasurementIdentifier(injection.Key, channel);
                for (var i = 0; i < result.Peaks.Count; i++)
                {
                    var peak = result.Peaks[i];
                    if (peak.PeakType is "Missing" or "Group")
                    {
                        continue;
                    }

                    if (new[] { peak.StartTime, peak.RetentionTime, peak.EndTime }.Any(t => t!.Value < times[0] || t.Value > times[times.Length - 1]))
                    {
                        outside.Add($"{ResultMapper.ProcessedDataIdentifier(measurement, result)}/{i + 1}");
                    }
                }
            }

            return outside;
        }

        // The Demo Injection, whose one peak lies at its chromatogram's second to fourth points; or the same with
        // two more peaks, as Empower would give their percentages.
        private static string DemoJson(bool threePeaks = false)
        {
            var injection = Demo;
            if (threePeaks)
            {
                var caffeine = Demo.Results[0].Peaks[0];
                var peaks = new[] { (Area: 1520.4, Height: 237.5), (Area: 3010.25, Height: 410.0), (Area: 702.5, Height: 98.25) };
                var totalArea = peaks.Sum(p => p.Area);
                var totalHeight = peaks.Sum(p => p.Height);
                injection = Demo with
                {
                    Results = new[]
                    {
                        Demo.Results[0] with
                        {
                            Peaks = peaks.Select((p, i) => caffeine with
                            {
                                PeakNumber = i + 1,
                                Area = new Quantity(p.Area, "µV*sec"),
                                Height = new Quantity(p.Height, "µV"),
                                PercentArea = p.Area / totalArea * 100,
                                PercentHeight = p.Height / totalHeight * 100,
                            }).ToList(),
                        },
                    },
                };
            }

            // The Demo snapshot's times are typed to 7 decimals of a minute, coarser than Empower's float32 minutes: they
            // are given their even places, 0.5 s apart.
            var document = JsonNode.Parse(AsmJson.Serialize(InjectionMapper.Map(injection)))!;
            Chromatogram(document)["data"]!["dimensions"]![0] = new JsonArray(0, 0.5, 1, 1.5, 2);
            return document.ToJsonString();
        }

        private static IReadOnlyList<BrokenInvariant> Check(string json) =>
            AsmDocumentCheck.Check(new MemoryStream(Encoding.UTF8.GetBytes(json)));

        private static JsonNode Measurement(JsonNode document) =>
            document["liquid chromatography aggregate document"]!["liquid chromatography document"]![0]!
                ["measurement aggregate document"]!["measurement document"]![0]!;

        private static JsonNode Chromatogram(JsonNode document) => Measurement(document)["chromatogram data cube"]!;

        private static JsonArray Peaks(JsonNode document) =>
            Measurement(document)["processed data aggregate document"]!["processed data document"]![0]!["peak list"]!["peak"]!.AsArray();
    }
}
