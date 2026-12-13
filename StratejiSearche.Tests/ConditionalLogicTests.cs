using System.Text.Json;
using System.Text.Json.Serialization;
using StratejiSearche.Core;

namespace StratejiSearche.Tests;

/// <summary>Strateji editöründeki EĞER / DEĞİLSE EĞER / DEĞİLSE dalları ve iç içe VE/VEYA/DEĞİL grupları.</summary>
public class ConditionalLogicTests
{
    private static readonly JsonSerializerOptions StoreOptions = new() { Converters = { new JsonStringEnumConverter() } };

    /// <summary>Kapanışları 10, 20, 30, 40, 50 olan mumlar.</summary>
    private static List<Candle> Steps() =>
        TestData.Hourly((10, 10, 10, 10), (20, 20, 20, 20), (30, 30, 30, 30), (40, 40, 40, 40), (50, 50, 50, 50));

    private static Condition PriceAbove(double v) => new() { Left = Operand.Price(), Op = Comparator.Above, Right = Operand.Const(v) };
    private static Condition PriceBelow(double v) => new() { Left = Operand.Price(), Op = Comparator.Below, Right = Operand.Const(v) };
    private static RuleGroup Always() => new() { Conditions = { PriceAbove(0) } };

    private static bool[] Eval(RuleGroup g) => RuleEvaluator.Evaluate(g, Steps(), new Dictionary<string, double[]>());

    [Fact]
    public void Nested_or_group_inside_and_group()
    {
        // fiyat > 15 VE (fiyat < 25 VEYA fiyat > 45)
        var g = new RuleGroup
        {
            MatchAll = true,
            Conditions = { PriceAbove(15) },
            Groups = { new RuleGroup { MatchAll = false, Conditions = { PriceBelow(25), PriceAbove(45) } } }
        };
        Assert.Equal(new[] { false, true, false, false, true }, Eval(g));
    }

    [Fact]
    public void Nested_and_group_inside_or_group_two_levels_deep()
    {
        // fiyat < 15 VEYA (fiyat > 25 VE (fiyat < 35 VEYA fiyat > 45))
        var g = new RuleGroup
        {
            MatchAll = false,
            Conditions = { PriceBelow(15) },
            Groups =
            {
                new RuleGroup
                {
                    MatchAll = true,
                    Conditions = { PriceAbove(25) },
                    Groups = { new RuleGroup { MatchAll = false, Conditions = { PriceBelow(35), PriceAbove(45) } } }
                }
            }
        };
        Assert.Equal(new[] { true, false, true, false, true }, Eval(g));
    }

    [Fact]
    public void Negated_group_inverts_result_but_empty_group_stays_false()
    {
        var not = new RuleGroup { Negate = true, Conditions = { PriceAbove(25) } };
        Assert.Equal(new[] { true, true, false, false, false }, Eval(not));

        var emptyNot = new RuleGroup { Negate = true };
        Assert.All(Eval(emptyNot), Assert.False);
    }

    [Fact]
    public void Empty_sub_group_is_ignored()
    {
        var g = new RuleGroup { MatchAll = true, Conditions = { PriceAbove(25) }, Groups = { new RuleGroup(), new RuleGroup { MatchAll = false } } };
        Assert.Equal(new[] { false, false, true, true, true }, Eval(g));
        Assert.False(g.IsEmpty);
        Assert.True(new RuleGroup { Groups = { new RuleGroup() } }.IsEmpty);
    }

    [Fact]
    public void If_branch_rules_replace_default_rules_while_condition_holds()
    {
        // EĞER fiyat > 25 → long; DEĞİLSE → short
        var def = new StrategyDefinition
        {
            ShortEntry = Always(),
            Branches = { new StrategyBranch { When = new RuleGroup { Conditions = { PriceAbove(25) } }, LongEntry = Always() } }
        };
        Assert.Equal(new[] { -1, -1, 1, 1, 1 }, new RuleBasedStrategy(def).GenerateTargets(Steps()));
    }

    [Fact]
    public void First_matching_branch_wins_like_else_if()
    {
        // EĞER fiyat > 35 → long; DEĞİLSE EĞER fiyat > 15 → short; DEĞİLSE → kural yok
        var def = new StrategyDefinition
        {
            Branches =
            {
                new StrategyBranch { Name = "güçlü", When = new RuleGroup { Conditions = { PriceAbove(35) } }, LongEntry = Always() },
                new StrategyBranch { Name = "orta", When = new RuleGroup { Conditions = { PriceAbove(15) } }, ShortEntry = Always() },
            }
        };
        var candles = Steps();
        Assert.Equal(new[] { -1, 1, 1, 0, 0 }, RuleEvaluator.ActiveBranches(def, candles, new Dictionary<string, double[]>()));
        Assert.Equal(new[] { 0, -1, -1, 1, 1 }, new RuleBasedStrategy(def).GenerateTargets(candles));
    }

