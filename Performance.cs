using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;

namespace ShopManager
{
    public enum PerfKind { Day, Week, Month, Custom }

    /// <summary>
    /// يوم العمل: يبدأ الساعة 5 فجراً (المفتاح report_day_cutoff) وينتهي قبلها في اليوم التالي،
    /// فبيع الساعة 00:20 يُحسب لليوم السابق ولا تنقسم الوردية المسائية على يومين.
    /// الأسبوع من الأحد إلى السبت، والشهر ميلادي.
    /// </summary>
    public static class BizDay
    {
        public const string KeyCutoff = "report_day_cutoff";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static readonly string[] WeekdayNames = { "الأحد", "الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت" };
        static readonly string[] MonthNames = { "كانون الثاني", "شباط", "آذار", "نيسان", "أيار", "حزيران", "تموز", "آب", "أيلول", "تشرين الأول", "تشرين الثاني", "كانون الأول" };

        /// <summary>ساعة بداية يوم العمل (بين 00:00 و11:59)، الافتراضي 05:00.</summary>
        public static TimeSpan Cutoff
        {
            get
            {
                TimeSpan t;
                return DailyBalances.TryParseTime(Db.Get(KeyCutoff, "05:00"), out t) && t < TimeSpan.FromHours(12) ? t : TimeSpan.FromHours(5);
            }
        }

        /// <summary>تاريخ يوم العمل الذي تقع فيه لحظة ما.</summary>
        public static DateTime DateOf(DateTime at, TimeSpan cutoff) { return (at - cutoff).Date; }

        /// <summary>أحد الأسبوع الذي يقع فيه اليوم.</summary>
        public static DateTime WeekStart(DateTime day) { return day.Date.AddDays(-(int)day.DayOfWeek); }

        /// <summary>معدِّل SQLite يحوّل وقت الحركة إلى يوم العمل: date(Date, ...) و strftime('%w', Date, ...).</summary>
        public static string SqlModifier(TimeSpan cutoff) { return "-" + ((int)cutoff.TotalMinutes).ToString(Inv) + " minutes"; }

        public static string Stamp(DateTime d) { return d.ToString("yyyy-MM-dd HH:mm:ss", Inv); }

        /// <summary>تاريخ للعرض بجانب نص عربي: محاط بـ LRM كي لا تنقلب أجزاؤه.</summary>
        public static string Show(DateTime d) { return "‎" + d.ToString("d/M/yyyy", Inv) + "‎"; }

        public static string MonthName(DateTime d) { return MonthNames[d.Month - 1] + " " + d.Year.ToString(Inv); }

        /// <summary>«يوم واحد»، «يومان»، «9 أيام»، «12 يوماً».</summary>
        public static string DaysText(int n)
        {
            if (n == 1) return "يوم واحد";
            if (n == 2) return "يومان";
            return n.ToString(Inv) + (n <= 10 ? " أيام" : " يوماً");
        }

        /// <summary>اسم الساعة بالعربي: 20 ← «8-9 مساءً»، 0 ← «12-1 ليلاً».</summary>
        public static string HourLabel(int h)
        {
            int a = h % 12 == 0 ? 12 : h % 12, b = (h + 1) % 12 == 0 ? 12 : (h + 1) % 12;
            string part = h < 5 ? "ليلاً" : h < 12 ? "صباحاً" : h < 14 ? "ظهراً" : h < 17 ? "عصراً" : "مساءً";
            return a.ToString(Inv) + "-" + b.ToString(Inv) + " " + part;
        }

        /// <summary>اسم مختصر لعناوين الأعمدة: 20 ← «8-9م»، 9 ← «9-10ص». twoLines يضع ص/م في سطر ثانٍ (أعمدة ضيقة).</summary>
        public static string HourShort(int h, bool twoLines = false)
        {
            int a = h % 12 == 0 ? 12 : h % 12, b = (h + 1) % 12 == 0 ? 12 : (h + 1) % 12;
            return a.ToString(Inv) + "-" + b.ToString(Inv) + (twoLines ? "\n" : "") + (h < 12 ? "ص" : "م");
        }
    }

