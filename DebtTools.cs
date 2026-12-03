using System;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>الفواتير التي بقي منها مبلغ على الزبون (الدين) مع رابط لفتح كل فاتورة وطباعتها.
    /// الدفعات والمرتجعات وواصلات الدفتر القديم تُوزَّع على الأقدم أولاً: الرصيد الافتتاحي، ثم أسطر الدفتر القديم
    /// بترتيبها في الشيت، ثم الفواتير بتاريخها. سطر الدفتر رقمه 0 (لا فاتورة له).</summary>
    public class DebtInvoicesForm : Form
    {
        readonly DataGridView grid = new DataGridView();
        readonly int custId;
        readonly string custName;

        public DebtInvoicesForm(int customerId, string name)
        {
            custId = customerId;
            custName = name;
            UI.Rtl(this);
            Text = "فواتير الدين: " + name;
            Width = 1000; Height = 640;
            StartPosition = FormStartPosition.CenterParent;

            UI.SetupGrid(grid, true);
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.MultiSelect = false;
            grid.CellDoubleClick += (a, b) => { if (b.RowIndex >= 0) OpenDetails(); };

            DataTable inv = Db.Query(
                "SELECT Id, substr(Date,1,16) AS d, substr(Date,1,10) AS day, Net, Paid, Remaining FROM Sales " +
                "WHERE CustomerId=@p0 AND Remaining>" + Money.SqlEps + " ORDER BY Date, Id", customerId);
            double pool = Db.D(Db.Scalar("SELECT IFNULL(SUM(Amount),0) FROM Payments WHERE PartyType='C' AND PartyId=@p0", customerId))
                        + Db.D(Db.Scalar("SELECT IFNULL(SUM(DebtReduction),0) FROM SaleReturns WHERE CustomerId=@p0", customerId))
                        + Db.D(Db.Scalar("SELECT IFNULL(SUM(Credit),0) FROM CustomerLedger WHERE CustomerId=@p0", customerId));

            double opening = Db.D(Db.Scalar("SELECT IFNULL(OpeningBalance,0) FROM Customers WHERE Id=@p0", customerId));
            string openDate = Convert.ToString(Db.Scalar("SELECT IFNULL(OpeningDate,'') FROM Customers WHERE Id=@p0", customerId));
            DataTable led = Db.Query(
                "SELECT substr(IFNULL(Date,''),1,16) AS d, substr(IFNULL(Date,''),1,10) AS day, IFNULL(Note,'') AS Note, Debit FROM CustomerLedger " +
                "WHERE CustomerId=@p0 AND IFNULL(Debit,0)>0 ORDER BY Seq, Id", customerId);

            var t = new DataTable();
            t.Columns.Add("رقم الفاتورة", typeof(long));
            t.Columns.Add("التاريخ", typeof(string));
            t.Columns.Add("البيان", typeof(string));
            t.Columns.Add("صافي الفاتورة", typeof(double));
            t.Columns.Add("المدفوع عند البيع", typeof(double));
            t.Columns.Add("المتبقي الأصلي", typeof(double));
            t.Columns.Add("المتبقي الآن", typeof(double));
            t.Columns.Add("عمر الدين (يوم)", typeof(int));
            double total = 0;
            // يأخذ من مجموع الدفعات بقدر المبلغ، ويضيف سطراً إن بقي منه شيء
            Action<long, string, string, string, double, double, double> take = (id, shown, day, desc, net, paid, rem) =>
            {
                double tk = Math.Min(pool, rem);
                pool -= tk;
                double now = rem - tk;
                if (now <= 0.0001) return;
                DateTime dt;
                int days = DateTime.TryParse(day, out dt) ? (int)(Clock.Today - dt).TotalDays : 0;
                t.Rows.Add(id, shown, desc, net, paid, rem, now, days);
                total += now;
            };
            if (opening > 0) take(0L, openDate, openDate, "رصيد سابق مستورد", opening, 0.0, opening);
            foreach (DataRow r in led.Rows)
                take(0L, Convert.ToString(r["d"]), Convert.ToString(r["day"]), "دفتر قديم: " + Convert.ToString(r["Note"]), Db.D(r["Debit"]), 0.0, Db.D(r["Debit"]));
            foreach (DataRow r in inv.Rows)
                take(Convert.ToInt64(r["Id"]), Convert.ToString(r["d"]), Convert.ToString(r["day"]), "فاتورة بيع", Db.D(r["Net"]), Db.D(r["Paid"]), Db.D(r["Remaining"]));
            grid.DataSource = t;
            foreach (DataGridViewColumn c in grid.Columns)
                if (c.ValueType == typeof(double)) { c.DefaultCellStyle.Format = Money.Format; c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; }

            var head = new Label
            {
                Dock = DockStyle.Top, Height = 54, Font = new Font("Segoe UI", 13, FontStyle.Bold), Padding = new Padding(10, 12, 0, 0),
                Text = name + "   |   إجمالي المتبقي: " + total.ToString(Money.Format) + " ل.س   |   نقرتان على الفاتورة لفتح تفاصيلها"
            };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 60, Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            var b1 = new Button { Text = "فتح تفاصيل الفاتورة", AutoSize = true, Margin = new Padding(6, 8, 4, 0) };
            b1.Click += (a, b) => OpenDetails();
            var b2 = new Button { Text = "طباعة الفاتورة", AutoSize = true, Margin = new Padding(6, 8, 4, 0) };
            b2.Click += (a, b) => { int id; if (CurrentId(out id) && id > 0) InvoicePrinter.ShowSale(id); };
            var b3 = new Button { Text = "واتساب الفاتورة", AutoSize = true, Margin = new Padding(6, 8, 4, 0), BackColor = Color.FromArgb(214, 238, 214) };
            b3.Click += (a, b) =>
            {
                int id;
                if (!CurrentId(out id)) return;
                if (id > 0) WhatsApp.SendSale(this, id);
                else UI.Info(this, "هذا دين من دفترك القديم ولا توجد له فاتورة. لإرسال الحساب كله: كشف الحساب ← إرسال الكشف على واتساب.");
            };
            bar.Controls.Add(b1);
            bar.Controls.Add(b2);
            bar.Controls.Add(b3);

            Controls.Add(grid);
            Controls.Add(bar);
            Controls.Add(head);
        }

        bool CurrentId(out int id)
        {
            id = 0;
            if (grid.CurrentRow == null) { UI.Warn(this, "اختر فاتورة أولاً."); return false; }
            id = Convert.ToInt32(grid.CurrentRow.Cells[0].Value);
            return true;
        }

        void OpenDetails()
        {
            int id;
            if (!CurrentId(out id)) return;
            if (id == 0) { UI.Info(this, "هذا دين من دفترك القديم (قبل البدء بالبرنامج) ولا توجد له فاتورة."); return; }
            string head = "فاتورة بيع رقم " + id + "   |   المتبقي الآن: " + Db.D(grid.CurrentRow.Cells["المتبقي الآن"].Value).ToString(Money.Format) + " ل.س";
            new InvoiceDetailsForm(true, id, head).Show();
        }
    }
}
