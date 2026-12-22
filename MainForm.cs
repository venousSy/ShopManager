using System;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ShopManager
{
    public class MainForm : Form
    {
        readonly Label lblTitle = new Label();
        readonly Label lblToday = new Label();
        bool closingAfterHandover;

        public MainForm()
        {
            UI.Rtl(this);
            Text = "برنامج إدارة المحل";
            WindowState = FormWindowState.Maximized;
            KeyPreview = true;

            lblTitle.Dock = DockStyle.Top;
            lblTitle.Height = 80;
            lblTitle.TextAlign = ContentAlignment.MiddleCenter;
            lblTitle.Font = new Font("Segoe UI", 26, FontStyle.Bold);
            lblTitle.BackColor = Color.FromArgb(31, 78, 120);
            lblTitle.ForeColor = Color.White;

            lblToday.Dock = DockStyle.Top;
            lblToday.Height = 52;
            lblToday.TextAlign = ContentAlignment.MiddleCenter;
            lblToday.Font = new Font("Segoe UI", 13, FontStyle.Bold);
            lblToday.BackColor = Color.FromArgb(221, 235, 247);

            panel = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8, 20, 8, 10), WrapContents = true };   // بلا AutoScroll: يُفسد مواضع النقر مع الاتجاه العربي
            // كل زر مربوط بصلاحية (null = متاح للجميع). الزر غير المسموح يُخفى ومفتاحه لا يعمل.
            AddBtn(panel, "فاتورة بيع  (F1)", Color.FromArgb(31, 78, 120), Perm.Sell, Keys.F1, OpenSale);
            AddBtn(panel, "فاتورة مشتريات  (F2)", Color.FromArgb(55, 86, 35), Perm.Purchases, Keys.F2, () => Open(new InvoiceForm(false)));
            AddBtn(panel, "الأصناف والمخزون  (F3)", Color.FromArgb(127, 96, 0), Perm.Products, Keys.F3, () => Open(new ProductsForm()));
            AddBtn(panel, "المصاريف  (F4)", Color.FromArgb(150, 60, 30), Perm.Expenses, Keys.F4, () => Open(new ExpensesForm()));
            AddBtn(panel, "الديون والمدفوعات  (F5)", Color.FromArgb(90, 50, 120), Perm.Payments, Keys.F5, () => Open(new DebtsForm()));
            AddBtn(panel, "الزبائن  (F8)", Color.FromArgb(0, 90, 160), Perm.Parties, Keys.F8, () => Open(new PartiesForm(true)));
            AddBtn(panel, "الموردون  (F9)", Color.FromArgb(120, 80, 20), Perm.Parties, Keys.F9, () => Open(new PartiesForm(false)));
            AddBtn(panel, "سجل فواتير المبيعات", Color.FromArgb(20, 80, 130), Perm.Sell, Keys.None, () => Open(new InvoicesLogForm(true)));
            AddBtn(panel, "سجل فواتير المشتريات", Color.FromArgb(70, 100, 40), Perm.Purchases, Keys.None, () => Open(new InvoicesLogForm(false)));
            AddBtn(panel, "مرتجعات المبيعات", Color.FromArgb(150, 90, 30), Perm.SaleReturns, Keys.None, () => Open(new ReturnsForm(true, 0)));
            AddBtn(panel, "مرتجعات المشتريات", Color.FromArgb(110, 90, 30), Perm.PurchaseReturns, Keys.None, () => Open(new ReturnsForm(false, 0)));
            AddBtn(panel, "النواقص", Color.FromArgb(160, 40, 40), null, Keys.None, () => Open(new ShortagesForm()));
            AddBtn(panel, "ربط الباركود", Color.FromArgb(60, 60, 140), Perm.Products, Keys.None, () => Open(new BarcodeLinkForm()));
            AddBtn(panel, "أصناف تنتظر الإدخال", Color.FromArgb(170, 100, 0), Perm.Products, Keys.None, () => Open(new PendingProductsForm()));
            AddBtn(panel, "الصلاحية", Color.FromArgb(190, 90, 20), null, Keys.None, () => Open(new ExpiryForm()));
            AddBtn(panel, "العروض", Color.FromArgb(46, 140, 70), Perm.Offers, Keys.None, () => Open(new OffersForm()));
            AddBtn(panel, "الخسائر", Color.FromArgb(150, 50, 50), Perm.Losses, Keys.None, () => Open(new LossesForm()));
            AddBtn(panel, "الأصول الثابتة", Color.FromArgb(110, 80, 40), Perm.Assets, Keys.None, () => Open(new AssetsForm()));
            AddBtn(panel, "الشركاء", Color.FromArgb(30, 90, 70), Perm.Partners, Keys.None, () => Open(new PartnersForm()));
            AddBtn(panel, "الإقفال الشهري", Color.FromArgb(20, 100, 90), Perm.Partners, Keys.None, () => Open(new ClosingForm()));
            AddBtn(panel, "الجرد", Color.FromArgb(90, 110, 40), Perm.Stocktake, Keys.None, () => Open(new StocktakeForm()));
            AddBtn(panel, "أصناف بلا سعر شراء", Color.FromArgb(140, 70, 20), Perm.Profits, Keys.None, () => Open(new NoCostForm()));
            AddBtn(panel, "أفضل الأصناف للفترة", Color.FromArgb(40, 120, 70), Perm.Profits, Keys.None, () => Open(new TopItemsForm()));
            AddBtn(panel, "التقارير والأرباح  (F6)", Color.FromArgb(0, 110, 110), Perm.Profits, Keys.F6, () => Open(new ReportsForm()));
            AddBtn(panel, "تقارير الأداء", Color.FromArgb(30, 110, 150), Perm.Reports, Keys.None, () => Open(new PerformanceForm()));
            AddBtn(panel, "الإعدادات  (F7)", Color.FromArgb(80, 80, 80), Perm.Admin, Keys.F7, () => Open(new SettingsForm()));
            AddBtn(panel, "سجل الورديات", Color.FromArgb(100, 40, 90), Perm.Profits, Keys.None, () => Open(new ShiftsLogForm()));
            AddBtn(panel, "سجل التعديلات", Color.FromArgb(70, 70, 110), Perm.Audit, Keys.None, () => Open(new AuditLogForm()));
            bool sync = SyncConfig.Load().Enabled;
            if (sync) AddBtn(panel, "تقرير الاستلام", Color.FromArgb(30, 100, 90), null, Keys.None, () => Open(new HandoverReportForm()));
            AddBtn(panel, sync ? "إغلاق الوردية وتسليم" : "إغلاق الوردية", Color.FromArgb(150, 30, 60), Perm.Staff, Keys.None, () =>
            {
                // يُقرأ عند الضغط لا عند فتح البرنامج: قد يُختار مجلد المزامنة من الإعدادات أثناء التشغيل
                if (Shift.Close(this) && SyncConfig.Load().Enabled) { closingAfterHandover = true; Close(); }
            });
            // زر تبديل المستخدم في الشريط العلوي (يبقى ظاهراً مهما كان عدد الأزرار)
            var btnSwitch = new Button
            {
                Text = "تبديل المستخدم", Dock = DockStyle.Left, Width = 200,
                Font = new Font("Segoe UI", 12, FontStyle.Bold), FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(45, 100, 150), ForeColor = Color.White
            };
            btnSwitch.Click += (a, e) => SwitchUser();
            lblTitle.Controls.Add(btnSwitch);
            ApplyPermissions();
            panel.SizeChanged += (a, b) => FitButtons();
            // عند إغلاق البرنامج والجهاز ما زال مستلماً: تذكير بالتسليم كي لا ينتظر الجهاز الآخر
            FormClosing += (a, e) =>
            {
                // وضع الخلفية: زر الإغلاق يخفي البرنامج قرب الساعة ليبقى الماسح يعمل.
                // الإغلاق النهائي من قائمة الأيقونة، أو بإغلاق الوردية، أو عند إطفاء ويندوز.
                if (e.CloseReason == CloseReason.UserClosing && !exitRequested && !closingAfterHandover && BackgroundMode.Enabled)
                {
                    e.Cancel = true;
                    HideToTray();
                    return;
                }
                if (closingAfterHandover || Session.ReadOnly || !SyncConfig.Load().Enabled || !SyncConfig.Load().Handover().LoadState().Holding) return;
                var ans = MessageBox.Show(this, "لم تُسلّم الوردية بعد، فلن يستطيع الجهاز الآخر العمل حتى تسلّمها.\n\nنعم: إغلاق الوردية وتسليم الآن\nلا: إغلاق البرنامج دون تسليم (يتابع هذا الجهاز لاحقاً)",
                    "تسليم الوردية", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1,
                    MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
                if (ans == DialogResult.Cancel) { e.Cancel = true; return; }
                if (ans == DialogResult.Yes && !Shift.Close(this)) e.Cancel = true;
            };

            Controls.Add(panel);
            Controls.Add(lblToday);
            Controls.Add(lblTitle);

            KeyDown += (a, b) =>
            {
                foreach (var e in entries)
                    if (e.Key != Keys.None && e.Key == b.KeyCode)
                    {
                        b.Handled = true;
                        if (Session.CanOpen(e.Perm)) Run(e.Act);
                        break;
                    }
            };
            RefreshHeader();
            Shown += (a, b) =>
            {
                // بعد الاستلام من الجهاز الآخر: يظهر فوراً ما باعه وكم الصافي والربح
                if (Shift.JustReceived) { Shift.JustReceived = false; try { Open(new HandoverReportForm()); } catch (Exception ex) { UI.Warn(this, "تعذّر فتح تقرير الاستلام: " + ex.Message); } }
                CheckStaleDebts();
            };
            SetupTray();

            // كشف أرصدة الزبائن اليومي (الساعة 23:15 بتوقيت البرنامج افتراضياً). يعمل والبرنامج مخفي قرب الساعة أيضاً.
            var dailyTimer = new System.Windows.Forms.Timer { Interval = 30000 };
            dailyTimer.Tick += (a, b) => { try { DailyBalances.Tick(); } catch { } };
            Shown += (a, b) => { dailyTimer.Start(); try { DailyBalances.Tick(); } catch { } };
            FormClosed += (a, b) => dailyTimer.Dispose();
        }

        // ---------------- الماسح والخلفية ----------------
        NotifyIcon tray;
        bool exitRequested, trayTipShown;

        void SetupTray()
        {
            var menu = new ContextMenuStrip { RightToLeft = RightToLeft.Yes };
            menu.Items.Add("فتح البرنامج", null, (a, b) => RestoreFromTray());
            menu.Items.Add("فاتورة بيع جديدة", null, (a, b) => { RestoreFromTray(); if (Session.Can(Perm.Sell)) OpenSale(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("إغلاق البرنامج نهائياً", null, (a, b) => { exitRequested = true; RestoreFromTray(); Close(); exitRequested = false; });
            Icon icon = null;
            try { icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            tray = new NotifyIcon { Icon = icon ?? SystemIcons.Application, ContextMenuStrip = menu, Visible = true };
            tray.DoubleClick += (a, b) => RestoreFromTray();
            ScanRouter.Tray = tray;
            ScannerService.StatusChanged += UpdateTrayText;
            FormClosed += (a, b) =>
            {
                ScannerService.StatusChanged -= UpdateTrayText;
                ScannerService.Stop();
                tray.Visible = false;
                tray.Dispose();
            };
            UpdateTrayText();
            ScannerService.Start();
        }

        void UpdateTrayText()
        {
            if (InvokeRequired) { BeginInvoke(new Action(UpdateTrayText)); return; }
            if (tray == null) return;
            string p = ScannerService.PortName;
            tray.Text = "برنامج المحل - " + (p != null ? "الماسح متصل (" + p + ")" : "الماسح غير متصل بوضع USB CDC");
        }

        void HideToTray()
        {
            Hide();
            if (trayTipShown) return;
            trayTipShown = true;
            tray.BalloonTipTitle = "البرنامج ما زال يعمل";
            tray.BalloonTipText = "امسح أي سلعة لتُفتح فاتورة بيع. للإغلاق النهائي: انقر الأيقونة بالزر الأيمن ← إغلاق البرنامج نهائياً.";
            tray.BalloonTipIcon = ToolTipIcon.Info;
            tray.ShowBalloonTip(5000);
        }

        void RestoreFromTray() { ShowFromTray(); }

        /// <summary>يُظهر الشاشة الرئيسية أمام المستخدم سواء كانت مخفية قرب الساعة أو مصغّرة أو خلف نافذة أخرى.</summary>
        public void ShowFromTray()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Maximized;
            Foreground.Bring(this);
        }

        /// <summary>تفتح نافذة (مثل فواتير البيع) من الماسح والشاشة الرئيسية مخفية قرب الساعة.</summary>
        public void ShowPageFromTray(Form f)
        {
            Open(f);
        }

        /// <summary>عند فتح البرنامج: ينبّه إلى الديون التي مضى عليها أكثر من N يوم بلا حركة ويجمّدها.</summary>
        void CheckStaleDebts()
        {
            if (Session.ReadOnly) return;     // التجميد يكتب في الزبائن: يتم عند دخول أول موظف
            try
            {
                DataTable t = Db.FreezeStaleDebts();
                if (t.Rows.Count > 0)
                {
                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine("تنبيه: " + t.Rows.Count + " دين مضى عليه أكثر من " + Db.FreezeDays + " يوماً بلا أي حركة. نُقل إلى قائمة الديون المجمّدة:");
                    sb.AppendLine();
                    int n = 0;
                    foreach (DataRow r in t.Rows)
                    {
                        if (n++ >= 15) { sb.AppendLine("... وغيرها"); break; }
                        sb.AppendLine("• " + r["Name"] + " : " + Db.D(r["Bal"]).ToString(Money.Format) + " ل.س (آخر حركة " + r["LastDate"] + ")");
                    }
                    sb.AppendLine();
                    sb.AppendLine("تجدها في: الديون والمدفوعات ← ديون مجمّدة. وتعود جارية تلقائياً عند أي بيع أو دفعة.");
                    UI.Warn(this, sb.ToString());
                }
            }
            catch { }
            RefreshHeader();
        }

        sealed class Entry { public Button Btn; public string Perm; public Keys Key; public Action Act; }
        readonly System.Collections.Generic.List<Entry> entries = new System.Collections.Generic.List<Entry>();
        readonly FlowLayoutPanel panel;

        void AddBtn(FlowLayoutPanel p, string text, Color color, string perm, Keys key, Action act)
        {
            var b = new Button
            {
                Text = text, Width = 250, Height = 100, Margin = new Padding(12),
                Font = new Font("Segoe UI", 15, FontStyle.Bold),
                BackColor = color, ForeColor = Color.White, FlatStyle = FlatStyle.Flat
            };
            b.Click += (a, e) => Run(act);
            p.Controls.Add(b);
            entries.Add(new Entry { Btn = b, Perm = perm, Key = key, Act = act });
        }

        /// <summary>يُظهر فقط أزرار الصفحات المسموحة للمستخدم الحالي.</summary>
        void ApplyPermissions()
        {
            foreach (var e in entries) e.Btn.Visible = Session.CanOpen(e.Perm);
            FitButtons();
        }

        /// <summary>
        /// يختار عدد الأعمدة ومقاس الأزرار والخط لتظهر كل الأزرار المسموحة دون تمرير، مهما زاد عددها أو صغرت الشاشة.
        /// المقاس الأكبر 250×100 (الشكل المعتاد)، ويصغر فقط عند الحاجة.
        /// </summary>
        void FitButtons()
        {
            if (WindowState == FormWindowState.Minimized) return;
            var shown = entries.FindAll(e => Session.CanOpen(e.Perm));
            int w = panel.ClientSize.Width - panel.Padding.Horizontal - 2, h = panel.ClientSize.Height - panel.Padding.Vertical - 2;
            if (shown.Count == 0 || w < 200 || h < 100) return;
            const int MaxW = 250, MaxH = 100;
            double best = 0; int bw = 0, bh = 0, gap = 0;
            foreach (int m in new[] { 12, 8, 5, 3 })
                for (int cols = 1; cols <= shown.Count; cols++)
                {
                    int rows = (shown.Count + cols - 1) / cols;
                    int cw = Math.Min(MaxW, w / cols - 2 * m), ch = Math.Min(MaxH, h / rows - 2 * m);
                    if (cw < 60 || ch < 24) continue;
                    double score = Math.Min(cw / (double)MaxW, ch / (double)MaxH);
                    if (score > best + 0.03) { best = score; bw = cw; bh = ch; gap = m; }
                }
            if (bw == 0) return;
            float size = 15f;
            for (; size > 8f; size -= 0.5f)
                using (var f = new Font("Segoe UI", size, FontStyle.Bold))
                    if (shown.TrueForAll(e => TextFits(e.Btn.Text, f, bw - 14, bh - 10))) break;
            var font = new Font("Segoe UI", size, FontStyle.Bold);
            panel.SuspendLayout();
            foreach (var e in entries) { e.Btn.Margin = new Padding(gap); e.Btn.Size = new Size(bw, bh); e.Btn.Font = font; }
            panel.ResumeLayout(true);
        }

        /// <summary>النص يدخل في الزر: لا كلمة أعرض منه (كي لا تنقسم)، والأسطر لا تتجاوز ارتفاعه.</summary>
        static bool TextFits(string text, Font f, int w, int h)
        {
            foreach (string word in text.Split(' ')) if (TextRenderer.MeasureText(word, f).Width > w) return false;
            return TextRenderer.MeasureText(text, f, new Size(w, 0), TextFormatFlags.WordBreak).Height <= h;
        }

        /// <summary>يغلق كل الصفحات المفتوحة ويعرض شاشة الدخول لمستخدم آخر.</summary>
        void SwitchUser()
        {
            foreach (Form f in new System.Collections.Generic.List<Form>(Application.OpenForms.Cast<Form>()))
            {
                if (f == this) continue;
                f.Close();
                if (!f.IsDisposed && f.Visible) { UI.Warn(this, "أغلق الصفحات المفتوحة أولاً (يوجد عمل لم يُحفظ)."); return; }
            }
            Hide();
            bool ok = LoginForm.Run();
            if (!ok) { closingAfterHandover = false; exitRequested = true; Close(); return; }
            Show();
            ApplyPermissions();
            RefreshHeader();
        }

        /// <summary>يفتح الصفحة في نافذة مستقلة (يمكن تصغيرها وفتح صفحات أخرى معها).</summary>
        void Open(Form f)
        {
            UI.ShowPage(f, RefreshHeader);
        }

        /// <summary>فاتورة بيع: إن كانت نافذة الفواتير مفتوحة يُضاف إليها تبويب لزبون جديد بدل نافذة ثانية.</summary>
        void OpenSale()
        {
            var open = Application.OpenForms.OfType<SalesTabsForm>().FirstOrDefault();
            if (open != null) open.BringUpWithNewInvoice();
            else Open(new SalesTabsForm());
        }

        void Run(Action act)
        {
            act();
            RefreshHeader();
        }

        void RefreshHeader()
        {
            lblTitle.Text = Db.Get("shop_name");
            string today = Clock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            double sales = Db.D(Db.Scalar("SELECT IFNULL(SUM(Net),0) FROM Sales WHERE substr(Date,1,10)=@p0", today));
            long count = Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM Sales WHERE substr(Date,1,10)=@p0", today));
            double cogs = Db.D(Db.Scalar("SELECT IFNULL(SUM(si.Qty*si.UnitCost),0) FROM SaleItems si JOIN Sales s ON s.Id=si.SaleId WHERE substr(s.Date,1,10)=@p0", today));
            long overLimit = Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM (" + Sql.CustomerBaseSql() + ") WHERE Archived=0 AND Bal>" + Db.DebtLimit.ToString(CultureInfo.InvariantCulture)));
            long expiring = 0, pending = 0;
            try { expiring = ExpiryUtil.CountAlerts(); } catch { }
            try { if (Session.Can(Perm.Products)) pending = PendingProducts.Count(); } catch { }
            int offers = 0;
            try { offers = Offers.ActiveNow(); } catch { }
            long negative = 0; string countAlert = "";
            try { if (Session.Can(Perm.Products) || Session.Can(Perm.Stocktake)) negative = Stocktake.NegativeStock(); } catch { }
            try { if (Session.Can(Perm.Stocktake)) countAlert = Stocktake.FullCountAlert(); } catch { }
            int recDue = 0;
            try { if (Session.Can(Perm.Expenses)) recDue = Recurring.DueCount(); } catch { }
            string closeAlert = "";
            try { if (Session.CanOpen(Perm.Partners)) closeAlert = MonthClose.Alert(); } catch { }
            lblToday.Text = (Session.User != null ? "المستخدم: " + Session.User.Name + "   |   " : "") +
                            (overLimit > 0 ? "⚠ ديون فوق الحد: " + overLimit + "   |   " : "") +
                            (expiring > 0 ? "⚠ صلاحية: " + expiring + " صنف   |   " : "") +
                            (pending > 0 ? "⚠ تنتظر الإدخال: " + pending + " صنف   |   " : "") +
                            (negative > 0 ? "⚠ مخزون سالب: " + negative + " صنف   |   " : "") +
                            (countAlert != "" ? "⚠ " + countAlert + "   |   " : "") +
                            (recDue > 0 ? "⚠ مصاريف دورية مستحقة: " + recDue + "   |   " : "") +
                            (closeAlert != "" ? "⚠ " + closeAlert + "   |   " : "") +
                            (offers > 0 ? "عروض فعّالة الآن: " + offers + "   |   " : "") +"اليوم:  مبيعات " + sales.ToString(Money.Format) + " ل.س   |   فواتير " + count +
                            (Session.Can(Perm.Profits) ? "   |   ربح تقريبي " + (sales - cogs).ToString(Money.Format) + " ل.س" : "") +
                            "   |   سعر الصرف " + Db.Rate.ToString("0.##", CultureInfo.InvariantCulture);
        }
    }
}
