namespace InputCompleter.Benchmarks;

internal static class SelectionEngine
{
    private const double RequiredLeadPercentagePoints = 5d;

    public static SelectionReport Create(ModelBenchmarkRun run, IReadOnlyList<BlindRating>? ratings)
    {
        CandidateBenchmarkResult baseline = run.Candidates.Single(
            candidate => candidate.Provenance.Role == CandidateRole.Qwen25Baseline);
        IReadOnlyList<BlindRating> actualRatings = ratings ?? [];
        int requiredRatingsPerCandidate = run.CaretCases.Count;
        var usefulRates = new Dictionary<string, double?>(StringComparer.Ordinal);

        foreach (CandidateBenchmarkResult candidate in run.Candidates)
        {
            BlindRating[] candidateRatings = actualRatings
                .Where(rating => string.Equals(rating.CandidateId, candidate.Provenance.Id, StringComparison.Ordinal))
                .ToArray();
            usefulRates[candidate.Provenance.Id] = candidateRatings.Length == requiredRatingsPerCandidate
                ? candidateRatings.Count(rating => rating.Useful) * 100d / requiredRatingsPerCandidate
                : null;
        }

        bool complete = usefulRates.Values.All(rate => rate.HasValue);
        string ratingStatus = actualRatings.Count == 0 ? "not-started" : complete ? "complete" : "partial";
        double? baselineRate = usefulRates[baseline.Provenance.Id];
        var evidence = run.Candidates.Select(candidate =>
        {
            int ratedCount = actualRatings.Count(rating => string.Equals(
                rating.CandidateId,
                candidate.Provenance.Id,
                StringComparison.Ordinal));
            double? usefulRate = usefulRates[candidate.Provenance.Id];
            double? lead = usefulRate.HasValue && baselineRate.HasValue
                ? usefulRate.Value - baselineRate.Value
                : null;
            bool eligible = candidate.Provenance.Role != CandidateRole.Qwen25Baseline
                && complete
                && candidate.Provenance.Verified
                && candidate.Performance.Passed
                && lead is >= RequiredLeadPercentagePoints;
            return new CandidateSelectionEvidence(
                candidate.Provenance.Role,
                candidate.Provenance.Id,
                candidate.Provenance.Verified,
                candidate.Performance.Passed,
                ratedCount,
                requiredRatingsPerCandidate,
                usefulRate,
                lead,
                eligible);
        }).ToArray();

        var rules = new SelectionRules(
            RequiredLeadPercentagePoints,
            true,
            true,
            "任何有用率平局都保留 Qwen2.5 基线");
        if (!complete)
        {
            bool baselineUsable = baseline.Provenance.Verified && baseline.Performance.Passed;
            return Build(
                run,
                ratingStatus,
                finalDecision: false,
                baselineUsable ? "keep-baseline-pending-blind-review" : "no-selection-pending-blind-review",
                baselineUsable ? baseline.Provenance.Id : null,
                "盲评尚未完整回填；不得从未完成评分推断胜者，暂时保留经验证且通过性能门槛的 Qwen2.5 基线。",
                rules,
                evidence);
        }

        CandidateSelectionEvidence[] eligibleQwen35 = evidence
            .Where(candidate => candidate.EligibleToReplaceBaseline)
            .ToArray();
        if (eligibleQwen35.Length > 0)
        {
            double bestRate = eligibleQwen35.Max(candidate => candidate.UsefulRatePercent!.Value);
            CandidateSelectionEvidence[] winners = eligibleQwen35
                .Where(candidate => Math.Abs(candidate.UsefulRatePercent!.Value - bestRate) < 0.000_001d)
                .ToArray();
            if (winners.Length == 1)
            {
                return Build(
                    run,
                    ratingStatus,
                    finalDecision: true,
                    "select-qwen35",
                    winners[0].CandidateId,
                    "该 Qwen3.5 候选供应链可复现、通过全部模型性能门槛，且盲评有用率相对 Qwen2.5 至少领先 5 个百分点。",
                    rules,
                    evidence);
            }

            if (baseline.Provenance.Verified && baseline.Performance.Passed)
            {
                return Build(
                    run,
                    ratingStatus,
                    finalDecision: true,
                    "keep-baseline-qwen35-tie",
                    baseline.Provenance.Id,
                    "多个合格 Qwen3.5 候选的盲评有用率并列；按预注册规则保留 Qwen2.5。",
                    rules,
                    evidence);
            }
        }

        if (baseline.Provenance.Verified && baseline.Performance.Passed)
        {
            return Build(
                run,
                ratingStatus,
                finalDecision: true,
                "keep-baseline",
                baseline.Provenance.Id,
                "没有 Qwen3.5 候选同时满足供应链、全部性能门槛和至少 5 个百分点盲评领先，保留 Qwen2.5。",
                rules,
                evidence);
        }

        return Build(
            run,
            ratingStatus,
            finalDecision: true,
            "no-eligible-model",
            null,
            "没有候选满足完整选择规则；不得发布模型胜者。",
            rules,
            evidence);
    }

    private static SelectionReport Build(
        ModelBenchmarkRun run,
        string ratingStatus,
        bool finalDecision,
        string decisionCode,
        string? selectedCandidateId,
        string explanation,
        SelectionRules rules,
        IReadOnlyList<CandidateSelectionEvidence> evidence)
    {
        return new SelectionReport(
            1,
            run.RunId,
            DateTimeOffset.UtcNow,
            ratingStatus,
            finalDecision,
            decisionCode,
            selectedCandidateId,
            explanation,
            rules,
            evidence);
    }
}
