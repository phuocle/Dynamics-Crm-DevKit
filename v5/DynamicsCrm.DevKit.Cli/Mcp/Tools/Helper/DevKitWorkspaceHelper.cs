using Microsoft.Xrm.Sdk;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal static class DevKitWorkspaceHelper
    {
        private static readonly object ReadmeLock = new object();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        internal static string NormalizeEnvFolder(string envFolder)
        {
            if (string.IsNullOrWhiteSpace(envFolder))
                return "default";
            var invalid = Path.GetInvalidFileNameChars();
            var cleaned = new string(envFolder.Trim().Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray());
            return string.IsNullOrWhiteSpace(cleaned) ? "default" : cleaned;
        }

        internal static string ResolveWorkspace(string workspaceFolder) =>
            string.IsNullOrWhiteSpace(workspaceFolder)
                ? WorkspaceFolderHelper.ResolveFallbackDirectory(WorkspaceFolderHelper.GetCurrentDirectory())
                : workspaceFolder;

        internal static string GetDevKitRootDirectory(string workspaceFolder) =>
            Path.Combine(ResolveWorkspace(workspaceFolder), ".devkit");

        internal static string GetEnvDirectory(string workspaceFolder, string envFolder) =>
            Path.Combine(GetDevKitRootDirectory(workspaceFolder), NormalizeEnvFolder(envFolder));

        internal static string GetResourceDirectory(string workspaceFolder, string envFolder, string resource, params string[] subSegments)
        {
            var path = Path.Combine(GetEnvDirectory(workspaceFolder, envFolder), resource);
            if (subSegments != null)
            {
                foreach (var segment in subSegments)
                {
                    if (!string.IsNullOrWhiteSpace(segment))
                        path = Path.Combine(path, segment);
                }
            }
            return path;
        }

        internal static string ResolveBackupPath(string path, string workspaceFolder)
        {
            if (string.IsNullOrWhiteSpace(path))
                return path;
            var trimmed = path.Trim();
            if (Path.IsPathRooted(trimmed))
                return Path.GetFullPath(trimmed);
            return Path.GetFullPath(Path.Combine(ResolveWorkspace(workspaceFolder), trimmed));
        }

        internal static string WriteUniqueBackupText(string directory, Guid backupGuid, string suffixWithExt, string content)
        {
            return CreateUniqueBackupFile(directory, backupGuid, suffixWithExt, stream =>
            {
                using var writer = new StreamWriter(stream, Utf8NoBom, bufferSize: 4096, leaveOpen: true);
                writer.Write(content);
            });
        }

        internal static string CreateUniqueBackupFile(string directory, Guid backupGuid, string suffixWithExt, Action<Stream> writeAction)
        {
            Directory.CreateDirectory(directory);
            var effectiveGuid = backupGuid == Guid.Empty ? Guid.NewGuid() : backupGuid;
            var timestamp = DateTime.Now.ToString("yyyyMMddHHmmss");
            for (var suffix = 1; ; suffix++)
            {
                var fileName = suffix == 1
                    ? $"{effectiveGuid:N}-{timestamp}-{suffixWithExt}"
                    : $"{effectiveGuid:N}-{timestamp}-{suffix}-{suffixWithExt}";
                var path = Path.Combine(directory, fileName);
                FileStream stream;
                try
                {
                    stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                }
                catch (IOException) when (File.Exists(path))
                {
                    continue;
                }

                try
                {
                    using (stream)
                    {
                        writeAction(stream);
                    }
                    return path;
                }
                catch
                {
                    TryDeleteQuietly(path);
                    throw;
                }
            }
        }

        internal static (string FirstPath, string SecondPath) CreateUniqueBackupPair(
            string directory,
            Guid backupGuid,
            string action,
            string firstExtension,
            string secondExtension,
            Action<Stream> writeFirst,
            Action<Stream> writeSecond) =>
            CreateUniqueBackupPair(directory, (backupGuid == Guid.Empty ? Guid.NewGuid() : backupGuid).ToString("N"),
                action, firstExtension, secondExtension, writeFirst, (stream, _) => writeSecond(stream));

        internal static (string FirstPath, string SecondPath) CreateUniqueBackupPair(
            string directory,
            string backupId,
            string name,
            string firstExtension,
            string secondExtension,
            Action<Stream> writeFirst,
            Action<Stream, string> writeSecond)
        {
            Directory.CreateDirectory(directory);
            var timestamp = DateTime.Now.ToString("yyyyMMddHHmmss");
            for (var suffix = 1; ; suffix++)
            {
                var stem = suffix == 1
                    ? $"{backupId}-{timestamp}-{name}"
                    : $"{backupId}-{timestamp}-{suffix}-{name}";
                var firstPath = Path.Combine(directory, $"{stem}{firstExtension}");
                var secondPath = Path.Combine(directory, $"{stem}{secondExtension}");

                FileStream firstStream;
                try
                {
                    firstStream = new FileStream(firstPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                }
                catch (IOException) when (File.Exists(firstPath))
                {
                    continue;
                }

                FileStream secondStream;
                try
                {
                    secondStream = new FileStream(secondPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                }
                catch (IOException) when (File.Exists(secondPath))
                {
                    firstStream.Dispose();
                    TryDeleteQuietly(firstPath);
                    continue;
                }
                catch
                {
                    firstStream.Dispose();
                    TryDeleteQuietly(firstPath);
                    throw;
                }

                try
                {
                    using (firstStream)
                    using (secondStream)
                    {
                        writeFirst(firstStream);
                        writeSecond(secondStream, firstPath);
                    }
                    return (firstPath, secondPath);
                }
                catch
                {
                    TryDeleteQuietly(firstPath);
                    TryDeleteQuietly(secondPath);
                    throw;
                }
            }
        }

        internal static bool TryExtractBackupGuidFromFileName(string path, out Guid guid)
        {
            guid = Guid.Empty;
            if (string.IsNullOrWhiteSpace(path))
                return false;
            var fileName = Path.GetFileName(path);
            if (string.IsNullOrEmpty(fileName) || fileName.Length < 33)
                return false;
            var separator = fileName[32];
            if (separator != '-' && separator != '_')
                return false;
            return Guid.TryParseExact(fileName.Substring(0, 32), "N", out guid) && guid != Guid.Empty;
        }

        internal static Guid TryCreateWithOriginalGuid(
            McpExecutionContext context,
            IOrganizationService orgService,
            Entity entity,
            Guid originalId,
            out bool reusedOriginalGuid,
            out string fallbackWarning)
        {
            if (originalId != Guid.Empty)
            {
                entity.Id = originalId;
                try
                {
                    var createdId = DataverseMutationExecutor.Create(context, orgService, entity);
                    reusedOriginalGuid = createdId == originalId;
                    fallbackWarning = reusedOriginalGuid
                        ? null
                        : $"Requested original GUID '{originalId:D}', but server assigned '{createdId:D}'.";
                    return createdId;
                }
                catch (Exception ex) when (!(ex is InvalidOperationException && context?.MutationsBlocked == true))
                {
                    entity.Id = Guid.Empty;
                    var fallbackId = DataverseMutationExecutor.Create(context, orgService, entity);
                    reusedOriginalGuid = false;
                    fallbackWarning = $"Could not re-create with original GUID '{originalId:D}' ({ex.Message}); assigned new GUID '{fallbackId:D}'.";
                    return fallbackId;
                }
            }

            entity.Id = Guid.Empty;
            var newId = DataverseMutationExecutor.Create(context, orgService, entity);
            reusedOriginalGuid = false;
            fallbackWarning = null;
            return newId;
        }

        internal static void EnsureEnvironmentReadme(
            string workspaceFolder,
            string envFolder,
            string orgUrl = null,
            string orgFriendlyName = null,
            string orgUniqueName = null,
            string orgVersion = null,
            string userName = null,
            string userId = null,
            string environmentId = null,
            string tenantId = null)
        {
            try
            {
                var envKey = NormalizeEnvFolder(envFolder);
                var rootDir = GetDevKitRootDirectory(workspaceFolder);
                var readmePath = Path.Combine(rootDir, "README.md");
                var sectionHeader = $"[{envKey}]";

                lock (ReadmeLock)
                {
                    var existing = File.Exists(readmePath) ? File.ReadAllText(readmePath, Encoding.UTF8) : string.Empty;
                    var lines = existing.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
                    if (lines.Any(line => string.Equals(line.Trim(), sectionHeader, StringComparison.OrdinalIgnoreCase)))
                        return;

                    Directory.CreateDirectory(rootDir);

                    var sb = new StringBuilder();
                    if (!string.IsNullOrWhiteSpace(existing))
                    {
                        if (!existing.EndsWith("\n", StringComparison.Ordinal))
                            sb.AppendLine();
                        sb.AppendLine();
                    }

                    sb.AppendLine(sectionHeader);
                    sb.AppendLine($"- Env: {envKey}");
                    if (!string.IsNullOrWhiteSpace(orgFriendlyName))
                        sb.AppendLine($"- OrgFriendlyName: {orgFriendlyName}");
                    if (!string.IsNullOrWhiteSpace(orgUniqueName))
                        sb.AppendLine($"- OrgUniqueName: {orgUniqueName}");
                    if (!string.IsNullOrWhiteSpace(orgUrl))
                        sb.AppendLine($"- OrgUrl: {orgUrl}");
                    if (!string.IsNullOrWhiteSpace(environmentId))
                        sb.AppendLine($"- EnvironmentId: {environmentId}");
                    if (!string.IsNullOrWhiteSpace(tenantId))
                        sb.AppendLine($"- TenantId: {tenantId}");
                    if (!string.IsNullOrWhiteSpace(orgVersion))
                        sb.AppendLine($"- Version: {orgVersion}");
                    if (!string.IsNullOrWhiteSpace(userName))
                        sb.AppendLine($"- User: {userName}");
                    if (!string.IsNullOrWhiteSpace(userId))
                        sb.AppendLine($"- UserId: {userId}");
                    sb.AppendLine($"- InitializedOn: {DateTime.Now:yyyy-MM-dd HH:mm:ss} ({DateTime.UtcNow:O})");

                    File.AppendAllText(readmePath, sb.ToString(), Utf8NoBom);
                }
            }
            catch
            {
                // Best-effort metadata README must never break MCP tool execution.
            }
        }

        private static void TryDeleteQuietly(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Ignore cleanup failure
            }
        }
    }
}
