// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Buffers;
using System.CommandLine;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

using idunno.AtProto;
using idunno.AtProto.Labels;
using idunno.Bluesky.Labeler.Identity;
using idunno.Bluesky.Labeler.Moderation;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace idunno.Bluesky.Labeler.Cli;

internal static partial class Program
{
    /// <summary>Creates a local browser wizard for preparing labeler deployment configuration.</summary>
    private static Command CreateSetupCommand()
    {
        Command command = new("setup", "Prepare a labeler deployment in a local browser.");
        command.SetAction((_, cancellationToken) => SetupWizard.RunAsync(cancellationToken));
        return command;
    }

    /// <summary>Runs the one-time local wizard without exposing its listener beyond loopback.</summary>
    internal static class SetupWizard
    {
        private const int MaximumRequestBytes = 64 * 1024;
        private const int MaximumLabels = 20;
        private const int MaximumDescriptionLength = 1000;

        /// <summary>Starts a loopback-only web application and opens its one-use setup page.</summary>
        internal static async Task<int> RunAsync(CancellationToken cancellationToken)
        {
            byte[] tokenBytes = RandomNumberGenerator.GetBytes(32);
            string token = Convert.ToHexString(tokenBytes);
            CryptographicOperations.ZeroMemory(tokenBytes);
            TaskCompletionSource completed = new(TaskCreationOptions.RunContinuationsAsynchronously);

            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.Limits.MaxRequestBodySize = MaximumRequestBytes;
                options.Listen(IPAddress.Loopback, 0);
            });

            WebApplication app = builder.Build();
            await using ConfiguredAsyncDisposable appDisposal = app.ConfigureAwait(false);
            app.MapGet("/{routeToken}", (HttpContext context, string routeToken) =>
            {
                if (!IsLocalRequest(context, token, routeToken))
                {
                    return Results.NotFound();
                }

                return Results.Content(RenderForm(token), "text/html; charset=utf-8");
            });
            app.MapPost("/{routeToken}", async (HttpContext context, string routeToken) =>
            {
                if (!IsLocalRequest(context, token, routeToken) ||
                    !string.Equals(context.Request.Headers.Origin, GetOrigin(context), StringComparison.Ordinal))
                {
                    return Results.NotFound();
                }

                IFormCollection form = await context.Request.ReadFormAsync(cancellationToken).ConfigureAwait(false);
                if (!string.Equals(form["token"], token, StringComparison.Ordinal))
                {
                    return Results.NotFound();
                }

                if (!TryCreateSettings(form, out SetupSettings? settings, out string? error))
                {
                    return Results.Content(RenderForm(token, error), "text/html; charset=utf-8", statusCode: StatusCodes.Status400BadRequest);
                }

                string result = RenderSettings(settings!);
                context.Response.ContentType = "text/html; charset=utf-8";
                await context.Response.WriteAsync(result, cancellationToken).ConfigureAwait(false);
                await context.Response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
                completed.TrySetResult();
                return Results.Empty;
            });

            await app.StartAsync(cancellationToken).ConfigureAwait(false);
            string address = app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
                .Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()?
                .Addresses.SingleOrDefault()
                ?? throw new InvalidOperationException("The local setup server did not publish its loopback address.");
            Uri page = new($"{address.TrimEnd('/')}/{token}");
            Console.WriteLine($"Labeler setup is available on this computer: {page}");
            await Console.Error.WriteLineAsync("Keep this window open while you copy the settings. Press Ctrl+C to cancel.")
                .ConfigureAwait(false);
            OpenBrowser(page);

