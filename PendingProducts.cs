using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// أصناف تنتظر الإدخال: باركودات بيعت في فاتورة البيع بـ "إدخال سريع" (عدد وسعر فقط)،
    /// فسطورها في SaleItems بلا صنف (ProductId = 0) وتحمل الباركود (ويبقى عليها بعد الربط).
    /// فور تسجيل الباركود على صنف تُربط سطوره به تلقائياً (AutoLink): تستدعيه كل شاشة تسجّل باركوداً بعد حفظها،
    /// والشاشة الرئيسية بعد إغلاق أي صفحة، فلا يبقى باركود مسجّل وبيعه معلّق مهما كان طريق تسجيله.
    /// المخزون ينقص بما بيع بعد آخر لحظة عُرف فيها المخزون فعلاً (KnownAt) فقط: ما بيع قبلها لم يكن على الرف عند العدّ.
    /// </summary>
    public static class PendingProducts
    {
        /// <summary>نتيجة الربط: وصفها للعرض، والأصناف التي قد تغيّر مخزونها، والتراجع عنها (يُنفَّذ قبل التراجع عن حفظ الصنف أو الباركود نفسه).</summary>
        public sealed class Result { public string Text; public HashSet<int> Products; public Action Undo; }

        /// <summary>سطر بيع سريع. From: صنفه الآن (0 = ينتظر)، To: الصنف الذي يُربط به، Pieces: قطع كل وحدة بيعت (أكثر من 1 لعلبة كاملة).</summary>
        sealed class Line
        {
            public long Id, SaleId;
            public int From, To;
            public string Barcode, Name, NewName, Date;
            public double Qty, Price, Cost, NewCost, Pieces, Sell;
            public bool Gift;
        }

        const string Select = "SELECT si.Id, si.SaleId, IFNULL(si.ProductId,0), si.Barcode, si.Name, s.Date, si.Qty, si.UnitPrice, si.UnitCost, IFNULL(si.Gift,0), ";
        const string From = " FROM SaleItems si JOIN Sales s ON s.Id=si.SaleId ";

        /// <summary>عدد الباركودات التي تنتظر الإدخال.</summary>
        public static long Count()
        {
            return Convert.ToInt64(Db.Scalar("SELECT COUNT(DISTINCT Barcode) FROM SaleItems WHERE IFNULL(ProductId,0)=0 AND IFNULL(Barcode,'')<>''"));
        }

        // ---------------- الربط ----------------
        /// <summary>
        /// يربط كل بيع سريع سُجّل باركوده على صنف (barcode: هذا الباركود فقط، null: الكل). يعيد null إن لم يوجد ما يُربط.
        /// لا يرمي خطأ: فشله لا يوقف حفظ الشاشة التي استدعته، ويبقى البيع في القائمة ويُربط منها باليد.
        /// </summary>
        public static Result AutoLink(string barcode = null)
        {
            if (Session.ReadOnly) return null;
            try
            {
                if (barcode == null) NoCost.FillQuickSales();
                var lines = Ready(barcode);
                return lines.Count == 0 ? null : Apply(lines);
            }
            catch (Exception ex) { Audit.LogError(ex, "ربط بيع سريع"); return null; }
        }

        /// <summary>يربط كل ما ينتظر من هذا الباركود بصنف اختاره المستخدم. pieces: قطع كل وحدة بيعت.</summary>
        public static Result Link(string barcode, int productId, double pieces = 1)
        {
            var lines = Read(Select + "@p1, @p2, 0" + From + "WHERE si.Barcode=@p0 AND IFNULL(si.ProductId,0)=0 ORDER BY si.Id", barcode, productId, pieces);
            if (lines.Count == 0) throw new InvalidOperationException("لا يوجد بيع سريع ينتظر الربط لهذا الباركود.");
            return Apply(lines);
        }

        /// <summary>سطر إدخال سريع في فاتورة تُحفظ الآن: هل سُجّل باركوده على صنف بعد إضافته إليها؟ pieces: قطع كل وحدة منه.</summary>
        public static bool Registered(string barcode, double price, out int productId, out string name, out double pieces)
        {
            productId = 0; name = ""; pieces = 0;
            using (var c = Db.Open())
            using (var cmd = Db.Cmd(c, "SELECT Id, Name, 1, 0 FROM Products WHERE Barcode=@p0 AND Barcode<>'' UNION ALL " +
                                       "SELECT p.Id, p.Name, b.Pieces, p.SellPrice FROM PackBarcodes b JOIN Products p ON p.Id=b.ProductId WHERE b.Barcode=@p0", new object[] { barcode }))
            using (var rd = cmd.ExecuteReader())
            {
                if (!rd.Read()) return false;
                productId = Convert.ToInt32(rd[0]); name = Convert.ToString(rd[1]);
                pieces = PiecesSold(price, Db.D(rd[3]), Db.D(rd[2]));
                return pieces > 0;
            }
        }

        /// <summary>سطور باركودها مسجّل على صنف وهي ليست عليه: تنتظر، أو رُبطت بصنف كان الباركود عليه غلطاً ثم نُقل عنه (أو حُذف الصنف).</summary>
        static List<Line> Ready(string barcode)
        {
            // p صنف الباركود نفسه، q صنف العلبة. '>' لا '<>' ليُستعمل فهرس الباركود
            var lines = Read(Select + "IFNULL(p.Id,q.Id), CASE WHEN p.Id IS NULL THEN b.Pieces ELSE 1 END, q.SellPrice" + From +
                "LEFT JOIN Products p ON p.Barcode=si.Barcode AND p.Barcode<>'' LEFT JOIN PackBarcodes b ON b.Barcode=si.Barcode LEFT JOIN Products q ON q.Id=b.ProductId " +
                "WHERE si.Barcode>'' AND (@p0 IS NULL OR si.Barcode=@p0) AND IFNULL(si.ProductId,0)<>IFNULL(p.Id,q.Id) AND (IFNULL(si.ProductId,0)=0 OR (p.Id IS NOT NULL AND (" +
                "NOT EXISTS (SELECT 1 FROM Products w WHERE w.Id=si.ProductId) OR EXISTS (SELECT 1 FROM AuditLog a WHERE a.Tbl='Products' AND a.RowKey=CAST(si.ProductId AS TEXT) " +
                "AND a.Action='U' AND json_extract(a.Changes,'$.Barcode[0]')=si.Barcode)))) ORDER BY si.Id", barcode);
            foreach (var l in lines) l.Pieces = PiecesSold(l.Price, l.Sell, l.Pieces);
            lines.RemoveAll(l => l.Pieces == 0);
            return lines;
        }

        /// <summary>
        /// باركود علبة بيع بإدخال سريع قبل تسجيله: أبيعت العلبة كاملة أم قطعة منها؟ من السعر مقارنةً بسعر بيع القطعة.
        /// 0 = غير واضح، فيبقى في القائمة ويُسأل عنه المستخدم.
        /// </summary>
        static double PiecesSold(double price, double pieceSell, double pieces)
        {
            if (pieces == 1) return 1;
            double r = pieceSell > 0 ? price / pieceSell : 0;
            bool box = r >= 0.6 * pieces, piece = r > 0 && r <= 1.5;
            return box == piece ? 0 : box ? pieces : 1;
        }

        static List<Line> Read(string sql, params object[] p)
        {
            var list = new List<Line>();
            using (var c = Db.Open())
            using (var cmd = Db.Cmd(c, sql, p))
            using (var rd = cmd.ExecuteReader())
                while (rd.Read())
                    list.Add(new Line
                    {
                        Id = Convert.ToInt64(rd[0]), SaleId = Convert.ToInt64(rd[1]), From = Convert.ToInt32(rd[2]), Barcode = Convert.ToString(rd[3]),
                        Name = Convert.ToString(rd[4]), Date = Convert.ToString(rd[5]), Qty = Db.D(rd[6]), Price = Db.D(rd[7]), Cost = Db.D(rd[8]), Gift = Db.D(rd[9]) == 1,
                        To = Convert.ToInt32(rd[10]), Pieces = Db.D(rd[11]), Sell = Db.D(rd[12])
                    });
            return list;
        }

        static Result Apply(List<Line> lines)
        {
            double rate = Db.Rate, allSold = 0, allCut = 0;
            var texts = new List<string>();
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    foreach (var g in lines.GroupBy(l => l.To))
                    {
                        string name = null; double cost = 0;
                        using (var cmd = Db.Cmd(c, "SELECT Name, CostPrice, CostCurrency FROM Products WHERE Id=@p0", new object[] { g.Key }, tx))
                        using (var rd = cmd.ExecuteReader())
                            if (rd.Read()) { name = Convert.ToString(rd[0]); cost = Db.D(rd[1]) * (Convert.ToString(rd[2]) == "USD" ? rate : 1); }
                        if (name == null) throw new InvalidOperationException("الصنف غير موجود.");

                        // المخزون ينقص بما بيع فعلاً قبل إدخال الصنف: نتيجة البيع لا تعديل يدوي
                        var tag = Audit.Tag(c, tx, "ربط مبيعات الباركود " + g.First().Barcode + " بالصنف " + name, true);
                        double sold = 0, cut = 0;
                        foreach (var l in g)
                        {
                            l.NewName = name + (l.Gift ? InvoiceForm.GiftSuffix : "");
                            l.NewCost = l.From == 0 && l.Cost > 0 ? l.Cost : Money.Cost(cost);      // صُحّح صنفه: كلفة الصنف الصحيح
                            Move(c, tx, l, false, ref sold, ref cut);
                        }
                        string text = "رُبط بيع سريع سابق بالصنف \"" + name + "\" (الكمية " + Audit.Q(sold) + ")، " + Effect(sold, cut) +
                                      (g.Any(l => l.From > 0) ? " وكان مربوطاً بصنف آخر قبل نقل الباركود." : "");
                        Audit.EventTx(c, tx, "ربط بيع سريع", text, "Products", g.Key, name);
                        tag.Close();
                        texts.Add(text); allSold += sold; allCut += cut;
                    }
                    tx.Commit();
                }
                catch { tx.Rollback(); throw; }
            }
            return new Result
            {
                Text = texts.Count <= 2 ? string.Join(" ", texts) : "رُبط بيع سريع سابق بأصنافه (عدد الأصناف " + texts.Count + ")، " + Effect(allSold, allCut),
                Products = new HashSet<int>(lines.SelectMany(l => new[] { l.From, l.To })),
                Undo = () => Unlink(lines)
            };
        }

        static string Effect(double sold, double cut)
        {
            const string before = "بيع قبل آخر جرد أو كتابة للمخزون";
            if (Math.Abs(cut) < 1e-6) return "والمخزون لم يتغيّر" + (sold > 1e-6 ? " (" + before + ")." : ".");
            return (cut > 0 ? "ونقص المخزون " + Audit.Q(cut) : "وزاد المخزون " + Audit.Q(-cut)) + (sold - cut > 1e-6 ? "، والباقي " + before + "." : ".");
        }

        /// <summary>يعيد السطور كما كانت قبل الربط. يعكس أثرها وحده على المخزون، فلا يمسّ ما بيع أو اشتُري بعد الربط.</summary>
        static void Unlink(List<Line> lines)
        {
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var tag = Audit.Tag(c, tx, "التراجع عن ربط بيع سريع", true);
                    foreach (var g in lines.GroupBy(l => l.To))
                    {
                        double back = 0, cut = 0;
                        foreach (var l in g)
                            // عُدّلت الفاتورة بعد الربط (أسطرها كُتبت من جديد) أو نُقل السطر لصنف آخر: لا يُمسّ
                            if (Db.ScalarTx(c, tx, "SELECT 1 FROM SaleItems WHERE Id=@p0 AND ProductId=@p1", l.Id, l.To) != null) Move(c, tx, l, true, ref back, ref cut);
                        if (back > 0) Audit.EventTx(c, tx, "التراجع عن ربط بيع سريع", "لم يعد بيع الباركود " + g.First().Barcode + " مربوطاً بهذا الصنف.", "Products", g.Key);
                    }
                    tag.Close();
                    tx.Commit();
                }
                catch { tx.Rollback(); throw; }
            }
        }

        /// <summary>
        /// ينقل السطر ومرتجعاته من صنف إلى آخر (0 = بلا صنف) مع أثرهما على المخزون. back: يعيدهما كما كانا قبل الربط.
        /// sold: صافي ما انتقل (المباع − المرتجع)، cut: ما نقص من مخزون الصنف المنتقل إليه.
        /// </summary>
        static void Move(SQLiteConnection c, SQLiteTransaction tx, Line l, bool back, ref double sold, ref double cut)
        {
            int from = back ? l.To : l.From, to = back ? l.From : l.To;
            string was = back ? l.NewName : l.Name, now = back ? l.Name : l.NewName;
            double linked = l.Qty * l.Pieces, f = back ? 1 / l.Pieces : l.Pieces;
            double qOld = back ? linked : l.Qty, qNew = back ? l.Qty : linked;
            double price = back || l.Pieces == 1 ? l.Price : Money.Cost(l.Price / l.Pieces), cost = back ? l.Cost : l.NewCost;

            // لا رابط بين المرتجع وسطر البيع إلا الفاتورة والصنف والاسم؛ إن كان لنفس الصنف سطر آخر بنفس الاسم فالمرتجع له
            var returns = new List<(long Id, double Qty, string Date)>();
            using (var cmd = Db.Cmd(c, "SELECT ri.Id, ri.Qty, r.Date FROM SaleReturnItems ri JOIN SaleReturns r ON r.Id=ri.ReturnId WHERE r.SaleId=@p0 AND IFNULL(ri.ProductId,0)=@p1 AND ri.Name=@p2 " +
                                       "AND NOT EXISTS (SELECT 1 FROM SaleItems o WHERE o.SaleId=@p0 AND o.Id<>@p3 AND IFNULL(o.ProductId,0)=@p1 AND o.Name=@p2)",
                                       new object[] { l.SaleId, from, was, l.Id }, tx))
            using (var rd = cmd.ExecuteReader())
                while (rd.Read()) returns.Add((Convert.ToInt64(rd[0]), Db.D(rd[1]), Convert.ToString(rd[2])));

            AddStock(c, tx, from, l.Date, qOld);
            cut -= AddStock(c, tx, to, l.Date, -qNew);
            sold += qNew;
            foreach (var r in returns)
            {
                double q = Math.Round(r.Qty * f, 6);
                AddStock(c, tx, from, r.Date, -r.Qty);
                cut -= AddStock(c, tx, to, r.Date, q);
                sold -= q;
                Db.ExecTx(c, tx, "UPDATE SaleReturnItems SET ProductId=@p0, Name=@p1, Qty=@p2, UnitPrice=CASE WHEN @p3=1 THEN UnitPrice ELSE ROUND(UnitPrice/@p3,6) END, UnitCost=@p4 WHERE Id=@p5",
                          to, now, q, f, cost, r.Id);
            }
            Db.ExecTx(c, tx, "UPDATE SaleItems SET ProductId=@p0, Name=@p1, Qty=@p2, UnitPrice=@p3, UnitCost=@p4 WHERE Id=@p5", to, now, qNew, price, cost, l.Id);
        }

        // ---------------- المخزون ----------------
        /// <summary>
        /// آخر لحظة عُرف فيها مخزون الصنف فعلاً ("" = لم يُعرف قط): عدّه في جرد مثبّت، أو كتابة مخزونه باليد،
        /// أو تثبيت جرد شامل لم يكن الصنف فيه (أُدخل بعده).
        /// </summary>
        static string KnownAt(SQLiteConnection c, SQLiteTransaction tx, int productId)
        {
            return Convert.ToString(Db.ScalarTx(c, tx,
                "SELECT MAX(IFNULL((SELECT StockSetAt FROM Products WHERE Id=@p0),''), " +
                "IFNULL((SELECT MAX(l.EnteredAt) FROM StockCountLines l JOIN StockCounts k ON k.Id=l.CountId WHERE l.ProductId=@p0 AND l.Counted IS NOT NULL AND k.Status='done'),''), " +
                "IFNULL((SELECT MAX(k.ClosedAt) FROM StockCounts k WHERE k.Status='done' AND k.Kind IN ('full','opening') " +
                "AND NOT EXISTS (SELECT 1 FROM StockCountLines l WHERE l.CountId=k.Id AND l.ProductId=@p0)),''))", productId));
        }

        /// <summary>يضيف delta (سالب للبيع) لمخزون الصنف إن كانت الحركة بعد آخر لحظة عُرف فيها مخزونه. يعيد ما أُضيف فعلاً.</summary>
        static double AddStock(SQLiteConnection c, SQLiteTransaction tx, int productId, string date, double delta)
        {
            if (productId == 0 || string.CompareOrdinal(date, KnownAt(c, tx, productId)) <= 0) return 0;
            Db.ExecTx(c, tx, "UPDATE Products SET Stock=IFNULL(Stock,0)+@p0 WHERE Id=@p1", delta, productId);
            // معدود بعد هذه الحركة في جرد لم يُثبَّت: مخزون البرنامج لحظة عدّه كان ينقصه أثرها، فيُصحَّح ليبقى الفرق عند التثبيت صحيحاً
            Db.ExecTx(c, tx, "UPDATE StockCountLines SET BookQty=IFNULL(BookQty,0)+@p0 WHERE ProductId=@p1 AND Counted IS NOT NULL AND EnteredAt>=@p2 " +
                             "AND CountId IN (SELECT Id FROM StockCounts WHERE Status='open')", delta, productId, date);
            return delta;
        }
    }

    /// <summary>شاشة الأصناف التي بيعت بإدخال سريع وتنتظر إدخالها كاملاً.</summary>
    public class PendingProductsForm : Form
    {
        readonly DataGridView grid = new DataGridView();
        readonly Label lblStatus = new Label { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(8, 10, 8, 0), Font = new Font("Segoe UI", 11, FontStyle.Bold) };
        readonly UndoStack undo = new UndoStack();

        public PendingProductsForm()
        {
            UI.Rtl(this);
            Text = "أصناف تنتظر الإدخال";
            WindowState = FormWindowState.Maximized;
            KeyPreview = true;
            UI.SetupGrid(grid, true);
            grid.MultiSelect = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.Font = new Font("Segoe UI", 12);
            grid.RowTemplate.Height = grid.Font.Height + 18;
            grid.CellDoubleClick += (a, b) => { if (b.RowIndex >= 0) EnterFull(); };
            grid.DataBindingComplete += (a, b) => StyleRows();

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, MinimumSize = new Size(0, 62), Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            Button Btn(string text, Action act, Color? back = null)
            {
                var b = new Button { Text = text, AutoSize = true, Height = 40, Font = new Font("Segoe UI", 11, FontStyle.Bold), Margin = new Padding(4, 4, 4, 0) };
                if (back.HasValue) b.BackColor = back.Value;
                b.Click += (s, e) => act();
                bar.Controls.Add(b);
                return b;
            }
            Btn("إدخال الصنف كاملاً (Enter)", EnterFull, Color.FromArgb(214, 238, 214));
            Btn("ربط بصنف موجود...", LinkExisting);
            bar.Controls.Add(UndoStack.MakeButton(DoUndo));

            var note = new Label
            {
                Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(8, 6, 8, 0), ForeColor = Color.DimGray,
                Text = "باركودات بيعت بإدخال سريع (عدد وسعر فقط). فور تسجيل الباركود على صنف، من أي شاشة، تُربط بيعاته السابقة به وينقص من مخزونه ما بيع بعد آخر جرد.\n" +
                       "إن أُدخل الصنف بلا باركود، أو كان الباركود لصنف موجود أصلاً (عبوة جديدة مثلاً)، اختر: ربط بصنف موجود."
            };
            Controls.Add(grid);
            Controls.Add(note);
            Controls.Add(lblStatus);
            Controls.Add(bar);

            KeyDown += (a, b) => { if (b.Control && b.KeyCode == Keys.Z) { b.Handled = true; DoUndo(); } };
            var linked = PendingProducts.AutoLink();
            if (linked != null) Status("✓ " + linked.Text, false);
            Reload();
            // سُجّل باركود أو بيع من نافذة أخرى وهذه مفتوحة: لا يبقى فيها ما رُبط
            Activated += (a, b) =>
            {
                string was = Current();
                Reload();
                // رُبط السطر المحدد نفسه: لا يُحدَّد غيره مكانه، فمن عاد بكبسة على زر الربط مباشرةً كان سيربط باركوداً آخر
                if (was != null && Current() != was) grid.CurrentCell = null;
            };
        }

        /// <summary>Enter يدخل الصنف المحدد (الجدول وحده كان سيأخذ Enter للانتقال للسطر التالي).</summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Enter && ContainsFocus) { EnterFull(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void Reload(string keep = null)
        {
            if (keep == null) keep = Current();
            int top = grid.FirstDisplayedScrollingRowIndex;
            // "مسجّل الآن على": علبة لا يُعرف من سعرها أبيعت كاملة أم قطعة منها (أو صنف تعذّر الربط به تلقائياً)
            grid.DataSource = Db.Query(
                "SELECT si.Barcode AS \"الباركود\", SUM(si.Qty) AS \"الكمية المباعة\", COUNT(DISTINCT si.SaleId) AS \"عدد الفواتير\", " +
                "(SELECT s2.UnitPrice FROM SaleItems s2 WHERE s2.Barcode=si.Barcode AND IFNULL(s2.ProductId,0)=0 AND IFNULL(s2.Gift,0)=0 ORDER BY s2.Id DESC LIMIT 1) AS \"آخر سعر بيع\", " +
                "MAX(s.Date) AS \"آخر بيع\", " +
                "IFNULL(IFNULL((SELECT p.Name FROM Products p WHERE p.Barcode=si.Barcode LIMIT 1), " +
                "(SELECT 'علبة ' || p.Name || ' (' || printf('%g',b.Pieces) || ' قطعة)' FROM PackBarcodes b JOIN Products p ON p.Id=b.ProductId WHERE b.Barcode=si.Barcode)),'') AS \"مسجّل الآن على\" " +
                "FROM SaleItems si JOIN Sales s ON s.Id=si.SaleId " +
                "WHERE IFNULL(si.ProductId,0)=0 AND IFNULL(si.Barcode,'')<>'' GROUP BY si.Barcode ORDER BY MAX(s.Date) DESC");
            foreach (var n in new[] { "الكمية المباعة", "عدد الفواتير", "آخر سعر بيع" })
                if (grid.Columns[n] != null) { grid.Columns[n].DefaultCellStyle.Format = "#,0.##"; grid.Columns[n].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; grid.Columns[n].FillWeight = 60; }
            if (grid.Columns["الباركود"] != null) grid.Columns["الباركود"].DefaultCellStyle.Font = new Font("Consolas", 12, FontStyle.Bold);
            if (grid.Columns["مسجّل الآن على"] != null) grid.Columns["مسجّل الآن على"].FillWeight = 170;
            if (keep != null)
                foreach (DataGridViewRow r in grid.Rows)
                    if (Convert.ToString(r.Cells["الباركود"].Value) == keep) grid.CurrentCell = r.Cells[0];
            try { if (top > 0) grid.FirstDisplayedScrollingRowIndex = Math.Min(top, grid.Rows.Count - 1); } catch { }      // القائمة فرغت أو النافذة مصغّرة
            Text = "أصناف تنتظر الإدخال (" + grid.Rows.Count + ")";
        }

        /// <summary>الباركود المسجّل الآن (لعلبة غير واضحة) بالأخضر. بعد كل ربط للبيانات: تلوين الأسطر قبل ظهور النافذة لا يثبت.</summary>
        void StyleRows()
        {
            foreach (DataGridViewRow r in grid.Rows)
                if (Convert.ToString(r.Cells["مسجّل الآن على"].Value) != "") r.DefaultCellStyle.BackColor = Color.FromArgb(220, 245, 225);
        }

        string Current() { return grid.CurrentRow == null ? null : Convert.ToString(grid.CurrentRow.Cells["الباركود"].Value); }

        void Status(string msg, bool error)
        {
            lblStatus.ForeColor = error ? Color.Firebrick : Color.DarkGreen;
            lblStatus.Text = msg;
        }

        /// <summary>نافذة المنتج الجديد للباركود (اسم، تفريعة، قسم، سعر)، وحفظها يربط بيعاته السابقة به.</summary>
        void EnterFull()
        {
            string bc = Current();
            if (bc == null) { Status(grid.Rows.Count == 0 ? "لا يوجد ما ينتظر الإدخال." : "اختر سطراً من القائمة أولاً.", true); return; }
            double last = grid.CurrentRow.Cells["آخر سعر بيع"].Value is DBNull ? 0 : Db.D(grid.CurrentRow.Cells["آخر سعر بيع"].Value);
            object owner = Db.Scalar("SELECT Id FROM Products WHERE Barcode=@p0 LIMIT 1", bc);
            if (owner != null && !(owner is DBNull)) { DoLink(bc, Convert.ToInt32(owner), 1, null, "ربط " + bc); return; }
            DataRow box = Packs.Find(bc);
            if (box != null)
            {
                string pieces = Audit.Q(Db.D(box["Pieces"]));
                var ans = MessageBox.Show(this, "الباركود " + bc + " مسجّل الآن لعلبة \"" + box["Name"] + "\" (" + pieces + " قطعة)، وبيع بإدخال سريع بسعر " + Money.F(last) + " ل.س.\n" +
                    "هل بيعت العلبة كاملة؟\n\nنعم: علبة كاملة (" + pieces + " قطعة)\nلا: قطعة واحدة منها", Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
                if (ans != DialogResult.Cancel) DoLink(bc, Convert.ToInt32(box["ProductId"]), ans == DialogResult.Yes ? Db.D(box["Pieces"]) : 1, null, "ربط " + bc);
                return;
            }
            using (var d = new ScanNewProductDialog(bc, ""))
            {
                d.PresetSell(last);
                if (d.ShowDialog(this) != DialogResult.OK) return;
                undo.Push("إدخال " + d.CreatedName, d.Undo);
                Status(d.Summary, false);
            }
            Reload(bc);
        }

        /// <summary>الباركود لصنف موجود أصلاً: يُختار الصنف، ويُسجَّل الباركود عليه إن لم يكن له باركود (أو باستبداله بعد تأكيد).</summary>
        void LinkExisting()
        {
            string bc = Current();
            if (bc == null) { Status(grid.Rows.Count == 0 ? "لا يوجد ما ينتظر الإدخال." : "اختر سطراً من القائمة أولاً.", true); return; }
            int pid;
            using (var pk = new ProductPicker(""))
            {
                if (pk.ShowDialog(this) != DialogResult.OK) return;
                pid = pk.SelectedId;
            }
            DataTable p = Db.Query("SELECT Name, IFNULL(Barcode,'') AS Barcode FROM Products WHERE Id=@p0", pid);
            if (p.Rows.Count == 0) return;
            string name = Convert.ToString(p.Rows[0]["Name"]), old = Convert.ToString(p.Rows[0]["Barcode"]);
            object other = Db.Scalar("SELECT Name FROM Products WHERE Barcode=@p0 AND Id<>@p1 LIMIT 1", bc, pid);
            bool setBarcode = old == "";
            if ((other != null && !(other is DBNull)) || Packs.Find(bc) != null) setBarcode = false;     // مسجّل على صنف آخر أو لعلبة: لا يُنقل
            else if (old != "" && old != bc)
                setBarcode = UI.Confirm(this, "للصنف \"" + name + "\" باركود آخر: " + old + "\nاستبداله بـ " + bc + " ليُعرف عند المسح القادم؟\n(لا: تُربط البيعات فقط ويبقى باركوده القديم)");
            if (!UI.Confirm(this, "ربط بيعات الباركود " + bc + " بالصنف \"" + name + "\"؟\n(ينقص من مخزونه ما بيع بعد آخر جرد فقط)")) return;

            Action undoBc = null;
            if (setBarcode && old != bc)
            {
                var ch = Db.TableChange.Begin("Products");
                Db.Exec("UPDATE Products SET Barcode=@p0 WHERE Id=@p1", bc, pid);
                undoBc = ch.End();
            }
            DoLink(bc, pid, 1, undoBc, "ربط " + bc + " بـ " + name);
        }

        void DoLink(string bc, int productId, double pieces, Action before, string desc)
        {
            try
            {
                var r = PendingProducts.Link(bc, productId, pieces);
                undo.Push(desc, () => { r.Undo(); before?.Invoke(); });
                Status("✓ " + r.Text, false);
            }
            catch (Exception ex)
            {
                // الباركود سُجّل على الصنف لكن الربط فشل: يبقى في القائمة لإعادة المحاولة
                Status("تعذّر ربط البيعات: " + ex.Message, true);
                if (before != null) undo.Push(desc, before);
            }
            Reload(bc);
        }

        void DoUndo()
        {
            string next = undo.PeekDesc();
            if (next == null) { Status("لا يوجد ما يمكن التراجع عنه.", true); return; }
            try { undo.Undo(); Status("تم التراجع عن: " + next, false); }
            catch (Exception ex) { UI.Warn(this, "تعذّر التراجع: " + ex.Message); }
            Reload();
        }
    }
}
