using SuiMei.Session4.Contracts;

namespace SuiMei.Session4.Services;

public sealed class CalibrationEvaluator : ICalibrationEvaluator
{
    public CalibrationResult Evaluate(CalibrationInput? input)
    {
        if (input is null ||
            input.Readings is null ||
            input.Readings.Count == 0 ||
            input.UpperLimit < input.LowerLimit ||
            input.Resolution <= 0m)
        {
            return new CalibrationResult
            {
                Code = ResultCode.InvalidInput,
                Outcome = CalibrationOutcome.Passed,
                MaxDeviation = 0m,
                OutOfToleranceCount = 0,
                RequiresOutOfService = false
            };
        }

        int outCount = 0;
        decimal maxDeviationRaw = 0m;

        for (int i = 0; i < input.Readings.Count; i++)
        {
            decimal reading = input.Readings[i];
            decimal deviation = 0m;

            if (reading < input.LowerLimit)
            {
                outCount++;
                deviation = input.LowerLimit - reading;
            }
            else if (reading > input.UpperLimit)
            {
                outCount++;
                deviation = reading - input.UpperLimit;
            }

            if (deviation > maxDeviationRaw)
            {
                maxDeviationRaw = deviation;
            }
        }

        decimal maxDeviation = Math.Round(maxDeviationRaw, 4, MidpointRounding.AwayFromZero);
        bool failed = outCount > 0;

        return new CalibrationResult
        {
            Code = failed ? ResultCode.OutOfTolerance : ResultCode.Ok,
            Outcome = failed ? CalibrationOutcome.Failed : CalibrationOutcome.Passed,
            MaxDeviation = maxDeviation,
            OutOfToleranceCount = outCount,
            RequiresOutOfService = failed
        };
    }
}
