using System;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// إضافة منتج سريعة: الاسم، القسم (اختياري)، الباركود (اختياري، بالمسح)، وسعر البيع (اختياري).
    /// التكرار يُكشف أثناء الكتابة: اسم أو باركود موجود يمنع الحفظ ويظهر بالأحمر، والاسم المشابه بالبرتقالي.
    /// Enter يحفظ ويفرّغ الحقول للمنتج التالي (القسم يبقى)، و Esc يغلق.
    /// </summary>
    public class AddProductDialog : Form
    {
        readonly Func<string, string> nameOwner, similarName, barcodeOwner;
        readonly Action<int> onAdded;

        readonly TextBox txtName = new TextBox();
        readonly ComboBox cmbCat = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
        readonly TextBox txtBar = new TextBox();
        readonly TextBox txtSell = new TextBox();
        readonly Label lblName = new Label();
        readonly Label lblBar = new Label();
        readonly Label lblDone = new Label();
        readonly ComboBox cmbGroup = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
        readonly Label lblGroup = new Label();
        readonly Label lblSell = new Label();
        Label lblNameCaption;
        readonly Dictionary<string, KeyValuePair<int, string>> groups = Variants.Groups();
        int added;
        // سعر الصنف الرئيسي المختار (إن وُجد) ليُعبّأ ويُنبَّه عند تغييره
        int gCount; double gCost, gMargin = -1, gSell; string gCur = "SYP";

        public AddProductDialog(Func<string, string> nameOwner, Func<string, string> similarName, Func<string, string> barcodeOwner, Action<int> onAdded)
        {
            this.nameOwner = nameOwner; this.similarName = similarName; this.barcodeOwner = barcodeOwner; this.onAdded = onAdded;
            UI.Rtl(this);
            Text = "إضافة منتج";
            Width = 660; Height = 590;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false;
            KeyPreview = true;

            var big = new Font("Segoe UI", 14);
            foreach (Control c in new Control[] { txtName, cmbCat, txtBar, txtSell, cmbGroup }) c.Font = big;
            foreach (var g in groups.Keys) cmbGroup.Items.Add(g);
            cmbGroup.AutoCompleteMode = AutoCompleteMode.Suggest;     // اقتراح فقط: لا يضيف حروفاً لم تُكتب
            cmbGroup.AutoCompleteSource = AutoCompleteSource.ListItems;
            txtBar.PlaceholderText = "امسح الباركود أو اكتبه (اختياري)";
            txtSell.PlaceholderText = "اختياري";
            foreach (DataRow r in Db.Query("SELECT DISTINCT Category FROM Products WHERE IFNULL(Category,'')<>'' ORDER BY Category").Rows)
                cmbCat.Items.Add(Convert.ToString(r[0]));
            foreach (var l in new[] { lblName, lblBar, lblGroup, lblSell }) { l.AutoSize = true; l.MaximumSize = new Size(440, 0); l.Font = new Font("Segoe UI", 10, FontStyle.Bold); l.Margin = new Padding(3, 0, 3, 6); }

            var tl = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(16, 12, 16, 0) };
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Func<string, Control, Label, Label> row = (label, c, warn) =>
            {
                var cap = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(3, 12, 3, 3) };
                tl.Controls.Add(cap);
                c.Dock = DockStyle.Fill; c.Margin = new Padding(3, 6, 3, 2);
                tl.Controls.Add(c);
                if (warn != null) { tl.Controls.Add(new Label()); tl.Controls.Add(warn); }
                return cap;
            };
            row("الصنف الرئيسي\n(اختياري)", cmbGroup, lblGroup);
            lblNameCaption = row("اسم المنتج", txtName, lblName);
            row("القسم (اختياري)", cmbCat, null);
            row("الباركود", txtBar, lblBar);
            row("سعر البيع (ل.س)", txtSell, lblSell);

            lblDone.Dock = DockStyle.Bottom; lblDone.Height = 34; lblDone.Padding = new Padding(16, 6, 16, 0);
            lblDone.ForeColor = Color.DarkGreen; lblDone.Font = new Font("Segoe UI", 11, FontStyle.Bold);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 60, Padding = new Padding(12, 8, 12, 0) };
            var btnSave = new Button { Text = "حفظ وإضافة التالي (Enter)", AutoSize = true, Height = 42, Font = new Font("Segoe UI", 12, FontStyle.Bold), BackColor = Color.FromArgb(214, 238, 214) };
            var btnClose = new Button { Text = "إغلاق (Esc)", AutoSize = true, Height = 42, Font = new Font("Segoe UI", 12) };
            btnSave.Click += (a, b) => SaveOne();
            btnClose.Click += (a, b) => Close();
            buttons.Controls.Add(btnSave);
            buttons.Controls.Add(btnClose);

            Controls.Add(tl);
            Controls.Add(lblDone);
            Controls.Add(buttons);
            AcceptButton = btnSave;
            CancelButton = btnClose;

            txtName.TextChanged += (a, b) => CheckName();
            txtBar.TextChanged += (a, b) => CheckBarcode();
            cmbGroup.TextChanged += (a, b) => GroupChanged();
            txtSell.TextChanged += (a, b) => CheckSell();
            Shown += (a, b) => txtName.Focus();
            GroupChanged(); CheckName(); CheckBarcode();
        }

        // ---------------- الصنف الرئيسي (التفريعات) ----------------
        string GroupName => cmbGroup.Text.Trim();
        int? GroupId => groups.TryGetValue(GroupName, out var g) ? g.Key : (int?)null;

        /// <summary>الاسم الذي سيُحفظ: بلا صنف رئيسي كما كُتب، ومعه "الصنف الرئيسي + النكهة".</summary>
        string FullName
        {
            get
            {
                string n = txtName.Text.Trim();
                if (GroupName == "" || n == "") return n;
                return TextUtil.Norm(n).StartsWith(TextUtil.Norm(GroupName), StringComparison.Ordinal) ? n : GroupName + " " + n;
            }
        }

        void GroupChanged()
        {
            gCount = 0;
            lblNameCaption.Text = GroupName == "" ? "اسم المنتج" : "النكهة / التفريعة";
            if (GroupName == "") { Mark(lblGroup, "", false); }
            else if (GroupId is int gid)
            {
                var p = Db.Query("SELECT CostPrice, CostCurrency, Margin, SellPrice, (SELECT COUNT(*) FROM Products WHERE GroupId=@p0) AS N FROM Products WHERE GroupId=@p0 LIMIT 1", gid);
                if (p.Rows.Count > 0)
                {
                    var r = p.Rows[0];
                    gCount = Convert.ToInt32(r["N"]); gCost = Db.D(r["CostPrice"]); gCur = Convert.ToString(r["CostCurrency"]) == "USD" ? "USD" : "SYP";
                    gMargin = r["Margin"] is DBNull ? -1 : Db.D(r["Margin"]); gSell = Db.D(r["SellPrice"]);
                    txtSell.Text = gSell > 0 ? gSell.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "";
                }
                if (groups[GroupName].Value != "") cmbCat.Text = groups[GroupName].Value;
                Mark(lblGroup, "صنف رئيسي موجود، له " + gCount + " تفريعة. السعر مشترك بينها.", false, true);
            }
            else Mark(lblGroup, "صنف رئيسي جديد: سيُنشأ \"" + GroupName + "\".", false);
            CheckName(); CheckSell();
        }

        void CheckSell()
        {
            if (GroupId == null || gCount == 0) { Mark(lblSell, "", false); return; }
            double v = Db.Num(txtSell.Text);
            if (txtSell.Text.Trim() == "" || Math.Abs(v - gSell) < 1e-9) Mark(lblSell, "✓ سعر الصنف الرئيسي", false, true);
            else Mark(lblSell, "⚠ سيتغيّر سعر كل تفريعات \"" + GroupName + "\" (" + gCount + ") إلى " + v.ToString("N0") + ".", false);
        }

        // ---------------- الفحص أثناء الكتابة ----------------
        bool nameBlocked, barBlocked;

        void CheckName()
        {
            string typed = txtName.Text.Trim();
            string n = FullName;
            nameBlocked = false;
            if (typed == "") { Mark(lblName, "", false); return; }
            if (LooksLikeBarcode(typed) && txtBar.Text.Trim() == "") { Mark(lblName, "يبدو أنه باركود: سيُنقل لخانة الباركود عند Enter.", false); return; }
            string prefix = n != typed ? "سيُحفظ باسم: " + n + "\n" : "";
            if (prefix != "")
            {
                string own = nameOwner(n);
                if (own != null) { nameBlocked = true; Mark(lblName, prefix + "⛔ موجود مسبقاً بنفس الاسم.", true); return; }
                Mark(lblName, prefix + "✓ اسم جديد", false, true);
                return;
            }
            string same = nameOwner(n);
            if (same != null) { nameBlocked = true; Mark(lblName, "⛔ موجود مسبقاً بنفس الاسم: " + same, true); return; }
            string sim = similarName(n);
            if (sim != null) { Mark(lblName, "⚠ اسم مشابه موجود: " + sim + " (تأكد أنه منتج مختلف)", false); return; }
            Mark(lblName, "✓ اسم جديد", false, true);
        }

        void CheckBarcode()
        {
            string c = txtBar.Text.Trim();
            barBlocked = false;
            if (c == "") { Mark(lblBar, "", false); return; }
            string owner = barcodeOwner(c);
            if (owner != null) { barBlocked = true; Mark(lblBar, "⛔ هذا الباركود مسجّل على: " + owner, true); return; }
            Mark(lblBar, "✓ باركود جديد", false, true);
        }

        static void Mark(Label l, string text, bool error, bool ok = false)
        {
            l.Text = text;
            l.ForeColor = error ? Color.Firebrick : ok ? Color.DarkGreen : Color.DarkOrange;
        }

        static bool LooksLikeBarcode(string s) { return s.Length >= 6 && s.All(char.IsDigit); }

        // ---------------- الحفظ ----------------
        void SaveOne()
        {
            string name = txtName.Text.Trim();
            // مُسح الباركود والمؤشر في خانة الاسم: ننقله لمكانه ونطلب الاسم
            if (LooksLikeBarcode(name) && txtBar.Text.Trim() == "")
            {
                txtBar.Text = name; txtName.Clear(); txtName.Focus();
                return;
            }
            if (name == "") { UI.Warn(this, GroupName == "" ? "اكتب اسم المنتج." : "اكتب النكهة / التفريعة."); txtName.Focus(); return; }
            name = FullName;
            CheckName(); CheckBarcode();
            if (nameBlocked) { System.Media.SystemSounds.Hand.Play(); txtName.Focus(); txtName.SelectAll(); return; }
            if (barBlocked) { System.Media.SystemSounds.Hand.Play(); txtBar.Focus(); txtBar.SelectAll(); return; }
            string sell = txtSell.Text.Trim();
            double price = sell == "" ? 0 : Db.Num(sell);
            if (sell != "" && price < 0) { UI.Warn(this, "سعر البيع غير صحيح."); txtSell.Focus(); return; }
            string cat = cmbCat.Text.Trim();
            string bc = txtBar.Text.Trim();
            int id;
            string group = GroupName;
            int? gid0 = GroupId;
            // السعر: بلا صنف رئيسي كما كان. مع صنف موجود: سعره كاملاً، أو السعر المكتوب إن غُيّر (فيتغيّر للكل)
            double cost = 0, margin = price > 0 ? -1 : ProductsForm.DefaultProfitMargin; string cur = "SYP";   // بسعر مكتوب: ثابت. بلا سعر: 15% تُحسب عند إدخال سعر الشراء
            if (gid0 != null && gCount > 0)
            {
                bool same = sell == "" || Math.Abs(price - gSell) < 1e-9;
                cost = gCost; cur = gCur;
                if (same) { price = gSell; margin = gMargin; } else margin = -1;
            }
            try
            {
                using (var c = Db.Open())
                using (var tx = c.BeginTransaction())
                {
                    try
                    {
                        object gid = gid0;
                        if (group != "" && gid0 == null)
                        {
                            Db.ExecTx(c, tx, "INSERT INTO ProductGroups(Name, Category) VALUES(@p0,@p1)", group, cat == "" ? null : cat);
                            gid = Db.LastId(c, tx);
                        }
                        Db.ExecTx(c, tx, "INSERT INTO Products(Name,Barcode,Category,CostPrice,CostCurrency,SellPrice,Stock,MinStock,Margin,GroupId) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,0,0,@p6,@p7)",
                            name, bc == "" ? null : bc, cat == "" ? null : cat, cost, cur, price, margin, gid);
                        id = (int)Db.LastId(c, tx);
                        if (gid != null)      // السعر مشترك بين كل التفريعات
                            Db.ExecTx(c, tx, "UPDATE Products SET CostPrice=@p0, CostCurrency=@p1, Margin=@p2, SellPrice=@p3 WHERE GroupId=@p4", cost, cur, margin, price, gid);
                        tx.Commit();
                    }
                    catch { tx.Rollback(); throw; }
                }
            }
            catch (Exception ex) { UI.Warn(this, "تعذّرت الإضافة: " + ex.Message); return; }
            if (group != "" && gid0 == null)
            {
                groups[group] = new KeyValuePair<int, string>(Convert.ToInt32(Db.Scalar("SELECT Id FROM ProductGroups WHERE Name=@p0", group)), cat);
                cmbGroup.Items.Add(group);
            }
            added++;
            if (cat != "" && !cmbCat.Items.Contains(cat)) cmbCat.Items.Add(cat);
            onAdded(id);
            System.Media.SystemSounds.Beep.Play();
            lblDone.Text = "✓ أُضيف: " + name + (bc != "" ? " (" + bc + ")" : "") + "   |   أُضيف في هذه النافذة: " + added;
            txtName.Clear(); txtBar.Clear(); txtSell.Clear();     // القسم والصنف الرئيسي يبقيان للمنتج التالي
            GroupChanged();                                        // يعيد تعبئة سعر الصنف الرئيسي (وقد يكون تغيّر للتو)
            txtName.Focus();
        }
    }
}
