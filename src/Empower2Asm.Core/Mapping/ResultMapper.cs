using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Empower2Asm.Core.Sites;
using Empower2Asm.Core.Source;
using IFPEN.AllotropeConverters.AllotropeModels.Commons.Model;

namespace Empower2Asm.Core.Mapping
{
    /// <summary>Maps the Results of one Channel to the Processed Data of its Measurement.</summary>
    internal static class ResultMapper
    {
        /// <summary>
        /// The Processed Data of a Measurement: one entry per Result, oldest first, or <c>null</c> when the Channel has
        /// no Result.
        /// </summary>
        public static ChromatographyProcessedDataAggregateDocument? Map(
            Injection injection, SampleInformation sample, Channel channel, string measurementIdentifier, IEnumerable<Result> results,
            Action<string>? warn)
        {
            var documents = results
                .OrderBy(r => r.Processed.HasValue)
                .ThenBy(r => r.Processed)
                .ThenBy(r => r.ResultId)
                .Select(r => MapResult(injection, sample, channel, ProcessedDataIdentifier(measurementIdentifier, r), r, warn))
                .ToList();
            return documents.Count == 0 ? null : new ChromatographyProcessedDataAggregateDocument(processedDataDocument: documents);
        }

        /// <summary>The identifier of one Result's Processed Data: the measurement identifier plus <c>/&lt;ResultId&gt;</c>.</summary>
        public static string ProcessedDataIdentifier(string measurementIdentifier, Result result) =>
            $"{measurementIdentifier}/{result.ResultId.ToString(CultureInfo.InvariantCulture)}";

        private static ChromatographyProcessedDataDocument MapResult(
            Injection injection, SampleInformation sample, Channel channel, string identifier, Result result, Action<string>? warn)
        {
            var key = injection.Key;
            // Numbered by position in Empower's peak list, Missing Peaks and Groups included, so a Peak keeps its
            // identifier whatever the others are.
            var listed = result.Peaks
                .Select((peak, i) => (Peak: peak, Number: i + 1, Identifier: $"{identifier}/{(i + 1).ToString(CultureInfo.InvariantCulture)}"))
                .ToList();
            var peaks = listed.Where(p => !IsMissing(p.Peak) && !IsGroup(p.Peak)).ToList();
            var groups = listed.Where(p => IsGroup(p.Peak)).ToList();
            // An Amount labelled with bytes that weren't text comes from a corrupted processing method: an invalid value
            // (ADR 0003, ADR 0006), fixed in Empower by typing the units again and reprocessing. The Superseded Result that
            // reprocessing leaves keeps its unit, so there the Amount is only one without a unit (AmountWithUnit).
            foreach (var p in peaks.Where(p => !IsSuperseded(result)
                && p.Peak.Amount is Quantity amount && AsmUnits.IsNotText(amount.Unit)))
            {
                var named = $"{p.Number.ToString(CultureInfo.InvariantCulture)} {p.Peak.Name}".TrimEnd();
                throw new InvalidDataException(
                    $"Injection {key}: Result {result.ResultId.ToString(CultureInfo.InvariantCulture)}, peak {named}: the Amount's " +
                    $"unit \"{Escaped(p.Peak.Amount!.Unit)}\" is not text; its processing method's units need typing again in Empower.");
            }

            return new ChromatographyProcessedDataDocument(
                processedDataIdentifier: identifier,
                dataProcessingDocument: new DataProcessingDocument(
                    dataProcessingTime: result.Processed is DateTimeOffset processed ? new DateTimeStampValue(processed.UtcDateTime) : null,
                    methodIdentifier: Text(Field(result.OtherFields, "ProcessingMethodId")),
                    methodName: Text(result.ProcessingMethodName),
                    methodVersion: result.ProcessingMethodVersion?.ToString(CultureInfo.InvariantCulture)),
                customInformationAggregateDocument: CustomInformation(sample, result),
                calculatedDataAggregateDocument: CalculatedData(injection, sample, channel, identifier, result, peaks, groups, warn),
                peakList: peaks.Count == 0
                    ? null
                    : new ChromatographyPeakList(peak: peaks.Select(p => MapPeak(key, channel, result, p.Identifier, p.Peak)).ToList()));
        }

