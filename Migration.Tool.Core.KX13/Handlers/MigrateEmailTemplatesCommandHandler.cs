using System.Text.Json;
using CMS.DataEngine;
using CMS.EmailLibrary;
using MediatR;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Migration.Tool.Common;
using Migration.Tool.Common.Abstractions;
using Migration.Tool.Common.MigrationProtocol;
using Migration.Tool.Core.KX13.Contexts;
using Migration.Tool.KX13.Context;

namespace Migration.Tool.Core.KX13.Handlers;

public sealed class MigrateEmailTemplatesCommandHandler(
    ILogger<MigrateEmailTemplatesCommandHandler> logger,
    IDbContextFactory<KX13Context> contextFactory,
    IEntityMapper<KX13M.CmsEmailTemplate, EmailTemplateInfo> mapper,
    ToolConfiguration configuration,
    IProtocol protocol) : IRequestHandler<MigrateEmailTemplatesCommand, CommandResult>
{
    public async Task<CommandResult> Handle(MigrateEmailTemplatesCommand request, CancellationToken cancellationToken)
    {
        var options = configuration.EmailTemplateMigration ?? new EmailTemplateMigrationOptions();
        options.Validate();
        var excluded = EmailTemplateMigrationOptions.ParseExclusions(configuration.ExcludeEmailTemplate);
        var unmatchedExclusions = new HashSet<string>(excluded, StringComparer.OrdinalIgnoreCase);

        await using var target = new EmailTemplateTargetStore(configuration.XbKConnectionString);
        await target.InitializeAsync(cancellationToken);
        await using var sourceDb = await contextFactory.CreateDbContextAsync(cancellationToken);
        sourceDb.Database.SetCommandTimeout(options.SourceCommandTimeoutSeconds);

        int upperId = await sourceDb.CmsEmailTemplates.AsNoTracking()
            .MaxAsync(x => (int?)x.EmailTemplateId, cancellationToken) ?? 0;

        // A duplicated source identity cannot be mapped safely, even if names differ.
        // This is one database-side integrity scan, not a GUID query for every source row.
        var duplicate = await sourceDb.CmsEmailTemplates.AsNoTracking()
            .Where(x => x.EmailTemplateId <= upperId && x.EmailTemplateGuid != Guid.Empty)
            .GroupBy(x => x.EmailTemplateGuid).Where(g => g.Count() > 1)
            .Select(g => new { Guid = g.Key, Count = g.Count() }).FirstOrDefaultAsync(cancellationToken);
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"Source has duplicate email-template GUID {duplicate.Guid} ({duplicate.Count} records). Resolve the duplicate before importing; no templates were written.");
        }
        await using var report = new EmailTemplateReport(options.ReportDirectory);
        long created = 0, updated = 0, unchanged = 0, excludedCount = 0, failed = 0, warned = 0;
        int lastId = 0;
        bool completed = false;
        logger.LogInformation("Email-template library import started. Batch size {BatchSize}; source high-water ID {UpperId}; reports {Directory}",
            options.BatchSize, upperId, report.DirectoryPath);
        logger.LogWarning("This command imports legacy HTML layouts only. It does not activate sending, convert macros, create email content types, or reassign forms/notifications.");

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Keyset pagination over small headers: body size does not multiply by BatchSize.
                var headers = await sourceDb.CmsEmailTemplates.AsNoTracking()
                    .Where(x => x.EmailTemplateId > lastId && x.EmailTemplateId <= upperId)
                    .OrderBy(x => x.EmailTemplateId)
                    .Select(x => new { x.EmailTemplateId, x.EmailTemplateGuid, x.EmailTemplateName })
                    .Take(options.BatchSize).ToListAsync(cancellationToken);
                if (headers.Count == 0)
                {
                    break;
                }
                foreach (var header in headers)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (excluded.Contains(header.EmailTemplateName))
                    {
                        unmatchedExclusions.Remove(header.EmailTemplateName);
                        excludedCount++;
                        protocol.Append(HandbookReferences.EntityExplicitlyExcludedByCodeName(
                            header.EmailTemplateName, "CMS_EmailTemplate"));
                        await report.OutcomeAsync(header.EmailTemplateId, header.EmailTemplateGuid,
                            header.EmailTemplateName, "Excluded", null, null, [], null, cancellationToken);
                        continue;
                    }

                    // Only one full HTML/plain-text template is materialized at a time. No source tracking.
                    var source = await sourceDb.CmsEmailTemplates.AsNoTracking().Include(x => x.EmailTemplateSite)
                        .SingleOrDefaultAsync(x => x.EmailTemplateId == header.EmailTemplateId, cancellationToken);
                    if (source is null)
                    {
                        failed++;
                        const string message = "Source row disappeared during the run. Use a stable source database snapshot.";
                        protocol.Append(HandbookReferences.EmailTemplateIssue(message, header.EmailTemplateId));
                        await report.OutcomeAsync(header.EmailTemplateId, header.EmailTemplateGuid,
                            header.EmailTemplateName, "Failed", null, null, [], message, cancellationToken);
                        continue;
                    }

                    // Recheck after loading: a concurrently renamed row must not bypass exclusions.
                    if (excluded.Contains(source.EmailTemplateName))
                    {
                        unmatchedExclusions.Remove(source.EmailTemplateName);
                        excludedCount++;
                        await report.OutcomeAsync(source.EmailTemplateId, source.EmailTemplateGuid,
                            source.EmailTemplateName, "Excluded", null, null, [], null, cancellationToken);
                        continue;
                    }

                    // Archive first; report/disk failures must not be swallowed as template failures.
                    await report.ArchiveAsync(source, cancellationToken);
                    string[] warnings = EmailTemplateRules.CompatibilityWarnings(source.EmailTemplateText, source.EmailTemplatePlainText);
                    if (warnings.Length > 0)
                    {
                        warned++;
                        protocol.Append(HandbookReferences.EmailTemplateIssue(string.Join(" ", warnings), source.EmailTemplateId));
                    }

                    Outcome outcome;
                    try
                    {
                        outcome = ImportOne(source, target, cancellationToken);
                    }
                    catch (EmailTemplateRecordException ex)
                    {
                        outcome = Failure(source, ex);
                    }
                    catch (SqlException ex) when (IsRecordConstraintFailure(ex))
                    {
                        outcome = Failure(source, ex);
                    }
                    catch (System.ComponentModel.DataAnnotations.ValidationException ex)
                    {
                        outcome = Failure(source, ex);
                    }

                    switch (outcome.Status)
                    {
                        case "Created":
                            created++;
                            break;
                        case "Updated":
                            updated++;
                            break;
                        case "Unchanged":
                            unchanged++;
                            break;
                        default:
                            failed++;
                            break;
                    }
                    await report.OutcomeAsync(source.EmailTemplateId, source.EmailTemplateGuid, source.EmailTemplateName,
                        outcome.Status, outcome.TargetId, outcome.TargetName, warnings, outcome.Message, cancellationToken);
                }

                lastId = headers[^1].EmailTemplateId;
                logger.LogInformation("Email templates through source ID {LastId}: created {Created}, updated {Updated}, unchanged {Unchanged}, excluded {Excluded}, failed {Failed}",
                    lastId, created, updated, unchanged, excludedCount, failed);
            }

            foreach (string name in unmatchedExclusions.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                logger.LogWarning("ExcludeEmailTemplate contains unmatched source code name {CodeName}", name);
            }
            completed = true;
        }
        finally
        {
            var summary = new
            {
                SchemaVersion = 1,
                Completed = completed,
                SourceHighWaterID = upperId,
                LastCompletedBatchID = lastId,
                Results = new EmailTemplateMigrationResult(created, updated, unchanged, excludedCount, failed, warned),
                UnmatchedExclusions = unmatchedExclusions.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray(),
                Scope = "CMS_EmailTemplate to EmailLibrary_EmailTemplate; library import only",
                Compatibility = "Warnings are heuristic. No imported layout is certified ready to send."
            };
            try
            { await report.SummaryAsync(summary, CancellationToken.None); }
            catch (Exception ex) when (!completed)
            {
                logger.LogError(ex, "Could not write the partial summary; the original migration exception is being propagated.");
            }
            logger.LogInformation("Email-template command completed={Completed}; created {Created}, updated {Updated}, unchanged {Unchanged}, excluded {Excluded}, failed {Failed}, templates with compatibility warnings {Warnings}. Reports: {Reports}",
                completed, created, updated, unchanged, excludedCount, failed, warned, report.DirectoryPath);
        }

        return new EmailTemplateMigrationResult(created, updated, unchanged, excludedCount, failed, warned);
    }

    private Outcome ImportOne(KX13M.CmsEmailTemplate source, EmailTemplateTargetStore store, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (source.EmailTemplateGuid == Guid.Empty)
        {
            throw new EmailTemplateRecordException("Source template has an empty GUID.");
        }
        if (string.IsNullOrWhiteSpace(source.EmailTemplateName))
        {
            throw new EmailTemplateRecordException("Source template has an empty code name.");
        }
        string name = EmailTemplateRules.TargetName(source.EmailTemplateName, store.NameLength);

        using var connection = ConnectionHelper.GetConnection();
        using var transaction = new CMSTransactionScope(connection);
        var existing = store.FindByGuid(source.EmailTemplateGuid);
        if (existing is not null && !EmailTemplateRules.IsOwned(source.EmailTemplateGuid, existing.EmailTemplateDescription))
        {
            throw new EmailTemplateRecordException("The target GUID belongs to a template without this importer's ownership marker. It was not modified.");
        }
        if (store.NameBelongsToOtherRecord(name, existing?.EmailTemplateID ?? 0))
        {
            throw new EmailTemplateRecordException("The target code name belongs to a different template. It was not modified.");
        }
        protocol.FetchedSource(source);
        protocol.FetchedTarget(existing);
        string description = EmailTemplateRules.Description(source.EmailTemplateGuid, source.EmailTemplateDescription);
        if (existing is not null && existing.EmailTemplateName == name &&
            existing.EmailTemplateDisplayName == source.EmailTemplateDisplayName &&
            (existing.EmailTemplateCode ?? "") == (source.EmailTemplateText ?? "") &&
            existing.EmailTemplateDescription == description)
        {
            transaction.Commit();
            return new Outcome("Unchanged", existing.EmailTemplateID, name, null);
        }

        var mapped = mapper.Map(source, existing);
        protocol.MappedTarget(mapped);
        if (!mapped.Success || mapped.Item is null)
        {
            throw new EmailTemplateRecordException("Mapper validation failed; see the migration protocol.");
        }
        var template = mapped.Item;
        template.EmailTemplateName = name;
        store.Validate(template);
        token.ThrowIfCancellationRequested();
        EmailTemplateInfo.Provider.Set(template);
        transaction.Commit();
        store.Remember(template);
        protocol.Success(source, template, mapped);
        logger.LogDebug("Email template {SourceId}: {Action}, target {TargetId}", source.EmailTemplateId,
            mapped.NewInstance ? "Created" : "Updated", template.EmailTemplateID);
        return new Outcome(mapped.NewInstance ? "Created" : "Updated", template.EmailTemplateID, name, null);
    }

    private Outcome Failure(KX13M.CmsEmailTemplate source, Exception exception)
    {
        protocol.Append(HandbookReferences.EmailTemplateIssue(exception.Message, source.EmailTemplateId));
        logger.LogError("Email template {SourceId} failed: {Reason}", source.EmailTemplateId, exception.Message);
        return new Outcome("Failed", null, null, exception.Message);
    }

    private static bool IsRecordConstraintFailure(SqlException exception) =>
        exception.Errors.Cast<SqlError>().All(error => error.Number is 2601 or 2627 or 515 or 547 or 8152 or 2628 or 3621);

    private sealed record Outcome(string Status, int? TargetId, string? TargetName, string? Message);
}

