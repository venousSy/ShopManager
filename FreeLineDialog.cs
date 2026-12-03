using System;
using System.Drawing;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// بند غير مسجّل في قائمة الأصناف، يُضاف إلى فاتورة البيع وحدها (لا يُنشأ صنف ولا يتغير مخزون).
    /// يُحفظ في SaleItems باسمه وسعره، و ProductId = 0.
    /// </summary>
    public class FreeLineDialog : Form
    {
        public string ItemName { get; private set; }
        public double Qty { get; private set; }
        public double Price { get; private set; }
        public double Cost { get; private set; }

        readonly TextBox txtName = new TextBox();
        readonly TextBox txtQty = new TextBox();
        readonly TextBox txtPrice = new TextBox();
        readonly TextBox txtCost = new TextBox();
        readonly Label lblTotal = new Label();

        public FreeLineDialog(string name)
        {
            UI.Rtl(this);
            Text = "بند غير موجود في قائمة الأصناف";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false;
            ClientSize = new Size(520, 330);
            Font = new Font("Segoe UI", 12);

            var note = new Label
            {
                Text = "يُضاف إلى هذه الفاتورة فقط، ولا يُضاف إلى قائمة الأصناف ولا يغيّر المخزون.",
                ForeColor = Color.DimGray, AutoSize = false, Size = new Size(490, 28), Location = new Point(15, 10)
            };
            Controls.Add(note);

            int y = 48;
            Row("اسم البند:", txtName, ref y);
            Row("الكمية:", txtQty, ref y);
            Row("سعر البيع للواحدة (ل.س):", txtPrice, ref y);
            Row("سعر الشراء (اختياري):", txtCost, ref y);
            txtName.Text = name ?? "";
            txtQty.Text = "1";
            txtCost.PlaceholderText = "للربح في التقارير";

            lblTotal.AutoSize = false; lblTotal.Size = new Size(490, 30); lblTotal.Location = new Point(15, y);
            lblTotal.Font = new Font("Segoe UI", 13, FontStyle.Bold); lblTotal.ForeColor = Color.Navy;
            Controls.Add(lblTotal);
            foreach (var t in new[] { txtQty, txtPrice }) t.TextChanged += (a, b) => ShowTotal();
            ShowTotal();

            var ok = new Button { Text = "إضافة إلى الفاتورة", Size = new Size(200, 40), Location = new Point(15, 275) };
            var cancel = new Button { Text = "إلغاء", DialogResult = DialogResult.Cancel, Size = new Size(110, 40), Location = new Point(225, 275) };
            ok.Click += (a, b) => Accept();
            Controls.Add(ok); Controls.Add(cancel);
            AcceptButton = ok; CancelButton = cancel;
            Shown += (a, b) =>
            {
                var first = txtName.Text.Trim() == "" ? txtName : txtPrice;
                first.Focus(); first.SelectAll();
            };
        }

        void Row(string caption, TextBox box, ref int y)
        {
            Controls.Add(new Label { Text = caption, AutoSize = false, Size = new Size(200, 30), Location = new Point(15, y + 3) });
            box.Size = new Size(290, 30); box.Location = new Point(215, y);
            Controls.Add(box);
            y += 44;
        }

        void ShowTotal()
        {
            double q = Db.Num(txtQty.Text), p = Db.Num(txtPrice.Text);
            lblTotal.Text = "المجموع: " + (q * p).ToString(Money.Format) + " ل.س";
        }

        void Accept()
        {
            string n = txtName.Text.Trim();
            double q = Db.Num(txtQty.Text), p = Db.Num(txtPrice.Text), c = Db.Num(txtCost.Text);
            if (n == "") { UI.Warn(this, "اكتب اسم البند."); txtName.Focus(); return; }
            if (q <= 0) { UI.Warn(this, "الكمية غير صحيحة."); txtQty.Focus(); return; }
            if (p <= 0) { UI.Warn(this, "اكتب سعر البيع."); txtPrice.Focus(); return; }
            if (c < 0) c = 0;
            ItemName = n; Qty = q; Price = p; Cost = c;
            DialogResult = DialogResult.OK;
        }
    }
}
