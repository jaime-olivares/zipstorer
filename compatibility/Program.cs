using System;

namespace ZipStorerInterop
{
    internal static class Program
    {
        private static int Main()
        {
            try
            {
                bool samplesFound = SampleArchiveReport.Run(out string reportPath);
                int writerFailures = WriterCompatibility.Run(reportPath);

                if (!samplesFound)
                    Console.Error.WriteLine("No SharpCompress sample archives were found. Run load-samples.sh first.");

                return samplesFound && writerFailures == 0 ? 0 : 1;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine("Compatibility run failed: " + exception);
                return 1;
            }
        }
    }
}
