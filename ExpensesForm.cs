using System;
using System.Data;
using System.Data.SQLite;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>المصاريف (إيجار، كهرباء، رواتب...) بالليرة. تدخل في حساب صافي الربح.</summary>
    public class ExpensesForm : Form
    {
        readonly SQLiteConnection conn;
        readonly SQLiteDataAdapter ad;
        readonly SQLiteCommandBuilder cb;
        readonly DataTable tbl = new DataTable();
        readonly DataGridView grid = new DataGridView();
        readonly Label lblTotal = new Label();
        readonly UndoStack undo = new UndoStack();
        bool suspend, combos;
        readonly Button btnRec = new Button { AutoSize = true, Margin = new Padding(6, 8, 4, 0) };

        public ExpensesForm()
        {
            UI.Rtl(this);
            Text = "المصاريف";
            Width = 1000; Height = 700;
            StartPosition = FormStartPosition.CenterParent;
            KeyPreview = true;

            UI.SetupGrid(grid, false);
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 62, Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            var btnSave = new Button { Text = "حفظ", AutoSize = true, Margin = new Padding(6, 8, 4, 0) };
            btnSave.Click += (a, b) => SaveChanges();
            var btnDel = new Button { Text = "حذف السطر الحالي", AutoSize = true, Margin = new Padding(6, 8, 4, 0) };
            btnDel.Click += (a, b) =>
            {
                if (grid.CurrentRow != null && !grid.CurrentRow.IsNewRow && UI.Confirm(this, "حذف هذا المصروف؟ (يمكنك التراجع بعده)"))
                { grid.Rows.Remove(grid.CurrentRow); SaveChanges(); }
            };
            bar.Controls.Add(btnSave);
            bar.Controls.Add(btnDel);
            bar.Controls.Add(UndoStack.MakeButton(DoUndo));
            if (Session.Can(Perm.Audit))
            {
                var btnAud = new Button { Text = "سجل التعديلات", AutoSize = true, Margin = new Padding(6, 8, 4, 0) };
                btnAud.Click += (a, b) =>
                {
                    var r = grid.CurrentRow?.DataBoundItem as DataRowView;
                    if (r == null || r.Row.RowState == DataRowState.Added || r.Row["Id"] is DBNull) { UI.Warn(this, "اختر مصروفاً محفوظاً أولاً."); return; }
                    AuditLogForm.Open(this, "Expenses", r.Row["Id"], Convert.ToString(r.Row["Description"]));
                };
                bar.Controls.Add(btnAud);
            }
            btnRec.Click += (a, b) =>
            {
                using (var f = new RecurringForm()) { f.ShowDialog(this); if (f.Changed) Reload(); }
                UpdateRecButton();
            };
            bar.Controls.Add(btnRec);
            var btnCats = new Button { Text = "الأنواع...", AutoSize = true, Margin = new Padding(6, 8, 4, 0) };
            btnCats.Click += (a, b) => { if (ExpenseCategories.Edit(this)) { RefreshCategoryItems(); } };
            bar.Controls.Add(btnCats);
            // رفوف ومعدات ليست مصروفاً: تُسجَّل أصولاً ثابتة تُضاف لرأس المال
            var btnAssets = new Button { Text = "رفوف ومعدات (أصول ثابتة)...", AutoSize = true, Margin = new Padding(6, 8, 4, 0), Enabled = Session.Can(Perm.Assets) };
            btnAssets.Click += (a, b) => { using (var f = new AssetsForm { WindowState = FormWindowState.Normal, Width = 1150, Height = 640, StartPosition = FormStartPosition.CenterParent }) f.ShowDialog(this); };
            bar.Controls.Add(btnAssets);
            lblTotal.AutoSize = true;
            lblTotal.Margin = new Padding(20, 14, 4, 0);
            lblTotal.Font = new Font("Segoe UI", 11, FontStyle.Bold);
            bar.Controls.Add(lblTotal);

            var hint = new Label { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(8, 10, 8, 0), Text = "التاريخ بصيغة 2026-11-21. المبلغ بالليرة. السطر الأخير الفارغ لإضافة مصروف جديد. «مدفوع من» شريك = دفعه من جيبه: لا يخرج من الصندوق ويصير له مستحقاً يسحبه." };

            Controls.Add(grid);
            Controls.Add(hint);
            Controls.Add(bar);

            conn = Db.Open();
            ad = new SQLiteDataAdapter("SELECT Id,Date,Description,Category,Amount,PaidBy FROM Expenses ORDER BY Date DESC, Id DESC", conn);
            cb = new SQLiteCommandBuilder(ad);
            grid.DefaultValuesNeeded += (a, b) =>
            {
                b.Row.Cells["Date"].Value = Clock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                b.Row.Cells["Amount"].Value = 0;
                b.Row.Cells["PaidBy"].Value = 0L;
            };

            tbl.ColumnChanging += (s2, e2) =>
            {
                if (suspend) return;
                DataRow row = e2.Row; DataColumn col = e2.Column;
                if (row.RowState == DataRowState.Detached) return;
                object old = row[col];
                if (Equals(old, e2.ProposedValue)) return;
                undo.Push("تعديل (" + col.ColumnName + ")", () => { suspend = true; try { row[col] = old; } finally { suspend = false; } });
            };
            tbl.RowChanged += (s2, e2) =>
            {
                if (suspend || e2.Action != DataRowAction.Add) return;
                DataRow row = e2.Row;
                undo.Push("إضافة مصروف", () => { suspend = true; try { row.Delete(); } finally { suspend = false; } });
            };
            tbl.RowDeleting += (s2, e2) =>
            {
                if (suspend) return;
                DataRow row = e2.Row;
                undo.Push("حذف مصروف", () => { suspend = true; try { row.RejectChanges(); } finally { suspend = false; } });
            };

            Reload();
            KeyDown += (a, b) =>
            {
                if (b.Control && b.KeyCode == Keys.Z && !grid.IsCurrentCellInEditMode) { b.Handled = true; DoUndo(); }
            };
            FormClosed += (a, b) => conn.Dispose();
        }

        void DoUndo()
        {
            grid.EndEdit();
            string what = undo.Undo();
            if (what == null) { UI.Info(this, "لا يوجد ما يمكن التراجع عنه."); return; }
            grid.Refresh();
            UpdateTotal();
        }

        void Reload()
        {
            suspend = true;
            try
            {
                tbl.Clear(); ad.Fill(tbl);
                // للعرض فقط (ليسا في استعلام الحفظ): من أضاف المصروف ومن عدّله آخر مرة
                Audit.FillWho(tbl, "Expenses", "Id", "أضافه", "آخر تعديل");
                tbl.AcceptChanges();
            }
            finally { suspend = false; }
            grid.DataSource = tbl;
            if (!combos) SetupCombos();
            grid.Columns["Id"].Visible = false;
            grid.Columns["أضافه"].ReadOnly = true;
            grid.Columns["آخر تعديل"].ReadOnly = true;
            grid.Columns["أضافه"].DefaultCellStyle.ForeColor = grid.Columns["آخر تعديل"].DefaultCellStyle.ForeColor = Color.DimGray;
            grid.Columns["Date"].HeaderText = "التاريخ";
            grid.Columns["Description"].HeaderText = "البيان";
            grid.Columns["Category"].HeaderText = "النوع";
            grid.Columns["Amount"].HeaderText = "المبلغ (ل.س)";
            grid.Columns["Description"].FillWeight = 160;
            UpdateTotal();
            UpdateRecButton();
        }

        void UpdateRecButton()
        {
            int due = Recurring.DueCount();
            btnRec.Text = "المصاريف الدورية" + (due > 0 ? " (⚠ " + due + " مستحق)" : "...");
            btnRec.BackColor = due > 0 ? Color.FromArgb(255, 225, 190) : SystemColors.Control;
        }

        /// <summary>عمودا "النوع" و"مدفوع من" قوائم منسدلة (مرة واحدة بعد أول ربط).</summary>
        void SetupCombos()
        {
            combos = true;
            int ci = grid.Columns["Category"].Index;
            grid.Columns.RemoveAt(ci);
            var cat = new DataGridViewComboBoxColumn { Name = "Category", DataPropertyName = "Category", FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.ComboBox };
            grid.Columns.Insert(ci, cat);
            RefreshCategoryItems();
            int pi = grid.Columns["PaidBy"].Index;
            grid.Columns.RemoveAt(pi);
            var paid = new DataGridViewComboBoxColumn { Name = "PaidBy", DataPropertyName = "PaidBy", HeaderText = "مدفوع من", DataSource = LossUi.PayerTable(), DisplayMember = "Name", ValueMember = "Id",
                                                        ValueType = typeof(long), FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.ComboBox };
            grid.Columns.Insert(pi, paid);
            grid.DataError += (a, b) => { b.ThrowException = false; };
        }

        /// <summary>عناصر "النوع": القائمة الثابتة + أي نوع قديم مكتوب في المصاريف (كي لا يرفضه العمود).</summary>
        void RefreshCategoryItems()
        {
            var col = grid.Columns["Category"] as DataGridViewComboBoxColumn;
            if (col == null) return;
            var items = ExpenseCategories.All();
            foreach (DataRow r in Db.Query("SELECT DISTINCT Category FROM Expenses WHERE IFNULL(Category,'')<>''").Rows)
                if (!items.Contains(Convert.ToString(r["Category"]))) items.Add(Convert.ToString(r["Category"]));
            col.Items.Clear();
            foreach (var s in items) col.Items.Add(s);
        }

        void UpdateTotal()
        {
            double total = 0;
            foreach (DataRow r in tbl.Rows)
                if (r.RowState != DataRowState.Deleted) total += Db.D(r["Amount"]);
            lblTotal.Text = "إجمالي المصاريف المعروضة: " + Money.F(total) + " ل.س";
        }

        void SaveChanges()
        {
            try
            {
                grid.EndEdit();
                BindingContext[tbl].EndCurrentEdit();
                var ch = Db.TableChange.Begin("Expenses");
                suspend = true;
                try
                {
                    foreach (DataRow r in tbl.Rows)
                    {
                        if (r.RowState == DataRowState.Deleted || r.RowState == DataRowState.Unchanged || r.RowState == DataRowState.Detached) continue;
                        if (r["Amount"] == DBNull.Value || string.IsNullOrWhiteSpace(Convert.ToString(r["Amount"]))) r["Amount"] = 0;
                        else
                        {
                            // لقرشين (Money)؛ لا يُكتب إن لم يتغيّر كي لا يصير الصف "معدّلاً" بلا سبب
                            double a = Db.D(r["Amount"]), ra = Money.R(a);
                            if (ra != a) r["Amount"] = ra;
                        }
                        if (r["PaidBy"] == DBNull.Value) r["PaidBy"] = 0L;
                        if (r["Date"] == DBNull.Value || string.IsNullOrWhiteSpace(Convert.ToString(r["Date"])))
                            r["Date"] = Clock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    }
                    ad.Update(tbl);
                }
                finally { suspend = false; }
                Action undoSave = ch.End();
                Partners.SyncExpenses();     // مصروف دفعه شريك من جيبه = مستحق له
                undo.Clear();
                undo.Push("حفظ المصاريف", () => { undoSave(); Partners.SyncExpenses(); Reload(); });
                Reload();
            }
            catch (Exception ex)
            {
                UI.Warn(this, "تعذّر الحفظ: " + ex.Message);
            }
        }
    }
}
