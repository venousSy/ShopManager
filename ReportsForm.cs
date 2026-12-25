using System;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>الأرباح (للفترة) + رأس المال (الحالي) + المخزون الافتتاحي. للقراءة فقط.
    /// أفضل الأصناف والنواقص في صفحتين مستقلتين.</summary>
    public class ReportsForm : Form
    {
        readonly DateTimePicker dtFrom = new DateTimePicker();
        readonly DateTimePicker dtTo = new DateTimePicker();
        readonly DataGridView grid = new DataGridView();

        public ReportsForm()
        {
            UI.Rtl(this);
            Text = "التقارير والأرباح";
            WindowState = FormWindowState.Maximized;

            UI.SetupGrid(grid, true);

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 62, Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            dtFrom.Format = DateTimePickerFormat.Short;
            dtTo.Format = DateTimePickerFormat.Short;
            dtFrom.Margin = new Padding(4, 10, 4, 0);
            dtTo.Margin = new Padding(4, 10, 4, 0);
            dtFrom.Value = new DateTime(Clock.Today.Year, Clock.Today.Month, 1);
            dtTo.Value = Clock.Today;
            var btn = new Button { Text = "عرض التقرير", AutoSize = true, Margin = new Padding(12, 8, 4, 0) };
            btn.Click += (a, b) => ReloadAll();
            bar.Controls.Add(UI.Lbl("من:")); bar.Controls.Add(dtFrom);
            bar.Controls.Add(UI.Lbl("إلى:")); bar.Controls.Add(dtTo);
            bar.Controls.Add(btn);
            var btnSnap = new Button { Text = "لقطة الاستلام (رأس المال عند بدء الشراكة)", AutoSize = true, Margin = new Padding(24, 8, 4, 0), BackColor = Color.FromArgb(250, 236, 205) };
            btnSnap.Click += (a, b) => UI.ShowPage(new TakeoverForm(), ReloadAll);
            bar.Controls.Add(btnSnap);

            Controls.Add(grid);
            Controls.Add(bar);
            ReloadAll();
        }

        static string Fmt(double v) { return v.ToString(Money.Format); }

        void ReloadAll()
        {
            string d1 = dtFrom.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string d2 = dtTo.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            double rate = Db.Rate;

            // ---- الأرباح للفترة ----
            double revenue = Db.D(Db.Scalar("SELECT IFNULL(SUM(Net),0) FROM Sales WHERE substr(Date,1,10) BETWEEN @p0 AND @p1", d1, d2));
            long invoices = Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM Sales WHERE substr(Date,1,10) BETWEEN @p0 AND @p1", d1, d2));
            double cogs = Db.D(Db.Scalar("SELECT IFNULL(SUM(si.Qty*" + Sql.Cost("si") + "),0) FROM SaleItems si JOIN Sales s ON s.Id=si.SaleId WHERE substr(s.Date,1,10) BETWEEN @p0 AND @p1", d1, d2));
            // منها تكلفة مقدّرة: سطور بلا سعر شراء (Sql.Cost)
            double cogsEst = Db.D(Db.Scalar("SELECT IFNULL(SUM(si.Qty*" + Sql.Cost("si") + "),0) FROM SaleItems si JOIN Sales s ON s.Id=si.SaleId WHERE IFNULL(si.UnitCost,0)<=0 AND substr(s.Date,1,10) BETWEEN @p0 AND @p1", d1, d2));
            double expenses = Db.D(Db.Scalar("SELECT IFNULL(SUM(Amount),0) FROM Expenses WHERE substr(Date,1,10) BETWEEN @p0 AND @p1", d1, d2));
            double retTotal = Db.D(Db.Scalar("SELECT IFNULL(SUM(Total),0) FROM SaleReturns WHERE substr(Date,1,10) BETWEEN @p0 AND @p1", d1, d2));
            double retCost = Db.D(Db.Scalar("SELECT IFNULL(SUM(ri.Qty*" + Sql.Cost("ri") + "),0) FROM SaleReturnItems ri JOIN SaleReturns r ON r.Id=ri.ReturnId WHERE substr(r.Date,1,10) BETWEEN @p0 AND @p1", d1, d2));
            revenue -= retTotal;
            cogs -= retCost;
            double gross = revenue - cogs;
            // فروق الجرد المثبّت في الفترة (الافتتاحي وتصحيح الأرصدة السالبة لا تدخل في الربح)
            Stocktake.PeriodDiffs(d1, d2, out double countShort, out double countSurplus, out double countNegFix);
            // التالف والديون المعدومة (Losses.cs). الهدايا داخلة أصلاً في تكلفة المباع: سطر للعرض فقط
            Losses.PeriodTotals(d1, d2, out double damages, out double badDebts, out double gifts);
            // الأصول الثابتة: شراؤها ليس مصروفاً (سطر للعرض)؛ خسارة بيعها أو شطبها تُخصم في شهر البيع
            double assetLoss = Assets.PeriodDisposalLoss(d1, d2), assetBought = Assets.PeriodBought(d1, d2);
            // البضاعة بالقيمة (موالح...): الباقي الذي كتبه المستخدم مقابل المتوقع من نسبة الربح المقدّرة
            double valueDiff = ValueGoods.PeriodDiff(d1, d2);
            double netProfit = gross - expenses - countShort + countSurplus + valueDiff - damages - badDebts - assetLoss;

            // ---- رأس المال (حتى الآن): الحساب في Capital.cs ----
            var cf = Capital.Now();
            DataRow snap = Capital.ActiveTakeover();
            double openCash = Db.Num(Db.Get("opening_cash", "0"));
            double openCapSet = Db.Num(Db.Get("opening_capital", "0"));
            double openStock = Db.Num(Db.Get("opening_stock_value", "0"));
            string openStockDate = Db.Get("opening_stock_date", "");
            string openStockItems = Db.Get("opening_stock_items", "");
            // الديون المستوردة = الأرصدة الافتتاحية + صافي الدفتر القديم (أسطر الشيت)
            double openingDebts = Db.D(Db.Scalar("SELECT IFNULL((SELECT SUM(OpeningBalance) FROM Customers),0) + IFNULL((SELECT SUM(IFNULL(Debit,0) - IFNULL(Credit,0)) FROM CustomerLedger),0)"));
            double openCap = snap != null ? Db.D(snap["Capital"]) : openCapSet > 0 ? openCapSet : openCash + openStock + openingDebts;

            var t = new DataTable();
            t.Columns.Add("البند");
            t.Columns.Add("القيمة");
            t.Rows.Add("الأرباح عن الفترة: " + d1 + " إلى " + d2, "");
            t.Rows.Add("عدد فواتير البيع", invoices.ToString());
            t.Rows.Add("صافي المبيعات (بعد الخصم وبعد خصم المرتجعات)", Fmt(revenue) + " ل.س");
            if (retTotal > 0) t.Rows.Add("منها مرتجعات مبيعات مخصومة", Fmt(retTotal) + " ل.س");
            t.Rows.Add("تكلفة البضاعة المباعة", Fmt(cogs) + " ل.س");
            if (cogsEst >= 0.5) t.Rows.Add("   منها تكلفة مقدّرة لبيعات بلا سعر شراء (باعتبار ربحها 15%)", Fmt(cogsEst) + " ل.س");
            t.Rows.Add("مجمل الربح", Fmt(gross) + " ل.س");
            if (gifts != 0) t.Rows.Add("منها تكلفة الهدايا (داخلة في تكلفة المباع)", Fmt(gifts) + " ل.س");
            t.Rows.Add("المصاريف", Fmt(expenses) + " ل.س");
            foreach (DataRow er in Db.Query("SELECT IFNULL(NULLIF(Category,''),'بلا نوع') AS C, SUM(Amount) AS A FROM Expenses WHERE substr(Date,1,10) BETWEEN @p0 AND @p1 GROUP BY 1 ORDER BY 2 DESC", d1, d2).Rows)
                t.Rows.Add("    " + er["C"], Fmt(Db.D(er["A"])) + " ل.س");
            if (damages != 0) t.Rows.Add("التالف ومنتهي الصلاحية (بسعر الشراء)", Fmt(damages) + " ل.س");
            if (badDebts != 0) t.Rows.Add("ديون معدومة مشطوبة", Fmt(badDebts) + " ل.س");
            if (Math.Abs(assetLoss) >= 0.5) t.Rows.Add(assetLoss > 0 ? "خسارة بيع أو شطب أصول ثابتة" : "ربح بيع أصول ثابتة (يُضاف)", Fmt(Math.Abs(assetLoss)) + " ل.س");
            if (countShort != 0) t.Rows.Add("نقص الجرد (بسعر الشراء)", Fmt(countShort) + " ل.س");
            if (countSurplus != 0) t.Rows.Add("زيادة الجرد (بسعر الشراء)", Fmt(countSurplus) + " ل.س");
            if (Math.Abs(valueDiff) >= 0.5) t.Rows.Add(valueDiff > 0 ? "بضاعة بالقيمة: الباقي أكثر من المتوقع (يُضاف)" : "بضاعة بالقيمة: الباقي أقل من المتوقع (يُخصم)", Fmt(Math.Abs(valueDiff)) + " ل.س");
            if (countNegFix != 0) t.Rows.Add("تصحيح أرصدة سالبة بالجرد (مشتريات لم تُسجَّل، لا يدخل في الربح)", Fmt(countNegFix) + " ل.س");
            t.Rows.Add("صافي الربح", Fmt(netProfit) + " ل.س");
            if (assetBought > 0) t.Rows.Add("شراء أصول ثابتة في الفترة (رفوف ومعدات: تُضاف لرأس المال، لا تُخصم من الربح)", Fmt(assetBought) + " ل.س");
            t.Rows.Add("هامش صافي الربح", revenue > 0 ? (netProfit / revenue * 100).ToString("0.#") + " %" : "-");

            if (snap != null)
            {
                string at = Convert.ToString(snap["At"]);
                t.Rows.Add("لقطة الاستلام (بداية الشراكة): " + at.Substring(0, 16), "");
                t.Rows.Add("رأس المال عند الاستلام", Fmt(Db.D(snap["Capital"])) + " ل.س");
                t.Rows.Add("بالدولار (سعر الصرف يومها " + Db.D(snap["Rate"]).ToString("0.##", CultureInfo.InvariantCulture) + ")", Db.D(snap["CapitalUsd"]).ToString("#,0.##", CultureInfo.InvariantCulture) + " $");
            }
            else
            {
                t.Rows.Add("المخزون الافتتاحي (عند بدء العمل)", "");
                if (openStock > 0)
                    t.Rows.Add("قيمة المخزون الافتتاحي" + (openStockDate != "" ? " (معتمد بتاريخ " + openStockDate + (openStockItems != "" ? "، " + openStockItems + " صنف" : "") + ")" : ""), Fmt(openStock) + " ل.س");
                else
                    t.Rows.Add("قيمة المخزون الافتتاحي", "غير معتمد بعد: اعمل جرداً افتتاحياً ثم (لقطة الاستلام) من الزر أعلاه");
                t.Rows.Add("النقد الافتتاحي في الصندوق", Fmt(openCash) + " ل.س");
                if (openingDebts != 0) t.Rows.Add("ديون الزبائن المستوردة من الدفتر القديم", Fmt(openingDebts) + " ل.س");
                t.Rows.Add("رأس المال المبدئي" + (openCapSet > 0 ? " (من الإعدادات)" : " (محسوب: النقد الافتتاحي + المخزون الافتتاحي + الديون المستوردة)"), Fmt(openCap) + " ل.س");
            }

            t.Rows.Add("رأس المال (حتى الآن)", "");
            t.Rows.Add("قيمة المخزون الحالي بسعر الشراء (" + cf.StockItems + " صنف)", Fmt(cf.StockValue) + " ل.س");
            if (cf.ByValueText != "") t.Rows.Add("   منها بضاعة بالقيمة: " + cf.ByValueText, Fmt(cf.ByValue) + " ل.س");
            if (cf.ByValueMissing != "") t.Rows.Add("   ⚠ بضاعة بالقيمة لم تُكتب قيمتها (قيمتها 0)", cf.ByValueMissing);
            if (cf.NegativeItems > 0) t.Rows.Add("   ⚠ أصناف مخزونها سالب (لا تُحسب، صحّحها بالجرد)", cf.NegativeItems.ToString());
            if (cf.NoCostInStock > 0) t.Rows.Add("   ⚠ أصناف في المخزون بلا سعر شراء (قيمتها 0)", cf.NoCostInStock.ToString());
            if (cf.AssetCount > 0) t.Rows.Add("الأصول الثابتة (" + cf.AssetCount + "، بسعر الشراء بالدولار)", Fmt(cf.Assets) + " ل.س");
            if (cf.Uncounted > 0) t.Rows.Add("بضاعة غير مجرودة (تقدير لقطة الاستلام، حتى أول جرد كامل)", Fmt(cf.Uncounted) + " ل.س");
            t.Rows.Add("النقد في الصندوق (محسوب" + (snap != null ? " من نقد الاستلام" : "") + ")", Fmt(cf.Cash) + " ل.س");
            t.Rows.Add("ديون الزبائن (لنا)", Fmt(cf.CustDebt) + " ل.س");
            t.Rows.Add("   منها ديون مجمّدة (مضى عليها أكثر من " + Db.FreezeDays + " يوماً بلا حركة)", Fmt(cf.FrozenDebt) + " ل.س");
            t.Rows.Add("ديون الموردين بالدولار (علينا)", cf.SupUsd.ToString("N2") + " $");
            t.Rows.Add("ديون الموردين بالليرة (علينا)", Fmt(cf.SupSyp) + " ل.س");
            t.Rows.Add("ديون الموردين (المعادل بالليرة بسعر الصرف الحالي)", Fmt(cf.SupDebt) + " ل.س");
            t.Rows.Add("رأس المال الحالي", Fmt(cf.Capital) + " ل.س");
            t.Rows.Add("رأس المال الحالي بالدولار (سعر الصرف " + cf.Rate.ToString("0.##", CultureInfo.InvariantCulture) + ")", cf.CapitalUsd.ToString("#,0.##", CultureInfo.InvariantCulture) + " $");
            t.Rows.Add(snap != null ? "النمو منذ الاستلام" : "النمو (الحالي − المبدئي)", Fmt(cf.Capital - openCap) + " ل.س" +
                       (snap != null ? "   |   " + (cf.CapitalUsd - Db.D(snap["CapitalUsd"])).ToString("+#,0.##;-#,0.##;0", CultureInfo.InvariantCulture) + " $" : ""));
            t.Rows.Add("رأس المال الحالي = المخزون + الأصول الثابتة + النقد + ديون الزبائن − ديون الموردين (الدولار بسعر الصرف الحالي). النقد يُحسب من " +
                       (snap != null ? "النقد المعدود عند الاستلام" : "الرصيد الافتتاحي") + " والحركات المسجّلة بعده فقط. المخزون بسعر الشراء الأخير.", "");
            grid.DataSource = t;
            UI.Col(grid, 0).FillWeight = 70;
            UI.Col(grid, 1).FillWeight = 30;
            grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            foreach (DataGridViewRow r in grid.Rows)
            {
                string label = Convert.ToString(r.Cells[0].Value);
                bool header = Convert.ToString(r.Cells[1].Value) == "";
                if (header) { r.DefaultCellStyle.BackColor = Color.LightSteelBlue; r.DefaultCellStyle.Font = new Font("Segoe UI", 12, FontStyle.Bold); }
                if (label == "صافي الربح" || label == "رأس المال الحالي")
                { r.DefaultCellStyle.Font = new Font("Segoe UI", 14, FontStyle.Bold); r.DefaultCellStyle.BackColor = Color.LightYellow; }
            }
            grid.ClearSelection();
        }
    }

    /// <summary>صفحة مستقلة: أفضل الأصناف مبيعاً وربحاً عن فترة.</summary>
    public class TopItemsForm : Form
    {
        readonly DateTimePicker dtFrom = new DateTimePicker();
        readonly DateTimePicker dtTo = new DateTimePicker();
        readonly DataGridView grid = new DataGridView();

        public TopItemsForm()
        {
            UI.Rtl(this);
            Text = "أفضل الأصناف للفترة";
            WindowState = FormWindowState.Maximized;
            UI.SetupGrid(grid, true);

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 62, Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            dtFrom.Format = DateTimePickerFormat.Short;
            dtTo.Format = DateTimePickerFormat.Short;
            dtFrom.Margin = new Padding(4, 10, 4, 0);
            dtTo.Margin = new Padding(4, 10, 4, 0);
            dtFrom.Value = new DateTime(Clock.Today.Year, Clock.Today.Month, 1);
            dtTo.Value = Clock.Today;
            var btn = new Button { Text = "عرض", AutoSize = true, Margin = new Padding(12, 8, 4, 0) };
            btn.Click += (a, b) => Reload();
            bar.Controls.Add(UI.Lbl("من:")); bar.Controls.Add(dtFrom);
            bar.Controls.Add(UI.Lbl("إلى:")); bar.Controls.Add(dtTo);
            bar.Controls.Add(btn);
            var note = new Label { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(8, 10, 8, 0), Text = "مرتّبة حسب الربح. الربح محسوب قبل خصم الفاتورة. يظهر أفضل 100 صنف." };

            Controls.Add(grid);
            Controls.Add(note);
            Controls.Add(bar);
            Reload();
            dtFrom.ValueChanged += (a, b) => Reload();
            dtTo.ValueChanged += (a, b) => Reload();
        }

        void Reload()
        {
            string d1 = dtFrom.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string d2 = dtTo.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            grid.DataSource = Db.Query(
                "SELECT si.Name AS \"الصنف\", SUM(si.Qty) AS \"الكمية المباعة\", SUM(si.Qty*si.UnitPrice) AS \"المبيعات\", SUM(si.Qty*(si.UnitPrice-" + Sql.Cost("si") + ")) AS \"الربح\" " +
                "FROM SaleItems si JOIN Sales s ON s.Id=si.SaleId WHERE substr(s.Date,1,10) BETWEEN @p0 AND @p1 " +
                "GROUP BY si.Name ORDER BY 4 DESC LIMIT 100", d1, d2);
            UI.Col(grid, 0).FillWeight = 160;
            foreach (var n in new[] { "المبيعات", "الربح" })
                if (grid.Columns[n] != null) { grid.Columns[n].DefaultCellStyle.Format = Money.Format; grid.Columns[n].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; }
            if (grid.Columns["الكمية المباعة"] != null) { grid.Columns["الكمية المباعة"].DefaultCellStyle.Format = "0.##"; grid.Columns["الكمية المباعة"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; }
        }
    }

    /// <summary>صفحة مستقلة: النواقص (الأصناف التي وصلت للحد الأدنى أو نفدت).</summary>
    public class ShortagesForm : Form
    {
        readonly DataGridView grid = new DataGridView();
        readonly TextBox txtSearch = new TextBox();

        public ShortagesForm()
        {
            UI.Rtl(this);
            Text = "النواقص";
            WindowState = FormWindowState.Maximized;
            UI.SetupGrid(grid, true);

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 62, Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            txtSearch.Width = 240;
            txtSearch.Margin = new Padding(4, 10, 4, 0);
            txtSearch.PlaceholderText = "بحث بالاسم";
            txtSearch.TextChanged += (a, b) => Reload();
            bar.Controls.Add(UI.Lbl("بحث:"));
            bar.Controls.Add(txtSearch);
            var note = new Label { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(8, 10, 8, 0), Text = "تظهر الأصناف التي مخزونها أقل من أو يساوي الحد الأدنى. حدّد الحد الأدنى لكل صنف من شاشة الأصناف." };

            Controls.Add(grid);
            Controls.Add(note);
            Controls.Add(bar);
            Reload();
        }

        void Reload()
        {
            string q = "%" + txtSearch.Text.Trim().Replace("%", "") + "%";
            grid.DataSource = Db.Query(
                "SELECT Name AS \"الصنف\", IFNULL(Category,'') AS \"القسم\", Stock AS \"المخزون الحالي\", MinStock AS \"الحد الأدنى\", MinStock-Stock AS \"النقص عن الحد\" " +
                "FROM Products WHERE MinStock>0 AND Stock<=MinStock AND Name LIKE @p0 ORDER BY Category, Name", q);
            UI.Col(grid, 0).FillWeight = 160;
            foreach (var n in new[] { "المخزون الحالي", "الحد الأدنى", "النقص عن الحد" })
                if (grid.Columns[n] != null) { grid.Columns[n].DefaultCellStyle.Format = "0.##"; grid.Columns[n].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; }
        }
    }
}
