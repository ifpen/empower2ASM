using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using Empower2Asm.Core.Sites;
using Empower2Asm.Core.Source;
using Empower2Asm.Core.Validation;

namespace Empower2Asm.Core.Exporting
{
    /// <summary>
    /// Runs one Export Run: selects Injections Project by Project and exports each one through its sessions, writing
    /// <c>&lt;output&gt;/&lt;Project&gt;/&lt;InjectionId&gt;.json</c>. With several sessions, each works on one Project
    /// selection or one Injection at a time, all at once (ADR 0012).
    /// </summary>
    public sealed class Exporter
    {
        /// <summary>The folder under the output that holds each run's log by default.</summary>
        public const string LogFolderName = "logs";

        private readonly IReadOnlyList<IExportSession> _sessions;
        private readonly Action<string> _log;
        private readonly string? _schemaErrors;
        private readonly object _gate = new object();

        /// <summary>
        /// Creates an exporter reading <paramref name="source"/> in this process, writing under <paramref name="output"/>
        /// and logging each line to <paramref name="log"/>. Every error of an invalid ASM Document is appended to
        /// <paramref name="schemaErrors"/> when given; the log names only where it fails.
        /// </summary>
        public Exporter(IEmpowerSource source, string output, Action<string> log, SiteExtension? siteExtension = null, string? schemaErrors = null)
            : this(new[] { new SourceSession(source, output, siteExtension) }, log, schemaErrors)
        {
        }

        /// <summary>An exporter checking documents against another schema release, for tests.</summary>
        internal Exporter(IEmpowerSource source, string output, Action<string> log, SiteExtension? siteExtension, string? schemaErrors, AsmValidator validator)
            : this(new[] { new SourceSession(source, output, siteExtension, validator) }, log, schemaErrors)
        {
        }

        /// <summary>
        /// Creates an exporter working through <paramref name="sessions"/>, one call on each at a time and all at once,
        /// logging each line to <paramref name="log"/>. The sessions stay the caller's to dispose.
        /// </summary>
        public Exporter(IReadOnlyList<IExportSession> sessions, Action<string> log, string? schemaErrors = null)
        {
            if (sessions.Count == 0)
            {
                throw new ArgumentException("An Export Run needs a session.", nameof(sessions));
            }

            _sessions = sessions;
            _log = log;
            _schemaErrors = schemaErrors;
        }

        /// <summary>Exports the Injections a query selects in each Project, or in every visible Project when <paramref name="projects"/> is null.</summary>
        public ExportSummary Run(IReadOnlyList<string>? projects, InjectionQuery query)
        {
            var run = new RunState();
            var schedule = new Schedule(Selected(projects, run));
            if (_sessions.Count == 1)
            {
                Work(_sessions[0], schedule, query, run);
            }
            else
            {
                // What Work doesn't isolate (the log failing, for one) ends the run, as it does with one session.
                ExceptionDispatchInfo? error = null;
                var workers = _sessions.Select(session => new Thread(() =>
                {
                    try
                    {
                        Work(session, schedule, query, run);
                    }
                    catch (Exception e)
                    {
                        Interlocked.CompareExchange(ref error, ExceptionDispatchInfo.Capture(e), null);
                        schedule.Stop();
                    }
                })).ToList();
                workers.ForEach(worker => worker.Start());
                workers.ForEach(worker => worker.Join());
                error?.Throw();
            }

            var summary = new ExportSummary(run.Converted, run.Unchanged, run.WithWarnings, run.FailedInjections, run.FailedProjects);
            Log(summary.ToString());
            return summary;
        }

        // The Projects to select, each once, as Empower spells it. A named Project that can't be found fails here.
        private List<string> Selected(IReadOnlyList<string>? projects, RunState run)
        {
            var session = _sessions[0];
            // Named Projects are looked up among Empower's on the first one, so that a listing failure fails each of
            // them, as a login failure does.
            IReadOnlyList<string>? listed = projects == null ? session.ListProjects() : null;
            // A Project named twice, in any case, is exported once.
            var selected = new List<string>();
            var exported = new HashSet<string>(StringComparer.Ordinal);
            foreach (var named in projects ?? listed!)
            {
                var project = named;
                try
                {
                    if (projects != null)
                    {
                        listed ??= session.ListProjects();
                        project = AsEmpowerSpellsIt(named, listed);
                    }
                }
                catch (Exception e)
                {
                    run.FailedProjects.Add(project);
                    Log($"Project '{project}' FAILED: {Describe(e)}");
                    continue;
                }

                if (exported.Add(project))
                {
                    selected.Add(project);
                }
            }

            return selected;
        }

