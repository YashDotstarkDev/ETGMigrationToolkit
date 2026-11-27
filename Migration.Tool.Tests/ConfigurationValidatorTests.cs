using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Migration.Tool.CLI;
using Migration.Tool.Common;
using Migration.Tool.Common.Services;
using Migration.Tool.Core.KX13.Handlers;
using Migration.Tool.KX13.Models;

namespace Migration.Tool.Tests;

public class ConfigurationValidatorTests
{
    [Fact]
    public void GetValidationErrors_WhenCommerceConfigurationSectionDoesNotExist_ShouldNotReturnValidationErrors()
    {
        // Arrange - Create configuration without CommerceConfiguration section
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Settings:KxConnectionString"] = "Server=localhost;Database=Kentico;",
                ["Settings:XbyKDirPath"] = "C:\\XbyK",
                ["Settings:XbyKApiSettings:ConnectionStrings:CMSConnectionString"] = "Server=localhost;Database=XbyK;"
            })
            .Build();

        // Act
        var errors = ConfigurationValidator.GetValidationErrors(configuration).ToList();

        // Assert - Should not contain CommerceConfiguration validation error
        Assert.DoesNotContain(errors, e => e.Message.Contains("CommerceConfiguration"));
    }

    [Fact]
    public void GetValidationErrors_WhenCommerceConfigurationExistsWithEmptySiteNames_ShouldReturnValidationError()
    {
        // Arrange - Create configuration with CommerceConfiguration section containing empty site name
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Settings:KxConnectionString"] = "Server=localhost;Database=Kentico;",
                ["Settings:XbyKDirPath"] = "C:\\XbyK",
                ["Settings:XbyKApiSettings:ConnectionStrings:CMSConnectionString"] = "Server=localhost;Database=XbyK;",
                ["Settings:CommerceConfiguration:CommerceSiteNames:0"] = "" // Empty value
            })
            .Build();

        // Act
        var errors = ConfigurationValidator.GetValidationErrors(configuration).ToList();

        // Assert - Should contain validation error for empty site names
        Assert.Contains(errors, e => e.Message.Contains("CommerceConfiguration:CommerceSiteNames") &&
                                     e.Message.Contains("cannot contain empty or whitespace values"));
    }

    [Fact]
    public void GetValidationErrors_WhenCommerceConfigurationExistsWithValidSiteNames_ShouldNotReturnCommerceValidationErrors()
    {
        // Arrange - Create configuration with valid CommerceConfiguration
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Settings:KxConnectionString"] = "Server=localhost;Database=Kentico;",
                ["Settings:XbyKDirPath"] = "C:\\XbyK",
                ["Settings:XbyKApiSettings:ConnectionStrings:CMSConnectionString"] = "Server=localhost;Database=XbyK;",
                ["Settings:CommerceConfiguration:CommerceSiteNames:0"] = "MySite"
            })
            .Build();

        // Act
        var errors = ConfigurationValidator.GetValidationErrors(configuration).ToList();

        // Assert - Should not contain CommerceConfiguration validation errors
        Assert.DoesNotContain(errors, e => e.Message.Contains("CommerceConfiguration:CommerceSiteNames") &&
                                           e.Message.Contains("must contain at least one site name"));
        Assert.DoesNotContain(errors, e => e.Message.Contains("CommerceConfiguration:CommerceSiteNames") &&
                                           e.Message.Contains("cannot contain empty or whitespace values"));
    }
}


public class EmailTemplateCommandTests
{
    [Fact]
    public void StandaloneEmailTemplateCommandHasNoCommandDependencies()
    {
        bool bypass = false;
        var (master, commands) = new CommandParser().Parse(new Queue<string>(["migrate", "--email-template"]), ref bypass);
        Assert.Equal(MasterCommand.Migrate, master);
        Assert.IsType<MigrateEmailTemplatesCommand>(Assert.Single(commands));
        Assert.Empty(commands[0].Dependencies);
        Assert.False(bypass);
    }

