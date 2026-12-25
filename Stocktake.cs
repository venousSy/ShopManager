using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// الجرد. ثلاثة أنواع:
    ///   partial: أصناف أو أقسام مختارة، بأي وقت.
    ///   full:    كل الأصناف (كل 6 أو 12 شهراً).
    ///   opening: جرد البداية (استلام الإدارة/بداية الشراكة): يضبط المخزون، وفروقه لا تدخل في أرباح أي فترة.
    /// البيع لا يتوقف: كل سطر يحفظ مخزون البرنامج لحظة عدّه (BookQty)، والتثبيت يضيف (المعدود − BookQty) للمخزون الحالي.
    /// الفرق الذي يرفع مخزوناً سالباً نحو الصفر هو مشتريات لم تُسجَّل، لا ربح: يُحسب منفصلاً (NegFix).
    /// </summary>
    public static class Stocktake
    {
        public const string Partial = "partial", Full = "full", Opening = "opening";
        public const string KFullMonths = "stocktake_full_months";

        public static string KindName(string k)
        {
            return k == Full ? "جرد كامل" : k == Opening ? "جرد افتتاحي" : "جرد جزئي";
        }

        const string Countable = "IFNULL(OpenPrice,0)=0";
        static string Now { get { return Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture); } }
        static object UserId { get { return Session.User?.Id; } }

        /// <summary>رقم الجرد المفتوح الآن، أو 0.</summary>
        public static int OpenId()
        {
            object v = Db.Scalar("SELECT Id FROM StockCounts WHERE Status='open' ORDER BY Id DESC LIMIT 1");
            return v == null || v is DBNull ? 0 : Convert.ToInt32(v);
        }

        public static DataRow Get(int id)
        {
            var t = Db.Query("SELECT * FROM StockCounts WHERE Id=@p0", id);
            return t.Rows.Count == 0 ? null : t.Rows[0];
        }

        /// <summary>يبدأ جرداً. الكامل والافتتاحي يضمّان كل الأصناف (عدا ذات السعر المفتوح) كقائمة "لم يُعدّ بعد".</summary>
        public static int Start(string kind, string title)
        {
            if (OpenId() > 0) throw new InvalidOperationException("يوجد جرد مفتوح. ثبّته أو ألغه أولاً.");
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var tag = Audit.Tag(c, tx, "بدء " + KindName(kind), false);
                    Db.ExecTx(c, tx, "INSERT INTO StockCounts(Kind,Title,StartedAt,Status,UserId) VALUES(@p0,@p1,@p2,'open',@p3)", kind, title, Now, UserId);
                    int id = Convert.ToInt32(Db.ScalarTx(c, tx, "SELECT last_insert_rowid()"));
                    if (kind != Partial)
                        Db.ExecTx(c, tx, "INSERT INTO StockCountLines(CountId,ProductId,Name) SELECT @p0, Id, Name FROM Products WHERE " + Countable, id);
                    tag.Close();
                    tx.Commit();
                    return id;
                }
                catch { tx.Rollback(); throw; }
            }
        }

        /// <summary>يضيف أصناف قسم إلى القائمة (لم تُعدّ بعد). يعيد عدد المضاف.</summary>
        public static int AddCategory(int countId, string category)
        {
            return Db.Exec("INSERT OR IGNORE INTO StockCountLines(CountId,ProductId,Name) SELECT @p0, Id, Name FROM Products WHERE " + Countable +
                           " AND IFNULL(Category,'')=@p1", countId, category ?? "");
        }

        /// <summary>
        /// يسجّل عدّ صنف. add: يضيف للمعدود (مسح متكرر)، وإلا يضع القيمة كما هي. qty null = إلغاء عدّه.
        /// أول عدّ للصنف يحفظ مخزون البرنامج لحظتها. recount: عُدّ من جديد الآن، فيُحفظ مخزون البرنامج الآن بدل القديم.
        /// يعيد المعدود الجديد.
        /// </summary>
        public static double? SetCounted(int countId, int productId, double? qty, bool add, bool recount = false)
        {
            DataTable p = Db.Query("SELECT Name, IFNULL(Stock,0) AS Stock, IFNULL(OpenPrice,0) AS OP FROM Products WHERE Id=@p0", productId);
            if (p.Rows.Count == 0) throw new InvalidOperationException("الصنف غير موجود.");
            if (Db.D(p.Rows[0]["OP"]) == 1) throw new InvalidOperationException("الأصناف ذات السعر المفتوح لا تُجرد.");
            string name = Convert.ToString(p.Rows[0]["Name"]);
            double stock = Db.D(p.Rows[0]["Stock"]);
            Db.Exec("INSERT OR IGNORE INTO StockCountLines(CountId,ProductId,Name) VALUES(@p0,@p1,@p2)", countId, productId, name);
            if (qty == null)
            {
                Db.Exec("UPDATE StockCountLines SET Counted=NULL, BookQty=NULL, EnteredAt=NULL, UserId=NULL WHERE CountId=@p0 AND ProductId=@p1", countId, productId);
                return null;
            }
            object cur = Db.Scalar("SELECT Counted FROM StockCountLines WHERE CountId=@p0 AND ProductId=@p1", countId, productId);
            bool first = cur == null || cur is DBNull;
            double v = add && !first ? Db.D(cur) + qty.Value : qty.Value;
            v = Math.Round(v, 3);
            if (v < 0) throw new InvalidOperationException("العدد لا يكون سالباً.");
            Db.Exec("UPDATE StockCountLines SET Counted=@p2, BookQty=CASE WHEN Counted IS NULL OR @p6=1 THEN @p3 ELSE BookQty END, EnteredAt=@p4, UserId=@p5 " +
                    "WHERE CountId=@p0 AND ProductId=@p1", countId, productId, v, stock, Now, UserId, recount ? 1 : 0);
            return v;
        }

        /// <summary>هل تغيّر مخزون البرنامج منذ عُدّ الصنف (بيع، شراء، مرتجع)؟ عندها تعديل المعدود قد يكون تصحيحاً أو عدّاً جديداً.</summary>
        public static bool MovedSinceCount(int countId, int productId, out double book, out double stock)
        {
            book = stock = 0;
            var t = Db.Query("SELECT IFNULL(l.BookQty,0) AS B, IFNULL(p.Stock,0) AS S FROM StockCountLines l JOIN Products p ON p.Id=l.ProductId " +
                             "WHERE l.CountId=@p0 AND l.ProductId=@p1 AND l.Counted IS NOT NULL", countId, productId);
            if (t.Rows.Count == 0) return false;
            book = Db.D(t.Rows[0]["B"]); stock = Db.D(t.Rows[0]["S"]);
            return Math.Abs(stock - book) > 0.0005;
        }

        public struct Result { public int Items, Zeroed, Removed; public double Shortage, Surplus, NegFix; public long NoCost; }

        /// <summary>
        /// يثبّت الجرد: يضيف لكل صنف معدود (المعدود − مخزون البرنامج وقت عدّه) لمخزونه الحالي، ويحفظ قيمة الفروق بكلفة الصنف الآن.
        /// غير المعدود: zeroUncounted يجعل مخزونه 0 (للجرد الكامل: لم يوجد على الرف)، وإلا يُحذف من الجرد ولا يتغيّر.
        /// سطر سجل واحد للمخزون كله (Bulk).
        /// </summary>
        public static Result Confirm(int countId, bool zeroUncounted)
        {
            DataRow h = Get(countId);
            if (h == null || Convert.ToString(h["Status"]) != "open") throw new InvalidOperationException("هذا الجرد ليس مفتوحاً.");
            string op = "تثبيت " + KindName(Convert.ToString(h["Kind"])) + " رقم " + countId;
            var r = new Result();
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var tag = Audit.Tag(c, tx, op, false);
                    if (zeroUncounted)
                    {
                        r.Zeroed = Db.ExecTx(c, tx, "UPDATE StockCountLines SET BookQty=(SELECT IFNULL(Stock,0) FROM Products p WHERE p.Id=StockCountLines.ProductId), " +
                                                    "Counted=0, EnteredAt=@p1, UserId=@p2 WHERE CountId=@p0 AND Counted IS NULL", countId, Now, UserId);
                    }
                    r.Removed = Db.ExecTx(c, tx, "DELETE FROM StockCountLines WHERE CountId=@p0 AND Counted IS NULL", countId);
                    // أصناف حُذفت أثناء الجرد: لا مخزون لها
                    Db.ExecTx(c, tx, "DELETE FROM StockCountLines WHERE CountId=@p0 AND NOT EXISTS (SELECT 1 FROM Products p WHERE p.Id=StockCountLines.ProductId)", countId);
                    Db.ExecTx(c, tx, "UPDATE StockCountLines SET Applied=ROUND(Counted-IFNULL(BookQty,0),3), " +
                                     "UnitCost=(SELECT CASE WHEN p.CostCurrency='USD' THEN IFNULL(p.CostPrice,0)*@p1 ELSE IFNULL(p.CostPrice,0) END FROM Products p WHERE p.Id=StockCountLines.ProductId) " +
                                     "WHERE CountId=@p0", countId, Db.Rate);

                    var b = Audit.Bulk.Begin(c, tx, op, "Products", "Stock");
                    Db.ExecTx(c, tx, "UPDATE Products SET Stock=ROUND(IFNULL(Stock,0)+(SELECT l.Applied FROM StockCountLines l WHERE l.CountId=@p0 AND l.ProductId=Products.Id),3) " +
                                     "WHERE Id IN (SELECT ProductId FROM StockCountLines WHERE CountId=@p0 AND Applied<>0)", countId);
                    b.End("{\"count\":" + countId + "}");

                    Totals(c, tx, countId, out r.Items, out r.Shortage, out r.Surplus, out r.NegFix, out r.NoCost);
                    Db.ExecTx(c, tx, "UPDATE StockCounts SET Status='done', ClosedAt=@p1, ClosedBy=@p2, Items=@p3, Shortage=@p4, Surplus=@p5, NegFix=@p6 WHERE Id=@p0",
                              countId, Now, UserId, r.Items, Money.R(r.Shortage), Money.R(r.Surplus), Money.R(r.NegFix));
                    tag.Close();
                    tx.Commit();
                }
                catch { tx.Rollback(); throw; }
            }
            return r;
        }

        /// <summary>
        /// قيم الفروق: النقص (قيمة موجبة)، والزيادة، وتصحيح السالب. الزيادة التي ترفع مخزوناً سالباً حتى الصفر = مشتريات لم تُسجَّل.
        /// </summary>
        static void Totals(System.Data.SQLite.SQLiteConnection c, System.Data.SQLite.SQLiteTransaction tx, int countId,
                           out int items, out double shortage, out double surplus, out double negFix, out long noCost)
        {
            const string fix = "CASE WHEN IFNULL(BookQty,0)<0 AND Applied>0 THEN MIN(Applied,-BookQty) ELSE 0 END";
            var t = new DataTable();
            using (var cmd = Db.Cmd(c, "SELECT COUNT(*), " +
                                       "IFNULL(SUM(CASE WHEN Applied<0 THEN -Applied*IFNULL(UnitCost,0) ELSE 0 END),0), " +
                                       "IFNULL(SUM(CASE WHEN Applied>0 THEN (Applied-(" + fix + "))*IFNULL(UnitCost,0) ELSE 0 END),0), " +
                                       "IFNULL(SUM((" + fix + ")*IFNULL(UnitCost,0)),0), " +
                                       "IFNULL(SUM(CASE WHEN Applied<>0 AND IFNULL(UnitCost,0)=0 THEN 1 ELSE 0 END),0) " +
                                       "FROM StockCountLines WHERE CountId=@p0", new object[] { countId }, tx))
            using (var rd = cmd.ExecuteReader())
            {
                rd.Read();
                items = Convert.ToInt32(rd[0]); shortage = Db.D(rd[1]); surplus = Db.D(rd[2]); negFix = Db.D(rd[3]); noCost = Convert.ToInt64(rd[4]);
            }
        }

        /// <summary>آخر جرد مثبّت (يمكن التراجع عن تثبيته)، أو 0.</summary>
        public static int LastDoneId()
        {
            object v = Db.Scalar("SELECT Id FROM StockCounts WHERE Status='done' ORDER BY Id DESC LIMIT 1");
            return v == null || v is DBNull ? 0 : Convert.ToInt32(v);
        }

        /// <summary>
        /// التراجع عن تثبيت آخر جرد: يطرح الفروق التي أُضيفت (لا يعيد لقطة قديمة، فالبيع بعد التثبيت يبقى)، ويعيده مفتوحاً للتصحيح.
        /// </summary>
        public static void Reopen(int countId)
        {
            if (countId != LastDoneId()) throw new InvalidOperationException("يمكن التراجع عن آخر جرد مثبّت فقط.");
            if (OpenId() > 0) throw new InvalidOperationException("يوجد جرد مفتوح. ثبّته أو ألغه أولاً.");
            string op = "التراجع عن تثبيت الجرد رقم " + countId;
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var tag = Audit.Tag(c, tx, op, false);
                    var b = Audit.Bulk.Begin(c, tx, op, "Products", "Stock");
                    Db.ExecTx(c, tx, "UPDATE Products SET Stock=ROUND(IFNULL(Stock,0)-(SELECT l.Applied FROM StockCountLines l WHERE l.CountId=@p0 AND l.ProductId=Products.Id),3) " +
                                     "WHERE Id IN (SELECT ProductId FROM StockCountLines WHERE CountId=@p0 AND Applied<>0)", countId);
                    b.End("{\"count\":" + countId + ",\"undo\":1}");
                    Db.ExecTx(c, tx, "UPDATE StockCountLines SET Applied=NULL, UnitCost=NULL WHERE CountId=@p0", countId);
                    Db.ExecTx(c, tx, "UPDATE StockCounts SET Status='open', ClosedAt=NULL, ClosedBy=NULL, Items=NULL, Shortage=NULL, Surplus=NULL, NegFix=NULL WHERE Id=@p0", countId);
                    tag.Close();
                    tx.Commit();
                }
                catch { tx.Rollback(); throw; }
            }
        }

        public static void Cancel(int countId)
        {
            using (Audit.Scope("إلغاء الجرد رقم " + countId))
                Db.Exec("UPDATE StockCounts SET Status='cancelled', ClosedAt=@p1, ClosedBy=@p2 WHERE Id=@p0 AND Status='open'", countId, Now, UserId);
        }

        // ---------------- للتقارير والتنبيهات ----------------
        /// <summary>فروق الجرد في فترة (تاريخ التثبيت): النقص والزيادة الحقيقيان. الافتتاحي وتصحيح السالب خارجها.</summary>
        public static void PeriodDiffs(string d1, string d2, out double shortage, out double surplus, out double negFix)
        {
            const string w = "Status='done' AND substr(ClosedAt,1,10) BETWEEN @p0 AND @p1";
            shortage = Db.D(Db.Scalar("SELECT IFNULL(SUM(Shortage),0) FROM StockCounts WHERE " + w + " AND Kind<>'opening'", d1, d2));
            surplus = Db.D(Db.Scalar("SELECT IFNULL(SUM(Surplus),0) FROM StockCounts WHERE " + w + " AND Kind<>'opening'", d1, d2));
            negFix = Db.D(Db.Scalar("SELECT IFNULL(SUM(NegFix),0) FROM StockCounts WHERE " + w, d1, d2));
        }

        public static long NegativeStock()
        {
            return Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM Products WHERE IFNULL(Stock,0)<0 AND " + Countable));
        }

        /// <summary>تنبيه الجرد الكامل: نص قصير إن تأخر (أو لم يُعمل قط)، وإلا "".</summary>
        public static string FullCountAlert()
        {
            int months = (int)Db.Num(Db.Get(KFullMonths, "6"));
            if (months <= 0) return "";
            object last = Db.Scalar("SELECT MAX(ClosedAt) FROM StockCounts WHERE Status='done' AND Kind IN ('full','opening')");
            if (last == null || last is DBNull) return "لم يُعمل جرد كامل بعد";
            DateTime d;
            if (!DateTime.TryParse(Convert.ToString(last), CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return "";
            if (d.AddMonths(months) > Clock.Now) return "";
            int ago = (Clock.Today.Year - d.Year) * 12 + Clock.Today.Month - d.Month;
            return "آخر جرد كامل قبل " + ago + " شهر";
        }
    }

    /// <summary>
    /// شاشة الجرد: قائمة الجرودات السابقة، أو الجرد المفتوح (مسح/بحث وعدّ، أقسام، تثبيت).
    /// </summary>
    public class StocktakeForm : Form, IScanTarget
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        readonly DataGridView grid = new DataGridView();
        readonly FlowLayoutPanel bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, MinimumSize = new Size(0, 62), Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
        readonly Label lblInfo = new Label { Dock = DockStyle.Bottom, Height = 58, Padding = new Padding(8, 6, 8, 0), ForeColor = Color.FromArgb(50, 50, 50) };
        readonly Label lblStatus = new Label { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(8, 10, 8, 0), Font = new Font("Segoe UI", 11, FontStyle.Bold) };
        readonly TextBox txtFind = new TextBox { Width = 330, Font = new Font("Segoe UI", 14), Margin = new Padding(4, 6, 4, 0) };
        readonly TextBox txtQty = new TextBox { Width = 70, Font = new Font("Segoe UI", 14), Text = "1", TextAlign = HorizontalAlignment.Center, Margin = new Padding(4, 6, 4, 0) };
        readonly CheckBox chkLeft = new CheckBox { Text = "غير المعدود فقط", AutoSize = true, Margin = new Padding(12, 14, 4, 0) };
        readonly bool profits;
        int countId;       // الجرد المعروض (مفتوح أو قديم)، 0 = قائمة الجرودات
        bool readOnlyView;
        DataTable tbl;

        public StocktakeForm()
        {
            UI.Rtl(this);
            WindowState = FormWindowState.Maximized;
            KeyPreview = true;
            profits = Session.Can(Perm.Profits);
            UI.SetupGrid(grid, false);
            grid.AllowUserToAddRows = false;
            grid.MultiSelect = false;
            grid.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
            grid.CellEndEdit += (a, b) => EndEdit(b.RowIndex, b.ColumnIndex);
            grid.CellFormatting += Format;
            grid.CellDoubleClick += (a, b) => { if (countId == 0 && b.RowIndex >= 0) OpenCount(IdAt(b.RowIndex), true); };
            ScanField.Allow(txtFind);
            txtFind.KeyDown += (a, b) => { if (b.KeyCode == Keys.Enter) { b.SuppressKeyPress = true; Find(); } };
            txtQty.KeyDown += (a, b) => { if (b.KeyCode == Keys.Enter) { b.SuppressKeyPress = true; txtFind.Focus(); } };
            chkLeft.CheckedChanged += (a, b) => LoadLines();

            Controls.Add(grid);
            Controls.Add(lblInfo);
            Controls.Add(lblStatus);
            Controls.Add(bar);
            int open = Stocktake.OpenId();
            if (open > 0) OpenCount(open, false); else ShowList();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (countId != 0 && !readOnlyView) txtFind.Focus();
        }

        Button Btn(string text, Action act, Color? back = null)
        {
            var b = new Button { Text = text, AutoSize = true, Height = 40, Font = new Font("Segoe UI", 11, FontStyle.Bold), Margin = new Padding(4, 4, 4, 0) };
            if (back.HasValue) b.BackColor = back.Value;
            b.Click += (s, e) => act();
            bar.Controls.Add(b);
            return b;
        }

        void Status(string msg, bool error)
        {
            lblStatus.ForeColor = error ? Color.Firebrick : Color.DarkGreen;
            lblStatus.Text = msg;
        }

        DataRow RowOf(int i)
        {
            if (i < 0 || i >= grid.Rows.Count) return null;
            return (grid.Rows[i].DataBoundItem as DataRowView)?.Row;
        }

        int IdAt(int i) { DataRow r = RowOf(i); return r == null ? 0 : Convert.ToInt32(r["Id"]); }

        static string M(double v) { return Money.F(v); }

        // ---------------- قائمة الجرودات ----------------
        void ShowList()
        {
            countId = 0; readOnlyView = false;
            Text = "الجرد";
            bar.Controls.Clear();
            Btn("جرد جزئي جديد (أصناف أو أقسام تختارها)", () => StartNew(Stocktake.Partial), Color.FromArgb(214, 238, 214));
            Btn("جرد كامل جديد", () => StartNew(Stocktake.Full), Color.FromArgb(220, 232, 250));
            Btn("جرد افتتاحي (بداية الشراكة)", () => StartNew(Stocktake.Opening), Color.FromArgb(250, 236, 205));
            Btn("عرض الجرد المحدد", () => { int id = grid.CurrentRow == null ? 0 : IdAt(grid.CurrentRow.Index); if (id > 0) OpenCount(id, true); });
            Btn("التراجع عن تثبيت آخر جرد", ReopenLast);

            tbl = Db.Query(
                "SELECT Id + 0 AS Id, CASE Kind WHEN 'full' THEN 'كامل' WHEN 'opening' THEN 'افتتاحي' ELSE 'جزئي' END AS Kind, IFNULL(Title,'') AS Title, " +
                "substr(StartedAt,1,16) AS StartedAt, substr(ClosedAt,1,16) AS ClosedAt, CASE Status WHEN 'done' THEN 'مثبّت' WHEN 'open' THEN 'مفتوح' ELSE 'ملغى' END AS St, Items, Shortage, Surplus, NegFix, " +
                "IFNULL((SELECT Name FROM Users u WHERE u.Id=StockCounts.ClosedBy),'') AS Who FROM StockCounts ORDER BY Id DESC");
            grid.DataSource = null; grid.Columns.Clear(); grid.AutoGenerateColumns = false;
            grid.ReadOnly = true;
            AddCol("Id", "رقم", 4, "0");
            AddCol("Kind", "النوع", 6);
            AddCol("Title", "العنوان", 14);
            AddCol("StartedAt", "بدأ", 13);
            AddCol("ClosedAt", "انتهى", 13);
            AddCol("St", "الحالة", 6);
            AddCol("Items", "الأصناف", 6, "#,0");
            if (profits)
            {
                AddCol("Shortage", "قيمة النقص", 9, Money.Format);
                AddCol("Surplus", "قيمة الزيادة", 9, Money.Format);
                AddCol("NegFix", "تصحيح رصيد سالب", 12, Money.Format);
            }
            AddCol("Who", "ثبّته", 8);
            grid.DataSource = tbl;
            lblInfo.Text = "الجرد الجزئي: أصناف أو أقسام تختارها بأي وقت. الكامل: كل الأصناف (كل 6 أو 12 شهراً). الافتتاحي: بداية الشراكة، يضبط المخزون ولا تدخل فروقه في الأرباح.\n" +
                           "البيع لا يتوقف أثناء الجرد. فروق الجرد الجزئي والكامل تظهر في التقارير كخسارة أو زيادة في شهر التثبيت؛ و(تصحيح رصيد سالب) = مشتريات لم تُسجَّل، لا ربح.";
            long neg = Stocktake.NegativeStock();
            string alert = Stocktake.FullCountAlert();
            Status((neg > 0 ? "⚠ أصناف مخزونها سالب: " + neg + "   " : "") + (alert != "" ? "⚠ " + alert : ""), neg > 0 || alert != "");
        }

        void AddCol(string field, string header, int w, string fmt = null, bool ro = true)
        {
            var c = new DataGridViewTextBoxColumn { DataPropertyName = field, Name = field, HeaderText = header, FillWeight = w, ReadOnly = ro, SortMode = DataGridViewColumnSortMode.NotSortable };
            if (fmt != null) { c.DefaultCellStyle.Format = fmt; c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; }
            grid.Columns.Add(c);
        }

        void StartNew(string kind)
        {
            if (!Session.Can(Perm.Stocktake)) { Status("بدء الجرد يحتاج صلاحية (الجرد).", true); return; }
            string def = Stocktake.KindName(kind) + " " + Clock.Today.ToString("yyyy-MM-dd", Inv);
            string msg = kind == Stocktake.Partial
                ? "جرد جزئي: امسح أو ابحث عن الأصناف التي تعدّها، أو أضف قسماً كاملاً.\nعنوان الجرد:"
                : kind == Stocktake.Full
                    ? "جرد كامل: كل الأصناف تظهر كقائمة، وتعدّها بالتدريج (يمكن على أكثر من يوم).\nعنوان الجرد:"
                    : "جرد افتتاحي: يضبط المخزون في بداية الشراكة. فروقه لا تُحسب ربحاً ولا خسارة.\nعنوان الجرد:";
            string title = Prompt.Ask(Stocktake.KindName(kind), msg, def);
            if (title == null) return;
            try { OpenCount(Stocktake.Start(kind, title.Trim()), false); }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        void ReopenLast()
        {
            int id = Stocktake.LastDoneId();
            if (id == 0) { Status("لا يوجد جرد مثبّت.", true); return; }
            if (!Session.Can(Perm.Stocktake)) { Status("يحتاج صلاحية (الجرد).", true); return; }
            if (!UI.Confirm(this, "التراجع عن تثبيت الجرد رقم " + id + "؟\n\nتُطرح الفروق التي أُضيفت للمخزون (البيع الذي جرى بعد التثبيت يبقى كما هو)،\nويعود الجرد مفتوحاً لتصحيحه وتثبيته من جديد.")) return;
            try { Stocktake.Reopen(id); OpenCount(id, false); Status("✓ أُعيد فتح الجرد رقم " + id + ".", false); }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        // ---------------- الجرد المفتوح / عرض جرد ----------------
        void OpenCount(int id, bool view)
        {
            DataRow h = Stocktake.Get(id);
            if (h == null) return;
            countId = id;
            readOnlyView = Convert.ToString(h["Status"]) != "open" || !Session.Can(Perm.Stocktake);
            string kind = Convert.ToString(h["Kind"]);
            Text = Stocktake.KindName(kind) + " رقم " + id + (Convert.ToString(h["Title"]) != "" ? ": " + h["Title"] : "");
            bar.Controls.Clear();
            if (!readOnlyView)
            {
                bar.Controls.Add(UI.Lbl("باركود أو اسم:"));
                bar.Controls.Add(txtFind);
                bar.Controls.Add(UI.Lbl("العدد:"));
                bar.Controls.Add(txtQty);
                Btn("إضافة (Enter)", Find, Color.FromArgb(214, 238, 214));
                Btn("إضافة قسم...", AddCategory);
                Btn("بضاعة بالقيمة (موالح...)", () => UI.ShowPage(new ValueGoodsForm(), () => { if (countId == id && !IsDisposed) LoadLines(); }), Color.FromArgb(250, 236, 205));
                Btn("تثبيت الجرد", ConfirmCount, Color.FromArgb(200, 230, 200));
                Btn("إلغاء الجرد", CancelCount, Color.FromArgb(245, 215, 215));
            }
            Btn("قائمة الجرودات", ShowList);
            bar.Controls.Add(chkLeft);
            chkLeft.Visible = Convert.ToString(h["Status"]) == "open";
            LoadLines();
            Status(readOnlyView ? "عرض فقط." : "امسح الباركود أو اكتب الاسم ثم Enter. المسح المتكرر يزيد العدد. لتصحيح رقم: اكتب في عمود (المعدود).", false);
            // عند فتح الشاشة وفيها جرد مفتوح نُستدعى من المُنشئ قبل إنشاء النافذة: التركيز عندها في OnShown
            if (!readOnlyView && IsHandleCreated) BeginInvoke((Action)(() => txtFind.Focus()));
        }

        void LoadLines()
        {
            if (countId == 0) return;
            int keep = grid.CurrentRow == null ? 0 : (RowOf(grid.CurrentRow.Index) is DataRow kr && kr.Table.Columns.Contains("ProductId") ? Convert.ToInt32(kr["ProductId"]) : 0);
            bool done = Convert.ToString(Stocktake.Get(countId)["Status"]) == "done";
            tbl = Db.Query(
                "SELECT l.ProductId + 0 AS ProductId, IFNULL(p.Name,l.Name) AS Name, IFNULL(p.Category,'') AS Category, " +
                "l.BookQty, l.Counted, " + (done ? "l.Applied" : "ROUND(l.Counted-l.BookQty,3)") + " AS Diff, " +
                (done ? "l.Applied*IFNULL(l.UnitCost,0)" : "ROUND(l.Counted-l.BookQty,3)*(CASE WHEN p.CostCurrency='USD' THEN IFNULL(p.CostPrice,0)*@p1 ELSE IFNULL(p.CostPrice,0) END)") + " AS DiffValue, " +
                "IFNULL(p.Stock,0) AS StockNow, l.EnteredAt, IFNULL((SELECT Name FROM Users u WHERE u.Id=l.UserId),'') AS Who " +
                "FROM StockCountLines l LEFT JOIN Products p ON p.Id=l.ProductId WHERE l.CountId=@p0" + (chkLeft.Checked && !done ? " AND l.Counted IS NULL" : "") +
                " ORDER BY CASE WHEN l.EnteredAt IS NULL THEN 1 ELSE 0 END, l.EnteredAt DESC, IFNULL(p.Category,''), IFNULL(p.Name,l.Name)", countId, Db.Rate);
            foreach (DataColumn col in tbl.Columns) col.ReadOnly = false;
            grid.DataSource = null; grid.Columns.Clear(); grid.AutoGenerateColumns = false;
            grid.ReadOnly = readOnlyView;
            AddCol("Name", "الصنف", 30);
            AddCol("Category", "القسم", 13);
            AddCol("BookQty", "مخزون البرنامج عند العدّ", 12, "#,0.##");
            AddCol("Counted", "المعدود", 10, "#,0.##", readOnlyView);
            AddCol("Diff", "الفرق", 9, "+#,0.##;-#,0.##;0");
            if (profits) AddCol("DiffValue", "قيمة الفرق", 10, "+#,0.##;-#,0.##;0");
            if (!done) AddCol("StockNow", "المخزون الآن", 9, "#,0.##");
            AddCol("Who", "عدّه", 9);
            grid.DataSource = tbl;
            grid.Columns["Name"].DefaultCellStyle.Font = new Font("Segoe UI", 12, FontStyle.Bold);
            if (keep > 0)
                for (int i = 0; i < grid.Rows.Count; i++)
                    if (Convert.ToInt32(RowOf(i)["ProductId"]) == keep) { grid.CurrentCell = grid.Rows[i].Cells["Name"]; break; }
            Summarize(done);
        }

        void Summarize(bool done)
        {
            DataRow h = Stocktake.Get(countId);
            long total = Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM StockCountLines WHERE CountId=@p0", countId));
            long counted = Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM StockCountLines WHERE CountId=@p0 AND Counted IS NOT NULL", countId));
            string s = "الأصناف في الجرد: " + total + "   |   تم عدّها: " + counted + (total > counted ? "   |   بقي: " + (total - counted) : "");
            if (done && profits)
                s += "\nقيمة النقص: " + M(Db.D(h["Shortage"])) + "   |   قيمة الزيادة: " + M(Db.D(h["Surplus"])) +
                     "   |   تصحيح رصيد سالب (مشتريات لم تُسجَّل، ليست ربحاً): " + M(Db.D(h["NegFix"])) +
                     (Convert.ToString(h["Kind"]) == "opening" ? "   |   جرد افتتاحي: لا يدخل في الأرباح" : "");
            else if (profits)
            {
                double sh = Db.D(Db.Scalar("SELECT IFNULL(SUM(CASE WHEN Diff<0 THEN -Diff*C ELSE 0 END),0) FROM (SELECT l.Counted-l.BookQty AS Diff, " +
                    "(CASE WHEN p.CostCurrency='USD' THEN IFNULL(p.CostPrice,0)*@p1 ELSE IFNULL(p.CostPrice,0) END) AS C FROM StockCountLines l JOIN Products p ON p.Id=l.ProductId " +
                    "WHERE l.CountId=@p0 AND l.Counted IS NOT NULL)", countId, Db.Rate));
                s += "\nالنقص حتى الآن (بسعر الشراء): " + M(sh) + "   |   الأصناف بلا سعر شراء لا تظهر لها قيمة.";
            }
            var vg = done ? new System.Collections.Generic.List<ValueGoods.State>() : ValueGoods.All();
            if (vg.Count > 0)
            {
                string miss = ValueGoods.NotValuedSince(Convert.ToString(h["StartedAt"]));
                s = s.Insert(s.IndexOf('\n') < 0 ? s.Length : s.IndexOf('\n'), "   |   بضاعة بالقيمة: " + (miss == "" ? "كُتبت كلها ✓" : "بقي " + miss));
            }
            lblInfo.Text = s;
        }

        void Format(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (countId == 0 || e.RowIndex < 0 || e.ColumnIndex < 0) return;
            DataRow r = RowOf(e.RowIndex);
            // أثناء الانتقال من قائمة الجرودات قد يبقى مصدر البيانات القديم لحظة
            if (r == null || !r.Table.Columns.Contains("Counted")) return;
            string col = grid.Columns[e.ColumnIndex].Name;
            if (r["Counted"] is DBNull) { e.CellStyle.ForeColor = Color.Gray; return; }
            if (col == "Counted" && !readOnlyView) e.CellStyle.BackColor = Color.FromArgb(255, 248, 200);
            if ((col == "Diff" || col == "DiffValue") && !(r["Diff"] is DBNull))
            {
                double d = Db.D(r["Diff"]);
                if (d < 0) e.CellStyle.ForeColor = Color.Firebrick;
                else if (d > 0) e.CellStyle.ForeColor = Color.DarkGreen;
            }
        }

        /// <summary>البحث: باركود الصنف، أو باركود علبة (العدد × قطع العلبة)، أو اسم مطابق، وإلا نافذة البحث.</summary>
        void Find()
        {
            string q = txtFind.Text.Trim();
            if (q == "") return;
            double qty = Db.Num(txtQty.Text);
            if (qty <= 0) qty = 1;
            int pid = 0; double pieces = 1;
            object v = Db.Scalar("SELECT Id FROM Products WHERE Barcode=@p0 LIMIT 1", q);
            if (v != null && !(v is DBNull)) pid = Convert.ToInt32(v);
            if (pid == 0)
            {
                var pk = Db.Query("SELECT ProductId, Pieces FROM PackBarcodes WHERE Barcode=@p0", q);
                if (pk.Rows.Count > 0) { pid = Convert.ToInt32(pk.Rows[0]["ProductId"]); pieces = Math.Max(1, Db.D(pk.Rows[0]["Pieces"])); }
            }
            if (pid == 0)
            {
                v = Db.Scalar("SELECT Id FROM Products WHERE Name=@p0 LIMIT 1", q);
                if (v != null && !(v is DBNull)) pid = Convert.ToInt32(v);
            }
            if (pid == 0)
            {
                using (var p = new ProductPicker(q))
                    if (p.ShowDialog(this) == DialogResult.OK) pid = p.SelectedId;
            }
            if (pid == 0) { txtFind.SelectAll(); txtFind.Focus(); return; }
            Count(pid, qty * pieces, pieces > 1 ? " (علبة × " + pieces.ToString("0.##", Inv) + ")" : "");
            txtFind.Clear(); txtQty.Text = "1"; txtFind.Focus();
        }

        /// <summary>صنف يُباع بالمبلغ (موالح...): لا عدد له، فتُكتب قيمته بسعر الشراء.</summary>
        void CountByValue(int pid)
        {
            string name = Convert.ToString(Db.Scalar("SELECT Name FROM Products WHERE Id=@p0", pid));
            int g = ValueGoods.GroupOf(pid);
            if (g == 0)
            {
                if (!UI.Confirm(this, "«" + name + "» يُباع بالمبلغ لا بالعدد، فيُجرد بقيمته بسعر الشراء.\n\nإنشاء بند له الآن؟")) return;
                g = ValueGroupDialog.Ask(this, 0, pid);
                if (g == 0) return;
            }
            string r = ValueEntryDialog.Ask(this, g);
            LoadLines();
            Status(r ?? "لم تُكتب قيمة " + name + ".", r == null);
        }

        void Count(int pid, double qty, string note)
        {
            if (Db.D(Db.Scalar("SELECT IFNULL(OpenPrice,0) FROM Products WHERE Id=@p0", pid)) == 1) { CountByValue(pid); return; }
            try
            {
                double? n = Stocktake.SetCounted(countId, pid, qty, true);
                string name = Convert.ToString(Db.Scalar("SELECT Name FROM Products WHERE Id=@p0", pid));
                LoadLines();
                for (int i = 0; i < grid.Rows.Count; i++)
                    if (Convert.ToInt32(RowOf(i)["ProductId"]) == pid) { grid.CurrentCell = grid.Rows[i].Cells["Name"]; break; }
                Status("✓ " + name + ": +" + qty.ToString("0.##", Inv) + note + " ⇐ المعدود " + n.Value.ToString("0.##", Inv), false);
            }
            catch (Exception ex) { Status(ex.Message, true); System.Media.SystemSounds.Beep.Play(); }
        }

        public void ReceiveScan(string code)
        {
            if (countId == 0 || readOnlyView) { System.Media.SystemSounds.Beep.Play(); return; }
            txtFind.Text = code;
            Find();
        }

        void EndEdit(int row, int col)
        {
            if (countId == 0 || readOnlyView || grid.Columns[col].Name != "Counted") return;
            DataRow r = RowOf(row);
            if (r == null) return;
            int pid = Convert.ToInt32(r["ProductId"]);
            double? q = r["Counted"] is DBNull ? (double?)null : Db.D(r["Counted"]);
            string name = Convert.ToString(r["Name"]);
            int count = countId;
            // بعد انتهاء تحرير الخلية: قد تظهر نافذة سؤال
            BeginInvoke((Action)(() =>
            {
                if (count != countId) return;
                SaveEdit(pid, name, q);
                LoadLines();
            }));
        }

        void SaveEdit(int pid, string name, double? q)
        {
            try
            {
                bool recount = false;
                double book, stock;
                if (q != null && q.Value >= 0 && Stocktake.MovedSinceCount(countId, pid, out book, out stock))
                {
                    var ans = MessageBox.Show(this, name + "\n\nمخزون البرنامج تغيّر منذ عُدّ هذا الصنف: كان " + book.ToString("0.##", Inv) + " وصار " + stock.ToString("0.##", Inv) + ".\n\n" +
                        "نعم: عددته من جديد الآن (المخزون بعد التثبيت: " + q.Value.ToString("0.##", Inv) + ").\n" +
                        "لا: أصحّح رقم العدّ السابق فقط (المخزون بعد التثبيت: " + (q.Value + stock - book).ToString("0.##", Inv) + ").\n" +
                        "إلغاء: بلا تغيير.",
                        "عدّ جديد أم تصحيح؟", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1,
                        MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
                    if (ans == DialogResult.Cancel) { Status("لم يتغيّر عدّ " + name + ".", false); return; }
                    recount = ans == DialogResult.Yes;
                }
                Stocktake.SetCounted(countId, pid, q, false, recount);
                Status(q == null ? "أُلغي عدّ " + name + "." : "✓ " + name + ": المعدود " + q.Value.ToString("0.##", Inv) + (recount ? " (عدّ جديد)" : ""), false);
            }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        void AddCategory()
        {
            var cats = Db.Query("SELECT DISTINCT IFNULL(Category,'') AS C FROM Products WHERE IFNULL(OpenPrice,0)=0 ORDER BY 1");
            using (var f = new Form { Text = "إضافة قسم للجرد", Width = 460, Height = 190, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false })
            {
                UI.Rtl(f);
                var cmb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 20, Top = 20, Width = 400, Font = new Font("Segoe UI", 13) };
                foreach (DataRow r in cats.Rows) cmb.Items.Add(Convert.ToString(r["C"]) == "" ? "(بلا قسم)" : Convert.ToString(r["C"]));
                if (cmb.Items.Count > 0) cmb.SelectedIndex = 0;
                var ok = new Button { Text = "إضافة", DialogResult = DialogResult.OK, Left = 20, Top = 80, Width = 120, Height = 40 };
                f.Controls.Add(cmb); f.Controls.Add(ok); f.AcceptButton = ok;
                if (f.ShowDialog(this) != DialogResult.OK || cmb.SelectedItem == null) return;
                string cat = cmb.SelectedItem.ToString() == "(بلا قسم)" ? "" : cmb.SelectedItem.ToString();
                int n = Stocktake.AddCategory(countId, cat);
                LoadLines();
                Status("✓ أُضيف " + n + " صنف من قسم \"" + (cat == "" ? "بلا قسم" : cat) + "\" إلى قائمة العدّ.", false);
            }
        }

        void ConfirmCount()
        {
            DataRow h = Stocktake.Get(countId);
            string kind = Convert.ToString(h["Kind"]);
            long total = Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM StockCountLines WHERE CountId=@p0", countId));
            long left = Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM StockCountLines WHERE CountId=@p0 AND Counted IS NULL", countId));
            if (total - left == 0 && kind == Stocktake.Partial) { Status("لم يُعدّ أي صنف بعد.", true); return; }
            bool zero = false;
            if (left > 0)
            {
                if (kind == Stocktake.Partial)
                {
                    if (!UI.Confirm(this, left + " صنف في القائمة لم يُعدّ. يُحذف من الجرد ويبقى مخزونه كما هو.\nمتابعة التثبيت؟")) return;
                }
                else
                {
                    var ans = MessageBox.Show(this, left + " صنف لم يُعدّ.\n\nنعم: اعتبرها غير موجودة (مخزونها يصبح 0).\nلا: اتركها بلا تغيير (لا تدخل في الجرد).\nإلغاء: رجوع للعدّ.",
                        "أصناف لم تُعدّ", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2,
                        MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
                    if (ans == DialogResult.Cancel) return;
                    zero = ans == DialogResult.Yes;
                }
            }
            string noValue = kind == Stocktake.Partial ? "" : ValueGoods.NotValuedSince(Convert.ToString(h["StartedAt"]));
            if (!UI.Confirm(this, (noValue != "" ? "⚠ بضاعة بالقيمة لم تُكتب قيمتها في هذا الجرد: " + noValue + ".\n\n" : "") + "تثبيت " + Stocktake.KindName(kind) + " رقم " + countId + "؟\n\nمخزون كل صنف معدود يصبح: المعدود − ما بيع منه بعد عدّه.\n" +
                                  (kind == Stocktake.Opening ? "جرد افتتاحي: فروقه لا تدخل في الأرباح." : "قيمة النقص والزيادة تظهر في تقرير الأرباح لهذا الشهر.") +
                                  "\nيمكن التراجع عن آخر تثبيت من قائمة الجرودات.")) return;
            try
            {
                var r = Stocktake.Confirm(countId, zero);
                int id = countId;
                ShowList();
                string msg = "✓ ثُبّت الجرد رقم " + id + ": " + r.Items + " صنف" + (r.Zeroed > 0 ? " (منها " + r.Zeroed + " صُفّرت)" : "") + (r.Removed > 0 ? "، وحُذف " + r.Removed + " لم يُعدّ" : "");
                if (profits) msg += ". النقص " + M(r.Shortage) + "، الزيادة " + M(r.Surplus) + "، تصحيح سالب " + M(r.NegFix) + (r.NoCost > 0 ? "، و" + r.NoCost + " صنف بفرق بلا سعر شراء (قيمته 0)" : "");
                Status(msg, false);
            }
            catch (Exception ex) { Status("تعذّر التثبيت: " + ex.Message, true); }
        }

        void CancelCount()
        {
            long counted = Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM StockCountLines WHERE CountId=@p0 AND Counted IS NOT NULL", countId));
            if (!UI.Confirm(this, "إلغاء الجرد رقم " + countId + "؟" + (counted > 0 ? "\nتم عدّ " + counted + " صنف، ولن يتغيّر أي مخزون." : ""))) return;
            Stocktake.Cancel(countId);
            ShowList();
            Status("أُلغي الجرد.", false);
        }
    }
}