    /// <summary>فترة تقرير: أيام عمل من First إلى Last (شاملة)، وتتحوّل إلى أوقات من/إلى بحسب ساعة بداية اليوم.</summary>
    public sealed class PerfPeriod
    {
        public PerfKind Kind;
        public DateTime First, Last;
        public TimeSpan Cutoff;

        /// <summary>الحدود للاستعلام: Date &gt;= From AND Date &lt; To (نصوص بتوقيت البرنامج، فيُستعمل فهرس التاريخ).</summary>
        public string From { get { return BizDay.Stamp(First + Cutoff); } }
        public string To { get { return BizDay.Stamp(Last.AddDays(1) + Cutoff); } }
        public int Days { get { return (int)(Last - First).TotalDays + 1; } }

        public static PerfPeriod Of(PerfKind kind, DateTime anchor, TimeSpan cutoff, DateTime? customLast = null)
        {
            DateTime a = anchor.Date, first, last;
            switch (kind)
            {
                case PerfKind.Week: first = BizDay.WeekStart(a); last = first.AddDays(6); break;
                case PerfKind.Month: first = new DateTime(a.Year, a.Month, 1); last = first.AddMonths(1).AddDays(-1); break;
                case PerfKind.Custom:
                    first = a; last = (customLast ?? a).Date;
                    if (last < first) { var t = first; first = last; last = t; }
                    break;
                default: first = last = a; break;
            }
            return new PerfPeriod { Kind = kind, First = first, Last = last, Cutoff = cutoff };
        }

        /// <summary>الفترة السابقة (-1) أو التالية (+1) من النوع نفسه.</summary>
        public PerfPeriod Step(int dir)
        {
            switch (Kind)
            {
                case PerfKind.Week: return Of(Kind, First.AddDays(7 * dir), Cutoff);
                case PerfKind.Month: return Of(Kind, First.AddMonths(dir), Cutoff);
                case PerfKind.Custom: return Of(Kind, First.AddDays(Days * dir), Cutoff, Last.AddDays(Days * dir));
                default: return Of(Kind, First.AddDays(dir), Cutoff);
            }
        }

        public string Title
        {
            get
            {
                switch (Kind)
                {
                    case PerfKind.Day: return "يوم " + BizDay.WeekdayNames[(int)First.DayOfWeek] + " " + BizDay.Show(First);
                    case PerfKind.Week: return "أسبوع: الأحد " + BizDay.Show(First) + " ← السبت " + BizDay.Show(Last);
                    case PerfKind.Month: return "شهر " + BizDay.MonthName(First);
                    default: return "من " + BizDay.WeekdayNames[(int)First.DayOfWeek] + " " + BizDay.Show(First) + " إلى " + BizDay.WeekdayNames[(int)Last.DayOfWeek] + " " + BizDay.Show(Last) + " (" + BizDay.DaysText(Days) + ")";
                }
            }
        }

        /// <summary>شرح الحدود بالساعة، مثل: «من الساعة 5:00 يوم 2/12/2026 حتى 4:59 يوم 3/12/2026».</summary>
        public string Bounds
        {
            get
            {
                DateTime start = First + Cutoff, end = Last.AddDays(1) + Cutoff - TimeSpan.FromMinutes(1);
                return "من الساعة " + start.ToString("H:mm", CultureInfo.InvariantCulture) + " يوم " + BizDay.Show(start) +
                       " حتى " + end.ToString("H:mm", CultureInfo.InvariantCulture) + " يوم " + BizDay.Show(end);
            }
        }
    }

    /// <summary>أرقام مستخدم واحد في الفترة. المستخدم 0 = فواتير قديمة قبل إضافة المستخدمين.</summary>
    public sealed class PerfUser
    {
        public int Id;
        public string Name;
        public long Invoices, Returns, GiftLines;
        public double Net, Cash, Credit, Discount, CustPay, RetTotal, RetCost, Cogs, GiftCost, ZeroCostSales;

