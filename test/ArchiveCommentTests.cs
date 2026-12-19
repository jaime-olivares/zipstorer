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

        private static void AssertCommentBytes(string path, byte[] expected)
        {
            byte[] bytes = File.ReadAllBytes(path);
            var actual = new byte[expected.Length];
            Array.Copy(bytes, bytes.Length - actual.Length, actual, 0, actual.Length);
            CollectionAssert.AreEqual(expected, actual);
        }
    }
}
