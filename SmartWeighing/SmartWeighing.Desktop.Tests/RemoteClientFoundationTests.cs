using System.IO;
using System.Text.Json;
using SmartWeighing.Desktop.ClientConfig;
using SmartWeighing.Desktop.Data;
using SmartWeighing.Desktop.Security;

namespace SmartWeighing.Desktop.Tests;

public sealed class RemoteClientFoundationTests : IDisposable
{
    private readonly string _tempDir;

    public RemoteClientFoundationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "smartweighing-remote-4-1-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup locks on Windows.
        }
    }

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Assertion failed: {message}");
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Assertion failed ({message}): expected '{expected}', got '{actual}'");
    }

    public void DpapiTerminalSecretStore_RoundTripsOnWindows_AndNeverWritesPlaintextToDisk()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var secretPath = Path.Combine(_tempDir, "terminal-secret.dat");
        var configPath = Path.Combine(_tempDir, "terminal-client.json");
        const string terminalId = "term-legacy-pos01";
        const string plaintextSecret = "gwt_super_secret_token_value_1234567890";

        var store = new DpapiTerminalSecretStore(secretPath);
        store.SaveSecret(terminalId, plaintextSecret);

        AssertTrue(File.Exists(secretPath), "Encrypted secret file must exist.");
        var rawFile = File.ReadAllText(secretPath);
        AssertTrue(!rawFile.Contains(plaintextSecret, StringComparison.Ordinal), "Plaintext secret must NEVER appear in persisted secret file.");
        AssertTrue(rawFile.Contains("\"Scope\":\"CurrentUser\"", StringComparison.Ordinal), "Secret envelope must record CurrentUser DPAPI scope.");

        var loaded = store.LoadSecret(terminalId);
        AssertEqual(plaintextSecret, loaded, "DPAPI round trip must return exact terminal secret.");

        var cfg = new RemoteClientConfig
        {
            ServerUrl = "https://192.168.1.50:5443",
            TerminalId = terminalId,
            CertificatePinSha256 = "aa:bb:cc:dd:ee:ff:00:11:22:33:44:55:66:77:88:99:aa:bb:cc:dd:ee:ff:00:11:22:33:44:55:66:77:88:99",
        };
        cfg.Save(configPath);
        var cfgText = File.ReadAllText(configPath);
        AssertTrue(!cfgText.Contains(plaintextSecret, StringComparison.Ordinal), "Plaintext secret must NEVER appear in terminal-client.json.");
        AssertTrue(!cfgText.Contains("secret", StringComparison.OrdinalIgnoreCase), "Config JSON must not contain secret fields.");
    }

    public void DpapiTerminalSecretStore_HandlesMissingCorruptMismatchedAndEmptyCredentialsSafely()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var missingPath = Path.Combine(_tempDir, "missing-secret.dat");
        var missingStore = new DpapiTerminalSecretStore(missingPath);
        AssertTrue(!missingStore.TryLoadSecret(out var missingVal), "TryLoadSecret should return false when file is missing.");
        AssertTrue(missingVal is null, "Missing secret out value should be null.");

        var missingThrew = false;
        try { _ = missingStore.LoadSecret(); }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("TERMINAL_SECRET_MISSING:", StringComparison.Ordinal))
        {
            missingThrew = true;
        }
        AssertTrue(missingThrew, "LoadSecret should throw TERMINAL_SECRET_MISSING when missing.");

        var corruptPath = Path.Combine(_tempDir, "corrupt-secret.dat");
        File.WriteAllText(corruptPath, "{ not valid json");
        var corruptStore = new DpapiTerminalSecretStore(corruptPath);
        AssertTrue(!corruptStore.TryLoadSecret(out _), "TryLoadSecret should return false on corrupt JSON.");

        var badCipherPath = Path.Combine(_tempDir, "bad-cipher.dat");
        File.WriteAllText(badCipherPath, """{"Version":1,"Scope":"CurrentUser","TerminalId":"term-1","ProtectedSecretBase64":"AAAA"}""");
        var badCipherStore = new DpapiTerminalSecretStore(badCipherPath);
        var badCipherThrew = false;
        try { _ = badCipherStore.LoadSecret("term-1"); }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("TERMINAL_SECRET_UNAVAILABLE:", StringComparison.Ordinal))
        {
            badCipherThrew = true;
        }
        AssertTrue(badCipherThrew, "Corrupt DPAPI payload must fail with TERMINAL_SECRET_UNAVAILABLE.");

        // Mismatched terminalId check
        var validPath = Path.Combine(_tempDir, "valid-secret.dat");
        var validStore = new DpapiTerminalSecretStore(validPath);
        validStore.SaveSecret("term-pos-01", "gwt_abc");
        var mismatchThrew = false;
        try { _ = validStore.LoadSecret("term-pos-02"); }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("TERMINAL_SECRET_MISMATCH:", StringComparison.Ordinal))
        {
            mismatchThrew = true;
        }
        AssertTrue(mismatchThrew, "LoadSecret must reject mismatched terminalId.");
    }

    public void RemoteClientConfig_ValidatesUrlsCertificatePinAndRejectsSecretsInConfig()
    {
        // Missing config must throw REMOTE_CONFIG_MISSING (no silent local fallback)
        var missingCfgPath = Path.Combine(_tempDir, "does-not-exist.json");
        var missingThrew = false;
        try { _ = RemoteClientConfig.LoadRequired(missingCfgPath); }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("REMOTE_CONFIG_MISSING:", StringComparison.Ordinal))
        {
            missingThrew = true;
        }
        AssertTrue(missingThrew, "LoadRequired must fail rather than falling back to local mode.");

        // Reject non-loopback HTTP
        var httpNonLoopbackThrew = false;
        try
        {
            new RemoteClientConfig { ServerUrl = "http://192.168.1.50:5175", TerminalId = "term-1" }.Validate();
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("HTTPS_REQUIRED:", StringComparison.Ordinal))
        {
            httpNonLoopbackThrew = true;
        }
        AssertTrue(httpNonLoopbackThrew, "Non-loopback HTTP ServerUrl must be rejected.");

        // Reject non-loopback HTTPS without pin or AllowSystemCaTrust
        var noTrustThrew = false;
        try
        {
            new RemoteClientConfig { ServerUrl = "https://192.168.1.50:5443", TerminalId = "term-1" }.Validate();
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("TLS_TRUST_REQUIRED:", StringComparison.Ordinal))
        {
            noTrustThrew = true;
        }
        AssertTrue(noTrustThrew, "Non-loopback HTTPS without pin or AllowSystemCaTrust must be rejected.");

        // Reject malformed certificate pin
        var badPinThrew = false;
        try
        {
            new RemoteClientConfig
            {
                ServerUrl = "https://192.168.1.50:5443",
                TerminalId = "term-1",
                CertificatePinSha256 = "not-hex",
            }.Validate();
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("INVALID_CERTIFICATE_PIN:", StringComparison.Ordinal))
        {
            badPinThrew = true;
        }
        AssertTrue(badPinThrew, "Malformed certificate pin must be rejected.");

        // Reject JSON containing a secret property
        var secretCfgPath = Path.Combine(_tempDir, "bad-secret-cfg.json");
        File.WriteAllText(secretCfgPath, """{"serverUrl":"http://127.0.0.1:5175","terminalId":"term-1","terminalSecret":"gwt_oops"}""");
        var secretRejected = false;
        try { _ = RemoteClientConfig.LoadRequired(secretCfgPath); }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("INVALID_REMOTE_CONFIG:", StringComparison.Ordinal))
        {
            secretRejected = true;
        }
        AssertTrue(secretRejected, "Config loader must reject any secret property in terminal-client.json.");

        // Accept valid non-loopback HTTPS with normalized 64-hex pin
        var okCfgPath = Path.Combine(_tempDir, "ok-cfg.json");
        var validCfg = new RemoteClientConfig
        {
            ServerUrl = "https://192.168.1.50:5443/",
            TerminalId = "term-legacy-pos01",
            CertificatePinSha256 = "ab:cd:ef:01:23:45:67:89:ab:cd:ef:01:23:45:67:89:ab:cd:ef:01:23:45:67:89:ab:cd:ef:01:23:45:67:89",
        };
        validCfg.Save(okCfgPath);
        var reloaded = RemoteClientConfig.LoadRequired(okCfgPath);
        AssertEqual("https://192.168.1.50:5443", reloaded.ServerUrl, "Trailing slash normalized");
        AssertEqual("ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789", reloaded.CertificatePinSha256, "Pin normalized");
    }

    public void RemoteTerminalProvisioner_StoresOnlyValidatedConfigAndDpapiProtectedSecret()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var configPath = Path.Combine(_tempDir, "provisioned-terminal-client.json");
        var secretPath = Path.Combine(_tempDir, "provisioned-terminal-secret.dat");
        const string terminalSecret = "gwt_provisioned_secret_value_0123456789";
        var config = new RemoteClientConfig
        {
            ServerUrl = "https://pos-server.example.local:5443/",
            TerminalId = "POS-02",
            CertificatePinSha256 = "ab:cd:ef:01:23:45:67:89:ab:cd:ef:01:23:45:67:89:ab:cd:ef:01:23:45:67:89:ab:cd:ef:01:23:45:67:89",
        };

        RemoteTerminalProvisioner.Provision(config, terminalSecret, configPath, secretPath);

        var loadedConfig = RemoteClientConfig.LoadRequired(configPath);
        AssertEqual("https://pos-server.example.local:5443", loadedConfig.ServerUrl, "Provisioned server URL is normalized.");
        AssertEqual("POS-02", loadedConfig.TerminalId, "Provisioned terminal display ID is preserved.");
        AssertEqual(
            "ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789",
            loadedConfig.CertificatePinSha256,
            "Provisioned trust pin is normalized.");

        var rawConfig = File.ReadAllText(configPath);
        var rawSecret = File.ReadAllText(secretPath);
        AssertTrue(!rawConfig.Contains(terminalSecret, StringComparison.Ordinal), "Plaintext secret must not appear in client JSON.");
        AssertTrue(!rawSecret.Contains(terminalSecret, StringComparison.Ordinal), "Plaintext secret must not appear in the DPAPI envelope.");
        AssertTrue(rawSecret.Contains("\"Scope\":\"CurrentUser\"", StringComparison.Ordinal), "Secret must be protected for the current Windows user.");
        AssertEqual(terminalSecret, new DpapiTerminalSecretStore(secretPath).LoadSecret("POS-02"), "Provisioned secret can be read by the same Windows user.");
    }

    public void RemoteTerminalProvisioner_RejectsMalformedTrustAndMissingSecretBeforeWriting()
    {
        var configPath = Path.Combine(_tempDir, "must-not-be-created.json");
        var secretPath = Path.Combine(_tempDir, "must-not-be-created.dat");
        var invalidPinConfig = new RemoteClientConfig
        {
            ServerUrl = "https://pos-server.example.local:5443",
            TerminalId = "POS-02",
            CertificatePinSha256 = "not-a-sha256-pin",
        };

        var invalidPinRejected = false;
        try
        {
            RemoteTerminalProvisioner.Provision(invalidPinConfig, "one-time-secret", configPath, secretPath);
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("INVALID_CERTIFICATE_PIN:", StringComparison.Ordinal))
        {
            invalidPinRejected = true;
        }
        AssertTrue(invalidPinRejected, "Invalid certificate trust must be rejected before writing either file.");
        AssertTrue(!File.Exists(configPath) && !File.Exists(secretPath), "Invalid trust must not persist configuration or credentials.");

        var validLoopbackConfig = new RemoteClientConfig
        {
            ServerUrl = "http://127.0.0.1:5175",
            TerminalId = "POS-02",
        };
        var missingSecretRejected = false;
        try
        {
            RemoteTerminalProvisioner.Provision(validLoopbackConfig, " ", configPath, secretPath);
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("TERMINAL_SECRET_REQUIRED:", StringComparison.Ordinal))
        {
            missingSecretRejected = true;
        }
        AssertTrue(missingSecretRejected, "An empty terminal secret must be rejected.");
        AssertTrue(!File.Exists(configPath) && !File.Exists(secretPath), "A missing secret must not persist configuration or credentials.");
    }

    public void RemoteClientConfig_LoadRequiredRejectsMalformedJsonAndNestedSecretProperties()
    {
        var malformedPath = Path.Combine(_tempDir, "malformed-terminal-client.json");
        File.WriteAllText(malformedPath, "{");
        var malformedRejected = false;
        try { _ = RemoteClientConfig.LoadRequired(malformedPath); }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("INVALID_REMOTE_CONFIG:", StringComparison.Ordinal))
        {
            malformedRejected = true;
        }
        AssertTrue(malformedRejected, "Malformed JSON must fail closed.");

        var nestedSecretPath = Path.Combine(_tempDir, "nested-secret-terminal-client.json");
        File.WriteAllText(
            nestedSecretPath,
            """{"serverUrl":"http://127.0.0.1:5175","terminalId":"POS-02","metadata":{"terminalSecret":"must-not-be-accepted"}}""");
        var nestedSecretRejected = false;
        try { _ = RemoteClientConfig.LoadRequired(nestedSecretPath); }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("INVALID_REMOTE_CONFIG:", StringComparison.Ordinal))
        {
            nestedSecretRejected = true;
        }
        AssertTrue(nestedSecretRejected, "Nested plaintext secret properties must be rejected.");
    }

    public void RemoteTerminalProvisioner_DpapiStoreFailureDoesNotWriteConfiguration()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var configPath = Path.Combine(_tempDir, "store-failure-terminal-client.json");
        var secretPathIsDirectory = Path.Combine(_tempDir, "secret-path-is-a-directory");
        Directory.CreateDirectory(secretPathIsDirectory);
        var config = new RemoteClientConfig
        {
            ServerUrl = "http://127.0.0.1:5175",
            TerminalId = "POS-02",
        };

        var storeFailure = false;
        try
        {
            RemoteTerminalProvisioner.Provision(config, "one-time-secret", configPath, secretPathIsDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            storeFailure = true;
            AssertTrue(!ex.Message.Contains("one-time-secret", StringComparison.Ordinal), "Store errors must not expose the plaintext secret.");
        }

        AssertTrue(storeFailure, "A DPAPI store write failure must be surfaced.");
        AssertTrue(!File.Exists(configPath), "Configuration must not be written when DPAPI credential storage fails.");
    }

    public void DesktopBridgeRouter_ImplementsIBridgeRouter_PreservingLocalDispatchAsyncContract()
    {
        var dbPath = Path.Combine(_tempDir, "local-bridge.db");
        using var ctx = DatabaseInitializer.Initialize(new DatabaseOptions(dbPath));
        IBridgeRouter router = new DesktopBridgeRouter(ctx.Products, ctx.Purchases, ctx.Sales, ctx.Auth, ctx.Sessions);

        using var payloadDoc = JsonDocument.Parse("{}");
        var result = router.DispatchAsync("auth.status", payloadDoc.RootElement).GetAwaiter().GetResult();
        var json = JsonSerializer.Serialize(result);
        using var resDoc = JsonDocument.Parse(json);
        AssertTrue(resDoc.RootElement.GetProperty("needsBootstrap").GetBoolean(), "Local IBridgeRouter.DispatchAsync must preserve auth.status contract.");
        AssertTrue(!resDoc.RootElement.GetProperty("authenticated").GetBoolean(), "Unauthenticated status preserved.");
    }
}
