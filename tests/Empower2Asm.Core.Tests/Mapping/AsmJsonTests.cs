using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Empower2Asm.Core.Mapping;
using Empower2Asm.Core.Snapshots;
using Empower2Asm.Core.Source;
using Xunit;

namespace Empower2Asm.Core.Tests.Mapping
{
    public sealed class AsmJsonTests : IDisposable
    {
        private const int Spectra = 72000;
        private const int Wavelengths = 221;

        private readonly string _file = Path.Combine(Path.GetTempPath(), $"empower2asm-{Guid.NewGuid():N}.json");

        public void Dispose() => File.Delete(_file);

        [Fact]
        public void The_spectra_of_a_30_minute_PDA_Channel_are_written_in_full_in_a_32_bit_process()
        {
            Assert.False(Environment.Is64BitProcess);
            var injection = WithFullSizeSpectra(new SnapshotSource(Path.Combine(AppContext.BaseDirectory, "Fixtures", "snapshots"), "EMPOWER")
                .LoadInjection(new InjectionKey("EMPOWER", "Fixtures", 2443)));

            using (var stream = File.Create(_file))
            {
                AsmJson.Write(stream, InjectionMapper.Map(injection));
            }

            var values = ReadSpectra(File.ReadAllBytes(_file));
            Assert.Equal(Spectra * Wavelengths, values.Length);
            // Value t × 221 + w is the spectrum at time t, wavelength w: (w + 1000 × (t mod 3)) µAU, here in mAU.
            Assert.Equal(0, values[0]);
            Assert.Equal(0.001, values[1]);
            Assert.Equal(1, values[Wavelengths]);
            Assert.Equal(2.005, values[(2 * Wavelengths) + 5]);
            Assert.Equal(2.22, values[values.Length - 1]);
            AsmSchema.AssertValidFile(_file);
        }

        [Fact]
        public void The_document_validated_holds_the_first_values_of_the_spectra()
        {
            var injection = WithFullSizeSpectra(new SnapshotSource(Path.Combine(AppContext.BaseDirectory, "Fixtures", "snapshots"), "EMPOWER")
                .LoadInjection(new InjectionKey("EMPOWER", "Fixtures", 2443)));

            var json = AsmJson.ForValidation(InjectionMapper.Map(injection));

            var values = ReadSpectra(System.Text.Encoding.UTF8.GetBytes(json));
            Assert.Equal(new[] { 0, 0.001, 0.002, 0.003, 0.004, 0.005, 0.006, 0.007, 0.008, 0.009 }, values);
        }

        [Fact]
        public void The_document_validated_holds_the_first_values_of_each_data_cube_and_everything_else_in_full()
        {
            var document = InjectionMapper.Map(new SnapshotSource(Path.Combine(AppContext.BaseDirectory, "Fixtures", "snapshots"), "EMPOWER")
                .LoadInjection(new InjectionKey("EMPOWER", "Fixtures", 1783)));

            var validated = JsonNode.Parse(AsmJson.ForValidation(document))!;
            var written = JsonNode.Parse(AsmJson.Serialize(document))!;

            var cubes = Cubes(validated).Zip(Cubes(written), (c, f) => (Cut: c, Full: f)).ToList();
            // Six Channels, a chromatogram each.
            Assert.Equal(6, cubes.Count);
            foreach (var (cut, full) in cubes)
            {
                foreach (var part in new[] { "dimensions", "measures" })
                {
                    foreach (var (values, all) in cut["data"]![part]!.AsArray().Zip(full["data"]![part]!.AsArray(), (c, f) => (c!.AsArray(), f!.AsArray())))
                    {
                        Assert.True(all.Count > 10);
                        Assert.Equal(all.Take(10).Select(v => v!.ToJsonString()), values.Select(v => v!.ToJsonString()));
                    }
                }

                cut.Remove("data");
                full.Remove("data");
            }

            // Once their values are set aside, the two documents are the same.
            Assert.Equal(written.ToJsonString(), validated.ToJsonString());
        }

        private static System.Collections.Generic.List<JsonObject> Cubes(JsonNode? node) => node switch
        {
            JsonObject o when o.ContainsKey("cube-structure") && o.ContainsKey("data") => new System.Collections.Generic.List<JsonObject> { o },
            JsonObject o => o.SelectMany(p => Cubes(p.Value)).ToList(),
            JsonArray a => a.SelectMany(Cubes).ToList(),
            _ => new System.Collections.Generic.List<JsonObject>(),
        };

        // A consumer compares documents to tell a reprocessed Injection from one exported again: nothing drawn afresh
        // on each export, such as a random identifier (the spectra placeholder), may reach the bytes.
        [Theory]
        [InlineData(2443)] // PDA spectra, streamed in place of a placeholder
        [InlineData(1783)] // calibrated Result
        public void The_same_Injection_exported_again_is_written_as_the_same_bytes(int injectionId)
        {
            Assert.Equal(Export(injectionId), Export(injectionId));
        }

