using System.Diagnostics;
using System.Text.Json;
using JD.Efcpt.Build.Tasks;
using JD.Efcpt.Build.Tests.Infrastructure;
using Xunit;

namespace JD.Efcpt.Build.Tests;

/// <summary>
/// With <c>EfcptDacpac</c> set, the project's own efcpt-config.json, efcpt.renaming.json and Template
/// folder must be used when present (same resolution as <c>EfcptSqlProj</c> mode), with the shipped
/// defaults only as a fallback. Evaluates the real targets and the real resolver task, never the efcpt tool.
/// </summary>
[Collection(nameof(AssemblySetup))]
public sealed class DirectDacpacProjectInputsTests
{
    private sealed record Project(TestFolder Folder, string Dir, string Defaults) : IDisposable
    {
        public void Dispose() => Folder.Dispose();
    }

    private static string Norm(string? path) => (path ?? "").Replace('\\', '/');

    private static Project Setup(string bodyProperties = "")
    {
        var folder = new TestFolder();
        var dir = folder.CreateDir("DirectApp");

        // The packed Defaults\ folder only exists in the nupkg: copy the targets next to a Defaults folder
        // built from the repo's defaults so the shipped-fallback case resolves like it does in a package.
        var srcBuild = Path.Combine(TestPaths.RepoRoot, "src", "JD.Efcpt.Build");
        var pkg = folder.CreateDir("pkg");
        var buildDir = Path.Combine(pkg, "buildTransitive");
        Directory.CreateDirectory(buildDir);
        foreach (var f in Directory.GetFiles(Path.Combine(srcBuild, "buildTransitive")))
            File.Copy(f, Path.Combine(buildDir, Path.GetFileName(f)));
        var defaults = Path.Combine(buildDir, "Defaults");
        CopyDir(Path.Combine(srcBuild, "defaults"), defaults);

        var dacpac = Path.Combine(TestPaths.RepoRoot, "samples", "dacpac-zero-config", "Database.dacpac").Replace('\\', '/');
        var root = buildDir.Replace('\\', '/');
        File.WriteAllText(Path.Combine(dir, "DirectApp.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                <EfcptEnabled>true</EfcptEnabled>
                <EfcptDacpac>{dacpac}</EfcptDacpac>
                {bodyProperties}
              </PropertyGroup>
              <Import Project="{root}/JD.Efcpt.Build.props" />
              <Import Project="{root}/JD.Efcpt.Build.targets" />
            </Project>
            """);
        return new Project(folder, dir, defaults);
    }

    private static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from))
            File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(from))
            CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
    }

    private static Dictionary<string, string> Resolve(Project p)
    {
        var tasksAssembly = typeof(ResolveSqlProjAndInputs).Assembly.Location;
        var psi = new ProcessStartInfo
        {
            FileName = TestPaths.DotNetExe,
            Arguments = $"msbuild -t:EfcptUseDirectDacpac -nologo -nodeReuse:false -p:_EfcptTaskAssembly=\"{tasksAssembly}\" " +
                        "-getProperty:MSBuildProjectDirectory,_EfcptResolvedConfig,_EfcptResolvedRenaming,_EfcptResolvedTemplateDir,_EfcptIsUsingDefaultConfig,_EfcptUseConnectionString",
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
        Assert.True(process.ExitCode == 0, $"msbuild failed ({process.ExitCode}): {stdout}{stderr}");
        using var doc = JsonDocument.Parse(stdout);
        return doc.RootElement.GetProperty("Properties").EnumerateObject()
            .ToDictionary(o => o.Name, o => o.Value.GetString() ?? "");
    }

    [Fact]
    public void Project_config_is_used_when_present()
    {
        using var p = Setup();
        File.WriteAllText(Path.Combine(p.Dir, "efcpt-config.json"), "{}");

        var v = Resolve(p);
        Assert.Equal(Norm(Path.Combine(v["MSBuildProjectDirectory"], "efcpt-config.json")), Norm(v["_EfcptResolvedConfig"]));
        Assert.Equal("false", v["_EfcptIsUsingDefaultConfig"]);
        Assert.Equal("false", v["_EfcptUseConnectionString"]);
    }

    [Fact]
    public void Project_renaming_file_and_template_folder_are_used_when_present()
    {
        using var p = Setup();
        File.WriteAllText(Path.Combine(p.Dir, "efcpt.renaming.json"), "[]");
        Directory.CreateDirectory(Path.Combine(p.Dir, "Template", "CodeTemplates"));

        var v = Resolve(p);
        Assert.Equal(Norm(Path.Combine(v["MSBuildProjectDirectory"], "efcpt.renaming.json")), Norm(v["_EfcptResolvedRenaming"]));
        Assert.Equal(Norm(Path.Combine(v["MSBuildProjectDirectory"], "Template")), Norm(v["_EfcptResolvedTemplateDir"]));
    }

    [Fact]
    public void Explicit_EfcptConfig_override_is_honored()
    {
        using var p = Setup("<EfcptConfig>custom/my-config.json</EfcptConfig>");
        Directory.CreateDirectory(Path.Combine(p.Dir, "custom"));
        File.WriteAllText(Path.Combine(p.Dir, "custom", "my-config.json"), "{}");

        var v = Resolve(p);
        Assert.Equal(Norm(Path.Combine(v["MSBuildProjectDirectory"], "custom", "my-config.json")), Norm(v["_EfcptResolvedConfig"]));
        Assert.Equal("false", v["_EfcptIsUsingDefaultConfig"]);
    }

    [Fact]
    public void Shipped_defaults_are_the_fallback_when_the_project_has_none()
    {
        using var p = Setup();

        var v = Resolve(p);
        Assert.Equal(Norm(Path.Combine(p.Defaults, "efcpt-config.json")), Norm(v["_EfcptResolvedConfig"]));
        Assert.Equal(Norm(Path.Combine(p.Defaults, "efcpt.renaming.json")), Norm(v["_EfcptResolvedRenaming"]));
        Assert.Equal("true", v["_EfcptIsUsingDefaultConfig"]);
        Assert.Equal("false", v["_EfcptUseConnectionString"]);
    }

    [Fact]
    public void A_connection_string_does_not_switch_direct_dacpac_mode_to_connection_string_mode()
    {
        using var p = Setup("<EfcptConnectionString>Server=x;Database=y</EfcptConnectionString>");

        var v = Resolve(p);
        Assert.Equal("false", v["_EfcptUseConnectionString"]);
    }
}