        // Each Peak's Amount, in the unit the Empower user typed, and Concentration, in that unit per µL when it has one
        // (see Concentration), and each Group's sums (see GroupData), in Empower's peak-list order, then the Dilution
        // Factor: as Empower reports them, never recomputed. A Dilution Factor the Sample Resolver gives replaces the
        // Result's own, with the Injection as its source. A Concentration left out for a reason the user should know of
        // gives one warning per reason, naming its peaks.
        private static CalculatedDataAggregateDocument? CalculatedData(
            Injection injection, SampleInformation sample, Channel channel, string identifier, Result result,
            IReadOnlyList<(Peak Peak, int Number, string Identifier)> peaks,
            IReadOnlyList<(Peak Peak, int Number, string Identifier)> groups, Action<string>? warn)
        {
            var key = injection.Key;
            var dilution = sample.DilutionFactor is double resolved
                ? Calculated("dilution factor", new Quantity(resolved, ""), identifier, InjectionMapper.InjectionIdentifier(key), "sample resolver")
                : Calculated("dilution factor", result.Dilution is double reported ? new Quantity(reported, "") : null, identifier, identifier, "processed data");
            var concentrations = peaks.Select(p => (p.Peak, p.Number, p.Identifier, Concentration: Concentration(p.Peak))).ToList();
            foreach (var leftOut in concentrations.Where(c => c.Concentration.LeftOutBecause != null).GroupBy(c => c.Concentration.LeftOutBecause))
            {
                var named = string.Join("; ", leftOut.Select(c => $"{c.Number.ToString(CultureInfo.InvariantCulture)} {c.Peak.Name}".TrimEnd()));
                warn?.Invoke(
                    $"concentration-left-out result={result.ResultId.ToString(CultureInfo.InvariantCulture)} reason={leftOut.Key} " +
                    $"peaks=\"{Quoted(named)}\"");
            }

            // Only worked out when needed, as for a Peak (MapPeak).
            var signal = new Lazy<(string Unit, decimal Factor)>(() => Signal(key, channel));
            var documents = concentrations
                .Select(p => (p.Number, Documents: new[]
                {
                    Calculated("amount", AmountWithUnit(p.Peak), p.Identifier, p.Identifier, "peak"),
                    Calculated("concentration", p.Concentration.Value, p.Identifier, p.Identifier, "peak"),
                }))
                .Concat(groups.Select(g => (g.Number, Documents: GroupData(key, signal, g, peaks))))
                .OrderBy(p => p.Number)
                .SelectMany(p => p.Documents)
                .Append(dilution)
                .OfType<CalculatedDataDocument>()
                .ToList();
            return documents.Count == 0 ? null : new CalculatedDataAggregateDocument(documents);
        }

        // A Group's area, height, relative area and relative height, as Empower reports them, each citing the Group's Peaks
        // with the matching peak feature; the Group's name is their calculation description (ADR 0011). Its Peaks, in
        // Empower's order, are the Unknown peaks whose retention time is within its window: a survey of a real database
        // found them to be its members every time.
        private static CalculatedDataDocument?[] GroupData(
            InjectionKey key, Lazy<(string Unit, decimal Factor)> signal, (Peak Peak, int Number, string Identifier) group,
            IReadOnlyList<(Peak Peak, int Number, string Identifier)> peaks)
        {
            var start = ToSeconds(group.Peak.StartTime!, key);
            var end = ToSeconds(group.Peak.EndTime!, key);
            var members = peaks
                .Where(p => IsUnknown(p.Peak) && p.Peak.RetentionTime is Quantity time && ToSeconds(time, key) >= start && ToSeconds(time, key) <= end)
                .Select(p => p.Identifier)
                .ToList();
            CalculatedDataDocument? Of(string name, QuantityValue? value, string feature) =>
                value == null ? null : Calculated(name, value, group.Identifier, Text(group.Peak.Name), members.Select(m => (m, feature)));
            return new[]
            {
                Of("group area", group.Peak.Area is Quantity area ? Area(area, key, signal.Value) : null, "peak area"),
                Of("group height", group.Peak.Height is Quantity height ? Height(height, key, signal.Value) : null, "peak height"),
                Of("relative group area", group.Peak.PercentArea is double percentArea ? new QuantityValue(percentArea, unit: "%") : null, "relative peak area"),
                Of("relative group height", group.Peak.PercentHeight is double percentHeight ? new QuantityValue(percentHeight, unit: "%") : null, "relative peak height"),
            };
        }

