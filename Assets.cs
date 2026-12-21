using System;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// الأصول الثابتة (رفوف، براد، ميزان...): ليست مصروفاً، بل جزء من رأس المال بسعر شرائها بالدولار (قرار الشركاء: بلا استهلاك).
    ///   من الصندوق: النقد ينقص والأصول تزيد، فرأس المال والربح لا يتغيّران. في الإقفال الشهري تُقسم قيمتها 50/50:
    ///                نصيب كل شريك ينتقل من رصيد أرباحه إلى رأس مال باسمه (المرحلة 4؛ ClosingId يُعلَّم عندها).
    ///   من جيب شريك: إيداع رأس مال باسمه (لا يمرّ بالصندوق، ولا يُسحب كمستحقات).
    ///   موجود من قبل (-1): قبل لقطة الاستلام فقط؛ قيمته داخل رأس مال الاستلام.
    /// البيع أو الشطب يُخرجه من رأس المال؛ ثمن البيع يدخل الصندوق، والفرق عن قيمته ربح أو خسارة في شهر البيع.
    /// </summary>
    public static class Assets
    {
        public const string Active = "active", Sold = "sold", WrittenOff = "written_off";
        public const long Existing = -1;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        /// <summary>المبلغ بالليرة كما دُفع (الدولار بسعر يوم الشراء).</summary>
        public const string SypExpr = "(CASE WHEN Currency='USD' THEN Amount*Rate ELSE Amount END)";

        public static string StatusName(string s)
        {
            return s == Sold ? "مُباع" : s == WrittenOff ? "مشطوب" : "";
        }

        /// <summary>قيمة الأصول القائمة بالدولار (بسعر الشراء).</summary>
        public static double ValueUsd()
        {
            return Db.D(Db.Scalar("SELECT IFNULL(SUM(AmountUsd),0) FROM FixedAssets WHERE Status='active'"));
        }

        public static long Count()
        {
            return Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM FixedAssets WHERE Status='active'"));
        }

        /// <summary>أثر الأصول على الصندوق بعد لحظة (from "" = منذ البداية): − ما اشتُري من الصندوق + ثمن ما بيع.</summary>
        public static double CashAfter(string from)
        {
            bool all = string.IsNullOrEmpty(from);
            double bought = Db.D(Db.Scalar("SELECT IFNULL(SUM(" + SypExpr + "),0) FROM FixedAssets WHERE PaidBy=0" + (all ? "" : " AND Date>@p0"), from ?? ""));
            double sold = Db.D(Db.Scalar("SELECT IFNULL(SUM(DisposeSyp),0) FROM FixedAssets WHERE DisposedAt IS NOT NULL" + (all ? "" : " AND DisposedAt>@p0"), from ?? ""));
            return sold - bought;
        }

        /// <summary>ما اشتُري من الصندوق بعد لقطة الاستلام ولم يُقسم بعد في إقفال شهري (بالدولار). بلا لقطة: 0 (الشراكة لم تبدأ).</summary>
        public static double PendingSplitUsd()
        {
            DataRow s = Capital.ActiveTakeover();
            if (s == null) return 0;
            return Db.D(Db.Scalar("SELECT IFNULL(SUM(AmountUsd),0) FROM FixedAssets WHERE PaidBy=0 AND ClosingId IS NULL AND Date>@p0", Convert.ToString(s["At"])));
        }

        /// <summary>خسارة بيع أو شطب الأصول في الفترة بالليرة (قيمتها بسعر يوم البيع − الثمن). سالب = ربح.</summary>
        public static double PeriodDisposalLoss(string d1, string d2)
        {
            return Db.D(Db.Scalar("SELECT IFNULL(SUM(AmountUsd*IFNULL(DisposeRate,Rate) - IFNULL(DisposeSyp,0)),0) FROM FixedAssets " +
                                  "WHERE DisposedAt IS NOT NULL AND substr(DisposedAt,1,10) BETWEEN @p0 AND @p1", d1, d2));
        }

        /// <summary>ما اشتُري من أصول في الفترة بالليرة (للعرض: لا يُحسب مصروفاً).</summary>
        public static double PeriodBought(string d1, string d2)
        {
            return Db.D(Db.Scalar("SELECT IFNULL(SUM(" + SypExpr + "),0) FROM FixedAssets WHERE substr(Date,1,10) BETWEEN @p0 AND @p1", d1, d2));
        }

        public static DataTable List(bool includeGone)
        {
            var t = Db.Query("SELECT a.Id + 0 AS Id, a.Date, substr(a.Date,1,10) AS Day, a.Name, a.Qty, a.Amount, a.Currency, a.Rate, a.AmountUsd, a.PaidBy, IFNULL(a.Note,'') AS Note, " +
                             "a.Status, a.DisposedAt, a.DisposeSyp, IFNULL(a.DisposeNote,'') AS DisposeNote, a.ClosingId, " +
                             "CASE WHEN a.PaidBy=0 THEN 'الصندوق' WHEN a.PaidBy=-1 THEN 'موجود قبل الاستلام' ELSE IFNULL((SELECT Name FROM Partners p WHERE p.Id=a.PaidBy),'شريك') || ' (من جيبه)' END AS PayerName, " +
                             "IFNULL((SELECT Name FROM Users u WHERE u.Id=a.UserId),'') AS Who " +
                             "FROM FixedAssets a" + (includeGone ? "" : " WHERE a.Status='active'") + " ORDER BY a.Date DESC, a.Id DESC");
            t.Columns.Add("AmountText", typeof(string));
            t.Columns.Add("StatusText", typeof(string));
            foreach (DataRow r in t.Rows)
            {
                bool usd = Convert.ToString(r["Currency"]) == "USD";
                r["AmountText"] = Db.D(r["Amount"]).ToString("#,0.##", Inv) + (usd ? " $" : " ل.س");
                string st = Convert.ToString(r["Status"]);
                r["StatusText"] = st == Active ? (r["ClosingId"] is DBNull ? "" : "قُسم في الإقفال")
                                : StatusName(st) + " " + Convert.ToString(r["DisposedAt"]).Substring(0, 10) +
                                  (Db.D(r["DisposeSyp"]) > 0 ? " بـ " + Money.F(Db.D(r["DisposeSyp"])) + " ل.س" : "");
            }
            return t;
        }

        static DataRow Get(int id)
        {
            var t = Db.Query("SELECT * FROM FixedAssets WHERE Id=@p0", id);
            return t.Rows.Count == 0 ? null : t.Rows[0];
        }

        static void CheckEditable(DataRow r)
        {
            if (r == null) throw new InvalidOperationException("الأصل غير موجود.");
            if (!(r["ClosingId"] is DBNull)) throw new InvalidOperationException("هذا الأصل قُسم في إقفال شهري، ولا يُعدَّل.");
        }

        /// <summary>إضافة أصل (id = 0) أو تعديله. date: التاريخ والوقت "yyyy-MM-dd HH:mm:ss".</summary>
        public static int Save(int id, string date, string name, double qty, double amount, string currency, double rate, long paidBy, string note)
        {
            name = (name ?? "").Trim();
            if (name == "") throw new InvalidOperationException("اكتب اسم الأصل (مثلاً: رفوف حديد).");
            if (qty <= 0) throw new InvalidOperationException("الكمية أكبر من صفر.");
            if (amount <= 0) throw new InvalidOperationException("اكتب سعر الشراء.");
            if (rate <= 0) throw new InvalidOperationException("سعر الصرف غير صحيح.");
            currency = currency == "USD" ? "USD" : "SYP";
            DataRow snap = Capital.ActiveTakeover();
            if (paidBy == Existing && snap != null)
                throw new InvalidOperationException("بعد لقطة الاستلام لا يوجد «موجود من قبل»: اختر الصندوق، أو الشريك الذي يملكه (يُسجَّل إيداع رأس مال باسمه).");
            if (paidBy > 0 && Db.Scalar("SELECT 1 FROM Partners WHERE Id=@p0", paidBy) == null) throw new InvalidOperationException("الشريك غير موجود.");
            // 4 منازل: بالليرة يرجع المبلغ نفسه تقريباً (خانتان تتركان فرق ليرات يظهر خسارةً وهمية عند البيع)
            double usd = Math.Round(currency == "USD" ? amount : amount / rate, 4);
            if (id != 0)
            {
                DataRow old = Get(id);
                CheckEditable(old);
                if (Convert.ToString(old["Status"]) != Active) throw new InvalidOperationException("الأصل مُباع أو مشطوب: تراجع عن البيع أولاً.");
            }
            using (Audit.Scope(id == 0 ? "إضافة أصل ثابت: " + name : "تعديل أصل ثابت: " + name))
            {
                if (id == 0)
                {
                    Db.Exec("INSERT INTO FixedAssets(Date,Name,Qty,Amount,Currency,Rate,AmountUsd,PaidBy,Note,UserId,Status) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,'active')",
                            date, name, qty, Money.R(amount), currency, rate, usd, paidBy, note ?? "", Session.User?.Id);
                    id = Convert.ToInt32(Db.Scalar("SELECT MAX(Id) FROM FixedAssets"));
                }
                else
                    Db.Exec("UPDATE FixedAssets SET Date=@p1, Name=@p2, Qty=@p3, Amount=@p4, Currency=@p5, Rate=@p6, AmountUsd=@p7, PaidBy=@p8, Note=@p9 WHERE Id=@p0",
                            id, date, name, qty, Money.R(amount), currency, rate, usd, paidBy, note ?? "");
            }
            Partners.SyncAssets();
            return id;
        }

        /// <summary>حذف أصل سُجّل بالخطأ (يبقى في سجل التعديلات). البيع أو الشطب الحقيقي من Dispose.</summary>
        public static void Delete(int id)
        {
            DataRow r = Get(id);
            CheckEditable(r);
            using (Audit.Scope("حذف أصل ثابت: " + r["Name"]))
                Db.Exec("DELETE FROM FixedAssets WHERE Id=@p0", id);
            Partners.SyncAssets();
        }

        /// <summary>بيع الأصل (proceedsSyp > 0، يدخل الصندوق) أو شطبه (0: تلف أو رُمي). يخرج من رأس المال.</summary>
        public static void Dispose(int id, double proceedsSyp, string note)
        {
            DataRow r = Get(id);
            if (r == null) throw new InvalidOperationException("الأصل غير موجود.");
            if (Convert.ToString(r["Status"]) != Active) throw new InvalidOperationException("الأصل مُباع أو مشطوب أصلاً.");
            if (proceedsSyp < 0) throw new InvalidOperationException("الثمن لا يكون سالباً.");
            string st = proceedsSyp > 0 ? Sold : WrittenOff;
            using (Audit.Scope((st == Sold ? "بيع أصل ثابت: " : "شطب أصل ثابت: ") + r["Name"]))
                Db.Exec("UPDATE FixedAssets SET Status=@p1, DisposedAt=@p2, DisposeSyp=@p3, DisposeRate=@p4, DisposeNote=@p5 WHERE Id=@p0",
                        id, st, Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv), Money.R(proceedsSyp), Db.Rate, note ?? "");
        }

        /// <summary>تراجع عن بيع أو شطب خاطئ: يعود الأصل قائماً ويُلغى أثر الثمن على الصندوق.</summary>
        public static void UndoDispose(int id)
        {
            DataRow r = Get(id);
            if (r == null || Convert.ToString(r["Status"]) == Active) return;
            using (Audit.Scope("تراجع عن بيع/شطب أصل ثابت: " + r["Name"]))
                Db.Exec("UPDATE FixedAssets SET Status='active', DisposedAt=NULL, DisposeSyp=NULL, DisposeRate=NULL, DisposeNote=NULL WHERE Id=@p0", id);
        }
    }

    /// <summary>شاشة الأصول الثابتة.</summary>
    public class AssetsForm : Form
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        readonly DataGridView grid = new DataGridView();
        readonly CheckBox chkAll = new CheckBox { Text = "إظهار المُباع والمشطوب", AutoSize = true, Margin = new Padding(16, 12, 4, 0) };
        readonly Label lblStatus = new Label { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(8, 9, 8, 0), Font = new Font("Segoe UI", 11, FontStyle.Bold) };
        readonly Label lblTotal = new Label { Dock = DockStyle.Top, Height = 36, Padding = new Padding(8, 8, 8, 0), Font = new Font("Segoe UI", 12, FontStyle.Bold), BackColor = Color.FromArgb(250, 246, 225) };
        readonly bool canEdit;

        public AssetsForm()
        {
            UI.Rtl(this);
            Text = "الأصول الثابتة (رفوف ومعدات)";
            WindowState = FormWindowState.Maximized;
            canEdit = Session.Can(Perm.Assets);
            UI.SetupGrid(grid, true);
            grid.AllowUserToAddRows = false; grid.MultiSelect = false; grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect; grid.AutoGenerateColumns = false;
            grid.CellDoubleClick += (a, b) => { if (b.RowIndex >= 0 && canEdit) EditItem(false); };
            grid.CellFormatting += (a, e) =>
            {
                if (e.RowIndex < 0) return;
                var r = (grid.Rows[e.RowIndex].DataBoundItem as DataRowView)?.Row;
                if (r != null && Convert.ToString(r["Status"]) != Assets.Active) e.CellStyle.ForeColor = Color.Gray;
            };

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            LossUi.Btn(bar, "إضافة أصل...", () => EditItem(true), Color.FromArgb(214, 238, 214)).Enabled = canEdit;
            LossUi.Btn(bar, "تعديل", () => EditItem(false)).Enabled = canEdit;
            LossUi.Btn(bar, "بيع أو شطب...", DisposeItem, Color.FromArgb(250, 236, 205)).Enabled = canEdit;
            LossUi.Btn(bar, "تراجع عن البيع/الشطب", UndoDispose).Enabled = canEdit;
            LossUi.Btn(bar, "حذف (سُجّل بالخطأ)", DeleteItem, Color.FromArgb(245, 215, 215)).Enabled = canEdit;
            bar.Controls.Add(chkAll);
            chkAll.CheckedChanged += (a, b) => Reload();

            var note = new Label
            {
                Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(8, 6, 8, 0), ForeColor = Color.DimGray,
                Text = "الأصل ليس مصروفاً: قيمته بسعر الشراء بالدولار تُضاف لرأس المال، فلا تنقص الأرباح. ما يُشترى من الصندوق تُقسم قيمته 50/50 في الإقفال الشهري:\n" +
                       "نصيب كل شريك ينتقل من أرباحه إلى رأس مال باسمه. ما يدفعه شريك من جيبه يصير رأس مال باسمه مباشرة (لا يُسحب كمستحقات)."
            };
            Controls.Add(grid); Controls.Add(lblTotal); Controls.Add(note); Controls.Add(lblStatus); Controls.Add(bar);
            if (!canEdit) Status("للعرض فقط: التعديل يحتاج صلاحية (الأصول الثابتة).", true);
            Reload();
        }

        void Status(string msg, bool error) { lblStatus.ForeColor = error ? Color.Firebrick : Color.DarkGreen; lblStatus.Text = msg; }

        void Reload(int keep = 0)
        {
            grid.DataSource = null; grid.Columns.Clear();
            LossUi.Col(grid, "Day", "التاريخ", 10);
            LossUi.Col(grid, "Name", "الأصل", 22);
            LossUi.Col(grid, "Qty", "الكمية", 7, "0.##");
            LossUi.Col(grid, "AmountText", "سعر الشراء", 12);
            LossUi.Col(grid, "AmountUsd", "القيمة $", 9, "#,0.##");
            LossUi.Col(grid, "PayerName", "مدفوع من", 15);
            LossUi.Col(grid, "StatusText", "الحالة", 19);
            LossUi.Col(grid, "Note", "ملاحظة", 10);
            grid.DataSource = Assets.List(chkAll.Checked);
            for (int i = 0; i < grid.Rows.Count; i++)
                if (keep != 0 && Convert.ToInt32(((DataRowView)grid.Rows[i].DataBoundItem).Row["Id"]) == keep) grid.CurrentCell = grid.Rows[i].Cells[0];
            double usd = Assets.ValueUsd(), pend = Assets.PendingSplitUsd();
            lblTotal.Text = "الأصول القائمة: " + Assets.Count() + "   |   القيمة: " + usd.ToString("#,0.##", Inv) + " $  (" + Money.F(usd * Db.Rate) + " ل.س بسعر اليوم)" +
                            (pend > 0 ? "   |   من الصندوق بانتظار التقسيم في الإقفال: " + pend.ToString("#,0.##", Inv) + " $" : "");
        }

        DataRow Cur() { return LossUi.Current(grid); }

        void EditItem(bool isNew)
        {
            DataRow r = isNew ? null : Cur();
            if (!isNew && r == null) { Status("اختر أصلاً.", true); return; }
            bool noSnap = Capital.ActiveTakeover() == null;
            using (var f = new Form { Text = isNew ? "أصل ثابت جديد" : "تعديل أصل ثابت", Width = 540, Height = 470, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false })
            {
                UI.Rtl(f);
                var tl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
                tl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
                tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                var dt = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", Width = 130 };
                DateTime d;
                string oldDate = r == null ? "" : Convert.ToString(r["Date"]);
                dt.Value = r != null && DateTime.TryParseExact(oldDate.Substring(0, Math.Min(10, oldDate.Length)), "yyyy-MM-dd", Inv, DateTimeStyles.None, out d) ? d : Clock.Today;
                var txtName = new TextBox { Dock = DockStyle.Fill, Text = r == null ? "" : Convert.ToString(r["Name"]) };
                var txtQty = new TextBox { Width = 80, Text = r == null ? "1" : Db.D(r["Qty"]).ToString("0.##", Inv) };
                var txtAmt = new TextBox { Width = 140, Font = new Font("Segoe UI", 12), Text = r == null ? "" : Db.D(r["Amount"]).ToString("0.##", Inv) };
                var cmbCur = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
                cmbCur.Items.AddRange(new object[] { "ل.س", "$" });
                cmbCur.SelectedIndex = r != null && Convert.ToString(r["Currency"]) == "USD" ? 1 : 0;
                var txtRate = new TextBox { Width = 90, Text = (r == null ? Db.Rate : Db.D(r["Rate"])).ToString("0.##", Inv) };
                var payers = LossUi.PayerTable();
                if (noSnap || (r != null && Convert.ToInt64(Db.D(r["PaidBy"])) == Assets.Existing)) payers.Rows.Add(Assets.Existing, "موجود قبل الاستلام (لا يؤثر على الصندوق)");
                var cmbPaid = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, DisplayMember = "Name", ValueMember = "Id", DataSource = payers };
                var txtNote = new TextBox { Dock = DockStyle.Fill, Text = r == null ? "" : Convert.ToString(r["Note"]) };
                var lblUsd = new Label { AutoSize = true, ForeColor = Color.DarkGreen, Margin = new Padding(4, 8, 4, 0) };
                void Calc()
                {
                    double a = Db.Num(txtAmt.Text), rt = Db.Num(txtRate.Text);
                    lblUsd.Text = a > 0 && rt > 0 ? "= " + (cmbCur.SelectedIndex == 1 ? a : a / rt).ToString("#,0.##", Inv) + " $" : "";
                }
                txtAmt.TextChanged += (a, b) => Calc(); txtRate.TextChanged += (a, b) => Calc(); cmbCur.SelectedIndexChanged += (a, b) => Calc();
                void Row(string label, Control c) { tl.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(4, 10, 4, 0) }); tl.Controls.Add(c); }
                Row("التاريخ:", dt);
                Row("الأصل:", txtName);
                Row("الكمية:", txtQty);
                var amt = new FlowLayoutPanel { AutoSize = true };
                amt.Controls.Add(txtAmt); amt.Controls.Add(cmbCur); amt.Controls.Add(lblUsd);
                Row("سعر الشراء (الإجمالي):", amt);
                Row("سعر الصرف:", txtRate);
                Row("مدفوع من:", cmbPaid);
                Row("ملاحظة:", txtNote);
                var hint = new Label { AutoSize = true, MaximumSize = new Size(340, 0), ForeColor = Color.DimGray, Margin = new Padding(4, 6, 4, 0),
                    Text = noSnap ? "قبل لقطة الاستلام: كل الأصول تدخل في رأس مال الاستلام. «الصندوق» يُنقص النقد المحسوب، فاختر «موجود قبل الاستلام» لما اشتُري قديماً."
                                  : "من الصندوق: يُقسم 50/50 في الإقفال الشهري. من جيب شريك: رأس مال باسمه." };
                tl.Controls.Add(new Label()); tl.Controls.Add(hint);
                var ok = new Button { Text = "حفظ", DialogResult = DialogResult.OK, Width = 120, Height = 40 };
                tl.Controls.Add(new Label()); tl.Controls.Add(ok);
                f.Controls.Add(tl);
                f.AcceptButton = ok;
                f.Shown += (a, b) =>
                {
                    long pb = r == null ? 0 : Convert.ToInt64(Db.D(r["PaidBy"]));
                    try { cmbPaid.SelectedValue = pb; } catch { }
                    if (cmbPaid.SelectedIndex < 0) cmbPaid.SelectedIndex = 0;
                    Calc();
                };
                while (true)
                {
                    if (f.ShowDialog(this) != DialogResult.OK) return;
                    try
                    {
                        string day = dt.Value.ToString("yyyy-MM-dd", Inv);
                        string date = r != null && oldDate.StartsWith(day) ? oldDate
                                    : day == Clock.Today.ToString("yyyy-MM-dd", Inv) ? Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) : day + " 12:00:00";
                        int id = Assets.Save(r == null ? 0 : Convert.ToInt32(r["Id"]), date, txtName.Text, Db.Num(txtQty.Text), Db.Num(txtAmt.Text),
                                             cmbCur.SelectedIndex == 1 ? "USD" : "SYP", Db.Num(txtRate.Text), Convert.ToInt64(cmbPaid.SelectedValue ?? 0L), txtNote.Text.Trim());
                        Reload(id);
                        Status("✓ حُفظ الأصل.", false);
                        return;
                    }
                    catch (Exception ex) { UI.Warn(f, ex.Message); }
                }
            }
        }

        void DisposeItem()
        {
            DataRow r = Cur();
            if (r == null) { Status("اختر أصلاً.", true); return; }
            if (Convert.ToString(r["Status"]) != Assets.Active) { Status("الأصل مُباع أو مشطوب أصلاً.", true); return; }
            string a = Prompt.Ask("بيع أو شطب: " + r["Name"], "الثمن المقبوض بالليرة (يدخل الصندوق). اكتب 0 إن تلف أو رُمي:", "0");
            if (a == null) return;
            double p = Db.Num(a);
            string n = Prompt.Ask("بيع أو شطب: " + r["Name"], "السبب أو ملاحظة:", "");
            if (n == null) return;
            double value = Db.D(r["AmountUsd"]) * Db.Rate;
            double diff = p - value;
            if (!UI.Confirm(this, (p > 0 ? "بيع" : "شطب") + " «" + r["Name"] + "»؟\n\nقيمته: " + Money.F(value) + " ل.س (" + Db.D(r["AmountUsd"]).ToString("#,0.##", Inv) + " $)\n" +
                                  "الثمن: " + Money.F(p) + " ل.س\n" + (diff < 0 ? "خسارة: " : "ربح: ") + Money.F(Math.Abs(diff)) + " ل.س (تظهر في أرباح هذا الشهر)")) return;
            try
            {
                int id = Convert.ToInt32(r["Id"]);
                Assets.Dispose(id, p, n.Trim());
                Reload(id);
                Status("✓ " + (p > 0 ? "بيع" : "شُطب") + " الأصل.", false);
            }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        void UndoDispose()
        {
            DataRow r = Cur();
            if (r == null) { Status("اختر أصلاً (فعّل «إظهار المُباع والمشطوب»).", true); return; }
            if (Convert.ToString(r["Status"]) == Assets.Active) { Status("الأصل قائم أصلاً.", true); return; }
            if (!UI.Confirm(this, "التراجع عن " + Assets.StatusName(Convert.ToString(r["Status"])) + " «" + r["Name"] + "»؟ يعود الأصل لرأس المال" +
                                  (Db.D(r["DisposeSyp"]) > 0 ? "، ويخرج ثمنه من حساب الصندوق." : "."))) return;
            int id = Convert.ToInt32(r["Id"]);
            Assets.UndoDispose(id);
            Reload(id);
            Status("✓ عاد الأصل قائماً.", false);
        }

        void DeleteItem()
        {
            DataRow r = Cur();
            if (r == null) { Status("اختر أصلاً.", true); return; }
            if (!UI.Confirm(this, "حذف «" + r["Name"] + "» كأنه لم يُسجَّل؟\nللبيع أو التلف الحقيقي استعمل «بيع أو شطب». يبقى الحذف في سجل التعديلات.")) return;
            try { Assets.Delete(Convert.ToInt32(r["Id"])); Reload(); Status("حُذف.", false); }
            catch (Exception ex) { Status(ex.Message, true); }
        }
    }
}
