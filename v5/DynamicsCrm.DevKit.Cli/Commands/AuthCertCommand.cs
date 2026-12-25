using DynamicsCrm.DevKit.Cli.Models;
using DynamicsCrm.DevKit.Shared;
using Spectre.Console;
using Spectre.Console.Cli;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Commands
{
    /// <summary>
    /// 'devkit auth cert' — generates a cross-platform self-signed X.509 certificate
    /// (.cer public key for Microsoft Entra ID App Registration + .pfx private key for
    /// cross-platform --certpath), with optional installation into CurrentUser\My.
    /// </summary>
    public sealed class AuthCertCommand : AsyncCommand<AuthCertCommandArgs>
    {
        public override Task<int> ExecuteAsync(CommandContext context, AuthCertCommandArgs settings, CancellationToken cancellationToken)
        {
            var validationError = Validate(settings);
            if (!string.IsNullOrEmpty(validationError))
            {
                SpectreLog.ActionError(validationError);
                return Task.FromResult(ExitCodes.ValidationError);
            }

            try
            {
                var result = GenerateCertificate(settings);
                WriteSummary(result, settings);
                return Task.FromResult(ExitCodes.Success);
            }
            catch (Exception ex)
            {
                SpectreLog.ActionError($"Certificate generation failed: {ex.Message}");
                return Task.FromResult(ExitCodes.RuntimeError);
            }
        }

        internal static string Validate(AuthCertCommandArgs settings)
        {
            if (settings == null) return "Settings are required.";

            if (string.IsNullOrWhiteSpace(settings.Name))
                return "--name is required.";

            var invalidChars = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Distinct(System.Linq.Enumerable.Concat(Path.GetInvalidFileNameChars(), ['<', '>', ':', '"', '/', '\\', '|', '?', '*'])));
            if (settings.Name.IndexOfAny(invalidChars) >= 0)
                return $"--name '{settings.Name}' contains invalid file name characters.";

            if (settings.Years < 1 || settings.Years > 10)
                return "--years must be between 1 and 10.";

            if (settings.KeySize != 2048 && settings.KeySize != 4096)
                return "--key-size must be 2048 or 4096.";

            return null;
        }

        internal static AuthCertResult GenerateCertificate(AuthCertCommandArgs settings)
        {
            var outDir = Path.GetFullPath(string.IsNullOrWhiteSpace(settings.OutputDirectory) ? "." : settings.OutputDirectory);
            var safeName = settings.Name.Trim();
            var cerPath = Path.Combine(outDir, $"{safeName}.cer");
            var pfxPath = Path.Combine(outDir, $"{safeName}.pfx");

            if (!settings.Force)
            {
                if (File.Exists(cerPath))
                    throw new IOException($"File already exists: {cerPath}. Pass --force to overwrite.");
                if (File.Exists(pfxPath))
                    throw new IOException($"File already exists: {pfxPath}. Pass --force to overwrite.");
            }

            Directory.CreateDirectory(outDir);

            var notBefore = DateTimeOffset.UtcNow.AddMinutes(-5);
            var notAfter = DateTimeOffset.UtcNow.AddYears(settings.Years);
            var subject = $"CN={safeName}";

            byte[] cerBytes;
            byte[] pfxBytes;
            string thumbprint;

            using (var rsa = RSA.Create(settings.KeySize))
            {
                var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                request.CertificateExtensions.Add(
                    new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));

                using var cert = request.CreateSelfSigned(notBefore, notAfter);
                thumbprint = cert.Thumbprint;
                cerBytes = cert.Export(X509ContentType.Cert);
                pfxBytes = string.IsNullOrEmpty(settings.Password)
                    ? cert.Export(X509ContentType.Pfx)
                    : cert.Export(X509ContentType.Pfx, settings.Password);
            }

            File.WriteAllBytes(cerPath, cerBytes);
            File.WriteAllBytes(pfxPath, pfxBytes);

            var installedToStore = false;
            if (settings.Install)
            {
                InstallToCurrentUserStore(pfxBytes, settings.Password);
                installedToStore = true;
            }

            return new AuthCertResult
            {
                Subject = subject,
                Thumbprint = thumbprint,
                NotBefore = notBefore,
                NotAfter = notAfter,
                KeySize = settings.KeySize,
                CerPath = cerPath,
                PfxPath = pfxPath,
                HasPassword = !string.IsNullOrEmpty(settings.Password),
                InstalledToStore = installedToStore
            };
        }

        private static void InstallToCurrentUserStore(byte[] pfxBytes, string password)
        {
            var flags = X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet;
            using var installCert = X509CertificateLoader.LoadPkcs12(
                pfxBytes,
                string.IsNullOrEmpty(password) ? null : password,
                flags);

            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadWrite);
            store.Add(installCert);
        }

        private static void WriteSummary(AuthCertResult result, AuthCertCommandArgs settings)
        {
            var rows = new List<string[]>
            {
                new[] { "Subject", result.Subject },
                new[] { "Thumbprint", result.Thumbprint },
                new[] { "Key Size", $"RSA {result.KeySize}-bit (SHA-256)" },
                new[] { "Valid (UTC)", $"{result.NotBefore:yyyy-MM-dd HH:mm} -> {result.NotAfter:yyyy-MM-dd HH:mm}" },
                new[] { "Public Key (.cer)", result.CerPath },
                new[] { "Private Key (.pfx)", result.PfxPath },
                new[] { "PFX Password", result.HasPassword ? "(set — keep secret)" : "(none)" },
                new[] { "Store Installed", result.InstalledToStore ? "Yes (CurrentUser\\My)" : "No (pass --install to import)" }
            };
            SpectreLog.WriteTable(rows);
            SpectreLog.WriteLine();

            if (SpectreLog.IsPlain)
            {
                Console.WriteLine("Next steps:");
                Console.WriteLine($"  1. Upload public key (.cer) to Azure Portal -> Entra ID -> App registrations -> Certificates & secrets -> Certificates:");
                Console.WriteLine($"     {result.CerPath}");
                Console.WriteLine("  2. Keep the .pfx private key out of Git (.gitignore).");
                Console.WriteLine("  3. Configure .env (choose Thumbprint or .pfx path):");
                Console.WriteLine("     DEVKIT_AUTH_TYPE=Certificate");
                Console.WriteLine("     DEVKIT_URL=https://yourorg.crm.dynamics.com");
                Console.WriteLine("     DEVKIT_CLIENT_ID=<APP_ID>");
                Console.WriteLine("     DEVKIT_TENANT_ID=<TENANT_ID>");
                if (result.InstalledToStore)
                    Console.WriteLine($"     DEVKIT_CERT_THUMBPRINT={result.Thumbprint}");
                else
                    Console.WriteLine($"     DEVKIT_CERT_PATH={result.PfxPath}");
            }
            else
            {
                AnsiConsole.MarkupLine("[green]Next steps:[/]");
                AnsiConsole.MarkupLine($"  [cyan]1.[/] Upload public key (.cer) to [bold]Azure Portal -> Entra ID -> App registrations -> Certificates & secrets -> Certificates[/]:");
                AnsiConsole.MarkupLine($"     [yellow]{Markup.Escape(result.CerPath)}[/]");
                AnsiConsole.MarkupLine("  [cyan]2.[/] Keep the [bold].pfx[/] private key out of Git (add [grey]*.pfx[/] to [grey].gitignore[/]).");
                AnsiConsole.MarkupLine("  [cyan]3.[/] Configure project [bold].env[/] (choose Thumbprint or .pfx path):");
                AnsiConsole.MarkupLine("     [grey]DEVKIT_AUTH_TYPE=Certificate[/]");
                AnsiConsole.MarkupLine("     [grey]DEVKIT_URL=https://yourorg.crm.dynamics.com[/]");
                AnsiConsole.MarkupLine("     [grey]DEVKIT_CLIENT_ID=<APP_ID>[/]");
                AnsiConsole.MarkupLine("     [grey]DEVKIT_TENANT_ID=<TENANT_ID>[/]");
                if (result.InstalledToStore)
                    AnsiConsole.MarkupLine($"     [grey]DEVKIT_CERT_THUMBPRINT={Markup.Escape(result.Thumbprint)}[/]");
                else
                    AnsiConsole.MarkupLine($"     [grey]DEVKIT_CERT_PATH={Markup.Escape(result.PfxPath)}[/]");
            }
        }
    }

    public sealed class AuthCertResult
    {
        public string Subject { get; init; }
        public string Thumbprint { get; init; }
        public DateTimeOffset NotBefore { get; init; }
        public DateTimeOffset NotAfter { get; init; }
        public int KeySize { get; init; }
        public string CerPath { get; init; }
        public string PfxPath { get; init; }
        public bool HasPassword { get; init; }
        public bool InstalledToStore { get; init; }
    }
}
