using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using InFine.QuantFinance.Market;

namespace InFine.QuantFinance.QuantLibParity
{
    /// <summary>Market: calendars, day counters, schedules, curves, rate instruments, bootstrap, interpolators.</summary>
    internal static class MarketArea
    {
        public static void Run(AreaArgs args)
        {
            static string D(DateOnly d) => d.ToString("yyyy-MM-dd");

            var output = new Dictionary<string, object>();

            // ---------------------------------------------------------------- calendars
            var calendars = new Dictionary<string, IHolidayCalendar>
            {
                ["TARGET"] = TargetCalendar.Instance,
                ["NYSE"] = NyseCalendar.Instance,
                ["London"] = LondonCalendar.Instance,
                ["WeekendsOnly"] = WeekendsOnlyCalendar.Instance,
                ["US GovernmentBond"] = UsGovernmentSecuritiesCalendar.Instance,
                ["US SOFR"] = UsGovernmentSecuritiesCalendar.Sofr,
                ["TARGET+London"] = new JointCalendar(TargetCalendar.Instance, LondonCalendar.Instance),
                ["TARGET+NYSE"] = new JointCalendar(TargetCalendar.Instance, NyseCalendar.Instance),
            };
            var calFrom = new DateOnly(1990, 1, 1);
            var calTo = new DateOnly(2060, 12, 31);
            var holidays = new Dictionary<string, List<string>>();
            foreach (var (name, cal) in calendars)
            {
                var list = new List<string>();
                for (var d = calFrom; d <= calTo; d = d.AddDays(1))
                    if (cal.IsHoliday(d)) list.Add(D(d));
                holidays[name] = list;
            }
            output["holidays"] = holidays;

            // ---------------------------------------------------------------- adjust / advance / business days between
            var conventions = new[] { BusinessDayConvention.Unadjusted, BusinessDayConvention.Following, BusinessDayConvention.ModifiedFollowing,
                BusinessDayConvention.Preceding, BusinessDayConvention.ModifiedPreceding };
            var adjust = new List<object>();
            var advance = new List<object>();
            var periodAdvance = new List<object>();
            var bdb = new List<object>();
            string[] tenors = { "1D", "10D", "2W", "1M", "2M", "3M", "6M", "1Y", "5Y" };
            foreach (var name in new[] { "TARGET", "NYSE", "London" })
            {
                var cal = calendars[name];
                var start = new DateOnly(2019, 12, 1);
                var end = new DateOnly(2027, 1, 31);
                for (var d = start; d <= end; d = d.AddDays(1))
                {
                    foreach (var c in conventions)
                        adjust.Add(new { cal = name, date = D(d), conv = c.ToString(), res = D(cal.Adjust(d, c)) });
                    foreach (var n in new[] { -10, -2, -1, 1, 2, 5, 22 })
                        advance.Add(new { cal = name, date = D(d), n, res = D(cal.Advance(d, n)) });
                    foreach (var t in tenors)
                        foreach (var c in new[] { BusinessDayConvention.Following, BusinessDayConvention.ModifiedFollowing, BusinessDayConvention.Unadjusted })
                            foreach (var eom in new[] { false, true })
                                periodAdvance.Add(new
                                {
                                    cal = name,
                                    date = D(d),
                                    tenor = t,
                                    conv = c.ToString(),
                                    eom,
                                    res = D(Period.Parse(t).AddTo(d, cal, c, eom))
                                });
                    if (d.Day == 1 || d.Day == 15)
                        bdb.Add(new { cal = name, from = D(d), to = D(d.AddDays(400)), res = cal.BusinessDaysBetween(d, d.AddDays(400)) });
                }
            }
            output["adjust"] = adjust;
            output["advance"] = advance;
            output["periodAdvance"] = periodAdvance;
            output["bdb"] = bdb;

            // IMM dates
            var imm = new List<object>();
            for (var d = new DateOnly(2020, 1, 1); d <= new DateOnly(2030, 12, 31); d = d.AddDays(1))
                imm.Add(new { date = D(d), next = D(DateRules.NextImmDate(d)), isImm = DateRules.IsImmDate(d) });
            output["imm"] = imm;

            // ---------------------------------------------------------------- day counters
            var rng = new System.Random(12345);
            var pairs = new List<(DateOnly, DateOnly)>();
            var edgeDays = new List<DateOnly>();
            foreach (var y in new[] { 2023, 2024, 2025, 2028 })
                foreach (var (m, dd) in new[] { (1, 30), (1, 31), (2, 27), (2, 28), (2, 29), (3, 1), (3, 30), (3, 31), (4, 30), (6, 15), (8, 31), (9, 30), (12, 31) })
                    if (dd <= DateTime.DaysInMonth(y, m)) edgeDays.Add(new DateOnly(y, m, dd));
            foreach (var a in edgeDays) foreach (var b in edgeDays) if (b > a) pairs.Add((a, b));
            for (var i = 0; i < 4000; i++)
            {
                var a = new DateOnly(1995, 1, 1).AddDays(rng.Next(0, 365 * 60));
                var b = a.AddDays(rng.Next(1, 365 * 12));
                pairs.Add((a, b));
            }
            var counters = new Dictionary<string, IDayCounter>
            {
                ["Actual360"] = DayCounter.Actual360,
                ["Actual365Fixed"] = DayCounter.Actual365Fixed,
                ["Actual36525"] = DayCounter.Actual36525,
                ["Thirty360BondBasis"] = DayCounter.Thirty360BondBasis,
                ["Thirty360E"] = DayCounter.Thirty360E,
                ["Thirty360EIsda"] = DayCounter.Thirty360EIsda,
                ["ActualActualIsda"] = DayCounter.ActualActualIsda,
                ["ActualActualAfb"] = DayCounter.ActualActualAfb,
                ["Business252_TARGET"] = new Business252(TargetCalendar.Instance),
                ["Business252_NYSE"] = new Business252(NyseCalendar.Instance),
            };
            var dcOut = new List<object>();
            foreach (var (name, dc) in counters)
                foreach (var (a, b) in pairs)
                {
                    if (name.StartsWith("Business252") && (b.DayNumber - a.DayNumber) > 800) continue;
                    dcOut.Add(new { dc = name, d1 = D(a), d2 = D(b), days = dc.DayCount(a, b), yf = dc.YearFraction(a, b) });
                }
            // 30E/360 ISDA with termination date = end date
            foreach (var (a, b) in pairs)
                dcOut.Add(new
                {
                    dc = "Thirty360EIsda_term",
                    d1 = D(a),
                    d2 = D(b),
                    days = 0,
                    yf = DayCounter.Thirty360EIsda.YearFraction(a, b, new DayCountContext(TerminationDate: b))
                });
            output["daycount"] = dcOut;

            // ICMA with explicit reference periods: regular, short stubs inside, long stubs (start before ref start / end after ref end)
            var icma = new List<object>();
            foreach (var freq in new[] { Frequency.Annual, Frequency.Semiannual, Frequency.Quarterly, Frequency.Monthly })
            {
                var months = freq.Months();
                for (var i = 0; i < 300; i++)
                {
                    var refStart = new DateOnly(2000, 1, 1).AddDays(rng.Next(0, 365 * 40));
                    var refEnd = refStart.AddMonths(months);
                    var len = refEnd.DayNumber - refStart.DayNumber;
                    // kind 0: inside ref period, 1: long front stub (start before refStart, end = refEnd), 2: long back (start = refStart, end after)
                    var kind = i % 3;
                    DateOnly s, e;
                    if (kind == 0) { s = refStart.AddDays(rng.Next(0, len)); e = s.AddDays(rng.Next(1, refEnd.DayNumber - s.DayNumber + 1)); }
                    else if (kind == 1) { s = refStart.AddDays(-rng.Next(1, len)); e = refEnd; }
                    else { s = refStart; e = refEnd.AddDays(rng.Next(1, len)); }
                    icma.Add(new
                    {
                        freq = freq.ToString(),
                        months,
                        d1 = D(s),
                        d2 = D(e),
                        rs = D(refStart),
                        re = D(refEnd),
                        kind,
                        yf = DayCounter.ActualActualIcma.YearFraction(s, e, refStart, refEnd, freq)
                    });
                }
            }
            output["icma"] = icma;

            // ---------------------------------------------------------------- schedules
            var schedCases = new List<object>();
            void Sched(string id, DateOnly eff, DateOnly term, string tenor, DateGenerationRule rule, StubPolicy stub, string cal,
                BusinessDayConvention conv, BusinessDayConvention termConv, bool eom, DateOnly? first = null, DateOnly? ntl = null)
            {
                var b = new ScheduleBuilder(eff, term).WithTenor(Period.Parse(tenor)).WithRule(rule).WithStub(stub)
                    .WithCalendar(calendars[cal]).WithConvention(conv).WithTerminationConvention(termConv).WithEndOfMonth(eom)
                    .WithFirstDate(first).WithNextToLastDate(ntl);
                object res;
                try
                {
                    var s = b.Build();
                    res = new
                    {
                        adjusted = s.AdjustedDates.Select(D).ToArray(),
                        unadjusted = s.UnadjustedDates.Select(D).ToArray(),
                        regular = Enumerable.Range(0, s.PeriodCount).Select(s.IsRegular).ToArray(),
                    };
                }
                catch (Exception ex) { res = new { error = ex.Message }; }
                schedCases.Add(new
                {
                    id,
                    eff = D(eff),
                    term = D(term),
                    tenor,
                    rule = rule.ToString(),
                    stub = stub.ToString(),
                    cal,
                    conv = conv.ToString(),
                    termConv = termConv.ToString(),
                    eom,
                    first = first is { } f ? D(f) : null,
                    ntl = ntl is { } n ? D(n) : null,
                    res
                });
            }
            var MF = BusinessDayConvention.ModifiedFollowing;
            var F = BusinessDayConvention.Following;
            var U = BusinessDayConvention.Unadjusted;
            Sched("5Y 6M backward regular", new(2025, 3, 19), new(2030, 3, 19), "6M", DateGenerationRule.Backward, StubPolicy.Short, "TARGET", MF, MF, false);
            Sched("10Y 1Y backward regular", new(2025, 3, 19), new(2035, 3, 19), "1Y", DateGenerationRule.Backward, StubPolicy.Short, "TARGET", MF, MF, false);
            Sched("short front stub backward 3M", new(2025, 2, 10), new(2027, 6, 15), "3M", DateGenerationRule.Backward, StubPolicy.Short, "TARGET", MF, MF, false);
            Sched("long front stub backward 3M", new(2025, 2, 10), new(2027, 6, 15), "3M", DateGenerationRule.Backward, StubPolicy.Long, "TARGET", MF, MF, false);
            Sched("short back stub forward 3M", new(2025, 2, 10), new(2027, 6, 15), "3M", DateGenerationRule.Forward, StubPolicy.Short, "TARGET", MF, MF, false);
            Sched("long back stub forward 3M", new(2025, 2, 10), new(2027, 6, 15), "3M", DateGenerationRule.Forward, StubPolicy.Long, "TARGET", MF, MF, false);
            Sched("EOM backward 6M from 28Feb (MF)", new(2024, 8, 31), new(2029, 2, 28), "6M", DateGenerationRule.Backward, StubPolicy.Short, "TARGET", MF, MF, true);
            Sched("EOM backward 1M from 30Apr (MF)", new(2024, 1, 31), new(2026, 4, 30), "1M", DateGenerationRule.Backward, StubPolicy.Short, "NYSE", MF, MF, true);
            Sched("EOM forward 1M from 31Jan (MF)", new(2024, 1, 31), new(2026, 4, 30), "1M", DateGenerationRule.Forward, StubPolicy.Short, "London", MF, MF, true);
            Sched("EOM backward 3M (Following)", new(2024, 5, 31), new(2029, 8, 31), "3M", DateGenerationRule.Backward, StubPolicy.Short, "TARGET", F, F, true);
            Sched("EOM backward 3M (Unadjusted)", new(2024, 5, 31), new(2029, 8, 31), "3M", DateGenerationRule.Backward, StubPolicy.Short, "TARGET", U, U, true);
            Sched("no EOM 30Apr monthly backward", new(2024, 1, 31), new(2026, 4, 30), "1M", DateGenerationRule.Backward, StubPolicy.Short, "NYSE", MF, MF, false);
            Sched("no EOM 31Jan monthly forward", new(2024, 1, 31), new(2026, 4, 30), "1M", DateGenerationRule.Forward, StubPolicy.Short, "NYSE", MF, MF, false);
            Sched("firstDate + nextToLast", new(2025, 1, 10), new(2030, 9, 20), "6M", DateGenerationRule.Backward, StubPolicy.Short, "TARGET", MF, MF, false, new(2025, 6, 20), new(2030, 3, 20));
            Sched("firstDate forward", new(2025, 1, 10), new(2030, 9, 20), "6M", DateGenerationRule.Forward, StubPolicy.Short, "TARGET", MF, MF, false, new(2025, 6, 20));
            Sched("ThirdWednesday 3M", new(2025, 3, 19), new(2027, 3, 17), "3M", DateGenerationRule.ThirdWednesday, StubPolicy.Short, "TARGET", MF, MF, false);
            Sched("Zero rule", new(2025, 3, 19), new(2030, 3, 19), "6M", DateGenerationRule.Zero, StubPolicy.Short, "TARGET", MF, MF, false);
            Sched("weekly forward", new(2025, 3, 3), new(2025, 6, 18), "1W", DateGenerationRule.Forward, StubPolicy.Short, "London", F, F, false);
            Sched("termination conv Unadjusted", new(2025, 3, 19), new(2030, 3, 31), "1Y", DateGenerationRule.Backward, StubPolicy.Short, "TARGET", MF, U, false);
            Sched("2M backward short stub NYSE", new(2025, 1, 5), new(2026, 12, 25), "2M", DateGenerationRule.Backward, StubPolicy.Short, "NYSE", F, F, false);
            Sched("4M forward London", new(2025, 1, 31), new(2028, 11, 30), "4M", DateGenerationRule.Forward, StubPolicy.Short, "London", MF, MF, false);
            output["schedules"] = schedCases;

            // ---------------------------------------------------------------- compounding
            var comp = new List<object>();
            foreach (var c in new[] { Compounding.Continuous, Compounding.Annual, Compounding.Simple })
                foreach (var r in new[] { -0.005, 0.01, 0.035, 0.12 })
                    foreach (var t in new[] { 0.25, 1.0, 3.7, 30.0 })
                    {
                        var df = c.DiscountFactor(r, t);
                        comp.Add(new { comp = c.ToString(), r, t, df, implied = c.ImpliedRate(df * 1.001, t), dfBumped = df * 1.001 });
                    }
            output["compounding"] = comp;

            // ---------------------------------------------------------------- flat curve and instruments on it
            var evalDate = new DateOnly(2025, 3, 17);
            var flat = new FlatForward(evalDate, 0.03, DayCounter.Actual365Fixed);
            var flatAnnual = new FlatForward(evalDate, 0.03, DayCounter.Actual365Fixed, Compounding.Annual);
            var instr = new Dictionary<string, object>();
            var gridDates = Enumerable.Range(1, 40).Select(i => evalDate.AddMonths(9 * i)).ToArray();
            instr["flat_df"] = gridDates.Select(d => new
            {
                date = D(d),
                df = flat.DiscountFactor(d),
                dfA = flatAnnual.DiscountFactor(d),
                zAnnual = flat.ZeroRate(d, Compounding.Annual),
                zSimple = flat.ZeroRate(d, Compounding.Simple),
                fwd6m = flat.ForwardRate(d, d.AddMonths(6), DayCounter.Actual360, Compounding.Simple)
            }).ToArray();

            var dep = Deposit.FromTenor(evalDate, Period.Parse("3M"), TargetCalendar.Instance);
            instr["deposit3M"] = new { start = D(dep.StartDate), end = D(dep.EndDate), rate = dep.ImpliedRate(flat) };
            var fra = ForwardRateAgreement.FromTenors(evalDate, Period.Parse("6M"), Period.Parse("6M"), TargetCalendar.Instance);
            instr["fra6x12"] = new { start = D(fra.StartDate), end = D(fra.EndDate), rate = fra.ImpliedRate(flat) };
            var swaps = new List<object>();
            foreach (var ten in new[] { "2Y", "5Y", "10Y", "30Y" })
            {
                var sw = VanillaSwap.FromTenor(evalDate, Period.Parse(ten), SwapConventions.EurSixMonth, fixedRate: 0.03, notional: 1_000_000);
                swaps.Add(new
                {
                    tenor = ten,
                    npv = sw.Npv(flat),
                    par = sw.ParRate(flat),
                    annuity = sw.FixedLegAnnuity(flat),
                    parSpread = sw.ParSpread(flat),
                    maturity = D(sw.MaturityDate)
                });
            }
            instr["swaps_flat"] = swaps;

            // fixed-rate bond
            var bonds = new List<object>();
            void Bond(string id, DateOnly issue, DateOnly mat, Frequency freq, IDayCounter dc, string dcName, BusinessDayConvention payConv, double cpn, DateOnly settle, double y)
            {
                var bond = new FixedRateBond(issue, mat, cpn, freq, dc, TargetCalendar.Instance, payConv, settlementDays: 2);
                var cleanCurve = bond.CleanPrice(flat);
                var dirtyCurve = bond.DirtyPrice(flat);
                var npv = bond.Npv(flat);
                var clean = bond.CleanPriceFromYield(y, settle);
                var ai = bond.AccruedInterest(settle);
                var yld = bond.YieldFromCleanPrice(clean - 1.0, settle);
                bonds.Add(new
                {
                    id,
                    issue = D(issue),
                    mat = D(mat),
                    freq = freq.ToString(),
                    dc = dcName,
                    payConv = payConv.ToString(),
                    cpn,
                    settle = D(settle),
                    y,
                    cleanCurve,
                    dirtyCurve,
                    npv,
                    accruedCurve = bond.AccruedInterest(bond.SettlementDate(evalDate)),
                    clean,
                    accrued = ai,
                    yieldFromCleanMinus1 = yld,
                    modDur = bond.ModifiedDuration(y, settle),
                    macDur = bond.MacaulayDuration(y, settle),
                    convexity = bond.Convexity(y, settle),
                    cleanAnnual = bond.CleanPriceFromYield(y, settle, YieldCompounding.Annual),
                    cleanCont = bond.CleanPriceFromYield(y, settle, YieldCompounding.Continuous),
                    modDurCont = bond.ModifiedDuration(y, settle, YieldCompounding.Continuous),
                    zspread = bond.ZSpread(cleanCurve - 2.0, flat),
                    flows = bond.CashFlows.Select(f => new { date = D(f.Date), amount = f.Amount }).ToArray(),
                });
            }
            Bond("10Y 4% SA ActAct ICMA unadj", new(2020, 5, 15), new(2030, 5, 15), Frequency.Semiannual, DayCounter.ActualActualIcma, "ActActICMA", U, 0.04, new(2025, 3, 19), 0.035);
            Bond("10Y 4% SA ActAct ICMA Following", new(2020, 5, 15), new(2030, 5, 15), Frequency.Semiannual, DayCounter.ActualActualIcma, "ActActICMA", F, 0.04, new(2025, 3, 19), 0.035);
            Bond("Ann 2.5% 30/360 unadj", new(2019, 7, 1), new(2034, 7, 1), Frequency.Annual, DayCounter.Thirty360BondBasis, "30360BB", U, 0.025, new(2025, 3, 19), 0.03);
            Bond("SA 5% ActAct short front stub", new(2020, 3, 1), new(2030, 5, 15), Frequency.Semiannual, DayCounter.ActualActualIcma, "ActActICMA", U, 0.05, new(2020, 4, 10), 0.045);
            Bond("Qtly 3% Act/365F", new(2022, 1, 31), new(2032, 1, 31), Frequency.Quarterly, DayCounter.Actual365Fixed, "Act365F", U, 0.03, new(2025, 3, 19), 0.032);
            instr["bonds"] = bonds;

            // zero-coupon bond
            var zcb = new ZeroCouponBond(new DateOnly(2032, 8, 15), TargetCalendar.Instance, F, settlementDays: 2);
            var zSettle = zcb.SettlementDate(evalDate);
            instr["zcb"] = new
            {
                maturity = "2032-08-15",
                payment = D(zcb.PaymentDate),
                price = zcb.Price(flat),
                settle = D(zSettle),
                pyA = zcb.PriceFromYield(0.03, zSettle),
                pyC = zcb.PriceFromYield(0.03, zSettle, YieldCompounding.Continuous),
                pyP = zcb.PriceFromYield(0.03, zSettle, YieldCompounding.Periodic, Frequency.Semiannual),
                yfp = zcb.YieldFromPrice(80.0, zSettle)
            };

            // FRN issued before evaluation
            var frn = new FloatingRateNote(new DateOnly(2024, 11, 20), new DateOnly(2029, 11, 20), Frequency.Quarterly, 0.001, 0.025,
                DayCounter.Actual360, TargetCalendar.Instance, MF, settlementDays: 2);
            var frnSettle = frn.SettlementDate(evalDate);
            instr["frn"] = new
            {
                dirty = frn.DirtyPrice(flat),
                clean = frn.CleanPrice(flat),
                accrued = frn.AccruedInterest(flat, frnSettle),
                settle = D(frnSettle),
                coupons = frn.Coupons(flat).Select(c => new { start = D(c.AccrualStart), end = D(c.AccrualEnd), rate = c.Rate, amount = c.Amount }).ToArray()
            };
            output["instruments"] = instr;

            // ---------------------------------------------------------------- bootstrap
            var quotes = new Dictionary<string, double>
            {
                ["D1M"] = 0.0255,
                ["D3M"] = 0.0262,
                ["D6M"] = 0.0270,
                ["F6x12"] = 0.0268,
                ["F12x18"] = 0.0261,
                ["S2Y"] = 0.0259,
                ["S3Y"] = 0.0262,
                ["S5Y"] = 0.0270,
                ["S7Y"] = 0.0280,
                ["S10Y"] = 0.0292,
                ["S15Y"] = 0.0305,
                ["S20Y"] = 0.0309,
                ["S30Y"] = 0.0300,
            };
            var boot = new Dictionary<string, object>();
            foreach (var (iname, interp) in new[] { ("LogLinearDiscount", CurveInterpolation.LogLinearDiscount), ("LinearZero", CurveInterpolation.LinearZero),
                         ("MonotoneCubicZero", CurveInterpolation.MonotoneCubicZero) })
            {
                var builder = new PiecewiseYieldCurveBuilder(evalDate, DayCounter.Actual365Fixed).WithInterpolation(interp);
                foreach (var (k, q) in quotes)
                {
                    ICurveInstrument inst = k[0] switch
                    {
                        'D' => Deposit.FromTenor(evalDate, Period.Parse(k[1..]), TargetCalendar.Instance),
                        'F' => ForwardRateAgreement.FromTenors(evalDate, Period.Parse(k[1..].Split('x')[0] + "M"),
                            Period.Parse((int.Parse(k[1..].Split('x')[1]) - int.Parse(k[1..].Split('x')[0])) + "M"), TargetCalendar.Instance),
                        _ => VanillaSwap.FromTenor(evalDate, Period.Parse(k[1..]), SwapConventions.EurSixMonth),
                    };
                    builder.Add(inst, q);
                }
                var res = builder.Bootstrap();
                var curve = res.Curve;
                var grid = Enumerable.Range(1, 359).Select(i => evalDate.AddMonths(i)).Where(d => curve.TimeFromReference(d) <= curve.MaxPillarTime).ToArray();
                var offSwaps = new List<object>();
                foreach (var ten in new[] { "4Y", "8Y", "12Y", "25Y" })
                {
                    var sw = VanillaSwap.FromTenor(evalDate, Period.Parse(ten), SwapConventions.EurSixMonth, fixedRate: 0.03, notional: 1_000_000);
                    offSwaps.Add(new { tenor = ten, par = sw.ParRate(curve), npv = sw.Npv(curve) });
                }
                boot[iname] = new
                {
                    pillars = curve.PillarDates!.Select(D).ToArray(),
                    pillarDf = curve.DiscountFactors.ToArray(),
                    passes = res.Passes,
                    maxErr = res.MaxRepricingError,
                    grid = grid.Select(d => new
                    {
                        date = D(d),
                        df = curve.DiscountFactor(d),
                        z = curve.ZeroRate(d),
                        fwd6m = curve.ForwardRate(d, d.AddMonths(6) <= curve.PillarDates![^1] ? d.AddMonths(6) : d.AddDays(1), DayCounter.Actual360)
                    }).ToArray(),
                    offSwaps,
                };
            }
            output["bootstrap"] = boot;

            // interpolator alone (Bessel + Hyman) on stressed data
            var xs = new[] { 0.5, 1.0, 2.0, 3.0, 5.0, 7.0, 10.0, 15.0, 20.0, 30.0 };
            var datasets = new Dictionary<string, double[]>
            {
                ["smooth"] = new[] { 0.020, 0.022, 0.025, 0.027, 0.029, 0.030, 0.031, 0.0315, 0.0318, 0.032 },
                ["humped"] = new[] { 0.020, 0.030, 0.031, 0.029, 0.035, 0.036, 0.020, 0.021, 0.040, 0.041 },
                ["steps"] = new[] { 0.0, 0.0, 0.01, 0.01, 0.05, 0.05, 0.051, 0.10, 0.10, 0.101 },
            };
            var interpOut = new Dictionary<string, object>();
            foreach (var (name, ys) in datasets)
            {
                var ip = MonotoneCubicInterpolator.Instance.Interpolate(xs, ys);
                var lp = LinearInterpolator.Instance.Interpolate(xs, ys);
                var probe = Enumerable.Range(0, 296).Select(i => 0.5 + i * 0.1).ToArray();
                interpOut[name] = new
                {
                    xs,
                    ys,
                    probe,
                    cubic = probe.Select(ip.Value).ToArray(),
                    cubicD = probe.Select(ip.Derivative).ToArray(),
                    linear = probe.Select(lp.Value).ToArray()
                };
            }
            output["interp"] = interpOut;

            // ---------------------------------------------------------------- ICMA coupons on irregular schedules
            // Act/Act ICMA coupon amounts on schedules with an interior stub (firstDate / nextToLastDate) or an ambiguous first period.
            // The schedule parameters are echoed so the Python side builds the same QuantLib schedule.
            var icmaBonds = new List<object>();
            void IcmaCase(string id, ScheduleBuilder b, string cal, int months, string rule, DateOnly? first, DateOnly? ntl)
            {
                var sched = b.Build();
                var bond = new FixedRateBond(sched, 0.04, DayCounter.ActualActualIcma);
                icmaBonds.Add(new
                {
                    id,
                    eff = D(sched.UnadjustedDates[0]),
                    term = D(sched.UnadjustedDates[^1]),
                    cal,
                    months,
                    rule,
                    first = first is { } f ? D(f) : null,
                    ntl = ntl is { } n ? D(n) : null,
                    coupons = bond.Coupons.Select(c => new { start = D(c.AccrualStart), end = D(c.AccrualEnd), yf = c.YearFraction, amount = c.Amount }).ToArray(),
                });
            }
            IcmaCase("backward firstDate + nextToLastDate",
                new ScheduleBuilder(new(2025, 1, 10), new(2030, 9, 20)).WithFrequency(Frequency.Semiannual).WithCalendar(TargetCalendar.Instance)
                    .WithConvention(BusinessDayConvention.Unadjusted).WithFirstDate(new(2025, 6, 20)).WithNextToLastDate(new(2030, 3, 20)),
                "TARGET", 6, "Backward", new DateOnly(2025, 6, 20), new DateOnly(2030, 3, 20));
            IcmaCase("forward nextToLastDate",
                new ScheduleBuilder(new(2025, 1, 10), new(2030, 9, 20)).WithFrequency(Frequency.Semiannual).WithCalendar(TargetCalendar.Instance)
                    .WithConvention(BusinessDayConvention.Unadjusted).WithRule(DateGenerationRule.Forward).WithNextToLastDate(new(2030, 3, 20)),
                "TARGET", 6, "Forward", null, new DateOnly(2030, 3, 20));
            IcmaCase("backward 30Apr monthly from 31Jan",
                new ScheduleBuilder(new(2024, 1, 31), new(2026, 4, 30)).WithFrequency(Frequency.Monthly).WithCalendar(NyseCalendar.Instance)
                    .WithConvention(BusinessDayConvention.Unadjusted),
                "NYSE", 1, "Backward", null, null);
            output["icmaBonds"] = icmaBonds;

            File.WriteAllText(args.OutputPath, JsonSerializer.Serialize(output));

        }
    }
}