        // One session's share of the run: a Project selection or an Injection at a time, until nothing is left.
        private void Work(IExportSession session, Schedule schedule, InjectionQuery query, RunState run)
        {
            string? current = null;
            while (schedule.Next(current) is var (project, key) && (project != null || key != null))
            {
                if (key == null)
                {
                    current = project!;
                    IReadOnlyList<InjectionKey> keys = Array.Empty<InjectionKey>();
                    try
                    {
                        keys = Select(session, project!, query, run);
                    }
                    finally
                    {
                        // Also when the selection didn't end, so that no session waits for it.
                        schedule.Selected(project!, keys);
                    }
                }
                else
                {
                    current = key.Project;
                    Export(session, key, run);
                }
            }
        }

        private IReadOnlyList<InjectionKey> Select(IExportSession session, string project, InjectionQuery query, RunState run)
        {
            try
            {
                var keys = session.FindInjections(project, query);
                Log($"Project '{project}': {keys.Count} Injection(s) selected.");
                return keys;
            }
            catch (Exception e)
            {
                lock (_gate)
                {
                    run.FailedProjects.Add(project);
                }

                Log($"Project '{project}' FAILED: {Describe(e)}");
                return Array.Empty<InjectionKey>();
            }
        }

        private void Export(IExportSession session, InjectionKey key, RunState run)
        {
            var watch = Stopwatch.StartNew();
            var warned = false;
            try
            {
                var document = session.Export(key, warning =>
                {
                    warned = true;
                    Log($"{key} warning: {warning}");
                });
                lock (_gate)
                {
                    if (document.Unchanged)
                    {
                        run.Unchanged++;
                    }
                    else
                    {
                        run.Converted++;
                    }

                    if (warned)
                    {
                        run.WithWarnings.Add(key);
                    }
                }

                Log($"{key} {(document.Unchanged ? "unchanged" : "OK")}: {document.Path} ({Seconds(watch)})");
            }
            catch (InvalidAsmDocumentException e)
            {
                lock (_gate)
                {
                    run.FailedInjections.Add(key);
                    _log($"{key} FAILED: {e.Message} ({ListErrors(key, e)}) ({Seconds(watch)})");
                }
            }
            catch (Exception e)
            {
                // Whatever went wrong (Empower, the data, a Site Extension rule, the disk) concerns this Injection
                // only: a later run whose window covers it retries it.
                lock (_gate)
                {
                    run.FailedInjections.Add(key);
                }

                Log($"{key} FAILED: {Describe(e)} ({Seconds(watch)})");
            }
        }

        // One line at a time, whichever session writes it.
        private void Log(string line)
        {
            lock (_gate)
            {
                _log(line);
            }
        }

        // How many errors an invalid document has, and where they are all listed: one block per Injection in the schema
        // errors file, the likeliest first, then those of the schema's alternatives the document most probably didn't mean.
        private string ListErrors(InjectionKey key, InvalidAsmDocumentException invalid)
        {
            var count = $"{invalid.Errors.Count} errors";
            if (_schemaErrors == null)
            {
                return count;
            }

            var block = new StringBuilder();
            block.AppendLine(DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) +
                $" {key}: not valid against the liquid chromatography schema {invalid.Release}");
            foreach (var error in invalid.Errors.Where(e => e.OnLikeliestBranch))
            {
                block.AppendLine($"  {Line(error)}");
            }

