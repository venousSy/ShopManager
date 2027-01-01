using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>الأصناف والمخزون: تعديل مباشر في الجدول، تسعير تلقائي حسب سعر الصرف، استيراد CSV، تراجع.</summary>
    public class ProductsForm : Form
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        /// <summary>GroupId (الصنف الرئيسي للتفريعات) مخفي في الجدول ولا يُعدَّل منه.</summary>
        const string Cols = "Id,Name,Barcode,Category,CostPrice,CostCurrency,Margin,SellPrice,Stock,MinStock,ProdDate,ExpiryDate,GroupId";
        static readonly string[] PriceCols = { "CostPrice", "CostCurrency", "Margin", "SellPrice" };

        SQLiteConnection conn;
        readonly SQLiteDataAdapter ad;
        readonly SQLiteCommandBuilder cb;
        readonly DataTable tbl = new DataTable();
        readonly DataGridView grid = new DataGridView();
        readonly TextBox txtSearch = new TextBox();
        readonly Label lblInfo = new Label();
        readonly UndoStack undo = new UndoStack();
        bool suspend;

        public ProductsForm()
        {
            UI.Rtl(this);
            Text = "الأصناف والمخزون";
            WindowState = FormWindowState.Maximized;
            KeyPreview = true;

            UI.SetupGrid(grid, false);
            grid.AllowUserToDeleteRows = false;
            grid.CellValidating += CheckCellForDuplicates;   // تنبيه التكرار فور مغادرة خلية الاسم أو الباركود
            // عمود القسم: قائمة يمكن الكتابة فيها، والقسم الجديد يُضاف للقائمة قبل قبول القيمة
            grid.EditingControlShowing += (a, e) =>
            {
                if (!(e.Control is ComboBox cb)) return;
                // مربع القائمة نفسه يُعاد استخدامه بين العمودين: العملة اختيار فقط بلا كتابة
                if (grid.CurrentCell?.OwningColumn.Name == "CostCurrency") { cb.DropDownStyle = ComboBoxStyle.DropDownList; return; }
                if (grid.CurrentCell?.OwningColumn.Name != "Category") return;
                cb.DropDownStyle = ComboBoxStyle.DropDown;
                cb.AutoCompleteMode = AutoCompleteMode.None;
                // الكتابة في القائمة لا تُعدّ تعديلاً في الجدول إلا بإخبار الجدول بذلك (وإلا يضيع القسم الجديد المكتوب)
                if (!Equals(cb.Tag, "cat"))
                {
                    cb.Tag = "cat";
                    cb.TextChanged += (s2, e2) => { if (grid.IsCurrentCellInEditMode && grid.EditingControl == cb && grid.CurrentCell?.OwningColumn.Name == "Category") grid.NotifyCurrentCellDirty(true); };
                }
            };
            grid.CellValidating += (a, e) =>
            {
                if (e.ColumnIndex < 0 || grid.Columns[e.ColumnIndex].Name != "Category") return;
                string v = Convert.ToString(e.FormattedValue).Trim();
                EnsureCategoryItem(v);
                // القسم الجديد صار في القائمة: نختاره في مربع التعديل ليُقبل كقيمة للخلية
                if (v != "" && grid.EditingControl is ComboBox cb && !Equals(cb.SelectedItem, v))
                {
                    cb.Items.Clear();
                    foreach (var it in ((DataGridViewComboBoxColumn)grid.Columns["Category"]).Items) cb.Items.Add(it);
                    cb.SelectedItem = v;
                }
            };
            grid.DataError += (a, e) =>
            {
                if (e.ColumnIndex >= 0 && grid.Columns[e.ColumnIndex].Name == "Category")
                {
                    EnsureCategoryItem(Convert.ToString(grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value));
                    e.ThrowException = false;
                }
                // عملة قديمة مكتوبة بشكل غير معروف: تُعرض فارغة بدل رسالة خطأ، وتُصحَّح عند الحفظ
                else if (e.ColumnIndex >= 0 && grid.Columns[e.ColumnIndex].Name == "CostCurrency") e.ThrowException = false;
            };
            // اختيار العملة من القائمة يُعتمد فوراً (يُعاد حساب سعر البيع ويُحفظ) دون انتظار مغادرة الخلية
            grid.CurrentCellDirtyStateChanged += (a, e) =>
            {
                if (!grid.IsCurrentCellDirty || grid.CurrentCell?.OwningColumn.Name != "CostCurrency") return;
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
                BeginInvoke(new Action(() => { if (!IsDisposed && grid.IsCurrentCellInEditMode) grid.EndEdit(); }));
            };
            // الحفظ التلقائي: الصنف الموجود يُحفظ فور الانتهاء من أي خانة، والصنف الجديد عند مغادرة سطره
            grid.CellEndEdit += (a, e) => QueueAutoSave();
            grid.RowValidated += (a, e) => QueueAutoSave();
            // التعديل من نقرة واحدة: النقر على خلية يفتحها للكتابة فوراً (النص محدد، فالكتابة تستبدله).
            // مع Ctrl أو Shift، أو عند تحديد عدة خلايا، يبقى النقر تحديداً عادياً (لزر التفريعات مثلاً).
            grid.CellClick += (a, e) =>
            {
                if (e.RowIndex < 0 || e.ColumnIndex < 0 || Control.ModifierKeys != Keys.None || grid.SelectedCells.Count > 1) return;
                var cell = grid.Rows[e.RowIndex].Cells[e.ColumnIndex];
                if (cell.ReadOnly || grid.IsCurrentCellInEditMode) return;
                grid.BeginEdit(true);
                if (grid.EditingControl is ComboBox cb) cb.DroppedDown = true;     // عمود القسم: تُفتح القائمة مباشرة
            };
            // منتهي الصلاحية بالأحمر، والقريب من الانتهاء بالبرتقالي
            grid.CellFormatting += (a, e) =>
            {
                if (e.RowIndex < 0 || grid.Columns["ExpiryDate"] == null) return;
                // تفريعات صنف رئيسي: خلايا السعر بلون مميز لأن تعديلها يغيّر سعر كل التفريعات
                string cn = grid.Columns[e.ColumnIndex].Name;
                if (Array.IndexOf(PriceCols, cn) >= 0 && grid.Columns["GroupId"] != null && !Blank(grid.Rows[e.RowIndex].Cells["GroupId"].Value))
                {
                    e.CellStyle.BackColor = Color.FromArgb(236, 230, 250);
                    grid.Rows[e.RowIndex].Cells[e.ColumnIndex].ToolTipText = "سعر مشترك: تعديله يغيّر سعر كل تفريعات هذا الصنف الرئيسي عند الحفظ.";
                }
                var st = ExpiryUtil.Of(grid.Rows[e.RowIndex].Cells["ExpiryDate"].Value);
                if (st == ExpiryUtil.State.Expired) e.CellStyle.BackColor = ExpiryUtil.ExpiredBack;
                else if (st == ExpiryUtil.State.Soon) e.CellStyle.BackColor = ExpiryUtil.SoonBack;
                // صنف عليه عرض الآن: خلية سعر البيع بلون العرض وتلميح بسعره ونهايته (قراءة فقط، سعر البيع نفسه لا يتغيّر)
                if (cn == "SellPrice" || cn == "Name") MarkOffer(grid.Rows[e.RowIndex], e, cn == "SellPrice");
            };

            // الشريط يلتفّ لسطر ثانٍ إن لم تتّسع الأزرار (بدل أن يختفي آخرها خارج الشاشة)
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, MinimumSize = new Size(0, 62), Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            txtSearch.Width = 240;
            txtSearch.Margin = new Padding(4, 10, 4, 0);
            txtSearch.PlaceholderText = "بحث بالاسم أو الباركود";
            ScanField.Allow(txtSearch);
            ScanField.AllowColumn(grid, "Barcode");   // الماسح يكتب في عمود الباركود فقط، لا في السعر أو المخزون
            txtSearch.TextChanged += (a, b) => ApplyFilter();
            bar.Controls.Add(UI.Lbl("بحث:"));
            bar.Controls.Add(txtSearch);
            var btnAdd = MakeBtn("إضافة منتج", (a, b) => OpenAddProduct());
            btnAdd.BackColor = Color.FromArgb(214, 238, 214);
            btnAdd.Font = new Font("Segoe UI", 11, FontStyle.Bold);
            bar.Controls.Add(btnAdd);
            var btnVar = MakeBtn("تفريعات / ربط بصنف رئيسي", (a, b) => OpenVariants());
            btnVar.BackColor = Color.FromArgb(236, 230, 250);
            bar.Controls.Add(btnVar);
            bar.Controls.Add(MakeBtn("حفظ الآن", (a, b) => SaveChanges(false)));
            bar.Controls.Add(MakeBtn("حذف الصنف الحالي", (a, b) => DeleteCurrent()));
            if (Session.Can(Perm.Audit))
                bar.Controls.Add(MakeBtn("سجل الصنف", (a, b) =>
                {
                    var r = (grid.CurrentRow?.DataBoundItem as DataRowView)?.Row;
                    if (r == null || !Live(r) || r.RowState == DataRowState.Added || r["Id"] is DBNull) { UI.Warn(this, "اختر صنفاً محفوظاً أولاً."); return; }
                    AuditLogForm.Open(this, "Products", r["Id"], Convert.ToString(r["Name"]));
                }));
            Button btnCols = null;
            btnCols = MakeBtn("إظهار / إخفاء العواميد", (a, b) => ShowColumnMenu(btnCols, new Point(0, btnCols.Height)));
            bar.Controls.Add(btnCols);
            // النقر بالزر الأيمن على عنوان أي عمود يفتح نفس القائمة
            grid.ColumnHeaderMouseClick += (a, e) =>
            {
                if (e.Button == MouseButtons.Right) ShowColumnMenu(grid, grid.PointToClient(Cursor.Position));
            };
            bar.Controls.Add(MakeBtn("استيراد من CSV", (a, b) => ImportCsv()));
            bar.Controls.Add(MakeBtn("ربط الباركود بالمسح", (a, b) => UI.ShowPage(new BarcodeLinkForm(), () => { if (!IsDisposed && tbl.GetChanges() == null) Reload(); })));
            // باركودات بيعت بإدخال سريع من فاتورة البيع (عدد وسعر فقط) وتنتظر إدخال الصنف
            btnPending = MakeBtn("", (a, b) => UI.ShowPage(new PendingProductsForm(), () => { if (!IsDisposed && tbl.GetChanges() == null) Reload(); }));
            ShowPending();
            Activated += (a, b) => ShowPending();      // سُجّل باركود أو بيع من نافذة أخرى
            bar.Controls.Add(btnPending);
            bar.Controls.Add(MakeBtn("تصدير إلى إكسل", (a, b) => ExportExcel()));
            bar.Controls.Add(MakeBtn("اعتماد المخزون كمخزون افتتاحي", (a, b) => SetOpeningStock()));
            bar.Controls.Add(MakeBtn("أسماء المورد المحفوظة", (a, b) => { new AliasesForm().Show(); }));
            bar.Controls.Add(UndoStack.MakeButton(DoUndo));
            lblSaved = new Label { AutoSize = true, Margin = new Padding(14, 14, 4, 0), ForeColor = Color.DarkGreen, Font = new Font("Segoe UI", 11, FontStyle.Bold) };
            bar.Controls.Add(lblSaved);

            lblInfo.Dock = DockStyle.Bottom;
            lblInfo.Height = 64;
            lblInfo.Padding = new Padding(8, 8, 8, 0);
            lblInfo.Text = "اكتب في الجدول مباشرة: كل تعديل يُحفظ تلقائياً (الصنف الجديد يُحفظ عند الانتقال لسطر آخر)، وCtrl+Z يتراجع عن آخر حفظ. عملة الشراء: اخترها من القائمة (ل.س أو $). " +
                           "نسبة الربح: 0.15 تعني 15% فيُحسب سعر البيع تلقائياً ويتغيّر مع سعر الصرف للأصناف المشتراة بالدولار. " +
                           "اتركها -1 لسعر بيع ثابت. وتعديلك يدوياً لسعر البيع يجعله ثابتاً. القسم اختياري. الباركود يُحفظ فور كتابته أو مسحه. " +
                           "تاريخ الإنتاج والانتهاء اختياريان (مثل 15/3/2027 أو 3/2027): المنتهي بالأحمر والقريب بالبرتقالي. " +
                           "خلايا السعر البنفسجية = تفريعات صنف رئيسي سعرها مشترك: تعديل سعر واحدة يغيّر الكل.";

            Controls.Add(grid);
            Controls.Add(lblInfo);
            Controls.Add(bar);

            conn = Db.Open();
            ad = new SQLiteDataAdapter("SELECT " + Cols + " FROM Products ORDER BY Category, Name", conn);
            // التحديث بالمعرّف فقط (لا مقارنة بكل القيم القديمة) حتى لا يفشل الحفظ لأن البيع غيّر المخزون؛
            // المخزون نفسه يُحدَّث من قاعدة البيانات قبل الحفظ في RefreshUntouchedStock.
            cb = new SQLiteCommandBuilder(ad) { ConflictOption = ConflictOption.OverwriteChanges };

            grid.DefaultValuesNeeded += (a, b) =>
            {
                b.Row.Cells["CostCurrency"].Value = "SYP";
                b.Row.Cells["CostPrice"].Value = 0;
                b.Row.Cells["Margin"].Value = DefaultProfitMargin;
                b.Row.Cells["SellPrice"].Value = 0;
                b.Row.Cells["Stock"].Value = 0;
                b.Row.Cells["MinStock"].Value = 0;
            };

            // تسجيل التعديلات غير المحفوظة للتراجع
            tbl.ColumnChanging += (s2, e2) =>
            {
                if (suspend) return;
                DataRow row = e2.Row;
                DataColumn col = e2.Column;
                if (row.RowState == DataRowState.Detached) return;
                object old = row[col];
                if (Equals(old, e2.ProposedValue)) return;
                if (col.ColumnName == "Barcode" && IsSavedRow(row))
                {
                    // الباركود يُحفظ فوراً، فالتراجع يعيده في القاعدة أيضاً، ويفكّ أولاً البيع السريع الذي رُبط به
                    object id = row["Id"];
                    var link = barcodeLink = new PendingProducts.Result[1];
                    undo.Push("باركود", () =>
                    {
                        link[0]?.Undo();
                        // سطره الآن: إعادة تحميل الجدول (بعد إغلاق صفحة أخرى) تستبدل سطوره
                        DataRow now = Live(row) ? row : tbl.Rows.Cast<DataRow>().FirstOrDefault(r => IsSavedRow(r) && Equals(r["Id"], id));
                        suspend = true;
                        try { if (now != null) now[col] = old; Db.Exec("UPDATE Products SET Barcode=@p0 WHERE Id=@p1", Blank(old) ? null : Convert.ToString(old), id); }
                        finally { suspend = false; }
                        if (link[0] != null) ShowStock(link[0]);
                    });
                    return;
                }
                undo.Push("تعديل (" + col.ColumnName + ")", () => { suspend = true; try { row[col] = old; } finally { suspend = false; } });
            };
            // سعر البيع يُحسب فوراً عند كتابة سعر الشراء أو العملة أو النسبة (لا عند الحفظ فقط)
            tbl.ColumnChanged += (s2, e2) =>
            {
                string c = e2.Column.ColumnName;
                if (suspend || repricing || (c != "CostPrice" && c != "CostCurrency" && c != "Margin" && c != "SellPrice")) return;
                DataRow row = e2.Row;
                repricing = true;
                try
                {
                    // سعر بيع كُتب يدوياً يصبح ثابتاً (-1) فلا يُعاد حسابه عند الحفظ
                    if (c == "SellPrice") { if (!Blank(row["Margin"]) && Db.D(row["Margin"]) >= 0 && Db.D(row["SellPrice"]) > 0) row["Margin"] = -1; return; }
                    double cost = Db.D(row["CostPrice"]);
                    double mg = Blank(row["Margin"]) ? -1 : Db.D(row["Margin"]);
                    if (mg < 0 && c != "Margin" && Db.D(row["SellPrice"]) <= 0 && cost > 0) { row["Margin"] = DefaultProfitMargin; mg = DefaultProfitMargin; }
                    if (mg >= 0 && cost > 0)
                        row["SellPrice"] = Db.AutoPrice(cost, FixCurrency(row["CostCurrency"]), mg, Db.Rate);
                }
                finally { repricing = false; }
            };
            // الباركود يُحفظ تلقائياً فور كتابته أو مسحه (بعد انتهاء الجدول من تثبيت الخلية)
            tbl.ColumnChanged += (s2, e2) =>
            {
                if (suspend || e2.Column.ColumnName != "Barcode" || !IsSavedRow(e2.Row)) return;
                DataRow row = e2.Row;
                var link = barcodeLink; barcodeLink = null;
                BeginInvoke(new Action(() => AutoSaveBarcode(row, link)));
            };
            tbl.RowChanged += (s2, e2) =>
            {
                if (suspend || e2.Action != DataRowAction.Add) return;
                DataRow row = e2.Row;
                undo.Push("إضافة صنف", () => { suspend = true; try { row.Delete(); } finally { suspend = false; } });
            };
            tbl.RowDeleting += (s2, e2) =>
            {
                if (suspend) return;
                DataRow row = e2.Row;
                undo.Push("حذف صنف", () => { suspend = true; try { row.RejectChanges(); } finally { suspend = false; } });
            };

            Reload();
            KeyDown += (a, b) =>
            {
                if (b.Control && b.KeyCode == Keys.Z && !grid.IsCurrentCellInEditMode && !(ActiveControl is TextBox))
                { b.Handled = true; DoUndo(); }
            };
            // تعديلات غير محفوظة (غير الباركود الذي يُحفظ وحده) عند الإغلاق: سؤال بدل ضياعها
            FormClosing += (a, b) =>
            {
                if (b.CloseReason == CloseReason.WindowsShutDown) return;
                grid.EndEdit();
                try { BindingContext[tbl].EndCurrentEdit(); } catch { }
                if (!HasUnsavedEdits()) return;
                // محاولة حفظ أخيرة؛ السؤال يبقى فقط إن فشل الحفظ (اسم مكرر، تاريخ غير مفهوم...)
                if (!HasBlankNewRow() && SaveChanges(true)) return;
                var ans = MessageBox.Show(this, "في جدول الأصناف تعديلات لم تُحفظ.\nحفظها قبل الإغلاق؟", "الأصناف والمخزون",
                    MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1,
                    MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
                if (ans == DialogResult.Cancel || (ans == DialogResult.Yes && !SaveChanges(true))) b.Cancel = true;
            };
            FormClosed += (a, b) => { conn.Dispose(); };
        }

        /// <summary>
        /// اتصال جديد بالقاعدة قبل كل تحميل وحفظ. الاتصال الواحد المفتوح طوال ساعات (مع حفظ الباركود من اتصالات أخرى)
        /// وصل مرة إلى حالة "bad parameter or other API misuse" فرفض الحفظ؛ الاتصال الجديد يتجنّب ذلك.
        /// </summary>
        void FreshConnection()
        {
            var old = conn;
            conn = Db.Open();
            ad.SelectCommand.Connection = conn;
            cb.RefreshSchema();      // تُبنى أوامر الحفظ من جديد على الاتصال الجديد
            try { old?.Dispose(); } catch { }
        }

        // ---------------- فحص التكرار فوراً (الجدول بما فيه من صفوف غير محفوظة + القاعدة) ----------------
        static bool Live(DataRow r) { return r.RowState != DataRowState.Deleted && r.RowState != DataRowState.Detached; }

        static string SortedWords(string name)
        {
            var w = TextUtil.TokenList(TextUtil.Norm(name)); w.Sort(StringComparer.Ordinal); return string.Join(" ", w);
        }

        /// <summary>اسم الصنف الذي يحمل هذا الاسم تماماً (غير الصف except)، أو null.</summary>
        public string NameOwner(string name, DataRow except)
        {
            name = (name ?? "").Trim();
            if (name == "") return null;
            foreach (DataRow r in tbl.Rows)
                if (r != except && Live(r) && string.Equals(Convert.ToString(r["Name"]).Trim(), name, StringComparison.Ordinal)) return Convert.ToString(r["Name"]);
            object id = except != null && Live(except) && !(except["Id"] is DBNull) ? except["Id"] : -1;
            object hit = Db.Scalar("SELECT Name FROM Products WHERE Name=@p0 AND Id<>@p1", name, id);
            return hit == null || hit is DBNull ? null : Convert.ToString(hit);
        }

        /// <summary>صنف باسم مشابه (نفس الكلمات بعد توحيد الإملاء: أ/ا، ة/ه، ترتيب الكلمات)، أو null.</summary>
        public string SimilarName(string name, DataRow except)
        {
            string key = SortedWords(name);
            if (key == "") return null;
            foreach (DataRow r in tbl.Rows)
                if (r != except && Live(r) && SortedWords(Convert.ToString(r["Name"])) == key) return Convert.ToString(r["Name"]);
            return null;
        }

        /// <summary>اسم الصنف الذي يحمل هذا الباركود (غير الصف except)، أو null.</summary>
        public string BarcodeOwner(string code, DataRow except)
        {
            code = (code ?? "").Trim();
            if (code == "") return null;
            foreach (DataRow r in tbl.Rows)
                if (r != except && Live(r) && Convert.ToString(r["Barcode"]).Trim() == code) return Convert.ToString(r["Name"]);
            object id = except != null && Live(except) && !(except["Id"] is DBNull) ? except["Id"] : -1;
            object hit = Db.Scalar("SELECT Name FROM Products WHERE Barcode=@p0 AND Id<>@p1", code, id);
            if (hit != null && !(hit is DBNull)) return Convert.ToString(hit);
            return Packs.OwnerText(code);     // باركود علبة/كرتونة مربوط بصنف
        }

        /// <summary>نافذة "إضافة منتج": كل منتج يُحفظ في القاعدة فوراً ويظهر في الجدول دون المساس بالتعديلات غير المحفوظة.</summary>
        void OpenAddProduct()
        {
            grid.EndEdit();
            using (var dlg = new AddProductDialog(n => NameOwner(n, null), n => SimilarName(n, null), c => BarcodeOwner(c, null), AddSavedRow))
                dlg.ShowDialog(this);
            RefreshGroupRows();
            ApplyFilter();
        }

        /// <summary>
        /// عمود "الصنف الرئيسي" للعرض: يُضاف للجدول بعد التحميل (ليس في استعلام الحفظ، فلا يُكتب للقاعدة).
        /// </summary>
        void FillGroupNames(IEnumerable<DataRow> rows)
        {
            if (!tbl.Columns.Contains("GroupName")) tbl.Columns.Add("GroupName", typeof(string));
            var names = new Dictionary<long, string>();
            foreach (DataRow g in Db.Query("SELECT Id, Name FROM ProductGroups").Rows) names[Convert.ToInt64(g["Id"])] = Convert.ToString(g["Name"]);
            foreach (DataRow r in rows)
            {
                if (!Live(r)) continue;
                string v = !Blank(r["GroupId"]) && names.TryGetValue(Convert.ToInt64(r["GroupId"]), out string n) ? n : "";
                if (!Equals(r["GroupName"], v)) r["GroupName"] = v;
            }
        }

        /// <summary>
        /// بعد إضافة تفريعة من نافذة "إضافة منتج" قد يتغيّر سعر أخواتها في القاعدة: نحدّث الصفوف غير المعدّلة في الجدول
        /// (الصفوف المعدّلة يحميها RefreshUntouchedStock عند الحفظ).
        /// </summary>
        void RefreshGroupRows()
        {
            suspend = true;
            try
            {
                var now = new Dictionary<long, DataRow>();
                foreach (DataRow r in Db.Query("SELECT Id, CostPrice, CostCurrency, Margin, SellPrice, GroupId FROM Products WHERE GroupId IS NOT NULL").Rows) now[Convert.ToInt64(r["Id"])] = r;
                foreach (DataRow r in tbl.Rows)
                {
                    if (r.RowState != DataRowState.Unchanged || !now.TryGetValue(Convert.ToInt64(r["Id"]), out DataRow d)) continue;
                    foreach (var col in PriceCols.Concat(new[] { "GroupId" })) if (!Equals(r[col], d[col])) r[col] = d[col];
                    FillGroupNames(new[] { r });
                    r.AcceptChanges();
                }
            }
            finally { suspend = false; }
        }

        /// <summary>ربط المنتجات المحددة في الجدول بصنف رئيسي، وإضافة نكهات تحته.</summary>
        void OpenVariants()
        {
            grid.EndEdit();
            try { BindingContext[tbl].EndCurrentEdit(); } catch { }
            if (HasUnsavedEdits())
            {
                if (!UI.Confirm(this, "في الجدول تعديلات لم تُحفظ، وستُحفظ أولاً. متابعة؟")) return;
                if (!SaveChanges(true)) return;
            }
            var ids = new List<int>();
            foreach (DataGridViewCell cell in grid.SelectedCells)
            {
                var row = (cell.OwningRow.DataBoundItem as DataRowView)?.Row;
                if (row == null || !IsSavedRow(row)) continue;
                int id = Convert.ToInt32(row["Id"]);
                if (!ids.Contains(id)) ids.Add(id);
            }
            using (var dlg = new VariantLinkDialog(ids))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                Action undoIt = dlg.Undo;
                undo.Push("تفريعات", () => { undoIt(); Reload(); });
                Reload();
                lblSaved.Text = dlg.Summary;
            }
        }

        /// <summary>
        /// يضيف صنفاً حُفظ للتو في القاعدة إلى الجدول كصف محفوظ (لا يُعاد حفظه)، مع إمكانية التراجع.
        /// يعيد ما رُبط به من بيع سريع سابق بباركوده ("" = لا شيء).
        /// </summary>
        string AddSavedRow(int id)
        {
            string code = Convert.ToString(Db.Scalar("SELECT IFNULL(Barcode,'') FROM Products WHERE Id=@p0", id));
            var link = code != "" ? PendingProducts.AutoLink(code) : null;
            var t = Db.Query("SELECT " + Cols + " FROM Products WHERE Id=@p0", id);
            if (t.Rows.Count == 0) return "";
            DataRow row;
            suspend = true;
            try { tbl.ImportRow(t.Rows[0]); row = tbl.Rows[tbl.Rows.Count - 1]; FillGroupNames(new[] { row }); row.AcceptChanges(); }
            finally { suspend = false; }
            string name = Convert.ToString(row["Name"]);
            undo.Push("إضافة " + name, () =>
            {
                link?.Undo();
                Db.Exec("DELETE FROM Products WHERE Id=@p0 AND NOT EXISTS (SELECT 1 FROM SaleItems WHERE ProductId=@p0) AND NOT EXISTS (SELECT 1 FROM PurchaseItems WHERE ProductId=@p0)", id);
                suspend = true;
                try { if (Live(row)) { row.Delete(); row.AcceptChanges(); } } finally { suspend = false; }
            });
            if (link != null) ShowPending();
            return link?.Text ?? "";
        }

        /// <summary>يُستدعى عند مغادرة خلية الاسم أو الباركود: التكرار يُرفض فوراً، والاسم المشابه يُسأل عنه.</summary>
        void CheckCellForDuplicates(object sender, DataGridViewCellValidatingEventArgs e)
        {
            if (e.RowIndex < 0) return;
            string col = grid.Columns[e.ColumnIndex].Name;
            if (col != "Name" && col != "Barcode") return;
            string nv = Convert.ToString(e.FormattedValue).Trim();
            string ov = Convert.ToString(grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value).Trim();
            if (nv == "" || nv == ov) return;
            DataRow row = (grid.Rows[e.RowIndex].DataBoundItem as DataRowView)?.Row;
            if (col == "Barcode")
            {
                string owner = BarcodeOwner(nv, row);
                if (owner != null)
                {
                    UI.Warn(this, "الباركود " + nv + " مسجّل على صنف آخر:\n" + owner + "\n\nعدّل الباركود، أو اضغط Esc لإلغاء الكتابة.");
                    e.Cancel = true;
                }
                return;
            }
            string same = NameOwner(nv, row);
            if (same != null)
            {
                UI.Warn(this, "يوجد صنف بنفس الاسم تماماً:\n" + same + "\n\nغيّر الاسم (مثلاً أضف الحجم أو النكهة)، أو اضغط Esc لإلغاء الكتابة.");
                e.Cancel = true;
                return;
            }
            string similar = SimilarName(nv, row);
            if (similar != null && !UI.Confirm(this, "يوجد صنف باسم مشابه جداً:\n" + similar + "\n\nهل هذا صنف مختلف فعلاً؟\n(لا = أعود لتعديل الاسم)"))
                e.Cancel = true;
        }

        static void LogError(Exception ex)
        {
            try
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "errors.log"),
                    Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) + " (حفظ الأصناف)\r\n" + ex + "\r\n\r\n");
            }
            catch { }
        }

        /// <summary>صف موجود في القاعدة (ليس صنفاً جديداً لم يُحفظ بعد).</summary>
        static bool IsSavedRow(DataRow r)
        {
            return r.RowState != DataRowState.Added && r.RowState != DataRowState.Detached && r.RowState != DataRowState.Deleted && !(r["Id"] is DBNull);
        }

        Label lblSaved;
        Button btnPending;
        bool repricing;
        /// <summary>نسبة الربح الافتراضية للأصناف الجديدة: 15%.</summary>
        public const double DefaultProfitMargin = 0.15;

        /// <summary>مكان البيع السريع الذي يُربط بالباركود المكتوب الآن: يُنشأ مع خطوة التراجع عن الباركود، ويملؤه AutoSaveBarcode بعد حفظه.</summary>
        PendingProducts.Result[] barcodeLink;

        /// <summary>عدد ما ينتظر الإدخال على زرّه: يتحدّث بعد كل ربط.</summary>
        void ShowPending()
        {
            long n = 0;
            try { n = PendingProducts.Count(); } catch { }
            btnPending.Text = "أصناف تنتظر الإدخال" + (n > 0 ? " (" + n + ")" : "");
            if (n > 0) btnPending.BackColor = Color.FromArgb(255, 224, 160); else btnPending.ResetBackColor();
        }

        /// <summary>
        /// يعرض مخزون الأصناف التي مسّها الربط كما صار في القاعدة. صنف في سطره تعديل آخر لم يُحفظ يُترك:
        /// يُقرأ عند الحفظ (RefreshUntouchedStock)، أما هنا فكان سيُحسب مكتوباً باليد.
        /// </summary>
        void ShowStock(PendingProducts.Result link)
        {
            suspend = true;
            try
            {
                foreach (DataRow row in tbl.Rows)
                {
                    if (!IsSavedRow(row) || !link.Products.Contains(Convert.ToInt32(row["Id"]))) continue;
                    if (tbl.Columns.Cast<DataColumn>().Any(c => c.ColumnName != "Barcode" && !Equals(row[c, DataRowVersion.Original], row[c]))) continue;
                    row["Stock"] = Db.Scalar("SELECT IFNULL(Stock,0) FROM Products WHERE Id=@p0", row["Id"]) ?? row["Stock"];
                    row.AcceptChanges();
                }
            }
            finally { suspend = false; }
        }

        void AutoSaveBarcode(DataRow row, PendingProducts.Result[] undoLink)
        {
            if (IsDisposed || !IsSavedRow(row)) return;
            object id = row["Id"];
            string name = Convert.ToString(row["Name"]);
            string code = Convert.ToString(row["Barcode"]).Trim();
            string inDb = Convert.ToString(Db.Scalar("SELECT IFNULL(Barcode,'') FROM Products WHERE Id=@p0", id));
            if (code == inDb) return;
            if (code != "")
            {
                object other = Db.Scalar("SELECT Name FROM Products WHERE Barcode=@p0 AND Id<>@p1", code, id);
                if (other != null && !(other is DBNull))
                {
                    suspend = true;
                    try { row["Barcode"] = inDb == "" ? (object)DBNull.Value : inDb; } finally { suspend = false; }
                    UI.Warn(this, "الباركود " + code + " مسجّل على صنف آخر: " + other + "\nلم يُحفظ للصنف \"" + name + "\".");
                    return;
                }
            }
            Db.Exec("UPDATE Products SET Barcode=@p0 WHERE Id=@p1", code == "" ? null : code, id);
            var link = code != "" ? PendingProducts.AutoLink(code) : null;      // بيع سريع سابق بهذا الباركود
            if (link != null)
            {
                if (undoLink != null) undoLink[0] = link;
                ShowStock(link);
                ShowPending();
            }
            if (lblSaved != null) lblSaved.Text = link != null ? "✓ حُفظ الباركود. " + link.Text : "✓ حُفظ الباركود: " + name;
        }

        /// <summary>هل في الجدول تعديل غير محفوظ غير الباركود (الذي يُحفظ تلقائياً)؟</summary>
        bool HasUnsavedEdits()
        {
            foreach (DataRow r in tbl.Rows)
            {
                if (r.RowState == DataRowState.Added || r.RowState == DataRowState.Deleted) return true;
                if (r.RowState != DataRowState.Modified) continue;
                foreach (DataColumn c in tbl.Columns)
                    if (c.ColumnName != "Barcode" && !Equals(r[c, DataRowVersion.Original], r[c, DataRowVersion.Current])) return true;
            }
            return false;
        }

        /// <summary>صنف جديد أُضيف للجدول ولم يُكتب اسمه بعد: لا يُحفظ حتى يُكتب الاسم.</summary>
        bool HasBlankNewRow()
        {
            foreach (DataRow r in tbl.Rows)
                if (r.RowState == DataRowState.Added && Blank(r["Name"])) return true;
            return false;
        }

        bool autoQueued, saving, autoMode;
        string lastSaveWarn, linkedOnSave = "";      // linkedOnSave: ما رُبط من بيع سريع سابق في آخر حفظ

        /// <summary>يؤجَّل الحفظ لما بعد انتهاء الجدول من نقل المؤشر (مرة واحدة مهما تعددت الأحداث).</summary>
        void QueueAutoSave()
        {
            if (suspend || saving || autoQueued || IsDisposed || !IsHandleCreated) return;
            autoQueued = true;
            BeginInvoke(new Action(AutoSave));
        }

        void AutoSave()
        {
            autoQueued = false;
            if (IsDisposed || suspend || saving) return;
            // المؤشر على سطر صنف جديد ما زال يُكتب: لا نعتمده الآن (يُحفظ عند مغادرته)
            var cur = grid.CurrentRow;
            if (cur != null && (cur.IsNewRow || (cur.DataBoundItem as DataRowView)?.IsNew == true)) return;
            // خانة تُكتب الآن وفيها تعديل: تُحفظ عند الانتهاء منها
            if (grid.IsCurrentCellInEditMode && grid.IsCurrentCellDirty) return;
            bool reopen = grid.IsCurrentCellInEditMode;
            try { BindingContext[tbl].EndCurrentEdit(); } catch { }
            if (!HasUnsavedEdits()) return;
            if (HasBlankNewRow()) { lblSaved.Text = "⚠ صنف جديد بلا اسم: اكتب اسمه ليُحفظ"; return; }

            var names = new List<string>();
            foreach (DataRow r in tbl.Rows)
            {
                if (r.RowState == DataRowState.Added || r.RowState == DataRowState.Modified) names.Add(Convert.ToString(r["Name"]));
                else if (r.RowState == DataRowState.Deleted) names.Add(Convert.ToString(r["Name", DataRowVersion.Original]));
            }
            autoMode = true;
            bool ok;
            try { ok = SaveChanges(true); }
            finally { autoMode = false; }
            if (ok)
            {
                string what = names.Count == 1 ? names[0] : names.Count + " أصناف";
                lblSaved.Text = "✓ حُفظ تلقائياً " + Clock.Now.ToString("HH:mm", Inv) + ": " + what + (linkedOnSave != "" ? ". " + linkedOnSave : "");
                // كان المستخدم قد فتح الخانة التالية للكتابة قبل الحفظ: نعيد فتحها
                if (reopen && grid.CurrentCell != null && !grid.CurrentCell.ReadOnly) grid.BeginEdit(true);
            }
            else lblSaved.Text = "⚠ لم يُحفظ آخر تعديل: صحّح الخطأ";
        }

        /// <summary>رسالة خطأ الحفظ. في الحفظ التلقائي لا تتكرر نفس الرسالة مع كل خانة (تبقى في الشريط).</summary>
        void SaveWarn(string msg)
        {
            if (autoMode && msg == lastSaveWarn) return;
            lastSaveWarn = msg;
            UI.Warn(this, msg);
        }

        static Button MakeBtn(string text, EventHandler h)
        {
            var b = new Button { Text = text, AutoSize = true, Margin = new Padding(6, 8, 4, 0) };
            b.Click += h;
            return b;
        }

        /// <summary>
        /// تصدير المخزون كما هو محفوظ في القاعدة (لا تدخل التعديلات غير المحفوظة).
        /// التكلفة وقيمة المخزون تظهر فقط لمن يملك صلاحية الأرباح. النواقص (المخزون ≤ الحد الأدنى) بالأحمر.
        /// </summary>
        void ExportExcel()
        {
            if (tbl.GetChanges() != null)
                UI.Info(this, "يوجد تعديلات غير محفوظة في الجدول، ولن تظهر في الملف. سيُصدَّر المخزون المحفوظ فقط.");
            string rate = Db.Rate.ToString(Inv);
            string usdToSyp = "CASE WHEN CostCurrency='USD' THEN CostPrice*" + rate + " ELSE CostPrice END";
            var t = Db.Query(
                "SELECT Name AS \"الصنف\", IFNULL(Barcode,'') AS \"الباركود\", IFNULL(Category,'') AS \"القسم\", " +
                "Stock AS \"المخزون\", MinStock AS \"الحد الأدنى\", SellPrice AS \"سعر البيع (ل.س)\", " +
                "CostPrice AS \"سعر الشراء\", CostCurrency AS \"عملة الشراء\", " +
                usdToSyp + " AS \"التكلفة (ل.س)\", Stock*(" + usdToSyp + ") AS \"قيمة المخزون (ل.س)\", " +
                "Stock*SellPrice AS \"قيمة المخزون بسعر البيع (ل.س)\", " +
                "IFNULL(ProdDate,'') AS \"تاريخ الإنتاج\", IFNULL(ExpiryDate,'') AS \"تاريخ الانتهاء\" " +
                "FROM Products ORDER BY Category, Name");
            bool profits = Session.Can(Perm.Profits);
            ExcelExport.Save(this, "المخزون", new ExcelSheet
            {
                Name = "المخزون",
                Title = "جرد المخزون بتاريخ " + Clock.Now.ToString("yyyy-MM-dd HH:mm", Inv) + "   |   سعر الصرف " + rate,
                Table = t,
                Hide = profits ? new string[0] : new[] { "سعر الشراء", "عملة الشراء", "التكلفة (ل.س)", "قيمة المخزون (ل.س)" },
                Totals = profits ? new[] { "قيمة المخزون (ل.س)", "قيمة المخزون بسعر البيع (ل.س)" } : new[] { "قيمة المخزون بسعر البيع (ل.س)" },
                // بالأحمر: النواقص، والأصناف المنتهية الصلاحية
                Highlight = r => (Db.D(r["المخزون"]) <= Db.D(r["الحد الأدنى"]) && Db.D(r["الحد الأدنى"]) > 0)
                                 || ExpiryUtil.Of(r["تاريخ الانتهاء"]) == ExpiryUtil.State.Expired
            });
        }

        void DoUndo()
        {
            grid.EndEdit();
            string what = undo.Undo();
            if (what == null) { UI.Info(this, "لا يوجد ما يمكن التراجع عنه."); return; }
            grid.Refresh();
            ApplyFilter();
            ShowPending();
        }

        public static readonly Color OfferBack = Color.FromArgb(255, 246, 222);

        /// <summary>تلوين/تلميح خلية صنف عليه عرض فعّال الآن. بلا عروض اليوم يعود فوراً (من الذاكرة، بلا قاعدة بيانات).</summary>
        static void MarkOffer(DataGridViewRow row, DataGridViewCellFormattingEventArgs e, bool priceCell)
        {
            int id;
            if (!int.TryParse(Convert.ToString(row.Cells["Id"].Value), out id)) return;
            var hit = Offers.PriceFor(id);
            var cell = row.Cells[e.ColumnIndex];
            // تلميح "سعر مشترك" للتفريعات (يُضبط قبلنا في نفس الحدث) يبقى بعد سطر العرض
            string group = cell.ToolTipText.StartsWith("سعر مشترك") ? "\n" + cell.ToolTipText : "";
            if (hit == null) { if (cell.ToolTipText.StartsWith("عرض")) cell.ToolTipText = ""; return; }
            cell.ToolTipText = "عرض الآن" + (hit.Title == "" ? "" : " \"" + hit.Title + "\"") + ": " + hit.Price.ToString(Money.Format) +
                               " ل.س بدل " + Db.D(row.Cells["SellPrice"].Value).ToString(Money.Format) + " (" + hit.Until + ")." + group;
            if (!priceCell) return;
            e.CellStyle.BackColor = OfferBack;
            e.CellStyle.ForeColor = Color.FromArgb(190, 30, 30);
        }

        void Reload()
        {
            // المكان الحالي في الجدول (الصنف والعمود وأول سطر ظاهر)، ليُعاد إليه بعد التحميل بدل القفز لأول القائمة
            object keepId = null; int keepRow = -1, keepCol = -1, keepTop = -1;
            if (grid.CurrentCell != null && grid.CurrentRow != null && !grid.CurrentRow.IsNewRow)
            {
                keepRow = grid.CurrentCell.RowIndex; keepCol = grid.CurrentCell.ColumnIndex;
                keepId = (grid.CurrentRow.DataBoundItem as DataRowView)?.Row is DataRow cr && Live(cr) ? cr["Id"] : null;
            }
            try { keepTop = grid.FirstDisplayedScrollingRowIndex; } catch { }
            suspend = true;
            try
            {
                tbl.Clear();
                FreshConnection();
                ad.Fill(tbl);
                FillGroupNames(tbl.Rows.Cast<DataRow>());
                // من أضاف الصنف ومن عدّله آخر مرة (للعرض فقط، مخفيان حتى يُظهرهما المستخدم من قائمة العواميد)
                Audit.FillWho(tbl, "Products", "Id", "AddedBy", "EditedInfo");
                // سعر الشراء بالليرة (للعرض فقط): يُحسب من سعر الشراء والعملة وسعر الصرف الحالي، ويتحدّث فور تعديلهما
                if (!tbl.Columns.Contains("CostSyp")) tbl.Columns.Add("CostSyp", typeof(double));
                tbl.Columns["CostSyp"].Expression = "IIF(IsNull(CostCurrency,'SYP')='USD', IsNull(CostPrice,0)*" + Db.Rate.ToString(Inv) + ", IsNull(CostPrice,0))";
                tbl.AcceptChanges();      // اسم الصنف الرئيسي للعرض فقط: لا يُعدّ تعديلاً
            }
            finally { suspend = false; }
            grid.DataSource = tbl;
            var heads = new Dictionary<string, string>
            {
                { "Id", "رقم" }, { "Name", "الصنف" }, { "Barcode", "الباركود" }, { "Category", "القسم" },
                { "CostPrice", "سعر الشراء" }, { "CostCurrency", "عملة الشراء" }, { "Margin", "نسبة الربح (0.15=15%، -1 ثابت)" },
                { "SellPrice", "سعر البيع (ل.س)" }, { "Stock", "المخزون" }, { "MinStock", "الحد الأدنى" },
                { "ProdDate", "تاريخ الإنتاج" }, { "ExpiryDate", "تاريخ الانتهاء" }, { "GroupName", "الصنف الرئيسي" },
                { "CostSyp", "سعر الشراء (ل.س)" }, { "AddedBy", "أضافه" }, { "EditedInfo", "آخر تعديل" }
            };
            foreach (var kv in heads) if (grid.Columns[kv.Key] != null) grid.Columns[kv.Key].HeaderText = kv.Value;
            SetupCurrencyColumn();
            var cs = grid.Columns["CostSyp"];
            cs.ReadOnly = true;
            cs.DisplayIndex = grid.Columns["CostCurrency"].DisplayIndex + 1;
            cs.FillWeight = 75;
            cs.DefaultCellStyle.Format = Money.Format;
            cs.DefaultCellStyle.ForeColor = Color.FromArgb(0, 90, 60);
            cs.ToolTipText = "سعر الشراء بالليرة السورية: للأصناف المسعّرة بالدولار = سعر الشراء × سعر الصرف (" + Db.Rate.ToString("0.##", Inv) + ")";
            grid.Columns["Id"].ReadOnly = true;
            foreach (var wc in WhoCols)
            {
                grid.Columns[wc].ReadOnly = true;
                grid.Columns[wc].DefaultCellStyle.ForeColor = Color.DimGray;
                grid.Columns[wc].FillWeight = 85;
            }
            grid.Columns["GroupId"].Visible = false;
            grid.Columns["GroupName"].ReadOnly = true;
            grid.Columns["GroupName"].FillWeight = 110;
            grid.Columns["GroupName"].DisplayIndex = grid.Columns["Name"].DisplayIndex + 1;
            grid.Columns["GroupName"].DefaultCellStyle.ForeColor = Color.FromArgb(90, 60, 150);
            grid.Columns["GroupName"].ToolTipText = "للتغيير: حدد المنتجات ثم زر (تفريعات / ربط بصنف رئيسي)";
            grid.Columns["Id"].FillWeight = 30;
            grid.Columns["Name"].FillWeight = 170;
            grid.Columns["Category"].FillWeight = 80;
            grid.Columns["Margin"].FillWeight = 75;
            foreach (var c in new[] { "ProdDate", "ExpiryDate" })
            {
                grid.Columns[c].FillWeight = 85;
                grid.Columns[c].ToolTipText = "اختياري. مثل: 15/3/2027 أو 3/2027 أو 2027-03-15";
            }
            SetupCategoryColumn();
            ApplyHiddenColumns();
            ApplyFilter();
            RestorePosition(keepId, keepRow, keepCol, keepTop);
        }

        // ---------------- إظهار وإخفاء العواميد ----------------
        // الاختيار محفوظ في الإعدادات لكل مستخدم، فيبقى بعد إغلاق الشاشة والبرنامج.
        // اسم الصنف لا يُخفى (هو الذي يُعرف به السطر)، وGroupId عمود داخلي مخفي دائماً.
        static string HiddenColsKey => "products_hidden_cols_" + (Session.User?.Id ?? 0);

        static bool Hideable(DataGridViewColumn c) => c.Name != "Name" && c.Name != "GroupId";

        HashSet<string> LoadHiddenColumns()
        {
            var set = new HashSet<string>();
            foreach (var n in Db.Get(HiddenColsKey, "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) set.Add(n.Trim());
            return set;
        }

        /// <summary>عمودا "أضافه" و"آخر تعديل": مخفيان افتراضياً، ويُحفظ إظهارهما بعلامة "!اسم" في نفس الإعداد.</summary>
        static readonly string[] WhoCols = { "AddedBy", "EditedInfo" };

        void ApplyHiddenColumns()
        {
            var hidden = LoadHiddenColumns();
            foreach (DataGridViewColumn c in grid.Columns)
                if (Hideable(c)) c.Visible = WhoCols.Contains(c.Name) ? hidden.Contains("!" + c.Name) : !hidden.Contains(c.Name);
        }

        void SetColumnVisible(string name, bool visible)
        {
            var col = grid.Columns[name];
            if (col == null || !Hideable(col) || col.Visible == visible) return;
            if (!visible && grid.CurrentCell != null && grid.CurrentCell.OwningColumn == col)
            {
                // الخانة الحالية في العمود الذي سيُخفى: ننهي الكتابة وننقل المؤشر لاسم الصنف في نفس السطر
                grid.EndEdit();
                try { grid.CurrentCell = grid.CurrentRow.Cells["Name"]; } catch { }
            }
            col.Visible = visible;
            var hidden = new List<string>();
            foreach (DataGridViewColumn c in grid.Columns)
            {
                if (!Hideable(c)) continue;
                if (WhoCols.Contains(c.Name)) { if (c.Visible) hidden.Add("!" + c.Name); }
                else if (!c.Visible) hidden.Add(c.Name);
            }
            Db.Set(HiddenColsKey, string.Join(",", hidden));
        }

        ContextMenuStrip colMenu;

        void ShowColumnMenu(Control at, Point p)
        {
            if (colMenu == null)
            {
                colMenu = new ContextMenuStrip { RightToLeft = RightToLeft.Yes, ShowCheckMargin = true, ShowImageMargin = false, Font = new Font("Segoe UI", 11) };
                // القائمة تبقى مفتوحة بعد كل اختيار ليُختار أكثر من عمود
                colMenu.Closing += (a, e) => { if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) e.Cancel = true; };
                FormClosing += (a, e) => { if (colMenu.Visible) colMenu.Close(); };
                FormClosed += (a, e) => colMenu.Dispose();
            }
            var menu = colMenu;
            menu.Items.Clear();
            var cols = new List<DataGridViewColumn>();
            foreach (DataGridViewColumn c in grid.Columns) if (c.Name != "GroupId") cols.Add(c);
            cols.Sort((x, y) => x.DisplayIndex.CompareTo(y.DisplayIndex));
            var items = new List<ToolStripMenuItem>();
            foreach (var c in cols)
            {
                string colName = c.Name;
                var it = new ToolStripMenuItem(c.HeaderText) { Checked = c.Visible, CheckOnClick = Hideable(c), Enabled = Hideable(c) };
                if (!Hideable(c)) it.ToolTipText = "اسم الصنف يبقى ظاهراً دائماً";
                it.CheckedChanged += (a, e) => SetColumnVisible(colName, it.Checked);
                items.Add(it);
                menu.Items.Add(it);
            }
            menu.Items.Add(new ToolStripSeparator());
            var all = new ToolStripMenuItem("إظهار كل العواميد");
            all.Click += (a, e) => { foreach (var it in items) if (it.Enabled) it.Checked = true; };
            menu.Items.Add(all);
            var done = new ToolStripMenuItem("تم") { Font = new Font("Segoe UI", 11, FontStyle.Bold) };
            done.Click += (a, e) => menu.Close();
            menu.Items.Add(done);
            menu.Show(at, p);
        }

        /// <summary>
        /// عمود القسم قائمة منسدلة بالأقسام الموجودة، ويقبل كتابة قسم جديد (يُضاف للقائمة).
        /// يُستبدل العمود النصي المولّد تلقائياً مرة واحدة، وتُحدَّث القائمة مع كل تحميل.
        /// </summary>
        void SetupCategoryColumn()
        {
            var col = grid.Columns["Category"] as DataGridViewComboBoxColumn;
            if (col == null)
            {
                var old = grid.Columns["Category"];
                int idx = old.Index, disp = old.DisplayIndex;
                grid.Columns.Remove(old);
                col = new DataGridViewComboBoxColumn
                {
                    Name = "Category", DataPropertyName = "Category", HeaderText = "القسم", FillWeight = 80,
                    DisplayStyle = DataGridViewComboBoxDisplayStyle.Nothing,          // نص عادي، والسهم عند التعديل فقط
                    DisplayStyleForCurrentCellOnly = true, FlatStyle = FlatStyle.Flat, MaxDropDownItems = 20,
                    SortMode = DataGridViewColumnSortMode.Automatic
                };
                grid.Columns.Insert(idx, col);
                col.DisplayIndex = disp;
            }
            var cats = new SortedSet<string>(StringComparer.CurrentCulture);
            foreach (DataRow r in tbl.Rows) if (Live(r) && !Blank(r["Category"])) cats.Add(Convert.ToString(r["Category"]));
            foreach (DataRow r in Db.Query("SELECT DISTINCT Category FROM Products WHERE IFNULL(Category,'')<>''").Rows) cats.Add(Convert.ToString(r[0]));
            col.Items.Clear();
            foreach (var c in cats) col.Items.Add(c);
        }

        /// <summary>
        /// عملة الشراء: قائمة منسدلة بخيارين فقط (ل.س أو $) بدل الكتابة باليد.
        /// القيمة المخزّنة تبقى SYP أو USD كما في باقي البرنامج والتقارير.
        /// </summary>
        void SetupCurrencyColumn()
        {
            if (grid.Columns["CostCurrency"] is DataGridViewComboBoxColumn) return;
            var old = grid.Columns["CostCurrency"];
            int idx = old.Index, disp = old.DisplayIndex;
            grid.Columns.Remove(old);
            var items = new DataTable();
            items.Columns.Add("Value", typeof(string));
            items.Columns.Add("Text", typeof(string));
            items.Rows.Add("SYP", "ل.س");
            items.Rows.Add("USD", "$");
            var col = new DataGridViewComboBoxColumn
            {
                Name = "CostCurrency", DataPropertyName = "CostCurrency", HeaderText = "عملة الشراء", FillWeight = 55,
                DataSource = items, ValueMember = "Value", DisplayMember = "Text",
                DisplayStyle = DataGridViewComboBoxDisplayStyle.Nothing, DisplayStyleForCurrentCellOnly = true,
                FlatStyle = FlatStyle.Flat, SortMode = DataGridViewColumnSortMode.Automatic,
                ToolTipText = "اختر من القائمة: ل.س أو $ (دولار)"
            };
            col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            grid.Columns.Insert(idx, col);
            col.DisplayIndex = disp;
        }

        /// <summary>قيمة قسم ليست في القائمة (قسم جديد كُتب، أو أُضيف من نافذة أخرى): تُضاف للقائمة بدل رسالة خطأ.</summary>
        void EnsureCategoryItem(string v)
        {
            v = (v ?? "").Trim();
            if (v == "" || !(grid.Columns["Category"] is DataGridViewComboBoxColumn col) || col.Items.Contains(v)) return;
            col.Items.Add(v);
        }

        /// <summary>
        /// يعيد المؤشر للصنف نفسه (أو لنفس رقم السطر إن حُذف الصنف، أي الصنف الذي حلّ مكانه)،
        /// ويعيد التمرير كما كان فيبقى السطر في مكانه على الشاشة.
        /// </summary>
        void RestorePosition(object id, int row, int col, int top)
        {
            int count = grid.Rows.Count - (grid.AllowUserToAddRows ? 1 : 0);
            if (count <= 0 || (id == null && row < 0)) return;
            int target = -1;
            if (id != null)
                for (int i = 0; i < count; i++)
                    if ((grid.Rows[i].DataBoundItem as DataRowView)?.Row is DataRow r && Live(r) && Equals(r["Id"], id)) { target = i; break; }
            if (target < 0) target = Math.Max(0, Math.Min(row, count - 1));
            if (col < 0 || col >= grid.Columns.Count || !grid.Columns[col].Visible) col = grid.Columns["Name"].Index;
            try
            {
                grid.CurrentCell = grid.Rows[target].Cells[col];
                if (top >= 0) grid.FirstDisplayedScrollingRowIndex = Math.Max(0, Math.Min(top, count - 1));
                if (target < grid.FirstDisplayedScrollingRowIndex || target >= grid.FirstDisplayedScrollingRowIndex + grid.DisplayedRowCount(false))
                    grid.FirstDisplayedScrollingRowIndex = Math.Max(0, target - 3);
            }
            catch { }   // الجدول غير ظاهر بعد (أول تحميل): لا شيء نعيده
        }

        void ApplyFilter()
        {
            string t = txtSearch.Text.Trim();
            if (t == "") { tbl.DefaultView.RowFilter = ""; return; }
            // بحث ذكي: التطابقات الواضحة فقط إن وُجدت (هذه شاشة تعديل، فلا نملؤها بأصناف بعيدة)،
            // وإلا الأصناف المشابهة (خطأ إملائي أو كلمات مشتركة). الصفوف الجديدة غير المحفوظة تبقى ظاهرة.
            var hits = new SmartSearch(tbl).Search(t, 1000);
            var exact = hits.FindAll(h => h.Exact);
            var use = exact.Count > 0 ? exact : hits;
            var ids = new List<string>();
            foreach (var h in use) ids.Add(h.Id.ToString(Inv));
            tbl.DefaultView.RowFilter = ids.Count == 0 ? "Id IS NULL" : "Id IN (" + string.Join(",", ids) + ") OR Id IS NULL";
        }

        static string FixCurrency(object v)
        {
            string s = Convert.ToString(v).Trim().ToUpperInvariant();
            return (s.Contains("USD") || s.Contains("$") || s.Contains("دولار")) ? "USD" : "SYP";
        }

        static bool Blank(object v)
        {
            return v == DBNull.Value || v == null || string.IsNullOrWhiteSpace(Convert.ToString(v));
        }

        void Normalize()
        {
            double rate = Db.Rate;
            foreach (DataRow r in tbl.Rows)
            {
                if (r.RowState == DataRowState.Deleted || r.RowState == DataRowState.Unchanged || r.RowState == DataRowState.Detached) continue;
                r["Name"] = Convert.ToString(r["Name"]).Trim();
                if (Blank(r["Barcode"])) r["Barcode"] = DBNull.Value; else r["Barcode"] = Convert.ToString(r["Barcode"]).Trim();
                r["CostCurrency"] = FixCurrency(r["CostCurrency"]);
                foreach (var col in new[] { "CostPrice", "SellPrice", "Stock", "MinStock" })
                    if (Blank(r[col])) r[col] = 0;
                if (Blank(r["Margin"])) r["Margin"] = DefaultProfitMargin;
                // صنف بلا سعر بيع ونسبته -1 وكُتب له سعر شراء: يُسعَّر بالنسبة الافتراضية 15%
                if (Db.D(r["Margin"]) < 0 && Db.D(r["SellPrice"]) <= 0 && Db.D(r["CostPrice"]) > 0) r["Margin"] = DefaultProfitMargin;
                // التواريخ تُحفظ دائماً بصيغة yyyy-MM-dd (سبق التحقق منها في SaveChanges)
                ExpiryUtil.TryParse(Convert.ToString(r["ProdDate"]), false, out string pd);
                ExpiryUtil.TryParse(Convert.ToString(r["ExpiryDate"]), true, out string ed);
                r["ProdDate"] = (object)pd ?? DBNull.Value;
                r["ExpiryDate"] = (object)ed ?? DBNull.Value;

                double cost = Db.D(r["CostPrice"]);
                string cur = Convert.ToString(r["CostCurrency"]);
                double mg = Db.D(r["Margin"]);

                if (r.RowState == DataRowState.Modified)
                {
                    double oc = Db.D(r["CostPrice", DataRowVersion.Original]);
                    string ocur = Convert.ToString(r["CostCurrency", DataRowVersion.Original]);
                    double om = Blank(r["Margin", DataRowVersion.Original]) ? -1 : Db.D(r["Margin", DataRowVersion.Original]);
                    double os = Db.D(r["SellPrice", DataRowVersion.Original]);
                    bool sellChanged = Math.Abs(Db.D(r["SellPrice"]) - os) > 0.0001;
                    bool inputsChanged = Math.Abs(cost - oc) > 1e-9 || cur != ocur || Math.Abs(mg - om) > 1e-9;
                    if (sellChanged && !inputsChanged) { r["Margin"] = -1; }          // تعديل يدوي ← سعر ثابت
                    // يُعاد حساب سعر البيع فقط إذا تغيّرت الكلفة أو العملة أو النسبة، لا عند تعديل الباركود أو المخزون
                    else if (inputsChanged && mg >= 0 && cost > 0) r["SellPrice"] = Db.AutoPrice(cost, cur, mg, rate);
                }
                else if (mg >= 0 && cost > 0)
                {
                    r["SellPrice"] = Db.AutoPrice(cost, cur, mg, rate);
                }
            }
        }

        bool SaveChanges(bool silent)
        {
            if (saving) return false;
            saving = true;
            try { bool ok = SaveChangesCore(silent); if (ok) lastSaveWarn = null; return ok; }
            finally { saving = false; }
        }

        bool SaveChangesCore(bool silent)
        {
            try
            {
                grid.EndEdit();
                BindingContext[tbl].EndCurrentEdit();
                var badDate = new List<string>();
                foreach (DataRow r in tbl.Rows)
                {
                    if (r.RowState != DataRowState.Added && r.RowState != DataRowState.Modified) continue;
                    if (!ExpiryUtil.TryParse(Convert.ToString(r["ProdDate"]), false, out _) ||
                        !ExpiryUtil.TryParse(Convert.ToString(r["ExpiryDate"]), true, out _))
                        badDate.Add(Convert.ToString(r["Name"]));
                }
                if (badDate.Count > 0)
                {
                    SaveWarn("تاريخ غير مفهوم لهذه الأصناف. اكتبه مثل 15/3/2027 أو 3/2027 أو اتركه فارغاً:\n" + string.Join("\n", badDate.GetRange(0, Math.Min(badDate.Count, 10))));
                    return false;
                }
                var ch = Db.TableChange.Begin("Products");
                var typedStock = new Dictionary<string, double>();
                suspend = true;
                try
                {
                    Normalize();
                    // المخزون المكتوب باليد، قبل أن يُقرأ لبقية الصفوف من القاعدة. صفر الصنف الجديد هو القيمة الافتراضية لا رقم كُتب
                    foreach (DataRow r in tbl.Rows)
                        if (r.RowState == DataRowState.Added ? Db.D(r["Stock"]) != 0 : r.RowState == DataRowState.Modified && !Equals(r["Stock", DataRowVersion.Original], r["Stock"]))
                            typedStock[Convert.ToString(r["Name"])] = Db.D(r["Stock"]);
                    RefreshUntouchedStock(); SyncGroupPrices();
                    FreshConnection();
                    try { ad.Update(tbl); }
                    catch (SQLiteException ex1) when (ex1.ResultCode != SQLiteErrorCode.Constraint)
                    {
                        // خطأ في الاتصال لا في البيانات: نعيد المحاولة مرة على اتصال جديد (الصفوف التي حُفظت لا تُعاد)
                        LogError(ex1);
                        FreshConnection();
                        ad.Update(tbl);
                    }
                }
                finally
                {
                    suspend = false;
                    // كالجرد: ما بيع قبله لا ينقصه. حتى إن توقف الحفظ في منتصفه، فالصفوف التي حُفظت لا تُعاد
                    foreach (var t in typedStock)
                        Db.Exec("UPDATE Products SET StockSetAt=@p0 WHERE Name=@p1 AND ABS(IFNULL(Stock,0)-@p2)<0.0005", Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv), t.Key, t.Value);
                }
                Action undoSave = ch.End();
                var link = PendingProducts.AutoLink();      // صنف جديد كُتب باركوده في الجدول
                linkedOnSave = link?.Text ?? "";
                undo.Clear();
                undo.Push("حفظ تعديلات الأصناف", () => { link?.Undo(); undoSave(); Reload(); });
                Reload();
                if (!silent) UI.Info(this, "تم حفظ التعديلات." + (linkedOnSave != "" ? "\n" + linkedOnSave : ""));
                return true;
            }
            catch (Exception ex)
            {
                LogError(ex);
                var sx = ex as SQLiteException;
                if (sx != null && sx.ResultCode == SQLiteErrorCode.Constraint)
                {
                    string m = ex.Message;
                    string what = m.Contains("Products.Name") ? "اسم صنف مكرر (يوجد صنف آخر بنفس الاسم)" :
                                  m.Contains("Barcode") ? "باركود مكرر (مسجّل على صنف آخر)" : "قيمة مكررة أو ناقصة";
                    SaveWarn("تعذّر الحفظ: " + what + ".\nالتعديلات ما زالت في الجدول؛ صحّح ثم احفظ.\n\n" + m);
                }
                else
                    SaveWarn("تعذّر الحفظ بسبب خطأ في الاتصال بقاعدة البيانات (سُجّل في errors.log).\n" +
                                  "التعديلات ما زالت في الجدول؛ جرّب الحفظ مرة أخرى.\n\n" + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// الجدول قد يكون مفتوحاً منذ مدة وبيعت أصناف من نافذة الفاتورة. للصفوف المعدّلة التي لم يغيّر
        /// المستخدم مخزونها، نقرأ المخزون الحالي من قاعدة البيانات كي لا يُكتب الرقم القديم فوق البيع.
        /// </summary>
        void RefreshUntouchedStock()
        {
            // وكذلك الباركود: قد يكون رُبط من شاشة "ربط الباركود" بعد فتح هذا الجدول
            foreach (DataRow r in tbl.Rows)
            {
                if (r.RowState != DataRowState.Modified) continue;
                foreach (var col in new[] { "Stock", "Barcode", "GroupId" })
                {
                    if (!Equals(r[col, DataRowVersion.Original], r[col, DataRowVersion.Current])) continue;
                    object cur = Db.Scalar("SELECT " + col + " FROM Products WHERE Id=@p0", r["Id"]);
                    if (cur == null || (cur is DBNull && col == "Stock")) continue;
                    r[col] = cur;
                }
                // والسعر إن لم يمسّه المستخدم: قد يكون تغيّر بفاتورة شراء أو من تفريعة أخرى؛ كتابة القديم كانت ستعيده (ولكل التفريعات)
                bool priceTouched = false;
                foreach (var col in PriceCols)
                    if (!Equals(r[col, DataRowVersion.Original], r[col, DataRowVersion.Current])) priceTouched = true;
                if (priceTouched) continue;
                var now = Db.Query("SELECT CostPrice,CostCurrency,Margin,SellPrice FROM Products WHERE Id=@p0", r["Id"]);
                if (now.Rows.Count == 1) foreach (var col in PriceCols) r[col] = now.Rows[0][col];
            }
        }

        /// <summary>
        /// تفريعات الصنف الرئيسي سعرها واحد: إن عُدّل سعر إحداها في الجدول يُنسخ لأخواتها في الجدول قبل الحفظ
        /// (وإلا قد يحفظ صف أخت معدّل في عمود آخر سعرها القديم فيعيده المُشغّل للجميع).
        /// </summary>
        void SyncGroupPrices()
        {
            var source = new Dictionary<long, DataRow>();
            foreach (DataRow r in tbl.Rows)
            {
                if (r.RowState != DataRowState.Modified && r.RowState != DataRowState.Added) continue;
                if (Blank(r["GroupId"])) continue;
                bool touched = r.RowState == DataRowState.Added;
                if (!touched)
                    foreach (var col in PriceCols)
                        if (!Equals(r[col, DataRowVersion.Original], r[col, DataRowVersion.Current])) touched = true;
                if (touched) source[Convert.ToInt64(r["GroupId"])] = r;
            }
            if (source.Count == 0) return;
            foreach (DataRow r in tbl.Rows)
            {
                if (!Live(r) || Blank(r["GroupId"])) continue;
                if (!source.TryGetValue(Convert.ToInt64(r["GroupId"]), out DataRow src) || src == r) continue;
                foreach (var col in PriceCols)
                    if (!Equals(r[col], src[col])) r[col] = src[col];
            }
        }

        void DeleteCurrent()
        {
            if (grid.CurrentRow == null || grid.CurrentRow.IsNewRow) return;
            if (!UI.Confirm(this, "حذف الصنف المحدد؟ (لا يؤثر على الفواتير القديمة. ويمكنك التراجع بعده.)")) return;
            grid.Rows.Remove(grid.CurrentRow);
            SaveChanges(true);
        }

        /// <summary>يسجّل قيمة المخزون الحالي كمخزون افتتاحي (يظهر في التقارير).</summary>
        void SetOpeningStock()
        {
            if (tbl.GetChanges() != null)
            {
                if (!UI.Confirm(this, "توجد تعديلات غير محفوظة وسيتم حفظها أولاً. متابعة؟")) return;
                if (!SaveChanges(true)) return;
            }
            double rate = Db.Rate;
            double value = Db.D(Db.Scalar("SELECT IFNULL(SUM(Stock*CostPrice*CASE WHEN CostCurrency='USD' THEN @p0 ELSE 1 END),0) FROM Products WHERE Stock>0", rate));
            long items = Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM Products WHERE Stock>0"));
            if (items == 0) { UI.Warn(this, "لا يوجد مخزون مسجّل. اكتب كميات الجرد في عمود (المخزون) أولاً."); return; }
            if (!UI.Confirm(this, "اعتماد المخزون الحالي كمخزون افتتاحي؟\n\nعدد الأصناف: " + items + "\nالقيمة بسعر الشراء: " + value.ToString(Money.Format) +
                                  " ل.س (الدولار بسعر الصرف " + rate.ToString("0.##", Inv) + ")\n\nتظهر هذه القيمة في التقارير ضمن رأس المال المبدئي.")) return;
            var ch = Db.TableChange.Begin("Settings");
            Db.Set("opening_stock_value", value.ToString(Inv));
            Db.Set("opening_stock_items", items.ToString(Inv));
            Db.Set("opening_stock_date", Clock.Today.ToString("yyyy-MM-dd", Inv));
            undo.Push("اعتماد المخزون الافتتاحي", ch.End());
            UI.Info(this, "تم اعتماد المخزون الافتتاحي: " + value.ToString(Money.Format) + " ل.س. يمكنك رؤيته في صفحة التقارير.");
        }

        void ImportCsv()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Filter = "CSV|*.csv";
                dlg.Title = "اختر ملف الأصناف";
                string guess = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "products_import.csv");
                if (File.Exists(guess)) { dlg.InitialDirectory = AppDomain.CurrentDomain.BaseDirectory; dlg.FileName = "products_import.csv"; }
                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                var ch = Db.TableChange.Begin("Products");
                string now = Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv);      // مخزون من الملف = مخزون كُتب باليد الآن (StockSetAt)
                int added = 0, updated = 0, failed = 0;
                string[] lines = File.ReadAllLines(dlg.FileName, Encoding.UTF8);
                using (var c = Db.Open())
                using (var tx = c.BeginTransaction())
                {
                    for (int i = 1; i < lines.Length; i++)
                    {
                        if (string.IsNullOrWhiteSpace(lines[i])) continue;
                        string[] f = Csv.ParseLine(lines[i]);
                        string name = f.Length > 0 ? f[0].Trim() : "";
                        if (name == "") continue;
                        try
                        {
                            string barcode = f.Length > 1 ? f[1].Trim() : "";
                            double cost = f.Length > 2 ? Db.Num(f[2]) : 0;
                            string cur = f.Length > 3 ? FixCurrency(f[3]) : "SYP";
                            double sell = f.Length > 4 ? Db.Num(f[4]) : 0;
                            string cat = f.Length > 5 ? f[5].Trim() : "";
                            bool hasStock = f.Length > 6 && f[6].Trim() != "";
                            double stock = hasStock ? Db.Num(f[6]) : 0;
                            double min = f.Length > 7 ? Db.Num(f[7]) : 0;
                            double margin = (f.Length > 8 && f[8].Trim() != "") ? Db.Num(f[8]) : -1;

                            var id = Db.ScalarTx(c, tx, "SELECT Id FROM Products WHERE Name=@p0", name);
                            if (id != null && !(id is DBNull))
                            {
                                Db.ExecTx(c, tx, "UPDATE Products SET Barcode=CASE WHEN @p1<>'' THEN @p1 ELSE Barcode END, CostPrice=@p2, CostCurrency=@p3, SellPrice=@p4, Category=@p5, Stock=CASE WHEN @p6=1 THEN @p7 ELSE Stock END, MinStock=CASE WHEN @p8>0 THEN @p8 ELSE MinStock END, Margin=@p9, StockSetAt=CASE WHEN @p6=1 THEN @p10 ELSE StockSetAt END WHERE Id=@p0",
                                    Convert.ToInt32(id), barcode, cost, cur, sell, cat, hasStock ? 1 : 0, stock, min, margin, now);
                                updated++;
                            }
                            else
                            {
                                Db.ExecTx(c, tx, "INSERT INTO Products(Name,Barcode,Category,CostPrice,CostCurrency,SellPrice,Stock,MinStock,Margin,StockSetAt) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9)",
                                    name, barcode == "" ? null : barcode, cat, cost, cur, sell, stock, min, margin, hasStock ? now : null);
                                added++;
                            }
                        }
                        catch { failed++; }
                    }
                    tx.Commit();
                }
                undo.Clear();
                Action undoImport = ch.End();
                var link = PendingProducts.AutoLink();
                undo.Push("استيراد الأصناف", () => { link?.Undo(); undoImport(); Reload(); });
                Reload();
                UI.Info(this, "تم الاستيراد (مرتّب حسب الأقسام).\nأصناف جديدة: " + added + "\nأصناف محدّثة: " + updated + (failed > 0 ? "\nسطور فشلت (باركود مكرر غالباً): " + failed : "") + (link != null ? "\n" + link.Text : ""));
            }
        }
    }
}
