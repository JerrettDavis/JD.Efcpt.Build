using System.Text.RegularExpressions;
using System.Xml.Linq;
using JD.Efcpt.Build.Core;
using JD.Efcpt.Build.Core.ConnectionStrings;
using JD.Efcpt.Build.Core.Logging;
using JD.Efcpt.Build.Tasks.Chains;
using JD.Efcpt.Build.Tasks.ConnectionStrings;
using JD.Efcpt.Build.Tasks.Decorators;
using JD.Efcpt.Build.Tasks.Extensions;
using Microsoft.Build.Framework;
using PatternKit.Behavioral.Strategy;
using Task = Microsoft.Build.Utilities.Task;

namespace JD.Efcpt.Build.Tasks;

/// <summary>
/// MSBuild task that resolves the SQL project to use and locates efcpt configuration, renaming, and template inputs.
/// </summary>
/// <remarks>
/// <para>
/// This task is the first stage of the efcpt MSBuild pipeline. It selects a single SQL project file
/// (<c>.sqlproj</c> or <c>.csproj</c>/<c>.fsproj</c> using a supported SQL SDK)
/// associated with the current project and probes for configuration artifacts in the following order:
/// <list type="number">
///   <item><description>Explicit override properties (<see cref="SqlProjOverride"/>, <see cref="ConfigOverride"/>, <see cref="RenamingOverride"/>, <see cref="TemplateDirOverride"/>) when they contain an explicit path.</description></item>
///   <item><description>Files or directories next to the consuming project (<see cref="ProjectDirectory"/>).</description></item>
///   <item><description>Files or directories located under <see cref="SolutionDir"/> when <see cref="ProbeSolutionDir"/> evaluates to <c>true</c>.</description></item>
///   <item><description>Packaged defaults under <see cref="DefaultsRoot"/> (typically the <c>Defaults</c> folder from the NuGet package).</description></item>
/// </list>
/// If resolution fails for any of the inputs, the task throws an exception and the build fails.
/// </para>
/// <para>
/// For the SQL project reference, the task inspects <see cref="ProjectReferences"/> and enforces that exactly
/// one SQL project reference is present unless <see cref="SqlProjOverride"/> is supplied. The resolved
/// path is validated on disk.
/// </para>
/// <para>
/// When <see cref="DumpResolvedInputs"/> evaluates to <c>true</c>, a <c>resolved-inputs.json</c> file is
/// written to <see cref="OutputDir"/> containing the resolved paths. This is primarily intended for
/// debugging and diagnostics.
/// </para>
/// </remarks>
#if NET7_0_OR_GREATER
public sealed partial class ResolveSqlProjAndInputs : Task
#else
public sealed class ResolveSqlProjAndInputs : Task
#endif
{
    /// <summary>
    /// Full path to the consuming project file.
    /// </summary>
    [Required]
    public string ProjectFullPath { get; set; } = "";

    /// <summary>
    /// Directory that contains the consuming project file.
    /// </summary>
    [Required]
    public string ProjectDirectory { get; set; } = "";

    /// <summary>
    /// Active build configuration (for example <c>Debug</c> or <c>Release</c>).
    /// </summary>
    [Required]
    public string Configuration { get; set; } = "";

    /// <summary>
    /// Project references of the consuming project.
    /// </summary>
    /// <remarks>
    /// The task inspects this item group to locate a single SQL project reference when
    /// <see cref="SqlProjOverride"/> is not provided.
    /// </remarks>
    public ITaskItem[] ProjectReferences { get; set; } = [];

    /// <summary>
    /// Optional override path for the SQL project to use.
    /// </summary>
    /// <value>
    /// When set to a non-empty explicit path (rooted or containing a directory separator), this value
    /// is resolved against <see cref="ProjectDirectory"/> and used instead of probing
    /// <see cref="ProjectReferences"/>.
    /// </value>
    [ProfileInput]
    public string SqlProjOverride { get; set; } = "";

    /// <summary>
    /// Optional override path for the efcpt configuration JSON file.
    /// </summary>
    [ProfileInput]
    public string ConfigOverride { get; set; } = "";

    /// <summary>
    /// Optional override path for the efcpt renaming JSON file.
    /// </summary>
    [ProfileInput]
    public string RenamingOverride { get; set; } = "";

    /// <summary>
    /// Optional override path for the efcpt template directory.
    /// </summary>
    [ProfileInput]
    public string TemplateDirOverride { get; set; } = "";

    /// <summary>
    /// Optional explicit connection string override. When set, connection string mode is used instead of .sqlproj mode.
    /// </summary>
    public string EfcptConnectionString { get; set; } = "";

    /// <summary>
    /// Optional path to appsettings.json file containing connection strings.
    /// </summary>
    public string EfcptAppSettings { get; set; } = "";

    /// <summary>
    /// Optional path to app.config or web.config file containing connection strings.
    /// </summary>
    public string EfcptAppConfig { get; set; } = "";

    /// <summary>
    /// Connection string key name to use from configuration files. Defaults to "DefaultConnection".
    /// </summary>
    public string EfcptConnectionStringName { get; set; } = "DefaultConnection";

    /// <summary>
    /// Optional pluggable connection-string source key (for example <c>env</c>,
    /// <c>azure-keyvault</c>, <c>aws-secrets</c>). When set, connection string resolution is
    /// fail-closed: the named <see cref="IConnectionStringSource"/> is resolved and used, and any
    /// non-success outcome throws instead of falling back to file/.sqlproj resolution. When empty
    /// (the default), behavior is unchanged from today.
    /// </summary>
    public string EfcptConnectionStringSource { get; set; } = "";

    /// <summary>
    /// Overrides the environment variable name read by the <c>env</c> connection-string source.
    /// Only used when <see cref="EfcptConnectionStringSource"/> is <c>env</c>. Defaults to
    /// <c>EFCPT_CONNECTION_STRING</c> when not set.
    /// </summary>
    public string EfcptConnectionStringEnvVar { get; set; } = "";

    /// <summary>
    /// The Azure Key Vault URI. Only used when <see cref="EfcptConnectionStringSource"/> is
    /// <c>azure-keyvault</c>.
    /// </summary>
    public string EfcptKeyVaultUri { get; set; } = "";

    /// <summary>
    /// The Azure Key Vault secret name. Only used when <see cref="EfcptConnectionStringSource"/>
    /// is <c>azure-keyvault</c>.
    /// </summary>
    public string EfcptKeyVaultSecretName { get; set; } = "";

    /// <summary>
    /// Optional Azure Key Vault secret version. Only used when
    /// <see cref="EfcptConnectionStringSource"/> is <c>azure-keyvault</c>.
    /// </summary>
    public string EfcptKeyVaultSecretVersion { get; set; } = "";

    /// <summary>
    /// The AWS Secrets Manager secret id (name or ARN). Only used when
    /// <see cref="EfcptConnectionStringSource"/> is <c>aws-secrets</c>.
    /// </summary>
    public string EfcptAwsSecretId { get; set; } = "";

    /// <summary>
    /// The AWS region containing the secret. Only used when
    /// <see cref="EfcptConnectionStringSource"/> is <c>aws-secrets</c>.
    /// </summary>
    public string EfcptAwsRegion { get; set; } = "";

    /// <summary>
    /// Optional JSON key to extract from an AWS Secrets Manager secret whose value is a JSON
    /// object rather than a plain string. Only used when <see cref="EfcptConnectionStringSource"/>
    /// is <c>aws-secrets</c>.
    /// </summary>
    public string EfcptAwsSecretJsonKey { get; set; } = "";

    /// <summary>
    /// Controls whether connection-string source resolution avoids any network-dependent source
    /// (for example Azure Key Vault or AWS Secrets Manager).
    /// </summary>
    /// <value>
    /// Interpreted case-insensitively via the same truthy convention as other boolean-like
    /// properties (see <see cref="Extensions.StringExtensions.IsTrue"/>). Also honours the
    /// <c>EFCPT_OFFLINE</c> environment variable - if either is truthy, offline mode is enabled,
    /// mirroring <c>RunEfcpt.OfflineMode</c>. Defaults to <c>"false"</c>.
    /// </value>
    public string OfflineMode { get; set; } = "false";

    /// <summary>
    /// Additional directories to search for a satellite connection-string-source assembly,
    /// beyond the bundled <c>connstr-sources/{key}/</c> folder next to the task assembly.
    /// Typically populated from the <c>EfcptConnectionStringSourceSearchPath</c> MSBuild item
    /// group.
    /// </summary>
    public ITaskItem[] ConnectionStringSourceSearchPaths { get; set; } = [];

    /// <summary>
    /// Solution directory to probe when searching for configuration, renaming, and template assets.
    /// </summary>
    /// <remarks>
    /// Typically bound to the <c>EfcptSolutionDir</c> MSBuild property. Resolved relative to
    /// <see cref="ProjectDirectory"/> when not rooted.
    /// </remarks>
    public string SolutionDir { get; set; } = "";

    /// <summary>
    /// Solution file path, when building inside a solution.
    /// </summary>
    /// <remarks>
    /// Typically bound to the <c>SolutionPath</c> MSBuild property. Resolved relative to
    /// <see cref="ProjectDirectory"/> when not rooted.
    /// </remarks>
    public string SolutionPath { get; set; } = "";

    /// <summary>
    /// Controls whether the solution directory should be probed when locating configuration assets.
    /// </summary>
    /// <value>
    /// Interpreted similarly to a boolean value; the strings <c>true</c>, <c>1</c>, and <c>yes</c>
    /// enable probing. Defaults to <c>true</c>.
    /// </value>
    public string ProbeSolutionDir { get; set; } = "true";

    /// <summary>
    /// Path to a pre-built DACPAC supplied directly (<c>EfcptDacpac</c>).
    /// </summary>
    /// <value>
    /// When non-empty, SQL project and connection-string discovery is skipped (the DACPAC is already known),
    /// but the configuration, renaming and template inputs are still resolved with the same rules as the SQL
    /// project mode: override, project directory, solution directory, then the shipped defaults.
    /// Defaults to an empty string.
    /// </value>
    public string DacpacPath { get; set; } = "";

    /// <summary>
    /// Output directory that will receive downstream artifacts.
    /// </summary>
    /// <remarks>
    /// This task ensures the directory exists and uses it as the location for
    /// <c>resolved-inputs.json</c> when <see cref="DumpResolvedInputs"/> is enabled.
    /// </remarks>
    [Required]
    public string OutputDir { get; set; } = "";

    /// <summary>
    /// Root directory that contains packaged default configuration and templates.
    /// </summary>
    /// <remarks>
    /// Typically points at the <c>Defaults</c> folder shipped as <c>contentFiles</c> in the NuGet
    /// package. When set, this location is probed after the project and solution directories.
    /// </remarks>
    public string DefaultsRoot { get; set; } = "";

    /// <summary>
    /// Controls whether the task writes a diagnostic JSON file describing resolved inputs.
    /// </summary>
    /// <value>
    /// When interpreted as <c>true</c>, a <c>resolved-inputs.json</c> file is written to
    /// <see cref="OutputDir"/>.
    /// </value>
    public string DumpResolvedInputs { get; set; } = "false";

    /// <summary>
    /// Controls the severity level for SQL project or connection string auto-detection messages.
    /// </summary>
    /// <value>
    /// Valid values: "None", "Info", "Warn", "Error". Defaults to "Info".
    /// </value>
    public string AutoDetectWarningLevel { get; set; } = "Info";

    /// <summary>
    /// Resolved full path to the SQL project to use.
    /// </summary>
    [Output]
    public string SqlProjPath { get; set; } = "";

    /// <summary>
    /// Resolved full path to the configuration JSON file.
    /// </summary>
    [Output]
    public string ResolvedConfigPath { get; set; } = "";

    /// <summary>
    /// Resolved full path to the renaming JSON file.
    /// </summary>
    [Output]
    public string ResolvedRenamingPath { get; set; } = "";

    /// <summary>
    /// Resolved full path to the template directory.
    /// </summary>
    [Output]
    public string ResolvedTemplateDir { get; set; } = "";

    /// <summary>
    /// Resolved connection string (if using connection string mode).
    /// </summary>
    [Output]
    [ProfileOutput(Exclude = true)] // Excluded for security - contains database credentials
    public string ResolvedConnectionString { get; set; } = "";

    /// <summary>
    /// Indicates whether the build will use connection string mode (true) or .sqlproj mode (false).
    /// </summary>
    [Output]
    public string UseConnectionString { get; set; } = "false";

    /// <summary>
    /// Indicates whether the resolved configuration file is the library default (not user-provided).
    /// </summary>
    /// <value>
    /// The string "true" when the configuration was resolved from <see cref="DefaultsRoot"/>;
    /// otherwise "false".
    /// </value>
    [Output]
    public string IsUsingDefaultConfig { get; set; } = "false";

    #region Context Records

    private readonly record struct SqlProjResolutionContext(
        string SqlProjOverride,
        string ProjectDirectory,
        IReadOnlyList<string> SqlProjReferences
    );

    private readonly record struct SqlProjValidationResult(
        bool IsValid,
        string? SqlProjPath,
        string? ErrorMessage
    );

    private readonly record struct ResolutionState(
        string SqlProjPath,
        string ConfigPath,
        string RenamingPath,
        string TemplateDir,
        string ConnectionString,
        bool UseConnectionStringMode,
        string? ConnectionStringSourceKey = null
    );

    #endregion

    #region Strategies

    private static readonly Lazy<Strategy<SqlProjResolutionContext, SqlProjValidationResult>> SqlProjValidationStrategy = new(()
        => Strategy<SqlProjResolutionContext, SqlProjValidationResult>.Create()
            // Branch 1: Explicit override provided
            .When(static (in ctx) =>
                !string.IsNullOrWhiteSpace(ctx.SqlProjOverride))
            .Then((in ctx) =>
            {
                var path = PathUtils.FullPath(ctx.SqlProjOverride, ctx.ProjectDirectory);
                return new SqlProjValidationResult(
                    IsValid: true,
                    SqlProjPath: path,
                    ErrorMessage: null);
            })
            // Branch 2: No SQL project references found
            .When(static (in ctx) =>
                ctx.SqlProjReferences.Count == 0)
            .Then(static (in _) =>
                new SqlProjValidationResult(
                    IsValid: false,
                    SqlProjPath: null,
                    ErrorMessage: "No SQL project ProjectReference found. Add a single .sqlproj or MSBuild.Sdk.SqlProj reference, or set EfcptSqlProj."))
            // Branch 3: Multiple SQL project references (ambiguous)
            .When(static (in ctx) =>
                ctx.SqlProjReferences.Count > 1)
            .Then((in ctx) =>
                new SqlProjValidationResult(
                    IsValid: false,
                    SqlProjPath: null,
                    ErrorMessage:
                    $"Multiple SQL project references detected ({string.Join(", ", ctx.SqlProjReferences)}). Exactly one is allowed; use EfcptSqlProj to disambiguate."))
            // Branch 4: Exactly one reference (success path)
            .Default((in ctx) =>
            {
                var resolved = ctx.SqlProjReferences[0];
                return File.Exists(resolved)
                    ? new SqlProjValidationResult(IsValid: true, SqlProjPath: resolved, ErrorMessage: null)
                    : new SqlProjValidationResult(
                        IsValid: false,
                        SqlProjPath: null,
                        ErrorMessage: $"SQL project ProjectReference not found on disk: {resolved}");
            })
            .Build());

    #endregion

    /// <inheritdoc />
    public override bool Execute()
        => TaskExecutionDecorator.ExecuteWithProfiling(
            this, ExecuteCore, ProfilingHelper.GetProfiler(ProjectFullPath));

    private bool ExecuteCore(TaskExecutionContext ctx)
    {
        // Normalize all string properties to empty string if null.
        // MSBuild on .NET Framework can set properties to null instead of empty string,
        // which causes NullReferenceExceptions in downstream code.
        NormalizeProperties();

        var log = new BuildLog(ctx.Logger, "");

        // Log runtime context for troubleshooting
        var runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;
        log.Detail($"MSBuild Runtime: {runtime}");
        log.Detail($"ProjectReferences Count: {ProjectReferences?.Length ?? 0}");
        log.Detail($"SolutionPath: {SolutionPath}");

        Directory.CreateDirectory(OutputDir);

        ResolutionState resolutionState;
        try
        {
            resolutionState = BuildResolutionState(log);
        }
        catch (ConnectionStringSourceException ex)
        {
            // Fail-closed connection-string source resolution (#188): a source was explicitly
            // selected via EfcptConnectionStringSource and did not resolve successfully. Surface
            // the JD-coded, actionable error and stop - never fall through to file/.sqlproj mode.
            log.Error(ex.Code, ex.Message);
            return false;
        }

        // Set output properties
        SqlProjPath = resolutionState.SqlProjPath;
        ResolvedConfigPath = resolutionState.ConfigPath;
        ResolvedRenamingPath = resolutionState.RenamingPath;
        ResolvedTemplateDir = resolutionState.TemplateDir;
        ResolvedConnectionString = resolutionState.ConnectionString;
        UseConnectionString = resolutionState.UseConnectionStringMode ? "true" : "false";
        IsUsingDefaultConfig = IsConfigFromDefaults(resolutionState.ConfigPath) ? "true" : "false";

        if (DumpResolvedInputs.IsTrue())
            WriteDumpFile(resolutionState);

        log.Detail(resolutionState.UseConnectionStringMode
            ? $"Resolved connection string from: {resolutionState.ConnectionString}"
            : $"Resolved SQL project: {SqlProjPath}");

        return true;
    }

    private TargetContext DetermineMode(BuildLog log)
        => TryExplicitConnectionString(log)
           ?? TrySqlProjDetection(log)
           ?? TryAutoDiscoveredConnectionString(log)
           ?? new(false, "", ""); // Neither found - validation will fail later

    private TargetContext? TryExplicitConnectionString(BuildLog log)
    {
        if (!HasExplicitConnectionConfig())
            return null;

        var connectionString = TryResolveConnectionString(log);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            log.Warn("JD0016", "Explicit connection string configuration provided but failed to resolve. Falling back to .sqlproj detection.");
            return null;
        }

        log.Detail("Using connection string mode due to explicit configuration property");
        var sourceKey = PathUtils.HasValue(EfcptConnectionStringSource) ? EfcptConnectionStringSource : null;
        return new(true, connectionString, "", sourceKey);
    }

    private TargetContext? TrySqlProjDetection(BuildLog log)
    {
        try
        {
            var sqlProjPath = ResolveSqlProjWithValidation(log);
            if (string.IsNullOrWhiteSpace(sqlProjPath))
                return null;

            WarnIfAutoDiscoveredConnectionStringExists(log);
            return new(false, "", sqlProjPath);
        }
        catch (Exception ex)
        {
            // Log detailed exception information to help users diagnose SQL project resolution issues.
            // This is intentionally more verbose than other catch blocks in this file because this
            // specific failure point is commonly reported by users and requires diagnostic context.
            log.Warn($"SQL project detection failed: {ex.Message}");
            log.Detail($"Exception details: {ex}");
            return null;
        }
    }

    private TargetContext? TryAutoDiscoveredConnectionString(BuildLog log)
    {
        var connectionString = TryResolveAutoDiscoveredConnectionString(log);
        if (string.IsNullOrWhiteSpace(connectionString))
            return null;

        var level = MessageLevelHelpers.Parse(AutoDetectWarningLevel, MessageLevel.Info);
        log.Log(level, "No .sqlproj found. Using auto-discovered connection string.", "EFCPT001");
        return new(true, connectionString, "");
    }

    private bool HasExplicitConnectionConfig()
        => PathUtils.HasValue(EfcptConnectionString)
           || PathUtils.HasValue(EfcptAppSettings)
           || PathUtils.HasValue(EfcptAppConfig)
           || PathUtils.HasValue(EfcptConnectionStringSource);

    private void WarnIfAutoDiscoveredConnectionStringExists(BuildLog log)
    {
        var autoDiscoveredConnectionString = TryResolveAutoDiscoveredConnectionString(log);
        if (!string.IsNullOrWhiteSpace(autoDiscoveredConnectionString))
        {
            log.Warn("JD0015",
                "Both .sqlproj and auto-discovered connection strings detected. Using .sqlproj mode (default behavior). " +
                "Set EfcptConnectionString explicitly to use connection string mode.");
        }
    }

    private record TargetContext(bool UseConnectionStringMode, string ConnectionString, string SqlProjPath, string? SourceKey = null);

    private ResolutionState BuildResolutionState(BuildLog log)
    {
        // Step 1: Determine mode using priority-based resolution
        log.Detail("BuildResolutionState: Step 1 - DetermineMode starting");
        var directDacpac = PathUtils.HasValue(DacpacPath);
        TargetContext? targetContext = null;
        try
        {
            // A direct DACPAC needs neither a SQL project nor a connection string.
            targetContext = directDacpac ? new TargetContext(false, "", "") : DetermineMode(log);
        }
        catch (Exception ex)
        {
            log.Warn($"BuildResolutionState: DetermineMode threw: {ex.GetType().Name}: {ex.Message}");
            throw;
        }

        var useConnectionStringMode = targetContext?.UseConnectionStringMode ?? false;
        var connectionString = targetContext?.ConnectionString ?? "";
        var sqlProjPath = targetContext?.SqlProjPath ?? "";
        var connectionStringSourceKey = targetContext?.SourceKey;

        log.Detail($"BuildResolutionState: Step 1 complete - UseConnectionStringMode={useConnectionStringMode}, " +
                   $"ConnectionString={(string.IsNullOrEmpty(connectionString) ? "(empty)" : "(set)")}, " +
                   $"SqlProjPath={(string.IsNullOrEmpty(sqlProjPath) ? "(empty)" : sqlProjPath)}");

        // Step 2: Resolve config file
        log.Detail("BuildResolutionState: Step 2 - ResolveFile for config starting");
        log.Detail($"  ConfigOverride={(ConfigOverride ?? "(null)")}");
        log.Detail($"  ProjectDirectory={(ProjectDirectory ?? "(null)")}");
        log.Detail($"  DefaultsRoot={(DefaultsRoot ?? "(null)")}");
        string configPath;
        try
        {
            configPath = ResolveFile(ConfigOverride ?? "", "efcpt-config.json");
        }
        catch (Exception ex)
        {
            log.Warn($"BuildResolutionState: ResolveFile(config) threw: {ex.GetType().Name}: {ex.Message}");
            throw;
        }
        log.Detail($"BuildResolutionState: Step 2 complete - ConfigPath={configPath}");

        // Step 3: Resolve renaming file
        log.Detail("BuildResolutionState: Step 3 - ResolveFile for renaming starting");
        log.Detail($"  RenamingOverride={(RenamingOverride ?? "(null)")}");
        string renamingPath;
        try
        {
            renamingPath = ResolveFile(
                RenamingOverride ?? "",
                "efcpt.renaming.json",
                "efcpt-renaming.json",
                "efpt.renaming.json");
        }
        catch (Exception ex)
        {
            log.Warn($"BuildResolutionState: ResolveFile(renaming) threw: {ex.GetType().Name}: {ex.Message}");
            throw;
        }
        log.Detail($"BuildResolutionState: Step 3 complete - RenamingPath={renamingPath}");

        // Step 4: Resolve template directory
        log.Detail("BuildResolutionState: Step 4 - ResolveDir for templates starting");
        log.Detail($"  TemplateDirOverride={(TemplateDirOverride ?? "(null)")}");
        string templateDir;
        try
        {
            templateDir = ResolveDir(
                TemplateDirOverride ?? "",
                "Template",
                "CodeTemplates",
                "Templates");
        }
        catch (Exception ex)
        {
            log.Warn($"BuildResolutionState: ResolveDir(templates) threw: {ex.GetType().Name}: {ex.Message}");
            throw;
        }
        log.Detail($"BuildResolutionState: Step 4 complete - TemplateDir={templateDir}");

        // Step 5: Validate that either connection string or SQL project was resolved
        log.Detail("BuildResolutionState: Step 5 - Validation");
        if (directDacpac)
        {
            log.Detail("BuildResolutionState: DacpacPath set - skipping SQL project / connection string validation");
        }
        else if (useConnectionStringMode)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new InvalidOperationException(
                    "Connection string resolution failed. No connection string could be resolved from configuration.");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(sqlProjPath))
                throw new InvalidOperationException(
                    "SqlProj resolution failed. No SQL project reference found. " +
                    "Add a .sqlproj ProjectReference, set EfcptSqlProj property, or provide a connection string via " +
                    "EfcptConnectionString/appsettings.json/app.config. Check build output for detailed error messages.");
        }

        log.Detail("BuildResolutionState: All steps complete, building ResolutionState");

        // Build the final state
        return new ResolutionState(
            SqlProjPath: sqlProjPath,
            ConfigPath: configPath,
            RenamingPath: renamingPath,
            TemplateDir: templateDir,
            ConnectionString: connectionString,
            UseConnectionStringMode: useConnectionStringMode,
            ConnectionStringSourceKey: connectionStringSourceKey
        );
    }

    private string ResolveSqlProjWithValidation(BuildLog log)
    {
        // ProjectReferences may be null on some .NET Framework MSBuild hosts
        var references = ProjectReferences ?? [];

        var sqlRefs = references
            .Where(x => x?.ItemSpec != null)
            .Select(x => PathUtils.FullPath(x.ItemSpec, ProjectDirectory))
            .Where(SqlProjectDetector.IsSqlProjectReference)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!PathUtils.HasValue(SqlProjOverride) && sqlRefs.Count == 0)
        {
            var fallback = TryResolveFromSolution();
            if (!string.IsNullOrWhiteSpace(fallback))
            {
                var level = MessageLevelHelpers.Parse(AutoDetectWarningLevel, MessageLevel.Info);
                var message = "No SQL project references found in project; using SQL project detected from solution: " + fallback;
                log.Log(level, message, "EFCPT001");
                sqlRefs.Add(fallback);
            }
        }

        var ctx = new SqlProjResolutionContext(
            SqlProjOverride: SqlProjOverride,
            ProjectDirectory: ProjectDirectory,
            SqlProjReferences: sqlRefs);

        var result = SqlProjValidationStrategy.Value.Execute(in ctx);

        return result.IsValid
            ? result.SqlProjPath!
            : throw new InvalidOperationException(result.ErrorMessage);
    }

    private string? TryResolveFromSolution()
    {
        if (!PathUtils.HasValue(SolutionPath))
            return null;

        var solutionPath = PathUtils.FullPath(SolutionPath, ProjectDirectory);
        if (!File.Exists(solutionPath))
            return null;

        var matches = ScanSolutionForSqlProjects(solutionPath).ToList();
        return matches.Count switch
        {
            < 1 => throw new InvalidOperationException("No SQL project references found and none detected in solution."),
            1 => matches[0].Path,
            > 1 => throw new InvalidOperationException(
                $"Multiple SQL projects detected while scanning solution '{solutionPath}' ({string.Join(", ", matches.Select(m => m.Path))}). Reference one directly or set EfcptSqlProj."),
        };
    }

    private static IEnumerable<(string Name, string Path)> ScanSolutionForSqlProjects(string solutionPath)
    {
        var ext = Path.GetExtension(solutionPath);
        if (ext.EqualsIgnoreCase(".slnx"))
        {
            foreach (var match in ScanSlnxForSqlProjects(solutionPath))
                yield return match;

            yield break;
        }

        foreach (var match in ScanSlnForSqlProjects(solutionPath))
            yield return match;
    }

    private static IEnumerable<(string Name, string Path)> ScanSlnForSqlProjects(string solutionPath)
    {
        var solutionDir = Path.GetDirectoryName(solutionPath) ?? "";
        List<string> lines;
        try
        {
            lines = File.ReadLines(solutionPath).ToList();
        }
        catch
        {
            yield break;
        }

        foreach (var line in lines)
        {
            var match = SolutionProjectLine.Match(line);
            if (!match.Success)
                continue;

            var nameGroup = match.Groups["name"];
            var pathGroup = match.Groups["path"];

            // Skip if required groups are missing or empty
            if (!nameGroup.Success || !pathGroup.Success ||
                string.IsNullOrWhiteSpace(nameGroup.Value) ||
                string.IsNullOrWhiteSpace(pathGroup.Value))
                continue;

            var name = nameGroup.Value;
            var relativePath = pathGroup.Value
                .Replace('\\', Path.DirectorySeparatorChar)
                .Replace('/', Path.DirectorySeparatorChar);
            if (!IsProjectFile(Path.GetExtension(relativePath)))
                continue;

            var fullPath = Path.GetFullPath(Path.Combine(solutionDir, relativePath));
            if (!File.Exists(fullPath))
                continue;

            if (SqlProjectDetector.IsSqlProjectReference(fullPath))
                yield return (name, fullPath);
        }
    }

    private static IEnumerable<(string Name, string Path)> ScanSlnxForSqlProjects(string solutionPath)
    {
        var solutionDir = Path.GetDirectoryName(solutionPath) ?? "";
        XDocument doc;
        try
        {
            doc = XDocument.Load(solutionPath);
        }
        catch
        {
            yield break;
        }

        foreach (var project in doc.Descendants().Where(e => e.Name.LocalName == "Project"))
        {
            var pathAttr = project.Attributes().FirstOrDefault(a => a.Name.LocalName == "Path");
            if (pathAttr == null || string.IsNullOrWhiteSpace(pathAttr.Value))
                continue;

            var relativePath = pathAttr.Value.Trim()
                .Replace('\\', Path.DirectorySeparatorChar)
                .Replace('/', Path.DirectorySeparatorChar);

            if (!IsProjectFile(Path.GetExtension(relativePath)))
                continue;

            var fullPath = Path.GetFullPath(Path.Combine(solutionDir, relativePath));
            if (!File.Exists(fullPath))
                continue;

            var nameAttr = project.Attributes().FirstOrDefault(a => a.Name.LocalName == "Name");
            var name = string.IsNullOrWhiteSpace(nameAttr?.Value)
                ? Path.GetFileNameWithoutExtension(fullPath)
                : nameAttr.Value;

            if (SqlProjectDetector.IsSqlProjectReference(fullPath))
                yield return (name, fullPath);
        }
    }

    private static bool IsProjectFile(string? extension)
        => extension.EqualsIgnoreCase(".sqlproj") ||
           extension.EqualsIgnoreCase(".csproj") ||
           extension.EqualsIgnoreCase(".fsproj");

    // IMPORTANT: On .NET Framework, the backing field must be declared BEFORE SolutionProjectLine
    // to ensure proper static initialization order. Static fields are initialized in declaration order,
    // so _solutionProjectLineRegex must exist before SolutionProjectLineRegex() is called.
