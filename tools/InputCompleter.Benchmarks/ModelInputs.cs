using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace InputCompleter.Benchmarks;

internal static partial class ModelInputs
{
    private const string MissingMarker = "REQUIRED";

    public static async Task<IReadOnlyList<CandidateProvenance>> ValidateCandidatesAsync(
        ModelBenchmarkConfiguration configuration,
        string configurationPath,
        CancellationToken cancellationToken)
    {
        if (configuration.SchemaVersion != 1)
        {
            throw new BenchmarkInputException("模型配置 schemaVersion 必须为 1。");
        }

        CandidateRole[] requiredRoles = Enum.GetValues<CandidateRole>();
        if (configuration.Candidates.Count != requiredRoles.Length
            || requiredRoles.Any(role => configuration.Candidates.Count(candidate => candidate.Role == role) != 1))
        {
            throw new BenchmarkInputException("模型配置必须且只能各包含 qwen25Baseline、qwen35Base、qwen35PostTrained 一个候选。 ");
        }

        string configurationDirectory = Path.GetDirectoryName(Path.GetFullPath(configurationPath))!;
        var provenances = new List<CandidateProvenance>(configuration.Candidates.Count);
        foreach (ModelCandidateSpec candidate in configuration.Candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateRequired(candidate.Id, candidate.Role, "id");
            ValidateRequired(candidate.Repository, candidate.Role, "repository");
            ValidateRequired(candidate.Revision, candidate.Role, "revision");
            ValidateRequired(candidate.FileName, candidate.Role, "fileName");
            ValidateRequired(candidate.Sha256, candidate.Role, "sha256");
            ValidateRequired(candidate.License, candidate.Role, "license");
            ValidateRequired(candidate.Quantization, candidate.Role, "quantization");
            ValidateRequired(candidate.Path, candidate.Role, "path");

            if (!ImmutableRevisionRegex().IsMatch(candidate.Revision))
            {
                throw new BenchmarkInputException($"{candidate.Role} revision 必须是 40 位 immutable Git commit SHA。 ");
            }

            if (!Sha256Regex().IsMatch(candidate.Sha256))
            {
                throw new BenchmarkInputException($"{candidate.Role} sha256 必须是 64 位十六进制值。 ");
            }

            if (candidate.Length <= 0)
            {
                throw new BenchmarkInputException($"{candidate.Role} length 是必需输入且必须大于 0。");
            }

            if (candidate.PromptProfileVersion != 1)
            {
                throw new BenchmarkInputException($"{candidate.Role} promptProfileVersion 必须固定为 1。");
            }

            string resolvedPath = Path.GetFullPath(candidate.Path, configurationDirectory);
            if (!File.Exists(resolvedPath))
            {
                throw new BenchmarkInputException($"{candidate.Role} GGUF 不存在：{resolvedPath}");
            }

            if (!string.Equals(Path.GetFileName(resolvedPath), candidate.FileName, StringComparison.OrdinalIgnoreCase))
            {
                throw new BenchmarkInputException($"{candidate.Role} 本地文件名与 fileName 不匹配。");
            }

            var file = new FileInfo(resolvedPath);
            string actualHash = await ComputeSha256Async(resolvedPath, cancellationToken).ConfigureAwait(false);
            bool verified = file.Length == candidate.Length
                && string.Equals(actualHash, candidate.Sha256, StringComparison.OrdinalIgnoreCase);
            if (!verified)
            {
                throw new BenchmarkInputException(
                    $"{candidate.Role} 供应链校验失败：期望 {candidate.Length.ToString(CultureInfo.InvariantCulture)} bytes / {candidate.Sha256}，"
                    + $"实际 {file.Length.ToString(CultureInfo.InvariantCulture)} bytes / {actualHash}。");
            }

            provenances.Add(new CandidateProvenance(
                candidate.Role,
                candidate.Id,
                candidate.Repository,
                candidate.Revision.ToLowerInvariant(),
                candidate.FileName,
                candidate.Length,
                file.Length,
                candidate.Sha256.ToLowerInvariant(),
                actualHash,
                candidate.License,
                candidate.Quantization,
                candidate.PromptProfileVersion,
                resolvedPath,
                true));
        }

        if (provenances.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != provenances.Count)
        {
            throw new BenchmarkInputException("三个候选的 id 必须唯一。");
        }

        return provenances.OrderBy(item => item.Role).ToArray();
    }