    [Fact]
    public void BypassFlagDoesNotRemoveTheEmailCommand()
    {
        bool bypass = false;
        var (_, commands) = new CommandParser().Parse(new Queue<string>(
            ["migrate", "--email-template", "--bypass-dependency-check"]), ref bypass);
        Assert.True(bypass);
        Assert.IsType<MigrateEmailTemplatesCommand>(Assert.Single(commands));
    }

    [Fact]
    public void RepeatedEmailFlagRunsOnlyOnce()
    {
        bool bypass = false;
        var (_, commands) = new CommandParser().Parse(new Queue<string>(
            ["migrate", "--email-template", "--email-template"]), ref bypass);
        Assert.Single(commands);
    }

    [Fact]
    public void ExistingFormsCommandDoesNotSelectEmailTemplates()
    {
        bool bypass = false;
        var (_, commands) = new CommandParser().Parse(new Queue<string>(["migrate", "--forms"]), ref bypass);
        Assert.DoesNotContain(commands, c => c is MigrateEmailTemplatesCommand);
    }

    [Fact]
    public void FullRequestedCommandHasSatisfiedDependenciesAndEmailRunsLast()
    {
        const string flags = "migrate --sites --custom-modules --custom-tables --categories --users --members --forms --media-libraries --page-types --pages --type-restrictions --settings-keys --contact-management --data-protection --customers --orders --email-template";
        bool bypass = false;
        var (_, commands) = new CommandParser().Parse(new Queue<string>(flags.Split(' ')), ref bypass);
        var ordered = commands.OrderBy(c => c.Rank).ToList();
        Assert.IsType<MigrateEmailTemplatesCommand>(ordered[^1]);
        var satisfied = new HashSet<Type>();
        foreach (var command in ordered)
        {
            Assert.All(command.Dependencies, dependency => Assert.Contains(dependency, satisfied));
            satisfied.Add(command.GetType());
        }
        Assert.False(bypass);
    }
}


