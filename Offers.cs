using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;

namespace ShopManager
{
    /// <summary>
    /// العروض: سعر مؤقت لأصناف محددة في أيام مختارة من التقويم، طوال اليوم أو بين ساعتين (نفس الساعات كل يوم).
    ///
    /// سعر الصنف الأصلي (Products.SellPrice) لا يتغيّر أبداً: الفاتورة تسأل Offers.PriceFor لحظة إضافة السطر.
    /// فالعرض "ينتهي لحاله" بلا مؤقت يعيد الأسعار، ولا يتصادم مع إعادة التسعير بسعر الصرف أو أسعار النكهات.
    ///
    /// الأداء: عروض اليوم فقط تُحمَّل مرة واحدة في الذاكرة. إن لم يكن اليوم أي عرض فالسؤال شرط واحد بلا قاعدة بيانات.
    /// تُحمَّل من جديد عند تغيّر اليوم (يُكتشف عند السؤال) أو بعد حفظ/إيقاف/حذف عرض (Invalidate).
    /// </summary>
    public static class Offers
    {
        public const string DayFormat = "yyyy-MM-dd";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>سعر عرض صنف في عرض واحد اليوم، ودقائق البداية والنهاية (0..1440).</summary>
        public sealed class Hit
        {
            public int OfferId; public string Title; public double Price; public int From, To;
            /// <summary>"حتى 21:00" أو "طوال اليوم".</summary>
            public string Until { get { return To >= 1440 ? "طوال اليوم" : "حتى " + Hm(To); } }
        }

        static Dictionary<int, List<Hit>> today;      // الصنف ← عروضه اليوم (فارغ = لا عروض اليوم)
        static DateTime loadedDay = DateTime.MinValue;
        static readonly object gate = new object();

        /// <summary>بعد أي تغيير في العروض (حفظ، إيقاف، حذف، استلام قاعدة من الجهاز الآخر).</summary>
        public static void Invalidate() { lock (gate) { today = null; } }

        static Dictionary<int, List<Hit>> Today(DateTime now)
        {
            lock (gate)
            {
                if (today != null && loadedDay == now.Date) return today;
                var map = new Dictionary<int, List<Hit>>();
                try
                {
                    DataTable t = Db.Query(
                        "SELECT o.Id, IFNULL(o.Title,'') AS Title, IFNULL(o.FromTime,'') AS F, IFNULL(o.ToTime,'') AS T, i.ProductId, i.OfferPrice " +
                        "FROM OfferDays d JOIN Offers o ON o.Id=d.OfferId JOIN OfferItems i ON i.OfferId=o.Id " +
                        "WHERE d.Day=@p0 AND IFNULL(o.Stopped,0)=0", now.Date.ToString(DayFormat, Inv));
                    foreach (DataRow r in t.Rows)
                    {
                        int pid = Convert.ToInt32(r["ProductId"]);
                        var h = new Hit
                        {
                            OfferId = Convert.ToInt32(r["Id"]), Title = Convert.ToString(r["Title"]), Price = Db.D(r["OfferPrice"]),
                            From = Minutes(Convert.ToString(r["F"]), 0), To = Minutes(Convert.ToString(r["T"]), 1440)
                        };
                        List<Hit> list;
                        if (!map.TryGetValue(pid, out list)) map[pid] = list = new List<Hit>();
                        list.Add(h);
                    }
                }
                catch { }   // قاعدة قديمة بلا جداول العروض: كأن لا عروض
                today = map; loadedDay = now.Date;
                return map;
            }
        }

        /// <summary>هل يوجد أي عرض اليوم؟ (إن لا، لا داعي لفحص أي صنف.)</summary>
        public static bool AnyToday { get { return Today(Clock.Now).Count > 0; } }

        /// <summary>عرض الصنف الفعّال الآن، أو null. بلا قاعدة بيانات (من الذاكرة).</summary>
        public static Hit PriceFor(int productId) { return PriceFor(productId, Clock.Now); }

        public static Hit PriceFor(int productId, DateTime now)
        {
            var map = Today(now);
            if (map.Count == 0) return null;
            List<Hit> list;
            if (!map.TryGetValue(productId, out list)) return null;
            int m = now.Hour * 60 + now.Minute;
            Hit best = null;
            foreach (var h in list)
                if (m >= h.From && m < h.To && (best == null || h.Price < best.Price)) best = h;   // التداخل ممنوع عند الحفظ؛ احتياطاً الأرخص
            return best;
        }

