using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.Globalization;

namespace ShopManager
{
    /// <summary>
    /// الصندوق اليومي: عدّ الدرج آخر النهار (مع إغلاق الوردية)، ونقل جزء منه إلى الخزنة، وتأكيد الباقي صباحاً.
    ///   المفروض بالدرج = ما كان فيه عند آخر عدّ (أو تأكيد الصباح) + حركة النقد بعده ± النقل من/إلى الخزنة.
    /// يُعدّ مع الدرج رصيد شام كاش وسيريتل كاش، ومجموعهما هو بند «رصيد» في ValueGoods (منه يُباع الرصيد، وعليه قد يدفع الزبون).
    /// المقارنة بالمجموع: تعبئة الرصيد من الدرج، أو دفعة زبون على شام كاش، لا تحتاج تسجيلاً ولا تظهر نقصاً.
    /// كل مبلغ يُكتب ويُحفظ بعملتيه منفصلتين (ليرة ودولار). المقارنة بالمجموع بالليرة: الفاتورة لا تقول بأي عملة دُفعت،
    /// وفرق سعر الدولار يظهر بنداً وحده فلا يُحسب نقصاً.
    /// فرق النقد للمراقبة: لا يدخل في رأس المال ولا الربح. الإقفال الشهري يأخذ المعدود وقته (الدرج + الخزنة، وشام كاش وسيريتل كاش).
    /// أما الرصيد المعدود فيُكتب قيمةً لبند الرصيد (كما لو كُتبت من شاشة بضاعة بالقيمة)، فتدخل في رأس المال.
    /// CashDays وSafeMoves لا تُحذف؛ تُلغى فقط (Void).
    /// </summary>
    public static class DailyCash
    {
        public const string ToSafe = "to_safe", FromSafe = "from_safe", Start = "start", Fix = "fix";
        /// <summary>إعادة إغلاق الوردية نفسها خلال هذه المدة تستبدل عدّها (محاولة تسليم فشلت)، وبعدها يُعدّ يوماً جديداً.</summary>
        const double RetryHours = 3;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static string Now => Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv);

        /// <summary>ما يكتبه المستخدم في نافذة العدّ.</summary>
        public sealed class Entry
        {
            public double CountSyp, CountUsd;      // المعدود بالدرج قبل النقل
            public double ToSafeSyp, ToSafeUsd;    // يُنقل منه إلى الخزنة
            public double StartSyp, StartUsd;      // أول عدّ فقط: الموجود بالخزنة من قبل
            public double ShamSyp, SyrSyp;         // الرصيد الموجود بشام كاش وسيريتل كاش
            public double ECash { get { return Money.R(ShamSyp + SyrSyp); } }
            public string Note = "";
        }

        /// <summary>المفروض بالدرج وكيف حُسب، قبل كتابة المعدود.</summary>
        public sealed class Plan
        {
            public string Machine = "", ShiftStart = "", At, BaseAt = "";
            public string BaseKind = "";           // "" لا نقطة بداية، snapshot لقطة رأس المال، count آخر عدّ، morning تأكيد الصباح
            public double BaseSyp, BaseUsd, BaseRate, Rate;
            public double MoveSyp, MoveUsd;        // من الخزنة إلى الدرج (+) أو العكس (−) بين العدّين
            public CashParts Flow = new CashParts(), Marks = new CashParts();
            public long MoveMark;
            public bool First;                     // أول عدّ: يُسأل عن الموجود بالخزنة
            public double SafeSyp, SafeUsd;        // رصيد الخزنة قبل هذا العدّ
            public long ReplaceId;                 // عدّ يُلغى ويحلّ هذا محله (تصحيح أو إعادة إغلاق)
            public string ReplaceReason;
            public Entry Prefill;

            public int ECashGroup;                 // بند الرصيد، أو 0: لا يوجد فلا تُطلب خانتاه
            public double BaseECash, ECashIn, ECashOut;       // كان، وعُبّئ بفواتير مشتريات، وكلفة ما بيع منه (بالليرة)
            public double ECashInMark, ECashOutMark;          // المجموع منذ البداية لحظة العدّ
            public long ECashRef;                  // قيمة البند التي كتبها العدّ المستبدَل
            public double OldConv, OldSham, OldSyr;
            public bool ECashLocked;               // العدّ المستبدَل دخل رصيده في إقفال بعده: لا يتغيّر

            public bool HasBase { get { return BaseKind != ""; } }
            public bool HasECash { get { return ECashGroup != 0; } }
            public double Opening { get { return Money.R(BaseSyp + BaseUsd * BaseRate + BaseECash); } }
            public double Fx { get { return Money.R(BaseUsd * (Rate - BaseRate)); } }
            public double Moved { get { return Money.R(MoveSyp + MoveUsd * Rate); } }

