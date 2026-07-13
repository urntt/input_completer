namespace InputCompleter.Benchmarks;

public enum CandidateRole
{
    Qwen25Baseline,
    Qwen35Base,
    Qwen35PostTrained,
}

public sealed class ModelBenchmarkConfiguration
{
    public int SchemaVersion { get; init; }

    public IReadOnlyList<ModelCandidateSpec> Candidates { get; init; } = [];
}

public sealed class ModelCandidateSpec
{
    public CandidateRole Role { get; init; }

    public string Id { get; init; } = string.Empty;

    public string Repository { get; init; } = string.Empty;

    public string Revision { get; init; } = string.Empty;

    public string FileName { get; init; } = string.Empty;

    public long Length { get; init; }

    public string Sha256 { get; init; } = string.Empty;

    public string License { get; init; } = string.Empty;

    public string Quantization { get; init; } = string.Empty;

    public int PromptProfileVersion { get; init; }

    public string Path { get; init; } = string.Empty;
}

public sealed class CaretContextSuite
{
    public int SchemaVersion { get; init; }

    public IReadOnlyList<CaretContextCase> Cases { get; init; } = [];
}

public sealed class CaretContextCase
{
    public string Id { get; init; } = string.Empty;

    public string Language { get; init; } = string.Empty;

    public string Prefix { get; init; } = string.Empty;

    public string Suffix { get; init; } = string.Empty;
}

public sealed record LlamaRuntimeProvenance(
    string Tag,
    string Commit,
    string Asset,
    string ExpectedArchiveSha256,
    string ActualArchiveSha256,
    string ServerExecutableSha256,
    string VersionOutput,
    bool Verified);

public sealed record CandidateProvenance(
    CandidateRole Role,
    string Id,
    string Repository,
    string Revision,
    string FileName,
    long ExpectedLength,
    long ActualLength,
    string ExpectedSha256,
    string ActualSha256,
    string License,
    string Quantization,
    int PromptProfileVersion,
    string ResolvedPath,
    bool Verified);

public sealed record ModelCaseResult(
    string CaseId,
    string Language,
    double? FirstTokenMilliseconds,
    double TotalMilliseconds,
    long PeakWorkingSetBytes,
    string RawOutput,
    string Completion,
    string? ErrorCode);

public sealed record ModelPerformanceSummary(
    int CaseCount,
    int SuccessfulCaseCount,
    int EmptyCompletionCount,
    double? FirstTokenP50Milliseconds,
    double? FirstTokenP95Milliseconds,
    double? FirstTokenP99Milliseconds,
    double? TotalP50Milliseconds,
    double? TotalP95Milliseconds,
    double? TotalP99Milliseconds,
    long PeakWorkingSetBytes,
    double? IdleCpuPercent,
    ModelPerformanceGates Gates,
    bool Passed);

public sealed record ModelPerformanceGates(
    double TotalP95MaximumMilliseconds,
    long PeakWorkingSetMaximumBytes,
    double IdleCpuMaximumPercent,
    bool RequireAllCasesSuccessful);

public sealed record CandidateBenchmarkResult(
    CandidateProvenance Provenance,
    ModelPerformanceSummary Performance,
    IReadOnlyList<ModelCaseResult> Cases,
    string? StartupErrorCode);

public sealed record ModelBenchmarkParameters(
    int ContextTokens,
    int MaximumGeneratedTokens,
    int MaximumCompletionCharacters,
    int Threads,
    int Seed,
    double Temperature,
    int IdleSampleMilliseconds,
    string Endpoint);

public sealed record ModelBenchmarkRun(
    int SchemaVersion,
    string RunId,
    DateTimeOffset GeneratedAtUtc,
    EnvironmentSnapshot Environment,
    LlamaRuntimeProvenance Runtime,
    ModelBenchmarkParameters Parameters,
    IReadOnlyList<CaretContextCase> CaretCases,
    IReadOnlyList<CandidateBenchmarkResult> Candidates);

public sealed record BlindKey(int SchemaVersion, string RunId, IReadOnlyList<BlindKeyEntry> Entries);

public sealed record BlindKeyEntry(string CaseId, string CandidateSlot, string CandidateId);

public sealed record BlindRating(string CaseId, string CandidateId, bool Useful);

public sealed record CandidateSelectionEvidence(
    CandidateRole Role,
    string CandidateId,
    bool SupplyChainVerified,
    bool PerformancePassed,
    int RatedCount,
    int RequiredRatingCount,
    double? UsefulRatePercent,
    double? LeadOverBaselinePercentagePoints,
    bool EligibleToReplaceBaseline);

public sealed record SelectionRules(
    double RequiredQwen35LeadPercentagePoints,
    bool RequireVerifiedSupplyChain,
    bool RequireAllPerformanceGates,
    string TieBreaker);

public sealed record SelectionReport(
    int SchemaVersion,
    string RunId,
    DateTimeOffset GeneratedAtUtc,
    string RatingStatus,
    bool FinalDecision,
    string DecisionCode,
    string? SelectedCandidateId,
    string Explanation,
    SelectionRules Rules,
    IReadOnlyList<CandidateSelectionEvidence> Candidates);
