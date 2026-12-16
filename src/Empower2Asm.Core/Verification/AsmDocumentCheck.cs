using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Empower2Asm.Core.Verification
{
    /// <summary>
    /// Checks a written ASM Document against itself: the arithmetic a chromatogram and its own peak list must satisfy,
    /// which a wrong time base, unit or Channel–Result pairing breaks while the document stays valid against the schema.
    /// It reads the document as raw JSON, sharing no code with the mapping, and as a stream: the time axes are counted
    /// as they are read, and no signal or spectrum is kept. It never changes the document.
    /// </summary>
    /// <remarks>
    /// Every time is taken in seconds and every sampling rate in hertz, as the schema allows no other unit for them.
    /// </remarks>
    public static class AsmDocumentCheck
    {
        /// <summary>
        /// Within a Processed Data, each peak's area over its relative area, and its height over its relative height,
        /// is the same for every peak: Empower computes the percentages as doubles from the same areas and heights,
        /// which the converter multiplies by one decimal factor per Channel. Recorded snapshots differ by 1e-14 at most.
        /// A ratio, unlike a sum to 100 %, holds when Empower lists a Group, the sum of other peaks, among the peaks.
        /// </summary>
        private const double RelativeTolerance = 1e-12;

        /// <summary>Every invariant the document breaks, in document order, Measurement by Measurement.</summary>
        public static IReadOnlyList<BrokenInvariant> Check(Stream utf8Json)
        {
            var reading = new DocumentReading();
            var buffer = new byte[1 << 16];
            var length = 0;
            var state = default(JsonReaderState);
            while (true)
            {
                var read = utf8Json.Read(buffer, length, buffer.Length - length);
                length += read;
                var final = read == 0;
                var reader = new Utf8JsonReader(new ReadOnlySpan<byte>(buffer, 0, length), final, state);
                while (reader.Read())
                {
                    reading.Token(ref reader);
                }

                if (final)
                {
                    return reading.Broken;
                }

                state = reader.CurrentState;
                var consumed = (int)reader.BytesConsumed;
                Buffer.BlockCopy(buffer, consumed, buffer, 0, length - consumed);
                length -= consumed;
                // A token longer than the buffer: read on into a larger one.
                if (length == buffer.Length)
                {
                    Array.Resize(ref buffer, buffer.Length * 2);
                }
            }
        }

        /// <summary>Every invariant the ASM Document in the file breaks.</summary>
        public static IReadOnlyList<BrokenInvariant> Check(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            return Check(stream);
        }

        private static void CheckMeasurement(Measurement measurement, List<BrokenInvariant> broken)
        {
            var axis = measurement.TimeAxis
                ?? throw new InvalidDataException($"Measurement {measurement.Identifier} has neither a chromatogram nor spectra.");
            if (measurement.SamplingRate is double rate)
            {
                var span = (axis.Count - 1) / rate;
                var allowed = axis.Count * HalfFloatStepInSeconds(axis.Last);
                if (Math.Abs(axis.Last - axis.First - span) > allowed)
                {
                    broken.Add(new BrokenInvariant(
                        measurement.Identifier ?? "",
                        BrokenInvariant.PointsMatchSamplingRate,
                        $"{axis.Count} points from {Seconds(axis.First)} to {Seconds(axis.Last)}, " +
                        $"where {axis.Count - 1} intervals at {Text(rate)} Hz span {Seconds(span)} ± {Seconds(allowed)}"));
                }
            }

            foreach (var processedData in measurement.ProcessedData)
            {
                foreach (var peak in processedData.Peaks)
                {
                    var times = $"start {Seconds(peak.Start)}, retention time {Seconds(peak.RetentionTime)}, end {Seconds(peak.End)}";
                    if (!(peak.Start <= peak.RetentionTime && peak.RetentionTime <= peak.End))
                    {
                        broken.Add(new BrokenInvariant(peak.Identifier ?? "", BrokenInvariant.RetentionTimeBetweenStartAndEnd, times));
                    }

                    if (!new[] { peak.Start, peak.RetentionTime, peak.End }.All(t => axis.First <= t && t <= axis.Last))
                    {
                        broken.Add(new BrokenInvariant(
                            peak.Identifier ?? "",
                            BrokenInvariant.PeakInsideTimeRange,
                            $"{times}; time range {Seconds(axis.First)} to {Seconds(axis.Last)}"));
                    }
                }

                CheckRelative(processedData, p => p.Area, p => p.RelativeArea, "area", BrokenInvariant.RelativeAreaMatchesAreas, broken);
                CheckRelative(processedData, p => p.Height, p => p.RelativeHeight, "height", BrokenInvariant.RelativeHeightMatchesHeights, broken);
            }
        }

        // Each peak's value over its percentage against the ratio most of its Processed Data's peaks share.
        private static void CheckRelative(
            ProcessedData processedData, Func<Peak, double?> value, Func<Peak, double?> percent, string name, string invariant, List<BrokenInvariant> broken)
        {
            var ratios = processedData.Peaks
                .Where(p => value(p) != null && percent(p) != null)
                .Select(p => (Peak: p, Ratio: value(p)!.Value / percent(p)!.Value))
                .ToList();
            if (ratios.Count == 0)
            {
                return;
            }

            var median = ratios.Select(r => r.Ratio).OrderBy(r => r).ElementAt(ratios.Count / 2);
            foreach (var (peak, ratio) in ratios.Where(r => Math.Abs(r.Ratio - median) > RelativeTolerance * Math.Abs(median)))
            {
                broken.Add(new BrokenInvariant(
                    peak.Identifier ?? "",
                    invariant,
                    $"{name} {Text(value(peak)!.Value)} is {Text(percent(peak)!.Value)} %: {Text(ratio)} per %, " +
                    $"against {Text(median)} for the Processed Data's other peaks"));
            }
        }

        /// <summary>
        /// How far a time from Empower can be from its point's even place, per point: half the step of a float32 time in
        /// minutes at <paramref name="seconds"/>. Empower gives times as float32 minutes, and builds a Waters 2998 PDA
        /// Channel's by adding its interval spectrum after spectrum, each sum rounded: a 30-minute 5 Hz Channel ends at
        /// 30.00269 min, 0.8 of a spectrum late. Rounding the interval itself, and the last time, adds less than a point.
        /// </summary>
        private static double HalfFloatStepInSeconds(double seconds)
        {
            var minutes = seconds / 60;
            return minutes <= 0 ? 0 : Math.Pow(2, Math.Floor(Math.Log(minutes, 2)) - 24) * 60;
        }

        private static string Seconds(double? value) => value is double v ? Text(v) + " s" : "none";

        private static string Text(double value) => value.ToString("R", CultureInfo.InvariantCulture);

        /// <summary>What the check keeps of the document, read token by token.</summary>
        private sealed class DocumentReading
        {
            private readonly Stack<Frame> _frames = new Stack<Frame>();

            private string? _property;

            public List<BrokenInvariant> Broken { get; } = new List<BrokenInvariant>();

            public void Token(ref Utf8JsonReader reader)
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.PropertyName:
                        _property = reader.GetString();
                        return;
                    case JsonTokenType.StartObject:
                    case JsonTokenType.StartArray:
                        Open(reader.TokenType == JsonTokenType.StartArray);
                        return;
                    case JsonTokenType.EndObject:
                    case JsonTokenType.EndArray:
                        if (_frames.Pop() is { Role: Role.Anchor, Anchor: Measurement measurement })
                        {
                            CheckMeasurement(measurement, Broken);
                        }

                        return;
                    default:
                        Value(ref reader);
                        return;
                }
            }

            private void Open(bool isArray)
            {
                var name = _property;
                _property = null;
                var frame = _frames.Count == 0 ? new Frame("", Role.None, null) : Child(_frames.Peek(), name, isArray);
                frame.IsArray = isArray;
                _frames.Push(frame);
            }

            // A container's place: its path from the Measurement, Processed Data or peak it is in, and what it holds.
            private static Frame Child(Frame parent, string? name, bool isArray)
            {
                if (parent.Role == Role.Ignored)
                {
                    return new Frame("", Role.Ignored, null);
                }

                if (name == null)
                {
                    // An element of an array.
                    var index = parent.Elements++;
                    switch (parent.Role)
                    {
                        case Role.Measurements:
                            return new Frame("", Role.Anchor, new Measurement());
                        case Role.ProcessedData:
                            var processedData = new ProcessedData();
                            ((Measurement)parent.Anchor!).ProcessedData.Add(processedData);
                            return new Frame("", Role.Anchor, processedData);
                        case Role.Peaks:
                            var peak = new Peak();
                            ((ProcessedData)parent.Anchor!).Peaks.Add(peak);
                            return new Frame("", Role.Anchor, peak);
                        case Role.Dimensions:
                            // A data cube's first dimension is its retention time; a PDA Channel's second, its wavelengths.
                            if (index > 0)
                            {
                                return new Frame("", Role.Ignored, null);
                            }

                            var axis = new TimeAxis();
                            ((Measurement)parent.Anchor!).TimeAxis = axis;
                            return new Frame("", Role.TimeAxis, axis);
                        default:
                            return new Frame(parent.Path, Role.None, parent.Anchor);
                    }
                }

                var path = parent.Path + "/" + name;
                var role = (parent.Anchor, path, isArray) switch
                {
                    (null, _, true) when name == "measurement document" => Role.Measurements,
                    (Measurement, "/chromatogram data cube/data/dimensions", true) => Role.Dimensions,
                    (Measurement, "/three-dimensional ultraviolet spectrum data cube/data/dimensions", true) => Role.Dimensions,
                    (Measurement, "/chromatogram data cube/data/measures", _) => Role.Ignored,
                    (Measurement, "/three-dimensional ultraviolet spectrum data cube/data/measures", _) => Role.Ignored,
                    (Measurement, "/processed data aggregate document/processed data document", true) => Role.ProcessedData,
                    (ProcessedData, "/peak list/peak", true) => Role.Peaks,
                    _ => Role.None,
                };
                return new Frame(path, role, parent.Anchor);
            }

            private void Value(ref Utf8JsonReader reader)
            {
                var name = _property;
                _property = null;
                var frame = _frames.Peek();
                if (frame.IsArray)
                {
                    frame.Elements++;
                    if (frame is { Role: Role.TimeAxis, Anchor: TimeAxis axis })
                    {
                        axis.Add(reader.GetDouble());
                    }

                    return;
                }

                if (frame.Role == Role.Ignored)
                {
                    return;
                }

                var path = frame.Path + "/" + name;
                switch (frame.Anchor)
                {
                    case Measurement measurement:
                        switch (path)
                        {
                            case "/measurement identifier":
                                measurement.Identifier = reader.GetString();
                                break;
                            case "/device control aggregate document/device control document/detector sampling rate setting/value":
                                measurement.SamplingRate = reader.GetDouble();
                                break;
                        }

                        break;
                    case Peak peak:
                        switch (path)
                        {
                            case "/identifier":
                                peak.Identifier = reader.GetString();
                                break;
                            case "/retention time/value":
                                peak.RetentionTime = reader.GetDouble();
                                break;
                            case "/peak start/value":
                                peak.Start = reader.GetDouble();
                                break;
                            case "/peak end/value":
                                peak.End = reader.GetDouble();
                                break;
                            case "/peak area/value":
                                peak.Area = reader.GetDouble();
                                break;
                            case "/peak height/value":
                                peak.Height = reader.GetDouble();
                                break;
                            case "/relative peak area/value":
                                peak.RelativeArea = reader.GetDouble();
                                break;
                            case "/relative peak height/value":
                                peak.RelativeHeight = reader.GetDouble();
                                break;
                        }

                        break;
                }
            }
        }

        private enum Role
        {
            None,
            Ignored,
            Measurements,
            Anchor,
            Dimensions,
            TimeAxis,
            ProcessedData,
            Peaks,
        }

        private sealed class Frame
        {
            public Frame(string path, Role role, object? anchor)
            {
                Path = path;
                Role = role;
                Anchor = anchor;
            }

            public string Path { get; }

            public Role Role { get; }

            /// <summary>The Measurement, Processed Data, peak or time axis the container is in.</summary>
            public object? Anchor { get; }

            public bool IsArray { get; set; }

            public int Elements { get; set; }
        }

        private sealed class Measurement
        {
            public string? Identifier { get; set; }

            public double? SamplingRate { get; set; }

            public TimeAxis? TimeAxis { get; set; }

            public List<ProcessedData> ProcessedData { get; } = new List<ProcessedData>();
        }

        private sealed class TimeAxis
        {
            public int Count { get; private set; }

            public double First { get; private set; }

            public double Last { get; private set; }

            public void Add(double time)
            {
                if (Count++ == 0)
                {
                    First = time;
                }

                Last = time;
            }
        }

        private sealed class ProcessedData
        {
            public List<Peak> Peaks { get; } = new List<Peak>();
        }

        private sealed class Peak
        {
            public string? Identifier { get; set; }

            public double? RetentionTime { get; set; }

            public double? Start { get; set; }

            public double? End { get; set; }

            public double? Area { get; set; }

            public double? Height { get; set; }

            public double? RelativeArea { get; set; }

            public double? RelativeHeight { get; set; }
        }
    }
}
