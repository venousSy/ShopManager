using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// تقارير الأداء: مبيعات كل مستخدم وعدد زبائنه (= فواتيره)، وأوقات الذروة في المحل،
    /// ليوم عمل أو أسبوع (الأحد ← السبت) أو شهر أو فترة محددة. للقراءة فقط، تُحسب من البيانات الحالية.
    /// التنسيق كله في CellFormatting/CellPainting: أنماط الأسطر تضيع عندما يُعاد ربط جدول في تبويب لم يظهر بعد.
    /// </summary>
    public class PerformanceForm : Form
    {
        static readonly Font Bold = new Font("Segoe UI", 12, FontStyle.Bold);
        static readonly Color HeadBack = Color.FromArgb(221, 235, 247);
        static readonly Color PeakBack = Color.FromArgb(255, 236, 179);
        static readonly Color NoteBack = Color.FromArgb(255, 248, 225);
        static readonly Color BarColor = Color.FromArgb(91, 141, 214);
        static readonly Color BarPeak = Color.FromArgb(230, 145, 30);
        static readonly Color Up = Color.FromArgb(0, 128, 60);
        static readonly Color Down = Color.FromArgb(200, 40, 40);
        static readonly Color BestBack = Color.FromArgb(220, 245, 225);
        static readonly Color WorstBack = Color.FromArgb(252, 225, 225);
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        readonly ComboBox cmbKind = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210, Margin = new Padding(4, 10, 4, 0) };
        readonly DateTimePicker dtFrom = new DateTimePicker { Format = DateTimePickerFormat.Short, Width = 150, Margin = new Padding(4, 10, 4, 0) };
        readonly DateTimePicker dtTo = new DateTimePicker { Format = DateTimePickerFormat.Short, Width = 150, Margin = new Padding(4, 10, 4, 0) };
        readonly Label lblFrom = UI.Lbl("التاريخ:"), lblTo = UI.Lbl("إلى:");
        readonly Label lblTitle = new Label(), lblBounds = new Label();
        readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill, RightToLeftLayout = true, Font = new Font("Segoe UI", 11) };
        readonly TabPage pgUsers, pgHours, pgHeat, pgDays, pgItems, pgCompare;
        readonly DataGridView gUsers = new DataGridView(), gMoney = new DataGridView(), gHours = new DataGridView(), gHeat = new DataGridView(),
                              gDays = new DataGridView(), gTopAmount = new DataGridView(), gTopQty = new DataGridView(), gCompare = new DataGridView();
        readonly Label noteUsers = new Label(), notePeak = new Label(), noteHeat = new Label(), noteDays = new Label(), noteItems = new Label(), noteCompare = new Label();
        readonly Label capMoney = new Label(), capCompare = new Label();
        readonly bool profits = Session.Can(Perm.Profits);

        PerfPeriod period;
        PerfReport rep;
        bool loading;
        HashSet<int> peakHours = new HashSet<int>();
        HashSet<int> peakCells = new HashSet<int>();   // يوم×24+ساعة
        long maxHour, maxHeat;

        public PerformanceForm()
        {
            UI.Rtl(this);
            Text = "تقارير الأداء";
            WindowState = FormWindowState.Maximized;

            // ---- شريط الاختيار ----
            // AutoSize: إن ضاقت الشاشة ونزلت الأزرار لسطر ثانٍ يكبر الشريط بدل أن يخفيها
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, MinimumSize = new Size(0, 62), Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            cmbKind.Items.AddRange(new object[] { "يوم عمل", "أسبوع (الأحد ← السبت)", "شهر", "فترة محددة" });
            bar.Controls.Add(UI.Lbl("التقرير:")); bar.Controls.Add(cmbKind);
            bar.Controls.Add(lblFrom); bar.Controls.Add(dtFrom);
            bar.Controls.Add(lblTo); bar.Controls.Add(dtTo);
            bar.Controls.Add(Btn("السابق", () => Step(-1)));
            bar.Controls.Add(Btn("التالي", () => Step(1)));
            bar.Controls.Add(Btn("الحالي", GoNow));
            bar.Controls.Add(Btn("تحديث", Reload));
            bar.Controls.Add(new Label { Width = 18 });
            bar.Controls.Add(Btn("طباعة", () => Output(() => PerfOutput.Print(this, rep, false))));
            bar.Controls.Add(Btn("معاينة الطباعة", () => Output(() => PerfOutput.Print(this, rep, true))));
            bar.Controls.Add(Btn("واتساب", () => Output(() => PerfOutput.SendWhatsApp(this, rep))));
            bar.Controls.Add(Btn("Excel", () => Output(() => PerfOutput.SaveExcel(this, rep))));

            // ---- العنوان: الفترة والمجموع، وتحته حدود الوقت بالضبط ----
            lblTitle.Dock = DockStyle.Top; lblTitle.Height = 44; lblTitle.Padding = new Padding(14, 8, 14, 0);
            lblTitle.Font = new Font("Segoe UI", 14, FontStyle.Bold); lblTitle.BackColor = HeadBack;
            lblBounds.Dock = DockStyle.Top; lblBounds.Height = 30; lblBounds.Padding = new Padding(14, 2, 14, 0);
            lblBounds.ForeColor = Color.DimGray; lblBounds.BackColor = HeadBack;

            foreach (var g in new[] { gUsers, gMoney, gHours, gHeat, gDays, gTopAmount, gTopQty, gCompare }) UI.SetupGrid(g, true);

            // المستخدمون: جدول الأداء فوق، وجدول المال تحته
            gUsers.Dock = DockStyle.Top;
            gUsers.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
            gUsers.ColumnHeadersHeight = gUsers.ColumnHeadersDefaultCellStyle.Font.Height * 2 + 22;
            Caption(capMoney, "المال: النقدي والدين ودفعات الزبائن والخصومات والهدايا والمرتجعات");
            var usersBox = new Panel { Dock = DockStyle.Fill };
            usersBox.Controls.Add(gMoney);      // يملأ الباقي
            usersBox.Controls.Add(capMoney);    // تحت جدول الأداء
            usersBox.Controls.Add(gUsers);      // في الأعلى (آخر ما يُضاف يُرصف أولاً)
            pgUsers = Page("المستخدمون", usersBox, noteUsers, 66);

            pgHours = Page("الذروة: كل ساعة", gHours, notePeak, 70);
            pgHeat = Page("الذروة: أيام × ساعات", gHeat, noteHeat, 70);
            notePeak.Dock = DockStyle.Top; notePeak.Font = Bold; notePeak.BackColor = NoteBack;
            noteHeat.Dock = DockStyle.Top; noteHeat.Font = Bold; noteHeat.BackColor = NoteBack;
            gHeat.Font = new Font("Segoe UI", 11);
            gHeat.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 10, FontStyle.Bold);
            // عناوين الساعات على سطرين («11-12» ثم «ص») كي لا تُقصّ في الأعمدة الضيقة
            gHeat.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
            gHeat.ColumnHeadersHeight = gHeat.ColumnHeadersDefaultCellStyle.Font.Height * 2 + 20;

            gDays.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
            gDays.ColumnHeadersHeight = gDays.ColumnHeadersDefaultCellStyle.Font.Height * 2 + 22;
            pgDays = Page("يوماً بيوم", gDays, noteDays, 44);

            // أفضل الأصناف: بالمبلغ يميناً، وبالكمية يساراً
            var items = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, RightToLeft = RightToLeft.Yes };
            items.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            items.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            items.Controls.Add(Boxed(gTopAmount, "الأعلى بالمبلغ"), 0, 0);
            items.Controls.Add(Boxed(gTopQty, "الأعلى بالكمية"), 1, 0);
            pgItems = Page("أفضل الأصناف", items, noteItems, 44);

            Caption(capCompare, "");
            capCompare.Height = 62;
            var cmpBox = new Panel { Dock = DockStyle.Fill };
            cmpBox.Controls.Add(gCompare);
            cmpBox.Controls.Add(capCompare);
            pgCompare = Page(profits ? "المقارنة والربح" : "المقارنة", cmpBox, noteCompare, 66);

            Controls.Add(tabs);
            Controls.Add(lblBounds);
            Controls.Add(lblTitle);
            Controls.Add(bar);

            gUsers.DataBindingComplete += (a, b) => StyleUsers();
            gMoney.DataBindingComplete += (a, b) => StyleSimple(gMoney, "المستخدم", 150);
            gHours.DataBindingComplete += (a, b) => StyleHours();
            gHeat.DataBindingComplete += (a, b) => StyleHeat();
            gDays.DataBindingComplete += (a, b) => StyleDays();
            gTopAmount.DataBindingComplete += (a, b) => StyleSimple(gTopAmount, "الصنف", 260);
            gTopQty.DataBindingComplete += (a, b) => StyleSimple(gTopQty, "الصنف", 260);
            gCompare.DataBindingComplete += (a, b) => StyleSimple(gCompare, "البند", 220);
            gUsers.CellFormatting += UsersFormatting;
            gUsers.CellToolTipTextNeeded += UsersToolTip;
            gMoney.CellFormatting += (s, e) => TotalRow(gMoney, e);
            gHours.CellFormatting += HoursFormatting;
            gHours.CellPainting += HoursPainting;
            gHeat.CellFormatting += HeatFormatting;
            gHeat.CellToolTipTextNeeded += HeatToolTip;
            gDays.CellFormatting += DaysFormatting;
            gCompare.CellFormatting += CompareFormatting;
            // جداول للقراءة فقط: الخانة المحددة تلقائياً (أول خانة) لا تُلوَّن بالأزرق فوق ألوان التقرير.
            // يُضاف بعد معالجات التنسيق أعلاه كي يأخذ الألوان النهائية.
            foreach (var g in new[] { gUsers, gMoney, gHours, gDays, gTopAmount, gTopQty, gCompare })
                g.CellFormatting += (s, e) => { e.CellStyle.SelectionBackColor = e.CellStyle.BackColor; e.CellStyle.SelectionForeColor = e.CellStyle.ForeColor; };

            loading = true;
            cmbKind.SelectedIndex = 0;
            anchor = BizDay.DateOf(Clock.Now, BizDay.Cutoff);
            dtFrom.Value = anchor; dtTo.Value = anchor;
            loading = false;
            cmbKind.SelectedIndexChanged += (a, b) => { if (!loading) Reload(); };
            dtFrom.ValueChanged += (a, b) => { if (!loading) { anchor = dtFrom.Value.Date; Reload(); } };
            dtTo.ValueChanged += (a, b) => { if (!loading) Reload(); };
            Reload();
        }

        /// <summary>
        /// اليوم الذي اختاره المستخدم. يبقى كما هو عند تبديل نوع التقرير، بينما خانة التاريخ تقفز
        /// إلى أحد الأسبوع أو أول الشهر. بدونه: أسبوع 29/11 ثم «شهر» كان يفتح تشرين الثاني بدل كانون الأول.
        /// </summary>
        DateTime anchor;

        static Button Btn(string text, Action act)
        {
            var b = new Button { Text = text, AutoSize = true, Margin = new Padding(8, 8, 4, 0) };
            b.Click += (s, e) => act();
            return b;
        }

        static void Caption(Label l, string text)
        {
            l.Text = text; l.Dock = DockStyle.Top; l.Height = 34; l.Font = Bold;
            l.Padding = new Padding(10, 6, 10, 0); l.BackColor = NoteBack;
        }

        static Panel Boxed(DataGridView g, string caption)
        {
            var p = new Panel { Dock = DockStyle.Fill, Margin = new Padding(4) };
            var cap = new Label();
            Caption(cap, caption);
            p.Controls.Add(g);
            p.Controls.Add(cap);
            return p;
        }

        static TabPage Page(string title, Control content, Label note, int noteHeight)
        {
            var page = new TabPage(title) { RightToLeft = RightToLeft.Yes };
            note.Dock = DockStyle.Bottom; note.Height = noteHeight; note.Padding = new Padding(10, 6, 10, 0);
            page.Controls.Add(content);
            page.Controls.Add(note);
            return page;
        }

        PerfKind Kind { get { return (PerfKind)Math.Max(0, cmbKind.SelectedIndex); } }

        /// <summary>طباعة/واتساب/إكسل للتقرير المعروض. الخطأ يظهر كرسالة ولا يغلق الشاشة.</summary>
        void Output(Action act)
        {
            if (rep == null) return;
            Cursor = Cursors.WaitCursor;
            try { act(); }
            catch (Exception ex) { UI.Warn(this, "تعذّر إخراج التقرير: " + ex.Message); }
            finally { Cursor = Cursors.Default; }
        }

        void Step(int dir)
        {
            if (period == null) return;
            switch (Kind)
            {
                case PerfKind.Week: anchor = anchor.AddDays(7 * dir); break;
                case PerfKind.Month: anchor = anchor.AddMonths(dir); break;
                case PerfKind.Custom:
                    var p = period.Step(dir);
                    anchor = p.First;
                    loading = true; dtTo.Value = p.Last; loading = false;
                    break;
                default: anchor = anchor.AddDays(dir); break;
            }
            Reload();
        }

        void GoNow()
        {
            anchor = BizDay.DateOf(Clock.Now, BizDay.Cutoff);
            if (Kind == PerfKind.Custom) { loading = true; dtTo.Value = anchor; loading = false; }
            Reload();
        }

        void Reload()
        {
            var kind = Kind;
            period = PerfPeriod.Of(kind, anchor, BizDay.Cutoff, dtTo.Value);
            // التاريخ المعروض يقفز إلى بداية الأسبوع/الشهر، كي يكون واضحاً ما يغطيه التقرير
            loading = true;
            dtFrom.Value = period.First;
            if (kind == PerfKind.Custom) { anchor = period.First; dtTo.Value = period.Last; }
            lblFrom.Text = kind == PerfKind.Custom ? "من:" : "التاريخ:";
            lblTo.Visible = dtTo.Visible = kind == PerfKind.Custom;
            loading = false;

            Cursor = Cursors.WaitCursor;
            try { rep = Perf.Build(period); }
            finally { Cursor = Cursors.Default; }

            var t = rep.Total;
            lblTitle.Text = period.Title + (rep.InProgress ? " (لم ينتهِ بعد)" : "") +
                            "    |    الزبائن (الفواتير): " + t.Invoices.ToString("N0") + "    |    صافي المبيعات: " + t.Revenue.ToString("N0") + " ل.س";
            lblBounds.Text = (kind == PerfKind.Day ? "يوم العمل " : "الفترة ") + period.Bounds +
                             "    |    محسوب الساعة " + rep.BuiltAt.ToString("H:mm", Inv) + " من البيانات الحالية";

            // التبويبات حسب نوع الفترة، بترتيب ثابت؛ يبقى التبويب المفتوح مفتوحاً إن وُجد
            bool multi = kind != PerfKind.Day;
            var want = new List<TabPage> { pgUsers, pgHours };
            if (multi) { want.Add(pgHeat); want.Add(pgDays); }
            want.Add(pgItems); want.Add(pgCompare);
            if (!want.SequenceEqual(tabs.TabPages.Cast<TabPage>()))
            {
                var sel = tabs.SelectedTab;
                tabs.TabPages.Clear();
                foreach (var pg in want) tabs.TabPages.Add(pg);
                if (sel != null && want.Contains(sel)) tabs.SelectedTab = sel;
            }

            FillUsers();
            FillHours();
            if (multi) { FillHeat(); FillDays(); }
            FillItems();
            FillCompare();
        }

        /// <summary>تنسيق عام: أعمدة غير قابلة للترتيب، أرقام بفواصل، العمود الأول أعرض، والأعمدة المخفية تبدأ بـ «_».</summary>
        static void StyleSimple(DataGridView g, string wide, float wideWeight)
        {
            foreach (DataGridViewColumn c in g.Columns)
            {
                c.SortMode = DataGridViewColumnSortMode.NotSortable;
                if (c.Name.StartsWith("_")) { c.Visible = false; continue; }
                if (c.Name == wide) { c.FillWeight = wideWeight; continue; }
                c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
                if (c.ValueType == typeof(double) || c.ValueType == typeof(long)) c.DefaultCellStyle.Format = "N0";
            }
            g.ClearSelection();
        }

        /// <summary>سطر «المجموع» (العمود المخفي _id = -1) عريض بخلفية زرقاء، و«غير معروف» (0) رمادي.</summary>
        static void TotalRow(DataGridView g, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || g.Columns["_id"] == null) return;
            var id = g.Rows[e.RowIndex].Cells["_id"].Value;
            if (id is int && (int)id == -1) { e.CellStyle.BackColor = HeadBack; e.CellStyle.Font = Bold; }
            else if (id is int && (int)id == 0) e.CellStyle.ForeColor = Color.Gray;
        }

        // ---------------- المستخدمون ----------------

        const string ColVsInv = "الفواتير مقابل معدّله", ColVsNet = "المبيعات مقابل معدّله";

        void FillUsers()
        {
            bool baseline = period.Kind != PerfKind.Custom;
            var t = new DataTable();
            t.Columns.Add("_id", typeof(int));
            t.Columns.Add("المستخدم", typeof(string));
            t.Columns.Add("الزبائن (الفواتير)", typeof(long));
            t.Columns.Add("صافي المبيعات", typeof(double));
            t.Columns.Add("متوسط الفاتورة", typeof(double));
            t.Columns.Add("ساعات البيع", typeof(string));
            t.Columns.Add("فواتير بالساعة", typeof(string));
            t.Columns.Add("مبيعات بالساعة", typeof(string));
            if (baseline) { t.Columns.Add(ColVsInv, typeof(string)); t.Columns.Add(ColVsNet, typeof(string)); }
            if (profits) t.Columns.Add("الربح", typeof(double));

            var m = new DataTable();
            m.Columns.Add("_id", typeof(int));
            m.Columns.Add("المستخدم", typeof(string));
            m.Columns.Add("نقدي", typeof(double));
            m.Columns.Add("دين", typeof(double));
            m.Columns.Add("دفعات محصّلة", typeof(double));
            m.Columns.Add("الخصومات", typeof(double));
            m.Columns.Add("الهدايا", typeof(string));
            m.Columns.Add("المرتجعات", typeof(double));

            Action<PerfUser> add = u =>
            {
                var r = t.NewRow();
                r["_id"] = u.Id; r["المستخدم"] = u.Name; r["الزبائن (الفواتير)"] = u.Invoices;
                r["صافي المبيعات"] = u.Revenue; r["متوسط الفاتورة"] = Math.Round(u.Avg);
                r["ساعات البيع"] = u.SellHours > 0 ? u.SellHours.ToString("0.0", Inv) : "—";
                r["فواتير بالساعة"] = u.HasRate ? u.InvPerHour.ToString("0.0", Inv) : "—";
                r["مبيعات بالساعة"] = u.HasRate ? u.NetPerHour.ToString("N0") : "—";
                if (baseline)
                {
                    var b = u.Baseline;
                    r[ColVsInv] = b == null ? "—" : b.Ready ? BizDay.Change(u.Invoices, b.AvgInv) : "يتجمّع " + b.Windows + "/" + b.Needed;
                    r[ColVsNet] = b == null ? "—" : b.Ready ? BizDay.Change(u.Net, b.AvgNet) : "يتجمّع " + b.Windows + "/" + b.Needed;
                }
                if (profits) r["الربح"] = u.Profit;
                t.Rows.Add(r);

                var x = m.NewRow();
                x["_id"] = u.Id; x["المستخدم"] = u.Name;
                x["نقدي"] = u.Cash; x["دين"] = u.Credit; x["دفعات محصّلة"] = u.CustPay; x["الخصومات"] = u.Discount;
                x["الهدايا"] = u.GiftLines == 0 ? "" : u.GiftLines + " بتكلفة " + u.GiftCost.ToString("N0");
                x["المرتجعات"] = u.RetTotal;
                m.Rows.Add(x);
            };
            foreach (var u in rep.Users) add(u);
            if (rep.Users.Count > 1) add(rep.Total);
            gUsers.DataSource = t;
            gMoney.DataSource = m;

            var note = "عدد الزبائن = عدد فواتير البيع. الفاتورة لمن أنشأها، والمرتجع يُخصم من بائع الفاتورة الأصلي. نقدي + دين = المبيعات قبل المرتجعات. " +
                       "ساعات البيع = من أول فاتورة إلى آخر فاتورة في كل يوم (لا تحسب الوقت قبل أول زبون).";
            if (baseline)
                note += "\n«مقابل معدّله»: " + (period.Kind == PerfKind.Day ? "مقابل أيامه من نفس الوردية (صباحية/مسائية) في آخر 28 يوماً، 5 أيام على الأقل"
                                              : period.Kind == PerfKind.Week ? "مقابل أسابيعه الأربعة السابقة، أسبوعان على الأقل" : "مقابل الشهر السابق") +
                        (rep.InProgress ? "، حتى نفس الوقت لأن الفترة لم تنتهِ" : "") + ". مرّر الفأرة على الخانة للتفاصيل.";
            if (rep.Users.Any(u => u.Id == 0)) note += " «" + Perf.UnknownUser + "» = فواتير قديمة من قبل إضافة المستخدمين.";
            if (profits && rep.Total.ZeroCostSales > 0.5)
                note += "\n⚠ مبيعات بلا سعر تكلفة: " + rep.Total.ZeroCostSales.ToString("N0") + " ل.س، رِبحها مقدّر بنسبة 15% على الكلفة حتى يُدخل سعر الشراء.";
            noteUsers.Height = 34 + 22 * note.Count(ch => ch == '\n') + 10;
            noteUsers.Text = rep.Users.Count == 0 ? "لا توجد مبيعات في هذه الفترة." : note;
        }

        void StyleUsers()
        {
            StyleSimple(gUsers, "المستخدم", 150);
            foreach (var n in new[] { "صافي المبيعات", "الزبائن (الفواتير)" })
                if (gUsers.Columns[n] != null) gUsers.Columns[n].DefaultCellStyle.Font = Bold;
            // كسر السطر بين الكلمات، لا داخل «معدّله»
            if (gUsers.Columns[ColVsInv] != null) gUsers.Columns[ColVsInv].HeaderText = "الفواتير\nمقابل معدّله";
            if (gUsers.Columns[ColVsNet] != null) gUsers.Columns[ColVsNet].HeaderText = "المبيعات\nمقابل معدّله";
            // جدول الأداء بارتفاع أسطره فقط، وجدول المال يأخذ الباقي
            gUsers.Height = gUsers.ColumnHeadersHeight + gUsers.Rows.Cast<DataGridViewRow>().Sum(r => r.Height) + 3;
        }

        void UsersFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            TotalRow(gUsers, e);
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            string col = gUsers.Columns[e.ColumnIndex].Name;
            if (col != ColVsInv && col != ColVsNet) return;
            string s = Convert.ToString(e.Value).Trim('‎');
            if (s.StartsWith("+")) e.CellStyle.ForeColor = Up;
            else if (s.StartsWith("-")) e.CellStyle.ForeColor = Down;
            else e.CellStyle.ForeColor = Color.Gray;
        }

        void UsersToolTip(object sender, DataGridViewCellToolTipTextNeededEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || rep == null) return;
            string col = gUsers.Columns[e.ColumnIndex].Name;
            if (col != ColVsInv && col != ColVsNet) return;
            var id = gUsers.Rows[e.RowIndex].Cells["_id"].Value;
            var u = id is int ? rep.User((int)id) : null;
            if (u == null || u.Baseline == null) return;
            e.ToolTipText = u.Name + " الآن: " + u.Invoices + " فاتورة، " + u.Net.ToString("N0") + " ل.س\n" + u.Baseline.Explain();
        }

        // ---------------- الساعات ----------------

        Dictionary<string, string> userHeaders = new Dictionary<string, string>();

        void FillHours()
        {
            var t = new DataTable();
            t.Columns.Add("_h", typeof(int));
            t.Columns.Add("الساعة", typeof(string));
            t.Columns.Add("الفواتير", typeof(long));
            t.Columns.Add("المبيعات", typeof(double));
            // عمود لكل مستخدم باع في الفترة (إن كانوا أكثر من واحد)
            var sellers = rep.Users.Where(u => rep.HourInvByUser.ContainsKey(u.Id)).ToList();
            if (sellers.Count > 1)
                foreach (var u in sellers) t.Columns.Add("u" + u.Id.ToString(Inv), typeof(long));
            t.Columns.Add("الزحمة", typeof(string));
            foreach (int h in rep.ActiveHours())
            {
                var r = t.NewRow();
                r["_h"] = h; r["الساعة"] = BizDay.HourLabel(h); r["الفواتير"] = rep.HourInv[h]; r["المبيعات"] = rep.HourNet[h];
                if (sellers.Count > 1) foreach (var u in sellers) r["u" + u.Id.ToString(Inv)] = rep.HourInvByUser[u.Id][h];
                r["الزحمة"] = "";
                t.Rows.Add(r);
            }
            maxHour = rep.HourInv.Max();
            var peaks = rep.PeakHours(3);
            peakHours = new HashSet<int>(peaks);
            userHeaders = sellers.ToDictionary(u => "u" + u.Id.ToString(Inv), u => "فواتير " + u.Name);
            gHours.DataSource = t;

            if (peaks.Count == 0) { notePeak.Text = "لا توجد مبيعات في هذه الفترة."; return; }
            string[] medal = { "الأولى", "الثانية", "الثالثة" };
            var parts = new List<string>();
            for (int i = 0; i < peaks.Count; i++)
                parts.Add(medal[i] + ": " + BizDay.HourLabel(peaks[i]) + " (" + rep.HourInv[peaks[i]] + " فاتورة، " + rep.HourNet[peaks[i]].ToString("N0") + " ل.س)");
            notePeak.Text = "أزحم الساعات حسب عدد الفواتير:\n" + string.Join("    |    ", parts);
        }

        void StyleHours()
        {
            StyleSimple(gHours, "", 100);
            foreach (DataGridViewColumn c in gHours.Columns)
            {
                string head;
                if (userHeaders.TryGetValue(c.Name, out head)) c.HeaderText = head;
            }
            if (gHours.Columns["الساعة"] != null) gHours.Columns["الساعة"].FillWeight = 120;
            if (gHours.Columns["الزحمة"] != null) gHours.Columns["الزحمة"].FillWeight = 220;
        }

        void HoursFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || gHours.Columns["_h"] == null) return;
            var h = gHours.Rows[e.RowIndex].Cells["_h"].Value;
            if (h is int && peakHours.Contains((int)h)) { e.CellStyle.BackColor = PeakBack; e.CellStyle.Font = Bold; }
            if (e.Value is long && (long)e.Value == 0) e.CellStyle.ForeColor = Color.Silver;
        }

        /// <summary>عمود «الزحمة»: شريط بطول عدد الفواتير نسبةً لأزحم ساعة، يبدأ من اليمين.</summary>
        void HoursPainting(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || gHours.Columns[e.ColumnIndex].Name != "الزحمة") return;
            e.PaintBackground(e.ClipBounds, false);
            var hv = gHours.Rows[e.RowIndex].Cells["_h"].Value;
            if (hv is int && maxHour > 0)
            {
                int h = (int)hv;
                var b = e.CellBounds;
                int w = (int)Math.Round((b.Width - 16) * (double)rep.HourInv[h] / maxHour);
                if (w > 0)
                    using (var br = new SolidBrush(peakHours.Contains(h) ? BarPeak : BarColor))
                        e.Graphics.FillRectangle(br, new Rectangle(b.Right - 8 - w, b.Y + 10, w, b.Height - 20));
            }
            e.Handled = true;
        }

        // ---------------- أيام × ساعات ----------------

        void FillHeat()
        {
            var hours = rep.ActiveHours();
            var t = new DataTable();
            t.Columns.Add("_w", typeof(int));
            t.Columns.Add("اليوم", typeof(string));
            foreach (int h in hours) t.Columns.Add("h" + h.ToString(Inv), typeof(long));
            t.Columns.Add("المجموع", typeof(long));
            for (int d = 0; d < 7; d++)
            {
                if (rep.WeekdayCount[d] == 0) continue;
                var r = t.NewRow();
                r["_w"] = d;
                r["اليوم"] = BizDay.WeekdayNames[d] + (rep.WeekdayCount[d] > 1 ? " (" + rep.WeekdayCount[d] + " أيام)" : "");
                long sum = 0;
                foreach (int h in hours) { r["h" + h.ToString(Inv)] = rep.HeatInv[d, h]; sum += rep.HeatInv[d, h]; }
                r["المجموع"] = sum;
                t.Rows.Add(r);
            }
            var tot = t.NewRow();
            tot["_w"] = -1; tot["اليوم"] = "المجموع";
            foreach (int h in hours) tot["h" + h.ToString(Inv)] = rep.HourInv[h];
            tot["المجموع"] = rep.Total.Invoices;
            t.Rows.Add(tot);

            maxHeat = 0;
            for (int d = 0; d < 7; d++) for (int h = 0; h < 24; h++) maxHeat = Math.Max(maxHeat, rep.HeatInv[d, h]);
            var cells = rep.PeakCells(3);
            peakCells = new HashSet<int>(cells.Select(c => c.Key * 24 + c.Value));
            gHeat.DataSource = t;

            if (cells.Count == 0) { noteHeat.Text = "لا توجد مبيعات في هذه الفترة."; return; }
            string[] medal = { "الأولى", "الثانية", "الثالثة" };
            var parts = new List<string>();
            for (int i = 0; i < cells.Count; i++)
                parts.Add(medal[i] + ": " + BizDay.WeekdayNames[cells[i].Key] + " " + BizDay.HourLabel(cells[i].Value) + " (" + rep.HeatInv[cells[i].Key, cells[i].Value] + " فاتورة)");
            noteHeat.Text = "أزحم الأوقات في الفترة (الرقم = عدد الفواتير، واللون الأغمق أزحم):\n" + string.Join("    |    ", parts);
        }

        void StyleHeat()
        {
            StyleSimple(gHeat, "اليوم", 190);
            foreach (DataGridViewColumn c in gHeat.Columns)
            {
                c.DefaultCellStyle.Format = "";
                int h = HeatHour(c);
                if (h >= 0) c.HeaderText = BizDay.HourShort(h, true);
            }
            if (gHeat.Columns["المجموع"] != null) gHeat.Columns["المجموع"].FillWeight = 110;
        }

        int HeatDay(int row)
        {
            var v = gHeat.Rows[row].Cells["_w"].Value;
            return v is int ? (int)v : -1;
        }

        static int HeatHour(DataGridViewColumn c)
        {
            int h;
            return c.Name.StartsWith("h") && int.TryParse(c.Name.Substring(1), NumberStyles.Integer, Inv, out h) ? h : -1;
        }

        void HeatFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || gHeat.Columns["_w"] == null) return;
            HeatStyle(e);
            // جدول للقراءة: التحديد لا يغطي ألوان الزحمة
            e.CellStyle.SelectionBackColor = e.CellStyle.BackColor;
            e.CellStyle.SelectionForeColor = e.CellStyle.ForeColor;
        }

        void HeatStyle(DataGridViewCellFormattingEventArgs e)
        {
            int d = HeatDay(e.RowIndex), h = HeatHour(gHeat.Columns[e.ColumnIndex]);
            if (d < 0) { e.CellStyle.BackColor = HeadBack; e.CellStyle.Font = Bold; return; }
            if (h < 0) { if (gHeat.Columns[e.ColumnIndex].Name == "المجموع") e.CellStyle.Font = Bold; return; }
            long n = rep.HeatInv[d, h];
            if (n == 0) { e.Value = ""; e.FormattingApplied = true; return; }
            // من الأبيض إلى البرتقالي الغامق بحسب الزحمة
            double f = maxHeat > 0 ? (double)n / maxHeat : 0;
            e.CellStyle.BackColor = Color.FromArgb(255, (int)(245 - 120 * f), (int)(230 - 200 * f));
            if (f > 0.6) e.CellStyle.ForeColor = Color.White;
            if (peakCells.Contains(d * 24 + h)) e.CellStyle.Font = Bold;
        }

        void HeatToolTip(object sender, DataGridViewCellToolTipTextNeededEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            int d = HeatDay(e.RowIndex), h = HeatHour(gHeat.Columns[e.ColumnIndex]);
            if (h < 0) return;
            if (d < 0) { e.ToolTipText = BizDay.HourLabel(h) + ": " + rep.HourInv[h] + " فاتورة، " + rep.HourNet[h].ToString("N0") + " ل.س"; return; }
            e.ToolTipText = BizDay.WeekdayNames[d] + " " + BizDay.HourLabel(h) + ": " + rep.HeatInv[d, h] + " فاتورة، " + rep.HeatNet[d, h].ToString("N0") + " ل.س";
        }

        // ---------------- يوماً بيوم ----------------

        void FillDays()
        {
            var sellers = rep.Users.Where(u => u.Id != 0 && u.DaysWorked > 0).ToList();
            var t = new DataTable();
            t.Columns.Add("_d", typeof(DateTime));
            t.Columns.Add("اليوم", typeof(string));
            t.Columns.Add("الفواتير", typeof(long));
            t.Columns.Add("المبيعات", typeof(double));
            if (sellers.Count > 1)
                foreach (var u in sellers)
                {
                    t.Columns.Add("i" + u.Id.ToString(Inv), typeof(long)).Caption = "فواتير " + u.Name;
                    t.Columns.Add("n" + u.Id.ToString(Inv), typeof(double)).Caption = "مبيعات " + u.Name;
                }
            foreach (var d in rep.Days)
            {
                var r = t.NewRow();
                r["_d"] = d.Date;
                r["اليوم"] = BizDay.WeekdayNames[(int)d.Date.DayOfWeek] + " " + BizDay.ShowShort(d.Date);
                if (!d.Future)
                {
                    r["الفواتير"] = d.Invoices; r["المبيعات"] = d.Net;
                    if (sellers.Count > 1)
                        foreach (var u in sellers)
                        {
                            PerfCell c;
                            d.ByUser.TryGetValue(u.Id, out c);
                            r["i" + u.Id.ToString(Inv)] = c != null ? c.Invoices : 0;
                            r["n" + u.Id.ToString(Inv)] = c != null ? c.Net : 0;
                        }
                }
                t.Rows.Add(r);
            }
            dayHeaders = t.Columns.Cast<DataColumn>().Where(c => c.Caption != c.ColumnName).ToDictionary(c => c.ColumnName, c => c.Caption);
            best = rep.BestDay; worst = rep.WorstDay;
            gDays.DataSource = t;
            noteDays.Text = "المبيعات قبل المرتجعات. " +
                            (best != null ? "الأفضل بالأخضر: " + BizDay.WeekdayNames[(int)best.Date.DayOfWeek] + " " + BizDay.ShowShort(best.Date) + " (" + best.Net.ToString("N0") + " ل.س). " : "") +
                            (worst != null ? "الأضعف بالأحمر: " + BizDay.WeekdayNames[(int)worst.Date.DayOfWeek] + " " + BizDay.ShowShort(worst.Date) + " (" + worst.Net.ToString("N0") + " ل.س). " : "") +
                            "الأيام التي لم تأتِ بعد فارغة.";
        }

        Dictionary<string, string> dayHeaders = new Dictionary<string, string>();
        PerfDay best, worst;

        void StyleDays()
        {
            StyleSimple(gDays, "اليوم", 150);
            foreach (DataGridViewColumn c in gDays.Columns)
            {
                string head;
                if (dayHeaders.TryGetValue(c.Name, out head)) c.HeaderText = head;
            }
        }

        void DaysFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || gDays.Columns["_d"] == null) return;
            var v = gDays.Rows[e.RowIndex].Cells["_d"].Value;
            if (!(v is DateTime)) return;
            var d = (DateTime)v;
            if (best != null && d == best.Date) { e.CellStyle.BackColor = BestBack; e.CellStyle.Font = Bold; }
            else if (worst != null && d == worst.Date) e.CellStyle.BackColor = WorstBack;
            if (rep.Days.Any(x => x.Date == d && x.Future)) e.CellStyle.ForeColor = Color.Silver;
        }

        // ---------------- أفضل الأصناف ----------------

        void FillItems()
        {
            gTopAmount.DataSource = ItemsTable(rep.TopByAmount);
            gTopQty.DataSource = ItemsTable(rep.TopByQty);
            noteItems.Text = rep.TopByAmount.Count == 0 ? "لا توجد مبيعات في هذه الفترة."
                : "المبلغ قبل خصم الفاتورة والمرتجعات، وبدون الهدايا. «في فواتير» = عدد الفواتير التي فيها الصنف." + (profits ? " الربح على سعر التكلفة المسجّل." : "");
        }

        DataTable ItemsTable(List<PerfItem> list)
        {
            var t = new DataTable();
            t.Columns.Add("#", typeof(long));
            t.Columns.Add("الصنف", typeof(string));
            t.Columns.Add("الكمية", typeof(double));
            t.Columns.Add("المبلغ", typeof(double));
            t.Columns.Add("في فواتير", typeof(long));
            if (profits) t.Columns.Add("الربح", typeof(double));
            long i = 0;
            foreach (var it in list)
            {
                var r = t.NewRow();
                r["#"] = ++i; r["الصنف"] = it.Name; r["الكمية"] = Math.Round(it.Qty, 2); r["المبلغ"] = it.Amount; r["في فواتير"] = it.Invoices;
                if (profits) r["الربح"] = it.Profit;
                t.Rows.Add(r);
            }
            return t;
        }

        // ---------------- المقارنة والربح ----------------

        void FillCompare()
        {
            var prev = rep.Prev;
            var p = prev.Period;
            capCompare.Text = "مقارنة مع " + period.CompareLabel + ": " + p.RangeText +
                              (p.Capped ? "\nحتى نفس الوقت (الساعة " + p.Until.ToString("H:mm", Inv) + " يوم " + BizDay.Show(p.Until) + ")، لأن الفترة الحالية لم تنتهِ بعد" : "");
            capCompare.Height = p.Capped ? 62 : 34;
            var t = new DataTable();
            t.Columns.Add("_good", typeof(int));   // 1: الأعلى أفضل، -1: الأقل أفضل، 0: بلا لون
            t.Columns.Add("البند", typeof(string));
            t.Columns.Add("هذه الفترة", typeof(double));
            t.Columns.Add("للمقارنة", typeof(double));
            t.Columns.Add("التغيّر", typeof(string));
            Action<string, double, double, int> row = (label, cur, old, good) =>
            {
                var r = t.NewRow();
                r["_good"] = good; r["البند"] = label; r["هذه الفترة"] = Math.Round(cur); r["للمقارنة"] = Math.Round(old);
                r["التغيّر"] = BizDay.Change(cur, old);
                t.Rows.Add(r);
            };
            row("الزبائن (الفواتير)", rep.Total.Invoices, prev.Total.Invoices, 1);
            row("صافي المبيعات (بعد المرتجعات)", rep.Total.Revenue, prev.Total.Revenue, 1);
            row("متوسط الفاتورة", rep.Total.Avg, prev.Total.Avg, 1);
            // كل مستخدم ظهر في إحدى الفترتين
            var ids = rep.Users.Select(u => u.Id).Concat(prev.Users.Select(u => u.Id)).Where(id => id != 0).Distinct().ToList();
            if (ids.Count > 1)
                foreach (int id in ids)
                {
                    var a = rep.User(id); var b = prev.User(id);
                    string name = a != null ? a.Name : b.Name;
                    row("   " + name + ": الفواتير", a != null ? a.Invoices : 0, b != null ? b.Invoices : 0, 1);
                    row("   " + name + ": صافي المبيعات", a != null ? a.Revenue : 0, b != null ? b.Revenue : 0, 1);
                }
            if (profits)
            {
                row("تكلفة البضاعة المباعة", rep.Total.Cogs - rep.Total.RetCost, prev.Total.Cogs - prev.Total.RetCost, 0);
                row("مجمل الربح", rep.Total.Profit, prev.Total.Profit, 1);
                row("المصاريف", rep.Expenses, prev.Expenses, -1);
                row("صافي الربح (بعد المصاريف)", rep.NetProfit, prev.NetProfit, 1);
            }
            gCompare.DataSource = t;
            if (gCompare.Columns["للمقارنة"] != null) gCompare.Columns["للمقارنة"].HeaderText = period.CompareLabel;

            string note = "صافي المبيعات بعد المرتجعات. المتوسط = المبيعات قبل المرتجعات ÷ عدد الفواتير.";
            if (profits)
            {
                note += " هامش صافي الربح: " + MarginText(rep) + " (مقابل " + MarginText(prev) + "). المصاريف مؤرّخة باليوم فقط.";
                if (rep.Total.ZeroCostSales > 0.5)
                    note += "\n⚠ مبيعات بلا سعر تكلفة في هذه الفترة: " + rep.Total.ZeroCostSales.ToString("N0") + " ل.س، رِبحها مقدّر بنسبة 15% على الكلفة.";
            }
            noteCompare.Text = note;
        }

        static string MarginText(PerfReport r)
        {
            return r.Total.Revenue > 0 ? "‎" + (r.NetProfit / r.Total.Revenue * 100).ToString("0.#", Inv) + "%‎" : "—";
        }

        void CompareFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || gCompare.Columns["_good"] == null) return;
            string label = Convert.ToString(gCompare.Rows[e.RowIndex].Cells["البند"].Value);
            if (!label.StartsWith("   ")) e.CellStyle.Font = Bold;
            if (gCompare.Columns[e.ColumnIndex].Name != "التغيّر") return;
            var g = gCompare.Rows[e.RowIndex].Cells["_good"].Value;
            int good = g is int ? (int)g : 0;
            string s = Convert.ToString(e.Value).Trim('‎');
            int sign = s.StartsWith("+") || s == "جديد" ? 1 : s.StartsWith("-") ? -1 : 0;
            if (good != 0 && sign != 0) e.CellStyle.ForeColor = sign * good > 0 ? Up : Down;
        }
    }
}