    [Fact]
    public void Exit_rules_of_active_branch_are_used()
    {
        // Ana kurallar: her mumda long giriş. EĞER fiyat > 35 dalı: long çıkış (giriş yok) → pozisyon kapanır.
        var def = new StrategyDefinition
        {
            LongEntry = Always(),
            Branches = { new StrategyBranch { When = new RuleGroup { Conditions = { PriceAbove(35) } }, LongExit = Always() } }
        };
        Assert.Equal(new[] { 1, 1, 1, 0, 0 }, new RuleBasedStrategy(def).GenerateTargets(Steps()));
    }

    [Fact]
    public void Position_stays_open_on_branch_change_by_default()
    {
        // EĞER fiyat < 25 → long giriş; DEĞİLSE: kural yok. Varsayılan: pozisyon dal değişince açık kalır.
        var def = new StrategyDefinition
        {
            Branches = { new StrategyBranch { When = new RuleGroup { Conditions = { PriceBelow(25) } }, LongEntry = Always() } }
        };
        Assert.Equal(new[] { 1, 1, 1, 1, 1 }, new RuleBasedStrategy(def).GenerateTargets(Steps()));
    }

    [Fact]
    public void Close_on_branch_change_exits_position_and_skips_entry_on_that_bar()
    {
        var def = new StrategyDefinition
        {
            CloseOnBranchChange = true,
            Branches = { new StrategyBranch { When = new RuleGroup { Conditions = { PriceBelow(25) } }, LongEntry = Always() } }
        };
        Assert.Equal(new[] { 1, 1, 0, 0, 0 }, new RuleBasedStrategy(def).GenerateTargets(Steps()));

        // Yeni dal da giriş istiyorsa: geçiş mumunda kapanır, bir sonraki mumda yeni dalın kuralıyla açılır
        def.ShortEntry = Always();
        Assert.Equal(new[] { 1, 1, 0, -1, -1 }, new RuleBasedStrategy(def).GenerateTargets(Steps()));
    }

    [Fact]
    public void Close_on_branch_change_has_no_effect_without_branches()
    {
        var def = new StrategyDefinition { CloseOnBranchChange = true, LongEntry = Always() };
        Assert.All(new RuleBasedStrategy(def).GenerateTargets(Steps()), t => Assert.Equal(1, t));
    }

    [Fact]
    public void Branch_with_empty_condition_never_activates()
    {
        var def = new StrategyDefinition
        {
            LongEntry = Always(),
            Branches = { new StrategyBranch { ShortEntry = Always() } }
        };
        Assert.All(new RuleBasedStrategy(def).GenerateTargets(Steps()), t => Assert.Equal(1, t));
    }

    [Fact]
    public void Old_saved_json_without_branches_or_groups_still_loads_and_runs()
    {
        // Bu özellikten önce kaydedilmiş bir stratejinin JSON'u (Groups / Negate / Branches alanları yok)
        const string oldJson = """
        {
          "Name": "Eski strateji",
          "LongEntry": { "MatchAll": true, "Conditions": [
            { "Left": { "Kind": "Price", "P1": 0, "P2": 0, "P3": 0, "Output": 0, "Timeframe": null },
              "Op": "Above", "Right": { "Kind": "Constant", "P1": 25, "P2": 0, "P3": 0, "Output": 0, "Timeframe": null },
              "WithinBars": 1, "TolerancePct": 0.05 } ] },
          "LongExit": { "MatchAll": true, "Conditions": [] },
          "ShortEntry": { "MatchAll": true, "Conditions": [] },
          "ShortExit": { "MatchAll": true, "Conditions": [] },
          "Trailing": { "Mode": "None", "Value": 3, "AtrPeriod": 14, "ForLong": true, "ForShort": true }
        }
        """;
        var def = JsonSerializer.Deserialize<StrategyDefinition>(oldJson, StoreOptions)!;
        Assert.NotNull(def.Branches);
        Assert.Empty(def.Branches);
        Assert.Empty(def.LongEntry.Groups);
        Assert.False(def.LongEntry.Negate);
        Assert.False(def.CloseOnBranchChange);
        Assert.Equal(new[] { 0, 0, 1, 1, 1 }, new RuleBasedStrategy(def).GenerateTargets(Steps()));
    }

