using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Empower2Asm.Core.Source;

namespace Empower2Asm.Core.Exporting
{
    /// <summary>
    /// An Export Run's session in a worker, another process serving a session with <see cref="WorkerHost"/>. The worker
    /// is started on the first call, and again on the call after it stopped.
    /// </summary>
    public sealed class WorkerSession : IExportSession
    {
        private readonly Func<Worker> _start;
        private Worker? _worker;

        /// <summary>A session in the workers <paramref name="start"/> starts.</summary>
        public WorkerSession(Func<Worker> start)
        {
            _start = start;
        }

        /// <inheritdoc />
        public IReadOnlyList<string> ListProjects() =>
            Call(WorkerProtocol.List(), null).GetProperty("projects").EnumerateArray().Select(p => p.GetString()!).ToList();

        /// <inheritdoc />
        public IReadOnlyList<InjectionKey> FindInjections(string project, InjectionQuery query) =>
            Call(WorkerProtocol.Find(project, query), null).GetProperty("keys").EnumerateArray().Select(WorkerProtocol.ReadKey).ToList();

        /// <inheritdoc />
        public ExportedDocument Export(InjectionKey key, Action<string> warn) =>
            WorkerProtocol.ReadDocument(Call(WorkerProtocol.Export(key), warn));

        /// <summary>Stops the worker, once it has ended what it was doing.</summary>
        public void Dispose() => Stop();

        private JsonElement Call(string request, Action<string>? warn)
        {
            var worker = _worker ??= _start();
            JsonElement answer;
            try
            {
                worker.Requests.WriteLine(request);
                worker.Requests.Flush();
                while (true)
                {
                    var line = worker.Responses.ReadLine() ?? throw new IOException("it ended its output");
                    using var response = JsonDocument.Parse(line);
                    if (response.RootElement.TryGetProperty("warning", out var warning))
                    {
                        warn?.Invoke(warning.GetString()!);
                        continue;
                    }

                    answer = response.RootElement.Clone();
                    break;
                }
            }
            catch (IOException e)
            {
                // The worker died, e.g. inside the Toolkit: the next call starts another.
                Stop();
                throw new WorkerFailureException($"The worker session stopped: {e.Message}{worker.Ended()}.");
            }
            catch (Exception)
            {
                // The rest of the answer may still be unread: the next call starts another worker rather than read it.
                Stop();
                throw;
            }

            return WorkerProtocol.FailureOf(answer) is Exception failure ? throw failure : answer;
        }

        private void Stop()
        {
            var worker = _worker;
            _worker = null;
            worker?.Dispose();
        }

        /// <summary>A running worker: where its requests go, where its responses come from.</summary>
        public sealed class Worker : IDisposable
        {
            private readonly Action _stop;
            private readonly Func<string> _ended;

            /// <param name="requests">The worker's input.</param>
            /// <param name="responses">The worker's output.</param>
            /// <param name="stop">Waits for the worker to end, once its input is closed.</param>
            /// <param name="ended">Once it is stopped, how the worker ended, such as its exit code and last error.</param>
            public Worker(TextWriter requests, TextReader responses, Action stop, Func<string>? ended = null)
            {
                Requests = requests;
                Responses = responses;
                _stop = stop;
                _ended = ended ?? (() => "");
            }

            /// <summary>How the stopped worker ended, as text to append to a sentence; empty when nothing is known.</summary>
            public string Ended()
            {
                var ended = _ended();
                return ended.Length == 0 ? "" : $" ({ended})";
            }

            public TextWriter Requests { get; }

            public TextReader Responses { get; }

            /// <summary>Closes the worker's input, which ends it, and waits for it.</summary>
            public void Dispose()
            {
                try
                {
                    Requests.Dispose();
                }
                catch (IOException)
                {
                    // A worker that died has closed its end already.
                }

                _stop();
            }
        }
    }
}
