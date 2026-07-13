using System.Globalization;

namespace InputCompleter.Benchmarks;

internal sealed class CliArguments
{
    private readonly IReadOnlyDictionary<string, string> options;

    private CliArguments(string command, IReadOnlyDictionary<string, string> options)
    {
        Command = command;
        this.options = options;
    }

    public string Command { get; }

    public static CliArguments Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0)
        {
            return new CliArguments("help", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        }

        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int index = 1; index < args.Count; index += 2)
        {
            string name = args[index];
            if (!name.StartsWith("--", StringComparison.Ordinal) || index + 1 >= args.Count)
            {
                throw new BenchmarkInputException($"参数“{name}”必须采用 --name value 形式。");
            }

            if (!options.TryAdd(name[2..], args[index + 1]))
            {
                throw new BenchmarkInputException($"参数“{name}”重复。 ");
            }
        }

        return new CliArguments(args[0].ToLowerInvariant(), options);
    }

    public string GetRequired(string name)
    {
        string? value = GetOptional(name);
        return string.IsNullOrWhiteSpace(value)
            ? throw new BenchmarkInputException($"缺少必需参数 --{name}。")
            : value;
    }

    public string? GetOptional(string name)
    {
        return options.GetValueOrDefault(name);
    }

    public int GetInt32(string name, int defaultValue)
    {
        string? text = GetOptional(name);
        if (text is null)
        {
            return defaultValue;
        }

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            ? value
            : throw new BenchmarkInputException($"--{name} 必须是整数。");
    }
}
