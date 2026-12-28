using Adminbot.Domain;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

/// <summary>Resolves persistent paths and configures the single Kestrel endpoint.</summary>
/// <remarks>Part of the single application entry point. No assembly scanning or second host is required.</remarks>
public partial class Program
{
    /// <summary>
    /// Configures Kestrel for HTTP or HTTPS based on <see cref="AppConfig"/>.
    /// </summary>
    /// <param name="builder">Web application builder whose Kestrel options are being configured.</param>
    /// <param name="appConfig">Application configuration containing port and certificate settings.</param>
    /// <remarks>Configures HTTP or the existing PFX/PEM listener. Does not open a socket until the host starts.</remarks>
    /// <example><code>ConfigureWebServer(builder, appConfig);</code></example>
    private static void ConfigureWebServer(WebApplicationBuilder builder, AppConfig appConfig)
    {
        builder.WebHost.ConfigureKestrel(options =>
        {
            if (!appConfig.HttpsEnabled)
            {
                var httpPort = appConfig.HttpPort > 0 ? appConfig.HttpPort : 80;
                options.ListenAnyIP(httpPort);
                Console.WriteLine($"[WebServer] HTTP enabled on port {httpPort}.");
                return;
            }

            var httpsPort = appConfig.HttpsPort > 0 ? appConfig.HttpsPort : 443;
            options.ListenAnyIP(httpsPort, listenOptions =>
            {
                var pfxPath = ResolveContentPath(builder.Environment.ContentRootPath, appConfig.HttpsCertificatePfxPath);
                if (!string.IsNullOrWhiteSpace(pfxPath))
                {
                    EnsureFileExists(pfxPath, "HTTPS PFX certificate");
                    listenOptions.UseHttps(pfxPath, appConfig.HttpsCertificatePassword);
                    Console.WriteLine($"[WebServer] HTTPS enabled on port {httpsPort} with PFX certificate.");
                    return;
                }

                var certPath = ResolveContentPath(builder.Environment.ContentRootPath, appConfig.HttpsCertificatePath);
                var keyPath = ResolveContentPath(builder.Environment.ContentRootPath, appConfig.HttpsCertificateKeyPath);
                EnsureFileExists(certPath, "HTTPS certificate");
                EnsureFileExists(keyPath, "HTTPS private key");

                var certificate = X509Certificate2.CreateFromPemFile(certPath, keyPath);
                EnsureCertificateAllowsServerAuthentication(certificate, certPath);
                listenOptions.UseHttps(certificate);
                Console.WriteLine($"[WebServer] HTTPS enabled on port {httpsPort} with PEM certificate for Cloudflare proxy.");
            });
        });
    }

    /// <summary>
    /// Resolves configured database paths, creates their directories, and gives <see cref="UserDbContext"/>
    /// its active <c>users.db</c> path.
    /// </summary>
    /// <param name="contentRootPath">Application content root used to resolve relative paths.</param>
    /// <param name="appConfig">Mutable application config object whose database paths are normalized.</param>
    /// <remarks>Creates only missing parent folders. Acquire the process lease before opening a connection.</remarks>
    /// <example><code>ConfigureDatabasePaths(root, appConfig);</code></example>
    private static void ConfigureDatabasePaths(string contentRootPath, AppConfig appConfig)
    {
        appConfig.UserDatabasePath = ResolveContentPath(contentRootPath, appConfig.UserDatabasePath) ??
                                     ResolveContentPath(contentRootPath, "./Data/users.db");
        appConfig.CredentialsDatabasePath = ResolveContentPath(contentRootPath, appConfig.CredentialsDatabasePath) ??
                                            ResolveContentPath(contentRootPath, "./Data/credentials.db");

        EnsureDirectoryForFile(appConfig.UserDatabasePath);
        EnsureDirectoryForFile(appConfig.CredentialsDatabasePath);

        UserDbContext.ConfigureDatabasePath(appConfig.UserDatabasePath);

        Console.WriteLine($"[Database] users.db path: {appConfig.UserDatabasePath}");
        Console.WriteLine($"[Database] credentials.db path: {appConfig.CredentialsDatabasePath}");
    }

