using Ink_Canvas;
using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("usage: InkCanvas.UpdateSimulator <work-root> <preview3-package.zip>");
            return 2;
        }

        string workRoot = Path.GetFullPath(args[0]);
        string preview3Zip = Path.GetFullPath(args[1]);
        if (!File.Exists(preview3Zip))
            throw new FileNotFoundException("Preview3 test package missing.", preview3Zip);

        Directory.CreateDirectory(workRoot);
        App.InstallRootPath = workRoot;
        App.RootPath = Path.Combine(workRoot, "data");
        Directory.CreateDirectory(App.RootPath);

        UpdatePolicyFetchResult fetch = await UpdatePolicyClient.FetchAndEvaluateAsync(
            UpdateChannel.Preview,
            "net10",
            "1.8.1.10-preview3",
            "live-update-sim-device");
        Console.WriteLine(
            $"POLICY source={fetch.Source} cached={fetch.UsedCache} revision={fetch.Policy?.Revision} " +
            $"status={fetch.Decision?.Status} version={fetch.Decision?.Version} " +
            $"releaseTag={fetch.Decision?.Package?.ReleaseTag}");
        if (fetch.Decision?.Status != UpdatePolicyDecisionStatus.UpdateAvailable ||
            fetch.Decision.Version != "1.8.1.10-preview4" ||
            fetch.Decision.Package?.ReleaseTag != "1.8.1.10-preview4-net10")
        {
            Console.Error.WriteLine("Policy did not select preview4 compatibility release.");
            return 1;
        }

        bool manifestValid = await UpdatePolicyClient.VerifyReleaseManifestAsync(
            fetch.Decision.Version,
            fetch.Decision.Package);
        Console.WriteLine("MANIFEST_VERIFIED=" + manifestValid);
        if (!manifestValid)
            return 1;

        List<AutoUpdateHelper.UpdateLineGroup> groups =
            AutoUpdateHelper.BuildPolicyControlledLineGroups(fetch.Decision.Package.ReleaseTag);
        VersionedUpdateManifest mappedPackage = null;
        foreach (AutoUpdateHelper.UpdateLineGroup group in groups)
        {
            string manifestUrl = AutoUpdateHelper.BuildUnifiedManifestUrlFromGroup(
                group,
                fetch.Decision.Version);
            if (string.IsNullOrWhiteSpace(manifestUrl))
                continue;

            VersionedUpdateManifest package;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                package = await VersionedUpdateManager.TryFetchReleasePackageAsync(
                    fetch.Decision.Version,
                    manifestUrl,
                    timeout.Token);
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine($"MAP_SOURCE_TIMEOUT source={group.GroupName}");
                continue;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"MAP_SOURCE_FAILED source={group.GroupName} error={ex.GetType().Name}");
                continue;
            }
            if (package == null)
                continue;

            mappedPackage = package;
            Console.WriteLine($"MAPPED source={group.GroupName} package={package.PackageName}");
            break;
        }

        if (mappedPackage == null ||
            !string.Equals(
                mappedPackage.PackageName,
                "InkCanvasForClass.CE.1.8.1.10-preview4-x64-net10.zip",
                StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("Manifest architecture mapping failed.");
            return 1;
        }

        List<UpdateDownloadCandidate> candidates = AutoUpdateHelper.BuildIncrementalDownloadCandidates(
            fetch.Decision.Version,
            groups,
            mappedPackage);
        Console.WriteLine("CANDIDATES=" + candidates.Count);
        foreach (UpdateDownloadCandidate candidate in candidates.Take(4))
        {
            Console.WriteLine("CANDIDATE " + candidate.GroupName + " " + candidate.PackageUrl);
        }

        PrepareOldInstall(preview3Zip, workRoot);
        using var downloadTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        bool staged = await VersionedUpdateManager.TryDownloadIncrementalUpdateAsync(
            fetch.Decision.Version,
            candidates,
            (_, _) => { },
            downloadTimeout.Token);
        Console.WriteLine("STAGED=" + staged + " PREPARED=" + VersionedUpdateManager.IsPreparedInstall(fetch.Decision.Version));
        if (!staged || !VersionedUpdateManager.IsPreparedInstall(fetch.Decision.Version))
            return 1;

        bool handled;
        int exitCode;
        string activeVersion;
        string productVersion;
        string tfm;
        bool ok;
        try
        {
            handled = VersionedUpdateManager.TryHandleLayoutUpdateCommand(
                new[]
                {
                    "--layout-update-mode",
                    "--layout-root=" + workRoot,
                    AppPaths.DataRootArgumentPrefix + App.RootPath,
                    "--target-version=" + fetch.Decision.Version,
                    "--old-process-id=-1",
                    "--is-silence=true"
                },
                out exitCode);
            activeVersion = VersionedLayoutStore.ReadState(App.RootPath)?.ActiveVersion;
            string appDll = Path.Combine(
                AppPaths.GetVersionedAppDirectory(workRoot, fetch.Decision.Version),
                "InkCanvasForClass.dll");
            productVersion = File.Exists(appDll)
                ? FileVersionInfo.GetVersionInfo(appDll).ProductVersion
                : null;
            tfm = ReadTfm(appDll);
            ok = handled &&
                 exitCode == 0 &&
                 activeVersion == fetch.Decision.Version &&
                 productVersion != null &&
                 productVersion.IndexOf(fetch.Decision.Version, StringComparison.OrdinalIgnoreCase) >= 0 &&
                 tfm == "net10.0";
        }
        finally
        {
            TerminateSimulatedProcesses(workRoot);
        }

        Console.WriteLine(
            $"INSTALL handled={handled} exit={exitCode} active={activeVersion} " +
            $"product={productVersion} tfm={tfm}");
        Console.WriteLine("RESULT=" + (ok ? "PASS" : "FAIL"));
        return ok ? 0 : 1;
    }

    private static void PrepareOldInstall(string oldZip, string workRoot)
    {
        string extractRoot = Path.Combine(workRoot, "preview3-extract");
        if (Directory.Exists(extractRoot))
            Directory.Delete(extractRoot, recursive: true);
        ZipFile.ExtractToDirectory(oldZip, extractRoot);

        string oldDll = Directory
            .GetFiles(extractRoot, "InkCanvasForClass.dll", SearchOption.AllDirectories)
            .FirstOrDefault(path => path.IndexOf(
                "app-1.8.1.10-preview3",
                StringComparison.OrdinalIgnoreCase) >= 0);
        if (oldDll == null)
            throw new FileNotFoundException("Preview3 app payload missing from archive.");

        string oldAppDirectory = Path.GetDirectoryName(oldDll);
        string targetAppDirectory = Path.Combine(workRoot, "app-1.8.1.10-preview3");
        if (Directory.Exists(targetAppDirectory))
            Directory.Delete(targetAppDirectory, recursive: true);
        CopyDirectory(oldAppDirectory, targetAppDirectory);

        string launcher = Path.Combine(extractRoot, "InkCanvasForClass.exe");
        if (!File.Exists(launcher))
            throw new FileNotFoundException("Preview3 root launcher missing.", launcher);
        File.Copy(launcher, Path.Combine(workRoot, "InkCanvasForClass.exe"), overwrite: true);
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, directory);
            Directory.CreateDirectory(Path.Combine(destination, relative));
        }
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            string target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.Copy(file, target, overwrite: true);
        }
    }

    private static void TerminateSimulatedProcesses(string workRoot)
    {
        string rootPrefix = Path.GetFullPath(workRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        Thread.Sleep(500);
        for (int pass = 0; pass < 4; pass++)
        {
            bool found = false;
            foreach (string processName in new[] { "InkCanvasForClass", "InkCanvas.RawInputHelper" })
            {
                foreach (Process process in Process.GetProcessesByName(processName))
                {
                    try
                    {
                        string executablePath = process.MainModule?.FileName;
                        if (string.IsNullOrWhiteSpace(executablePath) ||
                            !Path.GetFullPath(executablePath)
                                .StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        found = true;
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit(5000);
                    }
                    catch
                    {
                    }
                    finally
                    {
                        process.Dispose();
                    }
                }
            }

            if (!found && pass > 0)
                break;
            Thread.Sleep(250);
        }
    }

    private static string ReadTfm(string appDll)
    {
        if (string.IsNullOrWhiteSpace(appDll))
            return null;
        string directory = Path.GetDirectoryName(appDll);
        string config = Path.Combine(directory ?? string.Empty, "InkCanvasForClass.runtimeconfig.json");
        if (!File.Exists(config))
            return null;
        string json = File.ReadAllText(config);
        int index = json.IndexOf("\"tfm\"", StringComparison.Ordinal);
        if (index < 0)
            return null;
        int colon = json.IndexOf(':', index);
        int firstQuote = json.IndexOf('"', colon + 1);
        int secondQuote = json.IndexOf('"', firstQuote + 1);
        return firstQuote >= 0 && secondQuote > firstQuote
            ? json.Substring(firstQuote + 1, secondQuote - firstQuote - 1)
            : null;
    }
}
