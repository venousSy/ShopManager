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
    /// اختصارات فاتورة البيع: مفتاح (مثل Alt+1) يضيف صنفاً محدداً بضغطة واحدة.
    /// الاختصار مربوط برقم الصنف لا باسمه (تغيير الاسم لا يكسره). أكثر من صنف = أحجام:
    /// تُفتح نافذة اختيار والأول هو الافتراضي (Enter أو نفس الاختصار مرة ثانية).
    /// التخزين في Settings.quick_keys، سطر لكل اختصار: رقم_المفتاح|الاسم على الزر|رقم,رقم,...
    /// </summary>
    public class QuickKey
    {
        public Keys Key;
        public string Label = "";
        public List<int> Ids = new List<int>();
    }

    public static class QuickKeys
    {
        const string SettingKey = "quick_keys";
        static List<QuickKey> cache;
        /// <summary>يُطلق بعد حفظ الاختصارات، فتعيد الفواتير المفتوحة بناء أزرارها.</summary>
        public static event Action Changed;

        public static List<QuickKey> All
        {
            get
            {
                if (cache == null) cache = Parse(Db.Get(SettingKey, ""));
                return cache;
            }
        }

        public static QuickKey Find(Keys k)
        {
            if (k == Keys.None) return null;
            foreach (var q in All) if (q.Key == k) return q;
            return null;
        }

        public static void Save(List<QuickKey> list)
        {
            var lines = list.Where(q => q.Key != Keys.None && q.Ids.Count > 0).Select(q =>
                ((int)q.Key).ToString(CultureInfo.InvariantCulture) + "|" + (q.Label ?? "").Replace("|", " ").Replace("\n", " ").Trim() + "|" +
                string.Join(",", q.Ids.Select(i => i.ToString(CultureInfo.InvariantCulture))));
            Db.Set(SettingKey, string.Join("\n", lines));
            cache = null;
            Changed?.Invoke();
        }

        static List<QuickKey> Parse(string s)
        {
            var list = new List<QuickKey>();
            foreach (var line in (s ?? "").Split('\n'))
            {
                var parts = line.Split('|');
                if (parts.Length < 3) continue;
                int k;
                if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out k)) continue;
                var q = new QuickKey { Key = (Keys)k, Label = parts[1].Trim() };
                foreach (var id in parts[2].Split(','))
                {
                    int v;
                    if (int.TryParse(id.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v > 0 && !q.Ids.Contains(v)) q.Ids.Add(v);
                }
                if (q.Ids.Count > 0) list.Add(q);
            }
            return list;
        }

        /// <summary>نص الاختصار للعرض: Alt+1، Ctrl+Shift+F، F7...</summary>
        public static string Format(Keys k)
        {
            if (k == Keys.None) return "";
            var parts = new List<string>();
            if ((k & Keys.Control) != 0) parts.Add("Ctrl");
            if ((k & Keys.Alt) != 0) parts.Add("Alt");
            if ((k & Keys.Shift) != 0) parts.Add("Shift");
            Keys code = k & Keys.KeyCode;
            string name;
            if (code >= Keys.D0 && code <= Keys.D9) name = ((int)(code - Keys.D0)).ToString(CultureInfo.InvariantCulture);
            else if (code >= Keys.NumPad0 && code <= Keys.NumPad9) name = "Num" + (int)(code - Keys.NumPad0);
            else name = code.ToString();
            parts.Add(name);
            return string.Join("+", parts);
        }

        static bool IsModifierOnly(Keys code)
        {
            return code == Keys.ControlKey || code == Keys.ShiftKey || code == Keys.Menu || code == Keys.LControlKey || code == Keys.RControlKey ||
                   code == Keys.LShiftKey || code == Keys.RShiftKey || code == Keys.LMenu || code == Keys.RMenu || code == Keys.LWin || code == Keys.RWin || code == Keys.None;
        }

        /// <summary>سبب رفض الاختصار (مستعمل في البرنامج أو يمنع الكتابة)، أو null إن كان مقبولاً.</summary>
        public static string Reserved(Keys k)
        {
            Keys code = k & Keys.KeyCode;
            bool ctrl = (k & Keys.Control) != 0, alt = (k & Keys.Alt) != 0;
            if (IsModifierOnly(code)) return "اضغط مفتاحاً مع Ctrl أو Alt، أو مفتاح F.";
            bool fKey = code >= Keys.F1 && code <= Keys.F24;
            if (!ctrl && !alt && !fKey) return "مفتاح بلا Ctrl أو Alt يُكتب في خانة الباركود. أضف Ctrl أو Alt، أو اختر مفتاح F.";
            if (k == Keys.F2 || k == Keys.F3 || k == Keys.F4 || k == Keys.F5 || k == Keys.F6 || k == Keys.F9)
                return Format(k) + " مستعمل في الفاتورة (حفظ، بحث، بند غير مسجّل، جديد، هدية، طباعة).";
            if (k == Keys.F1) return "F1 مفتاح المساعدة في ويندوز.";
            if (k == Keys.F10) return "F10 يفتح القوائم في ويندوز.";
            if (k == (Keys.Alt | Keys.F4)) return "Alt+F4 يغلق النافذة.";
            if (ctrl && !alt && (code == Keys.Z || code == Keys.T || code == Keys.W || code == Keys.C || code == Keys.V || code == Keys.X))
                return Format(k) + " مستعمل (تراجع، فاتورة جديدة، إغلاق فاتورة، نسخ، لصق، قص).";
            if (code == Keys.Enter || code == Keys.Escape || code == Keys.Tab || code == Keys.Delete || code == Keys.Back || code == Keys.Space)
                return "هذا المفتاح مستعمل في التنقل والكتابة.";
            return null;
        }

        /// <summary>
        /// أول تشغيل: يُنشئ حجمَي العرق البلدي (نص 350، لتر 700) بجانب «بلدي ربع» إن لم يوجدا،
        /// ويضع الاختصارات الافتراضية Alt+1 رصيد، Alt+2 بذر، Alt+3 عرق بلدي. يعمل مرة واحدة (حين لا يوجد المفتاح في الإعدادات).
        /// </summary>
        public static void Seed()
        {
            if (Db.Scalar("SELECT 1 FROM Settings WHERE K=@p0", SettingKey) != null) return;
            var list = new List<QuickKey>();
            Func<string, int> idOf = sql => { var o = Db.Scalar(sql); return o == null || o is DBNull ? 0 : Convert.ToInt32(o); };

            int credit = idOf("SELECT Id FROM Products WHERE Name='رصيد / وحدات' ORDER BY Id LIMIT 1");
            if (credit > 0) list.Add(new QuickKey { Key = Keys.Alt | Keys.D1, Label = "رصيد", Ids = { credit } });

            int seeds = idOf("SELECT Id FROM Products WHERE IFNULL(OpenPrice,0)=1 AND Name IN ('موالح','بذر') ORDER BY Id LIMIT 1");
            if (seeds == 0) seeds = idOf("SELECT Id FROM Products WHERE Name='بزورات' ORDER BY Id LIMIT 1");
            if (seeds > 0) list.Add(new QuickKey { Key = Keys.Alt | Keys.D2, Label = "بذر", Ids = { seeds } });

            int quarter = idOf("SELECT Id FROM Products WHERE Name='بلدي ربع' ORDER BY Id LIMIT 1");
            if (quarter > 0)
            {
                var arak = new QuickKey { Key = Keys.Alt | Keys.D3, Label = "عرق بلدي", Ids = { quarter } };
                foreach (var size in new[] { new { Name = "بلدي نص", Sell = 350.0, Cost = 300.0 }, new { Name = "بلدي لتر", Sell = 700.0, Cost = 600.0 } })
                {
                    int id = idOf("SELECT Id FROM Products WHERE Name='" + size.Name + "' ORDER BY Id LIMIT 1");
                    if (id == 0)
                    {
                        // نفس تصنيف الربعية، سعر ثابت (Margin -1)، والكلفة بنسبة كلفة الربعية (150 للربع)
                        Db.Exec("INSERT INTO Products(Name,Category,CostPrice,CostCurrency,SellPrice,Stock,MinStock,Margin) " +
                                "SELECT @p0, Category, @p1, 'SYP', @p2, 0, 0, -1 FROM Products WHERE Id=@p3", size.Name, size.Cost, size.Sell, quarter);
                        id = idOf("SELECT Id FROM Products WHERE Name='" + size.Name + "' ORDER BY Id DESC LIMIT 1");
                    }
                    if (id > 0) arak.Ids.Add(id);
                }
                list.Add(arak);
            }
            // يُحفظ حتى لو كانت القائمة فارغة: لا يُعاد الإنشاء بعد أن يحذف المستخدم اختصاراته
            Save(list);
        }
    }

    /// <summary>خانة تلتقط الاختصار المضغوط (Ctrl/Alt/Shift + مفتاح). Backspace يمسحه.</summary>
    public class KeyCaptureBox : TextBox
    {
        Keys value;
        public event Action ValueChanged;
        public Keys Value { get { return value; } set { this.value = value; Text = QuickKeys.Format(value); ValueChanged?.Invoke(); } }

        public KeyCaptureBox()
        {
            ReadOnly = true;
            BackColor = Color.White;
            TextAlign = HorizontalAlignment.Center;
            Font = new Font("Segoe UI", 13, FontStyle.Bold);
            ShortcutsEnabled = false;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys code = keyData & Keys.KeyCode;
            if (keyData == Keys.Tab || keyData == (Keys.Shift | Keys.Tab) || keyData == Keys.Escape || keyData == Keys.Enter) return base.ProcessCmdKey(ref msg, keyData);
            if (keyData == Keys.Back) { Value = Keys.None; return true; }
            if (code == Keys.ControlKey || code == Keys.ShiftKey || code == Keys.Menu) return true;
            Value = keyData;
            return true;
        }
    }

    /// <summary>نافذة اختيار الحجم لاختصار فيه أكثر من صنف. الأول افتراضي؛ الأرقام 1..9 تختار مباشرة.</summary>
    public class QuickPickDialog : Form
    {
        public int SelectedId;
        readonly Keys repeatKey;
        readonly List<Button> buttons = new List<Button>();

        public QuickPickDialog(QuickKey q, DataTable products)
        {
            UI.Rtl(this);
            Text = q.Label == "" ? "اختر" : q.Label;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            KeyPreview = true;
            repeatKey = q.Key;

            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14), AutoSize = true };
            flow.Controls.Add(new Label { Text = "اختر الحجم (Enter = الأول، أو اضغط رقمه):", AutoSize = true, Font = new Font("Segoe UI", 11), Margin = new Padding(3, 0, 3, 8) });
            int n = 0;
            foreach (int id in q.Ids)
            {
                DataRow p = products.Rows.Cast<DataRow>().FirstOrDefault(r => Convert.ToInt32(r["Id"]) == id);
                if (p == null) continue;
                n++;
                double price = Db.D(p["SellPrice"]);
                var offer = Offers.PriceFor(id);      // عرض فعّال: سعره هو ما سيُضاف للفاتورة
                if (offer != null) price = offer.Price;
                var b = new Button
                {
                    Text = n + "   " + p["Name"] + (price > 0 ? "   —   " + price.ToString(Money.Format) + " ل.س" + (offer != null ? " (عرض)" : "") : "") + (n == 1 ? "   (افتراضي)" : ""),
                    Width = 380, Height = 52, Font = new Font("Segoe UI", 14, n == 1 ? FontStyle.Bold : FontStyle.Regular),
                    TextAlign = ContentAlignment.MiddleRight, Tag = id, Margin = new Padding(3, 3, 3, 5),
                    BackColor = n == 1 ? Color.FromArgb(220, 240, 255) : SystemColors.Control
                };
                b.Click += (a, e) => Pick((int)((Button)a).Tag);
                buttons.Add(b);
                flow.Controls.Add(b);
            }
            Controls.Add(flow);
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            if (buttons.Count > 0) AcceptButton = buttons[0];
            Shown += (a, e) => { if (buttons.Count > 0) buttons[0].Focus(); };
        }

        void Pick(int id) { SelectedId = id; DialogResult = DialogResult.OK; Close(); }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); return true; }
            if (keyData == repeatKey && buttons.Count > 0) { Pick((int)buttons[0].Tag); return true; }
            Keys code = keyData & Keys.KeyCode;
            int idx = -1;
            if ((keyData & (Keys.Control | Keys.Alt)) == 0)
            {
                if (code >= Keys.D1 && code <= Keys.D9) idx = code - Keys.D1;
                else if (code >= Keys.NumPad1 && code <= Keys.NumPad9) idx = code - Keys.NumPad1;
            }
            if (idx >= 0 && idx < buttons.Count) { Pick((int)buttons[idx].Tag); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    /// <summary>تعديل الاختصارات: المفتاح، الاسم على الزر، والأصناف (الأول افتراضي).</summary>
    public class QuickKeysForm : Form
    {
        readonly List<QuickKey> items;
        readonly ListBox lstKeys = new ListBox();
        readonly KeyCaptureBox keyBox = new KeyCaptureBox();
        readonly TextBox txtLabel = new TextBox();
        readonly ListBox lstProducts = new ListBox();
        readonly Label lblHint = new Label();
        readonly Panel detail = new Panel();
        bool loading;

        class ProdItem { public int Id; public string Name; public override string ToString() { return Name; } }

        public QuickKeysForm()
        {
            UI.Rtl(this);
            Text = "اختصارات فاتورة البيع";
            Width = 820; Height = 520;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            items = QuickKeys.All.Select(q => new QuickKey { Key = q.Key, Label = q.Label, Ids = new List<int>(q.Ids) }).ToList();

            var big = new Font("Segoe UI", 12);
            // يمين: قائمة الاختصارات
            var right = new Panel { Dock = DockStyle.Right, Width = 270, Padding = new Padding(10) };
            lstKeys.Dock = DockStyle.Fill; lstKeys.Font = big; lstKeys.IntegralHeight = false;
            var rightBtns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, WrapContents = false };
            var btnAdd = new Button { Text = "اختصار جديد", AutoSize = true };
            var btnDel = new Button { Text = "حذف الاختصار", AutoSize = true };
            rightBtns.Controls.Add(btnAdd); rightBtns.Controls.Add(btnDel);
            right.Controls.Add(lstKeys); right.Controls.Add(rightBtns);

            // يسار: تفاصيل الاختصار المختار
            detail.Dock = DockStyle.Fill; detail.Padding = new Padding(10);
            var tl = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            keyBox.Dock = DockStyle.Fill; txtLabel.Dock = DockStyle.Fill; txtLabel.Font = big;
            tl.Controls.Add(new Label { Text = "الاختصار:", AutoSize = true, Font = big, Margin = new Padding(3, 8, 3, 3) });
            tl.Controls.Add(keyBox);
            tl.Controls.Add(new Label { Text = "", AutoSize = true });
            lblHint.AutoSize = true; lblHint.Margin = new Padding(3, 0, 3, 8);
            tl.Controls.Add(lblHint);
            tl.Controls.Add(new Label { Text = "الاسم على الزر:", AutoSize = true, Font = big, Margin = new Padding(3, 8, 3, 3) });
            tl.Controls.Add(txtLabel);
            var lblProds = new Label { Dock = DockStyle.Top, Height = 30, Font = big, Text = "الأصناف (أكثر من صنف = يسأل عن الحجم، والأول هو الافتراضي):", Padding = new Padding(0, 8, 0, 0) };
            lstProducts.Dock = DockStyle.Fill; lstProducts.Font = big; lstProducts.IntegralHeight = false;
            var prodBtns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 42, WrapContents = false };
            var btnPAdd = new Button { Text = "إضافة صنف...", AutoSize = true };
            var btnPDel = new Button { Text = "إزالة الصنف", AutoSize = true };
            var btnPDef = new Button { Text = "اجعله الافتراضي", AutoSize = true };
            var btnPUp = new Button { Text = "▲", Width = 40 };
            var btnPDown = new Button { Text = "▼", Width = 40 };
            foreach (var b in new[] { btnPAdd, btnPDel, btnPDef, btnPUp, btnPDown }) prodBtns.Controls.Add(b);
            detail.Controls.Add(lstProducts);
            detail.Controls.Add(prodBtns);
            detail.Controls.Add(lblProds);
            detail.Controls.Add(tl);

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 54, Padding = new Padding(8), FlowDirection = FlowDirection.RightToLeft };
            var btnSave = new Button { Text = "حفظ", Width = 130, Height = 38, Font = new Font("Segoe UI", 12, FontStyle.Bold) };
            var btnCancel = new Button { Text = "إلغاء", Width = 100, Height = 38, DialogResult = DialogResult.Cancel };
            bottom.Controls.Add(btnSave); bottom.Controls.Add(btnCancel);
            CancelButton = btnCancel;

            Controls.Add(detail);
            Controls.Add(right);
            Controls.Add(bottom);

            lstKeys.SelectedIndexChanged += (a, e) => ShowCurrent();
            btnAdd.Click += (a, e) =>
            {
                items.Add(new QuickKey { Label = "اختصار جديد" });
                RefreshKeys(items.Count - 1);
                keyBox.Focus();
            };
            btnDel.Click += (a, e) =>
            {
                var q = Current; if (q == null) return;
                if (!UI.Confirm(this, "حذف الاختصار «" + q.Label + "»؟ (الأصناف نفسها لا تُحذف)")) return;
                int i = lstKeys.SelectedIndex; items.RemoveAt(i);
                RefreshKeys(Math.Min(i, items.Count - 1));
            };
            keyBox.ValueChanged += () =>
            {
                var q = Current; if (q == null || loading) return;
                q.Key = keyBox.Value;
                UpdateHint();
                UpdateKeyText();
            };
            txtLabel.TextChanged += (a, e) =>
            {
                var q = Current; if (q == null || loading) return;
                q.Label = txtLabel.Text;          // يُقصّ عند الحفظ (القص هنا يأكل المسافة أثناء الكتابة)
                UpdateKeyText();
            };
            btnPAdd.Click += (a, e) =>
            {
                var q = Current; if (q == null) return;
                using (var pk = new ProductPicker(""))
                    if (pk.ShowDialog(this) == DialogResult.OK && pk.SelectedId > 0 && !q.Ids.Contains(pk.SelectedId))
                    {
                        q.Ids.Add(pk.SelectedId);
                        if (q.Label == "" || q.Label == "اختصار جديد") { q.Label = NameOf(pk.SelectedId); }
                        ShowCurrent(q.Ids.Count - 1);
                        RefreshKeys(lstKeys.SelectedIndex);
                    }
            };
            btnPDel.Click += (a, e) => { var q = Current; int i = lstProducts.SelectedIndex; if (q == null || i < 0) return; q.Ids.RemoveAt(i); ShowCurrent(Math.Min(i, q.Ids.Count - 1)); };
            btnPDef.Click += (a, e) => MoveProduct(-int.MaxValue);
            btnPUp.Click += (a, e) => MoveProduct(-1);
            btnPDown.Click += (a, e) => MoveProduct(1);
            btnSave.Click += (a, e) => DoSave();

            RefreshKeys(items.Count > 0 ? 0 : -1);
        }

        QuickKey Current { get { int i = lstKeys.SelectedIndex; return i >= 0 && i < items.Count ? items[i] : null; } }

        static string NameOf(int id)
        {
            var o = Db.Scalar("SELECT Name FROM Products WHERE Id=@p0", id);
            return o == null || o is DBNull ? "(صنف محذوف رقم " + id + ")" : Convert.ToString(o);
        }

        static string KeyText(QuickKey q) { return (q.Key == Keys.None ? "(بلا مفتاح)" : QuickKeys.Format(q.Key)) + "   " + q.Label.Trim(); }

        void RefreshKeys(int select)
        {
            loading = true;
            try
            {
                lstKeys.Items.Clear();
                foreach (var q in items) lstKeys.Items.Add(KeyText(q));
                if (select >= 0 && select < items.Count) lstKeys.SelectedIndex = select;
            }
            finally { loading = false; }
            ShowCurrent();
        }

        /// <summary>يحدّث نص الاختصار الحالي في القائمة بلا إعادة تعبئة التفاصيل (التي تسرق المؤشر أثناء الكتابة).</summary>
        void UpdateKeyText()
        {
            int i = lstKeys.SelectedIndex;
            if (i < 0) return;
            loading = true;
            try { lstKeys.Items[i] = KeyText(items[i]); if (lstKeys.SelectedIndex != i) lstKeys.SelectedIndex = i; }
            finally { loading = false; }
        }

        void ShowCurrent(int selectProduct = 0)
        {
            var q = Current;
            detail.Enabled = q != null;
            loading = true;
            try
            {
                keyBox.Value = q == null ? Keys.None : q.Key;
                if (txtLabel.Text != (q == null ? "" : q.Label)) txtLabel.Text = q == null ? "" : q.Label;
                lstProducts.Items.Clear();
                if (q != null)
                    for (int i = 0; i < q.Ids.Count; i++)
                        lstProducts.Items.Add(new ProdItem { Id = q.Ids[i], Name = (i == 0 && q.Ids.Count > 1 ? "★ " : "") + NameOf(q.Ids[i]) });
                if (lstProducts.Items.Count > 0) lstProducts.SelectedIndex = Math.Max(0, Math.Min(selectProduct, lstProducts.Items.Count - 1));
            }
            finally { loading = false; }
            UpdateHint();
        }

        void MoveProduct(int delta)
        {
            var q = Current; int i = lstProducts.SelectedIndex;
            if (q == null || i < 0) return;
            int j = delta == -int.MaxValue ? 0 : i + delta;
            if (j < 0 || j >= q.Ids.Count || j == i) return;
            int id = q.Ids[i]; q.Ids.RemoveAt(i); q.Ids.Insert(j, id);
            ShowCurrent(j);
        }

        /// <summary>تحت خانة الاختصار: طريقة الإدخال، أو سبب الرفض بالأحمر، أو تكراره مع اختصار آخر.</summary>
        void UpdateHint()
        {
            var q = Current;
            string err = q == null || q.Key == Keys.None ? null : QuickKeys.Reserved(q.Key) ?? Duplicate(q);
            lblHint.ForeColor = err == null ? Color.DimGray : Color.Firebrick;
            lblHint.Text = err ?? "اضغط على الخانة ثم اضغط الاختصار الذي تريده (مثل Alt+1 أو Ctrl+A أو F7). Backspace يمسحه.";
        }

        string Duplicate(QuickKey q)
        {
            var other = items.FirstOrDefault(o => o != q && o.Key == q.Key);
            return other == null ? null : QuickKeys.Format(q.Key) + " مستعمل لاختصار «" + other.Label + "».";
        }

        void DoSave()
        {
            for (int i = 0; i < items.Count; i++)
            {
                var q = items[i];
                string name = q.Label == "" ? "اختصار رقم " + (i + 1) : "«" + q.Label + "»";
                string err = q.Key == Keys.None ? "بلا مفتاح." : q.Ids.Count == 0 ? "بلا أصناف." : QuickKeys.Reserved(q.Key) ?? Duplicate(q);
                if (err != null) { lstKeys.SelectedIndex = i; UI.Warn(this, name + ": " + err); return; }
            }
            foreach (var q in items) { q.Label = (q.Label ?? "").Trim(); if (q.Label == "") q.Label = NameOf(q.Ids[0]); }
            QuickKeys.Save(items);
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
