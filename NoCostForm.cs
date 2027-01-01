using System;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// أصناف بلا سعر شراء: كل قطعة منها تُسجَّل بكلفة 0، والتقارير تقدّر ربحها بنسبة 15% (Sql.Cost).
    /// الشاشة تعرضها مرتبة بعدد البيعات بلا كلفة لتُعبّأ الأهم أولاً، ثم تعبّئ كلفة البيعات القديمة.
    /// </summary>
    public static class NoCost
    {
        const string BackfillOp = "تعبئة كلفة المبيعات القديمة";
        const string EstimateOp = "تقدير كلفة البنود غير المسجّلة";

        /// <summary>سطور بيع كلفتها 0 وصنفها له الآن سعر شراء (الأصناف ذات السعر المفتوح مستثناة: كلفتها من المبلغ).</summary>
        static string Fillable(string items)
        {
            return items + " x WHERE IFNULL(x.UnitCost,0)=0 AND IFNULL(x.ProductId,0)>0 AND EXISTS (SELECT 1 FROM Products p WHERE p.Id=x.ProductId " +
                   "AND IFNULL(p.CostPrice,0)>0 AND IFNULL(p.OpenPrice,0)=0)";
        }

        /// <summary>بنود "غير مسجّلة" (بلا صنف ولا باركود) بيعت بكلفة 0. ذات الباركود تنتظر الإدخال وتأخذ كلفتها عند الربط.</summary>
        static string Unregistered(string items)
        {
            return items + " x WHERE IFNULL(x.UnitCost,0)=0 AND IFNULL(x.ProductId,0)=0 AND IFNULL(x.UnitPrice,0)>0" +
                   (items == "SaleItems" ? " AND IFNULL(x.Barcode,'')=''" : "");
        }

        /// <summary>كلفة القطعة بالليرة الآن (الدولار بسعر الصرف الحالي) لسطر من الجدول table.</summary>
        static string CostSypExpr(string table)
        {
            return "(SELECT CASE WHEN p.CostCurrency='USD' THEN p.CostPrice*@p0 ELSE p.CostPrice END FROM Products p WHERE p.Id=" + table + ".ProductId)";
        }

        public struct Counts { public long Fill, FillRet, Unreg, UnregRet; public double UnregValue; }

        public static Counts Count()
        {
            var r = new Counts
            {
                Fill = Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM " + Fillable("SaleItems"))),
                FillRet = Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM " + Fillable("SaleReturnItems"))),
                Unreg = Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM " + Unregistered("SaleItems"))),
                UnregRet = Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM " + Unregistered("SaleReturnItems"))),
                UnregValue = Db.D(Db.Scalar("SELECT IFNULL(SUM(x.Qty*x.UnitPrice),0) FROM " + Unregistered("SaleItems"))),
            };
            return r;
        }

        /// <summary>
        /// يملأ كلفة سطور البيع (ومرتجعاتها) التي كلفتها 0 من سعر شراء الصنف الآن. سطر سجل واحد لكل جدول.
        /// يعيد عملية التراجع، و n عدد السطور.
        /// </summary>
        public static Action Backfill(out int n)
        {
            return Run(BackfillOp, out n, (c, tx, table) =>
                Db.ExecTx(c, tx, "UPDATE " + table + " SET UnitCost=ROUND(" + CostSypExpr(table) + ",6) WHERE Id IN (SELECT x.Id FROM " + Fillable(table) + ")", Db.Rate));
        }

        /// <summary>
        /// بيع سريع رُبط بصنفه قبل أن يُعرف سعر شرائه (أُدخل الصنف، ثم فاتورة شرائه): يأخذ كلفته الآن، كما لو رُبط بعدها.
        /// سطور البيع السريع وحدها (تحمل باركوداً) ومرتجعاتها؛ غيرها يبقى لزر التعبئة.
        /// </summary>
        public static void FillQuickSales()
        {
            string sales = "SELECT x.Id FROM " + Fillable("SaleItems") + " AND x.Barcode>''";
            if (Db.Scalar(sales + " LIMIT 1") == null) return;
            double rate = Db.Rate;
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var tag = Audit.Tag(c, tx, "كلفة البيع السريع من سعر شراء صنفه", true);
                    // المرتجعات أولاً: تُعرف بسطر بيعها، وهو ما زال بلا كلفة
                    Db.ExecTx(c, tx, "UPDATE SaleReturnItems SET UnitCost=ROUND(" + CostSypExpr("SaleReturnItems") + ",6) WHERE Id IN (SELECT x.Id FROM " + Fillable("SaleReturnItems") +
                                     " AND EXISTS (SELECT 1 FROM SaleReturns r JOIN SaleItems si ON si.SaleId=r.SaleId WHERE r.Id=x.ReturnId AND si.ProductId=x.ProductId AND si.Name=x.Name " +
                                     "AND si.Barcode>'' AND IFNULL(si.UnitCost,0)=0))", rate);
                    Db.ExecTx(c, tx, "UPDATE SaleItems SET UnitCost=ROUND(" + CostSypExpr("SaleItems") + ",6) WHERE Id IN (" + sales + ")", rate);
                    tag.Close();
                    tx.Commit();
                }
                catch { tx.Rollback(); throw; }
            }
        }

        /// <summary>
        /// يقدّر كلفة البنود غير المسجّلة من سعر بيعها بنسبة ربح على الكلفة: الكلفة = السعر ÷ (1 + النسبة).
        /// </summary>
        public static Action Estimate(double marginPct, out int n)
        {
            double f = 1 + marginPct / 100.0;
            return Run(EstimateOp + " (ربح " + marginPct.ToString("0.##", CultureInfo.InvariantCulture) + "%)", out n, (c, tx, table) =>
                Db.ExecTx(c, tx, "UPDATE " + table + " SET UnitCost=ROUND(UnitPrice/@p0,6) WHERE Id IN (SELECT x.Id FROM " + Unregistered(table) + ")", f));
        }

        static Action Run(string op, out int n, Action<System.Data.SQLite.SQLiteConnection, System.Data.SQLite.SQLiteTransaction, string> update)
        {
            var chS = Db.TableChange.Begin("SaleItems");
            var chR = Db.TableChange.Begin("SaleReturnItems");
            n = 0;
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    foreach (var table in new[] { "SaleItems", "SaleReturnItems" })
                    {
                        // سطر سجل واحد للعملية بدل سطر لكل بيعة (Bulk)
                        var b = Audit.Bulk.Begin(c, tx, op, table, "UnitCost");
                        update(c, tx, table);
                        n += b.End();
                    }
                    tx.Commit();
                }
                catch { tx.Rollback(); throw; }
            }
            Action uS = chS.End("تراجع: " + op, "UnitCost"), uR = chR.End("تراجع: " + op, "UnitCost");
            return () => { uR(); uS(); };
        }
    }

    /// <summary>شاشة "أصناف بلا سعر شراء": إدخال الكلفة في الجدول مباشرة، ثم تعبئة كلفة المبيعات القديمة.</summary>
    public class NoCostForm : Form
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        readonly DataGridView grid = new DataGridView();
        readonly Label lblStatus = new Label { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(8, 10, 8, 0), Font = new Font("Segoe UI", 11, FontStyle.Bold) };
        readonly Label lblSummary = new Label { Dock = DockStyle.Bottom, Height = 58, Padding = new Padding(8, 6, 8, 0), ForeColor = Color.FromArgb(60, 60, 60) };
        readonly CheckBox chkAll = new CheckBox { Text = "إظهار الأصناف التي لم تُبع بعد", AutoSize = true, Margin = new Padding(14, 14, 4, 0) };
        readonly UndoStack undo = new UndoStack();
        readonly bool canEdit;
        Button btnFill, btnEstimate;
        DataTable tbl;

        public NoCostForm()
        {
            UI.Rtl(this);
            Text = "أصناف بلا سعر شراء";
            WindowState = FormWindowState.Maximized;
            KeyPreview = true;
            canEdit = Session.Can(Perm.Products);

            UI.SetupGrid(grid, false);
            grid.AllowUserToAddRows = false;
            grid.MultiSelect = false;
            grid.EditMode = DataGridViewEditMode.EditOnEnter;
            grid.CellEndEdit += (a, b) => SaveRow(b.RowIndex);
            grid.CellFormatting += Format;
            grid.CurrentCellDirtyStateChanged += (a, b) =>
            {
                // العملة (قائمة) تُحفظ فور الاختيار
                if (grid.CurrentCell is DataGridViewComboBoxCell && grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, MinimumSize = new Size(0, 62), Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            Button Btn(string text, Action act, Color? back = null)
            {
                var b = new Button { Text = text, AutoSize = true, Height = 40, Font = new Font("Segoe UI", 11, FontStyle.Bold), Margin = new Padding(4, 4, 4, 0) };
                if (back.HasValue) b.BackColor = back.Value;
                b.Click += (s, e) => act();
                bar.Controls.Add(b);
                return b;
            }
            btnFill = Btn("تعبئة كلفة المبيعات القديمة", DoBackfill, Color.FromArgb(214, 238, 214));
            btnEstimate = Btn("تقدير كلفة البنود غير المسجّلة...", DoEstimate, Color.FromArgb(250, 236, 205));
            if (canEdit) bar.Controls.Add(UndoStack.MakeButton(DoUndo));
            bar.Controls.Add(chkAll);
            chkAll.CheckedChanged += (a, b) => Reload();
            btnFill.Enabled = btnEstimate.Enabled = canEdit;

            var note = new Label
            {
                Dock = DockStyle.Bottom, Height = 50, Padding = new Padding(8, 6, 8, 0), ForeColor = Color.DimGray,
                Text = "اكتب سعر شراء القطعة في عمود (سعر الشراء) ويُحفظ فوراً. الأصناف ذات السعر الثابت يبقى سعر بيعها كما هو؛ وذات نسبة الربح يُحسب سعر بيعها من جديد.\n" +
                       "بعدها اضغط (تعبئة كلفة المبيعات القديمة) ليحل السعر الحقيقي محل التقدير في ما بيع سابقاً (التقارير تعتبر ربحه 15% حتى ذلك). الأصناف ذات السعر المفتوح (رصيد، موالح...) لا تظهر هنا."
            };
            Controls.Add(grid);
            Controls.Add(note);
            Controls.Add(lblSummary);
            Controls.Add(lblStatus);
            Controls.Add(bar);

            KeyDown += (a, b) => { if (b.Control && b.KeyCode == Keys.Z && !grid.IsCurrentCellInEditMode) { b.Handled = true; DoUndo(); } };
            if (!canEdit) Status("للعرض فقط: تعديل سعر الشراء يحتاج صلاحية (الأصناف والأسعار والمخزون).", true);
            Reload();
        }

        void Reload()
        {
            int keep = CurrentId();
            tbl = Db.Query(
                "SELECT p.Id + 0 AS Id, p.Name, IFNULL(p.Category,'') AS Category, IFNULL(p.SellPrice,0) AS Sell, IFNULL(p.Margin,-1) AS Margin, " +
                "0.0 AS Cost, IFNULL(NULLIF(p.CostCurrency,''),'SYP') AS Cur, " +
                "IFNULL(z.Lines,0) AS Lines, IFNULL(z.Qty,0) AS Qty, IFNULL(z.Amount,0) AS Amount, p.Stock AS Stock, 0 AS Saved " +
                "FROM Products p LEFT JOIN (SELECT ProductId, COUNT(*) AS Lines, SUM(Qty) AS Qty, SUM(Qty*UnitPrice) AS Amount FROM SaleItems " +
                "  WHERE IFNULL(UnitCost,0)=0 GROUP BY ProductId) z ON z.ProductId=p.Id " +
                "WHERE IFNULL(p.CostPrice,0)=0 AND IFNULL(p.OpenPrice,0)=0" + (chkAll.Checked ? "" : " AND IFNULL(z.Lines,0)>0") +
                " ORDER BY IFNULL(z.Lines,0) DESC, IFNULL(z.Amount,0) DESC, p.Name");
            foreach (DataColumn col in tbl.Columns) col.ReadOnly = false;
            grid.DataSource = null;
            grid.Columns.Clear();
            grid.AutoGenerateColumns = false;

            void AddCol(string field, string header, int w, bool ro = true, string fmt = null)
            {
                var c = new DataGridViewTextBoxColumn { DataPropertyName = field, Name = field, HeaderText = header, FillWeight = w, ReadOnly = ro || !canEdit };
                if (fmt != null) { c.DefaultCellStyle.Format = fmt; c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; }
                grid.Columns.Add(c);
            }
            AddCol("Name", "الصنف", 34);
            AddCol("Category", "القسم", 14);
            AddCol("Sell", "سعر البيع", 10, true, Money.Format);
            AddCol("Cost", "سعر الشراء (للقطعة)", 13, false, "#,0.######");
            var cur = new DataGridViewComboBoxColumn
            {
                DataPropertyName = "Cur", Name = "Cur", HeaderText = "العملة", FillWeight = 8, ReadOnly = !canEdit,
                DisplayStyle = DataGridViewComboBoxDisplayStyle.ComboBox, FlatStyle = FlatStyle.Flat,
                DataSource = new[] { new KeyValuePairS("SYP", "ل.س"), new KeyValuePairS("USD", "$") }, ValueMember = "Key", DisplayMember = "Value",
            };
            grid.Columns.Add(cur);
            AddCol("Lines", "بيعات بلا كلفة", 10, true, "#,0");
            AddCol("Qty", "الكمية المباعة", 10, true, "#,0.##");
            AddCol("Amount", "قيمة المبيع", 11, true, Money.Format);
            AddCol("Stock", "المخزون", 8, true, "#,0.##");
            grid.DataSource = tbl;
            grid.Columns["Name"].DefaultCellStyle.Font = new Font("Segoe UI", 12, FontStyle.Bold);
            grid.Columns["Cost"].DefaultCellStyle.BackColor = Color.FromArgb(255, 252, 225);

            foreach (DataGridViewColumn c in grid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            foreach (DataGridViewRow r in grid.Rows)
                if (keep > 0 && Convert.ToInt32(RowOf(r.Index)["Id"]) == keep) { grid.CurrentCell = r.Cells["Cost"]; break; }
            if (grid.CurrentCell == null && grid.Rows.Count > 0) grid.CurrentCell = grid.Rows[0].Cells["Cost"];
            Summarize();
        }

        sealed class KeyValuePairS
        {
            public string Key { get; }
            public string Value { get; }
            public KeyValuePairS(string k, string v) { Key = k; Value = v; }
        }

        /// <summary>صف البيانات خلف سطر الجدول (لا يعتمد على ترتيب العرض).</summary>
        DataRow RowOf(int i)
        {
            if (i < 0 || i >= grid.Rows.Count) return null;
            return (grid.Rows[i].DataBoundItem as DataRowView)?.Row;
        }

        int CurrentId()
        {
            DataRow r = grid.CurrentRow == null ? null : RowOf(grid.CurrentRow.Index);
            return r == null ? 0 : Convert.ToInt32(r["Id"]);
        }

        void Summarize()
        {
            var k = NoCost.Count();
            long products = Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM Products WHERE IFNULL(CostPrice,0)=0 AND IFNULL(OpenPrice,0)=0"));
            long waiting = Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM SaleItems x WHERE IFNULL(x.UnitCost,0)=0 AND IFNULL(x.ProductId,0)>0 AND EXISTS " +
                                                     "(SELECT 1 FROM Products p WHERE p.Id=x.ProductId AND IFNULL(p.CostPrice,0)=0 AND IFNULL(p.OpenPrice,0)=0)"));
            lblSummary.Text =
                "أصناف بلا سعر شراء: " + products + "   |   بيعات تنتظر سعر شراء صنفها: " + waiting + "\n" +
                "بيعات صار لصنفها سعر شراء وكلفتها 0 (تُعبّأ الآن): " + k.Fill + (k.FillRet > 0 ? " + " + k.FillRet + " مرتجع" : "") +
                "   |   بنود غير مسجّلة بلا كلفة: " + k.Unreg + " بقيمة " + Money.F(k.UnregValue) + " ل.س";
            btnFill.Text = "تعبئة كلفة المبيعات القديمة (" + (k.Fill + k.FillRet) + ")";
            btnEstimate.Text = "تقدير كلفة البنود غير المسجّلة (" + (k.Unreg + k.UnregRet) + ")...";
            btnFill.Enabled = canEdit && k.Fill + k.FillRet > 0;
            btnEstimate.Enabled = canEdit && k.Unreg + k.UnregRet > 0;
            Text = "أصناف بلا سعر شراء (" + products + ")";
        }

        void Format(object sender, DataGridViewCellFormattingEventArgs e)
        {
            DataRow r = RowOf(e.RowIndex);
            // خانة الإدخال صفراء في كل الأسطر (الأسطر المتناوبة كانت تغطيها)
            if (e.ColumnIndex >= 0 && grid.Columns[e.ColumnIndex].Name == "Cost") e.CellStyle.BackColor = Color.FromArgb(255, 248, 200);
            if (r != null && Convert.ToInt32(r["Saved"]) == 1)
            {
                e.CellStyle.BackColor = Color.FromArgb(214, 240, 216);
                e.CellStyle.SelectionBackColor = Color.FromArgb(170, 215, 175);
            }
        }

        void Status(string msg, bool error)
        {
            lblStatus.ForeColor = error ? Color.Firebrick : Color.DarkGreen;
            lblStatus.Text = msg;
        }

        /// <summary>يحفظ سعر الشراء والعملة للصنف. ذو نسبة الربح يُعاد حساب سعر بيعه (مثل شاشة الأصناف)، وذو السعر الثابت يبقى سعره.</summary>
        void SaveRow(int i)
        {
            DataRow r = RowOf(i);
            if (!canEdit || r == null) return;
            double cost = Money.Cost(Db.D(r["Cost"]));
            string cur = Convert.ToString(r["Cur"]) == "USD" ? "USD" : "SYP";
            if (cost < 0) { Status("سعر الشراء لا يكون سالباً.", true); return; }
            if (cost == 0) return;   // لم يُكتب سعر بعد (تغيير العملة وحده لا يُحفظ)
            int id = Convert.ToInt32(r["Id"]);
            string name = Convert.ToString(r["Name"]);
            double margin = Db.D(r["Margin"]), sell = Db.D(r["Sell"]);
            double costSyp = cur == "USD" ? cost * Db.Rate : cost;
            if (margin >= 0) sell = Packs.Round5(costSyp * (1 + margin));

            try
            {
                var ch = Db.TableChange.Begin("Products");
                using (Audit.Scope("سعر شراء لصنف بلا كلفة: " + name))
                    Db.Exec("UPDATE Products SET CostPrice=@p0, CostCurrency=@p1, SellPrice=@p2 WHERE Id=@p3", cost, cur, sell, id);
                undo.Push("سعر شراء " + name, ch.End());
                r["Saved"] = 1;
                r["Sell"] = sell;
                string warn = sell > 0 && costSyp >= sell ? "  ⚠ سعر الشراء أعلى من سعر البيع أو يساويه!" : "";
                Status("✓ حُفظ سعر شراء \"" + name + "\": " + Money.F(cost) + (cur == "USD" ? " $" : " ل.س") +
                       (margin >= 0 ? "، وسعر البيع الجديد " + Money.F(sell) : "") + warn, warn != "");
                grid.InvalidateRow(i);
                Summarize();
            }
            catch (Exception ex) { Status("تعذّر الحفظ: " + ex.Message, true); }
        }

        void DoBackfill()
        {
            var k = NoCost.Count();
            if (k.Fill + k.FillRet == 0) { Status("لا توجد بيعات تنتظر التعبئة.", true); return; }
            if (!UI.Confirm(this, "تعبئة كلفة " + k.Fill + " سطر بيع" + (k.FillRet > 0 ? " و" + k.FillRet + " سطر مرتجع" : "") +
                                  " كانت كلفتها 0؟\n\nالكلفة = سعر شراء الصنف الآن (الدولار بسعر الصرف الحالي " + Money.F(Db.Rate) + ").\n" +
                                  "هذا يغيّر أرباح الفترات السابقة في التقارير ليصبح أقرب للحقيقة. يمكن التراجع.")) return;
            try
            {
                Action u = NoCost.Backfill(out int n);
                undo.Push("تعبئة كلفة " + n + " سطر", u);
                Status("✓ عُبّئت كلفة " + n + " سطر بيع ومرتجع.", false);
            }
            catch (Exception ex) { Status("تعذّرت التعبئة: " + ex.Message, true); }
            Reload();
        }

        void DoEstimate()
        {
            var k = NoCost.Count();
            if (k.Unreg + k.UnregRet == 0) { Status("لا توجد بنود غير مسجّلة بلا كلفة.", true); return; }
            string s = Prompt.Ask("تقدير كلفة البنود غير المسجّلة",
                "البنود غير المسجّلة (بيع بلا صنف) كلفتها 0: " + k.Unreg + " سطر بقيمة " + Money.F(k.UnregValue) + " ل.س.\n" +
                "تُقدَّر كلفتها من سعر بيعها بنسبة ربح على الكلفة. مثلاً 15% ⇐ بيع 115 كلفته 100.\nنسبة الربح %:", "15");
            if (s == null) return;
            double m = Db.Num(s);
            if (m < 0 || m > 500 || string.IsNullOrWhiteSpace(s)) { Status("نسبة غير صحيحة.", true); return; }
            try
            {
                Action u = NoCost.Estimate(m, out int n);
                undo.Push("تقدير كلفة " + n + " بند", u);
                Status("✓ قُدّرت كلفة " + n + " بند غير مسجّل بربح " + m.ToString("0.##", Inv) + "%.", false);
            }
            catch (Exception ex) { Status("تعذّر التقدير: " + ex.Message, true); }
            Reload();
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
