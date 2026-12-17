using System;
using System.Collections.Generic;
using Empower2Asm.Core.Source;

namespace Empower2Asm.Core.Exporting
{
    /// <summary>
    /// One Empower session an Export Run works through, one call at a time: an Export Run with several sessions runs one
    /// call on each at once (ADR 0012).
    /// </summary>
    public interface IExportSession : IDisposable
    {
        /// <summary>The Projects the session can read.</summary>
        IReadOnlyList<string> ListProjects();

        /// <summary>The Injections of one Project that match a query, in the order they are to be exported.</summary>
        IReadOnlyList<InjectionKey> FindInjections(string project, InjectionQuery query);

        /// <summary>
        /// Reads one Injection, maps it, checks its ASM Document against the schema and writes it, unless it is
        /// unchanged since its document was written (ADR 0013). Each warning of the mapper is reported as it comes. An
        /// ASM Document that isn't valid fails with the errors found, and is not written.
        /// </summary>
        ExportedDocument Export(InjectionKey key, Action<string> warn);
    }
}
