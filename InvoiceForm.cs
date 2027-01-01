using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>فاتورة بيع (isSale=true) أو فاتورة مشتريات (isSale=false).</summary>
    public class InvoiceForm : Form, IScanTarget
    {
        class Line
        {
            public int Id; public string Name, Kind, Barcode = ""; public double Qty, Price, Prev, Cost; public bool Gift;
            // المشتريات: سطر علبة (Qty وPrice هنا بالقطعة؛ PackPrice سعر العلبة بعملة الفاتورة).
            // SellMode "m": نسبة ربح جديدة NewMargin (كسر)، "s": سعر مبيع ثابت NewSell للقطعة، "": تسعير الصنف كما هو
            public string Pack = "", SellMode = ""; public double Pieces = 1, PackPrice, NewMargin, NewSell;
            // البيع بعرض: السعر العادي وقتها ورقم العرض (0 = سطر عادي)
            public double ListPrice; public int OfferId;
        }

        // هدية للزبون: العمود المخفي Gift يحمل سعر البيع الأصلي (لإرجاعه عند إلغاء الهدية)، وفارغ للسطر العادي.
        // السطر الهدية سعره 0 ويُعرض ويُطبع "هدية"، واسمه يُميَّز بـ " (هدية)" ليبقى منفصلاً في المرتجعات.
        public const string GiftSuffix = " (هدية)";
        static bool IsGift(DataGridViewRow r) { return !string.IsNullOrEmpty(Convert.ToString(r.Cells["Gift"].Value)); }

        // نوع السطر في العمود المخفي Kind: "" صنف عادي، "open" صنف يُسعَّر عند البيع (رصيد، بزورات)،
        // "free" بند غير مسجّل في الأصناف (Id = 0، كلفته في العمود المخفي Cost)،
        // "pending" إدخال سريع لباركود غير مسجّل (Id = 0، الباركود في العمود المخفي Barcode): يُكمَل الصنف لاحقاً فتُربط سطوره به.
        const string KindOpen = "open", KindFree = "free", KindPending = "pending";
        /// <summary>اسم سطر الإدخال السريع في الفاتورة والإيصال حتى يُكمَل الصنف (LRM يُبقي الأرقام بترتيبها بعد العربي).</summary>
        public static string PendingName(string barcode) { return "صنف جديد ‎" + barcode; }
        static string KindOf(DataGridViewRow r) { return Convert.ToString(r.Cells["Kind"].Value) ?? ""; }
        static bool IsOpen(DataRow p) { return p.Table.Columns.Contains("OpenPrice") && Db.D(p["OpenPrice"]) == 1; }
        class Draft { public List<object[]> Rows = new List<object[]>(); public string Party, Discount, Paid, InvNo, Cur, Rate; public bool Keep; }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        readonly bool sale;
        readonly TextBox txtBarcode = new TextBox();
        readonly ComboBox cmbParty = new ComboBox();
        readonly ComboBox cmbCur = new ComboBox();
        readonly TextBox txtRate = new TextBox();
        // فاتورة بالليرة لأصناف مسعّرة بالدولار: عملة الفاتورة لا تغيّر عملة الصنف (انظر UnitUsd)
        readonly CheckBox chkKeepUsd = new CheckBox { Text = "المسعّر بالدولار يبقى بالدولار", Checked = true, AutoSize = true, Margin = new Padding(8, 12, 8, 0) };
        readonly TextBox txtInvNo = new TextBox();
        readonly DataGridView grid = new DataGridView();
        readonly TextBox txtDiscount = new TextBox();
        readonly TextBox txtPaid = new TextBox();
        readonly Label lblSub = new Label();
        readonly Label lblNet = new Label();
        readonly Label lblRemain = new Label();
        readonly Label lblStatus = new Label();
        bool busy;
        int lastId;
        double lastRemaining;
        double lastExtra;          // ما دفعه الزبون زيادة على الفاتورة وسُجّل دفعةً من دينه السابق
        long lastExtraPayId;
        readonly int editId;
        int lastSavedId;
        bool closeOnShow;
        double cachedPrev, editPrevBal;
        string editPartyName = "";
        // تعديل فاتورة بيع: الزائد على صافيها مسجّل دفعةً منفصلة بملاحظة "مع فاتورة البيع رقم X"
        long editExtraPayId;
        double editExtraAmt;
        static string ExtraNote(long saleId) { return "مع فاتورة البيع رقم " + saleId; }
        readonly Label lblPrev = new Label();
        readonly Label lblDue = new Label();
        int lastChanged, lastKeptUsd;
        readonly UndoStack undo = new UndoStack();
        Font giftFont;

        public InvoiceForm(bool isSale, int editInvoiceId = 0)
        {
            sale = isSale;
            editId = editInvoiceId;
            UI.Rtl(this);
            Text = sale ? "فاتورة بيع" : "فاتورة مشتريات";
            WindowState = FormWindowState.Maximized;
            KeyPreview = true;
            BuildUi();
            LoadParties();
            if (editId > 0) LoadForEdit();
            KeyDown += OnFormKeyDown;
            Shown += (a, b) => { if (closeOnShow) { Close(); return; } txtBarcode.Focus(); };
            cmbParty.TextChanged += (a, b) => Changed?.Invoke();
            // إغلاق فاتورة فيها أصناف غير محفوظة يحتاج تأكيداً (نافذة مستقلة أو تبويب أو تبديل المستخدم)
            FormClosing += (a, b) =>
            {
                if (allowClose || closeOnShow || !HasLines || b.CloseReason == CloseReason.WindowsShutDown) return;
                if (!UI.Confirm(this, "الفاتورة (" + TabCaption(0) + ") فيها أصناف غير محفوظة.\nإغلاقها وحذف أصنافها؟")) b.Cancel = true;
            };
        }

        // ---------------- للتبويبات (عدة فواتير بيع معاً) ----------------
        bool allowClose;
        /// <summary>يُطلق عند تغيّر الأصناف أو الزبون، فيحدّث المضيف عنوان التبويب.</summary>
        public event Action Changed;
        public bool HasLines { get { return grid.Rows.Count > 0; } }
        public void FocusBarcode() { txtBarcode.Focus(); }

        /// <summary>باركود من الماسح (وضع USB CDC): يُضاف إلى هذه الفاتورة أينما كان المؤشر فيها.</summary>
        public void ReceiveScan(string code)
        {
            if (grid.IsCurrentCellInEditMode) grid.EndEdit();
            txtBarcode.Text = code;
            ScanEnter();
            txtBarcode.Focus();
        }

        /// <summary>
        /// عنوان التبويب الذي يميّز هذه الفاتورة عن غيرها عند البائع.
        /// number: رقم التبويب (1، 2، 3...)، و 0 عند استعماله داخل رسالة.
        /// المتاح: cmbParty.Text (اسم الزبون، قد يكون فارغاً)، grid.Rows.Count (عدد الأسطر)، lblNet.Text (الصافي منسّقاً).
        /// </summary>
        public string TabCaption(int number)
        {
            string name = cmbParty.Text.Trim();
            if (name.Length > 18) name = name.Substring(0, 18) + "…";
            if (name == "") name = number > 0 ? "زبون " + number : "زبون نقدي";
            int n = grid.Rows.Count;
            return n == 0 ? name : name + "  (" + n + " صنف · " + lblNet.Text + ")";
        }

        // ---------------- الواجهة ----------------
        void BuildUi()
        {
            UI.SetupGrid(grid, false);
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = true;
            grid.Font = new Font("Segoe UI", 13);
            grid.RowTemplate.Height = grid.Font.Height + 26;
            grid.Columns.Add("Id", "Id"); grid.Columns["Id"].Visible = false;
            grid.Columns.Add("Name", "الصنف"); grid.Columns["Name"].ReadOnly = true; grid.Columns["Name"].FillWeight = 45;
            grid.Columns.Add("Qty", "الكمية"); grid.Columns["Qty"].FillWeight = 12;
            grid.Columns.Add("Price", sale ? "سعر البيع (ل.س)" : "سعر الشراء"); grid.Columns["Price"].FillWeight = 18;
            grid.Columns.Add("Total", "المجموع"); grid.Columns["Total"].ReadOnly = true; grid.Columns["Total"].FillWeight = 18;
            grid.Columns.Add("Stock", "المخزون الحالي"); grid.Columns["Stock"].ReadOnly = true; grid.Columns["Stock"].FillWeight = 12;
            grid.Columns.Add("Prev", "سعر الشراء السابق"); grid.Columns["Prev"].ReadOnly = true; grid.Columns["Prev"].FillWeight = 16; grid.Columns["Prev"].Visible = !sale;
            grid.Columns.Add("Kind", "Kind"); grid.Columns["Kind"].Visible = false;
            grid.Columns.Add("Cost", "Cost"); grid.Columns["Cost"].Visible = false;
            // سعر الشراء بالليرة: للبائع فقط (لا يُحفظ في الفاتورة ولا يُطبع)، ويظهر لمن يملك صلاحية رؤية التكلفة
            grid.Columns.Add("CostSyp", "سعر الشراء (ل.س)"); grid.Columns["CostSyp"].ReadOnly = true; grid.Columns["CostSyp"].FillWeight = 15;
            grid.Columns["CostSyp"].Visible = sale && Session.Can(Perm.Profits);
            grid.Columns["CostSyp"].DisplayIndex = grid.Columns["Price"].DisplayIndex + 1;
            grid.Columns["CostSyp"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            grid.Columns["CostSyp"].DefaultCellStyle.ForeColor = Color.FromArgb(0, 90, 60);
            grid.Columns["CostSyp"].ToolTipText = "للبائع فقط، لا يُطبع للزبون";
            grid.Columns.Add("Gift", "Gift"); grid.Columns["Gift"].Visible = false;
            // المشتريات بالعلبة: Pack = باركود العلبة، Pieces = عدد قطعها (السطر يُعرض بالعلب ويُحفظ بالقطع).
            // Alerted = آخر سعر قطعة نُبّه عليه. PMargin/PSell = نسبة الربح وسعر المبيع الحاليان للصنف (قبل هذه الفاتورة).
            // SellMode: "" يبقى تسعير الصنف كما هو، "m" نسبة ربح جديدة (من عمود النسبة أو تنبيه السعر)، "s" سعر مبيع ثابت كُتب في عمود سعر المبيع.
            foreach (var hidden in new[] { "Pack", "Pieces", "SellMode", "Alerted", "PMargin", "PSell" })
            { grid.Columns.Add(hidden, hidden); grid.Columns[hidden].Visible = false; }
            // المشتريات: نسبة الربح وسعر المبيع لكل صنف، تُعرض كما ستصير بعد الحفظ، ويمكن تعديل أيٍّ منهما
            grid.Columns.Add("MarginPct", "نسبة الربح %"); grid.Columns["MarginPct"].FillWeight = 12;
            grid.Columns.Add("Sell", "سعر المبيع (ل.س)"); grid.Columns["Sell"].FillWeight = 15;
            foreach (var n in new[] { "MarginPct", "Sell" })
            {
                grid.Columns[n].Visible = !sale;
                grid.Columns[n].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
                grid.Columns[n].DefaultCellStyle.BackColor = Color.FromArgb(240, 248, 255);
            }
            grid.Columns["MarginPct"].ToolTipText = "نسبة الربح من سعر الشراء. اكتبها فيُحسب سعر المبيع منها (ويتبع سعر الشراء لاحقاً).";
            grid.Columns["Sell"].ToolTipText = "اكتب سعر مبيع ثابتاً للقطعة الواحدة، أو امسحه للرجوع لتسعير الصنف الحالي.";
            // آخر عمود دائماً (الإضافات بالترتيب لا تصله): باركود سطر الإدخال السريع
            grid.Columns.Add("Barcode", "Barcode"); grid.Columns["Barcode"].Visible = false;
            // العروض (بعد Barcode، فالإضافات بالترتيب لا تصلها): السعر العادي وقت الإضافة (يُعرض مشطوباً)، رقم العرض، وسعر العرض نفسه
            // (إن كُتب سعر آخر باليد يزول العرض عن السطر). فارغة للسطر العادي.
            foreach (var hidden in new[] { "ListPrice", "OfferId", "OfferPrice" })
            { grid.Columns.Add(hidden, hidden); grid.Columns[hidden].Visible = false; }
            // المشتريات: Other = سعر شراء القطعة بالعملة الأخرى (الفاتورة بالدولار: بالليرة، وبالليرة: بالدولار) بسعر صرف الفاتورة.
            // PUsd = كلفة الصنف الحالية بالدولار (فارغ إن لم يكن مسعّراً بالدولار)
            grid.Columns.Add("PUsd", "PUsd"); grid.Columns["PUsd"].Visible = false;
            grid.Columns.Add("Other", ""); grid.Columns["Other"].ReadOnly = true; grid.Columns["Other"].FillWeight = 14; grid.Columns["Other"].Visible = !sale;
            grid.Columns["Other"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            grid.Columns["Other"].DefaultCellStyle.ForeColor = Color.FromArgb(0, 90, 60);
            if (sale) grid.CellPainting += PaintOfferCell;
            grid.Columns["MarginPct"].DisplayIndex = grid.Columns["Prev"].DisplayIndex + 1;
            grid.Columns["Sell"].DisplayIndex = grid.Columns["MarginPct"].DisplayIndex + 1;
            grid.Columns["Other"].DisplayIndex = grid.Columns["Price"].DisplayIndex + 1;
            if (!sale)     // تسعة أعمدة: العنوان الطويل على سطرين بدل أن يُقصّ
            {
                grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
                grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
                grid.ColumnHeadersHeight = 64;
                foreach (var h in new[] { "Stock|المخزون\nالحالي", "Prev|سعر الشراء\nالسابق", "MarginPct|نسبة\nالربح %", "Sell|سعر المبيع\n(ل.س)" })
                    grid.Columns[h.Split('|')[0]].HeaderText = h.Split('|')[1];
            }
            grid.CellFormatting += (a, e) =>
            {
                if (!sale || e.RowIndex < 0 || !IsGift(grid.Rows[e.RowIndex])) return;
                string cn = grid.Columns[e.ColumnIndex].Name;
                if (cn != "Price" && cn != "Total") return;
                e.Value = "هدية";
                e.FormattingApplied = true;
                e.CellStyle.ForeColor = Color.FromArgb(0, 120, 60);
                e.CellStyle.Font = giftFont ??= new Font(grid.Font, FontStyle.Bold);
            };
            foreach (var n in new[] { "Qty", "Price", "Total", "Stock", "Prev" })
                grid.Columns[n].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            grid.CellValueChanged += (a, b) =>
            {
                // كتابة المستخدم في عمود النسبة أو سعر المبيع تحدد طريقة التسعير (والخانة الفارغة ترجع لتسعير الصنف)
                if (!sale && !busy && b.RowIndex >= 0)
                {
                    string cn = grid.Columns[b.ColumnIndex].Name;
                    if (cn == "MarginPct" || cn == "Sell")
                    {
                        var r = grid.Rows[b.RowIndex];
                        bool empty = string.IsNullOrWhiteSpace(Convert.ToString(r.Cells[cn].Value));
                        busy = true;
                        try { r.Cells["SellMode"].Value = empty ? "" : cn == "MarginPct" ? "m" : "s"; }
                        finally { busy = false; }
                    }
                }
                Recalc();
            };
            grid.RowsRemoved += (a, b) => Recalc();
            grid.CellEndEdit += (a, b) =>
            {
                txtBarcode.Focus();
                // سعر كُتب باليد على سطر عرض: يزول العرض عنه (يُعامل كسعر يدوي عادي)
                if (sale && b.RowIndex >= 0 && grid.Columns[b.ColumnIndex].Name == "Price") DropOfferIfEdited(grid.Rows[b.RowIndex]);
                // سعر شراء كُتب باليد: نفس تنبيه السعر الثابت/الربح القليل
                if (!sale && b.RowIndex >= 0 && grid.Columns[b.ColumnIndex].Name == "Price")
                {
                    var row = grid.Rows[b.RowIndex];
                    BeginInvoke(new Action(() => { if (row.Index >= 0) PriceAlert(row); }));
                }
            };
            grid.CellBeginEdit += (a, b) =>
            {
                // بلا صلاحية الخصم: سعر الصنف العادي ثابت، أما الرصيد والبزورات والبند غير المسجّل فسعرها يُكتب عند البيع
                if (sale && !Session.Can(Perm.Discount) && grid.Columns[b.ColumnIndex].Name == "Price" && KindOf(grid.Rows[b.RowIndex]) == "")
                { b.Cancel = true; Status("تغيير سعر البيع يحتاج صلاحية الخصم.", true); return; }
                if (sale && grid.Columns[b.ColumnIndex].Name == "Price" && IsGift(grid.Rows[b.RowIndex]))
                { b.Cancel = true; Status("هذا السطر هدية. لإرجاع سعره اضغط زر الهدية (F6) مرة ثانية.", true); return; }
                PushDraft("تعديل سطر");
            };
            grid.UserDeletingRow += (a, b) => PushDraft("حذف سطر");

            // الشريط العلوي
            // يطول تلقائياً إن التفّت الأزرار لسطر ثانٍ (شاشة أضيق)، فلا تختفي خانات سعر الصرف ورقم الفاتورة تحت الجدول
            var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 66, MinimumSize = new Size(0, 66), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            txtBarcode.Width = 300;
            txtBarcode.Font = new Font("Segoe UI", 15);
            txtBarcode.PlaceholderText = "امسح الباركود أو اكتب اسم الصنف ثم Enter";
            txtBarcode.KeyDown += (a, b) =>
            {
                if (b.KeyCode == Keys.Enter) { b.SuppressKeyPress = true; ScanEnter(); }
            };
            top.Controls.Add(UI.Lbl("الباركود:"));
            top.Controls.Add(txtBarcode);
            var btnFind = new Button { Text = "بحث (F3)", AutoSize = true, Margin = new Padding(4, 6, 4, 0) };
            btnFind.Click += (a, b) => OpenPicker(txtBarcode.Text);
            top.Controls.Add(btnFind);
            if (sale)
            {
                var btnFree = new Button { Text = "بند غير مسجّل (F4)", AutoSize = true, Margin = new Padding(4, 6, 4, 0) };
                btnFree.Click += (a, b) => AddFreeLine(txtBarcode.Text.Trim());
                top.Controls.Add(btnFree);
                var btnGift = new Button { Text = "هدية (F6)", AutoSize = true, Margin = new Padding(4, 6, 4, 0), BackColor = Color.FromArgb(220, 245, 225) };
                btnGift.Click += (a, b) => ToggleGift();
                if (!Session.Can(Perm.Discount)) { btnGift.Enabled = false; btnGift.Text = "هدية (تحتاج صلاحية الخصم)"; }
                top.Controls.Add(btnGift);
                // أزرار الاختصارات (رصيد، بذر، عرق...) تُبنى من الإعدادات وتتجدد عند تعديلها
                quickPanel.AutoSize = true; quickPanel.WrapContents = false; quickPanel.Margin = new Padding(0);
                top.Controls.Add(quickPanel);
                BuildQuickButtons();
                Action onQuick = () => { if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(BuildQuickButtons)); };
                QuickKeys.Changed += onQuick;
                Disposed += (a, b) => QuickKeys.Changed -= onQuick;
            }

            top.Controls.Add(UI.Lbl(sale ? "الزبون:" : "المورد:"));
            cmbParty.Width = 220;
            cmbParty.Margin = new Padding(4, 8, 4, 0);
            cmbParty.DropDownStyle = ComboBoxStyle.DropDown;
            // بحث ذكي كبحث الأصناف (كلمات بأي ترتيب، وخطأ إملائي) بدل الإكمال التلقائي من أول الاسم فقط
            cmbParty.AutoCompleteMode = AutoCompleteMode.None;
            top.Controls.Add(cmbParty);
            SetupPartySuggest();
            if (sale)
            {
                Big(lblPrev, Color.DarkRed);
                lblPrev.Width = 140;
                lblPrev.Margin = new Padding(4, 6, 8, 0);
                top.Controls.Add(UI.Lbl("الرصيد السابق للزبون:"));
                top.Controls.Add(lblPrev);
                cmbParty.TextChanged += (a, b) => UpdatePrev();
                // الزبون النقدي (بلا اسم) مدفوع كامل دائماً؛ الزبون المسمّى يجب إدخال مدفوعه
                cmbParty.TextChanged += (a, b) => { txtPaid.PlaceholderText = NeedsPaid ? "(أدخل المدفوع)" : "(كامل)"; Recalc(); };
            }

            if (!sale)
            {
                cmbCur.Items.AddRange(new object[] { "USD", "SYP" });
                cmbCur.DropDownStyle = ComboBoxStyle.DropDownList;
                cmbCur.Width = 70;
                cmbCur.Margin = new Padding(4, 8, 4, 0);
                txtRate.Width = 70;
                txtRate.Margin = new Padding(4, 8, 4, 0);
                txtRate.Text = Db.Rate.ToString("0.##", Inv);
                Action curChanged = () =>
                {
                    bool syp = cmbCur.Text == "SYP";
                    chkKeepUsd.Visible = syp;
                    txtRate.Enabled = !syp || chkKeepUsd.Checked;
                    txtRate.Text = ProgramRate;
                    grid.Columns["Other"].HeaderText = syp ? "سعر\nالقطعة $" : "سعر\nالقطعة ل.س";
                    grid.Columns["Other"].ToolTipText = "سعر شراء القطعة الواحدة بسعر صرف هذه الفاتورة." + (syp ? " بالأخضر: الصنف مسعّر بالدولار ويبقى كذلك. بالرمادي: الصنف بالليرة، والدولار للعلم فقط." : "");
                    Recalc();          // سعر المبيع المتوقع يتبع عملة الفاتورة
                };
                cmbCur.SelectedIndexChanged += (a, b) => curChanged();
                chkKeepUsd.CheckedChanged += (a, b) => curChanged();
                txtRate.TextChanged += (a, b) => Recalc();     // عمود العملة الأخرى يتبع سعر الصرف المكتوب
                cmbCur.SelectedItem = "SYP";     // الفاتورة الجديدة بالليرة؛ الفاتورة المحفوظة تُفتح بعملتها
                txtInvNo.Width = 110;
                txtInvNo.Margin = new Padding(4, 8, 4, 0);
                var btnNewProd = new Button { Text = "صنف جديد", AutoSize = true, Margin = new Padding(4, 6, 4, 0) };
                btnNewProd.Click += (a, b) => { CreateNewProduct("", ""); txtBarcode.Focus(); };
                top.Controls.Add(btnNewProd);
                var btnPacks = new Button { Text = "روابط العلب", AutoSize = true, Margin = new Padding(4, 6, 4, 0) };
                btnPacks.Click += (a, b) => { using (var f = new PackLinksForm(cmbCur.Text)) f.ShowDialog(this); txtBarcode.Focus(); };
                top.Controls.Add(btnPacks);
                var btnImport = new Button { Text = "استيراد فاتورة (CSV)", AutoSize = true, Margin = new Padding(4, 6, 4, 0) };
                btnImport.Click += (a, b) => { ImportPurchaseCsv(); txtBarcode.Focus(); };
                top.Controls.Add(btnImport);
                top.Controls.Add(UI.Lbl("العملة:")); top.Controls.Add(cmbCur);
                top.Controls.Add(UI.Lbl("سعر صرف الفاتورة:")); top.Controls.Add(txtRate); top.Controls.Add(chkKeepUsd);
                top.Controls.Add(UI.Lbl("رقم فاتورة المورد:")); top.Controls.Add(txtInvNo);
            }

            // الشريط السفلي
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 150, Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            Big(lblSub, Color.Black);
            Big(lblNet, Color.Navy);
            Big(lblRemain, Color.DarkGreen);
            lblNet.Font = new Font("Segoe UI", 18, FontStyle.Bold);
            lblNet.Width = 170; lblNet.Height = 44;
            txtDiscount.Width = 100; txtDiscount.Font = new Font("Segoe UI", 14); txtDiscount.PlaceholderText = "0";
            txtPaid.Width = 130; txtPaid.Font = new Font("Segoe UI", 14); txtPaid.PlaceholderText = "(كامل)";
            txtDiscount.TextChanged += (a, b) => Recalc();
            txtPaid.TextChanged += (a, b) => Recalc();
            ScanField.GuardTyping(txtDiscount);     // ماسح بوضع لوحة المفاتيح لا يكتب مبلغاً
            ScanField.GuardTyping(txtPaid);
            bottom.Controls.Add(UI.Lbl("المجموع:")); bottom.Controls.Add(lblSub);
            bottom.Controls.Add(UI.Lbl("الخصم:")); bottom.Controls.Add(txtDiscount);
            bottom.Controls.Add(UI.Lbl("الصافي:")); bottom.Controls.Add(lblNet);
            bottom.Controls.Add(UI.Lbl(sale ? "المدفوع:" : "المدفوع للمورد:")); bottom.Controls.Add(txtPaid);
            bottom.Controls.Add(UI.Lbl(sale ? "المتبقي (دين):" : "المتبقي للمورد:")); bottom.Controls.Add(lblRemain);
            if (sale)
            {
                Big(lblDue, Color.DarkRed);
                lblDue.Width = 150;
                bottom.Controls.Add(UI.Lbl("إجمالي المستحق (السابق + المتبقي):"));
                bottom.Controls.Add(lblDue);
            }

            var btnSave = new Button { Text = "حفظ (F2)", Height = 44, Width = 120, Font = new Font("Segoe UI", 12, FontStyle.Bold), Margin = new Padding(12, 2, 4, 0) };
            btnSave.Click += (a, b) => DoSave(false);
            bottom.Controls.Add(btnSave);
            if (sale)
            {
                var btnPrint = new Button { Text = "حفظ وطباعة (F9)", Height = 44, Width = 170, Font = new Font("Segoe UI", 12, FontStyle.Bold), Margin = new Padding(4, 2, 4, 0) };
                btnPrint.Click += (a, b) => DoSave(true);
                bottom.Controls.Add(btnPrint);
                var btnWa = new Button { Text = "حفظ وواتساب", Height = 44, Width = 150, Font = new Font("Segoe UI", 12, FontStyle.Bold), BackColor = Color.FromArgb(214, 238, 214), Margin = new Padding(4, 2, 4, 0) };
                btnWa.Click += (a, b) => DoSave(false, true);
                bottom.Controls.Add(btnWa);
            }
            var btnDel = new Button { Text = "حذف السطر (Del)", Height = 44, Width = 150, Font = new Font("Segoe UI", 12), Margin = new Padding(4, 2, 4, 0) };
            btnDel.Click += (a, b) => DeleteLine();
            bottom.Controls.Add(btnDel);
            var btnUndo = new Button { Text = "تراجع (Ctrl+Z)", Height = 44, Width = 150, Font = new Font("Segoe UI", 12), BackColor = Color.FromArgb(255, 235, 200), Margin = new Padding(4, 2, 4, 0) };
            btnUndo.Click += (a, b) => DoUndo();
            bottom.Controls.Add(btnUndo);
            var btnReopen = new Button { Text = "إعادة فتح الفاتورة الأخيرة", Height = 44, Width = 240, Font = new Font("Segoe UI", 12), BackColor = Color.FromArgb(220, 240, 255), Margin = new Padding(4, 2, 4, 0), Visible = editId == 0 && Session.Can(Perm.EditInvoices) };
            btnReopen.Click += (a, b) => ReopenLast();
            bottom.Controls.Add(btnReopen);
            var btnNew = new Button { Text = "جديد (F5)", Height = 44, Width = 110, Font = new Font("Segoe UI", 12), Margin = new Padding(4, 2, 4, 0) };
            btnNew.Click += (a, b) => ClearForm();
            bottom.Controls.Add(btnNew);

            lblStatus.Dock = DockStyle.Bottom;
            lblStatus.Height = 28;
            lblStatus.TextAlign = ContentAlignment.MiddleRight;
            lblStatus.Padding = new Padding(8, 0, 8, 0);

            // بلا صلاحية الخصم: لا خصم ولا تغيير لسعر البيع (تغيير السعر خصم أيضاً). سعر الشراء يبقى قابلاً للكتابة.
            if (sale && !Session.Can(Perm.Discount))
            {
                txtDiscount.ReadOnly = true;
                txtDiscount.BackColor = SystemColors.Control;
                grid.Columns["Price"].ToolTipText = "يُكتب السعر هنا فقط للرصيد والبزورات والبنود غير المسجّلة";
            }

            Controls.Add(grid);
            Controls.Add(bottom);
            Controls.Add(lblStatus);
            Controls.Add(top);
        }

        static void Big(Label l, Color c)
        {
            l.AutoSize = false;
            l.Width = 120; l.Height = 36;
            l.Font = new Font("Segoe UI", 14, FontStyle.Bold);
            l.ForeColor = c;
            l.TextAlign = ContentAlignment.MiddleCenter;
            l.BorderStyle = BorderStyle.FixedSingle;
            l.BackColor = Color.White;
            l.Margin = new Padding(4, 4, 8, 0);
            l.Text = "0";
        }

        // ---------------- اختصارات الأصناف (من الإعدادات) ----------------
        readonly FlowLayoutPanel quickPanel = new FlowLayoutPanel();

        void BuildQuickButtons()
        {
            quickPanel.SuspendLayout();
            foreach (Control c in quickPanel.Controls) c.Dispose();
            quickPanel.Controls.Clear();
            foreach (var q in QuickKeys.All)
            {
                var qk = q;
                var b = new Button { Text = qk.Label + " (" + QuickKeys.Format(qk.Key) + ")", AutoSize = true, Margin = new Padding(4, 6, 4, 0), BackColor = Color.FromArgb(255, 244, 214), TabStop = false };
                b.Click += (a, e) => RunQuick(qk);
                quickPanel.Controls.Add(b);
            }
            quickPanel.ResumeLayout();
        }

        /// <summary>صنف واحد: يُضاف مباشرة (والمفتوح السعر يسأل عن المبلغ). أكثر من صنف: نافذة اختيار الحجم.</summary>
        void RunQuick(QuickKey q)
        {
            if (grid.IsCurrentCellInEditMode) grid.EndEdit();
            var t = Db.Query("SELECT * FROM Products WHERE Id IN (" + string.Join(",", q.Ids) + ")");
            if (t.Rows.Count == 0) { Status("أصناف اختصار \"" + q.Label + "\" غير موجودة (حُذفت؟). عدّلها من الإعدادات ← اختصارات فاتورة البيع.", true); txtBarcode.Focus(); return; }
            DataRow pick = null;
            if (t.Rows.Count == 1) pick = t.Rows[0];
            else
                using (var d = new QuickPickDialog(q, t))
                    if (d.ShowDialog(this) == DialogResult.OK)
                        foreach (DataRow r in t.Rows) if (Convert.ToInt32(r["Id"]) == d.SelectedId) pick = r;
            if (pick != null) { Status("", false); AddProduct(pick); }
            txtBarcode.Focus();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // قبل KeyDown: Alt+رقم لا يصل لـ KeyDown بثبات (يذهب لمعالجة الحروف المختصرة في ويندوز)
            if (sale && (keyData & Keys.KeyCode) != Keys.None)
            {
                var q = QuickKeys.Find(keyData);
                if (q != null) { RunQuick(q); return true; }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void OnFormKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F2) { e.Handled = true; DoSave(false); }
            else if (e.KeyCode == Keys.F9 && sale) { e.Handled = true; DoSave(true); }
            else if (e.KeyCode == Keys.F3) { e.Handled = true; OpenPicker(txtBarcode.Text); }
            else if (e.KeyCode == Keys.F5) { e.Handled = true; ClearForm(); }
            else if (e.KeyCode == Keys.F4 && sale) { e.Handled = true; AddFreeLine(txtBarcode.Text.Trim()); }
            else if (e.KeyCode == Keys.F6 && sale) { e.Handled = true; ToggleGift(); }
            else if (e.Control && e.KeyCode == Keys.Z && !grid.IsCurrentCellInEditMode && (ActiveControl != txtBarcode || txtBarcode.Text == "") && !(ActiveControl is ComboBox))
            { e.Handled = true; e.SuppressKeyPress = true; DoUndo(); }
        }

        void LoadParties()
        {
            string current = cmbParty.Text;
            cmbParty.Items.Clear();
            // الزبون المؤرشف لا يُقترح؛ كتابة اسمه كاملاً تسأل عن إرجاعه عند الحفظ (ResolveParty)
            var t = Db.Query(sale ? "SELECT Id, Name FROM Customers WHERE IFNULL(Archived,0)=0 ORDER BY Name"
                                  : "SELECT Id, Name FROM Suppliers ORDER BY Name");
            foreach (DataRow r in t.Rows) cmbParty.Items.Add(Convert.ToString(r["Name"]));
            partySearch = new SmartSearch(t);
            settingParty = true;
            try { cmbParty.Text = current; } finally { settingParty = false; }
        }

        // ---------------- البحث الذكي عن الزبون/المورد ----------------
        // قائمة اقتراحات تحت خانة الاسم بنفس محرّك بحث الأصناف (SmartSearch): الكلمات بأي ترتيب،
        // وتكفي بداية الكلمة، ويُسامَح الخطأ الإملائي. القائمة فوق الجدول (ابن للنافذة لا للشريط العلوي)
        // كي لا يُعاد ترتيب الشريط مع كل حرف (إعادة الترتيب تجعل Windows يستبدل النص المكتوب في الـ ComboBox).
        readonly ListBox lstParty = new ListBox();
        SmartSearch partySearch;
        bool settingParty;
        const int PartySuggestMax = 8;
        struct RECT { public int Left, Top, Right, Bottom; }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT r);

        void SetupPartySuggest()
        {
            lstParty.Visible = false;
            lstParty.TabStop = false;
            lstParty.IntegralHeight = false;
            lstParty.Font = new Font("Segoe UI", 12);
            lstParty.RightToLeft = RightToLeft.Yes;
            lstParty.BorderStyle = BorderStyle.FixedSingle;
            lstParty.BackColor = Color.FromArgb(255, 255, 235);
            Controls.Add(lstParty);

            cmbParty.TextChanged += (a, b) => RefreshPartySuggest();
            cmbParty.DropDown += (a, b) => HidePartySuggest();   // القائمة الأصلية (السهم) تعرض كل الأسماء
            cmbParty.KeyDown += (a, b) =>
            {
                if (b.KeyCode == Keys.Down || b.KeyCode == Keys.Up)
                {
                    if (cmbParty.DroppedDown) return;
                    if (!lstParty.Visible) { RefreshPartySuggest(); if (!lstParty.Visible) return; }
                    int i = lstParty.SelectedIndex + (b.KeyCode == Keys.Down ? 1 : -1);
                    lstParty.SelectedIndex = Math.Max(0, Math.Min(lstParty.Items.Count - 1, i));
                    b.Handled = true; b.SuppressKeyPress = true;
                }
                else if (b.KeyCode == Keys.Enter && lstParty.Visible && lstParty.SelectedIndex >= 0)
                { AcceptPartySuggest(); b.Handled = true; b.SuppressKeyPress = true; }
                else if (b.KeyCode == Keys.Escape && lstParty.Visible)
                { HidePartySuggest(); b.Handled = true; b.SuppressKeyPress = true; }
            };
            // الضغط على القائمة ينقل التركيز إليها أولاً، فلا تُخفى إلا إن خرج التركيز من الخانة والقائمة معاً
            EventHandler leave = (a, b) => BeginInvoke(new Action(() =>
            {
                if (!cmbParty.ContainsFocus && !lstParty.Focused) HidePartySuggest();
            }));
            cmbParty.Leave += leave;
            lstParty.Leave += leave;
            lstParty.MouseClick += (a, b) =>
            {
                int i = lstParty.IndexFromPoint(b.Location);
                if (i < 0) return;
                lstParty.SelectedIndex = i;
                AcceptPartySuggest();
            };
        }

        void RefreshPartySuggest()
        {
            if (settingParty || partySearch == null || !cmbParty.ContainsFocus) { HidePartySuggest(); return; }
            string typed = cmbParty.Text.Trim();
            var hits = partySearch.Search(typed, PartySuggestMax);
            // لا داعي للقائمة إن كان المكتوب هو الاسم الوحيد المطابق
            if (hits.Count == 0 || (hits.Count == 1 && hits[0].Name == typed)) { HidePartySuggest(); return; }

            lstParty.BeginUpdate();
            lstParty.Items.Clear();
            foreach (var h in hits) lstParty.Items.Add(h.Name);
            lstParty.SelectedIndex = 0;
            lstParty.EndUpdate();

            // النافذة معكوسة (RightToLeftLayout) والشريط العلوي غير معكوس، فجمع المواضع يخطئ.
            // نأخذ حافة الخانة على الشاشة ونحوّلها لإحداثيات النافذة (Windows يراعي العكس):
            // في النافذة المعكوسة موضع الابن هو حافته اليمنى، فتُحاذى القائمة على يمين الخانة، وإلا على يسارها.
            RECT wr;
            GetWindowRect(cmbParty.Handle, out wr);
            bool mirrored = RightToLeftLayout && RightToLeft == RightToLeft.Yes;
            lstParty.Location = PointToClient(new Point(mirrored ? wr.Right : wr.Left, wr.Bottom));
            lstParty.Width = Math.Max(cmbParty.Width, 300);
            lstParty.Height = lstParty.ItemHeight * hits.Count + 4;
            lstParty.Visible = true;
            lstParty.BringToFront();
        }

        void HidePartySuggest() { if (lstParty.Visible) lstParty.Visible = false; }

        void AcceptPartySuggest()
        {
            if (lstParty.SelectedIndex < 0) return;
            string name = Convert.ToString(lstParty.SelectedItem);
            HidePartySuggest();
            settingParty = true;
            try { cmbParty.Text = name; } finally { settingParty = false; }
            cmbParty.Focus();
            cmbParty.SelectionStart = cmbParty.Text.Length;
            cmbParty.SelectionLength = 0;
        }

        /// <summary>
        /// اسم غير مسجّل عند الحفظ: يُقترح أقرب اسم مسجّل (خطأ إملائي أو كلمات بترتيب آخر) قبل إنشاء زبون/مورد جديد.
        /// يعيد الاسم المعتمد (المقترح إن قبله المستخدم، وإلا المكتوب كما هو)، أو null إن رفض إرجاع زبون مؤرشف (لا تُحفظ الفاتورة).
        /// </summary>
        string ResolveParty(string party)
        {
            if (party == "" || partySearch == null) return party;
            string table = sale ? "Customers" : "Suppliers";
            if (Db.Scalar("SELECT 1 FROM " + table + " WHERE Name=@p0", party) != null)
            {
                // زبون مؤرشف: البيع الجديد يُرجعه إلى القائمة (Db.Touch)، فيُسأل أولاً. تعديل فاتورته القديمة لا يسأل ولا يُرجعه.
                bool sameEdit = editId > 0 && party == editPartyName;
                if (sale && !sameEdit &&
                    Convert.ToInt32(Db.Scalar("SELECT IFNULL(Archived,0) FROM Customers WHERE Name=@p0", party) ?? 0) == 1 &&
                    !UI.Confirm(this, "الزبون \"" + party + "\" مؤرشف.\n\nترجعه إلى قائمة الزبائن وتسجّل الفاتورة عليه؟"))
                    return null;
                return party;
            }
            var hits = partySearch.Search(party, 1, 0.5);
            if (hits.Count == 0) return party;
            string who = sale ? "الزبون" : "المورد";
            if (!UI.Confirm(this, who + " \"" + party + "\" غير مسجّل.\n\nهل تقصد \"" + hits[0].Name + "\"؟\n\n" +
                                  "نعم: الفاتورة على \"" + hits[0].Name + "\"\n" +
                                  "لا: إضافة \"" + party + "\" " + (sale ? "زبوناً جديداً" : "مورداً جديداً")))
                return party;
            settingParty = true;
            try { cmbParty.Text = hits[0].Name; } finally { settingParty = false; }
            return hits[0].Name;
        }

        // ---------------- الأصناف ----------------
        void ScanEnter()
        {
            string code = txtBarcode.Text.Trim();
            txtBarcode.Clear();
            if (code == "") return;

            var t = Db.Query("SELECT * FROM Products WHERE Barcode=@p0", code);
            if (t.Rows.Count == 1) { Status("", false); AddProduct(t.Rows[0]); return; }

            // باركود علبة/كرتونة: في البيع تُباع العلبة كاملة (قطعها من الصنف المفرد)، وفي المشتريات تُفتح نافذة العلبة
            DataRow pack = Packs.Find(code);
            if (pack != null)
            {
                if (sale)
                {
                    t = Db.Query("SELECT * FROM Products WHERE Id=@p0", Convert.ToInt32(pack["ProductId"]));
                    if (t.Rows.Count == 0) return;
                    double pcs = Db.D(pack["Pieces"]);
                    Status("علبة كاملة: " + pcs.ToString("0.##", Inv) + " قطعة من \"" + t.Rows[0]["Name"] + "\".", false);
                    AddProduct(t.Rows[0], pcs);
                }
                else AskPack(code, pack);
                return;
            }

            bool numeric = code.Length >= 6 && code.Trim().Trim('0', '1', '2', '3', '4', '5', '6', '7', '8', '9') == "";
            if (numeric)
            {
                if (sale) { UnknownBarcode(code); return; }
                if (AskPack(code, null)) return;
                Status("الباركود غير مسجّل: " + code, true);
                return;
            }

            // بحث ذكي بالاسم. يُضاف الصنف مباشرة فقط إن كان تطابقاً واضحاً وحيداً
            // (كل الكلمات موجودة بلا أخطاء إملائية)، وإلا تُفتح قائمة مرتبة ليختار المستخدم.
            var hits = SmartSearch.FromDb().Search(code);
            var clear = SmartSearch.Clear(hits);
            if (clear != null)
            {
                t = Db.Query("SELECT * FROM Products WHERE Id=@p0", clear.Id);
                if (t.Rows.Count == 1) { Status("", false); AddProduct(t.Rows[0]); return; }
            }
            if (!sale && hits.Count == 0 && OfferNewProduct("", code)) return;
            if (sale && hits.Count == 0) { AddFreeLine(code); return; }   // لا صنف بهذا الاسم: يُباع كبند غير مسجّل
            OpenPicker(code);
        }

        void OpenPicker(string initial)
        {
            using (var pk = new ProductPicker(initial))
            {
                if (pk.ShowDialog(this) == DialogResult.OK)
                {
                    var t = Db.Query("SELECT * FROM Products WHERE Id=@p0", pk.SelectedId);
                    if (t.Rows.Count > 0) AddProduct(t.Rows[0]);
                }
            }
            txtBarcode.Clear();
            txtBarcode.Focus();
        }

        /// <summary>سعر شراء الصنف بالليرة (الدولار × سعر الصرف الحالي)، منسّقاً للعرض؛ فارغ إن لم يُسجَّل.</summary>
        static string CostSyp(DataRow p)
        {
            double cost = Db.D(p["CostPrice"]);
            if (cost <= 0) return "";
            if (Convert.ToString(p["CostCurrency"]) == "USD") cost *= Db.Rate;
            return cost.ToString("#,0", Inv);
        }

        /// <summary>سعر في خانته: الدولار بأربع منازل، فلا تصير كلفة 1.217 عند الحفظ 1.22.</summary>
        static string PriceText(double v, string cur) { return v.ToString(cur == "USD" ? "0.####" : "0.##", Inv); }
        string InvoiceCur { get { return sale ? "SYP" : cmbCur.Text; } }

        static string ProgramRate { get { return Db.Rate.ToString("0.##", Inv); } }

        /// <summary>فاتورة مشتريات بالليرة، والأصناف المسعّرة بالدولار تبقى بالدولار.</summary>
        bool KeepUsd { get { return !sale && cmbCur.Text == "SYP" && chkKeepUsd.Checked; } }

        /// <summary>سعر الدولار الذي يُحوَّل به بين الفاتورة بالليرة والصنف بالدولار: المكتوب في الفاتورة (سعر المورد)، وإلا سعر البرنامج.</summary>
        double UsdToInvoice { get { double r = KeepUsd ? Db.Num(txtRate.Text) : 0; return r > 0 ? r : Db.Rate; } }

        /// <summary>كلفة القطعة بالدولار من سعرها بالليرة. السعر الذي لم يتغيّر يعيد الكلفة القديمة نفسها، فلا تتآكل بالتقريب.</summary>
        static double UsdCost(double unitSyp, double oldUsd, double rate) { return Math.Abs(unitSyp - oldUsd * rate) < 0.006 ? oldUsd : Money.Cost(unitSyp / rate); }

        /// <summary>كلفة قطعة السطر بالدولار كما ستُحفظ، أو 0 إن كان الصنف يأخذ عملة الفاتورة.</summary>
        double UnitUsd(DataGridViewRow r)
        {
            double old = KeepUsd ? Db.Num(Convert.ToString(r.Cells["PUsd"].Value)) : 0, rate = Db.Num(txtRate.Text);
            double unit = Db.Num(Convert.ToString(r.Cells["Price"].Value)) / PiecesOf(r);
            return old > 0 && rate > 0 && unit > 0 ? UsdCost(unit, old, rate) : 0;
        }

        /// <summary>كلفة قطعة السطر بالليرة بسعر البرنامج: منها يُحسب سعر المبيع ونسبة الربح.</summary>
        double UnitSyp(DataGridViewRow r)
        {
            double unit = Db.Num(Convert.ToString(r.Cells["Price"].Value)) / PiecesOf(r), usd = cmbCur.Text == "USD" ? unit : UnitUsd(r);
            return usd > 0 ? usd * Db.Rate : unit;
        }

        double PurchaseCost(DataRow p)
        {
            double cost = Db.D(p["CostPrice"]);
            string pc = Convert.ToString(p["CostCurrency"]);
            string cur = cmbCur.Text;
            double rate = Db.Num(txtRate.Text);
            if (pc == cur) return cost;
            if (pc == "USD" && cur == "SYP") return cost * UsdToInvoice;
            if (pc == "SYP" && cur == "USD") return rate > 0 ? cost / rate : 0;
            return cost;
        }

        void AddProduct(DataRow p, double qty = 1, double cost = -1, bool record = true)
        {
            int id = Convert.ToInt32(p["Id"]);
            if (sale && IsOpen(p)) { AddOpenPrice(p, record); return; }
            if (record) PushDraft("إضافة صنف");
            if (sale && Db.D(p["SellPrice"]) <= 0)
                Status("⚠ \"" + p["Name"] + "\" بلا سعر بيع (صفر). اكتب السعر قبل الحفظ، أو سعّره من شاشة الأصناف.", true);
            else if (sale && p.Table.Columns.Contains("ExpiryDate"))
            {
                var st = ExpiryUtil.Of(p["ExpiryDate"]);
                if (st == ExpiryUtil.State.Expired) Status("⚠ انتبه: \"" + p["Name"] + "\" منتهي الصلاحية منذ " + p["ExpiryDate"] + ".", true);
                else if (st == ExpiryUtil.State.Soon) Status("تنبيه: \"" + p["Name"] + "\" تنتهي صلاحيته في " + p["ExpiryDate"] + ".", true);
            }
            foreach (DataGridViewRow r in grid.Rows)
            {
                if (Convert.ToInt32(r.Cells["Id"].Value) == id && !IsGift(r) && PackOf(r) == "")     // لا يُجمع مع سطر الهدية ولا سطر العلبة
                {
                    double q = Db.Num(Convert.ToString(r.Cells["Qty"].Value));
                    r.Cells["Qty"].Value = (q + qty).ToString("0.##", Inv);
                    if (cost >= 0) r.Cells["Price"].Value = PriceText(cost, InvoiceCur);
                    ScrollTo(r.Index);
                    if (!sale && record) PriceAlert(r);
                    return;
                }
            }
            double defPrice = sale ? Db.D(p["SellPrice"]) : PurchaseCost(p);
            double price = (cost >= 0) ? cost : defPrice;
            // عرض فعّال الآن على الصنف: سعره بدل السعر العادي (من الذاكرة؛ إن لم يكن اليوم أي عرض فلا فحص أصلاً)
            Offers.Hit offer = sale && cost < 0 ? Offers.PriceFor(id) : null;
            if (offer != null) price = offer.Price;
            int idx = grid.Rows.Add(id, Convert.ToString(p["Name"]), qty.ToString("0.##", Inv), PriceText(price, InvoiceCur), "",
                                    Db.D(p["Stock"]).ToString("0.##", Inv), sale ? "" : PriceText(defPrice, InvoiceCur), "", "", sale ? CostSyp(p) : "");
            if (!sale) SetPricing(grid.Rows[idx], p);
            if (offer != null)
            {
                var row = grid.Rows[idx];
                row.Cells["ListPrice"].Value = defPrice.ToString("0.##", Inv);
                row.Cells["OfferId"].Value = offer.OfferId.ToString(Inv);
                row.Cells["OfferPrice"].Value = offer.Price.ToString("0.##", Inv);
                Status("عرض: \"" + p["Name"] + "\" بـ " + Money.F(offer.Price) + " بدل " + Money.F(defPrice) + " (" + offer.Until + ").", false);
            }
            ScrollTo(idx);
            Recalc();
            if (!sale && record) PriceAlert(grid.Rows[idx]);
        }

        // ---------------- نسبة الربح وسعر المبيع في فاتورة المشتريات ----------------
        /// <summary>يحفظ في السطر تسعير الصنف الحالي (نسبة الربح وسعر المبيع) ليُعرض كيف سيصير بعد الحفظ.</summary>
        void SetPricing(DataGridViewRow r, DataRow p)
        {
            busy = true;
            try
            {
                r.Cells["PMargin"].Value = (p["Margin"] is DBNull ? -1 : Db.D(p["Margin"])).ToString(Inv);
                r.Cells["PSell"].Value = Db.D(p["SellPrice"]).ToString(Inv);
                // صنف بلا كلفة: عملته لا تعني شيئاً بعد، فيأخذ عملة الفاتورة
                r.Cells["PUsd"].Value = Convert.ToString(p["CostCurrency"]) == "USD" && Db.D(p["CostPrice"]) > 0 ? Db.D(p["CostPrice"]).ToString(Inv) : "";
            }
            finally { busy = false; }
        }

        /// <summary>
        /// سعر المبيع ونسبة الربح كما ستصير بعد حفظ السطر (بنفس قواعد الحفظ، والتقريب لأقرب 5):
        /// "m" النسبة المكتوبة، "s" السعر الثابت المكتوب، وإلا تسعير الصنف الحالي (نسبته، أو سعره الثابت، أو 15% لغير المسعّر).
        /// تُستدعى من Recalc (والخانات تُكتب بلا إطلاق الحساب من جديد).
        /// </summary>
        void ShowPricing(DataGridViewRow r)
        {
            double unitSyp = UnitSyp(r), usd = UnitUsd(r), unit = Db.Num(Convert.ToString(r.Cells["Price"].Value)) / PiecesOf(r), invRate = Db.Num(txtRate.Text);
            bool syp = cmbCur.Text == "SYP";
            r.Cells["Other"].Value = unit <= 0 || invRate <= 0 ? "" : syp ? (usd > 0 ? usd : unit / invRate).ToString("0.###", Inv) : (unit * invRate).ToString("#,0.##", Inv);
            r.Cells["Other"].Style.ForeColor = syp && usd <= 0 ? Color.Gray : Color.Empty;
            string mode = Convert.ToString(r.Cells["SellMode"].Value);
            double pm, ps;
            if (!double.TryParse(Convert.ToString(r.Cells["PMargin"].Value), NumberStyles.Float, Inv, out pm)) pm = -1;   // -1 = سعر ثابت أو غير مسعّر
            if (!double.TryParse(Convert.ToString(r.Cells["PSell"].Value), NumberStyles.Float, Inv, out ps)) ps = 0;
            double margin, sell;
            if (mode == "m") { margin = Db.Num(Convert.ToString(r.Cells["MarginPct"].Value)) / 100.0; sell = unitSyp > 0 ? Packs.Round5(unitSyp * (1 + margin)) : ps; }
            else if (mode == "s") { sell = Db.Num(Convert.ToString(r.Cells["Sell"].Value)); margin = unitSyp > 0 ? sell / unitSyp - 1 : double.NaN; }
            else if (pm >= 0) { margin = pm; sell = unitSyp > 0 ? Packs.Round5(unitSyp * (1 + pm)) : ps; }
            else if (ps > 0) { sell = ps; margin = unitSyp > 0 ? sell / unitSyp - 1 : double.NaN; }
            else { margin = ProductsForm.DefaultProfitMargin; sell = unitSyp > 0 ? Packs.Round5(unitSyp * (1 + margin)) : 0; }
            if (mode != "m") r.Cells["MarginPct"].Value = double.IsNaN(margin) ? "" : (margin * 100).ToString("0.#", Inv);
            if (mode != "s") r.Cells["Sell"].Value = sell > 0 ? sell.ToString("0", Inv) : "";
            bool low = !double.IsNaN(margin) && unitSyp > 0 && margin < Db.MinMargin - 1e-9;
            r.Cells["MarginPct"].Style.ForeColor = low ? Color.Firebrick : Color.Empty;
            // ما سيتغيّر في الصنف: بالأزرق الغامق؛ ما كتبه المستخدم بالخط العريض
            r.Cells["Sell"].Style.ForeColor = Math.Abs(sell - ps) > 0.5 ? Color.FromArgb(0, 70, 160) : Color.Empty;
            r.Cells["MarginPct"].Style.Font = mode == "m" ? (giftFont ??= new Font(grid.Font, FontStyle.Bold)) : null;
            r.Cells["Sell"].Style.Font = mode == "s" ? (giftFont ??= new Font(grid.Font, FontStyle.Bold)) : null;
        }

        // ---------------- المشتريات بالعلبة/الكرتونة ----------------
        static string PackOf(DataGridViewRow r) { return Convert.ToString(r.Cells["Pack"].Value) ?? ""; }

        /// <summary>عدد قطع السطر الواحد: عدد قطع العلبة لسطر العلبة، و 1 للقطعة المفردة.</summary>
        static double PiecesOf(DataGridViewRow r)
        {
            if (PackOf(r) == "") return 1;
            double n = Db.Num(Convert.ToString(r.Cells["Pieces"].Value));
            return n > 0 ? n : 1;
        }

        /// <summary>سعر بعملة ما إلى عملة فاتورة المشتريات (بنفس قاعدة PurchaseCost).</summary>
        double ToInvoiceCur(double v, string from)
        {
            string cur = cmbCur.Text;
            if (from == cur) return v;
            if (from == "USD") return v * UsdToInvoice;
            double rate = Db.Num(txtRate.Text);
            return rate > 0 ? v / rate : 0;
        }

        /// <summary>
        /// باركود علبة في المشتريات: معروف (link) أو جديد (null). تُفتح نافذة العلبة ثم يُضاف السطر بالعلب.
        /// يعيد false إن ألغى المستخدم (أو اختار أنه صنف مفرد وأُلغيت إضافته).
        /// </summary>
        bool AskPack(string barcode, DataRow link)
        {
            using (var d = new PackDialog(barcode, link, cmbCur.Text, true, KeepUsd ? UsdToInvoice : 0))
            {
                if (d.ShowDialog(this) != DialogResult.OK) { txtBarcode.Focus(); return link != null; }
                if (d.IsSingleItem) return CreateNewProduct(barcode, "");
                if (d.LinkedProductId > 0)
                {
                    DataTable t = Db.Query("SELECT * FROM Products WHERE Id=@p0", d.LinkedProductId);
                    if (t.Rows.Count == 0) return false;
                    Status((d.LinkText != "" ? "سُجّل الباركود. " + d.LinkText : "سُجّل الباركود " + barcode + " على الصنف \"" + t.Rows[0]["Name"] + "\".") + " اكتب كميته وسعر شرائه.", false);
                    AddProduct(t.Rows[0]);
                    txtBarcode.Focus();
                    return true;
                }
                AddPackLine(barcode, d.ProductId, d.Pieces, ToInvoiceCur(d.PackPrice, d.Currency), d.Boxes, true);
                if (d.LinkText != "") Status(lblStatus.Text + " " + d.LinkText, false);
            }
            txtBarcode.Focus();
            return true;
        }

        /// <summary>سطر علبة: الكمية بالعلب والسعر للعلبة (بعملة الفاتورة)؛ نفس العلبة مرة ثانية تُجمع في سطرها.</summary>
        void AddPackLine(string barcode, int productId, double pieces, double packPriceInv, double boxes, bool record)
        {
            DataTable t = Db.Query("SELECT * FROM Products WHERE Id=@p0", productId);
            if (t.Rows.Count == 0) return;
            DataRow p = t.Rows[0];
            if (record) PushDraft("إضافة علبة");
            DataGridViewRow row = null;
            foreach (DataGridViewRow r in grid.Rows)
                if (PackOf(r) == barcode && Convert.ToInt32(r.Cells["Id"].Value) == productId) row = r;
            if (row != null)
            {
                row.Cells["Qty"].Value = (Db.Num(Convert.ToString(row.Cells["Qty"].Value)) + boxes).ToString("0.##", Inv);
                row.Cells["Price"].Value = packPriceInv.ToString("0.####", Inv);
                row.Cells["Pieces"].Value = pieces.ToString("0.##", Inv);
            }
            else
            {
                int idx = grid.Rows.Add(productId, Convert.ToString(p["Name"]) + " — علبة " + pieces.ToString("0.##", Inv), boxes.ToString("0.##", Inv),
                                        packPriceInv.ToString("0.####", Inv), "", Db.D(p["Stock"]).ToString("0.##", Inv),
                                        (PurchaseCost(p) * pieces).ToString("0.####", Inv), "", "", "");
                row = grid.Rows[idx];
                row.Cells["Pack"].Value = barcode;
                row.Cells["Pieces"].Value = pieces.ToString("0.##", Inv);
                SetPricing(row, p);
            }
            ScrollTo(row.Index);
            Recalc();
            Status("علبة \"" + p["Name"] + "\": " + Db.Num(Convert.ToString(row.Cells["Qty"].Value)).ToString("0.##", Inv) + " × " + pieces.ToString("0.##", Inv) +
                   " قطعة — سعر القطعة " + Packs.Money(pieces > 0 ? packPriceInv / pieces : 0, cmbCur.Text) + ".", false);
            if (record) PriceAlert(row);
        }

        /// <summary>
        /// تنبيه عند إضافة سطر مشتريات أو تعديل سعره: صنف سعر مبيعه ثابت وتغيّر سعر شرائه، أو ربح أقل من الحد (من الإعدادات).
        /// "تحديث سعر المبيع" يحفظ نسبة الربح المختارة في السطر وتُطبَّق عند حفظ الفاتورة فقط.
        /// </summary>
        void PriceAlert(DataGridViewRow r)
        {
            if (sale || r == null || r.Index < 0 || r.DataGridView == null) return;
            if (Convert.ToString(r.Cells["SellMode"].Value) != "") return;     // المستخدم حدّد النسبة أو سعر المبيع بنفسه
            double unitInv = Db.Num(Convert.ToString(r.Cells["Price"].Value)) / PiecesOf(r);
            if (unitInv <= 0) return;
            string key = unitInv.ToString("0.####", Inv) + cmbCur.Text;
            if (Convert.ToString(r.Cells["Alerted"].Value) == key) return;    // نفس السعر نُبّه عليه سابقاً
            r.Cells["Alerted"].Value = key;
            DataTable t = Db.Query("SELECT * FROM Products WHERE Id=@p0", Convert.ToInt32(r.Cells["Id"].Value));
            if (t.Rows.Count == 0) return;
            DataRow p = t.Rows[0];
            double margin = p["Margin"] is DBNull ? -1 : Db.D(p["Margin"]), sell = Db.D(p["SellPrice"]);
            bool fixedPrice = margin < 0 && sell > 0;
            if (margin < 0 && !fixedPrice) return;       // لم يُسعَّر بعد: يأخذ 15% عند الحفظ
            double unitSyp = UnitSyp(r);
            double oldSyp = Db.D(p["CostPrice"]) * (Convert.ToString(p["CostCurrency"]) == "USD" ? Db.Rate : 1);
            bool changed = oldSyp > 0 && Math.Abs(unitSyp - oldSyp) > Math.Max(0.01, oldSyp * 0.001);
            double sellAfter = fixedPrice ? sell : Packs.Round5(unitSyp * (1 + margin));
            double mAfter = sellAfter / unitSyp - 1;
            bool low = mAfter < Db.MinMargin - 1e-9;
            if (!(fixedPrice && changed) && !low) return;
            string name = Convert.ToString(p["Name"]);
            using (var d = new PriceAlertDialog(name, oldSyp, unitSyp, sell, fixedPrice, margin, mAfter, changed))
            {
                if (d.ShowDialog(this) == DialogResult.OK)
                {
                    // كأن المستخدم كتب النسبة في عمودها: تُطبَّق عند الحفظ
                    busy = true;
                    try { r.Cells["SellMode"].Value = "m"; r.Cells["MarginPct"].Value = (d.ChosenMargin * 100).ToString("0.##", Inv); }
                    finally { busy = false; }
                    Recalc();
                    Status("عند حفظ الفاتورة: سعر مبيع \"" + name + "\" يصير " + Packs.Round5(unitSyp * (1 + d.ChosenMargin)).ToString(Money.Format) +
                           " ل.س (ربح " + (d.ChosenMargin * 100).ToString("0.##") + "%).", false);
                }
                else Status("سعر مبيع \"" + name + "\" يبقى كما هو.", false);
            }
            txtBarcode.Focus();
        }

        /// <summary>صنف يُسعَّر عند البيع (رصيد، بزورات): يُطلب المبلغ، ويُجمع مع سطره إن كان في الفاتورة.</summary>
        void AddOpenPrice(DataRow p, bool record)
        {
            int id = Convert.ToInt32(p["Id"]);
            string name = Convert.ToString(p["Name"]);
            string s = Prompt.Ask(name, "المبلغ المطلوب من الزبون لـ \"" + name + "\" (ل.س):");
            double amount = s == null ? 0 : Db.Num(s);
            if (amount <= 0) { if (s != null) Status("لم يُضف \"" + name + "\": اكتب مبلغاً أكبر من صفر.", true); txtBarcode.Focus(); return; }
            if (Money.TooBig(amount)) { UI.Warn(this, Money.TooBigText(amount)); Status("لم يُضف \"" + name + "\".", true); txtBarcode.Focus(); return; }
            if (record) PushDraft("إضافة صنف");
            foreach (DataGridViewRow r in grid.Rows)
            {
                if (Convert.ToInt32(r.Cells["Id"].Value) != id) continue;
                double q = Db.Num(Convert.ToString(r.Cells["Qty"].Value)), old = Db.Num(Convert.ToString(r.Cells["Price"].Value));
                r.Cells["Qty"].Value = "1";
                r.Cells["Price"].Value = (q * old + amount).ToString("0.##", Inv);
                ScrollTo(r.Index);
                Status("أُضيف " + Money.F(amount) + " إلى سطر \"" + name + "\".", false);
                txtBarcode.Focus();
                return;
            }
            int idx = grid.Rows.Add(id, name, "1", amount.ToString("0.##", Inv), "", "—", "", KindOpen, "");
            ScrollTo(idx);
            Recalc();
            Status("", false);
            txtBarcode.Focus();
        }

        /// <summary>
        /// باركود غير مسجّل في فاتورة البيع: نافذة فيها إدخال سريع (عدد وسعر، والمؤشر على السعر)
        /// وتحته إدخال الصنف كاملاً. الإدخال السريع سطر بلا صنف يحمل الباركود، يُكمَل لاحقاً من "أصناف تنتظر الإدخال".
        /// </summary>
        void UnknownBarcode(string code)
        {
            // نفس الباركود مُدخل سريعاً في هذه الفاتورة: مسحه ثانيةً قطعة إضافية بلا نافذة
            foreach (DataGridViewRow r in grid.Rows)
                if (KindOf(r) == KindPending && !IsGift(r) && Convert.ToString(r.Cells["Barcode"].Value) == code)
                {
                    PushDraft("إضافة صنف");
                    r.Cells["Qty"].Value = (Db.Num(Convert.ToString(r.Cells["Qty"].Value)) + 1).ToString("0.##", Inv);
                    ScrollTo(r.Index);
                    Status("صنف جديد (" + code + "): قطعة إضافية.", false);
                    return;
                }

            // آخر سعر بيع سريع لنفس الباركود (بيع سابق لم يُكمَل صنفه بعد) يُقترح في خانة السعر
            double last = Db.D(Db.Scalar("SELECT UnitPrice FROM SaleItems WHERE Barcode=@p0 AND IFNULL(ProductId,0)=0 AND IFNULL(Gift,0)=0 ORDER BY Id DESC LIMIT 1", code));
            using (var d = new ScanNewProductDialog(code, "", "SYP", false, true, last))
            {
                if (d.ShowDialog(this) != DialogResult.OK) { Status("لم يُضف الباركود " + code + ".", true); txtBarcode.Focus(); return; }
                if (!d.Quick)
                {
                    // صنف كامل حُفظ في القائمة: يُضاف كأي صنف
                    var t = Db.Query("SELECT * FROM Products WHERE Id=@p0", d.CreatedId);
                    if (t.Rows.Count == 1) { Status(d.Summary, false); AddProduct(t.Rows[0]); }   // تنبيه "بلا سعر" من AddProduct يظهر فوق الملخص
                    txtBarcode.Focus();
                    return;
                }
                PushDraft("إدخال سريع");
                int idx = grid.Rows.Add(0, PendingName(code), d.QuickQty.ToString("0.##", Inv), d.QuickPrice.ToString("0.##", Inv), "", "—", "", KindPending, "0", "");
                grid.Rows[idx].Cells["Barcode"].Value = code;
                ScrollTo(idx);
                Recalc();
                Status("إدخال سريع للباركود " + code + ". يُربط بالصنف تلقائياً عند إدخاله بهذا الباركود من أي شاشة.", false);
            }
            txtBarcode.Focus();
        }

        /// <summary>بند غير مسجّل في الأصناف، لهذه الفاتورة فقط.</summary>
        void AddFreeLine(string name)
        {
            txtBarcode.Clear();
            using (var d = new FreeLineDialog(name))
            {
                if (d.ShowDialog(this) != DialogResult.OK) { txtBarcode.Focus(); return; }
                PushDraft("إضافة بند غير مسجّل");
                string n = d.ItemName;
                // نفس الاسم بنفس السعر يُجمع في سطر واحد، وبسعر مختلف يُميَّز الاسم (لتبقى المرتجعات دقيقة)
                for (int k = 2; ; k++)
                {
                    DataGridViewRow same = null;
                    foreach (DataGridViewRow r in grid.Rows)
                        if (KindOf(r) == KindFree && !IsGift(r) && Convert.ToString(r.Cells["Name"].Value) == n) same = r;
                    if (same == null) break;
                    if (Math.Abs(Db.Num(Convert.ToString(same.Cells["Price"].Value)) - d.Price) < 1e-9)
                    {
                        same.Cells["Qty"].Value = (Db.Num(Convert.ToString(same.Cells["Qty"].Value)) + d.Qty).ToString("0.##", Inv);
                        ScrollTo(same.Index);
                        txtBarcode.Focus();
                        return;
                    }
                    n = d.ItemName + " (" + k + ")";
                }
                int idx = grid.Rows.Add(0, n, d.Qty.ToString("0.##", Inv), d.Price.ToString("0.##", Inv), "", "—", "", KindFree, d.Cost.ToString("0.##", Inv),
                                        d.Cost > 0 ? d.Cost.ToString("#,0", Inv) : "");
                ScrollTo(idx);
                Recalc();
                Status("أُضيف البند \"" + n + "\" إلى الفاتورة فقط (ليس في قائمة الأصناف).", false);
            }
            txtBarcode.Focus();
        }

        // ---------------- العروض ----------------
        /// <summary>سطر بسعر عرض (والهدية لا تُعدّ: سعرها صفر أصلاً).</summary>
        static bool IsOffer(DataGridViewRow r)
        {
            return !string.IsNullOrEmpty(Convert.ToString(r.Cells["OfferId"].Value)) && !IsGift(r);
        }

        static double ListPriceOf(DataGridViewRow r) { return Db.Num(Convert.ToString(r.Cells["ListPrice"].Value)); }

        /// <summary>البائع كتب سعراً غير سعر العرض: يزول العرض عن السطر.</summary>
        void DropOfferIfEdited(DataGridViewRow r)
        {
            if (!IsOffer(r)) return;
            double p = Db.Num(Convert.ToString(r.Cells["Price"].Value)), op = Db.Num(Convert.ToString(r.Cells["OfferPrice"].Value));
            if (Money.Zero(p - op)) return;
            busy = true;
            try { r.Cells["ListPrice"].Value = ""; r.Cells["OfferId"].Value = ""; r.Cells["OfferPrice"].Value = ""; }
            finally { busy = false; }
            Recalc();
            Status("أُلغي العرض عن \"" + r.Cells["Name"].Value + "\": سعره الآن السعر المكتوب باليد.", false);
        }

        Font offerOldFont, offerNewFont;
        static readonly Color OfferBack = Color.FromArgb(255, 246, 222);

        /// <summary>خانة السعر والمجموع لسطر العرض: القديم صغير رمادي مشطوب في الأعلى، والجديد عريض تحته.</summary>
        void PaintOfferCell(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            string cn = grid.Columns[e.ColumnIndex].Name;
            if (cn != "Price" && cn != "Total") return;
            var r = grid.Rows[e.RowIndex];
            if (!IsOffer(r) || (cn == "Price" && grid.IsCurrentCellInEditMode && grid.CurrentCell == r.Cells["Price"])) return;
            double q = Db.Num(Convert.ToString(r.Cells["Qty"].Value));
            double listP = ListPriceOf(r), p = Db.Num(Convert.ToString(r.Cells["Price"].Value));
            string oldText = Money.F(cn == "Price" ? listP : Money.R(listP * q));
            string newText = Money.F(cn == "Price" ? p : Money.R(p * q));
            offerOldFont ??= new Font("Segoe UI", 10, FontStyle.Strikeout);
            offerNewFont ??= new Font(grid.Font, FontStyle.Bold);
            e.PaintBackground(e.ClipBounds, (e.State & DataGridViewElementStates.Selected) != 0);
            var b = e.CellBounds;
            int h1 = offerOldFont.Height, h2 = offerNewFont.Height, top = b.Top + Math.Max(0, (b.Height - h1 - h2) / 2);
            var fl = TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
            TextRenderer.DrawText(e.Graphics, oldText, offerOldFont, new Rectangle(b.Left, top, b.Width, h1), Color.Gray, fl);
            TextRenderer.DrawText(e.Graphics, newText, offerNewFont, new Rectangle(b.Left, top + h1, b.Width, h2), Color.FromArgb(190, 30, 30), fl);
            e.Handled = true;
        }

        /// <summary>
        /// يجعل السطر المحدد هدية للزبون (سعره 0 ويُطبع "هدية")، أو يلغي الهدية ويرجع السعر الأصلي.
        /// إن كانت الكمية أكثر من 1 يُسأل عن عدد القطع الهدية، فتُفصل في سطر مستقل (مثلاً 2 بالسعر + 1 هدية).
        /// </summary>
        void ToggleGift()
        {
            if (!sale) return;
            if (!Session.Can(Perm.Discount)) { Status("تسجيل الهدية يحتاج صلاحية الخصم.", true); return; }
            grid.EndEdit();
            var r = grid.CurrentRow;
            if (r == null) { Status("اختر السطر الذي تريد جعله هدية ثم اضغط (هدية F6).", true); txtBarcode.Focus(); return; }
            string name = Convert.ToString(r.Cells["Name"].Value);
            if (KindOf(r) == KindOpen) { Status("الرصيد والبزورات تُباع بمبلغ يُحدَّد عند البيع، ولا تُسجَّل هدية.", true); txtBarcode.Focus(); return; }

            if (IsGift(r))
            {
                PushDraft("إلغاء الهدية");
                string price0 = Convert.ToString(r.Cells["Gift"].Value);
                string plain = name.EndsWith(GiftSuffix) ? name.Substring(0, name.Length - GiftSuffix.Length) : name;
                // سطر الصنف نفسه بنفس السعر موجود: تعود القطع إليه بدل سطرين بنفس الاسم
                DataGridViewRow back = null;
                foreach (DataGridViewRow g in grid.Rows)
                    if (g != r && !IsGift(g) && Convert.ToString(g.Cells["Id"].Value) == Convert.ToString(r.Cells["Id"].Value)
                        && Convert.ToString(g.Cells["Name"].Value) == plain
                        && Math.Abs(Db.Num(Convert.ToString(g.Cells["Price"].Value)) - Db.Num(price0)) < 1e-9) back = g;
                busy = true;
                try
                {
                    if (back != null)
                    {
                        back.Cells["Qty"].Value = (Db.Num(Convert.ToString(back.Cells["Qty"].Value)) + Db.Num(Convert.ToString(r.Cells["Qty"].Value))).ToString("0.##", Inv);
                        grid.Rows.Remove(r);
                        grid.CurrentCell = back.Cells["Name"];
                    }
                    else
                    {
                        r.Cells["Price"].Value = price0;
                        r.Cells["Gift"].Value = "";
                        r.Cells["Name"].Value = plain;
                    }
                }
                finally { busy = false; }
                Recalc();
                Status("أُلغيت الهدية: \"" + plain + "\" عاد بسعره.", false);
                txtBarcode.Focus();
                return;
            }

            double qty = Db.Num(Convert.ToString(r.Cells["Qty"].Value));
            string price = Convert.ToString(r.Cells["Price"].Value);
            if (string.IsNullOrWhiteSpace(price)) price = "0";
            double n = qty;
            if (qty > 1)
            {
                string s = Prompt.Ask("هدية", "كم قطعة من \"" + name + "\" هدية للزبون؟ (الكمية في السطر " + qty.ToString("0.##", Inv) + ")", "1");
                if (s == null) { txtBarcode.Focus(); return; }
                n = Db.Num(s);
                if (n <= 0 || n > qty + 1e-9) { Status("عدد القطع الهدية يجب أن يكون بين 1 و " + qty.ToString("0.##", Inv) + ".", true); txtBarcode.Focus(); return; }
            }
            PushDraft("هدية");
            // نفس الصنف له سطر هدية في الفاتورة: تُضاف القطع إليه (سطر هدية واحد لكل صنف)
            DataGridViewRow giftRow = null;
            foreach (DataGridViewRow g in grid.Rows)
                if (g != r && IsGift(g) && Convert.ToString(g.Cells["Id"].Value) == Convert.ToString(r.Cells["Id"].Value)
                    && Convert.ToString(g.Cells["Name"].Value) == name + GiftSuffix) giftRow = g;
            if (giftRow != null)
            {
                busy = true;
                try
                {
                    giftRow.Cells["Qty"].Value = (Db.Num(Convert.ToString(giftRow.Cells["Qty"].Value)) + n).ToString("0.##", Inv);
                    if (n < qty - 1e-9) r.Cells["Qty"].Value = (qty - n).ToString("0.##", Inv);
                    else grid.Rows.Remove(r);
                    grid.CurrentCell = giftRow.Cells["Name"];
                }
                finally { busy = false; }
                Recalc();
                Status("أُضيف " + n.ToString("0.##", Inv) + " إلى هدية \"" + name + "\".", false);
                txtBarcode.Focus();
                return;
            }
            busy = true;
            try
            {
                var target = r;
                if (n < qty - 1e-9)
                {
                    // الباقي يبقى بسعره، والقطع الهدية في سطر جديد تحته
                    r.Cells["Qty"].Value = (qty - n).ToString("0.##", Inv);
                    var vals = new object[grid.Columns.Count];
                    for (int i = 0; i < vals.Length; i++) vals[i] = r.Cells[i].Value;
                    grid.Rows.Insert(r.Index + 1, vals);
                    target = grid.Rows[r.Index + 1];
                }
                target.Cells["Qty"].Value = n.ToString("0.##", Inv);
                target.Cells["Gift"].Value = price;
                target.Cells["Price"].Value = "0";
                target.Cells["Name"].Value = name + GiftSuffix;
                grid.CurrentCell = target.Cells["Name"];
            }
            finally { busy = false; }
            Recalc();
            Status("سُجّل \"" + name + "\" × " + n.ToString("0.##", Inv) + " هدية للزبون (بلا سعر، ويُنقص من المخزون).", false);
            txtBarcode.Focus();
        }

        // ---------------- صنف جديد من فاتورة المشتريات ----------------
        bool OfferNewProduct(string barcode, string name)
        {
            string what = barcode != "" ? "الباركود " + barcode : "الصنف \"" + name + "\"";
            if (!UI.Confirm(this, what + " غير موجود في قائمة الأصناف.\nهل تريد إضافته إلى القائمة الآن؟")) return false;
            return CreateNewProduct(barcode, name);
        }

        bool CreateNewProduct(string barcode, string name)
        {
            // نفس نافذة "منتج جديد" في ربط الباركود: صنف مستقل أو تفريعة من صنف رئيسي (السعر مشترك بين التفريعات)
            int newId; string linked;
            using (var d = new ScanNewProductDialog(barcode, name, cmbCur.Text, true))
            {
                newId = d.ShowDialog(this) == DialogResult.OK ? d.CreatedId : 0;
                linked = d.LinkText;
            }
            if (newId == 0) return false;
            DataTable t = Db.Query("SELECT * FROM Products WHERE Id=@p0", newId);
            if (t.Rows.Count == 0) return false;
            Status((linked != "" ? "أُضيف الصنف. " + linked : "تمت إضافة الصنف \"" + Convert.ToString(t.Rows[0]["Name"]) + "\" إلى القائمة.") + " اكتب كميته وسعر شرائه.", false);
            AddProduct(t.Rows[0]);
            return true;
        }

        // ---------------- استيراد فاتورة مشتريات من CSV ----------------
        static bool LooksNumeric(string s)
        {
            return s.Trim() != "" && Regex.IsMatch(s.Trim(), @"^[0-9\.,\u0660-\u0669\u066B\u066C]+$");
        }

        void ImportPurchaseCsv()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Filter = "CSV|*.csv";
                dlg.Title = "اختر ملف فاتورة المشتريات (الباركود أو الاسم، الكمية، سعر الشراء)";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                string[] lines = File.ReadAllLines(dlg.FileName, Encoding.UTF8);
                PushDraft("استيراد فاتورة");

                var unknown = new List<string[]>();
                int added = 0;
                for (int i = 0; i < lines.Length; i++)
                {
                    if (string.IsNullOrWhiteSpace(lines[i])) continue;
                    string[] f = Csv.ParseLine(lines[i]);
                    if (f.Length < 2) continue;
                    if (i == 0 && !LooksNumeric(f[1])) continue;               // سطر العناوين
                    string key = f[0].Trim();
                    double qty = Db.Num(f[1]);
                    double cost = f.Length > 2 && f[2].Trim() != "" ? Db.Num(f[2]) : -1;
                    if (key == "" || qty <= 0) continue;
                    DataTable t = Db.Query("SELECT * FROM Products WHERE Barcode=@p0 OR Name=@p0 LIMIT 1", key);
                    DataRow pk = t.Rows.Count == 0 ? Packs.Find(key) : null;
                    if (pk != null)          // باركود علبة: الكمية بالعلب، والسعر (إن وُجد) سعر العلبة
                    {
                        double pp = cost >= 0 ? cost : ToInvoiceCur(Db.D(pk["PackCost"]), Convert.ToString(pk["Currency"]));
                        AddPackLine(key, Convert.ToInt32(pk["ProductId"]), Db.D(pk["Pieces"]), pp, qty, false);
                        added++;
                        continue;
                    }
                    if (t.Rows.Count == 0)   // اسم محفوظ سابقاً لهذا المورد
                        t = Db.Query("SELECT p.* FROM ProductAliases a JOIN Products p ON p.Id=a.ProductId WHERE a.Norm=@p0 LIMIT 1", TextUtil.Norm(key));
                    if (t.Rows.Count > 0) { AddProduct(t.Rows[0], qty, cost, false); added++; }
                    else unknown.Add(new[] { key, qty.ToString(Inv), cost.ToString(Inv) });
                }

                int mapped = 0, created = 0, skipped = 0, linked = 0;
                if (unknown.Count > 0)
                {
                    var index = new NameIndex(Db.Query("SELECT Id, Name FROM Products"));
                    var review = new List<ImportItem>();
                    foreach (var u in unknown)
                    {
                        var it = new ImportItem { Key = u[0], Qty = Db.Num(u[1]), Cost = Db.Num(u[2]) };
                        if (u[2] == "-1") it.Cost = -1;
                        int sid; string sname; double sscore, ssecond;
                        index.Match(u[0], out sid, out sname, out sscore, out ssecond);
                        if (sscore >= 0.25)
                        {
                            it.SugId = sid; it.SugName = sname; it.SugScore = sscore;
                            it.Auto = sscore >= 0.45 || (sscore >= 0.35 && sscore >= ssecond * 1.25);   // يُقترح تلقائياً فقط إن كان واضحاً
                        }
                        review.Add(it);
                    }
                    using (var rf = new ImportReviewForm(review))
                    {
                        if (rf.ShowDialog(this) == DialogResult.OK)
                        {
                            foreach (var d in rf.Decisions)
                            {
                                ImportItem it = review[d.Index];
                                if (d.Action == "map")
                                {
                                    DataTable t = Db.Query("SELECT * FROM Products WHERE Id=@p0", d.ProductId);
                                    if (t.Rows.Count == 0) { skipped++; continue; }
                                    AddProduct(t.Rows[0], it.Qty, it.Cost, false);
                                    mapped++;
                                    if (rf.Remember)
                                        Db.Exec("INSERT OR REPLACE INTO ProductAliases(Alias,Norm,ProductId) VALUES(@p0,@p1,@p2)", it.Key, TextUtil.Norm(it.Key), d.ProductId);
                                }
                                else if (d.Action == "new")
                                {
                                    bool isCode = it.Key.Length >= 6 && LooksNumeric(it.Key);
                                    try
                                    {
                                        Db.Exec("INSERT INTO Products(Name,Barcode,Category,CostPrice,CostCurrency,SellPrice,Stock,MinStock,Margin) VALUES(@p0,@p1,@p2,0,@p3,0,0,0,0.15)",
                                            d.NewName, isCode ? it.Key : null, d.Category, cmbCur.Text);
                                        if (isCode && PendingProducts.AutoLink(it.Key) != null) linked++;
                                        DataTable t = Db.Query("SELECT * FROM Products WHERE Name=@p0", d.NewName);
                                        if (t.Rows.Count > 0) { AddProduct(t.Rows[0], it.Qty, it.Cost, false); created++; }
                                        if (rf.Remember && !isCode)
                                            Db.Exec("INSERT OR REPLACE INTO ProductAliases(Alias,Norm,ProductId) VALUES(@p0,@p1,@p2)", it.Key, TextUtil.Norm(it.Key), Convert.ToInt32(t.Rows[0]["Id"]));
                                    }
                                    catch { skipped++; }
                                }
                                else skipped++;
                            }
                        }
                        else skipped = unknown.Count;
                    }
                }
                Status("تم استيراد " + added + " صنفاً مطابقاً" + (mapped > 0 ? "، وربط " + mapped + " صنف بأصناف موجودة" : "") +
                       (created > 0 ? "، وأُضيف " + created + " صنف جديد" : "") + (linked > 0 ? " (رُبط بيع سريع سابق لـ " + linked + " منها)" : "") + (skipped > 0 ? "، وتُخطّي " + skipped : "") + ".", false);
                Recalc();
            }
        }

        // ---------------- الرصيد السابق للزبون ----------------
        void UpdatePrev()
        {
            if (!sale) return;
            string name = cmbParty.Text.Trim();
            double v = 0;
            if (editId > 0 && name == editPartyName) v = editPrevBal;
            else if (name != "")
            {
                object o = Db.Scalar("SELECT Id FROM Customers WHERE Name=@p0", name);
                if (o != null && !(o is DBNull)) v = Db.CustomerBalance(Convert.ToInt32(o));
            }
            cachedPrev = v;
            Recalc();
        }

        // ---------------- تعديل فاتورة محفوظة ----------------
        void LoadForEdit()
        {
            DataTable h = Db.Query(sale
                ? "SELECT s.Id, IFNULL(c.Name,'') AS PName, s.Discount, s.Paid, IFNULL(s.PrevBalance,0) AS PrevBal FROM Sales s LEFT JOIN Customers c ON c.Id=s.CustomerId WHERE s.Id=@p0"
                : "SELECT p.Id, IFNULL(s.Name,'') AS PName, p.Discount, p.Paid, IFNULL(p.Currency,'SYP') AS Cur, IFNULL(p.Rate,1) AS Rate, IFNULL(p.UsdRate,0) AS UsdRate, IFNULL(p.InvoiceNo,'') AS InvNo FROM Purchases p LEFT JOIN Suppliers s ON s.Id=p.SupplierId WHERE p.Id=@p0", editId);
            if (h.Rows.Count == 0) { UI.Warn(this, "الفاتورة غير موجودة."); closeOnShow = true; return; }
            long retCount = Convert.ToInt64(Db.Scalar(sale ? "SELECT COUNT(*) FROM SaleReturns WHERE SaleId=@p0" : "SELECT COUNT(*) FROM PurchaseReturns WHERE PurchaseId=@p0", editId));
            if (retCount > 0)
            {
                UI.Warn(this, "لا يمكن تعديل هذه الفاتورة لأن عليها مرتجعات. ألغِ المرتجع من صفحة المرتجعات أولاً ثم عدّلها.");
                closeOnShow = true;
                return;
            }
            DataRow hr = h.Rows[0];
            if (sale) PendingProducts.AutoLink();      // بيع سريع سُجّل باركوده: يُفتح باسم صنفه
            Text = (sale ? "تعديل فاتورة بيع رقم " : "تعديل فاتورة مشتريات رقم ") + editId;
            editPartyName = Convert.ToString(hr["PName"]);
            if (sale)
            {
                editPrevBal = Db.D(hr["PrevBal"]);
                // الدفعة الزائدة المسجّلة مع هذه الفاتورة: تُعرض ضمن المدفوع (كما كتبه البائع)، وتُستبدل عند الحفظ
                DataTable ep = Db.Query("SELECT Id, Amount FROM Payments WHERE PartyType='C' AND Note=@p0 ORDER BY Id DESC LIMIT 1", ExtraNote(editId));
                if (ep.Rows.Count > 0) { editExtraPayId = Convert.ToInt64(ep.Rows[0]["Id"]); editExtraAmt = Db.D(ep.Rows[0]["Amount"]); }
            }

            DataTable it = Db.Query(sale
                ? "SELECT si.ProductId, si.Name, si.Qty, si.UnitPrice AS Price, IFNULL(p.Stock,0) AS Stock, si.UnitCost AS Cost, " +
                  "CASE WHEN IFNULL(si.ProductId,0)=0 AND IFNULL(si.Barcode,'')<>'' THEN '" + KindPending + "' " +
                  "WHEN IFNULL(si.ProductId,0)=0 THEN '" + KindFree + "' WHEN IFNULL(p.OpenPrice,0)=1 THEN '" + KindOpen + "' ELSE '' END AS Kind, " +
                  "IFNULL(si.Gift,0) AS Gift, IFNULL(p.SellPrice,0) AS SellNow, IFNULL(si.Barcode,'') AS Barcode, IFNULL(si.ListPrice,0) AS ListPrice, IFNULL(si.OfferId,0) AS OfferId " +
                  "FROM SaleItems si LEFT JOIN Products p ON p.Id=si.ProductId WHERE si.SaleId=@p0 ORDER BY si.Id"
                : "SELECT pi.ProductId, IFNULL(pr.Name,'(صنف محذوف)') AS Name, pi.Qty, pi.UnitCost AS Price, IFNULL(pr.Stock,0) AS Stock, 0 AS Cost, '' AS Kind, " +
                  "IFNULL(pi.PackBarcode,'') AS Pack, IFNULL(pi.PackPieces,0) AS Pieces, IFNULL(pr.Margin,-1) AS PMargin, IFNULL(pr.SellPrice,0) AS PSell, " +
                  "CASE WHEN pr.CostCurrency='USD' THEN IFNULL(pr.CostPrice,0) ELSE 0 END AS PUsd " +
                  "FROM PurchaseItems pi LEFT JOIN Products pr ON pr.Id=pi.ProductId WHERE pi.PurchaseId=@p0 ORDER BY pi.Id", editId);

            string docCur = sale ? "SYP" : Convert.ToString(hr["Cur"]);
            busy = true;
            try
            {
                grid.Rows.Clear();
                foreach (DataRow r in it.Rows)
                {
                    double q = Db.D(r["Qty"]), price = Db.D(r["Price"]), stock = Db.D(r["Stock"]);
                    double shownStock = sale ? stock + q : stock;          // المخزون المتاح لو أُلغيت هذه الفاتورة
                    string kind = Convert.ToString(r["Kind"]);
                    // سطر علبة محفوظ بالقطع: يُعرض بالعلب كما أُدخل
                    string pack = sale ? "" : Convert.ToString(r["Pack"]);
                    double pcs = sale ? 0 : Db.D(r["Pieces"]);
                    if (pack != "" && pcs > 0)
                    {
                        double boxPrice = price * pcs;
                        int pi = grid.Rows.Add(r["ProductId"] is DBNull ? 0 : r["ProductId"], Convert.ToString(r["Name"]) + " — علبة " + pcs.ToString("0.##", Inv),
                                               (q / pcs).ToString("0.##", Inv), boxPrice.ToString("0.####", Inv), "", stock.ToString("0.##", Inv),
                                               boxPrice.ToString("0.####", Inv), "", "", "", "");
                        grid.Rows[pi].Cells["Pack"].Value = pack;
                        grid.Rows[pi].Cells["Pieces"].Value = pcs.ToString("0.##", Inv);
                        grid.Rows[pi].Cells["PMargin"].Value = Db.D(r["PMargin"]).ToString(Inv);
                        grid.Rows[pi].Cells["PSell"].Value = Db.D(r["PSell"]).ToString(Inv);
                        grid.Rows[pi].Cells["PUsd"].Value = Db.D(r["PUsd"]) > 0 ? Db.D(r["PUsd"]).ToString(Inv) : "";
                        continue;
                    }
                    int ri = grid.Rows.Add(r["ProductId"] is DBNull ? 0 : r["ProductId"], Convert.ToString(r["Name"]), q.ToString("0.##", Inv), PriceText(price, docCur), "",
                                  kind == "" ? shownStock.ToString("0.##", Inv) : "—", sale ? "" : PriceText(price, docCur),
                                  kind, kind == KindFree ? Db.D(r["Cost"]).ToString("0.##", Inv) : "",
                                  sale && kind != KindOpen && Db.D(r["Cost"]) > 0 ? Db.D(r["Cost"]).ToString("#,0", Inv) : "",   // كلفة وقت البيع
                                  // هدية محفوظة: سعرها الأصلي غير مخزّن، فيُعتمد سعر البيع الحالي إن أُلغيت الهدية
                                  sale && Db.D(r["Gift"]) == 1 ? Db.D(r["SellNow"]).ToString("0.##", Inv) : "");
                    if (!sale)
                    {
                        grid.Rows[ri].Cells["PMargin"].Value = Db.D(r["PMargin"]).ToString(Inv);
                        grid.Rows[ri].Cells["PSell"].Value = Db.D(r["PSell"]).ToString(Inv);
                        grid.Rows[ri].Cells["PUsd"].Value = Db.D(r["PUsd"]) > 0 ? Db.D(r["PUsd"]).ToString(Inv) : "";
                    }
                    else
                    {
                        // باركود البيع السريع يبقى على سطره بعد الربط أيضاً
                        grid.Rows[ri].Cells["Barcode"].Value = Convert.ToString(r["Barcode"]);
                        if (kind == KindPending) grid.Rows[ri].Cells["Cost"].Value = "0";
                    }
                    // سطر بيع بعرض: يبقى بسعره المحفوظ ومشطوبه، ولا يُعاد حساب العرض عند التعديل
                    if (sale && Convert.ToInt32(r["OfferId"]) > 0 && Db.D(r["Gift"]) == 0)
                    {
                        grid.Rows[ri].Cells["ListPrice"].Value = Db.D(r["ListPrice"]).ToString("0.##", Inv);
                        grid.Rows[ri].Cells["OfferId"].Value = Convert.ToInt32(r["OfferId"]).ToString(Inv);
                        grid.Rows[ri].Cells["OfferPrice"].Value = price.ToString("0.##", Inv);
                    }
                }
                if (!sale)
                {
                    cmbCur.SelectedItem = Convert.ToString(hr["Cur"]);
                    // بالليرة: السعر الذي حُوّلت به أصناف الدولار وقتها (فاتورة أقدم من هذه الميزة: سعر اليوم)
                    if (cmbCur.Text == "USD") txtRate.Text = Db.D(hr["Rate"]).ToString("0.##", Inv);
                    else if (Db.D(hr["UsdRate"]) > 0) txtRate.Text = Db.D(hr["UsdRate"]).ToString("0.##", Inv);
                    txtInvNo.Text = Convert.ToString(hr["InvNo"]);
                }
                cmbParty.Text = editPartyName;
                double disc = Db.D(hr["Discount"]);
                txtDiscount.Text = disc > 0 ? disc.ToString("0.##", Inv) : "";
                // زبون نقدي (بلا اسم): نترك المدفوع فارغاً = "كامل"، فيتبع صافي الفاتورة بعد التعديل
                // بدل أن يبقى على المبلغ القديم. الزبون المسمّى والمشتريات يبقى لهما المبلغ المحفوظ.
                if (sale && editPartyName.Trim() == "" && editExtraAmt == 0) txtPaid.Clear();
                else txtPaid.Text = (Db.D(hr["Paid"]) + editExtraAmt).ToString("0.##", Inv);
            }
            finally { busy = false; }
            UpdatePrev();
            Recalc();
            Status("وضع التعديل: عدّل الأصناف أو المبالغ ثم احفظ لتحديث الفاتورة رقم " + editId + " (لا تُنشأ فاتورة جديدة).", false);
        }

        void ReopenLast()
        {
            if (lastSavedId <= 0)
            {
                Status("لا توجد فاتورة محفوظة في هذه الشاشة بعد. للفواتير الأقدم: سجل الفواتير ← فتح الفاتورة للتعديل.", true);
                txtBarcode.Focus();
                return;
            }
            UI.ShowPage(new InvoiceForm(sale, lastSavedId));
        }

        // ---------------- التراجع ----------------
        Draft TakeDraft()
        {
            var d = new Draft { Party = cmbParty.Text, Discount = txtDiscount.Text, Paid = txtPaid.Text, InvNo = txtInvNo.Text, Cur = cmbCur.Text, Rate = txtRate.Text, Keep = chkKeepUsd.Checked };
            foreach (DataGridViewRow r in grid.Rows)
            {
                var v = new object[grid.Columns.Count];       // كل الأعمدة بترتيبها (ومنها المخفية)
                for (int i = 0; i < v.Length; i++) v[i] = r.Cells[i].Value;
                d.Rows.Add(v);
            }
            return d;
        }

        /// <summary>whole: رجوع فاتورة كاملة (بعد حفظ أو مسح)، فترجع عملتها وسعر صرفها. التراجع عن سطر لا يمسّهما.</summary>
        void RestoreDraft(Draft d, bool whole = false)
        {
            busy = true;
            try
            {
                grid.Rows.Clear();
                foreach (var v in d.Rows) grid.Rows.Add(v);
                txtDiscount.Text = d.Discount;
                txtPaid.Text = d.Paid;
                cmbParty.Text = d.Party;
                if (!sale) txtInvNo.Text = d.InvNo;
                if (!sale && whole) { cmbCur.SelectedItem = d.Cur; chkKeepUsd.Checked = d.Keep; txtRate.Text = d.Rate; }
            }
            finally { busy = false; }
            Recalc();
        }

        void PushDraft(string what, bool whole = false)
        {
            if (busy) return;
            Draft d = TakeDraft();
            undo.Push(what, () => RestoreDraft(d, whole));
        }

        void DoUndo()
        {
            grid.EndEdit();
            string next = undo.PeekDesc();
            if (next == null) { Status("لا يوجد ما يمكن التراجع عنه.", true); txtBarcode.Focus(); return; }
            if (next.StartsWith("حفظ الفاتورة") &&
                !UI.Confirm(this, "التراجع سيلغي الفاتورة المحفوظة (" + next + ") ويعيد المخزون كما كان، ثم يعيد أصنافها إلى الشاشة لتعدّلها. متابعة؟"))
            { txtBarcode.Focus(); return; }
            try
            {
                undo.Undo();
                if (next.StartsWith("حفظ الفاتورة")) LoadParties();
                Status("تم التراجع عن: " + next, false);
            }
            catch (Exception ex) { UI.Warn(this, "تعذّر التراجع: " + ex.Message); }
            txtBarcode.Focus();
        }

        void DeleteLine()
        {
            if (grid.CurrentRow == null) { Status("اختر السطر المراد حذفه أولاً.", true); return; }
            PushDraft("حذف سطر");
            grid.Rows.Remove(grid.CurrentRow);
            Recalc();
            txtBarcode.Focus();
        }

        void ScrollTo(int i)
        {
            try { grid.FirstDisplayedScrollingRowIndex = i; } catch { }
        }

        void Status(string msg, bool error)
        {
            lblStatus.ForeColor = error ? Color.Firebrick : Color.DarkGreen;
            lblStatus.Text = msg;
        }

        // ---------------- الحساب ----------------
        void Recalc()
        {
            if (busy) return;
            busy = true;
            try
            {
                double sub = 0;
                foreach (DataGridViewRow r in grid.Rows)
                {
                    double q = Db.Num(Convert.ToString(r.Cells["Qty"].Value));
                    double p = Db.Num(Convert.ToString(r.Cells["Price"].Value));
                    double t = q * p;
                    r.Cells["Total"].Value = t.ToString(sale ? "N0" : "N2");
                    sub += t;
                    if (sale)
                    {
                        string kind = KindOf(r);
                        double st = Db.Num(Convert.ToString(r.Cells["Stock"].Value));
                        bool offer = IsOffer(r);
                        r.DefaultCellStyle.BackColor = IsGift(r) ? Color.FromArgb(225, 248, 230)                 // هدية
                                                     : kind == KindFree ? Color.FromArgb(255, 250, 220)          // بند غير مسجّل
                                                     : kind == KindPending ? Color.FromArgb(255, 232, 200)       // إدخال سريع ينتظر إكمال الصنف
                                                     : kind == "" && q > st ? Color.MistyRose
                                                     : offer ? OfferBack : Color.White;                           // سعر عرض
                        // سطر العرض أعلى قليلاً: السعر القديم المشطوب فوق الجديد
                        int hgt = grid.RowTemplate.Height + (offer ? 14 : 0);
                        if (r.Height != hgt) r.Height = hgt;
                        // سعر بيع أقل من سعر الشراء: الخانة بالأحمر
                        double cs = Db.Num(Convert.ToString(r.Cells["CostSyp"].Value).Replace(",", ""));
                        r.Cells["CostSyp"].Style.ForeColor = cs > 0 && p < cs && !IsGift(r) ? Color.Firebrick : Color.Empty;
                    }
                    else
                    {
                        double prevCost = Db.Num(Convert.ToString(r.Cells["Prev"].Value));
                        r.Cells["Price"].Style.BackColor = Math.Abs(p - prevCost) > 1e-9 ? Color.FromArgb(255, 235, 170) : Color.White;
                        ShowPricing(r);
                    }
                }
                sub = Money.R(sub);
                double disc = Money.R(Db.Num(txtDiscount.Text));
                double net = Money.R(Math.Max(sub - disc, 0));
                // بيع لزبون مسمّى: الخانة الفارغة تعني "لم يُدخل بعد" (0)؛ غير ذلك تعني "مدفوع كامل"
                double paid = Money.R(string.IsNullOrWhiteSpace(txtPaid.Text) ? (NeedsPaid ? 0 : net) : Db.Num(txtPaid.Text));
                double rem = Money.R(Math.Max(net - paid, 0));
                // البيع بالليرة: الكسر يظهر إن وُجد (747.5)؛ المشتريات قد تكون بالدولار فتبقى بقرشين
                Func<double, string> f = v => sale ? Money.F(v) : v.ToString("N2");
                lblSub.Text = f(sub);
                lblNet.Text = f(net);
                lblRemain.Text = f(rem);
                lblRemain.ForeColor = Money.Pos(rem) ? Color.Firebrick : Color.DarkGreen;
                if (sale)
                {
                    // ما دُفع زيادة على الفاتورة يُعرض مخصوماً من الدين السابق (يُسأل عنه عند الحفظ)
                    double due = cachedPrev + rem - Math.Max(paid - net, 0);
                    lblPrev.Text = Money.F(cachedPrev);
                    lblDue.Text = Money.F(due);
                    lblDue.ForeColor = Money.Pos(due) ? Color.Firebrick : Color.DarkGreen;
                }
            }
            finally { busy = false; }
            Changed?.Invoke();
        }

        /// بيع لزبون مسمّى: المدفوع إلزامي. الزبون النقدي (اسم فارغ) يُعتبر مدفوعاً كاملاً.
        bool NeedsPaid => sale && cmbParty.Text.Trim() != "";

        void ClearForm(bool record = true)
        {
            if (record && grid.Rows.Count > 0) PushDraft("مسح الفاتورة", true);
            grid.Rows.Clear();
            txtDiscount.Clear();
            txtPaid.Clear();
            cmbParty.Text = "";
            if (!sale) { txtInvNo.Clear(); txtRate.Text = ProgramRate; }     // سعر الصرف المكتوب لتلك الفاتورة وحدها
            Recalc();
            Status("", false);
            txtBarcode.Focus();
        }

        // ---------------- الحفظ ----------------
        void DoSave(bool print, bool whatsapp = false)
        {
            if (!Save()) return;
            int id = lastId;
            // الطباعة الفورية: كل فاتورة بيع تُحفظ تُطبع إيصال 80mm مباشرة
            if (sale && InvoicePrinter.AutoPrint) { InvoicePrinter.PrintSaleReceipt(id, true); print = false; }
            // صورة الفاتورة للزبون على واتساب (تُنسخ ويُفتح واتساب)
            if (whatsapp && sale) WhatsApp.SendSale(this, id);
            if (editId > 0)
            {
                if (print && sale) InvoicePrinter.ShowSale(id, true);
                UI.Info(this, "تم تعديل" + (sale ? "فاتورة البيع" : "فاتورة المشتريات") + " رقم " + id + "." +
                              (sale && lastExtra > 0 ? "\nوسُجّل " + Money.F(lastExtra) + " ل.س دفعةً في حساب الزبون." :
                               sale && editExtraAmt > 0 ? "\nوحُذفت الدفعة الزائدة السابقة (" + Money.F(editExtraAmt) + " ل.س) المسجّلة مع هذه الفاتورة." : ""));
                allowClose = true;
                Close();
                return;
            }
            lastSavedId = id;
            Draft saved = TakeDraft();
            bool wasSale = sale;
            if (print && sale) InvoicePrinter.ShowSale(id, true);
            ClearForm(false);
            LoadParties();
            long extraPayId = lastExtraPayId;
            // بلا صلاحية "تعديل وإلغاء الفواتير": الفاتورة المحفوظة نهائية، ولا رجوع لمسودّاتها
            if (!Session.Can(Perm.EditInvoices)) undo.Clear();
            else undo.Push("حفظ الفاتورة رقم " + id, () =>
            {
                Db.CancelInvoice(wasSale, id);
                if (extraPayId > 0) Db.Exec("DELETE FROM Payments WHERE Id=@p0", extraPayId);
                RestoreDraft(saved, true);
            });
            string msg = "تم حفظ " + (sale ? "فاتورة البيع" : "فاتورة المشتريات") + " رقم " + id;
            if (sale && Money.Pos(lastRemaining)) msg += " — وأُضيف المتبقي " + Money.F(lastRemaining) + " ل.س إلى ديون الزبون (يظهر في: الديون ← فواتير الدين)";
            if (sale && lastExtra > 0) msg += " — وسُجّل " + Money.F(lastExtra) + " ل.س دفعةً في حساب الزبون";
            if (!sale && lastChanged > 0) msg += " — وتحدّث سعر الشراء وسعر البيع لـ " + lastChanged + " صنف في قائمة الأصناف";
            if (!sale && lastKeptUsd > 0) msg += " — وبقي " + lastKeptUsd + " صنف مسعّراً بالدولار";
            Status(msg, false);
        }

        /// <summary>رقم مكتوب بالليرة القديمة (14500) أو ناقص رقماً يخرّب مبالغ الفاتورة أو كلفة أصنافها: يُسأل عنه.</summary>
        bool RateLooksRight(double r)
        {
            if (Math.Abs(r / Db.Rate - 1) <= 0.2 || UI.Confirm(this, "سعر الصرف المكتوب في الفاتورة " + Money.F(r) + " بعيد عن سعر البرنامج " + Money.F(Db.Rate) + ".\nبه يُحوَّل بين الليرة والدولار في هذه الفاتورة. هل هو صحيح؟")) return true;
            txtRate.Focus(); txtRate.SelectAll();
            return false;
        }

        /// <summary>
        /// إدخال سريع سُجّل باركوده على صنف بعد إضافته إلى الفاتورة (وهي مفتوحة): يُحفظ سطراً عادياً لهذا الصنف.
        /// في تعديل فاتورة محفوظة يُربط سطرها القديم أولاً: الحفظ يعيد كميته لمخزون الصنف ثم ينقص الجديدة.
        /// </summary>
        void LinkRegistered(List<Line> lines)
        {
            foreach (var l in lines)
            {
                if (l.Kind != KindPending || !PendingProducts.Registered(l.Barcode, l.Price, out int id, out string name, out double pieces)) continue;
                if (editId > 0) PendingProducts.AutoLink(l.Barcode);
                l.Id = id; l.Kind = ""; l.Name = name + (l.Gift ? GiftSuffix : "");
                if (pieces > 1) { l.Qty *= pieces; l.Price = Money.Cost(l.Price / pieces); }      // باركود علبة: تُحفظ بالقطع
            }
        }

        bool Save()
        {
            var lines = new List<Line>();
            bool overStock = false;
            // سجل التعديلات: ما وافق عليه البائع في هذه الفاتورة (خصم، هدية، سعر صفر، تحت الكلفة، فوق حد الدين، فوق المخزون...)
            var approvals = new List<string>();
            var overNames = new List<string>();
            List<Audit.DocLine> editBefore = null;      // أسطر الفاتورة ورأسها قبل التعديل (لملخص "تعديل فاتورة")
            EditHead editHead = null;
            foreach (DataGridViewRow r in grid.Rows)
            {
                double q = Db.Num(Convert.ToString(r.Cells["Qty"].Value));
                double p = Db.Num(Convert.ToString(r.Cells["Price"].Value));
                if (q <= 0) { UI.Warn(this, "الكمية غير صحيحة للصنف: " + r.Cells["Name"].Value); return false; }
                string kind = KindOf(r);
                double stockNow = Db.Num(Convert.ToString(r.Cells["Stock"].Value));
                if (sale && kind == "" && q > stockNow)
                {
                    overStock = true;
                    // سجل التعديلات: فقط صنف مخزونه المسجّل موجب (مجرود فعلاً)؛ الصفر والسالب = مخزون غير متابَع، فلا معنى للموافقة عليه
                    if (stockNow > 0) overNames.Add(r.Cells["Name"].Value + " (" + Audit.Q(q) + " والمخزون " + Audit.Q(stockNow) + ")");
                }
                bool gift = sale && IsGift(r);
                // سطر العلبة يُحفظ بالقطع: الكمية × عدد القطع، والسعر ÷ عدد القطع
                double pcs = sale ? 1 : PiecesOf(r);
                string mode = sale ? "" : Convert.ToString(r.Cells["SellMode"].Value);
                double newMargin = mode == "m" ? Db.Num(Convert.ToString(r.Cells["MarginPct"].Value)) / 100.0 : 0;
                double newSell = mode == "s" ? Db.Num(Convert.ToString(r.Cells["Sell"].Value)) : 0;
                if (mode == "m" && newMargin <= 0) { UI.Warn(this, "نسبة الربح غير صحيحة للصنف: " + r.Cells["Name"].Value + "\n(اكتب رقماً أكبر من صفر، أو امسح الخانة)"); return false; }
                if (mode == "s" && newSell <= 0) { UI.Warn(this, "سعر المبيع غير صحيح للصنف: " + r.Cells["Name"].Value + "\n(اكتب سعراً أكبر من صفر، أو امسح الخانة)"); return false; }
                // سعر البيع مبلغ (لقرشين)، وكلفة قطعة المشتريات قد تكون 0.347083$ (لستة أرقام): Money
                lines.Add(new Line { Id = Convert.ToInt32(r.Cells["Id"].Value), Name = Convert.ToString(r.Cells["Name"].Value), Kind = kind, Qty = q * pcs,
                                     Price = gift ? 0 : (sale ? Money.R(p) : Money.Cost(p / pcs)),
                                     Barcode = Convert.ToString(r.Cells["Barcode"].Value) ?? "",
                                     Prev = Db.Num(Convert.ToString(r.Cells["Prev"].Value)) / pcs, Cost = Db.Num(Convert.ToString(r.Cells["Cost"].Value)), Gift = gift,
                                     Pack = sale ? "" : PackOf(r), Pieces = pcs, PackPrice = p,
                                     SellMode = mode, NewMargin = newMargin, NewSell = newSell,
                                     ListPrice = sale && IsOffer(r) ? Money.R(ListPriceOf(r)) : 0,
                                     OfferId = sale && IsOffer(r) ? (int)Db.Num(Convert.ToString(r.Cells["OfferId"].Value)) : 0 });
            }
            if (lines.Count == 0) { UI.Warn(this, "الفاتورة فارغة."); return false; }
            if (sale) LinkRegistered(lines);

            // صنف بسعر صفر (غالباً صنف جديد لم يُسعَّر بعد): يُمنع البيع، إلا لمن يملك صلاحية الخصم إن أكّد أنه مجاني
            if (sale)
            {
                var free = lines.FindAll(l => l.Price <= 0 && !l.Gift).ConvertAll(l => "• " + l.Name);   // الهدية مقصودة بلا سعر
                if (free.Count > 0)
                {
                    string list = string.Join("\n", free.GetRange(0, Math.Min(free.Count, 10)));
                    if (!Session.Can(Perm.Discount))
                    {
                        UI.Warn(this, "لا يمكن البيع بسعر صفر. هذه الأصناف بلا سعر:\n" + list +
                                      "\n\nاطلب من المدير تسعيرها من شاشة الأصناف، أو احذف السطر.");
                        return false;
                    }
                    if (!UI.Confirm(this, "هذه الأصناف سعرها صفر (غالباً لم تُسعَّر بعد):\n" + list +
                                          "\n\nهل تريد فعلاً بيعها مجاناً؟\n(اختر \"لا\" ثم اكتب السعر في عمود سعر البيع)"))
                        return false;
                    approvals.Add("بيع بسعر صفر: " + string.Join("، ", lines.FindAll(l => l.Price <= 0 && !l.Gift).ConvertAll(l => l.Name + " × " + Audit.Q(l.Qty))));
                }
                var gifts = lines.FindAll(l => l.Gift).ConvertAll(l => l.Name + " × " + Audit.Q(l.Qty));
                if (gifts.Count > 0) approvals.Add("هدية: " + string.Join("، ", gifts));
            }

            // كل مبالغ الفاتورة تُقرَّب لقرشين قبل أي مقارنة أو حفظ (0.05 كغ × 1830 = 91.5 لا 91.50000000000001)
            double sub = 0;
            foreach (var l in lines) sub += l.Qty * l.Price;
            sub = Money.R(sub);
            double disc = Money.R(Db.Num(txtDiscount.Text));
            double net = Money.R(Math.Max(sub - disc, 0));
            // فاتورة البيع لزبون مسمّى تحتاج المدفوع صراحةً (ولو 0 للبيع بالدين):
            // إن تُرك فارغاً تظهر نافذة لإدخاله فوراً، وبعد "موافق" يكمل الحفظ والطباعة كالمعتاد
            while (NeedsPaid && string.IsNullOrWhiteSpace(txtPaid.Text))
            {
                string s = Prompt.Ask("المبلغ المدفوع",
                    "صافي الفاتورة: " + Money.F(net) + " ل.س — كم دفع \"" + cmbParty.Text.Trim() + "\"؟\n(اكتب 0 إن كانت الفاتورة كلها دَيناً)");
                if (s == null) { txtPaid.Focus(); return false; }   // أُغلقت النافذة: لا حفظ
                if (!System.Text.RegularExpressions.Regex.IsMatch(s, "[0-9٠-٩۰-۹]"))
                {
                    if (s.Trim() != "") UI.Warn(this, "اكتب رقماً فقط.");
                    continue;
                }
                if (Money.TooBig(Db.Num(s))) { UI.Warn(this, Money.TooBigText(Db.Num(s))); continue; }
                txtPaid.Text = Db.Num(s).ToString("0.##", Inv);
            }
            double paid = Money.R(string.IsNullOrWhiteSpace(txtPaid.Text) ? net : Db.Num(txtPaid.Text));
            // المدفوع يُكتب باليد: رقم بطول باركود فيه غلط (يصير دفعة زائدة بمبلغ خيالي)
            if (Money.TooBig(paid) && !Money.TooBig(net)) { UI.Warn(this, "المدفوع: " + Money.TooBigText(paid)); txtPaid.Focus(); txtPaid.SelectAll(); return false; }
            string party = ResolveParty(cmbParty.Text.Trim());
            if (party == null) return false;
            lastExtra = 0; lastExtraPayId = 0;
            double extra = 0;
            if (Money.Pos(paid - net))
            {
                // الزبون دفع أكثر من الفاتورة: إمّا تسديد من دينه السابق، أو باقٍ رُدّ له نقداً
                // تعديل فاتورة بزائد لم يتغيّر عمّا سُجّل دفعةً سابقاً: يبقى دفعة بلا سؤال
                bool sameExtra = sale && editId > 0 && editExtraPayId > 0 && party == editPartyName && Money.Zero(paid - net - editExtraAmt);
                if (sameExtra) extra = Money.R(paid - net);
                else if (sale && party != "" &&
                    // الزائد يسدّد دينه السابق إن وُجد، وما فوقه يبقى رصيداً له عندنا
                    UI.Confirm(this, "المدفوع أكبر من صافي الفاتورة بـ " + Money.F(paid - net) + " ل.س.\n" +
                                     "هل يُسجَّل الزائد في حساب الزبون \"" + party + "\"؟\n(يسدّد دينه السابق إن وُجد، وما زاد يبقى رصيداً له عندنا)\n\n" +
                                     "(اختر \"لا\" إن كان الزائد قد رُدّ للزبون كباقٍ)"))
                {
                    extra = Money.R(paid - net);
                    approvals.Add("الزائد " + Audit.M(extra) + " ل.س سُجّل دفعةً في حساب الزبون");
                }
                paid = net;
            }
            else if (Money.Zero(paid - net)) paid = net;
            double rem = Money.R(Math.Max(net - paid, 0));

            if (Money.Pos(rem) && party == "")
            {
                UI.Warn(this, "المبلغ المتبقي (دين) يحتاج اسم " + (sale ? "الزبون" : "المورد") + ".");
                return false;
            }
            string cur = sale ? "SYP" : cmbCur.Text;
            double prate = 1;
            if (!sale && cur == "USD")
            {
                prate = Db.Num(txtRate.Text);
                if (prate <= 0) { UI.Warn(this, "اكتب سعر الصرف."); return false; }
                if (!RateLooksRight(prate)) return false;
            }
            // فاتورة بالليرة: مبالغها كلها بالليرة (prate = 1)، وusdRate لكلفة الأصناف المسعّرة بالدولار فقط
            double usdRate = 0;
            if (KeepUsd)
            {
                usdRate = Db.Num(txtRate.Text);
                bool any = false;
                foreach (DataGridViewRow r in grid.Rows) any |= Convert.ToString(r.Cells["PUsd"].Value) != "" && Db.Num(Convert.ToString(r.Cells["Price"].Value)) > 0;
                if (any && usdRate <= 0) { UI.Warn(this, "اكتب سعر الصرف: في الفاتورة أصناف مسعّرة بالدولار."); txtRate.Focus(); return false; }
                if (any && !RateLooksRight(usdRate)) return false;
            }
            // الرصيد السابق للزبون قبل هذه الفاتورة (يُحفظ ويُطبع في الفاتورة)
            double prevToStore = 0;
            if (sale && party != "")
            {
                if (editId > 0 && party == editPartyName) prevToStore = editPrevBal;
                else
                {
                    object cidp = Db.Scalar("SELECT Id FROM Customers WHERE Name=@p0", party);
                    if (cidp != null && !(cidp is DBNull)) prevToStore = Money.R(Db.CustomerBalance(Convert.ToInt32(cidp)));
                }
            }
            // تنبيه تجاوز حدّ الدين
            if (sale && Money.Pos(rem) && party != "")
            {
                double prevBal = prevToStore;
                double limit = Db.DebtLimit;
                if (prevBal + rem > limit &&
                    !UI.Confirm(this, "⚠ تنبيه: دين الزبون \"" + party + "\" سيصبح " + Money.F(prevBal + rem) + " ل.س وهو فوق الحد (" + Money.F(limit) + " ل.س).\nهل تريد المتابعة؟"))
                    return false;
                if (prevBal + rem > limit) approvals.Add("تجاوز حد الدين: يصبح دين الزبون " + Audit.M(prevBal + rem) + " ل.س والحد " + Audit.M(limit));
            }
            // يُطفأ من الإعدادات أثناء البيع قبل الجرد، ويُعاد تشغيله بعده
            if (overStock && Db.Get("stock_warning", "1") == "1" && !UI.Confirm(this, "بعض الكميات أكبر من المخزون المسجّل. هل تريد المتابعة؟")) return false;
            if (overNames.Count > 0) approvals.Add("كميات أكبر من المخزون المسجّل: " + string.Join("، ", overNames));
            if (sale && disc > 0) approvals.Add("خصم " + Audit.M(disc) + " ل.س من " + Audit.M(sub));

            string now = Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv);
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    // سجل التعديلات: تغيّر المخزون هنا نتيجة الفاتورة فلا يُسجَّل؛ تغيّر الأسعار والدفعات وأسطر الفاتورة القديمة يُسجَّل باسمها
                    string kind = sale ? "فاتورة بيع " : "فاتورة مشتريات ";
                    var tag = Audit.Tag(c, tx, editId > 0 ? "تعديل " + kind + editId : kind + "جديدة", true);
                    int partyId = party == "" ? 0 : GetOrCreateParty(c, tx, party);
                    object pid = partyId == 0 ? (object)null : partyId;
                    double rate = Db.Rate;

                    if (sale)
                    {
                        long saleId;
                        var oldCosts = new Dictionary<int, double>();
                        if (editId > 0)
                        {
                            ReadBefore(c, tx, out editBefore, out editHead);
                            // إرجاع أثر الفاتورة القديمة ثم كتابتها من جديد بنفس الرقم
                            var oldItems = new List<double[]>();
                            using (var cmdOld = Db.Cmd(c, "SELECT ProductId, Qty, UnitCost FROM SaleItems WHERE SaleId=@p0", new object[] { editId }, tx))
                            using (var rdOld = cmdOld.ExecuteReader())
                            {
                                while (rdOld.Read()) oldItems.Add(new[] { Db.D(rdOld[0]), Db.D(rdOld[1]), Db.D(rdOld[2]) });
                            }
                            foreach (var oi in oldItems)
                            {
                                Db.ExecTx(c, tx, "UPDATE Products SET Stock=IFNULL(Stock,0)+@p0 WHERE Id=@p1", oi[1], (int)oi[0]);
                                oldCosts[(int)oi[0]] = oi[2];
                            }
                            Audit.DeleteDocLines(c, tx, "SaleItems", "SaleId", editId);   // الفرق يُكتب بسطر «تعديل فاتورة بيع» أدناه
                            Db.ExecTx(c, tx, "UPDATE Sales SET CustomerId=@p0, Total=@p1, Discount=@p2, Net=@p3, Paid=@p4, Remaining=@p5, PrevBalance=@p6 WHERE Id=@p7",
                                pid, sub, disc, net, paid, rem, prevToStore, editId);
                            saleId = editId;
                        }
                        else
                        {
                            Db.ExecTx(c, tx, "INSERT INTO Sales(Date,CustomerId,Total,Discount,Net,Paid,Remaining,PrevBalance) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7)",
                                now, pid, sub, disc, net, paid, rem, prevToStore);
                            saleId = Db.LastId(c, tx);
                            tag.Rename(kind + saleId);
                        }
                        foreach (var l in lines)
                        {
                            double cost = 0;
                            if (l.Kind == KindFree || l.Kind == KindPending) cost = l.Cost;   // الإدخال السريع: 0 حتى يُكمَل الصنف
                            else if (l.Kind == KindOpen)
                            {
                                // مبلغ يُحدَّد عند البيع: الكلفة = المبلغ ÷ (1 + نسبة الربح من شاشة الأصناف)
                                double m = Db.D(Db.ScalarTx(c, tx, "SELECT IFNULL(Margin,-1) FROM Products WHERE Id=@p0", l.Id));
                                cost = m >= 0 ? Math.Round(l.Price / (1 + m), 2) : 0;
                            }
                            else if (!oldCosts.TryGetValue(l.Id, out cost))
                            {
                                cost = 0;
                                using (var cmd = Db.Cmd(c, "SELECT CostPrice,CostCurrency FROM Products WHERE Id=@p0", new object[] { l.Id }, tx))
                                using (var rd = cmd.ExecuteReader())
                                {
                                    if (rd.Read())
                                    {
                                        cost = Db.D(rd[0]);
                                        if (Convert.ToString(rd[1]) == "USD") cost *= rate;
                                    }
                                }
                            }
                            if (l.Kind == "" && !l.Gift && cost > 0 && l.Price > 0 && l.Price < cost - 0.01)
                                approvals.Add("بيع بأقل من الكلفة: " + l.Name + " بسعر " + Audit.M(l.Price) + " والكلفة " + Audit.M(cost));
                            Db.ExecTx(c, tx, "INSERT INTO SaleItems(SaleId,ProductId,Name,Qty,UnitPrice,UnitCost,Gift,Barcode,ListPrice,OfferId) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9)",
                                saleId, l.Id, l.Name, l.Qty, l.Price, Money.Cost(cost), l.Gift ? 1 : 0, l.Barcode != "" ? l.Barcode : null,
                                l.OfferId > 0 ? (object)l.ListPrice : null, l.OfferId > 0 ? (object)l.OfferId : null);
                            Db.ExecTx(c, tx, "UPDATE Products SET Stock=IFNULL(Stock,0)-@p0 WHERE Id=@p1", l.Qty, l.Id);
                        }
                        if (editId > 0 && editExtraPayId > 0)
                        {
                            // الدفعة الزائدة القديمة تُعدَّل بالمبلغ الجديد (بتاريخها الأصلي)، أو تُحذف إن لم يبقَ زائد
                            if (extra > 0 && partyId != 0)
                            {
                                Db.ExecTx(c, tx, "UPDATE Payments SET Amount=@p0, PartyId=@p1 WHERE Id=@p2", extra, partyId, editExtraPayId);
                                lastExtraPayId = editExtraPayId;
                                lastExtra = extra;
                            }
                            else Db.ExecTx(c, tx, "DELETE FROM Payments WHERE Id=@p0", editExtraPayId);
                        }
                        else if (extra > 0 && partyId != 0)
                        {
                            // في التعديل تأخذ الدفعة تاريخ الفاتورة لتبقى بجانبها في كشف الحساب
                            object payDate = editId > 0 ? Db.ScalarTx(c, tx, "SELECT Date FROM Sales WHERE Id=@p0", editId) : now;
                            Db.ExecTx(c, tx, "INSERT INTO Payments(Date,PartyType,PartyId,Amount,Note,Currency,Rate) VALUES(@p0,'C',@p1,@p2,@p3,'SYP',1)",
                                payDate ?? now, partyId, extra, ExtraNote(saleId));
                            lastExtraPayId = Db.LastId(c, tx);
                            lastExtra = extra;
                        }
                        if (editId > 0)
                        {
                            var d = Audit.DiffLines(editBefore, lines.ConvertAll(l => DocLineOf(l)));
                            Audit.DiffField(d, "الزبون", editHead.Party, party);
                            Audit.DiffMoney(d, "الخصم", editHead.Discount, disc);
                            Audit.DiffMoney(d, "الصافي", editHead.Net, net);
                            Audit.DiffMoney(d, "المدفوع", editHead.Paid, paid + extra);
                            Audit.EventTx(c, tx, "تعديل فاتورة بيع " + editId, d.Count == 0 ? "حُفظت دون تغيير" : string.Join("؛ ", d), "Sales", editId, party);
                        }
                        if (approvals.Count > 0)
                            Audit.EventTx(c, tx, "موافقات على فاتورة بيع " + saleId, string.Join("؛ ", approvals), "Sales", saleId, party);
                        lastId = (int)saleId;
                    }
                    else
                    {
                        long purId;
                        if (editId > 0)
                        {
                            ReadBefore(c, tx, out editBefore, out editHead);
                            var oldItems = new List<double[]>();
                            using (var cmdOld = Db.Cmd(c, "SELECT ProductId, Qty FROM PurchaseItems WHERE PurchaseId=@p0", new object[] { editId }, tx))
                            using (var rdOld = cmdOld.ExecuteReader())
                            {
                                while (rdOld.Read()) oldItems.Add(new[] { Db.D(rdOld[0]), Db.D(rdOld[1]) });
                            }
                            foreach (var oi in oldItems)
                                Db.ExecTx(c, tx, "UPDATE Products SET Stock=IFNULL(Stock,0)-@p0 WHERE Id=@p1", oi[1], (int)oi[0]);
                            Audit.DeleteDocLines(c, tx, "PurchaseItems", "PurchaseId", editId);   // الفرق يُكتب بسطر «تعديل فاتورة مشتريات»
                            Db.ExecTx(c, tx, "UPDATE Purchases SET SupplierId=@p0, InvoiceNo=@p1, Currency=@p2, Rate=@p3, Total=@p4, Discount=@p5, Net=@p6, Paid=@p7, Remaining=@p8, NetSYP=@p9, PaidSYP=@p10, RemainingSYP=@p11, UsdRate=@p13 WHERE Id=@p12",
                                pid, txtInvNo.Text.Trim(), cur, prate, sub, disc, net, paid, rem, Money.R(net * prate), Money.R(paid * prate), Money.R(rem * prate), editId, usdRate > 0 ? (object)usdRate : null);
                            purId = editId;
                        }
                        else
                        {
                            Db.ExecTx(c, tx, "INSERT INTO Purchases(Date,SupplierId,InvoiceNo,Currency,Rate,Total,Discount,Net,Paid,Remaining,NetSYP,PaidSYP,RemainingSYP,UsdRate) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11,@p12,@p13)",
                                now, pid, txtInvNo.Text.Trim(), cur, prate, sub, disc, net, paid, rem, Money.R(net * prate), Money.R(paid * prate), Money.R(rem * prate), usdRate > 0 ? (object)usdRate : null);
                            purId = Db.LastId(c, tx);
                            tag.Rename(kind + purId);
                        }
                        lastKeptUsd = 0;
                        foreach (var l in lines)
                        {
                            // عملة الصنف وكلفته بعد الشراء: عملة الفاتورة، إلا المسعّر بالدولار في فاتورة بالليرة (سطر الفاتورة نفسه يبقى بالليرة)
                            string itemCur = cur; double itemCost = l.Price;
                            if (usdRate > 0 && l.Price > 0)
                            {
                                double old = Db.D(Db.ScalarTx(c, tx, "SELECT CostPrice FROM Products WHERE Id=@p0 AND CostCurrency='USD'", l.Id));
                                if (old > 0) { itemCur = "USD"; itemCost = UsdCost(l.Price, old, usdRate); lastKeptUsd++; }
                            }
                            Db.ExecTx(c, tx, "INSERT INTO PurchaseItems(PurchaseId,ProductId,Qty,UnitCost,PackBarcode,PackPieces) VALUES(@p0,@p1,@p2,@p3,@p4,@p5)",
                                purId, l.Id, l.Qty, l.Price, l.Pack == "" ? null : l.Pack, l.Pack == "" ? null : (object)l.Pieces);
                            if (l.Pack != "" && l.PackPrice > 0)
                            {
                                // آخر سعر للعلبة يُحفظ بعملة رابطها (يظهر عند مسحها في المرة القادمة)
                                string linkCur = Convert.ToString(Db.ScalarTx(c, tx, "SELECT Currency FROM PackBarcodes WHERE Barcode=@p0", l.Pack));
                                double back = linkCur == cur || linkCur == "" ? l.PackPrice : (cur == "SYP" ? l.PackPrice / rate : l.PackPrice * prate);
                                if (itemCur != cur) { linkCur = itemCur; back = itemCost * l.Pieces; }     // الصنف بقي بالدولار: وعلبته كذلك
                                Db.ExecTx(c, tx, "UPDATE PackBarcodes SET PackCost=@p0, Currency=@p1 WHERE Barcode=@p2", Money.Cost(back), linkCur == "" ? cur : linkCur, l.Pack);
                            }
                            // نسبة ربح جديدة (من عمود النسبة أو تنبيه السعر): تُكتب قبل التحديث التالي فيُحسب سعر المبيع منها
                            if (l.SellMode == "m")
                                Db.ExecTx(c, tx, "UPDATE Products SET Margin=@p0 WHERE Id=@p1", l.NewMargin, l.Id);
                            // صنف بلا سعر بيع ونسبته -1 (لم يُسعَّر بعد) يُسعَّر بالنسبة الافتراضية 15% (@p5).
                            // في SQLite كل التعابير تقرأ القيم القديمة للصف، فشرط "غير مسعّر" يُحسب قبل التحديث.
                            Db.ExecTx(c, tx, "UPDATE Products SET Stock=IFNULL(Stock,0)+@p0, CostPrice=CASE WHEN @p1>0 THEN @p1 ELSE CostPrice END, CostCurrency=CASE WHEN @p1>0 THEN @p2 ELSE CostCurrency END, " +
                                "SellPrice=CASE WHEN @p1>0 AND IFNULL(Margin,-1)>=0 THEN ROUND(@p1*(1+Margin)*(CASE WHEN @p2='USD' THEN @p4 ELSE 1 END)/5.0)*5 " +
                                "WHEN @p1>0 AND IFNULL(SellPrice,0)<=0 THEN ROUND(@p1*(1+@p5)*(CASE WHEN @p2='USD' THEN @p4 ELSE 1 END)/5.0)*5 ELSE SellPrice END, " +
                                "Margin=CASE WHEN @p1>0 AND IFNULL(Margin,-1)<0 AND IFNULL(SellPrice,0)<=0 THEN @p5 ELSE Margin END WHERE Id=@p3",
                                l.Qty, itemCost, itemCur, l.Id, rate, ProductsForm.DefaultProfitMargin);
                            // سطر بلا سعر شراء: النسبة الجديدة تُطبَّق على سعر الشراء المسجّل للصنف
                            if (l.SellMode == "m" && l.Price <= 0)
                                Db.ExecTx(c, tx, "UPDATE Products SET SellPrice=ROUND(CostPrice*(1+Margin)*(CASE WHEN CostCurrency='USD' THEN @p0 ELSE 1 END)/5.0)*5 WHERE Id=@p1 AND IFNULL(CostPrice,0)>0", rate, l.Id);
                            // سعر مبيع ثابت كُتب في الفاتورة (للقطعة الواحدة)
                            if (l.SellMode == "s")
                                Db.ExecTx(c, tx, "UPDATE Products SET Margin=-1, SellPrice=@p0 WHERE Id=@p1", l.NewSell, l.Id);
                        }
                        if (editId > 0)
                        {
                            var d = Audit.DiffLines(editBefore, lines.ConvertAll(l => DocLineOf(l)));
                            Audit.DiffField(d, "المورد", editHead.Party, party);
                            Audit.DiffField(d, "رقم فاتورة المورد", editHead.InvNo, txtInvNo.Text.Trim());
                            Audit.DiffField(d, "العملة", editHead.Cur, cur);
                            if (cur == "USD" || editHead.Cur == "USD") Audit.DiffMoney(d, "سعر الصرف", editHead.Rate, prate);
                            if (usdRate > 0 && editHead.UsdRate > 0) Audit.DiffMoney(d, "سعر صرف الأصناف المسعّرة بالدولار", editHead.UsdRate, usdRate);
                            Audit.DiffMoney(d, "الخصم", editHead.Discount, disc);
                            Audit.DiffMoney(d, "الصافي", editHead.Net, net);
                            Audit.DiffMoney(d, "المدفوع", editHead.Paid, paid);
                            Audit.EventTx(c, tx, "تعديل فاتورة مشتريات " + editId, d.Count == 0 ? "حُفظت دون تغيير" : string.Join("؛ ", d), "Purchases", editId, party);
                        }
                        lastId = (int)purId;
                    }
                    tag.Close();
                    tx.Commit();
                    lastRemaining = sale ? rem : 0;
                    lastChanged = 0;
                    if (!sale) foreach (var l in lines) if ((l.Price > 0 && Math.Abs(l.Price - l.Prev) > 1e-9) || l.SellMode != "") lastChanged++;
                    // أي بيع جديد يُعيد الدين إلى الجاري ويُخرج الزبون من الأرشيف؛ تعديل فاتورة قديمة لنفس الزبون لا يُخرجه من الأرشيف
                    if (sale && partyId != 0)
                    {
                        if (editId > 0 && party == editPartyName) Db.Unfreeze(partyId);
                        else Db.Touch(partyId);
                    }
                    if (!sale) PendingProducts.AutoLink();      // بيع سريع رُبط قبل أن يُعرف سعر الشراء: يأخذ كلفته الآن
                    return true;
                }
                catch (Exception ex)
                {
                    tx.Rollback();
                    UI.Warn(this, "تعذّر الحفظ: " + ex.Message);
                    return false;
                }
            }
        }

        // ---------------- سجل التعديلات: الفاتورة قبل التعديل ----------------
        sealed class EditHead { public string Party = "", InvNo = "", Cur = ""; public double Discount, Net, Paid, Rate, UsdRate; }

        /// <summary>مفتاح السطر: الصنف نفسه يُجمع (والهدية منفصلة)، والبند غير المسجّل باسمه.</summary>
        static Audit.DocLine DocLine(long productId, string name, double qty, double price, bool gift)
        {
            return new Audit.DocLine { Key = productId > 0 ? "P" + productId + (gift ? "G" : "") : "N" + name, Name = name, Qty = qty, Price = price };
        }

        Audit.DocLine DocLineOf(Line l) { return DocLine(l.Id, l.Name, l.Qty, l.Price, sale && l.Gift); }

        /// <summary>يقرأ الفاتورة المحفوظة (داخل معاملة الحفظ، قبل حذف أسطرها). المدفوع في البيع يشمل الدفعة الزائدة المسجّلة معها.</summary>
        void ReadBefore(SQLiteConnection c, SQLiteTransaction tx, out List<Audit.DocLine> before, out EditHead head)
        {
            before = new List<Audit.DocLine>();
            head = new EditHead();
            string qi = sale
                ? "SELECT IFNULL(ProductId,0), Name, Qty, UnitPrice, IFNULL(Gift,0) FROM SaleItems WHERE SaleId=@p0 ORDER BY Id"
                : "SELECT IFNULL(pi.ProductId,0), IFNULL(pr.Name,'صنف ' || pi.ProductId), pi.Qty, pi.UnitCost, 0 FROM PurchaseItems pi LEFT JOIN Products pr ON pr.Id=pi.ProductId WHERE pi.PurchaseId=@p0 ORDER BY pi.Id";
            using (var cmd = Db.Cmd(c, qi, new object[] { editId }, tx))
            using (var rd = cmd.ExecuteReader())
                while (rd.Read()) before.Add(DocLine(Convert.ToInt64(rd[0]), Convert.ToString(rd[1]), Db.D(rd[2]), Db.D(rd[3]), Db.D(rd[4]) == 1));
            string qh = sale
                ? "SELECT IFNULL(c.Name,''), s.Discount, s.Net, s.Paid, '', '', 1, 0 FROM Sales s LEFT JOIN Customers c ON c.Id=s.CustomerId WHERE s.Id=@p0"
                : "SELECT IFNULL(s.Name,''), p.Discount, p.Net, p.Paid, IFNULL(p.InvoiceNo,''), IFNULL(p.Currency,'SYP'), IFNULL(p.Rate,1), IFNULL(p.UsdRate,0) FROM Purchases p LEFT JOIN Suppliers s ON s.Id=p.SupplierId WHERE p.Id=@p0";
            using (var cmd = Db.Cmd(c, qh, new object[] { editId }, tx))
            using (var rd = cmd.ExecuteReader())
                if (rd.Read())
                {
                    head.Party = Convert.ToString(rd[0]); head.Discount = Db.D(rd[1]); head.Net = Db.D(rd[2]); head.Paid = Db.D(rd[3]);
                    head.InvNo = Convert.ToString(rd[4]); head.Cur = Convert.ToString(rd[5]); head.Rate = Db.D(rd[6]); head.UsdRate = Db.D(rd[7]);
                }
            if (sale && editExtraPayId > 0)
                head.Paid += Db.D(Db.ScalarTx(c, tx, "SELECT IFNULL(Amount,0) FROM Payments WHERE Id=@p0", editExtraPayId));
        }

        int GetOrCreateParty(SQLiteConnection c, SQLiteTransaction tx, string name)
        {
            string table = sale ? "Customers" : "Suppliers";
            var o = Db.ScalarTx(c, tx, "SELECT Id FROM " + table + " WHERE Name=@p0", name);
            if (o != null && !(o is DBNull)) return Convert.ToInt32(o);
            Db.ExecTx(c, tx, "INSERT INTO " + table + "(Name) VALUES(@p0)", name);
            return (int)Db.LastId(c, tx);
        }
    }
}
