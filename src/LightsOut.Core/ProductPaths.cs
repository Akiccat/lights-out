namespace LightsOut.Core;

/// <summary>All application-owned data remains inside the project or portable app directory.</summary>
public static class ProductPaths
{
    public static string Root { get; } = FindRoot();

    public static void InitializeProcessDirectories()
    {
        var temporary = Path.Combine(Root, "local", "temp");
        Directory.CreateDirectory(temporary);
        Environment.SetEnvironmentVariable("TEMP", temporary);
        Environment.SetEnvironmentVariable("TMP", temporary);
        Environment.SetEnvironmentVariable("DOTNET_BUNDLE_EXTRACT_BASE_DIR", Path.Combine(Root, "local", "bundle"));
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "LightsOut.portable"))
                || File.Exists(Path.Combine(directory.FullName, "LightsOut.slnx"))) return directory.FullName;
        }
        return AppContext.BaseDirectory;
    }
}