        /// <summary>صافي المبيعات بعد المرتجعات.</summary>
        public double Revenue { get { return Net - RetTotal; } }
        /// <summary>متوسط الفاتورة (قبل المرتجعات).</summary>
        public double Avg { get { return Invoices > 0 ? Net / Invoices : 0; } }
        /// <summary>مجمل الربح: المبيعات − تكلفتها، بعد المرتجعات وتكلفتها.</summary>
        public double Profit { get { return Revenue - (Cogs - RetCost); } }

        public void Add(PerfUser o)
        {
            Invoices += o.Invoices; Returns += o.Returns; GiftLines += o.GiftLines;
            Net += o.Net; Cash += o.Cash; Credit += o.Credit; Discount += o.Discount; CustPay += o.CustPay;
            RetTotal += o.RetTotal; RetCost += o.RetCost; Cogs += o.Cogs; GiftCost += o.GiftCost; ZeroCostSales += o.ZeroCostSales;
        }
    }

    public sealed class PerfReport
    {
        public PerfPeriod Period;
        public DateTime BuiltAt;
        public List<PerfUser> Users = new List<PerfUser>();
        public PerfUser Total = new PerfUser { Id = -1, Name = "المجموع" };

        // الساعات بحسب ساعة الحائط (0..23): عدد الفواتير ومبلغها (قبل المرتجعات)، وعدد فواتير كل مستخدم
        public readonly long[] HourInv = new long[24];
        public readonly double[] HourNet = new double[24];
        public readonly Dictionary<int, long[]> HourInvByUser = new Dictionary<int, long[]>();

        // الجدول الحراري: [يوم الأسبوع ليوم العمل (0 = الأحد)، الساعة]
        public readonly long[,] HeatInv = new long[7, 24];
        public readonly double[,] HeatNet = new double[7, 24];
        /// <summary>كم مرة يتكرر كل يوم أسبوع في الفترة (شهر فيه 5 جمعات مثلاً).</summary>
        public readonly int[] WeekdayCount = new int[7];

        /// <summary>ساعات اليوم بترتيب يوم العمل: من ساعة البداية (5) حتى 4 فجر اليوم التالي.</summary>
        public IEnumerable<int> HourOrder()
        {
            int s = Period.Cutoff.Hours;
            for (int i = 0; i < 24; i++) yield return (s + i) % 24;
        }

        /// <summary>أزحم الساعات: حسب عدد الفواتير، ثم المبلغ عند التساوي.</summary>
        public List<int> PeakHours(int n)
        {
            return HourOrder().Where(h => HourInv[h] > 0).OrderByDescending(h => HourInv[h]).ThenByDescending(h => HourNet[h]).Take(n).ToList();
        }

        /// <summary>أزحم «ساعة في يوم» في الجدول الحراري.</summary>
        public List<KeyValuePair<int, int>> PeakCells(int n)
        {
            var cells = new List<KeyValuePair<int, int>>();
            for (int d = 0; d < 7; d++)
                for (int h = 0; h < 24; h++)
                    if (HeatInv[d, h] > 0) cells.Add(new KeyValuePair<int, int>(d, h));
            return cells.OrderByDescending(c => HeatInv[c.Key, c.Value]).ThenByDescending(c => HeatNet[c.Key, c.Value]).Take(n).ToList();
        }

        /// <summary>أول وآخر ساعة فيها بيع بترتيب يوم العمل (لعرض الأعمدة المفيدة فقط). null إن لا بيع.</summary>
        public List<int> ActiveHours()
        {
            var order = HourOrder().ToList();
            int first = order.FindIndex(h => HourInv[h] > 0), last = order.FindLastIndex(h => HourInv[h] > 0);
            return first < 0 ? new List<int>() : order.GetRange(first, last - first + 1);
        }
    }

    /// <summary>حساب تقارير الأداء من قاعدة البيانات. للقراءة فقط.</summary>
    public static class Perf
    {
        /// <summary>فواتير بلا مستخدم: قديمة، من قبل إضافة المستخدمين (25/11/2026).</summary>
        public const string UnknownUser = "غير معروف";