public sealed class CmsEmailTemplateMapper(
    ILogger<CmsEmailTemplateMapper> logger,
    PrimaryKeyMappingContext primaryKeyMappingContext,
    IProtocol protocol)
    : EntityMapperBase<KX13M.CmsEmailTemplate, EmailTemplateInfo>(logger, primaryKeyMappingContext, protocol)
{
    protected override EmailTemplateInfo CreateNewInstance(KX13M.CmsEmailTemplate source,
        MappingHelper mappingHelper, AddFailure addFailure) => new()
        {
            EmailTemplateGUID = mappingHelper.Require(source.EmailTemplateGuid, nameof(source.EmailTemplateGuid))
        };

    protected override EmailTemplateInfo MapInternal(KX13M.CmsEmailTemplate source, EmailTemplateInfo target,
        bool newInstance, MappingHelper mappingHelper, AddFailure addFailure)
    {
        // The handler assigns the deterministic code name after reading actual target field lengths.
        target.EmailTemplateDisplayName = source.EmailTemplateDisplayName;
        target.EmailTemplateCode = source.EmailTemplateText ?? "";
        target.EmailTemplateDescription = EmailTemplateRules.Description(source.EmailTemplateGuid, source.EmailTemplateDescription);
        return target;
    }
}

/// <summary>Pure rules; never evaluate legacy K13 macro expressions.</summary>
public static class EmailTemplateRules
{
    public static string OwnerMarker(Guid guid) => $"[K13EmailTemplateMigration:v1:{guid:D}]";

