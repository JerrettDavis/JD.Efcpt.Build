using System.Diagnostics;
using System.Text.Json;
using JD.Efcpt.Build.Tests.Infrastructure;
using Xunit;

namespace JD.Efcpt.Build.Tests;

/// <summary>
/// EfcptCliDefaults (#276): on by default (EfcptCliDefaults=false is the unambiguous opt-out), makes the build behave
/// like running the efcpt CLI in the project folder. These tests prove the property wiring (what the project body can and cannot
/// override) and the Compile de-duplication target without needing a real efcpt tool, by evaluating the
/// project with `dotnet msbuild -getProperty/-getItem`.
/// </summary>
[Collection(nameof(AssemblySetup))]
public sealed class CliDefaultsTests
{
    private sealed record Project(TestFolder Folder, string Dir, string Csproj) : IDisposable
    {
        public void Dispose() => Folder.Dispose();
    }

    private static Project Setup(string bodyProperties = "", string extraBody = "")
    {
        var folder = new TestFolder();
        var dir = folder.CreateDir("CliDefaultsApp");
        var root = Path.Combine(TestPaths.RepoRoot, "src", "JD.Efcpt.Build", "buildTransitive").Replace('\\', '/');
        var csproj = $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
              </PropertyGroup>
              <Import Project="{root}/JD.Efcpt.Build.props" />
              <PropertyGroup>
                <EfcptEnabled>true</EfcptEnabled>
                {bodyProperties}
              </PropertyGroup>
              {extraBody}
              <Import Project="{root}/JD.Efcpt.Build.targets" />
            </Project>
            """;
        var path = Path.Combine(dir, "CliDefaultsApp.csproj");
        File.WriteAllText(path, csproj);
        return new Project(folder, dir, path);
    }

    private static string Run(Project p, string args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = TestPaths.DotNetExe,
            Arguments = $"msbuild {args} -nologo -nodeReuse:false",
            WorkingDirectory = p.Dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var process = Process.Start(psi)!;
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit(120000);
        var stdout = stdoutTask.GetAwaiter().GetResult();
        Assert.True(process.ExitCode == 0, $"msbuild {args} failed ({process.ExitCode}): {stdout}{stderr}");
        return stdout;
    }

    private static Dictionary<string, string> Props(Project p, string extraArgs, params string[] names)
    {
        var json = Run(p, $"{extraArgs} -getProperty:{string.Join(",", names)}");
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("Properties").EnumerateObject()
            .ToDictionary(o => o.Name, o => o.Value.GetString() ?? "");
    }

    private static string[] CompileItems(Project p, string target, string extraArgs = "")
    {
        var json = Run(p, $"-t:{target} -getItem:Compile {extraArgs}");
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("Items").GetProperty("Compile").EnumerateArray()
            .Select(i => i.GetProperty("FullPath").GetString()!).ToArray();
    }

    // The props use literal backslashes, which MSBuild leaves as-is on Linux/macOS: compare normalized.
    private const string StockGeneratedDir = "obj/efcpt/Generated/";

    private static string Norm(string? path) => (path ?? "").Replace('\\', '/');

    [Fact]
    public void Opting_out_keeps_the_legacy_layout()
    {
        using var p = Setup("<EfcptCliDefaults>false</EfcptCliDefaults>");
        var v = Props(p, "", "EfcptCliDefaults", "EfcptGeneratedDir", "EfcptApplyMsBuildOverrides", "_EfcptCliOutputRelocated");
        Assert.Equal("false", v["EfcptCliDefaults"]);
        Assert.Equal("true", v["EfcptApplyMsBuildOverrides"]);
        Assert.Equal("", v["_EfcptCliOutputRelocated"]);
        Assert.EndsWith(StockGeneratedDir, Norm(v["EfcptGeneratedDir"]));
    }

    [Fact]
    public void CliDefaults_is_on_by_default_and_relocates_output_to_project_dir()
    {
        using var p = Setup();
        var v = Props(p, "", "EfcptCliDefaults", "EfcptGeneratedDir","EfcptApplyMsBuildOverrides", "_EfcptTemplateStageDir");
        Assert.Equal("true", v["EfcptCliDefaults"]);
        // Suffix compare: macOS resolves /var -> /private/var, so the full path can differ.
        Assert.EndsWith("/CliDefaultsApp/", Norm(v["EfcptGeneratedDir"]));
        Assert.DoesNotContain("obj/efcpt", Norm(v["EfcptGeneratedDir"]));
        // Overrides stay on: derived values are suppressed later (see the staged-config tests below).
        Assert.Equal("true", v["EfcptApplyMsBuildOverrides"]);
        // Templates must keep staging under obj/ - never in <project>\CodeTemplates.
        Assert.EndsWith(StockGeneratedDir, Norm(v["_EfcptTemplateStageDir"]));
    }

    [Fact]
    public void CliDefaults_respects_explicit_project_values()
    {
        using var p = Setup("""
            <EfcptCliDefaults>true</EfcptCliDefaults>
            <EfcptGeneratedDir>$(MSBuildProjectDirectory)/Gen/</EfcptGeneratedDir>
            <EfcptApplyMsBuildOverrides>true</EfcptApplyMsBuildOverrides>
            """);
        var v = Props(p, "", "EfcptGeneratedDir", "EfcptApplyMsBuildOverrides", "_EfcptCliOutputRelocated");
        Assert.EndsWith("Gen/", Norm(v["EfcptGeneratedDir"]));
        Assert.Equal("true", v["EfcptApplyMsBuildOverrides"]);
        Assert.Equal("", v["_EfcptCliOutputRelocated"]);
    }

    [Fact]
    public void CliDefaults_disables_generated_file_change_detection_that_would_hash_obj_and_bin()
    {
        using var p = Setup("<EfcptDetectGeneratedFileChanges>true</EfcptDetectGeneratedFileChanges>");
        Assert.Equal("false", Props(p, "", "EfcptDetectGeneratedFileChanges", "EfcptCliDefaults")["EfcptDetectGeneratedFileChanges"]);

        using var legacy = Setup("<EfcptCliDefaults>false</EfcptCliDefaults><EfcptDetectGeneratedFileChanges>true</EfcptDetectGeneratedFileChanges>");
        Assert.Equal("true", Props(legacy, "", "EfcptDetectGeneratedFileChanges", "EfcptCliDefaults")["EfcptDetectGeneratedFileChanges"]);
    }

    [Theory]
    [InlineData("<EfcptMermaidOnly>true</EfcptMermaidOnly>")]
    [InlineData("<EfcptSplitOutputs>true</EfcptSplitOutputs>")]
    public void CliDefaults_does_not_relocate_for_incompatible_modes(string mode)
    {
        // Mermaid-only deletes *.g.cs under the output dir; split outputs owns its own layout.
        using var p = Setup($"<EfcptCliDefaults>true</EfcptCliDefaults>{mode}");
        var v = Props(p, "", "EfcptGeneratedDir", "_EfcptCliOutputRelocated");
        Assert.Equal("", v["_EfcptCliOutputRelocated"]);
        Assert.EndsWith(StockGeneratedDir, Norm(v["EfcptGeneratedDir"]));
    }

    [Fact]
    public void Standalone_EfcptGenerateMermaid_undoes_relocation()
    {
        using var p = Setup("<EfcptCliDefaults>true</EfcptCliDefaults>");
        var json = Run(p, "-t:_EfcptEnableMermaidOnly -getProperty:EfcptGeneratedDir,EfcptApplyMsBuildOverrides,_EfcptCliOutputRelocated");
        using var doc = JsonDocument.Parse(json);
        var props = doc.RootElement.GetProperty("Properties");
        Assert.EndsWith(StockGeneratedDir, Norm(props.GetProperty("EfcptGeneratedDir").GetString()));
        Assert.Equal("true", props.GetProperty("EfcptApplyMsBuildOverrides").GetString());
        Assert.Equal("false", props.GetProperty("_EfcptCliOutputRelocated").GetString());
    }

    [Fact]
    public void Newly_generated_files_are_compiled_exactly_once()
    {
        using var p = Setup("<EfcptCliDefaults>true</EfcptCliDefaults>");
        Directory.CreateDirectory(Path.Combine(p.Dir, "Models"));
        File.WriteAllText(Path.Combine(p.Dir, "Models", "Customer.cs"), "class Customer {}");

        var items = CompileItems(p, "_EfcptIncludeCliGeneratedFiles", "-p:_EfcptGenStartTicks=0");
        Assert.Single(items, i => i.EndsWith("Customer.cs", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Files_older_than_this_generation_run_are_left_to_the_users_own_Compile_rules()
    {
        using var p = Setup("<EfcptCliDefaults>true</EfcptCliDefaults>",
            """<ItemGroup><Compile Remove="Legacy/**" /></ItemGroup>""");
        Directory.CreateDirectory(Path.Combine(p.Dir, "Legacy"));
        File.WriteAllText(Path.Combine(p.Dir, "Legacy", "Old.cs"), "class Old {}");

        // Start "in the future": nothing counts as written by this run, so Legacy must stay removed.
        var items = CompileItems(p, "_EfcptIncludeCliGeneratedFiles", "-p:_EfcptGenStartTicks=3155378975999999999");
        Assert.DoesNotContain(items, i => i.EndsWith("Old.cs", StringComparison.OrdinalIgnoreCase));
    }

    // ---- Staged-config behavior: a user-owned efcpt-config.json is used as written (like the CLI), while
    // ---- explicit EfcptConfig* properties still apply. Runs the real tasks, but never the efcpt tool.

    private static readonly string SampleDacpac =
        Path.Combine(TestPaths.RepoRoot, "samples", "dacpac-zero-config", "Database.dacpac").Replace('\\', '/');

    private const string UserConfig = """
        {
          "code-generation": { "use-nullable-reference-types": false },
          "names": { "dbcontext-name": "MyContext", "root-namespace": "My.Root" },
          "file-layout": { "output-path": "Models" }
        }
        """;

    // The targets fall back to ..\..\JD.Efcpt.Build.Tasks\bin\$(Configuration)\... when no packed tasks exist, so run with
    // whichever configuration actually has the tasks built (CI builds Release, local dev usually Debug).
    private static string TasksConfiguration()
    {
        var bin = Path.Combine(TestPaths.RepoRoot, "src", "JD.Efcpt.Build.Tasks", "bin");
        foreach (var cfg in new[] { "Release", "Debug" })
        {
            var dir = Path.Combine(bin, cfg);
            if (Directory.Exists(dir) && Directory.GetFiles(dir, "JD.Efcpt.Build.Tasks.dll", SearchOption.AllDirectories).Length > 0)
                return cfg;
        }
        return "Debug";
    }

    private static string DefaultsDir =>
        Path.Combine(TestPaths.RepoRoot, "src", "JD.Efcpt.Build", "defaults").Replace('\\', '/');

    // Direct-EfcptDacpac mode always resolves the shipped default config, and the packed Defaults\ folder only
    // exists in the nupkg. This target injects the inputs ResolveSqlProjAndInputs would produce in EfcptSqlProj mode.
    private static JsonElement StageConfig(string bodyProperties, bool userConfig = true)
    {
        var p = Setup($"<EfcptDacpac>{SampleDacpac}</EfcptDacpac>{bodyProperties}");
        try
        {
            var config = userConfig
                ? Path.Combine(p.Dir, "efcpt-config.json").Replace('\\', '/')
                : DefaultsDir + "/efcpt-config.json";
            if (userConfig)
                File.WriteAllText(config, UserConfig);
            var inject = $"""
                <Project>
                  <Target Name="_TestInjectResolvedInputs" AfterTargets="EfcptResolveInputsForDirectDacpac">
                    <PropertyGroup>
                      <_EfcptResolvedConfig>{config}</_EfcptResolvedConfig>
                      <_EfcptResolvedRenaming>{DefaultsDir}/efcpt.renaming.json</_EfcptResolvedRenaming>
                      <_EfcptResolvedTemplateDir>{DefaultsDir}/Template</_EfcptResolvedTemplateDir>
                      <_EfcptIsUsingDefaultConfig>{(userConfig ? "false" : "true")}</_EfcptIsUsingDefaultConfig>
                    </PropertyGroup>
                  </Target>
                </Project>
                """;
            File.WriteAllText(Path.Combine(p.Dir, "Directory.Build.targets"), inject);
            Run(p, $"-t:EfcptApplyConfigOverrides -p:Configuration={TasksConfiguration()}");
            var staged = Path.Combine(p.Dir, "obj", "efcpt", "efcpt-config.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(staged));
            return doc.RootElement.Clone();
        }
        finally { p.Dispose(); }
    }

    [Fact]
    public void User_config_is_used_as_written_by_default_even_with_Nullable_enabled()
    {
        var cfg = StageConfig("<Nullable>enable</Nullable>");
        Assert.Equal("MyContext", cfg.GetProperty("names").GetProperty("dbcontext-name").GetString());
        Assert.Equal("My.Root", cfg.GetProperty("names").GetProperty("root-namespace").GetString());
        Assert.False(cfg.GetProperty("code-generation").GetProperty("use-nullable-reference-types").GetBoolean());
    }

    [Fact]
    public void Explicit_EfcptConfig_properties_still_apply_over_a_user_config()
    {
        var cfg = StageConfig("<EfcptConfigDbContextName>Explicit</EfcptConfigDbContextName><EfcptConfigModelNamespace>Explicit.Models</EfcptConfigModelNamespace>");
        Assert.Equal("Explicit", cfg.GetProperty("names").GetProperty("dbcontext-name").GetString());
        Assert.Equal("Explicit.Models", cfg.GetProperty("names").GetProperty("model-namespace").GetString());
        Assert.Equal("My.Root", cfg.GetProperty("names").GetProperty("root-namespace").GetString());
    }

    [Fact]
    public void Explicit_EfcptApplyMsBuildOverrides_true_restores_the_legacy_derived_values()
    {
        var cfg = StageConfig("<EfcptApplyMsBuildOverrides>true</EfcptApplyMsBuildOverrides><Nullable>enable</Nullable>");
        Assert.NotEqual("MyContext", cfg.GetProperty("names").GetProperty("dbcontext-name").GetString());
        Assert.True(cfg.GetProperty("code-generation").GetProperty("use-nullable-reference-types").GetBoolean());
    }

    [Fact]
    public void Shipped_default_config_still_gets_its_placeholders_replaced()
    {
        var cfg = StageConfig("<Nullable>enable</Nullable>", userConfig: false);
        Assert.NotEqual("EfcptProject", cfg.GetProperty("names").GetProperty("root-namespace").GetString());
        Assert.NotEqual("ApplicationDbContext", cfg.GetProperty("names").GetProperty("dbcontext-name").GetString());
    }
}
