using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>خانتا مبلغ متجاورتان: ليرة ودولار، كل عملة لحالها.</summary>
    sealed class MoneyPair
    {
        public readonly TextBox Syp = Box(150), Usd = Box(110);
        readonly bool sypOnly;     // سيريتل كاش والوحدات: ليرة فقط، بلا خانة دولار

        static TextBox Box(int w)
        {
            var t = new TextBox { Width = w, Font = new Font("Segoe UI", 15), TextAlign = HorizontalAlignment.Center, Margin = new Padding(4, 3, 4, 3) };
            ScanField.GuardTyping(t);     // ماسح بوضع لوحة المفاتيح لا يملأ خانة مبلغ
            return t;
        }

        public MoneyPair(Action changed, bool sypOnly = false)
        {
            this.sypOnly = sypOnly;
            Syp.TextChanged += (a, b) => changed(); Usd.TextChanged += (a, b) => changed();
        }

        public double S { get { return Db.Num(Syp.Text); } }
        public double U { get { return Db.Num(Usd.Text); } }
        public bool Blank { get { return Syp.Text.Trim() == "" && Usd.Text.Trim() == ""; } }
        /// <summary>كُتبت خانة وتُركت الأخرى: يُطلب 0 صراحةً كي لا يُنسى الدولار.</summary>
        public TextBox Missing { get { return Syp.Text.Trim() == "" ? Syp : !sypOnly && Usd.Text.Trim() == "" ? Usd : null; } }
        public void Set(double s, double u) { Syp.Text = s.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture); Usd.Text = u.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture); }
    }

    /// <summary>عدّ الصندوق آخر النهار: من أين جاء المفروض، والموجود بالدرج والمحافظ والوحدات، وما يُنقل إلى الخزنة.</summary>
    public class CashCountDialog : Form
    {
        static readonly Font Bold = new Font("Segoe UI", 11, FontStyle.Bold);
        DailyCash.Plan plan;
        readonly Func<DailyCash.Plan> refresh;
        readonly TableLayoutPanel lines = new TableLayoutPanel { Dock = DockStyle.Left, Width = 520, ColumnCount = 2, AutoScroll = true, Padding = new Padding(12, 4, 12, 0) };
        readonly MoneyPair count, sham, syr, units, start, toSafe;
        readonly Label lblLeft = Out(), lblSafe = Out();
        readonly Label lblDiff = new Label { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 15, FontStyle.Bold), TextAlign = ContentAlignment.MiddleCenter };
        readonly Label lblParts = new Label { Dock = DockStyle.Bottom, Height = 26, ForeColor = Color.DimGray, TextAlign = ContentAlignment.MiddleCenter };
        readonly TextBox txtNote = new TextBox { Width = 270, Margin = new Padding(4, 4, 4, 0) };
        readonly bool allowBlank;

        /// <summary>null: أُغلق دون عدّ (بموافقة المستخدم).</summary>
        public DailyCash.Entry Result { get; private set; }
        public DailyCash.Plan Plan { get { return plan; } }

        static Label Out() { return new Label { AutoSize = true, Font = new Font("Segoe UI", 12, FontStyle.Bold), Margin = new Padding(4, 8, 4, 4) }; }

        /// <summary>refresh: يعيد حساب المفروض عند الحفظ (قد يدخل بيع والنافذة مفتوحة)؛ null في التصحيح.</summary>
        public CashCountDialog(DailyCash.Plan p, string head, string okText, bool allowBlank, Func<DailyCash.Plan> refresh)
        {
            plan = p; this.refresh = refresh; this.allowBlank = allowBlank;
            UI.Rtl(this);
            Text = p.ReplaceId != 0 && refresh == null ? "تصحيح آخر عدّ" : "عدّ الصندوق وإغلاق الوردية";
            Width = 1140; Height = Math.Min(720, Screen.PrimaryScreen.WorkingArea.Height);
            FormBorderStyle = FormBorderStyle.FixedDialog; StartPosition = FormStartPosition.CenterParent; MinimizeBox = false; MaximizeBox = false;
            lines.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
            lines.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
            count = new MoneyPair(Calc); sham = new MoneyPair(Calc); syr = new MoneyPair(Calc, true); units = new MoneyPair(Calc, true); start = new MoneyPair(Calc); toSafe = new MoneyPair(Calc);

            var entry = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoScroll = true, Padding = new Padding(12, 6, 12, 4), BackColor = Color.FromArgb(235, 242, 250) };
            entry.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            entry.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
            entry.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
            Label H(string s) { return new Label { Text = s, AutoSize = false, Dock = DockStyle.Fill, Height = 26, Font = Bold, TextAlign = ContentAlignment.MiddleCenter }; }
            entry.Controls.Add(new Label()); entry.Controls.Add(H("ليرة سورية")); entry.Controls.Add(H("دولار $"));
            void Row(string text, MoneyPair m, bool sypOnly = false)
            {
                entry.Controls.Add(new Label { Text = text, AutoSize = true, Font = Bold, Margin = new Padding(4, 10, 4, 0) });
                entry.Controls.Add(m.Syp); entry.Controls.Add(sypOnly ? new Label() : (Control)m.Usd);
            }
            Row("المعدود بالدرج الآن:", count);
            Row("رصيد شام كاش:", sham);
            if (Money.Zero(p.BaseShamUsd)) sham.Usd.Text = "0";     // لم يكن فيه دولار آخر مرة
            Row("رصيد سيريتل كاش:", syr, true);
            if (p.HasUnits) Row("وحدات (قيمتها بسعر الشراء):", units, true);
            if (p.UnitsLocked) units.Syp.Enabled = false;
            if (p.First) { Row("الموجود بالخزنة من قبل (أول مرة فقط):", start); start.Set(0, 0); }
            Row("تنقل من الدرج إلى الخزنة:", toSafe); toSafe.Set(0, 0);
            void Wide(string text, Control c)
            {
                entry.Controls.Add(new Label { Text = text, AutoSize = true, Margin = new Padding(4, 8, 4, 0) });
                entry.Controls.Add(c); entry.SetColumnSpan(c, 2);
            }
            Wide("يبقى بالدرج للصباح:", lblLeft);
            Wide("بالخزنة بعد النقل:", lblSafe);
            Wide("ملاحظة (اختياري):", txtNote);

            var res = new Panel { Dock = DockStyle.Bottom, Height = 76 };
            res.Controls.Add(lblDiff); res.Controls.Add(lblParts);
            var ok = new Button { Text = okText, Dock = DockStyle.Bottom, Height = 48, Font = new Font("Segoe UI", 12, FontStyle.Bold), BackColor = Color.FromArgb(200, 230, 200) };
            ok.Click += (a, b) => Save();
            var cancel = new Button { Text = "إلغاء", Dock = DockStyle.Bottom, Height = 38, DialogResult = DialogResult.Cancel };
            var lblHead = new Label { Dock = DockStyle.Top, Height = 58, Padding = new Padding(14, 8, 14, 0), Text = head };
            Controls.Add(entry); Controls.Add(lines); Controls.Add(lblHead); Controls.Add(res); Controls.Add(ok); Controls.Add(cancel);
            AcceptButton = ok; CancelButton = cancel;
            if (p.Prefill != null)
            {
                var e = p.Prefill;
                count.Set(e.CountSyp, e.CountUsd); sham.Set(e.ShamSyp, e.ShamUsd); syr.Set(e.SyrSyp, 0); units.Set(e.Units, 0); toSafe.Set(e.ToSafeSyp, e.ToSafeUsd); if (p.First) start.Set(e.StartSyp, e.StartUsd);
                txtNote.Text = e.Note;
            }
            foreach (var m in new[] { sham, start, toSafe })
                foreach (var t in new[] { m.Syp, m.Usd }) t.Enter += (a, b) => BeginInvoke(new Action(t.SelectAll));     // الصفر يُستبدل بأول رقم
            Shown += (a, b) => { count.Syp.Focus(); count.Syp.SelectAll(); };
            FillLines();
            Calc();
        }

        DailyCash.Entry Read()
        {
            return new DailyCash.Entry
            {
                CountSyp = count.S, CountUsd = count.U, ToSafeSyp = toSafe.S, ToSafeUsd = toSafe.U,
                StartSyp = plan.First ? start.S : 0, StartUsd = plan.First ? start.U : 0, Note = txtNote.Text.Trim(),
                ShamSyp = sham.S, ShamUsd = sham.U, SyrSyp = syr.S, Units = plan.HasUnits ? units.S : 0
            };
        }

        /// <summary>أول خانة ناقصة، أو null. (0 يُكتب صراحةً كي لا يُنسى شيء)</summary>
        TextBox MissingBox()
        {
            foreach (var m in new[] { count, sham, syr, plan.HasUnits ? units : null, plan.First ? start : null, toSafe })
                if (m != null && m.Missing != null) return m.Missing;
            return null;
        }

        /// <summary>لم يُكتب شيء من الموجود: إغلاق بلا عدّ.</summary>
        bool NothingTyped { get { return count.Blank && sham.Syp.Text.Trim() == "" && syr.Syp.Text.Trim() == "" && (!plan.HasUnits || units.Syp.Text.Trim() == ""); } }

        void FillLines()
        {
            lines.SuspendLayout();
            lines.Controls.Clear(); lines.RowStyles.Clear();
            void L(string k, string v, bool bold = false)
            {
                var f = bold ? new Font("Segoe UI", 12, FontStyle.Bold) : new Font("Segoe UI", 11);
                lines.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                lines.Controls.Add(new Label { Text = k, AutoSize = true, Font = f, Margin = new Padding(2, 3, 2, 2) });
                lines.Controls.Add(new Label { Text = v, AutoSize = true, Font = f, Margin = new Padding(2, 3, 2, 2) });
            }
            void Opt(string plus, string minus, double v) { if (!Money.Zero(v)) L(v > 0 ? "+ " + plus : "− " + minus, Money.F(Math.Abs(v))); }
            var p = plan; var w = p.Flow;
            if (p.HasBase)
            {
                L((p.BaseKind == "snapshot" ? "النقد عند لقطة رأس المال " : p.BaseKind == "morning" ? "بالدرج عند افتتاح " : "بقي بالدرج بعد عدّ ") + ValueGoods.When(p.BaseAt), DailyCash.Fmt(p.BaseSyp, p.BaseUsd));
                if (p.BaseShamSyp != 0 || p.BaseShamUsd != 0) L("+ شام كاش عند آخر عدّ", p.BaseShamUsd == 0 ? Money.F(p.BaseShamSyp) : DailyCash.Fmt(p.BaseShamSyp, p.BaseShamUsd));
                if (p.BaseSyrSyp != 0) L("+ سيريتل كاش عند آخر عدّ", Money.F(p.BaseSyrSyp));
            }
            else L("لا توجد نقطة بداية: هذا العدّ هو البداية، والمقارنة من بعده", "");
            L("المبيعات " + Money.F(w.Sales) + "، منها دَين " + Money.F(w.Debt), "");
            L("+ المقبوض من المبيعات", Money.F(w.Paid));
            L("+ دفعات الزبائن عن ديونهم", Money.F(w.CustPay));
            L("− المشتريات ودفعات الموردين", Money.F(w.Purchases + w.SupPay));
            L("− المصاريف", Money.F(w.Expenses));
            Opt("مرتجعات نقدية", "مرتجعات نقدية", Money.R(w.RefundIn - w.RefundOut));
            Opt("إيداع الشركاء", "سحب الشركاء", w.Partners);
            Opt("ثمن أصول بيعت", "شراء أصول ثابتة", w.Assets);
            Opt("جاء من الخزنة خلال النهار", "نُقل إلى الخزنة خلال النهار", p.Moved);
            Opt("ارتفاع سعر الدولار الموجود (" + Num(p.BaseRate) + " ← " + Num(p.Rate) + ")", "نزول سعر الدولار الموجود (" + Num(p.BaseRate) + " ← " + Num(p.Rate) + ")", p.Fx);
            if (p.HasBase && p.HasUnits)
            {
                L("المصاري المفروضة", Money.F(p.ExpectedMoney()));
                L("+ الوحدات: كانت " + Money.F(p.BaseUnits) + (p.UnitsIn != 0 ? "، عُبّئ " + Money.F(p.UnitsIn) : "") + "، انباع بكلفة " + Money.F(p.UnitsOut), p.ExpectedUnits < 0 ? "− " + Money.F(-p.ExpectedUnits) : Money.F(p.ExpectedUnits));
            }
            if (p.HasBase) L("= المفروض كله، بالليرة", Money.F(p.Expected()), true);
            lines.ResumeLayout();
        }

        static string Num(double v) { return v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture); }

        void Calc()
        {
            if (toSafe == null) return;
            var e = Read();
            lblLeft.Text = count.Blank ? "—" : DailyCash.Fmt(e.CountSyp - e.ToSafeSyp, e.CountUsd - e.ToSafeUsd);
            lblSafe.Text = DailyCash.Fmt(plan.SafeSyp + e.StartSyp + e.ToSafeSyp, plan.SafeUsd + e.StartUsd + e.ToSafeUsd);
            lblParts.Text = "";
            bool missing = MissingBox() != null;
            string err = count.Blank ? "" : DailyCash.Check(plan, e);
            if (missing && err == "") { lblDiff.Text = NothingTyped ? "عدّ الليرة لحال والدولار لحال، واكتب كل الخانات" : "كمّل باقي الخانات (0 إن لم يوجد)"; lblDiff.ForeColor = Color.Firebrick; }
            else if (err != "") { lblDiff.Text = err.Split('\n')[0]; lblDiff.ForeColor = Color.Firebrick; }
            else if (!plan.HasBase) { lblDiff.Text = "نقطة البداية: " + Money.F(plan.Counted(e)) + " ل.س"; lblDiff.ForeColor = Color.DarkGreen; }
            else
            {
                double d = plan.Diff(e);
                lblDiff.Text = Math.Abs(d) < 0.5 ? "✔ الصندوق مطابق" : DailyCash.DiffText(d);
                lblDiff.ForeColor = Math.Abs(d) < 0.5 ? Color.DarkGreen : d > 0 ? Color.DarkOrange : Color.Firebrick;
                lblParts.Text = Parts(e);
            }
        }

        /// <summary>الفرق مفصّلاً حين لا يكفي المجموع: المصاري لحال والوحدات لحال، والتحويل بينهما إن وُجد.</summary>
        string Parts(DailyCash.Entry e)
        {
            double m = plan.DiffMoney(e), u = plan.DiffUnits(e), c = plan.Converted(e);
            if (Money.Zero(u)) return "";
            return "المصاري: " + DailyCash.DiffText(m) + "   |   الوحدات: " + DailyCash.DiffText(u) +
                   (Math.Abs(c) < 0.5 ? "" : c > 0 ? "   (تعبئة وحدات بلا فاتورة: " + Money.F(c) + "، محسوبة)" : "   (وحدات صارت مصاري: " + Money.F(-c) + "، محسوبة)");
        }

        void Save()
        {
            if (NothingTyped)
            {
                if (!allowBlank) { UI.Warn(this, "اكتب المعدود بالليرة وبالدولار (ولو 0)."); count.Syp.Focus(); return; }
                // عدّ الصندوق غير إجباري (قرار الشركاء)، لكن تنبيه قوي
                if (MessageBox.Show(this, "⚠ لم تعدّ الصندوق.\n\nبدون العدّ لا يُعرف إن كان فيه نقص أو زيادة، ولا يظهر مبلغ الصباح. حركة اليوم تُضاف إلى حساب العدّ القادم.\n\n" +
                                          "هل تريد الإغلاق بدون عدّ؟ (اختر «لا» للرجوع وكتابة المبلغ)", "الصندوق لم يُعَدّ",
                                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) != DialogResult.Yes) { count.Syp.Focus(); return; }
                Result = null;
                DialogResult = DialogResult.OK;
                return;
            }
            TextBox box = MissingBox();
            if (box != null)
            {
                UI.Warn(this, box == sham.Syp ? "اكتب رصيد شام كاش (0 إن لم يوجد)." : box == syr.Syp ? "اكتب رصيد سيريتل كاش (0 إن لم يوجد)." : box == units.Syp ? "اكتب قيمة الوحدات (0 إن لم توجد)." :
                              box == count.Usd || box == sham.Usd || box == start.Usd || box == toSafe.Usd ? "اكتب الدولار أيضاً (0 إن لم يوجد)." : "اكتب الليرة أيضاً (0 إن لم توجد).");
                box.Focus();
                return;
            }
            var e = Read();
            string err = DailyCash.Check(plan, e);
            if (err != "") { UI.Warn(this, err); return; }
            if (refresh != null)
            {
                var now = refresh();
                if (now.Expected() != plan.Expected())
                {
                    plan = now; FillLines(); Calc();
                    UI.Warn(this, "تغيّرت حركة الصندوق والنافذة مفتوحة (بيع أو دفعة). حُدّثت الأرقام: راجع الفرق ثم اضغط الزر من جديد.");
                    return;
                }
            }
            double d = plan.Diff(e);
            if (plan.HasBase && Math.Abs(d) >= 0.5 && !UI.Confirm(this, "يوجد " + DailyCash.DiffText(d) + " عن المفروض." + (Parts(e) == "" ? "" : "\n" + Parts(e)) + "\n\n" + DailyCash.Describe(plan, e).Replace("، ", "\n") + "\n\nهل المبالغ المكتوبة صحيحة؟")) { count.Syp.Focus(); return; }
            Result = e;
            DialogResult = DialogResult.OK;
        }
    }

    /// <summary>نافذة مبلغ واحد بعملتيه: افتتاح الصباح، النقل بين الدرج والخزنة، وعدّ الخزنة.</summary>
    public class CashPairDialog : Form
    {
        readonly MoneyPair pair;
        readonly TextBox txtNote = new TextBox { Width = 330 };
        readonly RadioButton rbA, rbB;
        readonly Label lblInfo = new Label { AutoSize = true, MaximumSize = new Size(470, 0), Margin = new Padding(4, 10, 4, 4), Font = new Font("Segoe UI", 12, FontStyle.Bold) };

        /// <summary>options: خياران للاتجاه (أو null). info: نص يتغيّر مع الكتابة ولونه. save: يرمي خطأ لعرضه وإبقاء النافذة.</summary>
        CashPairDialog(string title, string intro, string okText, string cancelText, double? s, double? u, string[] options, bool note,
                       Func<double, double, KeyValuePair<string, Color>> info, Action<double, double, bool, string> save)
        {
            UI.Rtl(this);
            Text = title;
            Width = 540; Height = 330 + 24 * intro.Split('\n').Length + (options != null ? 70 : 0) + (note ? 60 : 0);
            FormBorderStyle = FormBorderStyle.FixedDialog; StartPosition = FormStartPosition.CenterParent; MinimizeBox = false; MaximizeBox = false;
            void Calc()
            {
                if (pair == null || info == null) return;
                var r = info(pair.S, pair.U);
                lblInfo.Text = pair.Blank ? "" : r.Key; lblInfo.ForeColor = r.Value;
            }
            pair = new MoneyPair(Calc);
            var fl = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14) };
            fl.Controls.Add(new Label { Text = intro, AutoSize = true, MaximumSize = new Size(490, 0), Font = new Font("Segoe UI", 12), Margin = new Padding(4, 0, 4, 8) });
            if (options != null)
            {
                rbA = new RadioButton { Text = options[0], AutoSize = true, Checked = true, Font = new Font("Segoe UI", 12, FontStyle.Bold) };
                rbB = new RadioButton { Text = options[1], AutoSize = true, Font = new Font("Segoe UI", 12, FontStyle.Bold) };
                fl.Controls.Add(rbA); fl.Controls.Add(rbB);
            }
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            row.Controls.Add(UI.Lbl("ليرة:")); row.Controls.Add(pair.Syp); row.Controls.Add(UI.Lbl("دولار:")); row.Controls.Add(pair.Usd);
            fl.Controls.Add(row);
            fl.Controls.Add(lblInfo);
            if (note) { fl.Controls.Add(new Label { Text = "ملاحظة (اختياري):", AutoSize = true, Margin = new Padding(4, 6, 4, 0) }); fl.Controls.Add(txtNote); }
            var ok = new Button { Text = okText, Dock = DockStyle.Bottom, Height = 46, Font = new Font("Segoe UI", 12, FontStyle.Bold), BackColor = Color.FromArgb(200, 230, 200) };
            ok.Click += (a, b) =>
            {
                if (pair.Missing != null) { UI.Warn(this, "اكتب الليرة والدولار (0 إن لم يوجد)."); pair.Missing.Focus(); return; }
                try { save(pair.S, pair.U, rbB != null && rbB.Checked, txtNote.Text.Trim()); DialogResult = DialogResult.OK; }
                catch (Exception ex) { UI.Warn(this, ex.Message); }
            };
            var cancel = new Button { Text = cancelText, Dock = DockStyle.Bottom, Height = 38, DialogResult = DialogResult.Cancel };
            Controls.Add(fl); Controls.Add(ok); Controls.Add(cancel);
            AcceptButton = ok; CancelButton = cancel;
            if (s.HasValue) pair.Set(s.Value, u ?? 0);
            foreach (var t in new[] { pair.Syp, pair.Usd }) t.Enter += (a, b) => BeginInvoke(new Action(t.SelectAll));
            Shown += (a, b) => pair.Syp.Focus();
            Calc();
        }

        /// <summary>الصباح: هذا ما يجب أن يكون بالدرج، تأكيد أو كتابة الموجود فعلاً.</summary>
        internal static CashPairDialog Opening()
        {
            DataRow d = DailyCash.Last();
            double s = Db.D(d["LeftSyp"]), u = Db.D(d["LeftUsd"]), rate = Db.Rate;
            DailyCash.Safe(out double ss, out double su);
            string wallets = DailyCash.Wallets(d);
            return new CashPairDialog("افتتاح الصندوق",
                "صباح الخير" + (Session.User != null ? " " + Session.User.Name : "") + ".\nتركت بالدرج عند عدّ " + ValueGoods.When(Convert.ToString(d["At"])) + ":\n" + DailyCash.Fmt(s, u) + "\n" +
                "وبالخزنة: " + DailyCash.Fmt(ss, su) + "\n" + (wallets == "" ? "" : wallets + "\n") + "\nعدّ الدرج: إن كان المبلغ مختلفاً اكتب الموجود فعلاً.",
                "تأكيد الافتتاح", "لاحقاً", s, u, null, false,
                (a, b) =>
                {
                    double diff = Money.R(a - s + (b - u) * rate);
                    var parts = new List<string>();
                    if (!Money.Zero(a - s)) parts.Add(DailyCash.DiffText(Money.R(a - s)));
                    if (!Money.Zero(b - u)) parts.Add((b > u ? "زيادة " : "نقص ") + ValueGoods.M(Math.Abs(b - u), "USD"));
                    return new KeyValuePair<string, Color>(parts.Count == 0 ? "✔ مطابق" : string.Join(" و ", parts), parts.Count == 0 ? Color.DarkGreen : diff < 0 ? Color.Firebrick : Color.DarkOrange);
                },
                (a, b, x, n) => DailyCash.SaveOpening(a, b));
        }

        internal static CashPairDialog TransferDialog()
        {
            DailyCash.Safe(out double ss, out double su);
            return new CashPairDialog("نقل بين الدرج والخزنة",
                "بالخزنة الآن: " + DailyCash.Fmt(ss, su) + "\nإن دفعت فاتورة من مال الخزنة: انقل المبلغ من الخزنة إلى الدرج،\nوسجّل الفاتورة كالمعتاد.",
                "تسجيل النقل", "إلغاء", null, null, new[] { "من الخزنة إلى الدرج", "من الدرج إلى الخزنة" }, true, null,
                (a, b, toSafe, n) => DailyCash.Transfer(!toSafe, a, b, n));
        }

        internal static CashPairDialog SafeCount()
        {
            DailyCash.Safe(out double ss, out double su);
            return new CashPairDialog("عدّ الخزنة", "المسجّل بالخزنة: " + DailyCash.Fmt(ss, su) + "\nاكتب الموجود فيها فعلاً:", "حفظ", "إلغاء", null, null, null, true,
                (a, b) =>
                {
                    var parts = new List<string>();
                    if (!Money.Zero(a - ss)) parts.Add(DailyCash.DiffText(Money.R(a - ss)));
                    if (!Money.Zero(b - su)) parts.Add((b > su ? "زيادة " : "نقص ") + ValueGoods.M(Math.Abs(b - su), "USD"));
                    return new KeyValuePair<string, Color>(parts.Count == 0 ? "✔ مطابق" : string.Join(" و ", parts), parts.Count == 0 ? Color.DarkGreen : Color.Firebrick);
                },
                (a, b, x, n) => DailyCash.CountSafe(a, b, n, out _, out _));
        }
    }

    /// <summary>شاشة الصندوق اليومي: الآن بالدرج والخزنة، وجدول الأيام، وحركات الخزنة.</summary>
    public class DailyCashForm : Form
    {
        readonly DataGridView grid = new DataGridView(), gridS = new DataGridView();
        readonly Label lblNow = new Label { Dock = DockStyle.Top, Height = 78, Padding = new Padding(12, 8, 12, 0), Font = new Font("Segoe UI", 13, FontStyle.Bold), BackColor = Color.FromArgb(221, 235, 247) };
        readonly Label lblStatus = new Label { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(8, 9, 8, 0), Font = new Font("Segoe UI", 11, FontStyle.Bold) };
        readonly bool canEdit = Session.Can(Perm.Staff);

        public DailyCashForm()
        {
            UI.Rtl(this);
            Text = "الصندوق اليومي";
            WindowState = FormWindowState.Maximized;
            foreach (var g in new[] { grid, gridS })
            {
                UI.SetupGrid(g, true);
                g.AllowUserToAddRows = false; g.MultiSelect = false; g.SelectionMode = DataGridViewSelectionMode.FullRowSelect; g.AutoGenerateColumns = false;
                g.Font = new Font("Segoe UI", 11);
                g.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
                g.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
                g.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            }
            grid.ColumnHeadersHeight = 62;
            // 18 عموداً: خط أصغر وارتفاع على قدر المحتوى (الدولار سطر تحت الليرة)
            grid.Font = new Font("Segoe UI", 10);
            grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            grid.DefaultCellStyle.Padding = new Padding(1, 8, 1, 8);
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCells;
            string m = Money.Format, signed = "\u200E+#,0.##;\u200E−#,0.##;0";     // العلامة تُبقي الإشارة قبل الرقم في الجدول العربي
            LossUi.Col(grid, "To", "وقت العدّ", 9);     // بداية كل يوم = السطر الذي تحته (وفي Excel العمودان)
            LossUi.Col(grid, "Opening", "البداية", 9, m);
            LossUi.Col(grid, "Sales", "المبيعات", 8, m);
            LossUi.Col(grid, "Debt", "منها دَين", 7, m);
            LossUi.Col(grid, "CustPay", "دفعات\nالزبائن", 8, m);
            LossUi.Col(grid, "Out", "مشتريات\nوموردون", 9, m);
            LossUi.Col(grid, "Exp", "مصاريف", 8, m);
            LossUi.Col(grid, "Other", "غير ذلك", 7, signed);
            LossUi.Col(grid, "Safe", "من/إلى\nالخزنة", 9, signed);
            LossUi.Col(grid, "Units0", "حركة\nالوحدات", 8, signed);
            LossUi.Col(grid, "Expected", "المفروض", 9, m);
            LossUi.Col(grid, "CountSyp", "الدرج", 9, m);
            LossUi.Col(grid, "ShamSyp", "شام\nكاش", 9, m);
            LossUi.Col(grid, "SyrSyp", "سيريتل\nكاش", 8, m);
            LossUi.Col(grid, "Units", "وحدات", 8, m);
            LossUi.Col(grid, "Diff", "الفرق", 11);
            LossUi.Col(grid, "ToSafe", "نُقل\nللخزنة", 9);
            LossUi.Col(grid, "Morning", "الصباح", 9);
            grid.Columns["ToSafe"].DefaultCellStyle.WrapMode = grid.Columns["CountSyp"].DefaultCellStyle.WrapMode = grid.Columns["ShamSyp"].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            grid.CellFormatting += (a, e) =>
            {
                if (e.RowIndex < 0) return;
                var r = (grid.Rows[e.RowIndex].DataBoundItem as DataRowView)?.Row;
                if (r == null) return;
                if (Convert.ToInt64(r["Id"]) == 0) e.CellStyle.BackColor = Color.LightYellow;
                string col = grid.Columns[e.ColumnIndex].Name;
                if (col == "To" && e.Value is string at && at.Length == 16)
                {
                    e.Value = "\u200E" + at.Substring(8, 2) + "/" + at.Substring(5, 2) + " " + at.Substring(11);     // 26/12 22:21 (التاريخ الكامل في تصدير Excel)
                    e.FormattingApplied = true;
                    return;
                }
                if (col == "ShamSyp" || col == "CountSyp")
                {
                    double usd = Db.D(r[col == "ShamSyp" ? "ShamUsd" : "CountUsd"]);
                    if (usd != 0) { e.Value = Money.F(Db.D(r[col])) + "\n" + ValueGoods.M(usd, "USD"); e.FormattingApplied = true; }
                    return;
                }
                if (col != "Diff" || r["Diff"] is DBNull) return;
                double d = Db.D(r["Diff"]);
                e.Value = Math.Abs(d) < 0.5 ? "✔ مطابق" : (d > 0 ? "زيادة " : "نقص ") + Money.F(Math.Abs(d));
                e.CellStyle.ForeColor = Math.Abs(d) < 0.5 ? Color.DarkGreen : d > 0 ? Color.DarkOrange : Color.Firebrick;
                e.CellStyle.Font = new Font("Segoe UI", 10, FontStyle.Bold);
                e.FormattingApplied = true;
            };
            LossUi.Col(gridS, "At", "الوقت", 14);
            LossUi.Col(gridS, "Kind", "الحركة", 14);
            LossUi.Col(gridS, "Syp", "ليرة", 11, m);
            LossUi.Col(gridS, "Usd", "دولار", 9, m);
            LossUi.Col(gridS, "BalSyp", "الرصيد بعدها ل.س", 13, m);
            LossUi.Col(gridS, "BalUsd", "الرصيد بعدها $", 11, m);
            LossUi.Col(gridS, "Note", "ملاحظة", 20);
            LossUi.Col(gridS, "User", "المستخدم", 10);

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            LossUi.Btn(bar, "افتتاح الصباح...", Opening, Color.FromArgb(200, 230, 200)).Enabled = canEdit;
            LossUi.Btn(bar, "نقل بين الدرج والخزنة...", () => Ask(CashPairDialog.TransferDialog(), "سُجّل النقل."), Color.FromArgb(214, 238, 214)).Enabled = canEdit;
            LossUi.Btn(bar, "عدّ الخزنة...", () => Ask(CashPairDialog.SafeCount(), "حُفظ عدّ الخزنة.")).Enabled = canEdit;
            LossUi.Btn(bar, "تصحيح آخر عدّ...", Correct, Color.FromArgb(250, 236, 205)).Enabled = canEdit;
            LossUi.Btn(bar, "تصدير Excel", Export);

            var note = new Label
            {
                Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(8, 6, 8, 0), ForeColor = Color.DimGray,
                Text = "آخر النهار: زر «إغلاق الوردية» في الشاشة الرئيسية يطلب الموجود بالدرج وشام كاش وسيريتل كاش والوحدات، وما تنقله إلى الخزنة. الصباح: يسألك البرنامج عن المتروك بالدرج.\n" +
                       "المفروض = البداية + (المبيعات − الدين) + دفعات الزبائن − المشتريات − المصاريف ± غير ذلك (مرتجعات، شركاء، سعر الدولار) ± الخزنة ± الوحدات (تعبئة − كلفة ما بيع). كله بالليرة."
            };
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 230 };
            bottom.Controls.Add(gridS);
            bottom.Controls.Add(new Label { Dock = DockStyle.Top, Height = 32, Padding = new Padding(8, 6, 8, 0), Text = "حركات الخزنة", Font = new Font("Segoe UI", 11.5f, FontStyle.Bold), BackColor = Color.FromArgb(250, 246, 225) });
            Controls.Add(grid); Controls.Add(bottom); Controls.Add(note); Controls.Add(lblStatus); Controls.Add(lblNow); Controls.Add(bar);
            Reload();
            if (!canEdit) Status("للعرض فقط.", true);
        }

        void Status(string msg, bool error) { lblStatus.ForeColor = error ? Color.Firebrick : Color.DarkGreen; lblStatus.Text = msg; }

        void Reload()
        {
            var p = DailyCash.Prepare();
            double all = p.Expected() + p.SafeSyp + p.SafeUsd * p.Rate;
            lblNow.Text = (p.HasBase ? (p.First ? "المفروض الآن (الدرج والخزنة والمحافظ): " : "المفروض الآن (الدرج وشام كاش وسيريتل كاش): ") + Money.F(p.ExpectedMoney()) + " ل.س (الدولار بسعر " + p.Rate.ToString("0.##") + ")" +
                             (p.HasUnits ? "   |   وحدات: " + (p.ExpectedUnits < 0 ? "ناقصة " : "") + Money.F(Math.Abs(p.ExpectedUnits)) + " ل.س" : "") : "لم يُعدّ الصندوق بعد") + "\n" +
                          (p.First ? "الخزنة: تُكتب عند أول عدّ مع إغلاق الوردية" : "المسجّل بالخزنة: " + DailyCash.Fmt(p.SafeSyp, p.SafeUsd) + (p.HasBase ? "   |   الكل معاً: " + Money.F(all) + " ل.س" : ""));
            grid.DataSource = DailyCash.Days(true);
            gridS.DataSource = DailyCash.SafeHistory();
            grid.ClearSelection(); gridS.ClearSelection();
        }

        void Ask(CashPairDialog f, string done)
        {
            using (f) if (f.ShowDialog(this) != DialogResult.OK) return;
            Reload();
            Status("✓ " + done, false);
        }

        void Opening()
        {
            string block = DailyCash.OpeningBlock();
            if (block != "") { Status(block, true); return; }
            Ask(CashPairDialog.Opening(), "تأكّد افتتاح الصندوق.");
        }

        void Correct()
        {
            try
            {
                var p = DailyCash.ForCorrection();
                using (var f = new CashCountDialog(p, "تصحيح عدّ " + ValueGoods.When(p.At) + ": غيّر ما كُتب خطأً فقط.\nالمفروض كما كان لحظة العدّ، والعدّ القديم يبقى في سجل التعديلات.", "حفظ التصحيح", false, null))
                {
                    if (f.ShowDialog(this) != DialogResult.OK) return;
                    DailyCash.Save(p, f.Result);
                    DailyCash.SyncShift(p.Machine, p.ShiftStart);
                }
                Reload();
                Status("✓ صُحّح العدّ.", false);
            }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        void Export()
        {
            var t = DailyCash.Days(false);
            t.PrimaryKey = new DataColumn[0];
            t.Columns.Remove("Id");
            string[] ar = { "من", "إلى", "البداية", "المبيعات", "منها دين", "دفعات الزبائن", "مشتريات وموردون", "مصاريف", "غير ذلك", "مع الخزنة", "حركة الوحدات", "المفروض", "الدرج ل.س", "الدرج $", "شام كاش ل.س", "شام كاش $", "سيريتل كاش", "وحدات", "الفرق", "نُقل للخزنة", "الصباح", "ملاحظة" };
            for (int i = 0; i < ar.Length; i++) t.Columns[i].ColumnName = ar[i];
            var s = DailyCash.SafeHistory();
            string[] sr = { "الوقت", "الحركة", "ليرة", "دولار", "الرصيد ل.س", "الرصيد $", "ملاحظة", "المستخدم" };
            for (int i = 0; i < sr.Length; i++) s.Columns[i].ColumnName = sr[i];
            ExcelExport.Save(this, "الصندوق_اليومي", new ExcelSheet { Name = "الأيام", Table = t, Title = "الصندوق اليومي" }, new ExcelSheet { Name = "الخزنة", Table = s });
        }
    }
}
