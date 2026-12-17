using System;
using System.Collections.Generic;
using System.Linq;

namespace Empower2Asm.Core.Source
{
    /// <summary>
    /// Read-only access to Empower data, as Core sees it. Implemented over the Empower Toolkit by the adapter, and over
    /// recorded snapshots for tests. Values and units are those Empower reports; no conversion happens here.
    /// </summary>
    public interface IEmpowerSource
    {
        /// <summary>The Empower database this source reads from.</summary>
        string Database { get; }

        /// <summary>The Projects this source can read.</summary>
        IReadOnlyList<string> ListProjects();

        /// <summary>The Injections of one Project that match a query, in no particular order.</summary>
        IReadOnlyList<InjectionKey> FindInjections(string project, InjectionQuery query);

        /// <summary>
        /// One Injection with everything Core needs to map it. Its Channels' acquired data, by far the costliest to read,
        /// is read only when <paramref name="withData"/> says so of the Injection described without it: otherwise each
        /// Channel's Trace and Spectra are null.
        /// </summary>
        Injection LoadInjection(InjectionKey key, Func<Injection, bool> withData);
    }

    /// <summary>Reading an <see cref="IEmpowerSource"/>.</summary>
    public static class EmpowerSources
    {
        /// <summary>One Injection with everything Core needs to map it, its Channels' acquired data included.</summary>
        public static Injection LoadInjection(this IEmpowerSource source, InjectionKey key) => source.LoadInjection(key, _ => true);

        /// <summary>The Injection without its Channels' acquired data.</summary>
        public static Injection WithoutData(Injection injection) =>
            injection with { Channels = injection.Channels.Select(c => c with { Trace = null, Spectra = null }).ToList() };
    }
}
