using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ZipStorerTest
{
    [TestClass]
    public class ArchiveCommentTests
    {
        private static readonly DateTime Date = new DateTime(2020, 1, 1);

        private static void AddEntry(ZipStorer zip, string name)
        {
            using (var data = new MemoryStream(new byte[] { 1, 2, 3 }))
                zip.AddStream(ZipStorer.Compression.Store, name, data, Date);
        }

        [TestMethod]
        public void CreatedAndOpenedStreamComments()
        {
            using (var stream = new MemoryStream())
            {
                using (var zip = ZipStorer.Create(stream, "café", true))
                {
                    Assert.AreEqual("café", zip.Comment);
                    AddEntry(zip, "file");
                }

                using (var zip = ZipStorer.Open(stream, FileAccess.Read, true))
                    Assert.AreEqual("café", zip.Comment);
            }

            using (var stream = new MemoryStream())
            {
                using (var zip = ZipStorer.Create(stream, null, true))
                {
                    Assert.AreEqual(string.Empty, zip.Comment);
                    AddEntry(zip, "file");
                }

                using (var zip = ZipStorer.Open(stream, FileAccess.Read, true))
                    Assert.AreEqual(string.Empty, zip.Comment);
            }
        }

        [TestMethod]
        public async System.Threading.Tasks.Task CloseAndDisposeAreIdempotentForLeaveOpenWriter()
        {
            using (var stream = new MemoryStream())
            {
                var zip = ZipStorer.Create(stream, leaveOpen: true);
                try
                {
                    AddEntry(zip, "file");
                    zip.Close();
                    long archiveLength = stream.Length;
                    zip.Close();
                    Assert.AreEqual(archiveLength, stream.Length);

                    zip.Dispose();
                    zip.Dispose();
                    Assert.IsTrue(stream.CanRead, "leaveOpen should keep the caller's stream open.");
                    await Assert.ThrowsExceptionAsync<ObjectDisposedException>(() => zip.ReadCentralDirAsync());

                    stream.Position = 0;
                    using (var opened = ZipStorer.Open(stream, FileAccess.Read, leaveOpen: true))
                        Assert.AreEqual(1, opened.ReadCentralDir().Count);
                }
                finally
                {
                    zip.Dispose();
                }
            }
        }

        [TestMethod]
        public void Utf8CommentCanBeDecodedAfterOpening()
        {
            using (var stream = new MemoryStream())
            {
                using (var zip = ZipStorer.Create(stream, "日本語", true))
                {
                    zip.EncodeUTF8 = true;
                    AddEntry(zip, "file");
                }

                using (var zip = ZipStorer.Open(stream, FileAccess.Read, true))
                {
                    zip.EncodeUTF8 = false;
                    Assert.AreNotEqual("日本語", zip.Comment);
                    zip.EncodeUTF8 = true;
                    Assert.AreEqual("日本語", zip.Comment);
                }
            }
        }

        [TestMethod]
        public void AppendingAndRemovingPreserveOriginalCommentBytes()
        {
            string path = Path.GetTempFileName();
            const string comment = "日本語";
            byte[] expected = Encoding.UTF8.GetBytes(comment);

            try
            {
                using (var zip = ZipStorer.Create(path, comment))
                {
                    zip.EncodeUTF8 = true;
                    AddEntry(zip, "first");
                    AddEntry(zip, "second");
                }

                using (var zip = ZipStorer.Open(path, FileAccess.ReadWrite))
                {
                    zip.EncodeUTF8 = false;
                    AddEntry(zip, "third");
                }
                AssertCommentBytes(path, expected);

                var opened = ZipStorer.Open(path, FileAccess.ReadWrite);
                try
                {
                    opened.EncodeUTF8 = false;
                    Assert.IsTrue(ZipStorer.RemoveEntries(ref opened,
                        new System.Collections.Generic.List<ZipFileEntry> { opened.ReadCentralDir()[0] }));
                    opened.EncodeUTF8 = true;
                    Assert.AreEqual(comment, opened.Comment);
                }
                finally
                {
                    opened.Close();
                }

                AssertCommentBytes(path, expected);
                using (var zip = ZipStorer.Open(path, FileAccess.Read))
                {
                    zip.EncodeUTF8 = true;
                    Assert.AreEqual(comment, zip.Comment);
                    Assert.AreEqual(2, zip.ReadCentralDir().Count);
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        public void FindsEndRecordWithSignatureInsideComment()
        {
            string comment = "prefix PK\u0005\u0006" + new string('x', 30);
            using (var stream = new MemoryStream())
            {
                using (var zip = ZipStorer.Create(stream, comment, true))
                    AddEntry(zip, "file");

                using (var zip = ZipStorer.Open(stream, FileAccess.Read, true))
                    Assert.AreEqual(comment, zip.Comment);
            }
        }

        [TestMethod]
        public void ReadsMaximumLengthCommentFromEmptyArchive()
        {
            string comment = new string('a', ushort.MaxValue);
            using (var stream = new MemoryStream())
            {
                using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
                {
                    writer.Write(0x06054b50u);
                    writer.Write(new byte[16]);
                    writer.Write(ushort.MaxValue);
                    writer.Write(Encoding.ASCII.GetBytes(comment));
                }

                using (var zip = ZipStorer.Open(stream, FileAccess.Read, true))
                    Assert.AreEqual(comment, zip.Comment);
            }
        }

        [TestMethod]
        public void ReadsAndWritesArchiveWithPartialStreamReads()
        {
            using (var stream = new ShortReadStream())
            {
                using (var zip = ZipStorer.Create(stream, leaveOpen: true))
                {
                    zip.SetPassword("password");
                    using (var data = new MemoryStream(new byte[] { 1, 2, 3 }))
                        zip.AddStream(ZipStorer.Compression.Deflate, "file", data, Date);
                }

                byte[] archive = stream.ToArray();
                int nameLength = BitConverter.ToUInt16(archive, 26);
                int extraLength = BitConverter.ToUInt16(archive, 28);
                var localEntry = new ZipFileEntry();
                localEntry.ReadExtraInfo(archive, 30 + nameLength, extraLength);
                Assert.AreEqual(ZipStorer.Compression.Store, localEntry.Method);

                using (var zip = ZipStorer.Open(stream, FileAccess.Read, true))
                {
                    zip.SetPassword("password");
                    var entries = zip.ReadCentralDir();
                    Assert.AreEqual(1, entries.Count);
                    Assert.IsTrue(zip.ExtractFile(entries[0], out byte[] data));
                    CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, data);
                }
            }
        }

        [TestMethod]
        public void RejectsIncompleteDirectoryAndLocalHeaderReads()
        {
            using (var stream = new ShortReadStream())
            {
                using (var zip = ZipStorer.Create(stream, leaveOpen: true))
                    AddEntry(zip, "file");

                using (var zip = ZipStorer.Open(stream, FileAccess.Read, true))
                {
                    stream.ReadLimit = 29;
                    Assert.ThrowsException<EndOfStreamException>(() => zip.ReadCentralDir());
                    stream.ReadLimit = long.MaxValue;
                }

                stream.Position = stream.Length - 22 + 12;
                using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
                {
                    writer.Write(23u);
                    writer.Write((uint)(stream.Length - 22));
                }
                Assert.ThrowsException<InvalidDataException>(() => ZipStorer.Open(stream, FileAccess.Read, true));
            }
        }

        private sealed class ShortReadStream : MemoryStream
        {
            public long ReadLimit { get; set; } = long.MaxValue;

            public override int Read(byte[] buffer, int offset, int count)
            {
                return base.Read(buffer, offset, (int)Math.Min(Math.Min(count, 1), Math.Max(0, ReadLimit - Position)));
            }

            public override int Read(Span<byte> buffer)
            {
                return base.Read(buffer.Slice(0, (int)Math.Min(Math.Min(buffer.Length, 1), Math.Max(0, ReadLimit - Position))));
            }
        }

        private static void AssertCommentBytes(string path, byte[] expected)
        {
            byte[] bytes = File.ReadAllBytes(path);
            var actual = new byte[expected.Length];
            Array.Copy(bytes, bytes.Length - actual.Length, actual, 0, actual.Length);
            CollectionAssert.AreEqual(expected, actual);
        }
    }
}