public class EmailTemplateReportTests
{
    [Fact]
    public async Task StreamsLargeBodiesAndPreservesPropertiesOutsideTheTargetTemplateSchema()
    {
        string root = Path.Combine(Path.GetTempPath(), "email-template-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            string directory;
            await using (var report = new EmailTemplateReport(root))
            {
                directory = report.DirectoryPath;
                string body = new('x', 65536);
                for (int i = 1; i <= 1000; i++)
                {
                    var source = new CmsEmailTemplate
                    {
                        EmailTemplateId = i,
                        EmailTemplateGuid = Guid.NewGuid(),
                        EmailTemplateName = "Template" + i,
                        EmailTemplateDisplayName = "Display" + i,
                        EmailTemplateText = body,
                        EmailTemplateSubject = "Original subject",
                        EmailTemplatePlainText = "Original plain text",
                        EmailTemplateFrom = "noreply@example.test"
                    };
                    await report.ArchiveAsync(source, CancellationToken.None);
                    await report.OutcomeAsync(i, source.EmailTemplateGuid, source.EmailTemplateName,
                        "Created", i, "Target" + i, [], null, CancellationToken.None);
                }
                await report.SummaryAsync(new { Completed = true }, CancellationToken.None);
            }

            Assert.Equal(1000, File.ReadLines(Path.Combine(directory, "source.jsonl")).Count());
            Assert.Equal(1000, File.ReadLines(Path.Combine(directory, "results.jsonl")).Count());
            using var first = JsonDocument.Parse(File.ReadLines(Path.Combine(directory, "source.jsonl")).First());
            Assert.Equal(65536, first.RootElement.GetProperty("EmailTemplateText").GetString()!.Length);
            Assert.Equal("Original subject", first.RootElement.GetProperty("EmailTemplateSubject").GetString());
            Assert.Equal("Original plain text", first.RootElement.GetProperty("EmailTemplatePlainText").GetString());
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}


public class EmailTemplateRulesTests
{
    [Fact]
    public void ExclusionsIdentityAndLargeNameSetRemainCorrect()
    {
        int passed = 0;
        void Check(bool value, string message)
        {
            if (!value)
            {
                throw new Exception(message);
            }
            passed++;
        }
        void Throws(Action action, string message)
        {
            try
            { action(); }
            catch (ArgumentException) { passed++; return; }
            throw new Exception(message);
        }

        var exclusions = EmailTemplateMigrationOptions.ParseExclusions("  ETG.One ;etg.one|ETG.Two,, ");
        Check(exclusions.Count == 2 && exclusions.Contains("etg.ONE"), "Exclusions must trim, deduplicate and ignore case.");
        Check(EmailTemplateMigrationOptions.ParseExclusions(null).Count == 0, "Null exclusions.");
        Check(EmailTemplateMigrationOptions.ParseExclusions("").Count == 0, "Empty exclusions.");
        new EmailTemplateMigrationOptions().Validate();
        Throws(() => new EmailTemplateMigrationOptions { BatchSize = 0 }.Validate(), "Zero batch.");
        Throws(() => new EmailTemplateMigrationOptions { BatchSize = 2001 }.Validate(), "Excessive batch.");
        Throws(() => new EmailTemplateMigrationOptions { SourceCommandTimeoutSeconds = 0 }.Validate(), "Zero timeout.");
        Throws(() => new EmailTemplateMigrationOptions { ReportDirectory = " " }.Validate(), "Empty report path.");

        Guid guid = Guid.Parse("73a08bfe-b0e8-47fa-88ce-323c1c22c3a1");
        string name = EmailTemplateRules.TargetName("Ecommerce.AutomaticRegistration", 100);
        Check(name == "Ecommerce.AutomaticRegistration", "Preserve dots and spelling.");
        Check(name == EmailTemplateRules.TargetName(name, 100), "Preserve name on repeated calls.");
        Check(EmailTemplateRules.TargetName("MixedCase.Name", 100) == "MixedCase.Name", "Preserve case.");
        Check(EmailTemplateRules.TargetName("Name_With_Underscores", 100) == "Name_With_Underscores", "Preserve underscores.");
        Check(EmailTemplateRules.TargetName(new string('A', 100), 100).Length == 100, "Exact field limit.");
        try
        {
            EmailTemplateRules.TargetName(new string('A', 101), 100);
            throw new Exception("Accepted an oversized name.");
        }
        catch (EmailTemplateRecordException)
        {
            passed++;
        }
        try
        {
            EmailTemplateRules.TargetName(" ", 100);
            throw new Exception("Accepted an empty name.");
        }
        catch (EmailTemplateRecordException)
        {
            passed++;
        }

        string description = EmailTemplateRules.Description(guid, "Original description");
        Check(EmailTemplateRules.IsOwned(guid, description), "Ownership round-trip.");
        Check(!EmailTemplateRules.IsOwned(Guid.NewGuid(), description), "Other GUID must not match ownership.");
        Check(!EmailTemplateRules.IsOwned(guid, "Original description"), "Do not adopt unrelated templates.");
        Check(!EmailTemplateRules.IsOwned(guid, EmailTemplateRules.OwnerMarker(guid) + "other text"), "Marker boundary.");
        Check(EmailTemplateRules.CompatibilityWarnings("<p>Static</p>", "Static").Length == 0, "Static body.");
        Check(EmailTemplateRules.CompatibilityWarnings("<p>{% FirstName %}</p>", null).Length > 0, "Legacy macro.");
        Check(EmailTemplateRules.CompatibilityWarnings("<img src='/getmedia/file'>", null).Length > 0, "Legacy media URL.");
        Check(EmailTemplateRules.CompatibilityWarnings(null, "plain").Length > 0, "Plain-text-only template is flagged.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < 100000; i++)
        {
            string generated = EmailTemplateRules.TargetName("Template." + i, 100);
            if (!names.Add(generated))
            {
                throw new Exception($"Collision at {i}");
            }
        }
        Check(names.Count == 100000, "100,000 distinct source names preserved.");

        Assert.Equal(23, passed);
    }
}
