namespace PowerConsumption.Data;

/// <summary>The total price per kWh in one hour.</summary>
/// <param name="HourUtc">Start of the hour, UTC.</param>
/// <param name="Price">Strømligning's total per kWh.</param>
public sealed record HourlyPrice(DateTime HourUtc, Money Price);

/// <summary>
/// How well some consumption was placed on the cheap hours: what it cost, what it would have cost
/// without any timing, and the least it could have cost. Sum the amounts and then take the score;
/// averaging scores would let a day with nothing to gain weigh as much as an expensive one.
/// </summary>
/// <param name="Kwh">The kWh that were scored.</param>
/// <param name="Actual">What they cost.</param>
/// <param name="Untimed">What they would have cost without timing.</param>
/// <param name="Best">The least they could have cost, known afterwards.</param>
public readonly record struct TimingResult(double Kwh, Money Actual, Money Untimed, Money Best)
{
    /// <summary>With less than this to gain (kr), a percentage says nothing, so there is no score.</summary>
    public const double MinPossible = 0.5;

    /// <summary>What timing saved; negative when it cost money.</summary>
    public Money Saved => Untimed - Actual;

    /// <summary>What better timing could still have saved.</summary>
    public Money Missed => Actual - Best;

    /// <summary>The whole saving that was possible: <see cref="Saved"/> + <see cref="Missed"/>.</summary>
    public Money Possible => Untimed - Best;

    /// <summary>
    /// The share of the possible saving that was taken: 1 is the cheapest possible, 0 no better
    /// than no timing, below 0 worse than that. Null when there was next to nothing to gain.
    /// </summary>
    public double? Score(bool includeVat) =>
        Possible.Pick(includeVat) >= MinPossible ? Saved.Pick(includeVat) / Possible.Pick(includeVat) : null;

    public static TimingResult operator +(TimingResult a, TimingResult b) =>
        new(a.Kwh + b.Kwh, a.Actual + b.Actual, a.Untimed + b.Untimed, a.Best + b.Best);
}

/// <summary>The timing of one period: the EV sessions started in it, and the household's large loads.</summary>
public readonly record struct PeriodTiming(TimingResult Ev, TimingResult Loads)
{
    public static PeriodTiming operator +(PeriodTiming a, PeriodTiming b) => new(a.Ev + b.Ev, a.Loads + b.Loads);
}

/// <summary>A charging session with its timing; null when it is too small or lacks prices.</summary>
public sealed record SessionTiming(ChargingSession Session, TimingResult? Timing);

/// <summary>The timing of a whole view.</summary>
/// <param name="Periods">One per period in <see cref="EnergyReport.Periods"/>, in the same order.</param>
/// <param name="Total">All of the view.</param>
/// <param name="Sessions">Every session started in the view, scored where possible.</param>
public sealed record TimingReport(
    IReadOnlyList<PeriodTiming> Periods,
    PeriodTiming Total,
    IReadOnlyList<SessionTiming> Sessions);

/// <summary>
/// Scores how well consumption was moved to the cheap hours.
/// <para>
/// <b>EV:</b> each session against charging at full power from the moment the car was connected
/// (untimed), and against the cheapest hours while it was connected (best).
/// </para>
/// <para>
/// <b>Large loads:</b> washing machine, dishwasher and the like are not metered on their own, so
/// this is an estimate: hours well above the day's median, counting only what is above it. They
/// are held against the day's average price (untimed) and the same loads moved to the day's
/// cheapest hours (best). Cooking is included.
/// </para>
/// </summary>
public static class TimingCalculator
{
    /// <summary>Smaller sessions are not scored (the car only topped up or was just connected).</summary>
    public const double MinSessionKwh = 1;

    /// <summary>An hour has a large load when the household is at least this much above the day's median, kWh.</summary>
    public const double LargeLoadKwh = 0.5;

    /// <summary>Hours from this level up are left out: typically EV charging that Zaptec stamped in another hour than the meter.</summary>
    public const double MaxHouseholdKwh = 3;

    /// <summary>A day needs this many priced hours to be scored (the shortest day has 23).</summary>
    public const int MinHoursPerDay = 23;

