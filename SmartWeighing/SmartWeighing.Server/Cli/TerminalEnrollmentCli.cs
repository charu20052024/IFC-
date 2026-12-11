using SmartWeighing.Desktop.Data;

namespace SmartWeighing.Server.Cli;

/// <summary>
/// Interactive local CLI command for enrolling POS terminals on the server PC.
/// Authenticates strictly through AuthStore.AuthenticateWithPassword (preserving
/// PBKDF2 verification, lockout, and audit logs) and never accepts passwords via
/// command-line arguments.
/// </summary>
public static class TerminalEnrollmentCli
{
    public static int Run(
        string[] args,
        TextReader? input = null,
        TextWriter? output = null,
        TextWriter? error = null,
        Func<string>? passwordReader = null)
    {
        var reader = input ?? Console.In;
        var writer = output ?? Console.Out;
        var errWriter = error ?? Console.Error;

        if (output is null && Console.IsOutputRedirected)
        {
            errWriter.WriteLine("SECRET_OUTPUT_REDIRECTED:Terminal enrollment cannot print a one-time secret to redirected output.");
            return 2;
        }

        string? code = null;
        string? name = null;
        string? dbPath = null;
        var allowCreate = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.Equals(arg, "--password", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--password=", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "-p", StringComparison.OrdinalIgnoreCase))
            {
                errWriter.WriteLine("INVALID_CLI_ARGS: Passwords must never be passed as command-line arguments.");
                return 2;
            }
            if (string.Equals(arg, "--code", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                code = args[++i];
            }
            else if (string.Equals(arg, "--name", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                name = args[++i];
            }
            else if (string.Equals(arg, "--db-path", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                dbPath = args[++i];
            }
            else if (string.Equals(arg, "--allow-create", StringComparison.OrdinalIgnoreCase))
            {
                allowCreate = true;
            }
            else
            {
                errWriter.WriteLine($"Unknown or incomplete argument '{arg}'. Usage: enroll-terminal --code <POS-01> [--name <Display Name>] [--db-path <path>]");
                return 2;
            }
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            errWriter.WriteLine("INVALID_TERMINAL_CODE: --code is required (e.g., --code POS-01).");
            return 2;
        }

        try
        {
            var dbOpts = new DatabaseOptions(string.IsNullOrWhiteSpace(dbPath) ? null : dbPath);
            DatabasePreflight.VerifyExistingDatabaseIfRequired(dbOpts, allowCreate);
            using var ctx = DatabaseInitializer.Initialize(dbOpts);

            if (ctx.Auth.NeedsOwnerBootstrap())
            {
                errWriter.WriteLine("BOOTSTRAP_REQUIRED: No Owner account exists yet. Complete Owner Setup first.");
                return 1;
            }

            writer.Write("Owner username: ");
            var username = (reader.ReadLine() ?? string.Empty).Trim();
            writer.Write("Owner password: ");
            var password = passwordReader is not null
                ? passwordReader()
                : ReadMaskedPassword(reader);
            writer.WriteLine();

            var authAttempt = ctx.Auth.AuthenticateWithPassword(username, password);
            if (!authAttempt.Succeeded || authAttempt.User is null)
            {
                errWriter.WriteLine($"{authAttempt.Code}: {authAttempt.Message}");
                return 1;
            }

            if (!authAttempt.User.Roles.Contains("owner", StringComparer.Ordinal))
            {
                ctx.Auth.AppendAuditEvent(new AuditEventInput(
                    EventType: "terminal.enroll_denied",
                    Outcome: "denied",
                    ActorUserId: authAttempt.User.Id,
                    ActorUsername: authAttempt.User.Username,
                    TargetType: "terminal",
                    TargetId: code.Trim().ToUpperInvariant(),
                    DetailsJson: """{"reason":"owner_role_required"}"""));
                errWriter.WriteLine("OWNER_ROLE_REQUIRED: Only an active Owner account may enroll terminals via CLI.");
                return 1;
            }

            var enrolled = ctx.Terminals.EnrollTerminal(code, name, authAttempt.User.Id, authAttempt.User.Username);
            writer.WriteLine($"Terminal enrolled successfully.");
            writer.WriteLine($"Terminal ID: {enrolled.Terminal.Id}");
            writer.WriteLine($"Code:        {enrolled.Terminal.Code}");
            writer.WriteLine($"Name:        {enrolled.Terminal.Name}");
            writer.WriteLine($"Secret:      {enrolled.Secret}");
            writer.WriteLine("Save this secret now. It will NOT be displayed again.");
            return 0;
        }
        catch (Exception ex)
        {
            errWriter.WriteLine(ex.Message);
            return 1;
        }
    }

    private static string ReadMaskedPassword(TextReader fallbackReader)
    {
        if (Console.IsInputRedirected)
            return fallbackReader.ReadLine() ?? string.Empty;

        var chars = new List<char>();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
                break;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (chars.Count > 0) chars.RemoveAt(chars.Count - 1);
                continue;
            }
            if (!char.IsControl(key.KeyChar))
                chars.Add(key.KeyChar);
        }
        return new string(chars.ToArray());
    }
}