            /// <summary>المفروض من النقد بالدرج (وفي أول عدّ مع الخزنة)، بالليرة.</summary>
            public double ExpectedMoney(Entry e = null)
            {
                double x = BaseSyp + BaseUsd * Rate + MoveSyp + MoveUsd * Rate + Flow.Net;
                return Money.R(e == null ? x : x - e.StartSyp - e.StartUsd * Rate);
            }

            public double ExpectedECash { get { return HasECash ? Money.R(BaseECash + ECashIn - ECashOut) : 0; } }
            public double Expected(Entry e = null) { return Money.R(ExpectedMoney(e) + ExpectedECash); }

            public double CountedMoney(Entry e) { return Money.R(e.CountSyp + e.CountUsd * Rate); }
            public double Counted(Entry e) { return Money.R(CountedMoney(e) + (HasECash ? e.ECash : 0)); }

            /// <summary>+ زيادة، − نقص.</summary>
            public double Diff(Entry e) { return HasBase ? Money.R(Counted(e) - Expected(e)) : 0; }
            public double DiffMoney(Entry e) { return HasBase ? Money.R(CountedMoney(e) - ExpectedMoney(e)) : 0; }
            public double DiffECash(Entry e) { return HasBase && HasECash ? Money.R(e.ECash - ExpectedECash) : 0; }

            /// <summary>نقد صار رصيداً بلا فاتورة (+) أو العكس (−): نقصَ أحدهما وزاد الآخر، والمشترك بينهما تحويل لا ربح ولا نقص.</summary>
            public double Converted(Entry e) { return DailyCash.Converted(DiffMoney(e), DiffECash(e)); }
        }

        // ---------------- القراءة ----------------
        /// <summary>آخر عدّ سارٍ، أو null.</summary>
        public static DataRow Last(long except = 0)
        {
            var t = Db.Query("SELECT * FROM CashDays WHERE Void=0 AND Id<>@p0 ORDER BY Id DESC LIMIT 1", except);
            return t.Rows.Count == 0 ? null : t.Rows[0];
        }

        /// <summary>رصيد الخزنة بكل عملة. exceptDay: دون ما نقله ذلك العدّ.</summary>
        public static void Safe(out double syp, out double usd, long exceptDay = 0)
        {
            DataRow r = Db.Query("SELECT IFNULL(SUM(Syp),0) AS S, IFNULL(SUM(Usd),0) AS U FROM SafeMoves WHERE Void=0 AND IFNULL(DayId,0)<>@p0", exceptDay == 0 ? -1 : exceptDay).Rows[0];
            syp = Money.R(Db.D(r["S"])); usd = Money.R(Db.D(r["U"]));
        }

        /// <summary>
        /// ما تحوّل من نقد إلى رصيد بلا فاتورة بعد لحظة ("" = منذ البداية): يُطرح من النقد المحسوب لأنه صار في قيمة بند الرصيد.
        /// يكتشفه العدّ اليومي (CashDays) أو الإقفال الشهري (ValueCounts)، ولا يُكتب في الاثنين معاً.
        /// </summary>
        public static double ConvertedAfter(string from)
        {
            return Db.D(Db.Scalar("SELECT IFNULL((SELECT SUM(Conv) FROM CashDays WHERE Void=0 AND At>@p0),0) + IFNULL((SELECT SUM(Conv) FROM ValueCounts WHERE Void=0 AND At>@p0),0)", from ?? ""));
        }

        /// <summary>نقص في أحدهما وزيادة في الآخر: المشترك بينهما تحويل لا ربح ولا نقص. + نقد صار رصيداً، − العكس.</summary>
        public static double Converted(double cashDiff, double ecashDiff)
        {
            return cashDiff * ecashDiff < 0 ? Money.R(Math.Sign(ecashDiff) * Math.Min(Math.Abs(cashDiff), Math.Abs(ecashDiff))) : 0;
        }

        /// <summary>بند الرصيد في البضاعة بالقيمة (فيه الصنف «رصيد / وحدات»)، أو 0.</summary>
        internal static int FindECashGroup()
        {
            return Convert.ToInt32(Db.Scalar("SELECT g.Id FROM ValueGroups g WHERE g.Active=1 AND (g.Name LIKE '%رصيد%' OR EXISTS (SELECT 1 FROM ValueGroupItems i JOIN Products p ON p.Id=i.ProductId " +
                                             "WHERE i.ValueGroupId=g.Id AND p.Name LIKE '%رصيد%')) ORDER BY g.Id LIMIT 1") ?? 0);
        }

