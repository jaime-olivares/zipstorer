using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace ZipStorerInterop
{
    internal static class SampleArchiveReport
    {
        private static readonly Dictionary<ushort, string> CompressionMethodNames =
            new Dictionary<ushort, string>
            {
                { 0, "Store" },
                { 1, "Shrink" },
                { 2, "Reduce (factor 1)" },
                { 3, "Reduce (factor 2)" },
                { 4, "Reduce (factor 3)" },
                { 5, "Reduce (factor 4)" },
                { 6, "Implode" },
                { 8, "Deflate" },
                { 9, "Deflate64" },
                { 12, "BZIP2" },
                { 14, "LZMA" },
                { 93, "Zstandard" },
                { 95, "XZ" },
                { 98, "PPMd" }
            };

        // These are the passwords used by SharpCompress's pinned ZIP fixture tests.
        // The PKWARE fixtures use both values in ZipArchiveTests.cs.
        private static readonly string[] SamplePasswords = { "test", "12345678" };

        public static bool Run(out string reportPath)
        {
            string samplesDirectory = Path.Combine(AppContext.BaseDirectory, "SharpCompressSamples");
            string[] sampleFiles = Directory.Exists(samplesDirectory)
                ? Directory.GetFiles(samplesDirectory)
                : Array.Empty<string>();
            Array.Sort(sampleFiles, StringComparer.OrdinalIgnoreCase);

            var report = new StringBuilder();
            report.AppendLine("# Compatibility report vs. SharpCompress");
            report.AppendLine("## SharpCompress sample archive results");
            report.AppendLine();
            report.AppendLine("Each archive is opened, its central directory is read, and every file entry is extracted to verify that its contents can be read. Directory entries are excluded from the file counts.");
            report.AppendLine("Encrypted entries are tried with the public SharpCompress fixture passwords (`test` and `12345678`) from [ZipEncryptedDataDescriptorTests.cs](https://github.com/adamhathcock/sharpcompress/blob/f13ee8245915f1acb0886d645c96922c543e865f/tests/SharpCompress.Test/Zip/ZipEncryptedDataDescriptorTests.cs) and [ZipArchiveTests.cs](https://github.com/adamhathcock/sharpcompress/blob/f13ee8245915f1acb0886d645c96922c543e865f/tests/SharpCompress.Test/Zip/ZipArchiveTests.cs).");
            report.AppendLine();
            report.AppendLine("| Archive | Result | Files read | Failure reasons | Failed |");
            report.AppendLine("| --- | --- | ---: | --- | ---: |");

            int archivesOpened = 0;
            int archivesFailed = 0;
            int filesRead = 0;
            int filesFailed = 0;

            foreach (string sampleFile in sampleFiles)
            {
                int archiveFilesRead = 0;
                int archiveFileCount = 0;
                var failureReasons = new Dictionary<string, int>(StringComparer.Ordinal);
                string archiveFailure = null;

                try
                {
                    using (var archive = ZipStorer.Open(sampleFile, FileAccess.Read))
                    {
                        var entries = archive.ReadCentralDir();

                        foreach (var entry in entries)
                        {
                            if (IsDirectoryEntry(entry.FilenameInZip))
                                continue;

                            archiveFileCount++;
                            try
                            {
                                if (TryReadEntry(archive, entry, out string failureReason))
                                {
                                    archiveFilesRead++;
                                }
                                else
                                {
                                    AddFailureReason(failureReasons, failureReason);
                                }
                            }
                            catch (Exception exception)
                            {
                                AddFailureReason(failureReasons,
                                    exception.GetType().Name + ": " + exception.Message);
                            }
                        }
                    }

                    archivesOpened++;
                }
                catch (Exception exception)
                {
                    archiveFailure = exception.GetType().Name + ": " + exception.Message;
                    archivesFailed++;
                }

                filesRead += archiveFilesRead;
                int archiveFilesFailed = CountFailedFiles(failureReasons);
                filesFailed += archiveFilesFailed;

                bool fullyRead = archiveFailure == null && failureReasons.Count == 0;
                string result = fullyRead ? "✅" : "🔴";
                string filesReadText = archiveFailure == null
                    ? archiveFilesRead + "/" + archiveFileCount
                    : archiveFilesRead + "/?";
                string details = archiveFailure == null
                    ? FormatFailureReasons(failureReasons)
                    : "Archive open/read failed: " + archiveFailure;
                if (archiveFailure != null && failureReasons.Count > 0)
                    details += "<br>" + FormatFailureReasons(failureReasons);
                if (string.IsNullOrEmpty(details))
                    details = "—";

                report.Append("| ").Append(EscapeMarkdown(Path.GetFileName(sampleFile)))
                    .Append(" | ").Append(result)
                    .Append(" | ").Append(filesReadText)
                    .Append(" | ").Append(EscapeMarkdown(details))
                    .Append(" | ").Append(archiveFailure == null && archiveFilesFailed > 0
                        ? archiveFilesFailed.ToString()
                        : "—")
                    .AppendLine(" |");
            }

            if (sampleFiles.Length == 0)
            {
                archivesFailed++;
                report.AppendLine("| *(none)* | 🔴 | 0/? | No sample files found in `SharpCompressSamples`. | — |");
            }

            report.AppendLine();
            report.Append("Summary: ").Append(archivesOpened).Append(" archives opened, ")
                .Append(archivesFailed).Append(" failed to open. Within archives whose directory was read: ")
                .Append(filesRead).Append("/").Append(filesRead + filesFailed)
                .Append(" files read successfully, ").Append(filesFailed).AppendLine(" failed.");

            reportPath = FindReportPath();
            File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false));

            Console.WriteLine("Sample archive report: " + reportPath);
            Console.WriteLine("Sample archives: " + archivesOpened + " opened, " + archivesFailed + " failed to open.");
            Console.WriteLine("Sample files read: " + filesRead + "/" + (filesRead + filesFailed) +
                " successful; " + filesFailed + " failed.");

            return sampleFiles.Length > 0;
        }

        private static void AddFailureReason(Dictionary<string, int> failureReasons, string reason)
        {
            if (failureReasons.TryGetValue(reason, out int count))
                failureReasons[reason] = count + 1;
            else
                failureReasons.Add(reason, 1);
        }

        private static int CountFailedFiles(Dictionary<string, int> failureReasons)
        {
            int count = 0;
            foreach (int filesWithReason in failureReasons.Values)
                count += filesWithReason;
            return count;
        }

        private static string FormatFailureReasons(Dictionary<string, int> failureReasons)
        {
            var details = new StringBuilder();
            foreach (var failure in failureReasons)
            {
                if (details.Length > 0)
                    details.Append("<br>");

                details.Append(failure.Key);
            }

            return details.ToString();
        }

        private static bool IsDirectoryEntry(string entryName)
        {
            return entryName.EndsWith("/", StringComparison.Ordinal) ||
                entryName.EndsWith("\\", StringComparison.Ordinal);
        }

        private static bool TryReadEntry(ZipStorer archive, ZipFileEntry entry, out string failureReason)
        {
            if (entry.Method != ZipStorer.Compression.Store && entry.Method != ZipStorer.Compression.Deflate)
            {
                ushort methodId = (ushort)entry.Method;
                string methodName = CompressionMethodNames.TryGetValue(methodId, out string name)
                    ? " (" + name + ")"
                    : string.Empty;
                failureReason = "Unsupported compression method " + methodId + methodName;
                return false;
            }

            bool encrypted = entry.EncryptionType != ZipEncryptionType.None;
            string[] passwords = encrypted ? SamplePasswords : new[] { (string)null };
            Exception lastException = null;

            foreach (string password in passwords)
            {
                if (password != null)
                    archive.SetPassword(password);

                try
                {
                    using (var output = new MemoryStream())
                    {
                        if (!archive.ExtractFile(entry, output))
                        {
                            failureReason = "Extraction returned false (invalid local header or missing payload)";
                            return false;
                        }

                        if (output.Length != entry.FileSize)
                        {
                            failureReason = "Expected " + entry.FileSize + " bytes but read " + output.Length;
                            return false;
                        }
                    }

                    failureReason = null;
                    return true;
                }
                catch (NotSupportedException exception)
                {
                    failureReason = exception.GetType().Name + ": " + exception.Message;
                    return false;
                }
                catch (Exception exception)
                {
                    lastException = exception;
                }
            }

            failureReason = encrypted
                ? "Attempts with SharpCompress fixture passwords ('test', '12345678') failed; last error: " +
                    lastException.GetType().Name + ": " + lastException.Message
                : lastException.GetType().Name + ": " + lastException.Message;
            return false;
        }

        private static string FindReportPath()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "ZipStorer.Compatibility.csproj")))
                    return Path.Combine(directory.FullName, "TestResults.md");

                directory = directory.Parent;
            }

            return Path.Combine(AppContext.BaseDirectory, "TestResults.md");
        }

        private static string EscapeMarkdown(string value)
        {
            return value.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
        }
    }
}
