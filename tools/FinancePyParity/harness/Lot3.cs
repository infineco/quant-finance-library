using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Market;
using InFine.QuantFinance.Volatility;

record Lot3(FxCase Fx, QuantoCase Quanto, TreeCases Trees, InflationCases Inflation, CdsCase Cds)
{
    public void Compare(Dictionary<string, double> results)
    {
        Fx.Compare(results);
        Quanto.Compare(results);
        Trees.Compare(results);
        Inflation.Compare(results);
        Cds.Compare(results);
    }
}

record FxCase(DateOnly Date, DateOnly SpotDate, DateOnly Expiry, DateOnly Delivery, double Spot,
    double Domestic, double Foreign, double Atm, double[] Strikes, FxWingQuote[] Wings)
{
    public void Compare(Dictionary<string, double> results)
    {
        var market = new FxMarket(new FxPair("EUR", "USD"), Spot, SpotDate,
            new FlatForward(Date, Domestic, DayCounter.Actual365Fixed),
            new FlatForward(Date, Foreign, DayCounter.Actual365Fixed));
        var option = new FxVanilla(market, Expiry, Delivery);
        results.Add("fx/forward", option.Forward);
        results.Add("fx/pv", market.ForwardValue(Delivery, Strikes[1], 1));
        for (int i = 0; i < Strikes.Length; i++)
        {
            foreach (var side in new[] { OptionType.Call, OptionType.Put })
            {
                string key = $"fx/{i}/{side}";
                results.Add(key + "/price", option.Price(Strikes[i], Atm, side));
                foreach (var convention in Enum.GetValues<FxDeltaConvention>())
                    results.Add($"{key}/{convention}", option.Delta(Strikes[i], Atm, side, convention));
            }
        }

        var smile = FxSmile.Calibrate(option, Atm, Wings[0], Wings[1]);
        for (int i = 0; i < smile.Strikes.Count; i++)
        {
            results.Add($"fx/smile/{i}/strike", smile.Strikes[i]);
            results.Add($"fx/smile/{i}/vol", smile.Volatilities[i]);
        }
    }
}

record QuantoCase(DateOnly Date, DateOnly Expiry, double Domestic, double Foreign, double Dividend,
    double Spot, double Strike, double Vol, double FxVol, double Conversion, double[] Correlations)
{
    public void Compare(Dictionary<string, double> results)
    {
        var domestic = new FlatForward(Date, Domestic, DayCounter.Actual365Fixed);
        var foreign = new FlatForward(Date, Foreign, DayCounter.Actual365Fixed);
        double t = DayCounter.Actual365Fixed.YearFraction(Date, Expiry);
        for (int i = 0; i < Correlations.Length; i++)
        {
            var model = new EquityQuanto(new FxPair("USD", "EUR"), FxCurrency.Quote, domestic, foreign,
                Spot, Dividend, Vol, FxVol, Correlations[i], Conversion);
            results.Add($"quanto/{i}/forward", model.AdjustedForward(t));
            results.Add($"quanto/{i}/pv", model.Forward(Strike, t).Price);
            foreach (var side in new[] { OptionType.Call, OptionType.Put })
            {
                string key = $"quanto/{i}/{side}";
                var value = model.Option(side, Strike, t);
                results.Add(key + "/price", value.Price);
                results.Add(key + "/delta", value.EquityDelta);
                results.Add(key + "/fxVega", value.FxVolatilitySensitivity);
                results.Add(key + "/correlation", value.CorrelationSensitivity);
            }
        }
    }
}

