using System;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// تعديل وحذف دفعة زبون مسجّلة: المبلغ، الملاحظة، ونقلها لزبون آخر (سُجّلت على الاسم الغلط). التاريخ لا يتغيّر.
    /// - يحتاج صلاحية Perm.EditPayments.
    /// - الدفعة المسجّلة مع فاتورة بيع (الزبون دفع أكثر من الفاتورة، ملاحظتها "مع فاتورة البيع رقم X") تديرها الفاتورة:
    ///   تعديلها من هنا يفصلها عن الفاتورة، فيُرفض ويُوجَّه المستخدم للفاتورة.
    /// - تغيير مبلغ دفعة من وردية مغلقة يغيّر حساب تلك الوردية في التقارير: يُنبَّه المستخدم قبل الحفظ.
    /// - كل تعديل أو حذف يُسجَّل في سجل التعديلات (المشغّلات) باسم العملية، ويمكن التراجع عنه من نافذة دفعات الزبون.
    /// </summary>
    public static class PaymentEdit
    {
        public const string SaleNotePrefix = "مع فاتورة البيع رقم ";

        sealed class Pay
        {
            public long Id; public int CustId; public string CustName = "", Date = "", Note = "", By = ""; public double Amount; public bool WriteOff;
        }

        static Pay Load(long id)
        {
            DataTable t = Db.Query(
                "SELECT p.Id, p.PartyId, IFNULL(c.Name,'') AS CName, IFNULL(p.Date,'') AS Date, IFNULL(p.Note,'') AS Note, p.Amount, " +
                "IFNULL((SELECT Name FROM Users WHERE Id=p.UserId),'') AS ByName, IFNULL(p.WriteOff,0) AS WO " +
                "FROM Payments p LEFT JOIN Customers c ON c.Id=p.PartyId WHERE p.Id=@p0 AND p.PartyType='C'", id);
            if (t.Rows.Count == 0) return null;
            DataRow r = t.Rows[0];
            return new Pay
            {
                Id = Convert.ToInt64(r["Id"]), CustId = Convert.ToInt32(r["PartyId"]), CustName = Convert.ToString(r["CName"]),
                Date = Convert.ToString(r["Date"]), Note = Convert.ToString(r["Note"]), Amount = Db.D(r["Amount"]), By = Convert.ToString(r["ByName"]), WriteOff = Db.D(r["WO"]) == 1
            };
        }

        static string Day(string date) { return date.Length > 16 ? date.Substring(0, 16) : date; }

        /// <summary>رقم فاتورة البيع إن كانت الدفعة مسجّلة معها، وإلا null.</summary>
        public static string LinkedSale(string note)
        {
            note = note ?? "";
            return note.StartsWith(SaleNotePrefix) ? note.Substring(SaleNotePrefix.Length).Trim() : null;
        }

        static bool Allowed(IWin32Window owner, Pay p, string what)
        {
            if (p == null) { UI.Warn(owner, "الدفعة غير موجودة (ربما حُذفت). أعد فتح الكشف."); return false; }
            if (p.WriteOff) { UI.Warn(owner, "هذا شطب دين معدوم، وليس دفعة. يُلغى من شاشة «الخسائر» (تبويب الديون المعدومة)."); return false; }
            if (!Session.Can(Perm.EditPayments))
            {
                UI.Warn(owner, "لا تملك صلاحية " + what + " الدفعات.\nيعطيها المدير من شاشة المستخدمين: «" + Perm.Label(Perm.EditPayments) + "».");
                return false;
            }
            string sale = LinkedSale(p.Note);
            if (sale != null)
            {
                UI.Warn(owner, "هذه الدفعة سُجّلت مع فاتورة البيع رقم " + sale + " (الزبون دفع أكثر من قيمة الفاتورة).\n" +
                               what + "ها يكون من الفاتورة نفسها: سجل المبيعات ← فتح الفاتورة للتعديل ← غيّر المدفوع.");
                return false;
            }
            return true;
        }

        /// <summary>وصف الوردية المغلقة التي سُجّلت فيها الدفعة، أو null إن كانت في الوردية الحالية (لم تُغلق بعد).</summary>
        static string ClosedShift(string date)
        {
            DataTable t = Db.Query("SELECT Machine, StartAt, EndAt FROM Shifts WHERE EndAt IS NOT NULL AND StartAt<=@p0 AND EndAt>=@p0 ORDER BY Id DESC LIMIT 1", date);
            if (t.Rows.Count == 0) return null;
            DataRow r = t.Rows[0];
            return "وردية الجهاز " + r["Machine"] + " من ‎" + Day(Convert.ToString(r["StartAt"])) + " إلى ‎" + Day(Convert.ToString(r["EndAt"]));
        }

        // ---------------- التعديل ----------------

        /// <summary>يفتح نافذة التعديل. يعيد true إن حُفظ تغيير. undo (اختياري) يستقبل عملية التراجع.</summary>
        public static bool Edit(IWin32Window owner, long payId, UndoStack undo = null)
        {
            Pay p = Load(payId);
            if (!Allowed(owner, p, "تعديل")) return false;

            int custId; double amount; string note;
            using (var dlg = new PaymentEditDialog(p.Id, p.CustId, p.CustName, p.Date, p.By, p.Amount, p.Note))
            {
                if (dlg.ShowDialog(owner) != DialogResult.OK) return false;
                custId = dlg.CustomerId; amount = dlg.Amount; note = dlg.Note;
            }
            bool amountChanged = !Money.Zero(amount - p.Amount), moved = custId != p.CustId;
            if (!amountChanged && !moved && note == p.Note) return false;

            if (amountChanged)
            {
                string shift = ClosedShift(p.Date);
                if (shift != null && !UI.Confirm(owner,
                        "هذه الدفعة من " + shift + " (وردية مغلقة).\n" +
                        "تغيير مبلغها يغيّر حساب تلك الوردية في التقارير، بينما الكاش المسلَّم وقتها لا يتغيّر.\n\nمتابعة التعديل؟"))
                    return false;
            }

            string newName = Convert.ToString(Db.Scalar("SELECT Name FROM Customers WHERE Id=@p0", custId));
            var ch = Db.TableChange.Begin("Payments");
            using (Audit.Scope("تعديل دفعة " + p.Id + " (" + p.CustName + ")"))
                Db.Exec("UPDATE Payments SET Amount=@p0, Note=@p1, PartyId=@p2 WHERE Id=@p3 AND PartyType='C'", Money.R(amount), note, custId, p.Id);
            var back = ch.End();
            if (undo != null) undo.Push("تعديل دفعة " + p.CustName, back);
            if (moved) Db.Touch(custId);      // مثل أي دفعة جديدة: تعيد دين الزبون المجمّد إلى الجاري

            AskPrint(owner, custId, newName);
            if (moved) AskPrint(owner, p.CustId, p.CustName);
            return true;
        }

        static void AskPrint(IWin32Window owner, int custId, string name)
        {
            if (!UI.Confirm(owner, "طباعة كشف حساب \"" + name + "\" الآن؟\nرصيده الآن: " + Money.F(Db.CustomerBalance(custId)) + " ل.س")) return;
            try { StatementForm.PrintCustomer(owner, custId, name); }
            catch (Exception ex) { UI.Warn(owner, "تعذّرت طباعة الكشف: " + ex.Message); }
        }

        // ---------------- الحذف ----------------

        public static bool Delete(IWin32Window owner, long payId, UndoStack undo = null)
        {
            Pay p = Load(payId);
            if (!Allowed(owner, p, "حذف")) return false;
            double bal = Db.CustomerBalance(p.CustId);
            string shift = ClosedShift(p.Date);
            string msg = "حذف دفعة " + Money.F(p.Amount) + " ل.س من \"" + p.CustName + "\" بتاريخ ‎" + Day(p.Date) + "؟\n\n" +
                         "يزيد دينه بنفس المبلغ: رصيده " + Money.F(bal) + " ← " + Money.F(Money.R(bal + p.Amount)) + " ل.س." +
                         (shift == null ? "" : "\n\nالدفعة من " + shift + " (وردية مغلقة): حذفها يغيّر حساب تلك الوردية في التقارير.");
            if (!UI.Confirm(owner, msg)) return false;

            var ch = Db.TableChange.Begin("Payments");
            using (Audit.Scope("حذف دفعة " + p.Id + " (" + p.CustName + ")"))
                Db.Exec("DELETE FROM Payments WHERE Id=@p0 AND PartyType='C'", p.Id);
            var back = ch.End();
            if (undo != null) undo.Push("حذف دفعة " + p.CustName, back);
            return true;
        }
    }

    /// <summary>
    /// نافذة تعديل الدفعة. مواقع ثابتة بلا لوحات ترتيب: تغيّر نص سطر الرصيد لا يعيد ترتيب الخانات
    /// (إعادة الترتيب تجعل ويندوز يستبدل ما كُتب في قائمة الزبائن، انظر ScanNewProductDialog.Host).
    /// </summary>
    public class PaymentEditDialog : Form
    {
        readonly ComboBox cmbCust = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
        readonly TextBox txtAmount = new TextBox();
        readonly TextBox txtNote = new TextBox();
        readonly Label lblBal = new Label { AutoSize = false, ForeColor = Color.DarkSlateBlue };
        readonly DataTable custs;
        readonly int origCust;
        readonly double origAmount;
        double targetBal;      // رصيد الزبون المختار بدون هذه الدفعة

        public int CustomerId { get; private set; }
        public double Amount { get; private set; }
        public string Note { get; private set; }

        public PaymentEditDialog(long payId, int custId, string custName, string date, string by, double amount, string note)
        {
            origCust = custId; origAmount = amount;
            UI.Rtl(this);
            Text = "تعديل دفعة رقم " + payId;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(520, 330);
            Font = new Font("Segoe UI", 12);

            var head = new Label
            {
                AutoSize = false, Location = new Point(16, 10), Size = new Size(488, 50), ForeColor = Color.DimGray,
                Text = "بتاريخ ‎" + (date.Length > 16 ? date.Substring(0, 16) : date) + (by == "" ? "" : "   —   سجّلها: " + by) +
                       "\nالتاريخ لا يتغيّر. لتغيير الزبون اختر اسماً من القائمة."
            };
            Controls.Add(head);

            AddRow("الزبون:", cmbCust, 70);
            AddRow("المبلغ (ل.س):", txtAmount, 115);
            AddRow("ملاحظة:", txtNote, 160);
            lblBal.Location = new Point(16, 205); lblBal.Size = new Size(488, 50);
            Controls.Add(lblBal);

            // كل الزبائن يُقبلون بالاسم الكامل، لكن المؤرشفون لا يُقترحون (نقل الدفعة إليه يُرجعه من الأرشيف)
            custs = Db.Query("SELECT Id, Name, IFNULL(Archived,0) AS Archived FROM Customers ORDER BY Name");
            foreach (DataRow r in custs.Rows)
                if (Convert.ToInt32(r["Archived"]) == 0 || Convert.ToString(r["Name"]) == custName) cmbCust.Items.Add(Convert.ToString(r["Name"]));
            cmbCust.Text = custName;
            txtAmount.Text = amount.ToString("0.##", CultureInfo.InvariantCulture);
            txtNote.Text = note;
            ScanField.GuardTyping(txtAmount);

            var ok = new Button { Text = "حفظ التعديل", Location = new Point(276, 270), Size = new Size(228, 44), Font = new Font("Segoe UI", 12, FontStyle.Bold) };
            var cancel = new Button { Text = "إلغاء", Location = new Point(16, 270), Size = new Size(140, 44), DialogResult = DialogResult.Cancel };
            ok.Click += (a, b) => Save();
            Controls.Add(ok); Controls.Add(cancel);
            AcceptButton = ok; CancelButton = cancel;

            cmbCust.SelectedIndexChanged += (a, b) => CustChanged();
            cmbCust.Leave += (a, b) => CustChanged();
            txtAmount.TextChanged += (a, b) => ShowBal();
            CustChanged();
            Shown += (a, b) => { txtAmount.Focus(); txtAmount.SelectAll(); };
        }

        void AddRow(string label, Control c, int y)
        {
            Controls.Add(new Label { Text = label, AutoSize = false, Location = new Point(16, y + 4), Size = new Size(130, 30) });
            c.Location = new Point(150, y); c.Size = new Size(354, 32);
            Controls.Add(c);
        }

        int FindCust(string name)
        {
            name = (name ?? "").Trim();
            foreach (DataRow r in custs.Rows) if (Convert.ToString(r["Name"]) == name) return Convert.ToInt32(r["Id"]);
            return 0;
        }

        void CustChanged()
        {
            int cid = FindCust(cmbCust.Text);
            targetBal = cid == 0 ? 0 : Money.R(Db.CustomerBalance(cid) + (cid == origCust ? origAmount : 0));
            ShowBal();
        }

        void ShowBal()
        {
            int cid = FindCust(cmbCust.Text);
            if (cid == 0) { lblBal.ForeColor = Color.Firebrick; lblBal.Text = "اختر الزبون من القائمة (الاسم كما هو مسجّل)."; return; }
            double v = Money.R(Db.Num(txtAmount.Text));
            lblBal.ForeColor = Color.DarkSlateBlue;
            lblBal.Text = "رصيد \"" + cmbCust.Text.Trim() + "\" بدون هذه الدفعة: " + Money.F(targetBal) + " ل.س\nبعد الحفظ: " + Money.F(Money.R(targetBal - v)) + " ل.س" +
                          (cid != origCust ? "   (تُنقل الدفعة إليه)" : "");
        }

        void Save()
        {
            int cid = FindCust(cmbCust.Text);
            if (cid == 0) { UI.Warn(this, "اختر الزبون من القائمة. الاسم \"" + cmbCust.Text.Trim() + "\" غير مسجّل."); cmbCust.Focus(); return; }
            string note = txtNote.Text.Trim();
            if (PaymentEdit.LinkedSale(note) != null)
            {
                UI.Warn(this, "لا تبدأ الملاحظة بـ \"" + PaymentEdit.SaleNotePrefix + "\": هذه العبارة تربط الدفعة بفاتورة بيع.");
                txtNote.Focus(); return;
            }
            double v = Money.R(Db.Num(txtAmount.Text));
            // نفس فحص نافذة تسجيل الدفعة: رقم غير منطقي يُرفض، وأكبر من المطلوب يُسأل عنه
            if (!Money.Zero(v - origAmount) || cid != origCust)
            {
                string w = PayDialog.AmountProblem(v, targetBal, " ل.س", this);
                if (w == null) { txtAmount.Focus(); txtAmount.SelectAll(); return; }
                if (w != "") { UI.Warn(this, w); txtAmount.Focus(); txtAmount.SelectAll(); return; }
            }
            else if (!Money.Pos(v)) { UI.Warn(this, "اكتب مبلغ الدفعة (رقماً أكبر من صفر)."); return; }
            CustomerId = cid; Amount = v; Note = note;
            DialogResult = DialogResult.OK;
        }
    }

    /// <summary>دفعات زبون واحد: عرض، وتعديل وحذف وتراجع لمن يملك الصلاحية.</summary>
    public class CustomerPaymentsForm : Form
    {
        readonly int custId;
        readonly string custName;
        readonly DataGridView grid = new DataGridView();
        readonly Label lbl = new Label();
        readonly UndoStack undo = new UndoStack();

        public CustomerPaymentsForm(int customerId, string name)
        {
            custId = customerId; custName = name;
            UI.Rtl(this);
            Text = "دفعات الزبون: " + name;
            Width = 900; Height = 560;
            StartPosition = FormStartPosition.CenterParent;
            KeyPreview = true;

            UI.SetupGrid(grid, true);
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.MultiSelect = false;
            grid.DataBindingComplete += (a, b) => GreyLinked();
            bool can = Session.Can(Perm.EditPayments);
            if (can) grid.CellDoubleClick += (a, b) => { if (b.RowIndex >= 0) DoEdit(); };

            lbl.Dock = DockStyle.Top; lbl.Height = 46; lbl.Font = new Font("Segoe UI", 12, FontStyle.Bold); lbl.Padding = new Padding(10, 10, 0, 0);
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 58, Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            bar.Controls.Add(Btn("طباعة إيصال", (a, b) => { long id; if (Current(out id)) InvoicePrinter.PrintPayment(this, id); }));
            if (can)
            {
                bar.Controls.Add(Btn("تعديل الدفعة", (a, b) => DoEdit()));
                bar.Controls.Add(Btn("حذف الدفعة", (a, b) => DoDelete()));
                bar.Controls.Add(UndoStack.MakeButton(DoUndo));
                KeyDown += (a, b) => { if (b.Control && b.KeyCode == Keys.Z) { b.Handled = true; DoUndo(); } };
            }
            else bar.Controls.Add(new Label { AutoSize = true, Margin = new Padding(8, 12, 8, 0), ForeColor = Color.DimGray, Text = "للعرض فقط: تعديل الدفعات يحتاج صلاحية «" + Perm.Label(Perm.EditPayments) + "»." });
            if (Session.Can(Perm.Audit))
                bar.Controls.Add(Btn("سجل التعديلات", (a, b) => { long id; if (Current(out id)) AuditLogForm.Open(this, "Payments", id, custName); }));

            Controls.Add(grid);
            Controls.Add(bar);
            Controls.Add(lbl);
            Reload(0);
        }

        static Button Btn(string text, EventHandler h)
        {
            var b = new Button { Text = text, AutoSize = true, Margin = new Padding(6, 6, 4, 0) };
            b.Click += h;
            return b;
        }

        void Reload(long focus)
        {
            DataTable t = Db.Query(
                "SELECT p.Id + 0 AS \"رقم\", substr(IFNULL(p.Date,''),1,16) AS \"التاريخ\", p.Amount AS \"المبلغ\", IFNULL(p.Note,'') AS \"ملاحظة\", " +
                "IFNULL((SELECT Name FROM Users WHERE Id=p.UserId),'') AS \"سجّلها\", " +
                "CASE WHEN p.EditedAt IS NULL THEN '' ELSE IFNULL((SELECT Name FROM Users WHERE Id=p.EditedBy),'') || ' ‎' || substr(p.EditedAt,1,16) END AS \"آخر تعديل\" " +
                "FROM Payments p WHERE p.PartyType='C' AND IFNULL(p.WriteOff,0)=0 AND p.PartyId=@p0 ORDER BY p.Date DESC, p.Id DESC", custId);
            grid.DataSource = t;
            if (grid.Columns["المبلغ"] != null) { grid.Columns["المبلغ"].DefaultCellStyle.Format = Money.Format; grid.Columns["المبلغ"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; }
            if (grid.Columns["رقم"] != null) grid.Columns["رقم"].FillWeight = 40;
            if (grid.Columns["التاريخ"] != null) grid.Columns["التاريخ"].FillWeight = 120;
            if (grid.Columns["ملاحظة"] != null) grid.Columns["ملاحظة"].FillWeight = 140;
            if (grid.Columns["المبلغ"] != null) grid.Columns["المبلغ"].FillWeight = 70;
            GreyLinked();
            double sum = 0;
            foreach (DataRow r in t.Rows) sum += Db.D(r["المبلغ"]);
            lbl.Text = custName + "   |   " + t.Rows.Count + " دفعة بمجموع " + Money.F(sum) + " ل.س   |   الرصيد الحالي: " + Money.CustBal(Db.CustomerBalance(custId));
            if (focus > 0)
                foreach (DataGridViewRow r in grid.Rows)
                    if (Convert.ToInt64(r.Cells[0].Value) == focus) { grid.CurrentCell = r.Cells[1]; break; }
        }

        /// <summary>الدفعة المسجّلة مع فاتورة تُعدَّل من الفاتورة: رمادية هنا.</summary>
        void GreyLinked()
        {
            foreach (DataGridViewRow gr in grid.Rows)
                if (PaymentEdit.LinkedSale(Convert.ToString(gr.Cells["ملاحظة"].Value)) != null)
                    gr.DefaultCellStyle.ForeColor = gr.DefaultCellStyle.SelectionForeColor = Color.DimGray;
        }

        bool Current(out long id)
        {
            id = 0;
            if (grid.CurrentRow == null) { UI.Warn(this, "اختر دفعة أولاً."); return false; }
            id = Convert.ToInt64(grid.CurrentRow.Cells[0].Value);
            return true;
        }

        void DoEdit() { long id; if (Current(out id) && PaymentEdit.Edit(this, id, undo)) Reload(id); }
        void DoDelete() { long id; if (Current(out id) && PaymentEdit.Delete(this, id, undo)) Reload(0); }

        void DoUndo()
        {
            string what;
            try { what = undo.Undo(); }
            catch (Exception ex) { UI.Warn(this, "تعذّر التراجع: " + ex.Message); return; }
            if (what == null) { UI.Info(this, "لا يوجد ما يمكن التراجع عنه."); return; }
            Reload(0);
        }
    }
}
