using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// كشف حساب زبون أو مورد. للمورد: رصيد تراكمي منفصل بالدولار وبالليرة.
    /// للزبون:
    ///  - يُفتح على آخر الكشف (آخر الحركات).
    ///  - كل الأسطر حتى آخر سطر صار عنده الرصيد صفراً بالضبط تُطوى في سطر واحد أول الكشف (الحساب المُصفّى).
    ///  - المستخدم يطوي أسطراً يختارها (كبسة يمين ← طيّ الأسطر المحددة)، وتُحفظ في StatementFolds لهذا الزبون.
    ///  - الضغط على سطر طيّ يفتحه أو يطويه. كل الطيّات تبدأ مطوية عند فتح الكشف.
    ///  - زر واتساب يرسل صورة الكشف كما يظهر (الأسطر المطوية سطر واحد).
    /// </summary>
    public class StatementForm : Form
    {
        const string CNum = "رقم", CDate = "التاريخ", CText = "البيان", CCur = "العملة", CPaid = "المدفوع",
                     CBalUsd = "الرصيد ($)", CBalSyp = "الرصيد (ل.س)", CKey = "مفتاح", CImg = "نص الصورة", CIn = "داخل";
        const string AutoKey = "Z";           // سطر الحساب المُصفّى
        const string FoldPrefix = "F:";       // طيّ يدوي، يليه رقمه في StatementFolds
        const long FoldInv = -2;              // رقم أسطر الطي في عمود "رقم" (لا فاتورة لها)

        readonly DataGridView grid = new DataGridView();
        readonly Label lbl = new Label();
        readonly CheckBox chkCash = new CheckBox();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly string type, name;
        readonly int id;
        readonly bool cust;

        bool autoExpanded;
        readonly HashSet<long> openFolds = new HashSet<long>();
        DateTime lastToggle = DateTime.MinValue;

        /// <summary>سطر من الكشف. Key ثابت: S رقم فاتورة، P دفعة، R مرتجع، O رصيد افتتاحي، L سطر من الدفتر القديم.</summary>
        class Line { public long Inv; public string Key = "", Date = "", Text = "", Cur = "SYP", User = ""; public double Debit, Credit, RunUsd, RunSyp; public bool Cash; }

        /// <summary>اسم من سجّل الحركة (عمود "بواسطة"). الدفتر القديم المستورد بلا مستخدم.</summary>
        static string UserOf(string table) { return "IFNULL((SELECT Name FROM Users WHERE Id=" + table + ".UserId),'')"; }
        const string CUser = "بواسطة";
        class Fold { public long Id; public int A, B; }   // A..B: مواقع أول وآخر سطر في القائمة الكاملة

        List<Line> all = new List<Line>();
        Dictionary<string, int> indexOf = new Dictionary<string, int>();
        List<Fold> folds = new List<Fold>();
        double finalSyp, finalUsd;

        string CDebit { get { return cust ? "عليه (قيمة الفاتورة)" : "علينا (قيمة الفاتورة)"; } }

        public StatementForm(string type, int id, string name)
        {
            this.type = type; this.id = id; this.name = name;
            cust = type == "C";
            UI.Rtl(this);
            Text = "كشف حساب: " + name;
            Width = 1000; Height = 640;
            StartPosition = FormStartPosition.CenterParent;

            UI.SetupGrid(grid, true);
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.MultiSelect = cust;
            grid.DataBindingComplete += (a, b) => StyleRows();
            grid.CellClick += (a, b) =>
            {
                if (b.RowIndex < 0 || ModifierKeys != Keys.None) return;      // Shift/Ctrl للتحديد، لا للفتح
                string k = KeyAt(b.RowIndex);
                if (IsFoldKey(k)) BeginInvoke((Action)(() => Toggle(k)));     // بعد انتهاء حدث الضغط، لا داخله
            };
            grid.KeyDown += (a, b) =>
            {
                if (b.KeyCode != Keys.Space || grid.CurrentRow == null) return;
                string k = KeyAt(grid.CurrentRow.Index);
                if (IsFoldKey(k)) { b.Handled = true; Toggle(k); }
            };
            grid.CellMouseDown += (a, b) =>
            {
                // كبسة يمين على سطر غير محدد: يصير هو المحدد (كما في الإكسل). على سطر محدد: يبقى التحديد كما هو.
                if (b.Button != MouseButtons.Right || b.RowIndex < 0 || grid.Rows[b.RowIndex].Selected) return;
                grid.CurrentCell = grid.Rows[b.RowIndex].Cells[CDate];
            };
            grid.CellDoubleClick += (a, b) =>
            {
                if (b.RowIndex < 0) return;
                long invId = Convert.ToInt64(grid.Rows[b.RowIndex].Cells[CNum].Value);
                if (invId == FoldInv) return;      // الضغطة الأولى فتحته أو طوته
                if (invId <= 0)
                {
                    string desc = Convert.ToString(grid.Rows[b.RowIndex].Cells[CText].Value);
                    if (cust && invId < 0) UI.Info(this, "هذا سطر من الدفتر القديم (صفحة الزبون في الشيت قبل البدء بالبرنامج) ولا توجد له فاتورة.");
                    else if (cust && desc.StartsWith("رصيد سابق")) UI.Info(this, "هذا رصيد سابق مستورد من دفترك القديم ولا توجد له فاتورة.");
                    return;
                }
                string h = (cust ? "فاتورة بيع رقم " : "فاتورة مشتريات رقم ") + invId;
                new InvoiceDetailsForm(cust, (int)invId, h).Show();
            };

            lbl.Dock = DockStyle.Top; lbl.Height = 50; lbl.Font = new Font("Segoe UI", 13, FontStyle.Bold);
            lbl.Padding = new Padding(10, 12, 0, 0);
            Controls.Add(grid);
            if (cust)
            {
                grid.ContextMenuStrip = menu;
                menu.RightToLeft = RightToLeft.Yes;
                menu.Opening += (a, b) => BuildMenu(b);

                var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 54, Padding = new Padding(8, 6, 8, 0), BackColor = Color.FromArgb(235, 242, 250) };
                var bw = new Button { Text = "إرسال الكشف على واتساب", AutoSize = true, Margin = new Padding(6, 4, 4, 0), BackColor = Color.FromArgb(214, 238, 214) };
                bw.Click += (a, b) => SendWhatsApp();
                bar.Controls.Add(bw);
                var bp = new Button { Text = "🖨 طباعة الكشف", AutoSize = true, Margin = new Padding(6, 4, 4, 0) };
                bp.Click += (a, b) => PrintStatement(false);
                bar.Controls.Add(bp);
                var bv = new Button { Text = "معاينة الطباعة", AutoSize = true, Margin = new Padding(6, 4, 4, 0) };
                bv.Click += (a, b) => PrintStatement(true);
                bar.Controls.Add(bv);
                bar.Controls.Add(new Label
                {
                    AutoSize = true, Margin = new Padding(16, 12, 4, 0), ForeColor = Color.DimGray,
                    Text = "لطيّ أسطر: حدّدها (اسحب بالفأرة أو Shift مع الكبس) ثم كبسة يمين ← طيّ الأسطر المحددة"
                });
                Controls.Add(bar);

                // الفواتير المدفوعة نقداً بالكامل مخفية افتراضياً؛ هذا الخيار يعرض الكشف الكامل
                chkCash.Text = "إظهار الفواتير النقدية (المدفوعة بالكامل عند البيع)";
                chkCash.Dock = DockStyle.Top; chkCash.Height = 30; chkCash.Padding = new Padding(10, 0, 10, 0);
                chkCash.CheckedChanged += (a, b) => Fill(null);
                Controls.Add(chkCash);
            }
            Controls.Add(lbl);
            Shown += (a, b) => ScrollTo(null);      // يُفتح على آخر الحركات
            Fill(null);
        }

        // ---------------- قراءة الحركات ----------------

        /// <summary>
        /// الترتيب: الرصيد الافتتاحي ثم أسطر الدفتر القديم بترتيبها في الشيت (g=0)، ثم حركات البرنامج بالتاريخ (g=1).
        /// "Id + 0" و "'S' || Id" لا "Id": DataTable.Load يجعل عمود Id الخام مفتاحاً أساسياً فيدمج الأسطر ذات الرقم نفسه.
        /// الفواتير النقدية تُقرأ دائماً (cash=1) وتُخفى عند العرض فقط، لتبقى مفاتيح الطيّ صالحة في الحالتين.
        /// </summary>
        void LoadLines()
        {
            string sql = cust
                ? "SELECT Date AS d, 'فاتورة بيع رقم ' || Id AS t, 'SYP' AS cur, Net AS debit, Paid AS credit, Id + 0 AS inv, 1 AS g, 0 AS s, 'S' || Id AS k, " +
                  "CASE WHEN ABS(IFNULL(Net,0) - IFNULL(Paid,0)) <= 0.0001 THEN 1 ELSE 0 END AS cash, " + UserOf("Sales") + " AS un FROM Sales WHERE CustomerId=@p0 " +
                  "UNION ALL SELECT Date, CASE WHEN IFNULL(WriteOff,0)=1 THEN IFNULL(Note,'شطب دين معدوم') ELSE 'دفعة ' || IFNULL(Note,'') END, 'SYP', 0, Amount, 0, 1, 0, 'P' || Id, 0, " + UserOf("Payments") + " FROM Payments WHERE PartyType='C' AND PartyId=@p0 " +
                  "UNION ALL SELECT Date, 'مرتجع من فاتورة رقم ' || SaleId, 'SYP', 0, DebtReduction, SaleId, 1, 0, 'R' || Id, 0, " + UserOf("SaleReturns") + " FROM SaleReturns WHERE CustomerId=@p0 AND DebtReduction>0 " +
                  "UNION ALL SELECT IFNULL(OpeningDate,''), 'رصيد سابق (مستورد من الدفتر القديم)', 'SYP', OpeningBalance, 0, 0, 0, -1, 'O', 0, '' FROM Customers WHERE Id=@p0 AND IFNULL(OpeningBalance,0)<>0 " +
                  "UNION ALL SELECT IFNULL(Date,''), IFNULL(Note,''), 'SYP', IFNULL(Debit,0), IFNULL(Credit,0), -1, 0, Seq, 'L' || Id, 0, " + UserOf("CustomerLedger") + " FROM CustomerLedger WHERE CustomerId=@p0 ORDER BY g, s, d"
                : "SELECT Date AS d, 'فاتورة مشتريات ' || IFNULL(InvoiceNo,'') AS t, IFNULL(Currency,'SYP') AS cur, Net AS debit, Paid AS credit, Id + 0 AS inv, '' AS k, 0 AS cash, " + UserOf("Purchases") + " AS un FROM Purchases WHERE SupplierId=@p0 " +
                  "UNION ALL SELECT Date, 'دفعة ' || IFNULL(Note,''), IFNULL(Currency,'SYP'), 0, Amount, 0, '', 0, " + UserOf("Payments") + " FROM Payments WHERE PartyType='S' AND PartyId=@p0 " +
                  "UNION ALL SELECT Date, 'مرتجع من فاتورة مشتريات رقم ' || PurchaseId, IFNULL(Currency,'SYP'), 0, DebtReduction, PurchaseId, '', 0, " + UserOf("PurchaseReturns") + " FROM PurchaseReturns WHERE SupplierId=@p0 AND DebtReduction>0 ORDER BY d";
            all = new List<Line>();
            indexOf = new Dictionary<string, int>();
            double runUsd = 0, runSyp = 0;
            foreach (DataRow r in Db.Query(sql, id).Rows)
            {
                var l = new Line
                {
                    Inv = Convert.ToInt64(r["inv"]), Key = Convert.ToString(r["k"]), Text = Convert.ToString(r["t"]),
                    Cur = Convert.ToString(r["cur"]), Debit = Db.D(r["debit"]), Credit = Db.D(r["credit"]), Cash = Db.D(r["cash"]) == 1,
                    User = Convert.ToString(r["un"])
                };
                if (l.Cur == "USD") runUsd += l.Debit - l.Credit; else runSyp += l.Debit - l.Credit;
                l.RunUsd = runUsd; l.RunSyp = runSyp;
                l.Date = Convert.ToString(r["d"]);
                if (l.Date.Length > 16) l.Date = l.Date.Substring(0, 16);
                if (l.Key != "") indexOf[l.Key] = all.Count;
                all.Add(l);
            }
            finalSyp = runSyp; finalUsd = runUsd;
        }

        /// <summary>طيّات هذا الزبون المحفوظة. طيّة سطرها الأول أو الأخير لم يعد موجوداً (فاتورة أُلغيت) تُتجاهل.</summary>
        void LoadFolds()
        {
            folds = new List<Fold>();
            foreach (DataRow r in Db.Query("SELECT Id, FromKey, ToKey FROM StatementFolds WHERE CustomerId=@p0 ORDER BY Id", id).Rows)
            {
                int a, b;
                if (!indexOf.TryGetValue(Convert.ToString(r["FromKey"]), out a) || !indexOf.TryGetValue(Convert.ToString(r["ToKey"]), out b)) continue;
                if (b < a) { int x = a; a = b; b = x; }
                folds.Add(new Fold { Id = Convert.ToInt64(r["Id"]), A = a, B = b });
            }
        }

        // ---------------- العرض ----------------

        void Fill(string focusKey)
        {
            LoadLines();
            var t = new DataTable();
            t.Columns.Add(CNum, typeof(long));
            t.Columns.Add(CDate, typeof(string));
            t.Columns.Add(CText, typeof(string));
            t.Columns.Add(CCur, typeof(string));
            t.Columns.Add(CDebit, typeof(double));
            t.Columns.Add(CPaid, typeof(double));
            if (!cust) t.Columns.Add(CBalUsd, typeof(double));
            t.Columns.Add(CBalSyp, typeof(double));
            if (cust)
            {
                t.Columns.Add(CKey, typeof(string));
                t.Columns.Add(CImg, typeof(string));
                t.Columns.Add(CIn, typeof(int));
                t.Columns.Add(CUser, typeof(string));
                LoadFolds();
                BuildCustomerRows(t);
            }
            else
            {
                t.Columns.Add(CUser, typeof(string));
                foreach (var l in all)
                    t.Rows.Add(l.Inv, l.Date, l.Text, l.Cur == "USD" ? "$" : "ل.س", l.Debit, l.Credit, l.RunUsd, l.RunSyp, l.User);
            }

            grid.DataSource = t;
            grid.Columns[CUser].FillWeight = 60;
            grid.Columns[CUser].DefaultCellStyle.ForeColor = Color.DimGray;
            foreach (DataGridViewColumn c in grid.Columns)
            {
                c.SortMode = DataGridViewColumnSortMode.NotSortable;   // الترتيب يكسر الرصيد التراكمي وأسطر الطي
                if (c.ValueType != typeof(double)) continue;
                c.DefaultCellStyle.Format = "N2";
                c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            }
            foreach (var hidden in new[] { CNum, CKey, CImg, CIn })
                if (grid.Columns[hidden] != null) grid.Columns[hidden].Visible = false;
            grid.Columns[CText].FillWeight = 160;

            string head = name + "   |   الرصيد الحالي: " +
                (cust ? Money.CustBal(finalSyp) : finalUsd.ToString("N2") + " $   و   " + finalSyp.ToString(Money.Format) + " ل.س");
            lbl.Text = head + (!cust && (finalSyp > 0 || finalUsd > 0) ? "   (مطلوب منا)" : "");
            StyleRows();
            if (IsHandleCreated) ScrollTo(focusKey);
        }

        /// <summary>
        /// الحساب المُصفّى: كل ما قبل آخر سطر ظاهر صار عنده الرصيد صفراً بالضبط (الرصيد السالب لا يُعدّ تصفيراً).
        /// الطيّات اليدوية تُعرض سطراً واحداً ما لم تُفتح. إن كان الحساب المُصفّى مطوياً وطيّة يدوية تبدأ داخله،
        /// يظهر منها الجزء الذي بعده فقط.
        /// </summary>
        void BuildCustomerRows(DataTable t)
        {
            var vis = new List<int>();
            for (int i = 0; i < all.Count; i++)
                if (!all[i].Cash || chkCash.Checked) vis.Add(i);

            int lastZero = -1;
            for (int j = 0; j < vis.Count; j++)
                if (Math.Abs(all[vis[j]].RunSyp) < 0.005) lastZero = j;
            bool autoFolded = lastZero >= 0 && !autoExpanded;

            var byStart = new Dictionary<int, KeyValuePair<Fold, int>>();     // موقع أول سطر ظاهر ← (الطيّة، موقع آخر سطر)
            foreach (var f in folds)
            {
                int a = vis.FindIndex(x => x >= f.A), b = vis.FindLastIndex(x => x <= f.B);
                if (a < 0 || b < a) continue;
                if (autoFolded) { if (b <= lastZero) continue; a = Math.Max(a, lastZero + 1); }
                if (!byStart.ContainsKey(a)) byStart[a] = new KeyValuePair<Fold, int>(f, b);
            }

            int k = 0;
            if (lastZero >= 0)
            {
                AddFoldRow(t, AutoKey, vis, 0, lastZero, autoExpanded, true);
                if (autoFolded) k = lastZero + 1;
            }
            while (k < vis.Count)
            {
                KeyValuePair<Fold, int> fr;
                if (byStart.TryGetValue(k, out fr))
                {
                    bool open = openFolds.Contains(fr.Key.Id);
                    AddFoldRow(t, FoldPrefix + fr.Key.Id, vis, k, fr.Value, open, false);
                    if (open) for (int x = k; x <= fr.Value; x++) AddLine(t, all[vis[x]], true);
                    k = fr.Value + 1;
                    continue;
                }
                AddLine(t, all[vis[k]], false);
                k++;
            }
        }

        static void AddLine(DataTable t, Line l, bool inFold)
        {
            t.Rows.Add(l.Inv, l.Date, l.Text, "ل.س", l.Debit, l.Credit, l.RunSyp, l.Key, "", inFold ? 1 : 0, l.User);
        }

        /// <summary>سطر طيّ: عدد الحركات ومن أي تاريخ لأي تاريخ ومجموع الدين والواصل. مطوياً: رصيده = الرصيد بعد آخر سطر فيه.</summary>
        void AddFoldRow(DataTable t, string key, List<int> vis, int a, int b, bool open, bool auto)
        {
            double sd = 0, sc = 0;
            string from = "", to = "";
            for (int i = a; i <= b; i++)
            {
                Line l = all[vis[i]];
                sd += l.Debit; sc += l.Credit;
                string day = l.Date.Length >= 10 ? l.Date.Substring(0, 10) : "";
                if (day != "") { if (from == "") from = day; to = day; }
            }
            int n = b - a + 1;
            string range = Range(from, to);
            string label = auto ? "حساب مُصفّى سابق" : "أسطر مطوية";
            // سطران داخل الخلية (يلتفّ النص، انظر StyleRows) لأن عمود البيان ضيق
            string text = open
                ? "➖ " + (auto ? "إخفاء الحساب المُصفّى" : "طيّ هذه الأسطر") + " (" + Moves(n) + ")\n" + range
                : "➕ " + label + " (" + Moves(n) + ")\n" + range + (range == "" ? "" : "  —  ") + "اضغط للإظهار";
            string img = label + " (" + Moves(n) + ")" + (range == "" ? "" : " " + range);
            object bal = auto ? (object)0.0 : open ? (object)DBNull.Value : all[vis[b]].RunSyp;
            t.Rows.Add(FoldInv, to, text, "ل.س", sd, sc, bal, key, img, 0);
        }

        /// <summary>العدد مع المعدود: حركة واحدة، حركتان، 3-10 حركات، 11 فأكثر حركة.</summary>
        static string Moves(int n)
        {
            if (n == 1) return "حركة واحدة";
            if (n == 2) return "حركتان";
            if (n >= 3 && n <= 10) return n + " حركات";
            return n + " حركة";
        }

        /// <summary>علامة LRM حول التاريخ: بعد حرف عربي يعكس ويندوز أجزاء "2026-08-13" فيظهر "13-08-2026".</summary>
        internal static string Range(string from, string to)
        {
            Func<string, string> ltr = s => "‎" + s + "‎";
            return from == "" ? "" : from == to ? "بتاريخ " + ltr(from) : "من " + ltr(from) + " إلى " + ltr(to);
        }

        /// <summary>
        /// الحساب المُصفّى أزرق فاتح، والطيّات اليدوية أصفر، والأسطر داخل طيّة مفتوحة بلون خفيف،
        /// وعند فتح الحساب المُصفّى تُلوَّن أسطر التصفير (الرصيد صفر) بالأخضر الفاتح.
        /// </summary>
        void StyleRows()
        {
            if (!cust || grid.Columns[CKey] == null) return;
            var bold = new Font(grid.DefaultCellStyle.Font ?? grid.Font, FontStyle.Bold);
            foreach (DataGridViewRow r in grid.Rows)
            {
                string k = Convert.ToString(r.Cells[CKey].Value);
                if (IsFoldKey(k))
                {
                    bool auto = k == AutoKey;
                    r.DefaultCellStyle.BackColor = auto ? Color.FromArgb(221, 235, 250) : Color.FromArgb(255, 238, 196);
                    r.DefaultCellStyle.ForeColor = auto ? Color.FromArgb(20, 60, 120) : Color.FromArgb(105, 65, 0);
                    r.DefaultCellStyle.Font = bold;
                    r.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
                    if (grid.IsHandleCreated) grid.AutoResizeRow(r.Index, DataGridViewAutoSizeRowMode.AllCells);
                    continue;
                }
                if (Convert.ToInt32(r.Cells[CIn].Value) == 1) r.DefaultCellStyle.BackColor = Color.FromArgb(255, 250, 232);
                object bal = r.Cells[CBalSyp].Value;
                if (autoExpanded && !(bal is DBNull) && Math.Abs(Db.D(bal)) < 0.005)
                    r.DefaultCellStyle.BackColor = Color.FromArgb(222, 244, 222);
            }
        }

        /// <summary>بدون مفتاح: إلى آخر الكشف. بمفتاح: ذلك السطر في أعلى الشاشة (مثلاً سطر الطي الذي فُتح للتو).</summary>
        void ScrollTo(string focusKey)
        {
            if (grid.Rows.Count == 0 || grid.Columns[CDate] == null) return;
            int idx = -1;
            if (focusKey != null)
                for (int i = 0; i < grid.Rows.Count; i++)
                    if (KeyAt(i) == focusKey) { idx = i; break; }
            int col = grid.Columns[CDate].Index;
            try
            {
                if (idx < 0) grid.CurrentCell = grid.Rows[grid.Rows.Count - 1].Cells[col];
                else
                {
                    grid.CurrentCell = grid.Rows[idx].Cells[col];
                    grid.FirstDisplayedScrollingRowIndex = idx;
                }
            }
            catch (InvalidOperationException) { }
        }

        string KeyAt(int rowIndex)
        {
            if (grid.Columns[CKey] == null || rowIndex < 0 || rowIndex >= grid.Rows.Count) return "";
            return Convert.ToString(grid.Rows[rowIndex].Cells[CKey].Value);
        }

        static bool IsFoldKey(string k) { return k == AutoKey || (k ?? "").StartsWith(FoldPrefix); }

        /// <summary>يفتح سطر الطي أو يطويه. الضغطتان المتتاليتان (نقرتان) تُحسبان مرة واحدة.</summary>
        void Toggle(string key)
        {
            if ((Clock.Now - lastToggle).TotalMilliseconds < SystemInformation.DoubleClickTime) return;
            lastToggle = Clock.Now;
            if (key == AutoKey) autoExpanded = !autoExpanded;
            else
            {
                long fid = long.Parse(key.Substring(FoldPrefix.Length));
                if (!openFolds.Remove(fid)) openFolds.Add(fid);
            }
            Fill(key);
        }

        // ---------------- الطيّ اليدوي ----------------

        /// <summary>مجال السطر في القائمة الكاملة: سطر عادي = نفسه، وطيّة يدوية = كل أسطرها. سطر الحساب المُصفّى لا يدخل.</summary>
        bool RangeOf(string key, out int a, out int b)
        {
            a = b = -1;
            if (key.StartsWith(FoldPrefix))
            {
                long fid = long.Parse(key.Substring(FoldPrefix.Length));
                var f = folds.FirstOrDefault(x => x.Id == fid);
                if (f == null) return false;
                a = f.A; b = f.B;
                return true;
            }
            int i;
            if (!indexOf.TryGetValue(key, out i)) return false;
            a = b = i;
            return true;
        }

        void SelectedRange(out int lo, out int hi)
        {
            lo = int.MaxValue; hi = -1;
            foreach (DataGridViewRow r in grid.SelectedRows)
            {
                int a, b;
                if (RangeOf(KeyAt(r.Index), out a, out b)) { lo = Math.Min(lo, a); hi = Math.Max(hi, b); }
            }
        }

        void BuildMenu(CancelEventArgs e)
        {
            menu.Items.Clear();
            int lo, hi;
            SelectedRange(out lo, out hi);
            if (hi > lo)
            {
                var it = new ToolStripMenuItem("طيّ الأسطر المحددة (" + Moves(hi - lo + 1) + ")");
                it.Click += (a, b) => FoldSelected();
                menu.Items.Add(it);
            }
            string cur = grid.CurrentRow == null ? "" : KeyAt(grid.CurrentRow.Index);
            if (cur.StartsWith(FoldPrefix))
            {
                var it = new ToolStripMenuItem("فكّ الطيّ (إرجاع الأسطر كما كانت)");
                it.Click += (a, b) => Unfold(cur);
                menu.Items.Add(it);
            }
            if (menu.Items.Count == 0)
            {
                var hint = new ToolStripMenuItem("حدّد سطرين أو أكثر أولاً لطيّها") { Enabled = false };
                menu.Items.Add(hint);
            }
            // سجل التعديلات للسطر الحالي: S فاتورة، P دفعة، R مرتجع، L سطر الدفتر القديم، O الرصيد الافتتاحي (سجل الزبون)
            if (Session.Can(Perm.Audit) && cur.Length > 0 && "SPRLO".IndexOf(cur[0]) >= 0 && !cur.StartsWith(FoldPrefix))
            {
                string tbl = cur[0] == 'S' ? "Sales" : cur[0] == 'P' ? "Payments" : cur[0] == 'R' ? "SaleReturns" : cur[0] == 'L' ? "CustomerLedger" : "Customers";
                string key = cur[0] == 'O' ? id.ToString(System.Globalization.CultureInfo.InvariantCulture) : cur.Substring(1);
                var au = new ToolStripMenuItem("سجل التعديلات لهذا السطر");
                au.Click += (a, b) => AuditLogForm.Open(this, tbl, key, name);
                menu.Items.Add(au);
            }
            // فاتورة بيع: عرض وطباعة للجميع، وفتحها للتعديل لمن يملك صلاحية تعديل الفواتير. الكشف يتحدّث عند إغلاق الفاتورة.
            if (cust && cur.StartsWith("S"))
            {
                int sid = int.Parse(cur.Substring(1), System.Globalization.CultureInfo.InvariantCulture);
                menu.Items.Add(new ToolStripSeparator());
                var sv = new ToolStripMenuItem("عرض / طباعة الفاتورة " + sid);
                sv.Click += (a, b) => InvoicePrinter.ShowSale(sid);
                menu.Items.Add(sv);
                if (Session.Can(Perm.EditInvoices))
                {
                    var se = new ToolStripMenuItem("تعديل الفاتورة " + sid + "…");
                    se.Click += (a, b) => UI.ShowPage(new InvoiceForm(true, sid), () => { if (!IsDisposed) Fill(cur); });
                    menu.Items.Add(se);
                }
            }
            if (cust && cur.StartsWith("P"))
            {
                long rid = long.Parse(cur.Substring(1), System.Globalization.CultureInfo.InvariantCulture);
                menu.Items.Add(new ToolStripSeparator());
                var rc = new ToolStripMenuItem("طباعة إيصال الدفعة");
                rc.Click += (a, b) => InvoicePrinter.PrintPayment(this, rid);
                menu.Items.Add(rc);
            }
            // دفعة: تعديل (المبلغ، الملاحظة، الزبون) أو حذف، لمن يملك الصلاحية. الدفعة المسجّلة مع فاتورة يرفضها PaymentEdit ويشرح السبب.
            if (cur.StartsWith("P") && Session.Can(Perm.EditPayments))
            {
                long pid = long.Parse(cur.Substring(1), System.Globalization.CultureInfo.InvariantCulture);
                menu.Items.Add(new ToolStripSeparator());
                var ed = new ToolStripMenuItem("تعديل الدفعة…");
                ed.Click += (a, b) => { if (PaymentEdit.Edit(this, pid)) Fill(cur); };
                menu.Items.Add(ed);
                var de = new ToolStripMenuItem("حذف الدفعة…");
                de.Click += (a, b) => { if (PaymentEdit.Delete(this, pid)) Fill(null); };
                menu.Items.Add(de);
            }
            menu.Items.Add(new ToolStripSeparator());
            var wa = new ToolStripMenuItem("إرسال الكشف على واتساب");
            wa.Click += (a, b) => SendWhatsApp();
            menu.Items.Add(wa);
            var pr = new ToolStripMenuItem("طباعة الكشف");
            pr.Click += (a, b) => PrintStatement(false);
            menu.Items.Add(pr);
            var pv = new ToolStripMenuItem("معاينة الطباعة");
            pv.Click += (a, b) => PrintStatement(true);
            menu.Items.Add(pv);
        }

        /// <summary>يطوي من أول سطر محدد إلى آخر سطر محدد. أي طيّة قديمة تتداخل معه تُدمج فيه (لا طيّات متداخلة).</summary>
        void FoldSelected()
        {
            int lo, hi;
            SelectedRange(out lo, out hi);
            if (hi <= lo) { UI.Warn(this, "حدّد سطرين أو أكثر (اسحب بالفأرة أو Shift مع الكبس) ثم اختر طيّ الأسطر المحددة."); return; }
            foreach (var f in folds.ToList())
                if (f.A <= hi && f.B >= lo)
                {
                    lo = Math.Min(lo, f.A); hi = Math.Max(hi, f.B);
                    Db.Exec("DELETE FROM StatementFolds WHERE Id=@p0", f.Id);
                    openFolds.Remove(f.Id);
                }
            Db.Exec("INSERT INTO StatementFolds(CustomerId, FromKey, ToKey) VALUES(@p0,@p1,@p2)", id, all[lo].Key, all[hi].Key);
            long newId = Convert.ToInt64(Db.Scalar("SELECT MAX(Id) FROM StatementFolds WHERE CustomerId=@p0", id));
            Fill(FoldPrefix + newId);
        }

        void Unfold(string key)
        {
            int a, b;
            string first = RangeOf(key, out a, out b) ? all[a].Key : null;
            long fid = long.Parse(key.Substring(FoldPrefix.Length));
            Db.Exec("DELETE FROM StatementFolds WHERE Id=@p0", fid);
            openFolds.Remove(fid);
            Fill(first);
        }

        // ---------------- واتساب ----------------

        /// <summary>صورة الكشف كما يظهر الآن: الأسطر المطوية سطر واحد، ورؤوس الطيّات المفتوحة لا تُرسل (أسطرها ظاهرة).</summary>
        void SendWhatsApp()
        {
            string phone = Convert.ToString(Db.Scalar("SELECT IFNULL(Phone,'') FROM Customers WHERE Id=@p0", id));
            using (var img = WhatsApp.StatementImage(name, ImageRows(), finalSyp))
                WhatsApp.Send(this, img, phone, "كشف حساب " + name, "كشف " + name);
        }

        /// <summary>طباعة الكشف كما يظهر (مثل صورة واتساب) على طابعة الإيصالات.</summary>
        void PrintStatement(bool preview, IWin32Window owner = null)
        {
            var rows = ImageRows();
            if (rows.Count == 0) { UI.Info(owner ?? this, "لا توجد حركات في هذا الكشف."); return; }
            StatementPrinter.Print(owner ?? this, name, rows, finalSyp, preview);
        }

        /// <summary>
        /// يطبع كشف حساب الزبون مباشرة دون فتح الشاشة، كما يطبعه زر «طباعة الكشف» (نفس الطيّات والإخفاء).
        /// يُعرض بعد تعديل دفعة (PaymentEdit). الدفعة الجديدة تطبع إيصالها: InvoicePrinter.PrintPayment.
        /// </summary>
        public static void PrintCustomer(IWin32Window owner, int customerId, string name)
        {
            using (var f = new StatementForm("C", customerId, name))
                f.PrintStatement(false, owner);
        }

        /// <summary>
        /// أصناف كل فواتير هذا الزبون، مفتاحها رقم الفاتورة، بصيغة سطر الكشف: "الاسم × الكمية" والمجموع.
        /// الهدية: "هدية" بدل المبلغ. الخصم سطر أخير بالسالب، كي يساوي مجموع الأسطر قيمة الفاتورة.
        /// </summary>
        Dictionary<long, List<string[]>> SaleItems()
        {
            var map = new Dictionary<long, List<string[]>>();
            foreach (DataRow r in Db.Query(
                "SELECT si.SaleId + 0 AS sid, si.Name, si.Qty, si.UnitPrice, IFNULL(si.Gift,0) AS Gift FROM SaleItems si " +
                "JOIN Sales s ON s.Id = si.SaleId WHERE s.CustomerId=@p0 ORDER BY si.SaleId, si.Id", id).Rows)
            {
                long sid = Convert.ToInt64(r["sid"]);
                List<string[]> list;
                if (!map.TryGetValue(sid, out list)) map[sid] = list = new List<string[]>();
                double q = Db.D(r["Qty"]), p = Db.D(r["UnitPrice"]);
                string n = Convert.ToString(r["Name"]);
                bool gift = Db.D(r["Gift"]) == 1;
                if (gift && n.EndsWith(" (هدية)")) n = n.Substring(0, n.Length - " (هدية)".Length);
                if (Math.Abs(q - 1) > 0.0001) n += " × " + q.ToString("0.##");
                list.Add(new[] { n, gift ? "هدية" : (q * p).ToString(Money.Format) });
            }
            foreach (DataRow r in Db.Query("SELECT Id + 0 AS sid, Discount FROM Sales WHERE CustomerId=@p0 AND IFNULL(Discount,0) > 0", id).Rows)
            {
                List<string[]> list;
                if (map.TryGetValue(Convert.ToInt64(r["sid"]), out list))
                    list.Add(new[] { "خصم", "-" + Db.D(r["Discount"]).ToString(Money.Format) });
            }
            return map;
        }

        internal List<WhatsApp.StmtRow> ImageRows()
        {
            var items = SaleItems();
            var rows = new List<WhatsApp.StmtRow>();
            foreach (DataRow r in ((DataTable)grid.DataSource).Rows)
            {
                string k = Convert.ToString(r[CKey]);
                bool fold = IsFoldKey(k);
                // سطر «حساب مُصفّى سابق» لا يُطبع ولا يُرسل: رصيده صفر، فالكشف يبدأ من أول حركة بعد التصفير
                if (r[CBalSyp] is DBNull || k == AutoKey) continue;
                var row = new WhatsApp.StmtRow
                {
                    Date = Convert.ToString(r[CDate]),
                    Text = fold ? Convert.ToString(r[CImg]) : Convert.ToString(r[CText]),
                    Debit = Db.D(r[CDebit]), Credit = Db.D(r[CPaid]), Balance = Db.D(r[CBalSyp]), Fold = fold
                };
                List<string[]> its;
                if (k.StartsWith("S") && items.TryGetValue(Convert.ToInt64(r[CNum]), out its)) row.Items = its;
                rows.Add(row);
            }
            // الحساب انصفّى بآخر حركة: كل الكشف مطوي في «مُصفّى سابق» فلا يبقى ما يُطبع. نطبع الدورة التي انصفّت للتو.
            if (rows.Count == 0) rows = SettledCycleRows(items);
            return rows;
        }

        /// <summary>
        /// آخر دورة انصفّت: من أول حركة بعد التصفير الذي قبلها حتى آخر حركة (رصيدها صفر)، كل سطر وحده بأصناف فاتورته.
        /// وصل للزبون بما صفّى. الفواتير النقدية تتبع خيار إظهارها كما في الشاشة.
        /// </summary>
        List<WhatsApp.StmtRow> SettledCycleRows(Dictionary<long, List<string[]>> items)
        {
            var rows = new List<WhatsApp.StmtRow>();
            var vis = all.FindAll(l => !l.Cash || chkCash.Checked);
            Func<int, bool> zero = i => Math.Abs(vis[i].RunSyp) < 0.005;
            int end = vis.Count - 1;
            if (end < 0 || !zero(end)) return rows;

            // آخر حركة غيّرت الرصيد (قد تليها أسطر رصيدها صفر)، ثم نرجع منها إلى ما بعد التصفير السابق
            int last = end;
            while (last > 0 && zero(last - 1)) last--;
            int start = last;
            while (start > 0 && !zero(start - 1)) start--;

            for (int i = start; i <= end; i++)
            {
                var l = vis[i];
                var row = new WhatsApp.StmtRow { Date = l.Date, Text = l.Text, Debit = l.Debit, Credit = l.Credit, Balance = l.RunSyp };
                List<string[]> its;
                if (l.Key.StartsWith("S") && items.TryGetValue(l.Inv, out its)) row.Items = its;
                rows.Add(row);
            }
            return rows;
        }
    }
}
