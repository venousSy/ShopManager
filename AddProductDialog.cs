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
        int added;

        public AddProductDialog(Func<string, string> nameOwner, Func<string, string> similarName, Func<string, string> barcodeOwner, Action<int> onAdded)
        {
            this.nameOwner = nameOwner; this.similarName = similarName; this.barcodeOwner = barcodeOwner; this.onAdded = onAdded;
            UI.Rtl(this);
            Text = "إضافة منتج";
            Width = 620; Height = 470;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false;
            KeyPreview = true;

            var big = new Font("Segoe UI", 14);
            foreach (Control c in new Control[] { txtName, cmbCat, txtBar, txtSell }) c.Font = big;
            txtBar.PlaceholderText = "امسح الباركود أو اكتبه (اختياري)";
            txtSell.PlaceholderText = "اختياري";
            foreach (DataRow r in Db.Query("SELECT DISTINCT Category FROM Products WHERE IFNULL(Category,'')<>'' ORDER BY Category").Rows)
                cmbCat.Items.Add(Convert.ToString(r[0]));
            foreach (var l in new[] { lblName, lblBar }) { l.AutoSize = true; l.Font = new Font("Segoe UI", 10, FontStyle.Bold); l.Margin = new Padding(3, 0, 3, 6); }

            var tl = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(16, 12, 16, 0) };
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Action<string, Control, Label> row = (label, c, warn) =>
            {
                tl.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(3, 12, 3, 3) });
                c.Dock = DockStyle.Fill; c.Margin = new Padding(3, 6, 3, 2);
                tl.Controls.Add(c);
                if (warn != null) { tl.Controls.Add(new Label()); tl.Controls.Add(warn); }
            };
            row("اسم المنتج", txtName, lblName);
            row("القسم (اختياري)", cmbCat, null);
            row("الباركود", txtBar, lblBar);
            row("سعر البيع (ل.س)", txtSell, null);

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
            Shown += (a, b) => txtName.Focus();
            CheckName(); CheckBarcode();
        }

        // ---------------- الفحص أثناء الكتابة ----------------
        bool nameBlocked, barBlocked;

        void CheckName()
        {
            string n = txtName.Text.Trim();
            nameBlocked = false;
            if (n == "") { Mark(lblName, "", false); return; }
            if (LooksLikeBarcode(n) && txtBar.Text.Trim() == "") { Mark(lblName, "يبدو أنه باركود: سيُنقل لخانة الباركود عند Enter.", false); return; }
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
            if (name == "") { UI.Warn(this, "اكتب اسم المنتج."); txtName.Focus(); return; }
            CheckName(); CheckBarcode();
            if (nameBlocked) { System.Media.SystemSounds.Hand.Play(); txtName.Focus(); txtName.SelectAll(); return; }
            if (barBlocked) { System.Media.SystemSounds.Hand.Play(); txtBar.Focus(); txtBar.SelectAll(); return; }
            string sell = txtSell.Text.Trim();
            double price = sell == "" ? 0 : Db.Num(sell);
            if (sell != "" && price < 0) { UI.Warn(this, "سعر البيع غير صحيح."); txtSell.Focus(); return; }
            string cat = cmbCat.Text.Trim();
            string bc = txtBar.Text.Trim();
            int id;
            try
            {
                Db.Exec("INSERT INTO Products(Name,Barcode,Category,CostPrice,CostCurrency,SellPrice,Stock,MinStock,Margin) VALUES(@p0,@p1,@p2,0,'SYP',@p3,0,0,@p4)",
                    name, bc == "" ? null : bc, cat == "" ? null : cat, price,
                    price > 0 ? -1 : ProductsForm.DefaultProfitMargin);   // بسعر مكتوب: ثابت. بلا سعر: 15% تُحسب عند إدخال سعر الشراء
                id = Convert.ToInt32(Db.Scalar("SELECT Id FROM Products WHERE Name=@p0", name));
            }
            catch (Exception ex) { UI.Warn(this, "تعذّرت الإضافة: " + ex.Message); return; }
            added++;
            if (cat != "" && !cmbCat.Items.Contains(cat)) cmbCat.Items.Add(cat);
            onAdded(id);
            System.Media.SystemSounds.Beep.Play();
            lblDone.Text = "✓ أُضيف: " + name + (bc != "" ? " (" + bc + ")" : "") + "   |   أُضيف في هذه النافذة: " + added;
            txtName.Clear(); txtBar.Clear(); txtSell.Clear();     // القسم يبقى للمنتج التالي
            txtName.Focus();
        }
    }
}
