using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// بضاعة بالقيمة (موالح، عرق بلدي، نبيذ...): تُباع بالمبلغ لا بالعدد، فلا كمية لها في المخزون.
    /// البند يجمع صنفاً أو أكثر من الأصناف التي "تُسعَّر عند البيع"، وله عملة (التي تُشترى بها). المستخدم يكتب قيمة الموجود بسعر الشراء:
    ///   أول مرة (أو أثناء الجرد الافتتاحي) = قيمة البداية، ثم آخر كل شهر = قيمة الباقي.
    ///   تكلفة المباع = أول المدة + المشتريات − الباقي.   الربح = المبيعات − تكلفة المباع. (الهدر والنقص داخلان فيها)
    /// بين تقديرين: القيمة الآن = آخر تقدير + المشتريات − كلفة المبيعات المقدّرة (المحفوظة مع كل بيع من نسبة ربح الصنف).
    /// الفرق بين التقدير الجديد والمتوقع يدخل في ربح الفترة، فيحل الربح الحقيقي محل المقدّر.
    /// كل الحساب بعملة البند: المبيعات بالليرة تُحوَّل بسعر يومها (RateHistory)، فلا يظهر تغيّر سعر الصرف ربحاً أو خسارة للصنف.
    /// </summary>
    public static class ValueGoods
    {
        public const string Opening = "opening", Count = "count";
        /// <summary>شرط على Products: أصناف البنود قيمتها من هنا، لا من (المخزون × سعر الشراء).</summary>
        public const string NotInGroup = "Id NOT IN (SELECT ProductId FROM ValueGroupItems)";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static string Now => Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv);

        /// <summary>حركة البند في فترة، بعملته.</summary>
        public sealed class Flow
        {
            public double Purchases, PurchaseReturns, Sales, SaleReturns, SaleCost, ReturnCost, Losses;
            /// <summary>دخل بلا فاتورة مشتريات: اكتشفه عدّ الصندوق اليومي (رصيد عُبّئ من الدرج، أو زبون دفع على المحفظة). سالب = خرج.</summary>
            public double Converted;
            public double NetPurchases { get { return Purchases - PurchaseReturns + Converted; } }
            public double NetSales { get { return Sales - SaleReturns; } }
            /// <summary>ما خرج من البضاعة تقديراً (كلفة المبيعات المحفوظة + التالف المسجّل).</summary>
            public double OutCost { get { return SaleCost - ReturnCost + Losses; } }
        }

        public sealed class State
        {
            public int Id, LastId;
            public string Name, Cur, Items, LastAt = "";
            public double LastValue;
            public Flow F = new Flow();
            public bool HasValue { get { return LastId != 0; } }
            /// <summary>المتوقع حسابياً الآن (قد يصير سالباً إن لم تُسجَّل المشتريات).</summary>
            public double Expected { get { return HasValue ? LastValue + F.NetPurchases - F.OutCost : 0; } }
            public double Value { get { return Math.Max(0, Expected); } }
            public double ValueSyp { get { return ToSyp(Value, Cur, Db.Rate); } }
        }

        public sealed class Period
        {
            public string From, To;
            public double Open, Left;
            public Flow F;
            public bool Running;          // من آخر تقدير حتى الآن: الباقي مقدّر
            public double Cogs { get { return Open + F.NetPurchases - Left; } }
            public double Profit { get { return F.NetSales - Cogs; } }
            /// <summary>الربح نسبةً إلى التكلفة (كنسبة الربح في شاشة الأصناف)، أو NaN.</summary>
            public double Pct { get { return Cogs > 0.005 ? Profit / Cogs : double.NaN; } }
        }

        public static double ToSyp(double v, string cur, double rate) { return cur == "USD" ? v * rate : v; }

        /// <summary>المبلغ بعملته للعرض: 3,750 $ أو 12,000 ل.س.</summary>
        public static string M(double v, string cur) { return cur == "USD" ? (Math.Abs(v) < 0.005 ? 0 : v).ToString("#,0.##", Inv) + " $" : Money.F(v) + " ل.س"; }

        /// <summary>التاريخ والوقت داخل جملة عربية (بلا العلامتين ينقلب ترتيبه).</summary>
        public static string When(string at) { return "\u200E" + at.Substring(0, 16) + "\u200E"; }

        // ---------------- الحساب ----------------
        /// <summary>حركة البند بعد from (غير شاملة) وحتى to (شاملة)، بعملة البند. الخصم على الفاتورة يُوزَّع على أسطرها. exceptDay: دون عدّ صندوق يُستبدل.</summary>
        public static Flow Flows(int groupId, string cur, string from, string to, long exceptDay = 0)
        {
            bool usd = cur == "USD";
            string nowRate = Db.Rate.ToString("R", Inv);
            string RateAt(string date) => "IFNULL((SELECT rh.Rate FROM RateHistory rh WHERE rh.At<=" + date + " ORDER BY rh.At DESC, rh.Id DESC LIMIT 1)," + nowRate + ")";
            string Syp(string v, string date) => usd ? "(" + v + ")/" + RateAt(date) : v;
            // مستند بعملته (مشتريات): الدولار بسعر المستند نفسه
            string Doc(string v, string h) => "(CASE WHEN IFNULL(" + h + ".Currency,'SYP')='USD' THEN " + (usd ? v : "(" + v + ")*IFNULL(" + h + ".Rate,1)") + " ELSE " + Syp(v, h + ".Date") + " END)";
            string AfterDiscount(string h) => "*(CASE WHEN IFNULL(" + h + ".Total,0)>0 THEN IFNULL(" + h + ".Net," + h + ".Total)/" + h + ".Total ELSE 1 END)";
            double Q(string sum, string tables, string date) => Db.D(Db.Scalar(
                "SELECT IFNULL(SUM(" + sum + "),0) FROM " + tables + " WHERE i.ProductId IN (SELECT ProductId FROM ValueGroupItems WHERE ValueGroupId=@p0) AND " + date + ">@p1 AND " + date + "<=@p2", groupId, from, to));

            const string sales = "SaleItems i JOIN Sales h ON h.Id=i.SaleId", rets = "SaleReturnItems i JOIN SaleReturns h ON h.Id=i.ReturnId";
            return new Flow
            {
                Purchases = Q(Doc("i.Qty*i.UnitCost" + AfterDiscount("h"), "h"), "PurchaseItems i JOIN Purchases h ON h.Id=i.PurchaseId", "h.Date"),
                PurchaseReturns = Q(Doc("i.Qty*i.UnitCost", "h"), "PurchaseReturnItems i JOIN PurchaseReturns h ON h.Id=i.ReturnId", "h.Date"),
                Sales = Q(Syp("i.Qty*i.UnitPrice" + AfterDiscount("h"), "h.Date"), sales, "h.Date"),
                SaleCost = Q(Syp("i.Qty*" + Sql.Cost("i"), "h.Date"), sales, "h.Date"),
                SaleReturns = Q(Syp("i.Qty*i.UnitPrice", "h.Date"), rets, "h.Date"),
                ReturnCost = Q(Syp("i.Qty*" + Sql.Cost("i"), "h.Date"), rets, "h.Date"),
                Losses = Q(Syp("i.Qty*i.UnitCost", "i.Date"), "StockLosses i", "i.Date"),
                Converted = Db.D(Db.Scalar("SELECT IFNULL(SUM(Conv" + (usd ? "/Rate" : "") + "),0) FROM CashDays WHERE Void=0 AND ECashGroup=@p0 AND At>@p1 AND At<=@p2 AND Id<>@p3", groupId, from, to, exceptDay))
                          + Db.D(Db.Scalar("SELECT IFNULL(SUM(Conv" + (usd ? "/Rate" : "") + "),0) FROM ValueCounts WHERE Void=0 AND ValueGroupId=@p0 AND At>@p1 AND At<=@p2", groupId, from, to)),     // من الإقفال الشهري
            };
        }

        public static List<State> All()
        {
            var l = new List<State>();
            string now = Now;
            foreach (DataRow g in Db.Query("SELECT Id + 0 AS Id, Name, Currency FROM ValueGroups WHERE Active=1 ORDER BY Id").Rows)
            {
                State s = Load(g, now, 0, 0);
                var names = new List<string>();
                foreach (DataRow p in Db.Query("SELECT IFNULL(p.Name,'(صنف محذوف)') AS N FROM ValueGroupItems i LEFT JOIN Products p ON p.Id=i.ProductId WHERE i.ValueGroupId=@p0 ORDER BY i.Id", s.Id).Rows) names.Add(Convert.ToString(p["N"]));
                s.Items = string.Join("، ", names);
                l.Add(s);
            }
            return l;
        }

        static State Load(DataRow g, string to, long exceptCount, long exceptDay)
        {
            var s = new State { Id = Convert.ToInt32(g["Id"]), Name = Convert.ToString(g["Name"]), Cur = Convert.ToString(g["Currency"]) };
            DataRow last = Last(s.Id, to, exceptCount);
            if (last != null)
            {
                s.LastId = Convert.ToInt32(last["Id"]); s.LastAt = Convert.ToString(last["At"]); s.LastValue = Db.D(last["Value"]);
                s.F = Flows(s.Id, s.Cur, s.LastAt, to, exceptDay);
            }
            return s;
        }

        /// <summary>البند كما كان لحظة to، دون قيمة وعدّ صندوق يُستبدلان (تصحيح العدّ).</summary>
        internal static State StateAt(int groupId, string to, long exceptCount = 0, long exceptDay = 0)
        {
            return Load(Db.Query("SELECT Id + 0 AS Id, Name, Currency FROM ValueGroups WHERE Id=@p0", groupId).Rows[0], to, exceptCount, exceptDay);
        }

        public static State Get(int groupId) { return All().Find(s => s.Id == groupId); }

        /// <summary>آخر تقدير سارٍ للبند، أو null.</summary>
        static DataRow Last(int groupId, string to = "9999", long except = 0)
        {
            var t = Db.Query("SELECT * FROM ValueCounts WHERE ValueGroupId=@p0 AND Void=0 AND At<=@p1 AND Id<>@p2 ORDER BY At DESC, Id DESC LIMIT 1", groupId, to, except);
            return t.Rows.Count == 0 ? null : t.Rows[0];
        }

        /// <summary>رقم البند الذي فيه هذا الصنف، أو 0.</summary>
        public static int GroupOf(int productId)
        {
            return Convert.ToInt32(Db.Scalar("SELECT ValueGroupId FROM ValueGroupItems WHERE ProductId=@p0", productId) ?? 0);
        }

        /// <summary>البنود التي لم تُكتب قيمتها منذ لحظة ("" = لم تُكتب قط)، بأسماء مفصولة بفاصلة، أو "". except: دون بند (رقمه).</summary>
        public static string NotValuedSince(string at, int except = 0)
        {
            var l = new List<string>();
            foreach (DataRow g in Db.Query("SELECT Name, (SELECT MAX(At) FROM ValueCounts c WHERE c.ValueGroupId=g.Id AND c.Void=0) AS A FROM ValueGroups g WHERE Active=1 AND Id<>@p0 ORDER BY Id", except).Rows)
                if (g["A"] is DBNull || string.CompareOrdinal(Convert.ToString(g["A"]), at) < 0) l.Add(Convert.ToString(g["Name"]));
            return string.Join("، ", l);
        }

        /// <summary>فترات البند: بين كل تقدير وما قبله (الأحدث أولاً)، وأولها الفترة الجارية حتى الآن. قيمة بداية جديدة تبدأ من عندها.</summary>
        public static List<Period> Periods(int groupId)
        {
            var l = new List<Period>();
            State s = Get(groupId);
            if (s == null || !s.HasValue) return l;
            DataRow prev = null;
            foreach (DataRow c in Db.Query("SELECT Id + 0 AS Id, Kind, At, Value FROM ValueCounts WHERE ValueGroupId=@p0 AND Void=0 ORDER BY At, Id", groupId).Rows)
            {
                if (prev != null && Convert.ToString(c["Kind"]) == Count)
                {
                    string a = Convert.ToString(prev["At"]), b = Convert.ToString(c["At"]);
                    l.Insert(0, new Period { From = a, To = b, Open = Db.D(prev["Value"]), Left = Db.D(c["Value"]), F = Flows(groupId, s.Cur, a, b) });
                }
                prev = c;
            }
            l.Insert(0, new Period { From = s.LastAt, To = Now, Open = s.LastValue, Left = s.Expected, F = s.F, Running = true });
            return l;
        }

        /// <summary>فروق التقدير بالليرة في فترة (بالأيام): موجب = الباقي أكثر من المتوقع. قيم البداية خارجها.</summary>
        public static double PeriodDiff(string d1, string d2)
        {
            return Db.D(Db.Scalar("SELECT IFNULL(SUM(DiffSyp),0) FROM ValueCounts WHERE Void=0 AND Kind='count' AND substr(At,1,10) BETWEEN @p0 AND @p1", d1, d2));
        }

        /// <summary>مثل PeriodDiff لكن بين لحظتين (الإقفال الشهري): بعد from وحتى to.</summary>
        public static double DiffBetween(string from, string to)
        {
            return Db.D(Db.Scalar("SELECT IFNULL(SUM(DiffSyp),0) FROM ValueCounts WHERE Void=0 AND Kind='count' AND At>@p0 AND At<=@p1", from, to));
        }

        /// <summary>تفصيل فترة: كل عملية شراء، ومبيعات كل يوم، والمرتجعات والتالف. المبالغ بالليرة كما سُجّلت (الدولار بسعر فاتورته).</summary>
        public static DataTable Details(int groupId, string from, string to)
        {
            string W(string d) => " WHERE i.ProductId IN (SELECT ProductId FROM ValueGroupItems WHERE ValueGroupId=@p0) AND " + d + ">@p1 AND " + d + "<=@p2 ";
            const string disc = "*(CASE WHEN IFNULL(h.Total,0)>0 THEN IFNULL(h.Net,h.Total)/h.Total ELSE 1 END)";
            const string syp = "*(CASE WHEN IFNULL(h.Currency,'SYP')='USD' THEN IFNULL(h.Rate,1) ELSE 1 END)";
            return Db.Query(
                "SELECT substr(h.Date,1,16) AS Day, 'شراء' AS Kind, IFNULL(p.Name,'') || IFNULL(' من ' || (SELECT x.Name FROM Suppliers x WHERE x.Id=h.SupplierId),'') || ' (فاتورة مشتريات ' || h.Id || ')' AS Txt, " +
                "ROUND(i.Qty*i.UnitCost" + disc + syp + ",2) AS Amt FROM PurchaseItems i JOIN Purchases h ON h.Id=i.PurchaseId LEFT JOIN Products p ON p.Id=i.ProductId" + W("h.Date") +
                "UNION ALL SELECT substr(h.Date,1,10), 'بيع', 'مبيعات اليوم (' || COUNT(*) || ' مرة)', ROUND(SUM(i.Qty*i.UnitPrice" + disc + "),2) FROM SaleItems i JOIN Sales h ON h.Id=i.SaleId" + W("h.Date") + "GROUP BY substr(h.Date,1,10) " +
                "UNION ALL SELECT substr(h.Date,1,16), 'مرتجع بيع', IFNULL(i.Name,''), ROUND(i.Qty*i.UnitPrice,2) FROM SaleReturnItems i JOIN SaleReturns h ON h.Id=i.ReturnId" + W("h.Date") +
                "UNION ALL SELECT substr(h.Date,1,16), 'مرتجع شراء', IFNULL(p.Name,''), ROUND(i.Qty*i.UnitCost" + syp + ",2) FROM PurchaseReturnItems i JOIN PurchaseReturns h ON h.Id=i.ReturnId LEFT JOIN Products p ON p.Id=i.ProductId" + W("h.Date") +
                "UNION ALL SELECT substr(i.Date,1,16), 'تالف', IFNULL(i.Name,'') || ' (' || i.Reason || ')', ROUND(i.Qty*i.UnitCost,2) FROM StockLosses i" + W("i.Date") +
                "UNION ALL SELECT substr(At,1,16), 'من عدّ الصندوق', CASE WHEN Conv>0 THEN 'دخل بدل نقد بلا فاتورة' ELSE 'خرج بدل نقد بلا فاتورة' END, ROUND(ABS(Conv),2) " +
                "FROM CashDays WHERE Void=0 AND Conv<>0 AND ECashGroup=@p0 AND At>@p1 AND At<=@p2 " +
                "UNION ALL SELECT substr(At,1,16), 'من الإقفال الشهري', CASE WHEN Conv>0 THEN 'دخل بدل نقد بلا فاتورة' ELSE 'خرج بدل نقد بلا فاتورة' END, ROUND(ABS(Conv),2) " +
                "FROM ValueCounts WHERE Void=0 AND Conv<>0 AND ValueGroupId=@p0 AND At>@p1 AND At<=@p2 " +
                "ORDER BY 1 DESC, 2", groupId, from, to);
        }
        // ---------------- الكتابة ----------------
        /// <summary>يحفظ بنداً جديداً (id = 0) أو يعدّل اسمه وأصنافه. العملة لا تتغيّر، ولا يُخرَج منه صنف، بعد كتابة قيمة له.</summary>
        public static int SaveGroup(int id, string name, string cur, List<int> products)
        {
            name = (name ?? "").Trim();
            if (name == "") throw new InvalidOperationException("اكتب اسم البند (مثلاً: موالح).");
            if (products == null || products.Count == 0) throw new InvalidOperationException("اختر صنفاً واحداً على الأقل.");
            cur = cur == "USD" ? "USD" : "SYP";
            if (Db.Scalar("SELECT 1 FROM ValueGroups WHERE Active=1 AND Name=@p0 AND Id<>@p1", name, id) != null) throw new InvalidOperationException("يوجد بند بهذا الاسم.");
            foreach (int p in products)
            {
                DataTable t = Db.Query("SELECT Name, IFNULL(OpenPrice,0) AS OP FROM Products WHERE Id=@p0", p);
                if (t.Rows.Count == 0) throw new InvalidOperationException("الصنف غير موجود.");
                if (Db.D(t.Rows[0]["OP"]) != 1) throw new InvalidOperationException("«" + t.Rows[0]["Name"] + "» يُباع بالعدد، فيُجرد بالعدد لا بالقيمة.");
                int g = GroupOf(p);
                if (g != 0 && g != id) throw new InvalidOperationException("«" + t.Rows[0]["Name"] + "» موجود في بند آخر.");
            }
            if (id != 0 && Last(id) != null)
            {
                if (Convert.ToString(Db.Scalar("SELECT Currency FROM ValueGroups WHERE Id=@p0", id)) != cur) throw new InvalidOperationException("لا تتغيّر عملة البند بعد كتابة قيمة له.");
                foreach (DataRow r in Db.Query("SELECT ProductId FROM ValueGroupItems WHERE ValueGroupId=@p0", id).Rows)
                    if (!products.Contains(Convert.ToInt32(r["ProductId"]))) throw new InvalidOperationException("لا يُخرَج صنف من البند بعد كتابة قيمة له (تتغيّر حساباته السابقة).");
            }
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                var tag = Audit.Tag(c, tx, (id == 0 ? "إضافة" : "تعديل") + " بند بضاعة بالقيمة: " + name, false);
                if (id == 0)
                {
                    Db.ExecTx(c, tx, "INSERT INTO ValueGroups(Name,Currency,Active,CreatedAt,UserId) VALUES(@p0,@p1,1,@p2,@p3)", name, cur, Now, Session.User?.Id);
                    id = (int)Db.LastId(c, tx);
                }
                else Db.ExecTx(c, tx, "UPDATE ValueGroups SET Name=@p1, Currency=@p2 WHERE Id=@p0", id, name, cur);
                Db.ExecTx(c, tx, "DELETE FROM ValueGroupItems WHERE ValueGroupId=@p0 AND ProductId NOT IN (" + string.Join(",", products) + ")", id);
                foreach (int p in products) Db.ExecTx(c, tx, "INSERT OR IGNORE INTO ValueGroupItems(ValueGroupId,ProductId) VALUES(@p0,@p1)", id, p);
                tag.Close();
                tx.Commit();
            }
            return id;
        }

        /// <summary>إزالة بند (يبقى تاريخه محفوظاً ولا يظهر). مرفوض ما دام له قيمة: يُكتب 0 أولاً كي لا يختفي من رأس المال بلا أثر.</summary>
        public static void RemoveGroup(int id)
        {
            State s = Get(id);
            if (s == null) return;
            if (s.HasValue && s.Value > 0.005) throw new InvalidOperationException("للبند قيمة الآن (" + M(s.Value, s.Cur) + "). اكتب قيمته 0، أو ألغِ آخر قيمة، ثم احذفه.");
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                var tag = Audit.Tag(c, tx, "حذف بند بضاعة بالقيمة: " + s.Name, false);
                Db.ExecTx(c, tx, "UPDATE ValueGroups SET Active=0 WHERE Id=@p0", id);
                Db.ExecTx(c, tx, "DELETE FROM ValueGroupItems WHERE ValueGroupId=@p0", id);
                tag.Close();
                tx.Commit();
            }
        }

        /// <summary>هل القيمة التي تُكتب الآن قيمة بداية؟ (أول قيمة، أو أثناء جرد افتتاحي مفتوح): فرقها لا يدخل في الربح.</summary>
        public static bool NextIsOpening(State s)
        {
            return !s.HasValue || Db.Scalar("SELECT 1 FROM StockCounts WHERE Status='open' AND Kind='opening'") != null;
        }

        /// <summary>يكتب قيمة الموجود الآن بسعر الشراء (بأي عملة؛ تُحوَّل لعملة البند بسعر اليوم). يعيد رقم التقدير.</summary>
        public static int SetValue(int groupId, double amount, string currency, string note)
        {
            State s = Get(groupId);
            if (s == null) throw new InvalidOperationException("البند غير موجود.");
            if (amount < 0) throw new InvalidOperationException("القيمة لا تكون سالبة.");
            double rate = Db.Rate, value = Exchange(amount, currency, s.Cur, rate);
            if (Money.TooBig(ToSyp(value, s.Cur, rate))) throw new InvalidOperationException(Money.TooBigText(ToSyp(value, s.Cur, rate)));
            bool opening = NextIsOpening(s);
            double diff = opening ? 0 : Money.R(ToSyp(value - s.Expected, s.Cur, rate));
            using (Audit.Scope("قيمة " + s.Name + ": " + M(value, s.Cur)))
                Db.Exec("INSERT INTO ValueCounts(ValueGroupId,Kind,At,Value,Expected,Rate,DiffSyp,Note,UserId,Void) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,0)",
                        groupId, opening ? Opening : Count, Now, value, s.HasValue ? (object)Math.Round(s.Expected, 4) : null, rate, diff, note ?? "", Session.User?.Id);
            return Convert.ToInt32(Db.Scalar("SELECT MAX(Id) FROM ValueCounts"));
        }

        /// <summary>تحويل بسعر اليوم. الدولار بأربع منازل (كالأصول الثابتة) فلا يترك فرق ليرات.</summary>
        public static double Exchange(double amount, string from, string to, double rate)
        {
            double v = from == to ? amount : to == "USD" ? amount / rate : amount * rate;
            return Math.Round(v, to == "USD" ? 4 : 2, MidpointRounding.AwayFromZero);
        }

        /// <summary>إلغاء آخر قيمة كُتبت خطأً (تبقى في السجل ملغاة). مرفوض بعد لقطة استلام أو إقفال اعتمد عليها.</summary>
        public static void VoidLast(int groupId, string reason)
        {
            DataRow last = Last(groupId);
            if (last == null) throw new InvalidOperationException("لا توجد قيمة لإلغائها.");
            if ((reason ?? "").Trim() == "") throw new InvalidOperationException("اكتب سبب الإلغاء.");
            if (Db.Scalar("SELECT 1 FROM CapitalSnapshots WHERE IFNULL(Void,0)=0 AND At>=@p0", Convert.ToString(last["At"])) != null)
                throw new InvalidOperationException("هذه القيمة دخلت في لقطة استلام أو إقفال شهري. اكتب قيمة جديدة بدل إلغائها.");
            using (Audit.Scope("إلغاء آخر قيمة: " + Db.Scalar("SELECT Name FROM ValueGroups WHERE Id=@p0", groupId)))
                Db.Exec("UPDATE ValueCounts SET Void=1, VoidReason=@p1, VoidAt=@p2, VoidBy=@p3 WHERE Id=@p0", Convert.ToInt32(last["Id"]), reason.Trim(), Now, Session.User?.Id);
        }

        /// <summary>صنف جديد يُسعَّر عند البيع (مثل نبيذ). إن وُجد صنف مفتوح السعر بنفس الاسم يُعاد رقمه.</summary>
        public static int NewOpenProduct(string name)
        {
            name = (name ?? "").Trim();
            if (name == "") throw new InvalidOperationException("اكتب اسم الصنف.");
            DataTable t = Db.Query("SELECT Id + 0 AS Id, IFNULL(OpenPrice,0) AS OP FROM Products WHERE Name=@p0", name);
            if (t.Rows.Count > 0)
            {
                if (Db.D(t.Rows[0]["OP"]) == 1) return Convert.ToInt32(t.Rows[0]["Id"]);
                throw new InvalidOperationException("يوجد صنف بهذا الاسم يُباع بالعدد. اختر اسماً آخر.");
            }
            using (Audit.Scope("إضافة صنف يُسعَّر عند البيع: " + name))
                Db.Exec("INSERT INTO Products(Name,CostPrice,CostCurrency,SellPrice,Stock,MinStock,Margin,OpenPrice) VALUES(@p0,0,'SYP',0,0,0,@p1,1)", name, ProductsForm.DefaultProfitMargin);
            return Convert.ToInt32(Db.Scalar("SELECT Id FROM Products WHERE Name=@p0", name));
        }
    }

    /// <summary>كتابة قيمة الموجود من بند بسعر الشراء، بأي عملة، مع نتيجة الحساب قبل الحفظ.</summary>
    public class ValueEntryDialog : Form
    {
        readonly ValueGoods.State st;
        readonly bool opening, profits = Session.Can(Perm.Profits);
        readonly TextBox txtAmt = new TextBox { Width = 170, Font = new Font("Segoe UI", 16), TextAlign = HorizontalAlignment.Center };
        readonly ComboBox cmbCur = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80, Font = new Font("Segoe UI", 14) };
        readonly TextBox txtNote = new TextBox { Width = 330 };
        readonly Label lblCalc = new Label { AutoSize = true, MaximumSize = new Size(500, 0), Margin = new Padding(4, 12, 4, 0), Font = new Font("Segoe UI", 11, FontStyle.Bold), ForeColor = Color.DarkGreen };

        public string Result { get; private set; }

        public ValueEntryDialog(int groupId)
        {
            st = ValueGoods.Get(groupId);
            opening = ValueGoods.NextIsOpening(st);
            UI.Rtl(this);
            Text = "قيمة الموجود: " + st.Name;
            Width = 560; Height = 430; StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog; MinimizeBox = false; MaximizeBox = false;
            var fl = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14) };
            fl.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(500, 0), Font = new Font("Segoe UI", 12, FontStyle.Bold),
                Text = "كم قيمة «" + st.Name + "» الموجود الآن في المحل، بسعر الشراء؟" });
            fl.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(500, 0), ForeColor = Color.DimGray, Margin = new Padding(4, 4, 4, 8),
                Text = (st.Items != st.Name ? "يشمل: " + st.Items + ".\n" : "") + (opening ? "قيمة بداية: منها يبدأ الحساب، ولا تدخل في الربح." : "تُقفل الفترة من " + ValueGoods.When(st.LastAt) + " ويُحسب ربحها الحقيقي.") });
            var row = new FlowLayoutPanel { AutoSize = true };
            cmbCur.Items.AddRange(new object[] { "ل.س", "$" });
            cmbCur.SelectedIndex = st.Cur == "USD" ? 1 : 0;
            row.Controls.Add(txtAmt); row.Controls.Add(cmbCur);
            fl.Controls.Add(row);
            fl.Controls.Add(lblCalc);
            fl.Controls.Add(new Label { Text = "ملاحظة (اختياري):", AutoSize = true, Margin = new Padding(4, 12, 4, 0) });
            fl.Controls.Add(txtNote);
            var ok = new Button { Text = "حفظ القيمة", Dock = DockStyle.Bottom, Height = 46, Font = new Font("Segoe UI", 12, FontStyle.Bold), BackColor = Color.FromArgb(200, 230, 200) };
            ok.Click += (a, b) => Save();
            Controls.Add(fl); Controls.Add(ok);
            AcceptButton = ok;
            ScanField.GuardTyping(txtAmt);
            txtAmt.TextChanged += (a, b) => Calc();
            cmbCur.SelectedIndexChanged += (a, b) => Calc();
            Shown += (a, b) => txtAmt.Focus();
            Calc();
        }

        string Cur { get { return cmbCur.SelectedIndex == 1 ? "USD" : "SYP"; } }
        double Value { get { return ValueGoods.Exchange(Db.Num(txtAmt.Text), Cur, st.Cur, Db.Rate); } }

        /// <summary>حساب الفترة إن حُفظت القيمة المكتوبة.</summary>
        string Outcome()
        {
            var p = new ValueGoods.Period { From = st.LastAt, Open = st.LastValue, Left = Value, F = st.F };
            return "أول المدة " + ValueGoods.M(p.Open, st.Cur) + " + مشتريات " + ValueGoods.M(p.F.NetPurchases, st.Cur) + "\nالباقي الآن " + ValueGoods.M(p.Left, st.Cur) +
                   "  ⇐  تكلفة ما بيع " + ValueGoods.M(p.Cogs, st.Cur) + "\nالمبيعات " + ValueGoods.M(p.F.NetSales, st.Cur) + "  ⇐  " + ValueGoodsForm.ProfitText(p, st.Cur);
        }

        void Calc()
        {
            bool any = txtAmt.Text.Trim() != "";
            string other = st.Cur == "USD" ? "SYP" : "USD";
            string s = any ? "= " + ValueGoods.M(Value, st.Cur) + "  (" + ValueGoods.M(ValueGoods.Exchange(Value, st.Cur, other, Db.Rate), other) + " بسعر صرف " + Db.Rate.ToString("0.##", CultureInfo.InvariantCulture) + ")" : "";
            if (any && !opening && profits) s += "\n" + Outcome();
            lblCalc.Text = s;
        }

        void Save()
        {
            if (txtAmt.Text.Trim() == "") { UI.Warn(this, "اكتب القيمة (ولو 0)."); txtAmt.Focus(); return; }
            if (Db.Num(txtAmt.Text) == 0 && !UI.Confirm(this, "القيمة 0: لا يوجد «" + st.Name + "» في المحل الآن. صحيح؟")) return;
            if (!opening && !UI.Confirm(this, "حفظ قيمة «" + st.Name + "»: " + ValueGoods.M(Value, st.Cur) + "؟" + (profits ? "\n\n" + Outcome() : ""))) return;
            try
            {
                string outcome = opening || !profits ? "" : "  " + ValueGoodsForm.ProfitText(new ValueGoods.Period { Open = st.LastValue, Left = Value, F = st.F }, st.Cur) + ".";
                ValueGoods.SetValue(st.Id, Db.Num(txtAmt.Text), Cur, txtNote.Text.Trim());
                Result = "✓ " + st.Name + ": " + ValueGoods.M(Value, st.Cur) + (opening ? " (قيمة بداية)." : "." + outcome);
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex) { UI.Warn(this, ex.Message); }
        }

        /// <summary>يفتح النافذة. يعيد رسالة الحفظ، أو null إن أُلغيت.</summary>
        public static string Ask(IWin32Window owner, int groupId)
        {
            using (var f = new ValueEntryDialog(groupId)) return f.ShowDialog(owner) == DialogResult.OK ? f.Result : null;
        }
    }

    /// <summary>بند جديد أو تعديل بند: الاسم والعملة والأصناف التي يجمعها.</summary>
    public class ValueGroupDialog : Form
    {
        sealed class Item { public int Id; public string Name; public override string ToString() { return Name; } }
        readonly int id;
        readonly TextBox txtName = new TextBox { Width = 330, Font = new Font("Segoe UI", 13) };
        readonly ComboBox cmbCur = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
        readonly CheckedListBox list = new CheckedListBox { Width = 330, Height = 190, CheckOnClick = true };

        public int SavedId { get; private set; }

        public ValueGroupDialog(int groupId, int preset = 0)
        {
            id = groupId;
            UI.Rtl(this);
            Text = id == 0 ? "بند جديد: بضاعة بالقيمة" : "تعديل بند";
            Width = 560; Height = 540; StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog; MinimizeBox = false; MaximizeBox = false;
            var tl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            void Row(string label, Control c) { tl.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(4, 10, 4, 0) }); tl.Controls.Add(c); }
            cmbCur.Items.AddRange(new object[] { "الليرة", "الدولار" });
            cmbCur.SelectedIndex = 0;
            Row("اسم البند:", txtName);
            Row("يُشترى بـ:", cmbCur);
            Row("الأصناف:", list);
            var btnNew = new Button { Text = "صنف جديد يُباع بالمبلغ (مثل نبيذ)...", AutoSize = true, Height = 36, Enabled = Session.Can(Perm.Products) };
            btnNew.Click += (a, b) => NewProduct();
            Row("", btnNew);
            Row("", new Label { AutoSize = true, MaximumSize = new Size(330, 0), ForeColor = Color.DimGray,
                Text = "تظهر هنا فقط الأصناف التي يُكتب مبلغها عند البيع. ضع في البند الواحد كل ما تقدّر قيمته معاً (مثلاً: عرق بلدي = ربع ونص ولتر)." });
            var ok = new Button { Text = "حفظ", Dock = DockStyle.Bottom, Height = 44, Font = new Font("Segoe UI", 12, FontStyle.Bold), BackColor = Color.FromArgb(200, 230, 200) };
            ok.Click += (a, b) => Save();
            Controls.Add(tl); Controls.Add(ok);

            var mine = new List<int>();
            if (id != 0)
            {
                DataRow g = Db.Query("SELECT Name, Currency FROM ValueGroups WHERE Id=@p0", id).Rows[0];
                txtName.Text = Convert.ToString(g["Name"]);
                cmbCur.SelectedIndex = Convert.ToString(g["Currency"]) == "USD" ? 1 : 0;
                foreach (DataRow r in Db.Query("SELECT ProductId FROM ValueGroupItems WHERE ValueGroupId=@p0", id).Rows) mine.Add(Convert.ToInt32(r["ProductId"]));
            }
            else if (preset != 0)
            {
                mine.Add(preset);
                txtName.Text = Convert.ToString(Db.Scalar("SELECT Name FROM Products WHERE Id=@p0", preset));
                object cur = Db.Scalar("SELECT h.Currency FROM PurchaseItems i JOIN Purchases h ON h.Id=i.PurchaseId WHERE i.ProductId=@p0 ORDER BY h.Id DESC LIMIT 1", preset);
                cmbCur.SelectedIndex = Convert.ToString(cur) == "USD" ? 1 : 0;
            }
            foreach (DataRow r in Db.Query("SELECT Id + 0 AS Id, Name FROM Products WHERE IFNULL(OpenPrice,0)=1 AND (Id NOT IN (SELECT ProductId FROM ValueGroupItems) OR Id IN (SELECT ProductId FROM ValueGroupItems WHERE ValueGroupId=@p0)) ORDER BY Name", id).Rows)
            {
                int p = Convert.ToInt32(r["Id"]);
                list.Items.Add(new Item { Id = p, Name = Convert.ToString(r["Name"]) }, mine.Contains(p));
            }
        }

        void NewProduct()
        {
            string name = Prompt.Ask("صنف جديد يُباع بالمبلغ", "اسم الصنف كما تكتبه في فاتورة البيع:", "");
            if (name == null) return;
            try
            {
                int p = ValueGoods.NewOpenProduct(name);
                for (int i = 0; i < list.Items.Count; i++) if (((Item)list.Items[i]).Id == p) { list.SetItemChecked(i, true); return; }
                if (ValueGoods.GroupOf(p) != 0) { UI.Warn(this, "الصنف موجود في بند آخر."); return; }
                list.Items.Add(new Item { Id = p, Name = name.Trim() }, true);
                if (txtName.Text.Trim() == "") txtName.Text = name.Trim();
            }
            catch (Exception ex) { UI.Warn(this, ex.Message); }
        }

        void Save()
        {
            var ids = new List<int>();
            foreach (Item i in list.CheckedItems) ids.Add(i.Id);
            try { SavedId = ValueGoods.SaveGroup(id, txtName.Text, cmbCur.SelectedIndex == 1 ? "USD" : "SYP", ids); DialogResult = DialogResult.OK; }
            catch (Exception ex) { UI.Warn(this, ex.Message); }
        }

        /// <summary>يعيد رقم البند المحفوظ، أو 0 إن أُلغي. preset: صنف يُعلَّم مسبقاً في بند جديد.</summary>
        public static int Ask(IWin32Window owner, int groupId, int preset = 0)
        {
            using (var f = new ValueGroupDialog(groupId, preset)) return f.ShowDialog(owner) == DialogResult.OK ? f.SavedId : 0;
        }
    }

    /// <summary>شاشة البضاعة بالقيمة: البنود وقيمتها الآن، وتحتها حساب فترات البند المحدد وتفصيل الفترة المحددة.</summary>
    public class ValueGoodsForm : Form
    {
        readonly DataGridView grid = new DataGridView(), gridP = new DataGridView(), gridD = new DataGridView();
        readonly Label lblP = Head(), lblD = Head();
        readonly Label lblStatus = new Label { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(8, 9, 8, 0), Font = new Font("Segoe UI", 11, FontStyle.Bold) };
        readonly bool canEdit = Session.Can(Perm.Stocktake), profits = Session.Can(Perm.Profits);
        List<ValueGoods.Period> periods = new List<ValueGoods.Period>();
        bool loading;

        static Label Head() { return new Label { Dock = DockStyle.Top, Height = 34, Padding = new Padding(8, 7, 8, 0), Font = new Font("Segoe UI", 11.5f, FontStyle.Bold), BackColor = Color.FromArgb(250, 246, 225) }; }

        public ValueGoodsForm()
        {
            UI.Rtl(this);
            Text = "بضاعة بالقيمة";
            WindowState = FormWindowState.Maximized;
            foreach (var g in new[] { grid, gridP, gridD })
            {
                UI.SetupGrid(g, true);
                g.AllowUserToAddRows = false; g.MultiSelect = false; g.SelectionMode = DataGridViewSelectionMode.FullRowSelect; g.AutoGenerateColumns = false;
            }
            grid.Dock = DockStyle.Top; grid.Height = 230;
            grid.SelectionChanged += (a, b) => { if (!loading) LoadPeriods(); };
            grid.CellDoubleClick += (a, b) => { if (b.RowIndex >= 0 && canEdit) WriteValue(); };
            gridP.SelectionChanged += (a, b) => { if (!loading) LoadDetails(); };
            gridP.CellFormatting += (a, e) =>
            {
                if (e.RowIndex < 0 || e.RowIndex >= periods.Count || gridP.Columns[e.ColumnIndex].Name != "Profit") return;
                e.CellStyle.ForeColor = periods[e.RowIndex].Running ? Color.DimGray : periods[e.RowIndex].Profit < 0 ? Color.Firebrick : Color.DarkGreen;
            };

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            LossUi.Btn(bar, "كتابة قيمة الموجود الآن...", WriteValue, Color.FromArgb(200, 230, 200)).Enabled = canEdit;
            LossUi.Btn(bar, "بند جديد...", () => EditGroup(true), Color.FromArgb(214, 238, 214)).Enabled = canEdit;
            LossUi.Btn(bar, "تعديل البند...", () => EditGroup(false)).Enabled = canEdit;
            LossUi.Btn(bar, "إلغاء آخر قيمة...", VoidLast, Color.FromArgb(250, 236, 205)).Enabled = canEdit;
            LossUi.Btn(bar, "حذف البند", Remove, Color.FromArgb(245, 215, 215)).Enabled = canEdit;
            LossUi.Btn(bar, "تصدير Excel", Export).Enabled = profits;

            var note = new Label
            {
                Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(8, 6, 8, 0), ForeColor = Color.DimGray,
                Text = "البيع والشراء كالمعتاد. آخر كل شهر اكتب قيمة الباقي بسعر الشراء: تكلفة ما بيع = أول المدة + المشتريات − الباقي، والربح = المبيعات − التكلفة.\n" +
                       "الفترة الجارية تقدير فقط، حتى تكتب قيمة الباقي. القيمة تدخل في رأس المال والإقفال الشهري."
            };
            var split = new Panel { Dock = DockStyle.Fill, Visible = profits };
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 250 };
            bottom.Controls.Add(gridD); bottom.Controls.Add(lblD);
            split.Controls.Add(gridP); split.Controls.Add(lblP); split.Controls.Add(bottom);
            Controls.Add(split); Controls.Add(grid); Controls.Add(note); Controls.Add(lblStatus); Controls.Add(bar);

            LossUi.Col(grid, "Name", "البند", 14);
            LossUi.Col(grid, "Items", "الأصناف", 20);
            LossUi.Col(grid, "Last", "آخر قيمة كُتبت", 13);
            LossUi.Col(grid, "At", "بتاريخ", 13);
            if (profits)
            {
                LossUi.Col(grid, "Buy", "اشتريت بعدها", 12);
                LossUi.Col(grid, "Sell", "بعت بعدها", 12);
                LossUi.Col(grid, "Now", "الباقي (تقدير)", 14);
                LossUi.Col(grid, "Syp", "بالليرة", 12);
            }
            LossUi.Col(gridP, "From", "من", 13);
            LossUi.Col(gridP, "To", "إلى", 13);
            LossUi.Col(gridP, "Open", "أول المدة", 11);
            LossUi.Col(gridP, "Buy", "اشتريت", 11);
            LossUi.Col(gridP, "Left", "الباقي", 12);
            LossUi.Col(gridP, "Cogs", "تكلفة ما بيع", 11);
            LossUi.Col(gridP, "Sell", "بعت", 11);
            LossUi.Col(gridP, "Profit", "النتيجة", 18);
            gridP.Columns["Profit"].DefaultCellStyle.Font = new Font("Segoe UI", 12, FontStyle.Bold);
            LossUi.Col(gridD, "Day", "التاريخ", 14);
            LossUi.Col(gridD, "Kind", "النوع", 10);
            LossUi.Col(gridD, "Txt", "البيان", 40);
            LossUi.Col(gridD, "Amt", "المبلغ (ل.س)", 14, Money.Format);
            Reload();
            if (!canEdit) Status("للعرض فقط: كتابة القيمة تحتاج صلاحية (الجرد).", true);
        }

        void Status(string msg, bool error) { lblStatus.ForeColor = error ? Color.Firebrick : Color.DarkGreen; lblStatus.Text = msg; }

        /// <summary>النتيجة بالكلام: "ربح 340 $ (12%)" أو "خسارة 50 $ (3%)" (إشارة السالب تنقلب بجانب العربي).</summary>
        public static string ProfitText(ValueGoods.Period p, string cur)
        {
            if (Money.Zero(p.Profit)) return "لا ربح ولا خسارة";
            return (p.Profit > 0 ? "ربح " : "خسارة ") + ValueGoods.M(Math.Abs(p.Profit), cur) + (double.IsNaN(p.Pct) ? "" : " (" + Math.Abs(p.Pct * 100).ToString("0.#", CultureInfo.InvariantCulture) + "%)");
        }

        ValueGoods.State Cur()
        {
            var r = LossUi.Current(grid);
            return r == null ? null : (ValueGoods.State)r["S"];
        }

        void Reload(int keep = 0)
        {
            var t = new DataTable();
            t.Columns.Add("S", typeof(object));
            foreach (var c in new[] { "Name", "Items", "Last", "At", "Buy", "Sell", "Now", "Syp" }) t.Columns.Add(c, typeof(string));
            foreach (var s in ValueGoods.All())
                if (s.HasValue)
                    t.Rows.Add(s, s.Name, s.Items, ValueGoods.M(s.LastValue, s.Cur), s.LastAt.Substring(0, 16), ValueGoods.M(s.F.NetPurchases, s.Cur), ValueGoods.M(s.F.NetSales, s.Cur),
                               s.Expected < -0.5 ? "⚠ 0 (بيع أكثر من الموجود: مشتريات لم تُسجَّل؟)" : ValueGoods.M(s.Value, s.Cur), Money.F(s.ValueSyp));
                else t.Rows.Add(s, s.Name, s.Items, "⚠ لم تُكتب بعد", "", "", "", "", "");
            loading = true;
            grid.DataSource = t;
            for (int i = 0; i < grid.Rows.Count; i++) if (keep != 0 && ((ValueGoods.State)t.Rows[i]["S"]).Id == keep) grid.CurrentCell = grid.Rows[i].Cells[0];
            loading = false;
            LoadPeriods();
            if (t.Rows.Count == 0) Status("لا يوجد بنود بعد. اضغط (بند جديد) لكل نوع: موالح، عرق بلدي، نبيذ... ثم اكتب قيمته.", false);
            else if (lblStatus.Text.StartsWith("لا يوجد بنود")) Status("", false);
        }

        void LoadPeriods()
        {
            if (!profits) return;
            var s = Cur();
            periods = s == null ? new List<ValueGoods.Period>() : ValueGoods.Periods(s.Id);
            var t = PeriodTable(s);
            loading = true;
            gridP.DataSource = t;
            loading = false;
            lblP.Text = s == null ? "" : !s.HasValue ? "«" + s.Name + "»: اكتب قيمته الموجودة الآن ليبدأ الحساب." : "حساب «" + s.Name + "»: كل سطر فترة بين تقديرين، والأول هو الفترة الجارية";
            LoadDetails();
        }

        DataTable PeriodTable(ValueGoods.State s)
        {
            var t = new DataTable();
            foreach (var c in new[] { "From", "To", "Open", "Buy", "Left", "Cogs", "Sell", "Profit" }) t.Columns.Add(c, typeof(string));
            foreach (var p in periods)
                t.Rows.Add(p.From.Substring(0, 16), p.Running ? "الآن" : p.To.Substring(0, 16), ValueGoods.M(p.Open, s.Cur), ValueGoods.M(p.F.NetPurchases, s.Cur),
                           p.Running ? "؟" : ValueGoods.M(p.Left, s.Cur), p.Running ? "؟" : ValueGoods.M(p.Cogs, s.Cur), ValueGoods.M(p.F.NetSales, s.Cur),
                           p.Running ? "اكتب قيمة الباقي لتظهر" : ProfitText(p, s.Cur));
            return t;
        }

        void LoadDetails()
        {
            if (!profits) return;
            var s = Cur();
            int i = gridP.CurrentRow == null ? -1 : gridP.CurrentRow.Index;
            if (s == null || i < 0 || i >= periods.Count) { gridD.DataSource = null; lblD.Text = ""; return; }
            var p = periods[i];
            gridD.DataSource = ValueGoods.Details(s.Id, p.From, p.To);
            lblD.Text = "تفصيل الفترة من " + ValueGoods.When(p.From) + " إلى " + (p.Running ? "الآن" : ValueGoods.When(p.To));
        }

        void WriteValue()
        {
            var s = Cur();
            if (s == null) { Status("اختر بنداً (أو أضف بنداً جديداً).", true); return; }
            string r = ValueEntryDialog.Ask(this, s.Id);
            if (r == null) return;
            Reload(s.Id);
            Status(r, false);
        }

        void EditGroup(bool isNew)
        {
            var s = isNew ? null : Cur();
            if (!isNew && s == null) { Status("اختر بنداً.", true); return; }
            int id = ValueGroupDialog.Ask(this, isNew ? 0 : s.Id);
            if (id == 0) return;
            Reload(id);
            Status("✓ حُفظ البند." + (isNew ? " اكتب الآن قيمة الموجود منه." : ""), false);
        }

        void VoidLast()
        {
            var s = Cur();
            if (s == null || !s.HasValue) { Status("لا توجد قيمة لإلغائها.", true); return; }
            string reason = Prompt.Ask("إلغاء آخر قيمة", "«" + s.Name + "»: " + ValueGoods.M(s.LastValue, s.Cur) + " (" + ValueGoods.When(s.LastAt) + ").\nتبقى في سجل التعديلات. سبب الإلغاء:", "");
            if (reason == null) return;
            try { ValueGoods.VoidLast(s.Id, reason); Reload(s.Id); Status("أُلغيت آخر قيمة لـ «" + s.Name + "».", false); }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        void Remove()
        {
            var s = Cur();
            if (s == null) { Status("اختر بنداً.", true); return; }
            if (!UI.Confirm(this, "حذف البند «" + s.Name + "» من هذه الشاشة؟\nالأصناف نفسها ومبيعاتها ومشترياتها تبقى كما هي.")) return;
            try { ValueGoods.RemoveGroup(s.Id); Reload(); Status("حُذف البند.", false); }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        void Export()
        {
            var s = Cur();
            if (s == null || periods.Count == 0) { Status("لا يوجد ما يُصدَّر.", true); return; }
            var t = PeriodTable(s);
            string[] ar = { "من", "إلى", "أول المدة", "اشتريت", "الباقي", "تكلفة ما بيع", "بعت", "النتيجة" };
            for (int i = 0; i < ar.Length; i++) t.Columns[i].ColumnName = ar[i];
            var d = ValueGoods.Details(s.Id, periods[periods.Count - 1].From, periods[0].To);
            string[] dr = { "التاريخ", "النوع", "البيان", "المبلغ (ل.س)" };
            for (int i = 0; i < dr.Length; i++) d.Columns[i].ColumnName = dr[i];
            ExcelExport.Save(this, "بضاعة_بالقيمة_" + s.Name.Replace(' ', '_'), new ExcelSheet { Name = "الفترات", Table = t, Title = s.Name }, new ExcelSheet { Name = "التفصيل", Table = d });
        }
    }
}
