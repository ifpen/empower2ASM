using System;
using System.Collections.Generic;
using System.Linq;

namespace Empower2Asm.Core.Validation
{
    /// <summary>An ASM Document that isn't valid against the schema: its Injection fails rather than being written.</summary>
    internal sealed class InvalidAsmDocumentException : Exception
    {
        // Enough to say where to look on one log line; the rest are listed apart.
        private const int LocationsShown = 3;

        public InvalidAsmDocumentException(string release, IReadOnlyList<SchemaError> errors)
            : base(Describe(release, errors))
        {
            Release = release;
            Errors = errors;
        }

        /// <summary>The schema release the document was checked against.</summary>
        public string Release { get; }

        /// <summary>Every error found.</summary>
        public IReadOnlyList<SchemaError> Errors { get; }

        private static string Describe(string release, IReadOnlyList<SchemaError> errors)
        {
            var deepest = SchemaError.Deepest(errors);
            var text = $"not valid against the liquid chromatography schema {release}";
            return deepest.Count == 0
                ? text
                : $"{text} at {string.Join(", ", deepest.Take(LocationsShown).Select(SchemaError.Shorten))}";
        }
    }
}
