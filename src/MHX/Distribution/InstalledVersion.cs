namespace MHX.Distribution;

internal static class InstalledVersion
{
    public static Version Read(string target, string fallback)
    {
        string statePath = target + ".install.json";
        if (!LocalState.Exists(statePath)) return ReleaseValidation.StableVersion(fallback);
        NativeInstallState state = LocalState.Read(statePath, ReleaseJsonContext.Default.NativeInstallState);
        if (state.SchemaVersion != 1 || !ReleaseValidation.ValidHash(state.Sha256) ||
            !AtomicInstall.Hash(target).Equals(state.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new MhxException("Installed executable differs from its installation record. Reinstall the matching release before updating.");
        return ReleaseValidation.StableVersion(state.Version);
    }

    public static void Write(string target, string version, string hash) => LocalState.Write(target + ".install.json",
        new NativeInstallState { Version = version, Sha256 = hash }, ReleaseJsonContext.Default.NativeInstallState);
}
