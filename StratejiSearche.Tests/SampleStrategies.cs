using StratejiSearche.Core;

namespace StratejiSearche.Tests;

internal static class SampleStrategies
{
    public static StrategyDefinition EmaCross(int fast, int slow)
    {
        var f = Operand.Of(IndicatorKind.Ema, fast);
        var sl = Operand.Of(IndicatorKind.Ema, slow);
        return new StrategyDefinition
        {
            Name = "EMA test",
            LongEntry = new RuleGroup { Conditions = { new Condition { Left = f, Op = Comparator.CrossesAbove, Right = sl } } },
            ShortEntry = new RuleGroup { Conditions = { new Condition { Left = f, Op = Comparator.CrossesBelow, Right = sl } } },
        };
    }

    public static StrategyDefinition BollingerStoch() => new()
    {
        Name = "BB + Stoch test",
        LongEntry = new RuleGroup
        {
            Conditions =
            {
                new Condition { Left = Operand.Price(), Op = Comparator.Below, Right = Operand.Of(IndicatorKind.Bollinger, 20, 2, 0, 2) },
                new Condition { Left = Operand.Of(IndicatorKind.Stochastic, 14, 3), Op = Comparator.Below, Right = Operand.Const(30) },
            }
        },
        LongExit = new RuleGroup
        {
            Conditions = { new Condition { Left = Operand.Price(), Op = Comparator.Above, Right = Operand.Of(IndicatorKind.Sma, 20) } }
        },
        ShortEntry = new RuleGroup
        {
            Conditions =
            {
                new Condition { Left = Operand.Price(), Op = Comparator.Above, Right = Operand.Of(IndicatorKind.Bollinger, 20, 2, 0, 0) },
                new Condition { Left = Operand.Of(IndicatorKind.Stochastic, 14, 3, 0, 1), Op = Comparator.Above, Right = Operand.Const(70) },
            }
        },
        ShortExit = new RuleGroup
        {
            Conditions = { new Condition { Left = Operand.Price(), Op = Comparator.Below, Right = Operand.Of(IndicatorKind.Sma, 20) } }
        },
    };
}