            await completed.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            await app.StopAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }

        /// <summary>Checks the request's loopback peer and one-use path token.</summary>
        private static bool IsLocalRequest(HttpContext context, string token, string routeToken) =>
            context.Connection.RemoteIpAddress is IPAddress address &&
            IPAddress.IsLoopback(address) &&
            string.Equals(routeToken, token, StringComparison.Ordinal) &&
            string.Equals(context.Request.Path.Value, $"/{token}", StringComparison.Ordinal);

        /// <summary>Returns the request origin used to reject cross-origin form submissions.</summary>
        private static string GetOrigin(HttpContext context) =>
            $"{context.Request.Scheme}://{context.Request.Host.Value}";

        /// <summary>Opens the local page through the platform browser handler when one is available.</summary>
        private static void OpenBrowser(Uri page)
        {
            try
            {
                Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                Console.Error.WriteLine("A browser could not be opened automatically. Open the local URL printed above.");
            }
        }

        /// <summary>
        /// Converts the certificate file the browser uploaded, as base64 of its raw bytes, into the single-line base64 DER form
        /// the host accepts, so it can be written to an environment variable or <c>.env</c> file without line breaks.
        /// </summary>
        /// <param name="uploaded">The base64-encoded contents of a PEM or DER certificate file.</param>
        /// <param name="certificate">The base64 DER certificate, when the file contains a certificate.</param>
        /// <returns><see langword="true"/> when the file contains a PEM or DER certificate.</returns>
        internal static bool TryReadCertificateAuthority(string uploaded, [NotNullWhen(true)] out string? certificate)
        {
            certificate = null;
            byte[] contents;
            try
            {
                contents = Convert.FromBase64String(uploaded);
            }
            catch (FormatException)
            {
                return false;
            }

            try
            {
                using X509Certificate2 parsed = contents.AsSpan().IndexOf("-----BEGIN CERTIFICATE-----"u8) >= 0
                    ? X509Certificate2.CreateFromPem(Encoding.ASCII.GetString(contents))
                    : X509CertificateLoader.LoadCertificate(contents);
                certificate = Convert.ToBase64String(parsed.RawData);
                return true;
            }
            catch (CryptographicException)
            {
                return false;
            }
        }

        /// <summary>Determines whether an account identifier entered in the wizard names the labeler account, by handle or issuer DID.</summary>
        /// <param name="labelerAccount">The labeler account's handle.</param>
        /// <param name="issuer">The labeler's issuer DID.</param>
        /// <param name="identifier">The handle or DID entered for a team account.</param>
        /// <returns><see langword="true"/> when the identifier is the labeler account.</returns>
        internal static bool IsLabelerAccount(Handle labelerAccount, Did issuer, string identifier) =>
            string.Equals(identifier, labelerAccount.ToString(), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(identifier, issuer.Value, StringComparison.Ordinal);

        /// <summary>Validates inputs and builds only the environment settings selected for this deployment.</summary>
        private static bool TryCreateSettings(
            IFormCollection form,
            out SetupSettings? settings,
            out string? error)
        {
            settings = null;
            error = null;

            string issuerText = form["issuerDid"].ToString().Trim();
            string accountHandle = form["labelerAccount"].ToString().Trim().TrimStart('@');
            string administrator = form["administrator"].ToString().Trim().TrimStart('@');
            string issuingAccount = form["issuingAccount"].ToString().Trim().TrimStart('@');
            string endpointText = form["endpoint"].ToString().Trim();
            string provider = form["provider"].ToString();
            string connectionString = form["connectionString"].ToString().Trim();
            string certificateText = form["databaseCa"].ToString().Trim();

            if (!Did.TryParse(issuerText, out Did? issuer) ||
                !AtIdentifier.TryParse(administrator, out AtIdentifier? administratorIdentifier) ||
                !AtIdentifier.TryParse(issuingAccount, out AtIdentifier? issuingIdentifier) ||
                !Handle.TryParse(accountHandle, out Handle? parsedHandle) ||
                !Uri.TryCreate(endpointText, UriKind.Absolute, out Uri? endpoint) ||
                endpoint.Scheme != Uri.UriSchemeHttps ||
                string.IsNullOrEmpty(endpoint.Host) ||
                !string.IsNullOrEmpty(endpoint.UserInfo) ||
                endpoint.AbsolutePath is not ("" or "/") ||
                !string.IsNullOrEmpty(endpoint.Query) ||
                !string.IsNullOrEmpty(endpoint.Fragment) ||
                provider is not ("sqlite" or "postgresql" or "mysql") ||
                string.IsNullOrWhiteSpace(connectionString) ||
                connectionString.Any(char.IsControl))
            {
                error = "Check the issuer DID, account identifiers, HTTPS origin, database choice and connection string.";
                return false;
            }

            if (!TryReadLabels(form, out List<SetupLabel>? labels, out error))
            {
                return false;
            }

            string declaration = CreateLabelerDeclaration(labels!, DateTimeOffset.UtcNow);

            if (provider == "sqlite" && !string.IsNullOrEmpty(certificateText))
            {
                error = "SQLite does not use a database CA certificate.";
                return false;
            }

            string? certificateAuthority = null;
            if (!string.IsNullOrEmpty(certificateText) && !TryReadCertificateAuthority(certificateText, out certificateAuthority))
            {
                error = "The database CA certificate must be a single PEM or DER certificate file.";
                return false;
            }

            using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
            string keyId = $"labeler-{Guid.NewGuid():N}"[..20];
            byte[] privatePem = Encoding.UTF8.GetBytes(key.ExportPkcs8PrivateKeyPem());
            string privateKeyBase64;
            try
            {
                privateKeyBase64 = Convert.ToBase64String(privatePem);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(privatePem);
            }

            List<EnvironmentSetting> values =
            [
                new("Labeler__IssuerDid", issuer.Value, false),
                new("Labeler__PublicEndpoint", endpoint.GetLeftPart(UriPartial.Authority), false),
                new("Labeler__AdministrationAudience", $"{issuer.Value}#labeler_admin", false),
                new("Labeler__BootstrapAdministrator", administratorIdentifier.ToString(), false),
                new("Labeler__IssuingAccount", issuingIdentifier.ToString(), false),
                new("Labeler__DatabaseProvider", provider, false),
                new("Labeler__ConnectionString", connectionString, provider != "sqlite"),
                new("Labeler__DeclaredLabels", string.Join(',', labels!.Select(label => label.Value)), false),
                new("Labeler__AllowAccountLabels", form["allowAccounts"] == "on" ? "true" : "false", false),
                new("Labeler__AllowRecordLabels", form["allowRecords"] == "on" ? "true" : "false", false),
                new("Labeler__InitialSigningKeyId", keyId, false),
                new("Labeler__SigningKeys__0__Id", keyId, false),
                new("Labeler__SigningKeys__0__PrivateKeyBase64", privateKeyBase64, true)
            ];

            if (certificateAuthority is not null)
            {
                values.Add(new("Labeler__DatabaseCaCertificate", certificateAuthority, false));
            }

            values.Add(new(
                "Labeler__DataProtection__Certificate",
                CreateDataProtectionCertificate(),
                true));

            bool botIssuance = form["botIssuance"] == "on";
            bool remoteAdministration = form["remoteAdministration"] == "on";
            if (botIssuance)
            {
                values.Add(new("LabelerAdministration__IssuanceMode", "Enabled", false));
            }

            if (remoteAdministration)
            {
                values.Add(new("LabelerAdministration__RemoteMode", "Enabled", false));
                if (!botIssuance)
                {
                    // Issuance follows remote administration unless it's configured separately.
                    values.Add(new("LabelerAdministration__IssuanceMode", "Disabled", false));
                }
            }

            settings = new(
                Issuer: issuer,
                LabelerAccount: parsedHandle,
                Endpoint: endpoint,
                PublicKey: key.ExportPublicKeyMultibase(),
                DidWebSnippet: issuer.Value.StartsWith("did:web:", StringComparison.Ordinal)
                    ? LabelerIdentityDocument.CreateDidWebSnippet(issuer, key, endpoint)
                    : null,
                PlcCommand: issuer.Value.StartsWith("did:plc:", StringComparison.Ordinal)
                    ? $"labeler-admin rotation publish-plc --account-handle {parsedHandle} --oauth-client-id {new Uri(endpoint, "/native-client-metadata.json")} --public-key {key.ExportPublicKeyMultibase()} --endpoint {endpoint.GetLeftPart(UriPartial.Authority)}"
                    : null,
                Declaration: declaration,
                DeclarationCommand: $"labeler-admin declaration publish --account-handle {parsedHandle} --oauth-client-id {new Uri(endpoint, "/native-client-metadata.json")} --file labeler-declaration.json",
                Provider: provider,
                Administrator: administratorIdentifier.ToString(),
                IssuingAccount: issuingIdentifier.ToString(),
                BotIssuance: botIssuance,
                RemoteAdministration: remoteAdministration,
                Values: values);
            return true;
        }

        /// <summary>Reads the submitted label rows and validates them against the lexicon's custom-label rules.</summary>
        /// <remarks><para>Every label receives a custom definition, so values must be lowercase ASCII letters or hyphens.</para></remarks>
        private static bool TryReadLabels(IFormCollection form, out List<SetupLabel>? labels, out string? error)
        {
            labels = null;
            string?[] values = [.. form["labelValue"]];
            string?[] names = [.. form["labelName"]];
            string?[] descriptions = [.. form["labelDescription"]];
            string?[] defaults = [.. form["labelDefault"]];
            string?[] severities = [.. form["labelSeverity"]];
            string?[] blurs = [.. form["labelBlurs"]];
            if (values.Length is 0 or > MaximumLabels ||
                names.Length != values.Length ||
                descriptions.Length != values.Length ||
                defaults.Length != values.Length ||
                severities.Length != values.Length ||
                blurs.Length != values.Length)
            {
                error = $"Define between 1 and {MaximumLabels} labels, each with a value, name, description, default setting, severity and blurs.";
                return false;
            }

            List<SetupLabel> result = [];
            HashSet<string> unique = [with(StringComparer.Ordinal)];
            for (int index = 0; index < values.Length; index++)
            {
                string value = values[index]?.Trim() ?? string.Empty;
                string name = names[index]?.Trim() ?? string.Empty;
                string description = descriptions[index]?.Trim() ?? string.Empty;
                string defaultSetting = defaults[index] ?? string.Empty;
                if (value.Length is 0 or > 100 || value.Any(character => character is not (>= 'a' and <= 'z') and not '-'))
                {
                    error = "Label values must be 1 to 100 lowercase letters (a-z) or hyphens.";
                    return false;
                }

                if (!unique.Add(value))
                {
                    error = $"The label value '{value}' is used more than once. Each label value must be unique within this labeler.";
                    return false;
                }

                if (name.Length == 0 || name.GetGraphemeLength() > 64 || name.Any(char.IsControl))
                {
                    error = $"Give the label '{value}' a name of up to 64 characters.";
                    return false;
                }

                if (description.Length == 0 || description.GetGraphemeLength() > MaximumDescriptionLength)
                {
                    error = $"Give the label '{value}' a description of up to {MaximumDescriptionLength} characters.";
                    return false;
                }

                if (defaultSetting is not ("warn" or "hide" or "ignore"))
                {
                    error = $"Choose Warn, Hide or Ignore for the label '{value}'.";
                    return false;
                }

                string severity = severities[index] ?? string.Empty;
                string blur = blurs[index] ?? string.Empty;
                if (severity is not ("alert" or "inform" or "none") || blur is not ("content" or "media" or "none"))
                {
                    error = $"Choose a valid severity and blurs setting for the label '{value}'.";
                    return false;
                }

                result.Add(new(value, name, description, defaultSetting, severity, blur));
            }

            labels = result;
            error = null;
            return true;
        }

        /// <summary>Creates an <c>app.bsky.labeler.service</c> declaration with an English definition for each label.</summary>
        /// <param name="labels">The validated labels to declare.</param>
        /// <param name="createdAt">The declaration creation time.</param>
        /// <returns>The indented declaration JSON.</returns>
        /// <exception cref="ArgumentException">The declaration does not satisfy Xenon's policy declaration rules.</exception>
        /// <remarks>
        /// <para>The declaration offers no report subjects, because the canonical host accepts reports only with Xenon moderation.</para>
        /// <para>The result is validated with the same rules Xenon applies, so it can also be used as a Xenon policy declaration.</para>
        /// </remarks>
        internal static string CreateLabelerDeclaration(IReadOnlyList<SetupLabel> labels, DateTimeOffset createdAt)
        {
            ArrayBufferWriter<byte> buffer = new();
            using (Utf8JsonWriter writer = new(buffer, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteString("$type", "app.bsky.labeler.service");
                writer.WriteString("createdAt", createdAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
                writer.WriteStartObject("policies");
                writer.WriteStartArray("labelValues");
                foreach (SetupLabel label in labels)
                {
                    writer.WriteStringValue(label.Value);
                }

                writer.WriteEndArray();
                writer.WriteStartArray("labelValueDefinitions");
                foreach (SetupLabel label in labels)
                {
                    writer.WriteStartObject();
                    writer.WriteString("identifier", label.Value);
                    writer.WriteString("severity", label.Severity);
                    writer.WriteString("blurs", label.Blurs);
                    writer.WriteString("defaultSetting", label.DefaultSetting);
                    writer.WriteBoolean("adultOnly", false);
                    writer.WriteStartArray("locales");
                    writer.WriteStartObject();
                    writer.WriteString("lang", "en");
                    writer.WriteString("name", label.Name);
                    writer.WriteString("description", label.Description);
                    writer.WriteEndObject();
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
                writer.WriteStartArray("subjectTypes");
                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            string json = Encoding.UTF8.GetString(buffer.WrittenSpan);
            using JsonDocument document = JsonDocument.Parse(json);
            _ = new LabelPolicyDefinition(
                version: "setup",
                declaration: document.RootElement,
                allowAccounts: false,
                allowRecords: false,
                rules: "Initial labeler setup.");
            return json;
        }

        /// <summary>Creates a secret, self-signed RSA certificate bundle for encrypting persisted Data Protection keys.</summary>
        internal static string CreateDataProtectionCertificate()
        {
            using RSA rsa = RSA.Create(2048);
            CertificateRequest request = new(
                "CN=idunno.Bluesky.Labeler.DataProtection",
                rsa,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            using X509Certificate2 certificate = request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(10));
            byte[] bundle = certificate.Export(X509ContentType.Pkcs12);
            try
            {
                return Convert.ToBase64String(bundle);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bundle);
            }
        }

        /// <summary>Renders the short, provider-neutral setup form with values held only in process memory.</summary>
        private static string RenderForm(string token, string? error = null) =>
            $$"""
              <!doctype html>
              <html lang="en">
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width,initial-scale=1">
              <meta name="referrer" content="same-origin">
              <title>Labeler setup</title>
              <style>
              body{font:16px system-ui;max-width:760px;margin:2rem auto;padding:0 1rem;color:#24292f}
              label{display:block;margin:1rem 0 .25rem;font-weight:600}input,textarea,select{box-sizing:border-box;width:100%;padding:.6rem;border:1px solid #8c959f;border-radius:6px}
              label.check{display:flex;align-items:baseline;gap:.5rem}input[type=checkbox]{width:auto;margin:0;flex:none}
              fieldset>label:first-of-type{margin-top:0}legend{font-weight:600}
              textarea{min-height:7rem;font:inherit}fieldset{margin:1rem 0;padding:1rem;border:1px solid #d0d7de;border-radius:6px}
              button{margin-top:1.25rem;padding:.65rem 1rem;border:0;border-radius:6px;background:#0969da;color:white;font-weight:600;cursor:pointer}
              .input-row{display:flex;gap:.5rem}.input-row input{min-width:0}
              .input-row button{display:grid;place-items:center;margin:0;padding:0;flex:0 0 3rem;font-size:1rem;line-height:1}
              .input-row button span{transform:translateY(.1em)}
              .label-row{margin-bottom:1rem;padding-bottom:1rem;border-bottom:1px solid #d0d7de}.label-row label{display:block;font-weight:600}
              .label-row label input,.label-row label textarea,.label-row label select{margin-top:.25rem;font-weight:400}
              button.secondary{background:#f6f8fa;color:#24292f;border:1px solid #d0d7de;margin-top:.5rem}
              .advanced{margin-top:.75rem}.advanced summary{cursor:pointer;color:#0969da}
              .input-row button:disabled{opacity:.5;cursor:default}
              .error{padding:.75rem;background:#ffebe9;color:#82071e;border-radius:6px}.warning{padding:.75rem;background:#fff8c5;color:#4d2d00;border-radius:6px}.hint{color:#57606a;font-size:.9rem}
              </style>
              <h1>Prepare your labeler</h1>
              <p>This page builds the deployment settings and keys locally. Only the handle text you type in the account fields is sent to Bluesky's public API for suggestions and DID lookup.</p>
              {{(error is null ? "" : $"<p class=\"error\">{HtmlEncoder.Default.Encode(error)}</p>")}}
              <form method="post">
              <input type="hidden" name="token" value="{{token}}">
              <fieldset><legend>Labeler</legend>
              <label for="labelerAccount">Labeler account handle</label><input id="labelerAccount" name="labelerAccount" list="labeler-handles" autocomplete="off" spellcheck="false" maxlength="254" required placeholder="labels.example">
              <datalist id="labeler-handles"></datalist>
              <p class="hint">This is the account whose DID document and label declaration identify the service.</p>
              <label for="issuerDid">Labeler issuer DID</label><input id="issuerDid" name="issuerDid" aria-describedby="issuer-status" required placeholder="did:plc:...">
              <p id="issuer-status" class="hint" role="status">Looks up the DID from the labeler handle. You can also enter it manually.</p>
              <label for="endpoint">Public HTTPS origin</label><input id="endpoint" name="endpoint" aria-describedby="endpoint-hint" required placeholder="https://labels.example">
              <p class="hint" id="endpoint-hint">The address where this host will be reachable on the internet, without a path. It is published in the labeler's DID document so Bluesky can fetch its labels. If Xenon is enabled, its sign-in pages are also served from this address.</p>
              </fieldset>
              <fieldset><legend>Team</legend>
              <label for="administrator">First administrator (DID or handle)</label><input id="administrator" name="administrator" list="administrator-handles" aria-describedby="administrator-hint" autocomplete="off" spellcheck="false" required placeholder="admin.example">
              <datalist id="administrator-handles"></datalist>
              <p class="hint" id="administrator-hint">Use your own account rather than the labeler account. This account becomes the labeler's owner, which can't be removed or demoted, so it should be the account you protect most carefully.</p>
              <p class="warning" id="administrator-warning" role="status" hidden>This is the labeler account. It will become the owner, which can't be demoted, so your bot's password would control the whole labeler. You can continue, but you'll need to <a href="https://bluesky.idunno.dev/docs/labeler/gettingStarted.html#4-hand-administration-to-your-own-account" target="_blank" rel="noopener noreferrer">hand administration to your own account</a> afterwards.</p>
              <label for="issuingAccount">Account that will issue labels (DID or handle)</label>
              <div class="input-row">
              <input id="issuingAccount" name="issuingAccount" list="issuing-handles" aria-describedby="issuing-account-hint" autocomplete="off" spellcheck="false" required placeholder="bot.example">
              <button type="button" id="copy-labeler-account" title="Copy the labeler account" aria-label="Copy the labeler account" disabled><span aria-hidden="true">&#x29C9;</span></button>
              </div>
              <datalist id="issuing-handles"></datalist>
              <p class="hint" id="issuing-account-hint">This is the account your bot signs in with to request labels. It defaults to the labeler account; you can use a separate bot account instead. It's enrolled as an Issuer, which can only issue labels and withdraw labels an issuer applied.</p>
              </fieldset>
              <fieldset><legend>Database</legend>
              <label for="provider">Provider</label><select id="provider" name="provider" required><option value="" selected disabled>Choose a database</option><option value="sqlite">SQLite (single host)</option><option value="postgresql">PostgreSQL</option><option value="mysql">MySQL</option></select>
              <label for="connectionString">Connection string</label><input id="connectionString" name="connectionString" required>
              <div id="database-ca-field" hidden>
              <label for="databaseCaFile">Database CA certificate (optional)</label><input type="file" id="databaseCaFile" accept=".crt,.cer,.pem" aria-describedby="database-ca-hint">
              <input type="hidden" id="databaseCa" name="databaseCa">
              <p class="hint" id="database-ca-hint">Choose the CA certificate your database provider publishes, as a .crt, .cer or .pem file. The host then requires an encrypted connection and checks the server certificate and hostname against only this CA. It becomes an environment variable, so you don't need to mount a file.</p>
                            <p class="hint">Managed databases often use their own certificate authority, which the container's operating system doesn't trust. If the connection fails with a certificate error, choose your provider's CA certificate here. Don't switch to <code>SSL Mode=Require</code> or <code>SslMode=Required</code> to get past it: those encrypt the connection but don't check which server you're connected to.</p>
              </div>
              </fieldset>
              <fieldset id="labels"><legend>Labels</legend>
              <p class="hint">Each label value must be unique within this labeler. Use lowercase letters and hyphens, for example <code>spam</code> or <code>beans</code>. The name, description and default setting are shown to Bluesky users.</p>
              <div class="label-row">
              <label>Value<input name="labelValue" required maxlength="100" pattern="[a-z-]+" autocomplete="off" spellcheck="false" placeholder="beans"></label>
              <label>Name<input name="labelName" required maxlength="64" placeholder="Beans"></label>
              <label>Description<textarea name="labelDescription" required maxlength="1000" placeholder="Posts that discuss beans."></textarea></label>
              <label>Default setting<select name="labelDefault"><option value="warn" selected>Warn</option><option value="hide">Hide</option><option value="ignore">Ignore</option></select></label>
              <details class="advanced"><summary>Advanced</summary>
              <label>Severity<select name="labelSeverity"><option value="inform" selected>Inform: a neutral badge, such as "bot"</option><option value="alert">Alert: a warning, for negative labels</option><option value="none">None: no badge</option></select></label>
              <label>Blurs<select name="labelBlurs"><option value="none" selected>None: cover nothing</option><option value="content">Content: cover the whole post</option><option value="media">Media: cover only images and video</option></select></label>
              </details>
              <button type="button" class="secondary remove-label" hidden>Remove this label</button>
              </div>
              <p class="hint">The default setting is how Bluesky shows labeled content until a user chooses otherwise: Warn shows the label's warning, Hide hides the content, and Ignore shows it normally.</p>
              <p class="hint">Under Advanced, severity sets how strongly the label is presented and blurs sets what a warning covers.</p>
              <button type="button" class="secondary" id="add-label">Add another label</button>
              </fieldset>
              <fieldset><legend>Allowed targets</legend>
              <label class="check"><input type="checkbox" name="allowAccounts" aria-describedby="account-label-hint target-policy-hint"> Allow account labels</label>
              <p class="hint" id="account-label-hint">Permit labels on an account as a whole.</p>
              <label class="check"><input type="checkbox" name="allowRecords" aria-describedby="record-label-hint target-policy-hint"> Allow record labels</label>
              <p class="hint" id="record-label-hint">Permit labels on individual records, such as posts, lists or profile records.</p>
              <p class="hint" id="target-policy-hint">These options control what this host can label. If Xenon moderation is enabled, its policy takes over and can limit record labels to specific collections.</p></fieldset>
              <fieldset><legend>Remote access</legend>
              <label class="check"><input type="checkbox" name="botIssuance" aria-describedby="bot-issuance-hint" checked> Bot issuance</label>
              <p class="hint" id="bot-issuance-hint">Lets your bot issue labels. Bots need this even on the same machine, because they call the labeler's web address. Each request needs a Bluesky sign-in from an enrolled team member and is limited to that member's role.</p>
              <label class="check"><input type="checkbox" name="remoteAdministration" aria-describedby="remote-administration-hint"> Remote administration</label>
              <p class="hint" id="remote-administration-hint">Lets administrators manage the team, policy and keys with <code>labeler-admin</code> from their own computer, and lets Ozone connect. Without it, administer from inside the container or with Xenon. You can turn it on later.</p></fieldset>
              <button type="submit">Build deployment checklist</button>
              </form>
              <script>
              const provider = document.getElementById("provider");
              const connectionString = document.getElementById("connectionString");
              const databaseCaField = document.getElementById("database-ca-field");
              const databaseCaFile = document.getElementById("databaseCaFile");
              const databaseCa = document.getElementById("databaseCa");
              const connectionPlaceholders = {
                  sqlite: "Data Source=/data/labels.db",
                  postgresql: "Host=db.example;Database=labels;Username=labeler;Password=...;SSL Mode=VerifyFull",
                  mysql: "Server=db.example;Database=labels;User ID=labeler;Password=...;SslMode=VerifyFull"
              };
              provider.addEventListener("change", () => {
                  connectionString.placeholder = connectionPlaceholders[provider.value] ?? "";
                  databaseCaField.hidden = provider.value === "sqlite";
                  if (databaseCaField.hidden) {
                      databaseCaFile.value = "";
                      databaseCa.value = "";
                  }
              });
              databaseCaFile.addEventListener("change", async () => {
                  databaseCa.value = "";
                  databaseCaFile.setCustomValidity("");
                  const file = databaseCaFile.files[0];
                  if (!file) return;
                  if (file.size > 16384) {
                      databaseCaFile.setCustomValidity("Choose a single CA certificate file, smaller than 16 KB.");
                      databaseCaFile.reportValidity();
                      return;
                  }
                  const bytes = new Uint8Array(await file.arrayBuffer());
                  let binary = "";
                  for (const value of bytes) binary += String.fromCharCode(value);
                  databaseCa.value = btoa(binary);
              });
              const labelList = document.getElementById("labels");
              const addLabel = document.getElementById("add-label");
              const labelRows = () => labelList.querySelectorAll(".label-row");
              const updateLabelRows = () => {
                  const rows = labelRows();
                  for (const row of rows) row.querySelector(".remove-label").hidden = rows.length === 1;
                  addLabel.hidden = rows.length >= {{MaximumLabels}};
              };
              labelList.addEventListener("click", event => {
                  if (!event.target.classList.contains("remove-label")) return;
                  event.target.closest(".label-row").remove();
                  updateLabelRows();
              });
              addLabel.addEventListener("click", () => {
                  const rows = labelRows();
                  const row = rows[0].cloneNode(true);
                  for (const field of row.querySelectorAll("input,textarea")) field.value = "";
                  for (const select of row.querySelectorAll("select")) select.selectedIndex = 0;
                  row.querySelector(".advanced").open = false;
                  rows[rows.length - 1].after(row);
                  updateLabelRows();
                  row.querySelector("input").focus();
              });
              updateLabelRows();
              const labeler = document.getElementById("labelerAccount");
              const issuingAccount = document.getElementById("issuingAccount");
              const copyLabelerAccount = document.getElementById("copy-labeler-account");
              const issuer = document.getElementById("issuerDid");
              const issuerStatus = document.getElementById("issuer-status");
              const handleText = input => input.value.trim().replace(/^@/, "").toLowerCase();
              const handleQuery = /^[a-z0-9.-]{2,253}$/;
              const fullHandle = /^(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z](?:[a-z0-9-]{0,61}[a-z0-9])?$/;
              const did = /^did:[a-z0-9]+:[a-zA-Z0-9._:%-]+$/;
              const updateCopyButton = () => { copyLabelerAccount.disabled = !handleText(labeler); };
              const administrator = document.getElementById("administrator");
              const administratorWarning = document.getElementById("administrator-warning");
              const updateAdministratorWarning = () => {
                  const value = handleText(administrator);
                  administratorWarning.hidden = !value ||
                      (value !== handleText(labeler) && value !== issuer.value.trim().toLowerCase());
              };
              administrator.addEventListener("input", updateAdministratorWarning);
              labeler.addEventListener("input", updateAdministratorWarning);
              issuer.addEventListener("input", updateAdministratorWarning);
              updateAdministratorWarning();
              updateCopyButton();
              // The issuing account mirrors the labeler handle until the operator enters a different account.
              let issuingFollowsLabeler = !issuingAccount.value || issuingAccount.value === labeler.value;
              labeler.addEventListener("input", () => {
                  updateCopyButton();
                  if (issuingFollowsLabeler) issuingAccount.value = labeler.value;
              });
              issuingAccount.addEventListener("input", event => {
                  if (event.isTrusted) issuingFollowsLabeler = !issuingAccount.value || issuingAccount.value === labeler.value;
              });
              copyLabelerAccount.addEventListener("click", () => {
                  issuingFollowsLabeler = true;
                  issuingAccount.value = labeler.value;
                  issuingAccount.dispatchEvent(new Event("input", { bubbles: true }));
                  issuingAccount.focus();
              });
              const api = async (method, parameters, signal) => {
                  const url = new URL(method, "https://public.api.bsky.app/xrpc/");
                  url.search = new URLSearchParams(parameters);
                  const response = await fetch(url, {
                      credentials: "omit", referrerPolicy: "no-referrer",
                      signal: AbortSignal.any([signal, AbortSignal.timeout(8000)])
                  });
                  if (!response.ok) throw new Error("Bluesky lookup failed.");
                  return response.json();
              };

              for (const input of document.querySelectorAll("input[list]")) {
                  const list = input.list;
                  let timer;
                  let request;
                  input.addEventListener("input", () => {
                      clearTimeout(timer);
                      request?.abort();
                      const query = handleText(input);
                      const selected = Array.from(list.options).some(option => option.value === input.value);
                      list.replaceChildren();
                      if (selected || !handleQuery.test(query) || (input !== labeler && "did:".startsWith(query))) return;
                      timer = setTimeout(async () => {
                          const current = request = new AbortController();
                          try {
                              const data = await api("app.bsky.actor.searchActorsTypeahead", { q: query, limit: "8" }, current.signal);
                              if (current.signal.aborted || handleText(input) !== query || !Array.isArray(data.actors)) return;
                              const handles = new Set(data.actors.map(actor => actor?.handle)
                                  .filter(handle => typeof handle === "string" && handleQuery.test(handle) && fullHandle.test(handle)));
                              for (const handle of handles) {
                                  const option = document.createElement("option");
                                  option.value = input.value.trimStart().startsWith("@") ? `@${handle}` : handle;
                                  list.append(option);
                              }
                          } catch {
                              // Suggestions are optional; typing or pasting an identifier still works.
                          }
                      }, 250);
                  });
              }

              let previousHandle = handleText(labeler);
              let lookupTimer;
              let lookup;
              issuer.addEventListener("input", () => {
                  clearTimeout(lookupTimer);
                  lookup?.abort();
                  issuerStatus.textContent = "Using the DID you entered.";
              });
              labeler.addEventListener("input", () => {
                  const handle = handleText(labeler);
                  if (handle === previousHandle) return;
                  previousHandle = handle;
                  clearTimeout(lookupTimer);
                  lookup?.abort();
                  issuer.value = "";
                  if (!handleQuery.test(handle) || !fullHandle.test(handle)) {
                      issuerStatus.textContent = "Enter a complete labeler handle to look up its DID, or enter the DID manually.";
                      return;
                  }
                  issuerStatus.textContent = "Looking up the labeler DID...";
                  lookupTimer = setTimeout(async () => {
                      const current = lookup = new AbortController();
                      try {
                          const data = await api("com.atproto.identity.resolveHandle", { handle }, current.signal);
                          if (current.signal.aborted || handleText(labeler) !== handle) return;
                          if (typeof data.did !== "string" || !did.test(data.did)) throw new Error("Invalid DID.");
                          issuer.value = data.did;
                          updateAdministratorWarning();
                          issuerStatus.textContent = "DID resolved from the labeler handle.";
                      } catch {
                          if (!current.signal.aborted) {
                              issuerStatus.textContent = "Could not resolve the labeler handle. Check it or enter the DID manually.";
                          }
                      }
                  }, 250);
              });
              </script></html>
              """;

        /// <summary>Renders the required deployment variables with secret values masked until copied.</summary>
        private static string RenderSettings(SetupSettings settings)
        {
            StringBuilder rows = new();
            for (int index = 0; index < settings.Values.Count; index++)
            {
                EnvironmentSetting item = settings.Values[index];
                string id = $"setting-{index}";
                string type = item.Secret ? "password" : "text";
                string value = HtmlEncoder.Default.Encode(item.Value);
                string name = HtmlEncoder.Default.Encode(item.Name);
                string sensitivity = item.Secret ? "Secret" : "Non-secret";
                rows.Append("<tr><td><code>").Append(name).Append("</code></td><td>")
                    .Append(sensitivity).Append("</td><td><input id=\"").Append(id)
                    .Append("\" type=\"").Append(type).Append("\" readonly value=\"")
                    .Append(value).Append("\"></td><td><button type=\"button\" onclick=\"copyValue('")
                    .Append(id).Append("',this)\">Copy</button></td></tr>");
            }

            static string Encode(string value) => HtmlEncoder.Default.Encode(value);

            string environmentFile = CreateEnvironmentFile(settings.Values);
            string origin = settings.Endpoint.GetLeftPart(UriPartial.Authority);
            string image = $"ghcr.io/blowdart/idunno-bluesky-labeler-{settings.Provider}";
            bool sameAccount = string.Equals(settings.Administrator, settings.IssuingAccount, StringComparison.OrdinalIgnoreCase);
            string certificateHint = settings.Values.Any(value => value.Name == "Labeler__DatabaseCaCertificate")
                ? string.Empty
                : "<li>If your database provider publishes a CA certificate, set <code>Labeler__DatabaseCaCertificate</code> to its PEM text so the host verifies the server. On DigitalOcean App Platform, bind it to the database's <code>${db.CA_CERT}</code> variable, replacing <code>db</code> with your database component's name.</li>";
            string storage = settings.Provider == "sqlite"
                ? "<li>Mount a persistent volume at <code>/data</code>. The SQLite database lives there; without a persistent volume every restart or redeploy loses all labels.</li>"
                : "<li>Make sure the container can reach your database server using the connection string from step 1. The host creates its tables on first start.</li>" + certificateHint;
            string roles = (sameAccount
                ? $"<p><strong>{Encode(settings.Administrator)}</strong> becomes the labeler's owner and Administrator. Because it's also the issuing account, your bot signs in as this account to issue labels.</p>"
                : $"<p><strong>{Encode(settings.Administrator)}</strong> becomes the labeler's owner and Administrator, and <strong>{Encode(settings.IssuingAccount)}</strong> is enrolled as an Issuer, a role that can only issue labels and withdraw labels an issuer applied. Both happen together, so you never end up with only one of them.</p>")
                + (IsLabelerAccount(settings.LabelerAccount, settings.Issuer, settings.Administrator)
                    ? "<p class=\"note\">The labeler account is the first administrator, so it becomes the owner. Once the labeler works, hand ownership to your own account and reduce the labeler account to Issuer. That uses remote administration, so turn it on first if it's off; <a href=\"https://bluesky.idunno.dev/docs/labeler/gettingStarted.html#4-hand-administration-to-your-own-account\">Getting started</a> explains how and why.</p>"
                    : string.Empty);
            string identityPublication = settings.DidWebSnippet is not null
                ? $"""
                   <li><h2>Publish the label signing key in your DID document</h2>
                   <p><strong>Who and where:</strong> whoever manages the web server for <code>{Encode(settings.Issuer.Value)}</code>.</p>
                   <p><strong>Why:</strong> Bluesky finds your labeler and checks every label's signature using your DID document. Until it contains this key and service entry, Bluesky ignores your labels.</p>
                   <p>Merge these entries into the existing <code>/.well-known/did.json</code>. Keep all unrelated properties and entries.</p>
                   <pre>{Encode(settings.DidWebSnippet)}</pre></li>
                   """
                : $"""
                   <li><h2>Publish the label signing key</h2>
                   <p><strong>Who and where:</strong> you, on this computer, after step 3. The command signs in through the labeler's own sign-in metadata, so the host must be running.</p>
                   <p><strong>Why:</strong> Bluesky finds your labeler and checks every label's signature using the labeler account's DID document. Until it contains this key and your HTTPS origin, Bluesky ignores your labels.</p>
                   <p>Run this command. It opens your browser to sign in as <strong>{Encode(settings.LabelerAccount.ToString())}</strong>. Bluesky then emails that account a confirmation code; type it when the command asks. The command publishes the change and checks that it took effect.</p>
                   <pre>{Encode(settings.PlcCommand!)}</pre></li>
                   """;
            string remote = (settings.BotIssuance
                ? $"<p>You turned on bot issuance, so your bot can sign in as <strong>{Encode(settings.IssuingAccount)}</strong> and issue labels. Before it issues any, have it call <code>getAvailableLabels</code> to confirm it's allowed to; see the <a href=\"https://bluesky.idunno.dev/docs/labeler/agent.html#prerequisites-for-label-issuance\">bot issuance checklist</a>.</p>"
                : "<p>You didn't turn on bot issuance, so a bot can't issue labels yet; its requests get an empty 404. To allow it, add <code>LabelerAdministration__IssuanceMode=Enabled</code> to the settings from step 1 and redeploy, then follow the <a href=\"https://bluesky.idunno.dev/docs/labeler/agent.html#prerequisites-for-label-issuance\">bot issuance checklist</a>.</p>")
                + (settings.RemoteAdministration
                    ? string.Empty
                    : "<p>Remote administration is off, so administer the labeler from inside the container or with Xenon. To use <code>labeler-admin</code> from your own computer, or Ozone, add <code>LabelerAdministration__RemoteMode=Enabled</code> and redeploy.</p>");

            return $$$"""
                    <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
                    <title>Labeler deployment checklist</title>
                    <style>body{font:16px system-ui;max-width:1000px;margin:2rem auto;padding:0 1rem;color:#24292f;line-height:1.5}
                    table{border-collapse:collapse;width:100%}th,td{text-align:left;padding:.5rem;border-bottom:1px solid #d0d7de}
                    input{box-sizing:border-box;width:100%;padding:.45rem}button{padding:.45rem .7rem;cursor:pointer}
                    pre{white-space:pre-wrap;overflow-wrap:anywhere;background:#f6f8fa;padding:1rem;border-radius:6px}
                    ol.steps{padding-left:1.5rem}ol.steps>li{margin-bottom:2rem}ol.steps>li::marker{font-size:1.5em;font-weight:600}ol.steps h2{display:inline;font-size:1.5em}
                    h3{font-size:1.1em;margin-top:1.5rem}
                    .secret{color:#8250df}.note{background:#ddf4ff;padding:.75rem;border-radius:6px}.warning{background:#fff8c5;padding:.75rem;border-radius:6px}</style>
                    <h1>Deployment checklist</h1>
                    <p class="note">Work through these steps in order. <strong>Keep this page open until you finish step 1:</strong> it's the only copy of your signing key and certificate, and running setup again creates new ones. This page never sends anything off this computer. If a step doesn't work, see the <a href="https://bluesky.idunno.dev/docs/labeler/troubleshooting.html">deployment troubleshooting guide</a>.</p>
                    <p>Commands to run on this computer use <code>labeler-admin</code>. If you started setup with <code>dnx</code>, run them as <code>dnx idunno.Bluesky.Labeler.Cli -- …</code> instead.</p>
                    <ol class="steps">
                    <li><h2>Save these settings in your hosting platform</h2>
                    <p><strong>Who and where:</strong> you, in your hosting platform's environment variable settings for the labeler app, for example App Platform's app <strong>Settings</strong> tab, or an env file for Docker.</p>
                    <p><strong>Why:</strong> the labeler reads all of its configuration from these environment variables when it starts.</p>
                    <p>Add each setting with its exact name. Mark the <span class="secret">Secret</span> ones as encrypted or secret so they don't appear in logs. Secret values are hidden here; Copy still copies the real value.</p>
                    <table><thead><tr><th>Environment setting</th><th>Storage</th><th>Value</th><th></th></tr></thead><tbody>{{{rows}}}</tbody></table>
                    <h3>Export all settings</h3>
                    <p>If your hosting platform can import a .env file, or if you are using Docker, you can download every setting above as <code>labeler.env</code>, one <code>NAME=value</code> per line. Paste its contents into your platform's bulk or raw environment editor, or pass it to <code>docker run --env-file</code>. After importing, mark the secret settings as encrypted or secret if your platform doesn't do so automatically.</p>
                    <p class="warning"><strong>Keep this file safe.</strong> It contains secrets: the label signing key, the Data Protection certificate and any database password. Anyone who has it can sign labels as your labeler. Don't commit it, share it or leave it in your downloads folder; delete it once the settings are imported.</p>
                    <textarea id="env-file" hidden readonly>{{{Encode(environmentFile)}}}</textarea>
                    <p><button type="button" onclick="downloadEnvironmentFile()">Download labeler.env (contains secrets)</button></p></li>
                    <li><h2>Download the labeler declaration</h2>
                    <p><strong>Who and where:</strong> you, on this computer, now. You'll publish it in step 6.</p>
                    <p><strong>Why:</strong> the declaration tells Bluesky which labels this labeler uses, what they're called and how apps should show them. It doesn't contain any secrets.</p>
                    <pre id="declaration">{{{Encode(settings.Declaration)}}}</pre>
                    <p><button type="button" onclick="downloadDeclaration()">Download labeler-declaration.json</button> <button type="button" onclick="copyText('declaration',this)">Copy</button></p></li>
                    <li><h2>Deploy the labeler</h2>
                    <p><strong>Who and where:</strong> you, on your hosting platform.</p>
                    <ul><li>Deploy the container image <code>{{{Encode(image)}}}</code>. Pin a release digest so updates are deliberate; see <a href="https://bluesky.idunno.dev/docs/labeler/deployment.html">the deployment guide</a>.</li>
                    <li>Send public HTTPS traffic for <code>{{{Encode(origin)}}}</code> to container port <strong>8080</strong>. Your platform or reverse proxy provides the HTTPS certificate; the container itself serves plain HTTP.</li>
                    <li>Tell the labeler which proxy to trust. Almost every platform puts a proxy in front of the container, and until the labeler trusts it, sign-in and bot issuance break even though pages load. The <a href="https://bluesky.idunno.dev/docs/labeler/troubleshooting.html#the-labeler-is-behind-a-proxy-and-things-break-over-https">proxy settings</a> for DigitalOcean App Platform, Azure Container Apps and your own reverse proxy are in the troubleshooting guide; add them alongside the settings from step 1.</li>
                    {{{storage}}}</ul>
                    <p><strong>Check:</strong> open <a href="{{{Encode(origin)}}}/">{{{Encode(origin)}}}/</a>. It shows a 🏷️ line with the labeler's version. If it doesn't, check the platform's logs for configuration errors and see <a href="https://bluesky.idunno.dev/docs/labeler/troubleshooting.html#the-host-doesnt-start">the host doesn't start</a>.</p></li>
                    <li><h2>Create the first administrator</h2>
                    <p><strong>Who and where:</strong> you, inside the running labeler container, <em>not</em> on this computer. Use your platform's console for the app (for example the app's <strong>Console</strong> tab on App Platform, or <code>az containerapp exec --name &lt;app&gt; --resource-group &lt;group&gt; --command labeler-bootstrap</code> from your own terminal on Azure Container Apps), or <code>docker exec</code> on a Docker host. Run it once, after step 3.</p>
                    <p><strong>Why:</strong> a new labeler has no team, so nobody can administer it or issue labels. This step creates the team from the accounts you entered.</p>
                    {{{roles}}}
                    <p>Type this command; there's nothing to paste and it doesn't ask any questions. It reads the accounts from the settings in step 1.</p>
                    <pre>labeler-bootstrap</pre>
                    <p>On a Docker host, run it in the container instead:</p>
                    <pre>docker exec &lt;container&gt; labeler-bootstrap</pre>
                    <p><strong>Check:</strong> it prints a JSON receipt and exits. Running it again is safe; it won't create a second team. If it fails, see <a href="https://bluesky.idunno.dev/docs/labeler/troubleshooting.html#labeler-bootstrap-fails">bootstrap troubleshooting</a>.</p></li>
                    {{{identityPublication}}}
                    <li><h2>Publish the labeler declaration</h2>
                    <p><strong>Who and where:</strong> you, on this computer, after step 3, in the folder where you saved <code>labeler-declaration.json</code>.</p>
                    <p><strong>Why:</strong> until the declaration is published, Bluesky doesn't treat this account as a labeler and nobody can subscribe to it.</p>
                    <p>Run this command. It opens your browser to sign in as <strong>{{{Encode(settings.LabelerAccount.ToString())}}}</strong> and creates the declaration. It never replaces an existing declaration.</p>
                    <pre>{{{Encode(settings.DeclarationCommand)}}}</pre>
                    <p>If you enable Xenon moderation, publish it with Xenon's policy commands instead, using this JSON as the policy's <code>declaration</code>.</p>
                    <p><strong>Check:</strong> open <a href="https://bsky.app/profile/{{{Encode(settings.LabelerAccount.ToString())}}}">the labeler's Bluesky profile</a>. It shows a Subscribe button and lists your labels. If not, see <a href="https://bluesky.idunno.dev/docs/labeler/troubleshooting.html#labels-dont-appear-in-bluesky">labels don't appear in Bluesky</a>.</p></li>
                    <li><h2>Let your bot issue labels</h2>
                    {{{remote}}}</li>
                    </ol>
                    <p class="warning">Never paste secrets into a host console. Everything secret goes in through the settings in step 1.</p>
                    <button type="button" onclick="window.close()">Close setup</button>
                    <script>
                    async function copyValue(id,button){const input=document.getElementById(id);try{await navigator.clipboard.writeText(input.value);button.textContent='Copied';setTimeout(()=>button.textContent='Copy',1500)}catch{input.type='text';input.select();document.execCommand('copy');input.type='password';button.textContent='Copied'}}
                    async function copyText(id,button){await navigator.clipboard.writeText(document.getElementById(id).textContent);button.textContent='Copied';setTimeout(()=>button.textContent='Copy',1500)}
                    function downloadDeclaration(){const link=document.createElement('a');link.href=URL.createObjectURL(new Blob([document.getElementById('declaration').textContent],{type:'application/json'}));link.download='labeler-declaration.json';link.click();URL.revokeObjectURL(link.href)}
                    function downloadEnvironmentFile(){const link=document.createElement('a');link.href=URL.createObjectURL(new Blob([document.getElementById('env-file').value],{type:'text/plain'}));link.download='labeler.env';link.click();URL.revokeObjectURL(link.href)}
                    </script></html>
                    """;
        }

        /// <summary>Holds the validated wizard inputs and generated values used to render the deployment checklist.</summary>
        private sealed record SetupSettings(
            Did Issuer,
            Handle LabelerAccount,
            Uri Endpoint,
            string PublicKey,
            string? DidWebSnippet,
            string? PlcCommand,
            string Declaration,
            string DeclarationCommand,
            string Provider,
            string Administrator,
            string IssuingAccount,
            bool BotIssuance,
            bool RemoteAdministration,
            List<EnvironmentSetting> Values);

        /// <summary>Describes one label value and its English definition entered in the wizard.</summary>
        /// <param name="Value">The unique custom label value.</param>
        /// <param name="Name">The short display name.</param>
        /// <param name="Description">The description shown to users.</param>
        /// <param name="DefaultSetting">The default client behavior: <c>warn</c>, <c>hide</c> or <c>ignore</c>.</param>
        /// <param name="Severity">How strongly clients present the label: <c>alert</c>, <c>inform</c> or <c>none</c>.</param>
        /// <param name="Blurs">What clients cover when warning: <c>content</c>, <c>media</c> or <c>none</c>.</param>
        internal sealed record SetupLabel(
            string Value,
            string Name,
            string Description,
            string DefaultSetting,
            string Severity = "inform",
            string Blurs = "none");

        /// <summary>Describes one setting shown in the generated deployment checklist.</summary>
        /// <param name="Name">The environment variable name.</param>
        /// <param name="Value">The single-line value.</param>
        /// <param name="Secret">Whether the value must be stored as a secret.</param>
        internal sealed record EnvironmentSetting(string Name, string Value, bool Secret);

        /// <summary>Creates the contents of an environment file containing every deployment setting.</summary>
        /// <remarks>
        /// <para>
        /// Each setting is written as an unquoted <c>NAME=value</c> line with no comments, which Docker's <c>--env-file</c>,
        /// Docker Compose and hosting platforms' bulk environment editors all read the same way. Values are written
        /// literally, so a value containing a line break would corrupt the file and is rejected.
        /// </para>
        /// </remarks>
        /// <param name="values">The settings to write.</param>
        /// <exception cref="ArgumentException">Thrown when a name or value contains a control character, or a name contains <c>=</c>.</exception>
        internal static string CreateEnvironmentFile(IReadOnlyList<EnvironmentSetting> values)
        {
            StringBuilder file = new();
            foreach (EnvironmentSetting setting in values)
            {
                if (setting.Name.Length == 0 ||
                    setting.Name.Contains('=', StringComparison.Ordinal) ||
                    setting.Name.Any(char.IsControl) ||
                    setting.Value.Any(char.IsControl))
                {
                    throw new ArgumentException($"The setting '{setting.Name}' cannot be written to an environment file.", nameof(values));
                }

                file.Append(setting.Name).Append('=').Append(setting.Value).Append('\n');
            }

            return file.ToString();
        }
    }
}
