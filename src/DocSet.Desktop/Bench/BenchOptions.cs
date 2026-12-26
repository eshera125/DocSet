using System.Globalization;
using System.IO;

namespace DocSet.Desktop.Bench;

/// <summary>Параметры режима замеров: DocSet.Desktop.exe --bench --rows 1000 --out путь.md</summary>
internal sealed record BenchOptions(int Rows, string OutputPath, int WindowWidth = 1440, int WindowHeight = 900, bool MeasureOnly = false)
{
    public static BenchOptions? Parse(IReadOnlyList<string> args)
    {
        if (!args.Contains("--bench", StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        int rows = 1000;
        string? output = null;
        for (int i = 0; i < args.Count - 1; i++)
        {
            if (string.Equals(args[i], "--rows", StringComparison.OrdinalIgnoreCase))
            {
                rows = int.Parse(args[i + 1], CultureInfo.InvariantCulture);
            }
            else if (string.Equals(args[i], "--out", StringComparison.OrdinalIgnoreCase))
            {
                output = args[i + 1];
            }
        }

        output ??= Path.Combine(AppContext.BaseDirectory, $"bench-{rows}.md");
        return new BenchOptions(rows, Path.GetFullPath(output), MeasureOnly: args.Contains("--measure-table", StringComparer.OrdinalIgnoreCase));
    }
}
