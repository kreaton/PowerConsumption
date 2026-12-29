using PowerConsumption.Data;

namespace PowerConsumption.Tests;

/// <summary>Tests of the timing score and the ISO weeks, on made-up hours, sessions and prices.</summary>
public class TimingTests
{
    private static readonly DateOnly Day = new(2026, 11, 10); // a Tuesday
    private static readonly DateTime Midnight = DanishTime.StartOfDayUtc(Day);

    /// <summary>A price of <paramref name="kr"/> incl. 25 % VAT.</summary>
    private static Money Kr(double kr) => new(kr * 0.8, kr * 0.2);

    private static HourlyEnergy Hour(int hour, double kwh, double price) =>
        new(Midnight.AddHours(hour), kwh, 0, PriceBreakdown.Zero with { Total = Kr(price) }, null);

    private static Dictionary<DateTime, Money> Prices(params double[] prices) =>
        prices.Select((p, i) => (Hour: Midnight.AddHours(i), Price: Kr(p))).ToDictionary(x => x.Hour, x => x.Price);

    private static ChargingSession Session(double startHour, double endHour, double kwh, double cost) =>
        new("s", "ZAP", Midnight.AddHours(startHour), Midnight.AddHours(endHour), kwh, Kr(cost), 0, MaxKwhPerHour: 10);

    // 20 kWh at 10 kWh/h: at once 3 + 2 kr/kWh = 50 kr, best 1 + 1 = 20 kr.
    [Fact]
    public void Session_is_held_against_charging_at_once_and_the_cheapest_hours()
    {
        var t = TimingCalculator.ScoreSession(Session(0, 4, 20, cost: 26), Prices(3, 2, 1, 1))!.Value;

        Assert.Equal(50, t.Untimed.Total, 6);
        Assert.Equal(20, t.Best.Total, 6);
        Assert.Equal(24, t.Saved.Total, 6);
        Assert.Equal(6, t.Missed.Total, 6);
        Assert.Equal(0.8, t.Score(includeVat: true)!.Value, 6);
        Assert.Equal(0.8, t.Score(includeVat: false)!.Value, 6);
    }

    // Plugged in 00:30–01:30: each hour can give only half its power, so all 10 kWh are forced.
    [Fact]
    public void Part_hours_count_for_the_time_connected()
    {
        var t = TimingCalculator.ScoreSession(Session(0.5, 1.5, 10, cost: 20), Prices(3, 1))!.Value;
        Assert.Equal(20, t.Untimed.Total, 6);
        Assert.Equal(20, t.Best.Total, 6);
        Assert.Null(t.Score(true)); // nothing to gain
    }

    [Fact]
    public void Sessions_without_full_prices_or_with_hardly_any_energy_are_not_scored()
    {
        Assert.Null(TimingCalculator.ScoreSession(Session(0, 3, 10, 10), Prices(1, 1)));
        Assert.Null(TimingCalculator.ScoreSession(Session(0, 2, 0.5, 1), Prices(1, 1)));
    }

    // Base 0.1 kWh; loads of 1 and 0.6 above it at 3 kr. Prices: two cheap hours (1 and 2), the rest 3.
    [Fact]
    public void Large_loads_are_moved_to_the_cheapest_hours_largest_first()
    {
        var day = Enumerable.Range(0, 24)
            .Select(h => Hour(h, h == 18 ? 1.1 : h == 19 ? 0.7 : h == 12 ? 0.4 : 0.1, h == 2 ? 1 : h == 3 ? 2 : 3)).ToList();
        var t = TimingCalculator.ScoreLargeLoads(day)!.Value;

        Assert.Equal(1.6, t.Kwh, 6); // 0.4 is not 0.5 above the base
        Assert.Equal(4.8, t.Actual.Total, 6);
        Assert.Equal(1.6 * 69 / 24, t.Untimed.Total, 6);
        Assert.Equal(1 * 1 + 0.6 * 2, t.Best.Total, 6);
        Assert.True(t.Score(true) < 0);
        Assert.Null(TimingCalculator.ScoreLargeLoads(day.Take(22).ToList()));
    }

    // A session over Sunday midnight counts in the week it started; totals are sums of kroner.
    [Fact]
    public void Timing_lands_in_the_period_the_session_started()
    {
        var monday = EnergyAggregator.Monday(Day);
        var start = DanishTime.StartOfDayUtc(monday.AddDays(7)).AddHours(-1);
        var session = new ChargingSession("s", "ZAP", start, start.AddHours(3), 10, Kr(10), 0, 10);
        HourlyPrice[] prices = [new(start, Kr(3)), new(start.AddHours(1), Kr(1)), new(start.AddHours(2), Kr(1))];

        var report = TimingCalculator.Calculate([], [session], prices, Granularity.Week, monday, monday.AddDays(14));

        Assert.Equal(2, report.Periods.Count);
        Assert.Equal(20, report.Periods[0].Ev.Saved.Total, 6);
        Assert.Equal(0, report.Periods[1].Ev.Kwh);
        Assert.Equal(20, report.Total.Ev.Saved.Total, 6);
    }

    // 2026 has 53 ISO weeks: Mon 29 Dec 2025 to Sun 3 Jan 2027.
    [Fact]
    public void Weeks_run_monday_to_sunday_over_the_iso_year()
    {
        var (from, to) = EnergyService.RangeFor(Granularity.Week, new DateOnly(2026, 12, 29));
        Assert.Equal((new DateOnly(2025, 12, 29), new DateOnly(2027, 1, 4)), (from, to));

        var weeks = EnergyAggregator.Aggregate([], [], Granularity.Week, from, to);
        Assert.Equal(53, weeks.Count);
        Assert.All(weeks, w => Assert.Equal(DayOfWeek.Monday, w.Start.DayOfWeek));
        // The weeks the clocks change are an hour short and an hour long.
        Assert.Equal([167, 169], weeks.Select(w => w.ExpectedHours).Where(h => h != 168));
        Assert.Equal(new DateOnly(2026, 11, 9), EnergyAggregator.Monday(new DateOnly(2026, 11, 15)));
    }
}