    public static bool IsOwned(Guid sourceGuid, string? description) =>
        description?.StartsWith(OwnerMarker(sourceGuid) + "\n", StringComparison.Ordinal) == true;

    public static string Description(Guid guid, string? original) => OwnerMarker(guid) + "\n" + (original ?? "");

    // Preserve the source code name exactly; never truncate or add a scope/GUID suffix.
    public static string TargetName(string original, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(original))
        {
            throw new EmailTemplateRecordException("Source template has an empty code name.");
        }
        if (original.Length > maxLength)
        {
            throw new EmailTemplateRecordException("The source code name exceeds the target field length. It was not shortened or imported.");
        }
        return original;
    }

    public static string[] CompatibilityWarnings(string? html, string? plainText)
    {
        var warnings = new List<string>();
        if (string.IsNullOrWhiteSpace(html))
        {
            warnings.Add("HTML body is empty; plain text is preserved in source.jsonl, not converted to HTML.");
        }
        string body = html ?? "";
        if (body.Contains("{%", StringComparison.Ordinal) || body.Contains("{$", StringComparison.Ordinal) ||
            body.Contains("{#", StringComparison.Ordinal) || body.Contains("##", StringComparison.Ordinal) ||
            (!string.IsNullOrEmpty(plainText) && (plainText.Contains("{%", StringComparison.Ordinal) ||
                plainText.Contains("{$", StringComparison.Ordinal) || plainText.Contains("{#", StringComparison.Ordinal))))
        {
            warnings.Add("Possible legacy dynamic expressions: preserved without conversion or evaluation.");
        }
        if (body.Contains("~/", StringComparison.Ordinal) || body.Contains("/getmedia/", StringComparison.OrdinalIgnoreCase) ||
                    body.Contains("/getattachment/", StringComparison.OrdinalIgnoreCase) ||
                    body.Contains("src=\"/", StringComparison.OrdinalIgnoreCase) || body.Contains("href=\"/", StringComparison.OrdinalIgnoreCase) ||
                    body.Contains("src='/", StringComparison.OrdinalIgnoreCase) || body.Contains("href='/", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add("Possible legacy or relative asset/link URL: preserved without rewriting.");
        }
        return warnings.ToArray();
    }
}

