using System.ComponentModel;
using System.Diagnostics;

namespace Web.Services;

public sealed class LocalAnalyticsProcess(
    IWebHostEnvironment environment, IConfiguration configuration, ILogger<LocalAnalyticsProcess> logger)
    : IHostedService, IDisposable
{
    private Process? process;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var address = configuration["AnalyticsApi:BaseUrl"] ?? "http://127.0.0.1:8000";
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) || !url.IsLoopback ||
            url.Scheme != Uri.UriSchemeHttp || url.PathAndQuery != "/")
        {
            logger.LogWarning("Automatic Python startup requires a local HTTP AnalyticsApi:BaseUrl.");
            return;
        }

        using var health = new HttpClient { Timeout = TimeSpan.FromMilliseconds(500) };
        var endpoint = new Uri(url, "health");
        if (await IsHealthyAsync(health, endpoint, cancellationToken))
            return;

        var root = Path.GetFullPath("../..", environment.ContentRootPath);
        var python = OperatingSystem.IsWindows()
            ? Path.Combine(root, ".venv", "Scripts", "python.exe")
            : Path.Combine(root, ".venv", "bin", "python");
        var runner = Path.Combine(root, "analytics", "dev_server.py");
        if (!File.Exists(python) || !File.Exists(runner))
        {
            logger.LogWarning("Local Python API could not start. Set up .venv in the repository as described in README.md.");
            return;
        }

        var start = new ProcessStartInfo(python)
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("-B");
        start.ArgumentList.Add(runner);
        start.ArgumentList.Add(url.Host.Trim('[', ']'));
        start.ArgumentList.Add(url.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.Environment["ANALYTICS_API_KEY"] = configuration["AnalyticsApi:ApiKey"] ?? "";
        start.Environment["ANALYTICS_ENVIRONMENT"] = environment.EnvironmentName;

        try
        {
            process = new Process { StartInfo = start };
            process.OutputDataReceived += (_, args) => LogPythonOutput(args.Data);
            process.ErrorDataReceived += (_, args) => LogPythonOutput(args.Data);
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        catch (Win32Exception exception)
        {
            process?.Dispose();
            process = null;
            logger.LogWarning(exception, "Could not start the local Python API.");
            return;
        }

        var elapsed = Stopwatch.StartNew();
        while (process is { HasExited: false } && elapsed.Elapsed < TimeSpan.FromSeconds(20))
        {
            if (await IsHealthyAsync(health, endpoint, cancellationToken))
                return;
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
        }

        logger.LogWarning("The local Python API did not become ready at {Address}. MVC is still available.", url);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (process is null)
            return;

        // Closing the pipe also lets Python stop when the debugger terminates the web process.
        process.StandardInput.Close();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
    }

    public void Dispose() => process?.Dispose();

    private void LogPythonOutput(string? line)
    {
        if (line is not null)
            logger.LogInformation("Python: {Line}", line);
    }

    private static async Task<bool> IsHealthyAsync(HttpClient client, Uri endpoint, CancellationToken cancellationToken)
    {
        try
        {
            var health = await client.GetFromJsonAsync<HealthResponse>(endpoint, cancellationToken);
            return health is { Status: "ok", Service: "ambulance-analytics" };
        }
        catch (Exception exception) when (exception is HttpRequestException or System.Text.Json.JsonException ||
            exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private sealed record HealthResponse(string Status, string Service);
}
