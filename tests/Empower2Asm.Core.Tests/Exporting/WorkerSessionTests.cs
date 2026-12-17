using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading.Tasks;
using Empower2Asm.Core.Exporting;
using Empower2Asm.Core.Source;
using Empower2Asm.Core.Validation;
using Xunit;

namespace Empower2Asm.Core.Tests.Exporting
{
    public sealed class WorkerSessionTests
    {
        private static readonly InjectionKey Key = new InjectionKey("DB", @"Thèse\Été", 7);

        [Fact]
        public void Lists_the_Projects_the_worker_s_session_lists()
        {
            var inner = new FakeSession { Projects = new[] { "Alpha", @"Thèse\Été" } };
            using var session = Serving(inner);

            Assert.Equal(new[] { "Alpha", @"Thèse\Été" }, session.ListProjects());
        }

        public static IEnumerable<object[]> Queries() => new[]
        {
            new object[] { new InjectionQuery.AcquisitionWindow(new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.FromHours(1)), new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.FromHours(1))) },
            new object[] { new InjectionQuery.SampleSet(12) },
            new object[] { new InjectionQuery.ResultSet(34) },
        };

        [Theory]
        [MemberData(nameof(Queries))]
        public void Finds_Injections_with_the_query_it_is_given(InjectionQuery query)
        {
            var inner = new FakeSession { Found = new[] { Key, Key with { InjectionId = 9 } } };
            using var session = Serving(inner);

            var keys = session.FindInjections(@"Thèse\Été", query);

            Assert.Equal(new[] { Key, Key with { InjectionId = 9 } }, keys);
            Assert.Equal((@"Thèse\Été", query), inner.Searched);
        }

        [Fact]
        public void Finds_Injections_by_their_IDs()
        {
            var inner = new FakeSession { Found = new[] { Key } };
            using var session = Serving(inner);

            session.FindInjections("Alpha", new InjectionQuery.Injections(new[] { 7, 9 }));

            Assert.Equal(new[] { 7, 9 }, ((InjectionQuery.Injections)inner.Searched.Query!).InjectionIds);
        }

        [Fact]
        public void Exports_reporting_each_warning_as_it_comes_then_the_document()
        {
            var inner = new FakeSession { Warnings = new[] { "first", "second" }, Document = new ExportedDocument(@"C:\out\Thèse\Été\7.json", Unchanged: true) };
            using var session = Serving(inner);
            var warnings = new List<string>();

            var document = session.Export(Key, warnings.Add);

            Assert.Equal(new[] { "first", "second" }, warnings);
            Assert.Equal(new ExportedDocument(@"C:\out\Thèse\Été\7.json", Unchanged: true), document);
            Assert.Equal(Key, inner.Exported);
        }

        [Fact]
        public void A_failure_in_the_worker_fails_the_call_with_the_message_the_log_gives_it()
        {
            var failure = new InvalidOperationException("Reading failed\non two lines.", new IOException("The file is in use."));
            var inner = new FakeSession { Failure = failure };
            using var session = Serving(inner);

            var e = Assert.Throws<WorkerFailureException>(() => session.Export(Key, _ => { }));

            Assert.Equal(Exporter.Describe(failure), Exporter.Describe(e));
        }

        [Fact]
        public void A_document_that_is_not_valid_fails_with_its_schema_errors()
        {
            var errors = new[]
            {
                new SchemaError("/a/0", "type", "Value is \"string\" but should be \"number\"", "#/properties/a", true),
                new SchemaError("/b", "required", "Required properties [\"c\"] are not present", "#/anyOf/1", false),
            };
            var inner = new FakeSession { Failure = new InvalidAsmDocumentException("REC/2026/09", errors) };
            using var session = Serving(inner);

            var e = Assert.Throws<InvalidAsmDocumentException>(() => session.Export(Key, _ => { }));

            Assert.Equal("REC/2026/09", e.Release);
            Assert.Equal(errors, e.Errors);
            Assert.Equal(inner.Failure.Message, e.Message);
        }

        [Fact]
        public void A_worker_that_stops_fails_the_call_and_the_next_call_starts_another()
        {
            var started = 0;
            using var session = new WorkerSession(() =>
            {
                started++;
                return started == 1
                    ? new WorkerSession.Worker(new StringWriter(), new StringReader(""), () => { })
                    : Host(new FakeSession { Projects = new[] { "Alpha" } });
            });

            Assert.Contains("stopped", Assert.Throws<WorkerFailureException>(() => session.ListProjects()).Message);
            Assert.Equal(new[] { "Alpha" }, session.ListProjects());
            Assert.Equal(2, started);
        }

        [Fact]
        public void A_stopped_worker_s_failure_says_how_it_ended()
        {
            using var session = new WorkerSession(() =>
                new WorkerSession.Worker(new StringWriter(), new StringReader(""), () => { }, () => "exit code 1, empower2asm: the schema is missing"));

            var e = Assert.Throws<WorkerFailureException>(() => session.ListProjects());

            Assert.Equal("The worker session stopped: it ended its output (exit code 1, empower2asm: the schema is missing).", e.Message);
        }

        [Fact]
        public void An_answer_that_can_t_be_read_stops_the_worker_so_that_the_next_call_reads_no_leftover()
        {
            var started = 0;
            using var session = new WorkerSession(() =>
            {
                started++;
                return started == 1
                    ? new WorkerSession.Worker(new StringWriter(), new StringReader("not JSON\n{\"projects\":[\"Leftover\"]}\n"), () => { })
                    : Host(new FakeSession { Projects = new[] { "Alpha" } });
            });

            Assert.ThrowsAny<System.Text.Json.JsonException>(() => session.ListProjects());
            Assert.Equal(new[] { "Alpha" }, session.ListProjects());
            Assert.Equal(2, started);
        }

        private static WorkerSession Serving(IExportSession inner) => new WorkerSession(() => Host(inner));

        // A worker in this process: the host serves on a task, over a pipe each way, as over a process's input and output.
        private static WorkerSession.Worker Host(IExportSession inner)
        {
            var requestsOut = new AnonymousPipeServerStream(PipeDirection.Out);
            var requestsIn = new AnonymousPipeClientStream(PipeDirection.In, requestsOut.ClientSafePipeHandle);
            var responsesOut = new AnonymousPipeServerStream(PipeDirection.Out);
            var responsesIn = new AnonymousPipeClientStream(PipeDirection.In, responsesOut.ClientSafePipeHandle);
            var served = Task.Run(() =>
            {
                using var reader = new StreamReader(requestsIn);
                using var writer = new StreamWriter(responsesOut);
                WorkerHost.Serve(inner, reader, writer);
            });
            return new WorkerSession.Worker(new StreamWriter(requestsOut), new StreamReader(responsesIn), () => served.Wait());
        }

        private sealed class FakeSession : IExportSession
        {
            public IReadOnlyList<string> Projects { get; set; } = Array.Empty<string>();

            public IReadOnlyList<InjectionKey> Found { get; set; } = Array.Empty<InjectionKey>();

            public IReadOnlyList<string> Warnings { get; set; } = Array.Empty<string>();

            public ExportedDocument Document { get; set; } = new ExportedDocument("", false);

            public Exception? Failure { get; set; }

            public (string? Project, InjectionQuery? Query) Searched { get; private set; }

            public InjectionKey? Exported { get; private set; }

            public IReadOnlyList<string> ListProjects() => Projects;

            public IReadOnlyList<InjectionKey> FindInjections(string project, InjectionQuery query)
            {
                Searched = (project, query);
                return Found;
            }

            public ExportedDocument Export(InjectionKey key, Action<string> warn)
            {
                Exported = key;
                foreach (var warning in Warnings)
                {
                    warn(warning);
                }

                return Failure == null ? Document : throw Failure;
            }

            public void Dispose()
            {
            }
        }
    }
}