        // An Amount whose processing method has no unit typed for it is a real number from the calibration, only
        // unlabelled, and so common (most calibrated peaks of a real database, 2026) that a warning would mark most
        // calibrated Injections. It is never written with a false unit: it leaves Calculated Data, where ASM requires
        // one, for its peak's custom information (MapPeak), without one. Its number is never lost, and it is not warned
        // of; its Concentration is left out (ADR 0006). So is an Amount of a Superseded Result whose unit is not text
        // (MapResult), the unit left out.
        private static Quantity? AmountWithUnit(Peak peak) =>
            peak.Amount is Quantity amount && !string.IsNullOrWhiteSpace(amount.Unit) && !AsmUnits.IsNotText(amount.Unit) ? amount : null;

        // Empower's Concentration is the Amount per µL injected, and Empower reports no unit for it.
        // It is a concentration only when the Amount is a mass or an amount of substance: an Amount that is already a
        // concentration or a fraction (g/L, %) gives a number with no physical meaning, left out.
        // A Concentration left out silently has nothing the user could act on, or belongs to an Amount without a unit,
        // kept in its peak's custom information and not warned of either (see AmountWithUnit, ADR 0006).
        // The Peak's Units are taken as the Amount's: every processing method surveyed (2026) calibrates by Amount, none
        // by Concentration, where Empower might label the Concentration with them instead.
        private static (Quantity? Value, string? LeftOutBecause) Concentration(Peak peak)
        {
            if (peak.Concentration is not Quantity concentration)
            {
                return (null, null);
            }

            if (peak.Amount is not Quantity amount)
            {
                return (null, "no-amount");
            }

            // An Amount without a unit is in custom information (AmountWithUnit): never a Concentration beside it.
            return AmountWithUnit(peak) != null && AsmUnits.IsQuantityOfSubstance(amount.Unit)
                ? (concentration with { Unit = AsmUnits.AsReported(amount.Unit) + "/µL" }, null)
                : (null, null);
        }

        // A unit that isn't text, on one log line: each character outside printable ASCII as \uXXXX.
        private static string Escaped(string unit) =>
            string.Concat(unit.Trim().Select(c => c >= ' ' && c < '\u007F' && c != '\\' && c != '"'
                ? c.ToString()
                : $"\\u{((int)c).ToString("X4", CultureInfo.InvariantCulture)}"));

        // A value quoted in a key=value warning: its quotes and backslashes escaped, and on one log line.
        private static string Quoted(string value) =>
            value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');

        private static CalculatedDataDocument? Calculated(string name, Quantity? value, string of, string source, string feature) =>
            value == null
                ? null
                : Calculated(name, new QuantityValue(value.Value, unit: AsmUnits.AsReported(value.Unit)), of, null, new[] { (source, feature) });

        private static CalculatedDataDocument Calculated(
            string name, QuantityValue value, string of, string? description, IEnumerable<(string Identifier, string Feature)> sources) =>
            new CalculatedDataDocument(
                calculatedDataName: name,
                calculatedResult: value,
                calculatedDataIdentifier: $"{of}/{name}",
                calculationDescription: description,
                dataSourceAggregateDocument: new DataSourceAggregateDocument(sources
                    .Select(s => new DataSourceDocument(dataSourceIdentifier: s.Identifier, dataSourceFeature: s.Feature))
                    .ToList()));

