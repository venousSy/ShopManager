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
        readonly CheckBox chkArch = new CheckBox { Text = "إظهار المؤرشفين", AutoSize = true, Margin = new Padding(12, 14, 4, 0) };
        DataTable tbl = new DataTable();
        const string ArchFilter = "[الحالة] NOT LIKE '%" + Sql.ArchivedTag + "%'";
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
            if (cust) bar.Controls.Add(Btn("فواتير الزبون", (a, b) => CustomerInvoices()));
            if (cust) bar.Controls.Add(Btn("دفعات الزبون", (a, b) => CustomerPayments()));
            if (cust) bar.Controls.Add(Btn("أرشفة / إرجاع", (a, b) => ToggleArchive()));
            bar.Controls.Add(UndoStack.MakeButton(DoUndo));
            if (Session.Can(Perm.Audit))
                bar.Controls.Add(Btn("سجل التعديلات", (a, b) => { int aid; string an; if (Current(out aid, out an)) AuditLogForm.Open(this, table, aid, an); }));
            if (cust)
            {
                chkArch.CheckedChanged += (a, b) => ApplyFilter();
                bar.Controls.Add(chkArch);
            }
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
            // الزبائن: يُحمَّل الكل (المؤرشفون معهم) ليبقى دين المؤرشف داخل الإجمالي، والإخفاء بالتصفية
            tbl = Db.Query(Sql.PartyBalances(cust, true));
            Audit.FillWho(tbl, table, "Id", "أضافه", "آخر تعديل");
            grid.DataSource = tbl;
            ApplyFilter();
            FormatGrid();
        }

        static bool IsArchRow(DataRow r)
        {
            return r.Table.Columns.Contains("الحالة") && Convert.ToString(r["الحالة"]).Contains(Sql.ArchivedTag);
        }

        void ApplyFilter()
        {
            string t = txtSearch.Text.Trim().Replace("'", "''").Replace("[", "").Replace("]", "").Replace("%", "").Replace("*", "");
            var conds = new List<string>();
            if (t != "") conds.Add("[الاسم] LIKE '%" + t + "%'");
            if (cust && !chkArch.Checked) conds.Add(ArchFilter);
            tbl.DefaultView.RowFilter = string.Join(" AND ", conds);
            FormatGrid();
            UpdateTotal(t);
        }

        void UpdateTotal(string search)
        {
            double sumSyp = 0, sumUsd = 0, sumCredit = 0;
            int arch = 0, archMatch = 0;
            foreach (DataRow r in tbl.Rows)
            {
                double s = Db.D(r[ColSyp]); if (s > 0) sumSyp += s; else sumCredit -= s;
                if (!cust) { double u = Db.D(r[ColUsd]); if (u > 0) sumUsd += u; }
                if (cust && IsArchRow(r))
                {
                    arch++;
                    if (search != "" && Convert.ToString(r["الاسم"]).IndexOf(search.Replace("''", "'"), StringComparison.OrdinalIgnoreCase) >= 0) archMatch++;
                }
            }
            if (!cust)
            {
                lblTotal.Text = "إجمالي ما علينا للموردين:  " + sumUsd.ToString("N2") + " $   و   " + sumSyp.ToString(Money.Format) + " ل.س   |   العدد: " + tbl.Rows.Count;
                return;
            }
            // الإجمالي يشمل ديون المؤرشفين دائماً (الأرشفة لا تُسقط الدين)
            string txt = "إجمالي ما لنا عند الزبائن: " + sumSyp.ToString(Money.Format) + " ل.س   |   العدد: " + (tbl.Rows.Count - arch);
            if (Money.Pos(sumCredit)) txt += "   |   أرصدة للزبائن عندنا (بالأخضر): " + Money.F(sumCredit) + " ل.س";
            if (arch > 0) txt += "   |   مؤرشفون: " + arch;
            if (archMatch > 0 && !chkArch.Checked) txt += "   |   يوجد " + archMatch + " مؤرشف بهذا الاسم (فعّل \"إظهار المؤرشفين\")";
            lblTotal.Text = txt;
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
                // زبون دفع أكثر من دينه (رصيده سالب = له عندنا): أخضر
                bool credit = cust && Money.Pos(-Db.D(cSyp.Value));
                r.DefaultCellStyle.ForeColor = owed ? Color.Firebrick : credit ? Color.DarkGreen : Color.Black;
                string st = cust && grid.Columns["الحالة"] != null ? Convert.ToString(r.Cells["الحالة"].Value) : "";
                if (st.Contains(Sql.ArchivedTag))
                {
                    // المؤرشف رمادي (يظهر فقط مع "إظهار المؤرشفين")، ودينه إن وُجد يبقى بالأحمر
                    if (!owed) r.DefaultCellStyle.ForeColor = Color.Gray;
                    r.DefaultCellStyle.BackColor = Color.FromArgb(238, 238, 238);
                }
                else if (cust && grid.Columns["تنبيه"] != null && Convert.ToString(r.Cells["تنبيه"].Value) != "")
                {
                    r.DefaultCellStyle.ForeColor = Color.DarkRed;
                    r.DefaultCellStyle.Font = new Font("Segoe UI", 12, FontStyle.Bold);
                    r.DefaultCellStyle.BackColor = Color.FromArgb(255, 232, 232);
                }
                else if (st.Contains("مجمد"))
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
            // اسم زبون مؤرشف: لا يُضاف زبون ثانٍ بنفس الاسم، بل يُعرض إرجاع المؤرشف
            if (cust && (!edit || name != oldName))
            {
                object aid = Db.Scalar("SELECT Id FROM Customers WHERE Name=@p0 AND IFNULL(Archived,0)=1", name);
                if (aid != null && !(aid is DBNull))
                {
                    if (!edit && UI.Confirm(this, "\"" + name + "\" موجود في الأرشيف.\n\nترجعه إلى قائمة الزبائن بدل إضافة زبون جديد بنفس الاسم؟"))
                        SetArchived(Convert.ToInt32(aid), name, false);
                    else if (edit) UI.Warn(this, "الاسم \"" + name + "\" لزبون مؤرشف. فعّل \"إظهار المؤرشفين\" لتراه.");
                    return;
                }
            }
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

        /// <summary>أرشفة الزبون المحدد أو إرجاعه. الدين لا يسقط بالأرشفة، فالتأكيد يذكره صراحة.</summary>
        void ToggleArchive()
        {
            int id; string name;
            if (!Current(out id, out name)) return;
            if (Db.IsArchived(id))
            {
                if (UI.Confirm(this, "إرجاع \"" + name + "\" من الأرشيف إلى قائمة الزبائن؟")) SetArchived(id, name, false);
                return;
            }
            double bal = Money.R(Db.CustomerBalance(id));
            const string what = "يختفي من قائمة الزبائن واقتراحات الفاتورة وإيصال الأرصدة.\n" +
                                "يرجع تلقائياً عند أي بيع أو دفعة له، أو يدوياً: \"إظهار المؤرشفين\" ثم \"أرشفة / إرجاع\".";
            string msg;
            if (Money.Pos(bal))
                msg = "⚠ على \"" + name + "\" دين " + Money.F(bal) + " ل.س.\n\n" +
                      "الأرشفة لا تُسقط الدين: يبقى محسوباً في الإجماليات، ويظهر في صفحة الديون معلّماً \"" + Sql.ArchivedTag + "\".\n\n" +
                      what + "\n\nأرشفة رغم الدين؟";
            else if (Money.Pos(-bal))
                msg = "⚠ لـ\"" + name + "\" رصيد عندنا " + Money.F(-bal) + " ل.س (دفع أكثر من المطلوب).\n\n" +
                      "الرصيد يبقى محفوظاً، ويظهر في صفحة الديون معلّماً \"" + Sql.ArchivedTag + "\".\n\n" +
                      what + "\n\nأرشفة؟";
            else
                msg = "أرشفة \"" + name + "\"؟\n\n" + what;
            if (!UI.Confirm(this, msg)) return;
            SetArchived(id, name, true);
        }

        void SetArchived(int id, string name, bool archive)
        {
            var ch = Db.TableChange.Begin("Customers");
            using (Audit.Scope((archive ? "أرشفة زبون (" : "إرجاع زبون من الأرشيف (") + name + ")"))
            {
                if (archive)
                    Db.Exec("UPDATE Customers SET Archived=1, ArchivedAt=@p1 WHERE Id=@p0", id,
                            Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                else
                    Db.Exec("UPDATE Customers SET Archived=0, ArchivedAt=NULL WHERE Id=@p0", id);
            }
            undo.Push((archive ? "أرشفة " : "إرجاع ") + name, ch.End());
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
            var f = new StatementForm(type, id, name);
            if (cust) f.FormClosed += (a, b) => { if (!IsDisposed) Reload(); };   // دفعة عُدّلت من الكشف: الأرصدة هنا تتحدّث
            f.Show();
        }

        /// <summary>كل فواتير البيع للزبون: تفاصيل وطباعة للجميع، وفتح للتعديل وإلغاء لمن يملك صلاحية تعديل الفواتير. الأرصدة تتحدّث عند إغلاقها.</summary>
        void CustomerInvoices()
        {
            int id; string name;
            if (!Current(out id, out name)) return;
            var f = new InvoicesLogForm(id, name);
            f.FormClosed += (a, b) => { if (!IsDisposed) Reload(); };
            f.Show();
        }

        /// <summary>دفعات الزبون: عرض، وتعديل وحذف لمن يملك صلاحية تعديل الدفعات. الأرصدة تتحدّث عند إغلاقها.</summary>
        void CustomerPayments()
        {
            int id; string name;
            if (!Current(out id, out name)) return;
            var f = new CustomerPaymentsForm(id, name);
            f.FormClosed += (a, b) => { if (!IsDisposed) Reload(); };
            f.Show();
        }
    }
}
