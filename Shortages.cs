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
    /// حدّا الطلب لكل صنف: الأدنى (متى يُطلب) والأعلى (إلى كم)، والكمية المطلوبة الآن. الطلب من الموردين أسبوعي.
    /// يُحسبان عند العرض من مبيع آخر 28 يوماً ولا يُخزَّنان: يتبعان المبيع كل يوم، بلا أسطر في سجل التعديلات.
    /// المخزَّن في Products هو المكتوب باليد فقط:
    ///   MinStock وحده (من شاشة الأصناف): أقل حدّ مقبول، والمبيع الأكثر يرفعه.
    ///   MinStock و MaxStock معاً (من صفحة النواقص): ثابتان كما كُتبا. كلاهما 0: الصنف لا يُطلب.
    /// أصناف السعر المفتوح والبضاعة بالقيمة لا تُعدّ بالقطع، فلا حدود لها.
    /// </summary>
    public static class Reorder
    {
        public const int WindowDays = 28;
        const int WeekDays = 7, LeadDays = 1;       // بين طلبين أسبوع، ويوم حتى تصل البضاعة
        // مبيع الأسبوع يتأرجح حول معدله بقدر جذره، فالاحتياط 1.5 من الجذر. جُرّب على مبيعات كانون الأول 2026:
        // يضيع 4% من المبيع بسبب النفاد، مقابل 10% لقاعدة "الأدنى أسبوع والأعلى أسبوعان" بنفس قيمة المخزون تقريباً.
        const double Safety = 1.5;

        static double Round(double v) { return Math.Round(v, MidpointRounding.AwayFromZero); }
        static string Text(DateTime d) { return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
        static DateTime Day(object o) { return DateTime.ParseExact(Convert.ToString(o).Substring(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture); }
        static DateTime Earlier(DateTime a, DateTime b) { return a < b ? a : b; }

        public sealed class Line
        {
            public int Id, GroupId, Pack, Days, Cycle = WeekDays;   // Pack: قطع العلبة (0 غير معروف). Cycle: كل كم يوم يُشترى
            public string Name, Category;
            public double Stock, Cost;                              // المخزون بالقطع، وسعر شراء القطعة بالليرة
            public double Sold, Week;                               // مبيع Days يوماً، ومعدله بالأسبوع
            public double TypedMin;
            public double? TypedMax;
            public double Min, Max;                                 // المعمول بهما. كلاهما 0: لا حدّ (لم يُبع) أو لا يُطلب

            public bool NoOrder { get { return TypedMax == 0 && TypedMin <= 0; } }
            public bool Typed { get { return TypedMax != null || TypedMin > 0; } }
            /// <summary>أقل من قطعة بالأسبوع ولم يكتب له أحد حدّاً: لا يزاحم المطلوب الأهم.</summary>
            public bool Slow { get { return Week < 1 && !Typed; } }

            /// <summary>ما بين الحدّين: مبيع المدة بين طلبين.</summary>
            double Gap { get { return Math.Max(1, Round(Week * Cycle / WeekDays)); } }

            /// <summary>الحدّان من المبيع وحده (صفران إن لم يُبع).</summary>
            public void Computed(out double min, out double max)
            {
                min = max = 0;
                if (Week <= 0) return;
                double need = Week * (Cycle + LeadDays) / WeekDays;     // المتوقع بيعه حتى يصل الطلب القادم
                min = Week < 1 ? 1 : Math.Max(1, Round(need + Safety * Math.Sqrt(need)));
                max = min + Gap;
            }

            public void SetLimits()
            {
                Computed(out Min, out Max);
                if (NoOrder) Min = Max = 0;
                else if (TypedMax != null) { Min = TypedMin; Max = Math.Max(TypedMax.Value, Min); }
                else if (TypedMin > Min) { Min = TypedMin; Max = Min + Gap; }
            }

            /// <summary>حدّ كُتب باليد (null = مُسح، فيعود الحدّان محسوبين). الحد الآخر يبقى إن اتّسع للمكتوب، وإلا يتبعه.</summary>
            public void SetTyped(bool isMin, double? v)
            {
                if (v == null) { TypedMin = 0; TypedMax = null; }
                else if (isMin) { TypedMax = TypedMax > v ? TypedMax : v + Gap; TypedMin = v.Value; }
                else
                {
                    TypedMin = v > Min ? Min : v <= 1 ? 0 : Math.Min(v.Value - 1, Math.Max(1, Round(v.Value * Min / Max)));
                    TypedMax = v;
                }
                SetLimits();
            }

            /// <summary>كم يُطلب الآن: ما يوصل المخزون إلى الحد الأعلى، بعلب كاملة إن عُرف حجمها. 0 = لا يلزم.
            /// المخزون السالب خطأ عدّ، فيُحسب صفراً.</summary>
            public double Order
            {
                get
                {
                    double have = Math.Max(0, Stock), need = Max - have;
                    if (Stock > Min || need <= 0) return 0;
                    if (Pack <= 1) return Math.Ceiling(need);
                    double packs = Math.Max(1, Round(need / Pack));
                    while (have + packs * Pack <= Min && have + packs * Pack < Max) packs++;    // بعد وصوله يخرج الصنف من النواقص
                    return packs * Pack;
                }
            }
        }

        struct Buy { public DateTime Day; public double Qty, Pack; }

        /// <summary>كل الأصناف التي تُعدّ بالقطع، بحدّيها ومبيعها.</summary>
        public static List<Line> Load()
        {
            DateTime today = Clock.Today, from = today.AddDays(-WindowDays), newer = DateTime.MaxValue;
            string a = Text(from), b = Text(today);
            double rate = Db.Rate;

            // اليوم لم ينتهِ، فلا يدخل في المعدل. FirstOwn: بلا أسطر البيع السريع (بباركود)، فهي تُربط بصنف أُضيف بعدها
            var sales = Map("SELECT si.ProductId AS Id, MIN(s.Date) AS First, MIN(CASE WHEN IFNULL(si.Barcode,'')='' THEN s.Date END) AS FirstOwn, MAX(s.Date) AS Last, " +
                            "TOTAL(CASE WHEN s.Date>=@p0 AND s.Date<@p1 THEN si.Qty END) AS Qty, COUNT(DISTINCT CASE WHEN s.Date>=@p0 AND s.Date<@p1 THEN s.Id END) AS Bills " +
                            "FROM SaleItems si JOIN Sales s ON s.Id=si.SaleId WHERE si.ProductId>0 GROUP BY si.ProductId", a, b);
            var returns = Map("SELECT i.ProductId AS Id, TOTAL(i.Qty) AS Qty FROM SaleReturnItems i JOIN SaleReturns r ON r.Id=i.ReturnId " +
                              "WHERE i.ProductId>0 AND r.Date>=@p0 AND r.Date<@p1 GROUP BY i.ProductId", a, b);
            var packs = Map("SELECT ProductId AS Id, MAX(Pieces) AS Pieces FROM PackBarcodes GROUP BY ProductId");
            var buys = new Dictionary<int, List<Buy>>();
            foreach (DataRow r in Db.Query("SELECT i.ProductId AS Id, p.Date, i.Qty, i.PackPieces FROM PurchaseItems i JOIN Purchases p ON p.Id=i.PurchaseId " +
                                           "WHERE i.ProductId>0 AND i.Qty>0 ORDER BY p.Date, i.Id").Rows)
            {
                int id = Convert.ToInt32(r["Id"]);
                if (!buys.TryGetValue(id, out var l)) buys[id] = l = new List<Buy>();
                l.Add(new Buy { Day = Day(r["Date"]), Qty = Db.D(r["Qty"]), Pack = Db.D(r["PackPieces"]) });
            }

            var all = new List<Line>();
            // من الأحدث إلى الأقدم: تاريخ إضافة الصنف غير مسجّل، ويُعرف من أول بيع لصنف أحدث منه (كان هو مضافاً قبله)
            foreach (DataRow r in Db.Query("SELECT p.Id + 0 AS Id, p.Name, IFNULL(p.Category,'') AS Category, IFNULL(p.Stock,0) AS Stock, IFNULL(p.MinStock,0) AS MinStock, p.MaxStock, " +
                                           "IFNULL(p.GroupId,0) AS GroupId, IFNULL(p.CostPrice,0) AS CostPrice, p.CostCurrency FROM Products p " +
                                           "WHERE IFNULL(p.OpenPrice,0)=0 AND p." + ValueGoods.NotInGroup + " ORDER BY p.Id DESC").Rows)
            {
                var x = new Line
                {
                    Id = Convert.ToInt32(r["Id"]), Name = Convert.ToString(r["Name"]), Category = Convert.ToString(r["Category"]), GroupId = Convert.ToInt32(r["GroupId"]),
                    Stock = Math.Round(Db.D(r["Stock"]), 3), Cost = Db.D(r["CostPrice"]) * (Convert.ToString(r["CostCurrency"]) == "USD" ? rate : 1),
                    TypedMin = Math.Max(0, Db.D(r["MinStock"])), TypedMax = r["MaxStock"] is DBNull ? (double?)null : Math.Max(0, Db.D(r["MaxStock"])),
                };
                sales.TryGetValue(x.Id, out DataRow s);
                buys.TryGetValue(x.Id, out List<Buy> bought);
                returns.TryGetValue(x.Id, out DataRow back);
                packs.TryGetValue(x.Id, out DataRow pack);

                DateTime since = bought == null ? newer : Earlier(newer, bought[0].Day);
                if (s != null)
                {
                    if (!(s["FirstOwn"] is DBNull)) newer = Earlier(newer, Day(s["FirstOwn"]));
                    since = Earlier(Earlier(since, newer), Day(s["First"]));
                    DateTime start = Earlier(since, today.AddDays(-WeekDays)), end = today;
                    if (start < from) start = from;
                    // نفد وتوقف بيعه: أيام النفاد لا تُحسب عليه، وإلا نزل معدله وغاب عن الطلب وهو مطلوب
                    if (x.Stock <= 0 && Convert.ToInt32(s["Bills"]) >= 3) end = Earlier(today, Day(s["Last"]).AddDays(1));
                    x.Days = Math.Max(WeekDays, (end - start).Days);
                    x.Sold = Math.Max(0, Db.D(s["Qty"]) - (back == null ? 0 : Db.D(back["Qty"])));
                    x.Week = x.Sold * WeekDays / x.Days;      // الضرب أولاً: 10 قطع في 28 يوماً = 2.5 تماماً
                }
                if (bought != null) x.Cycle = CycleOf(bought, from, today);
                if (pack != null) x.Pack = (int)Round(Db.D(pack["Pieces"]));
                if (x.Pack <= 1 && bought != null) x.Pack = (int)Round(bought.Where(y => y.Pack > 1).Select(y => y.Pack).LastOrDefault());
                all.Add(x);
            }

            // علبة غير مسجّلة: حجم علبة إخوته في نفس الصنف الرئيسي إن اتفقوا، وإلا القاسم المشترك لما اشتُري منه
            var sizes = all.Where(x => x.Pack > 1 && x.GroupId > 0).GroupBy(x => x.GroupId).Where(g => g.Select(x => x.Pack).Distinct().Count() == 1).ToDictionary(g => g.Key, g => g.First().Pack);
            foreach (var x in all)
            {
                if (x.Pack <= 1) x.Pack = sizes.TryGetValue(x.GroupId, out int n) ? n : buys.TryGetValue(x.Id, out var l) ? CommonSize(l) : 0;
                x.SetLimits();
            }
            return all;
        }

        static Dictionary<int, DataRow> Map(string sql, params object[] p)
        {
            var d = new Dictionary<int, DataRow>();
            foreach (DataRow r in Db.Query(sql, p).Rows) d[Convert.ToInt32(r["Id"])] = r;
            return d;
        }

        /// <summary>كل كم يوم يُشترى: أسبوع، إلا ما يُشترى فعلاً كل يوم أو يومين (لبن، لبنة) فحدّا أسبوع يفسدانه.</summary>
        static int CycleOf(List<Buy> bought, DateTime from, DateTime today)
        {
            var days = bought.Where(x => x.Day >= from).Select(x => x.Day).Distinct().ToList();
            if (days.Count < 3 || (today - days[0]).Days > 3 * days.Count) return WeekDays;     // قليل، أو توقف
            var gaps = days.Skip(1).Select((d, i) => (d - days[i]).Days).OrderBy(g => g).ToList();
            double middle = (gaps[(gaps.Count - 1) / 2] + gaps[gaps.Count / 2]) / 2.0;
            return middle <= 2 ? Math.Max(1, (int)Round(middle)) : WeekDays;
        }

        /// <summary>القاسم المشترك لآخر خمس كميات اشتُريت (10، 30، 20 ← 10). 0 إن كان أقل من 5 أو اشتُري مرة واحدة.</summary>
        static int CommonSize(List<Buy> bought)
        {
            if (bought.Count < 2) return 0;
            long size = 0;
            foreach (var x in bought.Skip(Math.Max(0, bought.Count - 5)))
            {
                if (x.Qty != Math.Floor(x.Qty)) return 0;
                for (long y = (long)x.Qty; y != 0;) { long t = size % y; size = y; y = t; }
            }
            return size >= 5 ? (int)size : 0;
        }

        /// <summary>يتغيّر مع كل بيع وشراء وتعديل مخزون أو حدّ، ومع كل يوم: به تعرف الصفحة المفتوحة أن أرقامها قديمة.</summary>
        public static string Stamp()
        {
            return Text(Clock.Today) + Db.Scalar("SELECT '|' || COUNT(*) || '|' || TOTAL(Stock*Id) || '|' || TOTAL(MinStock*Id) || '|' || TOTAL(IFNULL(MaxStock,-1)*Id) || '|' || " +
                                                 "(SELECT IFNULL(MAX(Id),0) FROM SaleItems) || '|' || (SELECT IFNULL(MAX(Id),0) FROM PurchaseItems) FROM Products");
        }
    }

    /// <summary>صفحة "النواقص والطلبات": ما وصل إلى حدّه الأدنى، وكم يُطلب منه ليصل إلى الأعلى (Reorder). الحدّان يُكتبان هنا لمن يريد غير المحسوب.</summary>
    public class ShortagesForm : Form
    {
        const double TooBig = 100000;       // ما فوقه باركود أو خطأ كتابة
        const int ViewAll = 2, ViewSlow = 1;
        static readonly Color TypedBlue = Color.FromArgb(0, 70, 190);

        readonly DataGridView grid = new DataGridView();
        readonly TextBox txtSearch = new TextBox { Width = 260, Margin = new Padding(4, 10, 4, 0), PlaceholderText = "بحث في كل الأصناف" };
        readonly ComboBox cmbView = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, Margin = new Padding(4, 10, 4, 0) };
        readonly Label lblSummary = new Label { Dock = DockStyle.Bottom, Padding = new Padding(8, 6, 8, 0), Font = new Font("Segoe UI", 12, FontStyle.Bold) };
        readonly Label lblStatus = new Label { Dock = DockStyle.Bottom, Padding = new Padding(8, 6, 8, 0), Font = new Font("Segoe UI", 11, FontStyle.Bold) };
        readonly Font bold = new Font("Segoe UI", 12, FontStyle.Bold), big = new Font("Segoe UI", 13, FontStyle.Bold);
        readonly UndoStack undo = new UndoStack();
        readonly bool canEdit = Session.Can(Perm.Products), showCost = Session.Can(Perm.Profits);

        Dictionary<int, Reorder.Line> lines = new Dictionary<int, Reorder.Line>();
        DataTable tbl = new DataTable();
        SmartSearch index;
        double rate;
        string stamp;

        public ShortagesForm()
        {
            UI.Rtl(this);
            Text = "النواقص والطلبات";
            WindowState = FormWindowState.Maximized;
            KeyPreview = true;

            UI.SetupGrid(grid, !canEdit);
            grid.AllowUserToAddRows = false;
            grid.MultiSelect = false;
            grid.AutoGenerateColumns = false;
            if (canEdit) grid.EditMode = DataGridViewEditMode.EditOnEnter;
            tbl.Columns.Add("Id", typeof(int));
            Column("Name", "الصنف", 36, typeof(string));
            Column("Category", "القسم", 15, typeof(string));
            Column("Stock", "المخزون", 9, typeof(double));
            Column("Week", "مبيع الأسبوع", 11, typeof(double), "معدل ما بيع منه بالأسبوع خلال آخر " + Reorder.WindowDays + " يوماً", "#,0.#");
            Column("Min", "الحد الأدنى", 10, typeof(double), "عندما ينزل المخزون إليه يُطلب الصنف");
            Column("Max", "الحد الأعلى", 10, typeof(double), "يُطلب من الصنف ما يوصل مخزونه إليه");
            Column("Order", "اطلب", 9, typeof(double), "الحد الأعلى ناقص المخزون، بعلب كاملة إن عُرف حجم العلبة");
            Column("Packs", "علب × قطع", 11, typeof(string), "عدد العلب × قطع العلبة");
            grid.Columns["Name"].DefaultCellStyle.Font = bold;
            grid.Columns["Order"].DefaultCellStyle.Font = big;
            // الترتيب بالضغط على العنوان: للأعمدة التي لا تتغيّر بالكتابة، فلا يقفز السطر من تحت اليد
            foreach (var n in new[] { "Min", "Max", "Order", "Packs" }) grid.Columns[n].SortMode = DataGridViewColumnSortMode.NotSortable;
            foreach (var n in new[] { "Min", "Max" }) grid.Columns[n].ReadOnly = !canEdit;
            grid.CellFormatting += Format;
            grid.CellToolTipTextNeeded += (a, b) => { if (b.RowIndex >= 0 && b.ColumnIndex >= 0) b.ToolTipText = Why(LineOf(b.RowIndex), grid.Columns[b.ColumnIndex].Name); };
            grid.CellParsing += Parse;
            grid.CellEndEdit += (a, b) => SaveLimit(b.RowIndex, grid.Columns[b.ColumnIndex].Name);
            var guarded = new HashSet<Control>();
            grid.EditingControlShowing += (a, b) =>
            {
                if (!(b.Control is TextBox t) || !guarded.Add(t)) return;
                // ماسح بوضع لوحة المفاتيح لا يكتب حدّاً. الحارس يمسح الخانة، والفارغة هنا تعني "محسوب"، فيُعاد ما كان فيها
                ScanField.GuardTyping(t);
                t.KeyPress += (s, e) => { if (e.Handled) grid.CancelEdit(); };
            };

            ScanField.Allow(txtSearch);
            txtSearch.TextChanged += (a, b) => ShowRows(false);
            txtSearch.KeyDown += (a, b) => { if (b.KeyCode == Keys.Enter) { b.SuppressKeyPress = true; txtSearch.SelectAll(); } };     // المسح التالي يحل محل السابق
            cmbView.Items.AddRange(new object[] { "المطلوب الآن", "المطلوب مع قليل البيع", "كل الأصناف" });
            cmbView.SelectedIndex = 0;
            cmbView.SelectedIndexChanged += (a, b) => { if (txtSearch.Text != "") txtSearch.Clear(); else ShowRows(false); };

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, MinimumSize = new Size(0, 62), Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            bar.Controls.Add(UI.Lbl("عرض:"));
            bar.Controls.Add(cmbView);
            bar.Controls.Add(UI.Lbl("بحث:"));
            bar.Controls.Add(txtSearch);
            if (canEdit) bar.Controls.Add(UndoStack.MakeButton(DoUndo));

            var note = new Label
            {
                Dock = DockStyle.Bottom, Padding = new Padding(8, 4, 8, 0), ForeColor = Color.DimGray,
                Text = "الحدّان محسوبان من مبيع آخر " + Reorder.WindowDays + " يوماً ويتجدّدان كل يوم: الأدنى = مبيع أسبوع ويوم مع احتياط، والأعلى = فوقه مبيع أسبوع. ما يُشترى كل يوم أو يومين (كاللبن) يُحسب على ذلك.\n" +
                       "يظهر الصنف عندما ينزل مخزونه إلى الحد الأدنى، و(اطلب) = ما يوصله إلى الحد الأعلى. المخزون السالب (بالأحمر) يُحسب صفراً: عدّ الموجود منه قبل الطلب." +
                       (canEdit ? "\nلتكتب حدّاً بنفسك: الخانتان الصفراوان، فيصير الرقم أزرق ثابتاً. امسحه ليعود محسوباً. الحد الأعلى 0 = لا تطلب هذا الصنف." : "")
            };
            // الارتفاعات من حجم الخط ليتوافق مع تكبير الشاشة، وارتفاع الشرح من عرض النافذة أيضاً: تلتفّ أسطره على شاشة ضيّقة
            Resize += (x, y) => note.Height = TextRenderer.MeasureText(note.Text, note.Font, new Size(ClientSize.Width - note.Padding.Horizontal, 0), TextFormatFlags.WordBreak).Height + 12;
            lblSummary.Height = lblSummary.Font.Height * 2 + 12;
            lblStatus.Height = lblStatus.Font.Height + 12;
            Controls.Add(grid);
            Controls.Add(note);
            Controls.Add(lblSummary);
            Controls.Add(lblStatus);
            Controls.Add(bar);

            KeyDown += (a, b) => { if (b.Control && b.KeyCode == Keys.Z && canEdit && !grid.IsCurrentCellDirty && !txtSearch.Focused) { b.Handled = b.SuppressKeyPress = true; DoUndo(); } };
            // الرجوع إلى الصفحة بعد بيع أو فاتورة شراء في نافذة أخرى: ما وصل لا يبقى في المطلوب
            Activated += (a, b) => { if (!grid.IsCurrentCellDirty && stamp != Reorder.Stamp()) Reload(); };
            Reload();
        }

        void Column(string field, string header, int weight, Type type, string tip = "", string format = "#,0.##")
        {
            tbl.Columns.Add(field, type);
            var c = new DataGridViewTextBoxColumn { Name = field, DataPropertyName = field, HeaderText = header, FillWeight = weight, ReadOnly = true, ToolTipText = tip };
            if (field != "Name" && field != "Category") { c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; c.DefaultCellStyle.Format = format; }
            grid.Columns.Add(c);
        }

        void Reload()
        {
            stamp = Reorder.Stamp();
            rate = Db.Rate;
            lines = Reorder.Load().ToDictionary(x => x.Id);
            index = null;
            ShowRows(true);
            Summarize();
        }

        /// <summary>keepPlace: بعد إعادة الحساب يبقى المستخدم على نفس الصنف والموضع.</summary>
        void ShowRows(bool keepPlace)
        {
            int id = LineOf(grid.CurrentCell?.RowIndex ?? -1)?.Id ?? 0, top = grid.FirstDisplayedScrollingRowIndex;
            string col = grid.CurrentCell?.OwningColumn.Name, q = txtSearch.Text.Trim();

            IEnumerable<Reorder.Line> show;
            if (q != "")
            {
                if (index == null) index = SmartSearch.FromDb();
                show = index.Search(q).Where(h => lines.ContainsKey(h.Id)).Select(h => lines[h.Id]);     // الأقرب أولاً
            }
            else
            {
                show = lines.Values.Where(x => cmbView.SelectedIndex == ViewAll || (x.Order > 0 && (cmbView.SelectedIndex == ViewSlow || !x.Slow)))
                            .OrderBy(x => x.Category, StringComparer.CurrentCulture).ThenByDescending(x => x.Week).ThenBy(x => x.Name, StringComparer.CurrentCulture);
            }
            tbl = tbl.Clone();
            foreach (var x in show)
            {
                DataRow r = tbl.NewRow();
                r["Id"] = x.Id; r["Name"] = x.Name; r["Category"] = x.Category;
                Fill(r, x);
                tbl.Rows.Add(r);
            }
            grid.DataSource = tbl;
            if (q != "" && tbl.Rows.Count == 0) Status("لا يوجد صنف بهذا الاسم أو الباركود. أصناف السعر المفتوح والبضاعة بالقيمة لا تُعدّ بالقطع، فلا تظهر هنا.", true);
            else if (!keepPlace) Status("", false);
            if (!keepPlace || id == 0) return;
            foreach (DataGridViewRow r in grid.Rows)
                if (LineOf(r.Index).Id == id) { grid.CurrentCell = r.Cells[col]; break; }
            if (top > 0 && top < grid.Rows.Count) grid.FirstDisplayedScrollingRowIndex = top;
        }

        static void Fill(DataRow r, Reorder.Line x)
        {
            double order = x.Order;
            r["Stock"] = x.Stock;
            r["Week"] = x.Week > 0 ? x.Week : (object)DBNull.Value;
            r["Min"] = Limit(x, x.Min);
            r["Max"] = Limit(x, x.Max);
            r["Order"] = order > 0 ? order : (object)DBNull.Value;
            r["Packs"] = x.NoOrder ? "لا يُطلب" : order > 0 && x.Pack > 1 ? N(order / x.Pack) + " × " + x.Pack : "";
        }

        /// <summary>الحد كما يظهر: خانة فارغة لصنف بلا حدّ (لم يُبع ولم يُكتب له شيء).</summary>
        static object Limit(Reorder.Line x, double limit) { return x.Max > 0 || x.NoOrder ? limit : (object)DBNull.Value; }

        static string N(double v) { return v.ToString("#,0.##", CultureInfo.CurrentCulture); }

        DataRow RowOf(int i) { return i < 0 || i >= grid.Rows.Count ? null : (grid.Rows[i].DataBoundItem as DataRowView)?.Row; }

        Reorder.Line LineOf(int i)
        {
            DataRow r = RowOf(i);
            return r != null && lines.TryGetValue(Convert.ToInt32(r["Id"]), out var x) ? x : null;
        }

        void Summarize()
        {
            string Part(string title, List<Reorder.Line> l)
            {
                string s = title + ": " + N(l.Count);
                if (!showCost || l.Count == 0) return s;
                double syp = l.Sum(x => x.Order * x.Cost);
                int unknown = l.Count(x => x.Cost <= 0);
                return s + "   |   كلفتها نحو " + N(Math.Round(syp / rate)) + " $ (" + N(Math.Round(syp)) + " ل.س)" + (unknown > 0 ? "، عدا " + unknown + " بلا سعر شراء" : "");
            }
            var due = lines.Values.Where(x => x.Order > 0).ToList();
            lblSummary.Text = Part("أصناف مطلوبة الآن", due.Where(x => !x.Slow).ToList()) + "\n" +
                              Part("ومطلوبة قليلة البيع (أقل من قطعة بالأسبوع)", due.Where(x => x.Slow).ToList());
        }

        void Status(string msg, bool error)
        {
            lblStatus.ForeColor = error ? Color.Firebrick : Color.DarkGreen;
            lblStatus.Text = msg;
        }

        void Format(object sender, DataGridViewCellFormattingEventArgs e)
        {
            var x = LineOf(e.RowIndex);
            if (x == null || e.ColumnIndex < 0) return;
            string col = grid.Columns[e.ColumnIndex].Name;
            if (col == "Min" || col == "Max")
            {
                if (canEdit) e.CellStyle.BackColor = Color.FromArgb(255, 248, 200);
                if (x.TypedMax != null || (col == "Min" && x.TypedMin > 0 && x.Min == x.TypedMin)) { e.CellStyle.ForeColor = e.CellStyle.SelectionForeColor = TypedBlue; e.CellStyle.Font = bold; }
            }
            else if (col == "Stock" && x.Stock <= 0)
            {
                e.CellStyle.ForeColor = e.CellStyle.SelectionForeColor = Color.Firebrick;
                e.CellStyle.Font = bold;
                if (x.Stock < 0) e.CellStyle.BackColor = Color.FromArgb(252, 220, 215);
            }
            else if (col == "Order" && x.Order > 0) e.CellStyle.BackColor = Color.FromArgb(214, 238, 214);
        }

        /// <summary>تلميح الخلية: من أين جاء الرقم.</summary>
        static string Why(Reorder.Line x, string col)
        {
            if (x == null || col == "Name" || col == "Category") return "";
            if (col == "Stock") return x.Stock < 0 ? "بيع منه أكثر مما هو مسجّل. عدّ الموجود واكتبه، فقد يكون المطلوب أقل." : "";
            string s = x.Week > 0 ? "بيع منه " + N(x.Sold) + " خلال " + x.Days + (x.Days <= 10 ? " أيام" : " يوماً") + "، أي " + N(Math.Round(x.Week, 1)) + " بالأسبوع." : "لم يُبع خلال آخر " + Reorder.WindowDays + " يوماً.";
            if (x.Week > 0 && x.Cycle <= 2) s += "\nيُشترى كل " + (x.Cycle == 1 ? "يوم" : "يومين") + "، فحدّاه لهذه المدة لا لأسبوع.";
            x.Computed(out double min, out double max);
            if (x.NoOrder) s += "\nالحد الأعلى 0 مكتوب باليد: لا يُطلب.";
            else if (x.TypedMax != null) s += "\nالحدّان مكتوبان باليد.";
            else if (x.TypedMin > 0) s += "\nالحد الأدنى المكتوب في شاشة الأصناف " + N(x.TypedMin) + (x.TypedMin < x.Min ? " أقل من حاجة المبيع، فرُفع." : ".");
            if (x.Typed && max > 0) s += "\nالمحسوب من المبيع: " + N(min) + " و" + N(max) + ".";
            return s;
        }

        /// <summary>يقبل الأرقام العربية، والخانة الفارغة. ما ليس رقماً لا يصير صفراً (الصفر في الأعلى = لا يُطلب).</summary>
        void Parse(object sender, DataGridViewCellParsingEventArgs e)
        {
            string s = Convert.ToString(e.Value).Trim();
            double v = Db.Num(s);
            e.ParsingApplied = true;
            if (s == "") e.Value = DBNull.Value;
            else if (v != 0 || s.All(ch => "0٠۰.,٫".IndexOf(ch) >= 0)) e.Value = v;
            else
            {
                e.Value = RowOf(e.RowIndex)[grid.Columns[e.ColumnIndex].Name];
                Status("\"" + s + "\" ليس رقماً، فبقي الحد كما كان.", true);
            }
        }

        void SaveLimit(int i, string col)
        {
            DataRow r = RowOf(i);
            var x = LineOf(i);
            if (!canEdit || x == null || (col != "Min" && col != "Max")) return;
            object was = Limit(x, col == "Min" ? x.Min : x.Max);
            double? v = r[col] is DBNull ? (double?)null : Math.Round(Db.D(r[col]), 2);
            if (v == (was is DBNull ? (double?)null : (double)was)) return;
            if (v < 0 || v > TooBig)
            {
                r[col] = was;
                Status(N(v.Value) + " ليس حدّاً معقولاً، فبقي الحد كما كان.", true);
                return;
            }

            double oldMin = x.TypedMin;
            double? oldMax = x.TypedMax;
            x.SetTyped(col == "Min", v);
            if (x.TypedMin != oldMin || x.TypedMax != oldMax)
            {
                try
                {
                    bool upToDate = stamp == Reorder.Stamp();      // بيع جرى أثناء الكتابة: تبقى العلامة قديمة فتُعاد القراءة
                    var ch = Db.TableChange.Begin("Products");
                    using (Audit.Scope("حدّا الطلب: " + x.Name))
                        Db.Exec("UPDATE Products SET MinStock=@p0, MaxStock=@p1 WHERE Id=@p2", x.TypedMin, x.TypedMax, x.Id);
                    undo.Push("حدّا " + x.Name, ch.End());
                    if (upToDate) stamp = Reorder.Stamp();
                    Status("✓ \"" + x.Name + "\": " + (x.NoOrder ? "لن يُطلب (الحد الأعلى 0)." : x.TypedMax != null ? "الحد الأدنى " + N(x.Min) + " والأعلى " + N(x.Max) + "، ثابتان كما كُتبا."
                           : x.Max > 0 ? "عاد الحدّان محسوبين من المبيع: " + N(x.Min) + " و" + N(x.Max) + "." : "بلا حدّ، فهو لم يُبع خلال آخر " + Reorder.WindowDays + " يوماً."), false);
                }
                catch (Exception ex)
                {
                    x.TypedMin = oldMin; x.TypedMax = oldMax; x.SetLimits();
                    Status("تعذّر الحفظ: " + ex.Message, true);
                }
            }
            Fill(r, x);
            grid.InvalidateRow(i);
            Summarize();
        }

        void DoUndo()
        {
            string next = undo.PeekDesc();
            if (next == null) { Status("لا يوجد ما يمكن التراجع عنه.", true); return; }
            try { undo.Undo(); Status("تم التراجع عن: " + next, false); }
            catch (Exception ex) { UI.Warn(this, "تعذّر التراجع: " + ex.Message); }
            Reload();
        }
    }
}
