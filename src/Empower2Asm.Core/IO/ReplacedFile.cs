using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;

namespace Empower2Asm.Core.IO
{
    /// <summary>Writes a file so that readers only ever see the previous content or the complete new one.</summary>
    internal static class ReplacedFile
    {
        // A downstream reader holds a document only while it reads it: waiting a few seconds in all lets it finish,
        // rather than fail the Injection.
        private static readonly TimeSpan[] DefaultRetryDelays =
        {
            TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(500),
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2),
        };

        // A temporary file this much older than a document just written belongs to no write still running: its process
        // ended before it could remove it.
        internal static readonly TimeSpan Abandoned = TimeSpan.FromHours(1);

        // The folders whose abandoned temporary files this process has removed: once per folder is enough, since what
        // this process abandons it removes itself.
        private static readonly ConcurrentDictionary<string, bool> Cleaned =
            new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Writes to a temporary file next to <paramref name="path"/>, then moves it into place. A failed write never
        /// leaves a truncated file, nor a temporary one. Each write has its own temporary file, so two writers of one
        /// path (overlapping runs) never touch each other's: the last to move its file into place wins. While a reader
        /// or another writer holds <paramref name="path"/>, the move is retried for a few seconds before failing.
        /// A process killed while writing leaves its temporary file: the first write into that folder by a later
        /// process removes it once it is an hour old.
        /// </summary>
        public static void Write(string path, Action<Stream> write) => Write(path, write, DefaultRetryDelays);

        internal static void Write(string path, Action<Stream> write, TimeSpan[] retryDelays)
        {
            // Next to the target, so that the move stays on one volume and is a rename. Short, as paths are limited to
            // 260 characters: four hex digits tell overlapping writers apart, and should two draw the same name, the
            // second fails to create it rather than touch the first's.
            string temporary;
            do
            {
                temporary = $"{path}.{Guid.NewGuid().ToString("N").Substring(0, 4)}.tmp";
            }
            while (File.Exists(temporary));

            var created = false;
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    write(stream);
                }

                MoveIntoPlace(temporary, path, retryDelays);
                // Moved into place, its name is free for another writer to draw: deleting it now could remove theirs.
                created = false;
            }
            finally
            {
                // Only a file this write created and still holds: a name drawn twice belongs to the other writer.
                if (created)
                {
                    TryDelete(temporary);
                }
            }

            RemoveAbandoned(path);
        }

        private static void MoveIntoPlace(string temporary, string path, TimeSpan[] retryDelays)
        {
            for (var attempt = 0; ; attempt++)
            {
                // Checked on every attempt: another writer may have created the file, or removed it.
                var replacing = File.Exists(path);
                try
                {
                    if (replacing)
                    {
                        File.Replace(temporary, path, null);
                    }
                    else
                    {
                        File.Move(temporary, path);
                    }

                    return;
                }
                catch (Exception e) when (IsTransient(e, temporary) && attempt < retryDelays.Length)
                {
                    // A replace that failed may have removed the target: then the new file is moved into place at once,
                    // so that readers are left without a document for as short a time as possible.
                    if (!(replacing && !File.Exists(path)))
                    {
                        Thread.Sleep(retryDelays[attempt]);
                    }
                }
                catch (Exception e) when (IsTransient(e, temporary))
                {
                    // The last replace may have removed the target too: the new content then takes its place rather than
                    // be deleted with the temporary file, which would leave no document at all.
                    if (replacing && !File.Exists(path) && TryMove(temporary, path))
                    {
                        return;
                    }

                    // The cause (usually another process using the file) is the inner exception, which the run log shows.
                    throw new IOException(
                        $"'{path}' could not be moved into place after {retryDelays.Length + 1} attempts.", e);
                }
            }
        }

        private static bool TryMove(string temporary, string path)
        {
            try
            {
                File.Move(temporary, path);
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return false;
            }
        }

        // A reader or another writer holding the target (a sharing violation, or access denied while it is being
        // replaced), another writer creating it between the check and the move, or the target removed between the
        // check and the replace. A missing temporary file or folder is not transient.
        private static bool IsTransient(Exception e, string temporary) =>
            e is UnauthorizedAccessException ||
            (e is FileNotFoundException && File.Exists(temporary)) ||
            (e is IOException && !(e is FileNotFoundException) && !(e is DirectoryNotFoundException) &&
             !(e is PathTooLongException));

        // The temporary files of killed writes in the folder of a document just written, including those named
        // "<path>.tmp" by earlier versions. Their age is measured against that document's time, not this machine's
        // clock, so that a file share whose clock differs never makes a running write's file look abandoned. Best
        // effort: a folder that can't be listed keeps its files, and the write has succeeded anyway.
        private static void RemoveAbandoned(string path)
        {
            try
            {
                var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
                if (Cleaned.ContainsKey(folder))
                {
                    return;
                }

                var now = File.GetLastWriteTimeUtc(path);
                foreach (var file in Directory.EnumerateFiles(folder, "*.tmp"))
                {
                    if (IsTemporary(file) && now - File.GetLastWriteTimeUtc(file) > Abandoned)
                    {
                        TryDelete(file);
                    }
                }

                // Only once the folder could be listed: after a failure, the next write into it tries again.
                Cleaned.TryAdd(folder, true);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
        }

        // "<document>.json.<4 hex digits>.tmp", the only documents written being JSON, or "<path>.tmp" where <path> is in
        // the folder (written by earlier versions). The regular expression also rules out the longer extensions a Windows
        // wildcard such as "*.tmp" matches.
        private static bool IsTemporary(string file) =>
            TemporaryName.IsMatch(Path.GetFileName(file)) ||
            (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) && File.Exists(file.Substring(0, file.Length - 4)));

        private static readonly Regex TemporaryName =
            new Regex(@"^.+\.json\.[0-9a-f]{4}\.tmp$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Never hides the failure being reported, nor fails a write that succeeded: a file left behind is removed by a
        // later process.
        private static void TryDelete(string file)
        {
            try
            {
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
        }
    }
}
