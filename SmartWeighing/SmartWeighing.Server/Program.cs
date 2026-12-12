using System.Net;
using SmartWeighing.Desktop.Data;
using SmartWeighing.Server.Cli;
using SmartWeighing.Server.Endpoints;
using SmartWeighing.Server.Security;

namespace SmartWeighing.Server;

/// <summary>
/// Standalone ASP.NET Core server host for SmartWeighing.
/// Owns one local SQLite database via SmartWeighing.Core.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "enroll-terminal", StringComparison.OrdinalIgnoreCase))
        {
            return TerminalEnrollmentCli.Run(args[1..]);
        }

        var app = BuildServerApp(args: args);
        app.Run();
        return 0;
    }

    public static WebApplication BuildServerApp(
        ServerOptions? optionsOverride = null,
        string[]? args = null,
        bool configureKestrel = true)
    {
        var builder = WebApplication.CreateBuilder(args ?? []);

        var options = optionsOverride ?? LoadOptions(builder.Configuration);
        options.Validate();

        var dbOptions = options.ToDatabaseOptions();
        DatabasePreflight.VerifyExistingDatabaseIfRequired(dbOptions, options.AllowCreateDatabase);

        var dbContext = DatabaseInitializer.Initialize(dbOptions);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(dbContext);
        builder.Services.AddSingleton(new TerminalAuthRateLimiter());

        if (configureKestrel)
        {
            builder.WebHost.ConfigureKestrel(kestrel =>
            {
                var listenIp = IPAddress.TryParse(options.ListenHost.Trim(), out var parsedIp)
                    ? parsedIp
                    : IPAddress.Any;

                if (options.UseHttps)
                {
                    var certPassword = options.ResolveCertificatePassword();
                    kestrel.Listen(listenIp, options.HttpsPort, listen =>
                    {
                        listen.UseHttps(options.CertificatePath!.Trim(), certPassword);
                    });
                }
                else
                {
                    kestrel.Listen(IPAddress.Loopback, options.HttpPort);
                }
            });
        }

        var app = builder.Build();
        app.Lifetime.ApplicationStopping.Register(() => dbContext.Dispose());

        app.UseMiddleware<HostAndOriginMiddleware>(options);

        app.MapAuthEndpoints();
        app.MapTerminalEndpoints();
        app.MapProductEndpoints();
        app.MapPurchaseEndpoints();
        app.MapInventoryEndpoints();
        app.MapPosEndpoints();
        app.MapDashboardEndpoints();
        app.MapReportsEndpoints();

        return app;
    }

    private static ServerOptions LoadOptions(IConfiguration config)
    {
        var section = config.GetSection("Server");
        return new ServerOptions
        {
            ListenHost = section["ListenHost"] ?? "127.0.0.1",
            HttpPort = int.TryParse(section["HttpPort"], out var httpPort) ? httpPort : ServerOptions.DefaultHttpPort,
            HttpsPort = int.TryParse(section["HttpsPort"], out var httpsPort) ? httpsPort : ServerOptions.DefaultHttpsPort,
            UseHttps = bool.TryParse(section["UseHttps"], out var useHttps) && useHttps,
            CertificatePath = section["CertificatePath"],
            CertificatePasswordEnvVar = section["CertificatePasswordEnvVar"] ?? ServerOptions.DefaultCertificatePasswordEnvVar,
            CertificatePassword = section["CertificatePassword"],
            DatabasePath = section["DatabasePath"],
            AllowCreateDatabase = bool.TryParse(section["AllowCreateDatabase"], out var allowCreate) && allowCreate,
            RequireTerminalEnrollment = bool.TryParse(section["RequireTerminalEnrollment"], out var reqTerm) && reqTerm,
            RequireVersionOnUpdates = bool.TryParse(section["RequireVersionOnUpdates"], out var reqVer) && reqVer,
            AllowedHosts = section.GetSection("AllowedHosts").Get<string[]>() ?? [],
            AllowedOrigins = section.GetSection("AllowedOrigins").Get<string[]>() ??
            [
                "http://localhost:5173",
                "http://127.0.0.1:5173",
                "http://[::1]:5173",
            ],
        };
    }
}
