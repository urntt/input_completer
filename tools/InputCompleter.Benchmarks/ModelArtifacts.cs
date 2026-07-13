using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace InputCompleter.Benchmarks;

internal static class ModelArtifacts
{
    public static async Task WriteAsync(
        ModelBenchmarkRun run,
        string outputDirectory,
        CancellationToken cancellationToken)
    {
        await JsonFiles.WriteAsync(
            Path.Combine(outputDirectory, "model-results.json"),
            run,
            cancellationToken).ConfigureAwait(false);

        (BlindKey key, IReadOnlyList<IReadOnlyList<string>> reviewRows) = BuildBlindReview(run);
        await JsonFiles.WriteAsync(
            Path.Combine(outputDirectory, "blind-key.json"),
            key,
            cancellationToken).ConfigureAwait(false);
        await CsvFiles.WriteAsync(
            Path.Combine(outputDirectory, "blind-review.csv"),
            ["runId", "caseId", "language", "prefix", "suffix", "candidateSlot", "completion", "useful", "notes"],
            reviewRows,
            cancellationToken).ConfigureAwait(false);
        await CsvFiles.WriteAsync(
            Path.Combine(outputDirectory, "timings.csv"),
            ["candidateId", "role", "caseId", "language", "firstTokenMs", "totalMs", "peakWorkingSetBytes", "completion", "errorCode"],
            BuildTimingRows(run),
            cancellationToken).ConfigureAwait(false);
    }

    private static (BlindKey Key, IReadOnlyList<IReadOnlyList<string>> Rows) BuildBlindReview(ModelBenchmarkRun run)
    {
        var entries = new List<BlindKeyEntry>();
        var rows = new List<IReadOnlyList<string>>();
        foreach (CaretContextCase item in run.CaretCases)
        {
            CandidateBenchmarkResult[] shuffled = run.Candidates.ToArray();
            Shuffle(shuffled);
            for (int index = 0; index < shuffled.Length; index++)
            {
                CandidateBenchmarkResult candidate = shuffled[index];
                string slot = ((char)('A' + index)).ToString(CultureInfo.InvariantCulture);
                ModelCaseResult result = candidate.Cases.Single(value => value.CaseId == item.Id);
                entries.Add(new BlindKeyEntry(item.Id, slot, candidate.Provenance.Id));
                rows.Add([
                    run.RunId,
                    item.Id,
                    item.Language,
                    item.Prefix,
                    item.Suffix,
                    slot,
                    result.Completion,
                    string.Empty,
                    string.Empty,
                ]);
            }
        }

        return (new BlindKey(1, run.RunId, entries), rows);
    }

    private static List<IReadOnlyList<string>> BuildTimingRows(ModelBenchmarkRun run)
    {
        var rows = new List<IReadOnlyList<string>>();
        foreach (CandidateBenchmarkResult candidate in run.Candidates)
        {
            foreach (ModelCaseResult result in candidate.Cases)
            {
                rows.Add([
                    candidate.Provenance.Id,
                    candidate.Provenance.Role.ToString(),
                    result.CaseId,
                    result.Language,
                    result.FirstTokenMilliseconds?.ToString("F3", CultureInfo.InvariantCulture) ?? string.Empty,
                    result.TotalMilliseconds.ToString("F3", CultureInfo.InvariantCulture),
                    result.PeakWorkingSetBytes.ToString(CultureInfo.InvariantCulture),
                    result.Completion,
                    result.ErrorCode ?? string.Empty,
                ]);
            }
        }

        return rows;
    }

    private static void Shuffle<T>(T[] values)
    {
        for (int index = values.Length - 1; index > 0; index--)
        {
            int replacement = RandomNumberGenerator.GetInt32(index + 1);
            (values[index], values[replacement]) = (values[replacement], values[index]);
        }
    }
}

internal static class BlindReview
{
    public static async Task<IReadOnlyList<BlindRating>> ReadRatingsAsync(
        string ratingsPath,
        BlindKey blindKey,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<IReadOnlyList<string>> rows = await CsvFiles.ReadAsync(ratingsPath, cancellationToken).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            throw new BenchmarkInputException("盲评 CSV 为空。");
        }

