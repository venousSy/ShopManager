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
    /// منتج جديد لباركود ممسوح لم يُعثر على اسمه: إما منتج مستقل، أو تفريعة من صنف رئيسي
    /// (مثل "عصير سلس بلور" ← برتقال، جوافة، مانجا). التفريعات أصناف عادية بمخزونها وباركودها،
    /// وسعرها مشترك: يُحفظ في كل التفريعات، وأي تعديل لاحق لسعر إحداها يُنسخ لأخواتها (مُشغّل في القاعدة).
    /// السعر: سعر الشراء بالليرة أو بالدولار (سعر البيع يُحسب بنسبة 15% ويتبع سعر الصرف)، أو سعر بيع ثابت بالليرة.
    /// </summary>
    public class ScanNewProductDialog : Form
    {
        // تُذكر بين المرات: عند مسح تفريعات نفس الصنف واحدة بعد الأخرى لا يُعاد اختيار الصنف الرئيسي
        static bool lastVariant;
        static string lastGroup = "", lastCat = "";

        public int CreatedId { get; private set; }
        public string CreatedName { get; private set; }
        public string Summary { get; private set; }
        public Action Undo { get; private set; }

        string barcode;                                   // فارغ = بلا باركود (يُكتب اختيارياً في txtBarcode)
        readonly TextBox txtBarcode = new TextBox { PlaceholderText = "اختياري: امسح أو اكتب باركود القطعة" };
        readonly TextBox txtProd = new TextBox { PlaceholderText = "اختياري، مثل 1/2026" };
        readonly TextBox txtExp = new TextBox { PlaceholderText = "اختياري، مثل 15/3/2027" };
        readonly bool withDates;
        readonly Dictionary<string, KeyValuePair<int, string>> groups = new Dictionary<string, KeyValuePair<int, string>>(); // الاسم ← (Id, القسم)

        readonly RadioButton rbSingle = new RadioButton { Text = "منتج مستقل", AutoSize = true };
        readonly RadioButton rbVariant = new RadioButton { Text = "تفريعة من صنف رئيسي (نكهة، حجم...)", AutoSize = true };
        readonly TextBox txtName = new TextBox();
        readonly ComboBox cmbGroup = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
        readonly TextBox txtFlavor = new TextBox();
        readonly TextBox txtOthers = new TextBox { Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, Height = 84 };
        readonly ComboBox cmbCat = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
        readonly TextBox txtCost = new TextBox { Width = 200 };
        readonly ComboBox cmbCur = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
        readonly TextBox txtSell = new TextBox();
        readonly Label lblName = new Label(), lblGroup = new Label(), lblPrice = new Label();
        readonly List<Control> singleRows = new List<Control>(), variantRows = new List<Control>();

        bool sellManual, settingSell;
        // سعر الصنف الرئيسي الحالي عند اختياره (لتنبيه أن تغييره يغيّر سعر كل التفريعات)
        double gCost, gSell; string gCur = "SYP"; int gCount;
        // نسبة الربح لحساب سعر البيع: نسبة الصنف الرئيسي المختار، وإلا 15%
        double curMargin = ProductsForm.DefaultProfitMargin;

        /// <param name="barcode">الباركود الممسوح، أو فارغ (يُكتب في النافذة اختيارياً).</param>
        /// <param name="defaultCur">عملة سعر الشراء الافتراضية (عملة فاتورة المشتريات).</param>
        /// <param name="withDates">إظهار تاريخي الإنتاج والانتهاء (من فاتورة المشتريات).</param>
        public ScanNewProductDialog(string barcode, string typed, string defaultCur = "SYP", bool withDates = false)
        {
            this.barcode = (barcode ?? "").Trim();
            this.withDates = withDates;
            UI.Rtl(this);
            Text = this.barcode != "" ? "منتج جديد للباركود " + this.barcode : "صنف جديد";
            Width = 720; Height = withDates ? 740 : 660;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false;

            var big = new Font("Segoe UI", 13);
            foreach (Control c in new Control[] { txtName, cmbGroup, txtFlavor, cmbCat, txtCost, cmbCur, txtSell, txtBarcode, txtProd, txtExp }) c.Font = big;
            txtOthers.Font = new Font("Segoe UI", 12);
            cmbCur.Items.AddRange(new object[] { "ليرة سورية", "دولار $" });
            cmbCur.SelectedIndex = 0;
            txtCost.PlaceholderText = "اختياري";
            txtSell.PlaceholderText = "يُحسب من سعر الشراء، أو اكتبه";
            txtFlavor.PlaceholderText = "مثل: برتقال";
            txtOthers.PlaceholderText = "اختياري: تفريعات أخرى من نفس الصنف بلا باركود الآن، كل واحدة بسطر (جوافة، مانجا...). تُربط بباركودها لاحقاً بالمسح.";
            foreach (DataRow r in Db.Query("SELECT DISTINCT Category FROM Products WHERE IFNULL(Category,'')<>'' ORDER BY Category").Rows)
                cmbCat.Items.Add(Convert.ToString(r[0]));
            foreach (DataRow r in Db.Query("SELECT Id, Name, IFNULL(Category,'') AS Category FROM ProductGroups ORDER BY Name").Rows)
            {
                string n = Convert.ToString(r["Name"]);
                groups[n] = new KeyValuePair<int, string>(Convert.ToInt32(r["Id"]), Convert.ToString(r["Category"]));
                cmbGroup.Items.Add(n);
            }
            cmbGroup.AutoCompleteMode = AutoCompleteMode.Suggest;     // اقتراح فقط: لا يضيف حروفاً لم تُكتب
            cmbGroup.AutoCompleteSource = AutoCompleteSource.ListItems;
            foreach (var l in new[] { lblName, lblGroup, lblPrice }) { l.AutoSize = true; l.MaximumSize = new Size(500, 0); l.Font = new Font("Segoe UI", 10, FontStyle.Bold); l.Margin = new Padding(3, 0, 3, 6); }

            var tl = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(16, 10, 16, 0) };
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Action<string, Control, List<Control>> row = (label, c, group) =>
            {
                var lbl = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(3, 10, 3, 3) };
                tl.Controls.Add(lbl);
                if (!(c is FlowLayoutPanel)) c.Dock = DockStyle.Fill;
                c.Margin = new Padding(3, 5, 3, 2);
                tl.Controls.Add(c);
                if (group != null) { group.Add(lbl); group.Add(c); }
            };
            Action<Label, List<Control>> note = (l, group) =>
            {
                var spacer = new Label { Width = 1, Height = 1 };
                tl.Controls.Add(spacer); tl.Controls.Add(l);
                if (group != null) { group.Add(spacer); group.Add(l); }
            };

            var mode = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            mode.Controls.Add(rbSingle); mode.Controls.Add(rbVariant);
            var cost = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            cost.Controls.Add(txtCost); cost.Controls.Add(cmbCur);

            if (this.barcode != "") row("الباركود", new Label { Text = this.barcode, AutoSize = true, Font = new Font("Segoe UI", 13, FontStyle.Bold), ForeColor = Color.FromArgb(31, 78, 120) }, null);
            else row("الباركود", txtBarcode, null);
            row("النوع", mode, null);
            row("اسم المنتج", txtName, singleRows);
            note(lblName, singleRows);
            row("الصنف الرئيسي", Host(cmbGroup), variantRows);
            row("التفريعة", txtFlavor, variantRows);
            note(lblGroup, variantRows);
            row("تفريعات أخرى\n(اختياري، كل\nواحدة بسطر)", txtOthers, variantRows);
            row("القسم (اختياري)", Host(cmbCat), null);
            row("سعر الشراء", cost, null);
            row("سعر البيع (ل.س)", txtSell, null);
            note(lblPrice, null);
            if (withDates)
            {
                row("تاريخ الإنتاج", txtProd, null);
                row("تاريخ انتهاء الصلاحية", txtExp, null);
            }

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 62, Padding = new Padding(12, 8, 12, 0) };
            var btnSave = new Button { Text = this.barcode != "" ? "حفظ وربط الباركود (Enter)" : "حفظ (Enter)", AutoSize = true, Height = 42, Font = new Font("Segoe UI", 12, FontStyle.Bold), BackColor = Color.FromArgb(214, 238, 214) };
            var btnClose = new Button { Text = "إلغاء (Esc)", AutoSize = true, Height = 42, Font = new Font("Segoe UI", 12) };
            btnSave.Click += (a, b) => Save();
            btnClose.Click += (a, b) => { DialogResult = DialogResult.Cancel; Close(); };
            buttons.Controls.Add(btnSave); buttons.Controls.Add(btnClose);

            Controls.Add(tl);
            Controls.Add(buttons);
            AcceptButton = btnSave;
            CancelButton = btnClose;

            rbSingle.CheckedChanged += (a, b) => ModeChanged();
            txtName.TextChanged += (a, b) => CheckName();
            cmbGroup.TextChanged += (a, b) => GroupChanged();
            txtFlavor.TextChanged += (a, b) => CheckName();
            txtCost.TextChanged += (a, b) => PriceChanged();
            cmbCur.SelectedIndexChanged += (a, b) => PriceChanged();
            txtSell.TextChanged += (a, b) => { if (!settingSell) sellManual = txtSell.Text.Trim() != ""; PriceChanged(); };

            // تعبئة أولية: ما كُتب في البحث، أو آخر صنف رئيسي استُعمل
            typed = (typed ?? "").Trim();
            cmbCat.Text = lastCat;
            if (typed != "" && groups.ContainsKey(typed)) { rbVariant.Checked = true; cmbGroup.Text = typed; }
            else if (lastVariant) { rbVariant.Checked = true; cmbGroup.Text = lastGroup; txtFlavor.Text = typed; }
            else { rbSingle.Checked = true; txtName.Text = typed; }
            if (defaultCur == "USD") cmbCur.SelectedIndex = 1;
            ModeChanged();
            Shown += (a, b) =>
            {
                Control f = rbSingle.Checked ? (Control)txtName : cmbGroup.Text.Trim() == "" ? (Control)cmbGroup : txtFlavor;
                f.Focus();
                if (f is TextBox t) t.SelectionStart = t.TextLength;
            };
        }

        /// <summary>
        /// قائمة قابلة للكتابة داخل لوحة خاصة بها. كل تغيير نص في النافذة (الملاحظات تحت الخانات تتغيّر مع كل حرف)
        /// يعيد ترتيب الجدول فيُعاد ضبط حجم كل خانة فيه، والقائمة عندها يُعاد ضبط ارتفاع قائمتها المنسدلة،
        /// وويندوز يردّ بتبديل النص المكتوب بأول اسم مطابق محدَّداً كله، فيمحوه الحرف التالي (يضيع أول الاسم).
        /// داخل اللوحة لا يمسّها الترتيب ما دام حجم اللوحة لم يتغيّر.
        /// </summary>
        static Control Host(ComboBox c)
        {
            var p = new Panel { Height = c.PreferredHeight + 2, MinimumSize = new Size(0, c.PreferredHeight + 2) };
            c.Dock = DockStyle.Top;
            p.Controls.Add(c);
            return p;
        }

        bool Variant => rbVariant.Checked;
        string GroupName => cmbGroup.Text.Trim();
        string Cur => cmbCur.SelectedIndex == 1 ? "USD" : "SYP";

        /// <summary>اسم التفريعة الكامل كما يظهر في البيع والفواتير: "عصير سلس بلور برتقال".</summary>
        static string VariantName(string group, string flavor) { return (group + " " + flavor).Trim(); }

        string FinalName => Variant ? (txtFlavor.Text.Trim() == "" ? "" : VariantName(GroupName, txtFlavor.Text.Trim())) : txtName.Text.Trim();

        void ModeChanged()
        {
            SuspendLayout();
            foreach (var c in singleRows) c.Visible = !Variant;
            foreach (var c in variantRows) c.Visible = Variant;
            ResumeLayout();
            if (Variant) GroupChanged(); else { gCount = 0; curMargin = ProductsForm.DefaultProfitMargin; CheckName(); PriceChanged(); }
        }

        void GroupChanged()
        {
            if (!Variant) return;
            gCount = 0;
            curMargin = ProductsForm.DefaultProfitMargin;
            if (groups.TryGetValue(GroupName, out var g))
            {
                var p = Db.Query("SELECT CostPrice, CostCurrency, Margin, SellPrice, (SELECT COUNT(*) FROM Products WHERE GroupId=@p0) AS N FROM Products WHERE GroupId=@p0 LIMIT 1", g.Key);
                if (p.Rows.Count > 0)
                {
                    var r = p.Rows[0];
                    gCount = Convert.ToInt32(r["N"]);
                    gCost = Db.D(r["CostPrice"]); gCur = Convert.ToString(r["CostCurrency"]) == "USD" ? "USD" : "SYP"; gSell = Db.D(r["SellPrice"]);
                    // تعبئة سعر الصنف الرئيسي الحالي
                    txtCost.Text = gCost > 0 ? gCost.ToString("0.##", CultureInfo.InvariantCulture) : "";
                    cmbCur.SelectedIndex = gCur == "USD" ? 1 : 0;
                    bool fixedPrice = Db.D(r["Margin"]) < 0 || gCost <= 0;
                    // نسبة ربح الصنف الرئيسي تبقى كما هي (لا تُستبدل بـ 15%)
                    curMargin = Db.D(r["Margin"]) >= 0 ? Db.D(r["Margin"]) : ProductsForm.DefaultProfitMargin;
                    // قبل كتابة السعر: وإلا يُعيد PriceChanged (من TextChanged) حسابه من سعر الشراء فيمسح السعر الثابت
                    sellManual = fixedPrice && gSell > 0;
                    settingSell = true;
                    try { txtSell.Text = gSell > 0 ? gSell.ToString("0.##", CultureInfo.InvariantCulture) : ""; } finally { settingSell = false; }
                }
                if (g.Value != "") cmbCat.Text = g.Value;
            }
            CheckName();
            PriceChanged();
        }

        static void Mark(Label l, string text, bool error, bool ok = false)
        {
            l.Text = text;
            l.ForeColor = error ? Color.Firebrick : ok ? Color.DarkGreen : Color.DarkOrange;
        }

        bool NameTaken(string n) { return n != "" && Db.Scalar("SELECT 1 FROM Products WHERE Name=@p0", n) != null; }

        void CheckName()
        {
            string n = FinalName;
            Label l = Variant ? lblGroup : lblName;
            if (Variant)
            {
                string head = GroupName == "" ? "اكتب اسم الصنف الرئيسي (مثل: عصير سلس بلور)." :
                              groups.ContainsKey(GroupName) ? "صنف رئيسي موجود، له " + gCount + " تفريعة." :
                              "صنف رئيسي جديد: سيُنشأ \"" + GroupName + "\".";
                if (n == "") { Mark(l, head, false); return; }
                if (NameTaken(n)) { Mark(l, head + "\n⛔ يوجد صنف بنفس الاسم: " + n, true); return; }
                Mark(l, head + "\n✓ سيُحفظ باسم: " + n, false, true);
                return;
            }
            if (n == "") { Mark(l, "", false); return; }
            if (NameTaken(n)) { Mark(l, "⛔ يوجد صنف بنفس الاسم تماماً.", true); return; }
            Mark(l, "✓ اسم جديد", false, true);
        }

        /// <summary>سعر البيع يُحسب فوراً من سعر الشراء (15%، والدولار بسعر الصرف) ما لم يُكتب يدوياً.</summary>
        void PriceChanged()
        {
            double cost = Db.Num(txtCost.Text);
            if (!sellManual)
            {
                settingSell = true;
                try { txtSell.Text = cost > 0 ? Db.AutoPrice(cost, Cur, curMargin, Db.Rate).ToString("0", CultureInfo.InvariantCulture) : ""; }
                finally { settingSell = false; }
            }
            string pct = (curMargin * 100).ToString("0.##", CultureInfo.InvariantCulture) + "%";
            string how = sellManual ? "سعر بيع ثابت." :
                         cost > 0 ? (Cur == "USD" ? "ربح " + pct + " بسعر الصرف " + Db.Rate.ToString("0.##", CultureInfo.InvariantCulture) + "، ويتغيّر سعر البيع مع سعر الصرف." : "ربح " + pct + ".")
                                  : "بلا سعر الآن: يُسعَّر لاحقاً من شاشة الأصناف أو فاتورة الشراء.";
            bool changesGroup = Variant && gCount > 0 && (Math.Abs(cost - gCost) > 1e-9 || Cur != gCur || Math.Abs(Db.Num(txtSell.Text) - gSell) > 1e-9);
            if (changesGroup) Mark(lblPrice, how + "\n⚠ سيتغيّر سعر كل تفريعات \"" + GroupName + "\" (" + gCount + ") إلى هذا السعر.", false);
            else Mark(lblPrice, how + (Variant && GroupName != "" ? "\nالسعر مشترك بين كل تفريعات الصنف الرئيسي." : ""), false, true);
        }

        void Save()
        {
            string name = FinalName;
            if (Variant && GroupName == "") { UI.Warn(this, "اكتب اسم الصنف الرئيسي."); cmbGroup.Focus(); return; }
            if (name == "") { UI.Warn(this, Variant ? "اكتب اسم التفريعة (مثل: برتقال)." : "اكتب اسم المنتج."); (Variant ? (Control)txtFlavor : txtName).Focus(); return; }
            if (NameTaken(name)) { System.Media.SystemSounds.Hand.Play(); UI.Warn(this, "يوجد صنف بنفس الاسم: " + name); return; }
            if (txtBarcode.Parent != null) barcode = txtBarcode.Text.Trim();
            if (barcode != "")
            {
                object other = Db.Scalar("SELECT Name FROM Products WHERE Barcode=@p0", barcode);
                string owner = other != null && !(other is DBNull) ? Convert.ToString(other) : Packs.OwnerText(barcode);
                if (owner != null) { UI.Warn(this, "الباركود " + barcode + " مسجّل على: " + owner); return; }
            }
            string prod = null, exp = null;
            if (withDates && !ExpiryUtil.TryParse(txtProd.Text, false, out prod)) { UI.Warn(this, "تاريخ الإنتاج غير مفهوم. اكتبه مثل 1/2026 أو 15/1/2026 أو اتركه فارغاً."); txtProd.Focus(); return; }
            if (withDates && !ExpiryUtil.TryParse(txtExp.Text, true, out exp)) { UI.Warn(this, "تاريخ الانتهاء غير مفهوم. اكتبه مثل 3/2027 أو 15/3/2027 أو اتركه فارغاً."); txtExp.Focus(); return; }

            double cost = Db.Num(txtCost.Text), sell = Db.Num(txtSell.Text);
            if (cost < 0 || sell < 0) { UI.Warn(this, "السعر غير صحيح."); return; }
            string cur = Cur;
            double margin;
            if (cost > 0 && !sellManual) { margin = curMargin; sell = Db.AutoPrice(cost, cur, margin, Db.Rate); }
            else if (sell > 0) margin = -1;                              // سعر بيع مكتوب: ثابت
            else margin = curMargin;                                    // بلا سعر: النسبة (15% أو نسبة الصنف الرئيسي) عند إدخال سعر الشراء لاحقاً
            string cat = cmbCat.Text.Trim();

            // التفريعات الأخرى (بلا باركود): المكرر والموجود مسبقاً يُتخطّى
            var others = new List<string>();
            var skipped = new List<string>();
            if (Variant)
                foreach (string line in txtOthers.Lines.Select(s => s.Trim()).Where(s => s != "").Distinct())
                {
                    string n = VariantName(GroupName, line);
                    if (n == name || others.Contains(n)) continue;
                    if (NameTaken(n)) skipped.Add(n); else others.Add(n);
                }

            var chP = Db.TableChange.Begin("Products");
            var chG = Db.TableChange.Begin("ProductGroups");
            try
            {
                using (var c = Db.Open())
                using (var tx = c.BeginTransaction())
                {
                    try
                    {
                        object gid = null;
                        if (Variant)
                        {
                            if (groups.TryGetValue(GroupName, out var g)) gid = g.Key;
                            else
                            {
                                Db.ExecTx(c, tx, "INSERT INTO ProductGroups(Name, Category) VALUES(@p0, @p1)", GroupName, cat == "" ? null : cat);
                                gid = Db.LastId(c, tx);
                            }
                        }
                        const string ins = "INSERT INTO Products(Name,Barcode,Category,CostPrice,CostCurrency,SellPrice,Stock,MinStock,Margin,GroupId) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,0,0,@p6,@p7)";
                        Db.ExecTx(c, tx, ins, name, barcode == "" ? null : barcode, cat == "" ? null : cat, cost, cur, sell, margin, gid);
                        CreatedId = (int)Db.LastId(c, tx);
                        if (prod != null || exp != null)
                            Db.ExecTx(c, tx, "UPDATE Products SET ProdDate=@p0, ExpiryDate=@p1 WHERE Id=@p2", prod, exp, CreatedId);
                        foreach (string n in others)
                            Db.ExecTx(c, tx, ins, n, null, cat == "" ? null : cat, cost, cur, sell, margin, gid);
                        // السعر مشترك: كل تفريعات الصنف الرئيسي تأخذ هذا السعر
                        if (gid != null)
                            Db.ExecTx(c, tx, "UPDATE Products SET CostPrice=@p0, CostCurrency=@p1, Margin=@p2, SellPrice=@p3 WHERE GroupId=@p4", cost, cur, margin, sell, gid);
                        tx.Commit();
                    }
                    catch { tx.Rollback(); throw; }
                }
            }
            catch (Exception ex) { UI.Warn(this, "تعذّرت الإضافة: " + ex.Message); return; }

            Action undoP = chP.End(), undoG = chG.End();
            Undo = () => { undoP(); undoG(); };
            CreatedName = name;
            Summary = "✓ أُضيف " + name + (barcode != "" ? " وربط به " + barcode : "") +
                      (others.Count > 0 ? "، ومعه " + others.Count + " تفريعات بلا باركود" : "") +
                      (skipped.Count > 0 ? " (تُخطّي الموجود: " + string.Join("، ", skipped) + ")" : "");
            lastVariant = Variant;
            if (Variant) lastGroup = GroupName;
            lastCat = cat;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}

