namespace RobotSim.Core.Persistence;

internal static class ExperimentComparisonDiagnosticText
{
    private const int MaxLength = 512;

    public static string Format(string? value, string fallback)
    {
        string source = string.IsNullOrWhiteSpace(value)
            ? fallback
            : value;
        var builder = new System.Text.StringBuilder(
            Math.Min(source.Length, MaxLength));
        foreach (char character in source)
        {
            if (builder.Length == MaxLength - 1)
            {
                builder.Append('…');
                break;
            }

            builder.Append(char.IsControl(character) ? ' ' : character);
        }

        string normalized = builder.ToString().Trim();
        return normalized.Length == 0 ? fallback : normalized;
    }
}
