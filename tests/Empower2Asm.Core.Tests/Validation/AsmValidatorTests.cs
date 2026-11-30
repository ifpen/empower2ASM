using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Empower2Asm.Core.Mapping;
using Empower2Asm.Core.Snapshots;
using Empower2Asm.Core.Source;
using Empower2Asm.Core.Validation;
using Xunit;

namespace Empower2Asm.Core.Tests.Validation
{
    public class AsmValidatorTests
    {
        private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");

        [Fact]
        public void The_built_in_schema_is_Allotropes_REC_2026_09_unchanged()
        {
            using var schema = typeof(AsmValidator).Assembly.GetManifestResourceStream(AsmValidator.ResourceName)!;

            Assert.Equal(RecordedSha256(Path.Combine(Fixtures, "core-schema", "README.md")), Sha256(schema));
            Assert.Equal("REC/2026/09", AsmValidator.LiquidChromatography.Release);
        }

        [Fact]
        public void The_test_schema_is_Allotropes_REC_2026_07_unchanged()
        {
            using var schema = File.OpenRead(Rec202607Path);

            Assert.Equal(RecordedSha256(Path.Combine(Fixtures, "schemas", "README.md")), Sha256(schema));
            Assert.Equal("REC/2026/07", Rec202607.Release);
        }

        // The Exporter validates every data cube's first values only (ADR 0009): that holds only while the schema asks
        // nothing more of the values than to be numbers (or null). A schema release that adds a count, a range or any
        // other constraint on them fails this test, and the cut has to be reconsidered.
        [Fact]
        public void The_schema_asks_nothing_of_a_data_cubes_values_but_to_be_numbers()
        {
            var schema = JsonNode.Parse(typeof(AsmValidator).Assembly.GetManifestResourceStream(AsmValidator.ResourceName)!)!;
            var cube = schema["$defs"]!["http://purl.allotrope.org/json-schemas/adm/core/REC/2026/09/cube.schema"]!["$defs"]!;

            Assert.Equal(
                new[]
                {
                    @"tDatacubeData {""allOf"":[{""$ref"":""#/$defs/tDimensionData""},{""$ref"":""#/$defs/tMeasureData""}]}",
                    @"tDimensionData {""properties"":{""dimensions"":{""items"":{""oneOf"":[{""$ref"":""#/$defs/tDimensionArray""},{""$ref"":""#/$defs/tFunction""}]},""type"":""array""}},""required"":[""dimensions""]}",
                    @"tMeasureData {""oneOf"":[{""properties"":{""measures"":{""items"":{""$ref"":""#/$defs/tMeasureArray""},""type"":""array""}},""required"":[""measures""]},{""properties"":{""points"":{""items"":{""$ref"":""#/$defs/tTupleData""},""type"":""array""}},""required"":[""points""]}]}",
                    @"tDimensionArray {""$comment"":""homogenous array of data used in explicit dimension arrays"",""oneOf"":[{""$ref"":""#/$defs/tNumberArray""},{""$ref"":""#/$defs/tBooleanArray""},{""$ref"":""#/$defs/tStringArray""}]}",
                    @"tMeasureArray {""$comment"":""homogenous array of data used in explicit measure arrays, may contain null values"",""oneOf"":[{""$ref"":""#/$defs/tNumberOrNullArray""},{""$ref"":""#/$defs/tBooleanOrNullArray""},{""$ref"":""#/$defs/tStringOrNullArray""}]}",
                    @"tNumberArray {""$comment"":""homogenous array of numbers"",""items"":{""type"":""number""},""type"":""array""}",
                    @"tNumberOrNullArray {""$comment"":""homogenous array of numbers, may contain null values"",""items"":{""anyOf"":[{""type"":""number""},{""type"":""null""}]},""type"":""array""}",
                },
                new[] { "tDatacubeData", "tDimensionData", "tMeasureData", "tDimensionArray", "tMeasureArray", "tNumberArray", "tNumberOrNullArray" }
                    .Select(name => $"{name} {cube[name]!.ToJsonString()}"));
            // A data cube's data is that definition, and nowhere else does the schema say more of it.
            Assert.Equal(
                new[] { "http://purl.allotrope.org/json-schemas/adm/core/REC/2026/09/cube.schema/tDatacube" },
                DataOfCubes(schema, "").Distinct());
        }

        [Fact]
        public void A_mapped_ASM_Document_is_valid()
        {
            var json = DemoJson();

            Assert.True(AsmValidator.LiquidChromatography.IsValid(json));
            Assert.Empty(AsmValidator.LiquidChromatography.Errors(json));
        }

