using MHX.Configuration;
using MHX.Execution;

namespace MHX.Distribution;

internal static class ManagedAliases
{
    private const string Prefix = ".mhx-alias-";
    private const string Usage = "Usage: mhx --mhx-alias add <profile-name> | sync [--dry-run]";
    private static string Suffix => OperatingSystem.IsWindows() ? ".exe" : "";
    private static string Marker(string target) => Path.Combine(Path.GetDirectoryName(target)!, Prefix + Path.GetFileName(target) + ".json");

    public static int Run(string[] args)
    {
        if (args is not (["add", _] or ["sync"] or ["sync", "--dry-run"])) throw new MhxException(Usage, 2);
        LauncherLocation launcher = LauncherLocation.Current();
        if (AppInfo.IsTool || !Path.GetFileName(launcher.Path).Equals(Installation.ExecutableName, StringComparison.OrdinalIgnoreCase))
            throw new MhxException("Manage aliases from the canonical standalone mhx executable (single-file or Native AOT).");
        if (args[0] == "add") Add(launcher, args[1], PlanBuilder.ReadEnvironment());
        else Sync(launcher, dryRun: args.Length == 2);
        return 0;
    }

    internal static void Add(LauncherLocation launcher, string name, Dictionary<string, string> environment)
    {
        ValidateName(name);
        string target = Path.Combine(launcher.Directory, name + Suffix);
        using FileStream gate = AtomicInstall.Lock(launcher.Directory);
        AtomicInstall.Recover(launcher.Directory);
        if (LocalState.Exists(Marker(target))) throw new MhxException($"Alias '{name}' is already managed; use --mhx-alias sync.");
        if (LocalState.Exists(target) || LocalState.Exists(target + ".install.json") || LocalState.Exists(UpdateStatus.PathFor(target)))
            throw new MhxException($"Alias '{name}' collides with an existing file or installation; nothing was overwritten.");
        string profile = ProfileLocator.LocateByLauncherName(new(target, launcher.Directory, name), environment)!;
        ProfileReader.Read(profile, inspect: true);
        NativeInstallState image = Source(launcher.Path);
        WithCopy(launcher.Path, staged => AtomicInstall.Replace(staged, target, image.Sha256, createOnly: true));
        // Record ownership only after exclusive creation. An interrupted add can leave
        // an unmanaged copy; never adopt an existing executable by hash alone.
        LocalState.Write(Marker(target), new AliasRecord { Image = image }, ReleaseJsonContext.Default.AliasRecord, overwrite: false);
        Console.WriteLine($"Added {target} (profile: {profile})");
    }

    internal static void Sync(LauncherLocation launcher, bool dryRun)
    {
        using FileStream? gate = dryRun ? null : AtomicInstall.Lock(launcher.Directory);
        if (!dryRun) AtomicInstall.Recover(launcher.Directory);
        else if (File.Exists(Path.Combine(launcher.Directory, AtomicInstall.JournalName)))
            throw new MhxException("An interrupted replacement needs recovery; run sync without --dry-run.");
        NativeInstallState image = Source(launcher.Path);
        var aliases = Directory.EnumerateFiles(launcher.Directory, Prefix + "*.json").Order(StringComparer.Ordinal).Select(marker =>
        {
            string filename = Path.GetFileName(marker)[Prefix.Length..^5];
            if (!filename.EndsWith(Suffix, StringComparison.Ordinal)) throw new MhxException("Invalid managed alias filename.");
            ValidateName(filename[..(filename.Length - Suffix.Length)]);
            string target = Path.Combine(launcher.Directory, filename);
            AliasRecord record = ReadRecord(marker);
            NativeInstallState? current = Current(target, record);
            if (ReleaseValidation.StableVersion((current ?? record.Image).Version) > ReleaseValidation.StableVersion(image.Version))
                throw new MhxException($"Alias '{filename}' is newer; update the canonical launcher before syncing.");
            return (target, record, current);
        }).ToArray(); // Preflight all known collisions before changing any alias.
        if (aliases.Length == 0) Console.WriteLine("No managed aliases.");
        foreach (var (target, record, current) in aliases)
        {
            bool change = !image.Sha256.Equals(current?.Sha256, StringComparison.OrdinalIgnoreCase);
            Console.WriteLine($"{(current is null ? "Restore" : change ? "Refresh" : "Current")}: {target}");
            if (dryRun) continue;
            if (change) WithCopy(launcher.Path, staged => Replace(target, staged, record, image));
            else if (record.Previous is not null) Save(target, image);
        }
    }

    private static NativeInstallState Source(string path)
    {
        if (!LocalState.Exists(path)) throw new MhxException("Cannot find the standalone launcher to copy.");
        return new() { Version = InstalledVersion.Read(path, AppInfo.Version).ToString(), Sha256 = AtomicInstall.Hash(path) };
    }

    internal static AliasRecord? Find(string target) => LocalState.Exists(Marker(target)) ? ReadRecord(Marker(target)) : null;

    private static AliasRecord ReadRecord(string path)
    {
        if (!LocalState.Exists(path)) throw new MhxException("Missing managed alias record.");
        AliasRecord record = LocalState.Read(path, ReleaseJsonContext.Default.AliasRecord);
        Check(record.Image);
        if (record.Previous is not null) Check(record.Previous);
        return record;

        static void Check(NativeInstallState image)
        {
            if (image is null || image.SchemaVersion != 1 || !ReleaseValidation.ValidHash(image.Sha256))
                throw new MhxException("Invalid managed alias record.");
            ReleaseValidation.StableVersion(image.Version);
        }
    }

    internal static NativeInstallState? Current(string target, AliasRecord record)
    {
        if (!LocalState.Exists(target)) return null;
        string hash = AtomicInstall.Hash(target);
        if (hash.Equals(record.Image.Sha256, StringComparison.OrdinalIgnoreCase)) return record.Image;
        if (hash.Equals(record.Previous?.Sha256, StringComparison.OrdinalIgnoreCase)) return record.Previous;
        throw new MhxException($"Managed alias '{Path.GetFileName(target)}' was changed outside MHX; refusing to overwrite it.");
    }

    // Called under the directory update lock, including by an individual --mhx-update.
    internal static void Replace(string target, string staged, AliasRecord record, NativeInstallState image)
    {
        var previous = Current(target, record);
        Save(target, image, previous);
        AtomicInstall.Replace(staged, target, image.Sha256, createOnly: previous is null);
        Save(target, image);
    }

    private static void Save(string target, NativeInstallState image, NativeInstallState? previous = null) =>
        LocalState.Write(Marker(target), new AliasRecord { Image = image, Previous = previous }, ReleaseJsonContext.Default.AliasRecord);

    private static void WithCopy(string source, Action<string> install)
    {
        string staged = Path.Combine(Path.GetDirectoryName(source)!, ".mhx-copy-" + Guid.NewGuid().ToString("N"));
        try { File.Copy(source, staged); install(staged); }
        finally { File.Delete(staged); }
    }

    private static void ValidateName(string name)
    {
        ProfileLocator.ValidateName(name);
        string stem = name.Split('.')[0].ToUpperInvariant();
        if (name.Equals("mhx", StringComparison.OrdinalIgnoreCase) || name.EndsWith('.') ||
            Path.GetExtension(name).ToLowerInvariant() is ".exe" or ".com" or ".dll" or ".mhx" or ".shim" or ".json" ||
            stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
            stem.StartsWith("LPT", StringComparison.Ordinal)) && stem[3] is >= '1' and <= '9'))
            throw new MhxException("Use a portable alias name without a launcher, profile, or metadata extension; mhx and device names are reserved.");
    }
}