        /// <summary>المفروض من الرصيد: من المعدود آخر مرة، وفي أول مرة من قيمة البند المكتوبة. last: آخر عدّ (دون المستبدَل).</summary>
        static void PrepareECash(Plan p, DataRow last)
        {
            int g = FindECashGroup();
            if (g == 0) return;
            string now = Now;
            var st = ValueGoods.StateAt(g, now, p.ECashRef, p.ReplaceId);
            var all = ValueGoods.Flows(g, st.Cur, "", now);
            double Syp(double v) => Money.R(ValueGoods.ToSyp(v, st.Cur, p.Rate));
            p.ECashInMark = Syp(all.Purchases - all.PurchaseReturns); p.ECashOutMark = Syp(all.OutCost);
            if (last != null && !(last["ECash"] is DBNull) && Db.D(last["ECashGroup"]) == g)
            {
                p.BaseECash = Db.D(last["ECash"]);
                p.ECashIn = Money.R(p.ECashInMark - Db.D(last["ECashInMark"])); p.ECashOut = Money.R(p.ECashOutMark - Db.D(last["ECashOutMark"]));
            }
            else if (st.HasValue) { p.BaseECash = Syp(st.LastValue); p.ECashIn = Syp(st.F.NetPurchases); p.ECashOut = Syp(st.F.OutCost); }
            else return;     // لم تُكتب قيمة البند قط: لا بداية للمقارنة
            p.ECashGroup = g;
        }

        /// <summary>هل دخل هذا العدّ في لقطة رأس مال أو إقفال بعده؟ عندها لا يتغيّر رصيده.</summary>
        static bool InSnapshot(DataRow d) { return Db.Scalar("SELECT 1 FROM CapitalSnapshots WHERE IFNULL(Void,0)=0 AND At>=@p0", Convert.ToString(d["At"])) != null; }

        static void Replaces(Plan p, DataRow d, string reason)
        {
            p.ReplaceId = Convert.ToInt64(d["Id"]); p.ReplaceReason = reason; p.Prefill = EntryOf(d);
            p.ECashRef = (long)Db.D(d["ECashRef"]); p.OldConv = Db.D(d["Conv"]); p.OldSham = Db.D(d["ShamSyp"]); p.OldSyr = Db.D(d["SyrSyp"]);
            p.ECashLocked = p.ECashRef != 0 && InSnapshot(d);
        }

        public static bool SafeUsed { get { return Db.Scalar("SELECT 1 FROM SafeMoves WHERE Void=0 LIMIT 1") != null; } }

        static double HoursSince(string at)
        {
            DateTime d;
            return DateTime.TryParseExact(at, "yyyy-MM-dd HH:mm:ss", Inv, DateTimeStyles.None, out d) ? (Clock.Now - d).TotalHours : double.MaxValue;
        }

        /// <summary>
        /// المفروض بالدرج الآن. shiftStart: بداية الوردية التي تُغلق ("" للعرض فقط)؛ إن سُجّل لها عدّ قبل قليل
        /// (التسليم فشل فأُعيد الإغلاق) يُستبدل ولا يُكرَّر.
        /// </summary>
        public static Plan Prepare(string machine = "", string shiftStart = "")
        {
            var p = new Plan { Machine = machine ?? "", ShiftStart = shiftStart ?? "", Rate = Db.Rate, Marks = Capital.CashBreakdown("") };
            DataRow last = Last();
            if (last != null && p.ShiftStart != "" && last["MorningAt"] is DBNull && Convert.ToString(last["ShiftStart"]) == p.ShiftStart &&
                Convert.ToString(last["Machine"]) == p.Machine && HoursSince(Convert.ToString(last["At"])) < RetryHours)
            {
                Replaces(p, last, "أُعيد إغلاق الوردية");
                last = Last(p.ReplaceId);
            }
            if (last != null)
            {
                bool morning = !(last["MorningAt"] is DBNull);
                p.BaseKind = morning ? "morning" : "count";
                p.BaseAt = Convert.ToString(last[morning ? "MorningAt" : "At"]);
                p.BaseSyp = Db.D(last[morning ? "MorningSyp" : "LeftSyp"]);
                p.BaseUsd = Db.D(last[morning ? "MorningUsd" : "LeftUsd"]);
                p.BaseRate = Db.D(last[morning ? "MorningRate" : "Rate"]);
                p.Flow = p.Marks.Minus(CashParts.Parse(Convert.ToString(last["Marks"])));
                p.MoveMark = Convert.ToInt64(last["MoveMark"]);
            }
            else
            {
                DataRow s = Capital.LatestSnapshot();
                if (s != null)
                {
                    p.BaseKind = "snapshot";
                    p.BaseAt = Convert.ToString(s["At"]);
                    p.BaseSyp = Db.D(s["CashSyp"]); p.BaseUsd = Db.D(s["CashUsd"]); p.BaseRate = Db.D(s["Rate"]);
                    p.Flow = Capital.CashBreakdown(p.BaseAt, s["ExpMark"] is DBNull ? (long?)null : Convert.ToInt64(s["ExpMark"])).Minus(new CashParts());
                }
            }
            DataRow m = Db.Query("SELECT IFNULL(SUM(Syp),0) AS S, IFNULL(SUM(Usd),0) AS U FROM SafeMoves WHERE Void=0 AND DayId IS NULL AND Kind IN ('to_safe','from_safe') AND Id>@p0", p.MoveMark).Rows[0];
            p.MoveSyp = -Money.R(Db.D(m["S"])); p.MoveUsd = -Money.R(Db.D(m["U"]));
            Safe(out p.SafeSyp, out p.SafeUsd, p.ReplaceId);
            PrepareECash(p, last);
            p.First = last == null && Db.Scalar("SELECT 1 FROM SafeMoves WHERE Void=0 AND IFNULL(DayId,0)<>@p0 LIMIT 1", p.ReplaceId == 0 ? -1 : p.ReplaceId) == null;
            return p;
        }

