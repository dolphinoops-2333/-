using SuiMei.Session4.Contracts;
using SuiMei.Session4.Services;
using Xunit;

namespace SuiMei.Session4.Tests;

public class CalibrationEvaluatorTests
{
    private readonly CalibrationEvaluator _evaluator = new();

    [Fact]
    public void InvalidInputs_ReturnInvalidInput()
    {
        Assert.Equal(ResultCode.InvalidInput, _evaluator.Evaluate(null).Code);

        Assert.Equal(ResultCode.InvalidInput, _evaluator.Evaluate(new CalibrationInput
        {
            EquipmentId = "EQ-1", LowerLimit = 0m, UpperLimit = 10m, Resolution = 0.01m, Readings = null
        }).Code);

        Assert.Equal(ResultCode.InvalidInput, _evaluator.Evaluate(new CalibrationInput
        {
            EquipmentId = "EQ-1", LowerLimit = 0m, UpperLimit = 10m, Resolution = 0.01m, Readings = Array.Empty<decimal>()
        }).Code);

        Assert.Equal(ResultCode.InvalidInput, _evaluator.Evaluate(new CalibrationInput
        {
            EquipmentId = "EQ-1", LowerLimit = 10.5m, UpperLimit = 10.0m, Resolution = 0.01m, Readings = new[] { 10.2m }
        }).Code);

        Assert.Equal(ResultCode.InvalidInput, _evaluator.Evaluate(new CalibrationInput
        {
            EquipmentId = "EQ-1", LowerLimit = 0m, UpperLimit = 10m, Resolution = 0m, Readings = new[] { 5m }
        }).Code);

        Assert.Equal(ResultCode.InvalidInput, _evaluator.Evaluate(new CalibrationInput
        {
            EquipmentId = "EQ-1", LowerLimit = 0m, UpperLimit = 10m, Resolution = -0.1m, Readings = new[] { 5m }
        }).Code);
    }

    [Fact]
    public void ReadingsOnExactInclusiveBoundaries_PassWithZeroDeviation()
    {
        var result = _evaluator.Evaluate(new CalibrationInput
        {
            EquipmentId = "EQ-2",
            LowerLimit = -5.0m,
            UpperLimit = 5.0m,
            Resolution = 0.001m,
            Readings = new[] { -5.0m, 0m, 5.0m }
        });

        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal(CalibrationOutcome.Passed, result.Outcome);
        Assert.Equal(0, result.OutOfToleranceCount);
        Assert.Equal(0m, result.MaxDeviation);
        Assert.False(result.RequiresOutOfService);
    }

    [Fact]
    public void EqualLowerAndUpperLimits_AcceptsExactReadingAndRejectsOffset()
    {
        var pass = _evaluator.Evaluate(new CalibrationInput
        {
            EquipmentId = "EQ-3", LowerLimit = 10m, UpperLimit = 10m, Resolution = 0.1m, Readings = new[] { 10m }
        });
        Assert.Equal(ResultCode.Ok, pass.Code);
        Assert.Equal(CalibrationOutcome.Passed, pass.Outcome);

        var fail = _evaluator.Evaluate(new CalibrationInput
        {
            EquipmentId = "EQ-3", LowerLimit = 10m, UpperLimit = 10m, Resolution = 0.1m, Readings = new[] { 9.99985m }
        });
        Assert.Equal(ResultCode.OutOfTolerance, fail.Code);
        Assert.Equal(CalibrationOutcome.Failed, fail.Outcome);
        Assert.Equal(1, fail.OutOfToleranceCount);
        Assert.Equal(0.0002m, fail.MaxDeviation); // 0.00015 -> 0.0002 AwayFromZero
        Assert.True(fail.RequiresOutOfService);
    }

    [Fact]
    public void MultipleOutOfToleranceReadings_CountsAllAndPicksMaxDeviation_OrderIndependent()
    {
        var readingsA = new[] { 10.0m, 9.65m, 10.25m, 9.8m, 10.55555m };
        var readingsB = readingsA.Reverse().ToArray();

        var r1 = _evaluator.Evaluate(new CalibrationInput
        {
            EquipmentId = "EQ-4", LowerLimit = 9.8m, UpperLimit = 10.2m, Resolution = 0.01m, Readings = readingsA
        });
        var r2 = _evaluator.Evaluate(new CalibrationInput
        {
            EquipmentId = "EQ-4", LowerLimit = 9.8m, UpperLimit = 10.2m, Resolution = 0.01m, Readings = readingsB
        });

        Assert.Equal(ResultCode.OutOfTolerance, r1.Code);
        Assert.Equal(CalibrationOutcome.Failed, r1.Outcome);
        Assert.Equal(3, r1.OutOfToleranceCount);
        Assert.Equal(0.3556m, r1.MaxDeviation); // 10.55555 - 10.2 = 0.35555 -> 0.3556
        Assert.True(r1.RequiresOutOfService);

        Assert.Equal(r1.Code, r2.Code);
        Assert.Equal(r1.Outcome, r2.Outcome);
        Assert.Equal(r1.OutOfToleranceCount, r2.OutOfToleranceCount);
        Assert.Equal(r1.MaxDeviation, r2.MaxDeviation);
        Assert.Equal(r1.RequiresOutOfService, r2.RequiresOutOfService);
    }
}
