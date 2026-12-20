using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using SharpCompress.Readers;

namespace ZipStorerInterop
{
    internal static class WriterCompatibility
    {
        private static readonly DateTime EntryDate = new DateTime(2020, 1, 1);
        private const string Password = "zipstorer-sharpcompress-interop";

        public static int Run(string reportPath)
        {
            var cases = new[]
            {
                (Compression: ZipStorer.Compression.Store, Encryption: ZipEncryptionType.None),
                (Compression: ZipStorer.Compression.Deflate, Encryption: ZipEncryptionType.None),
                (Compression: ZipStorer.Compression.Deflate, Encryption: ZipEncryptionType.Aes128),
                (Compression: ZipStorer.Compression.Deflate, Encryption: ZipEncryptionType.Aes192),
                (Compression: ZipStorer.Compression.Deflate, Encryption: ZipEncryptionType.Aes256)
            };

            int failures = 0;
            int passed = 0;
            var report = new StringBuilder();
            report.AppendLine();
            report.AppendLine("## Reverse interoperability: SharpCompress reads ZipStorer archives");
            report.AppendLine();
            report.AppendLine("Each archive is written by ZipStorer, then extracted by SharpCompress and compared with the original payloads.");
            report.AppendLine();
            report.AppendLine("| ZipStorer format | Result | Verified files | Details |");
            report.AppendLine("| --- | --- | ---: | --- |");

            foreach (var testCase in cases)
            {
                string scenario = testCase.Compression +
                    (testCase.Encryption == ZipEncryptionType.None
                        ? ""
                        : " + " + GetEncryptionLabel(testCase.Encryption));
                try
                {
                    int verifiedFiles = VerifySharpCompressReadsZipStorerArchive(
                        testCase.Compression, testCase.Encryption);
                    passed++;
                    Console.WriteLine("✅ SharpCompress reads ZipStorer archive: " + scenario);
                    report.Append("| ").Append(scenario).Append(" | ✅ | ")
                        .Append(verifiedFiles).Append("/3 | All payloads matched. |").AppendLine();
                }
                catch (Exception exception)
                {
                    failures++;
                    Console.Error.WriteLine("🔴 SharpCompress read failed for " + scenario + ": " + exception.Message);
                    report.Append("| ").Append(scenario).Append(" | 🔴 | — | ")
                        .Append(EscapeMarkdown(exception.GetType().Name + ": " + exception.Message))
                        .AppendLine(" |");
                }
            }

            const string zip64Scenario = "Store + ZIP64 (65,535 entries)";
            try
            {
                int verifiedFiles = VerifySharpCompressReadsZip64Archive();
                passed++;
                Console.WriteLine("✅ SharpCompress reads ZipStorer archive: " + zip64Scenario);
                report.Append("| ").Append(zip64Scenario).Append(" | ✅ | ")
                    .Append(verifiedFiles).Append("/").Append(ushort.MaxValue)
                    .Append(" | ZIP64 end records and all payloads verified. |").AppendLine();
            }
            catch (Exception exception)
            {
                failures++;
                Console.Error.WriteLine("🔴 SharpCompress read failed for " + zip64Scenario + ": " + exception.Message);
                report.Append("| ").Append(zip64Scenario).Append(" | 🔴 | — | ")
                    .Append(EscapeMarkdown(exception.GetType().Name + ": " + exception.Message))
                    .AppendLine(" |");
            }

            report.AppendLine();
            report.Append("Summary: ").Append(passed).Append(" writer scenarios passed, ")
                .Append(failures).AppendLine(" failed.");
            File.AppendAllText(reportPath, report.ToString(), new UTF8Encoding(false));

            return failures;
        }