        static Entry EntryOf(DataRow d)
        {
            return new Entry
            {
                CountSyp = Db.D(d["CountSyp"]), CountUsd = Db.D(d["CountUsd"]), ToSafeSyp = Db.D(d["ToSafeSyp"]), ToSafeUsd = Db.D(d["ToSafeUsd"]),
                StartSyp = Db.D(d["StartSyp"]), StartUsd = Db.D(d["StartUsd"]), Note = Convert.ToString(d["Note"]),
                ShamSyp = Db.D(d["ShamSyp"]), SyrSyp = Db.D(d["SyrSyp"])
            };
        }

        /// <summary>لتصحيح آخر عدّ كُتب خطأً: المفروض كما كان لحظتها، والمكتوب معبّأ. يرمي خطأ إن لم يعد التصحيح ممكناً.</summary>
        public static Plan ForCorrection()
        {
            DataRow d = Last();
            if (d == null) throw new InvalidOperationException("لا يوجد عدّ لتصحيحه.");
            if (!(d["MorningAt"] is DBNull)) throw new InvalidOperationException("تأكّد افتتاح الصندوق بعد هذا العدّ، فالحساب صار من مبلغ الصباح.");
            Plan p = FromRow(d);
            p.Machine = Convert.ToString(d["Machine"]); p.ShiftStart = Convert.ToString(d["ShiftStart"]); p.At = Convert.ToString(d["At"]);
            p.MoveMark = Convert.ToInt64(d["MoveMark"]); p.Marks = CashParts.Parse(Convert.ToString(d["Marks"])); p.First = Db.D(d["First"]) == 1;
            p.ECashInMark = Db.D(d["ECashInMark"]); p.ECashOutMark = Db.D(d["ECashOutMark"]);
            Replaces(p, d, "تصحيح العدّ");
            Safe(out p.SafeSyp, out p.SafeUsd, p.ReplaceId);
            return p;
        }

        // ---------------- الكتابة ----------------
        static void CheckAmounts(double syp, double usd, double rate)
        {
            if (syp < 0 || usd < 0) throw new InvalidOperationException("المبلغ لا يكون سالباً.");
            if (Money.TooBig(syp)) throw new InvalidOperationException(Money.TooBigText(syp));
            if (Money.TooBig(usd * rate)) throw new InvalidOperationException(Money.TooBigText(usd * rate));
        }

        /// <summary>أخطاء ما كُتب، أو "" إن كان سليماً.</summary>
        public static string Check(Plan p, Entry e)
        {
            try
            {
                CheckAmounts(e.CountSyp, e.CountUsd, p.Rate);
                CheckAmounts(e.ToSafeSyp, e.ToSafeUsd, p.Rate);
                CheckAmounts(e.StartSyp, e.StartUsd, p.Rate);
                CheckAmounts(e.ShamSyp, 0, p.Rate);
                CheckAmounts(e.SyrSyp, 0, p.Rate);
            }
            catch (InvalidOperationException ex) { return ex.Message; }
            if (e.ToSafeSyp > e.CountSyp + Money.Eps) return "تنقل إلى الخزنة ليرات أكثر من الموجود بالدرج.";
            if (e.ToSafeUsd > e.CountUsd + Money.Eps) return "تنقل إلى الخزنة دولارات أكثر من الموجود بالدرج.";
            return "";
        }

