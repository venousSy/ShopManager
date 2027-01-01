using System;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// باركود العلبة/الكرتونة (جدول PackBarcodes): يُربط بالصنف المفرد مع عدد القطع وآخر سعر للعلبة وعملته.
    /// المخزون وسعر الشراء وسعر البيع تبقى كلها بالقطعة الواحدة.
    /// </summary>
    public static class Packs
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>رابط العلبة مع اسم الصنف ومخزونه، أو null.</summary>
        public static DataRow Find(string barcode)
        {
            barcode = (barcode ?? "").Trim();
            if (barcode == "") return null;
            DataTable t = Db.Query("SELECT b.Barcode, b.ProductId, b.Pieces, IFNULL(b.PackCost,0) AS PackCost, IFNULL(b.Currency,'SYP') AS Currency, p.Name " +
                                   "FROM PackBarcodes b JOIN Products p ON p.Id=b.ProductId WHERE b.Barcode=@p0", barcode);
            return t.Rows.Count > 0 ? t.Rows[0] : null;
        }

        /// <summary>"علبة X (24 قطعة)" إن كان الباركود لعلبة، وإلا null (لفحص تكرار الباركود في شاشات الأصناف).</summary>
        public static string OwnerText(string barcode)
        {
            DataRow r = Find(barcode);
            return r == null ? null : "علبة " + r["Name"] + " (" + Db.D(r["Pieces"]).ToString("0.##", Inv) + " قطعة)";
        }

        public static void Save(string barcode, int productId, double pieces, double packCost, string currency)
        {
            Db.Exec("INSERT OR REPLACE INTO PackBarcodes(Barcode,ProductId,Pieces,PackCost,Currency) VALUES(@p0,@p1,@p2,@p3,@p4)",
                    barcode.Trim(), productId, pieces, packCost, currency == "USD" ? "USD" : "SYP");
        }

        /// <summary>تحويل مبلغ بين الليرة والدولار. usdToSyp: سعر صرف الدولار المستعمل.</summary>
        public static double Convert(double v, string from, string to, double usdToSyp)
        {
            if (from == to || usdToSyp <= 0) return v;
            return from == "USD" ? v * usdToSyp : v / usdToSyp;
        }

        public static string Money(double v, string cur)
        {
            return cur == "USD" ? v.ToString("0.###", Inv) + " $" : v.ToString("#,0.##", Inv) + " ل.س";
        }

        /// <summary>نفس تقريب سعر البيع في الحفظ: لأقرب 5 ليرات.</summary>
        public static double Round5(double v) { return Math.Round(v / 5.0, MidpointRounding.AwayFromZero) * 5; }
    }

    /// <summary>
    /// نافذة العلبة في فاتورة المشتريات: الصنف المفرد (اسم أو باركود القطعة)، عدد القطع، سعر العلبة وعملته، وعدد العلب.
    /// العلبة المعروفة تُفتح ببياناتها المحفوظة فيُعدَّل السعر فقط إن تغيّر.
    /// </summary>
    public class PackDialog : Form
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public int ProductId { get; private set; }
        public string UnitName { get; private set; } = "";
        public double Pieces { get { return Db.Num(txtPieces.Text); } }
        public double PackPrice { get { return Db.Num(txtPrice.Text); } }
        public string Currency { get { return cmbCur.Text == "USD" ? "USD" : "SYP"; } }
        public double Boxes { get { return Db.Num(txtBoxes.Text); } }
        /// <summary>اختار المستخدم "هذا باركود قطعة مفردة": يكمل المتصل بإضافة صنف جديد كالسابق.</summary>
        public bool IsSingleItem { get; private set; }
        /// <summary>اختار المستخدم صنفاً موجوداً بلا باركود وسُجّل الباركود عليه: يضيفه المتصل إلى الفاتورة كقطعة مفردة.</summary>
        public int LinkedProductId { get; private set; }
        /// <summary>ما رُبط من بيع سريع سابق بهذا الباركود بعد تسجيله ("" = لا شيء).</summary>
        public string LinkText { get; private set; } = "";

        readonly string barcode;
        readonly bool askBoxes;
        readonly bool isNew;
        readonly double sypRate;
        readonly TextBox txtUnit = new TextBox();
        readonly Label lblUnit = new Label { AutoSize = false, Height = 46 };
        readonly TextBox txtPieces = new TextBox();
        readonly TextBox txtPrice = new TextBox { Width = 150 };
        readonly ComboBox cmbCur = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
        readonly TextBox txtBoxes = new TextBox { Text = "1" };
        readonly Label lblCalc = new Label { AutoSize = false, Height = 70, Padding = new Padding(12, 4, 12, 0) };
        double unitCost, unitSell, unitMargin = -1;
        string unitCur = "SYP";

        /// <param name="link">رابط محفوظ (Packs.Find) أو null لعلبة جديدة.</param>
        /// <param name="defaultCur">عملة فاتورة المشتريات (للعلبة الجديدة).</param>
        /// <param name="askBoxes">false في قائمة الروابط (تعديل الرابط فقط).</param>
        /// <param name="sypRate">فاتورة بالليرة تُبقي المسعّر بالدولار: سعر صرفها. سعر العلبة يُعرض ويُكتب بالليرة كما في الفاتورة، ويُحفظ بالدولار. 0 = لا.</param>
        public PackDialog(string barcode, DataRow link, string defaultCur, bool askBoxes = true, double sypRate = 0)
        {
            this.sypRate = sypRate;
            this.barcode = barcode.Trim();
            this.askBoxes = askBoxes;
            isNew = link == null;
            UI.Rtl(this);
            Text = link == null ? "باركود علبة / كرتونة جديد" : "علبة / كرتونة";
            Width = 640; Height = askBoxes ? 520 : 470;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false;
            Font = new Font("Segoe UI", 12);

            var head = new Label
            {
                Dock = DockStyle.Top, Height = 58, Padding = new Padding(12, 8, 12, 0), Font = new Font("Segoe UI", 12, FontStyle.Bold),
                Text = link == null ? "الباركود " + this.barcode + " غير مسجّل.\nإن كان لعلبة أو كرتونة: اختر الصنف المفرد الذي بداخلها."
                                    : "علبة \"" + link["Name"] + "\" — الباركود " + this.barcode,
                ForeColor = link == null ? Color.FromArgb(160, 80, 0) : Color.Navy
            };

            var tl = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(12, 4, 12, 4) };
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
            Action<string, Control> row = (label, c) =>
            {
                tl.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(3, 9, 3, 4) });
                c.Dock = DockStyle.Fill; c.Margin = new Padding(3, 5, 3, 4);
                tl.Controls.Add(c);
            };
            txtUnit.PlaceholderText = "اسم الصنف أو امسح باركود القطعة ثم Enter";
            ScanField.Allow(txtUnit);
            row("الصنف المفرد داخل العلبة", txtUnit);
            tl.Controls.Add(new Label());
            lblUnit.Dock = DockStyle.Fill; lblUnit.ForeColor = Color.DimGray; lblUnit.Font = new Font("Segoe UI", 10);
            tl.Controls.Add(lblUnit);
            row("عدد القطع في العلبة", txtPieces);
            cmbCur.Items.AddRange(new object[] { "SYP", "USD" });
            // TableLayoutPanel بأعمدة ثابتة (لا FlowLayoutPanel): انظر ملاحظة الإكمال التلقائي في ComboBox
            var pricePanel = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Height = 32, Margin = new Padding(0) };
            pricePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pricePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            txtPrice.Dock = DockStyle.Fill; cmbCur.Dock = DockStyle.Fill;
            pricePanel.Controls.Add(txtPrice, 0, 0);
            pricePanel.Controls.Add(cmbCur, 1, 0);
            row("سعر شراء العلبة كاملة", pricePanel);
            if (askBoxes) row("عدد العلب المشتراة", txtBoxes);

            lblCalc.Dock = DockStyle.Top;
            lblCalc.Font = new Font("Segoe UI", 11, FontStyle.Bold);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 54, Padding = new Padding(8, 6, 8, 0), FlowDirection = FlowDirection.LeftToRight };
            var ok = new Button { Text = askBoxes ? "إضافة إلى الفاتورة" : "حفظ", Width = 190, Height = 40, Font = new Font("Segoe UI", 12, FontStyle.Bold) };
            var cancel = new Button { Text = "إلغاء", Width = 100, Height = 40, DialogResult = DialogResult.Cancel };
            ok.Click += (a, b) => Accept();
            buttons.Controls.Add(ok);
            buttons.Controls.Add(cancel);
            if (link == null && askBoxes)
            {
                var single = new Button { Text = "هذا باركود قطعة مفردة (صنف جديد)", AutoSize = true, Height = 40 };
                single.Click += (a, b) => { IsSingleItem = true; DialogResult = DialogResult.OK; };
                buttons.Controls.Add(single);
                var existing = new Button { Text = "صنف موجود بلا باركود: بحث بالاسم وربط (F3)", AutoSize = true, Height = 40 };
                existing.Click += (a, b) => LinkToExisting();
                buttons.Controls.Add(existing);
                Height += 46;     // صف الأزرار يلتف إلى سطرين
                buttons.Height = 100;
            }
            CancelButton = cancel;

            Controls.Add(lblCalc);
            Controls.Add(tl);
            Controls.Add(head);
            Controls.Add(buttons);

            foreach (var t in new[] { txtPieces, txtPrice, txtBoxes }) t.TextChanged += (a, b) => Calc();
            cmbCur.SelectedIndexChanged += (a, b) => Calc();
            btnSearchHint();

            if (link != null)
            {
                SetProduct(Convert.ToInt32(link["ProductId"]));
                txtPieces.Text = Db.D(link["Pieces"]).ToString("0.##", Inv);
                double pc = Db.D(link["PackCost"]);
                bool usd = Convert.ToString(link["Currency"]) == "USD";
                if (usd && UsdInSyp) { usd = false; pc = Math.Round(pc * sypRate, 2); }
                txtPrice.Text = pc > 0 ? pc.ToString("0.###", Inv) : "";
                cmbCur.SelectedItem = usd ? "USD" : "SYP";
            }
            else cmbCur.SelectedItem = defaultCur == "USD" ? "USD" : "SYP";
            if (cmbCur.SelectedIndex < 0) cmbCur.SelectedIndex = 0;
            Calc();
            Shown += (a, b) =>
            {
                Control first = ProductId == 0 ? txtUnit : txtPieces.Text == "" ? txtPieces : txtPrice;
                first.Focus();
                if (first is TextBox tb) tb.SelectAll();
            };
        }

        void btnSearchHint() { lblUnit.Text = "اكتب جزءاً من الاسم ثم Enter لاختياره من القائمة، أو امسح باركود القطعة."; }

        /// <summary>Enter ينتقل للخانة التالية؛ في خانة الصنف يبحث عنه أولاً، وفي الخانة الأخيرة يُضيف.</summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.F3 && ProductIdIsNewPack) { LinkToExisting(); return true; }
            if (keyData == Keys.Enter)
            {
                if (ActiveControl == txtUnit) { if (ResolveUnit()) txtPieces.Focus(); return true; }
                if (ActiveControl == txtPieces) { txtPrice.Focus(); txtPrice.SelectAll(); return true; }
                if (ActiveControl == txtPrice && askBoxes) { txtBoxes.Focus(); txtBoxes.SelectAll(); return true; }
                Accept();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        /// <summary>صنف مسعّر بالدولار يُشترى بفاتورة بالليرة.</summary>
        bool UsdInSyp { get { return sypRate > 0 && unitCur == "USD" && unitCost > 0; } }

        bool ProductIdIsNewPack { get { return isNew && askBoxes; } }

        /// <summary>
        /// الباركود الجديد لقطعة صنف موجود في القائمة بلا باركود: يُبحث عن الصنف بالاسم ويُسجَّل الباركود عليه
        /// (باستبدال باركوده القديم بعد تأكيد)، فيُعرف عند المسح القادم ويُضاف إلى الفاتورة.
        /// </summary>
        void LinkToExisting()
        {
            string initial = txtUnit.Text.Trim();
            if (initial == barcode) initial = "";
            int pid;
            using (var pk = new ProductPicker(initial))
            {
                pk.Text = "ربط الباركود " + barcode + " بصنف موجود";
                if (pk.ShowDialog(this) != DialogResult.OK || pk.SelectedId <= 0) return;
                pid = pk.SelectedId;
            }
            DataTable p = Db.Query("SELECT Name, IFNULL(Barcode,'') AS Barcode FROM Products WHERE Id=@p0", pid);
            if (p.Rows.Count == 0) return;
            string name = System.Convert.ToString(p.Rows[0]["Name"]), old = System.Convert.ToString(p.Rows[0]["Barcode"]).Trim();
            object other = Db.Scalar("SELECT Name FROM Products WHERE Barcode=@p0 AND Id<>@p1 LIMIT 1", barcode, pid);
            if (other != null && !(other is DBNull)) { UI.Warn(this, "الباركود " + barcode + " مسجّل على الصنف \"" + other + "\"."); return; }
            string ask = old == "" || old == barcode
                ? "تسجيل الباركود " + barcode + " على الصنف \"" + name + "\" وإضافته إلى الفاتورة؟"
                : "للصنف \"" + name + "\" باركود آخر: " + old + "\nاستبداله بـ " + barcode + " وإضافته إلى الفاتورة؟";
            if (!UI.Confirm(this, ask)) return;
            if (old != barcode)
            {
                try
                {
                    using (Audit.Scope("ربط الباركود " + barcode + " بالصنف «" + name + "» من فاتورة المشتريات"))
                        Db.Exec("UPDATE Products SET Barcode=@p0 WHERE Id=@p1", barcode, pid);
                }
                catch (Exception ex) { UI.Warn(this, "تعذّر حفظ الباركود: " + ex.Message); return; }
            }
            LinkText = PendingProducts.AutoLink(barcode)?.Text ?? "";
            LinkedProductId = pid;
            DialogResult = DialogResult.OK;
        }

        void SetProduct(int id)
        {
            DataTable t = Db.Query("SELECT * FROM Products WHERE Id=@p0", id);
            if (t.Rows.Count == 0) return;
            DataRow p = t.Rows[0];
            ProductId = id;
            UnitName = Convert.ToString(p["Name"]);
            unitCost = Db.D(p["CostPrice"]);
            unitCur = Convert.ToString(p["CostCurrency"]) == "USD" ? "USD" : "SYP";
            unitSell = Db.D(p["SellPrice"]);
            unitMargin = p["Margin"] is DBNull ? -1 : Db.D(p["Margin"]);
            txtUnit.Text = UnitName;
            lblUnit.ForeColor = Color.DarkGreen;
            lblUnit.Text = "✓ " + UnitName + "   (المخزون: " + Db.D(p["Stock"]).ToString("0.##", Inv) + " قطعة)\n" +
                           "شراء القطعة الآن: " + (unitCost > 0 ? Packs.Money(unitCost, unitCur) : "—") +
                           "   ·   المبيع: " + (unitSell > 0 ? unitSell.ToString(Money.Format) + " ل.س" : "—") + (unitMargin < 0 && unitSell > 0 ? " (ثابت)" : "");
            Calc();
        }

        /// <summary>يحوّل ما كُتب في خانة الصنف إلى صنف: باركود قطعة، أو تطابق اسم واضح، أو قائمة اختيار، أو صنف جديد.</summary>
        bool ResolveUnit()
        {
            string s = txtUnit.Text.Trim();
            if (s == "") { lblUnit.ForeColor = Color.Firebrick; lblUnit.Text = "اكتب اسم الصنف المفرد أو امسح باركود القطعة."; return false; }
            if (ProductId > 0 && s == UnitName) return true;
            if (s == barcode) { lblUnit.ForeColor = Color.Firebrick; lblUnit.Text = "هذا باركود العلبة نفسها. امسح باركود القطعة الواحدة أو اكتب اسمها."; txtUnit.SelectAll(); return false; }

            object byCode = Db.Scalar("SELECT Id FROM Products WHERE Barcode=@p0", s);
            if (byCode != null && !(byCode is DBNull)) { SetProduct(System.Convert.ToInt32(byCode)); return true; }
            DataRow otherPack = Packs.Find(s);
            if (otherPack != null) { SetProduct(System.Convert.ToInt32(otherPack["ProductId"])); return true; }

            bool numeric = s.Length >= 6 && s.Trim('0', '1', '2', '3', '4', '5', '6', '7', '8', '9') == "";
            var hits = numeric ? new System.Collections.Generic.List<SmartSearch.Hit>() : SmartSearch.FromDb().Search(s);
            var clear = SmartSearch.Clear(hits);
            if (clear != null) { SetProduct(clear.Id); return true; }
            if (hits.Count > 0)
            {
                using (var pk = new ProductPicker(s))
                    if (pk.ShowDialog(this) == DialogResult.OK && pk.SelectedId > 0) { SetProduct(pk.SelectedId); return true; }
                txtUnit.Focus();
                return false;
            }
            // لا صنف بهذا الاسم أو الباركود: إضافته صنفاً جديداً
            if (!UI.Confirm(this, (numeric ? "باركود القطعة " + s : "الصنف \"" + s + "\"") + " غير موجود في قائمة الأصناف.\nإضافته صنفاً جديداً الآن؟"))
            { txtUnit.Focus(); txtUnit.SelectAll(); return false; }
            int newId;
            using (var d = new ScanNewProductDialog(numeric ? s : "", numeric ? "" : s, Currency, true))     // مستقل أو تفريعة
                newId = d.ShowDialog(this) == DialogResult.OK ? d.CreatedId : 0;
            if (newId == 0) { txtUnit.Focus(); return false; }
            SetProduct(newId);
            return true;
        }

        void Calc()
        {
            double pieces = Pieces, price = PackPrice;
            if (pieces <= 0 || price <= 0) { lblCalc.ForeColor = Color.DimGray; lblCalc.Text = "اكتب عدد القطع وسعر العلبة: يُقسم السعر على القطع تلقائياً."; return; }
            double unit = price / pieces;
            double unitSyp = UsdInSyp && Currency == "SYP" ? unit / sypRate * Db.Rate : Packs.Convert(unit, Currency, "SYP", Db.Rate);
            string s = "سعر شراء القطعة: " + Packs.Money(unit, Currency) + (Currency == "USD" ? "  (≈ " + unitSyp.ToString(Money.Format) + " ل.س)" : UsdInSyp ? "  (= " + Packs.Money(unit / sypRate, "USD") + " ويبقى بالدولار)" : "");
            lblCalc.ForeColor = Color.Navy;
            if (ProductId > 0 && unitSell > 0)
            {
                double sell = unitMargin >= 0 ? Packs.Round5(unitSyp * (1 + unitMargin)) : unitSell;
                double m = sell / unitSyp - 1;
                s += "\nسعر المبيع " + (unitMargin >= 0 ? "بعد الشراء" : "الثابت") + ": " + sell.ToString(Money.Format) + " ل.س  —  الربح " + (m * 100).ToString("0.#") + "% من سعر الشراء";
                if (m < Db.MinMargin) { s += "  ⚠ أقل من " + (Db.MinMargin * 100).ToString("0.#") + "%"; lblCalc.ForeColor = Color.Firebrick; }
            }
            if (askBoxes && Boxes > 0) s += "\nسيُضاف إلى المخزون: " + (Boxes * pieces).ToString("0.##", Inv) + " قطعة";
            lblCalc.Text = s;
        }

        void Accept()
        {
            if (ProductId == 0 || txtUnit.Text.Trim() != UnitName) { if (!ResolveUnit()) return; }
            if (Pieces <= 0) { UI.Warn(this, "اكتب عدد القطع في العلبة."); txtPieces.Focus(); return; }
            if (PackPrice < 0) { UI.Warn(this, "سعر العلبة غير صحيح."); txtPrice.Focus(); return; }
            if (askBoxes && Boxes <= 0) { UI.Warn(this, "اكتب عدد العلب."); txtBoxes.Focus(); return; }
            bool toUsd = UsdInSyp && Currency == "SYP";
            try { Packs.Save(barcode, ProductId, Pieces, toUsd ? Money.Cost(PackPrice / sypRate) : PackPrice, toUsd ? "USD" : Currency); }
            catch (Exception ex) { UI.Warn(this, "تعذّر حفظ رابط العلبة: " + ex.Message); return; }
            LinkText = PendingProducts.AutoLink(barcode)?.Text ?? "";
            DialogResult = DialogResult.OK;
        }
    }

    /// <summary>
    /// تنبيه عند إضافة سطر مشتريات: تغيّر سعر الشراء لصنف سعر مبيعه ثابت، أو ربح أقل من الحد (8% من سعر الشراء افتراضياً).
    /// يعيد نسبة الربح الجديدة (كسراً) إن اختار "تحديث سعر المبيع"، أو -1 لإبقائه.
    /// </summary>
    public class PriceAlertDialog : Form
    {
        public double ChosenMargin { get; private set; } = -1;
        readonly TextBox txtMargin = new TextBox { Width = 90, Font = new Font("Segoe UI", 14) };
        readonly Label lblNew = new Label { AutoSize = true, Margin = new Padding(12, 10, 4, 0), Font = new Font("Segoe UI", 12, FontStyle.Bold), ForeColor = Color.DarkGreen };
        readonly double newCostSyp;

        public PriceAlertDialog(string name, double oldCostSyp, double newCostSyp, double sellNow, bool fixedPrice, double marginNow, double marginAfter, bool costChanged)
        {
            this.newCostSyp = newCostSyp;
            UI.Rtl(this);
            Text = "تنبيه سعر";
            Width = 620; Height = 360;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false;
            Font = new Font("Segoe UI", 12);

            double min = Db.MinMargin;
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("⚠ " + name);
            sb.AppendLine();
            if (costChanged && oldCostSyp > 0)
                sb.AppendLine("سعر شراء القطعة تغيّر: " + oldCostSyp.ToString("#,0.##") + " ← " + newCostSyp.ToString("#,0.##") + " ل.س" +
                              (newCostSyp > oldCostSyp ? "  (ارتفع)" : "  (انخفض)"));
            else sb.AppendLine("سعر شراء القطعة: " + newCostSyp.ToString("#,0.##") + " ل.س");
            sb.AppendLine(fixedPrice ? "سعر المبيع ثابت: " + sellNow.ToString(Money.Format) + " ل.س (لا يتغيّر تلقائياً)"
                                     : "سعر المبيع يُحسب بنسبة ربح " + (marginNow * 100).ToString("0.#") + "%");
            sb.Append("الربح بعد هذا الشراء: " + (marginAfter * 100).ToString("0.#") + "% من سعر الشراء");
            if (marginAfter < min) sb.Append("  — أقل من " + (min * 100).ToString("0.#") + "%");
            var info = new Label { Text = sb.ToString(), Dock = DockStyle.Top, Height = 150, Padding = new Padding(14, 12, 14, 0), ForeColor = marginAfter < min ? Color.Firebrick : Color.FromArgb(150, 80, 0) };

            var row = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 50, Padding = new Padding(12, 4, 12, 0), WrapContents = false };
            row.Controls.Add(new Label { Text = "نسبة الربح الجديدة %:", AutoSize = false, Width = 170, Height = 28, Margin = new Padding(4, 10, 4, 0) });
            txtMargin.Text = (Math.Max(ProductsForm.DefaultProfitMargin, marginNow >= 0 ? marginNow : 0) * 100).ToString("0.##", CultureInfo.InvariantCulture);
            row.Controls.Add(txtMargin);
            row.Controls.Add(lblNew);
            txtMargin.TextChanged += (a, b) => ShowNew();

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 60, Padding = new Padding(10, 8, 10, 0), FlowDirection = FlowDirection.LeftToRight };
            var upd = new Button { Text = "تحديث سعر المبيع", Width = 200, Height = 42, Font = new Font("Segoe UI", 12, FontStyle.Bold), BackColor = Color.FromArgb(214, 238, 214) };
            var keep = new Button { Text = "إبقاء السعر كما هو", Width = 200, Height = 42, DialogResult = DialogResult.Cancel };
            upd.Click += (a, b) =>
            {
                double m = Db.Num(txtMargin.Text);
                if (m <= 0) { UI.Warn(this, "اكتب نسبة ربح أكبر من صفر."); txtMargin.Focus(); return; }
                ChosenMargin = m / 100.0;
                DialogResult = DialogResult.OK;
            };
            buttons.Controls.Add(upd);
            buttons.Controls.Add(keep);
            AcceptButton = upd;
            CancelButton = keep;

            Controls.Add(row);
            Controls.Add(info);
            Controls.Add(buttons);
            ShowNew();
            Shown += (a, b) => { txtMargin.Focus(); txtMargin.SelectAll(); };
        }

        void ShowNew()
        {
            double m = Db.Num(txtMargin.Text) / 100.0;
            lblNew.Text = m > 0 ? "سعر المبيع الجديد: " + Packs.Round5(newCostSyp * (1 + m)).ToString(Money.Format) + " ل.س" : "";
        }
    }

    /// <summary>قائمة روابط العلب: تعديل الرابط (الصنف، عدد القطع، السعر) أو حذفه.</summary>
    public class PackLinksForm : Form
    {
        readonly DataGridView grid = new DataGridView();
        readonly string defaultCur;

        public PackLinksForm(string defaultCur)
        {
            this.defaultCur = defaultCur;
            UI.Rtl(this);
            Text = "روابط العلب والكراتين";
            Width = 900; Height = 560;
            StartPosition = FormStartPosition.CenterParent;
            UI.SetupGrid(grid, true);
            grid.Dock = DockStyle.Fill;
            grid.CellDoubleClick += (a, b) => { if (b.RowIndex >= 0) EditCurrent(); };
            grid.KeyDown += (a, b) =>
            {
                if (b.KeyCode == Keys.Enter) { b.Handled = true; EditCurrent(); }
                else if (b.KeyCode == Keys.Delete) { b.Handled = true; DeleteCurrent(); }
            };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(6) };
            var btnEdit = new Button { Text = "تعديل (Enter)", AutoSize = true };
            btnEdit.Click += (a, b) => EditCurrent();
            var btnDel = new Button { Text = "حذف الرابط (Del)", AutoSize = true };
            btnDel.Click += (a, b) => DeleteCurrent();
            bar.Controls.Add(btnEdit);
            bar.Controls.Add(btnDel);
            bar.Controls.Add(new Label { Text = "حذف الرابط لا يمسّ الصنف ولا مخزونه ولا الفواتير السابقة.", AutoSize = true, Margin = new Padding(12, 10, 4, 0), ForeColor = Color.DimGray });
            Controls.Add(grid);
            Controls.Add(bar);
            Reload();
        }

        void Reload()
        {
            grid.DataSource = Db.Query("SELECT b.Barcode AS \"باركود العلبة\", p.Name AS \"الصنف المفرد\", b.Pieces AS \"عدد القطع\", " +
                                       "IFNULL(b.PackCost,0) AS \"سعر العلبة\", IFNULL(b.Currency,'SYP') AS \"العملة\" " +
                                       "FROM PackBarcodes b LEFT JOIN Products p ON p.Id=b.ProductId ORDER BY p.Name");
            if (grid.Columns.Count > 1) grid.Columns[1].FillWeight = 220;
            if (grid.Columns.Count > 2) grid.Columns[2].DefaultCellStyle.Format = "0.##";
        }

        string CurrentBarcode()
        {
            return grid.CurrentRow == null ? null : Convert.ToString(grid.CurrentRow.Cells[0].Value);
        }

        void EditCurrent()
        {
            string bc = CurrentBarcode();
            if (bc == null) return;
            DataRow link = Packs.Find(bc);
            if (link == null) { Reload(); return; }
            using (var d = new PackDialog(bc, link, defaultCur, false))
                if (d.ShowDialog(this) == DialogResult.OK) Reload();
        }

        void DeleteCurrent()
        {
            string bc = CurrentBarcode();
            if (bc == null) return;
            if (!UI.Confirm(this, "حذف رابط العلبة " + bc + "؟\nعند مسحه مرة ثانية في المشتريات يُسأل عنه من جديد.")) return;
            Db.Exec("DELETE FROM PackBarcodes WHERE Barcode=@p0", bc);
            Reload();
        }
    }
}
