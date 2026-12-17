using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Empower2Asm.Core.IO;
using Empower2Asm.Core.Mapping;
using Empower2Asm.Core.Snapshots;
using Empower2Asm.Core.Sites;
using Empower2Asm.Core.Source;
using Empower2Asm.Core.Validation;

namespace Empower2Asm.Core.Exporting
{
    /// <summary>
    /// An Export Run's session over an <see cref="IEmpowerSource"/> in this process: it writes each ASM Document to
    /// <c>&lt;output&gt;/&lt;Project&gt;/&lt;InjectionId&gt;.json</c>. An Injection unchanged since its document was
    /// written is not read again nor written (ADR 0013).
    /// </summary>
    public sealed class SourceSession : IExportSession
    {
        /// <summary>
        /// The folder under the output that holds, for each document written, the fingerprint of what it was written
        /// from and the SHA-256 of the document, at <c>&lt;Project&gt;/&lt;InjectionId&gt;.fingerprint</c>.
        /// </summary>
        public const string StateFolderName = "state";

        private readonly IEmpowerSource _source;
        private readonly string _output;
        private readonly SiteExtension _siteExtension;
        private readonly AsmValidator _validator;

        /// <summary>A session writing under <paramref name="output"/>.</summary>
        public SourceSession(IEmpowerSource source, string output, SiteExtension? siteExtension = null)
            : this(source, output, siteExtension, AsmValidator.LiquidChromatography)
        {
        }

        /// <summary>A session checking documents against another schema release, for tests.</summary>
        internal SourceSession(IEmpowerSource source, string output, SiteExtension? siteExtension, AsmValidator validator)
        {
            _source = source;
            _output = output;
            _siteExtension = siteExtension ?? new SiteExtension();
            _validator = validator;
        }

        /// <inheritdoc />
        public IReadOnlyList<string> ListProjects() => _source.ListProjects();

        /// <inheritdoc />
        public IReadOnlyList<InjectionKey> FindInjections(string project, InjectionQuery query) => _source.FindInjections(project, query);

        /// <inheritdoc />
        public ExportedDocument Export(InjectionKey key, Action<string> warn)
        {
            var path = FileOf(_output, key, ".json");
            var statePath = FileOf(Path.Combine(_output, StateFolderName), key, ".fingerprint");
            // Read before Empower is: the document that is there now, and what it was written from. Either may be
            // replaced meanwhile by an overlapping run; the document is then exported again.
            var written = Written(path, statePath);
            var fingerprint = "";
            var unchanged = false;
            var injection = _source.LoadInjection(key, described =>
            {
                fingerprint = Fingerprint(described);
                unchanged = written == fingerprint;
                return !unchanged;
            });
            if (unchanged)
            {
                return new ExportedDocument(path, Unchanged: true);
            }

            var document = InjectionMapper.Map(injection, _siteExtension, warn);
            Validate(document);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // The downstream may read the folder while a run writes it: it must never see a half-written document.
            // Streamed: a PDA Channel's spectra make a document of hundreds of MB. Its hash is of the bytes written, so
            // that the state names this document, whichever run's document is in place when the state is.
            var hash = "";
            ReplacedFile.Write(path, stream =>
            {
                using var sha = SHA256.Create();
                using (var hashing = new CryptoStream(stream, sha, CryptoStreamMode.Write, leaveOpen: true))
                {
                    AsmJson.Write(hashing, document);
                }

                hash = Hex(sha.Hash);
            });
            Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
            ReplacedFile.Write(statePath, stream =>
            {
                var bytes = Encoding.ASCII.GetBytes(fingerprint + " " + hash);
                stream.Write(bytes, 0, bytes.Length);
            });
            return new ExportedDocument(path, Unchanged: false);
        }

        /// <summary>Nothing to release: the source belongs to whoever created the session.</summary>
        public void Dispose()
        {
        }

        // Before anything is written, so that an invalid document never reaches the folder.
        private void Validate(AsmDocument document)
        {
            var json = AsmJson.ForValidation(document);
            if (!_validator.IsValid(json))
            {
                throw new InvalidAsmDocumentException(_validator.Release, _validator.Errors(json));
            }
        }

        /// <summary>
        /// The fingerprint the document in place was written from, when the state names that very document; null when
        /// there is no document, no state, or the state is of another document, or either can't be read now.
        /// </summary>
        private static string? Written(string path, string statePath)
        {
            try
            {
                if (!File.Exists(path) || !File.Exists(statePath))
                {
                    return null;
                }

                var state = File.ReadAllText(statePath).Split(' ');
                if (state.Length != 2)
                {
                    return null;
                }

                using var document = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sha = SHA256.Create();
                return Hex(sha.ComputeHash(document)) == state[1] ? state[0] : null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return null;
            }
        }

        private static string Hex(byte[] bytes) =>
            string.Concat(bytes.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));

        /// <summary>
        /// What a document is written from, as one text: the Injection as Empower describes it, without its Channels'
        /// acquired data, which Empower never changes once acquired; and the builds of the converter and of the Site
        /// Extension, either of which may write it otherwise.
        /// </summary>
        private string Fingerprint(Injection described)
        {
            var text = string.Join("\n",
                Build(typeof(SourceSession)),
                _siteExtension.GetType().FullName + " " + Build(_siteExtension.GetType()),
                Snapshot.ToJson(described));
            using var sha = SHA256.Create();
            return Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
        }

        // Changes with every change to the assembly's code.
        private static string Build(Type type) => type.Assembly.ManifestModule.ModuleVersionId.ToString();

        /// <summary>
        /// An Injection's file under a folder: a Project's in a folder named after it, unchanged; a sub-Project's,
        /// <c>Parent\Child</c>, in a folder under its parent's.
        /// </summary>
        private static string FileOf(string folder, InjectionKey key, string extension) =>
            Path.Combine(new[] { folder }.Concat(key.Project.Split('\\')).Concat(new[] { key.InjectionId.ToString(CultureInfo.InvariantCulture) + extension }).ToArray());
    }
}
