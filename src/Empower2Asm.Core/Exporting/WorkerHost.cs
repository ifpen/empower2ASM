using System;
using System.IO;
using System.Text.Json;

namespace Empower2Asm.Core.Exporting
{
    /// <summary>
    /// The worker end of a <see cref="WorkerSession"/>: serves one session, one request per line, until the requests
    /// end.
    /// </summary>
    public static class WorkerHost
    {
        /// <summary>Answers each request read from <paramref name="requests"/> on <paramref name="responses"/>.</summary>
        public static void Serve(IExportSession session, TextReader requests, TextWriter responses)
        {
            void Send(string line)
            {
                responses.WriteLine(line);
                responses.Flush();
            }

            string? line;
            while ((line = requests.ReadLine()) != null)
            {
                using var request = JsonDocument.Parse(line);
                var root = request.RootElement;
                string answer;
                try
                {
                    switch (root.GetProperty("op").GetString())
                    {
                        case "list":
                            answer = WorkerProtocol.Projects(session.ListProjects());
                            break;
                        case "find":
                            answer = WorkerProtocol.Keys(session.FindInjections(
                                root.GetProperty("project").GetString()!, WorkerProtocol.ReadQuery(root.GetProperty("query"))));
                            break;
                        case "export":
                            answer = WorkerProtocol.Document(session.Export(
                                WorkerProtocol.ReadKey(root.GetProperty("key")), warning => Send(WorkerProtocol.Warning(warning))));
                            break;
                        default:
                            throw new NotSupportedException($"Unknown request {line}.");
                    }
                }
                catch (Exception e)
                {
                    answer = WorkerProtocol.Failure(e);
                }

                Send(answer);
            }
        }
    }
}
