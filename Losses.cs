using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// الخسائر (المرحلة 3):
    ///   التالف ومنتهي الصلاحية: يخرج من المخزون بسعر الشراء الحالي، ويُسجَّل خسارة في الفترة (StockLosses).
    ///   الديون المعدومة: شطب دين زبون = دفعة WriteOff=1 تنقص دينه ولا تدخل الصندوق ولا المقبوضات.
    /// كلاهما يُخصم من صافي الربح في التقارير، ويُنقص رأس المال (البضاعة/الديون) تلقائياً.
    /// </summary>
    public static class Losses
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public static readonly string[] Reasons = { "تالف", "منتهي الصلاحية", "كسر", "استعمال المحل", "أخرى" };
        static string Now => Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv);

        /// <summary>تكلفة القطعة الآن بالليرة (الدولار بسعر اليوم).</summary>
        public static double CostSyp(int productId)
        {
            return Db.D(Db.Scalar("SELECT CASE WHEN CostCurrency='USD' THEN IFNULL(CostPrice,0)*@p1 ELSE IFNULL(CostPrice,0) END FROM Products WHERE Id=@p0", productId, Db.Rate));
        }

        /// <summary>إخراج كمية تالفة من المخزون. newExpiry (yyyy-MM-dd): تاريخ انتهاء الكمية الباقية، null = لا يتغيّر. يعيد رقم السطر.</summary>
        public static int AddDamage(int productId, double qty, string reason, string note, string newExpiry = null)
        {
            if (qty <= 0) throw new InvalidOperationException("اكتب كمية أكبر من صفر.");
            if (string.IsNullOrWhiteSpace(reason)) throw new InvalidOperationException("اختر السبب.");
            string name = Convert.ToString(Db.Scalar("SELECT Name FROM Products WHERE Id=@p0", productId));
            if (string.IsNullOrEmpty(name)) throw new InvalidOperationException("الصنف غير موجود.");
            double cost = Money.Cost(CostSyp(productId));
            string op = reason + ": " + name + " × " + qty.ToString("0.###", Inv);
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                var tag = Audit.Tag(c, tx, op, false);
                Db.ExecTx(c, tx, "INSERT INTO StockLosses(Date,ProductId,Name,Qty,UnitCost,Reason,Note,UserId) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7)",
                          Now, productId, name, qty, cost, reason, note ?? "", Session.User?.Id);
                int id = Convert.ToInt32(Db.ScalarTx(c, tx, "SELECT last_insert_rowid()"));
                Db.ExecTx(c, tx, "UPDATE Products SET Stock=ROUND(IFNULL(Stock,0)-@p1,3) WHERE Id=@p0", productId, qty);
                if (newExpiry != null) Db.ExecTx(c, tx, "UPDATE Products SET ExpiryDate=@p1 WHERE Id=@p0", productId, newExpiry);
                tag.Close();
                tx.Commit();
                return id;
            }
        }

        /// <summary>إلغاء سطر تالف مسجّل بالغلط: تعود الكمية للمخزون.</summary>
        public static void DeleteDamage(int id)
        {
            var t = Db.Query("SELECT ProductId, Qty, Name FROM StockLosses WHERE Id=@p0", id);
            if (t.Rows.Count == 0) return;
            DataRow r = t.Rows[0];
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                var tag = Audit.Tag(c, tx, "إلغاء إخراج تالف: " + r["Name"], false);
                Db.ExecTx(c, tx, "UPDATE Products SET Stock=ROUND(IFNULL(Stock,0)+@p1,3) WHERE Id=@p0", r["ProductId"], Db.D(r["Qty"]));
                Db.ExecTx(c, tx, "DELETE FROM StockLosses WHERE Id=@p0", id);
                tag.Close();
                tx.Commit();
            }
        }

        public static DataTable Damages(string d1, string d2)
        {
            return Db.Query("SELECT l.Id + 0 AS Id, substr(l.Date,1,16) AS Date, l.Name, l.Qty, l.UnitCost, ROUND(l.Qty*l.UnitCost,2) AS Total, l.Reason, IFNULL(l.Note,'') AS Note, " +
                            "IFNULL((SELECT Name FROM Users u WHERE u.Id=l.UserId),'') AS Who FROM StockLosses l " +
                            "WHERE substr(l.Date,1,10) BETWEEN @p0 AND @p1 ORDER BY l.Date DESC, l.Id DESC", d1, d2);
        }

        /// <summary>الزبائن الذين عليهم دين (للشطب)، الأكبر أولاً.</summary>
        public static DataTable Debtors()
        {
            return Db.Query("SELECT Id, Name, Bal FROM (SELECT c.Id + 0 AS Id, c.Name AS Name, " + Sql.CustBal("c.Id") + " AS Bal FROM Customers c) WHERE Bal>0.005 ORDER BY Bal DESC");
        }

        /// <summary>شطب دين معدوم (كله أو جزء منه). لا يتعدّى رصيد الزبون.</summary>
        public static int WriteOff(int customerId, double amount, string reason)
        {
            amount = Money.R(amount);
            if (amount <= 0) throw new InvalidOperationException("اكتب مبلغاً أكبر من صفر.");
            if (string.IsNullOrWhiteSpace(reason)) throw new InvalidOperationException("اكتب سبب الشطب.");
            double bal = Db.CustomerBalance(customerId);
            if (amount > bal + 0.005) throw new InvalidOperationException("دين الزبون " + Money.F(bal) + " ل.س فقط.");
            string name = Convert.ToString(Db.Scalar("SELECT Name FROM Customers WHERE Id=@p0", customerId));
            using (Audit.Scope("شطب دين معدوم: " + name))
                Db.Exec("INSERT INTO Payments(Date,PartyType,PartyId,Amount,Note,Currency,Rate,WriteOff) VALUES(@p0,'C',@p1,@p2,@p3,'SYP',1,1)",
                        Now, customerId, amount, "شطب دين معدوم: " + reason.Trim());
            return Convert.ToInt32(Db.Scalar("SELECT MAX(Id) FROM Payments WHERE WriteOff=1"));
        }

        public static void UndoWriteOff(int paymentId)
        {
            using (Audit.Scope("إلغاء شطب دين رقم " + paymentId))
                Db.Exec("DELETE FROM Payments WHERE Id=@p0 AND WriteOff=1", paymentId);
        }

        public static DataTable WriteOffs(string d1, string d2)
        {
            return Db.Query("SELECT p.Id + 0 AS Id, substr(p.Date,1,16) AS Date, IFNULL(c.Name,'') AS Name, p.Amount, IFNULL(p.Note,'') AS Note, " +
                            "IFNULL((SELECT Name FROM Users u WHERE u.Id=p.UserId),'') AS Who FROM Payments p LEFT JOIN Customers c ON c.Id=p.PartyId " +
                            "WHERE p.WriteOff=1 AND substr(p.Date,1,10) BETWEEN @p0 AND @p1 ORDER BY p.Date DESC, p.Id DESC", d1, d2);
        }

        /// <summary>خسائر الفترة للتقارير: التالف، الديون المعدومة، وتكلفة الهدايا (داخلة أصلاً في تكلفة المباع، للعرض فقط).</summary>
        public static void PeriodTotals(string d1, string d2, out double damages, out double badDebts, out double gifts)
        {
            damages = Db.D(Db.Scalar("SELECT IFNULL(SUM(Qty*UnitCost),0) FROM StockLosses WHERE substr(Date,1,10) BETWEEN @p0 AND @p1", d1, d2));
            badDebts = Db.D(Db.Scalar("SELECT IFNULL(SUM(Amount),0) FROM Payments WHERE WriteOff=1 AND substr(Date,1,10) BETWEEN @p0 AND @p1", d1, d2));
            gifts = Db.D(Db.Scalar("SELECT IFNULL(SUM(si.Qty*" + Sql.Cost("si") + "),0) FROM SaleItems si JOIN Sales s ON s.Id=si.SaleId WHERE IFNULL(si.Gift,0)<>0 AND substr(s.Date,1,10) BETWEEN @p0 AND @p1", d1, d2));
        }
    }

    /// <summary>
    /// المصاريف الدورية: كل N شهر (إيجار شهري، فاتورة كل شهرين...). المبلغ يتغيّر، فلا تُسجَّل وحدها:
    /// يوم الاستحقاق تظهر تنبيهاً، والمستخدم يكتب المبلغ فيُسجَّل مصروفاً ويتقدّم الاستحقاق دورة.
    /// </summary>
    public static class Recurring
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static string Today => Clock.Today.ToString("yyyy-MM-dd", Inv);

        public static DataTable List()
        {
            var t = Db.Query("SELECT r.Id + 0 AS Id, IFNULL(r.Category,'') AS Category, r.Description, r.EveryMonths, r.NextDue, IFNULL(r.PaidBy,0) AS PaidBy, r.LastAmount, r.Active, " +
                             "CASE WHEN IFNULL(r.PaidBy,0)=0 THEN 'الصندوق' ELSE IFNULL((SELECT Name FROM Partners p WHERE p.Id=r.PaidBy),'?') || ' من جيبه' END AS PaidByName, " +
                             "(SELECT MAX(e.Date) FROM Expenses e WHERE e.RecurringId=r.Id) AS LastDone " +
                             "FROM RecurringExpenses r ORDER BY r.Active DESC, r.NextDue, r.Id");
            t.Columns.Add("EveryText", typeof(string));
            t.Columns.Add("State", typeof(string));
            foreach (DataRow r in t.Rows)
            {
                int n = Convert.ToInt32(r["EveryMonths"]);
                r["EveryText"] = n == 1 ? "كل شهر" : n == 2 ? "كل شهرين" : "كل " + n + " أشهر";
                r["State"] = Db.D(r["Active"]) != 1 ? "متوقف" : string.CompareOrdinal(Convert.ToString(r["NextDue"]), Today) <= 0 ? "⚠ مستحق" : "";
            }
            return t;
        }

        public static int DueCount()
        {
            return Convert.ToInt32(Db.Scalar("SELECT COUNT(*) FROM RecurringExpenses WHERE Active=1 AND NextDue<=@p0", Today));
        }

        public static int Save(int id, string category, string description, int everyMonths, DateTime nextDue, int paidBy, bool active)
        {
            description = (description ?? "").Trim();
            if (description == "") throw new InvalidOperationException("اكتب البيان (مثلاً: إيجار المحل).");
            if (everyMonths < 1 || everyMonths > 24) throw new InvalidOperationException("الدورة من شهر إلى 24 شهراً.");
            string due = nextDue.ToString("yyyy-MM-dd", Inv);
            using (Audit.Scope((id == 0 ? "إضافة" : "تعديل") + " مصروف دوري: " + description))
            {
                if (id == 0)
                {
                    Db.Exec("INSERT INTO RecurringExpenses(Category,Description,EveryMonths,NextDue,PaidBy,Active) VALUES(@p0,@p1,@p2,@p3,@p4,@p5)",
                            (category ?? "").Trim(), description, everyMonths, due, paidBy, active ? 1 : 0);
                    return Convert.ToInt32(Db.Scalar("SELECT MAX(Id) FROM RecurringExpenses"));
                }
                Db.Exec("UPDATE RecurringExpenses SET Category=@p1, Description=@p2, EveryMonths=@p3, NextDue=@p4, PaidBy=@p5, Active=@p6 WHERE Id=@p0",
                        id, (category ?? "").Trim(), description, everyMonths, due, paidBy, active ? 1 : 0);
                return id;
            }
        }

        public static void Delete(int id)
        {
            using (Audit.Scope("حذف مصروف دوري رقم " + id))
                Db.Exec("DELETE FROM RecurringExpenses WHERE Id=@p0", id);
        }

        static string Advance(string due, int months)
        {
            DateTime d;
            if (!DateTime.TryParseExact(due, "yyyy-MM-dd", Inv, DateTimeStyles.None, out d)) d = Clock.Today;
            return d.AddMonths(Math.Max(1, months)).ToString("yyyy-MM-dd", Inv);
        }

        /// <summary>تسجيل الدورة المستحقة بالمبلغ المكتوب (مصروف بتاريخ اليوم)، وتقديم الاستحقاق دورة. يعيد رقم المصروف.</summary>
        public static int Record(int id, double amount, string note)
        {
            amount = Money.R(amount);
            if (amount <= 0) throw new InvalidOperationException("اكتب المبلغ.");
            var t = Db.Query("SELECT * FROM RecurringExpenses WHERE Id=@p0", id);
            if (t.Rows.Count == 0) throw new InvalidOperationException("المصروف الدوري غير موجود.");
            DataRow r = t.Rows[0];
            string desc = Convert.ToString(r["Description"]) + (string.IsNullOrWhiteSpace(note) ? "" : " — " + note.Trim());
            int expId;
            using (Audit.Scope("تسجيل مصروف دوري: " + r["Description"]))
            {
                Db.Exec("INSERT INTO Expenses(Date,Description,Category,Amount,PaidBy,RecurringId) VALUES(@p0,@p1,@p2,@p3,@p4,@p5)",
                        Today, desc, Convert.ToString(r["Category"]), amount, Db.D(r["PaidBy"]), id);
                expId = Convert.ToInt32(Db.Scalar("SELECT MAX(Id) FROM Expenses"));
                Db.Exec("UPDATE RecurringExpenses SET NextDue=@p1, LastAmount=@p2 WHERE Id=@p0", id, Advance(Convert.ToString(r["NextDue"]), Convert.ToInt32(r["EveryMonths"])), amount);
            }
            Partners.SyncExpenses();
            return expId;
        }

        /// <summary>تخطّي الدورة الحالية بلا تسجيل (مثلاً دُفعت ضمن مصروف آخر).</summary>
        public static void Skip(int id)
        {
            var t = Db.Query("SELECT NextDue, EveryMonths, Description FROM RecurringExpenses WHERE Id=@p0", id);
            if (t.Rows.Count == 0) return;
            using (Audit.Scope("تخطّي دورة مصروف دوري: " + t.Rows[0]["Description"]))
                Db.Exec("UPDATE RecurringExpenses SET NextDue=@p1 WHERE Id=@p0", id, Advance(Convert.ToString(t.Rows[0]["NextDue"]), Convert.ToInt32(t.Rows[0]["EveryMonths"])));
        }
    }

    /// <summary>أنواع المصاريف (قائمة ثابتة يعدّلها المستخدم).</summary>
    public static class ExpenseCategories
    {
        public static List<string> All()
        {
            var l = new List<string>();
            foreach (DataRow r in Db.Query("SELECT Name FROM ExpenseCategories ORDER BY Sort, Name").Rows) l.Add(Convert.ToString(r["Name"]));
            return l;
        }

        public static void SaveAll(IEnumerable<string> names)
        {
            var seen = new HashSet<string>();
            var list = new List<string>();
            foreach (var n in names) { string s = (n ?? "").Trim(); if (s != "" && seen.Add(s)) list.Add(s); }
            if (list.Count == 0) throw new InvalidOperationException("اترك نوعاً واحداً على الأقل.");
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                Db.ExecTx(c, tx, "DELETE FROM ExpenseCategories");
                for (int i = 0; i < list.Count; i++) Db.ExecTx(c, tx, "INSERT INTO ExpenseCategories(Name,Sort) VALUES(@p0,@p1)", list[i], i);
                tx.Commit();
            }
        }

        /// <summary>نافذة تعديل الأنواع: نوع في كل سطر. يعيد true إن حُفظت.</summary>
        public static bool Edit(IWin32Window owner)
        {
            using (var f = new Form { Text = "أنواع المصاريف", Width = 380, Height = 480, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false })
            {
                UI.Rtl(f);
                var txt = new TextBox { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, Font = new Font("Segoe UI", 12), Text = string.Join("\r\n", All()) };
                var lbl = new Label { Dock = DockStyle.Top, Height = 30, Padding = new Padding(8, 8, 8, 0), Text = "نوع في كل سطر. الترتيب هنا هو ترتيب القائمة." };
                var ok = new Button { Text = "حفظ", Dock = DockStyle.Bottom, Height = 42, DialogResult = DialogResult.OK };
                f.Controls.Add(txt); f.Controls.Add(lbl); f.Controls.Add(ok);
                while (true)
                {
                    if (f.ShowDialog(owner) != DialogResult.OK) return false;
                    try { SaveAll(txt.Lines); return true; }
                    catch (Exception ex) { UI.Warn(f, ex.Message); }
                }
            }
        }
    }

    static class LossUi
    {
        public static void Col(DataGridView g, string field, string header, int w, string fmt = null)
        {
            var c = new DataGridViewTextBoxColumn { DataPropertyName = field, Name = field, HeaderText = header, FillWeight = w, SortMode = DataGridViewColumnSortMode.NotSortable };
            if (fmt != null) { c.DefaultCellStyle.Format = fmt; c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; }
            g.Columns.Add(c);
        }

        public static DataRow Current(DataGridView g)
        {
            return g.CurrentRow == null ? null : (g.CurrentRow.DataBoundItem as DataRowView)?.Row;
        }

        public static Button Btn(Control bar, string text, Action act, Color? back = null)
        {
            var b = new Button { Text = text, AutoSize = true, Height = 38, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Margin = new Padding(4, 4, 4, 0) };
            if (back.HasValue) b.BackColor = back.Value;
            b.Click += (s, e) => act();
            bar.Controls.Add(b);
            return b;
        }

        /// <summary>قائمة "مدفوع من": 0 = الصندوق، ثم الشركاء الفعّالون.</summary>
        public static DataTable PayerTable()
        {
            var t = new DataTable();
            t.Columns.Add("Id", typeof(long));
            t.Columns.Add("Name", typeof(string));
            t.Rows.Add(0L, "الصندوق");
            foreach (DataRow r in Db.Query("SELECT Id, Name FROM Partners WHERE Active=1 ORDER BY Id").Rows)
                t.Rows.Add(Convert.ToInt64(r["Id"]), Convert.ToString(r["Name"]) + " (من جيبه)");
            return t;
        }
    }

    /// <summary>شاشة الخسائر: تبويب التالف ومنتهي الصلاحية، وتبويب الديون المعدومة.</summary>
    public class LossesForm : Form, IScanTarget
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        readonly DateTimePicker dtFrom = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", Width = 120 };
        readonly DateTimePicker dtTo = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", Width = 120 };
        readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 11) };
        readonly DataGridView gridD = new DataGridView(), gridW = new DataGridView();
        readonly TextBox txtFind = new TextBox { Width = 260, Font = new Font("Segoe UI", 12) };
        readonly TextBox txtQty = new TextBox { Width = 70, Font = new Font("Segoe UI", 12), Text = "1" };
        readonly ComboBox cmbReason = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
        readonly TextBox txtNoteD = new TextBox { Width = 200 };
        readonly ComboBox cmbCust = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = 280, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
        readonly TextBox txtAmt = new TextBox { Width = 130, Font = new Font("Segoe UI", 12) };
        readonly TextBox txtReasonW = new TextBox { Width = 260 };
        readonly Label lblStatus = new Label { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(8, 9, 8, 0), Font = new Font("Segoe UI", 11, FontStyle.Bold) };
        readonly Label lblTotal = new Label { AutoSize = true, Margin = new Padding(20, 10, 4, 0), Font = new Font("Segoe UI", 11, FontStyle.Bold) };
        DataTable debtors;

        sealed class Debtor { public int Id; public string Name; public double Bal; public override string ToString() { return Name + "   (" + Money.F(Bal) + ")"; } }

        public LossesForm()
        {
            UI.Rtl(this);
            Text = "الخسائر";
            WindowState = FormWindowState.Maximized;
            KeyPreview = true;
            dtFrom.Value = Clock.Today.AddDays(1 - Clock.Today.Day);
            dtTo.Value = Clock.Today;

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            top.Controls.Add(new Label { Text = "الفترة من:", AutoSize = true, Margin = new Padding(4, 8, 4, 0) });
            top.Controls.Add(dtFrom);
            top.Controls.Add(new Label { Text = "إلى:", AutoSize = true, Margin = new Padding(4, 8, 4, 0) });
            top.Controls.Add(dtTo);
            LossUi.Btn(top, "عرض", Reload);
            top.Controls.Add(lblTotal);
            dtFrom.ValueChanged += (a, b) => Reload();
            dtTo.ValueChanged += (a, b) => Reload();

            // ---- التالف ----
            var pD = new TabPage("التالف ومنتهي الصلاحية");
            var barD = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
            cmbReason.Items.AddRange(Losses.Reasons); cmbReason.SelectedIndex = 0;
            barD.Controls.Add(new Label { Text = "الصنف (باركود أو اسم):", AutoSize = true, Margin = new Padding(4, 9, 4, 0) });
            barD.Controls.Add(txtFind);
            barD.Controls.Add(new Label { Text = "الكمية:", AutoSize = true, Margin = new Padding(4, 9, 4, 0) });
            barD.Controls.Add(txtQty);
            barD.Controls.Add(new Label { Text = "السبب:", AutoSize = true, Margin = new Padding(4, 9, 4, 0) });
            barD.Controls.Add(cmbReason);
            barD.Controls.Add(new Label { Text = "ملاحظة:", AutoSize = true, Margin = new Padding(4, 9, 4, 0) });
            barD.Controls.Add(txtNoteD);
            LossUi.Btn(barD, "إخراج من المخزون", AddDamage, Color.FromArgb(250, 225, 200));
            LossUi.Btn(barD, "إلغاء السطر المحدد (إرجاع للمخزون)", DeleteDamage, Color.FromArgb(245, 215, 215));
            ScanField.Allow(txtFind);
            txtFind.KeyDown += (a, b) => { if (b.KeyCode == Keys.Enter) { b.SuppressKeyPress = true; AddDamage(); } };
            SetupGrid(gridD);
            pD.Controls.Add(gridD); pD.Controls.Add(barD);

            // ---- الديون المعدومة ----
            var pW = new TabPage("الديون المعدومة");
            var barW = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
            barW.Controls.Add(new Label { Text = "الزبون:", AutoSize = true, Margin = new Padding(4, 9, 4, 0) });
            barW.Controls.Add(cmbCust);
            barW.Controls.Add(new Label { Text = "المبلغ المشطوب:", AutoSize = true, Margin = new Padding(4, 9, 4, 0) });
            barW.Controls.Add(txtAmt);
            barW.Controls.Add(new Label { Text = "السبب:", AutoSize = true, Margin = new Padding(4, 9, 4, 0) });
            barW.Controls.Add(txtReasonW);
            LossUi.Btn(barW, "شطب الدين", WriteOff, Color.FromArgb(250, 225, 200));
            LossUi.Btn(barW, "إلغاء الشطب المحدد", UndoWriteOff, Color.FromArgb(245, 215, 215));
            cmbCust.SelectedIndexChanged += (a, b) => { if (cmbCust.SelectedItem is Debtor d) txtAmt.Text = d.Bal.ToString("0.##", Inv); };
            SetupGrid(gridW);
            var noteW = new Label
            {
                Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8, 4, 8, 0), ForeColor = Color.DimGray,
                Text = "الشطب ينقص دين الزبون ويظهر في كشف حسابه، ولا يدخل الصندوق. يُحسب خسارة في التقارير والإقفال الشهري.\nإذا دفع الزبون لاحقاً: ألغِ الشطب ثم سجّل الدفعة عادياً."
            };
            pW.Controls.Add(gridW); pW.Controls.Add(noteW); pW.Controls.Add(barW);

            tabs.TabPages.Add(pD);
            tabs.TabPages.Add(pW);
            tabs.SelectedIndexChanged += (a, b) => { UpdateTotal(); if (tabs.SelectedIndex == 0) txtFind.Focus(); };
            Controls.Add(tabs);
            Controls.Add(lblStatus);
            Controls.Add(top);
            Shown += (a, b) => txtFind.Focus();
            LoadDebtors();
            Reload();
        }

        static void SetupGrid(DataGridView g)
        {
            UI.SetupGrid(g, true);
            g.AllowUserToAddRows = false; g.MultiSelect = false; g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            g.AutoGenerateColumns = false;
        }

        void Status(string msg, bool error)
        {
            lblStatus.ForeColor = error ? Color.Firebrick : Color.DarkGreen;
            lblStatus.Text = msg;
        }

        string D1 => dtFrom.Value.ToString("yyyy-MM-dd", Inv);
        string D2 => dtTo.Value.ToString("yyyy-MM-dd", Inv);

        void LoadDebtors()
        {
            debtors = Losses.Debtors();
            cmbCust.Items.Clear();
            foreach (DataRow r in debtors.Rows)
                cmbCust.Items.Add(new Debtor { Id = Convert.ToInt32(r["Id"]), Name = Convert.ToString(r["Name"]), Bal = Db.D(r["Bal"]) });
        }

        void Reload()
        {
            gridD.DataSource = null; gridD.Columns.Clear();
            LossUi.Col(gridD, "Date", "التاريخ", 13);
            LossUi.Col(gridD, "Name", "الصنف", 26);
            LossUi.Col(gridD, "Qty", "الكمية", 8, "0.###");
            LossUi.Col(gridD, "UnitCost", "سعر الشراء", 10, Money.Format);
            LossUi.Col(gridD, "Total", "الخسارة", 11, Money.Format);
            LossUi.Col(gridD, "Reason", "السبب", 11);
            LossUi.Col(gridD, "Note", "ملاحظة", 14);
            LossUi.Col(gridD, "Who", "سجّلها", 9);
            gridD.DataSource = Losses.Damages(D1, D2);

            gridW.DataSource = null; gridW.Columns.Clear();
            LossUi.Col(gridW, "Date", "التاريخ", 13);
            LossUi.Col(gridW, "Name", "الزبون", 24);
            LossUi.Col(gridW, "Amount", "المبلغ المشطوب", 12, Money.Format);
            LossUi.Col(gridW, "Note", "السبب", 30);
            LossUi.Col(gridW, "Who", "سجّله", 10);
            gridW.DataSource = Losses.WriteOffs(D1, D2);
            UpdateTotal();
        }

        void UpdateTotal()
        {
            Losses.PeriodTotals(D1, D2, out double dmg, out double bad, out double gifts);
            lblTotal.Text = "خسائر الفترة: تالف " + Money.F(dmg) + "   |   ديون معدومة " + Money.F(bad) + "   |   المجموع " + Money.F(dmg + bad) + " ل.س";
        }

        int FindProduct(string q, out double pieces)
        {
            pieces = 1;
            object v = Db.Scalar("SELECT Id FROM Products WHERE Barcode=@p0 LIMIT 1", q);
            if (v != null && !(v is DBNull)) return Convert.ToInt32(v);
            var pk = Db.Query("SELECT ProductId, Pieces FROM PackBarcodes WHERE Barcode=@p0", q);
            if (pk.Rows.Count > 0) { pieces = Math.Max(1, Db.D(pk.Rows[0]["Pieces"])); return Convert.ToInt32(pk.Rows[0]["ProductId"]); }
            v = Db.Scalar("SELECT Id FROM Products WHERE Name=@p0 LIMIT 1", q);
            if (v != null && !(v is DBNull)) return Convert.ToInt32(v);
            using (var p = new ProductPicker(q))
                return p.ShowDialog(this) == DialogResult.OK ? p.SelectedId : 0;
        }

        void AddDamage()
        {
            string q = txtFind.Text.Trim();
            if (q == "") { Status("امسح الباركود أو اكتب اسم الصنف.", true); txtFind.Focus(); return; }
            double qty = Db.Num(txtQty.Text);
            if (qty <= 0) qty = 1;
            int pid = FindProduct(q, out double pieces);
            if (pid == 0) { txtFind.SelectAll(); txtFind.Focus(); return; }
            try
            {
                double total = qty * pieces;
                Losses.AddDamage(pid, total, Convert.ToString(cmbReason.SelectedItem), txtNoteD.Text.Trim());
                string name = Convert.ToString(Db.Scalar("SELECT Name FROM Products WHERE Id=@p0", pid));
                Reload();
                Status("✓ أُخرج من المخزون: " + name + " × " + total.ToString("0.###", Inv) + (pieces > 1 ? " (علبة)" : "") + " — " + cmbReason.SelectedItem, false);
                txtFind.Clear(); txtQty.Text = "1"; txtNoteD.Clear(); txtFind.Focus();
            }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        void DeleteDamage()
        {
            DataRow r = LossUi.Current(gridD);
            if (r == null) { Status("اختر سطراً.", true); return; }
            if (!UI.Confirm(this, "إلغاء إخراج " + r["Name"] + " × " + Db.D(r["Qty"]).ToString("0.###", Inv) + "؟\nتعود الكمية إلى المخزون.")) return;
            try { Losses.DeleteDamage(Convert.ToInt32(r["Id"])); Reload(); Status("أُلغي السطر وعادت الكمية للمخزون.", false); }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        void WriteOff()
        {
            var d = cmbCust.SelectedItem as Debtor;
            if (d == null)
            {
                string typed = cmbCust.Text.Trim();
                foreach (Debtor x in cmbCust.Items) if (x.Name == typed) d = x;
            }
            if (d == null) { Status("اختر الزبون من القائمة (الزبائن الذين عليهم دين).", true); return; }
            double amt = Db.Num(txtAmt.Text);
            if (!UI.Confirm(this, "شطب " + Money.F(amt) + " ل.س من دين " + d.Name + " كدين معدوم؟\nيُحسب خسارة على المحل.")) return;
            try
            {
                Losses.WriteOff(d.Id, amt, txtReasonW.Text);
                LoadDebtors(); Reload();
                cmbCust.Text = ""; txtAmt.Clear(); txtReasonW.Clear();
                Status("✓ شُطب " + Money.F(amt) + " ل.س من دين " + d.Name + ".", false);
            }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        void UndoWriteOff()
        {
            DataRow r = LossUi.Current(gridW);
            if (r == null) { Status("اختر سطر شطب.", true); return; }
            if (!UI.Confirm(this, "إلغاء شطب " + Money.F(Db.D(r["Amount"])) + " ل.س عن " + r["Name"] + "؟\nيعود المبلغ ديناً على الزبون.")) return;
            Losses.UndoWriteOff(Convert.ToInt32(r["Id"]));
            LoadDebtors(); Reload();
            Status("أُلغي الشطب.", false);
        }

        public void ReceiveScan(string code)
        {
            tabs.SelectedIndex = 0;
            txtFind.Text = code;
            AddDamage();
        }
    }

    /// <summary>المصاريف الدورية: القائمة، والتسجيل (بمبلغ يُكتب كل مرة)، والتخطّي.</summary>
    public class RecurringForm : Form
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        readonly DataGridView grid = new DataGridView();
        readonly Label lblStatus = new Label { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(8, 9, 8, 0), Font = new Font("Segoe UI", 11, FontStyle.Bold) };
        public bool Changed;

        public RecurringForm()
        {
            UI.Rtl(this);
            Text = "المصاريف الدورية";
            Width = 1100; Height = 600;
            StartPosition = FormStartPosition.CenterParent;
            UI.SetupGrid(grid, true);
            grid.AllowUserToAddRows = false; grid.MultiSelect = false; grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect; grid.AutoGenerateColumns = false;
            grid.CellDoubleClick += (a, b) => { if (b.RowIndex >= 0) RecordDue(); };
            grid.CellFormatting += (a, e) =>
            {
                if (e.RowIndex < 0) return;
                var r = (grid.Rows[e.RowIndex].DataBoundItem as DataRowView)?.Row;
                if (r != null && Convert.ToString(r["State"]).StartsWith("⚠")) { e.CellStyle.BackColor = Color.FromArgb(255, 236, 200); e.CellStyle.ForeColor = Color.DarkRed; }
            };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            LossUi.Btn(bar, "تسجيل المحدد (بكتابة المبلغ)...", RecordDue, Color.FromArgb(214, 238, 214));
            LossUi.Btn(bar, "تخطّي هذه الدورة", SkipDue);
            LossUi.Btn(bar, "إضافة مصروف دوري", () => EditItem(true));
            LossUi.Btn(bar, "تعديل", () => EditItem(false));
            LossUi.Btn(bar, "حذف", DeleteItem, Color.FromArgb(245, 215, 215));
            var note = new Label
            {
                Dock = DockStyle.Bottom, Height = 30, Padding = new Padding(8, 6, 8, 0), ForeColor = Color.DimGray,
                Text = "المبلغ يتغيّر (فاتورة كهرباء...)، فلا يُسجَّل وحده: يوم الاستحقاق يظهر تنبيه، وتكتب المبلغ فيُسجَّل مصروفاً وينتقل الاستحقاق للدورة التالية."
            };
            Controls.Add(grid); Controls.Add(note); Controls.Add(lblStatus); Controls.Add(bar);
            Reload();
        }

        void Status(string msg, bool error) { lblStatus.ForeColor = error ? Color.Firebrick : Color.DarkGreen; lblStatus.Text = msg; }

        void Reload(int keep = 0)
        {
            grid.DataSource = null; grid.Columns.Clear();
            LossUi.Col(grid, "State", "الحالة", 9);
            LossUi.Col(grid, "Description", "البيان", 21);
            LossUi.Col(grid, "Category", "النوع", 11);
            LossUi.Col(grid, "EveryText", "الدورة", 10);
            LossUi.Col(grid, "NextDue", "الاستحقاق القادم", 15);
            LossUi.Col(grid, "LastAmount", "آخر مبلغ", 11, Money.Format);
            LossUi.Col(grid, "LastDone", "آخر تسجيل", 11);
            LossUi.Col(grid, "PaidByName", "مدفوع من", 13);
            grid.DataSource = Recurring.List();
            for (int i = 0; i < grid.Rows.Count; i++)
                if (keep != 0 && Convert.ToInt32(((DataRowView)grid.Rows[i].DataBoundItem).Row["Id"]) == keep) grid.CurrentCell = grid.Rows[i].Cells[0];
        }

        DataRow Cur() { return LossUi.Current(grid); }

        void RecordDue()
        {
            DataRow r = Cur();
            if (r == null) { Status("اختر مصروفاً.", true); return; }
            if (Db.D(r["Active"]) != 1) { Status("هذا المصروف متوقف.", true); return; }
            string def = r["LastAmount"] is DBNull ? "" : Db.D(r["LastAmount"]).ToString("0.##", Inv);
            string a = Prompt.Ask("تسجيل: " + r["Description"], "المبلغ بالليرة (الاستحقاق " + r["NextDue"] + "):", def);
            if (a == null) return;
            try
            {
                int id = Convert.ToInt32(r["Id"]);
                Recurring.Record(id, Db.Num(a), "");
                Changed = true;
                Reload(id);
                Status("✓ سُجّل " + r["Description"] + ": " + Money.F(Db.Num(a)) + " ل.س.", false);
            }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        void SkipDue()
        {
            DataRow r = Cur();
            if (r == null) { Status("اختر مصروفاً.", true); return; }
            if (!UI.Confirm(this, "تخطّي استحقاق " + r["NextDue"] + " لـ «" + r["Description"] + "» بدون تسجيل مصروف؟")) return;
            int id = Convert.ToInt32(r["Id"]);
            Recurring.Skip(id);
            Reload(id);
            Status("تخطّيت هذه الدورة.", false);
        }

        void DeleteItem()
        {
            DataRow r = Cur();
            if (r == null) { Status("اختر مصروفاً.", true); return; }
            if (!UI.Confirm(this, "حذف المصروف الدوري «" + r["Description"] + "»؟\nالمصاريف المسجّلة منه تبقى.")) return;
            Recurring.Delete(Convert.ToInt32(r["Id"]));
            Reload();
        }

        void EditItem(bool isNew)
        {
            DataRow r = isNew ? null : Cur();
            if (!isNew && r == null) { Status("اختر مصروفاً.", true); return; }
            using (var f = new Form { Text = isNew ? "مصروف دوري جديد" : "تعديل مصروف دوري", Width = 520, Height = 400, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false })
            {
                UI.Rtl(f);
                var tl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
                tl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
                tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                var txtDesc = new TextBox { Dock = DockStyle.Fill, Text = r == null ? "" : Convert.ToString(r["Description"]) };
                var cmbCat = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown };
                cmbCat.Items.AddRange(ExpenseCategories.All().ToArray());
                cmbCat.Text = r == null ? "" : Convert.ToString(r["Category"]);
                var numEvery = new NumericUpDown { Minimum = 1, Maximum = 24, Width = 70, Value = r == null ? 1 : Convert.ToInt32(r["EveryMonths"]) };
                var dtDue = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", Width = 130 };
                DateTime due;
                dtDue.Value = r != null && DateTime.TryParseExact(Convert.ToString(r["NextDue"]), "yyyy-MM-dd", Inv, DateTimeStyles.None, out due) ? due : Clock.Today;
                var cmbPaid = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, DisplayMember = "Name", ValueMember = "Id", DataSource = LossUi.PayerTable() };
                var chkActive = new CheckBox { Text = "فعّال", AutoSize = true, Checked = r == null || Db.D(r["Active"]) == 1 };
                void Row(string label, Control c) { tl.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(4, 10, 4, 0) }); tl.Controls.Add(c); }
                Row("البيان:", txtDesc);
                Row("النوع:", cmbCat);
                var every = new FlowLayoutPanel { AutoSize = true };
                every.Controls.Add(new Label { Text = "كل", AutoSize = true, Margin = new Padding(4, 6, 4, 0) }); every.Controls.Add(numEvery);
                every.Controls.Add(new Label { Text = "شهر", AutoSize = true, Margin = new Padding(4, 6, 4, 0) });
                Row("الدورة:", every);
                Row("الاستحقاق القادم:", dtDue);
                Row("مدفوع من:", cmbPaid);
                Row("", chkActive);
                var ok = new Button { Text = "حفظ", DialogResult = DialogResult.OK, Width = 120, Height = 40 };
                tl.Controls.Add(new Label()); tl.Controls.Add(ok);
                f.Controls.Add(tl);
                f.AcceptButton = ok;
                f.Shown += (a, b) =>
                {
                    long pb = r == null ? 0 : Convert.ToInt64(Db.D(r["PaidBy"]));
                    try { cmbPaid.SelectedValue = pb; } catch { }
                    if (cmbPaid.SelectedIndex < 0) cmbPaid.SelectedIndex = 0;
                };
                while (true)
                {
                    if (f.ShowDialog(this) != DialogResult.OK) return;
                    try
                    {
                        int id = Recurring.Save(r == null ? 0 : Convert.ToInt32(r["Id"]), cmbCat.Text, txtDesc.Text, (int)numEvery.Value, dtDue.Value.Date,
                                                Convert.ToInt32(cmbPaid.SelectedValue ?? 0L), chkActive.Checked);
                        Reload(id);
                        Status("✓ حُفظ.", false);
                        return;
                    }
                    catch (Exception ex) { UI.Warn(f, ex.Message); }
                }
            }
        }
    }
}
