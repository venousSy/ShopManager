using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>إعدادات هذا الجهاز فقط (لا تنتقل مع ملف البيانات): مجلد المزامنة واسم الجهاز.</summary>
    public class SyncConfig
    {
        public string Folder { get; set; } = "";
        public string Machine { get; set; } = Environment.MachineName;

        public static string FilePath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sync_config.json"); } }
        public static string StatePath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sync_state.json"); } }
        public bool Enabled { get { return !string.IsNullOrWhiteSpace(Folder); } }

        public static SyncConfig Load()
        {
            try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<SyncConfig>(File.ReadAllText(FilePath)) ?? new SyncConfig(); }
            catch { }
            return new SyncConfig();
        }

        public void Save() { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }

        public Handover Handover() { return new Handover(Db.DbPath, StatePath, Folder, Machine); }
    }

    /// <summary>الوردية: تقرير ما جرى منذ بدايتها (بأرقام الحركات لا بالوقت، فلا تختلط ورديتان في اليوم نفسه) وإغلاقها.</summary>
    public static class Shift
    {
        static readonly string[] Tables = { "Sales", "Payments", "Expenses", "SaleReturns", "Purchases", "PurchaseReturns", "PartnerMoves", "FixedAssets" };

        static Handover.LocalState State(SyncConfig cfg) { return cfg.Handover().LoadState(); }

        /// <summary>استُلمت نسخة جديدة من الجهاز الآخر عند هذا التشغيل: تفتح الشاشة الرئيسية تقرير الاستلام.</summary>
        public static bool JustReceived;
        /// <summary>حدث الاستلام لسجل التعديلات: [اسم الحدث، التفاصيل]، أو null إن لم يُستلم ملف جديد.</summary>
        public static string[] ReceiveNote;

        /// <summary>يبدأ وردية جديدة: يسجّل آخر رقم في كل جدول، فكل ما بعده يُحسب على هذه الوردية.</summary>
        public static void Begin(SyncConfig cfg)
        {
            var h = cfg.Handover();
            var s = h.LoadState();
            s.ShiftStart = Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            s.Marks = new Dictionary<string, long>();
            foreach (string t in Tables) s.Marks[t] = Convert.ToInt64(Db.Scalar("SELECT IFNULL(MAX(Id),0) FROM " + t));
            h.SaveState(s);
        }

        /// <summary>يبدأ وردية إن لم تكن هناك وردية مفتوحة على هذا الجهاز.</summary>
        public static void EnsureStarted(SyncConfig cfg)
        {
            if (string.IsNullOrEmpty(State(cfg).ShiftStart)) Begin(cfg);
        }

        public class Report
        {
            public string Start;
            public long Invoices;
            public double NetSales, SalesPaid, CustomerPayments, SupplierPayments, PurchasesPaid, Expenses, SaleRefunds, PurchaseRefunds, PartnerCash, AssetsCash;
            public double ExpectedCash { get { return SalesPaid + CustomerPayments - SupplierPayments - PurchasesPaid - Expenses - SaleRefunds + PurchaseRefunds + PartnerCash + AssetsCash; } }
        }

        public static Report Build(SyncConfig cfg)
        {
            var s = State(cfg);
            Func<string, long> m = t => s.Marks != null && s.Marks.ContainsKey(t) ? s.Marks[t] : 0;
            Func<string, string, double> sum = (sql, t) => Db.D(Db.Scalar(sql, m(t)));
            return new Report
            {
                Start = s.ShiftStart ?? "",
                Invoices = Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM Sales WHERE Id>@p0", m("Sales"))),
                NetSales = sum("SELECT IFNULL(SUM(Net),0) FROM Sales WHERE Id>@p0", "Sales"),
                SalesPaid = sum("SELECT IFNULL(SUM(Paid),0) FROM Sales WHERE Id>@p0", "Sales"),
                CustomerPayments = sum("SELECT IFNULL(SUM(Amount),0) FROM Payments WHERE PartyType='C' AND IFNULL(WriteOff,0)=0 AND Id>@p0", "Payments"),
                SupplierPayments = sum("SELECT IFNULL(SUM(CASE WHEN IFNULL(Currency,'SYP')='USD' THEN Amount*IFNULL(Rate,1) ELSE Amount END),0) FROM Payments WHERE PartyType='S' AND Id>@p0", "Payments"),
                PurchasesPaid = sum("SELECT IFNULL(SUM(PaidSYP),0) FROM Purchases WHERE Id>@p0", "Purchases"),
                Expenses = sum("SELECT IFNULL(SUM(Amount),0) FROM Expenses WHERE IFNULL(PaidBy,0)=0 AND Id>@p0", "Expenses"),
                SaleRefunds = sum("SELECT IFNULL(SUM(RefundCash),0) FROM SaleReturns WHERE Id>@p0", "SaleReturns"),
                PurchaseRefunds = sum("SELECT IFNULL(SUM(CASE WHEN IFNULL(Currency,'SYP')='USD' THEN RefundCash*IFNULL(Rate,1) ELSE RefundCash END),0) FROM PurchaseReturns WHERE Id>@p0", "PurchaseReturns"),
                // إيداع/سحب الشركاء من الصندوق. وردية بدأت قبل وجود الجدول (لا علامة له): بالوقت منذ بدايتها
                PartnerCash = s.Marks != null && s.Marks.ContainsKey("PartnerMoves")
                    ? sum("SELECT IFNULL(SUM((" + Partners.CashSign + ")*" + Partners.SypExpr + "),0) FROM PartnerMoves WHERE Cash=1 AND Id>@p0", "PartnerMoves")
                    : Db.D(Db.Scalar("SELECT IFNULL(SUM((" + Partners.CashSign + ")*" + Partners.SypExpr + "),0) FROM PartnerMoves WHERE Cash=1 AND Date>=@p0", s.ShiftStart ?? "")),
                // الأصول الثابتة: − ما اشتُري من الصندوق (بالرقم، أو بالوقت لوردية بدأت قبل الجدول) + ثمن ما بيع خلال الوردية (بالوقت)
                AssetsCash = -(s.Marks != null && s.Marks.ContainsKey("FixedAssets")
                    ? sum("SELECT IFNULL(SUM(" + Assets.SypExpr + "),0) FROM FixedAssets WHERE PaidBy=0 AND Id>@p0", "FixedAssets")
                    : Db.D(Db.Scalar("SELECT IFNULL(SUM(" + Assets.SypExpr + "),0) FROM FixedAssets WHERE PaidBy=0 AND Date>=@p0", s.ShiftStart ?? "")))
                    + Db.D(Db.Scalar("SELECT IFNULL(SUM(DisposeSyp),0) FROM FixedAssets WHERE DisposedAt IS NOT NULL AND DisposedAt>=@p0", s.ShiftStart ?? "")),
            };
        }

        /// <summary>يسجّل الوردية في جدول Shifts (ينتقل مع ملف البيانات، فيراه صاحب المحل من أي جهاز).</summary>
        public static void Record(SyncConfig cfg, Report r, double? counted)
        {
            string now = Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            // نطاق أرقام كل جدول في هذه الوردية: (آخر رقم قبلها، آخر رقم الآن]
            var s = State(cfg);
            var parts = new List<string>();
            foreach (string t in Tables)
            {
                long from = s.Marks != null && s.Marks.ContainsKey(t) ? s.Marks[t] : 0;
                long to = Convert.ToInt64(Db.Scalar("SELECT IFNULL(MAX(Id),0) FROM " + t));
                parts.Add(t + "=" + from + "-" + to);
            }
            // محاولة تسليم سابقة فشلت سجّلت هذه الوردية نفسها (البداية نفسها): نستبدلها ولا نكرّرها
            if (!string.IsNullOrEmpty(r.Start))
                Db.Exec("DELETE FROM Shifts WHERE Machine=@p0 AND StartAt=@p1", cfg.Machine, r.Start);
            Db.Exec("INSERT INTO Shifts(Machine,StartAt,EndAt,Invoices,NetSales,CashExpected,CashCounted,Marks) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7)",
                cfg.Machine, r.Start, now, r.Invoices, Money.R(r.NetSales), Money.R(r.ExpectedCash), counted.HasValue ? (object)Money.R(counted.Value) : null, string.Join(";", parts));
        }

        // ---------------- الواجهة ----------------

        /// <summary>عند تشغيل البرنامج: استلام ملف البيانات إن كانت المزامنة مفعّلة. يعيد false لإغلاق البرنامج.</summary>
        public static bool Startup()
        {
            var cfg = SyncConfig.Load();
            if (!cfg.Enabled) return true;
            // لا توجد نافذة رئيسية بعد: مالك خفي "دائماً في الأعلى" كي تظهر رسائل الاستلام أمام كل النوافذ ولا تختفي خلفها
            using (var top = new Form { TopMost = true, ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Location = new Point(-3000, -3000), Size = new Size(1, 1) })
            {
                top.Show();
                return StartupDialogs(cfg, top);
            }
        }

        static bool StartupDialogs(SyncConfig cfg, Form top)
        {
            var h = cfg.Handover();
            bool force = false;
            string forcedFrom = null;
            while (true)
            {
                var r = h.CheckOut(force);
                switch (r.Status)
                {
                    case ShopManager.Handover.Status.Ok:
                        if (r.ConflictFile != null)
                            UI.Warn(top, "تم الاستلام بالقوة سابقاً من هذا الجهاز أو غيره، وكانت عندك تعديلات لم تُسلَّم.\nحُفظت في:\n" + r.ConflictFile + "\nراجعها مع صاحب المحل.");
                        if (r.Downloaded) { var s = h.LoadState(); s.ShiftStart = null; h.SaveState(s); JustReceived = true; }   // نسخة جديدة ← وردية جديدة + تقرير الاستلام
                        // يُكتب في سجل التعديلات بعد فتح الملف المستلَم (Program بعد Audit.StartSession)
                        if (r.Downloaded || force)
                            ReceiveNote = new[] { force ? "استلام البيانات بالقوة" : "استلام البيانات",
                                "النسخة رقم " + (r.Ticket != null ? r.Ticket.Version.ToString() : "?") +
                                (r.Ticket != null && !string.IsNullOrEmpty(r.Ticket.LastBy) ? " سلّمها جهاز " + r.Ticket.LastBy + " في " + r.Ticket.LastAt : "") +
                                (force && forcedFrom != null ? "؛ كانت مستلَمة على جهاز " + forcedFrom + " ولم يُسلّمها" : "") +
                                (r.ConflictFile != null ? "؛ حُفظت نسخة تعارض: " + r.ConflictFile : "") };
                        return true;
                    case ShopManager.Handover.Status.NotInitialized:
                        if (!UI.Confirm(top, "المجلد المشترك فارغ:\n" + cfg.Folder + "\n\nهل ترفع بيانات هذا الجهاز لتصبح النسخة المشتركة؟\n(افعل هذا على جهاز واحد فقط، أول مرة.)")) return false;
                        var init = h.Initialize();
                        if (init.Status == ShopManager.Handover.Status.Ok) return true;
                        UI.Warn(top, "تعذّر الرفع: " + init.Message); return false;
                    case ShopManager.Handover.Status.HeldByOther:
                        if (!UI.Confirm(top, "ملف البيانات مستلَم الآن على جهاز \"" + r.Ticket.Holder + "\" منذ " + r.Ticket.HolderSince + " ولم يُسلَّم بعد.\n\n" +
                                              "الأفضل: اطلب منه (إغلاق الوردية وتسليم)، ثم انتظر دقيقة لتصل المزامنة وأعد فتح البرنامج.\n\n" +
                                              "هل تريد الاستلام بالقوة؟ ما لم يُسلّمه الجهاز الآخر لن يدخل في بياناتك، وسيُحفظ عنده كنسخة تعارض.")) return false;
                        force = true; forcedFrom = r.Ticket.Holder; continue;
                    case ShopManager.Handover.Status.SyncIncomplete:
                        if (UI.Confirm(top, "المزامنة لم تكتمل بعد: ملف البيانات في المجلد المشترك لا يطابق آخر تسليم.\nتأكد من اتصال الإنترنت وأن برنامج المزامنة (Google Drive / OneDrive) يعمل.\n\nإعادة المحاولة الآن؟")) continue;
                        return false;
                    case ShopManager.Handover.Status.FolderMissing:
                        if (UI.Confirm(top, "مجلد المزامنة غير موجود:\n" + cfg.Folder + "\n\nإعادة المحاولة؟ (لإيقاف المزامنة احذف الملف sync_config.json بجانب البرنامج)")) continue;
                        return false;
                    default:
                        if (UI.Confirm(top, "تعذّر الاستلام: " + r.Message + "\n\nإعادة المحاولة؟")) continue;
                        return false;
                }
            }
        }

        /// <summary>إغلاق الوردية (وتسليم ملف البيانات إن كانت المزامنة مفعّلة). يعيد true إذا أُغلقت.</summary>
        public static bool Close(Form owner)
        {
            if (Application.OpenForms.Count > 1)
            {
                UI.Warn(owner, "أغلق كل النوافذ المفتوحة (الفواتير، الأصناف...) أولاً، كي لا يضيع تعديل غير محفوظ.");
                return false;
            }
            var cfg = SyncConfig.Load();
            // قبل عرض الأرقام وتسجيل الوردية: نتأكد أن التسليم ممكن، كي لا تُسجَّل الوردية مرة مع كل محاولة فاشلة
            bool firstUpload = false;
            if (cfg.Enabled && !PrecheckHandover(owner, cfg, out firstUpload)) return false;
            Report r = Build(cfg);
            double? counted;
            if (!AskCounted(owner, r, cfg, out counted)) return false;
            if (firstUpload)
            {
                // المجلد فارغ: هذا الجهاز يصبح صاحب النسخة الأولى (مستلماً)، ثم يُسلّم عادياً بالأسفل
                var init = cfg.Handover().Initialize();
                if (init.Status != ShopManager.Handover.Status.Ok)
                {
                    UI.Warn(owner, "تعذّر رفع البيانات إلى المجلد المشترك: " + init.Message + "\nلم تُغلق الوردية. تأكد من المجلد والإنترنت ثم أعد المحاولة.");
                    return false;
                }
            }
            Record(cfg, r, counted);
            // قبل رفع الملف، كي يصل الحدث إلى الجهاز الآخر مع البيانات
            Audit.Event(cfg.Enabled ? "إغلاق الوردية وتسليم" : "إغلاق الوردية",
                "بداية الوردية: " + r.Start + "، فواتير البيع: " + r.Invoices + "، صافي المبيعات: " + Audit.M(r.NetSales) +
                "، المتوقع بالصندوق: " + Audit.M(r.ExpectedCash) +
                (counted.HasValue ? "، المعدود: " + Audit.M(counted.Value) + "، الفرق: " + Audit.M(counted.Value - r.ExpectedCash) : "، لم يُعَدّ الصندوق"),
                "Shifts", null, cfg.Machine);
            if (!cfg.Enabled)
            {
                Begin(cfg);
                UI.Info(owner, "أُغلقت الوردية وبدأت وردية جديدة.");
                return true;
            }
            var res = cfg.Handover().HandOver();
            if (res.Status == ShopManager.Handover.Status.Ok)
            {
                var s = cfg.Handover().LoadState(); s.ShiftStart = null; cfg.Handover().SaveState(s);
                UI.Info(owner, "تم التسليم (النسخة رقم " + res.Ticket.Version + ").\nانتظر حتى يُكمل برنامج المزامنة رفع الملف قبل إطفاء الجهاز.\nسيُغلق البرنامج الآن.");
                return true;
            }
            if (res.Status == ShopManager.Handover.Status.Conflict)
            {
                UI.Warn(owner, "لم يُرفع ملفك لأن جهازاً آخر استلم البيانات بالقوة أثناء ورديتك.\nحُفظت ورديتك كاملة في:\n" + res.ConflictFile + "\nأبلغ صاحب المحل لمراجعتها. سيُغلق البرنامج الآن.");
                return true;
            }
            UI.Warn(owner, "تعذّر التسليم: " + res.Message + "\nبياناتك محفوظة على هذا الجهاز. تأكد من المجلد والإنترنت ثم أعد المحاولة.");
            return false;
        }

        static bool PrecheckHandover(Form owner, SyncConfig cfg, out bool firstUpload)
        {
            firstUpload = false;
            var pre = cfg.Handover().Precheck();
            switch (pre.Status)
            {
                case ShopManager.Handover.Status.Ok:
                    return true;
                case ShopManager.Handover.Status.NotInitialized:
                    if (!UI.Confirm(owner, "المجلد المشترك فارغ، وهذا أول تسليم:\n" + cfg.Folder +
                                           "\n\nستُرفع بيانات هذا الجهاز لتصبح النسخة المشتركة التي يستلمها الجهاز الآخر.\n(افعل هذا على جهاز واحد فقط، أول مرة.) متابعة؟")) return false;
                    firstUpload = true;
                    return true;
                case ShopManager.Handover.Status.HeldByOther:
                    UI.Warn(owner, "لا يمكن التسليم: البيانات مستلَمة الآن على جهاز \"" + pre.Ticket.Holder + "\" منذ " + pre.Ticket.HolderSince +
                                   " (استلمها بالقوة أثناء ورديتك).\nلم تُغلق الوردية ولم يُمسح شيء. بياناتك باقية على هذا الجهاز؛ راجع صاحب المحل.");
                    return false;
                case ShopManager.Handover.Status.Conflict:
                    UI.Warn(owner, "لا يمكن التسليم: هذا الجهاز لم يستلم البيانات من المجلد المشترك بعد\n" +
                                   "(غالباً اختير مجلد المزامنة من الإعدادات دون إعادة تشغيل البرنامج).\n\n" +
                                   "في المجلد نسخة سلّمها جهاز \"" + pre.Ticket.LastBy + "\" في " + pre.Ticket.LastAt + ".\n" +
                                   "لم تُغلق الوردية ولم يُمسح شيء. لا تُعِد تشغيل البرنامج قبل مراجعة صاحب المحل،\nلأن إعادة التشغيل تستلم نسخة المجلد مكان بيانات هذا الجهاز (تبقى نسخة منها في مجلد backups).");
                    return false;
                case ShopManager.Handover.Status.SyncIncomplete:
                    UI.Warn(owner, "المزامنة لم تكتمل بعد: في المجلد المشترك ملف بيانات بلا ملف التسليم.\nانتظر دقيقة حتى يكمل Google Drive ثم أعد المحاولة. لم تُغلق الوردية.");
                    return false;
                case ShopManager.Handover.Status.FolderMissing:
                    UI.Warn(owner, "مجلد المزامنة غير موجود:\n" + cfg.Folder + "\nتأكد أن Google Drive يعمل ثم أعد المحاولة. لم تُغلق الوردية.");
                    return false;
                default:
                    UI.Warn(owner, "تعذّر فحص المجلد المشترك: " + pre.Message + "\nلم تُغلق الوردية.");
                    return false;
            }
        }

        const string NotCounted = "⚠ اكتب المبلغ المعدود: الإقفال الشهري يحتاجه.";

        static bool AskCounted(Form owner, Report r, SyncConfig cfg, out double? counted)
        {
            counted = null;
            using (var f = new Form())
            {
                UI.Rtl(f);
                f.Text = cfg.Enabled ? "إغلاق الوردية وتسليم" : "إغلاق الوردية";
                f.Width = 560; f.Height = 605;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.CenterParent;
                f.MinimizeBox = false; f.MaximizeBox = false;
                Func<double, string> n = Money.F;
                var lbl = new Label
                {
                    Dock = DockStyle.Top, Height = 375, Padding = new Padding(16),
                    Text = "الجهاز: " + cfg.Machine + (Session.User != null ? "   |   المستخدم: " + Session.User.Name : "") + "\nبداية الوردية: " + r.Start + "\n\n" +
                           "فواتير البيع: " + r.Invoices + "   |   صافي المبيعات: " + n(r.NetSales) + " ل.س\n\n" +
                           "+ المقبوض من المبيعات: " + n(r.SalesPaid) + "\n" +
                           "+ دفعات الزبائن: " + n(r.CustomerPayments) + "\n" +
                           "− دفعات للموردين: " + n(r.SupplierPayments) + "\n" +
                           "− المدفوع في فواتير المشتريات: " + n(r.PurchasesPaid) + "\n" +
                           "− المصاريف: " + n(r.Expenses) + "\n" +
                           "− المردود نقداً للزبائن: " + n(r.SaleRefunds) + "\n" +
                           "+ المسترد نقداً من الموردين: " + n(r.PurchaseRefunds) + "\n" +
                           (r.PartnerCash != 0 ? (r.PartnerCash > 0 ? "+ " : "− ") + "إيداع/سحب الشركاء: " + n(Math.Abs(r.PartnerCash)) + "\n" : "") +
                           (r.AssetsCash != 0 ? (r.AssetsCash > 0 ? "+ " : "− ") + "أصول ثابتة (شراء/بيع): " + n(Math.Abs(r.AssetsCash)) + "\n" : "") + "\n" +
                           "= التغيّر المتوقع في الصندوق خلال الوردية: " + n(r.ExpectedCash) + " ل.س"
                };
                var row = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 56, Padding = new Padding(12, 8, 12, 0) };
                var txt = new TextBox { Width = 160, Font = new Font("Segoe UI", 13) };
                row.Controls.Add(new Label { Text = "الصندوق الآن − مبلغ البداية:", AutoSize = true, Margin = new Padding(4, 10, 4, 0) });
                row.Controls.Add(txt);
                var diff = new Label { Dock = DockStyle.Top, Height = 36, Padding = new Padding(16, 0, 16, 0), Font = new Font("Segoe UI", 12, FontStyle.Bold) };
                txt.TextChanged += (a, b) =>
                {
                    if (txt.Text.Trim() == "") { diff.Text = NotCounted; diff.ForeColor = Color.Firebrick; return; }
                    double d = Db.Num(txt.Text) - r.ExpectedCash;
                    diff.Text = Math.Abs(d) < 0.5 ? "✔ الصندوق مطابق" : (d > 0 ? "زيادة: " : "نقص: ") + n(Math.Abs(d)) + " ل.س";
                    diff.ForeColor = Math.Abs(d) < 0.5 ? Color.DarkGreen : Color.Firebrick;
                };
                var ok = new Button { Text = cfg.Enabled ? "إغلاق الوردية وتسليم" : "إغلاق الوردية", Dock = DockStyle.Bottom, Height = 48, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "إلغاء", Dock = DockStyle.Bottom, Height = 40, DialogResult = DialogResult.Cancel };
                f.Controls.Add(diff); f.Controls.Add(row); f.Controls.Add(lbl);
                f.Controls.Add(ok); f.Controls.Add(cancel);
                f.AcceptButton = ok; f.CancelButton = cancel;
                diff.Text = NotCounted; diff.ForeColor = Color.Firebrick;
                while (true)
                {
                    if (f.ShowDialog(owner) != DialogResult.OK) return false;
                    if (txt.Text.Trim() != "") { counted = Db.Num(txt.Text); return true; }
                    // عدّ الصندوق غير إجباري (قرار الشركاء)، لكن تنبيه قوي: الإقفال الشهري يعتمد على النقد المعدود
                    if (MessageBox.Show(owner, "⚠ لم تعدّ الصندوق.\n\nبدون العدّ لا يُعرف إن كان في الصندوق نقص أو زيادة، والإقفال الشهري وحساب الأرباح يعتمدان على النقد المعدود.\n\n" +
                                               "هل تريد الإغلاق بدون عدّ؟ (اختر «لا» للرجوع وكتابة المبلغ)", "الصندوق لم يُعَدّ",
                                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2,
                                        MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) == DialogResult.Yes) return true;
                    txt.Focus();
                }
            }
        }
    }
}
