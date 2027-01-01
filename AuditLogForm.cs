using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// شاشة "سجل التعديلات": من عدّل أو حذف ماذا ومتى وعلى أي جهاز ومن أي شاشة.
    /// افتراضياً: سطر مقروء لكل عملية (مثل "تعديل فاتورة بيع 12: الكمية 4 ← 5")، وأسطر التغيير الخام تحته تظهر بالنقر المزدوج
    /// أو بخيار "التفاصيل الخام". خيار "الإضافات" يضيف البيع والدفعات والمصاريف... من جداولها (الإضافة لا تُنسخ في السجل).
    /// تُفتح أيضاً على سجل واحد (صنف، زبون، فاتورة...) من زر "سجل التعديلات" في شاشته.
    /// </summary>
    public class AuditLogForm : Form
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        const int MaxRows = 3000;
        /// <summary>بداية اسم عملية إعادة التسعير بعد تغيير سعر الصرف (Db.RepriceOp).</summary>
        const string RepricePrefix = "إعادة تسعير";
        static readonly Color BulkBack = Color.FromArgb(236, 236, 236);

        readonly DataGridView grid = new DataGridView();
        readonly DateTimePicker dtFrom = new DateTimePicker(), dtTo = new DateTimePicker();
        readonly ComboBox cmbUser = new ComboBox(), cmbMachine = new ComboBox(), cmbType = new ComboBox();
        readonly TextBox txtSearch = new TextBox();
        readonly CheckBox chkAdds = new CheckBox(), chkRaw = new CheckBox(), chkArc = new CheckBox();
        // الأرشيف (AuditArchive): اتصال خاص يضمّ ملف الأرشيف المجمّع إلى shop.db في عرض واحد AllAudit
        System.Data.SQLite.SQLiteConnection arcConn;
        string arcPath;
        int arcFiles;
        bool arcTried;
        string Src { get { return arcConn != null ? "AllAudit" : "AuditLog"; } }
        readonly Label lblCount = new Label();
        readonly string recTbl, recKey, recLabel;      // وضع "سجل واحد"
        List<Item> items = new List<Item>();
        bool loading;

        sealed class Item
        {
            public long Id; public string At = "", User = "", Machine = "", Screen = "", OpId = "", Op = "", Tbl = "", Key = "", Label = "", Action = "", Changes = "";
            public string Kind = "", Record = "", Details = "";
        }

        /// <summary>يفتح السجل كاملاً، أو سجل صف واحد (tbl + key). يتحقق من الصلاحية.</summary>
        public static void Open(IWin32Window owner, string tbl = null, object key = null, string label = null)
        {
            if (!Session.Can(Perm.Audit)) { UI.Warn(owner, "لا تملك صلاحية رؤية سجل التعديلات."); return; }
            var f = new AuditLogForm(tbl, key == null ? null : Convert.ToString(key, Inv), label);
            f.Show();
        }

        public AuditLogForm() : this(null, null, null) { }

        AuditLogForm(string tbl, string key, string label)
        {
            recTbl = tbl; recKey = key; recLabel = label ?? "";
            bool rec = recTbl != null;
            UI.Rtl(this);
            Text = rec ? "سجل التعديلات: " + TableAr(recTbl) + " " + (IsDoc(recTbl) ? recKey + " " : "") + (recLabel != "" ? "— " + recLabel : "") : "سجل التعديلات";
            WindowState = FormWindowState.Maximized;

            UI.SetupGrid(grid, true);
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.MultiSelect = false;
            grid.CellDoubleClick += (a, b) => { if (b.RowIndex >= 0) ShowOperation(b.RowIndex); };
            grid.RowPrePaint += (a, b) => PaintRow(b.RowIndex);

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 4, 8, 4), BackColor = Color.FromArgb(235, 242, 250) };
            dtFrom.Format = dtTo.Format = DateTimePickerFormat.Short;
            dtFrom.Width = dtTo.Width = 130;
            dtFrom.Margin = dtTo.Margin = new Padding(4, 10, 4, 0);
            dtFrom.Value = Clock.Today.AddDays(-6);
            dtTo.Value = Clock.Today;
            foreach (var cb in new[] { cmbUser, cmbMachine, cmbType }) { cb.DropDownStyle = ComboBoxStyle.DropDownList; cb.Margin = new Padding(4, 10, 4, 0); }
            cmbUser.Width = 170; cmbMachine.Width = 120; cmbType.Width = 190;
            txtSearch.Width = 200; txtSearch.Margin = new Padding(4, 10, 4, 0); txtSearch.PlaceholderText = "بحث: صنف، زبون، رقم...";
            chkAdds.Text = "إظهار الإضافات (بيع، شراء، دفعات، مصاريف، مرتجعات)"; chkAdds.AutoSize = true; chkAdds.Margin = new Padding(10, 12, 4, 0);
            chkRaw.Text = "التفاصيل الخام"; chkRaw.AutoSize = true; chkRaw.Margin = new Padding(10, 12, 4, 0);
            chkArc.Text = "تضمين الأرشيف (أقدم من " + AuditArchive.KeepDays + " أيام)"; chkArc.AutoSize = true; chkArc.Margin = new Padding(10, 12, 4, 0);

            if (!rec)
            {
                bar.Controls.Add(UI.Lbl("من:")); bar.Controls.Add(dtFrom);
                bar.Controls.Add(UI.Lbl("إلى:")); bar.Controls.Add(dtTo);
                bar.Controls.Add(UI.Lbl("المستخدم:")); bar.Controls.Add(cmbUser);
                bar.Controls.Add(UI.Lbl("الجهاز:")); bar.Controls.Add(cmbMachine);
                bar.Controls.Add(UI.Lbl("النوع:")); bar.Controls.Add(cmbType);
            }
            bar.Controls.Add(UI.Lbl("بحث:")); bar.Controls.Add(txtSearch);
            bar.Controls.Add(chkAdds);
            bar.Controls.Add(chkRaw);
            bar.Controls.Add(chkArc);
            var btn = new Button { Text = "عرض العملية كاملة", AutoSize = true, Margin = new Padding(10, 8, 4, 0) };
            btn.Click += (a, b) => { if (grid.CurrentRow != null) ShowOperation(grid.CurrentRow.Index); };
            bar.Controls.Add(btn);

            lblCount.Dock = DockStyle.Bottom; lblCount.Height = 34; lblCount.Padding = new Padding(10, 8, 10, 0);
            lblCount.ForeColor = Color.DimGray;

            Controls.Add(grid);
            Controls.Add(lblCount);
            Controls.Add(bar);

            FillFilters();
            chkAdds.Checked = rec && IsDoc(recTbl);
            Reload();
            foreach (Control c in new Control[] { dtFrom, dtTo }) ((DateTimePicker)c).ValueChanged += (a, b) => Reload();
            foreach (var cb in new[] { cmbUser, cmbMachine, cmbType }) cb.SelectedIndexChanged += (a, b) => Reload();
            chkAdds.CheckedChanged += (a, b) => Reload();
            chkRaw.CheckedChanged += (a, b) => Reload();
            chkArc.CheckedChanged += (a, b) =>
            {
                if (loading) return;
                if (chkArc.Checked && !OpenArchive()) { chkArc.Checked = false; return; }
                if (!chkArc.Checked) CloseArchive();
                Reload();
            };
            FormClosed += (a, b) => CloseArchive();
            Disposed += (a, b) => CloseArchive();
            txtSearch.TextChanged += (a, b) => Render();
        }

        // ---------------- الفلاتر ----------------
        static readonly KeyValuePair<string, string>[] Types =
        {
            new KeyValuePair<string, string>("الكل", ""),
            new KeyValuePair<string, string>("التعديل والحذف", "a.Action IN ('U','D','I','B')"),
            new KeyValuePair<string, string>("الحذف والإلغاء فقط", "(a.Action='D' OR a.Op LIKE 'إلغاء%')"),
            new KeyValuePair<string, string>("الفواتير", "(a.Op LIKE '%فاتورة%' OR a.Tbl IN ('Sales','Purchases','SaleItems','PurchaseItems'))"),
            new KeyValuePair<string, string>("موافقات البائع", "a.Op LIKE 'موافقات%'"),
            new KeyValuePair<string, string>("الأصناف والأسعار", "a.Tbl IN ('Products','ProductGroups','PackBarcodes','ProductAliases','Offers','OfferDays','OfferItems')"),
            new KeyValuePair<string, string>("الزبائن والدفعات", "a.Tbl IN ('Customers','Suppliers','Payments','CustomerLedger')"),
            new KeyValuePair<string, string>("الدخول والمستخدمون", "(a.Op IN ('دخول','تبديل المستخدم','رمز دخول خاطئ','خروج') OR a.Tbl='Users')"),
            new KeyValuePair<string, string>("الطباعة والإرسال", "(a.Op LIKE '%طباعة%' OR a.Op LIKE 'إرسال%' OR a.Op LIKE 'تصدير%')"),
            new KeyValuePair<string, string>("الورديات والتسليم", "(a.Op LIKE '%وردية%' OR a.Op LIKE 'استلام%' OR a.Tbl IN ('Shifts','CashDays','SafeMoves'))"),
            new KeyValuePair<string, string>("الإعدادات", "a.Tbl='Settings'"),
            new KeyValuePair<string, string>("التراجع", "a.Op LIKE 'تراجع%'"),
        };

        sealed class Opt { public string Text; public object Val; public override string ToString() { return Text; } }
        const string Outside = "\u0001";

        void FillFilters()
        {
            loading = true;
            cmbUser.Items.Add(new Opt { Text = "الكل" });
            foreach (DataRow r in Db.Query("SELECT Id, Name FROM Users ORDER BY Name").Rows)
                cmbUser.Items.Add(new Opt { Text = Convert.ToString(r["Name"]), Val = Convert.ToInt64(r["Id"]) });
            cmbUser.Items.Add(new Opt { Text = "بلا مستخدم (قبل الدخول / خارج البرنامج)", Val = Outside });
            cmbUser.SelectedIndex = 0;
            cmbMachine.Items.Add(new Opt { Text = "الكل" });
            foreach (DataRow r in Db.Query("SELECT DISTINCT Machine FROM " + Src + " WHERE IFNULL(Machine,'')<>'' ORDER BY Machine").Rows)
                cmbMachine.Items.Add(new Opt { Text = Convert.ToString(r["Machine"]), Val = Convert.ToString(r["Machine"]) });
            cmbMachine.SelectedIndex = 0;
            foreach (var t in Types) cmbType.Items.Add(new Opt { Text = t.Key, Val = t.Value });
            cmbType.SelectedIndex = 0;
            loading = false;
        }

        // ---------------- التحميل ----------------
        void Reload()
        {
            if (loading) return;
            var ps = new List<object>();
            Func<object, string> P = v => { ps.Add(v); return "@p" + (ps.Count - 1); };
            var where = new List<string>();
            object userVal = ((Opt)cmbUser.SelectedItem)?.Val, machVal = ((Opt)cmbMachine.SelectedItem)?.Val;
            string typeSql = Convert.ToString(((Opt)cmbType.SelectedItem)?.Val ?? "");
            string d1 = dtFrom.Value.ToString("yyyy-MM-dd", Inv), d2 = dtTo.Value.ToString("yyyy-MM-dd", Inv);

            if (recTbl != null)
            {
                string t = P(recTbl), k = P(recKey);
                string w = "((a.Tbl=" + t + " AND a.RowKey=" + k + ") OR a.OpId IN (SELECT OpId FROM " + Src + " WHERE Tbl=" + t + " AND RowKey=" + k + " AND OpId IS NOT NULL)";
                // حساب الزبون/المورد: فواتيره ودفعاته ومرتجعاته (بالاسم المحفوظ مع كل سطر)
                if ((recTbl == "Customers" || recTbl == "Suppliers") && recLabel != "")
                    w += " OR (a.Label=" + P(recLabel) + " AND a.Tbl IN (" + (recTbl == "Customers" ? "'Sales','Payments','SaleReturns','CustomerLedger'" : "'Purchases','Payments','PurchaseReturns'") + "))";
                // تعديل جماعي شمل هذا الصف (السطر المختصر يحمل أرقام الصفوف في p)
                w += " OR (a.Action='B' AND a.Tbl=" + t + " AND EXISTS (SELECT 1 FROM json_each(a.Changes,'$.p') j WHERE CAST(json_extract(j.value,'$[0]') AS TEXT)=" + k + "))";
                where.Add(w + ")");
                // إعادة التسعير القديمة (سطر لكل صنف): لا تُعرض أسطر الأصناف الأخرى من العملية نفسها
                where.Add("NOT (a.Op LIKE '" + RepricePrefix + "%' AND a.Action='U' AND a.Tbl=" + t + " AND a.RowKey IS NOT " + k + ")");
            }
            else
            {
                where.Add("substr(a.At,1,10) BETWEEN " + P(d1) + " AND " + P(d2));
                if (userVal is long) where.Add("a.UserId=" + P(userVal));
                else if (Equals(userVal, Outside)) where.Add("a.UserId IS NULL");
                if (machVal != null) where.Add("a.Machine=" + P(machVal));
                if (typeSql != "") where.Add(typeSql);
            }
            // تعبئة "أضافه" بعد الإضافة مباشرة (سُجّلت خطأً قبل إصلاحها): ليست تعديلاً
            where.Add("NOT (a.Action='U' AND a.Changes LIKE '{\"UserId\":[null,%' AND instr(a.Changes,'],\"')=0)");
            // إعادة التسعير القديمة (قبل السطر المختصر: سطر لكل صنف) تُجمع بسطر واحد لكل عملية، إلا بطلب الأسطر الخام
            bool foldOld = !chkRaw.Checked && recTbl == null;
            var whereOld = foldOld ? new List<string>(where) : null;
            const string oldReprice = "a.Op LIKE '" + RepricePrefix + "%' AND a.Action='U' AND a.Tbl='Products' AND a.OpId IS NOT NULL";
            if (foldOld) where.Add("NOT (" + oldReprice + ")");
            // أسطر التغيير الخام لعملية لها سطر مقروء تُعرض معه (النقر المزدوج)، إلا بطلب. السطر الجماعي (B) مقروء بنفسه.
            if (!chkRaw.Checked)
                where.Add("(a.Action IN ('E','B') OR a.OpId IS NULL OR NOT EXISTS (SELECT 1 FROM " + Src + " e WHERE e.OpId=a.OpId AND e.Action='E'))");

            string sql = "SELECT a.Id + 0 AS AId, a.At, IFNULL(u.Name,'') AS UName, IFNULL(a.Machine,'') AS Machine, IFNULL(a.Screen,'') AS Screen, IFNULL(a.OpId,'') AS OpId, " +
                         "IFNULL(a.Op,'') AS Op, IFNULL(a.Tbl,'') AS Tbl, IFNULL(a.RowKey,'') AS RowKey, IFNULL(a.Label,'') AS Label, a.Action, IFNULL(a.Changes,'') AS Changes " +
                         "FROM " + Src + " a LEFT JOIN Users u ON u.Id=a.UserId WHERE " + string.Join(" AND ", where) + " ORDER BY a.Id DESC LIMIT " + MaxRows;
            items = new List<Item>();
            foreach (DataRow r in Q(sql, ps.ToArray()).Rows) items.Add(FromRow(r));
            if (foldOld)
            {
                whereOld.Add(oldReprice);
                string q = "SELECT MAX(a.Id) + 0 AS AId, MIN(a.At) AS At, IFNULL(MAX(u.Name),'') AS UName, IFNULL(MAX(a.Machine),'') AS Machine, IFNULL(MAX(a.Screen),'') AS Screen, " +
                           "a.OpId AS OpId, MAX(a.Op) AS Op, COUNT(*) AS N FROM " + Src + " a LEFT JOIN Users u ON u.Id=a.UserId WHERE " + string.Join(" AND ", whereOld) + " GROUP BY a.OpId";
                foreach (DataRow r in Q(q, ps.ToArray()).Rows)
                {
                    int n = Convert.ToInt32(r["N"]);
                    var it = new Item
                    {
                        Id = Convert.ToInt64(r["AId"]), At = Convert.ToString(r["At"]), User = Convert.ToString(r["UName"]), Machine = Convert.ToString(r["Machine"]),
                        Screen = Convert.ToString(r["Screen"]), OpId = Convert.ToString(r["OpId"]), Op = Convert.ToString(r["Op"]), Tbl = "Products", Action = "B",
                        Kind = "تعديل جماعي", Record = n + " صنف",
                        Details = "سعر البيع لـ " + n + " صنف (سُجّل قبل السطر المختصر: سطر لكل صنف) — انقر مرتين لرؤية الأصناف",
                    };
                    if (it.User == "") it.User = "—";
                    items.Add(it);
                }
            }

            // الإضافات من جداولها (بلا جهاز ولا شاشة)
            bool addsOk = chkAdds.Checked && machVal == null && (typeSql == "" || ((Opt)cmbType.SelectedItem).Text == "الفواتير");
            if (addsOk) items.AddRange(Additions(d1, d2, userVal));
            items = items.OrderByDescending(i => i.At).ThenByDescending(i => i.Id).ToList();
            Render();
            // القديم في الأرشيف: يُفتح تلقائياً مرة واحدة إن طُلبت فترة أقدم مما في البرنامج، أو لم يوجد شيء لهذا السجل
            if (arcConn == null && !arcTried)
            {
                bool need;
                if (recTbl != null) need = !items.Any(i => i.Action != "A");   // سطر "إضافة" يأتي من جدول الفواتير لا من السجل
                else
                {
                    object oldest = Db.Scalar("SELECT MIN(At) FROM AuditLog");
                    need = oldest == null || oldest is DBNull || string.CompareOrdinal(d1, Convert.ToString(oldest).Substring(0, 10)) < 0;
                }
                // يُفتح مباشرة (قد نكون داخل المُنشئ قبل ربط حدث الخانة)، ثم تُعلَّم الخانة دون إعادة تحميل مزدوجة
                if (need && AuditArchive.Files().Count > 0 && OpenArchive())
                {
                    loading = true; chkArc.Checked = true; loading = false;
                    Reload();
                }
            }
        }

        DataTable Q(string sql, params object[] p)
        {
            if (arcConn == null) return Db.Query(sql, p);
            using (var cmd = Db.Cmd(arcConn, sql, p))
            using (var r = cmd.ExecuteReader())
            {
                var t = new DataTable();
                t.Load(r);
                return t;
            }
        }

        bool OpenArchive()
        {
            if (arcConn != null) return true;
            arcTried = true;
            long rows;
            try
            {
                Cursor = Cursors.WaitCursor;
                arcPath = AuditArchive.BuildMerged(out arcFiles, out rows);
                if (arcPath == null) { UI.Warn(this, "لا يوجد أرشيف بعد: كل سجل التعديلات ما زال في البرنامج."); return false; }
                arcConn = Db.Open();
                Db.ExecTx(arcConn, null, "ATTACH DATABASE @p0 AS arc", arcPath);
                const string cols = "Id,At,UserId,Machine,Screen,OpId,Op,Tbl,RowKey,Label,Action,Changes";
                // ما نُقل حُذف من البرنامج؛ إن بقي سطر في الاثنين (أرشفة انقطعت) يُعرض مرة واحدة
                Db.ExecTx(arcConn, null, "CREATE TEMP VIEW AllAudit AS SELECT " + cols + " FROM main.AuditLog UNION ALL SELECT " + cols +
                                         " FROM arc.AuditLog WHERE Id < (SELECT IFNULL(MIN(Id), 9e18) FROM main.AuditLog)");
                return true;
            }
            catch (Exception ex)
            {
                CloseArchive();
                UI.Warn(this, "تعذّر فتح الأرشيف: " + ex.Message);
                return false;
            }
            finally { Cursor = Cursors.Default; }
        }

        void CloseArchive()
        {
            try { arcConn?.Dispose(); } catch { }
            arcConn = null;
            if (arcPath != null)
            {
                System.Data.SQLite.SQLiteConnection.ClearAllPools();
                try { System.IO.File.Delete(arcPath); } catch { }
                arcPath = null;
            }
        }

        Item FromRow(DataRow r)
        {
            var it = new Item
            {
                Id = Convert.ToInt64(r["AId"]), At = Convert.ToString(r["At"]), User = Convert.ToString(r["UName"]), Machine = Convert.ToString(r["Machine"]),
                Screen = Convert.ToString(r["Screen"]), OpId = Convert.ToString(r["OpId"]), Op = Convert.ToString(r["Op"]), Tbl = Convert.ToString(r["Tbl"]),
                Key = Convert.ToString(r["RowKey"]), Label = Convert.ToString(r["Label"]), Action = Convert.ToString(r["Action"]), Changes = Convert.ToString(r["Changes"])
            };
            if (it.User == "") it.User = "—";
            Describe(it);
            return it;
        }

        /// <summary>البيع والشراء والدفعات والمصاريف والمرتجعات: من أضافها ومتى (من جداولها).</summary>
        IEnumerable<Item> Additions(string d1, string d2, object userVal)
        {
            string[][] q =
            {
                new[] { "Sales", "SELECT s.Id + 0 AS K, s.Date AS At, s.UserId AS U, IFNULL(c.Name,'نقدي') AS L, s.Net AS A1, s.Paid AS A2, 'SYP' AS Cur, '' AS X FROM Sales s LEFT JOIN Customers c ON c.Id=s.CustomerId" , "s" },
                new[] { "Purchases", "SELECT p.Id + 0, p.Date, p.UserId, IFNULL(s.Name,'—'), p.Net, p.Paid, IFNULL(p.Currency,'SYP'), IFNULL(p.InvoiceNo,'') FROM Purchases p LEFT JOIN Suppliers s ON s.Id=p.SupplierId", "p" },
                new[] { "Payments", "SELECT y.Id + 0, y.Date, y.UserId, CASE y.PartyType WHEN 'C' THEN IFNULL((SELECT Name FROM Customers WHERE Id=y.PartyId),'') ELSE IFNULL((SELECT Name FROM Suppliers WHERE Id=y.PartyId),'') END, y.Amount, 0, IFNULL(y.Currency,'SYP'), y.PartyType || '|' || IFNULL(y.Note,'') FROM Payments y", "y" },
                new[] { "Expenses", "SELECT x.Id + 0, x.Date, x.UserId, IFNULL(x.Description,''), x.Amount, 0, 'SYP', IFNULL(x.Category,'') FROM Expenses x", "x" },
                new[] { "SaleReturns", "SELECT r.Id + 0, r.Date, r.UserId, IFNULL(c.Name,'نقدي'), r.Total, r.RefundCash, 'SYP', r.SaleId FROM SaleReturns r LEFT JOIN Customers c ON c.Id=r.CustomerId", "r" },
                new[] { "PurchaseReturns", "SELECT r.Id + 0, r.Date, r.UserId, IFNULL(s.Name,'—'), r.Total, r.RefundCash, IFNULL(r.Currency,'SYP'), r.PurchaseId FROM PurchaseReturns r LEFT JOIN Suppliers s ON s.Id=r.SupplierId", "r" },
            };
            var users = Names("Users");
            foreach (var t in q)
            {
                if (recTbl != null && recTbl != t[0]) continue;
                var ps = new List<object>();
                var w = new List<string>();
                if (recTbl != null) { w.Add(t[2] + ".Id=@p0"); ps.Add(recKey); }
                else
                {
                    w.Add("substr(" + t[2] + ".Date,1,10) BETWEEN @p0 AND @p1"); ps.Add(d1); ps.Add(d2);
                    if (userVal is long) { w.Add(t[2] + ".UserId=@p2"); ps.Add(userVal); }
                    else if (Equals(userVal, Outside)) w.Add(t[2] + ".UserId IS NULL");
                }
                foreach (DataRow r in Db.Query(t[1] + " WHERE " + string.Join(" AND ", w) + " ORDER BY 1 DESC LIMIT " + MaxRows, ps.ToArray()).Rows)
                {
                    string cur = Convert.ToString(r[6]) == "USD" ? " $" : "";
                    double a1 = Db.D(r[4]), a2 = Db.D(r[5]);
                    string x = Convert.ToString(r[7]);
                    var it = new Item
                    {
                        Id = 0, At = Convert.ToString(r[1]), Tbl = t[0], Key = Convert.ToString(r[0]), Label = Convert.ToString(r[3]), Action = "A",
                        User = r[2] is DBNull ? "—" : (users.TryGetValue(Convert.ToInt64(r[2]), out string un) ? un : "—"), Kind = "إضافة"
                    };
                    switch (t[0])
                    {
                        case "Sales": it.Op = "فاتورة بيع " + it.Key; it.Details = "الصافي " + Audit.M(a1) + "، المدفوع " + Audit.M(a2); break;
                        case "Purchases": it.Op = "فاتورة مشتريات " + it.Key; it.Details = "الصافي " + Audit.M(a1) + cur + "، المدفوع " + Audit.M(a2) + cur + (x != "" ? "، رقم فاتورة المورد " + x : ""); break;
                        case "Payments":
                            bool c = x.StartsWith("C|");
                            it.Op = c ? "دفعة من زبون" : "دفعة لمورد";
                            it.Details = "المبلغ " + Audit.M(a1) + cur + (x.Length > 2 ? "، " + x.Substring(2) : "");
                            break;
                        case "Expenses": it.Op = "مصروف"; it.Details = "المبلغ " + Audit.M(a1) + (x != "" ? "، " + x : ""); break;
                        case "SaleReturns": it.Op = "مرتجع مبيعات " + it.Key; it.Details = "على الفاتورة " + x + "، القيمة " + Audit.M(a1) + "، رُدّ نقداً " + Audit.M(a2); break;
                        default: it.Op = "مرتجع مشتريات " + it.Key; it.Details = "على الفاتورة " + x + "، القيمة " + Audit.M(a1) + cur; break;
                    }
                    it.Record = TableAr(t[0]) + (IsDoc(t[0]) ? " " + it.Key : "") + (it.Label != "" ? " — " + it.Label : "");
                    yield return it;
                }
            }
        }

        // ---------------- العرض ----------------
        void Render()
        {
            string q = txtSearch.Text.Trim();
            var t = new DataTable();
            foreach (var c in new[] { "الوقت", "المستخدم", "الجهاز", "الشاشة", "العملية", "النوع", "السجل", "التفاصيل" }) t.Columns.Add(c, typeof(string));
            t.Columns.Add("Idx", typeof(int));
            int shown = 0;
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (q != "" && (it.Op + " " + it.Record + " " + it.Details + " " + it.User + " " + it.Screen).IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                t.Rows.Add(it.At.Length > 16 ? it.At.Substring(0, 16) : it.At, it.User, it.Machine, it.Screen, it.Op, it.Kind, it.Record, it.Details, i);
                shown++;
            }
            grid.DataSource = t;
            grid.Columns["Idx"].Visible = false;
            grid.Columns["الوقت"].FillWeight = 70;
            grid.Columns["المستخدم"].FillWeight = 60;
            grid.Columns["الجهاز"].FillWeight = 45;
            grid.Columns["الشاشة"].FillWeight = 65;
            grid.Columns["العملية"].FillWeight = 95;
            grid.Columns["النوع"].FillWeight = 58;
            grid.Columns["السجل"].FillWeight = 110;
            grid.Columns["التفاصيل"].FillWeight = 300;
            grid.Columns["التفاصيل"].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders;
            foreach (DataGridViewColumn c in grid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            lblCount.Text = shown + " سطر" + (arcConn != null ? " (مع الأرشيف: " + arcFiles + " ملف)" : "") + (items.Count >= MaxRows ? " (يُعرض آخر " + MaxRows + " فقط: ضيّق الفترة)" : "") +
                            "   |   انقر مرتين على سطر لرؤية العملية كاملة بكل تفاصيلها   |   الأحمر: حذف أو رمز خاطئ، الأخضر: إضافة، الأصفر: موافقات، الرمادي: إعادة تسعير آلية";
        }

        Item ItemAt(int rowIndex)
        {
            if (rowIndex < 0 || rowIndex >= grid.Rows.Count) return null;
            object v = grid.Rows[rowIndex].Cells["Idx"].Value;
            int i = v == null || v is DBNull ? -1 : Convert.ToInt32(v);
            return i >= 0 && i < items.Count ? items[i] : null;
        }

        void PaintRow(int rowIndex)
        {
            var it = ItemAt(rowIndex);
            if (it == null) return;
            var st = grid.Rows[rowIndex].DefaultCellStyle;
            // تعديل آلي جماعي (إعادة التسعير بعد تغيير سعر الصرف): رمادي ليتميّز عن التعديل اليدوي
            if (it.Action == "B" || (it.Action == "U" && it.Op.StartsWith(RepricePrefix))) { st.BackColor = BulkBack; st.ForeColor = Color.DimGray; }
            else if (it.Action == "D" || it.Op.StartsWith("إلغاء") || it.Op == "رمز دخول خاطئ") st.BackColor = Color.FromArgb(255, 228, 228);
            else if (it.Action == "A") st.BackColor = Color.FromArgb(232, 246, 232);
            else if (it.Op.StartsWith("موافقات")) st.BackColor = Color.FromArgb(255, 248, 215);
            else if (it.Action == "U" || it.Action == "I") st.BackColor = Color.FromArgb(255, 241, 226);
        }

        /// <summary>كل ما سُجّل في العملية نفسها (السطر المقروء + أسطر التغيير الخام)، أو السطر وحده.</summary>
        void ShowOperation(int rowIndex)
        {
            var it = ItemAt(rowIndex);
            if (it == null) return;
            var list = new List<Item>();
            if (it.OpId != "")
                foreach (DataRow r in Q("SELECT a.Id + 0 AS AId, a.At, IFNULL(u.Name,'') AS UName, IFNULL(a.Machine,'') AS Machine, IFNULL(a.Screen,'') AS Screen, IFNULL(a.OpId,'') AS OpId, " +
                                               "IFNULL(a.Op,'') AS Op, IFNULL(a.Tbl,'') AS Tbl, IFNULL(a.RowKey,'') AS RowKey, IFNULL(a.Label,'') AS Label, a.Action, IFNULL(a.Changes,'') AS Changes " +
                                               "FROM " + Src + " a LEFT JOIN Users u ON u.Id=a.UserId WHERE a.OpId=@p0 ORDER BY a.Action='E' DESC, a.Id", it.OpId).Rows)
                    list.Add(FromRow(r));
            else list.Add(it);

            var sb = new StringBuilder();
            sb.AppendLine("الوقت: " + it.At + "    المستخدم: " + it.User + (it.Machine != "" ? "    الجهاز: " + it.Machine : ""));
            if (it.Screen != "") sb.AppendLine("الشاشة: " + it.Screen);
            if (it.Op != "") sb.AppendLine("العملية: " + it.Op);
            sb.AppendLine(new string('─', 60));
            foreach (var x in list)
            {
                sb.AppendLine("• " + x.Kind + (x.Record != "" ? " — " + x.Record : "") + (x.Action == "E" ? "" : "   (" + x.At.Substring(Math.Min(11, x.At.Length)) + ")"));
                if (x.Action == "B" && x.Changes != "")
                {
                    // السطر الجماعي: كل الصفوف بأسمائها
                    List<string> rows;
                    try { rows = BulkLines(x, null, out string head); sb.AppendLine("     " + head); }
                    catch { rows = new List<string> { x.Changes }; }
                    foreach (var line in rows) sb.AppendLine("     " + line);
                    continue;
                }
                foreach (var line in x.Details.Split(new[] { "؛ " }, StringSplitOptions.RemoveEmptyEntries)) sb.AppendLine("     " + line);
            }
            using (var f = new Form())
            {
                UI.Rtl(f);
                f.Text = "تفاصيل العملية" + (it.Op != "" ? ": " + it.Op : "");
                f.Width = 900; f.Height = 620; f.StartPosition = FormStartPosition.CenterParent;
                var tb = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Both, WordWrap = true, Text = sb.ToString(), BackColor = Color.White };
                f.Controls.Add(tb);
                f.ShowDialog(this);
            }
        }

        // ---------------- الصياغة ----------------
        static readonly Dictionary<string, string> TableNames = new Dictionary<string, string>
        {
            { "Products", "صنف" }, { "Customers", "زبون" }, { "Suppliers", "مورد" }, { "ProductGroups", "صنف رئيسي" }, { "Users", "مستخدم" },
            { "Sales", "فاتورة بيع" }, { "SaleItems", "سطر فاتورة بيع" }, { "Purchases", "فاتورة مشتريات" }, { "PurchaseItems", "سطر فاتورة مشتريات" },
            { "SaleReturns", "مرتجع مبيعات" }, { "SaleReturnItems", "سطر مرتجع مبيعات" }, { "PurchaseReturns", "مرتجع مشتريات" }, { "PurchaseReturnItems", "سطر مرتجع مشتريات" },
            { "Payments", "دفعة" }, { "Expenses", "مصروف" }, { "CustomerLedger", "سطر من الدفتر القديم" }, { "PackBarcodes", "رابط علبة" },
            { "ProductAliases", "اسم عند المورد" }, { "Shifts", "وردية" }, { "Settings", "إعداد" }, { "App", "" },
            { "Offers", "عرض" }, { "OfferDays", "يوم عرض" }, { "OfferItems", "صنف في عرض" },
            { "ValueGroups", "بند بضاعة بالقيمة" }, { "ValueGroupItems", "صنف في بند بالقيمة" }, { "ValueCounts", "قيمة بضاعة" },
            { "CashDays", "عدّ الصندوق" }, { "SafeMoves", "حركة خزنة" },
        };

        static string TableAr(string t) { return TableNames.TryGetValue(t ?? "", out string s) ? s : t; }
        static bool IsDoc(string t) { return t == "Sales" || t == "Purchases" || t == "SaleReturns" || t == "PurchaseReturns" || t == "Payments" || t == "Expenses"; }

        static readonly Dictionary<string, string> Cols = new Dictionary<string, string>
        {
            { "Name", "الاسم" }, { "Barcode", "الباركود" }, { "Category", "القسم" }, { "CostPrice", "سعر الشراء" }, { "CostCurrency", "عملة الشراء" },
            { "SellPrice", "سعر البيع" }, { "Stock", "المخزون" }, { "MinStock", "الحد الأدنى" }, { "MaxStock", "الحد الأعلى" }, { "Margin", "نسبة الربح" }, { "ProdDate", "تاريخ الإنتاج" },
            { "ExpiryDate", "تاريخ الانتهاء" }, { "GroupId", "الصنف الرئيسي" }, { "OpenPrice", "يُسعَّر عند البيع" }, { "UserId", "أضافه" },
            { "Phone", "الهاتف" }, { "Frozen", "مجمّد" }, { "FrozenDate", "تاريخ التجميد" }, { "OpeningBalance", "الرصيد الافتتاحي" }, { "OpeningDate", "تاريخ الرصيد الافتتاحي" },
            { "Note", "البيان" }, { "Date", "التاريخ" }, { "CustomerId", "الزبون" }, { "SupplierId", "المورد" }, { "Total", "المجموع" }, { "Discount", "الخصم" },
            { "Net", "الصافي" }, { "Paid", "المدفوع" }, { "Remaining", "المتبقي" }, { "PrevBalance", "الرصيد السابق" }, { "SaleId", "الفاتورة" }, { "PurchaseId", "الفاتورة" },
            { "ProductId", "الصنف" }, { "Qty", "الكمية" }, { "UnitPrice", "السعر" }, { "UnitCost", "الكلفة" }, { "Gift", "هدية" }, { "InvoiceNo", "رقم فاتورة المورد" },
            { "Currency", "العملة" }, { "Rate", "سعر الصرف" }, { "UsdRate", "سعر صرف الأصناف المسعّرة بالدولار" }, { "NetSYP", "الصافي بالليرة" }, { "PaidSYP", "المدفوع بالليرة" }, { "RemainingSYP", "المتبقي بالليرة" },
            { "PartyType", "نوع الجهة" }, { "PartyId", "الجهة" }, { "Amount", "المبلغ" }, { "Description", "البيان" }, { "ReturnId", "المرتجع" },
            { "DebtReduction", "من الدين" }, { "RefundCash", "نقداً" }, { "Perms", "الصلاحيات" }, { "Active", "فعّال" }, { "PinHash", "رمز الدخول" },
            { "Machine", "الجهاز" }, { "StartAt", "بداية الوردية" }, { "EndAt", "نهاية الوردية" }, { "Invoices", "عدد الفواتير" }, { "NetSales", "صافي المبيعات" },
            { "CashExpected", "المتوقع بالصندوق" }, { "CashCounted", "المعدود بالصندوق" }, { "Seq", "الترتيب" }, { "Debit", "عليه" }, { "Credit", "له" },
            { "Source", "المصدر" }, { "Alias", "الاسم عند المورد" }, { "Pieces", "عدد القطع" }, { "PackCost", "سعر العلبة" }, { "PackBarcode", "باركود العلبة" },
            { "PackPieces", "قطع العلبة" }, { "V", "القيمة" },
            { "Title", "اسم العرض" }, { "FromTime", "من الساعة" }, { "ToTime", "إلى الساعة" }, { "Stopped", "موقوف" }, { "CreatedAt", "أُنشئ" },
            { "OfferId", "العرض" }, { "Day", "اليوم" }, { "OfferPrice", "سعر العرض" }, { "ListPrice", "السعر قبل العرض" },
            { "ValueGroupId", "رقم البند" }, { "Value", "القيمة" }, { "Expected", "المتوقع" }, { "DiffSyp", "الفرق عن المتوقع (ل.س)" }, { "At", "التاريخ" },
            { "Void", "ملغى" }, { "VoidReason", "سبب الإلغاء" }, { "VoidAt", "أُلغي في" }, { "VoidBy", "رقم من ألغاه" },
            { "CountSyp", "المعدود ل.س" }, { "CountUsd", "المعدود $" }, { "Diff", "الفرق" }, { "MorningAt", "وقت الافتتاح" }, { "MorningSyp", "الصباح ل.س" },
            { "ShamSyp", "شام كاش" }, { "SyrSyp", "سيريتل كاش" }, { "ECash", "الرصيد معاً" }, { "Conv", "تحوّل بين النقد والرصيد" },
            { "MorningUsd", "الصباح $" }, { "MorningRate", "سعر الصرف صباحاً" }, { "MorningDiff", "فرق الصباح" }, { "MorningBy", "رقم من افتتح" },
        };

        static readonly HashSet<string> SkipCols = new HashSet<string> { "Id", "EditedBy", "EditedAt", "PinSalt", "Norm", "Marks", "MoveMark", "ECashInMark", "ECashOutMark", "ECashRef", "ECashGroup", "StockSetAt" };

        static readonly Dictionary<string, string> SettingNames = new Dictionary<string, string>
        {
            { "rate", "سعر الصرف" }, { "shop_name", "اسم المحل" }, { "shop_phone", "هاتف المحل" }, { "phone_whatsapp", "إشارة واتساب بجانب الرقم" },
            { "facebook_url", "رابط صفحة فيسبوك" }, { "facebook_name", "اسم صفحة فيسبوك" }, { "facebook_on_receipt", "باركود فيسبوك في الإيصال" }, { "opening_cash", "النقد الافتتاحي في الصندوق" },
            { "opening_capital", "رأس المال المبدئي" }, { "debt_limit", "حد الدين" }, { "freeze_days", "أيام تجميد الدين" }, { "min_margin", "أقل نسبة ربح (%)" },
            { "print_mode", "نوع الطباعة" }, { "receipt_printer", "طابعة الإيصالات" }, { "auto_print", "الطباعة التلقائية" }, { "stock_warning", "تنبيه المخزون" },
            { "daily_bal_print", "طباعة أرصدة الزبائن يومياً" }, { "daily_bal_time", "ساعة طباعة الأرصدة" }, { "expiry_warn_days", "أيام التنبيه قبل الصلاحية" },
            { "opening_stock_value", "قيمة المخزون الافتتاحي" }, { "opening_stock_items", "عدد أصناف المخزون الافتتاحي" }, { "opening_stock_date", "تاريخ المخزون الافتتاحي" },
        };

        Dictionary<string, Dictionary<long, string>> nameCache = new Dictionary<string, Dictionary<long, string>>();

        Dictionary<long, string> Names(string table)
        {
            if (nameCache.TryGetValue(table, out var d)) return d;
            d = new Dictionary<long, string>();
            foreach (DataRow r in Db.Query("SELECT Id + 0 AS K, Name FROM " + table).Rows) d[Convert.ToInt64(r["K"])] = Convert.ToString(r["Name"]);
            nameCache[table] = d;
            return d;
        }

        void Describe(Item it)
        {
            it.Kind = it.Action == "U" ? "تعديل" : it.Action == "D" ? "حذف" : it.Action == "I" ? "إضافة" : it.Action == "B" ? "تعديل جماعي" : it.Op == "رمز دخول خاطئ" ? "تنبيه" : "حدث";
            if (it.Action == "B")
            {
                try
                {
                    // في سجل صف واحد: سطر هذا الصف فقط؛ وإلا ملخص العملية
                    string only = recTbl == it.Tbl ? recKey : null;
                    var rows = BulkLines(it, only, out string head);
                    if (only != null && rows.Count > 0)
                    {
                        it.Record = (TableAr(it.Tbl) + (recLabel != "" ? " — " + recLabel : "")).Trim();
                        string rate = BulkRate(it);
                        it.Details = rows[0] + (rate != "" ? " (" + rate + ")" : "");
                    }
                    else
                    {
                        it.Record = BulkCount(it) + " " + TableAr(it.Tbl);
                        it.Details = head + " — انقر مرتين لرؤية " + (it.Tbl == "Products" ? "الأصناف" : "الصفوف");
                    }
                }
                catch { it.Details = it.Changes; }
                return;
            }
            string tn = TableAr(it.Tbl);
            if (it.Tbl == "Settings") it.Record = "إعداد: " + (SettingNames.TryGetValue(it.Key, out string sn) ? sn : it.Key);
            else if (it.Tbl == "App") it.Record = it.Label;
            else it.Record = (tn + (IsDoc(it.Tbl) && it.Key != "" ? " " + it.Key : "") + (it.Label != "" ? " — " + it.Label : "")).Trim();
            if (it.Action == "E" && it.Record == it.Op) it.Record = "";
            try { it.Details = Details(it); }
            catch { it.Details = it.Changes; }
        }

        string Details(Item it)
        {
            if (it.Changes == "") return "";
            using (var doc = JsonDocument.Parse(it.Changes))
            {
                var root = doc.RootElement;
                if (it.Action == "E") return root.TryGetProperty("msg", out var m) ? m.GetString() : it.Changes;
                var parts = new List<string>();
                foreach (var p in root.EnumerateObject())
                {
                    if (SkipCols.Contains(p.Name)) continue;
                    string title = it.Tbl == "Settings" ? "القيمة" : (Cols.TryGetValue(p.Name, out string ct) ? ct : p.Name);
                    if (it.Tbl == "Expenses" && p.Name == "Category") title = "النوع";
                    if (it.Action == "U" || (it.Action == "I" && p.Value.ValueKind == JsonValueKind.Array))
                    {
                        if (p.Value.ValueKind != JsonValueKind.Array || p.Value.GetArrayLength() != 2) continue;
                        string a = Val(it, p.Name, p.Value[0]), b = Val(it, p.Name, p.Value[1]);
                        parts.Add(it.Action == "I" ? title + ": " + b : title + ": " + a + " ← " + b);
                    }
                    else
                    {
                        if (p.Value.ValueKind == JsonValueKind.Null) continue;
                        parts.Add(title + ": " + Val(it, p.Name, p.Value));
                    }
                }
                return (it.Action == "D" ? "حُذف — " : "") + string.Join("؛ ", parts);
            }
        }

        // ---------------- السطر الجماعي (B): {"rate":[قبل,بعد]?, "col":"SellPrice", "n":131, "p":[[Id,قبل,بعد],...]} ----------------
        static int BulkCount(Item it)
        {
            using (var doc = JsonDocument.Parse(it.Changes))
                return doc.RootElement.TryGetProperty("n", out var n) && n.TryGetInt32(out int v) ? v : 0;
        }

        /// <summary>"سعر الصرف 160 ← 159" إن كان التعديل الجماعي بسبب تغيير سعر الصرف، وإلا فارغ.</summary>
        static string BulkRate(Item it)
        {
            using (var doc = JsonDocument.Parse(it.Changes))
            {
                if (!doc.RootElement.TryGetProperty("rate", out var r) || r.ValueKind != JsonValueKind.Array || r.GetArrayLength() != 2) return "";
                string a = r[0].ValueKind == JsonValueKind.Number ? r[0].GetRawText() : "—", b = r[1].ValueKind == JsonValueKind.Number ? r[1].GetRawText() : "—";
                return "سعر الصرف " + a + " ← " + b;
            }
        }

        /// <summary>
        /// أسطر التعديل الجماعي مقروءة "الاسم: قبل ← بعد" مرتبة بالاسم (onlyKey: صف واحد فقط).
        /// head: ملخص العملية، مثل "سعر البيع لـ 131 صنف، سعر الصرف 160 ← 159".
        /// </summary>
        List<string> BulkLines(Item it, string onlyKey, out string head)
        {
            using (var doc = JsonDocument.Parse(it.Changes))
            {
                var root = doc.RootElement;
                string col = root.TryGetProperty("col", out var c) ? c.GetString() : "";
                string title = Cols.TryGetValue(col, out string ct) ? ct : col;
                int n = root.TryGetProperty("n", out var nn) && nn.TryGetInt32(out int nv) ? nv : 0;
                string rate = BulkRate(it);
                head = title + " لـ " + n + " " + (it.Tbl == "Products" ? "صنف" : "صف") + (rate != "" ? "، " + rate : "");

                var names = it.Tbl == "Products" ? Names("Products") : new Dictionary<long, string>();
                var outp = new List<KeyValuePair<string, string>>();
                if (root.TryGetProperty("p", out var p) && p.ValueKind == JsonValueKind.Array)
                    foreach (var e in p.EnumerateArray())
                    {
                        if (e.ValueKind != JsonValueKind.Array || e.GetArrayLength() != 3) continue;
                        string key = e[0].GetRawText();
                        if (onlyKey != null && key != onlyKey) continue;
                        long id;
                        string name = long.TryParse(key, NumberStyles.Integer, Inv, out id) && names.TryGetValue(id, out string nm) ? nm : "#" + key;
                        string line = (onlyKey != null ? title : name) + ": " + Val(it, col, e[1]) + " ← " + Val(it, col, e[2]);
                        outp.Add(new KeyValuePair<string, string>(name, line));
                    }
                return outp.OrderBy(x => x.Key, StringComparer.CurrentCulture).Select(x => x.Value).ToList();
            }
        }

        string Val(Item it, string col, JsonElement v)
        {
            if (v.ValueKind == JsonValueKind.Null || v.ValueKind == JsonValueKind.Undefined) return "—";
            string s = v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText();
            double n = 0;
            bool num = v.ValueKind == JsonValueKind.Number && double.TryParse(s, NumberStyles.Float, Inv, out n);
            switch (col)
            {
                case "Margin": return !num ? s : n < 0 ? "سعر ثابت" : (n * 100).ToString("0.##", Inv) + "%";
                case "CostCurrency": case "Currency": return s == "USD" ? "دولار" : s == "SYP" ? "ليرة" : s;
                case "Gift": case "Frozen": case "Active": case "OpenPrice": case "Void": return num ? (n != 0 ? "نعم" : "لا") : s;
                case "PartyType": return s == "C" ? "زبون" : s == "S" ? "مورد" : s;
                case "UserId": case "EditedBy": return num && Names("Users").TryGetValue((long)n, out string un) ? un : s;
                case "CustomerId": return num && Names("Customers").TryGetValue((long)n, out string cn) ? cn : s;
                case "SupplierId": return num && Names("Suppliers").TryGetValue((long)n, out string sn) ? sn : s;
                case "ProductId": return num && n == 0 ? "بند غير مسجّل" : num && Names("Products").TryGetValue((long)n, out string pn) ? pn : s;
                case "GroupId": return num && Names("ProductGroups").TryGetValue((long)n, out string gn) ? gn : s;
                case "PartyId": return s;
                case "Perms":
                    return string.Join("، ", s.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(k => Perm.Label(k.Trim())));
            }
            if (it.Tbl == "Settings" && it.Key == "rate") return s;
            if (num) return Audit.M(n);
            return s == "" ? "فارغ" : s;
        }
    }
}