/// <summary>API persistence; SQL is used for schema metadata, a session lock and a temporary identity index.</summary>
public sealed class EmailTemplateTargetStore : IAsyncDisposable
{
    private readonly SqlConnection lockConnection;
    private readonly Dictionary<string, int> fieldLengths = new(StringComparer.OrdinalIgnoreCase);
    private bool lockHeld;

    public EmailTemplateTargetStore(string connectionString) => lockConnection = new SqlConnection(connectionString);

    public int NameLength => fieldLengths[nameof(EmailTemplateInfo.EmailTemplateName)];

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await lockConnection.OpenAsync(cancellationToken);
        await using (var command = lockConnection.CreateCommand())
        {
            command.CommandText = """
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock
                    @Resource = N'KenticoMigration.EmailTemplate.v1',
                    @LockMode = N'Exclusive', @LockOwner = N'Session', @LockTimeout = 0;
                SELECT @result;
                """;
            int result = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
            if (result < 0)
            {
                throw new InvalidOperationException("Another email-template migration is running, or the application lock could not be acquired.");
            }
            lockHeld = true;
        }

        await using var schemaCommand = lockConnection.CreateCommand();
        schemaCommand.CommandText = """
            SELECT c.name, c.max_length, TYPE_NAME(c.system_type_id) AS TypeName
            FROM sys.columns AS c
            WHERE c.object_id = OBJECT_ID(N'dbo.EmailLibrary_EmailTemplate');
            """;
        await using var reader = await schemaCommand.ExecuteReaderAsync(cancellationToken);
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync(cancellationToken))
        {
            string name = reader.GetString(0);
            columns.Add(name);
            string type = reader.GetString(2);
            if (type is "nvarchar" or "nchar")
            {
                int size = reader.GetInt16(1);
                fieldLengths[name] = size < 0 ? int.MaxValue : size / 2;
            }
        }

        string[] required = [nameof(EmailTemplateInfo.EmailTemplateID), nameof(EmailTemplateInfo.EmailTemplateGUID),
            nameof(EmailTemplateInfo.EmailTemplateName), nameof(EmailTemplateInfo.EmailTemplateDisplayName),
            nameof(EmailTemplateInfo.EmailTemplateCode), nameof(EmailTemplateInfo.EmailTemplateDescription)];
        foreach (string column in required)
        {
            if (!columns.Contains(column))
            {
                throw new InvalidOperationException($"Target schema is incompatible: missing EmailLibrary_EmailTemplate.{column}.");
            }
        }
        foreach (string column in required.Skip(2))
        {
            if (!fieldLengths.ContainsKey(column))
            {
                throw new InvalidOperationException($"Target field {column} must be nvarchar/nchar for lossless template migration.");
            }
        }
        if (DataClassInfoProvider.GetDataClassInfo("EmailLibrary.EmailTemplate") is null)
        {
            throw new InvalidOperationException("The target email-template system class is unavailable.");
        }
        await reader.DisposeAsync();
        // One narrow database-side scan. GUID lookups must not scan the growing target table for every source row.
        // Tempdb holds the index; no target schema/index is changed and no HTML bodies are loaded here.
        await using var indexCommand = lockConnection.CreateCommand();
        indexCommand.CommandTimeout = 120;
        indexCommand.CommandText = """
            SELECT CONVERT(int, EmailTemplateID) AS EmailTemplateID, EmailTemplateGUID, EmailTemplateName
            INTO #K13EmailTemplateIdentity
            FROM dbo.EmailLibrary_EmailTemplate;
            CREATE INDEX IX_K13EmailTemplateIdentity_GUID ON #K13EmailTemplateIdentity(EmailTemplateGUID);
            CREATE INDEX IX_K13EmailTemplateIdentity_Name ON #K13EmailTemplateIdentity(EmailTemplateName);
            """;
        await indexCommand.ExecuteNonQueryAsync(cancellationToken);
    }

    public EmailTemplateInfo? FindByGuid(Guid guid)
    {
        using var command = lockConnection.CreateCommand();
        command.CommandText = "SELECT TOP (2) EmailTemplateID FROM #K13EmailTemplateIdentity WHERE EmailTemplateGUID=@guid;";
        command.Parameters.Add("@guid", System.Data.SqlDbType.UniqueIdentifier).Value = guid;
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }
        int id = reader.GetInt32(0);
        if (reader.Read())
        {
            throw new EmailTemplateRecordException("Target has duplicate template GUIDs; no matching record was modified.");
        }
        reader.Close();
        // Query by primary key, rather than cached Get(ID/GUID), without accumulating all target HTML bodies.
        var template = EmailTemplateInfo.Provider.Get()
            .WhereEquals(nameof(EmailTemplateInfo.EmailTemplateID), id).TopN(1).FirstOrDefault();
        if (template is not null && template.EmailTemplateGUID != guid)
        {
            throw new EmailTemplateRecordException("Target identity changed while the command was running. Retry against a stable target.");
        }
        return template;
    }

    public bool NameBelongsToOtherRecord(string name, int currentId)
    {
        using var command = lockConnection.CreateCommand();
        command.CommandText = "SELECT TOP (1) EmailTemplateID FROM #K13EmailTemplateIdentity WHERE EmailTemplateName=@name AND EmailTemplateID<>@id;";
        command.Parameters.Add("@name", System.Data.SqlDbType.NVarChar, NameLength).Value = name;
        command.Parameters.Add("@id", System.Data.SqlDbType.Int).Value = currentId;
        return command.ExecuteScalar() is not null;
    }

    public void Remember(EmailTemplateInfo template)
    {
        using var command = lockConnection.CreateCommand();
        command.CommandText = """
            UPDATE #K13EmailTemplateIdentity
            SET EmailTemplateGUID=@guid, EmailTemplateName=@name WHERE EmailTemplateID=@id;
            IF @@ROWCOUNT=0
                INSERT INTO #K13EmailTemplateIdentity(EmailTemplateID,EmailTemplateGUID,EmailTemplateName)
                VALUES(@id,@guid,@name);
            """;
        command.Parameters.Add("@guid", System.Data.SqlDbType.UniqueIdentifier).Value = template.EmailTemplateGUID;
        command.Parameters.Add("@name", System.Data.SqlDbType.NVarChar, NameLength).Value = template.EmailTemplateName;
        command.Parameters.Add("@id", System.Data.SqlDbType.Int).Value = template.EmailTemplateID;
        command.ExecuteNonQuery();
    }

    public void Validate(EmailTemplateInfo template)
    {
        Check(nameof(template.EmailTemplateName), template.EmailTemplateName, true);
        Check(nameof(template.EmailTemplateDisplayName), template.EmailTemplateDisplayName, true);
        Check(nameof(template.EmailTemplateDescription), template.EmailTemplateDescription, false);
        Check(nameof(template.EmailTemplateCode), template.EmailTemplateCode, false);
    }

    private void Check(string name, string? value, bool required)
    {
        if (required && string.IsNullOrWhiteSpace(value))
        {
            throw new EmailTemplateRecordException($"{name} is empty.");
        }
        if ((value?.Length ?? 0) > fieldLengths[name])
        {
            throw new EmailTemplateRecordException($"{name} exceeds the target field length; the importer will not truncate it.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (lockHeld && lockConnection.State == System.Data.ConnectionState.Open)
            {
                await using var command = lockConnection.CreateCommand();
                command.CommandTimeout = 10;
                command.CommandText = "EXEC sys.sp_releaseapplock @Resource=N'KenticoMigration.EmailTemplate.v1', @LockOwner=N'Session';";
                await command.ExecuteNonQueryAsync(CancellationToken.None);
            }
        }
        catch (SqlException)
        {
            // Do not mask an original migration error with a lock-release connection failure.
            // Evict this session rather than returning a possibly locked session to the pool.
            SqlConnection.ClearPool(lockConnection);
        }
        finally
        {
            await lockConnection.DisposeAsync();
        }
    }
}