record TreeCases(double A, double Sigma, int[] Grids, double SwapRate, double Fixed, double BondRate, double Coupon)
{
    public void Compare(Dictionary<string, double> results)
    {
        double[] resets = [1, 2, 3, 4], payments = [2, 3, 4, 5], accruals = [1, 1, 1, 1];
        // Three exact 365-day coupon periods, with rights exercisable at par on coupon dates.
        var start = new DateOnly(2025, 1, 15);
        var discount = new FlatForward(start, BondRate, DayCounter.Actual365Fixed);
        var bond = new FixedRateBond(start, start.AddYears(3), Coupon, Frequency.Annual,
            paymentConvention: BusinessDayConvention.Unadjusted);
        var call = new BondExercise(start.AddYears(2), 100, BondExerciseType.Call);
        var put = new BondExercise(start.AddYears(2), 100, BondExerciseType.Put);
        var early = new BondExercise(start.AddYears(1), 100, BondExerciseType.Call);
        foreach (int steps in Grids)
        {
            var tree = new HullWhiteTree(A, Sigma, t => Math.Exp(-SwapRate * t),
                resets.Concat(payments).ToArray(), 1.0 / steps);
            double Swaption(SwaptionType side) =>
                HullWhiteTreeSwaption.Price(tree, side, resets, payments, accruals, resets, Fixed);
            results.Add($"bermudan/{steps}/payer", Swaption(SwaptionType.Payer));
            results.Add($"bermudan/{steps}/receiver", Swaption(SwaptionType.Receiver));

            double Price(params BondExercise[] rights) =>
                new CallableFixedRateBond(bond, rights).Price(discount, A, Sigma, 1.0 / steps).DirtyPrice;
            results.Add($"bond/{steps}/call", Price(call));
            results.Add($"bond/{steps}/put", Price(put));
            results.Add($"bond/{steps}/multi", Price(early, call));
        }
    }
}

record InflationCases(DateOnly Date, DateOnly Expiry, double Rate, double Fixed, double Notional,
    DateOnly[] Months, double[][] Paths)
{
    sealed record Projection(DateOnly ValuationDate, Dictionary<DateOnly, double> Levels) : IInflationProjection
    {
        public double MonthlyIndex(DateOnly month) => Levels[month];
    }

    public void Compare(Dictionary<string, double> results)
    {
        var curve = new FlatForward(Date, Rate, DayCounter.Actual365Fixed);
        static DateOnly Published(DateOnly month) => month.AddMonths(1).AddDays(14);
        for (int i = 0; i < Paths.Length; i++)
        {
            var levels = Months.Zip(Paths[i]).ToDictionary(p => p.First, p => p.Second);
            var index = new InflationIndex(levels.Where(p => Published(p.Key) <= Date).ToDictionary(), Published);
            var projection = new Projection(Date, levels.Where(p => Published(p.Key) > Date).ToDictionary());
            foreach (var type in new[] { InflationSwapType.ZeroCoupon, InflationSwapType.YearOnYear })
            {
                var schedule = new ScheduleBuilder(Date, Expiry)
                    .WithFrequency(type == InflationSwapType.ZeroCoupon ? Frequency.Once : Frequency.Annual)
                    .WithConvention(BusinessDayConvention.ModifiedFollowing).Build();
                var swap = new InflationSwap(schedule, DayCounter.Actual365Fixed, type, Fixed, Notional,
                    observationLagMonths: 3, interpolation: InflationInterpolation.Linear);
                string key = $"inflation/{i}/{type}";
                results.Add(key + "/fixed", swap.FixedLegPresentValue(curve));
                results.Add(key + "/floating", swap.InflationLegPresentValue(curve, index, projection));
                results.Add(key + "/pv", swap.Npv(curve, index, projection));
                results.Add(key + "/par", swap.ParRate(curve, index, projection));
            }
        }
    }
}

record CdsCase(DateOnly Date, DateOnly Step, DateOnly Settle, DateOnly[] Maturities, DateOnly Expiry,
    double[] Spreads, double Rate, double Recovery, double Coupon)
{
    public void Compare(Dictionary<string, double> results)
    {
        var discount = new FlatForward(Date, Rate, DayCounter.Actual365Fixed);
        CreditDefaultSwap Contract(DateOnly dt) => new(Step, Settle, dt, Coupon, recovery: Recovery);
        var quotes = new CdsQuoteCurve(discount, Maturities.Select((dt, i) => new CdsQuote(Contract(dt), Spreads[i])));
        var curve = quotes.Bootstrap();
        var trade = Contract(Expiry);
        var value = trade.Value(curve, discount);
        int index = 0;
        foreach (var dt in Maturities.Append(Expiry))
            results.Add($"cds/survival/{index++}", curve.SurvivalProbability(dt));
        results.Add("cds/premium", value.PremiumLeg);
        results.Add("cds/protection", value.ProtectionLeg);
        results.Add("cds/pv", value.Npv);
        results.Add("cds/par", value.ParSpread);
        results.Add("cds/cs01/all", quotes.QuoteCs01(trade));
        for (int i = 0; i < Spreads.Length; i++)
            results.Add($"cds/cs01/{i}", quotes.QuoteCs01(trade, i));
    }
}
