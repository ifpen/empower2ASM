using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Json.Schema;

namespace Empower2Asm.Core.Validation
{
    /// <summary>
    /// Checks ASM Documents against an ASM liquid chromatography schema: the one built into Core (REC/2026/09) unless a
    /// test gives an older release.
    /// </summary>
    internal sealed class AsmValidator
    {
        /// <summary>The built-in schema's resource name. See <c>Schemas/README.md</c>.</summary>
        public const string ResourceName = "Empower2Asm.Core.Schemas.liquid-chromatography.REC-2026-09.schema.json";

        private static readonly Lazy<AsmValidator> BuiltIn = new Lazy<AsmValidator>(() =>
        {
            using var stream = typeof(AsmValidator).Assembly.GetManifestResourceStream(ResourceName)
                ?? throw new InvalidOperationException($"Core is built without its schema, {ResourceName}.");
            using var reader = new StreamReader(stream);
            return FromText(reader.ReadToEnd());
        });

        private readonly JsonSchema _schema;

        private AsmValidator(JsonSchema schema, string release)
        {
            _schema = schema;
            Release = release;
        }

        /// <summary>The REC/2026/09 liquid chromatography schema every ASM Document is checked against.</summary>
        public static AsmValidator LiquidChromatography => BuiltIn.Value;

        /// <summary>The schema's release, such as <c>REC/2026/09</c>, as its <c>$id</c> names it.</summary>
        public string Release { get; }

        /// <summary>A validator for an unchanged ASM liquid chromatography schema.</summary>
        public static AsmValidator FromText(string schema)
        {
            string id;
            using (var document = JsonDocument.Parse(schema))
            {
                id = document.RootElement.TryGetProperty("$id", out var value) ? value.GetString() ?? "" : "";
            }

            var release = Regex.Match(id, @"/(REC/\d{4}/\d{2})/");
            return new AsmValidator(JsonSchema.FromText(schema), release.Success ? release.Groups[1].Value : id);
        }

        /// <summary>
        /// Whether the document is valid, from a yes/no evaluation. It takes minutes on a full-length chromatogram's
        /// values: the Exporter checks a document with its data cubes cut down (ADR 0009).
        /// </summary>
        public bool IsValid(string json)
        {
            using var document = JsonDocument.Parse(json);
            return _schema.Evaluate(document.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.Flag }).IsValid;
        }

        /// <summary>
        /// Every error found by following the evaluation through its failures only, in document order; none for a valid
        /// document. Listing a result per value, it is meant for a document with its data cubes cut down, as the
        /// Exporter checks it.
        /// </summary>
        public IReadOnlyList<SchemaError> Errors(string json)
        {
            using var document = JsonDocument.Parse(json);
            var results = _schema.Evaluate(document.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.Hierarchical });
            var errors = new List<SchemaError>();
            Collect(results, onLikeliestBranch: true, errors);
            return errors.Distinct().ToList();
        }

        // The errors of a failed evaluation and of its failed parts. Where the schema offers alternatives (anyOf, oneOf),
        // such as one per detector, every one the document doesn't match has failed: only the errors of the one it most
        // probably meant are marked as likeliest.
        private static void Collect(EvaluationResults node, bool onLikeliestBranch, List<SchemaError> errors)
        {
            if (node.IsValid)
            {
                return;
            }

            var location = node.InstanceLocation.ToString();
            var path = node.EvaluationPath.ToString();
            foreach (var error in node.Errors ?? new Dictionary<string, string>())
            {
                // The messages quote JSON values escaped: Expected ""mAU"".
                errors.Add(new SchemaError(location, error.Key, error.Value.Replace("\\u0022", "\""), path, onLikeliestBranch));
            }

            var failed = (node.Details ?? Enumerable.Empty<EvaluationResults>()).Where(d => !d.IsValid).ToList();
            var alternatives = failed
                .Select(d => (Node: d, Combinator: Combinator(path, d.EvaluationPath.ToString())))
                .ToList();
            foreach (var (child, _) in alternatives.Where(a => a.Combinator == null))
            {
                Collect(child, onLikeliestBranch, errors);
            }

            // The failed alternatives of an anyOf or oneOf the document satisfies are no errors.
            var failedCombinators = node.Errors?.Keys ?? Enumerable.Empty<string>();
            foreach (var branches in alternatives.Where(a => a.Combinator != null && failedCombinators.Contains(a.Combinator)).GroupBy(a => a.Combinator))
            {
                var collected = branches.Select(b =>
                {
                    var own = new List<SchemaError>();
                    Collect(b.Node, onLikeliestBranch, own);
                    return own;
                }).ToList();
                var likeliest = collected.Max(b => Likelihood(b, location));
                foreach (var branch in collected)
                {
                    errors.AddRange(Likelihood(branch, location).Equals(likeliest)
                        ? branch
                        : branch.Select(e => e with { OnLikeliestBranch = false }));
                }
            }
        }

        // How likely the document meant an alternative, as Python's jsonschema judges it: least, one whose type the value
        // doesn't even have (an array where it expects an object); then, the fewer errors, the likelier (the alternative
        // of the right detector fails only where the document is wrong, the others also on the detector's own units).
        private static (bool OfItsType, int Fewer) Likelihood(List<SchemaError> branch, string location)
        {
            var likeliest = branch.Where(e => e.OnLikeliestBranch).ToList();
            return (!likeliest.Any(e => e.Keyword == "type" && e.Location == location), -likeliest.Count);
        }

        // "anyOf" or "oneOf" when a child evaluation is one of its parent's alternatives.
        private static string? Combinator(string parentPath, string childPath)
        {
            if (!childPath.StartsWith(parentPath + "/", StringComparison.Ordinal))
            {
                return null;
            }

            var keyword = childPath.Substring(parentPath.Length + 1).Split('/')[0];
            return keyword == "anyOf" || keyword == "oneOf" ? keyword : null;
        }
    }
}
