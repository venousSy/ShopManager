using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>أدوات مشتركة للتفريعات (الأصناف الرئيسية).</summary>
    public static class Variants
    {
        /// <summary>الأصناف الرئيسية: الاسم ← (Id, القسم).</summary>
        public static Dictionary<string, KeyValuePair<int, string>> Groups()
        {
            var d = new Dictionary<string, KeyValuePair<int, string>>();
            foreach (DataRow r in Db.Query("SELECT Id, Name, IFNULL(Category,'') AS Category FROM ProductGroups ORDER BY Name").Rows)
                d[Convert.ToString(r["Name"])] = new KeyValuePair<int, string>(Convert.ToInt32(r["Id"]), Convert.ToString(r["Category"]));
            return d;
        }

        /// <summary>
        /// اسم منتج موجود بعد ربطه بصنف رئيسي: يبدأ باسم الصنف الرئيسي.
        /// إن كان يبدأ به أصلاً يبقى كما هو؛ وإلا تُحذف منه كلمات الصنف الرئيسي ويوضع الصنف أولاً:
        /// "عصير طبيعي راني حبيبات برتقال" مع "راني حبيبات" ← "راني حبيبات عصير طبيعي برتقال".
        /// </summary>
        public static string ProposeName(string group, string name)
        {
            group = (group ?? "").Trim(); name = (name ?? "").Trim();
            if (group == "") return name;
            if (TextUtil.Norm(name).StartsWith(TextUtil.Norm(group), StringComparison.Ordinal)) return name;
            var gTok = new HashSet<string>(TextUtil.TokenList(TextUtil.Norm(group)));
            var rest = name.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                           .Where(w => { var t = TextUtil.TokenList(TextUtil.Norm(w)); return t.Count == 0 || !gTok.Contains(t[0]); });
            return (group + " " + string.Join(" ", rest)).Trim();
        }
    }

    /// <summary>
    /// ربط منتجات موجودة بصنف رئيسي (موجود أو جديد) وإضافة نكهات جديدة تحته، وفك ربط أعضاء.
    /// أسماء المنتجات المربوطة تصبح "الصنف الرئيسي + ..." (تُعرض وتُعدَّل قبل الحفظ)، والسعر يصبح واحداً للكل.
    /// </summary>
    public class VariantLinkDialog : Form
    {
        public Action Undo { get; private set; }
        public string Summary { get; private set; }

        readonly List<int> selected;
        readonly Dictionary<string, KeyValuePair<int, string>> groups = Variants.Groups();
        readonly ComboBox cmbGroup = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
        readonly Label lblGroup = new Label();
        readonly DataGridView grid = new DataGridView();
        readonly ComboBox cmbPrice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly TextBox txtCost = new TextBox { Width = 150 };
        readonly ComboBox cmbCur = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
        readonly TextBox txtSell = new TextBox { Width = 150 };
        readonly Label lblPrice = new Label();
        readonly TextBox txtFlavors = new TextBox { Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, Height = 78 };
        bool loading;

        // صف في الجدول: منتج (عضو حالي أو مُحدَّد للربط)
        sealed class Item { public int Id; public string Name, OtherGroup; public bool Member; public double Cost, Sell, Margin; public string Cur; }
        readonly List<Item> items = new List<Item>();
        sealed class PriceOpt { public int Id; public string Text; public override string ToString() => Text; }

        public VariantLinkDialog(List<int> selectedIds)
        {
            selected = selectedIds ?? new List<int>();
            UI.Rtl(this);
            Text = "تفريعات: ربط بصنف رئيسي وإضافة نكهات";
            Width = 980; Height = 760;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;

            var big = new Font("Segoe UI", 13);
            cmbGroup.Font = big; cmbGroup.Width = 420;
            foreach (var n in groups.Keys) cmbGroup.Items.Add(n);
            // اقتراح فقط بلا إكمال تلقائي للنص، كي يمكن كتابة اسم صنف رئيسي جديد يشبه اسماً موجوداً
            cmbGroup.AutoCompleteMode = AutoCompleteMode.Suggest;
            cmbGroup.AutoCompleteSource = AutoCompleteSource.ListItems;
            // عرض ثابت: تغيّر نص هذه الملاحظة كان يعيد ترتيب الصف فيتحرك مربع الصنف الرئيسي، وويندوز عندها
            // يكمل النص المكتوب لأول اسم مطابق ("Kiwi" ← "Kiwi Juice Big") فيستحيل كتابة اسم جديد يشبه اسماً موجوداً.
            lblGroup.AutoSize = false; lblGroup.Size = new Size(380, 30); lblGroup.Font = new Font("Segoe UI", 10, FontStyle.Bold); lblGroup.Margin = new Padding(10, 12, 3, 0);

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(12, 10, 12, 4), WrapContents = true };
            top.Controls.Add(new Label { Text = "الصنف الرئيسي:", AutoSize = true, Margin = new Padding(3, 12, 3, 0), Font = new Font("Segoe UI", 12, FontStyle.Bold) });
            top.Controls.Add(cmbGroup);
            top.Controls.Add(lblGroup);

            UI.SetupGrid(grid, false);
            grid.AllowUserToAddRows = false;
            grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Id", Visible = false });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "State", HeaderText = "الحالة", ReadOnly = true, FillWeight = 80 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Old", HeaderText = "الاسم الحالي", ReadOnly = true, FillWeight = 170 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "New", HeaderText = "الاسم بعد الربط (يمكن تعديله)", FillWeight = 190 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Sell", HeaderText = "سعر البيع", ReadOnly = true, FillWeight = 50 });
            grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Out", HeaderText = "إخراج", FillWeight = 40, ToolTipText = "عضو حالي: فك ربطه (يبقى بسعره). منتج محدد: لا تربطه." });
            grid.CellValueChanged += (a, e) => { if (!loading) PriceChanged(); };
            grid.CurrentCellDirtyStateChanged += (a, e) => { if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewCheckBoxCell) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };

            // السعر المشترك
            cmbPrice.Font = new Font("Segoe UI", 11); cmbPrice.Width = 420;
            cmbCur.Items.AddRange(new object[] { "ليرة سورية", "دولار $" }); cmbCur.SelectedIndex = 0;
            txtCost.PlaceholderText = "سعر الشراء"; txtSell.PlaceholderText = "سعر البيع (ل.س)";
            lblPrice.AutoSize = true; lblPrice.Font = new Font("Segoe UI", 10, FontStyle.Bold); lblPrice.MaximumSize = new Size(920, 0);
            var price = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(12, 6, 12, 0), WrapContents = true };
            price.Controls.Add(new Label { Text = "السعر المشترك:", AutoSize = true, Margin = new Padding(3, 8, 3, 0), Font = new Font("Segoe UI", 11, FontStyle.Bold) });
            price.Controls.Add(cmbPrice);
            price.Controls.Add(txtCost); price.Controls.Add(cmbCur); price.Controls.Add(txtSell);
            price.SetFlowBreak(txtSell, true);
            price.Controls.Add(lblPrice);

            var fl = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 96, ColumnCount = 2, Padding = new Padding(12, 4, 12, 0) };
            fl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));
            fl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            fl.Controls.Add(new Label { Text = "نكهات جديدة (اختياري)\nكل واحدة بسطر، بلا باركود", AutoSize = true, Margin = new Padding(3, 8, 3, 0) });
            txtFlavors.Dock = DockStyle.Fill; txtFlavors.Font = new Font("Segoe UI", 12);
            fl.Controls.Add(txtFlavors);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 60, Padding = new Padding(12, 8, 12, 0) };
            var btnSave = new Button { Text = "حفظ", AutoSize = true, Height = 42, Font = new Font("Segoe UI", 12, FontStyle.Bold), BackColor = Color.FromArgb(214, 238, 214) };
            var btnClose = new Button { Text = "إلغاء (Esc)", AutoSize = true, Height = 42, Font = new Font("Segoe UI", 12) };
            btnSave.Click += (a, b) => Save();
            btnClose.Click += (a, b) => { DialogResult = DialogResult.Cancel; Close(); };
            buttons.Controls.Add(btnSave); buttons.Controls.Add(btnClose);
            CancelButton = btnClose;

            Controls.Add(grid);
            Controls.Add(top);
            Controls.Add(price);
            Controls.Add(fl);
            Controls.Add(buttons);

            // إعادة تحميل القائمة بعد توقف الكتابة قليلاً، لا مع كل حرف: التحميل أثناء الكتابة كان يحرّك المؤشر
            // فتُلصق الحروف التالية بعد اسم مقترح ("Kiwi Juice Bigiwi Cola")
            var reload = new System.Windows.Forms.Timer { Interval = 350 };
            reload.Tick += (a, b) => { reload.Stop(); LoadItems(); };
            cmbGroup.TextChanged += (a, b) => { reload.Stop(); reload.Start(); };
            cmbGroup.SelectedIndexChanged += (a, b) => { reload.Stop(); LoadItems(); };
            FormClosed += (a, b) => reload.Dispose();
            cmbPrice.SelectedIndexChanged += (a, b) => { if (!loading) { PriceInputsFromChoice(); PriceChanged(); } };
            txtCost.TextChanged += (a, b) => { if (!loading) { AutoSell(); PriceChanged(); } };
            cmbCur.SelectedIndexChanged += (a, b) => { if (!loading) { AutoSell(); PriceChanged(); } };
            txtSell.TextChanged += (a, b) => { if (!loading) { sellManual = txtSell.Text.Trim() != "" && !settingSell; PriceChanged(); } };

            // صنف رئيسي مقترح: إن كانت المنتجات المحددة من صنف رئيسي واحد
            var g0 = selected.Count == 0 ? null : Db.Query("SELECT DISTINCT g.Name FROM Products p JOIN ProductGroups g ON g.Id=p.GroupId WHERE p.Id IN (" + string.Join(",", selected) + ")");
            if (g0 != null && g0.Rows.Count == 1) cmbGroup.Text = Convert.ToString(g0.Rows[0][0]);
            LoadItems();
            Shown += (a, b) => cmbGroup.Focus();
        }

        string GroupName => cmbGroup.Text.Trim();
        int? GroupId => groups.TryGetValue(GroupName, out var g) ? g.Key : (int?)null;

        static Item Read(DataRow r)
        {
            return new Item
            {
                Id = Convert.ToInt32(r["Id"]), Name = Convert.ToString(r["Name"]), OtherGroup = Convert.ToString(r["G"]),
                Cost = Db.D(r["CostPrice"]), Cur = Convert.ToString(r["CostCurrency"]) == "USD" ? "USD" : "SYP",
                Margin = r["Margin"] is DBNull ? -1 : Db.D(r["Margin"]), Sell = Db.D(r["SellPrice"])
            };
        }

        const string Sel = "SELECT p.Id, p.Name, p.CostPrice, p.CostCurrency, p.Margin, p.SellPrice, p.GroupId, IFNULL(g.Name,'') AS G FROM Products p LEFT JOIN ProductGroups g ON g.Id=p.GroupId ";

        string loadedFor;      // اسم الصنف الرئيسي الذي حُمّلت له القائمة الظاهرة

        void LoadItems()
        {
            loadedFor = GroupName;
            loading = true;
            try
            {
                items.Clear();
                int? gid = GroupId;
                if (gid != null)
                    foreach (DataRow r in Db.Query(Sel + "WHERE p.GroupId=@p0 ORDER BY p.Name", gid.Value).Rows) { var it = Read(r); it.Member = true; items.Add(it); }
                if (selected.Count > 0)
                    foreach (DataRow r in Db.Query(Sel + "WHERE p.Id IN (" + string.Join(",", selected) + ") ORDER BY p.Name").Rows)
                    {
                        var it = Read(r);
                        if (items.Any(x => x.Id == it.Id)) continue;
                        items.Add(it);
                    }
                grid.Rows.Clear();
                foreach (var it in items)
                {
                    string state = it.Member ? "عضو حالي" : it.OtherGroup != "" ? "يُنقل من: " + it.OtherGroup : "يُربط";
                    int i = grid.Rows.Add(it.Id, state, it.Name, it.Member ? it.Name : Variants.ProposeName(GroupName, it.Name), it.Sell.ToString(Money.Format), false);
                    if (it.Member) grid.Rows[i].Cells["New"].ReadOnly = true;
                    if (!it.Member)
                    {
                        grid.Rows[i].DefaultCellStyle.ForeColor = Color.FromArgb(20, 90, 20);
                        grid.Rows[i].Cells["New"].Style.BackColor = Color.FromArgb(255, 245, 200);   // قابل للتعديل
                    }
                }
                lblGroup.Text = GroupName == "" ? "اختر صنفاً رئيسياً أو اكتب اسماً جديداً" :
                                gid != null ? "موجود، له " + items.Count(x => x.Member) + " تفريعة" : "جديد: سيُنشأ";
                lblGroup.ForeColor = gid != null || GroupName == "" ? Color.FromArgb(31, 78, 120) : Color.DarkOrange;

                // خيارات السعر: سعر أي منتج في القائمة، أو سعر جديد
                cmbPrice.Items.Clear();
                foreach (var it in items.Where(x => x.Sell > 0 || x.Cost > 0))
                    cmbPrice.Items.Add(new PriceOpt { Id = it.Id, Text = "سعر " + it.Name + ": بيع " + it.Sell.ToString(Money.Format) + (it.Cost > 0 ? "، شراء " + it.Cost.ToString("0.###", CultureInfo.InvariantCulture) + (it.Cur == "USD" ? "$" : "") : "") });
                cmbPrice.Items.Add(new PriceOpt { Id = 0, Text = "سعر جديد (اكتبه)" });
                var firstMember = items.FirstOrDefault(x => x.Member && (x.Sell > 0 || x.Cost > 0));
                var pick = firstMember ?? items.FirstOrDefault(x => x.Sell > 0 || x.Cost > 0);
                cmbPrice.SelectedIndex = pick == null ? cmbPrice.Items.Count - 1 : cmbPrice.Items.Cast<PriceOpt>().ToList().FindIndex(o => o.Id == pick.Id);
                PriceInputsFromChoice();
            }
            finally { loading = false; }
            PriceChanged();
        }

        bool sellManual, settingSell;
        Item Source => cmbPrice.SelectedItem is PriceOpt o && o.Id != 0 ? items.First(x => x.Id == o.Id) : null;

        void PriceInputsFromChoice()
        {
            var s = Source;
            bool custom = s == null;
            txtCost.Enabled = cmbCur.Enabled = txtSell.Enabled = custom;
            bool was = loading; loading = true;
            try
            {
                if (s != null)
                {
                    txtCost.Text = s.Cost > 0 ? s.Cost.ToString("0.###", CultureInfo.InvariantCulture) : "";
                    cmbCur.SelectedIndex = s.Cur == "USD" ? 1 : 0;
                    txtSell.Text = s.Sell > 0 ? s.Sell.ToString("0.##", CultureInfo.InvariantCulture) : "";
                }
                sellManual = false;
            }
            finally { loading = was; }
        }

        void AutoSell()
        {
            if (Source != null || sellManual) return;
            double cost = Db.Num(txtCost.Text);
            settingSell = true;
            try { txtSell.Text = cost > 0 ? Db.AutoPrice(cost, cmbCur.SelectedIndex == 1 ? "USD" : "SYP", ProductsForm.DefaultProfitMargin, Db.Rate).ToString("0", CultureInfo.InvariantCulture) : ""; }
            finally { settingSell = false; }
        }

        /// <summary>السعر النهائي للمجموعة: (تكلفة، عملة، نسبة، بيع).</summary>
        void FinalPrice(out double cost, out string cur, out double margin, out double sell)
        {
            var s = Source;
            if (s != null) { cost = s.Cost; cur = s.Cur; margin = s.Margin; sell = s.Sell; return; }
            cost = Db.Num(txtCost.Text); cur = cmbCur.SelectedIndex == 1 ? "USD" : "SYP"; sell = Db.Num(txtSell.Text);
            if (cost > 0 && !sellManual) { margin = ProductsForm.DefaultProfitMargin; sell = Db.AutoPrice(cost, cur, margin, Db.Rate); }
            else if (sell > 0) margin = -1;
            else margin = ProductsForm.DefaultProfitMargin;
        }

        bool Out(int row) => Convert.ToBoolean(grid.Rows[row].Cells["Out"].Value ?? false);

        void PriceChanged()
        {
            FinalPrice(out double cost, out string cur, out double margin, out double sell);
            var changes = new List<string>();
            for (int i = 0; i < items.Count; i++)
            {
                if (Out(i)) continue;
                if (Math.Abs(items[i].Sell - sell) > 1e-9) changes.Add(items[i].Name + ": " + items[i].Sell.ToString(Money.Format) + " ← " + sell.ToString(Money.Format));
            }
            string how = margin >= 0 && cost > 0 ? "ربح " + (margin * 100).ToString("0", CultureInfo.InvariantCulture) + "%" + (cur == "USD" ? "، ويتغيّر مع سعر الصرف" : "") : sell > 0 ? "سعر بيع ثابت" : "بلا سعر الآن";
            if (changes.Count == 0) { lblPrice.Text = "✓ " + how + ". لن يتغيّر سعر بيع أي منتج."; lblPrice.ForeColor = Color.DarkGreen; }
            else
            {
                lblPrice.Text = "⚠ " + how + ". سيتغيّر سعر البيع لـ " + changes.Count + ": " + string.Join("، ", changes.Take(6)) + (changes.Count > 6 ? "..." : "");
                lblPrice.ForeColor = Color.DarkOrange;
            }
        }

        void Save()
        {
            grid.EndEdit();
            string group = GroupName;
            if (group == "") { UI.Warn(this, "اختر صنفاً رئيسياً أو اكتب اسماً جديداً."); cmbGroup.Focus(); return; }
            // كُتب الاسم وضُغط حفظ قبل تحديث القائمة: نحدّثها ليراها المستخدم قبل الحفظ
            if (loadedFor != group) { LoadItems(); return; }
            int? gid0 = GroupId;

            // الأسماء: المربوطة والجديدة، فريدة ولا تتعارض مع منتجات أخرى
            var link = new List<KeyValuePair<int, string>>();       // Id ← الاسم الجديد
            var unlink = new List<int>();
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Member) { if (Out(i)) unlink.Add(items[i].Id); continue; }
                if (Out(i)) continue;
                string nn = Convert.ToString(grid.Rows[i].Cells["New"].Value).Trim();
                if (nn == "") { UI.Warn(this, "اسم فارغ للمنتج: " + items[i].Name); return; }
                link.Add(new KeyValuePair<int, string>(items[i].Id, nn));
            }
            var flavors = txtFlavors.Lines.Select(s => s.Trim()).Where(s => s != "").Distinct().Select(s => (group + " " + s).Trim()).ToList();
            if (link.Count == 0 && unlink.Count == 0 && flavors.Count == 0 && gid0 != null && !PriceWouldChange())
            { UI.Info(this, "لا يوجد ما يُحفظ: حدد منتجات في جدول الأصناف قبل فتح النافذة، أو اكتب نكهات جديدة."); return; }

            var names = new HashSet<string>(StringComparer.Ordinal);
            var bad = new List<string>();
            foreach (var kv in link)
            {
                if (!names.Add(kv.Key + "|" + kv.Value) || link.Count(x => x.Value == kv.Value) > 1) bad.Add(kv.Value + " (مكرر في القائمة)");
                else if (Db.Scalar("SELECT 1 FROM Products WHERE Name=@p0 AND Id<>@p1", kv.Value, kv.Key) != null) bad.Add(kv.Value + " (موجود لمنتج آخر)");
            }
            var newFlavors = new List<string>(); var skipped = new List<string>();
            foreach (var n in flavors)
            {
                if (link.Any(x => x.Value == n) || Db.Scalar("SELECT 1 FROM Products WHERE Name=@p0", n) != null) skipped.Add(n);
                else newFlavors.Add(n);
            }
            if (bad.Count > 0) { UI.Warn(this, "عدّل هذه الأسماء قبل الحفظ:\n" + string.Join("\n", bad.Distinct())); return; }

            FinalPrice(out double cost, out string cur, out double margin, out double sell);
            int renamed = link.Count(kv => kv.Value != items.First(x => x.Id == kv.Key).Name);
            var chP = Db.TableChange.Begin("Products");
            var chG = Db.TableChange.Begin("ProductGroups");
            int memberCount;
            try
            {
                using (var c = Db.Open())
                using (var tx = c.BeginTransaction())
                {
                    try
                    {
                        long gid;
                        if (gid0 != null) gid = gid0.Value;
                        else
                        {
                            string cat = items.Where(x => !x.Member).Select(x => Convert.ToString(Db.ScalarTx(c, tx, "SELECT IFNULL(Category,'') FROM Products WHERE Id=@p0", x.Id))).FirstOrDefault(s => s != "") ?? "";
                            Db.ExecTx(c, tx, "INSERT INTO ProductGroups(Name, Category) VALUES(@p0,@p1)", group, cat == "" ? null : cat);
                            gid = Db.LastId(c, tx);
                        }
                        foreach (int id in unlink) Db.ExecTx(c, tx, "UPDATE Products SET GroupId=NULL WHERE Id=@p0", id);
                        foreach (var kv in link) Db.ExecTx(c, tx, "UPDATE Products SET GroupId=@p0, Name=@p1 WHERE Id=@p2", gid, kv.Value, kv.Key);
                        string cat2 = Convert.ToString(Db.ScalarTx(c, tx, "SELECT IFNULL(Category,'') FROM ProductGroups WHERE Id=@p0", gid));
                        foreach (var n in newFlavors)
                            Db.ExecTx(c, tx, "INSERT INTO Products(Name,Barcode,Category,CostPrice,CostCurrency,SellPrice,Stock,MinStock,Margin,GroupId) VALUES(@p0,NULL,@p1,@p2,@p3,@p4,0,0,@p5,@p6)",
                                n, cat2 == "" ? null : cat2, cost, cur, sell, margin, gid);
                        Db.ExecTx(c, tx, "UPDATE Products SET CostPrice=@p0, CostCurrency=@p1, Margin=@p2, SellPrice=@p3 WHERE GroupId=@p4", cost, cur, margin, sell, gid);
                        memberCount = Convert.ToInt32(Db.ScalarTx(c, tx, "SELECT COUNT(*) FROM Products WHERE GroupId=@p0", gid));
                        // صنف رئيسي لم يبقَ فيه أحد: يُحذف
                        if (memberCount == 0) Db.ExecTx(c, tx, "DELETE FROM ProductGroups WHERE Id=@p0", gid);
                        tx.Commit();
                    }
                    catch { tx.Rollback(); throw; }
                }
            }
            catch (Exception ex) { UI.Warn(this, "تعذّر الحفظ: " + ex.Message); return; }

            Action undoP = chP.End(), undoG = chG.End();
            Undo = () => { undoP(); undoG(); };
            var parts = new List<string>();
            if (link.Count > 0) parts.Add("رُبط " + link.Count + (renamed > 0 ? " (تغيّر اسم " + renamed + ")" : ""));
            if (newFlavors.Count > 0) parts.Add("أُضيفت " + newFlavors.Count + " نكهة");
            if (unlink.Count > 0) parts.Add("فُكّ ربط " + unlink.Count);
            if (skipped.Count > 0) parts.Add("تُخطّي الموجود: " + string.Join("، ", skipped));
            Summary = "✓ " + group + ": " + (parts.Count == 0 ? "حُدّث السعر" : string.Join("، ", parts)) + ". عدد التفريعات الآن: " + memberCount;
            DialogResult = DialogResult.OK;
            Close();
        }

        bool PriceWouldChange()
        {
            FinalPrice(out double cost, out string cur, out double margin, out double sell);
            return items.Any(x => x.Member && (Math.Abs(x.Sell - sell) > 1e-9 || Math.Abs(x.Cost - cost) > 1e-9 || x.Cur != cur || Math.Abs(x.Margin - margin) > 1e-9));
        }
    }
}
