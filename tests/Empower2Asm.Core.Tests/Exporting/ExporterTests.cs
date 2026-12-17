using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Empower2Asm.Core.Exporting;
using Empower2Asm.Core.Snapshots;
using Empower2Asm.Core.Source;
using Empower2Asm.Core.Tests.Validation;
using Xunit;

namespace Empower2Asm.Core.Tests.Exporting
{
    public sealed class ExporterTests : IDisposable
    {
        private static readonly Injection Demo = Snapshot.Load(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "snapshots", "Demo", "1001.json"));

        private static readonly InjectionQuery Day = new InjectionQuery.AcquisitionWindow(At(0), At(24));

        private readonly string _output = Path.Combine(Path.GetTempPath(), "empower2asm-tests", Guid.NewGuid().ToString("N"));
        private readonly FakeSource _source = new FakeSource();
        private readonly List<string> _log = new List<string>();

        public void Dispose()
        {
            if (Directory.Exists(_output))
            {
                Directory.Delete(_output, recursive: true);
            }
        }

        [Fact]
        public void Writes_one_ASM_Document_per_Injection_under_its_Project()
        {
            _source.Add("Alpha", 7, At(9));

            var summary = Export(new[] { "Alpha" }, Day);

            var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(_output, "Alpha", "7.json")));
            Assert.Equal("DB/Alpha/7", InjectionIdentifier(document));
            Assert.Equal(1, summary.Converted);
            Assert.Equal(0, summary.ExitCode);
        }

        [Fact]
        public void A_named_Project_is_exported_as_Empower_spells_it_whatever_its_case()
        {
            _source.Add(@"Parent\Alpha", 7, At(9));

            var summary = Export(new[] { @"PARENT\alpha" }, Day);

            var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(_output, "Parent", "Alpha", "7.json")));
            Assert.Equal(@"DB/Parent\Alpha/7", InjectionIdentifier(document));
            Assert.Equal(new[] { @"Parent\Alpha\7.json" }, WrittenFiles());
            Assert.Contains(_log, line => line.StartsWith(@"Project 'Parent\Alpha': 1 Injection(s) selected."));
            Assert.Equal(1, summary.Converted);
        }

        [Fact]
        public void A_named_Project_that_Empower_does_not_have_fails_and_the_others_are_exported()
        {
            _source.Add("Alpha", 1, At(1));

            var summary = Export(new[] { "Missing", "Alpha" }, Day);

            Assert.Equal(new[] { @"Alpha\1.json" }, WrittenFiles());
            Assert.Equal(new[] { "Missing" }, summary.FailedProjects);
            Assert.Equal(1, summary.ExitCode);
            Assert.Contains(_log, line => line.Contains("Project 'Missing' FAILED") && line.Contains("no such Project"));
        }

        [Fact]
        public void A_Project_named_twice_in_different_cases_is_exported_once()
        {
            _source.Add("Alpha", 1, At(1));

            var summary = Export(new[] { "alpha", "ALPHA" }, Day);

            Assert.Equal(1, summary.Converted);
            Assert.Single(_log, line => line.StartsWith("Project 'Alpha': 1 Injection(s) selected."));
        }

        [Fact]
        public void When_the_Projects_cannot_be_listed_each_named_Project_fails_and_is_logged()
        {
            _source.Add("Alpha", 1, At(1));
            _source.ListingFails = true;

            var summary = Export(new[] { "Alpha", "Beta" }, Day);

            Assert.Equal(new[] { "Alpha", "Beta" }, summary.FailedProjects);
            Assert.Contains(_log, line => line.Contains("Project 'Beta' FAILED") && line.Contains("Listing the Projects failed."));
            Assert.Equal("0 converted (0 with warnings), 0 unchanged, 0 Injection(s) failed, 2 Project(s) failed.", _log[_log.Count - 1]);
        }

        [Fact]
        public void The_Empower_Database_is_named_by_its_service_name_in_upper_case()
        {
            _source.Database = "mydb.world";
            _source.Add("Alpha", 7, At(9));

            Export(new[] { "Alpha" }, Day);

            var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(_output, "Alpha", "7.json")));
            var data = document.RootElement.GetProperty("liquid chromatography aggregate document").GetProperty("data system document");
            Assert.Equal("MYDB.WORLD/Alpha/7", InjectionIdentifier(document));
            Assert.Equal("MYDB.WORLD/Alpha/7", data.GetProperty("ASM file identifier").GetString());
            Assert.Equal("MYDB.WORLD", data.GetProperty("data system instance identifier").GetString());
            Assert.Contains(_log, line => line.StartsWith($"MYDB.WORLD/Alpha/7 OK: {Path.Combine(_output, "Alpha", "7.json")} ("));
        }

        [Fact]
        public void Without_named_Projects_exports_every_visible_Project_within_the_window()
        {
            _source.Add("Alpha", 1, At(0));
            _source.Add("Alpha", 2, At(24));
            _source.Add("Beta", 1, At(23));
            _source.Add("Beta", 2, At(-1));

            var summary = Export(null, Day);

            Assert.Equal(new[] { @"Alpha\1.json", @"Beta\1.json" }, WrittenFiles());
            Assert.Equal(2, summary.Converted);
        }

        [Fact]
        public void A_failing_Injection_is_logged_and_skipped_and_the_run_fails()
        {
            _source.Add("Alpha", 1, At(1));
            _source.Add("Alpha", 2, At(2));
            _source.Add("Alpha", 3, At(3));
            _source.FailingInjections.Add(new InjectionKey("DB", "Alpha", 2));

            var summary = Export(new[] { "Alpha" }, Day);

            Assert.Equal(new[] { @"Alpha\1.json", @"Alpha\3.json" }, WrittenFiles());
            Assert.Equal(new[] { new InjectionKey("DB", "Alpha", 2) }, summary.FailedInjections);
            Assert.Equal(1, summary.ExitCode);
            Assert.Contains(_log, line => line.Contains("DB/Alpha/2 FAILED") && line.Contains("Reading DB/Alpha/2 failed."));
        }

        [Fact]
        public void One_line_joins_every_line_break_and_blank_line_with_a_single_space()
        {
            var text = "Error  " + Environment.NewLine + "   " + Environment.NewLine + " Detail\nEnd";

            Assert.Equal("Error Detail End", Exporter.OneLine(text));
        }

        [Fact]
        public void A_failure_message_on_several_lines_stays_on_the_Injection_s_FAILED_line()
        {
            _source.Add("Alpha", 2, At(2));
            _source.FailingInjections.Add(new InjectionKey("DB", "Alpha", 2));
            _source.FailureDetail = "\r\nToolkit error 0x80040203\nInvalid value";

            Export(new[] { "Alpha" }, Day);

            Assert.DoesNotContain(_log, line => line.Contains("\r") || line.Contains("\n"));
            Assert.Contains(_log, line => line.Contains("DB/Alpha/2 FAILED: ") && line.Contains("failed. Toolkit error 0x80040203 Invalid value ("));
        }

        [Fact]
        public void An_Injection_the_mapper_refuses_fails_without_writing_anything()
        {
            _source.Add("Alpha", 1, At(1), sampleName: " ");
            _source.Add("Alpha", 2, At(2));

            var summary = Export(new[] { "Alpha" }, Day);

            Assert.Equal(new[] { @"Alpha\2.json" }, WrittenFiles());
            Assert.Equal(new[] { new InjectionKey("DB", "Alpha", 1) }, summary.FailedInjections);
            Assert.Contains(_log, line => line.Contains("DB/Alpha/1 FAILED") && line.Contains("Sample Identifier"));
        }

        [Fact]
        public void An_Injection_written_with_warnings_is_logged_and_counted_and_the_run_succeeds()
        {
            _source.Add("Alpha", 1, At(1));
            _source.Add("Alpha", 2, At(2), change: WithoutAmount);

            var summary = Export(new[] { "Alpha" }, Day);

            Assert.Equal(new[] { @"Alpha\1.json", @"Alpha\2.json" }, WrittenFiles());
            Assert.Contains("DB/Alpha/2 warning: concentration-left-out result=3001 reason=no-amount peaks=\"1 Caffeine\"", _log);
            Assert.Equal(new[] { new InjectionKey("DB", "Alpha", 2) }, summary.InjectionsWithWarnings);
            Assert.Equal(0, summary.ExitCode);
            Assert.Equal("2 converted (1 with warnings), 0 unchanged, 0 Injection(s) failed, 0 Project(s) failed.", _log[_log.Count - 1]);
        }

        [Fact]
        public void A_failing_Project_is_logged_and_skipped_and_the_run_fails()
        {
            _source.Add("Alpha", 1, At(1));
            _source.Add("Gamma", 1, At(1));
            _source.FailingProjects.Add("Beta");

            var summary = Export(null, Day);

            Assert.Equal(new[] { @"Alpha\1.json", @"Gamma\1.json" }, WrittenFiles());
            Assert.Equal(new[] { "Beta" }, summary.FailedProjects);
            Assert.Equal(1, summary.ExitCode);
            Assert.Contains(_log, line => line.Contains("Project 'Beta' FAILED") && line.Contains("Login to Project 'Beta' failed."));
        }

        [Fact]
        public void A_sub_Project_is_written_in_a_folder_under_its_parent()
        {
            _source.Add(@"Parent\Child", 1, At(1));
            _source.Add(@"Parent\logs", 2, At(1));
            _source.Add("Parent", 3, At(1));

            var summary = Export(null, Day);

            Assert.Equal(new[] { @"Parent\3.json", @"Parent\Child\1.json", @"Parent\logs\2.json" }, WrittenFiles());
            Assert.True(summary.Succeeded);
        }

        [Fact]
        public void An_overlapping_run_overwrites_the_documents_it_writes_again()
        {
            _source.Add("Alpha", 1, At(1), sampleName: "First");
            Export(new[] { "Alpha" }, Day);
            var rerun = new FakeSource();
            rerun.Add("Alpha", 1, At(1), sampleName: "Second");

            var summary = new Exporter(rerun, _output, _log.Add).Run(new[] { "Alpha" }, Day);

            Assert.Equal(new[] { @"Alpha\1.json" }, WrittenFiles());
            Assert.Contains("\"Second\"", File.ReadAllText(Path.Combine(_output, "Alpha", "1.json")));
            Assert.Equal(1, summary.Converted);
        }

        [Fact]
        public void An_Injection_unchanged_since_its_document_was_written_is_neither_read_again_nor_written()
        {
            _source.Add("Alpha", 1, At(1));
            Export(new[] { "Alpha" }, Day);
            var document = Path.Combine(_output, "Alpha", "1.json");
            var written = File.GetLastWriteTimeUtc(document);
            _log.Clear();

            var summary = Export(new[] { "Alpha" }, Day);

            Assert.Equal(1, _source.DataReads);
            Assert.Equal(written, File.GetLastWriteTimeUtc(document));
            Assert.Equal((0, 1), (summary.Converted, summary.Unchanged));
            Assert.Contains(_log, line => line.StartsWith($"DB/Alpha/1 unchanged: {document} ("));
            Assert.Equal("0 converted (0 with warnings), 1 unchanged, 0 Injection(s) failed, 0 Project(s) failed.", _log[_log.Count - 1]);
            Assert.Equal(0, summary.ExitCode);
        }

        [Fact]
        public void An_unchanged_Injection_whose_document_is_gone_is_written_again()
        {
            _source.Add("Alpha", 1, At(1));
            Export(new[] { "Alpha" }, Day);
            File.Delete(Path.Combine(_output, "Alpha", "1.json"));

            var summary = Export(new[] { "Alpha" }, Day);

            Assert.Equal(new[] { @"Alpha\1.json" }, WrittenFiles());
            Assert.Equal((1, 0), (summary.Converted, summary.Unchanged));
        }

        [Fact]
        public void An_Injection_whose_Results_changed_is_read_and_written_again()
        {
            _source.Add("Alpha", 1, At(1));
            Export(new[] { "Alpha" }, Day);
            var reprocessed = new FakeSource();
            reprocessed.Add("Alpha", 1, At(1), change: injection => injection with
            {
                Results = injection.Results.Select(r => r with { ProcessedBy = "Someone else" }).ToList(),
            });

            var summary = new Exporter(reprocessed, _output, _log.Add).Run(new[] { "Alpha" }, Day);

            Assert.Equal(1, reprocessed.DataReads);
            Assert.Equal((1, 0), (summary.Converted, summary.Unchanged));
        }

        [Fact]
        public void A_document_another_run_replaced_is_written_again_though_its_Injection_is_unchanged()
        {
            _source.Add("Alpha", 1, At(1));
            Export(new[] { "Alpha" }, Day);
            var document = Path.Combine(_output, "Alpha", "1.json");
            File.WriteAllText(document, File.ReadAllText(document).Replace(Demo.SampleName, "Written by an overlapping run"));

            var summary = Export(new[] { "Alpha" }, Day);

            Assert.Equal((1, 0), (summary.Converted, summary.Unchanged));
            Assert.DoesNotContain("Written by an overlapping run", File.ReadAllText(document));
        }

        [Fact]
        public void With_several_sessions_a_log_that_fails_during_a_selection_ends_the_run_with_its_error()
        {
            var sessions = new[]
            {
                new RecordingSession(("Alpha", new[] { 1 }), ("Beta", new[] { 2 })),
                new RecordingSession(("Alpha", new[] { 1 }), ("Beta", new[] { 2 })),
            };
            var exporter = new Exporter(sessions, line =>
            {
                if (line.StartsWith("Project 'Alpha'"))
                {
                    throw new IOException("The disk is full.");
                }
            });

            var run = System.Threading.Tasks.Task.Run(() => exporter.Run(null, Day));

            Assert.True(((IAsyncResult)run).AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(30)), "the run hung");
            Assert.Equal("The disk is full.", Assert.IsType<IOException>(run.Exception!.InnerException).Message);
        }

        [Fact]
        public void With_several_sessions_each_selected_Injection_is_exported_once_after_its_Project_is_selected()
        {
            foreach (var project in new[] { "Alpha", "Beta", "Gamma", "Delta" })
            {
                for (var id = 1; id <= 5; id++)
                {
                    _source.Add(project, id, At(id));
                }
            }

            var sessions = Enumerable.Range(0, 3).Select(_ => (IExportSession)new SourceSession(_source, _output)).ToList();
            var summary = new Exporter(sessions, _log.Add).Run(null, Day);

            Assert.Equal(20, summary.Converted);
            Assert.Equal(20, WrittenFiles().Length);
            foreach (var project in new[] { "Alpha", "Beta", "Gamma", "Delta" })
            {
                var selected = _log.FindIndex(line => line.StartsWith($"Project '{project}': 5 Injection(s) selected."));
                for (var id = 1; id <= 5; id++)
                {
                    var exported = Assert.Single(_log.Select((line, at) => (line, at)), l => l.line.StartsWith($"DB/{project}/{id} OK: "));
                    Assert.True(exported.at > selected);
                }
            }
        }

        [Fact]
        public void One_session_selects_each_Project_then_exports_its_Injections_in_turn()
        {
            var session = new RecordingSession(("Alpha", new[] { 1, 2 }), ("Beta", new[] { 3 }));

            new Exporter(new[] { session }, _log.Add).Run(null, Day);

            Assert.Equal(new[] { "list", "find Alpha", "export Alpha/1", "export Alpha/2", "find Beta", "export Beta/3" }, session.Calls);
        }

        [Fact]
        public void A_session_stays_in_its_Project_while_it_has_Injections_to_export()
        {
            var first = new RecordingSession(("Alpha", new[] { 1, 2, 3, 4 }), ("Beta", new[] { 5, 6, 7, 8 }));
            var second = new RecordingSession(("Alpha", new[] { 1, 2, 3, 4 }), ("Beta", new[] { 5, 6, 7, 8 }));

            new Exporter(new[] { first, second }, _log.Add).Run(new[] { "Alpha", "Beta" }, Day);

            // Each session works in one Project, then may help with the other's: never back and forth.
            foreach (var calls in new[] { first.Calls, second.Calls })
            {
                var projects = calls.Where(c => c != "list").Select(c => c.Split(' ', '/')[1]).ToList();
                var switches = projects.Zip(projects.Skip(1), (a, b) => a != b).Count(changed => changed);
                Assert.True(switches <= 1, string.Join(", ", calls));
            }

            Assert.Equal(8, first.Calls.Concat(second.Calls).Count(c => c.StartsWith("export")));
        }

        [Fact]
        public void A_run_that_selects_nothing_succeeds_and_says_so()
        {
            _source.Add("Alpha", 1, At(-5));

            var summary = Export(new[] { "Alpha" }, Day);

            Assert.Equal(0, summary.Converted);
            Assert.Equal(0, summary.ExitCode);
            Assert.Equal("0 converted (0 with warnings), 0 unchanged, 0 Injection(s) failed, 0 Project(s) failed.", _log[_log.Count - 1]);
        }

        [Fact]
        public void An_Injection_whose_ASM_Document_is_not_valid_fails_and_the_others_are_written()
        {
            // Against the schema release before the converter's, the recorded 2443 (PDA spectra included) is valid but
            // 1783 and 2763 are not: each has a detector that release doesn't describe yet.
            var recorded = new SnapshotSource(Path.Combine(AppContext.BaseDirectory, "Fixtures", "snapshots"), "EMPOWER");
            var errorsFile = Path.Combine(_output, "logs", "run.schema-errors.txt");

            var summary = new Exporter(recorded, _output, _log.Add, null, errorsFile, AsmValidatorTests.Rec202607)
                .Run(new[] { "Fixtures" }, new InjectionQuery.Injections(new[] { 1783, 2443, 2763 }));

            Assert.Equal(new[] { @"Fixtures\2443.json" }, WrittenFiles());
            Assert.Equal(new[] { 1783, 2763 }, summary.FailedInjections.Select(k => k.InjectionId));
            Assert.Equal(1, summary.ExitCode);
            var failed = Assert.Single(_log, line => line.StartsWith("EMPOWER/Fixtures/1783 FAILED: "));
            Assert.Matches(
                @"FAILED: not valid against the liquid chromatography schema REC/2026/07 at …/measurement document/0/[^,]+(, [^,]+){0,2} " +
                @"\(\d+ errors, all in " + Regex.Escape(errorsFile) + @"\) \(\d+\.\d s\)$",
                failed);
            var listed = File.ReadAllLines(errorsFile);
            Assert.Contains(listed, line => line.EndsWith(" EMPOWER/Fixtures/1783: not valid against the liquid chromatography schema REC/2026/07"));
            Assert.Contains(listed, line => line.EndsWith(" EMPOWER/Fixtures/2763: not valid against the liquid chromatography schema REC/2026/07"));
            Assert.Contains(listed, line => line.StartsWith("  /liquid chromatography aggregate document/") && line.Contains(" [const] "));
        }

        [Fact]
        public void Without_a_file_for_them_the_schema_errors_are_only_counted()
        {
            var recorded = new SnapshotSource(Path.Combine(AppContext.BaseDirectory, "Fixtures", "snapshots"), "EMPOWER");

            new Exporter(recorded, _output, _log.Add, null, null, AsmValidatorTests.Rec202607)
                .Run(new[] { "Fixtures" }, new InjectionQuery.Injections(new[] { 1783 }));

            Assert.Matches(@"^EMPOWER/Fixtures/1783 FAILED: .* \(\d+ errors\) \(\d+\.\d s\)$", Assert.Single(_log, line => line.Contains("FAILED")));
        }

        private string[] WrittenFiles() =>
            Directory.EnumerateFiles(_output, "*.json", SearchOption.AllDirectories)
                .Select(f => f.Substring(_output.Length + 1))
                .OrderBy(f => f, StringComparer.Ordinal)
                .ToArray();

        private ExportSummary Export(IReadOnlyList<string>? projects, InjectionQuery query) =>
            new Exporter(_source, _output, _log.Add).Run(projects, query);

        private static string InjectionIdentifier(JsonDocument document) =>
            document.RootElement
                .GetProperty("liquid chromatography aggregate document")
                .GetProperty("liquid chromatography document")[0]
                .GetProperty("measurement aggregate document")
                .GetProperty("measurement document")[0]
                .GetProperty("injection document")
                .GetProperty("injection identifier")
                .GetString()!;

        // The Demo Injection's Peak with a Concentration but no Amount, which the mapper warns of.
        private static Injection WithoutAmount(Injection injection)
        {
            var result = injection.Results[0];
            var peak = result.Peaks[0] with { Amount = null, Concentration = new Quantity(1, "") };
            return injection with { Results = new[] { result with { Peaks = new[] { peak } } } };
        }

        private static DateTimeOffset At(int hour) =>
            new DateTimeOffset(2026, 11, 17, 0, 0, 0, TimeSpan.FromHours(1)).AddHours(hour);

        /// <summary>A session that records each call and writes nothing.</summary>
        private sealed class RecordingSession : IExportSession
        {
            private readonly (string Project, int[] Ids)[] _projects;

            public RecordingSession(params (string Project, int[] Ids)[] projects)
            {
                _projects = projects;
            }

            public List<string> Calls { get; } = new List<string>();

            public IReadOnlyList<string> ListProjects()
            {
                Calls.Add("list");
                return _projects.Select(p => p.Project).ToList();
            }

            public IReadOnlyList<InjectionKey> FindInjections(string project, InjectionQuery query)
            {
                Calls.Add($"find {project}");
                // Takes long enough for the other session to look for work meanwhile.
                System.Threading.Thread.Sleep(20);
                return _projects.Single(p => p.Project == project).Ids.Select(id => new InjectionKey("DB", project, id)).ToList();
            }

            public ExportedDocument Export(InjectionKey key, Action<string> warn)
            {
                Calls.Add($"export {key.Project}/{key.InjectionId}");
                System.Threading.Thread.Sleep(5);
                return new ExportedDocument($"{key.Project}/{key.InjectionId}.json", Unchanged: false);
            }

            public void Dispose()
            {
            }
        }

        /// <summary>An Empower database with a few copies of the Demo Injection, and failures on demand.</summary>
        private sealed class FakeSource : IEmpowerSource
        {
            private readonly List<Injection> _injections = new List<Injection>();

            public HashSet<InjectionKey> FailingInjections { get; } = new HashSet<InjectionKey>();

            public HashSet<string> FailingProjects { get; } = new HashSet<string>();

            /// <summary>Appended to the message a failing Injection throws.</summary>
            public string FailureDetail { get; set; } = "";

            public string Database { get; set; } = "DB";

            public void Add(string project, int id, DateTimeOffset acquired, string? sampleName = null, Func<Injection, Injection>? change = null) =>
                _injections.Add((change ?? (i => i))(Demo with
                {
                    Key = new InjectionKey(Database, project, id),
                    Acquired = acquired,
                    SampleName = sampleName ?? Demo.SampleName,
                }));

            public bool ListingFails { get; set; }

            public IReadOnlyList<string> ListProjects() =>
                ListingFails
                    ? throw new InvalidOperationException("Listing the Projects failed.")
                    : _injections.Select(i => i.Key.Project).Concat(FailingProjects).Distinct().OrderBy(p => p, StringComparer.Ordinal).ToList();

            public IReadOnlyList<InjectionKey> FindInjections(string project, InjectionQuery query)
            {
                if (FailingProjects.Contains(project))
                {
                    throw new InvalidOperationException($"Login to Project '{project}' failed.");
                }

                var window = (InjectionQuery.AcquisitionWindow)query;
                return _injections.Where(i => i.Key.Project == project && window.Contains(i.Acquired)).Select(i => i.Key).ToList();
            }

            public Injection LoadInjection(InjectionKey key, Func<Injection, bool> withData)
            {
                if (FailingInjections.Contains(key))
                {
                    throw new InvalidOperationException($"Reading {key} failed.{FailureDetail}");
                }

                var injection = _injections.Single(i => i.Key == key);
                if (!withData(EmpowerSources.WithoutData(injection)))
                {
                    return EmpowerSources.WithoutData(injection);
                }

                System.Threading.Interlocked.Increment(ref _dataReads);
                return injection;
            }

            private int _dataReads;

            /// <summary>How many times an Injection's acquired data was read.</summary>
            public int DataReads => _dataReads;
        }
    }
}