#if !NET7_0_OR_GREATER
    private static readonly Regex _solutionProjectLineRegex = new(
        "^\\s*Project\\(\"(?<typeGuid>[^\"]+)\"\\)\\s*=\\s*\"(?<name>[^\"]+)\",\\s*\"(?<path>[^\"]+)\",\\s*\"(?<guid>[^\"]+)\"",
        RegexOptions.Compiled | RegexOptions.Multiline);
#endif

    private static readonly Regex SolutionProjectLine = SolutionProjectLineRegex();

    private string ResolveFile(string overridePath, params string[] fileNames)
    {
        // Ensure all inputs are non-null
        overridePath ??= "";
        var projectDir = ProjectDirectory ?? "";
        var solutionDir = SolutionDir ?? "";
        var defaultsRoot = DefaultsRoot ?? "";
        var probeSolutionDir = (ProbeSolutionDir ?? "true").IsTrue();

        var chain = FileResolutionChain.Build();
        if (chain == null)
            throw new InvalidOperationException("FileResolutionChain.Build() returned null");

        var candidates = EnumerableExtensions.BuildCandidateNames(overridePath, fileNames);
        if (candidates == null)
            throw new InvalidOperationException("BuildCandidateNames returned null");

        var context = new FileResolutionContext(
            OverridePath: overridePath,
            ProjectDirectory: projectDir,
            SolutionDir: solutionDir,
            ProbeSolutionDir: probeSolutionDir,
            DefaultsRoot: defaultsRoot,
            FileNames: candidates);

        return chain.Execute(in context, out var result)
            ? result!
            : throw new InvalidOperationException("Chain should always produce result or throw");
    }

    private string ResolveDir(string overridePath, params string[] dirNames)
    {
        // Ensure all inputs are non-null
        overridePath ??= "";
        var projectDir = ProjectDirectory ?? "";
        var solutionDir = SolutionDir ?? "";
        var defaultsRoot = DefaultsRoot ?? "";
        var probeSolutionDir = (ProbeSolutionDir ?? "true").IsTrue();

        var chain = DirectoryResolutionChain.Build();
        if (chain == null)
            throw new InvalidOperationException("DirectoryResolutionChain.Build() returned null");

        var candidates = EnumerableExtensions.BuildCandidateNames(overridePath, dirNames);
        if (candidates == null)
            throw new InvalidOperationException("BuildCandidateNames returned null");

        var context = new DirectoryResolutionContext(
            OverridePath: overridePath,
            ProjectDirectory: projectDir,
            SolutionDir: solutionDir,
            ProbeSolutionDir: probeSolutionDir,
            DefaultsRoot: defaultsRoot,
            DirNames: candidates);

        return chain.Execute(in context, out var result)
            ? result!
            : throw new InvalidOperationException("Chain should always produce result or throw");
    }

    private bool IsConfigFromDefaults(string configPath)
    {
        if (string.IsNullOrWhiteSpace(DefaultsRoot) || string.IsNullOrWhiteSpace(configPath))
            return false;

        var normalizedConfig = Path.GetFullPath(configPath);
        var normalizedDefaults = Path.GetFullPath(DefaultsRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                 + Path.DirectorySeparatorChar;

        return normalizedConfig.StartsWith(normalizedDefaults, StringComparison.OrdinalIgnoreCase);
    }

    private string? TryResolveConnectionString(BuildLog log)
    {
        var chain = ConnectionStringResolutionChain.Build();

        var context = new ConnectionStringResolutionContext(
            ExplicitConnectionString: EfcptConnectionString,
            EfcptAppSettings: EfcptAppSettings,
            EfcptAppConfig: EfcptAppConfig,
            ConnectionStringName: EfcptConnectionStringName,
            ProjectDirectory: ProjectDirectory,
            Log: log,
            ConnectionStringSource: EfcptConnectionStringSource,
            SourceSettings: BuildConnectionStringSourceSettings(),
            Offline: IsOffline(),
            SourceResolver: new SatelliteConnectionStringSourceResolver(GetConnectionStringSourceSearchPaths()));

        return chain.Execute(in context, out var result)
            ? result
            : null; // Fallback to .sqlproj mode
    }

    /// <summary>
    /// Determines whether connection-string source resolution should avoid any network-dependent
    /// source, OR-ing <see cref="OfflineMode"/> with the <c>EFCPT_OFFLINE</c> environment
    /// variable - mirroring <c>RunEfcpt</c>'s offline precedence (see its remarks).
    /// </summary>
    private bool IsOffline()
        => OfflineMode.IsTrue() || Environment.GetEnvironmentVariable("EFCPT_OFFLINE").IsTrue();

    /// <summary>
    /// Flattens <see cref="ConnectionStringSourceSearchPaths"/> into a plain path list for
    /// <see cref="SatelliteConnectionStringSourceResolver"/>.
    /// </summary>
    private IReadOnlyList<string> GetConnectionStringSourceSearchPaths()
        => (ConnectionStringSourceSearchPaths ?? [])
            .Where(x => x?.ItemSpec != null)
            .Select(x => x.ItemSpec)
            .ToList();

    /// <summary>
    /// Builds the <see cref="ConnectionStringSourceContext.Settings"/> dictionary from the
    /// per-source MSBuild properties (<see cref="EfcptConnectionStringEnvVar"/>,
    /// <see cref="EfcptKeyVaultUri"/>, etc.), including only those that have a value so that
    /// sources see their own <c>TryGetValue</c> semantics for "not configured".
    /// </summary>
    private Dictionary<string, string> BuildConnectionStringSourceSettings()
    {
        var settings = new Dictionary<string, string>();
        AddSettingIfHasValue(settings, "envVar", EfcptConnectionStringEnvVar);
        AddSettingIfHasValue(settings, "keyVaultUri", EfcptKeyVaultUri);
        AddSettingIfHasValue(settings, "secretName", EfcptKeyVaultSecretName);
        AddSettingIfHasValue(settings, "secretVersion", EfcptKeyVaultSecretVersion);
        AddSettingIfHasValue(settings, "secretId", EfcptAwsSecretId);
        AddSettingIfHasValue(settings, "region", EfcptAwsRegion);
        AddSettingIfHasValue(settings, "secretJsonKey", EfcptAwsSecretJsonKey);
        return settings;
    }

    private static void AddSettingIfHasValue(Dictionary<string, string> settings, string key, string value)
    {
        if (PathUtils.HasValue(value))
            settings[key] = value;
    }

    private string? TryResolveAutoDiscoveredConnectionString(BuildLog log)
    {
        // Only try auto-discovery (not explicit properties like EfcptConnectionString, EfcptAppSettings, EfcptAppConfig)
        var chain = ConnectionStringResolutionChain.Build();

        var context = new ConnectionStringResolutionContext(
            ExplicitConnectionString: "", // Ignore explicit connection string
            EfcptAppSettings: "",         // Ignore explicit app settings path
            EfcptAppConfig: "",           // Ignore explicit app config path
            ConnectionStringName: EfcptConnectionStringName,
            ProjectDirectory: ProjectDirectory,
            Log: log);

        return chain.Execute(in context, out var result)
            ? result
            : null;
    }

    private void WriteDumpFile(ResolutionState state)
    {
        // Security (#188): when the connection string came from a pluggable source (env, Azure
        // Key Vault, AWS Secrets Manager, ...) rather than a file/.sqlproj, never write the raw
        // secret value to this debug dump file - redact it instead.
        var connectionStringForDump = state.ConnectionStringSourceKey is { } sourceKey
            ? $"(redacted: sourced from {sourceKey})"
            : state.ConnectionString;

        var dump =
            $"""
             "project": "{ProjectFullPath}",
             "sqlproj": "{state.SqlProjPath}",
             "config": "{state.ConfigPath}",
             "renaming": "{state.RenamingPath}",
             "template": "{state.TemplateDir}",
             "connectionString": "{connectionStringForDump}",
             "useConnectionStringMode": "{state.UseConnectionStringMode}",
             "output": "{OutputDir}"
             """;

        File.WriteAllText(Path.Combine(OutputDir, "resolved-inputs.json"), dump);
    }

    /// <summary>
    /// Normalizes all string properties to empty string if null.
    /// MSBuild on .NET Framework can set properties to null instead of empty string.
    /// </summary>
    private void NormalizeProperties()
    {
        ProjectFullPath ??= "";
        ProjectDirectory ??= "";
        Configuration ??= "";
        ProjectReferences ??= [];
        SqlProjOverride ??= "";
        ConfigOverride ??= "";
        RenamingOverride ??= "";
        TemplateDirOverride ??= "";
        EfcptConnectionString ??= "";
        EfcptAppSettings ??= "";
        EfcptAppConfig ??= "";
        EfcptConnectionStringName ??= "DefaultConnection";
        EfcptConnectionStringSource ??= "";
        EfcptConnectionStringEnvVar ??= "";
        EfcptKeyVaultUri ??= "";
        EfcptKeyVaultSecretName ??= "";
        EfcptKeyVaultSecretVersion ??= "";
        EfcptAwsSecretId ??= "";
        EfcptAwsRegion ??= "";
        EfcptAwsSecretJsonKey ??= "";
        OfflineMode ??= "false";
        ConnectionStringSourceSearchPaths ??= [];
        SolutionDir ??= "";
        SolutionPath ??= "";
        ProbeSolutionDir ??= "true";
        OutputDir ??= "";
        DefaultsRoot ??= "";
        DumpResolvedInputs ??= "false";
    }

#if NET7_0_OR_GREATER
    [GeneratedRegex("^\\s*Project\\(\"(?<typeGuid>[^\"]+)\"\\)\\s*=\\s*\"(?<name>[^\"]+)\",\\s*\"(?<path>[^\"]+)\",\\s*\"(?<guid>[^\"]+)\"",
        RegexOptions.Compiled | RegexOptions.Multiline)]
    private static partial Regex SolutionProjectLineRegex();
#else
    // Field declaration moved above SolutionProjectLine for proper initialization order
    private static Regex SolutionProjectLineRegex() => _solutionProjectLineRegex;
#endif
}