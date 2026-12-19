using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ZipStorerTest
{
    [TestClass]
    public class SyncAndIntegrityTests
    {
        private static readonly DateTime Date = new DateTime(2020, 1, 1);

        [TestMethod]
        public void AddStreamDoesNotDeadlockUnderCustomSynchronizationContext()
        {
            byte[] data = { 1, 2, 3, 4, 5 };
            using (var archive = new MemoryStream())
            {
                ZipFileEntry entry = null;
                RunOnCustomSynchronizationContext(() =>
                {
                    using (var zip = ZipStorer.Create(archive, leaveOpen: true))
                    using (var input = new DelayedReadStream(data))
                        entry = zip.AddStream(ZipStorer.Compression.Store, "entry.bin", input, Date);
                });

                Assert.IsNotNull(entry);
                Assert.AreEqual("entry.bin", entry.FilenameInZip);
                Assert.AreEqual((long)data.Length, entry.FileSize);
                Assert.IsTrue(archive.Length > 0);
            }
        }

        [TestMethod]
        public void ExtractFileDoesNotDeadlockUnderCustomSynchronizationContext()
        {
            byte[] data = { 6, 7, 8, 9, 10 };
            using (var archive = new MemoryStream())
            {
                using (var zip = ZipStorer.Create(archive, leaveOpen: true))
                using (var input = new MemoryStream(data))
                    zip.AddStream(ZipStorer.Compression.Store, "entry.bin", input, Date);

                archive.Position = 0;
                using (var zip = ZipStorer.Open(archive, FileAccess.Read, leaveOpen: true))
                using (var output = new DelayedWriteStream())
                {
                    ZipFileEntry entry = zip.ReadCentralDir()[0];
                    bool extracted = false;
                    RunOnCustomSynchronizationContext(() => extracted = zip.ExtractFile(entry, output));

                    Assert.IsTrue(extracted);
                    CollectionAssert.AreEqual(data, output.ToArray());
                }
            }
        }

        [TestMethod]
        public void FileStreamCanAppendAndExtractEntriesSequentially()
        {
            string directory = Path.Combine(Path.GetTempPath(), "zipstorer-sequential-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string archivePath = Path.Combine(directory, "archive.zip");
            byte[][] expected = { new byte[] { 1, 3, 5 }, new byte[] { 2, 4, 6, 8 } };

            try
            {
                using (var archive = new FileStream(archivePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                using (var zip = ZipStorer.Create(archive, leaveOpen: true))
                using (var input = new MemoryStream(expected[0]))
                    zip.AddStream(ZipStorer.Compression.Store, "first.bin", input, Date);

                using (var archive = new FileStream(archivePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                using (var zip = ZipStorer.Open(archive, FileAccess.ReadWrite, leaveOpen: true))
                using (var input = new MemoryStream(expected[1]))
                    zip.AddStream(ZipStorer.Compression.Store, "second.bin", input, Date);

                using (var archive = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var zip = ZipStorer.Open(archive, FileAccess.Read, leaveOpen: true))
                {
                    var entries = zip.ReadCentralDir();
                    Assert.AreEqual(2, entries.Count);
                    for (int i = 0; i < entries.Count; i++)
                    {
                        string outputPath = Path.Combine(directory, "output-" + i + ".bin");
                        using (var output = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None))
                            Assert.IsTrue(zip.ExtractFile(entries[i], output));

                        CollectionAssert.AreEqual(expected[i], File.ReadAllBytes(outputPath));
                    }
                }
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        [TestMethod]
        public async Task PlainArchiveCrcMismatchIsNotValidatedDuringExtraction()
        {
            byte[] data = { 11, 12, 13, 14 };
            using (var archive = new MemoryStream())
            {
                using (var zip = ZipStorer.Create(archive, leaveOpen: true))
                using (var input = new MemoryStream(data))
                    zip.AddStream(ZipStorer.Compression.Store, "plain.bin", input, Date);

                archive.Position = 0;
                ZipFileEntry entry;
                using (var zip = ZipStorer.Open(archive, FileAccess.Read, leaveOpen: true))
                    entry = zip.ReadCentralDir()[0];

                long centralDirectoryOffset = entry.FileOffset + entry.CompressedSize;
                archive.Position = centralDirectoryOffset + 16;
                int originalCrcByte = archive.ReadByte();
                archive.Position = centralDirectoryOffset + 16;
                archive.WriteByte((byte)(originalCrcByte ^ 0xFF));

                archive.Position = 0;
                using (var zip = ZipStorer.Open(archive, FileAccess.Read, leaveOpen: true))
                using (var output = new MemoryStream())
                {
                    ZipFileEntry corruptedEntry = zip.ReadCentralDir()[0];
                    Assert.AreNotEqual(entry.Crc32, corruptedEntry.Crc32);
                    Assert.IsTrue(await zip.ExtractFileAsync(corruptedEntry, output));
                    CollectionAssert.AreEqual(data, output.ToArray());
                }
            }
        }

        private static void RunOnCustomSynchronizationContext(Action action)
        {
            var context = new NonPumpingSynchronizationContext();
            using (var completed = new ManualResetEventSlim())
            {
                Exception failure = null;
                var thread = new Thread(() =>
                {
                    SynchronizationContext.SetSynchronizationContext(context);
                    try
                    {
                        action();
                    }
                    catch (Exception exception)
                    {
                        failure = exception;
                    }
                    finally
                    {
                        SynchronizationContext.SetSynchronizationContext(null);
                        completed.Set();
                    }
                })
                {
                    IsBackground = true
                };

                thread.Start();
                Assert.IsTrue(completed.Wait(TimeSpan.FromSeconds(10)), "The synchronous wrapper deadlocked on its synchronization context.");
                if (failure != null)
                    Assert.Fail("The operation failed on the custom synchronization-context thread: " + failure);
                Assert.AreEqual(0, context.PostCount, "The operation posted a continuation to the caller's synchronization context.");
            }
        }

        private sealed class NonPumpingSynchronizationContext : SynchronizationContext
        {
            private int postCount;
            public int PostCount => this.postCount;

            public override void Post(SendOrPostCallback callback, object state)
            {
                Interlocked.Increment(ref this.postCount);
            }
        }

        private sealed class DelayedReadStream : MemoryStream
        {
            public DelayedReadStream(byte[] data) : base(data) { }

            public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
                return this.Read(buffer, offset, count);
            }
        }

        private sealed class DelayedWriteStream : MemoryStream
        {
            public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
                this.Write(buffer, offset, count);
            }

            public override async Task FlushAsync(CancellationToken cancellationToken)
            {
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
                this.Flush();
            }
        }
    }
}
