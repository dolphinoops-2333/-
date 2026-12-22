using System;
using GoldenCrust.Session4.Contracts;

namespace GoldenCrust.Session4.Services;

public sealed class FreshnessMarkdownEvaluator : IFreshnessMarkdownEvaluator
{
    private const string VerdictFresh = "FRESH";
    private const string VerdictMarkdown = "MARKDOWN";
    private const string VerdictDiscard = "DISCARD";

    public FreshnessMarkdownResult Evaluate(FreshnessMarkdownInput? input)
    {
        if (input is null
            || input.ReferenceAt < input.BakedAt
            || input.SellableHours <= 0m
            || input.MarkdownAfterHours < 0m
            || input.MarkdownAfterHours > input.SellableHours)
        {
            return new FreshnessMarkdownResult
            {
                Code = ResultCode.InvalidInput,
                ElapsedHours = 0m,
                RemainingHours = 0m,
                Verdict = "",
                MarkdownPercent = 0
            };
        }

        var rawElapsedHours = (decimal)(input.ReferenceAt - input.BakedAt).Ticks / TimeSpan.TicksPerHour;
        var elapsedHours = Math.Round(rawElapsedHours, 4, MidpointRounding.AwayFromZero);

        var rawRemaining = input.SellableHours - elapsedHours;
        var remainingHours = rawRemaining <= 0m
            ? 0m
            : Math.Round(rawRemaining, 4, MidpointRounding.AwayFromZero);

        if (elapsedHours < input.MarkdownAfterHours)
        {
            return new FreshnessMarkdownResult
            {
                Code = ResultCode.Ok,
                ElapsedHours = elapsedHours,
                RemainingHours = remainingHours,
                Verdict = VerdictFresh,
                MarkdownPercent = 0
            };
        }

        if (elapsedHours < input.SellableHours)
        {
            var markdownPercent = remainingHours * 4m > input.SellableHours ? 20 : 40;
            return new FreshnessMarkdownResult
            {
                Code = ResultCode.Ok,
                ElapsedHours = elapsedHours,
                RemainingHours = remainingHours,
                Verdict = VerdictMarkdown,
                MarkdownPercent = markdownPercent
            };
        }

        return new FreshnessMarkdownResult
        {
            Code = ResultCode.ShelfLifeExpired,
            ElapsedHours = elapsedHours,
            RemainingHours = 0m,
            Verdict = VerdictDiscard,
            MarkdownPercent = 100
        };
    }
}
