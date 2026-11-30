using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>صفحة الزبائن (customers=true) أو الموردين (false): إضافة، تعديل، حذف، دفعات، كشف حساب.
    /// الموردون: الرصيد منفصل بعملتين (دولار وليرة).</summary>
    public class PartiesForm : Form
    {
        const string ColSyp = "الرصيد (ل.س)";
        const string ColUsd = "الرصيد ($)";

        readonly bool cust;
        readonly string table;
        readonly string type;
        readonly DataGridView grid = new DataGridView();
        readonly TextBox txtSearch = new TextBox();
        readonly Label lblTotal = new Label();
        DataTable tbl = new DataTable();
        readonly UndoStack undo = new UndoStack();

        public PartiesForm(bool customers)
        {
            cust = customers;
            table = cust ? "Customers" : "Suppliers";
            type = cust ? "C" : "S";
            UI.Rtl(this);
            KeyPreview = true;
            Text = cust ? "الزبائن" : "الموردون";
            WindowState = FormWindowState.Maximized;

            UI.SetupGrid(grid, true);
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.MultiSelect = false;
            grid.CellDoubleClick += (a, b) => { if (b.RowIndex >= 0) Statement(); };
            grid.DataBindingComplete += (a, b) => FormatGrid();

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 60, Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            txtSearch.Width = 220;
            txtSearch.Margin = new Padding(4, 10, 4, 0);
            txtSearch.PlaceholderText = "بحث بالاسم";
            txtSearch.TextChanged += (a, b) => ApplyFilter();
            bar.Controls.Add(UI.Lbl("بحث:"));
            bar.Controls.Add(txtSearch);
            bar.Controls.Add(Btn(cust ? "إضافة زبون" : "إضافة مورد", (a, b) => AddOrEdit(false)));
            bar.Controls.Add(Btn("تعديل", (a, b) => AddOrEdit(true)));
            bar.Controls.Add(Btn("حذف", (a, b) => DeleteCurrent()));
            bar.Controls.Add(Btn(cust ? "تسجيل دفعة من الزبون" : "تسجيل دفعة للمورد", (a, b) => Pay()));
            bar.Controls.Add(Btn("كشف حساب", (a, b) => Statement()));
            if (cust) bar.Controls.Add(Btn("فواتير الدين", (a, b) => DebtInvoices()));
            bar.Controls.Add(UndoStack.MakeButton(DoUndo));
            KeyDown += (a, b) => { if (b.Control && b.KeyCode == Keys.Z && !(ActiveControl is TextBox)) { b.Handled = true; DoUndo(); } };

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 44 };
            lblTotal.Dock = DockStyle.Fill;
            lblTotal.Font = new Font("Segoe UI", 12, FontStyle.Bold);
            lblTotal.Padding = new Padding(10, 10, 0, 0);
            bottom.Controls.Add(lblTotal);

            Controls.Add(grid);
            Controls.Add(bottom);
            Controls.Add(bar);
            Reload();
        }

        static Button Btn(string text, EventHandler h)
        {
            var b = new Button { Text = text, AutoSize = true, Margin = new Padding(6, 8, 4, 0) };
            b.Click += h;
            return b;
        }

        void DoUndo()
        {
            string what = undo.Undo();
            if (what == null) { UI.Info(this, "لا يوجد ما يمكن التراجع عنه."); return; }
            Reload();
        }

        void Reload()
        {
            tbl = Db.Query(Sql.PartyBalances(cust));
            grid.DataSource = tbl;
            ApplyFilter();
            FormatGrid();

            double sumSyp = 0, sumUsd = 0;
            foreach (DataRow r in tbl.Rows)
            {
                double s = Db.D(r[ColSyp]); if (s > 0) sumSyp += s;
                if (!cust) { double u = Db.D(r[ColUsd]); if (u > 0) sumUsd += u; }
            }
            lblTotal.Text = cust
                ? "إجمالي ما لنا عند الزبائن: " + sumSyp.ToString("N0") + " ل.س   |   العدد: " + tbl.Rows.Count
                : "إجمالي ما علينا للموردين:  " + sumUsd.ToString("N2") + " $   و   " + sumSyp.ToString("N0") + " ل.س   |   العدد: " + tbl.Rows.Count;
        }

        void ApplyFilter()
        {
            string t = txtSearch.Text.Trim().Replace("'", "''").Replace("[", "").Replace("]", "").Replace("%", "").Replace("*", "");
            tbl.DefaultView.RowFilter = t == "" ? "" : "[الاسم] LIKE '%" + t + "%'";
            FormatGrid();
        }

        /// <summary>إخفاء Id وتنسيق الأرقام وتلوين الصفوف. يُستدعى بعد كل ربط أو تصفية لأن الجدول يعيد بناء أعمدته.</summary>
        void FormatGrid()
        {
            if (grid.Columns["Id"] != null) grid.Columns["Id"].Visible = false;
            foreach (var cn in new[] { ColSyp, ColUsd })
            {
                if (grid.Columns[cn] == null) continue;
                grid.Columns[cn].DefaultCellStyle.Format = cn == ColUsd ? "N2" : "N0";
                grid.Columns[cn].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            }
            foreach (DataGridViewRow r in grid.Rows)
            {
                if (r.Cells.Count == 0) continue;
                DataGridViewCell cSyp = r.Cells[ColSyp];
                if (cSyp == null) continue;
                bool owed = Db.D(cSyp.Value) > 0 || (!cust && r.Cells[ColUsd] != null && Db.D(r.Cells[ColUsd].Value) > 0);
                r.DefaultCellStyle.ForeColor = owed ? Color.Firebrick : Color.Black;
                if (cust && grid.Columns["تنبيه"] != null && Convert.ToString(r.Cells["تنبيه"].Value) != "")
                {
                    r.DefaultCellStyle.ForeColor = Color.DarkRed;
                    r.DefaultCellStyle.Font = new Font("Segoe UI", 12, FontStyle.Bold);
                    r.DefaultCellStyle.BackColor = Color.FromArgb(255, 232, 232);
                }
                else if (cust && grid.Columns["الحالة"] != null && Convert.ToString(r.Cells["الحالة"].Value) == "مجمد")
                    r.DefaultCellStyle.BackColor = Color.FromArgb(232, 232, 240);
            }
        }

        bool Current(out int id, out string name)
        {
            id = 0; name = "";
            if (grid.CurrentRow == null || grid.CurrentRow.IsNewRow) { UI.Warn(this, "اختر سطراً أولاً."); return false; }
            id = Convert.ToInt32(grid.CurrentRow.Cells["Id"].Value);
            name = Convert.ToString(grid.CurrentRow.Cells["الاسم"].Value);
            return true;
        }

        void AddOrEdit(bool edit)
        {
            int id = 0; string oldName = ""; string oldPhone = ""; string oldNote = "";
            if (edit)
            {
                if (!Current(out id, out oldName)) return;
                oldPhone = Convert.ToString(grid.CurrentRow.Cells["الهاتف"].Value);
                if (cust && grid.Columns["ملاحظة"] != null) oldNote = Convert.ToString(grid.CurrentRow.Cells["ملاحظة"].Value);
            }
            string name = Prompt.Ask(edit ? "تعديل" : "إضافة", "الاسم:", oldName);
            if (name == null) return;
            name = name.Trim();
            if (name == "") { UI.Warn(this, "الاسم مطلوب."); return; }
            string phone = Prompt.Ask(edit ? "تعديل" : "إضافة", "الهاتف (اختياري):", oldPhone);
            if (phone == null) phone = oldPhone;
            // ملاحظة الزبون: سقف الدين أو حالته ("واقف حتى إشعار آخر")... تظهر في صفحة الزبائن والديون
            string note = oldNote;
            if (cust)
            {
                note = Prompt.Ask(edit ? "تعديل" : "إضافة", "ملاحظة (اختياري، مثل سقف الدين):", oldNote);
                if (note == null) note = oldNote;
            }
            try
            {
                var ch = Db.TableChange.Begin(table);
                if (cust && edit) Db.Exec("UPDATE Customers SET Name=@p0, Phone=@p1, Note=@p2 WHERE Id=@p3", name, phone.Trim(), note.Trim(), id);
                else if (cust) Db.Exec("INSERT INTO Customers(Name,Phone,Note) VALUES(@p0,@p1,@p2)", name, phone.Trim(), note.Trim());
                else if (edit) Db.Exec("UPDATE " + table + " SET Name=@p0, Phone=@p1 WHERE Id=@p2", name, phone.Trim(), id);
                else Db.Exec("INSERT INTO " + table + "(Name,Phone) VALUES(@p0,@p1)", name, phone.Trim());
                undo.Push(edit ? "تعديل " + oldName : "إضافة " + name, ch.End());
                Reload();
            }
            catch (Exception ex)
            {
                UI.Warn(this, "تعذّر الحفظ (الاسم مكرر غالباً): " + ex.Message);
            }
        }

        void DeleteCurrent()
        {
            int id; string name;
            if (!Current(out id, out name)) return;
            // الحركات تشمل الفواتير والدفعات والمرتجعات، وللزبون أيضاً الرصيد السابق المستورد
            long moves = cust
                ? Convert.ToInt64(Db.Scalar("SELECT (SELECT COUNT(*) FROM Sales WHERE CustomerId=@p0) + (SELECT COUNT(*) FROM Payments WHERE PartyType='C' AND PartyId=@p0)" +
                                            " + (SELECT COUNT(*) FROM SaleReturns WHERE CustomerId=@p0) + (SELECT COUNT(*) FROM Customers WHERE Id=@p0 AND IFNULL(OpeningBalance,0)<>0)" +
                                            " + (SELECT COUNT(*) FROM CustomerLedger WHERE CustomerId=@p0)", id))
                : Convert.ToInt64(Db.Scalar("SELECT (SELECT COUNT(*) FROM Purchases WHERE SupplierId=@p0) + (SELECT COUNT(*) FROM Payments WHERE PartyType='S' AND PartyId=@p0)" +
                                            " + (SELECT COUNT(*) FROM PurchaseReturns WHERE SupplierId=@p0)", id));
            if (moves > 0) { UI.Warn(this, "لا يمكن حذف \"" + name + "\" لأن له حركات أو رصيداً مسجّلاً. يمكنك تعديل اسمه بدل حذفه."); return; }
            if (!UI.Confirm(this, "حذف \"" + name + "\"؟")) return;
            var ch = Db.TableChange.Begin(table);
            Db.Exec("DELETE FROM " + table + " WHERE Id=@p0", id);
            undo.Push("حذف " + name, ch.End());
            Reload();
        }

        void Pay()
        {
            int id; string name;
            if (!Current(out id, out name)) return;
            double usd = cust ? 0 : Db.D(grid.CurrentRow.Cells[ColUsd].Value);
            double syp = Db.D(grid.CurrentRow.Cells[ColSyp].Value);
            long pid = PayHelper.Pay(this, cust, id, name, usd, syp);
            if (pid > 0)
            {
                undo.Push("دفعة " + name, () => Db.Exec("DELETE FROM Payments WHERE Id=@p0", pid));
                Reload();
            }
        }

        // زر "استيراد زبائن وديون (CSV)" أُزيل: كان يكتب الرصيد الافتتاحي، وبعد نقل الشيت كاملاً إلى الدفتر القديم
        // (CustomerLedger) صار تشغيله يحسب الدين مرتين.

        void DebtInvoices()
        {
            int id; string name;
            if (!Current(out id, out name)) return;
            new DebtInvoicesForm(id, name).Show();
        }

        void Statement()
        {
            int id; string name;
            if (!Current(out id, out name)) return;
            new StatementForm(type, id, name).Show();
        }
    }

    /// <summary>كشف حساب زبون أو مورد. للمورد: رصيد تراكمي منفصل بالدولار وبالليرة.</summary>
    public class StatementForm : Form
    {
        readonly DataGridView grid = new DataGridView();
        readonly Label lbl = new Label();
        readonly CheckBox chkCash = new CheckBox();
        readonly string type, name;
        readonly int id;

        // طي الحساب المُصفّى (للزبون): كل الأسطر حتى آخر سطر صار فيه الرصيد صفراً بالضبط تُجمع في سطر واحد
        // أول الكشف رقمه SummaryId، والضغط عليه يفتحها أو يطويها. يبدأ الكشف مطوياً كل مرة يُفتح.
        const long SummaryId = -2;
        bool expanded;
        DateTime lastToggle = DateTime.MinValue;

        public StatementForm(string type, int id, string name)
        {
            this.type = type; this.id = id; this.name = name;
            UI.Rtl(this);
            Text = "كشف حساب: " + name;
            Width = 1000; Height = 640;
            StartPosition = FormStartPosition.CenterParent;
            bool cust = type == "C";

            UI.SetupGrid(grid, true);
            grid.CellClick += (a, b) => { if (b.RowIndex >= 0 && IsSummary(b.RowIndex)) Toggle(); };
            grid.KeyDown += (a, b) =>
            {
                if (b.KeyCode == Keys.Space && grid.CurrentRow != null && IsSummary(grid.CurrentRow.Index)) { b.Handled = true; Toggle(); }
            };
            grid.DataBindingComplete += (a, b) => StyleRows();
            grid.CellDoubleClick += (a, b) =>
            {
                if (b.RowIndex < 0) return;
                long invId = Convert.ToInt64(grid.Rows[b.RowIndex].Cells[0].Value);
                if (invId == SummaryId) return;      // الضغطة الأولى فتحته أو طوته
                if (invId <= 0)
                {
                    string desc = Convert.ToString(grid.Rows[b.RowIndex].Cells[2].Value);
                    if (cust && invId < 0) UI.Info(this, "هذا سطر من الدفتر القديم (صفحة الزبون في الشيت قبل البدء بالبرنامج) ولا توجد له فاتورة.");
                    else if (cust && desc.StartsWith("رصيد سابق")) UI.Info(this, "هذا رصيد سابق مستورد من دفترك القديم ولا توجد له فاتورة.");
                    return;
                }
                string h = (cust ? "فاتورة بيع رقم " : "فاتورة مشتريات رقم ") + invId;
                new InvoiceDetailsForm(cust, (int)invId, h).Show();
            };
            lbl.Dock = DockStyle.Top; lbl.Height = 50; lbl.Font = new Font("Segoe UI", 13, FontStyle.Bold);
            lbl.Padding = new Padding(10, 12, 0, 0);
            Controls.Add(grid);
            if (cust)
            {
                // الفواتير المدفوعة نقداً بالكامل مخفية افتراضياً؛ هذا الخيار يعرض الكشف الكامل
                chkCash.Text = "إظهار الفواتير النقدية (المدفوعة بالكامل عند البيع)";
                chkCash.Dock = DockStyle.Top; chkCash.Height = 30; chkCash.Padding = new Padding(10, 0, 10, 0);
                chkCash.CheckedChanged += (a, b) => Fill();
                Controls.Add(chkCash);
            }
            Controls.Add(lbl);
            Fill();
        }

        /// <summary>
        /// للزبون: الفاتورة المدفوعة نقداً بالكامل (المدفوع = الصافي) لا تغيّر الرصيد، فتُخفى ما لم يُختر
        /// "إظهار الفواتير النقدية"، حتى لا يمتلئ كشف الدين بما لا يخصّه. الرصيد نفسه لا يتغيّر.
        /// الترتيب: الرصيد الافتتاحي ثم أسطر الدفتر القديم بترتيبها في الشيت (g=0)، ثم حركات البرنامج بالتاريخ (g=1).
        /// أسطر الدفتر رقمها -1 (لا فاتورة لها).
        /// "Id + 0" لا "Id": DataTable.Load يجعل عمود Id الخام مفتاحاً أساسياً فيدمج الأسطر ذات الرقم نفسه
        /// (كل الدفعات رقمها 0، وكل أسطر الدفتر -1) فلا يبقى منها إلا آخرها.
        /// </summary>
        void Fill()
        {
            bool cust = type == "C";
            string cashFilter = cust && !chkCash.Checked ? "AND ABS(IFNULL(Net,0) - IFNULL(Paid,0)) > 0.0001 " : "";
            string sql = cust
                ? "SELECT Date AS d, 'فاتورة بيع رقم ' || Id AS t, 'SYP' AS cur, Net AS debit, Paid AS credit, Id + 0 AS inv, 1 AS g, 0 AS s FROM Sales WHERE CustomerId=@p0 " + cashFilter +
                  "UNION ALL SELECT Date, 'دفعة ' || IFNULL(Note,''), 'SYP', 0, Amount, 0, 1, 0 FROM Payments WHERE PartyType='C' AND PartyId=@p0 " +
                  "UNION ALL SELECT Date, 'مرتجع من فاتورة رقم ' || SaleId, 'SYP', 0, DebtReduction, SaleId, 1, 0 FROM SaleReturns WHERE CustomerId=@p0 AND DebtReduction>0 " +
                  "UNION ALL SELECT IFNULL(OpeningDate,''), 'رصيد سابق (مستورد من الدفتر القديم)', 'SYP', OpeningBalance, 0, 0, 0, -1 FROM Customers WHERE Id=@p0 AND IFNULL(OpeningBalance,0)<>0 " +
                  "UNION ALL SELECT IFNULL(Date,''), IFNULL(Note,''), 'SYP', IFNULL(Debit,0), IFNULL(Credit,0), -1, 0, Seq FROM CustomerLedger WHERE CustomerId=@p0 ORDER BY g, s, d"
                : "SELECT Date AS d, 'فاتورة مشتريات ' || IFNULL(InvoiceNo,'') AS t, IFNULL(Currency,'SYP') AS cur, Net AS debit, Paid AS credit, Id + 0 AS inv FROM Purchases WHERE SupplierId=@p0 " +
                  "UNION ALL SELECT Date, 'دفعة ' || IFNULL(Note,''), IFNULL(Currency,'SYP'), 0, Amount, 0 FROM Payments WHERE PartyType='S' AND PartyId=@p0 " +
                  "UNION ALL SELECT Date, 'مرتجع من فاتورة مشتريات رقم ' || PurchaseId, IFNULL(Currency,'SYP'), 0, DebtReduction, PurchaseId FROM PurchaseReturns WHERE SupplierId=@p0 AND DebtReduction>0 ORDER BY d";
            DataTable src = Db.Query(sql, id);

            var t = new DataTable();
            t.Columns.Add("رقم", typeof(long));
            t.Columns.Add("التاريخ", typeof(string));
            t.Columns.Add("البيان", typeof(string));
            t.Columns.Add("العملة", typeof(string));
            t.Columns.Add(cust ? "عليه (قيمة الفاتورة)" : "علينا (قيمة الفاتورة)", typeof(double));
            t.Columns.Add("المدفوع", typeof(double));
            if (!cust) t.Columns.Add("الرصيد ($)", typeof(double));
            t.Columns.Add("الرصيد (ل.س)", typeof(double));

            double runUsd = 0, runSyp = 0;
            var rows = new List<object[]>();
            foreach (DataRow r in src.Rows)
            {
                double debit = Db.D(r["debit"]), credit = Db.D(r["credit"]);
                string cur = Convert.ToString(r["cur"]);
                if (cur == "USD") runUsd += debit - credit; else runSyp += debit - credit;
                string d = Convert.ToString(r["d"]);
                if (d.Length > 16) d = d.Substring(0, 16);
                long inv = Convert.ToInt64(r["inv"]);
                if (cust) rows.Add(new object[] { inv, d, Convert.ToString(r["t"]), "ل.س", debit, credit, runSyp });
                else rows.Add(new object[] { inv, d, Convert.ToString(r["t"]), cur == "USD" ? "$" : "ل.س", debit, credit, runUsd, runSyp });
            }

            // الطي للزبون فقط: آخر سطر صار عنده الرصيد صفراً بالضبط (الرصيد السالب لا يُعدّ تصفيراً)
            int lastZero = -1;
            if (cust)
                for (int i = 0; i < rows.Count; i++)
                    if (Math.Abs((double)rows[i][6]) < 0.005) lastZero = i;
            if (lastZero >= 0)
            {
                double sumD = 0, sumC = 0;
                string from = "", to = "";
                for (int i = 0; i <= lastZero; i++)
                {
                    sumD += (double)rows[i][4];
                    sumC += (double)rows[i][5];
                    string s = (string)rows[i][1];
                    string day = s.Length >= 10 ? s.Substring(0, 10) : "";
                    if (day != "") { if (from == "") from = day; to = day; }
                }
                // علامة LRM حول التاريخ: بعد حرف عربي يعكس ويندوز أجزاء "2026-08-13" فيظهر "13-08-2026"
                Func<string, string> ltr = s => "‎" + s + "‎";
                string range = from == "" ? "" : from == to ? "بتاريخ " + ltr(from) : "من " + ltr(from) + " إلى " + ltr(to);
                // سطران داخل الخلية (يلتفّ النص، انظر StyleRows) لأن عمود البيان ضيق
                string text = expanded
                    ? "➖ إخفاء الحساب المُصفّى (" + (lastZero + 1) + " حركة)\n" + range
                    : "➕ حساب مُصفّى سابق (" + (lastZero + 1) + " حركة)\n" + range + (range == "" ? "" : "  —  ") + "اضغط للإظهار";
                t.Rows.Add(SummaryId, to, text, "ل.س", sumD, sumC, 0.0);
            }
            for (int i = expanded || lastZero < 0 ? 0 : lastZero + 1; i < rows.Count; i++)
                t.Rows.Add(rows[i]);

            grid.DataSource = t;
            foreach (DataGridViewColumn c in grid.Columns)
            {
                c.SortMode = DataGridViewColumnSortMode.NotSortable;   // الترتيب يكسر الرصيد التراكمي وسطر الطي
                if (c.ValueType != typeof(double)) continue;
                c.DefaultCellStyle.Format = "N2";
                c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            }
            UI.Col(grid, 0).Visible = false;
            UI.Col(grid, 2).FillWeight = 160;

            string head = name + "   |   الرصيد الحالي: " +
                (cust ? runSyp.ToString("N0") + " ل.س" : runUsd.ToString("N2") + " $   و   " + runSyp.ToString("N0") + " ل.س");
            bool owed = runSyp > 0 || (!cust && runUsd > 0);
            lbl.Text = head + (owed ? (cust ? "   (مطلوب منه)" : "   (مطلوب منا)") : "");
            StyleRows();
        }

        bool IsSummary(int rowIndex)
        {
            return rowIndex >= 0 && rowIndex < grid.Rows.Count && Convert.ToInt64(grid.Rows[rowIndex].Cells[0].Value) == SummaryId;
        }

        /// <summary>يفتح الأسطر المطوية أو يطويها. الضغطتان المتتاليتان (نقرتان) تُحسبان مرة واحدة.</summary>
        void Toggle()
        {
            if ((DateTime.Now - lastToggle).TotalMilliseconds < SystemInformation.DoubleClickTime) return;
            lastToggle = DateTime.Now;
            expanded = !expanded;
            Fill();
        }

        /// <summary>سطر الطي بخط عريض وخلفية زرقاء فاتحة؛ وعند الفتح تُلوَّن أسطر التصفير (الرصيد صفر) بالأخضر الفاتح.</summary>
        void StyleRows()
        {
            if (type != "C" || grid.Columns.Count == 0) return;
            var bold = new Font(grid.DefaultCellStyle.Font ?? grid.Font, FontStyle.Bold);
            foreach (DataGridViewRow r in grid.Rows)
            {
                long inv = Convert.ToInt64(r.Cells[0].Value);
                if (inv == SummaryId)
                {
                    r.DefaultCellStyle.BackColor = Color.FromArgb(221, 235, 250);
                    r.DefaultCellStyle.ForeColor = Color.FromArgb(20, 60, 120);
                    r.DefaultCellStyle.Font = bold;
                    r.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
                    if (grid.IsHandleCreated) grid.AutoResizeRow(r.Index, DataGridViewAutoSizeRowMode.AllCells);
                }
                else if (expanded && Math.Abs(Db.D(r.Cells[grid.Columns.Count - 1].Value)) < 0.005)
                    r.DefaultCellStyle.BackColor = Color.FromArgb(222, 244, 222);
            }
        }
    }
}
