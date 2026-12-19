using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ZipStorerTest
{
    [TestClass]
    public class Zip64WindowsTests
    {
        private static readonly DateTime Date = new DateTime(2020, 1, 1);

        [TestMethod]
        [TestCategory("WindowsZip64")]
        public void WindowsTarExtractsEntryLargerThan4GiB()
        {
            RequireWindowsIntegration();
            string directory = Path.Combine(Path.GetTempPath(), "zipstorer-zip64-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                string archive = Path.Combine(directory, "large.zip");
                string output = Path.Combine(directory, "output");
                Directory.CreateDirectory(output);
                const long length = 0x100000000L;

                using (var zip = ZipStorer.Create(archive))
                {
                    using (var input = new ZeroStream(length))
                    {
                        var entry = zip.AddStream(ZipStorer.Compression.Deflate, "large.bin", input, Date);
                        Assert.AreEqual(length, entry.FileSize);
                        Assert.IsTrue(entry.CompressedSize < uint.MaxValue);
                    }
                    zip.ForceDeflating = true;
                    using (var input = new MemoryStream(new byte[] { 1, 2, 3 }))
                        zip.AddStream(ZipStorer.Compression.Store, "forced.bin", input, Date);
                    using (var input = new MemoryStream())
                        zip.AddStream(ZipStorer.Compression.Store, "empty.bin", input, Date);
                }

                ExtractWithWindowsTar(archive, output, "large.bin", "forced.bin", "empty.bin");
                string extracted = Path.Combine(output, "large.bin");
                Assert.AreEqual(length, new FileInfo(extracted).Length);
                using (var stream = File.OpenRead(extracted))
                {
                    var buffer = new byte[1024 * 1024];
                    int count;
                    while ((count = stream.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        for (int i = 0; i < count; i++)
                            if (buffer[i] != 0)
                                Assert.Fail("Extracted large entry contains nonzero data.");
                    }
                }
                CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(output, "forced.bin")));
                Assert.AreEqual(0L, new FileInfo(Path.Combine(output, "empty.bin")).Length);
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        [TestMethod]
        [TestCategory("WindowsZip64")]
        public void WindowsTarExtractsArchiveWithMoreThan65535Entries()
        {
            RequireWindowsIntegration();
            string directory = Path.Combine(Path.GetTempPath(), "zipstorer-zip64-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                string archive = Path.Combine(directory, "many.zip");
                string output = Path.Combine(directory, "output");
                Directory.CreateDirectory(output);
                using (var zip = ZipStorer.Create(archive))
                {
                    for (int i = 0; i < 65536; i++)
                    {
                        using (var input = new MemoryStream(new byte[] { 42 }))
                            zip.AddStream(ZipStorer.Compression.Store, $"{i:D5}.bin", input, Date);
                    }
                }

                using (var zip = ZipFile.OpenRead(archive))
                    Assert.AreEqual(65536, zip.Entries.Count);
                ExtractWithWindowsTar(archive, output, "65535.bin");
                CollectionAssert.AreEqual(new byte[] { 42 }, File.ReadAllBytes(Path.Combine(output, "65535.bin")));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        private static void RequireWindowsIntegration()
        {
            if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("ZIPSTORER_NATIVE_ZIP64_TEST") != "1")
                Assert.Inconclusive("Set ZIPSTORER_NATIVE_ZIP64_TEST=1 on Windows to run the large native extractor tests.");
        }

        private static void ExtractWithWindowsTar(string archive, string output, params string[] entries)
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe"))
            {
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            start.ArgumentList.Add("-xf");
            start.ArgumentList.Add(archive);
            start.ArgumentList.Add("-C");
            start.ArgumentList.Add(output);
            foreach (string entry in entries)
                start.ArgumentList.Add(entry);

            using (var process = Process.Start(start))
            {
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(15 * 60 * 1000))
                {
                    process.Kill(true);
                    process.WaitForExit();
                    Assert.Fail("Windows tar.exe timed out extracting the archive.");
                }
                Assert.AreEqual(0, process.ExitCode, $"tar.exe failed: {stderr.Result}\n{stdout.Result}");
            }
        }

        private sealed class ZeroStream : Stream
        {
            private readonly long length;
            private long position;

            public ZeroStream(long length) { this.length = length; }
            public override bool CanRead => true;
            public override bool CanSeek => true;
            public override bool CanWrite => false;
            public override long Length => length;
            public override long Position { get => position; set => position = value; }
            public override int Read(byte[] buffer, int offset, int count)
            {
                int available = (int)Math.Min(count, length - position);
                Array.Clear(buffer, offset, available);
                position += available;
                return available;
            }
            public override long Seek(long offset, SeekOrigin origin)
            {
                position = (origin == SeekOrigin.Begin ? 0 : origin == SeekOrigin.Current ? position : length) + offset;
                return position;
            }
            public override void Flush() { }
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
