# Remote terminal provisioning

This runbook configures an already-enrolled Windows terminal for the existing WPF remote mode. It does not enroll terminals, promote databases, or enable remote mode by itself.

The multi-terminal topology is one server owning its local authoritative database and authenticated terminals connecting over HTTPS. Do not put the server's SQLite database on a network share. This follows the topology in [the product blueprint, §3.1](../Growth_Enzyme_Weighing_Scale_Product_Blueprint.md#31-offline-data-topology) and the multi-terminal implementation recorded in [PROJECT_PROGRESS.md, Sections 37–45](../PROJECT_PROGRESS.md).

## Host PC preparation

Perform these steps only under the server's separately approved deployment and database-change procedure. No real host, database, or terminal enrollment was changed while preparing this runbook.

1. Install and start the server on the host PC using its intended local database. For LAN access, bind to the host's intended LAN address, enable HTTPS, and configure a PFX whose certificate is valid for the DNS name or IP address clients will use.
2. Keep the PFX password outside `appsettings.json`; use the server's configured `SMARTWEIGHING_TLS_PFX_PASSWORD` environment variable. Limit inbound HTTPS firewall access to the intended private network.
3. Before allowing non-loopback access, set `RequireTerminalEnrollment=true` and `RequireVersionOnUpdates=true`. The server validates these requirements. Use the existing Owner-authenticated enrollment command from an interactive host console:

   ```text
   SmartWeighing.Server.exe enroll-terminal --code POS-02 --name POS-02
   ```

   The command prompts for the Owner password without echoing it and prints the generated terminal secret once. `--code` and `--name` are non-secret values; never pass a secret or password as a command-line argument. Do not redirect the command's output or run it under console transcription/session recording. The CLI refuses redirected output to avoid accidentally writing the one-time secret into a file or log.
4. Record the displayed **Code** (for example `POS-02`) and use that value as the client's terminal display ID. The separate permanent terminal database ID is not the value for `terminal-client.json`. Deliver the one-time secret directly to the intended operator over an approved secure channel; the recommended in-person process is to type it into the client's password field without copying it to a file, clipboard, transcript, or chat.

## Client PC setup

1. Verify the server URL and certificate independently before provisioning. Use `https://` and a host name/IP present in the certificate's Subject Alternative Name (SAN). Certificate pinning does not override hostname or certificate-validity checks.
2. Choose exactly the appropriate trust approach in the provisioning window:
   - **SHA-256 pin:** verify the leaf certificate fingerprint over a separate trusted channel, then enter it. This supports a self-signed/private-CA chain only when the pin, hostname, and validity checks pass.
   - **Windows system CA:** install/configure the issuing CA in the appropriate Windows certificate store through the organization's certificate process, then select system CA trust. The server certificate must chain to Windows trust and match the URL hostname.
3. Run `SmartWeighing.Desktop.exe --provision-remote-terminal`. This opens the local setup window; the command-line argument contains no credentials. Enter the HTTPS server URL, the enrollment **Code**, the selected trust configuration, and the one-time terminal secret in the password field.
4. The window writes non-secret settings to `%LOCALAPPDATA%\SmartWeighing\terminal-client.json` and stores the secret only through `DpapiTerminalSecretStore` in `%LOCALAPPDATA%\SmartWeighing\terminal-secret.dat`, protected with Windows DPAPI `CurrentUser` scope. Do not copy the `.dat` file to another PC or Windows user; DPAPI credentials are intentionally not portable.
5. Explicitly set `SMARTWEIGHING_MODE=remote` for the Windows user (for example through Windows Environment Variables or `[Environment]::SetEnvironmentVariable("SMARTWEIGHING_MODE", "remote", "User")`), then start a new desktop process. Creating the configuration does not select or enable remote mode.
6. On startup, the desktop validates the JSON, trust settings, terminal ID, and DPAPI secret, then checks server authentication-status availability before navigating to the bundled UI. The login/Owner bootstrap screen remains available without an existing user session. Invalid configuration, missing or mismatched credentials, TLS failure, or server outage fails closed; the app does not fall back to local mode or local business data.

The non-secret JSON format is:

```json
{
  "serverUrl": "https://pos-server.example.local:5443",
  "terminalId": "POS-02",
  "certificatePinSha256": null,
  "allowSystemCaTrust": true
}
```

For pin mode, set `certificatePinSha256` to the verified 64-hex SHA-256 leaf fingerprint and set `allowSystemCaTrust` to `false`. Never add a terminal secret to this JSON. The loader rejects secret-named properties (including nested properties) and unknown configuration fields.

## Secret rotation and recovery

The existing authenticated `POST /api/terminals/{id}/rotate-secret` operation returns a replacement secret once and invalidates that terminal's active sessions. Repeat the client provisioning flow with the replacement secret. Do not rotate credentials as part of routine startup or automatically retry transactions. If a secret is lost, use the authorized Owner rotation workflow; the previous secret cannot be recovered from DPAPI by another Windows user or PC.

## Manual verification still required

- Verify the actual host DNS/IP, firewall scope, HTTPS certificate chain/SAN, and chosen trust method on the intended LAN.
- Perform Owner-authorized enrollment and verify the one-time secret is not captured by shell transcription, output redirection, or other logging.
- Provision a disposable second Windows user/PC, confirm the DPAPI secret cannot be moved to another user, and verify remote login/bootstrap and one authenticated read.
- Simulate invalid pin, expired/mismatched server certificate, missing/undecryptable secret, and server outage; confirm every case fails closed with no local database fallback.

The automated Slice 5 integration test uses two distinct terminal identities and DPAPI-backed clients over pinned HTTPS against one isolated temporary database. It covers shared product/inventory changes, stale versions, purchases, invoice sequencing, per-terminal shifts, idempotency, controlled last-stock contention, outage failure, and restart persistence; the Windows suite result is **108 passed, 0 failed**. The server binds to loopback in this automated test, so it does not verify LAN routing, firewall rules, host-name resolution, certificate installation on another PC, or two physical computers operating concurrently.

These deployment/manual acceptance steps were not performed during this implementation. Existing elevated variance-approval behavior may permit privileged shift mutation across terminal ownership; the integration test verifies isolation for cashier sessions and does not change this policy.
