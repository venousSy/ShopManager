using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// حسابات الشركاء، كلها بالدولار. قرارات الشركاء (2026-12-20):
    ///   رأس المال بالدولار لصاحبه؛ الأرباح 50/50 تُوزَّع كل شهر عند الإقفال؛ السحب من الأرباح فقط وبعد إقفال الشهر، ولحد رصيد الشريك.
    /// حسابان لكل شريك: رأس المال (capital_in) والأرباح (share + loss_cover − withdraw − loss_share).
    /// الحصص والخسائر تكتبها شاشة الإقفال الشهري؛ هنا: الشركاء، إيداع رأس المال، وسحب الأرباح.
    /// </summary>
    public static class Partners
    {
        public const string CapitalIn = "capital_in", Withdraw = "withdraw", Share = "share", LossShare = "loss_share", LossCover = "loss_cover", Reimburse = "reimburse", Reinvest = "reinvest";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string KindName(string k)
        {
            switch (k)
            {
                case CapitalIn: return "إيداع رأس مال";
                case Withdraw: return "سحب أرباح";
                case Share: return "حصة ربح شهر";
                case LossShare: return "نصيب خسارة شهر";
                case LossCover: return "تغطية خسارة";
                case Reimburse: return "مصروف دفعه من جيبه";
                case Reinvest: return "أرباح تحوّلت لرأس مال (أصول)";
                default: return k;
            }
        }

        /// <summary>أثر الحركة على حساب الأرباح (+1 له، −1 عليه، 0 لا تخصّه).</summary>
        public const string ProfitSign = "CASE Kind WHEN 'share' THEN 1 WHEN 'loss_cover' THEN 1 WHEN 'reimburse' THEN 1 WHEN 'withdraw' THEN -1 WHEN 'loss_share' THEN -1 WHEN 'reinvest' THEN -1 ELSE 0 END";
        /// <summary>أثر الحركة على الصندوق (+ دخل، − خرج) لما Cash=1.</summary>
        public const string CashSign = "CASE Kind WHEN 'capital_in' THEN 1 WHEN 'loss_cover' THEN 1 WHEN 'withdraw' THEN -1 ELSE 0 END";
        /// <summary>المبلغ بالليرة كما دخل/خرج (الدولار بسعر يومه).</summary>
        public const string SypExpr = "(CASE WHEN IFNULL(Currency,'USD')='USD' THEN Amount*IFNULL(Rate,1) ELSE Amount END)";

        public static DataTable List(bool activeOnly)
        {
            return Db.Query("SELECT p.Id + 0 AS Id, p.Name, p.ProfitPct, p.OwnsCapital, p.LinkedUserId, p.Active, IFNULL(p.Note,'') AS Note, " +
                            "IFNULL((SELECT SUM(AmountUsd) FROM PartnerMoves m WHERE m.PartnerId=p.Id AND m.Kind IN ('capital_in','reinvest')),0) AS CapitalUsd, " +
                            "IFNULL((SELECT SUM(AmountUsd*(" + ProfitSign + ")) FROM PartnerMoves m WHERE m.PartnerId=p.Id),0) AS ProfitUsd, " +
                            "IFNULL((SELECT Name FROM Users u WHERE u.Id=p.LinkedUserId),'') AS UserName " +
                            "FROM Partners p" + (activeOnly ? " WHERE p.Active=1" : "") + " ORDER BY p.OwnsCapital DESC, p.Id");
        }

        /// <summary>رصيد أرباح الشريك بالدولار (ما يحق له سحبه).</summary>
        public static double ProfitBalance(int partnerId)
        {
            return Db.D(Db.Scalar("SELECT IFNULL(SUM(AmountUsd*(" + ProfitSign + ")),0) FROM PartnerMoves WHERE PartnerId=@p0", partnerId));
        }

        /// <summary>صافي النقد الداخل للصندوق من حركات الشركاء بعد لحظة (from "" = منذ البداية). يستعمله Capital.CashFlows.</summary>
        public static double CashAfter(string from)
        {
            bool all = string.IsNullOrEmpty(from);
            return Db.D(Db.Scalar("SELECT IFNULL(SUM((" + CashSign + ")*" + SypExpr + "),0) FROM PartnerMoves WHERE Cash=1" + (all ? "" : " AND Date>@p0"), from ?? ""));
        }

        /// <summary>تحقق قواعد الشركاء: مجموع النسب 100، وصاحب رأس مال واحد. يعيد "" إن كان كل شيء سليماً.</summary>
        public static string Check()
        {
            var t = List(true);
            if (t.Rows.Count == 0) return "لم يُضف أي شريك بعد.";
            double pct = 0; int owners = 0;
            foreach (DataRow r in t.Rows) { pct += Db.D(r["ProfitPct"]); if (Db.D(r["OwnsCapital"]) == 1) owners++; }
            var msg = new List<string>();
            if (Math.Abs(pct - 100) > 0.001) msg.Add("مجموع نسب الربح " + pct.ToString("0.##", Inv) + "% (يجب أن يكون 100%)");
            if (owners != 1) msg.Add(owners == 0 ? "لم يُحدَّد صاحب رأس المال" : "أكثر من صاحب رأس مال");
            return string.Join("، ", msg);
        }

        public static int Save(int id, string name, double pct, bool ownsCapital, int? linkedUser, bool active, string note)
        {
            name = (name ?? "").Trim();
            if (name == "") throw new InvalidOperationException("اكتب اسم الشريك.");
            if (pct < 0 || pct > 100) throw new InvalidOperationException("نسبة الربح بين 0 و100.");
            using (Audit.Scope(id == 0 ? "إضافة شريك: " + name : "تعديل الشريك: " + name))
            {
                if (id == 0)
                {
                    Db.Exec("INSERT INTO Partners(Name,ProfitPct,OwnsCapital,LinkedUserId,Active,Note) VALUES(@p0,@p1,@p2,@p3,@p4,@p5)",
                            name, pct, ownsCapital ? 1 : 0, linkedUser, active ? 1 : 0, note ?? "");
                    id = Convert.ToInt32(Db.Scalar("SELECT Id FROM Partners WHERE Name=@p0", name));
                }
                else
                    Db.Exec("UPDATE Partners SET Name=@p1, ProfitPct=@p2, OwnsCapital=@p3, LinkedUserId=@p4, Active=@p5, Note=@p6 WHERE Id=@p0",
                            id, name, pct, ownsCapital ? 1 : 0, linkedUser, active ? 1 : 0, note ?? "");
            }
            SyncTakeover();
            return id;
        }

        /// <summary>
        /// رأس مال لقطة الاستلام يُسجَّل إيداعاً لصاحب رأس المال (مرة واحدة، دون أن يمرّ بالصندوق: نقده معدود في اللقطة).
        /// يُستدعى بعد اعتماد اللقطة، وبعد حفظ الشركاء، وعند فتح الشاشة. يعيد true إن سجّل شيئاً.
        /// </summary>
        public static bool SyncTakeover()
        {
            DataRow s = Capital.ActiveTakeover();
            if (s == null) return false;
            int snapId = Convert.ToInt32(s["Id"]);
            if (Db.Scalar("SELECT 1 FROM PartnerMoves WHERE SnapshotId=@p0", snapId) != null) return false;
            object owner = Db.Scalar("SELECT Id FROM Partners WHERE OwnsCapital=1 AND Active=1 ORDER BY Id LIMIT 1");
            if (owner == null || owner is DBNull) return false;
            using (Audit.Scope("رأس مال لقطة الاستلام"))
                Db.Exec("INSERT INTO PartnerMoves(Date,PartnerId,Kind,AmountUsd,Amount,Currency,Rate,Cash,SnapshotId,Note,UserId) VALUES(@p0,@p1,'capital_in',@p2,@p2,'USD',@p3,0,@p4,@p5,@p6)",
                        Convert.ToString(s["At"]), owner, Math.Round(Db.D(s["CapitalUsd"]), 2), Db.D(s["Rate"]), snapId,
                        "رأس المال عند الاستلام (لقطة رقم " + snapId + ")", Session.User?.Id);
            return true;
        }

        /// <summary>
        /// المصاريف التي دفعها شريك من جيبه (Expenses.PaidBy) تصير له مستحقات يحق سحبها (reimburse)، بالدولار بسعر يوم تسجيلها.
        /// تُطابَق مع المصاريف بعد كل حفظ أو تراجع: تُضاف الناقصة، ويُحدَّث المبلغ والتاريخ، ويُحذف ما لم يعد له مصروف. لا تكتب شيئاً إن كانت متطابقة.
        /// </summary>
        public static void SyncExpenses()
        {
            const string Stale = "FROM PartnerMoves m WHERE m.ExpenseId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM Expenses e WHERE e.Id=m.ExpenseId AND IFNULL(e.PaidBy,0)=m.PartnerId)";
            const string Changed = "FROM PartnerMoves m JOIN Expenses e ON e.Id=m.ExpenseId AND IFNULL(e.PaidBy,0)=m.PartnerId WHERE IFNULL(m.Amount,0)<>IFNULL(e.Amount,0) OR m.Date<>IFNULL(e.Date,'')";
            const string Missing = "FROM Expenses e WHERE IFNULL(e.PaidBy,0)<>0 AND EXISTS (SELECT 1 FROM Partners p WHERE p.Id=e.PaidBy) AND NOT EXISTS (SELECT 1 FROM PartnerMoves m WHERE m.ExpenseId=e.Id AND m.PartnerId=e.PaidBy)";
            if (Convert.ToInt64(Db.Scalar("SELECT (SELECT COUNT(*) " + Stale + ") + (SELECT COUNT(*) " + Changed + ") + (SELECT COUNT(*) " + Missing + ")")) == 0) return;
            using (Audit.Scope("مصاريف دفعها الشركاء من جيبهم"))
            {
                Db.Exec("DELETE FROM PartnerMoves WHERE Id IN (SELECT m.Id " + Stale + ")");
                Db.Exec("UPDATE PartnerMoves SET Amount=(SELECT e.Amount FROM Expenses e WHERE e.Id=PartnerMoves.ExpenseId), " +
                        "AmountUsd=ROUND((SELECT e.Amount FROM Expenses e WHERE e.Id=PartnerMoves.ExpenseId)/IFNULL(NULLIF(Rate,0),1),2), " +
                        "Date=(SELECT IFNULL(e.Date,'') FROM Expenses e WHERE e.Id=PartnerMoves.ExpenseId) WHERE Id IN (SELECT m.Id " + Changed + ")");
                Db.Exec("INSERT INTO PartnerMoves(Date,PartnerId,Kind,AmountUsd,Amount,Currency,Rate,Cash,ExpenseId,Note,UserId) " +
                        "SELECT IFNULL(e.Date,''), e.PaidBy, 'reimburse', ROUND(IFNULL(e.Amount,0)/@p0,2), IFNULL(e.Amount,0), 'SYP', @p0, 0, e.Id, " +
                        "'مصروف: ' || IFNULL(e.Description,'') || CASE WHEN IFNULL(e.Category,'')<>'' THEN ' (' || e.Category || ')' ELSE '' END, @p1 " + Missing,
                        Db.Rate, Session.User?.Id);
            }
        }

        /// <summary>
        /// الأصول الثابتة التي دفعها شريك من جيبه بعد لقطة الاستلام = إيداع رأس مال باسمه (Cash=0، AssetId). قبل اللقطة لا حركة:
        /// الأصل داخل رأس مال الاستلام. تُطابَق مع الأصول بعد كل حفظ، وبعد اعتماد اللقطة أو إلغائها. لا تكتب شيئاً إن كانت متطابقة.
        /// </summary>
        public static void SyncAssets()
        {
            DataRow s = Capital.ActiveTakeover();
            string at = s == null ? "9999" : Convert.ToString(s["At"]);   // بلا لقطة: لا أصل مؤهَّل
            const string Ok = "a.PaidBy=m.PartnerId AND a.PaidBy>0 AND a.Date>@p0";
            string stale = "FROM PartnerMoves m WHERE m.AssetId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM FixedAssets a WHERE a.Id=m.AssetId AND " + Ok + ")";
            string changed = "FROM PartnerMoves m JOIN FixedAssets a ON a.Id=m.AssetId AND " + Ok + " WHERE m.AmountUsd<>a.AmountUsd OR IFNULL(m.Amount,0)<>a.Amount OR IFNULL(m.Currency,'')<>a.Currency OR IFNULL(m.Rate,0)<>a.Rate OR m.Date<>a.Date";
            string missing = "FROM FixedAssets a WHERE a.PaidBy>0 AND a.Date>@p0 AND EXISTS (SELECT 1 FROM Partners p WHERE p.Id=a.PaidBy) " +
                             "AND NOT EXISTS (SELECT 1 FROM PartnerMoves m WHERE m.AssetId=a.Id AND m.PartnerId=a.PaidBy)";
            if (Convert.ToInt64(Db.Scalar("SELECT (SELECT COUNT(*) " + stale + ") + (SELECT COUNT(*) " + changed + ") + (SELECT COUNT(*) " + missing + ")", at)) == 0) return;
            using (Audit.Scope("أصول ثابتة دفعها الشركاء من جيبهم"))
            {
                Db.Exec("DELETE FROM PartnerMoves WHERE Id IN (SELECT m.Id " + stale + ")", at);
                foreach (var col in new[] { "AmountUsd", "Amount", "Currency", "Rate", "Date" })
                    Db.Exec("UPDATE PartnerMoves SET " + col + "=(SELECT a." + col + " FROM FixedAssets a WHERE a.Id=PartnerMoves.AssetId) WHERE Id IN (SELECT m.Id " + changed + ")", at);
                Db.Exec("INSERT INTO PartnerMoves(Date,PartnerId,Kind,AmountUsd,Amount,Currency,Rate,Cash,AssetId,Note,UserId) " +
                        "SELECT a.Date, a.PaidBy, 'capital_in', a.AmountUsd, a.Amount, a.Currency, a.Rate, 0, a.Id, 'أصل ثابت: ' || a.Name, @p1 " + missing, at, Session.User?.Id);
            }
        }

        /// <summary>عند إلغاء لقطة الاستلام: يُحذف إيداعها (يبقى في سجل التعديلات).</summary>
        public static void DropTakeover(int snapshotId)
        {
            Db.Exec("DELETE FROM PartnerMoves WHERE SnapshotId=@p0", snapshotId);
        }

        /// <summary>
        /// حركة يدوية: إيداع رأس مال أو سحب أرباح. المبلغ بعملته، والدولار المعادل بالسعر المعطى.
        /// السحب مرفوض إن تجاوز رصيد أرباح الشريك (الأرباح لا تُسحب قبل إقفال الشهر).
        /// </summary>
        public static int AddMove(int partnerId, string kind, double amount, string currency, double rate, bool cash, string note)
        {
            if (kind != CapitalIn && kind != Withdraw && kind != LossCover) throw new InvalidOperationException("هذه الحركة تُسجَّل من الإقفال الشهري.");
            if (amount <= 0) throw new InvalidOperationException("اكتب مبلغاً أكبر من صفر.");
            if (rate <= 0) throw new InvalidOperationException("سعر الصرف غير صحيح.");
            currency = currency == "SYP" ? "SYP" : "USD";
            double usd = Math.Round(currency == "USD" ? amount : amount / rate, 2);
            string name = Convert.ToString(Db.Scalar("SELECT Name FROM Partners WHERE Id=@p0", partnerId));
            if (string.IsNullOrEmpty(name)) throw new InvalidOperationException("الشريك غير موجود.");
            if (kind == Withdraw)
            {
                double bal = ProfitBalance(partnerId);
                if (usd > bal + 0.005)
                    throw new InvalidOperationException("رصيد أرباح " + name + " " + bal.ToString("#,0.##", Inv) + " $ فقط، والسحب " + usd.ToString("#,0.##", Inv) + " $.\n" +
                                                        "السحب من الأرباح فقط، وبعد إقفال الشهر.");
            }
            using (Audit.Scope(KindName(kind) + ": " + name))
                Db.Exec("INSERT INTO PartnerMoves(Date,PartnerId,Kind,AmountUsd,Amount,Currency,Rate,Cash,Note,UserId) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9)",
                        Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv), partnerId, kind, usd, Money.R(amount), currency, rate, cash ? 1 : 0, note ?? "", Session.User?.Id);
            return Convert.ToInt32(Db.Scalar("SELECT MAX(Id) FROM PartnerMoves"));
        }

        /// <summary>حذف حركة يدوية خاطئة (إيداع أو سحب)، وتبقى في سجل التعديلات. حركات الإقفال ولقطة الاستلام لا تُحذف من هنا.</summary>
        public static void DeleteMove(int moveId)
        {
            var t = Db.Query("SELECT Kind, SnapshotId, ClosingId, AssetId FROM PartnerMoves WHERE Id=@p0", moveId);
            if (t.Rows.Count == 0) return;
            string k = Convert.ToString(t.Rows[0]["Kind"]);
            if (!(t.Rows[0]["AssetId"] is DBNull))
                throw new InvalidOperationException("هذا الإيداع من أصل ثابت دفعه الشريك من جيبه: عدّله أو احذفه من شاشة الأصول الثابتة.");
            if ((k != CapitalIn && k != Withdraw && k != LossCover) || !(t.Rows[0]["SnapshotId"] is DBNull) || !(t.Rows[0]["ClosingId"] is DBNull))
                throw new InvalidOperationException("هذه الحركة من لقطة الاستلام أو الإقفال الشهري، ولا تُحذف من هنا.");
            using (Audit.Scope("حذف حركة شريك رقم " + moveId))
                Db.Exec("DELETE FROM PartnerMoves WHERE Id=@p0", moveId);
        }

        /// <summary>كشف حساب الشريك: كل حركة مع أثرها على رأس المال والأرباح، ورصيد الأرباح التراكمي.</summary>
        public static DataTable Statement(int partnerId)
        {
            var t = Db.Query("SELECT Id + 0 AS Id, substr(Date,1,16) AS Date, Kind, IFNULL(Note,'') AS Note, Amount, IFNULL(Currency,'USD') AS Currency, Rate, Cash, AmountUsd, " +
                             "CASE WHEN Kind IN ('capital_in','reinvest') THEN AmountUsd ELSE NULL END AS CapUsd, " +
                             "CASE WHEN (" + ProfitSign + ")<>0 THEN AmountUsd*(" + ProfitSign + ") ELSE NULL END AS ProfitUsd, " +
                             "IFNULL((SELECT Name FROM Users u WHERE u.Id=PartnerMoves.UserId),'') AS Who, SnapshotId, ClosingId " +
                             "FROM PartnerMoves WHERE PartnerId=@p0 ORDER BY Date, Id", partnerId);
            t.Columns.Add("KindName", typeof(string));
            t.Columns.Add("AmountText", typeof(string));
            t.Columns.Add("ProfitBal", typeof(double));
            t.Columns.Add("CapBal", typeof(double));
            double pb = 0, cb = 0;
            foreach (DataRow r in t.Rows)
            {
                r["KindName"] = KindName(Convert.ToString(r["Kind"])) + (Db.D(r["Cash"]) == 1 ? "" : (Convert.ToString(r["Kind"]) == CapitalIn ? " (لم يمرّ بالصندوق)" : ""));
                string cur = Convert.ToString(r["Currency"]);
                r["AmountText"] = Db.D(r["Amount"]).ToString("#,0.##", Inv) + (cur == "USD" ? " $" : " ل.س" + " (بسعر " + Db.D(r["Rate"]).ToString("0.##", Inv) + ")");
                if (!(r["ProfitUsd"] is DBNull)) pb += Db.D(r["ProfitUsd"]);
                if (!(r["CapUsd"] is DBNull)) cb += Db.D(r["CapUsd"]);
                r["ProfitBal"] = Math.Round(pb, 2);
                r["CapBal"] = Math.Round(cb, 2);
            }
            return t;
        }
    }

    /// <summary>شاشة الشركاء: الشركاء وأرصدتهم فوق، وكشف حساب الشريك المحدد تحت.</summary>
    public class PartnersForm : Form
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        readonly DataGridView gridP = new DataGridView();
        readonly DataGridView gridM = new DataGridView();
        readonly Label lblStatus = new Label { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(8, 10, 8, 0), Font = new Font("Segoe UI", 11, FontStyle.Bold) };
        readonly Label lblStmt = new Label { Dock = DockStyle.Top, Height = 36, Padding = new Padding(8, 8, 8, 0), Font = new Font("Segoe UI", 12, FontStyle.Bold), BackColor = Color.FromArgb(235, 242, 250) };
        readonly bool canEdit;
        DataTable partners;

        public PartnersForm()
        {
            UI.Rtl(this);
            Text = "الشركاء";
            WindowState = FormWindowState.Maximized;
            canEdit = Session.Can(Perm.Partners);

            UI.SetupGrid(gridP, true);
            UI.SetupGrid(gridM, true);
            foreach (var g in new[] { gridP, gridM }) { g.AllowUserToAddRows = false; g.MultiSelect = false; g.SelectionMode = DataGridViewSelectionMode.FullRowSelect; }
            gridP.Dock = DockStyle.Top;
            gridP.Height = 190;
            gridP.CurrentCellChanged += (a, b) => { if (partners != null) LoadStatement(); };
            gridP.CellDoubleClick += (a, b) => { if (b.RowIndex >= 0) EditPartner(false); };
            gridM.CellFormatting += FormatMoves;

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, MinimumSize = new Size(0, 62), Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
            Button Btn(string text, Action act, Color? back = null)
            {
                var b = new Button { Text = text, AutoSize = true, Height = 40, Font = new Font("Segoe UI", 11, FontStyle.Bold), Margin = new Padding(4, 4, 4, 0), Enabled = canEdit };
                if (back.HasValue) b.BackColor = back.Value;
                b.Click += (s, e) => act();
                bar.Controls.Add(b);
                return b;
            }
            Btn("إضافة شريك", () => EditPartner(true));
            Btn("تعديل الشريك", () => EditPartner(false));
            Btn("إيداع رأس مال...", () => RecordMove(Partners.CapitalIn), Color.FromArgb(214, 238, 214));
            Btn("سحب (أرباح أو مستحقات)...", () => RecordMove(Partners.Withdraw), Color.FromArgb(250, 236, 205));
            Btn("تغطية خسارة (إيداع)...", () => RecordMove(Partners.LossCover), Color.FromArgb(225, 232, 250));
            Btn("حذف الحركة المحددة", DeleteMove, Color.FromArgb(245, 215, 215));

            var note = new Label
            {
                Dock = DockStyle.Bottom, Height = 50, Padding = new Padding(8, 6, 8, 0), ForeColor = Color.DimGray,
                Text = "كل الأرصدة بالدولار. رأس المال لصاحبه، والأرباح بنسبة كل شريك وتُوزَّع عند إقفال كل شهر.\n" +
                       "السحب من رصيد الأرباح فقط، أي بعد إقفال الشهر. الإيداع والسحب من الصندوق يدخلان في حساب النقد وفي الوردية."
            };
            Controls.Add(gridM);
            Controls.Add(lblStmt);
            Controls.Add(gridP);
            Controls.Add(note);
            Controls.Add(lblStatus);
            Controls.Add(bar);

            if (!canEdit) Status("للعرض فقط: التعديل يحتاج صلاحية (حسابات الشركاء).", true);
            if (canEdit) { Partners.SyncExpenses(); Partners.SyncAssets(); }
            if (canEdit && Partners.SyncTakeover()) Status("✓ سُجّل رأس مال لقطة الاستلام لصاحب رأس المال.", false);
            Reload();
        }

        void Status(string msg, bool error)
        {
            lblStatus.ForeColor = error ? Color.Firebrick : Color.DarkGreen;
            lblStatus.Text = msg;
        }

        static void Col(DataGridView g, string field, string header, int w, string fmt = null)
        {
            var c = new DataGridViewTextBoxColumn { DataPropertyName = field, Name = field, HeaderText = header, FillWeight = w, SortMode = DataGridViewColumnSortMode.NotSortable };
            if (fmt != null) { c.DefaultCellStyle.Format = fmt; c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; }
            g.Columns.Add(c);
        }

        static DataRow RowOf(DataGridView g, int i)
        {
            if (i < 0 || i >= g.Rows.Count) return null;
            return (g.Rows[i].DataBoundItem as DataRowView)?.Row;
        }

        int CurrentPartner() { DataRow r = gridP.CurrentRow == null ? null : RowOf(gridP, gridP.CurrentRow.Index); return r == null ? 0 : Convert.ToInt32(r["Id"]); }

        void Reload(int keep = 0)
        {
            if (keep == 0) keep = CurrentPartner();
            partners = Partners.List(false);
            partners.Columns.Add("OwnerText", typeof(string));
            partners.Columns.Add("ActiveText", typeof(string));
            foreach (DataRow r in partners.Rows)
            {
                r["OwnerText"] = Db.D(r["OwnsCapital"]) == 1 ? "✓ صاحب رأس المال" : "";
                r["ActiveText"] = Db.D(r["Active"]) == 1 ? "" : "متوقف";
            }
            gridP.DataSource = null; gridP.Columns.Clear(); gridP.AutoGenerateColumns = false;
            Col(gridP, "Name", "الشريك", 22);
            Col(gridP, "ProfitPct", "نسبة الربح %", 10, "0.##");
            Col(gridP, "OwnerText", "رأس المال", 14);
            Col(gridP, "CapitalUsd", "رأس المال $", 13, "#,0.##");
            Col(gridP, "ProfitUsd", "رصيد يحق سحبه $ (أرباح ومستحقات)", 16, "#,0.##");
            Col(gridP, "UserName", "المستخدم المرتبط", 12);
            Col(gridP, "ActiveText", "الحالة", 8);
            gridP.DataSource = partners;
            gridP.Columns["Name"].DefaultCellStyle.Font = new Font("Segoe UI", 12, FontStyle.Bold);
            for (int i = 0; i < gridP.Rows.Count; i++)
                if (Convert.ToInt32(RowOf(gridP, i)["Id"]) == keep) { gridP.CurrentCell = gridP.Rows[i].Cells[0]; break; }
            string chk = Partners.Check();
            if (chk != "" && canEdit) Status("⚠ " + chk, true);
            LoadStatement();
        }

        void LoadStatement()
        {
            int id = CurrentPartner();
            gridM.DataSource = null; gridM.Columns.Clear(); gridM.AutoGenerateColumns = false;
            if (id == 0) { lblStmt.Text = "أضف الشريكين: صاحب رأس المال، والمدير."; return; }
            DataRow p = null;
            foreach (DataRow r in partners.Rows) if (Convert.ToInt32(r["Id"]) == id) p = r;
            var t = Partners.Statement(id);
            lblStmt.Text = "كشف حساب " + p["Name"] + "   |   رأس المال: " + Db.D(p["CapitalUsd"]).ToString("#,0.##", Inv) + " $   |   رصيد الأرباح: " +
                           Db.D(p["ProfitUsd"]).ToString("#,0.##", Inv) + " $";
            Col(gridM, "Date", "التاريخ", 12);
            Col(gridM, "KindName", "الحركة", 15);
            Col(gridM, "Note", "البيان", 19);
            Col(gridM, "AmountText", "المبلغ", 16);
            Col(gridM, "CapUsd", "رأس المال $", 9, "+#,0.##;-#,0.##;0");
            Col(gridM, "ProfitUsd", "الأرباح $", 9, "+#,0.##;-#,0.##;0");
            Col(gridM, "ProfitBal", "رصيد الأرباح $", 10, "#,0.##");
            Col(gridM, "Who", "سجّلها", 9);
            gridM.DataSource = t;
            if (gridM.Rows.Count > 0) gridM.CurrentCell = gridM.Rows[gridM.Rows.Count - 1].Cells[0];
        }

        void FormatMoves(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            string col = gridM.Columns[e.ColumnIndex].Name;
            if ((col == "CapUsd" || col == "ProfitUsd") && e.Value != null && !(e.Value is DBNull))
                e.CellStyle.ForeColor = Db.D(e.Value) < 0 ? Color.Firebrick : Color.DarkGreen;
        }

        void EditPartner(bool isNew)
        {
            if (!canEdit) return;
            DataRow p = null;
            if (!isNew)
            {
                int id = CurrentPartner();
                foreach (DataRow r in partners.Rows) if (Convert.ToInt32(r["Id"]) == id) p = r;
                if (p == null) { Status("اختر شريكاً.", true); return; }
            }
            using (var f = new Form { Text = isNew ? "إضافة شريك" : "تعديل الشريك", Width = 520, Height = 420, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false })
            {
                UI.Rtl(f);
                var tl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
                tl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
                tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                var txtName = new TextBox { Dock = DockStyle.Fill, Text = p == null ? "" : Convert.ToString(p["Name"]) };
                var txtPct = new TextBox { Width = 90, Text = p == null ? "50" : Db.D(p["ProfitPct"]).ToString("0.##", Inv) };
                var chkOwner = new CheckBox { Text = "صاحب رأس المال", AutoSize = true, Checked = p != null && Db.D(p["OwnsCapital"]) == 1 };
                var chkActive = new CheckBox { Text = "فعّال", AutoSize = true, Checked = p == null || Db.D(p["Active"]) == 1 };
                var cmbUser = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
                cmbUser.Items.Add("(لا أحد)");
                var users = UserStore.All(false);
                foreach (var u in users) cmbUser.Items.Add(u);
                cmbUser.SelectedIndex = 0;
                if (p != null && !(p["LinkedUserId"] is DBNull))
                    for (int i = 1; i < cmbUser.Items.Count; i++) if (((AppUser)cmbUser.Items[i]).Id == Convert.ToInt32(p["LinkedUserId"])) cmbUser.SelectedIndex = i;
                var txtNote = new TextBox { Dock = DockStyle.Fill, Text = p == null ? "" : Convert.ToString(p["Note"]) };
                void Row(string label, Control c) { tl.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(4, 10, 4, 0) }); tl.Controls.Add(c); }
                Row("الاسم:", txtName);
                Row("نسبة الربح %:", txtPct);
                Row("", chkOwner);
                Row("المستخدم المرتبط:", cmbUser);
                Row("ملاحظة:", txtNote);
                Row("", chkActive);
                var ok = new Button { Text = "حفظ", DialogResult = DialogResult.OK, Width = 120, Height = 40 };
                tl.Controls.Add(new Label()); tl.Controls.Add(ok);
                f.Controls.Add(tl);
                f.AcceptButton = ok;
                while (true)
                {
                    if (f.ShowDialog(this) != DialogResult.OK) return;
                    try
                    {
                        int? uid = cmbUser.SelectedIndex > 0 ? ((AppUser)cmbUser.SelectedItem).Id : (int?)null;
                        int id = Partners.Save(p == null ? 0 : Convert.ToInt32(p["Id"]), txtName.Text, Db.Num(txtPct.Text), chkOwner.Checked, uid, chkActive.Checked, txtNote.Text.Trim());
                        Reload(id);
                        string chk = Partners.Check();
                        Status(chk == "" ? "✓ حُفظ الشريك " + txtName.Text.Trim() + "." : "✓ حُفظ. ⚠ " + chk, chk != "");
                        return;
                    }
                    catch (Exception ex) { UI.Warn(this, ex.Message); }
                }
            }
        }

        void RecordMove(string kind)
        {
            if (!canEdit) return;
            int id = CurrentPartner();
            if (id == 0) { Status("اختر شريكاً.", true); return; }
            string name = Convert.ToString(Db.Scalar("SELECT Name FROM Partners WHERE Id=@p0", id));
            double bal = Partners.ProfitBalance(id);
            if (kind == Partners.Withdraw && bal <= 0.005)
            {
                UI.Warn(this, "رصيد أرباح " + name + " صفر.\nالسحب من الأرباح فقط، ويصبح ممكناً بعد إقفال الشهر وتوزيع حصته.");
                return;
            }
            using (var f = new Form { Text = Partners.KindName(kind) + ": " + name, Width = 520, Height = 380, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false })
            {
                UI.Rtl(f);
                var tl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
                tl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
                tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                var txtAmt = new TextBox { Width = 160, Font = new Font("Segoe UI", 13) };
                var cmbCur = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
                cmbCur.Items.AddRange(new object[] { "$", "ل.س" }); cmbCur.SelectedIndex = 0;
                var txtRate = new TextBox { Width = 100, Text = Db.Rate.ToString("0.##", Inv) };
                var chkCash = new CheckBox { Text = kind == Partners.Withdraw ? "خرج من صندوق المحل" : "دخل إلى صندوق المحل", Enabled = kind != Partners.LossCover, AutoSize = true, Checked = true };
                var txtNote = new TextBox { Dock = DockStyle.Fill };
                var lblUsd = new Label { AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(4, 8, 4, 0) };
                void Calc()
                {
                    double a = Db.Num(txtAmt.Text), r = Db.Num(txtRate.Text);
                    double usd = cmbCur.SelectedIndex == 0 ? a : (r > 0 ? a / r : 0);
                    lblUsd.Text = "= " + usd.ToString("#,0.##", Inv) + " $" + (kind == Partners.Withdraw ? "   (الرصيد " + bal.ToString("#,0.##", Inv) + " $)" : "");
                }
                txtAmt.TextChanged += (a, b) => Calc(); cmbCur.SelectedIndexChanged += (a, b) => Calc(); txtRate.TextChanged += (a, b) => Calc();
                void Row(string label, Control c) { tl.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(4, 10, 4, 0) }); tl.Controls.Add(c); }
                Row("المبلغ:", txtAmt);
                Row("العملة:", cmbCur);
                Row("سعر الصرف:", txtRate);
                Row("", lblUsd);
                Row("", chkCash);
                Row("ملاحظة:", txtNote);
                var ok = new Button { Text = "تسجيل", DialogResult = DialogResult.OK, Width = 120, Height = 40 };
                tl.Controls.Add(new Label()); tl.Controls.Add(ok);
                f.Controls.Add(tl);
                f.AcceptButton = ok;
                Calc();
                while (true)
                {
                    if (f.ShowDialog(this) != DialogResult.OK) return;
                    try
                    {
                        Partners.AddMove(id, kind, Db.Num(txtAmt.Text), cmbCur.SelectedIndex == 0 ? "USD" : "SYP", Db.Num(txtRate.Text), chkCash.Checked, txtNote.Text.Trim());
                        Reload(id);
                        Status("✓ سُجّل " + Partners.KindName(kind) + " لـ " + name + ".", false);
                        return;
                    }
                    catch (Exception ex) { UI.Warn(this, ex.Message); }
                }
            }
        }

        void DeleteMove()
        {
            if (!canEdit) return;
            DataRow r = gridM.CurrentRow == null ? null : RowOf(gridM, gridM.CurrentRow.Index);
            if (r == null) { Status("اختر حركة من الكشف.", true); return; }
            if (!UI.Confirm(this, "حذف الحركة: " + r["KindName"] + "، " + r["AmountText"] + "، " + r["Date"] + "؟\nتبقى في سجل التعديلات.")) return;
            try { Partners.DeleteMove(Convert.ToInt32(r["Id"])); Reload(); Status("حُذفت الحركة.", false); }
            catch (Exception ex) { Status(ex.Message, true); }
        }
    }
}