    [Fact]
    public void Branches_and_nested_groups_round_trip_through_json()
    {
        var def = StrategyStore.BranchSample();
        string json = JsonSerializer.Serialize(def, StoreOptions);
        var back = JsonSerializer.Deserialize<StrategyDefinition>(json, StoreOptions)!;

        Assert.Single(back.Branches);
        Assert.Equal("Trend", back.Branches[0].Name);
        Assert.Single(back.Branches[0].LongEntry.Groups);
        Assert.False(back.Branches[0].LongEntry.Groups[0].MatchAll);
        Assert.Equal(def.AllConditions().Select(c => c.Left.Key() + c.Op + c.Right.Key()),
                     back.AllConditions().Select(c => c.Left.Key() + c.Op + c.Right.Key()));

        var candles = TestData.RandomWalk(800);
        Assert.Equal(new RuleBasedStrategy(def).GenerateTargets(candles), new RuleBasedStrategy(back).GenerateTargets(candles));
    }

    [Fact]
    public void Branch_sample_uses_both_regimes_on_random_data()
    {
        var def = StrategyStore.BranchSample();
        var candles = TestData.RandomWalk(2000);
        var active = RuleEvaluator.ActiveBranches(def, candles, new Dictionary<string, double[]>());
        Assert.Contains(0, active);
        Assert.Contains(-1, active);
        var targets = new RuleBasedStrategy(def).GenerateTargets(candles);
        Assert.Contains(targets, t => t != 0);
    }

    [Fact]
    public void All_conditions_include_branches_and_nested_groups()
    {
        var def = StrategyStore.BranchSample();
        // ana kurallar 4 + dal: EĞER 1, LG 1+2, LÇ 1, SG 1+2, SÇ 1
        Assert.Equal(13, def.AllConditions().Count());
        Assert.Equal(4 + 5, def.RootGroups().Count());
    }

    [Fact]
    public void Parameter_sweep_reaches_conditions_inside_branches_and_nested_groups()
    {
        var def = new StrategyDefinition
        {
            Branches =
            {
                new StrategyBranch
                {
                    When = new RuleGroup { Conditions = { new Condition { Left = Operand.Of(IndicatorKind.Adx, 14), Op = Comparator.Above, Right = Operand.Const(25) } } },
                    LongEntry = new RuleGroup
                    {
                        Groups = { new RuleGroup { Conditions = { new Condition { Left = Operand.Of(IndicatorKind.Rsi, 9), Op = Comparator.Below, Right = Operand.Const(30) } } } }
                    }
                }
            }
        };
        var slots = ParameterSweep.GetSlots(def);
        var rsiSlot = Assert.Single(slots, s => s.BaseLabel.Contains("RSI"));
        Assert.Contains("Dal 1 Long Giriş", rsiSlot.BaseLabel);
        Assert.Single(slots, s => s.BaseLabel.Contains("Dal 1 EĞER koşulu") && s.BaseLabel.Contains("ADX"));

        var ranges = new List<SweepRange> { new() { Slot = rsiSlot, From = 21, To = 21, Step = 1 } };
        var d = ParameterSweep.BuildStrategy(def, ranges, new[] { 21.0 }, out _);
        Assert.Equal(21, d.Branches[0].LongEntry.Groups[0].Conditions[0].Left.P1);
        Assert.Equal(9, def.Branches[0].LongEntry.Groups[0].Conditions[0].Left.P1);   // asıl strateji değişmez
    }

    [Fact]
    public void Strategy_without_branches_gives_same_slots_as_before()
    {
        var slots = ParameterSweep.GetSlots(SampleStrategies.EmaCross(10, 30));
        Assert.Equal(2, slots.Count);
        Assert.StartsWith("Long Giriş #1", slots[0].BaseLabel);
    }

    [Fact]
    public void Group_description_reads_like_a_formula()
    {
        var g = new RuleGroup
        {
            MatchAll = true,
            Conditions = { PriceAbove(15) },
            Groups = { new RuleGroup { MatchAll = false, Negate = true, Conditions = { PriceBelow(25), PriceAbove(45) } } }
        };
        string text = g.Describe();
        Assert.Contains(" VE (DEĞİL [", text);
        Assert.Contains(" VEYA ", text);
    }
}
