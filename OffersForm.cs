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
    /// تقويم شهري لاختيار أيام متفرقة: نقرة تضيف اليوم أو تزيله (المختار أخضر)، و Shift + نقرة تختار كل الأيام
    /// بين آخر يوم نُقر وهذا اليوم. الأيام الماضية لا تُختار. الأسبوع يبدأ بالسبت.
    /// </summary>
    public class DayPicker : UserControl
    {
        static readonly string[] DayNames = { "سبت", "أحد", "إثنين", "ثلاثاء", "أربعاء", "خميس", "جمعة" };
        const int Cell = 48, Head = 40, Names = 28;

        readonly SortedSet<DateTime> chosen = new SortedSet<DateTime>();
        readonly Label lblMonth = new Label { TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 12, FontStyle.Bold) };
        readonly Button[] cells = new Button[42];
        DateTime month;          // أول يوم في الشهر المعروض
        DateTime? anchor;        // آخر يوم نُقر (لـ Shift)

        public event EventHandler DaysChanged;

        public DayPicker()
        {
            Size = new Size(Cell * 7, Head + Names + Cell * 6);
            month = new DateTime(Clock.Today.Year, Clock.Today.Month, 1);

            var prev = new Button { Text = "السابق", Location = new Point(0, 4), Size = new Size(70, Head - 8), FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 10) };
            var next = new Button { Text = "التالي", Location = new Point(Cell * 7 - 70, 4), Size = new Size(70, Head - 8), FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 10) };
            prev.Click += (a, b) => ShowMonth(month.AddMonths(-1));
            next.Click += (a, b) => ShowMonth(month.AddMonths(1));
            lblMonth.Location = new Point(70, 0); lblMonth.Size = new Size(Cell * 7 - 140, Head);
            Controls.Add(prev); Controls.Add(next); Controls.Add(lblMonth);

            for (int i = 0; i < 7; i++)
                Controls.Add(new Label
                {
                    Text = DayNames[i], TextAlign = ContentAlignment.MiddleCenter, Location = new Point(i * Cell, Head), Size = new Size(Cell, Names),
                    ForeColor = i == 6 ? Color.Firebrick : Color.DimGray, Font = new Font("Segoe UI", 9)
                });
            for (int i = 0; i < 42; i++)
            {
                var b = new Button
                {
                    Location = new Point((i % 7) * Cell, Head + Names + (i / 7) * Cell), Size = new Size(Cell - 2, Cell - 2),
                    FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 12), TabStop = false
                };
                b.FlatAppearance.BorderSize = 1;
                b.Click += (a, e) => Clicked((DateTime)((Button)a).Tag);
                cells[i] = b;
                Controls.Add(b);
            }
            MirrorX(this, Width);    // السبت يميناً، والشهر السابق يميناً
            ShowMonth(month);
        }

        /// <summary>
        /// اللوحات داخل النافذة العربية لا تُعكس مواقع عناصرها،
        /// فتُعكس هنا يدوياً: ما وُضع على بُعد x من اليسار يصير على بُعد x من اليمين.
        /// </summary>
        public static void MirrorX(Control parent, int width)
        {
            foreach (Control c in parent.Controls)
                if (c.Dock == DockStyle.None) c.Left = width - c.Left - c.Width;
        }

        /// <summary>الأيام المختارة (مرتبة).</summary>
        public IEnumerable<DateTime> Days { get { return chosen; } }

        /// <summary>يضع الأيام المختارة (عند فتح عرض) ويعرض شهر أول يوم قادم منها.</summary>
        public void SetDays(IEnumerable<DateTime> days)
        {
            chosen.Clear();
            foreach (var d in days) chosen.Add(d.Date);
            anchor = null;
            var first = chosen.FirstOrDefault(d => d >= Clock.Today);
            if (first == default(DateTime)) first = Clock.Today;
            ShowMonth(new DateTime(first.Year, first.Month, 1));
        }

        public void Remove(DateTime d) { if (chosen.Remove(d.Date)) { Redraw(); Changed(); } }

        public void ShowMonth(DateTime m)
        {
            month = new DateTime(m.Year, m.Month, 1);
            lblMonth.Text = Offers.MonthName(month.Month) + " " + month.Year.ToString(CultureInfo.InvariantCulture);
            Redraw();
        }

        static int Col(DateTime d) { return ((int)d.DayOfWeek + 1) % 7; }   // السبت = 0

        void Redraw()
        {
            int start = Col(month);
            int days = DateTime.DaysInMonth(month.Year, month.Month);
            for (int i = 0; i < 42; i++)
            {
                var b = cells[i];
                int n = i - start + 1;
                if (n < 1 || n > days) { b.Visible = false; continue; }
                var d = new DateTime(month.Year, month.Month, n);
                b.Visible = true;
                b.Tag = d;
                b.Text = n.ToString(CultureInfo.InvariantCulture);
                bool past = d < Clock.Today, on = chosen.Contains(d), today = d == Clock.Today;
                b.Enabled = !past;
                b.BackColor = on ? (past ? Color.FromArgb(150, 175, 150) : Color.FromArgb(46, 140, 70)) : (past ? Color.FromArgb(238, 238, 238) : Color.White);
                b.ForeColor = on ? Color.White : past ? Color.Silver : Color.Black;
                b.FlatAppearance.BorderColor = today ? Color.FromArgb(31, 78, 120) : Color.Gainsboro;
                b.FlatAppearance.BorderSize = today ? 2 : 1;
                b.Font = new Font("Segoe UI", 12, on || today ? FontStyle.Bold : FontStyle.Regular);
            }
        }

        void Clicked(DateTime d)
        {
            if (d < Clock.Today) return;
            if ((ModifierKeys & Keys.Shift) != 0 && anchor.HasValue && anchor.Value != d)
            {
                DateTime a = anchor.Value < d ? anchor.Value : d, z = anchor.Value < d ? d : anchor.Value;
                for (var x = a; x <= z; x = x.AddDays(1)) if (x >= Clock.Today) chosen.Add(x);
            }
            else if (!chosen.Remove(d)) chosen.Add(d);
            anchor = d;
            Redraw();
            Changed();
        }

        /// <summary>للاختبار: مثل نقرة على اليوم (shift = مع Shift).</summary>
        public void ClickDay(DateTime d, bool shift)
        {
            if (shift && anchor.HasValue && anchor.Value != d && d >= Clock.Today)
            {
                DateTime a = anchor.Value < d ? anchor.Value : d, z = anchor.Value < d ? d : anchor.Value;
                for (var x = a; x <= z; x = x.AddDays(1)) if (x >= Clock.Today) chosen.Add(x);
                anchor = d; Redraw(); Changed();
            }
            else Clicked(d);
        }

        void Changed() { DaysChanged?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>
    /// نافذة العروض (صلاحية Perm.Offers): قائمة العروض في الأعلى، وتحتها العرض المختار للتعديل:
    /// الاسم، الأيام من التقويم، الساعات (اختيارية)، والأصناف بسعر العرض أو نسبة التخفيض.
    /// </summary>
    public class OffersForm : Form
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        readonly DataGridView list = new DataGridView();
        readonly CheckBox chkAll = new CheckBox { Text = "إظهار المنتهية والموقوفة", AutoSize = true, Margin = new Padding(16, 14, 4, 0) };
        readonly Button btnStop;

        readonly TextBox txtTitle = new TextBox();
        readonly DayPicker cal = new DayPicker();
        readonly ListBox lstDays = new ListBox { IntegralHeight = false };
        readonly RadioButton rdWhole = new RadioButton { Text = "طوال اليوم", AutoSize = false, Size = new Size(116, 30), Checked = true };
        readonly RadioButton rdHours = new RadioButton { Text = "ساعات محددة:", AutoSize = false, Size = new Size(136, 30) };
        readonly DateTimePicker dtFrom = TimeBox(), dtTo = TimeBox();
        readonly Label lblSummary = new Label { AutoSize = false, ForeColor = Color.FromArgb(31, 78, 120), Font = new Font("Segoe UI", 11, FontStyle.Bold) };
        readonly Label lblHead = new Label { AutoSize = false, Font = new Font("Segoe UI", 13, FontStyle.Bold), ForeColor = Color.FromArgb(31, 78, 120) };

        readonly TextBox txtSearch = new TextBox { Font = new Font("Segoe UI", 13) };
        readonly ListBox lstHits = new ListBox { IntegralHeight = false, Font = new Font("Segoe UI", 12) };
        readonly DataGridView grid = new DataGridView();
        readonly Label lblStatus = new Label { AutoSize = false, ForeColor = Color.DimGray };

        readonly DataTable products;
        readonly Dictionary<int, DataRow> byId = new Dictionary<int, DataRow>();
        readonly SmartSearch search;
        readonly bool showCost = Session.Can(Perm.Profits);

        Offers.Offer cur = new Offers.Offer();
        bool dirty, loading;

        static DateTimePicker TimeBox()
        {
            return new DateTimePicker
            {
                Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, RightToLeft = RightToLeft.No,
                Size = new Size(96, 32), Font = new Font("Segoe UI", 12), Value = DateTime.Today.AddHours(18)
            };
        }

        public OffersForm()
        {
            UI.Rtl(this);
            Text = "العروض";
            Size = new Size(1320, 900);
            StartPosition = FormStartPosition.CenterScreen;
            WindowState = FormWindowState.Maximized;
            KeyPreview = true;

            products = Db.Query("SELECT Id, Name, IFNULL(Barcode,'') AS Barcode, IFNULL(SellPrice,0) AS Sell, IFNULL(CostPrice,0) AS Cost, " +
                                "IFNULL(CostCurrency,'SYP') AS Cur, IFNULL(GroupId,0) AS G, IFNULL(OpenPrice,0) AS OP FROM Products");
            foreach (DataRow r in products.Rows) byId[Convert.ToInt32(r["Id"])] = r;
            search = new SmartSearch(products);

            // ---------------- القائمة (أعلى) ----------------
            var top = new Panel { Dock = DockStyle.Top, Height = 270 };
            UI.SetupGrid(list, true);
            list.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            list.MultiSelect = false;
            list.SelectionChanged += (a, b) => ListPicked();
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 54, Padding = new Padding(6), BackColor = Color.FromArgb(235, 242, 250) };
            bar.Controls.Add(Btn("عرض جديد", (a, b) => NewOffer()));
            bar.Controls.Add(Btn("نسخ العرض لأيام أخرى", (a, b) => CopyOffer()));
            btnStop = Btn("إيقاف العرض الآن", (a, b) => ToggleStop());
            bar.Controls.Add(btnStop);
            bar.Controls.Add(Btn("حذف العرض", (a, b) => DeleteOffer()));
            if (Session.Can(Perm.Audit))
                bar.Controls.Add(Btn("سجل التعديلات", (a, b) => { if (cur.Id > 0) AuditLogForm.Open(this, "Offers", cur.Id, cur.Title); }));
            bar.Controls.Add(chkAll);
            chkAll.CheckedChanged += (a, b) => Reload(cur.Id);
            top.Controls.Add(list);
            top.Controls.Add(bar);

            // ---------------- المحرّر (أسفل) ----------------
            var editor = new Panel { Dock = DockStyle.Fill };
            lblHead.Dock = DockStyle.Top; lblHead.Height = 40; lblHead.Padding = new Padding(10, 8, 10, 0);
            lblHead.BackColor = Color.FromArgb(221, 235, 247);

            // يمين: الاسم والتقويم والساعات
            var side = new Panel { Dock = DockStyle.Right, Width = 560, Padding = new Padding(10) };
            side.Controls.Add(new Label { Text = "اسم العرض (اختياري):", AutoSize = false, Location = new Point(10, 10), Size = new Size(170, 30) });
            txtTitle.Location = new Point(184, 8); txtTitle.Size = new Size(360, 32);
            side.Controls.Add(txtTitle);
            cal.Location = new Point(10, 50);
            side.Controls.Add(cal);
            side.Controls.Add(new Label
            {
                Text = "نقرة على اليوم تختاره أو تلغيه.\nShift + نقرة: كل الأيام بينهما.", AutoSize = false, ForeColor = Color.DimGray,
                Location = new Point(cal.Right + 10, 50), Size = new Size(200, 64), Font = new Font("Segoe UI", 9.5f)
            });
            side.Controls.Add(new Label { Text = "الأيام المختارة:", AutoSize = false, Location = new Point(cal.Right + 10, 118), Size = new Size(200, 26) });
            lstDays.Location = new Point(cal.Right + 10, 146); lstDays.Size = new Size(200, 210);
            side.Controls.Add(lstDays);
            var btnDelDay = new Button { Text = "إزالة اليوم المحدد", Location = new Point(cal.Right + 10, 362), Size = new Size(200, 36) };
            btnDelDay.Click += (a, b) => { if (lstDays.SelectedItem is DayItem d) cal.Remove(d.Day); };
            side.Controls.Add(btnDelDay);

            int y = cal.Bottom + 12;
            rdWhole.Location = new Point(10, y); side.Controls.Add(rdWhole);
            rdHours.Location = new Point(130, y); side.Controls.Add(rdHours);
            side.Controls.Add(new Label { Text = "من", AutoSize = false, Location = new Point(270, y + 2), Size = new Size(30, 28) });
            dtFrom.Location = new Point(300, y - 2); side.Controls.Add(dtFrom);
            side.Controls.Add(new Label { Text = "إلى", AutoSize = false, Location = new Point(404, y + 2), Size = new Size(36, 28) });
            dtTo.Location = new Point(440, y - 2); side.Controls.Add(dtTo);
            dtTo.Value = DateTime.Today.AddHours(21);
            lblSummary.Location = new Point(10, y + 40); lblSummary.Size = new Size(540, 56);
            side.Controls.Add(lblSummary);
            DayPicker.MirrorX(side, side.Width);   // الاسم يمين خانته، والتقويم يمين قائمة الأيام

            // يسار: الأصناف
            var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
            var searchRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46, WrapContents = false };
            searchRow.Controls.Add(new Label { Text = "إضافة صنف (اسم أو باركود):", AutoSize = false, Size = new Size(220, 30), Margin = new Padding(4, 8, 4, 0) });
            txtSearch.Size = new Size(420, 34); txtSearch.Margin = new Padding(4, 4, 4, 0);
            searchRow.Controls.Add(txtSearch);
            ScanField.Allow(txtSearch);
            lstHits.Dock = DockStyle.Top; lstHits.Height = 120;

            UI.SetupGrid(grid, false);
            grid.AllowUserToAddRows = false;
            grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
            grid.Columns.Add("Pid", "Pid"); grid.Columns["Pid"].Visible = false;
            grid.Columns.Add("Name", "الصنف"); grid.Columns["Name"].ReadOnly = true; grid.Columns["Name"].FillWeight = 190;
            grid.Columns.Add("Current", "السعر الحالي"); grid.Columns["Current"].ReadOnly = true;
            grid.Columns.Add("Offer", "سعر العرض");
            grid.Columns.Add("Pct", "التخفيض %"); grid.Columns["Pct"].FillWeight = 95;
            grid.Columns.Add("Cost", "سعر الشراء ل.س"); grid.Columns["Cost"].ReadOnly = true; grid.Columns["Cost"].Visible = showCost;
            grid.Columns.Add("Note", "ملاحظة"); grid.Columns["Note"].ReadOnly = true; grid.Columns["Note"].FillWeight = 150;
            grid.Columns["Offer"].DefaultCellStyle.Font = new Font("Segoe UI", 12, FontStyle.Bold);
            grid.Columns["Offer"].DefaultCellStyle.BackColor = Color.FromArgb(255, 250, 225);
            grid.Columns["Pct"].DefaultCellStyle.BackColor = Color.FromArgb(255, 250, 225);
            foreach (DataGridViewColumn c in grid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            grid.CellEndEdit += (a, b) => CellEdited(b.RowIndex, grid.Columns[b.ColumnIndex].Name);
            grid.KeyDown += (a, b) => { if (b.KeyCode == Keys.Delete && grid.CurrentCell != null && !grid.IsCurrentCellInEditMode) { b.Handled = true; RemoveRow(); } };

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 62, Padding = new Padding(4), BackColor = Color.FromArgb(240, 240, 240) };
            var btnSave = new Button { Text = "حفظ العرض  (Ctrl+S)", AutoSize = true, Height = 46, Margin = new Padding(4, 4, 4, 0), Font = new Font("Segoe UI", 12, FontStyle.Bold), BackColor = Color.FromArgb(46, 140, 70), ForeColor = Color.White };
            btnSave.Click += (a, b) => SaveOffer();
            bottom.Controls.Add(btnSave);
            bottom.Controls.Add(Btn("إضافة كل نكهات المجموعة", (a, b) => AddGroup()));
            bottom.Controls.Add(Btn("حذف السطر (Delete)", (a, b) => RemoveRow()));
            lblStatus.Size = new Size(520, 48); lblStatus.Margin = new Padding(12, 6, 4, 0);
            bottom.Controls.Add(lblStatus);

            right.Controls.Add(grid);
            right.Controls.Add(lstHits);
            right.Controls.Add(searchRow);
            right.Controls.Add(bottom);

            editor.Controls.Add(right);
            editor.Controls.Add(side);
            editor.Controls.Add(lblHead);

            Controls.Add(editor);
            Controls.Add(top);

            // ---------------- الأحداث ----------------
            txtTitle.TextChanged += (a, b) => Dirty();
            cal.DaysChanged += (a, b) => { ShowDays(); Dirty(); };
            rdWhole.CheckedChanged += (a, b) => { HoursEnabled(); ShowDays(); Dirty(); };
            dtFrom.ValueChanged += (a, b) => { ShowDays(); Dirty(); };
            dtTo.ValueChanged += (a, b) => { ShowDays(); Dirty(); };
            txtSearch.TextChanged += (a, b) => ShowHits();
            txtSearch.KeyDown += SearchKey;
            lstHits.DoubleClick += (a, b) => AddHit();
            lstHits.KeyDown += (a, b) => { if (b.KeyCode == Keys.Enter) { b.Handled = true; b.SuppressKeyPress = true; AddHit(); } };
            KeyDown += (a, b) => { if (b.Control && b.KeyCode == Keys.S) { b.Handled = true; SaveOffer(); } };
            FormClosing += (a, b) => { if (dirty && !UI.Confirm(this, "العرض فيه تعديلات لم تُحفظ.\nالإغلاق دون حفظ؟")) b.Cancel = true; };

            HoursEnabled();
            Reload(0);
            ShowOffer(new Offers.Offer());
            Shown += (a, b) => { list.ClearSelection(); txtTitle.Focus(); };
        }

        static Button Btn(string text, EventHandler h)
        {
            var b = new Button { Text = text, AutoSize = true, Height = 40, Margin = new Padding(4, 4, 4, 0) };
            b.Click += h;
            return b;
        }

        void Dirty() { if (!loading) dirty = true; }

        void HoursEnabled() { dtFrom.Enabled = dtTo.Enabled = rdHours.Checked; }

        sealed class DayItem
        {
            public DateTime Day;
            public override string ToString()
            {
                string[] w = { "الأحد", "الإثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت" };
                return w[(int)Day.DayOfWeek] + " ‎" + Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + (Day < Clock.Today ? " (مضى)" : "");
            }
        }

        string FromText { get { return rdHours.Checked ? dtFrom.Value.ToString("HH:mm", Inv) : ""; } }
        string ToText { get { return rdHours.Checked ? dtTo.Value.ToString("HH:mm", Inv) : ""; } }

        void ShowDays()
        {
            lstDays.BeginUpdate();
            lstDays.Items.Clear();
            foreach (var d in cal.Days) lstDays.Items.Add(new DayItem { Day = d });
            lstDays.EndUpdate();
            lblSummary.Text = Offers.Summary(cal.Days, FromText, ToText);
        }

        // ---------------- القائمة ----------------
        void Reload(int select)
        {
            loading = true;
            try
            {
                DataTable t = Db.Query(
                    "SELECT o.Id, IFNULL(o.Title,'') AS Title, IFNULL(o.FromTime,'') AS F, IFNULL(o.ToTime,'') AS T, IFNULL(o.Stopped,0) AS S, " +
                    "(SELECT GROUP_CONCAT(Day) FROM OfferDays WHERE OfferId=o.Id) AS Days, (SELECT COUNT(*) FROM OfferItems WHERE OfferId=o.Id) AS N, " +
                    "IFNULL((SELECT Name FROM Users WHERE Id=o.UserId),'') AS ByName FROM Offers o ORDER BY o.Id DESC");
                var view = new DataTable();
                view.Columns.Add("رقم", typeof(int));
                view.Columns.Add("الاسم");
                view.Columns.Add("الحالة");
                view.Columns.Add("الأيام والساعات");
                view.Columns.Add("الأصناف", typeof(int));
                view.Columns.Add("أضافه");
                DateTime now = Clock.Now;
                foreach (DataRow r in t.Rows)
                {
                    var o = new Offers.Offer { Id = Convert.ToInt32(r["Id"]), From = Convert.ToString(r["F"]), To = Convert.ToString(r["T"]), Stopped = Convert.ToInt32(r["S"]) != 0 };
                    foreach (var s in Convert.ToString(r["Days"]).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        DateTime d;
                        if (DateTime.TryParseExact(s, Offers.DayFormat, Inv, DateTimeStyles.None, out d)) o.Days.Add(d);
                    }
                    var st = Offers.StateOf(o, now);
                    if (!chkAll.Checked && (st == Offers.State.Ended || st == Offers.State.Stopped) && o.Id != select) continue;
                    view.Rows.Add(o.Id, Convert.ToString(r["Title"]), Offers.StateText(st), Offers.Summary(o.Days, o.From, o.To), Convert.ToInt32(r["N"]), Convert.ToString(r["ByName"]));
                }
                list.DataSource = view;
                list.Columns["رقم"].FillWeight = 40;
                list.Columns["الاسم"].FillWeight = 120;
                list.Columns["الحالة"].FillWeight = 70;
                list.Columns["الأيام والساعات"].FillWeight = 320;
                list.Columns["الأصناف"].FillWeight = 50;
                list.Columns["أضافه"].FillWeight = 70;
                foreach (DataGridViewRow gr in list.Rows)
                {
                    string st = Convert.ToString(gr.Cells["الحالة"].Value);
                    gr.Cells["الحالة"].Style.ForeColor = st == "فعّال الآن" ? Color.ForestGreen : st == "قادم" ? Color.RoyalBlue : st == "موقوف" ? Color.Firebrick : Color.Gray;
                    gr.Cells["الحالة"].Style.Font = new Font("Segoe UI", 12, FontStyle.Bold);
                    if (st == "منتهٍ" || st == "موقوف") gr.DefaultCellStyle.ForeColor = Color.Gray;
                }
                list.ClearSelection();
                if (select > 0)
                    foreach (DataGridViewRow gr in list.Rows)
                        if (Convert.ToInt32(gr.Cells["رقم"].Value) == select) { gr.Selected = true; list.CurrentCell = gr.Cells["الاسم"]; break; }
            }
            finally { loading = false; }
        }

        void ListPicked()
        {
            if (loading || list.CurrentRow == null || !list.CurrentRow.Selected) return;
            int id = Convert.ToInt32(list.CurrentRow.Cells["رقم"].Value);
            if (id == cur.Id) return;
            if (dirty && !UI.Confirm(this, "العرض الحالي فيه تعديلات لم تُحفظ.\nتركها وفتح العرض رقم " + id + "؟"))
            {
                BeginInvoke(new Action(() => Reload(cur.Id)));
                return;
            }
            var o = Offers.Load(id);
            if (o != null) ShowOffer(o);
        }

        // ---------------- المحرّر ----------------
        void ShowOffer(Offers.Offer o)
        {
            loading = true;
            try
            {
                cur = o;
                txtTitle.Text = o.Title;
                cal.SetDays(o.Days);
                rdHours.Checked = !o.WholeDay; rdWhole.Checked = o.WholeDay;
                if (!o.WholeDay)
                {
                    dtFrom.Value = DateTime.Today.AddMinutes(Offers.Minutes(o.From, 18 * 60));
                    dtTo.Value = DateTime.Today.AddMinutes(Math.Min(Offers.Minutes(o.To, 21 * 60), 23 * 60 + 59));
                }
                HoursEnabled();
                grid.Rows.Clear();
                foreach (var i in o.Items) AddRow(i.ProductId, i.Name, i.Current, i.Price, i.CostSyp);
                ShowDays();
                txtSearch.Clear();
                btnStop.Text = o.Stopped ? "إعادة تشغيل العرض" : "إيقاف العرض الآن";
                Head();
            }
            finally { loading = false; }
            dirty = false;
            lblStatus.Text = "";
        }

        void Head()
        {
            if (cur.Id == 0) { lblHead.Text = "عرض جديد — اختر الأيام والأصناف ثم احفظ"; return; }
            var st = Offers.StateOf(cur, Clock.Now);
            lblHead.Text = "العرض رقم " + cur.Id + (cur.Title == "" ? "" : ": " + cur.Title) + "   —   " + Offers.StateText(st) +
                           (Offers.SoldLines(cur.Id) > 0 ? "   —   بيع منه " + Offers.SoldLines(cur.Id) + " سطر" : "");
        }

        void NewOffer()
        {
            if (dirty && !UI.Confirm(this, "العرض الحالي فيه تعديلات لم تُحفظ.\nتركها وبدء عرض جديد؟")) return;
            list.ClearSelection();
            ShowOffer(new Offers.Offer());
            txtTitle.Focus();
        }

        void CopyOffer()
        {
            if (cur.Id == 0) { UI.Warn(this, "اختر عرضاً محفوظاً من القائمة أولاً."); return; }
            if (dirty && !UI.Confirm(this, "العرض الحالي فيه تعديلات لم تُحفظ.\nتركها ونسخ العرض؟")) return;
            var o = Offers.Load(cur.Id);
            if (o == null) return;
            o.Id = 0; o.Days.Clear(); o.Stopped = false;
            o.Title = o.Title == "" ? "" : o.Title + " (نسخة)";
            list.ClearSelection();
            ShowOffer(o);
            dirty = true;
            lblStatus.ForeColor = Color.FromArgb(31, 78, 120);
            lblStatus.Text = "نُسخت الأصناف والأسعار والساعات. اختر الأيام الجديدة من التقويم ثم احفظ.";
        }

        // ---------------- البحث والإضافة ----------------
        sealed class HitItem
        {
            public int Id; public string Text;
            public override string ToString() { return Text; }
        }

        void ShowHits()
        {
            lstHits.BeginUpdate();
            lstHits.Items.Clear();
            foreach (var h in search.Search(txtSearch.Text, 30))
            {
                DataRow p = byId[h.Id];
                lstHits.Items.Add(new HitItem { Id = h.Id, Text = h.Name + "   —   " + Money.F(Db.D(p["Sell"])) + " ل.س" });
            }
            if (lstHits.Items.Count > 0) lstHits.SelectedIndex = 0;
            lstHits.EndUpdate();
        }

        void SearchKey(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Down && lstHits.Items.Count > 0) { e.Handled = true; lstHits.Focus(); return; }
            if (e.KeyCode != Keys.Enter) return;
            e.Handled = true; e.SuppressKeyPress = true;
            string q = txtSearch.Text.Trim();
            if (q == "") return;
            var hits = search.Search(q, 30);
            var clear = SmartSearch.Clear(hits);
            if (clear != null) { AddProduct(clear.Id); return; }
            if (hits.Count == 0) { Status("لا يوجد صنف بهذا الاسم أو الباركود: " + q, true); txtSearch.SelectAll(); return; }
            lstHits.Focus();     // عدة نتائج: يختار المستخدم بالأسهم ثم Enter
        }

        void AddHit()
        {
            if (lstHits.SelectedItem is HitItem h) AddProduct(h.Id);
        }

        /// <summary>يضيف الصنف للعرض (أو ينتقل لسطره إن كان موجوداً) ويضع المؤشر في خانة سعر العرض.</summary>
        public bool AddProduct(int id, double price = 0, bool focus = true)
        {
            DataRow p;
            if (!byId.TryGetValue(id, out p)) return false;
            string name = Convert.ToString(p["Name"]);
            foreach (DataGridViewRow r in grid.Rows)
                if (Convert.ToInt32(r.Cells["Pid"].Value) == id)
                {
                    if (focus) { grid.CurrentCell = r.Cells["Offer"]; grid.Focus(); }
                    Status("\"" + name + "\" موجود في العرض.", false);
                    ResetSearch();
                    return false;
                }
            if (Convert.ToInt32(p["OP"]) != 0) { Status("\"" + name + "\" يُسعَّر عند البيع (مبلغ يُكتب بالفاتورة)، فلا يدخل في العروض.", true); ResetSearch(); return false; }
            double sell = Db.D(p["Sell"]);
            if (sell <= 0) { Status("\"" + name + "\" بلا سعر بيع. سعّره من شاشة الأصناف أولاً.", true); ResetSearch(); return false; }
            int idx = AddRow(id, name, sell, price, Offers.CostSyp(Db.D(p["Cost"]), Convert.ToString(p["Cur"])));
            Dirty();
            ResetSearch();
            if (focus) { grid.CurrentCell = grid.Rows[idx].Cells["Offer"]; grid.Focus(); grid.BeginEdit(true); }
            Status("أُضيف \"" + name + "\". اكتب سعر العرض أو نسبة التخفيض.", false);
            return true;
        }

        void ResetSearch() { txtSearch.Clear(); lstHits.Items.Clear(); }

        int AddRow(int id, string name, double current, double price, double cost)
        {
            int idx = grid.Rows.Add(id, name, Money.F(current), price > 0 ? price.ToString("0.##", Inv) : "", "", cost > 0 ? cost.ToString("#,0", Inv) : "", "");
            grid.Rows[idx].Tag = new double[] { current, cost };
            Refresh(grid.Rows[idx], true);
            return idx;
        }

        static double Parse(object v) { return Db.Num(Convert.ToString(v)); }

        /// <summary>يحسب النسبة من السعر (أو العكس) ويكتب الملاحظة ولونها.</summary>
        void Refresh(DataGridViewRow r, bool fromPrice)
        {
            var info = (double[])r.Tag;
            double current = info[0], cost = info[1];
            double price = Parse(r.Cells["Offer"].Value);
            if (fromPrice)
                r.Cells["Pct"].Value = price > 0 && current > 0 ? Math.Round((1 - price / current) * 100, 1).ToString("0.#", Inv) : "";
            string note = ""; Color col = Color.Empty;
            if (price <= 0) { note = "اكتب سعر العرض"; col = Color.DarkOrange; }
            else if (Money.TooBig(price)) { note = "رقم غير منطقي"; col = Color.Firebrick; }
            else if (cost > 0 && price < cost - Money.Eps) { note = "⚠ أقل من سعر الشراء" + (showCost ? "" : " (خسارة)"); col = Color.Firebrick; }
            else if (price >= current - Money.Eps) { note = "ليس تخفيضاً (أعلى أو مساوٍ للسعر الحالي)"; col = Color.DarkOrange; }
            else note = "توفير " + Money.F(current - price) + " ل.س";
            r.Cells["Note"].Value = note;
            r.Cells["Note"].Style.ForeColor = col == Color.Empty ? Color.ForestGreen : col;
        }

        void CellEdited(int row, string col)
        {
            if (row < 0 || loading) return;
            var r = grid.Rows[row];
            if (col == "Pct")
            {
                double pct = Parse(r.Cells["Pct"].Value);
                double current = ((double[])r.Tag)[0];
                if (pct > 0 && pct < 100) r.Cells["Offer"].Value = Packs.Round5(current * (1 - pct / 100)).ToString("0.##", Inv);
                Refresh(r, true);
            }
            else if (col == "Offer") Refresh(r, true);
            Dirty();
        }

        void RemoveRow()
        {
            if (grid.CurrentRow == null) return;
            string name = Convert.ToString(grid.CurrentRow.Cells["Name"].Value);
            grid.Rows.Remove(grid.CurrentRow);
            Dirty();
            Status("حُذف \"" + name + "\" من العرض (يُحفظ عند حفظ العرض).", false);
        }

        /// <summary>كل نكهات الصنف الرئيسي للسطر الحالي، بنفس سعر عرضه.</summary>
        void AddGroup()
        {
            if (grid.CurrentRow == null) { Status("اختر سطراً لصنف من مجموعة نكهات.", true); return; }
            int pid = Convert.ToInt32(grid.CurrentRow.Cells["Pid"].Value);
            DataRow p;
            if (!byId.TryGetValue(pid, out p) || Convert.ToInt32(p["G"]) == 0) { Status("هذا الصنف ليس ضمن مجموعة نكهات.", true); return; }
            int g = Convert.ToInt32(p["G"]);
            double price = Parse(grid.CurrentRow.Cells["Offer"].Value);
            int n = 0;
            foreach (DataRow s in products.Rows)
                if (Convert.ToInt32(s["G"]) == g && AddProduct(Convert.ToInt32(s["Id"]), price, false)) n++;
            Status(n == 0 ? "كل نكهات المجموعة موجودة في العرض." : "أُضيفت " + n + " نكهة بسعر " + (price > 0 ? Money.F(price) : "(اكتبه)") + ".", false);
        }

        void Status(string msg, bool warn)
        {
            lblStatus.ForeColor = warn ? Color.Firebrick : Color.DimGray;
            lblStatus.Text = msg;
            if (warn) System.Media.SystemSounds.Beep.Play();
        }

        // ---------------- الحفظ ----------------
        /// <summary>يجمع العرض من الشاشة. null + رسالة إن كان فيه ما يمنع الحفظ.</summary>
        Offers.Offer Collect(out string problem)
        {
            problem = null;
            if (grid.IsCurrentCellInEditMode) grid.EndEdit();
            var o = new Offers.Offer { Id = cur.Id, Title = txtTitle.Text.Trim(), Stopped = cur.Stopped, From = FromText, To = ToText };
            foreach (var d in cal.Days) o.Days.Add(d);
            if (o.Days.Count == 0) { problem = "اختر يوماً واحداً على الأقل من التقويم."; return null; }
            if (!o.Days.Any(d => d >= Clock.Today)) { problem = "كل أيام العرض مضت. اختر يوماً من اليوم فما بعد."; return null; }
            if (!o.WholeDay && o.FromMin >= o.ToMin) { problem = "ساعة النهاية يجب أن تكون بعد ساعة البداية في نفس اليوم (لا يعبر العرض منتصف الليل)."; return null; }
            if (grid.Rows.Count == 0) { problem = "أضف صنفاً واحداً على الأقل للعرض."; return null; }
            foreach (DataGridViewRow r in grid.Rows)
            {
                double price = Money.R(Parse(r.Cells["Offer"].Value));
                string name = Convert.ToString(r.Cells["Name"].Value);
                if (!Money.Pos(price)) { problem = "اكتب سعر العرض لـ \"" + name + "\"."; grid.CurrentCell = r.Cells["Offer"]; return null; }
                if (Money.TooBig(price)) { problem = "سعر العرض لـ \"" + name + "\": " + Money.TooBigText(price); grid.CurrentCell = r.Cells["Offer"]; return null; }
                var info = (double[])r.Tag;
                o.Items.Add(new Offers.Item { ProductId = Convert.ToInt32(r.Cells["Pid"].Value), Name = name, Price = price, Current = info[0], CostSyp = info[1] });
            }
            return o;
        }

        /// <summary>يحفظ العرض. يعيد true إن حُفظ (للاختبار: confirm يجيب عن سؤال التحذيرات).</summary>
        public bool SaveOffer(Func<string, bool> confirm = null)
        {
            string problem;
            var o = Collect(out problem);
            if (o == null) { UI.Warn(this, problem); return false; }

            var clash = Offers.Overlaps(o);
            if (clash.Count > 0)
            {
                UI.Warn(this, "لا يمكن الحفظ: هذه الأصناف عليها عرض آخر في نفس اليوم والساعات:\n\n" + string.Join("\n", clash.Take(15)) +
                              (clash.Count > 15 ? "\n... و" + (clash.Count - 15) + " غيرها" : "") +
                              "\n\nغيّر الأيام أو الساعات، أو احذف الصنف من أحد العرضين.");
                return false;
            }

            var warns = new List<string>();
            foreach (var i in o.Items)
            {
                if (i.CostSyp > 0 && i.Price < i.CostSyp - Money.Eps)
                    warns.Add("• " + i.Name + ": سعر العرض " + Money.F(i.Price) + " أقل من سعر الشراء" + (showCost ? " " + Money.F(i.CostSyp) : "") + " (خسارة)");
                else if (i.Price >= i.Current - Money.Eps)
                    warns.Add("• " + i.Name + ": سعر العرض " + Money.F(i.Price) + " ليس أقل من السعر الحالي " + Money.F(i.Current));
            }
            if (warns.Count > 0)
            {
                string msg = "تنبيه:\n\n" + string.Join("\n", warns.Take(20)) + (warns.Count > 20 ? "\n..." : "") + "\n\nحفظ العرض رغم ذلك؟";
                if (!(confirm != null ? confirm(msg) : UI.Confirm(this, msg))) return false;
            }

            int id;
            try { id = Offers.Save(o); }
            catch (Exception ex) { UI.Warn(this, "تعذّر حفظ العرض: " + ex.Message); return false; }
            dirty = false;
            Reload(id);
            var saved = Offers.Load(id);
            if (saved != null) ShowOffer(saved);
            lblStatus.ForeColor = Color.ForestGreen;
            lblStatus.Text = "✓ حُفظ العرض رقم " + id + ": " + Offers.Summary(saved.Days, saved.From, saved.To);
            return true;
        }

        void ToggleStop()
        {
            if (cur.Id == 0) { UI.Warn(this, "اختر عرضاً محفوظاً من القائمة أولاً."); return; }
            bool stop = !cur.Stopped;
            string q = stop
                ? "إيقاف العرض" + (cur.Title == "" ? " رقم " + cur.Id : " «" + cur.Title + "»") + " الآن؟\n\nيتوقف فوراً، ولا يعمل في أيامه القادمة أيضاً حتى تعيد تشغيله.\nالفواتير التي بيعت به لا تتغيّر."
                : "إعادة تشغيل العرض" + (cur.Title == "" ? " رقم " + cur.Id : " «" + cur.Title + "»") + "؟\nيعمل من جديد في أيامه وساعاته المحددة.";
            if (!UI.Confirm(this, q)) return;
            if (!stop)
            {
                var o = Offers.Load(cur.Id);
                o.Stopped = false;
                var clash = Offers.Overlaps(o);
                if (clash.Count > 0) { UI.Warn(this, "لا يمكن إعادة تشغيله: أصناف منه في عرض آخر بنفس الوقت:\n\n" + string.Join("\n", clash.Take(15))); return; }
            }
            Offers.SetStopped(cur.Id, cur.Title, stop);
            int id = cur.Id;
            dirty = false;
            Reload(id);
            ShowOffer(Offers.Load(id));
        }

        void DeleteOffer()
        {
            if (cur.Id == 0) { UI.Warn(this, "اختر عرضاً محفوظاً من القائمة أولاً."); return; }
            long sold = Offers.SoldLines(cur.Id);
            if (sold > 0)
            {
                UI.Warn(this, "لا يمكن حذف هذا العرض: بيع منه " + sold + " سطر في الفواتير.\nلإنهائه استعمل «إيقاف العرض الآن».");
                return;
            }
            if (!UI.Confirm(this, "حذف العرض" + (cur.Title == "" ? " رقم " + cur.Id : " «" + cur.Title + "»") + " نهائياً؟\n(لم يُبع منه شيء، ويبقى أثره في سجل التعديلات.)")) return;
            Offers.Delete(cur.Id, cur.Title);
            dirty = false;
            Reload(0);
            ShowOffer(new Offers.Offer());
        }

        // ---------------- للاختبار ----------------
        public DayPicker Calendar { get { return cal; } }
        public DataGridView Items { get { return grid; } }
        public DataGridView OffersList { get { return list; } }
        public TextBox TitleBox { get { return txtTitle; } }
        public TextBox SearchBox { get { return txtSearch; } }
        public void SetHours(string from, string to)
        {
            if (from == null) { rdWhole.Checked = true; return; }
            rdHours.Checked = true;
            dtFrom.Value = DateTime.Today.AddMinutes(Offers.Minutes(from, 0));
            dtTo.Value = DateTime.Today.AddMinutes(Offers.Minutes(to, 0));
        }
        public void SetPrice(int row, string col, string v) { grid.Rows[row].Cells[col].Value = v; CellEdited(row, col); }
        public int CurrentId { get { return cur.Id; } }
        public string StatusText { get { return lblStatus.Text; } }
        public string SummaryText { get { return lblSummary.Text; } }
        public void OpenOffer(int id) { var o = Offers.Load(id); if (o != null) { dirty = false; ShowOffer(o); } }
        public void Copy() { CopyOffer(); }
        public void NewBlank() { dirty = false; ShowOffer(new Offers.Offer()); }
    }
}
