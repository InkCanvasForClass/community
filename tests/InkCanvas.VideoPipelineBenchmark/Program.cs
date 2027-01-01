using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using InkCanvas.Calibration.Tests;

namespace InkCanvas.VideoPipelineBenchmark
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            List<string> effectiveArgs = args.ToList();
            if (!effectiveArgs.Any(a =>
                    string.Equals(a, "--mode", StringComparison.OrdinalIgnoreCase)))
            {
                effectiveArgs.Add("--mode");
                effectiveArgs.Add("full");
            }

            string outputPath = FindArgument(effectiveArgs, "--output");
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                string folder = Path.Combine(
                    AppContext.BaseDirectory, "benchmark-results");
                try
                {
                    Directory.CreateDirectory(folder);
                }
                catch
                {
                    folder = Path.Combine(
                        Environment.GetFolderPath(
                            Environment.SpecialFolder.MyDocuments),
                        "InkCanvasBenchmarkResults");
                    Directory.CreateDirectory(folder);
                }
                string machine = SanitizeFileName(Environment.MachineName);
                outputPath = Path.Combine(
                    folder,
                    $"VideoPipeline_{machine}_{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            }
            else
            {
                string directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);
            }

            using var fileWriter = new StreamWriter(
                outputPath,
                append: false,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: true))
            {
                AutoFlush = true
            };
            var tee = new TeeTextWriter(Console.Out, fileWriter);
            TextWriter originalOut = Console.Out;
            TextWriter originalError = Console.Error;
            Console.SetOut(tee);
            Console.SetError(tee);
            try
            {
                PrintHeader();
                CameraPipelineBenchmarkTests.RunStandalone(effectiveArgs.ToArray());
                Console.WriteLine();
                Console.WriteLine("== result file ==");
                Console.WriteLine("  " + Path.GetFullPath(outputPath));
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                Console.Error.WriteLine("Benchmark failed.");
                return 2;
            }
            finally
            {
                Console.SetOut(originalOut);
                Console.SetError(originalError);
            }
        }

        private static void PrintHeader()
        {
            Console.WriteLine("InkCanvas Video Pipeline Benchmark");
            Console.WriteLine(
                $"time={DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} " +
                $"machine={Environment.MachineName} user={Environment.UserName}");
            Console.WriteLine(
                $"os={RuntimeInformation.OSDescription} " +
                $"framework={RuntimeInformation.FrameworkDescription} " +
                $"arch={RuntimeInformation.ProcessArchitecture} " +
                $"cpuThreads={Environment.ProcessorCount} " +
                $"culture={CultureInfo.CurrentCulture.Name}");
            Console.WriteLine(
                "tips: close OBS/DroidCam/video apps before running; " +
                "use --camera \"name\" to select a camera explicitly; " +
                "full mode auto-uses that camera's top mode for the GPU matrix " +
                "unless --width/--height/--fps is given.");
            Console.WriteLine();
        }

        private static string FindArgument(List<string> args, string name)
        {
            int index = args.FindIndex(a =>
                string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            return index >= 0 && index + 1 < args.Count ? args[index + 1] : null;
        }

        private static string SanitizeFileName(string value)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            return new string(value.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        }

        private sealed class TeeTextWriter : TextWriter
        {
            private readonly TextWriter _first;
            private readonly TextWriter _second;

            public TeeTextWriter(TextWriter first, TextWriter second)
            {
                _first = first;
                _second = second;
            }

            public override Encoding Encoding => _first.Encoding;

            public override void Write(char value)
            {
                _first.Write(value);
                _second.Write(value);
            }

            public override void Write(string value)
            {
                _first.Write(value);
                _second.Write(value);
            }

            public override void WriteLine(string value)
            {
                _first.WriteLine(value);
                _second.WriteLine(value);
            }

            public override void Flush()
            {
                _first.Flush();
                _second.Flush();
            }
        }
    }
}