        // A Missing Peak is a component the processing method expected but did not find: it holds no measurement.
        private static bool IsMissing(Peak peak) =>
            string.Equals(peak.PeakType?.Trim(), "Missing", StringComparison.OrdinalIgnoreCase);

        // A Group is a sum Empower lists among the peaks: never a Peak (ADR 0011).
        private static bool IsGroup(Peak peak) =>
            string.Equals(peak.PeakType?.Trim(), "Group", StringComparison.OrdinalIgnoreCase);

        private static bool IsUnknown(Peak peak) =>
            string.Equals(peak.PeakType?.Trim(), "Unknown", StringComparison.OrdinalIgnoreCase);

        private static ChromatographyPeak MapPeak(InjectionKey key, Channel channel, Result result, string identifier, Peak peak)
        {
            var retentionTime = peak.RetentionTime
                ?? throw new ArgumentException($"Injection {key}: peak {identifier} of Result {result.ResultId} has no retention time.");
            // Only worked out when needed: a Channel without a scale to µV can still have Peaks with neither.
            var signal = new Lazy<(string Unit, decimal Factor)>(() => Signal(key, channel));
            return new ChromatographyPeak(
                identifier: identifier,
                writtenName: Text(peak.Name),
                retentionTime: Seconds(retentionTime, key),
                peakStart: peak.StartTime is Quantity start ? new QuantityValue(ToSeconds(start, key), unit: "s") : null,
                peakEnd: peak.EndTime is Quantity end ? new QuantityValue(ToSeconds(end, key), unit: "s") : null,
                peakWidth: peak.Width is Quantity width ? Seconds(width, key) : null,
                peakArea: peak.Area is Quantity area ? Area(area, key, signal.Value) : null,
                peakHeight: peak.Height is Quantity height ? Height(height, key, signal.Value) : null,
                relativePeakArea: Percent(peak.PercentArea),
                relativePeakHeight: Percent(peak.PercentHeight),
                customInformationAggregateDocument: PeakCustomInformation(peak));
        }

        private static QuantityValue Area(Quantity area, InjectionKey key, (string Unit, decimal Factor) signal) =>
            new QuantityValue(Number(Decimal(area.Value) * AsmUnits.MicrovoltSecondsPer(area.Unit, key) * signal.Factor), unit: signal.Unit + ".s");

        private static QuantityValue Height(Quantity height, InjectionKey key, (string Unit, decimal Factor) signal) =>
            new QuantityValue(Number(Decimal(height.Value) * AsmUnits.MicrovoltsPer(height.Unit, key) * signal.Factor), unit: signal.Unit);

        // Empower reports peak areas and heights in µV, whatever the detector; ScaletoµV is the Channel's unit per µV
        // (1e-6 AU per µV for absorbance). The factor goes from µV to the ASM unit of the Channel's chromatogram.
        private static (string Unit, decimal Factor) Signal(InjectionKey key, Channel channel)
        {
            var unit = channel.Trace?.ValueUnit ?? channel.Spectra?.ValueUnit ?? channel.DetectorUnits ?? "";
            var signal = AsmUnits.Signal(unit, key);
            // Empower records 0 for a Channel with no scale, such as a pump pressure's.
            if (channel.ScaleToMicrovolts is not double scale || scale <= 0)
            {
                throw new NotSupportedException(
                    $"Injection {key}: Channel {channel.ChannelId} has no scale to µV, so its peak areas and heights can't be written in {signal.Unit}.");
            }

            // Empower stores the scale as a float: 1e-6 comes back as 9.99999997e-7. Its float value is the exact one.
            return (signal.Unit, (decimal)(float)scale * signal.Factor);
        }

        private static SecondsQuantityValue Seconds(Quantity time, InjectionKey key) =>
            new SecondsQuantityValue(ToSeconds(time, key), unit: SecondsQuantityValue.UnitEnum.S);

