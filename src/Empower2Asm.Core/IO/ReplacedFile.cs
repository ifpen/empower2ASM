using System;
using System.IO;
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

        // A temporary file this old belongs to no write still running: its process ended before it could remove it.
        internal static readonly TimeSpan Abandoned = TimeSpan.FromHours(1);

        /// <summary>
        /// Writes to a temporary file next to <paramref name="path"/>, then moves it into place. A failed write never
        /// leaves a truncated file, nor a temporary one; a write whose process is killed leaves its temporary file,
        /// which the next write of the same path removes. Each write has its own temporary file, so two writers of one
        /// path (overlapping runs) never touch each other's: the last to move its file into place wins. While a reader
        /// or another writer holds <paramref name="path"/>, the move is retried for a few seconds before failing.
        /// </summary>
        public static void Write(string path, Action<Stream> write) => Write(path, write, DefaultRetryDelays);

        internal static void Write(string path, Action<Stream> write, TimeSpan[] retryDelays)
        {
            RemoveAbandoned(path);
            // Next to the target, so that the move stays on one volume and is a rename. Short, so that a path that fits
            // in MAX_PATH still does with the suffix; eight hex digits are enough to tell overlapping writers apart.
            var temporary = $"{path}.{Guid.NewGuid().ToString("N").Substring(0, 8)}.tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    write(stream);
                }

                MoveIntoPlace(temporary, path, retryDelays);
            }
            finally
            {
                TryDelete(temporary);
            }
        }

        private static void MoveIntoPlace(string temporary, string path, TimeSpan[] retryDelays)
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    // Checked on every attempt: another writer may have created the file, or removed it.
                    if (File.Exists(path))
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
                    // A replace that failed may already have removed the target: then the new file is moved into place
                    // at once, so that readers are left without a document for as short a time as possible.
                    if (File.Exists(path))
                    {
                        Thread.Sleep(retryDelays[attempt]);
                    }
                }
                catch (Exception e) when (IsTransient(e, temporary))
                {
                    // The cause (usually another process using the file) is the inner exception, which the run log shows.
                    throw new IOException($"'{path}' could not be replaced after {retryDelays.Length + 1} attempts.", e);
                }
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

        // The temporary files of earlier writes of this path whose process was killed, including those named
        // "<path>.tmp" by earlier versions.
        private static void RemoveAbandoned(string path)
        {
            var folder = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(folder, Path.GetFileName(path) + ".*"))
            {
                // Filtered here too: a Windows wildcard ending in a three-letter extension also matches longer ones.
                if (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) &&
                    DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > Abandoned)
                {
                    TryDelete(file);
                }
            }
        }

        // Never hides the failure being reported, nor fails a write that succeeded: a file left behind is removed by a
        // later write of the same path.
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
