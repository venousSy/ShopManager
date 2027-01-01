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
        readonly Func<int, string> onAdded;      // يعيد ما رُبط بالمنتج من بيع سريع سابق ("" = لا شيء)

        readonly TextBox txtName = new TextBox();
        readonly ComboBox cmbCat = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
        readonly TextBox txtBar = new TextBox();
        readonly TextBox txtSell = new TextBox();
        readonly TextBox txtCost = new TextBox { Width = 200 };
        readonly ComboBox cmbCur = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
        readonly TextBox txtMargin = new TextBox { Width = 90, Text = "15" };
        bool sellManual, settingSell;   // سعر بيع كتبه المستخدم بنفسه = ثابت، وإلا يُحسب من الشراء والنسبة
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

        public AddProductDialog(Func<string, string> nameOwner, Func<string, string> similarName, Func<string, string> barcodeOwner, Func<int, string> onAdded)
        {
            this.nameOwner = nameOwner; this.similarName = similarName; this.barcodeOwner = barcodeOwner; this.onAdded = onAdded;
            UI.Rtl(this);
            Text = "إضافة منتج";
            Width = 660; Height = 700;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false;
            KeyPreview = true;

            var big = new Font("Segoe UI", 14);
            foreach (Control c in new Control[] { txtName, cmbCat, txtBar, txtSell, cmbGroup, txtCost, cmbCur, txtMargin }) c.Font = big;
            cmbCur.Items.AddRange(new object[] { "ليرة سورية", "دولار $" });
            cmbCur.SelectedIndex = 0;
            txtCost.PlaceholderText = "اختياري";
            foreach (var g in groups.Keys) cmbGroup.Items.Add(g);
            cmbGroup.AutoCompleteMode = AutoCompleteMode.Suggest;     // اقتراح فقط: لا يضيف حروفاً لم تُكتب
            cmbGroup.AutoCompleteSource = AutoCompleteSource.ListItems;
            txtBar.PlaceholderText = "امسح الباركود أو اكتبه (اختياري)";
            ScanField.Allow(txtBar);
            ScanField.Allow(txtName);     // باركود ممسوح في خانة الاسم يُنقل لخانة الباركود عند Enter
            txtSell.PlaceholderText = "يُحسب من سعر الشراء، أو اكتبه";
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
                if (c is FlowLayoutPanel) c.Margin = new Padding(0, 3, 0, 0);
                else { c.Dock = DockStyle.Fill; c.Margin = new Padding(3, 6, 3, 2); }
                tl.Controls.Add(c);
                if (warn != null) { tl.Controls.Add(new Label()); tl.Controls.Add(warn); }
                return cap;
            };
            row("الصنف الرئيسي\n(اختياري)", cmbGroup, lblGroup);
            lblNameCaption = row("اسم المنتج", txtName, lblName);
            row("القسم (اختياري)", cmbCat, null);
            row("الباركود", txtBar, lblBar);
            var costRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            txtCost.Margin = cmbCur.Margin = new Padding(3, 3, 3, 2);
            costRow.Controls.Add(txtCost); costRow.Controls.Add(cmbCur);
            row("سعر الشراء", costRow, null);
            var marginRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            txtMargin.Margin = new Padding(3, 3, 3, 2);
            marginRow.Controls.Add(txtMargin);
            marginRow.Controls.Add(new Label { Text = "%", AutoSize = true, Margin = new Padding(2, 10, 3, 0), Font = big });
            row("نسبة الربح", marginRow, null);
            row("سعر البيع (ل.س)", txtSell, lblSell);

            lblDone.Dock = DockStyle.Bottom; lblDone.Padding = new Padding(16, 6, 16, 0);
            lblDone.AutoSize = true; lblDone.MinimumSize = new Size(0, 34); lblDone.MaximumSize = new Size(ClientSize.Width, 0);     // يلتف ويرتفع بطول النص: اسم طويل وسطر الربط بعده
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
            txtSell.TextChanged += (a, b) =>
            {
                if (!settingSell) sellManual = txtSell.Text.Trim() != "";
                if (!settingSell && !sellManual) Recalc(); else CheckSell();     // مسح سعر البيع يعيده محسوباً
            };
            txtCost.TextChanged += (a, b) => Recalc();
            cmbCur.SelectedIndexChanged += (a, b) => Recalc();
            txtMargin.TextChanged += (a, b) => Recalc();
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
                    // تعبئة سعر الصنف الرئيسي كاملاً: الشراء والعملة والنسبة والبيع
                    var inv = System.Globalization.CultureInfo.InvariantCulture;
                    settingSell = true;
                    try
                    {
                        txtCost.Text = gCost > 0 ? gCost.ToString("0.###", inv) : "";
                        cmbCur.SelectedIndex = gCur == "USD" ? 1 : 0;
                        txtMargin.Text = (gMargin >= 0 ? gMargin : ProductsForm.DefaultProfitMargin).ToString("0.##%", inv).TrimEnd('%');
                        txtSell.Text = gSell > 0 ? gSell.ToString("0.##", inv) : "";
                    }
                    finally { settingSell = false; }
                    sellManual = gMargin < 0 && gSell > 0;
                }
                if (groups[GroupName].Value != "") cmbCat.Text = groups[GroupName].Value;
                Mark(lblGroup, "صنف رئيسي موجود، له " + gCount + " تفريعة. السعر مشترك بينها.", false, true);
            }
            else Mark(lblGroup, "صنف رئيسي جديد: سيُنشأ \"" + GroupName + "\".", false);
            CheckName(); CheckSell();
        }

        // ---------------- السعر: شراء (ليرة/دولار) + نسبة ربح ← بيع ----------------
        string Cur => cmbCur.SelectedIndex == 1 ? "USD" : "SYP";

        /// <summary>نسبة الربح المكتوبة (15 = 15%) ككسر، أو -1 إن كانت غير صحيحة. فارغة = 15%.</summary>
        double MarginFraction
        {
            get
            {
                string t = txtMargin.Text.Trim().TrimEnd('%').Trim();
                if (t == "") return ProductsForm.DefaultProfitMargin;
                double v = Db.Num(t);
                return v < 0 || (v == 0 && t.Trim('0', '.', '٠') != "") ? -1 : v / 100.0;
            }
        }

        /// <summary>سعر البيع يُحسب فوراً من الشراء والعملة والنسبة، ما لم يكتبه المستخدم بنفسه.</summary>
        void Recalc()
        {
            if (!sellManual)
            {
                double cost = Db.Num(txtCost.Text), m = MarginFraction;
                settingSell = true;
                try { txtSell.Text = cost > 0 && m >= 0 ? Db.AutoPrice(cost, Cur, m, Db.Rate).ToString("0", System.Globalization.CultureInfo.InvariantCulture) : ""; }
                finally { settingSell = false; }
            }
            CheckSell();
        }

        /// <summary>السعر النهائي الذي سيُحفظ: (شراء، عملة، نسبة، بيع). النسبة -1 = سعر بيع ثابت.</summary>
        void FinalPrice(out double cost, out string cur, out double margin, out double sell)
        {
            cost = Db.Num(txtCost.Text); cur = Cur; sell = Db.Num(txtSell.Text);
            double m = MarginFraction;
            if (cost > 0 && !sellManual && m >= 0) { margin = m; sell = Db.AutoPrice(cost, cur, m, Db.Rate); }
            else if (sell > 0) margin = -1;
            else margin = m >= 0 ? m : ProductsForm.DefaultProfitMargin;    // بلا سعر الآن: يُحسب بهذه النسبة عند إدخال سعر الشراء لاحقاً
        }

        void CheckSell()
        {
            if (MarginFraction < 0) { Mark(lblSell, "⛔ نسبة الربح غير صحيحة (اكتب رقماً مثل 15).", true); return; }
            FinalPrice(out double cost, out string cur, out double margin, out double sell);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            string how = margin >= 0 && cost > 0
                ? "✓ ربح " + (margin * 100).ToString("0.##", inv) + "%" + (cur == "USD" ? " بسعر الصرف " + Db.Rate.ToString("0.##", inv) + "، ويتغيّر سعر البيع مع سعر الصرف." : ".")
                : sell > 0 ? "سعر بيع ثابت (كتبته بنفسك). امسحه ليُحسب من سعر الشراء والنسبة."
                : "بلا سعر الآن: يُسعَّر لاحقاً بنسبة " + (margin * 100).ToString("0.##", inv) + "% عند إدخال سعر الشراء.";
            if (GroupId != null && gCount > 0)
            {
                bool same = Math.Abs(sell - gSell) < 1e-9 && Math.Abs(cost - gCost) < 1e-9 && cur == gCur && Math.Abs(margin - gMargin) < 1e-9;
                if (same) { Mark(lblSell, how + "\n✓ سعر الصنف الرئيسي.", false, true); return; }
                Mark(lblSell, how + "\n⚠ سيتغيّر سعر كل تفريعات \"" + GroupName + "\" (" + gCount + ") إلى " + sell.ToString(Money.Format) + ".", false);
                return;
            }
            Mark(lblSell, how, false, margin >= 0 && cost > 0);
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
            if (MarginFraction < 0) { UI.Warn(this, "نسبة الربح غير صحيحة. اكتب رقماً مثل 15."); txtMargin.Focus(); txtMargin.SelectAll(); return; }
            if (Db.Num(txtCost.Text) < 0 || Db.Num(txtSell.Text) < 0) { UI.Warn(this, "السعر غير صحيح."); return; }
            // السعر: من خانات الشراء والعملة والنسبة والبيع. مع صنف رئيسي موجود يصبح سعر كل تفريعاته
            FinalPrice(out double cost, out string cur, out double margin, out double price);
            string cat = cmbCat.Text.Trim();
            string bc = txtBar.Text.Trim();
            int id;
            string group = GroupName;
            int? gid0 = GroupId;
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
            string linked = onAdded(id);
            System.Media.SystemSounds.Beep.Play();
            lblDone.Text = "✓ أُضيف: " + name + (bc != "" ? " (" + bc + ")" : "") + "   |   أُضيف في هذه النافذة: " + added + (linked != "" ? "\n" + linked : "");
            // للمنتج التالي: يبقى القسم والصنف الرئيسي والعملة والنسبة، ويُفرَّغ الباقي
            txtName.Clear(); txtBar.Clear();
            settingSell = true;
            try { txtCost.Clear(); txtSell.Clear(); } finally { settingSell = false; }
            sellManual = false;
            GroupChanged();                                        // يعيد تعبئة سعر الصنف الرئيسي (وقد يكون تغيّر للتو)
            txtName.Focus();
        }
    }
}
