using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// تقرير الاستلام: ما جرى على الجهاز الآخر منذ آخر وردية لهذا الجهاز.
    /// يُفتح تلقائياً بعد كل استلام، ومن زر «تقرير الاستلام» في الشاشة الرئيسية.
    /// الورديات المستلمة = أحدث الورديات المسجّلة باسم جهاز آخر، المتتالية حتى آخر وردية لهذا الجهاز.
    /// </summary>
    public static class HandoverReport
    {
        public static readonly string[] Tables = { "Sales", "Payments", "Expenses", "SaleReturns", "Purchases", "PurchaseReturns" };

        public static string ThisMachine()
        {
            var cfg = SyncConfig.Load();
            return string.IsNullOrWhiteSpace(cfg.Machine) ? Environment.MachineName : cfg.Machine;
        }

        /// <summary>الورديات المستلمة، من الأقدم للأحدث.</summary>
        public static List<DataRow> ReceivedShifts(string machine)
        {
            var all = Db.Query("SELECT sh.Id + 0 AS ShiftId, sh.Machine, sh.StartAt, sh.EndAt, sh.Invoices, sh.NetSales, sh.CashExpected, sh.CashCounted, sh.Marks, IFNULL(u.Name,'') AS UName " +
                               "FROM Shifts sh LEFT JOIN Users u ON u.Id=sh.UserId ORDER BY sh.Id DESC");
            var res = new List<DataRow>();
            int i = 0;
            // وردية هذا الجهاز الحالية لا تُسجَّل قبل إغلاقها، فأعلى السجل غالباً ورديات الجهاز الآخر.
            // نتخطى ورديات هذا الجهاز في الأعلى (إن فُتح التقرير بعد إغلاق وردية دون استلام جديد).
            while (i < all.Rows.Count && SameMachine(all.Rows[i], machine)) i++;
            for (; i < all.Rows.Count && !SameMachine(all.Rows[i], machine); i++) res.Add(all.Rows[i]);
            res.Reverse();
            return res;
        }

        static bool SameMachine(DataRow r, string machine)
        {
            return string.Equals(Convert.ToString(r["Machine"]), machine, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>نطاق أرقام كل جدول يغطي الورديات المستلمة كلها: (أول "من"، آخر "إلى"].</summary>
        public static Dictionary<string, long[]> Ranges(List<DataRow> shifts)
        {
            var r = new Dictionary<string, long[]>();
            if (shifts.Count == 0) return r;
            bool oldWithoutMarks = false;
            foreach (var sh in shifts)
            {
                var m = ShiftDetailsForm.ParseMarks(Convert.ToString(sh["Marks"]));
                if (m.Count == 0) { oldWithoutMarks = true; continue; }
                foreach (var kv in m)
                {
                    if (!r.ContainsKey(kv.Key)) r[kv.Key] = new[] { kv.Value[0], kv.Value[1] };
                    else { r[kv.Key][0] = Math.Min(r[kv.Key][0], kv.Value[0]); r[kv.Key][1] = Math.Max(r[kv.Key][1], kv.Value[1]); }
                }
            }
            // ورديات قديمة بلا نطاقات (قبل حفظها): نبدأ من أول السجل كي لا يضيع شيء منها
            foreach (string t in Tables)
            {
                long to = Convert.ToInt64(Db.Scalar("SELECT IFNULL(MAX(Id),0) FROM " + t));
                if (!r.ContainsKey(t)) r[t] = new long[] { 0, oldWithoutMarks ? to : 0 };
                if (oldWithoutMarks) r[t][0] = 0;
            }
            return r;
        }

        public sealed class Stats
        {
            public long Invoices;
            public double Net, Paid, Credit, Discount, Cogs, RetTotal, RetCost, RetCash, Expenses, CustPay;
            public double Revenue { get { return Net - RetTotal; } }               // صافي المبيعات بعد المرتجعات
            public double Gross { get { return Revenue - (Cogs - RetCost); } }     // مجمل الربح
            public double NetProfit { get { return Gross - Expenses; } }           // بعد المصاريف
        }

        /// <summary>where(جدول، اسم مستعار) يعيد شرط SQL، وprm(جدول) معاملاته @p0.. لذلك الشرط بالضبط.</summary>
        public static Stats Compute(Func<string, string, string> where, Func<string, object[]> prm)
        {
            string ws = where("Sales", "s"), wr = where("SaleReturns", "r"), wx = where("Expenses", "x"), wp = where("Payments", "py");
            object[] ps = prm("Sales"), pr = prm("SaleReturns"), px = prm("Expenses"), pp = prm("Payments");
            var st = new Stats();
            DataRow s = Db.Query("SELECT COUNT(*) AS N, IFNULL(SUM(s.Net),0) AS Net, IFNULL(SUM(s.Paid),0) AS Paid, IFNULL(SUM(s.Remaining),0) AS Rem, IFNULL(SUM(s.Discount),0) AS Disc FROM Sales s WHERE " + ws, ps).Rows[0];
            st.Invoices = Convert.ToInt64(s["N"]);
            st.Net = Db.D(s["Net"]); st.Paid = Db.D(s["Paid"]); st.Credit = Db.D(s["Rem"]); st.Discount = Db.D(s["Disc"]);
            st.Cogs = Db.D(Db.Scalar("SELECT IFNULL(SUM(si.Qty*" + Sql.Cost("si") + "),0) FROM SaleItems si JOIN Sales s ON s.Id=si.SaleId WHERE " + ws, ps));
            DataRow r = Db.Query("SELECT IFNULL(SUM(r.Total),0) AS T, IFNULL(SUM(r.RefundCash),0) AS C FROM SaleReturns r WHERE " + wr, pr).Rows[0];
            st.RetTotal = Db.D(r["T"]); st.RetCash = Db.D(r["C"]);
            st.RetCost = Db.D(Db.Scalar("SELECT IFNULL(SUM(ri.Qty*" + Sql.Cost("ri") + "),0) FROM SaleReturnItems ri JOIN SaleReturns r ON r.Id=ri.ReturnId WHERE " + wr, pr));
            st.Expenses = Db.D(Db.Scalar("SELECT IFNULL(SUM(x.Amount),0) FROM Expenses x WHERE " + wx, px));
            st.CustPay = Db.D(Db.Scalar("SELECT IFNULL(SUM(py.Amount),0) FROM Payments py WHERE py.PartyType='C' AND IFNULL(py.WriteOff,0)=0 AND " + wp, pp));
            return st;
        }

        public static Stats ForRanges(Dictionary<string, long[]> ranges)
        {
            Func<string, long[]> R = t => ranges.ContainsKey(t) ? ranges[t] : new long[] { 0, 0 };
            return Compute((t, a) => a + ".Id>@p0 AND " + a + ".Id<=@p1", t => new object[] { R(t)[0], R(t)[1] });
        }

        public static Stats ForDay(DateTime day)
        {
            string d = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return Compute((t, a) => "substr(" + a + ".Date,1,10)=@p0", t => new object[] { d });
        }

        public static Stats AllTime()
        {
            return Compute((t, a) => "1=1", t => new object[0]);
        }

        /// <summary>كل أصناف فواتير البيع في النطاق، مع سطر لخصم كل فاتورة.</summary>
        public static DataTable SaleLines(long from, long to, bool profits)
        {
            string profitCol = profits ? ", si.Qty*(si.UnitPrice-" + Sql.Cost("si") + ") AS \"الربح\"" : "";
            string profitDisc = profits ? ", -s.Discount" : "";
            // "s.Id + 0" لا "s.Id": DataTable.Load يجعل Id الخام مفتاحاً فيدمج الأسطر
            var t = Db.Query(
                "SELECT s.Id + 0 AS \"الفاتورة\", substr(s.Date,1,16) AS \"الوقت\", IFNULL(c.Name,'نقدي') AS \"الزبون\", IFNULL(u.Name,'') AS \"المستخدم\", " +
                "si.Name AS \"الصنف\", si.Qty AS \"الكمية\", si.UnitPrice AS \"السعر\", si.Qty*si.UnitPrice AS \"المبلغ\"" + profitCol + ", si.Id + 0 AS O " +
                "FROM SaleItems si JOIN Sales s ON s.Id=si.SaleId LEFT JOIN Customers c ON c.Id=s.CustomerId LEFT JOIN Users u ON u.Id=s.UserId " +
                "WHERE s.Id>@p0 AND s.Id<=@p1 " +
                "UNION ALL SELECT s.Id + 0, substr(s.Date,1,16), IFNULL(c.Name,'نقدي'), IFNULL(u.Name,''), '— خصم على الفاتورة', NULL, NULL, -s.Discount" + profitDisc + ", 999999999 " +
                "FROM Sales s LEFT JOIN Customers c ON c.Id=s.CustomerId LEFT JOIN Users u ON u.Id=s.UserId " +
                "WHERE s.Id>@p0 AND s.Id<=@p1 AND IFNULL(s.Discount,0)>0 " +
                "ORDER BY 1, O", from, to);
            t.PrimaryKey = new DataColumn[0];
            t.Columns.Remove("O");
            return t;
        }
    }

    public class HandoverReportForm : Form
    {
        static readonly Font Bold = new Font("Segoe UI", 11, FontStyle.Bold);

        public HandoverReportForm()
        {
            UI.Rtl(this);
            Text = "تقرير الاستلام";
            WindowState = FormWindowState.Maximized;

            string machine = HandoverReport.ThisMachine();
            var shifts = HandoverReport.ReceivedShifts(machine);
            bool profits = Session.Can(Perm.Profits);
            Func<double, string> n = v => v.ToString(ShopManager.Money.Format);

            // ---- العنوان ----
            var head = new Label
            {
                Dock = DockStyle.Top, Height = 78, Padding = new Padding(14, 8, 14, 0),
                Font = new Font("Segoe UI", 13, FontStyle.Bold), BackColor = Color.FromArgb(221, 235, 247)
            };
            if (shifts.Count == 0)
                head.Text = "لا توجد ورديات من جهاز آخر بعد آخر وردية لهذا الجهاز (" + machine + ").\nالأرقام أدناه لليوم وللكلي فقط.";
            else
            {
                DataRow first = shifts[0], last = shifts[shifts.Count - 1];
                var users = shifts.Select(r => Convert.ToString(r["UName"])).Where(s => s != "").Distinct();
                head.Text = "استلمت من جهاز «" + last["Machine"] + "»" + (users.Any() ? " (المستخدم: " + string.Join("، ", users) + ")" : "") +
                            "   |   عدد الورديات: " + shifts.Count + "\n" +
                            "من " + Convert.ToString(first["StartAt"]) + "   إلى " + Convert.ToString(last["EndAt"]) + "   (آخر تسليم)";
            }

            var ranges = HandoverReport.Ranges(shifts);
            var recv = shifts.Count > 0 ? HandoverReport.ForRanges(ranges) : null;
            var today = HandoverReport.ForDay(Clock.Today);
            // المحل يغلق قرب منتصف الليل، فمن يستلم صباحاً يحتاج أرقام الأمس
            var yesterday = HandoverReport.ForDay(Clock.Today.AddDays(-1));
            var all = HandoverReport.AllTime();
            Func<DateTime, string> day = d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            // ---- الملخص: الورديات المستلمة | اليوم | أمس | الكلي ----
            var sum = new DataTable();
            sum.Columns.Add("البند");
            sum.Columns.Add("الورديات المستلمة");
            sum.Columns.Add("اليوم (" + day(Clock.Today) + ")");
            sum.Columns.Add("أمس (" + day(Clock.Today.AddDays(-1)) + ")");
            sum.Columns.Add("الكلي (منذ بدء البرنامج)");
            Action<string, Func<HandoverReport.Stats, string>> row = (label, f) =>
                sum.Rows.Add(label, recv == null ? "—" : f(recv), f(today), f(yesterday), f(all));
            row("عدد فواتير البيع", s => s.Invoices.ToString());
            row("صافي المبيعات (بعد الخصم والمرتجعات)", s => n(s.Revenue));
            row("   منها مقبوض نقداً", s => n(s.Paid));
            row("   منها دَين على الزبائن", s => n(s.Credit));
            row("الخصومات على الفواتير", s => n(s.Discount));
            row("مرتجعات المبيعات", s => n(s.RetTotal));
            row("دفعات الزبائن (تسديد ديون)", s => n(s.CustPay));
            row("المصاريف", s => n(s.Expenses));
            if (profits)
            {
                row("إجمالي الربح (مجمل الربح)", s => n(s.Gross));
                row("صافي الربح (بعد المصاريف)", s => n(s.NetProfit));
            }
            if (shifts.Count > 0)
            {
                double expected = shifts.Sum(r => Db.D(r["CashExpected"]));
                bool anyCounted = shifts.Any(r => !(r["CashCounted"] is DBNull));
                double counted = shifts.Sum(r => Db.D(r["CashCounted"]));
                sum.Rows.Add("المتوقع بالصندوق (من تسليم الورديات)", n(expected), "", "", "");
                if (anyCounted) sum.Rows.Add("المعدود بالصندوق عند التسليم", n(counted), "", "", "");
            }

            // ---- الصفحات: الملخص أولاً، ثم التفاصيل؛ كل صفحة بكامل ارتفاع الشاشة ----
            var tabs = new TabControl { Dock = DockStyle.Fill, RightToLeftLayout = true, Font = new Font("Segoe UI", 11) };
            long[] sr = ranges.ContainsKey("Sales") ? ranges["Sales"] : new long[] { 0, 0 };
            var gSum = AddTab(tabs, "الملخص: الصافي والربح");
            gSum.RowTemplate.Height = 34;
            gSum.ColumnHeadersDefaultCellStyle.Font = Bold;
            var gItems = AddTab(tabs, "أصناف المبيعات (فاتورة فاتورة)");
            var gMoves = AddTab(tabs, "كل الحركات وأثرها على الصندوق");
            var gShifts = AddTab(tabs, "الورديات المستلمة");

            var close = new Button { Text = "إغلاق", Dock = DockStyle.Bottom, Height = 44, Font = Bold };
            close.Click += (a, b) => Close();
            CancelButton = close;

            Controls.Add(tabs);
            Controls.Add(head);
            Controls.Add(close);

            // DataSource بعد إضافة الجداول للنافذة، وإلا لا تُنشأ الأعمدة
            gSum.DataSource = sum;
            UI.Col(gSum, 0).FillWeight = 160;
            for (int i = 1; i < sum.Columns.Count; i++) UI.Col(gSum, i).DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            foreach (DataGridViewRow r in gSum.Rows)
            {
                string label = Convert.ToString(r.Cells[0].Value);
                if (label.StartsWith("صافي المبيعات") || label.StartsWith("إجمالي الربح") || label.StartsWith("صافي الربح"))
                { r.DefaultCellStyle.Font = Bold; r.DefaultCellStyle.BackColor = Color.LightYellow; }
            }
            gSum.ClearSelection();

            gItems.DataSource = HandoverReport.SaleLines(sr[0], sr[1], profits);
            Money(gItems, "السعر", "المبلغ", "الربح");
            if (gItems.Columns["الكمية"] != null) gItems.Columns["الكمية"].DefaultCellStyle.Format = "0.##";
            if (gItems.Columns["الصنف"] != null) gItems.Columns["الصنف"].FillWeight = 180;
            // فواصل بصرية بين الفواتير: لون متناوب لكل فاتورة
            long prev = -1; bool shade = false;
            foreach (DataGridViewRow r in gItems.Rows)
            {
                long id = Convert.ToInt64(r.Cells["الفاتورة"].Value);
                if (id != prev) { shade = !shade; prev = id; }
                if (shade) r.DefaultCellStyle.BackColor = Color.FromArgb(243, 247, 252);
                if (Convert.ToString(r.Cells["الصنف"].Value).StartsWith("—")) r.DefaultCellStyle.ForeColor = Color.Firebrick;
            }

            gMoves.DataSource = shifts.Count > 0 ? ShiftDetailsForm.Moves(ranges) : new DataTable();
            Money(gMoves, "المبلغ", "أثرها على الصندوق");
            if (gMoves.Columns["البيان"] != null) gMoves.Columns["البيان"].FillWeight = 160;

            var tShifts = new DataTable();
            foreach (var c in new[] { "من", "إلى", "الجهاز", "المستخدم", "عدد الفواتير", "صافي المبيعات", "المتوقع بالصندوق", "المعدود" }) tShifts.Columns.Add(c);
            foreach (var r in shifts)
                tShifts.Rows.Add(r["StartAt"], r["EndAt"], r["Machine"], r["UName"], r["Invoices"], n(Db.D(r["NetSales"])), n(Db.D(r["CashExpected"])),
                                 r["CashCounted"] is DBNull ? "—" : n(Db.D(r["CashCounted"])));
            gShifts.DataSource = tShifts;
        }

        static DataGridView AddTab(TabControl tabs, string title)
        {
            var page = new TabPage(title) { RightToLeft = RightToLeft.Yes };
            var g = new DataGridView();
            UI.SetupGrid(g, true);
            page.Controls.Add(g);
            tabs.TabPages.Add(page);
            return g;
        }

        static void Money(DataGridView g, params string[] cols)
        {
            foreach (var c in cols)
                if (g.Columns[c] != null)
                {
                    g.Columns[c].DefaultCellStyle.Format = ShopManager.Money.Format;
                    g.Columns[c].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
                }
        }
    }
}
