#nullable enable

using Adminbot.Domain;
using Adminbot.Services;
using Adminbot.Services.Telemetry;

namespace Adminbot.Hosting;

/// <summary>Routes offline commands before a web server, logger, worker or Telegram receiver can start.</summary>
internal static class HostCommands
{
    /// <summary>Runs at most one explicit administrative operation or permits normal host construction.</summary>
    /// <param name="args">Exact process arguments. Never log private filenames, credentials or command payloads.</param>
    /// <returns>Exit code for an offline command, or null for serving and the read-only release preflight.</returns>
    /// <remarks>Migration checks use fresh files or disposable copies. Configuration export/activation and explicit
    /// receipt recovery retain their existing opt-in side effects. No implicit retries or receiver startup.</remarks>
    /// <example><code>var result = await HostCommands.TryRunAsync(["--migration-check"]);</code></example>
    public static async Task<int?> TryRunAsync(string[] args)
    {
        if (args.Any(arg => arg.StartsWith("--configuration-", StringComparison.Ordinal)))
        {
            try
            {
                var root = Directory.GetCurrentDirectory();
                switch (args)
                {
                    case ["--configuration-schema", var module]:
                        Console.WriteLine(ConfigurationSchema.Create(module).ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                        return 0;
                    case ["--configuration-export"]: ConfigurationTransfer.Export(root); break;
                    case ["--configuration-compare"]: ConfigurationTransfer.Verify(root, activate: false); break;
                    case ["--configuration-activate"]: ConfigurationTransfer.Verify(root, activate: true); break;
                    case ["--configuration-check"]:
                        using (new ApplicationConfigurationSource(root).LoadValidated(watch: false)) { }
                        break;
                    default: throw new ArgumentException("Unknown configuration operation.");
                }
                Console.WriteLine("Configuration operation succeeded.");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Configuration operation rejected. ErrorType={ex.GetType().Name}");
                return 1;
            }
            return 0;
        }
        if (args is ["--release-info"])
        {
            Console.WriteLine(ReleaseReadiness.Identity());
            return 0;
        }
        if (args.Any(arg => arg.StartsWith("--release-", StringComparison.Ordinal)) && args is not ["--release-preflight"])
            return 1;

        Console.WriteLine($"[Build] Version={BuildInfo.ProductVersion} Build={BuildInfo.Number}");
        Console.WriteLine($"[Build] Commit={BuildInfo.Commit}");
        Console.WriteLine($"[Build] Configuration={BuildInfo.Configuration}");
        if (MigrationPreflight.IsRequested(args))
            return await MigrationPreflight.RunAsync(args, Console.Out, CancellationToken.None);
        if (TenantCardReceiptRecoveryCli.IsRequested(args))
            return await TenantCardReceiptRecoveryCli.RunAsync(args, Console.Out, CancellationToken.None);
        if (LatencyTelemetryReportCli.IsRequested(args))
            return await LatencyTelemetryReportCli.RunAsync(args, Console.Out, CancellationToken.None);
        if (LatencyTelemetryBenchmarkCli.IsRequested(args))
            return await LatencyTelemetryBenchmarkCli.RunAsync(args, Console.Out, CancellationToken.None);

        // Misplaced migration-copy arguments must never fall through to live startup.
        return args.Any(arg => arg.StartsWith("--migration-", StringComparison.Ordinal) ||
            arg is "--users-source" or "--credentials-source") ? 1 : null;
    }
}
