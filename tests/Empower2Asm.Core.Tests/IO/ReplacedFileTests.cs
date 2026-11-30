using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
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
        public async Task A_reader_holding_the_file_is_waited_for()
        {
            File.WriteAllText(_path, "previous");
            Task writing;
            using (File.OpenRead(_path))
            {
                writing = Task.Run(() => ReplacedFile.Write(_path, stream => Write(stream, "new"),
                    Enumerable.Repeat(TimeSpan.FromMilliseconds(50), 100).ToArray()));

                await Task.Delay(TimeSpan.FromMilliseconds(300));
                Assert.False(writing.IsCompleted, "The write did not wait for the reader.");
            }

            var finished = await Task.WhenAny(writing, Task.Delay(TimeSpan.FromSeconds(10)));
            Assert.True(finished == writing, "The write did not finish once the reader was done.");
            await writing;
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

        private static void Write(Stream stream, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            stream.Write(bytes, 0, bytes.Length);
        }
    }
}