        /// <summary>عدد العروض الفعّالة في هذه اللحظة (للشاشة الرئيسية).</summary>
        public static int ActiveNow()
        {
            DateTime now = Clock.Now;
            int m = now.Hour * 60 + now.Minute;
            var ids = new HashSet<int>();
            foreach (var list in Today(now).Values)
                foreach (var h in list)
                    if (m >= h.From && m < h.To) ids.Add(h.OfferId);
            return ids.Count;
        }

        // ---------------- الوقت ----------------
        /// <summary>"18:30" ← 1110 دقيقة. الفارغ ← def.</summary>
        public static int Minutes(string hm, int def)
        {
            if (string.IsNullOrWhiteSpace(hm)) return def;
            var p = hm.Split(':');
            int h, mi;
            if (p.Length < 2 || !int.TryParse(p[0], out h) || !int.TryParse(p[1], out mi)) return def;
            return h * 60 + mi;
        }

        public static string Hm(int minutes)
        {
            if (minutes >= 1440) return "24:00";
            return (minutes / 60).ToString("00", Inv) + ":" + (minutes % 60).ToString("00", Inv);
        }

        // ---------------- العرض كاملاً (للنافذة) ----------------
        public sealed class Item
        {
            public int ProductId; public string Name = ""; public double Price, Current, CostSyp; public int GroupId;
        }

        public sealed class Offer
        {
            public int Id;
            public string Title = "";
            public string From = "", To = "";        // فارغان = طوال اليوم
            public bool Stopped;
            public SortedSet<DateTime> Days = new SortedSet<DateTime>();
            public List<Item> Items = new List<Item>();
            public bool WholeDay { get { return From == "" || To == ""; } }
            public int FromMin { get { return WholeDay ? 0 : Minutes(From, 0); } }
            public int ToMin { get { return WholeDay ? 1440 : Minutes(To, 1440); } }
        }

        public static Offer Load(int id)
        {
            DataTable h = Db.Query("SELECT Id, IFNULL(Title,'') AS Title, IFNULL(FromTime,'') AS F, IFNULL(ToTime,'') AS T, IFNULL(Stopped,0) AS S FROM Offers WHERE Id=@p0", id);
            if (h.Rows.Count == 0) return null;
            DataRow r = h.Rows[0];
            var o = new Offer
            {
                Id = id, Title = Convert.ToString(r["Title"]), From = Convert.ToString(r["F"]), To = Convert.ToString(r["T"]),
                Stopped = Convert.ToInt32(r["S"]) != 0
            };
            foreach (DataRow d in Db.Query("SELECT Day FROM OfferDays WHERE OfferId=@p0", id).Rows)
            {
                DateTime day;
                if (DateTime.TryParseExact(Convert.ToString(d["Day"]), DayFormat, Inv, DateTimeStyles.None, out day)) o.Days.Add(day);
            }
            foreach (DataRow i in Db.Query(
                "SELECT i.ProductId, i.OfferPrice, IFNULL(p.Name,'(صنف محذوف)') AS Name, IFNULL(p.SellPrice,0) AS Sell, IFNULL(p.CostPrice,0) AS Cost, " +
                "IFNULL(p.CostCurrency,'SYP') AS Cur, IFNULL(p.GroupId,0) AS G FROM OfferItems i LEFT JOIN Products p ON p.Id=i.ProductId WHERE i.OfferId=@p0 ORDER BY i.Id", id).Rows)
            {
                o.Items.Add(new Item
                {
                    ProductId = Convert.ToInt32(i["ProductId"]), Price = Db.D(i["OfferPrice"]), Name = Convert.ToString(i["Name"]),
                    Current = Db.D(i["Sell"]), CostSyp = CostSyp(Db.D(i["Cost"]), Convert.ToString(i["Cur"])), GroupId = Convert.ToInt32(i["G"])
                });
            }
            return o;
        }

        public static double CostSyp(double cost, string cur) { return cur == "USD" ? cost * Db.Rate : cost; }

        // ---------------- الحالة ----------------
        public enum State { Active, Upcoming, Ended, Stopped }

        public static State StateOf(Offer o, DateTime now)
        {
            if (o.Stopped) return State.Stopped;
            int m = now.Hour * 60 + now.Minute;
            if (o.Days.Contains(now.Date))
            {
                if (m >= o.FromMin && m < o.ToMin) return State.Active;
                if (m < o.FromMin) return State.Upcoming;
            }
            return o.Days.Any(d => d > now.Date) ? State.Upcoming : State.Ended;
        }

