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

        /// <summary>
        /// Writes to a temporary file next to <paramref name="path"/>, then moves it into place. A failed or interrupted
        /// write never leaves a truncated file, nor a temporary one. Each write has its own temporary file, so two
        /// writers of one path (overlapping runs) never touch each other's: the last to move its file into place wins.
        /// While a reader holds <paramref name="path"/> open, the move is retried for a few seconds before failing.
        /// </summary>
        public static void Write(string path, Action<Stream> write) => Write(path, write, DefaultRetryDelays);

        internal static void Write(string path, Action<Stream> write, TimeSpan[] retryDelays)
        {
            // Next to the target, so that the move stays on one volume and is a rename.
            var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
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
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        }

        private static void MoveIntoPlace(string temporary, string path, TimeSpan[] retryDelays)
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    // Checked on every attempt: another writer may have created the file, or a failed replace removed it.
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
                catch (Exception e) when (IsTransient(e) && attempt < retryDelays.Length)
                {
                    Thread.Sleep(retryDelays[attempt]);
                }
                catch (Exception e) when (IsTransient(e))
                {
                    // The cause (usually another process using the file) is the inner exception, which the run log shows.
                    throw new IOException($"'{path}' could not be replaced after {retryDelays.Length + 1} attempts.", e);
                }
            }
        }

        // A reader or another writer holding the target (a sharing violation), or another writer creating it between the
        // check and the move. A missing temporary file or folder is not transient.
        private static bool IsTransient(Exception e) =>
            e is IOException && !(e is FileNotFoundException) && !(e is DirectoryNotFoundException) &&
            !(e is PathTooLongException);
    }
}