        public static PerfReport Build(PerfPeriod p)
        {
            var rep = new PerfReport { Period = p, BuiltAt = Clock.Now };
            string from = p.From, to = p.To, mod = BizDay.SqlModifier(p.Cutoff);
            var users = new Dictionary<int, PerfUser>();
            Func<object, PerfUser> U = o =>
            {
                int id = o == null || o is DBNull ? 0 : Convert.ToInt32(o, CultureInfo.InvariantCulture);
                PerfUser u;
                if (!users.TryGetValue(id, out u)) users[id] = u = new PerfUser { Id = id };
                return u;
            };

            // الفواتير: كل فاتورة لمن أنشأها (Sales.UserId). الفاتورة الملغاة محذوفة أصلاً فلا تُعدّ.
            foreach (DataRow r in Db.Query(
                "SELECT IFNULL(s.UserId,0) AS U, COUNT(*) AS N, IFNULL(SUM(s.Net),0) AS Net, IFNULL(SUM(s.Paid),0) AS Paid, " +
                "IFNULL(SUM(s.Remaining),0) AS Rem, IFNULL(SUM(s.Discount),0) AS Disc " +
                "FROM Sales s WHERE s.Date>=@p0 AND s.Date<@p1 GROUP BY 1", from, to).Rows)
            {
                var u = U(r["U"]);
                u.Invoices = Convert.ToInt64(r["N"]);
                u.Net = Db.D(r["Net"]); u.Cash = Db.D(r["Paid"]); u.Credit = Db.D(r["Rem"]); u.Discount = Db.D(r["Disc"]);
            }

            // تكلفة البضاعة، والهدايا (سعرها 0 فقيمتها تكلفتها)، والمبيعات بلا تكلفة (تضخّم الربح)
            foreach (DataRow r in Db.Query(
                "SELECT IFNULL(s.UserId,0) AS U, IFNULL(SUM(si.Qty*si.UnitCost),0) AS Cogs, " +
                "IFNULL(SUM(CASE WHEN IFNULL(si.UnitCost,0)<=0 AND si.Qty*si.UnitPrice>0 THEN si.Qty*si.UnitPrice ELSE 0 END),0) AS Zero, " +
                "IFNULL(SUM(CASE WHEN IFNULL(si.Gift,0)<>0 THEN 1 ELSE 0 END),0) AS G, " +
                "IFNULL(SUM(CASE WHEN IFNULL(si.Gift,0)<>0 THEN si.Qty*si.UnitCost ELSE 0 END),0) AS GC " +
                "FROM SaleItems si JOIN Sales s ON s.Id=si.SaleId WHERE s.Date>=@p0 AND s.Date<@p1 GROUP BY 1", from, to).Rows)
            {
                var u = U(r["U"]);
                u.Cogs = Db.D(r["Cogs"]); u.ZeroCostSales = Db.D(r["Zero"]);
                u.GiftLines = Convert.ToInt64(r["G"]); u.GiftCost = Db.D(r["GC"]);
            }

            // المرتجعات: في يوم الإرجاع، على البائع الأصلي للفاتورة. مرتجع بلا فاتورة موجودة يُنسب لمن سجّله.
            const string seller = "CASE WHEN sa.Id IS NOT NULL THEN IFNULL(sa.UserId,0) ELSE IFNULL(r.UserId,0) END";
            foreach (DataRow r in Db.Query(
                "SELECT " + seller + " AS U, COUNT(*) AS N, IFNULL(SUM(r.Total),0) AS T " +
                "FROM SaleReturns r LEFT JOIN Sales sa ON sa.Id=r.SaleId WHERE r.Date>=@p0 AND r.Date<@p1 GROUP BY 1", from, to).Rows)
            {
                var u = U(r["U"]);
                u.Returns = Convert.ToInt64(r["N"]); u.RetTotal = Db.D(r["T"]);
            }
            foreach (DataRow r in Db.Query(
                "SELECT " + seller + " AS U, IFNULL(SUM(ri.Qty*ri.UnitCost),0) AS C " +
                "FROM SaleReturnItems ri JOIN SaleReturns r ON r.Id=ri.ReturnId LEFT JOIN Sales sa ON sa.Id=r.SaleId " +
                "WHERE r.Date>=@p0 AND r.Date<@p1 GROUP BY 1", from, to).Rows)
                U(r["U"]).RetCost = Db.D(r["C"]);

            // دفعات الزبائن: لمن استلمها
            foreach (DataRow r in Db.Query(
                "SELECT IFNULL(py.UserId,0) AS U, IFNULL(SUM(py.Amount),0) AS A FROM Payments py " +
                "WHERE py.PartyType='C' AND py.Date>=@p0 AND py.Date<@p1 GROUP BY 1", from, to).Rows)
                U(r["U"]).CustPay = Db.D(r["A"]);

            // الساعات (ساعة الحائط) لكل مستخدم
            foreach (DataRow r in Db.Query(
                "SELECT CAST(strftime('%H', s.Date) AS INTEGER) AS H, IFNULL(s.UserId,0) AS U, COUNT(*) AS N, IFNULL(SUM(s.Net),0) AS Net " +
                "FROM Sales s WHERE s.Date>=@p0 AND s.Date<@p1 GROUP BY 1, 2", from, to).Rows)
            {
                int h = Convert.ToInt32(r["H"], CultureInfo.InvariantCulture);
                if (h < 0 || h > 23) continue;
                long n = Convert.ToInt64(r["N"]);
                rep.HourInv[h] += n;
                rep.HourNet[h] += Db.D(r["Net"]);
                int uid = U(r["U"]).Id;
                long[] arr;
                if (!rep.HourInvByUser.TryGetValue(uid, out arr)) rep.HourInvByUser[uid] = arr = new long[24];
                arr[h] += n;
            }

            // الجدول الحراري: يوم الأسبوع ليوم العمل (بيع 00:30 ليلة السبت يُحسب للجمعة) × ساعة الحائط
            foreach (DataRow r in Db.Query(
                "SELECT CAST(strftime('%w', s.Date, @p2) AS INTEGER) AS W, CAST(strftime('%H', s.Date) AS INTEGER) AS H, COUNT(*) AS N, IFNULL(SUM(s.Net),0) AS Net " +
                "FROM Sales s WHERE s.Date>=@p0 AND s.Date<@p1 GROUP BY 1, 2", from, to, mod).Rows)
            {
                int w = Convert.ToInt32(r["W"], CultureInfo.InvariantCulture), h = Convert.ToInt32(r["H"], CultureInfo.InvariantCulture);
                if (w < 0 || w > 6 || h < 0 || h > 23) continue;
                rep.HeatInv[w, h] += Convert.ToInt64(r["N"]);
                rep.HeatNet[w, h] += Db.D(r["Net"]);
            }
            for (var d = p.First; d <= p.Last; d = d.AddDays(1)) rep.WeekdayCount[(int)d.DayOfWeek]++;

            // الأسماء: المستخدم المحذوف يظهر برقمه
            var names = new Dictionary<int, string>();
            foreach (DataRow r in Db.Query("SELECT Id + 0 AS Id, Name FROM Users").Rows)
                names[Convert.ToInt32(r["Id"], CultureInfo.InvariantCulture)] = Convert.ToString(r["Name"]);
            foreach (var u in users.Values)
            {
                string n;
                u.Name = u.Id == 0 ? UnknownUser : names.TryGetValue(u.Id, out n) ? n : "مستخدم رقم " + u.Id;
                rep.Total.Add(u);
            }
            // الأعلى مبيعاً أولاً، و«غير معروف» آخراً
            rep.Users = users.Values.OrderBy(u => u.Id == 0 ? 1 : 0).ThenByDescending(u => u.Revenue).ThenBy(u => u.Name).ToList();
            return rep;
        }
    }
}
