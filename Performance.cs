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

        public static DateTime Parse(object o)
        {
            DateTime d;
            return DateTime.TryParseExact(Convert.ToString(o), "yyyy-MM-dd HH:mm:ss", Inv, DateTimeStyles.None, out d) ? d : DateTime.MinValue;
        }

        /// <summary>تاريخ للعرض بجانب نص عربي: محاط بـ LRM كي لا تنقلب أجزاؤه.</summary>
        public static string Show(DateTime d) { return "‎" + d.ToString("d/M/yyyy", Inv) + "‎"; }

        /// <summary>يوم/شهر فقط، للجداول.</summary>
        public static string ShowShort(DateTime d) { return "‎" + d.ToString("d/M", Inv) + "‎"; }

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

        /// <summary>نسبة التغيّر للعرض: «+18%» أو «-12%» (محاطة بـ LRM). السابق صفر: «جديد» أو «—».</summary>
        public static string Change(double cur, double prev)
        {
            if (Math.Abs(prev) < 0.5) return Math.Abs(cur) < 0.5 ? "—" : "جديد";
            double p = (cur - prev) / Math.Abs(prev) * 100;
            string s = Math.Abs(p) < 0.5 ? "0%" : (p > 0 ? "+" : "-") + Math.Abs(p).ToString("0", Inv) + "%";
            return "‎" + s + "‎";
        }
    }

    /// <summary>
    /// فترة تقرير: أيام عمل من First إلى Last (شاملة)، وتتحوّل إلى أوقات من/إلى بحسب ساعة بداية اليوم.
    /// CapAt (اختياري) يقصّها عند لحظة: فترة سابقة تُقارن «حتى نفس الوقت» مع فترة لم تنتهِ بعد.
    /// </summary>
    public sealed class PerfPeriod
    {
        public PerfKind Kind;
        public DateTime First, Last;
        public TimeSpan Cutoff;
        public DateTime? CapAt;

        public DateTime Start { get { return First + Cutoff; } }
        public DateTime End { get { return Last.AddDays(1) + Cutoff; } }
        public DateTime Until { get { return CapAt.HasValue && CapAt.Value < End ? CapAt.Value : End; } }
        public bool Capped { get { return CapAt.HasValue && CapAt.Value < End; } }

        /// <summary>الحدود للاستعلام: Date &gt;= From AND Date &lt; To (نصوص بتوقيت البرنامج، فيُستعمل فهرس التاريخ).</summary>
        public string From { get { return BizDay.Stamp(Start); } }
        public string To { get { return BizDay.Stamp(Until); } }
        public int Days { get { return (int)(Last - First).TotalDays + 1; } }

        /// <summary>آخر يوم مشمول بعد القصّ (المصاريف مؤرّخة باليوم فقط، بلا ساعة).</summary>
        public DateTime LastDay { get { return Capped ? BizDay.DateOf(Until.AddSeconds(-1), Cutoff) : Last; } }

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

        /// <summary>الفترة التي يُقارن بها: اليوم ← نفس اليوم من الأسبوع الماضي (أدقّ من الأمس لأن أيام الأسبوع تختلف)، والباقي ← الفترة السابقة.</summary>
        public PerfPeriod Previous()
        {
            return Kind == PerfKind.Day ? Of(PerfKind.Day, First.AddDays(-7), Cutoff) : Step(-1);
        }

        public string CompareLabel
        {
            get
            {
                switch (Kind)
                {
                    case PerfKind.Day: return "نفس اليوم من الأسبوع الماضي";
                    case PerfKind.Week: return "الأسبوع السابق";
                    case PerfKind.Month: return "الشهر السابق";
                    default: return "الفترة السابقة بنفس الطول";
                }
            }
        }

        /// <summary>نص قصير للفترة: «الأربعاء 25/11/2026» أو «من 22/11/2026 إلى 28/11/2026» أو «تشرين الثاني 2026».
        /// كلمتا «من/إلى» بين التاريخين ضرورية: تاريخان يفصلهما سهم فقط يُعرضان كجملة لاتينية فينعكس ترتيبهما للقارئ العربي.</summary>
        public string RangeText
        {
            get
            {
                if (Kind == PerfKind.Day) return BizDay.WeekdayNames[(int)First.DayOfWeek] + " " + BizDay.Show(First);
                if (Kind == PerfKind.Month) return BizDay.MonthName(First);
                return "من " + BizDay.Show(First) + " إلى " + BizDay.Show(Last);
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
                DateTime start = Start, end = End - TimeSpan.FromMinutes(1);
                return "من الساعة " + start.ToString("H:mm", CultureInfo.InvariantCulture) + " يوم " + BizDay.Show(start) +
                       " حتى " + end.ToString("H:mm", CultureInfo.InvariantCulture) + " يوم " + BizDay.Show(end);
            }
        }
    }

    /// <summary>
    /// «كل واحد مقابل معدّله»: أرقام المستخدم في فترات سابقة مماثلة.
    /// اليوم: أيامه في آخر 28 يوماً من نفس نوع الوردية (صباحي/مسائي)، 5 أيام على الأقل.
    /// الأسبوع: أسابيعه الأربعة السابقة، أسبوعان على الأقل. الشهر: الشهر السابق.
    /// تُحسب فقط الفترات التي باع فيها 5 فواتير أو أكثر، وكان موجوداً من أولها (الأسبوع والشهر).
    /// إن لم تنتهِ الفترة الحالية بعد، تُقصّ كل فترة سابقة عند نفس الوقت منها.
    /// </summary>
    public sealed class PerfBaseline
    {
        public int Windows, Needed;
        public double AvgInv, AvgNet;
        public string Basis = "";
        public bool Capped;
        public bool Ready { get { return Windows >= Needed && AvgInv > 0; } }

        /// <summary>شرح المعدّل للتلميح.</summary>
        public string Explain()
        {
            if (!Ready) return "يتجمّع: " + Windows + " من " + Needed + " (" + Basis + ")";
            return "معدّله: " + AvgInv.ToString("0.#", CultureInfo.InvariantCulture) + " فاتورة، " + AvgNet.ToString("N0") + " ل.س\n" +
                   Basis + " (" + Windows + ")" + (Capped ? "\nمحسوب حتى نفس الوقت، لأن الفترة الحالية لم تنتهِ" : "");
        }
    }

    /// <summary>أرقام مستخدم واحد في الفترة. المستخدم 0 = فواتير قديمة قبل إضافة المستخدمين.</summary>
    public sealed class PerfUser
    {
        public int Id;
        public string Name;
        public long Invoices, Returns, GiftLines;
        public double Net, Cash, Credit, Discount, CustPay, RetTotal, RetCost, Cogs, GiftCost, ZeroCostSales;
        /// <summary>ساعات البيع الفعلية: مجموع (آخر فاتورة − أول فاتورة) في كل يوم عمل باع فيه.</summary>
        public double SellHours;
        public int DaysWorked;
        public PerfBaseline Baseline;

        /// <summary>صافي المبيعات بعد المرتجعات.</summary>
        public double Revenue { get { return Net - RetTotal; } }
        /// <summary>متوسط الفاتورة (قبل المرتجعات).</summary>
        public double Avg { get { return Invoices > 0 ? Net / Invoices : 0; } }
        /// <summary>مجمل الربح: المبيعات − تكلفتها، بعد المرتجعات وتكلفتها.</summary>
        public double Profit { get { return Revenue - (Cogs - RetCost); } }
        /// <summary>أقل من ساعة بيع لا تعطي معدّلاً بالساعة له معنى.</summary>
        public bool HasRate { get { return SellHours >= 1; } }
        public double InvPerHour { get { return HasRate ? Invoices / SellHours : 0; } }
        public double NetPerHour { get { return HasRate ? Net / SellHours : 0; } }

        public void Add(PerfUser o)
        {
            Invoices += o.Invoices; Returns += o.Returns; GiftLines += o.GiftLines;
            Net += o.Net; Cash += o.Cash; Credit += o.Credit; Discount += o.Discount; CustPay += o.CustPay;
            RetTotal += o.RetTotal; RetCost += o.RetCost; Cogs += o.Cogs; GiftCost += o.GiftCost; ZeroCostSales += o.ZeroCostSales;
            SellHours += o.SellHours; DaysWorked += o.DaysWorked;
        }
    }

    /// <summary>خانة مستخدم في يوم: فواتيره ومبلغه وأول وآخر فاتورة.</summary>
    public sealed class PerfCell
    {
        public long Invoices;
        public double Net;
        public DateTime FirstAt, LastAt;
    }

    public sealed class PerfDay
    {
        public DateTime Date;
        public long Invoices;
        public double Net;
        public bool Future;
        public readonly Dictionary<int, PerfCell> ByUser = new Dictionary<int, PerfCell>();
    }

    public sealed class PerfItem
    {
        public string Name;
        public double Qty, Amount, Profit;
        public long Invoices;
    }

    public sealed class PerfReport
    {
        public PerfPeriod Period;
        public DateTime BuiltAt;
        /// <summary>الفترة تشمل الآن (لم تنتهِ بعد): المقارنات تُقصّ عند نفس الوقت.</summary>
        public bool InProgress;
        public List<PerfUser> Users = new List<PerfUser>();
        public PerfUser Total = new PerfUser { Id = -1, Name = "المجموع" };
        public double Expenses;
        /// <summary>الفترة المقارَنة (نفس اليوم من الأسبوع الماضي / الأسبوع أو الشهر السابق)، مقصوصة إن لزم. null في الحساب الداخلي.</summary>
        public PerfReport Prev;
        public List<PerfDay> Days = new List<PerfDay>();
        public List<PerfItem> TopByAmount = new List<PerfItem>(), TopByQty = new List<PerfItem>();

        // الساعات بحسب ساعة الحائط (0..23): عدد الفواتير ومبلغها (قبل المرتجعات)، وعدد فواتير كل مستخدم
        public readonly long[] HourInv = new long[24];
        public readonly double[] HourNet = new double[24];
        public readonly Dictionary<int, long[]> HourInvByUser = new Dictionary<int, long[]>();

        // الجدول الحراري: [يوم الأسبوع ليوم العمل (0 = الأحد)، الساعة]
        public readonly long[,] HeatInv = new long[7, 24];
        public readonly double[,] HeatNet = new double[7, 24];
        /// <summary>كم مرة يتكرر كل يوم أسبوع في الفترة (شهر فيه 5 جمعات مثلاً).</summary>
        public readonly int[] WeekdayCount = new int[7];

        public double NetProfit { get { return Total.Profit - Expenses; } }

        public PerfUser User(int id) { return Users.FirstOrDefault(u => u.Id == id); }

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

        /// <summary>من أول إلى آخر ساعة فيها بيع بترتيب يوم العمل (لعرض الأسطر المفيدة فقط).</summary>
        public List<int> ActiveHours()
        {
            var order = HourOrder().ToList();
            int first = order.FindIndex(h => HourInv[h] > 0), last = order.FindLastIndex(h => HourInv[h] > 0);
            return first < 0 ? new List<int>() : order.GetRange(first, last - first + 1);
        }

        /// <summary>أفضل وأضعف يوم (بالمبلغ) بين الأيام التي مضت. الأضعف قد يكون يوماً بلا بيع.</summary>
        public PerfDay BestDay { get { return Days.Where(d => !d.Future && d.Invoices > 0).OrderByDescending(d => d.Net).FirstOrDefault(); } }
        public PerfDay WorstDay
        {
            get
            {
                var past = Days.Where(d => !d.Future).ToList();
                return past.Count < 2 ? null : past.OrderBy(d => d.Net).First();
            }
        }
    }

    /// <summary>حساب تقارير الأداء من قاعدة البيانات. للقراءة فقط.</summary>
    public static class Perf
    {
        /// <summary>فواتير بلا مستخدم: قديمة، من قبل إضافة المستخدمين (25/11/2026).</summary>
        public const string UnknownUser = "غير معروف";
        /// <summary>يوم/أسبوع فيه أقل من هذا العدد من الفواتير لا يدخل في المعدّل الشخصي (ورديات تجريبية أو ناقصة).</summary>
        public const int MinInvoices = 5;
        /// <summary>أول فاتورة قبل (بداية اليوم + 11 ساعة) = 16:00 ← وردية صباحية.</summary>
        public const double MorningHours = 11;

        public static PerfReport Build(PerfPeriod p) { return Build(p, Clock.Now, true); }

        /// <summary>deep: يحسب أيضاً أفضل الأصناف والفترة المقارَنة والمعدّل الشخصي (false للفترة المقارَنة نفسها).</summary>
        public static PerfReport Build(PerfPeriod p, DateTime now, bool deep = true)
        {
            var rep = new PerfReport { Period = p, BuiltAt = now };
            rep.InProgress = !p.Capped && now >= p.Start && now < p.End;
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

            // تكلفة البضاعة، والهدايا (سعرها 0 فقيمتها تكلفتها)، والمبيعات بلا تكلفة (ربحها مقدّر 15%، انظر Sql.Cost)
            foreach (DataRow r in Db.Query(
                "SELECT IFNULL(s.UserId,0) AS U, IFNULL(SUM(si.Qty*" + Sql.Cost("si") + "),0) AS Cogs, " +
                "IFNULL(SUM(CASE WHEN IFNULL(si.UnitCost,0)<=0 AND si.Qty*si.UnitPrice>0 THEN si.Qty*si.UnitPrice ELSE 0 END),0) AS Zero, " +
                "IFNULL(SUM(CASE WHEN IFNULL(si.Gift,0)<>0 THEN 1 ELSE 0 END),0) AS G, " +
                "IFNULL(SUM(CASE WHEN IFNULL(si.Gift,0)<>0 THEN si.Qty*" + Sql.Cost("si") + " ELSE 0 END),0) AS GC " +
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
                "SELECT " + seller + " AS U, IFNULL(SUM(ri.Qty*" + Sql.Cost("ri") + "),0) AS C " +
                "FROM SaleReturnItems ri JOIN SaleReturns r ON r.Id=ri.ReturnId LEFT JOIN Sales sa ON sa.Id=r.SaleId " +
                "WHERE r.Date>=@p0 AND r.Date<@p1 GROUP BY 1", from, to).Rows)
                U(r["U"]).RetCost = Db.D(r["C"]);

            // دفعات الزبائن: لمن استلمها
            foreach (DataRow r in Db.Query(
                "SELECT IFNULL(py.UserId,0) AS U, IFNULL(SUM(py.Amount),0) AS A FROM Payments py " +
                "WHERE py.PartyType='C' AND IFNULL(py.WriteOff,0)=0 AND py.Date>=@p0 AND py.Date<@p1 GROUP BY 1", from, to).Rows)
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

            FillDays(rep, U, now);

            // المصاريف مؤرّخة باليوم فقط (بلا ساعة): تُحسب بأيام التقويم
            rep.Expenses = Db.D(Db.Scalar("SELECT IFNULL(SUM(Amount),0) FROM Expenses WHERE substr(Date,1,10)>=@p0 AND substr(Date,1,10)<=@p1",
                p.First.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), p.LastDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));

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

            if (deep)
            {
                rep.TopByAmount = Items(p, "A");
                rep.TopByQty = Items(p, "Q");
                var prev = p.Previous();
                if (rep.InProgress) prev.CapAt = prev.Start + (now - p.Start);
                rep.Prev = Build(prev, now, false);
                Baselines(rep, now);
            }
            return rep;
        }

        /// <summary>يوماً بيوم لكل مستخدم، ومنه ساعات البيع الفعلية (أول فاتورة ← آخر فاتورة في كل يوم).</summary>
        static void FillDays(PerfReport rep, Func<object, PerfUser> U, DateTime now)
        {
            var p = rep.Period;
            DateTime today = BizDay.DateOf(now, p.Cutoff);
            var byDate = new Dictionary<DateTime, PerfDay>();
            for (var d = p.First; d <= p.Last; d = d.AddDays(1))
            {
                var day = new PerfDay { Date = d, Future = d > today };
                byDate[d] = day;
                rep.Days.Add(day);
            }
            foreach (DataRow r in Db.Query(
                "SELECT date(s.Date, @p2) AS D, IFNULL(s.UserId,0) AS U, COUNT(*) AS N, IFNULL(SUM(s.Net),0) AS Net, MIN(s.Date) AS F, MAX(s.Date) AS L " +
                "FROM Sales s WHERE s.Date>=@p0 AND s.Date<@p1 GROUP BY 1, 2", p.From, p.To, BizDay.SqlModifier(p.Cutoff)).Rows)
            {
                DateTime d;
                if (!DateTime.TryParseExact(Convert.ToString(r["D"]), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) continue;
                PerfDay day;
                if (!byDate.TryGetValue(d, out day)) continue;
                var u = U(r["U"]);
                var cell = new PerfCell { Invoices = Convert.ToInt64(r["N"]), Net = Db.D(r["Net"]), FirstAt = BizDay.Parse(r["F"]), LastAt = BizDay.Parse(r["L"]) };
                day.ByUser[u.Id] = cell;
                day.Invoices += cell.Invoices;
                day.Net += cell.Net;
                u.DaysWorked++;
                if (cell.FirstAt != DateTime.MinValue && cell.LastAt > cell.FirstAt) u.SellHours += (cell.LastAt - cell.FirstAt).TotalHours;
            }
        }

        /// <summary>أفضل 10 أصناف بالمبلغ (A) أو بالكمية (Q). بدون أسطر الهدايا، وقبل خصم الفاتورة والمرتجعات.</summary>
        static List<PerfItem> Items(PerfPeriod p, string order)
        {
            var list = new List<PerfItem>();
            foreach (DataRow r in Db.Query(
                "SELECT si.Name AS N, IFNULL(SUM(si.Qty),0) AS Q, IFNULL(SUM(si.Qty*si.UnitPrice),0) AS A, " +
                "IFNULL(SUM(si.Qty*(si.UnitPrice-" + Sql.Cost("si") + ")),0) AS P, COUNT(DISTINCT s.Id) AS I " +
                "FROM SaleItems si JOIN Sales s ON s.Id=si.SaleId " +
                "WHERE s.Date>=@p0 AND s.Date<@p1 AND IFNULL(si.Gift,0)=0 " +
                "GROUP BY si.Name ORDER BY " + (order == "Q" ? "Q" : "A") + " DESC, N LIMIT 10", p.From, p.To).Rows)
                list.Add(new PerfItem { Name = Convert.ToString(r["N"]), Qty = Db.D(r["Q"]), Amount = Db.D(r["A"]), Profit = Db.D(r["P"]), Invoices = Convert.ToInt64(r["I"]) });
            return list;
        }

        /// <summary>نوع الوردية من أول فاتورة في يوم العمل: قبل الساعة 16:00 (البداية + 11) صباحية.</summary>
        public static bool IsMorning(DateTime firstAt, DateTime dayStart) { return (firstAt - dayStart).TotalHours < MorningHours; }

        /// <summary>المعدّل الشخصي لكل مستخدم (انظر PerfBaseline). الفترة المحددة يدوياً بلا معدّل.</summary>
        static void Baselines(PerfReport rep, DateTime now)
        {
            var p = rep.Period;
            if (p.Kind == PerfKind.Custom) return;
            int candidates = p.Kind == PerfKind.Day ? 28 : p.Kind == PerfKind.Week ? 4 : 1;
            int needed = p.Kind == PerfKind.Day ? 5 : p.Kind == PerfKind.Week ? 2 : 1;
            var wins = new List<KeyValuePair<DateTime, DateTime>>();
            for (int k = 1; k <= candidates; k++)
            {
                DateTime s, e;
                if (p.Kind == PerfKind.Day) { s = p.Start.AddDays(-k); e = s.AddDays(1); }
                else if (p.Kind == PerfKind.Week) { s = p.Start.AddDays(-7 * k); e = s.AddDays(7); }
                else { var f = p.First.AddMonths(-k); s = f + p.Cutoff; e = f.AddMonths(1) + p.Cutoff; }
                wins.Add(new KeyValuePair<DateTime, DateTime>(s, e));
            }
            TimeSpan? cap = rep.InProgress ? now - p.Start : (TimeSpan?)null;

            // كل فواتير النافذة دفعة واحدة (بضعة آلاف سطر على الأكثر)، ثم الحساب في الذاكرة
            var rows = new List<Tuple<int, DateTime, double>>();
            foreach (DataRow r in Db.Query("SELECT IFNULL(UserId,0) AS U, Date AS D, IFNULL(Net,0) AS Net FROM Sales WHERE Date>=@p0 AND Date<@p1",
                         BizDay.Stamp(wins.Min(w => w.Key)), BizDay.Stamp(p.Start)).Rows)
            {
                var at = BizDay.Parse(r["D"]);
                if (at != DateTime.MinValue) rows.Add(Tuple.Create(Convert.ToInt32(r["U"], CultureInfo.InvariantCulture), at, Db.D(r["Net"])));
            }
            var firstEver = new Dictionary<int, DateTime>();
            foreach (DataRow r in Db.Query("SELECT IFNULL(UserId,0) AS U, MIN(Date) AS F FROM Sales GROUP BY 1").Rows)
                firstEver[Convert.ToInt32(r["U"], CultureInfo.InvariantCulture)] = BizDay.Parse(r["F"]);

            foreach (var u in rep.Users)
            {
                if (u.Id == 0 || u.Invoices == 0) continue;
                bool? morning = null;
                if (p.Kind == PerfKind.Day)
                {
                    PerfCell c;
                    if (rep.Days.Count == 0 || !rep.Days[0].ByUser.TryGetValue(u.Id, out c)) continue;
                    morning = IsMorning(c.FirstAt, p.Start);
                }
                var mine = rows.Where(t => t.Item1 == u.Id).ToList();
                DateTime fe;
                firstEver.TryGetValue(u.Id, out fe);
                int n = 0; double inv = 0, net = 0;
                foreach (var w in wins)
                {
                    var inW = mine.Where(t => t.Item2 >= w.Key && t.Item2 < w.Value).ToList();
                    if (inW.Count < MinInvoices) continue;
                    if (p.Kind != PerfKind.Day && fe >= w.Key) continue;   // لم يكن موجوداً من أول الأسبوع/الشهر
                    if (morning.HasValue && IsMorning(inW.Min(t => t.Item2), w.Key) != morning.Value) continue;
                    var counted = cap.HasValue ? inW.Where(t => t.Item2 < w.Key + cap.Value).ToList() : inW;
                    n++; inv += counted.Count; net += counted.Sum(t => t.Item3);
                }
                string basis = p.Kind == PerfKind.Day ? "أيامه " + (morning == true ? "الصباحية" : "المسائية") + " في آخر 28 يوماً"
                             : p.Kind == PerfKind.Week ? "أسابيعه الأربعة السابقة" : "الشهر السابق";
                u.Baseline = new PerfBaseline { Windows = n, Needed = needed, AvgInv = n > 0 ? inv / n : 0, AvgNet = n > 0 ? net / n : 0, Basis = basis, Capped = cap.HasValue };
            }
        }
    }
}