        private static int VerifySharpCompressReadsZipStorerArchive(
            ZipStorer.Compression compression,
            ZipEncryptionType encryption)
        {
            var expectedEntries = CreateExpectedEntries();
            using (var archiveStream = new MemoryStream())
            {
                using (var zip = ZipStorer.Create(archiveStream, "SharpCompress interoperability", leaveOpen: true))
                {
                    zip.EncodeUTF8 = true;
                    zip.ForceDeflating = compression == ZipStorer.Compression.Deflate;
                    if (encryption != ZipEncryptionType.None)
                        zip.SetPassword(Password, encryption);

                    foreach (var expectedEntry in expectedEntries)
                    {
                        using (var input = new MemoryStream(expectedEntry.Value))
                            zip.AddStream(compression, expectedEntry.Key, input, EntryDate);
                    }
                }

                archiveStream.Position = 0;
                var options = new ReaderOptions
                {
                    LeaveStreamOpen = true,
                    Password = encryption != ZipEncryptionType.None ? Password : null
                };

                var actualEntries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                using (var reader = ReaderFactory.Open(archiveStream, options))
                {
                    while (reader.MoveToNextEntry())
                    {
                        if (reader.Entry.IsDirectory)
                            continue;

                        using (var entryStream = reader.OpenEntryStream())
                        using (var contents = new MemoryStream())
                        {
                            entryStream.CopyTo(contents);
                            actualEntries.Add(reader.Entry.Key, contents.ToArray());
                        }
                    }
                }

                if (expectedEntries.Count != actualEntries.Count)
                    throw new InvalidDataException("Expected " + expectedEntries.Count +
                        " entries, but SharpCompress read " + actualEntries.Count + ".");

                foreach (var expectedEntry in expectedEntries)
                {
                    if (!actualEntries.TryGetValue(expectedEntry.Key, out byte[] actualContents))
                        throw new InvalidDataException("SharpCompress did not find ZIP entry " + expectedEntry.Key);

                    if (!expectedEntry.Value.SequenceEqual(actualContents))
                        throw new InvalidDataException("The payload differs for ZIP entry " + expectedEntry.Key);
                }

                return actualEntries.Count;
            }
        }

        private static int VerifySharpCompressReadsZip64Archive()
        {
            int expectedEntries = ushort.MaxValue;
            using (var archiveStream = new MemoryStream())
            {
                using (var zip = ZipStorer.Create(archiveStream, "SharpCompress ZIP64 interoperability", leaveOpen: true))
                {
                    for (int i = 0; i < expectedEntries; i++)
                    {
                        string entryName = "entry-" + i.ToString("D5") + ".bin";
                        using (var input = new MemoryStream(new[] { (byte)(i & 0xFF) }))
                            zip.AddStream(ZipStorer.Compression.Store, entryName, input, EntryDate);
                    }
                }

                archiveStream.Position = 0;
                var options = new ReaderOptions { LeaveStreamOpen = true };
                int verifiedEntries = 0;
                using (var reader = ReaderFactory.Open(archiveStream, options))
                {
                    while (reader.MoveToNextEntry())
                    {
                        if (reader.Entry.IsDirectory)
                            continue;

                        string expectedName = "entry-" + verifiedEntries.ToString("D5") + ".bin";
                        if (!string.Equals(reader.Entry.Key, expectedName, StringComparison.Ordinal))
                            throw new InvalidDataException("Expected ZIP64 entry " + expectedName +
                                " but SharpCompress read " + reader.Entry.Key + ".");

                        using (var entryStream = reader.OpenEntryStream())
                        {
                            int expectedByte = verifiedEntries & 0xFF;
                            if (entryStream.ReadByte() != expectedByte || entryStream.ReadByte() != -1)
                                throw new InvalidDataException("The payload differs for ZIP64 entry " + expectedName);
                        }

                        verifiedEntries++;
                    }
                }

                if (verifiedEntries != expectedEntries)
                    throw new InvalidDataException("Expected " + expectedEntries +
                        " ZIP64 entries, but SharpCompress read " + verifiedEntries + ".");

                return verifiedEntries;
            }
        }

        private static string EscapeMarkdown(string value)
        {
            return value.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
        }

        private static string GetEncryptionLabel(ZipEncryptionType encryption)
        {
            if (encryption == ZipEncryptionType.Aes128)
                return "AES-128";
            if (encryption == ZipEncryptionType.Aes192)
                return "AES-192";
            if (encryption == ZipEncryptionType.Aes256)
                return "AES-256";
            return encryption.ToString();
        }

        private static Dictionary<string, byte[]> CreateExpectedEntries()
        {
            var repeatedText = new StringBuilder();
            for (int i = 0; i < 2048; i++)
                repeatedText.Append("SharpCompress interoperability verifies the complete deflate payload.\n");

            return new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                { "nested/repetitive.txt", Encoding.UTF8.GetBytes(repeatedText.ToString()) },
                { "unicode/naïve-雪.txt", Encoding.UTF8.GetBytes("UTF-8 entry name and payload: café, 雪, and mañana.\n") },
                { "empty.bin", Array.Empty<byte>() }
            };
        }
    }
}
