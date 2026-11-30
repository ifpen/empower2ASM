using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Empower2Asm.Core.IO;
using Xunit;

namespace Empower2Asm.Core.Tests.IO
{
    public sealed class ReplacedFileTests : IDisposable
    {
        private readonly string _folder =
            Path.Combine(Path.GetTempPath(), "empower2asm-tests", Guid.NewGuid().ToString("N"));

        private readonly string _path;

        public ReplacedFileTests()
        {
            Directory.CreateDirectory(_folder);
            _path = Path.Combine(_folder, "1001.json");
        }

        public void Dispose()
        {
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, recursive: true);
            }
        }

        [Fact]
        public void A_second_writer_of_the_same_file_during_a_write_does_not_disturb_it()
        {
            ReplacedFile.Write(_path, outer =>
            {
                Write(outer, "first run, half");
                // An overlapping run writes the same document while this one is still writing it.
                ReplacedFile.Write(_path, inner => Write(inner, "second run"));
                Assert.Equal("second run", File.ReadAllText(_path));
                Write(outer, ", then whole");
            });

            Assert.Equal("first run, half, then whole", File.ReadAllText(_path));
            Assert.Equal(new[] { _path }, Directory.GetFiles(_folder));
        }

        [Fact]
        public void A_reader_holding_the_file_is_waited_for()
        {
            File.WriteAllText(_path, "previous");
            Exception? failure = null;
            // A thread of its own, and no await: with tests running in parallel, the thread pool can be slow enough to
            // start a task or resume an await that the write's retries would all be spent in the meantime.
            var writer = new Thread(() =>
            {
                try
                {
                    ReplacedFile.Write(_path, stream => Write(stream, "new"),
                        Enumerable.Repeat(TimeSpan.FromMilliseconds(50), 400).ToArray());
                }
                catch (Exception e)
                {
                    failure = e;
                }
            });
            using (File.OpenRead(_path))
            {
                writer.Start();
                Thread.Sleep(TimeSpan.FromMilliseconds(300));
                Assert.True(writer.IsAlive, $"The write did not wait for the reader: {failure?.ToString() ?? "it succeeded"}.");
            }

            Assert.True(writer.Join(TimeSpan.FromSeconds(20)), "The write did not finish once the reader was done.");
            Assert.Null(failure);
            Assert.Equal("new", File.ReadAllText(_path));
            Assert.Equal(new[] { _path }, Directory.GetFiles(_folder));
        }

        [Fact]
        public void A_reader_holding_the_file_too_long_fails_the_write_and_keeps_the_previous_content()
        {
            File.WriteAllText(_path, "previous");
            IOException error;
            using (File.OpenRead(_path))
            {
                error = Assert.Throws<IOException>(() => ReplacedFile.Write(_path, stream => Write(stream, "new"),
                    new[] { TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10) }));
            }

            Assert.Contains(_path, error.Message);
            Assert.Contains("3 attempts", error.Message);
            Assert.NotNull(error.InnerException);
            Assert.Equal("previous", File.ReadAllText(_path));
            Assert.Equal(new[] { _path }, Directory.GetFiles(_folder));
        }

        [Fact]
        public void A_failed_write_leaves_the_previous_content_and_no_temporary_file()
        {
            File.WriteAllText(_path, "previous");

            Assert.Throws<InvalidOperationException>(() => ReplacedFile.Write(_path, stream =>
            {
                Write(stream, "half");
                throw new InvalidOperationException("The mapping failed.");
            }));

            Assert.Equal("previous", File.ReadAllText(_path));
            Assert.Equal(new[] { _path }, Directory.GetFiles(_folder));
        }

        [Fact]
        public void The_first_write_into_a_folder_removes_its_abandoned_temporary_files_only()
        {
            var other = Path.Combine(_folder, "1002.json");
            File.WriteAllText(other, "written");
            var abandoned = _path + ".f00d.tmp";
            var otherAbandoned = other + ".f00d.tmp";
            var legacy = other + ".tmp";
            var recent = _path + ".12ab.tmp";
            var notOurs = Path.Combine(_folder, "notes.tmp");
            var dated = Path.Combine(_folder, "export.20261130.tmp");
            var longerExtension = Path.Combine(_folder, "1003.json.f00d.tmpx");
            foreach (var file in new[] { abandoned, otherAbandoned, legacy, recent, notOurs, dated, longerExtension })
            {
                File.WriteAllText(file, "half");
            }

            var old = DateTime.UtcNow - ReplacedFile.Abandoned - TimeSpan.FromMinutes(1);
            foreach (var file in new[] { abandoned, otherAbandoned, legacy, notOurs, dated, longerExtension })
            {
                File.SetLastWriteTimeUtc(file, old);
            }

            ReplacedFile.Write(_path, stream => Write(stream, "new"));

            Assert.Equal(new[] { _path, other, recent, notOurs, dated, longerExtension }.OrderBy(f => f),
                Directory.GetFiles(_folder).OrderBy(f => f));
        }

        [Fact]
        public void A_read_only_target_is_retried_then_fails_the_write()
        {
            File.WriteAllText(_path, "previous");
            File.SetAttributes(_path, FileAttributes.ReadOnly);
            try
            {
                var error = Assert.Throws<IOException>(() => ReplacedFile.Write(_path, stream => Write(stream, "new"),
                    new[] { TimeSpan.FromMilliseconds(10) }));

                Assert.IsType<UnauthorizedAccessException>(error.InnerException);
                Assert.Equal("previous", File.ReadAllText(_path));
                Assert.Equal(new[] { _path }, Directory.GetFiles(_folder));
            }
            finally
            {
                File.SetAttributes(_path, FileAttributes.Normal);
            }
        }

        private static void Write(Stream stream, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            stream.Write(bytes, 0, bytes.Length);
        }
    }
}