        public static string StateText(State s)
        {
            switch (s)
            {
                case State.Active: return "فعّال الآن";
                case State.Upcoming: return "قادم";
                case State.Stopped: return "موقوف";
                default: return "منتهٍ";
            }
        }

        /// <summary>"3 أيام: 5، 6، 12 كانون الأول — من 18:00 إلى 21:00".</summary>
        public static string Summary(IEnumerable<DateTime> days, string from, string to)
        {
            var list = days.OrderBy(d => d).ToList();
            if (list.Count == 0) return "لم تُختر أيام بعد.";
            var parts = new List<string>();
            foreach (var g in list.GroupBy(d => new { d.Year, d.Month }))
                parts.Add(string.Join("، ", g.Select(d => d.Day.ToString(Inv))) + " " + MonthName(g.Key.Month) +
                          (g.Key.Year != Clock.Today.Year ? " " + g.Key.Year.ToString(Inv) : ""));
            string n = list.Count == 1 ? "يوم واحد" : list.Count == 2 ? "يومان" : list.Count <= 10 ? list.Count + " أيام" : list.Count + " يوماً";
            string hours = (from == "" || to == "") ? "طوال اليوم" : "من ‎" + from + " إلى ‎" + to;
            return n + ": " + string.Join(" — ", parts) + "   |   " + hours;
        }

        static readonly string[] Months = { "كانون الثاني", "شباط", "آذار", "نيسان", "أيار", "حزيران", "تموز", "آب", "أيلول", "تشرين الأول", "تشرين الثاني", "كانون الأول" };
        public static string MonthName(int m) { return Months[m - 1]; }

        // ---------------- التداخل ----------------
        /// <summary>
        /// صنف في عرضين يشتركان بيوم (اليوم أو بعده) وتتقاطع ساعاتهما في ذلك اليوم = تداخل.
        /// يعيد وصفاً لكل تداخل (فارغ = لا تداخل). العروض الموقوفة لا تُحسب.
        /// </summary>
        public static List<string> Overlaps(Offer o)
        {
            var res = new List<string>();
            var ids = o.Items.Select(i => i.ProductId).Distinct().ToList();
            var days = o.Days.Where(d => d >= Clock.Today).Select(d => d.ToString(DayFormat, Inv)).ToList();
            if (ids.Count == 0 || days.Count == 0) return res;
            DataTable t = Db.Query(
                "SELECT o.Id, IFNULL(NULLIF(o.Title,''),'عرض ' || o.Id) AS Title, IFNULL(o.FromTime,'') AS F, IFNULL(o.ToTime,'') AS T, d.Day, i.ProductId, IFNULL(p.Name,'') AS Name " +
                "FROM Offers o JOIN OfferDays d ON d.OfferId=o.Id JOIN OfferItems i ON i.OfferId=o.Id LEFT JOIN Products p ON p.Id=i.ProductId " +
                "WHERE o.Id<>@p0 AND IFNULL(o.Stopped,0)=0 AND d.Day IN (" + string.Join(",", days.Select(d => "'" + d + "'")) + ") " +
                "AND i.ProductId IN (" + string.Join(",", ids.Select(x => x.ToString(Inv))) + ") ORDER BY d.Day, p.Name", o.Id);
            foreach (DataRow r in t.Rows)
            {
                string f = Convert.ToString(r["F"]), to = Convert.ToString(r["T"]);
                int a0 = (f == "" || to == "") ? 0 : Minutes(f, 0), a1 = (f == "" || to == "") ? 1440 : Minutes(to, 1440);
                if (o.FromMin < a1 && a0 < o.ToMin)
                    res.Add("• " + r["Name"] + " — ‎" + r["Day"] + " في «" + r["Title"] + "» (" + ((f == "" || to == "") ? "طوال اليوم" : "‎" + f + "–" + to) + ")");
            }
            return res;
        }

        // ---------------- الحفظ ----------------
        /// <summary>
        /// يحفظ العرض في معاملة واحدة: الأيام والأصناف تُحدَّث بالفرق (المضاف يُضاف، المحذوف يُحذف، السعر المتغيّر يُعدَّل)
        /// فيبقى سجل التعديلات دقيقاً. يعيد رقم العرض.
        /// </summary>
        public static int Save(Offer o)
        {
            string label = o.Title == "" ? "عرض" : "عرض «" + o.Title + "»";
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                var tag = Audit.Tag(c, tx, (o.Id == 0 ? "إنشاء " : "تعديل ") + label, false);
                string from = o.WholeDay ? null : o.From, to = o.WholeDay ? null : o.To;
                if (o.Id == 0)
                {
                    Db.ExecTx(c, tx, "INSERT INTO Offers(Title,FromTime,ToTime,Stopped,CreatedAt) VALUES(@p0,@p1,@p2,0,@p3)",
                              o.Title, from, to, Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv));
                    o.Id = (int)Db.LastId(c, tx);
                    tag.Rename("إنشاء " + label + " (رقم " + o.Id + ")");
                }
                else
                    Db.ExecTx(c, tx, "UPDATE Offers SET Title=@p0, FromTime=@p1, ToTime=@p2 WHERE Id=@p3", o.Title, from, to, o.Id);

