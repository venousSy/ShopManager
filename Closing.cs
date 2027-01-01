using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// الإقفال الشهري (قرارات الشركاء 2026-12-20/21):
    ///   الربح = نموّ رأس المال بالدولار بين لقطتين + السحوبات − الإيداعات (إيداع رأس مال، مصروف من الجيب، تغطية خسارة).
    ///   النقد يُعَدّ إجبارياً، ويصير نقد اللقطة (النقص أو الزيادة داخلان في الربح).
    ///   شام كاش وسيريتل كاش يُعدّان إجبارياً أيضاً (قرار 2027-01-01): مجموعهما يُكتب قيمةً لبند الرصيد (ValueGoods) لحظة الإقفال، ومنها يبدأ الشهر التالي.
    ///   ما نقص من النقد وزاد في الرصيد (زبون دفع على شام كاش، تعبئة بلا فاتورة) تحويل: لا نقص ولا ربح، كما في الصندوق اليومي.
    ///   خسارة مرحّلة من إقفال سابق تُخصم أولاً. الموجب يوزَّع بنسب الشركاء (share).
    ///   السالب: إما يُغطّى الآن (loss_share من رصيد كل شريك) أو يُرحَّل للشهر التالي.
    ///   الأصول المشتراة من الصندوق: قيمتها تنتقل من أرباح كل شريك إلى رأس ماله بنسبته (reinvest).
    ///   تعديل حركة في شهر مقفل لا يغيّر الإقفال: يظهر أثره في ربح الشهر التالي.
    /// </summary>
    public static class MonthClose
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public const string Kind = "closing", Cover = "cover", Carry = "carry", NoLoss = "none";

        public sealed class PartnerLine { public int Id; public string Name; public double Pct; public double Share, Loss, Reinvest; }

        /// <summary>
        /// ربح المبيعات بالليرة لفترة الإقفال نفسها. للشرح فقط: التوزيع على نمو رأس المال بالدولار.
        /// المصاريف كلها، حتى ما دفعه شريك من جيبه (فهو يُطرح من الربح بالدولار أيضاً).
        /// </summary>
        public sealed class Pnl
        {
            public double Sales, Cogs, Expenses, Damages, BadDebts, AssetLoss;
            public double CountDiff;              // زيادة الجرد − نقصه
            public double Gross { get { return Sales - Cogs; } }
            public double Net(double cashDiff) { return Money.R(Gross - Expenses - Damages - BadDebts - AssetLoss + CountDiff + cashDiff); }
        }

        public sealed class Calc
        {
            public Pnl P = new Pnl();
            public DataRow Prev;                 // آخر لقطة سارية (الاستلام أو الإقفال السابق)
            public string FromAt, ToAt;
            public CapitalFigures F;              // أرقام الآن
            public bool Counted;                  // كُتب النقد المعدود
            public double CashSyp, CashUsd;       // المعدود
            public double CashComputed, CashCounted;

            public ValueGoods.State ECash;        // بند الرصيد (شام كاش + سيريتل كاش)، أو null: لا بند، أو لم تُكتب قيمته قط
            public double ECashBook;              // قيمته المحسوبة، الداخلة في F.StockValue
            public double? ShamSyp, SyrSyp;       // المكتوب، null: لم يُكتب بعد
            public string ByValueText = "";       // البضاعة بالقيمة دون الرصيد (له سطره)
            public double CountDiffBefore;        // P.CountDiff قبل فرق الرصيد المكتوب الآن
            public bool HasECash { get { return ECash != null; } }
            public bool ECashCounted { get { return HasECash && ShamSyp.HasValue && SyrSyp.HasValue; } }
            /// <summary>الرصيد في رأس المال: المعدود، وقبل كتابته المحسوب.</summary>
            public double ECashValue { get { return ECashCounted ? Money.R(ShamSyp.Value + SyrSyp.Value) : ECashBook; } }
            double ECashRaw { get { return ECashCounted ? Money.R(ECashValue - ValueGoods.ToSyp(ECash.Expected, ECash.Cur, F.Rate)) : 0; } }
            /// <summary>نقد صار رصيداً بلا فاتورة (+) أو العكس (−).</summary>
            public double Conv { get { return DailyCash.Converted(Money.R(CashCounted - CashComputed), ECashRaw); } }
            /// <summary>فرق المعدود عن المحسوب بعد التحويل بينهما: + زيادة، − نقص.</summary>
            public double CashDiff { get { return Money.R(CashCounted - CashComputed + Conv); } }
            public double ECashDiff { get { return Money.R(ECashRaw - Conv); } }
            /// <summary>البضاعة كلها دون الرصيد.</summary>
            public double Goods { get { return F.StockValue - ECashBook; } }

            /// <summary>يُدخل المعدود ويعيد حساب النمو. null = لم يُكتب بعد: تبقى الأرقام بالمحسوب.</summary>
            public void Enter(double? cashSyp, double cashUsd, double? sham, double? syr)
            {
                Counted = cashSyp.HasValue;
                CashSyp = cashSyp ?? 0; CashUsd = cashUsd;
                CashCounted = Counted ? Money.R(CashSyp + CashUsd * F.Rate) : CashComputed;
                ShamSyp = sham; SyrSyp = syr;
                P.CountDiff = CountDiffBefore + ECashDiff;
                EndUsd = Math.Round(Money.R(EndCapital) / F.Rate, 2);
                Growth = Math.Round(EndUsd - StartUsd, 2);
            }

            public double StartUsd, EndUsd, Growth;
            public double DepCapital, DepReimburse, DepLossCover, Withdrawals;
            public double Deposits { get { return DepCapital + DepReimburse + DepLossCover; } }
            public double Profit { get { return Math.Round(Growth + Withdrawals - Deposits, 2); } }
            public double CarriedIn;              // خسارة مرحّلة من الإقفال السابق
            public double Distributable { get { return Math.Round(Profit - CarriedIn, 2); } }
            public double AssetsPending;
            public List<PartnerLine> Lines = new List<PartnerLine>();
            public double EndCapital { get { return Goods + ECashValue + F.Uncounted + F.Assets + CashCounted + F.CustDebt - F.SupDebt; } }
        }

        /// <summary>آخر إقفال سارٍ، أو null.</summary>
        public static DataRow LastClosing()
        {
            var t = Db.Query("SELECT * FROM Closings WHERE IFNULL(Void,0)=0 ORDER BY Id DESC LIMIT 1");
            return t.Rows.Count == 0 ? null : t.Rows[0];
        }

        /// <summary>تنبيه الشاشة الرئيسية: الشهر الماضي لم يُقفل بعد ("" إن لا شيء).</summary>
        public static string Alert()
        {
            if (Capital.ActiveTakeover() == null) return "";
            DataRow last = Capital.LatestSnapshot();
            string monthStart = new DateTime(Clock.Today.Year, Clock.Today.Month, 1).ToString("yyyy-MM-dd", Inv);
            return last != null && string.CompareOrdinal(Convert.ToString(last["At"]), monthStart) < 0 ? "الشهر الماضي لم يُقفل" : "";
        }

        /// <summary>اسم الشهر المقترح: الشهر الماضي في النصف الأول من الشهر، وإلا الشهر الحالي.</summary>
        public static string DefaultLabel()
        {
            var d = Clock.Today.Day <= 15 ? Clock.Today.AddMonths(-1) : Clock.Today;
            return d.ToString("yyyy-MM", Inv);
        }

        /// <summary>حساب الإقفال الآن (معاينة، لا يكتب شيئاً). null: لم يُعَدّ بعد (تُعرض الأرقام بالنقد والرصيد المحسوبين).</summary>
        public static Calc Preview(double? cashSyp, double cashUsd, double? sham, double? syr)
        {
            var c = new Calc();
            c.Prev = Capital.LatestSnapshot();
            if (Capital.ActiveTakeover() == null || c.Prev == null) throw new InvalidOperationException("لا توجد لقطة استلام: اعتمد لقطة الاستلام أولاً (من شاشة التقارير)، فهي بداية الشراكة.");
            c.F = Capital.Now();
            c.FromAt = Convert.ToString(c.Prev["At"]);
            c.ToAt = Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv);
            c.CashComputed = c.F.Cash;
            c.StartUsd = Db.D(c.Prev["CapitalUsd"]);
            int ecash = DailyCash.FindECashGroup();
            var byValue = new List<string>();
            foreach (var g in c.F.Groups)
            {
                if (!g.HasValue) continue;
                if (g.Id == ecash) { c.ECash = g; c.ECashBook = g.ValueSyp; }
                else byValue.Add(g.Name + " " + ValueGoods.M(g.Value, g.Cur));
            }
            c.ByValueText = string.Join("، ", byValue);

            // حركات الشركاء في الفترة (عدا ما كتبته اللقطات والإقفالات)
            const string Period = " FROM PartnerMoves WHERE SnapshotId IS NULL AND ClosingId IS NULL AND Date>@p0 AND Date<=@p1";
            c.DepCapital = Db.D(Db.Scalar("SELECT IFNULL(SUM(AmountUsd),0)" + Period + " AND Kind='capital_in'", c.FromAt, c.ToAt));
            c.DepLossCover = Db.D(Db.Scalar("SELECT IFNULL(SUM(AmountUsd),0)" + Period + " AND Kind='loss_cover'", c.FromAt, c.ToAt));
            c.Withdrawals = Db.D(Db.Scalar("SELECT IFNULL(SUM(AmountUsd),0)" + Period + " AND Kind='withdraw'", c.FromAt, c.ToAt));
            // المصروف من الجيب: لم ينقص رأس المال لكنه مصروف، فيُطرح من الربح. يُفصل بين الفترات برقم المصروف (تاريخه بلا وقت)
            long curMark = Convert.ToInt64(Db.Scalar("SELECT IFNULL(MAX(Id),0) FROM Expenses"));
            string prevCond = c.Prev["ExpMark"] is DBNull ? "substr(e.Date,1,10)>substr(@p0,1,10)" : "e.Id>" + Convert.ToInt64(c.Prev["ExpMark"]).ToString(Inv);
            c.DepReimburse = Db.D(Db.Scalar("SELECT IFNULL(SUM(m.AmountUsd),0) FROM PartnerMoves m JOIN Expenses e ON e.Id=m.ExpenseId " +
                                            "WHERE m.Kind='reimburse' AND " + prevCond + " AND e.Id<=@p1", c.FromAt, curMark));

            c.P = PeriodPnl(c.FromAt, c.ToAt, prevCond, curMark);
            c.CountDiffBefore = c.P.CountDiff;
            c.Enter(cashSyp, cashUsd, sham, syr);

            DataRow lastC = LastClosing();
            c.CarriedIn = lastC == null ? 0 : Db.D(lastC["CarryOutUsd"]);
            c.AssetsPending = Math.Round(Assets.PendingSplitUsd(), 2);

            var partners = Partners.List(true);
            foreach (DataRow r in partners.Rows)
                c.Lines.Add(new PartnerLine { Id = Convert.ToInt32(r["Id"]), Name = Convert.ToString(r["Name"]), Pct = Db.D(r["ProfitPct"]) });
            return c;
        }

        /// <summary>expCond: شرط أول الفترة للمصاريف (بالرقم، انظر Preview)، على الجدول e و@p0 = بداية الفترة.</summary>
        static Pnl PeriodPnl(string from, string to, string expCond, long lastExpense)
        {
            double Q(string sql) { return Db.D(Db.Scalar(sql, from, to)); }
            string W(string col) { return col + ">@p0 AND " + col + "<=@p1"; }
            return new Pnl
            {
                Sales = Q("SELECT IFNULL(SUM(Net),0) FROM Sales WHERE " + W("Date")) - Q("SELECT IFNULL(SUM(Total),0) FROM SaleReturns WHERE " + W("Date")),
                Cogs = Q("SELECT IFNULL(SUM(si.Qty*" + Sql.Cost("si") + "),0) FROM SaleItems si JOIN Sales s ON s.Id=si.SaleId WHERE " + W("s.Date"))
                     - Q("SELECT IFNULL(SUM(ri.Qty*" + Sql.Cost("ri") + "),0) FROM SaleReturnItems ri JOIN SaleReturns r ON r.Id=ri.ReturnId WHERE " + W("r.Date")),
                Expenses = Db.D(Db.Scalar("SELECT IFNULL(SUM(e.Amount),0) FROM Expenses e WHERE " + expCond + " AND e.Id<=@p1", from, lastExpense)),
                Damages = Q("SELECT IFNULL(SUM(Qty*UnitCost),0) FROM StockLosses WHERE " + W("Date")),
                BadDebts = Q("SELECT IFNULL(SUM(Amount),0) FROM Payments WHERE WriteOff=1 AND " + W("Date")),
                AssetLoss = Q("SELECT IFNULL(SUM(AmountUsd*IFNULL(DisposeRate,Rate) - IFNULL(DisposeSyp,0)),0) FROM FixedAssets WHERE DisposedAt IS NOT NULL AND " + W("DisposedAt")),
                CountDiff = Q("SELECT IFNULL(SUM(IFNULL(Surplus,0)-IFNULL(Shortage,0)),0) FROM StockCounts WHERE Status='done' AND Kind<>'opening' AND " + W("ClosedAt"))
                          + ValueGoods.DiffBetween(from, to)     // البضاعة بالقيمة: الباقي الفعلي مقابل المتوقع
            };
        }

        /// <summary>أسطر "ربح المبيعات" [البند، القيمة] للشاشة والتقرير. المبالغ موجبة دائماً والإشارة في اسم البند (السالب ينقلب بجانب العربي).</summary>
        public static List<string[]> PnlLines(Pnl p, double cashDiff, double rate, double startRate, double profitUsd)
        {
            var L = new List<string[]>();
            void A(string k, string v) { L.Add(new[] { k, v }); }
            void Opt(string minus, string plus, double loss) { if (Math.Abs(loss) >= 0.5) A(loss > 0 ? "− " + minus : "+ " + plus, S(Math.Abs(loss))); }
            A(p.Sales >= 0 ? "صافي المبيعات (بعد المرتجعات)" : "المرتجعات أكثر من المبيعات بـ", S(Math.Abs(p.Sales)));
            A("− تكلفة البضاعة المباعة", S(Math.Abs(p.Cogs)));
            A(p.Gross >= 0 ? "مجمل الربح" : "مجمل الخسارة", S(Math.Abs(p.Gross)));
            A("− المصاريف", S(p.Expenses));
            Opt("تالف ومنتهي الصلاحية", "تالف", p.Damages);
            Opt("ديون معدومة", "ديون معدومة", p.BadDebts);
            Opt("خسارة بيع أو شطب أصول", "ربح بيع أصول", p.AssetLoss);
            Opt("نقص الجرد", "زيادة الجرد", -p.CountDiff);
            Opt("نقص الصندوق", "زيادة الصندوق", -cashDiff);
            double net = p.Net(cashDiff), netUsd = Math.Round(net / rate, 2), diff = Math.Round(profitUsd - netUsd, 2);
            string what = net >= 0 ? "صافي ربح المبيعات" : "صافي خسارة المبيعات";
            A(what, S(Math.Abs(net)));
            A(what + " بالدولار", U(Math.Abs(netUsd)));
            if (startRate > 0 && Math.Abs(startRate - rate) >= 0.005) A("سعر الصرف أول الفترة", startRate.ToString("0.##", Inv));
            if (Math.Abs(diff) < 0.05) A(PnlSame, U(0));
            else A("ربح الشهر " + (diff > 0 ? "أعلى" : "أقل") + " منه بـ", U(Math.Abs(diff)));
            return L;
        }

        public const string PnlSame = "الفرق عن ربح الشهر";
        public const string PnlHead = "ربح المبيعات بالليرة (للشرح فقط)";
        public const string PnlWhy = "الفرق سببه تغيّر سعر الصرف وأسعار الشراء، والأصناف ذات المخزون السالب أو بلا سعر شراء. التوزيع على ربح الشهر.";

        /// <summary>يوزّع مبلغاً على الشركاء بنسبهم بخانتين، والباقي من التقريب على الأخير (المجموع مطابق تماماً).</summary>
        static double[] Split(double amount, List<PartnerLine> lines)
        {
            var r = new double[lines.Count];
            double sum = 0;
            for (int i = 0; i < lines.Count; i++)
            {
                r[i] = i == lines.Count - 1 ? Math.Round(amount - sum, 2) : Math.Round(amount * lines[i].Pct / 100.0, 2);
                sum += r[i];
            }
            return r;
        }

        /// <summary>يملأ حصص المعاينة حسب قرار الخسارة (لعرضها قبل الاعتماد).</summary>
        public static void Allocate(Calc c, string lossAction)
        {
            double d = c.Distributable;
            var share = Split(Math.Max(d, 0), c.Lines);
            var loss = Split(d < 0 && lossAction == Cover ? -d : 0, c.Lines);
            var reinv = Split(c.AssetsPending, c.Lines);
            for (int i = 0; i < c.Lines.Count; i++) { c.Lines[i].Share = share[i]; c.Lines[i].Loss = loss[i]; c.Lines[i].Reinvest = reinv[i]; }
        }

        /// <summary>
        /// اعتماد الإقفال: قيمة الرصيد المعدود، ولقطة بالنقد المعدود، وسطر الإقفال، وحركات الشركاء، وتعليم الأصول المقسومة. كله في معاملة واحدة.
        /// sham, syr: رصيد شام كاش وسيريتل كاش، إجباريان ما دام للرصيد بند.
        /// </summary>
        public static int Commit(double cashSyp, double cashUsd, double? sham, double? syr, string label, string lossAction, string note)
        {
            label = (label ?? "").Trim();
            if (label == "") throw new InvalidOperationException("اكتب اسم الشهر (مثلاً 2026-12).");
            if (cashSyp < 0 || cashUsd < 0) throw new InvalidOperationException("النقد المعدود لا يكون سالباً.");
            foreach (double v in new[] { sham ?? 0, syr ?? 0 })
            {
                if (v < 0) throw new InvalidOperationException("رصيد شام كاش وسيريتل كاش لا يكون سالباً.");
                if (Money.TooBig(v)) throw new InvalidOperationException(Money.TooBigText(v));
            }
            string chk = Partners.Check();
            if (chk != "") throw new InvalidOperationException("صحّح الشركاء أولاً: " + chk);
            if (Db.Scalar("SELECT 1 FROM Closings WHERE IFNULL(Void,0)=0 AND Label=@p0", label) != null)
                throw new InvalidOperationException("الشهر " + label + " مُقفل سابقاً.");
            Partners.SyncExpenses();
            Partners.SyncAssets();
            var c = Preview(cashSyp, cashUsd, sham, syr);
            if (c.HasECash && !c.ECashCounted) throw new InvalidOperationException("اكتب رصيد شام كاش ورصيد سيريتل كاش (0 إن لم يوجد): الإقفال يحتاجهما.");
            if (c.Distributable >= 0) lossAction = NoLoss;
            else if (lossAction != Cover && lossAction != Carry) throw new InvalidOperationException("الشهر خاسر: اختر تغطية الخسارة الآن أو ترحيلها للشهر القادم.");
            Allocate(c, lossAction);
            double carryOut = lossAction == Carry ? -c.Distributable : 0;
            int countId = Capital.LastBaseCount(out _);
            int closingId;
            using (var cn = Db.Open())
            using (var tx = cn.BeginTransaction())
            {
                var tag = Audit.Tag(cn, tx, "الإقفال الشهري " + label, false);
                object ecashRef = null;
                if (c.HasECash)
                {
                    double Cur(double syp) { return ValueGoods.Exchange(syp, "SYP", c.ECash.Cur, c.F.Rate); }
                    Db.ExecTx(cn, tx, "INSERT INTO ValueCounts(ValueGroupId,Kind,At,Value,Expected,Rate,DiffSyp,Note,UserId,Void,Conv) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,0,@p9)",
                              c.ECash.Id, ValueGoods.Count, c.ToAt, Cur(c.ECashValue), Math.Round(c.ECash.Expected + Cur(c.Conv), 4), c.F.Rate, c.ECashDiff, "مع إقفال " + label, Session.User?.Id, c.Conv);
                    ecashRef = Db.LastId(cn, tx);
                    c.F.StockValue = c.Goods + c.ECashValue; c.ECashBook = c.ECashValue;     // اللقطة بالرصيد المعدود لا المحسوب
                }
                long snap = Capital.InsertSnapshot(cn, tx, Kind, c.ToAt, c.F, cashSyp, cashUsd, c.F.Uncounted, countId, "إقفال " + label);
                Db.ExecTx(cn, tx, "INSERT INTO Closings(Label,SnapshotId,PrevSnapshotId,FromAt,ToAt,Rate,StartUsd,EndUsd,GrowthUsd,DepositsUsd,WithdrawalsUsd,ProfitUsd," +
                                  "CarriedInUsd,DistributableUsd,LossAction,CarryOutUsd,AssetsSplitUsd,CashComputed,CashCounted,Note,UserId,CreatedAt,Void," +
                                  "PnlSales,PnlCogs,PnlExpenses,PnlDamages,PnlBadDebts,PnlAssetLoss,PnlCountDiff,ShamSyp,SyrSyp,ECashRef) " +
                                  "VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11,@p12,@p13,@p14,@p15,@p16,@p17,@p18,@p19,@p20,@p21,0,@p22,@p23,@p24,@p25,@p26,@p27,@p28,@p29,@p30,@p31)",
                          label, snap, Convert.ToInt64(c.Prev["Id"]), c.FromAt, c.ToAt, c.F.Rate, c.StartUsd, c.EndUsd, c.Growth, Math.Round(c.Deposits, 2), Math.Round(c.Withdrawals, 2), c.Profit,
                          c.CarriedIn, c.Distributable, lossAction, Math.Round(carryOut, 2), c.AssetsPending, Money.R(c.CashCounted - c.CashDiff), c.CashCounted, note ?? "", Session.User?.Id, c.ToAt,
                          c.P.Sales, c.P.Cogs, c.P.Expenses, c.P.Damages, c.P.BadDebts, c.P.AssetLoss, c.P.CountDiff,
                          c.HasECash ? c.ShamSyp : null, c.HasECash ? c.SyrSyp : null, ecashRef);
                closingId = (int)Db.LastId(cn, tx);
                void Move(PartnerLine p, string kind, double usd, string text)
                {
                    if (Math.Abs(usd) < 0.005) return;
                    Db.ExecTx(cn, tx, "INSERT INTO PartnerMoves(Date,PartnerId,Kind,AmountUsd,Amount,Currency,Rate,Cash,ClosingId,Note,UserId) VALUES(@p0,@p1,@p2,@p3,@p3,'USD',@p4,0,@p5,@p6,@p7)",
                              c.ToAt, p.Id, kind, usd, c.F.Rate, closingId, text, Session.User?.Id);
                }
                foreach (var p in c.Lines)
                {
                    string pct = p.Pct.ToString("0.##", Inv) + "%";
                    Move(p, Partners.Share, p.Share, "حصة ربح " + label + " (" + pct + ")");
                    Move(p, Partners.LossShare, p.Loss, "نصيب خسارة " + label + " (" + pct + ")");
                    Move(p, Partners.Reinvest, p.Reinvest, "أصول اشتُريت من الصندوق حتى " + label + " (" + pct + ")");
                }
                // الأصول المقسومة: من الصندوق، بعد الاستلام، ولم تُقسم (كما حسبها PendingSplitUsd)
                Db.ExecTx(cn, tx, "UPDATE FixedAssets SET ClosingId=@p0 WHERE PaidBy=0 AND ClosingId IS NULL AND Date>@p1",
                          closingId, Convert.ToString(Capital.ActiveTakeover()["At"]));
                tag.Close();
                tx.Commit();
            }
            return closingId;
        }

        /// <summary>
        /// تراجع عن آخر إقفال (للمدير): تُلغى لقطته وقيمة الرصيد التي كتبها، ويُحذف ما كتبه للشركاء، وتعود الأصول بانتظار التقسيم.
        /// إن كُتبت بعدها قيمة أحدث للرصيد (عدّ يومي) تبقى: الفرق بينهما محسوب عليها.
        /// مرفوض إن سحب شريك شيئاً بعده (سُحب على أساس حصصه).
        /// </summary>
        public static void UndoLast(string reason)
        {
            DataRow cl = LastClosing();
            if (cl == null) throw new InvalidOperationException("لا يوجد إقفال للتراجع عنه.");
            if ((reason ?? "").Trim() == "") throw new InvalidOperationException("اكتب سبب التراجع.");
            DataRow last = Capital.LatestSnapshot();
            if (last == null || Convert.ToInt64(last["Id"]) != Convert.ToInt64(cl["SnapshotId"])) throw new InvalidOperationException("يوجد بعد هذا الإقفال لقطة أحدث.");
            if (Db.Scalar("SELECT 1 FROM PartnerMoves WHERE Kind='withdraw' AND Date>=@p0", Convert.ToString(cl["ToAt"])) != null)
                throw new InvalidOperationException("سحب أحد الشركاء بعد هذا الإقفال. احذف السحب أولاً (من شاشة الشركاء)، ثم تراجع.");
            int id = Convert.ToInt32(cl["Id"]);
            using (var cn = Db.Open())
            using (var tx = cn.BeginTransaction())
            {
                var tag = Audit.Tag(cn, tx, "تراجع عن إقفال " + cl["Label"], false);
                Db.ExecTx(cn, tx, "DELETE FROM PartnerMoves WHERE ClosingId=@p0", id);
                Db.ExecTx(cn, tx, "UPDATE FixedAssets SET ClosingId=NULL WHERE ClosingId=@p0", id);
                if (!(cl["ECashRef"] is DBNull))
                    Db.ExecTx(cn, tx, "UPDATE ValueCounts SET Void=1, VoidReason=@p1, VoidAt=@p2, VoidBy=@p3 WHERE Id=@p0 AND Void=0 AND NOT EXISTS " +
                                      "(SELECT 1 FROM ValueCounts n WHERE n.ValueGroupId=ValueCounts.ValueGroupId AND n.Void=0 AND n.Id>ValueCounts.Id)",
                              Convert.ToInt64(cl["ECashRef"]), "تراجع عن الإقفال: " + reason.Trim(), Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv), Session.User?.Id);
                Db.ExecTx(cn, tx, "UPDATE Closings SET Void=1, VoidReason=@p1 WHERE Id=@p0", id, reason.Trim());
                Db.ExecTx(cn, tx, "UPDATE CapitalSnapshots SET Void=1, VoidReason=@p1, VoidAt=@p2, VoidBy=@p3 WHERE Id=@p0",
                          Convert.ToInt64(cl["SnapshotId"]), reason.Trim(), Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv), Session.User?.Id);
                tag.Close();
                tx.Commit();
            }
        }

        public static DataTable History()
        {
            var t = Db.Query("SELECT Id + 0 AS Id, Label, substr(FromAt,1,16) AS FromAt, substr(ToAt,1,16) AS ToAt, StartUsd, EndUsd, ProfitUsd, CarriedInUsd, DistributableUsd, " +
                             "LossAction, CarryOutUsd, AssetsSplitUsd, CashCounted - CashComputed AS CashDiff, IFNULL(Note,'') AS Note, Void, IFNULL(VoidReason,'') AS VoidReason " +
                             "FROM Closings ORDER BY Id DESC");
            t.Columns.Add("Result", typeof(string));
            foreach (DataRow r in t.Rows)
            {
                string a = Convert.ToString(r["LossAction"]);
                r["Result"] = Db.D(r["Void"]) == 1 ? "ملغى: " + r["VoidReason"]
                            : a == Cover ? "خسارة غُطّيت من الشركاء" : a == Carry ? "خسارة رُحّلت: " + Db.D(r["CarryOutUsd"]).ToString("#,0.##", Inv) + " $" : "رُبح ووُزّع";
            }
            return t;
        }

        static string U(double v) { return v.ToString("#,0.##", Inv) + " $"; }
        static string S(double v) { return Money.F(v) + " ل.س"; }

        /// <summary>أسطر تقرير الإقفال (لصاحب رأس المال): [البند، القيمة]. "" في القيمة = عنوان.</summary>
        public static List<string[]> ReportLines(int closingId)
        {
            DataRow cl = Db.Query("SELECT * FROM Closings WHERE Id=@p0", closingId).Rows[0];
            DataRow sn = Db.Query("SELECT * FROM CapitalSnapshots WHERE Id=@p0", Convert.ToInt64(cl["SnapshotId"])).Rows[0];
            var L = new List<string[]>();
            void A(string k, string v) { L.Add(new[] { k, v }); }
            A("تقرير إقفال شهر " + cl["Label"] + (Db.D(cl["Void"]) == 1 ? " (ملغى)" : ""), "");
            A("من", Convert.ToString(cl["FromAt"]).Substring(0, 16));
            A("إلى", Convert.ToString(cl["ToAt"]).Substring(0, 16));
            A("سعر الصرف عند الإقفال", Db.D(cl["Rate"]).ToString("0.##", Inv));
            A("رأس المال آخر الفترة", "");
            bool wallets = !(cl["ShamSyp"] is DBNull);     // إقفال عُدّ فيه الرصيد: له أسطره، فيُطرح من البضاعة
            double sham = Db.D(cl["ShamSyp"]), syr = Db.D(cl["SyrSyp"]);
            A("البضاعة بسعر الشراء", S(Db.D(sn["StockValue"]) - sham - syr));
            if (Db.D(sn["Uncounted"]) > 0) A("بضاعة غير مجرودة (تقدير)", S(Db.D(sn["Uncounted"])));
            if (Db.D(sn["Assets"]) > 0) A("الأصول الثابتة", S(Db.D(sn["Assets"])));
            A("النقد المعدود", S(Db.D(sn["Cash"])));
            if (Db.D(sn["CashUsd"]) > 0) A("منه دولارات", U(Db.D(sn["CashUsd"])));
            double diff = Db.D(cl["CashCounted"]) - Db.D(cl["CashComputed"]);
            if (Math.Abs(diff) >= 1) A(diff < 0 ? "نقص في الصندوق عن المحسوب" : "زيادة في الصندوق عن المحسوب", S(Math.Abs(diff)));
            if (wallets)
            {
                A("رصيد شام كاش", S(sham));
                A("رصيد سيريتل كاش", S(syr));
                double ed = Db.D(Db.Scalar("SELECT DiffSyp FROM ValueCounts WHERE Id=@p0", Convert.ToInt64(cl["ECashRef"])));
                if (Math.Abs(ed) >= 1) A(ed < 0 ? "نقص في الرصيد عن المحسوب" : "زيادة في الرصيد عن المحسوب", S(Math.Abs(ed)));
            }
            A("ديون الزبائن (لنا)", S(Db.D(sn["CustDebt"])));
            A("ديون الموردين (علينا)", S(Db.D(sn["SupDebt"])));
            A("رأس المال", S(Db.D(sn["Capital"])));
            A("رأس المال بالدولار", U(Db.D(cl["EndUsd"])));
            A("حساب الربح بالدولار", "");
            A("رأس المال أول الفترة", U(Db.D(cl["StartUsd"])));
            A("رأس المال آخر الفترة", U(Db.D(cl["EndUsd"])));
            A("النمو", U(Db.D(cl["GrowthUsd"])));
            A("+ سحوبات الشركاء في الفترة", U(Db.D(cl["WithdrawalsUsd"])));
            A("− إيداعات الشركاء (رأس مال، مصاريف من الجيب، تغطية خسارة)", U(Db.D(cl["DepositsUsd"])));
            A("ربح الشهر", U(Db.D(cl["ProfitUsd"])));
            if (Db.D(cl["CarriedInUsd"]) > 0) A("− خسارة مرحّلة من قبل", U(Db.D(cl["CarriedInUsd"])));
            A(Db.D(cl["DistributableUsd"]) >= 0 ? "الموزّع على الشركاء" : "الخسارة", U(Math.Abs(Db.D(cl["DistributableUsd"]))));
            string a = Convert.ToString(cl["LossAction"]);
            if (a == Cover) A("القرار", "غُطّيت الآن من أرصدة الشركاء");
            if (a == Carry) A("القرار", "رُحّلت للشهر القادم: " + U(Db.D(cl["CarryOutUsd"])));
            if (!(cl["PnlSales"] is DBNull))
            {
                var p = new Pnl { Sales = Db.D(cl["PnlSales"]), Cogs = Db.D(cl["PnlCogs"]), Expenses = Db.D(cl["PnlExpenses"]), Damages = Db.D(cl["PnlDamages"]),
                                  BadDebts = Db.D(cl["PnlBadDebts"]), AssetLoss = Db.D(cl["PnlAssetLoss"]), CountDiff = Db.D(cl["PnlCountDiff"]) };
                double startRate = Db.D(Db.Scalar("SELECT Rate FROM CapitalSnapshots WHERE Id=@p0", Convert.ToInt64(cl["PrevSnapshotId"])));
                A(PnlHead, "");
                L.AddRange(PnlLines(p, diff, Db.D(cl["Rate"]), startRate, Db.D(cl["ProfitUsd"])));
                if (L[L.Count - 1][0] != PnlSame) A("توضيح", PnlWhy);
            }
            A("الشركاء", "");
            foreach (DataRow m in Db.Query("SELECT p.Name, m.Kind, m.AmountUsd FROM PartnerMoves m JOIN Partners p ON p.Id=m.PartnerId WHERE m.ClosingId=@p0 ORDER BY p.Id, m.Id", closingId).Rows)
                A(m["Name"] + ": " + Partners.KindName(Convert.ToString(m["Kind"])), U(Db.D(m["AmountUsd"])));
            foreach (DataRow pr in Partners.List(true).Rows)
            {
                A(pr["Name"] + " الآن: رأس ماله", U(Db.D(pr["CapitalUsd"])));
                A(pr["Name"] + " الآن: رصيد أرباحه", U(Db.D(pr["ProfitUsd"])));
            }
            if (Convert.ToString(cl["Note"]) != "") A("ملاحظة", Convert.ToString(cl["Note"]));
            return L;
        }

        /// <summary>
        /// التقرير كمستند يُطبع على 80mm أو يُرسل صورة (الرسم في PerfRender). المبالغ أرقام فقط في عمودها،
        /// و"ل.س" تنتقل إلى اسم البند: الحروف العربية بجانب الرقم تقلب ترتيبه. النص (قرار، ملاحظة) في سطر مستقل.
        /// </summary>
        public static PerfDoc ReportDoc(int closingId)
        {
            var lines = ReportLines(closingId);
            var doc = new PerfDoc { Name = lines[0][0] };
            string shop = Db.Get("shop_name", "");
            if (!string.IsNullOrWhiteSpace(shop)) doc.Text(shop, PerfRole.Title, true);
            // \u200E قبل الشهر: بعد الحروف العربية ينقلب 2026-12 إلى 12-2026
            doc.Text(System.Text.RegularExpressions.Regex.Replace(lines[0][0], @"\d{4}-\d{2}", "\u200E$0\u200E"), PerfRole.Heading, true, true, true);
            PerfTable t = null;
            for (int i = 1; i < lines.Count; i++)
            {
                string k = lines[i][0], v = lines[i][1];
                if (v == "") { doc.Text(k, PerfRole.Heading, false, true); t = null; continue; }
                if (v.EndsWith(" ل.س")) { v = v.Substring(0, v.Length - 4); k += " (ل.س)"; }
                else if (!v.EndsWith(" $") && !char.IsDigit(v[v.Length - 1]) || k == "ملاحظة" || k == "القرار" || k == "توضيح") { doc.Text(k + ": " + v, PerfRole.Body, false, true); t = null; continue; }
                if (t == null) { t = new PerfTable { Weights = new[] { 62f, 38f } }; doc.Blocks.Add(t); }
                string name = lines[i][0];
                if (name == "ربح الشهر" || name == "الموزّع على الشركاء" || name == "الخسارة" || name == "رأس المال بالدولار" || name.StartsWith("صافي ربح المبيعات") || name.StartsWith("صافي خسارة المبيعات"))
                {
                    t.Bold.Add(t.Rows.Count);
                    t.Back[t.Rows.Count] = name == "الخسارة" ? Color.FromArgb(252, 225, 225) : Color.FromArgb(221, 235, 247);
                }
                t.Rows.Add(new[] { k, v });
            }
            PerfDocBuilder.Footer(doc);
            return doc;
        }

        /// <summary>نص التقرير لواتساب: عناوين بنجمة، وكل بند في سطر.</summary>
        public static string ReportText(int closingId)
        {
            var sb = new StringBuilder();
            foreach (var l in ReportLines(closingId))
            {
                if (l[1] == "") { if (sb.Length > 0) sb.Append('\n'); sb.Append('*').Append(l[0]).Append("*\n"); }
                else sb.Append(l[0]).Append(": ").Append(l[1]).Append('\n');
            }
            return sb.ToString().TrimEnd();
        }
    }

    /// <summary>شاشة الإقفال الشهري: المعاينة فوق والاعتماد، وسجل الإقفالات تحت.</summary>
    public class ClosingForm : Form
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        readonly DataGridView grid = new DataGridView(), gridH = new DataGridView();
        readonly TextBox txtLabel = new TextBox { Width = 90, Font = new Font("Segoe UI", 12), Margin = new Padding(4, 6, 4, 0) };
        readonly TextBox txtCash = new TextBox { Width = 140, Font = new Font("Segoe UI", 13), TextAlign = HorizontalAlignment.Center, Margin = new Padding(4, 6, 4, 0) };
        readonly TextBox txtUsd = new TextBox { Width = 90, Font = new Font("Segoe UI", 13), TextAlign = HorizontalAlignment.Center, Margin = new Padding(4, 6, 4, 0), Text = "0" };
        readonly TextBox txtSham = new TextBox { Width = 120, Font = new Font("Segoe UI", 13), TextAlign = HorizontalAlignment.Center, Margin = new Padding(4, 6, 4, 0) };
        readonly TextBox txtSyr = new TextBox { Width = 120, Font = new Font("Segoe UI", 13), TextAlign = HorizontalAlignment.Center, Margin = new Padding(4, 6, 4, 0) };
        readonly Label lblSham = UI.Lbl("شام كاش:"), lblSyr = UI.Lbl("سيريتل كاش:");
        readonly TextBox txtNote = new TextBox { Width = 200, Font = new Font("Segoe UI", 12), Margin = new Padding(4, 7, 4, 0) };
        readonly RadioButton rbCover = new RadioButton { Text = "تغطية الخسارة الآن", AutoSize = true, Margin = new Padding(12, 10, 4, 0) };
        readonly RadioButton rbCarry = new RadioButton { Text = "ترحيلها للشهر القادم", AutoSize = true, Margin = new Padding(4, 10, 4, 0) };
        readonly Label lblStatus = new Label { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(8, 10, 8, 0), Font = new Font("Segoe UI", 11, FontStyle.Bold) };
        readonly Button btnCommit;
        readonly bool canEdit, admin;
        MonthClose.Calc calc;
        string safeText = "", walletText = "";

        public ClosingForm()
        {
            UI.Rtl(this);
            Text = "الإقفال الشهري";
            WindowState = FormWindowState.Maximized;
            canEdit = Session.Can(Perm.Partners);
            admin = Session.Can(Perm.Admin);
            UI.SetupGrid(grid, true);
            grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            UI.SetupGrid(gridH, true);
            gridH.AllowUserToAddRows = false; gridH.MultiSelect = false; gridH.SelectionMode = DataGridViewSelectionMode.FullRowSelect; gridH.AutoGenerateColumns = false;
            gridH.Dock = DockStyle.Bottom; gridH.Height = 200;
            gridH.CellFormatting += (a, e) =>
            {
                if (e.RowIndex < 0) return;
                var r = (gridH.Rows[e.RowIndex].DataBoundItem as DataRowView)?.Row;
                if (r != null && Db.D(r["Void"]) == 1) e.CellStyle.ForeColor = Color.Gray;
            };

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, MinimumSize = new Size(0, 62), Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            bar.Controls.Add(UI.Lbl("الشهر:")); bar.Controls.Add(txtLabel);
            bar.Controls.Add(UI.Lbl("النقد المعدود (الدرج + الخزنة) بالليرة:")); bar.Controls.Add(txtCash);
            bar.Controls.Add(UI.Lbl("وبالدولار:")); bar.Controls.Add(txtUsd);
            bar.Controls.Add(lblSham); bar.Controls.Add(txtSham);
            bar.Controls.Add(lblSyr); bar.Controls.Add(txtSyr);
            foreach (var t in new[] { txtSham, txtSyr }) ScanField.GuardTyping(t);     // ماسح بوضع لوحة المفاتيح لا يملأ خانة مبلغ
            bar.Controls.Add(UI.Lbl("ملاحظة:")); bar.Controls.Add(txtNote);
            bar.Controls.Add(rbCover); bar.Controls.Add(rbCarry);
            btnCommit = LossUi.Btn(bar, "اعتماد الإقفال", Commit, Color.FromArgb(200, 230, 200));
            btnCommit.Enabled = canEdit;
            foreach (Control x in bar.Controls) if (!(x is Label)) x.Enabled = canEdit;

            var barH = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(8, 4, 8, 4), BackColor = Color.FromArgb(240, 240, 240) };
            barH.Controls.Add(new Label { Text = "الإقفالات السابقة:", AutoSize = true, Font = new Font("Segoe UI", 11, FontStyle.Bold), Margin = new Padding(4, 10, 12, 0) });
            LossUi.Btn(barH, "طباعة", () => PrintReport(false));
            LossUi.Btn(barH, "معاينة الطباعة", () => PrintReport(true));
            LossUi.Btn(barH, "واتساب (صورة)", SendImage, Color.FromArgb(214, 238, 214));
            LossUi.Btn(barH, "نسخ كنص", CopyReport);
            LossUi.Btn(barH, "تصدير Excel", ExportReport);
            LossUi.Btn(barH, "تراجع عن آخر إقفال...", Undo, Color.FromArgb(245, 215, 215)).Enabled = admin;

            Controls.Add(grid); Controls.Add(barH); Controls.Add(gridH); Controls.Add(lblStatus); Controls.Add(bar);
            txtLabel.Text = MonthClose.DefaultLabel();
            rbCarry.Checked = true;
            foreach (var t in new[] { txtCash, txtUsd, txtSham, txtSyr }) t.TextChanged += (a, b) => { if (calc != null) lblStatus.Text = ""; Fill(); };     // التنبيه يزول عند الكتابة
            rbCover.CheckedChanged += (a, b) => Fill();
            if (!canEdit) Status("للعرض فقط: الإقفال يحتاج صلاحية (حسابات الشركاء).", true);
            Recalc();
            LoadHistory();
            Shown += (a, b) => Fill();     // تلوين الأسطر لا يثبت قبل ظهور النافذة
        }

        void Status(string msg, bool error) { lblStatus.ForeColor = error ? Color.Firebrick : Color.DarkGreen; lblStatus.Text = msg; }

        /// <summary>الأرقام الثقيلة (رأس المال) تُحسب عند الفتح وبعد الاعتماد فقط، لا مع كل حرف.</summary>
        void Recalc()
        {
            try
            {
                if (canEdit) { Partners.SyncExpenses(); Partners.SyncAssets(); }
                calc = MonthClose.Preview(null, 0, null, null);
                lblSham.Visible = txtSham.Visible = lblSyr.Visible = txtSyr.Visible = calc.HasECash;
                DailyCash.Safe(out double safeSyp, out double safeUsd);
                safeText = DailyCash.SafeUsed ? DailyCash.Fmt(safeSyp, safeUsd) : "";
                DataRow last = DailyCash.Last();
                walletText = DailyCash.Wallets(last) == "" ? "" : DailyCash.Wallets(last) + " (عدّ " + ValueGoods.When(Convert.ToString(last["At"])) + ")";
            }
            catch (Exception ex) { calc = null; Status(ex.Message, true); btnCommit.Enabled = false; }
            Fill();
        }

        /// <summary>رصيد مكتوب في خانته، أو null إن تُركت فارغة أو لم يكن فيها رقم (0 يُكتب صراحةً).</summary>
        static double? Amount(TextBox t)
        {
            string s = t.Text.Trim();
            bool digit = false;
            foreach (char ch in s)
            {
                if (char.IsDigit(ch)) digit = true;
                else if (".,\u066B\u066C \u00A0".IndexOf(ch) < 0) return null;
            }
            return digit ? Db.Num(s) : (double?)null;
        }

        void Fill()
        {
            var t = new DataTable();
            t.Columns.Add("البند"); t.Columns.Add("القيمة");
            if (calc == null) { grid.DataSource = t; return; }
            var c = calc;
            bool counted = txtCash.Text.Trim() != "";
            c.Enter(counted ? Db.Num(txtCash.Text) : (double?)null, Db.Num(txtUsd.Text), Amount(txtSham), Amount(txtSyr));
            bool loss = c.Distributable < 0;
            rbCover.Visible = rbCarry.Visible = loss;
            MonthClose.Allocate(c, rbCover.Checked ? MonthClose.Cover : MonthClose.Carry);

            string U(double v) { return v.ToString("#,0.##", Inv) + " $"; }
            string S(double v) { return Money.F(v) + " ل.س"; }
            void H(string x) { t.Rows.Add(x, ""); }
            H("الفترة: من " + c.FromAt.Substring(0, 16) + " (" + (Convert.ToString(c.Prev["Kind"]) == Capital.Takeover ? "لقطة الاستلام" : "الإقفال السابق") + ") إلى الآن");
            t.Rows.Add("البضاعة بسعر الشراء" + (c.F.NegativeItems > 0 ? "   ⚠ " + c.F.NegativeItems + " صنف مخزونه سالب لا يُحسب" : ""), S(c.Goods));
            if (c.ByValueText != "") t.Rows.Add("   منها بضاعة بالقيمة: " + c.ByValueText, S(c.F.ByValue - c.ECashBook));
            string stale = Stale();
            if (stale != "") t.Rows.Add("   ⚠ لم تُكتب اليوم قيمة الباقي من", stale + " (ربحها هنا تقدير: اكتبها من شاشة بضاعة بالقيمة قبل الإقفال)");
            if (c.F.Uncounted > 0) t.Rows.Add("بضاعة غير مجرودة (تقدير الاستلام)", S(c.F.Uncounted));
            if (c.F.Assets > 0) t.Rows.Add("الأصول الثابتة", S(c.F.Assets));
            t.Rows.Add("النقد المحسوب", S(c.CashComputed));
            if (safeText != "") t.Rows.Add("   المسجّل بالخزنة منه (عدّها وأضِفها إلى الدرج)", safeText);
            string Diff(double d) { return Math.Abs(d) >= 1 ? "   (" + (d < 0 ? "نقص " : "زيادة ") + S(Math.Abs(d)) + ")" : "   ✔ مطابق"; }
            if (counted) t.Rows.Add("النقد المعدود", S(c.CashCounted) + Diff(c.CashDiff));
            else t.Rows.Add("النقد المعدود", "⚠ اكتب النقد الموجود فعلاً في الصندوق (إجباري للإقفال)");
            if (Math.Abs(c.Conv) >= 1) t.Rows.Add(c.Conv > 0 ? "   نقد صار رصيداً بلا فاتورة (ليس نقصاً ولا ربحاً)" : "   رصيد صار نقداً بلا فاتورة (ليس نقصاً ولا ربحاً)", S(Math.Abs(c.Conv)));
            if (c.HasECash)
            {
                t.Rows.Add("شام كاش وسيريتل كاش: المحسوب", S(c.ECashBook));
                if (walletText != "") t.Rows.Add("   آخر عدّ لهما", walletText);
                if (c.ECashCounted) t.Rows.Add("شام كاش وسيريتل كاش: الموجود", S(c.ECashValue) + Diff(c.ECashDiff));
                else t.Rows.Add("شام كاش وسيريتل كاش: الموجود", "⚠ اكتب رصيد كل واحد منهما في خانته (إجباري للإقفال، 0 إن لم يوجد)");
            }
            t.Rows.Add("ديون الزبائن (لنا)", S(c.F.CustDebt));
            t.Rows.Add("ديون الموردين (علينا)", S(c.F.SupDebt));
            t.Rows.Add("رأس المال الآن", S(c.EndCapital) + " = " + U(c.EndUsd) + "  (سعر الصرف " + c.F.Rate.ToString("0.##", Inv) + ")");
            H("حساب الربح بالدولار");
            t.Rows.Add("رأس المال أول الفترة", U(c.StartUsd));
            t.Rows.Add("النمو", U(c.Growth));
            t.Rows.Add("+ سحوبات الشركاء في الفترة", U(c.Withdrawals));
            t.Rows.Add("− إيداعات رأس مال (نقداً أو أصول من الجيب)", U(c.DepCapital));
            if (c.DepReimburse > 0) t.Rows.Add("− مصاريف دفعها الشركاء من جيبهم", U(c.DepReimburse));
            if (c.DepLossCover > 0) t.Rows.Add("− تغطية خسارة سابقة", U(c.DepLossCover));
            t.Rows.Add("ربح الشهر", U(c.Profit));
            if (c.CarriedIn > 0) t.Rows.Add("− خسارة مرحّلة من الإقفال السابق", U(c.CarriedIn));
            t.Rows.Add(loss ? "الخسارة" : "الموزّع على الشركاء", U(Math.Abs(c.Distributable)));
            H(loss ? (rbCover.Checked ? "تُغطّى الآن: تُخصم من رصيد كل شريك بنسبته" : "تُرحَّل: تُخصم من ربح الشهر القادم قبل التوزيع") : "حصص الشركاء");
            foreach (var p in c.Lines)
            {
                var parts = new List<string>();
                if (p.Share != 0) parts.Add("حصة ربح " + U(p.Share));
                if (p.Loss != 0) parts.Add("نصيب خسارة −" + U(p.Loss));
                if (p.Reinvest != 0) parts.Add("أصول: " + U(p.Reinvest) + " من أرباحه إلى رأس ماله");
                t.Rows.Add(p.Name + " (" + p.Pct.ToString("0.##", Inv) + "%)", parts.Count == 0 ? "—" : string.Join("   |   ", parts));
            }
            if (c.AssetsPending > 0) t.Rows.Add("أصول اشتُريت من الصندوق (تُقسم في هذا الإقفال)", U(c.AssetsPending));
            H(MonthClose.PnlHead);
            foreach (var l in MonthClose.PnlLines(c.P, c.CashDiff, c.F.Rate, Db.D(c.Prev["Rate"]), c.Profit)) t.Rows.Add(l[0], l[1]);
            if (Convert.ToString(t.Rows[t.Rows.Count - 1][0]) != MonthClose.PnlSame) t.Rows.Add("توضيح", MonthClose.PnlWhy);
            grid.DataSource = t;
            UI.Col(grid, 0).FillWeight = 50; UI.Col(grid, 1).FillWeight = 50;
            foreach (DataGridViewRow r in grid.Rows)
            {
                string label = Convert.ToString(r.Cells[0].Value);
                if (Convert.ToString(r.Cells[1].Value) == "") { r.DefaultCellStyle.BackColor = Color.LightSteelBlue; r.DefaultCellStyle.Font = new Font("Segoe UI", 12, FontStyle.Bold); }
                if (label == "ربح الشهر" || label == "الموزّع على الشركاء" || label == "الخسارة" || label == "رأس المال الآن")
                { r.DefaultCellStyle.Font = new Font("Segoe UI", 13, FontStyle.Bold); r.DefaultCellStyle.BackColor = loss && label == "الخسارة" ? Color.MistyRose : Color.LightYellow; }
            }
            grid.ClearSelection();
        }

        void LoadHistory()
        {
            gridH.DataSource = null; gridH.Columns.Clear();
            LossUi.Col(gridH, "Label", "الشهر", 8);
            LossUi.Col(gridH, "ToAt", "أُقفل في", 15);
            LossUi.Col(gridH, "StartUsd", "رأس المال أول $", 10, "#,0.##");
            LossUi.Col(gridH, "EndUsd", "آخر $", 10, "#,0.##");
            LossUi.Col(gridH, "ProfitUsd", "ربح الشهر $", 10, "#,0.##");
            LossUi.Col(gridH, "DistributableUsd", "الموزّع $", 10, "#,0.##");
            LossUi.Col(gridH, "AssetsSplitUsd", "أصول $", 8, "#,0.##");
            LossUi.Col(gridH, "CashDiff", "فرق الصندوق", 10, Money.Format);
            LossUi.Col(gridH, "Result", "النتيجة", 19);
            gridH.DataSource = MonthClose.History();
        }

        int CurrentClosing()
        {
            var r = LossUi.Current(gridH);
            return r == null ? 0 : Convert.ToInt32(r["Id"]);
        }

        /// <summary>بنود بالقيمة لم تُكتب قيمتها اليوم (دون الرصيد: يُكتب هنا إجبارياً).</summary>
        string Stale() { return ValueGoods.NotValuedSince(Clock.Today.ToString("yyyy-MM-dd", Inv), calc.HasECash ? calc.ECash.Id : 0); }

        void Commit()
        {
            if (calc == null) return;
            if (txtCash.Text.Trim() == "") { Status("عدّ الصندوق واكتب المبلغ الموجود فيه (ولو 0): الإقفال يحتاجه.", true); txtCash.Focus(); return; }
            double? sham = Amount(txtSham), syr = Amount(txtSyr);
            if (calc.HasECash && sham == null) { Status("اكتب رصيد شام كاش (0 إن لم يوجد): الإقفال يحتاجه.", true); txtSham.Focus(); return; }
            if (calc.HasECash && syr == null) { Status("اكتب رصيد سيريتل كاش (0 إن لم يوجد): الإقفال يحتاجه.", true); txtSyr.Focus(); return; }
            double cash = Db.Num(txtCash.Text), usd = Db.Num(txtUsd.Text);
            Fill();
            var c = calc;
            bool loss = c.Distributable < 0;
            string action = loss ? (rbCover.Checked ? MonthClose.Cover : MonthClose.Carry) : MonthClose.NoLoss;
            string stale = Stale();
            string msg = (stale != "" ? "⚠ لم تُكتب اليوم قيمة الباقي من: " + stale + ". ربحها في هذا الإقفال تقدير.\n\n" : "") +
                         "اعتماد إقفال " + txtLabel.Text.Trim() + "؟\n\n" +
                         "النقد المعدود: " + DailyCash.Fmt(cash, usd) + "\n" +
                         (c.HasECash ? "شام كاش: " + Money.F(sham.Value) + " ل.س\nسيريتل كاش: " + Money.F(syr.Value) + " ل.س\n" : "") +
                         "ربح الشهر: " + c.Profit.ToString("#,0.##", Inv) + " $\n" +
                         (loss ? "الخسارة: " + (-c.Distributable).ToString("#,0.##", Inv) + " $ — " + (action == MonthClose.Cover ? "تُغطّى الآن من أرصدة الشركاء" : "تُرحَّل للشهر القادم")
                               : "الموزّع: " + c.Distributable.ToString("#,0.##", Inv) + " $ بنسب الشركاء") +
                         (c.AssetsPending > 0 ? "\nأصول من الصندوق: " + c.AssetsPending.ToString("#,0.##", Inv) + " $ تنتقل لرأس مال الشركاء" : "") +
                         "\n\nاللقطة لا تُعدَّل بعد الاعتماد. التراجع عن آخر إقفال للمدير فقط.";
            if (!UI.Confirm(this, msg)) return;
            try
            {
                int id = MonthClose.Commit(cash, usd, sham, syr, txtLabel.Text, action, txtNote.Text.Trim());
                txtCash.Text = ""; txtSham.Text = ""; txtSyr.Text = ""; txtNote.Text = "";
                Recalc();
                LoadHistory();
                Status("✓ اعتُمد إقفال " + Db.Scalar("SELECT Label FROM Closings WHERE Id=@p0", id) + ". اطبع التقرير أو أرسله واتساب لصاحب رأس المال.", false);
            }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        void PrintReport(bool preview)
        {
            int id = CurrentClosing();
            if (id == 0) { Status("اختر إقفالاً من السجل.", true); return; }
            try { PerfOutput.Print(this, MonthClose.ReportDoc(id), "طباعة تقرير الإقفال", preview); }
            catch (Exception ex) { Status("تعذّرت الطباعة: " + ex.Message, true); }
        }

        void SendImage()
        {
            int id = CurrentClosing();
            if (id == 0) { Status("اختر إقفالاً من السجل.", true); return; }
            try
            {
                var doc = MonthClose.ReportDoc(id);
                using (var img = PerfOutput.Image(doc))
                    WhatsApp.Send(this, img, Db.Get(PerfOutput.KeyWhatsApp, ""), doc.Name, doc.Name,
                        "افتح محادثة شريكك لإرسال التقرير (رقم واتساب التقارير يُكتب في الإعدادات).");
            }
            catch (Exception ex) { Status("تعذّر الإرسال: " + ex.Message, true); }
        }

        void CopyReport()
        {
            int id = CurrentClosing();
            if (id == 0) { Status("اختر إقفالاً من السجل.", true); return; }
            Clipboard.SetText(MonthClose.ReportText(id));
            Status("✓ نُسخ التقرير. الصقه في واتساب.", false);
        }

        void ExportReport()
        {
            int id = CurrentClosing();
            if (id == 0) { Status("اختر إقفالاً من السجل.", true); return; }
            var t = new DataTable();
            t.Columns.Add("البند"); t.Columns.Add("القيمة");
            foreach (var l in MonthClose.ReportLines(id)) t.Rows.Add(l[0], l[1]);
            ExcelExport.Save(this, "إقفال_" + Db.Scalar("SELECT Label FROM Closings WHERE Id=@p0", id), new ExcelSheet { Name = "الإقفال", Table = t });
        }

        void Undo()
        {
            DataRow cl = MonthClose.LastClosing();
            if (cl == null) { Status("لا يوجد إقفال.", true); return; }
            string reason = Prompt.Ask("تراجع عن إقفال " + cl["Label"], "يُلغى الإقفال ولقطته (يبقيان في السجل ملغيين) وتُحذف حصصه. السبب:", "");
            if (reason == null) return;
            if (!UI.Confirm(this, "التراجع عن إقفال " + cl["Label"] + "؟")) return;
            try { MonthClose.UndoLast(reason); Recalc(); LoadHistory(); Status("أُلغي إقفال " + cl["Label"] + ".", false); }
            catch (Exception ex) { Status(ex.Message, true); }
        }
    }
}
