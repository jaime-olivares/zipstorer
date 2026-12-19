using System;
using System.IO;
using System.IO.Compression;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ZipStorerTest
{
    [TestClass]
    public class Zip64Tests
    {
        private const long Sentinel = 0xFFFFFFFFL;
        private static readonly DateTime Date = new DateTime(2020, 1, 1);

        [DataTestMethod]
        [DataRow(false, false, true)]
        [DataRow(false, true, false)]
        [DataRow(false, true, true)]
        [DataRow(true, false, false)]
        [DataRow(true, false, true)]
        [DataRow(true, true, false)]
        [DataRow(true, true, true)]
        public void CentralExtraFieldContainsOnlySentinelValues(bool largeSize, bool largeCompressed, bool largeOffset)
        {
            var entry = new ZipFileEntry
            {
                FileSize = largeSize ? Sentinel + 1 : 7,
                CompressedSize = largeCompressed ? Sentinel + 2 : 5,
                HeaderOffset = largeOffset ? Sentinel + 3 : 3,
                ModifyTime = Date,
                AccessTime = Date,
                CreationTime = Date
            };

            byte[] extra = entry.CreateExtraInfo(false);
            Assert.AreEqual((ushort)1, BitConverter.ToUInt16(extra, 0));
            int expectedLength = (largeSize ? 8 : 0) + (largeCompressed ? 8 : 0) + (largeOffset ? 8 : 0);
            Assert.AreEqual(expectedLength, (int)BitConverter.ToUInt16(extra, 2));
            int position = 4;
            if (largeSize)
            {
                Assert.AreEqual(entry.FileSize, BitConverter.ToInt64(extra, position));
                position += 8;
            }
            if (largeCompressed)
            {
                Assert.AreEqual(entry.CompressedSize, BitConverter.ToInt64(extra, position));
                position += 8;
            }
            if (largeOffset)
                Assert.AreEqual(entry.HeaderOffset, BitConverter.ToInt64(extra, position));
        }

        [TestMethod]
        public void ReadExtraFieldWithValuesEqualToSentinel()
        {
            var original = new ZipFileEntry
            {
                FileSize = Sentinel,
                CompressedSize = Sentinel,
                HeaderOffset = Sentinel + 1,
                ModifyTime = Date,
                AccessTime = Date,
                CreationTime = Date
            };
            byte[] extra = original.CreateExtraInfo(false);
            var parsed = new ZipFileEntry
            {
                FileSize = Sentinel,
                CompressedSize = Sentinel,
                HeaderOffset = Sentinel
            };

            parsed.ReadExtraInfo(extra, 0, extra.Length);

            Assert.AreEqual(original.FileSize, parsed.FileSize);
            Assert.AreEqual(original.CompressedSize, parsed.CompressedSize);
            Assert.AreEqual(original.HeaderOffset, parsed.HeaderOffset);
        }

        [DataTestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void LocalZip64SizesRequireVersion45(bool empty)
        {
            using (var stream = new MemoryStream())
            {
                using (var zip = ZipStorer.Create(stream, leaveOpen: true))
                {
                    zip.ForceDeflating = !empty;
                    using (var input = new MemoryStream(empty ? Array.Empty<byte>() : new byte[] { 1, 2, 3 }))
                        zip.AddStream(ZipStorer.Compression.Store, "file", input, Date);
                }

                byte[] archive = stream.ToArray();
                Assert.AreEqual((ushort)45, BitConverter.ToUInt16(archive, 4));
                Assert.AreEqual(uint.MaxValue, BitConverter.ToUInt32(archive, 18));
                Assert.AreEqual(uint.MaxValue, BitConverter.ToUInt32(archive, 22));
                int locator = archive.Length - 22 - 20;
                int end64 = checked((int)BitConverter.ToInt64(archive, locator + 8));
                int central = checked((int)BitConverter.ToInt64(archive, end64 + 48));
                Assert.AreEqual((ushort)45, BitConverter.ToUInt16(archive, central + 6));

                stream.Position = 0;
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, true))
                using (var output = new MemoryStream())
                {
                    zip.GetEntry("file").Open().CopyTo(output);
                    CollectionAssert.AreEqual(empty ? Array.Empty<byte>() : new byte[] { 1, 2, 3 }, output.ToArray());
                }
            }

        }

        [TestMethod]
        public void RemovingEntriesPreservesLocalZip64Version()
        {
            string path = Path.Combine(Path.GetTempPath(), "zipstorer-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                using (var zip = ZipStorer.Create(path))
                {
                    using (var input = new MemoryStream(new byte[] { 1 }))
                        zip.AddStream(ZipStorer.Compression.Store, "remove", input, Date);
                    using (var input = new MemoryStream())
                        zip.AddStream(ZipStorer.Compression.Store, "keep", input, Date);
                }

                var opened = ZipStorer.Open(path, FileAccess.ReadWrite);
                try
                {
                    Assert.IsTrue(ZipStorer.RemoveEntries(ref opened,
                        new System.Collections.Generic.List<ZipFileEntry> { opened.ReadCentralDir()[0] }));
                }
                finally
                {
                    opened.Close();
                }

                byte[] archive = File.ReadAllBytes(path);
                Assert.AreEqual((ushort)45, BitConverter.ToUInt16(archive, 4));
                int locator = archive.Length - 22 - 20;
                int end64 = checked((int)BitConverter.ToInt64(archive, locator + 8));
                int central = checked((int)BitConverter.ToInt64(archive, end64 + 48));
                Assert.AreEqual((ushort)45, BitConverter.ToUInt16(archive, central + 6));
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
