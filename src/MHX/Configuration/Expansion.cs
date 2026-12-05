using System.Text;

namespace MHX.Configuration;

internal sealed record Expansion(string ConfigDirectory, string LauncherDirectory, string WorkingDirectory,
    string HomeDirectory, IReadOnlyDictionary<string, string> Environment)
{
    public string Expand(string text)
    {
        StringBuilder result = new();
        Parse(text, result, this);
        string expanded = result.ToString();
        ProfileReader.ValidateText(expanded, "Expanded configuration", true);
        return expanded;
    }

    // Check the same grammar without looking up paths or requiring environment values.
    public static void ValidateSyntax(string? text)
    {
        if (text?.Contains("${", StringComparison.Ordinal) == true) Parse(text, null, null);
    }

    private static void Parse(string text, StringBuilder? result, Expansion? values)
    {
        for (int index = 0; index < text.Length;)
        {
            if (text[index] == '$' && index + 1 < text.Length && text[index + 1] == '$')
            { result?.Append('$'); index += 2; continue; }
            if (text[index] != '$' || index + 1 >= text.Length || text[index + 1] != '{')
            { result?.Append(text[index]); index++; continue; }
            int end = text.IndexOf('}', index + 2);
            if (end < 0) throw new MhxException("Unclosed configuration placeholder.");
            string name = text[(index + 2)..end];
            string? value = name switch
            {
                "configDir" => values?.ConfigDirectory,
                "launcherDir" => values?.LauncherDirectory,
                "cwd" => values?.WorkingDirectory,
                "home" => values?.HomeDirectory,
                _ when name.StartsWith("env:", StringComparison.Ordinal) && name.Length > 4 => values?.Variable(name[4..]),
                _ => throw new MhxException("Unknown configuration placeholder; use configDir, launcherDir, cwd, home, or env:NAME."),
            };
            // Deliberately single-pass: substituted content is always literal.
            result?.Append(value);
            index = end + 1;
        }
    }

    private string Variable(string name) => Environment.TryGetValue(name, out string? value) ? value :
        throw new MhxException("A required configuration environment variable is not set.");
}