    /// <summary>
    /// Builds a SQLite connection string with private cache, a five-second busy timeout, and the requested open mode.
    /// </summary>
    /// <param name="databasePath">Absolute database file path.</param>
    /// <param name="readWriteCreate">When true the database may be created; otherwise it must already exist.</param>
    /// <returns>SQLite connection string used by EF Core.</returns>
    /// <remarks>Both application databases use private-cache SQLite connections with a five-second busy timeout; WAL is initialized before receivers start.</remarks>
    /// <example><code>var connection = BuildSqliteConnectionString(credentialsPath, readWriteCreate: false);</code></example>
    private static string BuildSqliteConnectionString(string databasePath, bool readWriteCreate)
    {
        var builder = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = readWriteCreate
                ? Microsoft.Data.Sqlite.SqliteOpenMode.ReadWriteCreate
                : Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite,
            Cache = Microsoft.Data.Sqlite.SqliteCacheMode.Private,
            DefaultTimeout = 5
        };

        return builder.ToString();
    }

    /// <summary>
    /// Resolves a configured path relative to the application content root.
    /// </summary>
    /// <param name="contentRootPath">Base path for relative file paths.</param>
    /// <param name="configuredPath">Configured absolute or relative path.</param>
    /// <returns>Absolute path, or null when the configured path is empty.</returns>
    /// <remarks>Resolution does not create the file or require it to exist.</remarks>
    /// <example><code>var path = ResolveContentPath(root, "Data/users.db");</code></example>
    private static string ResolveContentPath(string contentRootPath, string configuredPath)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
            return null;

        return Path.IsPathRooted(configuredPath)
            ? configuredPath
            : Path.GetFullPath(Path.Combine(contentRootPath, configuredPath));
    }

    /// <summary>
    /// Verifies that a required file exists before Kestrel tries to use it.
    /// </summary>
    /// <param name="path">File path to check.</param>
    /// <param name="label">Human-readable file label used in the exception message.</param>
    /// <remarks>Presence alone does not establish certificate validity.</remarks>
    /// <example><code>EnsureFileExists(certPath, "HTTPS certificate");</code></example>
    private static void EnsureFileExists(string path, string label)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new FileNotFoundException($"{label} file was not found.", path);
    }

    /// <summary>
    /// Creates the parent directory for a configured file path when it does not already exist.
    /// </summary>
    /// <param name="path">File path whose directory should exist.</param>
    /// <remarks>Only used on resolved startup paths; no SQLite connection is created.</remarks>
    /// <example><code>EnsureDirectoryForFile(appConfig.CredentialsDatabasePath);</code></example>
    private static void EnsureDirectoryForFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);
    }

    /// <summary>
    /// Validates that a PEM/PFX certificate can be used by Kestrel for server TLS.
    /// </summary>
    /// <param name="certificate">Certificate loaded from configuration.</param>
    /// <param name="path">Certificate path used for diagnostics.</param>
    /// <exception cref="InvalidOperationException">Thrown when EKU only allows client authentication or lacks server authentication.</exception>
    /// <remarks>Applies to PEM server certificate selection before accepting connections.</remarks>
    /// <example><code>EnsureCertificateAllowsServerAuthentication(leaf, certificatePath);</code></example>
    private static void EnsureCertificateAllowsServerAuthentication(X509Certificate2 certificate, string path)
    {
        const string serverAuthenticationOid = "1.3.6.1.5.5.7.3.1";
        const string clientAuthenticationOid = "1.3.6.1.5.5.7.3.2";

        var ekuExtension = certificate.Extensions
            .OfType<X509EnhancedKeyUsageExtension>()
            .FirstOrDefault();

        if (ekuExtension == null)
            return;

        var usages = ekuExtension.EnhancedKeyUsages
            .Cast<Oid>()
            .Select(oid => oid.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToList();

        if (usages.Contains(serverAuthenticationOid))
            return;

        var usageList = string.Join(", ", usages);
        var hint = usages.Contains(clientAuthenticationOid)
            ? "This looks like a Cloudflare Authenticated Origin Pull client certificate, not a Cloudflare Origin Server certificate."
            : "The certificate does not allow TLS Web Server Authentication.";

        throw new InvalidOperationException(
            $"HTTPS certificate cannot be used by Kestrel as a server certificate. Path='{path}', EKU='{usageList}'. {hint} Create a Cloudflare Origin Server Certificate for '*.tofanservice.ir' and 'tofanservice.ir'.");
    }
}