public sealed class EmailTemplateRecordException(string message) : Exception(message);

/// <summary>Streaming JSON Lines: no list of HTML bodies or outcomes is accumulated in memory.</summary>
public sealed class EmailTemplateReport : IAsyncDisposable
{
    private static readonly byte[] newLine = [(byte)'\n'];
    private readonly FileStream sourceStream;
    private readonly FileStream outcomeStream;
    public string DirectoryPath { get; }

    public EmailTemplateReport(string directory)
    {
        DirectoryPath = Path.Combine(Path.GetFullPath(directory),
            $"{DateTime.UtcNow:yyyyMMddTHHmmssfffZ}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(DirectoryPath);
        sourceStream = Open("source.jsonl");
        try
        { outcomeStream = Open("results.jsonl"); }
        catch { sourceStream.Dispose(); throw; }
    }

    private FileStream Open(string name) => new(Path.Combine(DirectoryPath, name), FileMode.CreateNew,
        FileAccess.Write, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);

    public Task ArchiveAsync(KX13M.CmsEmailTemplate source, CancellationToken token) => WriteLineAsync(sourceStream, new
    {
        SchemaVersion = 1,
        source.EmailTemplateId,
        source.EmailTemplateGuid,
        source.EmailTemplateName,
        source.EmailTemplateDisplayName,
        source.EmailTemplateSiteId,
        source.EmailTemplateSite?.SiteName,
        source.EmailTemplateDescription,
        source.EmailTemplateLastModified,
        source.EmailTemplateText,
        source.EmailTemplatePlainText,
        source.EmailTemplateSubject,
        source.EmailTemplateFrom,
        source.EmailTemplateCc,
        source.EmailTemplateBcc,
        source.EmailTemplateReplyTo,
        source.EmailTemplateType
    }, token);

    public Task OutcomeAsync(int sourceId, Guid guid, string codeName, string status,
        int? targetId, string? targetName, string[] warnings, string? message, CancellationToken token) =>
        WriteLineAsync(outcomeStream, new
        {
            SourceID = sourceId,
            SourceGUID = guid,
            SourceCodeName = codeName,
            Status = status,
            TargetID = targetId,
            TargetCodeName = targetName,
            Warnings = warnings,
            Message = message
        }, token);

    public async Task SummaryAsync(object summary, CancellationToken token)
    {
        await using var stream = Open("summary.json");
        await JsonSerializer.SerializeAsync(stream, summary, cancellationToken: token);
        await stream.FlushAsync(token);
    }

    private static async Task WriteLineAsync<T>(FileStream stream, T value, CancellationToken token)
    {
        await JsonSerializer.SerializeAsync(stream, value, cancellationToken: token);
        await stream.WriteAsync(newLine, token);
        // Complete source archive records are flushed before the corresponding target save is attempted.
        await stream.FlushAsync(token);
    }

    public async ValueTask DisposeAsync()
    {
        try
        { await sourceStream.DisposeAsync(); }
        finally { await outcomeStream.DisposeAsync(); }
    }
}