                // الأيام
                var oldDays = new HashSet<string>();
                using (var cmd = Db.Cmd(c, "SELECT Day FROM OfferDays WHERE OfferId=@p0", new object[] { o.Id }, tx))
                using (var rd = cmd.ExecuteReader()) while (rd.Read()) oldDays.Add(rd.GetString(0));
                var newDays = new HashSet<string>(o.Days.Select(d => d.ToString(DayFormat, Inv)));
                foreach (var d in oldDays.Where(x => !newDays.Contains(x))) Db.ExecTx(c, tx, "DELETE FROM OfferDays WHERE OfferId=@p0 AND Day=@p1", o.Id, d);
                foreach (var d in newDays.Where(x => !oldDays.Contains(x))) Db.ExecTx(c, tx, "INSERT INTO OfferDays(OfferId,Day) VALUES(@p0,@p1)", o.Id, d);

                // الأصناف
                var oldItems = new Dictionary<int, double>();
                using (var cmd = Db.Cmd(c, "SELECT ProductId, OfferPrice FROM OfferItems WHERE OfferId=@p0", new object[] { o.Id }, tx))
                using (var rd = cmd.ExecuteReader()) while (rd.Read()) oldItems[Convert.ToInt32(rd.GetValue(0))] = Convert.ToDouble(rd.GetValue(1));
                var newItems = new Dictionary<int, double>();
                foreach (var i in o.Items) newItems[i.ProductId] = Money.R(i.Price);
                foreach (var pid in oldItems.Keys.Where(x => !newItems.ContainsKey(x)).ToList())
                    Db.ExecTx(c, tx, "DELETE FROM OfferItems WHERE OfferId=@p0 AND ProductId=@p1", o.Id, pid);
                foreach (var kv in newItems)
                {
                    double old;
                    if (!oldItems.TryGetValue(kv.Key, out old))
                        Db.ExecTx(c, tx, "INSERT INTO OfferItems(OfferId,ProductId,OfferPrice) VALUES(@p0,@p1,@p2)", o.Id, kv.Key, kv.Value);
                    else if (!Money.Zero(old - kv.Value))
                        Db.ExecTx(c, tx, "UPDATE OfferItems SET OfferPrice=@p0 WHERE OfferId=@p1 AND ProductId=@p2", kv.Value, o.Id, kv.Key);
                }
                tag.Close();
                tx.Commit();
            }
            Invalidate();
            return o.Id;
        }

        /// <summary>إيقاف العرض فوراً (كل أيامه القادمة أيضاً) أو إعادة تشغيله.</summary>
        public static void SetStopped(int id, string title, bool stop)
        {
            using (Audit.Scope((stop ? "إيقاف" : "إعادة تشغيل") + " عرض «" + (title == "" ? id.ToString(Inv) : title) + "»"))
                Db.Exec("UPDATE Offers SET Stopped=@p0 WHERE Id=@p1", stop ? 1 : 0, id);
            Invalidate();
        }

        /// <summary>عدد أسطر الفواتير التي بيعت بهذا العرض.</summary>
        public static long SoldLines(int id)
        {
            return Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM SaleItems WHERE OfferId=@p0", id));
        }

        /// <summary>حذف عرض لم يُبع منه شيء (الأيام والأصناف معه). الحذف يُحفظ كاملاً في سجل التعديلات.</summary>
        public static void Delete(int id, string title)
        {
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                var tag = Audit.Tag(c, tx, "حذف عرض «" + (title == "" ? id.ToString(Inv) : title) + "»", false);
                Db.ExecTx(c, tx, "DELETE FROM OfferItems WHERE OfferId=@p0", id);
                Db.ExecTx(c, tx, "DELETE FROM OfferDays WHERE OfferId=@p0", id);
                Db.ExecTx(c, tx, "DELETE FROM Offers WHERE Id=@p0", id);
                tag.Close();
                tx.Commit();
            }
            Invalidate();
        }
    }
}