            if (invalid.Errors.Any(e => !e.OnLikeliestBranch))
            {
                block.AppendLine("  In the schema's alternatives the document most probably doesn't mean:");
                foreach (var error in invalid.Errors.Where(e => !e.OnLikeliestBranch))
                {
                    block.AppendLine($"    {Line(error)}");
                }
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_schemaErrors))!);
                File.AppendAllText(_schemaErrors, block.ToString(), new UTF8Encoding(false));
                return $"{count}, all in {_schemaErrors}";
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return $"{count}, not listed: {OneLine(e.Message)}";
            }
        }

        private static string Line(SchemaError error) =>
            OneLine($"{error.Location} [{error.Keyword}] {error.Message} (schema {error.SchemaPath})");

        /// <summary>
        /// A named Project as Empower spells it, so that the injection identifier and the folder don't depend on the
        /// case it was typed in.
        /// </summary>
        private static string AsEmpowerSpellsIt(string project, IReadOnlyList<string> visible) =>
            visible.FirstOrDefault(p => string.Equals(p, project, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Empower has no such Project, or this user can't see it.");

        /// <summary>
        /// Why something failed, on one log line whatever the messages hold: the message, and the inner exception's type
        /// and message, which often hold the cause (a file another process uses, for one).
        /// </summary>
        public static string Describe(Exception e) =>
            OneLine(e.InnerException == null ? e.Message : $"{e.Message} ({e.InnerException.GetType().Name}: {e.InnerException.Message})");

        /// <summary>The text on one log line: every line break and the blanks around it become one space.</summary>
        public static string OneLine(string text) =>
            string.Join(" ", text.Split('\r', '\n')
                .Select(part => part.Trim())
                .Where(part => part.Length > 0));

        private static string Seconds(Stopwatch watch) =>
            watch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";

        /// <summary>What the run has done so far; changed under the exporter's lock once sessions work at once.</summary>
        private sealed class RunState
        {
            public int Converted { get; set; }

            public int Unchanged { get; set; }

            public List<InjectionKey> WithWarnings { get; } = new List<InjectionKey>();

            public List<InjectionKey> FailedInjections { get; } = new List<InjectionKey>();

            public List<string> FailedProjects { get; } = new List<string>();
        }

        /// <summary>
        /// What is left to do, handed out one step at a time: an Injection of the Project the session is in, else the
        /// next Project to select, else an Injection of the Project with the most left, so that a session changes Project,
        /// and logs in again, as seldom as it can. With one session, each Project is selected then exported in turn.
        /// </summary>
        private sealed class Schedule
        {
            private readonly Queue<string> _toSelect;
            private readonly Dictionary<string, Queue<InjectionKey>> _toExport = new Dictionary<string, Queue<InjectionKey>>(StringComparer.Ordinal);
            private readonly object _gate = new object();
            private int _selecting;
            private bool _stopped;

            public Schedule(IEnumerable<string> projects)
            {
                _toSelect = new Queue<string>(projects);
            }

            /// <summary>The next step: a Project to select, or an Injection to export; neither when the run is done.</summary>
            public (string? Project, InjectionKey? Key) Next(string? current)
            {
                lock (_gate)
                {
                    while (true)
                    {
                        if (_stopped)
                        {
                            return (null, null);
                        }

                        if (current != null && _toExport.TryGetValue(current, out var here) && here.Count > 0)
                        {
                            return (null, here.Dequeue());
                        }

                        if (_toSelect.Count > 0)
                        {
                            _selecting++;
                            return (_toSelect.Dequeue(), null);
                        }

                        var busiest = _toExport.Values.Where(q => q.Count > 0).OrderByDescending(q => q.Count).FirstOrDefault();
                        if (busiest != null)
                        {
                            return (null, busiest.Dequeue());
                        }

                        // A Project still being selected may yet bring Injections.
                        if (_selecting == 0)
                        {
                            return (null, null);
                        }

                        Monitor.Wait(_gate);
                    }
                }
            }

            /// <summary>Hands out nothing more: a session failed in a way that ends the run.</summary>
            public void Stop()
            {
                lock (_gate)
                {
                    _stopped = true;
                    Monitor.PulseAll(_gate);
                }
            }

            /// <summary>A Project's selection is done: its Injections are now to export.</summary>
            public void Selected(string project, IReadOnlyList<InjectionKey> keys)
            {
                lock (_gate)
                {
                    _selecting--;
                    if (keys.Count > 0)
                    {
                        _toExport[project] = new Queue<InjectionKey>(keys);
                    }

                    Monitor.PulseAll(_gate);
                }
            }
        }
    }
}
