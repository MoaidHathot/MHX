using System.ComponentModel;
using MHX.Configuration;
using MHX.Execution;
using MHX.Distribution;

namespace MHX;

internal static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            if (args is ["--mhx-complete-tool-update", ..]) return args is [_, string request, string installation] ?
                ToolUpdateHelper.Run(request, installation) : throw new MhxException("Invalid internal update handoff.", 2);
            if (args.Length > 0 && args[0] == "--mhx-install") return Management.Install(args[1..]);
            if (args.Length > 0 && (args[0] == "--mhx-update" ||
                (args[0] == "update" && LauncherLocation.Current().Name.Equals("mhx", StringComparison.OrdinalIgnoreCase))))
                return Management.Update(args[1..]);
            if (args is ["--mhx-version"])
            {
                Console.WriteLine(AppInfo.Version);
                return 0;
            }
            if (args is ["--mhx-help"]) return Help();
            if (args is ["--mhx-alias", ..]) return ManagedAliases.Run(args[1..]);
            if (args is ["--mhx-validate", ..]) return args is [_, string input] ? ProfileCommands.Validate(input) :
                throw new MhxException("Usage: mhx --mhx-validate <file-or-directory>", 2);
            TextWriter? explanation = null;
            string? export = null;
            if (args is ["--mhx-explain", ..]) { explanation = Console.Out; args = args[1..]; }
            else if (args is ["--mhx-export-mcp", ..])
            {
                if (args.Length < 2 || args[1] is not ("claude" or "vscode" or "opencode")) throw new MhxException(ProfileCommands.ExportUsage, 2);
                export = args[1]; args = args[2..];
            }
            bool keepChildren = export is null && args is ["--mhx-keep-children", ..];
            if (keepChildren) args = args[1..];
            string? file = null, name = null;
            int offset = 0;
            if (args.Length != 0 && args[0] is "--mhx-config" or "--mhx-profile")
            {
                if (args.Length < 2) throw new MhxException("The MHX option requires a value.", 2);
                if (args[0] == "--mhx-config") file = args[1]; else name = args[1];
                offset = 2;
            }
            LauncherLocation launcher = LauncherLocation.Current();
            Dictionary<string, string> environment = PlanBuilder.ReadEnvironment();
            string[] remaining = args[offset..];
            if (export is not null && remaining.Length != 0) throw new MhxException(ProfileCommands.ExportUsage, 2);
            explanation?.WriteLine($"Launcher: {launcher.Path}");
            string? configuration = ProfileLocator.Locate(launcher, file, name, environment, explanation);
            if (export is not null) return ProfileCommands.ExportMcp(export, launcher, configuration);
            explanation?.WriteLine($"Selected profile: {configuration ?? "built-in .NET tool default"}");
            if (explanation is null && configuration is null && (remaining.Length == 0 || remaining is ["--help"] or ["-h"])) return Help();
            LaunchProfile profile = configuration is null ? LaunchProfile.DefaultDotnetTool() : ProfileReader.Read(configuration);
            LaunchPlan plan = PlanBuilder.Build(profile, configuration, launcher, remaining, environment, explanation);
            if (explanation is not null) { explanation.WriteLine("Launch resolved; target was not started."); return 0; }
            return OperatingSystem.IsWindows()
                ? WindowsProcess.Run(plan, keepChildren: keepChildren || profile.KeepChildren)
                : UnixProcess.Run(plan);
        }
        catch (MhxException error) { Console.Error.WriteLine("mhx: " + error.Message); return error.ExitCode; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception or NotSupportedException)
        {
            Console.Error.WriteLine("mhx: Configuration or process operation failed. Check file access, paths, and executable availability.");
            return 1;
        }
        catch (Exception)
        {
            Console.Error.WriteLine("mhx: Unexpected launcher failure; no arguments or environment values have been logged.");
            return 1;
        }
    }

    private static int Help()
    {
        Console.WriteLine("""
            MHX - configurable command launcher

            mhx [--mhx-keep-children] Package[@Version] -- tool-arguments
            mhx [--mhx-keep-children] --mhx-config path/to/profile.mhx [arguments...]
            mhx [--mhx-keep-children] --mhx-profile name [arguments...]
            mhx --mhx-explain [launch options and arguments]
            mhx --mhx-validate <file-or-directory>
            mhx --mhx-export-mcp <claude|vscode|opencode> [--mhx-profile name | --mhx-config file]
            mhx --mhx-alias add <profile-name>
            mhx --mhx-alias sync [--dry-run]
            mhx update [--check | --status]
            mhx --mhx-help
            mhx --mhx-version

            Without a profile, runs a .NET tool through NuGet v2 using the newest
            installed SDK (11+). Paired .mhx/.shim files configure generic commands.
            MHX_HOME selects a directory of named profiles; MHX_CONFIG selects a file.
            No configuration is automatically loaded from the working directory.
            On Windows, --mhx-keep-children or "keepChildren": true in a .mhx profile
            lets background processes continue after the launched command exits with code 0.
            """);
        return 0;
    }
}
