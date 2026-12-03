using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// أصناف تنتظر الإدخال: باركودات بيعت في فاتورة البيع بـ "إدخال سريع" (عدد وسعر فقط)،
    /// فسطورها في SaleItems بلا صنف (ProductId = 0) وتحمل الباركود. عند إكمال الصنف تُربط سطوره به.
    /// </summary>
    public static class PendingProducts
    {
        const string Where = "IFNULL(ProductId,0)=0 AND IFNULL(Barcode,'')<>''";

        /// <summary>عدد الباركودات التي تنتظر الإدخال.</summary>
        public static long Count()
        {
            return Convert.ToInt64(Db.Scalar("SELECT COUNT(DISTINCT Barcode) FROM SaleItems WHERE " + Where));
        }

        /// <summary>
        /// يربط كل سطور البيع السريع لهذا الباركود بالصنف: الصنف والاسم في سطور البيع ومرتجعاتها،
        /// والكلفة إن كانت 0 (سعر شراء الصنف بالليرة الآن)، وينقص من مخزون الصنف صافي ما بيع (المباع − المرتجع).
        /// يعيد عملية التراجع، و summary وصفاً لما جرى.
        /// </summary>
        public static Action Link(string barcode, int productId, out string summary)
        {
            DataTable p = Db.Query("SELECT Name, IFNULL(CostPrice,0) AS Cost, IFNULL(CostCurrency,'SYP') AS Cur FROM Products WHERE Id=@p0", productId);
            if (p.Rows.Count == 0) throw new InvalidOperationException("الصنف غير موجود.");
            string pname = Convert.ToString(p.Rows[0]["Name"]);
            double cost = Db.D(p.Rows[0]["Cost"]);
            if (Convert.ToString(p.Rows[0]["Cur"]) == "USD") cost *= Db.Rate;
            cost = Math.Round(cost, 2);

            var chS = Db.TableChange.Begin("SaleItems");
            var chR = Db.TableChange.Begin("SaleReturnItems");
            var chP = Db.TableChange.Begin("Products");
            double sold = 0, returned = 0;
            int lines = 0;
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    // المخزون ينقص بما بيع فعلاً قبل إدخال الصنف: نتيجة البيع لا تعديل يدوي
                    var tag = Audit.Tag(c, tx, "ربط مبيعات الباركود " + barcode + " بالصنف " + pname, true);
                    var rows = new List<object[]>();
                    using (var cmd = Db.Cmd(c, "SELECT Id, SaleId, Name, Qty, IFNULL(Gift,0) FROM SaleItems WHERE Barcode=@p0 AND IFNULL(ProductId,0)=0", new object[] { barcode }, tx))
                    using (var rd = cmd.ExecuteReader())
                        while (rd.Read()) rows.Add(new object[] { Convert.ToInt64(rd[0]), Convert.ToInt64(rd[1]), Convert.ToString(rd[2]), Db.D(rd[3]), Db.D(rd[4]) == 1 });

                    foreach (var r in rows)
                    {
                        long id = (long)r[0], saleId = (long)r[1];
                        string oldName = (string)r[2];
                        string newName = pname + ((bool)r[4] ? InvoiceForm.GiftSuffix : "");
                        // المرتجعات تُطابق سطر البيع غير المسجّل بالاسم (ProductId = 0)، فتُنقل معه للصنف
                        const string retOf = "ReturnId IN (SELECT Id FROM SaleReturns WHERE SaleId=@p0) AND IFNULL(ProductId,0)=0 AND Name=@p1";
                        returned += Db.D(Db.ScalarTx(c, tx, "SELECT IFNULL(SUM(Qty),0) FROM SaleReturnItems WHERE " + retOf, saleId, oldName));
                        Db.ExecTx(c, tx, "UPDATE SaleReturnItems SET ProductId=@p2, Name=@p3, UnitCost=CASE WHEN IFNULL(UnitCost,0)=0 THEN @p4 ELSE UnitCost END WHERE " + retOf,
                                  saleId, oldName, productId, newName, Money.Cost(cost));
                        Db.ExecTx(c, tx, "UPDATE SaleItems SET ProductId=@p0, Name=@p1, UnitCost=CASE WHEN IFNULL(UnitCost,0)=0 THEN @p2 ELSE UnitCost END WHERE Id=@p3",
                                  productId, newName, Money.Cost(cost), id);
                        sold += (double)r[3];
                        lines++;
                    }
                    double net = sold - returned;
                    if (Math.Abs(net) > 1e-9)
                        Db.ExecTx(c, tx, "UPDATE Products SET Stock=IFNULL(Stock,0)-@p0 WHERE Id=@p1", net, productId);
                    tag.Close();
                    tx.Commit();
                }
                catch { tx.Rollback(); throw; }
            }
            Action uS = chS.End(), uR = chR.End(), uP = chP.End();
            string q(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
            summary = "رُبط " + lines + " سطر بيع بالصنف \"" + pname + "\"، ونقص من مخزونه " + q(sold - returned) +
                      (returned > 0 ? " (بيع " + q(sold) + " − مرتجع " + q(returned) + ")" : "") + ".";
            return () => { uP(); uR(); uS(); };
        }
    }

    /// <summary>شاشة الأصناف التي بيعت بإدخال سريع وتنتظر إدخالها كاملاً.</summary>
    public class PendingProductsForm : Form
    {
        readonly DataGridView grid = new DataGridView();
        readonly Label lblStatus = new Label { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(8, 10, 8, 0), Font = new Font("Segoe UI", 11, FontStyle.Bold) };
        readonly UndoStack undo = new UndoStack();

        public PendingProductsForm()
        {
            UI.Rtl(this);
            Text = "أصناف تنتظر الإدخال";
            WindowState = FormWindowState.Maximized;
            KeyPreview = true;
            UI.SetupGrid(grid, true);
            grid.MultiSelect = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.Font = new Font("Segoe UI", 12);
            grid.RowTemplate.Height = grid.Font.Height + 18;
            grid.CellDoubleClick += (a, b) => { if (b.RowIndex >= 0) EnterFull(); };

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, MinimumSize = new Size(0, 62), Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            Button Btn(string text, Action act, Color? back = null)
            {
                var b = new Button { Text = text, AutoSize = true, Height = 40, Font = new Font("Segoe UI", 11, FontStyle.Bold), Margin = new Padding(4, 4, 4, 0) };
                if (back.HasValue) b.BackColor = back.Value;
                b.Click += (s, e) => act();
                bar.Controls.Add(b);
                return b;
            }
            Btn("إدخال الصنف كاملاً (Enter)", EnterFull, Color.FromArgb(214, 238, 214));
            Btn("ربط بصنف موجود...", LinkExisting);
            bar.Controls.Add(UndoStack.MakeButton(DoUndo));

            var note = new Label
            {
                Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(8, 6, 8, 0), ForeColor = Color.DimGray,
                Text = "باركودات بيعت بإدخال سريع (عدد وسعر فقط). عند إدخال الصنف تُربط بيعاته السابقة به، ويُنقص ما بيع من مخزونه.\n" +
                       "إن كان الباركود لصنف موجود أصلاً (عبوة جديدة مثلاً) اختر: ربط بصنف موجود."
            };
            Controls.Add(grid);
            Controls.Add(note);
            Controls.Add(lblStatus);
            Controls.Add(bar);

            KeyDown += (a, b) => { if (b.Control && b.KeyCode == Keys.Z) { b.Handled = true; DoUndo(); } };
            Reload();
        }

        /// <summary>Enter يدخل الصنف المحدد (الجدول وحده كان سيأخذ Enter للانتقال للسطر التالي).</summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Enter && ContainsFocus) { EnterFull(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void Reload(string keep = null)
        {
            if (keep == null) keep = Current();
            grid.DataSource = Db.Query(
                "SELECT si.Barcode AS \"الباركود\", SUM(si.Qty) AS \"الكمية المباعة\", COUNT(DISTINCT si.SaleId) AS \"عدد الفواتير\", " +
                "(SELECT s2.UnitPrice FROM SaleItems s2 WHERE s2.Barcode=si.Barcode AND IFNULL(s2.ProductId,0)=0 AND IFNULL(s2.Gift,0)=0 ORDER BY s2.Id DESC LIMIT 1) AS \"آخر سعر بيع\", " +
                "MAX(s.Date) AS \"آخر بيع\", " +
                "IFNULL((SELECT p.Name FROM Products p WHERE p.Barcode=si.Barcode LIMIT 1),'') AS \"مسجّل الآن على\" " +
                "FROM SaleItems si JOIN Sales s ON s.Id=si.SaleId " +
                "WHERE IFNULL(si.ProductId,0)=0 AND IFNULL(si.Barcode,'')<>'' GROUP BY si.Barcode ORDER BY MAX(s.Date) DESC");
            foreach (var n in new[] { "الكمية المباعة", "عدد الفواتير", "آخر سعر بيع" })
                if (grid.Columns[n] != null) { grid.Columns[n].DefaultCellStyle.Format = "#,0.##"; grid.Columns[n].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; }
            if (grid.Columns["الباركود"] != null) grid.Columns["الباركود"].DefaultCellStyle.Font = new Font("Consolas", 12, FontStyle.Bold);
            foreach (DataGridViewRow r in grid.Rows)
            {
                if (Convert.ToString(r.Cells["مسجّل الآن على"].Value) != "") r.DefaultCellStyle.BackColor = Color.FromArgb(220, 245, 225);
                if (keep != null && Convert.ToString(r.Cells["الباركود"].Value) == keep) grid.CurrentCell = r.Cells[0];
            }
            Text = "أصناف تنتظر الإدخال (" + grid.Rows.Count + ")";
        }

        string Current() { return grid.CurrentRow == null ? null : Convert.ToString(grid.CurrentRow.Cells["الباركود"].Value); }

        void Status(string msg, bool error)
        {
            lblStatus.ForeColor = error ? Color.Firebrick : Color.DarkGreen;
            lblStatus.Text = msg;
        }

        /// <summary>نافذة المنتج الجديد للباركود (اسم، تفريعة، قسم، سعر)، ثم ربط بيعاته السابقة به.</summary>
        void EnterFull()
        {
            string bc = Current();
            if (bc == null) { Status("لا يوجد ما ينتظر الإدخال.", true); return; }
            // سُجّل الباركود على صنف بعد البيع (من شاشة الأصناف أو ربط الباركود): يُربط به مباشرة
            object owner = Db.Scalar("SELECT Id FROM Products WHERE Barcode=@p0 LIMIT 1", bc);
            if (owner != null && !(owner is DBNull))
            {
                string on = Convert.ToString(Db.Scalar("SELECT Name FROM Products WHERE Id=@p0", owner));
                if (!UI.Confirm(this, "الباركود " + bc + " مسجّل الآن على الصنف \"" + on + "\".\nربط بيعاته السابقة بهذا الصنف ونقص ما بيع من مخزونه؟")) return;
                DoLink(bc, Convert.ToInt32(owner), null, "ربط " + bc);
                return;
            }
            double last = grid.CurrentRow.Cells["آخر سعر بيع"].Value is DBNull ? 0 : Db.D(grid.CurrentRow.Cells["آخر سعر بيع"].Value);
            using (var d = new ScanNewProductDialog(bc, ""))
            {
                d.PresetSell(last);
                if (d.ShowDialog(this) != DialogResult.OK) return;
                DoLink(bc, d.CreatedId, d.Undo, "إدخال " + d.CreatedName);
            }
        }

        /// <summary>الباركود لصنف موجود أصلاً: يُختار الصنف، ويُسجَّل الباركود عليه إن لم يكن له باركود (أو باستبداله بعد تأكيد).</summary>
        void LinkExisting()
        {
            string bc = Current();
            if (bc == null) { Status("لا يوجد ما ينتظر الإدخال.", true); return; }
            int pid;
            using (var pk = new ProductPicker(""))
            {
                if (pk.ShowDialog(this) != DialogResult.OK) return;
                pid = pk.SelectedId;
            }
            DataTable p = Db.Query("SELECT Name, IFNULL(Barcode,'') AS Barcode FROM Products WHERE Id=@p0", pid);
            if (p.Rows.Count == 0) return;
            string name = Convert.ToString(p.Rows[0]["Name"]), old = Convert.ToString(p.Rows[0]["Barcode"]);
            object other = Db.Scalar("SELECT Name FROM Products WHERE Barcode=@p0 AND Id<>@p1 LIMIT 1", bc, pid);
            bool setBarcode = old == "";
            if (other != null && !(other is DBNull)) setBarcode = false;     // مسجّل على صنف آخر: لا يُنقل
            else if (old != "" && old != bc)
                setBarcode = UI.Confirm(this, "للصنف \"" + name + "\" باركود آخر: " + old + "\nاستبداله بـ " + bc + " ليُعرف عند المسح القادم؟\n(لا: تُربط البيعات فقط ويبقى باركوده القديم)");
            if (!UI.Confirm(this, "ربط بيعات الباركود " + bc + " بالصنف \"" + name + "\" ونقص ما بيع من مخزونه؟")) return;

            Action undoBc = null;
            if (setBarcode && old != bc)
            {
                var ch = Db.TableChange.Begin("Products");
                Db.Exec("UPDATE Products SET Barcode=@p0 WHERE Id=@p1", bc, pid);
                undoBc = ch.End();
            }
            DoLink(bc, pid, undoBc, "ربط " + bc + " بـ " + name);
        }

        void DoLink(string bc, int productId, Action before, string desc)
        {
            try
            {
                Action u = PendingProducts.Link(bc, productId, out string summary);
                undo.Push(desc, () => { u(); before?.Invoke(); });
                Status("✓ " + summary, false);
            }
            catch (Exception ex)
            {
                // الصنف أُنشئ لكن الربط فشل: يبقى الصنف، والباركود في القائمة لإعادة المحاولة
                Status("تعذّر ربط البيعات: " + ex.Message, true);
                if (before != null) undo.Push(desc, before);
            }
            Reload(bc);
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