        /// <summary>
        /// يحفظ العدّ ونقله إلى الخزنة وقيمة الرصيد في معاملة واحدة، ويلغي العدّ الذي يحلّ محله. يعيد رقم العدّ.
        /// الرصيد المعدود يُكتب قيمةً لبنده كأي تقدير، وفرقه عن المتوقع يدخل في ربح الفترة، إلا ما كان تحويلاً من النقد (Conv).
        /// </summary>
        public static long Save(Plan p, Entry e)
        {
            string err = Check(p, e);
            if (err != "") throw new InvalidOperationException(err);
            string now = Now, at = p.At ?? now;
            object user = Session.User?.Id;
            long id;
            if (p.ECashLocked) { e.ShamSyp = p.OldSham; e.SyrSyp = p.OldSyr; }
            if (!p.HasECash) e.ShamSyp = e.SyrSyp = 0;
            double conv = p.ECashLocked ? p.OldConv : 0, value = 0, ecashDiff = 0;
            ValueGoods.State st = null;
            bool opening = false;
            if (p.HasECash && !p.ECashLocked)
            {
                st = ValueGoods.StateAt(p.ECashGroup, at, p.ECashRef, p.ReplaceId);
                opening = ValueGoods.NextIsOpening(st);
                value = ValueGoods.Exchange(e.ECash, "SYP", st.Cur, p.Rate);
                // book: الفرق عن قيمة البند الآن. يختلف عن فرق اليوم إن كُتبت قيمة للبند بين العدّين (مثلاً عند الإقفال): لا يُحوَّل ما دخل فيها من قبل
                double book = opening ? 0 : Money.R(ValueGoods.ToSyp(value - st.Expected, st.Cur, p.Rate)), day = p.Converted(e);
                conv = book * day > 0 ? Money.R(Math.Sign(day) * Math.Min(Math.Abs(day), Math.Abs(book))) : 0;
                ecashDiff = Money.R(book - conv);
            }
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                var tag = Audit.Tag(c, tx, p.ReplaceReason ?? "عدّ الصندوق", false);
                if (p.ReplaceId != 0)
                {
                    Db.ExecTx(c, tx, "UPDATE CashDays SET Void=1, VoidReason=@p1, VoidAt=@p2, VoidBy=@p3 WHERE Id=@p0", p.ReplaceId, p.ReplaceReason, now, user);
                    Db.ExecTx(c, tx, "UPDATE SafeMoves SET Void=1 WHERE DayId=@p0", p.ReplaceId);
                    if (p.ECashRef != 0 && !p.ECashLocked) Db.ExecTx(c, tx, "UPDATE ValueCounts SET Void=1, VoidReason=@p1, VoidAt=@p2, VoidBy=@p3 WHERE Id=@p0 AND Void=0", p.ECashRef, p.ReplaceReason, now, user);
                }
                object ecashRef = p.ECashLocked ? (object)p.ECashRef : null;
                if (st != null)
                {
                    Db.ExecTx(c, tx, "INSERT INTO ValueCounts(ValueGroupId,Kind,At,Value,Expected,Rate,DiffSyp,Note,UserId,Void) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,0)",
                              st.Id, opening ? ValueGoods.Opening : ValueGoods.Count, at, value, st.HasValue ? (object)Math.Round(st.Expected + ValueGoods.Exchange(conv, "SYP", st.Cur, p.Rate), 4) : null, p.Rate, ecashDiff, "مع عدّ الصندوق", user);
                    ecashRef = Db.LastId(c, tx);
                }
                // النقل بعد هذه العلامة يُحسب على اليوم التالي. التصحيح يحفظ العلامة القديمة: ما نُقل بعد العدّ الأصلي يبقى محسوباً بعده
                long mark = p.At != null ? p.MoveMark : Convert.ToInt64(Db.ScalarTx(c, tx, "SELECT IFNULL(MAX(Id),0) FROM SafeMoves"));
                Db.ExecTx(c, tx, "INSERT INTO CashDays(Machine,ShiftStart,At,BaseKind,BaseAt,BaseSyp,BaseUsd,BaseRate,Rate,Flow,MoveSyp,MoveUsd,StartSyp,StartUsd,First,Expected," +
                                 "CountSyp,CountUsd,Diff,ToSafeSyp,ToSafeUsd,LeftSyp,LeftUsd,Marks,MoveMark,Note,UserId,ShamSyp,SyrSyp,ECash," +
                                 "BaseECash,ECashIn,ECashOut,ECashInMark,ECashOutMark,ECashGroup,ECashRef,Conv,Void) " +
                                 "VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11,@p12,@p13,@p14,@p15,@p16,@p17,@p18,@p19,@p20,@p21,@p22,@p23,@p24,@p25,@p26," +
                                 "@p27,@p28,@p29,@p30,@p31,@p32,@p33,@p34,@p35,@p36,@p37,0)",
                          p.Machine, p.ShiftStart, at, p.BaseKind, p.BaseAt, p.BaseSyp, p.BaseUsd, p.BaseRate, p.Rate, p.Flow.Text, p.MoveSyp, p.MoveUsd, e.StartSyp, e.StartUsd, p.First ? 1 : 0,
                          p.HasBase ? (object)p.Expected(e) : null, Money.R(e.CountSyp), Money.R(e.CountUsd), p.HasBase ? (object)p.Diff(e) : null, Money.R(e.ToSafeSyp), Money.R(e.ToSafeUsd),
                          Money.R(e.CountSyp - e.ToSafeSyp), Money.R(e.CountUsd - e.ToSafeUsd), p.Marks.Text, mark, e.Note ?? "", user,
                          Money.R(e.ShamSyp), Money.R(e.SyrSyp), p.HasECash ? (object)e.ECash : null,
                          p.HasECash ? (object)p.BaseECash : null, p.ECashIn, p.ECashOut, p.ECashInMark, p.ECashOutMark, p.HasECash ? (object)p.ECashGroup : null, ecashRef, conv);
                id = Db.LastId(c, tx);
                if (e.StartSyp != 0 || e.StartUsd != 0) Move(c, tx, at, Start, e.StartSyp, e.StartUsd, p.Rate, id, "الموجود بالخزنة عند أول عدّ", user);
                if (e.ToSafeSyp != 0 || e.ToSafeUsd != 0) Move(c, tx, at, ToSafe, e.ToSafeSyp, e.ToSafeUsd, p.Rate, id, "مع عدّ الصندوق", user);
                tag.Close();
                tx.Commit();
            }
            return id;
        }

        static void Move(SQLiteConnection c, SQLiteTransaction tx, string at, string kind, double syp, double usd, double rate, object day, string note, object user)
        {
            Db.ExecTx(c, tx, "INSERT INTO SafeMoves(At,Kind,Syp,Usd,Rate,DayId,Note,UserId,Void) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,0)", at, kind, Money.R(syp), Money.R(usd), rate, day, note ?? "", user);
        }

        static void SingleMove(string op, string kind, double syp, double usd, string note)
        {
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                var tag = Audit.Tag(c, tx, op, false);
                Move(c, tx, Now, kind, syp, usd, Db.Rate, null, note, Session.User?.Id);
                Audit.EventTx(c, tx, op, Fmt(Math.Abs(syp), Math.Abs(usd)) + (string.IsNullOrEmpty(note) ? "" : " — " + note), "SafeMoves");
                tag.Close();
                tx.Commit();
            }
        }

        /// <summary>نقل خلال النهار بين الدرج والخزنة (مثلاً أُخذ من الخزنة لدفع فاتورة).</summary>
        public static void Transfer(bool fromSafe, double syp, double usd, string note)
        {
            CheckAmounts(syp, usd, Db.Rate);
            if (Money.Zero(syp) && Money.Zero(usd)) throw new InvalidOperationException("اكتب المبلغ بالليرة أو بالدولار.");
            if (fromSafe)
            {
                double s, u;
                Safe(out s, out u);
                if (syp > s + Money.Eps || usd > u + Money.Eps) throw new InvalidOperationException("المسجّل بالخزنة " + Fmt(s, u) + " فقط. إن كان فيها أكثر فعلاً، اكتب المعدود من زر (عدّ الخزنة).");
                SingleMove("نقل من الخزنة إلى الدرج", FromSafe, -syp, -usd, note);
            }
            else SingleMove("نقل من الدرج إلى الخزنة", ToSafe, syp, usd, note);
        }

        /// <summary>يكتب المعدود بالخزنة: يُسجَّل الفرق عن المسجّل. يعيد الفرق بكل عملة.</summary>
        public static void CountSafe(double syp, double usd, string note, out double dSyp, out double dUsd)
        {
            CheckAmounts(syp, usd, Db.Rate);
            double s, u;
            Safe(out s, out u);
            dSyp = Money.R(syp - s); dUsd = Money.R(usd - u);
            if (dSyp != 0 || dUsd != 0) SingleMove("عدّ الخزنة", Fix, dSyp, dUsd, note);
            else Audit.Event("عدّ الخزنة", "مطابق: " + Fmt(syp, usd), "SafeMoves");
        }

        // ---------------- افتتاح الصباح ----------------
        /// <summary>سبب عدم إمكان تأكيد الافتتاح الآن، أو "" إن كان ممكناً.</summary>
        public static string OpeningBlock()
        {
            DataRow d = Last();
            if (d == null) return "لا يوجد عدّ بعد. يبدأ الافتتاح بعد أول عدّ مع إغلاق الوردية.";
            if (!(d["MorningAt"] is DBNull)) return "تأكّد افتتاح الصندوق في " + ValueGoods.When(Convert.ToString(d["MorningAt"])) + ".";
            Plan p = Prepare();
            if (!p.Flow.Empty || p.MoveSyp != 0 || p.MoveUsd != 0) return "دخل أو خرج مال بعد آخر عدّ، فالفرق يظهر عند عدّ آخر النهار.";
            return "";
        }

        /// <summary>عند فتح البرنامج: هل يُسأل عن الافتتاح؟ (ليس بعد دقائق من العدّ نفسه)</summary>
        public static bool NeedsOpening()
        {
            DataRow d = Last();
            return d != null && d["MorningAt"] is DBNull && HoursSince(Convert.ToString(d["At"])) >= RetryHours && OpeningBlock() == "";
        }

        /// <summary>يسجّل ما وُجد بالدرج صباحاً: منه يبدأ حساب اليوم. الفرق عن المتروك ليلاً يُحفظ وحده.</summary>
        public static void SaveOpening(double syp, double usd)
        {
            string block = OpeningBlock();
            if (block != "") throw new InvalidOperationException(block);
            double rate = Db.Rate;
            CheckAmounts(syp, usd, rate);
            DataRow d = Last();
            double diff = Money.R(syp - Db.D(d["LeftSyp"]) + (usd - Db.D(d["LeftUsd"])) * rate);
            using (Audit.Scope("افتتاح الصندوق"))
            {
                Db.Exec("UPDATE CashDays SET MorningAt=@p1, MorningSyp=@p2, MorningUsd=@p3, MorningRate=@p4, MorningDiff=@p5, MorningBy=@p6 WHERE Id=@p0",
                        Convert.ToInt64(d["Id"]), Now, Money.R(syp), Money.R(usd), rate, diff, Session.User?.Id);
                Audit.Event("افتتاح الصندوق", "بالدرج: " + Fmt(syp, usd) + (Money.Zero(diff) ? "، مطابق" : "، " + DiffText(diff) + " عن المتروك ليلاً"), "CashDays", Convert.ToInt64(d["Id"]));
            }
        }

        // ---------------- الوردية والتنبيه ----------------
        /// <summary>مجموع فروقات العدّ في هذه الوردية (لسجل الورديات)، أو null إن لم يُعدّ الصندوق فيها.</summary>
        public static double? ShiftDiff(string machine, string shiftStart)
        {
            object v = string.IsNullOrEmpty(shiftStart) ? null : Db.Scalar("SELECT SUM(Diff) FROM CashDays WHERE Void=0 AND Machine=@p0 AND ShiftStart=@p1", machine, shiftStart);
            return v == null || v is DBNull ? (double?)null : Money.R(Db.D(v));
        }

        /// <summary>بعد تصحيح العدّ: يعدّل المعدود في سجل الورديات بالفرق الجديد.</summary>
        public static void SyncShift(string machine, string shiftStart)
        {
            double? d = ShiftDiff(machine, shiftStart);
            if (d.HasValue) Db.Exec("UPDATE Shifts SET CashCounted=ROUND(IFNULL(CashExpected,0)+@p2,2) WHERE Machine=@p0 AND StartAt=@p1", machine, shiftStart, d.Value);
        }

        /// <summary>تنبيه الشاشة الرئيسية ("" إن لا شيء): مضى يوم أو أكثر بلا عدّ.</summary>
        public static string Alert()
        {
            DataRow d = Last();
            if (d == null) return "";
            int days = (int)(HoursSince(Convert.ToString(d["At"])) / 24);
            return days >= 1 && HoursSince(Convert.ToString(d["At"])) > 30 ? "الصندوق لم يُعَدّ منذ " + (days == 1 ? "أمس" : days == 2 ? "يومين" : days + " أيام") : "";
        }

        // ---------------- الجداول للعرض ----------------
        /// <summary>أيام الصندوق، الأحدث أولاً. السطر الأول (Id = 0) الجاري الآن إن وُجدت نقطة بداية.</summary>
        public static DataTable Days(bool live)
        {
            var t = new DataTable();
            t.Columns.Add("Id", typeof(long));
            foreach (var c in new[] { "From", "To" }) t.Columns.Add(c, typeof(string));
            foreach (var c in new[] { "Opening", "Sales", "Debt", "CustPay", "Out", "Exp", "Other", "Safe", "ECash0", "Expected" }) t.Columns.Add(c, typeof(double));
            foreach (var c in new[] { "CountSyp", "CountUsd", "ShamSyp", "SyrSyp", "Diff" }) t.Columns.Add(c, typeof(double));
            foreach (var c in new[] { "ToSafe", "Morning", "Note" }) t.Columns.Add(c, typeof(string));
            void Row(long id, Plan p, Entry e, string to, DataRow d)
            {
                double safe = Money.R(p.Moved - (e == null ? 0 : e.StartSyp + e.StartUsd * p.Rate));
                var r = t.NewRow();
                r["Id"] = id; r["From"] = p.HasBase ? p.BaseAt.Substring(0, 16) : ""; r["To"] = to;
                r["Sales"] = p.Flow.Sales; r["Debt"] = p.Flow.Debt; r["CustPay"] = p.Flow.CustPay; r["Out"] = Money.R(p.Flow.Purchases + p.Flow.SupPay); r["Exp"] = p.Flow.Expenses;
                r["Other"] = Money.R(p.Flow.RefundIn - p.Flow.RefundOut + p.Flow.Partners + p.Flow.Assets + p.Fx);
                r["Safe"] = safe; r["ECash0"] = Money.R(p.ECashIn - p.ECashOut);
                if (p.HasBase) { r["Opening"] = p.Opening; r["Expected"] = p.Expected(e); }
                if (e != null)
                {
                    r["CountSyp"] = e.CountSyp; r["CountUsd"] = e.CountUsd;
                    if (p.HasECash) { r["ShamSyp"] = e.ShamSyp; r["SyrSyp"] = e.SyrSyp; }
                    if (p.HasBase) r["Diff"] = p.Diff(e);
                    r["ToSafe"] = e.ToSafeSyp == 0 && e.ToSafeUsd == 0 ? "" : e.ToSafeUsd == 0 ? Money.F(e.ToSafeSyp) + " ل.س" : e.ToSafeSyp == 0 ? ValueGoods.M(e.ToSafeUsd, "USD") : Fmt(e.ToSafeSyp, e.ToSafeUsd);
                    r["Morning"] = d["MorningAt"] is DBNull ? "" : Money.Zero(Db.D(d["MorningDiff"])) ? "✔ مطابق" : DiffText(Db.D(d["MorningDiff"]));
                    r["Note"] = e.Note;
                }
                t.Rows.Add(r);
            }
            if (live)
            {
                Plan now = Prepare();
                if (now.HasBase) Row(0, now, null, "الآن", null);
            }
            foreach (DataRow d in Db.Query("SELECT * FROM CashDays WHERE Void=0 ORDER BY Id DESC").Rows)
                Row(Convert.ToInt64(d["Id"]), FromRow(d), EntryOf(d), Convert.ToString(d["At"]).Substring(0, 16), d);
            return t;
        }

        static Plan FromRow(DataRow d)
        {
            return new Plan
            {
                BaseKind = Convert.ToString(d["BaseKind"]), BaseAt = Convert.ToString(d["BaseAt"]), BaseSyp = Db.D(d["BaseSyp"]), BaseUsd = Db.D(d["BaseUsd"]), BaseRate = Db.D(d["BaseRate"]),
                Rate = Db.D(d["Rate"]), MoveSyp = Db.D(d["MoveSyp"]), MoveUsd = Db.D(d["MoveUsd"]), Flow = CashParts.Parse(Convert.ToString(d["Flow"])),
                ECashGroup = d["ECash"] is DBNull ? 0 : Convert.ToInt32(d["ECashGroup"]), BaseECash = Db.D(d["BaseECash"]), ECashIn = Db.D(d["ECashIn"]), ECashOut = Db.D(d["ECashOut"])
            };
        }

        /// <summary>حركات الخزنة، الأحدث أولاً، مع الرصيد بعد كل حركة بكل عملة.</summary>
        public static DataTable SafeHistory()
        {
            var t = new DataTable();
            foreach (var c in new[] { "At", "Kind" }) t.Columns.Add(c, typeof(string));
            foreach (var c in new[] { "Syp", "Usd", "BalSyp", "BalUsd" }) t.Columns.Add(c, typeof(double));
            foreach (var c in new[] { "Note", "User" }) t.Columns.Add(c, typeof(string));
            double s = 0, u = 0;
            var rows = new List<object[]>();
            // حسب الوقت لا الرقم: التصحيح يعيد كتابة نقل العدّ برقم أحدث وبوقته الأصلي
            foreach (DataRow r in Db.Query("SELECT m.At, m.Kind, m.Syp, m.Usd, IFNULL(m.Note,'') AS Note, IFNULL(us.Name,'') AS U FROM SafeMoves m LEFT JOIN Users us ON us.Id=m.UserId WHERE m.Void=0 ORDER BY m.At, m.Id").Rows)
            {
                double a = Db.D(r["Syp"]), b = Db.D(r["Usd"]);
                s = Money.R(s + a); u = Money.R(u + b);
                string k = Convert.ToString(r["Kind"]);
                rows.Add(new object[] { Convert.ToString(r["At"]).Substring(0, 16),
                    k == ToSafe ? "دخل من الدرج" : k == FromSafe ? "خرج إلى الدرج" : k == Start ? "موجود من قبل" : a + b * Db.Rate < 0 ? "نقص عند العدّ" : "زيادة عند العدّ",
                    Math.Abs(a), Math.Abs(b), s, u, r["Note"], r["U"] });
            }
            for (int i = rows.Count - 1; i >= 0; i--) t.Rows.Add(rows[i]);
            return t;
        }

        // ---------------- الصياغة ----------------
        /// <summary>المبلغ بعملتيه: "35,000 ل.س و 600 $".</summary>
        public static string Fmt(double syp, double usd) { return Money.F(syp) + " ل.س و " + ValueGoods.M(usd, "USD"); }

        /// <summary>المكتوب في العدّ بالكلام: الدرج، ورصيد شام كاش وسيريتل كاش.</summary>
        public static string Describe(Plan p, Entry e)
        {
            return "بالدرج: " + Fmt(e.CountSyp, e.CountUsd) + (p.HasECash ? "، شام كاش: " + Money.F(e.ShamSyp) + " ل.س، سيريتل كاش: " + Money.F(e.SyrSyp) + " ل.س" : "");
        }

        /// <summary>آخر رصيد معدود بشام كاش وسيريتل كاش للعرض، أو "" إن لم يُعدّ بعد.</summary>
        public static string Wallets(DataRow d)
        {
            if (d == null || d["ECash"] is DBNull) return "";
            return "شام كاش " + Money.F(Db.D(d["ShamSyp"])) + " ل.س، سيريتل كاش " + Money.F(Db.D(d["SyrSyp"])) + " ل.س";
        }

        /// <summary>"زيادة 500 ل.س" أو "نقص 500 ل.س" (إشارة السالب تنقلب بجانب العربي).</summary>
        public static string DiffText(double d) { return Money.Zero(d) ? "مطابق" : (d > 0 ? "زيادة " : "نقص ") + Money.F(Math.Abs(d)) + " ل.س"; }
    }
}
