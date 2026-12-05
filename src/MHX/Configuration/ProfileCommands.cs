using System.Text.Json;

namespace MHX.Configuration;

internal static class ProfileCommands
{
    public static int Validate(string input)
    {
        string path = Path.GetFullPath(input);
        bool directory = Directory.Exists(path);
        IEnumerable<string> files = directory ? Directory.EnumerateFiles(path).Where(file =>
            file.EndsWith(".mhx", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".shim", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal) : [path];
        int checkedFiles = 0, errors = 0;
        HashSet<string> names = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (string file in files)
        {
            checkedFiles++;
            string name = Path.GetFileNameWithoutExtension(file);
            if (directory && names.Add(name))
            {
                try { ProfileLocator.FindPair(path, name); }
                catch (MhxException error) { Console.Error.WriteLine($"{file}: {error.Message}"); errors++; }
            }
            try { ProfileReader.Read(file, inspect: true); }
            catch (MhxException error) { Console.Error.WriteLine(error.Message); errors++; }
        }
        if (checkedFiles == 0) throw new MhxException($"{path}: No .mhx or .shim profiles found.");
        if (errors != 0) return 1;
        Console.WriteLine($"Validated {checkedFiles} profile(s).");
        return 0;
    }

    internal const string ExportUsage = "Usage: mhx --mhx-export-mcp <claude|vscode|opencode> [--mhx-profile name | --mhx-config file]";

    public static int ExportMcp(string format, LauncherLocation launcher, string? configuration)
    {
        if (configuration is null) throw new MhxException("MCP export requires a file-backed profile; select one with --mhx-profile or --mhx-config.");
        ProfileReader.Read(configuration, inspect: true);
        // A DLL launched with 'dotnet mhx.dll' is not itself an executable.
        bool dll = Path.GetExtension(launcher.Path).Equals(".dll", StringComparison.OrdinalIgnoreCase);
        string executable = dll ? Environment.ProcessPath! : launcher.Path;
        string[] arguments = dll ? [launcher.Path, "--mhx-config", configuration] : ["--mhx-config", configuration];
        using Stream output = Console.OpenStandardOutput();
        using Utf8JsonWriter json = new(output, new() { Indented = true });
        json.WriteStartObject();
        if (format == "opencode")
        {
            json.WriteString("$schema", "https://opencode.ai/config.json");
            json.WriteStartObject("mcp");
        }
        json.WriteStartObject(format == "claude" ? "mcpServers" : "servers");
        string name = Path.GetFileNameWithoutExtension(configuration);
        json.WriteStartObject(string.IsNullOrWhiteSpace(name) ? "mhx-server" : name);
        if (format == "opencode")
        {
            json.WriteString("type", "local");
            json.WriteStartArray("command");
            json.WriteStringValue(executable);
        }
        else
        {
            if (format == "vscode") json.WriteString("type", "stdio");
            json.WriteString("command", executable);
            json.WriteStartArray("args");
        }
        foreach (string argument in arguments) json.WriteStringValue(argument);
        json.WriteEndArray();
        json.WriteEndObject();
        json.WriteEndObject();
        if (format == "opencode") json.WriteEndObject();
        json.WriteEndObject();
        json.Flush();
        output.WriteByte((byte)'\n');
        return 0;
    }
}