        IReadOnlyList<string> header = rows[0];
        int runColumn = FindColumn(header, "runId");
        int caseColumn = FindColumn(header, "caseId");
        int slotColumn = FindColumn(header, "candidateSlot");
        int usefulColumn = FindColumn(header, "useful");
        var mappings = blindKey.Entries.ToDictionary(
            entry => (entry.CaseId, entry.CandidateSlot),
            entry => entry.CandidateId);
        var seen = new HashSet<(string CaseId, string CandidateSlot)>();
        var ratings = new List<BlindRating>();

        foreach (IReadOnlyList<string> row in rows.Skip(1))
        {
            if (row.Count == 1 && row[0].Length == 0)
            {
                continue;
            }

            if (row.Count != header.Count)
            {
                throw new BenchmarkInputException("盲评 CSV 存在列数不匹配的行。");
            }

            if (!string.Equals(row[runColumn], blindKey.RunId, StringComparison.Ordinal))
            {
                throw new BenchmarkInputException("盲评 CSV 的 runId 与 blind-key.json 不匹配。");
            }

            var key = (row[caseColumn], row[slotColumn]);
            if (!mappings.TryGetValue(key, out string? candidateId))
            {
                throw new BenchmarkInputException($"盲评 CSV 包含未知映射：{key.Item1}/{key.Item2}。");
            }

            if (!seen.Add(key))
            {
                throw new BenchmarkInputException($"盲评 CSV 包含重复行：{key.Item1}/{key.Item2}。");
            }

            string usefulText = row[usefulColumn].Trim();
            if (usefulText.Length == 0)
            {
                continue;
            }

            ratings.Add(new BlindRating(key.Item1, candidateId, ParseUseful(usefulText)));
        }

        if (seen.Count != mappings.Count)
        {
            throw new BenchmarkInputException("盲评 CSV 缺少由 blind-key.json 定义的候选行。");
        }

        return ratings;
    }

    private static int FindColumn(IReadOnlyList<string> header, string name)
    {
        for (int index = 0; index < header.Count; index++)
        {
            if (string.Equals(header[index], name, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        throw new BenchmarkInputException($"盲评 CSV 缺少 {name} 列。");
    }

    private static bool ParseUseful(string value)
    {
        return value.ToLowerInvariant() switch
        {
            "1" or "true" or "yes" or "y" or "是" => true,
            "0" or "false" or "no" or "n" or "否" => false,
            _ => throw new BenchmarkInputException($"useful 只能填写 1/0、yes/no 或 是/否，实际为“{value}”。"),
        };
    }
}

internal static class CsvFiles
{
    private static readonly Encoding Utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public static async Task WriteAsync(
        string path,
        IReadOnlyList<string> header,
        IReadOnlyList<IReadOnlyList<string>> rows,
        CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();
        AppendRow(builder, header);
        foreach (IReadOnlyList<string> row in rows)
        {
            AppendRow(builder, row);
        }

        await File.WriteAllTextAsync(path, builder.ToString(), Utf8WithBom, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<IReadOnlyList<IReadOnlyList<string>>> ReadAsync(
        string path,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            throw new BenchmarkInputException($"评分文件不存在：{Path.GetFullPath(path)}");
        }

        string content = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return Parse(content);
    }

    private static void AppendRow(StringBuilder builder, IReadOnlyList<string> values)
    {
        for (int index = 0; index < values.Count; index++)
        {
            if (index > 0)
            {
                builder.Append(',');
            }

            builder.Append('"');
            builder.Append(values[index].Replace("\"", "\"\"", StringComparison.Ordinal));
            builder.Append('"');
        }

        builder.AppendLine();
    }

    private static List<IReadOnlyList<string>> Parse(string content)
    {
        var rows = new List<IReadOnlyList<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;

        for (int index = 0; index < content.Length; index++)
        {
            char character = content[index];
            if (quoted)
            {
                if (character == '"' && index + 1 < content.Length && content[index + 1] == '"')
                {
                    field.Append('"');
                    index++;
                }
                else if (character == '"')
                {
                    quoted = false;
                }
                else
                {
                    field.Append(character);
                }
            }
            else if (character == '"' && field.Length == 0)
            {
                quoted = true;
            }
            else if (character == ',')
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (character is '\r' or '\n')
            {
                if (character == '\r' && index + 1 < content.Length && content[index + 1] == '\n')
                {
                    index++;
                }

                row.Add(field.ToString());
                field.Clear();
                rows.Add(row);
                row = [];
            }
            else
            {
                field.Append(character);
            }
        }

        if (quoted)
        {
            throw new BenchmarkInputException("CSV 包含未闭合的引号。");
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }
}
