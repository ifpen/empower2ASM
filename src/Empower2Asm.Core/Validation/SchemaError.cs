using System;
using System.Collections.Generic;
using System.Linq;

namespace Empower2Asm.Core.Validation
{
    /// <summary>
    /// One reason an ASM Document isn't valid: where in the document (a JSON Pointer), the schema keyword that failed,
    /// its message, and where in the schema the keyword is.
    /// </summary>
    /// <param name="OnLikeliestBranch">
    /// False when the error comes from an alternative of the schema (one detector among others) that the document most
    /// probably didn't mean: listed, but not where the document fails.
    /// </param>
    internal sealed record SchemaError(string Location, string Keyword, string Message, string SchemaPath, bool OnLikeliestBranch)
    {
        // Where an ASM Document's Measurements are: locations inside them are shown from there.
        private const string Measurements =
            "/liquid chromatography aggregate document/liquid chromatography document/0/measurement aggregate document/";

        /// <summary>
        /// Where the document fails: the distinct locations of the likeliest errors that hold no other, in document order.
        /// </summary>
        public static IReadOnlyList<string> Deepest(IEnumerable<SchemaError> errors)
        {
            var locations = errors.Where(e => e.OnLikeliestBranch).Select(e => e.Location).Distinct().ToList();
            return locations
                .Where(l => !locations.Any(other => other.StartsWith(l + "/", StringComparison.Ordinal)))
                .ToList();
        }

        /// <summary>A location shown from the Measurements when it is inside them, so that a log line stays readable.</summary>
        public static string Shorten(string location) =>
            location.StartsWith(Measurements, StringComparison.Ordinal)
                ? "…/" + location.Substring(Measurements.Length)
                : location;
    }
}
