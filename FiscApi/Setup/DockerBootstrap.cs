using System.ComponentModel;
using System.Diagnostics;

namespace FiscApi.Setup;

/// <summary>
/// Development convenience (a slimmer version of the class API's DevelopmentBootstrap):
/// before the app connects to SQL Server, make sure Docker is running and the container is
/// healthy. Runs only when Program.cs calls it (Development + SqlServer + AutoStartDocker).
/// Program.cs passes in a console logger, because app.Logger doesn't exist yet this early in startup.
/// </summary>
public static class DockerBootstrap
{
    private const string Remediation =
        "Start Docker Desktop and run 'docker compose up -d' yourself, or set DataSource:AutoStartDocker to false.";

    public static void EnsureSqlContainer(string contentRootPath, ILogger logger)
    {
        if (!File.Exists(Path.Combine(contentRootPath, "compose.yaml")))
        {
            throw new InvalidOperationException($"compose.yaml not found in {contentRootPath}. {Remediation}");
        }

        EnsureDockerEngine(logger);

        // --wait blocks until the healthcheck in compose.yaml passes, so the API never starts
        // talking to a database that is still booting. Already running = returns in ~1 second.
        logger.LogInformation("Starting SQL Server container (docker compose up -d --wait)");
        (int exitCode, string error) = RunDocker(contentRootPath, TimeSpan.FromMinutes(3), logger, "compose", "up", "-d", "--wait");
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"docker compose failed (exit {exitCode}): {error} {Remediation}");
        }

        logger.LogInformation("SQL Server container is healthy");
    }

    // "docker info" only succeeds when the Docker engine is up. If it isn't, launch Docker
    // Desktop and poll until it is (first start after a reboot takes 30-60 seconds).
    private static void EnsureDockerEngine(ILogger logger)
    {
        bool running = IsDockerRunning(logger);

        if (!running)
        {
            string desktopExe = FindDockerDesktop()
                ?? throw new InvalidOperationException($"Docker is not running and Docker Desktop wasn't found. {Remediation}");

            logger.LogInformation("Docker is not running. Starting Docker Desktop (this can take a minute)");
            Process.Start(new ProcessStartInfo(desktopExe) { UseShellExecute = true });

            DateTime deadline = DateTime.UtcNow.AddMinutes(3);
            while (!running && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(TimeSpan.FromSeconds(5));
                running = IsDockerRunning(logger);
            }

            if (!running)
            {
                throw new InvalidOperationException($"Docker Desktop did not become ready within 3 minutes. {Remediation}");
            }

            logger.LogInformation("Docker engine is running");
        }
    }

    private static bool IsDockerRunning(ILogger logger)
    {
        (int exitCode, string _) = RunDocker(null, TimeSpan.FromSeconds(20), logger, "info");
        bool running = exitCode == 0;

        return running;
    }

    // docker.exe lives in <install>\resources\bin, and Docker Desktop.exe in <install>.
    // Works for both the per-user install (AppData\Local\Programs) and the all-users one (Program Files).
    private static string? FindDockerDesktop()
    {
        List<string> candidates = new List<string>();

        string[] pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator);
        IEnumerable<string> dockerDirs = pathDirs.Where(d =>
            File.Exists(Path.Combine(d, "docker.exe")));
        foreach (string dir in dockerDirs)
        {
            candidates.Add(Path.GetFullPath(Path.Combine(dir, "..", "..", "Docker Desktop.exe")));
        }

        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "DockerDesktop", "Docker Desktop.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Docker", "Docker", "Docker Desktop.exe"));

        string? found = candidates.FirstOrDefault(File.Exists);

        return found;
    }

    private static (int ExitCode, string Error) RunDocker(string? workingDirectory, TimeSpan timeout, ILogger logger,
        params string[] args)
    {
        (int ExitCode, string Error) result;
        ProcessStartInfo startInfo = new ProcessStartInfo("docker")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        if (workingDirectory is not null)
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        foreach (string arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        Process? process = null;
        try
        {
            process = Process.Start(startInfo)!;
        }
        catch (Win32Exception ex)
        {
            // Docker isn't installed or isn't on PATH.
            logger.LogWarning(ex, "The docker command couldn't be started");
        }

        if (process is null)
        {
            result = (-1, "docker command not found");
        }
        else
        {
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();   // drained so the pipe can't fill and hang
            Task<string> stderr = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(timeout))
            {
                KillProcess(process, logger);
                result = (-1, $"timed out after {timeout.TotalSeconds:0}s");
            }
            else
            {
                result = (process.ExitCode, stderr.Result.Trim());
            }
        }

        return result;
    }

    // Best effort: the process may already have exited.
    private static void KillProcess(Process process, ILogger logger)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            logger.LogWarning(ex, "Couldn't stop a docker command that timed out");
        }
    }
}