        [Fact]
        public void An_invalid_ASM_Document_is_located_where_it_fails()
        {
            var document = JsonNode.Parse(DemoJson())!;
            First(document, "peak area")!["value"] = "a lot";
            var json = document.ToJsonString();

            var errors = AsmValidator.LiquidChromatography.Errors(json);

            Assert.False(AsmValidator.LiquidChromatography.IsValid(json));
            Assert.EndsWith("/peak area/value", Assert.Single(SchemaError.Deepest(errors)));
            Assert.Contains(errors, e => e.Location.EndsWith("/peak area/value") && e.Keyword == "type");
            // A peak has a retention time or a retention volume: the one it doesn't have is no error.
            Assert.DoesNotContain(errors, e => e.Message.Contains("retention volume"));
        }

        [Fact]
        public void A_value_that_is_not_a_number_among_a_chromatograms_values_is_located_there_not_where_other_detectors_would()
        {
            var document = JsonNode.Parse(AsmJson.Serialize(InjectionMapper.Map(
                new SnapshotSource(Path.Combine(Fixtures, "snapshots"), "EMPOWER").LoadInjection(new InjectionKey("EMPOWER", "Fixtures", 1783)))))!;
            var values = LongestNumberArray(document);
            var last = values.Count - 1;
            values[last] = "not a number";
            var json = document.ToJsonString();

            var errors = AsmValidator.LiquidChromatography.Errors(json);

            Assert.False(AsmValidator.LiquidChromatography.IsValid(json));
            Assert.EndsWith("/" + last, Assert.Single(SchemaError.Deepest(errors)));
            // Every detector the schema knows is an alternative, which the document fails too: listed, but not where it fails.
            Assert.Contains(errors, e => !e.OnLikeliestBranch);
        }

        [Fact]
        public void A_location_inside_the_measurements_is_shown_from_them()
        {
            Assert.Equal(
                "…/measurement document/1/chromatogram data cube",
                SchemaError.Shorten("/liquid chromatography aggregate document/liquid chromatography document/0/measurement aggregate document/measurement document/1/chromatogram data cube"));
            Assert.Equal("/$asm.manifest", SchemaError.Shorten("/$asm.manifest"));
        }

        internal static string Rec202607Path =>
            Path.Combine(Fixtures, "schemas", "REC", "2026", "07", "liquid-chromatography.tabular.embed.schema.json");

        /// <summary>The release before the one the converter follows: some recorded Injections' documents are invalid against it.</summary>
        internal static AsmValidator Rec202607 => LazyRec202607.Value;

        private static readonly Lazy<AsmValidator> LazyRec202607 = new Lazy<AsmValidator>(() => AsmValidator.FromText(File.ReadAllText(Rec202607Path)));

        private static string DemoJson() =>
            AsmJson.Serialize(InjectionMapper.Map(Snapshot.Load(Path.Combine(Fixtures, "snapshots", "Demo", "1001.json"))));

        private static string RecordedSha256(string note) =>
            Regex.Match(File.ReadAllText(note), "SHA-256: `([0-9a-f]{64})`").Groups[1].Value;

        private static string Sha256(Stream stream)
        {
            using var sha = SHA256.Create();
            return string.Concat(sha.ComputeHash(stream).Select(b => b.ToString("x2")));
        }

        private static JsonObject? First(JsonNode? node, string property) => node switch
        {
            JsonObject o when o[property] is JsonObject found => found,
            JsonObject o => o.Select(p => First(p.Value, property)).FirstOrDefault(f => f != null),
            JsonArray a => a.Select(i => First(i, property)).FirstOrDefault(f => f != null),
            _ => null,
        };

        // Where the schema defines a data cube's "data" next to its "cube-structure": the definition's id and name.
        private static System.Collections.Generic.IEnumerable<string> DataOfCubes(JsonNode? node, string where) => node switch
        {
            JsonObject o when o["properties"] is JsonObject p && p.ContainsKey("data") && p.ContainsKey("cube-structure") =>
                new[] { where }.Concat(o.SelectMany(e => DataOfCubes(e.Value, where))),
            JsonObject o when o["$defs"] is JsonObject defs =>
                o.Where(e => e.Key != "$defs").SelectMany(e => DataOfCubes(e.Value, where))
                    .Concat(defs.SelectMany(d => DataOfCubes(d.Value, d.Key.StartsWith("http", StringComparison.Ordinal) ? d.Key : where + "/" + d.Key))),
            JsonObject o => o.SelectMany(e => DataOfCubes(e.Value, where)),
            JsonArray a => a.SelectMany(i => DataOfCubes(i, where)),
            _ => Enumerable.Empty<string>(),
        };

        private static JsonArray LongestNumberArray(JsonNode node) =>
            Arrays(node).Where(a => a.All(i => i is JsonValue)).OrderByDescending(a => a.Count).First();

        private static System.Collections.Generic.IEnumerable<JsonArray> Arrays(JsonNode? node) => node switch
        {
            JsonArray a => new[] { a }.Concat(a.SelectMany(Arrays)),
            JsonObject o => o.SelectMany(p => Arrays(p.Value)),
            _ => Enumerable.Empty<JsonArray>(),
        };
    }
}