    public static void ValidateCaretCases(CaretContextSuite suite)
    {
        if (suite.SchemaVersion != 1 || suite.Cases.Count == 0)
        {
            throw new BenchmarkInputException("caret 上下文必须使用 schemaVersion 1 且至少包含一个案例。 ");
        }

        foreach (CaretContextCase item in suite.Cases)
        {
            if (string.IsNullOrWhiteSpace(item.Id)
                || string.IsNullOrWhiteSpace(item.Language)
                || string.IsNullOrWhiteSpace(item.Prefix))
            {
                throw new BenchmarkInputException("每个 caret 案例都必须提供 id、language 和 prefix。");
            }
        }

        if (suite.Cases.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != suite.Cases.Count)
        {
            throw new BenchmarkInputException("caret 案例 id 必须唯一。");
        }

        bool hasChinese = suite.Cases.Any(item => string.Equals(item.Language, "zh-CN", StringComparison.Ordinal));
        bool hasEnglish = suite.Cases.Any(item => string.Equals(item.Language, "en-US", StringComparison.Ordinal));
        if (!hasChinese || !hasEnglish)
        {
            throw new BenchmarkInputException("caret 案例必须同时包含 zh-CN 与 en-US。 ");
        }
    }

    public static async Task<LlamaRuntimeProvenance> VerifyRuntimeAsync(CancellationToken cancellationToken)
    {
        const string tag = "b9966";
        const string commit = "c749cb041706647f460bb918cccc9d91995205ab";
        const string asset = "llama-b9966-bin-win-cpu-x64.zip";
        const string expectedArchiveSha256 = "a2e791df47c8abd09e23f85a00699d6d6552445f6bba21e810263eaeefbf672a";

        string archivePath = Path.Combine(OutputPaths.RepositoryRoot, ".tools", asset);
        string executablePath = Path.Combine(OutputPaths.RepositoryRoot, ".tools", "llama-b9966", "llama-server.exe");
        if (!File.Exists(archivePath) || !File.Exists(executablePath))
        {
            throw new BenchmarkInputException("仓库固定的 llama.cpp b9966 不完整；请先运行 scripts/bootstrap.ps1。");
        }

        string actualArchiveHash = await ComputeSha256Async(archivePath, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(actualArchiveHash, expectedArchiveSha256, StringComparison.Ordinal))
        {
            throw new BenchmarkInputException($"llama.cpp 压缩包哈希不匹配：{actualArchiveHash}");
        }

        string executableHash = await ComputeSha256Async(executablePath, cancellationToken).ConfigureAwait(false);
        string versionOutput = await ReadVersionAsync(executablePath, cancellationToken).ConfigureAwait(false);
        if (!versionOutput.Contains("version: 9966", StringComparison.Ordinal)
            || !versionOutput.Contains("c749cb041", StringComparison.Ordinal))
        {
            throw new BenchmarkInputException($"llama-server 版本不是固定的 b9966/c749cb041：{versionOutput}");
        }

        return new LlamaRuntimeProvenance(
            tag,
            commit,
            asset,
            expectedArchiveSha256,
            actualArchiveHash,
            executableHash,
            versionOutput.Trim(),
            true);
    }

    public static string GetRuntimeExecutablePath()
    {
        return Path.Combine(OutputPaths.RepositoryRoot, ".tools", "llama-b9966", "llama-server.exe");
    }

    private static void ValidateRequired(string value, CandidateRole role, string field)
    {
        if (string.IsNullOrWhiteSpace(value) || value.StartsWith(MissingMarker, StringComparison.OrdinalIgnoreCase))
        {
            throw new BenchmarkInputException($"{role} 的 {field} 是待填写的必需输入；工具不会猜测供应链元数据。 ");
        }
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    private static async Task<string> ReadVersionAsync(string executablePath, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(executablePath)!,
        };
        startInfo.ArgumentList.Add("--version");

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new BenchmarkInputException("无法启动 llama-server --version。");
        }

        Task<string> standardOutput = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> standardError = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        string output = (await standardOutput.ConfigureAwait(false)) + Environment.NewLine
            + (await standardError.ConfigureAwait(false));
        if (process.ExitCode != 0)
        {
            throw new BenchmarkInputException($"llama-server --version 返回 {process.ExitCode.ToString(CultureInfo.InvariantCulture)}。");
        }

        return output;
    }

    [GeneratedRegex("^[0-9a-fA-F]{40}$", RegexOptions.CultureInvariant)]
    private static partial Regex ImmutableRevisionRegex();

    [GeneratedRegex("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Regex();
}
