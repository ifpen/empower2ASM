using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Empower2Asm.Core.Exporting;

namespace Empower2Asm.Cli
{
    /// <summary>
    /// Starts this program's <c>session</c> command as a worker: one process per Toolkit session, since the Toolkit
    /// allows one session per process (ADR 0012). Its error output is echoed to this one's, and its last line says why
    /// a worker that died ended, in the run log.
    /// </summary>
    internal static class WorkerProcess
    {
        // A worker ends once it has logged off: a Logoff takes about a second.
        private static readonly TimeSpan StopTimeout = TimeSpan.FromMinutes(1);

        public static WorkerSession.Worker Start(IReadOnlyList<string> arguments)
        {
            var process = Process.Start(new ProcessStartInfo
            {
                FileName = Process.GetCurrentProcess().MainModule!.FileName,
                Arguments = string.Join(" ", new[] { "session" }.Concat(arguments).Select(Quote)),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                RedirectStandardError = true,
                StandardErrorEncoding = new UTF8Encoding(false),
            })!;
            string? lastError = null;
            process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    lastError = e.Data.Trim();
                    Console.Error.WriteLine(e.Data);
                }
            };
            process.BeginErrorReadLine();
            int? exitCode = null;
            var requests = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false));
            return new WorkerSession.Worker(
                requests,
                process.StandardOutput,
                () =>
                {
                    if (process.WaitForExit((int)StopTimeout.TotalMilliseconds))
                    {
                        // Once more without a timeout, so that its last error line has been read.
                        process.WaitForExit();
                        exitCode = process.ExitCode;
                    }
                    else
                    {
                        process.Kill();
                    }

                    process.Dispose();
                },
                () => string.Join(", ", new[]
                {
                    exitCode is int code ? $"exit code {code}" : null,
                    lastError,
                }.Where(part => part != null)));
        }

        /// <summary>One argument as the C runtime splits a command line: quoted, with its quotes and the backslashes before them escaped.</summary>
        private static string Quote(string argument)
        {
            var quoted = new StringBuilder("\"");
            var backslashes = 0;
            foreach (var c in argument)
            {
                if (c == '\\')
                {
                    backslashes++;
                    continue;
                }

                quoted.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes).Append(c);
                backslashes = 0;
            }

            return quoted.Append('\\', backslashes * 2).Append('"').ToString();
        }
    }
}
