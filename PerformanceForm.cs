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
        static readonly Color BarColor = Color.FromArgb(91, 141, 214);
        static readonly Color BarPeak = Color.FromArgb(230, 145, 30);
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        readonly ComboBox cmbKind = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210, Margin = new Padding(4, 10, 4, 0) };
        readonly DateTimePicker dtFrom = new DateTimePicker { Format = DateTimePickerFormat.Short, Width = 150, Margin = new Padding(4, 10, 4, 0) };
        readonly DateTimePicker dtTo = new DateTimePicker { Format = DateTimePickerFormat.Short, Width = 150, Margin = new Padding(4, 10, 4, 0) };
        readonly Label lblFrom = UI.Lbl("التاريخ:"), lblTo = UI.Lbl("إلى:");
        readonly Label lblTitle = new Label(), lblBounds = new Label();
        readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill, RightToLeftLayout = true, Font = new Font("Segoe UI", 11) };
        readonly TabPage pgUsers, pgHours, pgHeat;
        readonly DataGridView gUsers = new DataGridView(), gHours = new DataGridView(), gHeat = new DataGridView();
        readonly Label noteUsers = new Label(), notePeak = new Label(), noteHeat = new Label();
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
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 62, Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            cmbKind.Items.AddRange(new object[] { "يوم عمل", "أسبوع (الأحد ← السبت)", "شهر", "فترة محددة" });
            var btnPrev = Btn("السابق", () => Step(-1));
            var btnNext = Btn("التالي", () => Step(1));
            var btnNow = Btn("الحالي", GoNow);
            var btnRefresh = Btn("تحديث", Reload);
            bar.Controls.Add(UI.Lbl("التقرير:")); bar.Controls.Add(cmbKind);
            bar.Controls.Add(lblFrom); bar.Controls.Add(dtFrom);
            bar.Controls.Add(lblTo); bar.Controls.Add(dtTo);
            bar.Controls.Add(btnPrev); bar.Controls.Add(btnNext); bar.Controls.Add(btnNow); bar.Controls.Add(btnRefresh);

            // ---- العنوان: الفترة والمجموع، وتحته حدود الوقت بالضبط ----
            lblTitle.Dock = DockStyle.Top; lblTitle.Height = 44; lblTitle.Padding = new Padding(14, 8, 14, 0);
            lblTitle.Font = new Font("Segoe UI", 14, FontStyle.Bold); lblTitle.BackColor = HeadBack;
            lblBounds.Dock = DockStyle.Top; lblBounds.Height = 30; lblBounds.Padding = new Padding(14, 2, 14, 0);
            lblBounds.ForeColor = Color.DimGray; lblBounds.BackColor = HeadBack;

            pgUsers = Page("المستخدمون: المبيعات وعدد الزبائن", gUsers, noteUsers, 66);
            pgHours = Page("أوقات الذروة: كل ساعة", gHours, notePeak, 70);
            pgHeat = Page("أوقات الذروة: أيام × ساعات", gHeat, noteHeat, 70);
            notePeak.Dock = DockStyle.Top; notePeak.Font = Bold; notePeak.BackColor = Color.FromArgb(255, 248, 225);
            noteHeat.Dock = DockStyle.Top; noteHeat.Font = Bold; noteHeat.BackColor = Color.FromArgb(255, 248, 225);
            tabs.TabPages.Add(pgUsers);
            tabs.TabPages.Add(pgHours);

            Controls.Add(tabs);
            Controls.Add(lblBounds);
            Controls.Add(lblTitle);
            Controls.Add(bar);

            foreach (var g in new[] { gUsers, gHours, gHeat }) UI.SetupGrid(g, true);
            gHeat.Font = new Font("Segoe UI", 11);
            gHeat.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 10, FontStyle.Bold);
            // عناوين الساعات على سطرين («11-12» ثم «ص») كي لا تُقصّ في الأعمدة الضيقة
            gHeat.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
            gHeat.ColumnHeadersHeight = gHeat.ColumnHeadersDefaultCellStyle.Font.Height * 2 + 20;
            gUsers.DataBindingComplete += (a, b) => StyleUsers();
            gHours.DataBindingComplete += (a, b) => StyleHours();
            gHeat.DataBindingComplete += (a, b) => StyleHeat();
            gUsers.CellFormatting += UsersFormatting;
            gHours.CellFormatting += HoursFormatting;
            gHours.CellPainting += HoursPainting;
            gHeat.CellFormatting += HeatFormatting;
            gHeat.CellToolTipTextNeeded += HeatToolTip;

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

        static TabPage Page(string title, DataGridView g, Label note, int noteHeight)
        {
            var page = new TabPage(title) { RightToLeft = RightToLeft.Yes };
            note.Dock = DockStyle.Bottom; note.Height = noteHeight; note.Padding = new Padding(10, 6, 10, 0);
            page.Controls.Add(g);
            page.Controls.Add(note);
            return page;
        }

        PerfKind Kind { get { return (PerfKind)Math.Max(0, cmbKind.SelectedIndex); } }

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
            lblTitle.Text = period.Title + "    |    الزبائن (الفواتير): " + t.Invoices.ToString("N0") + "    |    صافي المبيعات: " + t.Revenue.ToString("N0") + " ل.س";
            lblBounds.Text = (kind == PerfKind.Day ? "يوم العمل " : "الفترة ") + period.Bounds +
                             "    |    محسوب الساعة " + rep.BuiltAt.ToString("H:mm", Inv) + " من البيانات الحالية";

            bool heat = kind != PerfKind.Day;
            if (heat && !tabs.TabPages.Contains(pgHeat)) tabs.TabPages.Add(pgHeat);
            if (!heat && tabs.TabPages.Contains(pgHeat)) tabs.TabPages.Remove(pgHeat);

            FillUsers();
            FillHours();
            if (heat) FillHeat();
        }

        // ---------------- المستخدمون ----------------

        void FillUsers()
        {
            var t = new DataTable();
            t.Columns.Add("_id", typeof(int));
            t.Columns.Add("المستخدم", typeof(string));
            t.Columns.Add("الزبائن (الفواتير)", typeof(long));
            t.Columns.Add("صافي المبيعات", typeof(double));
            t.Columns.Add("متوسط الفاتورة", typeof(double));
            t.Columns.Add("نقدي", typeof(double));
            t.Columns.Add("دين", typeof(double));
            t.Columns.Add("دفعات محصّلة", typeof(double));
            t.Columns.Add("الخصومات", typeof(double));
            t.Columns.Add("الهدايا", typeof(string));
            t.Columns.Add("المرتجعات", typeof(double));
            if (profits) t.Columns.Add("الربح", typeof(double));
            Action<PerfUser> add = u =>
            {
                var r = t.NewRow();
                r["_id"] = u.Id; r["المستخدم"] = u.Name; r["الزبائن (الفواتير)"] = u.Invoices;
                r["صافي المبيعات"] = u.Revenue; r["متوسط الفاتورة"] = Math.Round(u.Avg);
                r["نقدي"] = u.Cash; r["دين"] = u.Credit; r["دفعات محصّلة"] = u.CustPay; r["الخصومات"] = u.Discount;
                r["الهدايا"] = u.GiftLines == 0 ? "" : u.GiftLines + " بتكلفة " + u.GiftCost.ToString("N0");
                r["المرتجعات"] = u.RetTotal;
                if (profits) r["الربح"] = u.Profit;
                t.Rows.Add(r);
            };
            foreach (var u in rep.Users) add(u);
            if (rep.Users.Count > 1) add(rep.Total);
            gUsers.DataSource = t;

            var note = "عدد الزبائن = عدد فواتير البيع (الزبون النقدي بلا اسم لا يمكن تمييزه). الفاتورة تُحسب لمن أنشأها، والمرتجع يُخصم من بائع الفاتورة الأصلي في يوم الإرجاع.\n" +
                       "نقدي + دين = المبيعات قبل المرتجعات. «دفعات محصّلة» = تسديد ديون قديمة، لمن استلمها. المتوسط = المبيعات قبل المرتجعات ÷ عدد الفواتير.";
            if (rep.Users.Any(u => u.Id == 0))
                note += " «" + Perf.UnknownUser + "» = فواتير قديمة من قبل إضافة المستخدمين.";
            if (profits && rep.Total.ZeroCostSales > 0.5)
                note += "\n⚠ مبيعات بلا سعر تكلفة: " + rep.Total.ZeroCostSales.ToString("N0") + " ل.س، رِبحها محسوب كاملاً، فالربح الحقيقي أقل.";
            noteUsers.Height = profits && rep.Total.ZeroCostSales > 0.5 ? 90 : 66;
            noteUsers.Text = rep.Users.Count == 0 ? "لا توجد مبيعات في هذه الفترة." : note;
        }

        void StyleUsers()
        {
            if (gUsers.Columns["_id"] != null) gUsers.Columns["_id"].Visible = false;
            foreach (DataGridViewColumn c in gUsers.Columns)
            {
                c.SortMode = DataGridViewColumnSortMode.NotSortable;
                if (c.Name == "المستخدم") { c.FillWeight = 150; continue; }
                c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
                if (c.ValueType == typeof(double) || c.ValueType == typeof(long)) c.DefaultCellStyle.Format = "N0";
            }
            if (gUsers.Columns["صافي المبيعات"] != null) gUsers.Columns["صافي المبيعات"].DefaultCellStyle.Font = Bold;
            if (gUsers.Columns["الزبائن (الفواتير)"] != null) gUsers.Columns["الزبائن (الفواتير)"].DefaultCellStyle.Font = Bold;
            gUsers.ClearSelection();
        }

        void UsersFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || gUsers.Columns["_id"] == null) return;
            var id = gUsers.Rows[e.RowIndex].Cells["_id"].Value;
            if (id is int && (int)id == -1) { e.CellStyle.BackColor = HeadBack; e.CellStyle.Font = Bold; }
            else if (id is int && (int)id == 0) e.CellStyle.ForeColor = Color.Gray;
        }

        // ---------------- الساعات ----------------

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

        Dictionary<string, string> userHeaders = new Dictionary<string, string>();

        void StyleHours()
        {
            if (gHours.Columns["_h"] != null) gHours.Columns["_h"].Visible = false;
            foreach (DataGridViewColumn c in gHours.Columns)
            {
                c.SortMode = DataGridViewColumnSortMode.NotSortable;
                c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
                if (c.ValueType == typeof(double) || c.ValueType == typeof(long)) c.DefaultCellStyle.Format = "N0";
                string head;
                if (userHeaders.TryGetValue(c.Name, out head)) c.HeaderText = head;
            }
            if (gHours.Columns["الساعة"] != null) gHours.Columns["الساعة"].FillWeight = 120;
            if (gHours.Columns["الزحمة"] != null) gHours.Columns["الزحمة"].FillWeight = 220;
            gHours.ClearSelection();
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
            if (gHeat.Columns["_w"] != null) gHeat.Columns["_w"].Visible = false;
            foreach (DataGridViewColumn c in gHeat.Columns)
            {
                c.SortMode = DataGridViewColumnSortMode.NotSortable;
                c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
                int h;
                if (c.Name.StartsWith("h") && int.TryParse(c.Name.Substring(1), NumberStyles.Integer, Inv, out h)) c.HeaderText = BizDay.HourShort(h, true);
            }
            if (gHeat.Columns["اليوم"] != null) gHeat.Columns["اليوم"].FillWeight = 190;
            if (gHeat.Columns["المجموع"] != null) gHeat.Columns["المجموع"].FillWeight = 110;
            gHeat.ClearSelection();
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
    }
}
