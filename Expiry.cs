using System;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>تواريخ الإنتاج والانتهاء: قراءة ما يكتبه البائع بأي صيغة شائعة، وحالة الصنف (منتهٍ / قريب / سليم).</summary>
    public static class ExpiryUtil
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public enum State { None, Ok, Soon, Expired }

        /// <summary>
        /// يقبل: 2027-03-15، 15/3/2027، 15-3-27، 3/2027 (شهر/سنة فقط)، 2027-03 ، وبالأرقام العربية أيضاً.
        /// الشهر وحده: لتاريخ الانتهاء آخر يوم في الشهر، ولتاريخ الإنتاج أول يوم.
        /// النص الفارغ صحيح ويعني "بلا تاريخ" (iso = null).
        /// </summary>
        public static bool TryParse(string text, bool endOfMonth, out string iso)
        {
            iso = null;
            string s = (text ?? "").Trim();
            if (s == "") return true;
            var sb = new System.Text.StringBuilder();
            foreach (char ch in s)
            {
                if (ch >= '٠' && ch <= '٩') sb.Append((char)('0' + (ch - '٠')));
                else if (ch >= '۰' && ch <= '۹') sb.Append((char)('0' + (ch - '۰')));
                else sb.Append(ch);
            }
            string[] p = Regex.Split(sb.ToString(), @"[^0-9]+");
            p = Array.FindAll(p, x => x != "");
            if (Array.Exists(p, x => x.Length > 4)) return false;
            int y, m, d;
            if (p.Length == 3)
            {
                if (p[0].Length == 4) { y = int.Parse(p[0]); m = int.Parse(p[1]); d = int.Parse(p[2]); }   // سنة-شهر-يوم
                else { d = int.Parse(p[0]); m = int.Parse(p[1]); y = int.Parse(p[2]); }                   // يوم/شهر/سنة
            }
            else if (p.Length == 2)
            {
                if (p[0].Length == 4) { y = int.Parse(p[0]); m = int.Parse(p[1]); }
                else { m = int.Parse(p[0]); y = int.Parse(p[1]); }
                if (y < 100) y += 2000;
                if (m < 1 || m > 12) return false;
                d = endOfMonth ? DateTime.DaysInMonth(y, m) : 1;
            }
            else return false;
            if (y < 100) y += 2000;
            if (y < 2000 || y > 2100 || m < 1 || m > 12 || d < 1 || d > DateTime.DaysInMonth(y, m)) return false;
            iso = new DateTime(y, m, d).ToString("yyyy-MM-dd", Inv);
            return true;
        }

        public static State Of(object expiry)
        {
            // يقبل أيضاً ما كُتب للتو بالجدول ولم يُحفظ بعد (مثل 3/2027)
            if (!TryParse(Convert.ToString(expiry), true, out string iso) || iso == null) return State.None;
            DateTime dt = DateTime.ParseExact(iso, "yyyy-MM-dd", Inv);
            if (dt < Clock.Today) return State.Expired;
            if (dt <= Clock.Today.AddDays(WarnDays())) return State.Soon;
            return State.Ok;
        }

        // يُستدعى Of لكل خلية عند الرسم، فلا نقرأ الإعداد من القاعدة كل مرة
        static int cachedDays;
        static DateTime cachedAt;
        static int WarnDays()
        {
            if ((Clock.Now - cachedAt).TotalSeconds > 60) { cachedDays = Db.ExpiryWarnDays; cachedAt = Clock.Now; }
            return cachedDays;
        }

        public static readonly Color ExpiredBack = Color.FromArgb(255, 205, 205);
        public static readonly Color SoonBack = Color.FromArgb(255, 232, 180);

        /// <summary>عدد الأصناف الموجودة في المخزون المنتهية أو القريبة من الانتهاء (لشريط الشاشة الرئيسية).</summary>
        public static long CountAlerts()
        {
            return Convert.ToInt64(Db.Scalar(
                "SELECT COUNT(*) FROM Products WHERE IFNULL(ExpiryDate,'')<>'' AND Stock>0 AND ExpiryDate<=date('now','+3 hours',@p0)",
                "+" + Db.ExpiryWarnDays + " day"));
        }
    }

    /// <summary>شاشة الصلاحية: الأصناف ذات تاريخ انتهاء مرتبة من الأقرب، المنتهية بالأحمر والقريبة بالبرتقالي.</summary>
    public class ExpiryForm : Form
    {
        readonly DataGridView grid = new DataGridView();
        readonly CheckBox chkAlerts = new CheckBox { Text = "المنتهية والقريبة من الانتهاء فقط", Checked = true, AutoSize = true, Margin = new Padding(12, 12, 4, 0) };
        readonly CheckBox chkStock = new CheckBox { Text = "الموجودة في المخزون فقط", Checked = true, AutoSize = true, Margin = new Padding(12, 12, 4, 0) };

        readonly Label lblStatus = new Label { AutoSize = true, Margin = new Padding(12, 13, 4, 0), Font = new Font("Segoe UI", 11, FontStyle.Bold), ForeColor = Color.DarkGreen };

        public ExpiryForm()
        {
            UI.Rtl(this);
            Text = "الصلاحية";
            WindowState = FormWindowState.Maximized;
            UI.SetupGrid(grid, true);
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 62, Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            chkAlerts.CheckedChanged += (a, b) => Reload();
            chkStock.CheckedChanged += (a, b) => Reload();
            bar.Controls.Add(chkAlerts);
            bar.Controls.Add(chkStock);
            LossUi.Btn(bar, "إخراج من المخزون (منتهي أو تالف)...", RemoveSelected, Color.FromArgb(250, 225, 200)).Enabled = Session.Can(Perm.Losses);
            bar.Controls.Add(lblStatus);
            grid.AllowUserToAddRows = false; grid.MultiSelect = false; grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            var note = new Label
            {
                Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(8, 10, 8, 0),
                Text = "بالأحمر: منتهي الصلاحية. بالبرتقالي: ينتهي خلال " + Db.ExpiryWarnDays + " يوماً. التواريخ تُكتب لكل صنف من شاشة الأصناف والمخزون (اختيارية)."
            };
            grid.CellFormatting += (a, e) =>
            {
                if (e.RowIndex < 0 || grid.Columns["تاريخ الانتهاء"] == null) return;
                var st = ExpiryUtil.Of(grid.Rows[e.RowIndex].Cells["تاريخ الانتهاء"].Value);
                if (st == ExpiryUtil.State.Expired) e.CellStyle.BackColor = ExpiryUtil.ExpiredBack;
                else if (st == ExpiryUtil.State.Soon) e.CellStyle.BackColor = ExpiryUtil.SoonBack;
            };
            Controls.Add(grid);
            Controls.Add(note);
            Controls.Add(bar);
            Reload();
        }

        void Reload()
        {
            string where = "IFNULL(ExpiryDate,'')<>''";
            if (chkAlerts.Checked) where += " AND ExpiryDate<=date('now','+3 hours',@p0)";
            if (chkStock.Checked) where += " AND Stock>0";
            grid.DataSource = Db.Query(
                "SELECT Name AS \"الصنف\", IFNULL(Category,'') AS \"القسم\", Stock AS \"المخزون\", IFNULL(ProdDate,'') AS \"تاريخ الإنتاج\", " +
                "ExpiryDate AS \"تاريخ الانتهاء\", CAST(julianday(ExpiryDate)-julianday(date('now','+3 hours')) AS INTEGER) AS \"الأيام المتبقية\", Id " +
                "FROM Products WHERE " + where + " ORDER BY ExpiryDate, Name", "+" + Db.ExpiryWarnDays + " day");
            UI.Col(grid, 0).FillWeight = 160;
            if (grid.Columns["المخزون"] != null) grid.Columns["المخزون"].DefaultCellStyle.Format = "0.##";
            if (grid.Columns["Id"] != null) grid.Columns["Id"].Visible = false;
        }

        /// <summary>إخراج الصنف المحدد كخسارة (StockLosses). الصنف له تاريخ انتهاء واحد، فإن بقيت منه كمية أحدث يُكتب تاريخها هنا.</summary>
        void RemoveSelected()
        {
            var r = LossUi.Current(grid);
            if (r == null) { lblStatus.ForeColor = Color.Firebrick; lblStatus.Text = "اختر صنفاً من الجدول."; return; }
            int id = Convert.ToInt32(r["Id"]);
            string name = Convert.ToString(r["الصنف"]), expiry = Convert.ToString(r["تاريخ الانتهاء"]);
            double stock = Db.D(Db.Scalar("SELECT Stock FROM Products WHERE Id=@p0", id));
            using (var f = new RemoveExpiredDialog(name, stock, expiry, Losses.CostSyp(id)))
                while (f.ShowDialog(this) == DialogResult.OK)
                    try
                    {
                        string newExpiry = f.NewExpiry();
                        if (f.Qty > stock && !UI.Confirm(f, "المسجّل في المخزون " + stock.ToString("0.###", CultureInfo.InvariantCulture) + " فقط، فيصير المخزون سالباً. متابعة؟")) continue;
                        Losses.AddDamage(id, f.Qty, f.Reason, "من شاشة الصلاحية (انتهاء " + expiry + ")", newExpiry);
                        Reload();
                        lblStatus.ForeColor = Color.DarkGreen;
                        lblStatus.Text = "✓ أُخرج: " + name + " × " + f.Qty.ToString("0.###", CultureInfo.InvariantCulture) + ". للتراجع: شاشة الخسائر.";
                        return;
                    }
                    catch (Exception ex) { UI.Warn(f, ex.Message); }
        }
    }

    /// <summary>نافذة إخراج صنف منتهٍ: الكمية (كل المخزون افتراضياً)، السبب، وتاريخ انتهاء الباقي إن بقي منه شيء.</summary>
    public class RemoveExpiredDialog : Form
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        readonly TextBox txtQty = new TextBox { Width = 110 }, txtExp = new TextBox { Width = 140 };
        readonly ComboBox cmbReason = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
        readonly Label lblLoss = new Label { AutoSize = true, Font = new Font("Segoe UI", 11, FontStyle.Bold), ForeColor = Color.Firebrick, Margin = new Padding(4, 10, 4, 0) };
        readonly string oldExpiry;

        public double Qty { get { return Db.Num(txtQty.Text); } }
        public string Reason { get { return Convert.ToString(cmbReason.SelectedItem); } }

        public RemoveExpiredDialog(string name, double stock, string expiry, double cost)
        {
            UI.Rtl(this);
            Text = "إخراج من المخزون";
            Width = 560; Height = 360;
            StartPosition = FormStartPosition.CenterParent; FormBorderStyle = FormBorderStyle.FixedDialog; MinimizeBox = false; MaximizeBox = false;
            oldExpiry = expiry;
            var tl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            void Row(string label, Control c) { tl.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(4, 10, 4, 0) }); tl.Controls.Add(c); }
            var title = new Label { Text = name + "\nالمخزون المسجّل: " + stock.ToString("0.###", Inv), AutoSize = true, Font = new Font("Segoe UI", 12, FontStyle.Bold), Margin = new Padding(4, 4, 4, 8) };
            tl.Controls.Add(title); tl.SetColumnSpan(title, 2);
            txtQty.Text = stock > 0 ? stock.ToString("0.###", Inv) : "1";
            Row("الكمية التي تُخرج:", txtQty);
            cmbReason.Items.AddRange(Losses.Reasons);
            cmbReason.SelectedItem = ExpiryUtil.Of(expiry) == ExpiryUtil.State.Expired ? "منتهي الصلاحية" : "تالف";
            Row("السبب:", cmbReason);
            txtExp.Text = expiry;
            Row("تاريخ انتهاء الباقي (إن بقي):", txtExp);
            Row("الخسارة بسعر الشراء:", lblLoss);
            var ok = new Button { Text = "إخراج من المخزون", DialogResult = DialogResult.OK, Width = 170, Height = 42, Margin = new Padding(4, 12, 4, 0) };
            tl.Controls.Add(new Label()); tl.Controls.Add(ok);
            Controls.Add(tl);
            AcceptButton = ok;
            Action upd = () =>
            {
                lblLoss.Text = cost > 0 ? Money.F(Money.R(Qty * cost)) + " ل.س" : "⚠ الصنف بلا سعر شراء";
                txtExp.Enabled = stock - Qty > 0.0005;   // لا باقٍ = لا تاريخ
            };
            txtQty.TextChanged += (a, b) => upd();
            upd();
        }

        /// <summary>التاريخ الجديد للباقي، أو null إن لم يتغيّر أو لم يبقَ شيء. الفارغ يمسح التاريخ.</summary>
        public string NewExpiry()
        {
            if (!txtExp.Enabled) return null;
            if (!ExpiryUtil.TryParse(txtExp.Text, true, out string iso)) throw new InvalidOperationException("تاريخ الانتهاء غير صحيح. اكتبه مثل 2027-03-15 أو 3/2027.");
            return (iso ?? "") == oldExpiry ? null : iso ?? "";
        }
    }
}