        private static double ToSeconds(Quantity time, InjectionKey key) =>
            Number(Decimal(time.Value) * AsmUnits.SecondsPer(time.Unit, key));

        private static PercentQuantityValue? Percent(double? value) =>
            value is double v ? new PercentQuantityValue(v, unit: PercentQuantityValue.UnitEnum.Percent) : null;

        // In decimal, so that unit factors add no binary noise; then back to the nearest double.
        private static decimal Decimal(double value) => (decimal)value;

        private static double Number(decimal value) => (double)(value / 1.0000000000000000000000000000m);

        // ASM has no slot for any of these, so they are said in custom information: that the Result is a Superseded
        // Result, only when it is, as every flag there; its Calibration, whenever Empower gives one, Amounts or not; for a
        // Result processed from a trace derived from its Channel (one wavelength of a PDA Channel, a Max Plot…), that
        // trace as Empower describes it; and Empower's own dilution when the Sample Resolver's Dilution Factor replaces
        // it with another, since the Amounts include Empower's.
        private static CustomInformationAggregateDocument? CustomInformation(SampleInformation sample, Result result)
        {
            var derived = (Field(result.OtherFields, "ProcessedChannelType") ?? "").IndexOf("Derived", StringComparison.OrdinalIgnoreCase) >= 0;
            var documents = new List<CustomInformationDocument>();
            if (IsSuperseded(result))
            {
                documents.Add(new CustomInformationDocument(
                    datumLabel: "superseded",
                    scalarBooleanDatum: true));
            }

            if (Text(Field(result.OtherFields, "CalibrationId")) is string calibration)
            {
                documents.Add(new CustomInformationDocument(
                    datumLabel: "calibration identifier",
                    scalarStringDatum: calibration));
            }

            if (derived && Text(Field(result.OtherFields, "ProcessedChanDesc")) is string trace)
            {
                documents.Add(new CustomInformationDocument(
                    datumLabel: "processed channel description",
                    scalarStringDatum: trace));
            }

            if (sample.DilutionFactor is double resolved && result.Dilution is double reported && resolved != reported)
            {
                documents.Add(new CustomInformationDocument(
                    datumLabel: "vendor dilution factor",
                    scalarDoubleDatum: reported));
            }

            return documents.Count == 0 ? null : new CustomInformationAggregateDocument(documents);
        }

        // Whether Empower says the Result is a Superseded Result.
        private static bool IsSuperseded(Result result) =>
            string.Equals(Text(Field(result.OtherFields, "ResultSuperseded")), "Yes", StringComparison.OrdinalIgnoreCase);

        // What ASM has no slot for: that the Peak is a Manually Integrated Peak, only when it is, and an Amount without a
        // unit, which Calculated Data can't hold (see AmountWithUnit).
        private static CustomInformationAggregateDocument? PeakCustomInformation(Peak peak)
        {
            var documents = new List<CustomInformationDocument>();
            if (IsManuallyIntegrated(peak))
            {
                documents.Add(new CustomInformationDocument(
                    datumLabel: "manually integrated",
                    scalarBooleanDatum: true));
            }

            if (peak.Amount is Quantity amount && AmountWithUnit(peak) == null)
            {
                documents.Add(new CustomInformationDocument(
                    datumLabel: "amount",
                    scalarDoubleDatum: amount.Value));
            }

            return documents.Count == 0 ? null : new CustomInformationAggregateDocument(documents);
        }

        // Empower writes a peak's integration type as one letter for its start and one for its end, lowercase for an
        // end placed by hand: a lowercase letter makes a Manually Integrated Peak. Empower's Manual mark on the Result
        // says nothing of it (see Manually Integrated Peak in CONTEXT.md).
        private static bool IsManuallyIntegrated(Peak peak) =>
            (Field(peak.OtherFields, "IntType") ?? "").Any(char.IsLower);

        private static string? Field(IReadOnlyDictionary<string, string> fields, string name) =>
            fields.TryGetValue(name, out var value) ? value : null;

        private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
    }
}