        // Each time and value of a chromatogram is written as its decimal in ASM units, as the decimals of the PDA spectra
        // and Diagnostic Traces are: never in a double's exponent notation, which a value below 1e-4 (2763's baseline) would
        // take, nor with a double's binary noise.
        [Theory]
        [InlineData("Demo", "1001.json")]
        [InlineData("Fixtures", "1751.json")]
        [InlineData("Fixtures", "1783.json")]
        [InlineData("Fixtures", "2443.json")]
        [InlineData("Fixtures", "2763.json")]
        public void A_chromatogram_is_written_as_the_decimals_of_its_values_in_ASM_units(string project, string file)
        {
            var injection = Snapshot.Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", "snapshots", project, file));

            var measurements = JsonDocument.Parse(AsmJson.Serialize(InjectionMapper.Map(injection))).RootElement
                .GetProperty("liquid chromatography aggregate document")
                .GetProperty("liquid chromatography document")[0]
                .GetProperty("measurement aggregate document")
                .GetProperty("measurement document")
                .EnumerateArray()
                .Where(m => m.TryGetProperty("chromatogram data cube", out _))
                .ToList();

            Assert.NotEmpty(measurements);
            foreach (var measurement in measurements)
            {
                var identifier = measurement.GetProperty("measurement identifier").GetString()!;
                var trace = injection.Channels.Single(c => identifier.EndsWith("/" + c.ChannelId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)).Trace!;
                var data = measurement.GetProperty("chromatogram data cube").GetProperty("data");

                Assert.Equal(
                    Decimals(trace.Times, AsmUnits.SecondsPer(trace.TimeUnit, injection.Key)),
                    data.GetProperty("dimensions")[0].EnumerateArray().Select(v => v.GetRawText()));
                Assert.Equal(
                    Decimals(trace.Values, AsmUnits.Signal(trace.ValueUnit, injection.Key).Factor),
                    data.GetProperty("measures")[0].EnumerateArray().Select(v => v.GetRawText()));
            }
        }

        private static string[] Decimals(float[] values, decimal factor) =>
            values.Select(v => AsmNumbers.Scaled(v, factor).ToString(CultureInfo.InvariantCulture)).ToArray();

        private static byte[] Export(int injectionId)
        {
            var injection = new SnapshotSource(Path.Combine(AppContext.BaseDirectory, "Fixtures", "snapshots"), "EMPOWER")
                .LoadInjection(new InjectionKey("EMPOWER", "Fixtures", injectionId));
            using var buffer = new MemoryStream();
            AsmJson.Write(buffer, InjectionMapper.Map(injection));
            return buffer.ToArray();
        }

        private static Injection WithFullSizeSpectra(Injection recorded)
        {
            var values = new float[Spectra][];
            for (var t = 0; t < Spectra; t++)
            {
                values[t] = new float[Wavelengths];
                for (var w = 0; w < Wavelengths; w++)
                {
                    values[t][w] = (float)((w + (1000 * (t % 3))) / 1e6);
                }
            }

            return recorded with
            {
                Channels = recorded.Channels.Select(c => c.Spectra == null ? c : c with
                {
                    Spectra = c.Spectra with
                    {
                        // 40 spectra per second for 30 minutes.
                        Times = Enumerable.Range(0, Spectra).Select(t => t / 2400f).ToArray(),
                        Values = values,
                    },
                }).ToList(),
            };
        }

        // Reads the whole document token by token, so that it is checked to be JSON without being held as a tree, and
        // returns the values of its one spectra cube.
        private static double[] ReadSpectra(byte[] json)
        {
            var reader = new Utf8JsonReader(json);
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("three-dimensional ultraviolet spectrum data cube"))
                {
                    // The data's measures, not the structure's: they come after "data".
                    SkipTo(ref reader, "data");
                    SkipTo(ref reader, "measures");

                    Assert.True(reader.Read() && reader.TokenType == JsonTokenType.StartArray);
                    Assert.True(reader.Read() && reader.TokenType == JsonTokenType.StartArray);
                    var values = new double[Spectra * Wavelengths];
                    var count = 0;
                    while (reader.Read() && reader.TokenType == JsonTokenType.Number)
                    {
                        values[count++] = reader.GetDouble();
                    }

                    Array.Resize(ref values, count);
                    while (reader.Read())
                    {
                    }

                    return values;
                }
            }

            throw new Xunit.Sdk.XunitException("The document has no spectra cube.");
        }

        private static void SkipTo(ref Utf8JsonReader reader, string property)
        {
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals(property))
                {
                    return;
                }
            }

            throw new Xunit.Sdk.XunitException($"The spectra cube has no \"{property}\".");
        }
    }
}