    /// <summary>Scores every session and day, and sums them into the periods of the view.</summary>
    /// <param name="hourly">The view's metered hours; whole Danish days.</param>
    /// <param name="sessions">Sessions started in the view.</param>
    /// <param name="prices">Prices covering the sessions, also after the end of the view.</param>
    public static TimingReport Calculate(
        IReadOnlyList<HourlyEnergy> hourly,
        IReadOnlyList<ChargingSession> sessions,
        IReadOnlyList<HourlyPrice> prices,
        Granularity granularity,
        DateOnly from,
        DateOnly toExclusive)
    {
        var priceByHour = prices.ToDictionary(p => p.HourUtc, p => p.Price);
        var scored = sessions.Select(s => new SessionTiming(s, ScoreSession(s, priceByHour))).ToList();

        var byPeriod = new Dictionary<DateTime, PeriodTiming>();
        var total = default(PeriodTiming);
        foreach (var s in scored)
        {
            if (s.Timing is { } ev)
                Add(s.Session.StartUtc, new PeriodTiming(ev, default));
        }
        foreach (var day in hourly.GroupBy(h => EnergyAggregator.PeriodStartUtc(h.HourUtc, Granularity.Day)))
        {
            if (ScoreLargeLoads(day.ToList()) is { } loads)
                Add(day.Key, new PeriodTiming(default, loads));
        }

        var periods = EnergyAggregator.Periods(granularity, from, toExclusive)
            .Select(p => byPeriod.GetValueOrDefault(p.StartUtc)).ToList();
        return new TimingReport(periods, total, scored);

        void Add(DateTime utc, PeriodTiming timing)
        {
            var key = EnergyAggregator.PeriodStartUtc(utc, granularity);
            byPeriod[key] = byPeriod.GetValueOrDefault(key) + timing;
            total += timing;
        }
    }

    /// <summary>One session's timing; null when it is too small or a price is missing while it was connected.</summary>
    public static TimingResult? ScoreSession(ChargingSession session, IReadOnlyDictionary<DateTime, Money> prices)
    {
        if (session.Kwh < MinSessionKwh || session.HoursWithoutPrice > 0 || session.Cost is not { } actual || session.MaxKwhPerHour <= 0)
            return null;

        // What each hour could have delivered while the car was connected, in time order.
        var slots = new List<(Money Price, double Capacity)>();
        for (var hour = EnergyAggregator.PeriodStartUtc(session.StartUtc, Granularity.Hour); hour < session.EndUtc; hour = hour.AddHours(1))
        {
            if (!prices.TryGetValue(hour, out var price))
                return null;
            var start = session.StartUtc > hour ? session.StartUtc : hour;
            var end = session.EndUtc < hour.AddHours(1) ? session.EndUtc : hour.AddHours(1);
            slots.Add((price, (end - start).TotalHours * session.MaxKwhPerHour));
        }

        // Rounding can put the energy slightly above the capacity; stretch it so that all of it fits.
        var capacity = slots.Sum(s => s.Capacity);
        if (capacity <= 0)
            return null;
        var stretch = Math.Max(1, session.Kwh / capacity);

        var untimed = Fill(slots);
        var best = Fill(slots.OrderBy(s => s.Price.Total));
        // The best can only come out above the actual cost through rounding.
        if (best.Total > actual.Total)
            best = actual;
        return new TimingResult(session.Kwh, actual, untimed, best);

        // The cost of putting the session's energy into the slots in the given order.
        Money Fill(IEnumerable<(Money Price, double Capacity)> order)
        {
            var left = session.Kwh;
            var cost = Money.Zero;
            foreach (var (price, slotCapacity) in order)
            {
                var kwh = Math.Min(left, slotCapacity * stretch);
                cost += price.Scale(kwh);
                left -= kwh;
                if (left <= 0)
                    break;
            }
            return cost;
        }
    }

    /// <summary>The large loads of one Danish day; null when the day lacks prices or had no large loads.</summary>
    public static TimingResult? ScoreLargeLoads(IReadOnlyList<HourlyEnergy> day)
    {
        var hours = day.Where(h => h.Price is not null).Select(h => (Kwh: h.OtherKwh, Price: h.Price!.Value.Total)).ToList();
        if (hours.Count < MinHoursPerDay)
            return null;

        var sorted = hours.Select(h => h.Kwh).Order().ToList();
        var median = (sorted[(sorted.Count - 1) / 2] + sorted[sorted.Count / 2]) / 2;
        // The tolerance keeps a load of exactly the limit in, whatever the binary rounding.
        var loads = hours
            .Where(h => h.Kwh - median >= LargeLoadKwh - 1e-9 && h.Kwh < MaxHouseholdKwh)
            .Select(h => (Kwh: h.Kwh - median, h.Price))
            .ToList();
        if (loads.Count == 0)
            return null;

        var kwh = loads.Sum(l => l.Kwh);
        var actual = Sum(loads.Select(l => l.Price.Scale(l.Kwh)));
        var untimed = Sum(hours.Select(h => h.Price)).Scale(kwh / hours.Count);
        // The largest load in the cheapest hour, the next in the second cheapest, and so on.
        var best = Sum(loads.OrderByDescending(l => l.Kwh)
            .Zip(hours.OrderBy(h => h.Price.Total), (load, hour) => hour.Price.Scale(load.Kwh)));
        return new TimingResult(kwh, actual, untimed, best);

        static Money Sum(IEnumerable<Money> amounts) => amounts.Aggregate(Money.Zero, (a, b) => a + b);
    }
}
