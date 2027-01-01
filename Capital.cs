using System;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// حركة النقد بنودها كلٌّ وحده بالليرة. Sales وDebt للعرض فقط (المبيعات والدين منها)؛ الداخل للصندوق هو Paid.
    /// تُحفظ نصاً (Text) مع كل عدّ يومي كمجموع منذ البداية، وحركة اليوم = المجموع الآن − المجموع المحفوظ.
    /// </summary>
    public sealed class CashParts
    {
        public double Sales, Debt, Paid, CustPay, Purchases, SupPay, Expenses, RefundOut, RefundIn, Partners, Assets;
        public double Net { get { return Paid + CustPay - Purchases - SupPay - Expenses - RefundOut + RefundIn + Partners + Assets; } }

        double[] All() { return new[] { Sales, Debt, Paid, CustPay, Purchases, SupPay, Expenses, RefundOut, RefundIn, Partners, Assets }; }

        static CashParts From(double[] a)
        {
            return new CashParts { Sales = a[0], Debt = a[1], Paid = a[2], CustPay = a[3], Purchases = a[4], SupPay = a[5], Expenses = a[6], RefundOut = a[7], RefundIn = a[8], Partners = a[9], Assets = a[10] };
        }

        public CashParts Minus(CashParts o)
        {
            double[] a = All(), b = o.All();
            for (int i = 0; i < a.Length; i++) a[i] = Money.R(a[i] - b[i]);
            return From(a);
        }

        /// <summary>لا حركة في أي بند (لا يكفي أن يكون الصافي صفراً: مقبوض ومصروف متساويان حركة).</summary>
        public bool Empty { get { foreach (double v in All()) if (!Money.Zero(v)) return false; return true; } }

        public string Text { get { return string.Join(";", Array.ConvertAll(All(), v => Money.R(v).ToString("0.##", CultureInfo.InvariantCulture))); } }

        public static CashParts Parse(string s)
        {
            var a = new double[11];
            string[] p = (s ?? "").Split(';');
            for (int i = 0; i < a.Length && i < p.Length; i++) a[i] = Db.Num(p[i]);
            return From(a);
        }
    }

    /// <summary>
    /// رأس المال = المخزون بسعر الشراء + بضاعة غير مجرودة (تقدير) + النقد + ديون الزبائن − ديون الموردين.
    /// مكان واحد للحساب: تقرير الأرباح، ولقطة الاستلام، والإقفال الشهري لاحقاً.
    /// </summary>
    public sealed class CapitalFigures
    {
        public double Rate;
        public double StockValue;       // المخزون الموجب × سعر الشراء الآن + البضاعة بالقيمة
        public double ByValue;          // منها بضاعة بالقيمة (ValueGoods.cs): موالح وما شابه، قيمتها مكتوبة لا معدودة
        public string ByValueText = ""; // "موالح 3,750 $، نبيذ 2,000 ل.س"
        public System.Collections.Generic.List<ValueGoods.State> Groups;     // البنود نفسها (الإقفال الشهري يفصل منها الرصيد)
        public string ByValueMissing = ""; // بنود لم تُكتب قيمتها قط (قيمتها هنا 0)
        public long StockItems;         // أصناف مخزونها موجب
        public long NoCostInStock;      // أصناف في المخزون بلا سعر شراء (قيمتها 0 هنا)
        public long NegativeItems;      // أصناف مخزونها سالب (لا تُحسب)
        public double Uncounted;        // بضاعة غير مجرودة: تقدير لقطة الاستلام، يبقى حتى أول جرد كامل بعدها
        public double Cash;             // النقد المحسوب
        public double CashBase;         // نقطة بدء النقد (معدود الاستلام أو النقد الافتتاحي)
        public string CashFrom;         // منذ متى تُحسب الحركات ("" = منذ البداية)
        public double CustDebt;         // ديون الزبائن (لنا)
        public double FrozenDebt;       // منها مجمّدة
        public double Assets;           // الأصول الثابتة القائمة (رفوف ومعدات) بسعر شرائها بالدولار × سعر اليوم
        public long AssetCount;
        public double SupUsd, SupSyp;   // ديون الموردين (علينا)
        public double SupDebt { get { return SupUsd * Rate + SupSyp; } }
        public double Capital { get { return StockValue + Uncounted + Assets + Cash + CustDebt - SupDebt; } }
        public double CapitalUsd { get { return Rate > 0 ? Capital / Rate : 0; } }
    }

    public static class Capital
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public const string Takeover = "takeover";

        /// <summary>
        /// الحساب الآن. النقد: إن وُجدت لقطة استلام = نقدها المعدود + الحركات بعدها، وإلا = النقد الافتتاحي + كل الحركات.
        /// </summary>
        public static CapitalFigures Now()
        {
            DataRow snap = ActiveTakeover();
            var f = new CapitalFigures { Rate = Db.Rate };
            f.StockValue = Db.D(Db.Scalar("SELECT IFNULL(SUM(Stock*CostPrice*CASE WHEN CostCurrency='USD' THEN @p0 ELSE 1 END),0) FROM Products WHERE Stock>0 AND " + ValueGoods.NotInGroup, f.Rate));
            f.StockItems = Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM Products WHERE Stock>0 AND " + ValueGoods.NotInGroup));
            f.NoCostInStock = Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM Products WHERE Stock>0 AND IFNULL(CostPrice,0)=0 AND " + ValueGoods.NotInGroup));
            var byValue = new System.Collections.Generic.List<string>();
            f.Groups = ValueGoods.All();
            foreach (var g in f.Groups)
            {
                if (!g.HasValue) { f.ByValueMissing += (f.ByValueMissing == "" ? "" : "، ") + g.Name; continue; }
                f.ByValue += g.ValueSyp;
                byValue.Add(g.Name + " " + ValueGoods.M(g.Value, g.Cur));
            }
            f.ByValueText = string.Join("، ", byValue);
            f.StockValue += f.ByValue;
            f.NegativeItems = Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM Products WHERE Stock<0 AND IFNULL(OpenPrice,0)=0"));
            f.Assets = Money.R(ShopManager.Assets.ValueUsd() * f.Rate);
            f.AssetCount = ShopManager.Assets.Count();

            if (snap != null)
            {
                // التقدير يبقى حتى يُثبَّت جرد كامل بعد لقطة الاستلام (فيصبح كل شيء في المخزون المعدود)
                bool fullAfter = Db.Scalar("SELECT 1 FROM StockCounts WHERE Status='done' AND Kind IN ('full','opening') AND ClosedAt>@p0 AND Id<>IFNULL(@p1,0)",
                                           Convert.ToString(snap["At"]), snap["CountId"] is DBNull ? null : snap["CountId"]) != null;
                f.Uncounted = fullAfter ? 0 : Db.D(snap["Uncounted"]);
            }
            // النقد: من آخر لقطة سارية (الاستلام أو آخر إقفال شهري) = نقدها المعدود + الحركات بعدها
            DataRow last = LatestSnapshot();
            long? expMark = null;
            if (last != null)
            {
                f.CashBase = Db.D(last["Cash"]);
                f.CashFrom = Convert.ToString(last["At"]);
                if (!(last["ExpMark"] is DBNull)) expMark = Convert.ToInt64(last["ExpMark"]);
            }
            else
            {
                f.CashBase = Db.Num(Db.Get("opening_cash", "0"));
                f.CashFrom = "";
            }
            f.Cash = f.CashBase + CashFlows(f.CashFrom, expMark);

            double salesRem = Db.D(Db.Scalar("SELECT IFNULL(SUM(Remaining),0) FROM Sales"));
            double payC = Db.D(Db.Scalar("SELECT IFNULL(SUM(Amount),0) FROM Payments WHERE PartyType='C'"));
            double retDebtC = Db.D(Db.Scalar("SELECT IFNULL(SUM(DebtReduction),0) FROM SaleReturns"));
            double openingDebts = Db.D(Db.Scalar("SELECT IFNULL((SELECT SUM(OpeningBalance) FROM Customers),0) + IFNULL((SELECT SUM(IFNULL(Debit,0) - IFNULL(Credit,0)) FROM CustomerLedger),0)"));
            f.CustDebt = salesRem - payC - retDebtC + openingDebts;
            foreach (DataRow fr in Db.Query(Sql.CustomerBalances(1, "Name")).Rows) { double bv = Db.D(fr["الرصيد (ل.س)"]); if (bv > 0) f.FrozenDebt += bv; }

            f.SupUsd = Db.D(Db.Scalar("SELECT IFNULL(SUM(Remaining),0) FROM Purchases WHERE IFNULL(Currency,'SYP')='USD'"))
                     - Db.D(Db.Scalar("SELECT IFNULL(SUM(Amount),0) FROM Payments WHERE PartyType='S' AND IFNULL(Currency,'SYP')='USD'"))
                     - Db.D(Db.Scalar("SELECT IFNULL(SUM(DebtReduction),0) FROM PurchaseReturns WHERE IFNULL(Currency,'SYP')='USD'"));
            f.SupSyp = Db.D(Db.Scalar("SELECT IFNULL(SUM(Remaining),0) FROM Purchases WHERE IFNULL(Currency,'SYP')='SYP'"))
                     - Db.D(Db.Scalar("SELECT IFNULL(SUM(Amount),0) FROM Payments WHERE PartyType='S' AND IFNULL(Currency,'SYP')='SYP'"))
                     - Db.D(Db.Scalar("SELECT IFNULL(SUM(DebtReduction),0) FROM PurchaseReturns WHERE IFNULL(Currency,'SYP')='SYP'"));
            return f;
        }

        /// <summary>
        /// صافي النقد الداخل بعد لحظة (from، "" = منذ البداية): المقبوض من البيع ودفعات الزبائن ومرتجعات الشراء،
        /// ناقص المدفوع للمشتريات ودفعات الموردين والمصاريف ومرتجعات البيع النقدية.
        /// المصاريف لها تاريخ بلا وقت: إن عُرف آخر رقم مصروف لحظة اللقطة (expMark) تُحسب ما بعده بالرقم،
        /// وإلا ما بعد يوم اللقطة (لقطات قديمة).
        /// </summary>
        public static double CashFlows(string from, long? expMark = null) { return CashBreakdown(from, expMark).Net - DailyCash.ConvertedAfter(from); }

        /// <summary>
        /// بنود CashFlows كلٌّ وحده (يستعملها أيضاً الصندوق اليومي، فلا يختلف حسابه عن الإقفال الشهري).
        /// ليس فيها ما تحوّل من نقد إلى رصيد بلا فاتورة: الصندوق اليومي هو الذي يكتشفه، ويبدأ كل يوم من المعدود فعلاً.
        /// </summary>
        public static CashParts CashBreakdown(string from, long? expMark = null)
        {
            bool all = string.IsNullOrEmpty(from);
            string w = all ? "1=1" : "Date>@p0";
            string wDay = all ? "1=1" : expMark.HasValue ? "Id>" + expMark.Value.ToString(Inv) : "substr(Date,1,10)>substr(@p0,1,10)";
            object p = from ?? "";
            DataRow s = Db.Query("SELECT IFNULL(SUM(Net),0) AS N, IFNULL(SUM(Remaining),0) AS R, IFNULL(SUM(Paid),0) AS P FROM Sales WHERE " + w, p).Rows[0];
            return new CashParts
            {
                Sales = Db.D(s["N"]), Debt = Db.D(s["R"]), Paid = Db.D(s["P"]),
                CustPay = Db.D(Db.Scalar("SELECT IFNULL(SUM(Amount),0) FROM Payments WHERE PartyType='C' AND IFNULL(WriteOff,0)=0 AND " + w, p)),
                Purchases = Db.D(Db.Scalar("SELECT IFNULL(SUM(PaidSYP),0) FROM Purchases WHERE " + w, p)),
                SupPay = Db.D(Db.Scalar("SELECT IFNULL(SUM(CASE WHEN IFNULL(Currency,'SYP')='USD' THEN Amount*IFNULL(Rate,1) ELSE Amount END),0) FROM Payments WHERE PartyType='S' AND " + w, p)),
                Expenses = Db.D(Db.Scalar("SELECT IFNULL(SUM(Amount),0) FROM Expenses WHERE IFNULL(PaidBy,0)=0 AND " + wDay, p)),   // ما دفعه شريك من جيبه لم يخرج من الصندوق
                RefundOut = Db.D(Db.Scalar("SELECT IFNULL(SUM(RefundCash),0) FROM SaleReturns WHERE " + w, p)),
                RefundIn = Db.D(Db.Scalar("SELECT IFNULL(SUM(CASE WHEN IFNULL(Currency,'SYP')='USD' THEN RefundCash*IFNULL(Rate,1) ELSE RefundCash END),0) FROM PurchaseReturns WHERE " + w, p)),
                Partners = Partners.CashAfter(from),              // إيداعات الشركاء النقدية وسحوباتهم من الصندوق
                Assets = ShopManager.Assets.CashAfter(from),      // شراء الأصول الثابتة من الصندوق (−) وثمن بيعها (+)
            };
        }

        // ---------------- لقطة الاستلام ----------------
        /// <summary>لقطة الاستلام السارية (غير الملغاة)، أو null.</summary>
        public static DataRow ActiveTakeover()
        {
            var t = Db.Query("SELECT * FROM CapitalSnapshots WHERE Kind='takeover' AND IFNULL(Void,0)=0 ORDER BY Id DESC LIMIT 1");
            return t.Rows.Count == 0 ? null : t.Rows[0];
        }

        /// <summary>آخر لقطة سارية من أي نوع (الاستلام أو إقفال شهري): منها يبدأ حساب النقد والفترة التالية. أو null.</summary>
        public static DataRow LatestSnapshot()
        {
            var t = Db.Query("SELECT * FROM CapitalSnapshots WHERE IFNULL(Void,0)=0 ORDER BY At DESC, Id DESC LIMIT 1");
            return t.Rows.Count == 0 ? null : t.Rows[0];
        }

        /// <summary>
        /// يكتب لقطة (داخل معاملة): أرقام f الآن، مع النقد المعدود وتقدير البضاعة غير المجرودة. يعيد رقمها.
        /// </summary>
        internal static long InsertSnapshot(System.Data.SQLite.SQLiteConnection c, System.Data.SQLite.SQLiteTransaction tx, string kind, string at, CapitalFigures f,
                                            double cashSyp, double cashUsd, double uncounted, int countId, string note)
        {
            double cash = Money.R(cashSyp + cashUsd * f.Rate);
            double capital = Money.R(f.StockValue + uncounted + f.Assets + cash + f.CustDebt - f.SupDebt);
            long expMark = Convert.ToInt64(Db.ScalarTx(c, tx, "SELECT IFNULL(MAX(Id),0) FROM Expenses"));
            Db.ExecTx(c, tx, "INSERT INTO CapitalSnapshots(Kind,At,Rate,StockValue,StockItems,NoCostInStock,NegativeItems,Uncounted,Cash,CashSyp,CashUsd,CustDebt,SupUsd,SupSyp,SupDebt,Capital,CapitalUsd,CountId,Note,UserId,Void,Assets,ExpMark) " +
                      "VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11,@p12,@p13,@p14,@p15,@p16,@p17,@p18,@p19,0,@p20,@p21)",
                      kind, at, f.Rate, Money.R(f.StockValue), f.StockItems, f.NoCostInStock, f.NegativeItems, Money.R(uncounted), cash, Money.R(cashSyp), cashUsd,
                      Money.R(f.CustDebt), Math.Round(f.SupUsd, 2), Money.R(f.SupSyp), Money.R(f.SupDebt), capital, Math.Round(capital / f.Rate, 2),
                      countId == 0 ? (object)null : countId, note ?? "", Session.User?.Id, f.Assets, expMark);
            return Db.LastId(c, tx);
        }

        /// <summary>آخر جرد افتتاحي أو كامل مثبّت، أو 0.</summary>
        public static int LastBaseCount(out string closedAt)
        {
            var t = Db.Query("SELECT Id, ClosedAt FROM StockCounts WHERE Status='done' AND Kind IN ('opening','full') ORDER BY Id DESC LIMIT 1");
            closedAt = t.Rows.Count == 0 ? "" : Convert.ToString(t.Rows[0]["ClosedAt"]);
            return t.Rows.Count == 0 ? 0 : Convert.ToInt32(t.Rows[0]["Id"]);
        }

        /// <summary>
        /// يعتمد لقطة الاستلام: الأرقام المحسوبة الآن + النقد المعدود (ليرة ودولار) + تقدير البضاعة غير المجرودة. لا تُعدَّل بعدها.
        /// </summary>
        public static int SaveTakeover(double cashSyp, double cashUsd, double uncounted, string note)
        {
            if (ActiveTakeover() != null) throw new InvalidOperationException("توجد لقطة استلام معتمدة. ألغها أولاً إن كانت خاطئة.");
            var f = Now();
            int countId = LastBaseCount(out _);
            string at = Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv);
            int id;
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                var tag = Audit.Tag(c, tx, "اعتماد لقطة الاستلام", false);
                id = (int)InsertSnapshot(c, tx, Takeover, at, f, cashSyp, cashUsd, uncounted, countId, note);
                tag.Close();
                tx.Commit();
            }
            Partners.SyncTakeover();     // رأس مال الاستلام يُسجَّل لصاحب رأس المال (إن أُضيف الشركاء)
            Partners.SyncAssets();       // أصول دفعها شريك من جيبه بعد اللقطة (لا شيء عادةً لحظة الاعتماد)
            return id;
        }

        /// <summary>إلغاء لقطة خاطئة (تبقى في السجل ملغاة مع السبب) لاعتماد غيرها.</summary>
        public static void VoidTakeover(int id, string reason)
        {
            if (Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM Closings WHERE IFNULL(Void,0)=0")) > 0)
                throw new InvalidOperationException("بعد لقطة الاستلام إقفالات شهرية معتمدة: تراجع عنها أولاً (من الأحدث) قبل إلغاء اللقطة.");
            using (Audit.Scope("إلغاء لقطة الاستلام رقم " + id))
            {
                Db.Exec("UPDATE CapitalSnapshots SET Void=1, VoidReason=@p1, VoidAt=@p2, VoidBy=@p3 WHERE Id=@p0 AND IFNULL(Void,0)=0",
                        id, reason ?? "", Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv), Session.User?.Id);
                Partners.DropTakeover(id);
            }
            Partners.SyncAssets();
        }
    }

    /// <summary>شاشة لقطة الاستلام: قبل الاعتماد تعرض الأرقام الآن وتطلب النقد المعدود؛ بعده تعرض اللقطة مقابل الآن.</summary>
    public class TakeoverForm : Form
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        readonly DataGridView grid = new DataGridView();
        readonly FlowLayoutPanel bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, MinimumSize = new Size(0, 62), Padding = new Padding(8), BackColor = Color.FromArgb(235, 242, 250) };
        readonly Label lblStatus = new Label { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(8, 10, 8, 0), Font = new Font("Segoe UI", 11, FontStyle.Bold) };
        readonly TextBox txtCash = new TextBox { Width = 150, Font = new Font("Segoe UI", 13), TextAlign = HorizontalAlignment.Center, Margin = new Padding(4, 6, 4, 0) };
        readonly TextBox txtUsd = new TextBox { Width = 100, Font = new Font("Segoe UI", 13), TextAlign = HorizontalAlignment.Center, Margin = new Padding(4, 6, 4, 0), Text = "0" };
        readonly TextBox txtUncounted = new TextBox { Width = 150, Font = new Font("Segoe UI", 13), TextAlign = HorizontalAlignment.Center, Margin = new Padding(4, 6, 4, 0), Text = "0" };
        readonly TextBox txtNote = new TextBox { Width = 260, Font = new Font("Segoe UI", 12), Margin = new Padding(4, 7, 4, 0) };
        readonly bool admin;
        CapitalFigures now;     // يُحسب عند الفتح والاعتماد فقط (لا مع كل حرف يُكتب)

        public TakeoverForm()
        {
            UI.Rtl(this);
            Text = "لقطة الاستلام (رأس المال عند بدء الشراكة)";
            WindowState = FormWindowState.Maximized;
            admin = Session.Can(Perm.Admin);
            UI.SetupGrid(grid, true);
            grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            Controls.Add(grid);
            Controls.Add(lblStatus);
            Controls.Add(bar);
            foreach (var t in new[] { txtCash, txtUsd, txtUncounted }) t.TextChanged += (a, b) => { if (Capital.ActiveTakeover() == null) Fill(); };
            Reload();
        }

        Button Btn(string text, Action act, Color? back = null)
        {
            var b = new Button { Text = text, AutoSize = true, Height = 40, Font = new Font("Segoe UI", 11, FontStyle.Bold), Margin = new Padding(4, 4, 4, 0) };
            if (back.HasValue) b.BackColor = back.Value;
            b.Click += (s, e) => act();
            bar.Controls.Add(b);
            return b;
        }

        void Status(string msg, bool error)
        {
            lblStatus.ForeColor = error ? Color.Firebrick : Color.DarkGreen;
            lblStatus.Text = msg;
        }

        static string M(double v) { return Money.F(v) + " ل.س"; }
        static string U(double v) { return v.ToString("#,0.##", Inv) + " $"; }

        void Reload()
        {
            now = Capital.Now();
            bar.Controls.Clear();
            DataRow s = Capital.ActiveTakeover();
            if (s == null)
            {
                bar.Controls.Add(UI.Lbl("النقد المعدود بالليرة:"));
                bar.Controls.Add(txtCash);
                bar.Controls.Add(UI.Lbl("وبالدولار:"));
                bar.Controls.Add(txtUsd);
                bar.Controls.Add(UI.Lbl("بضاعة غير مجرودة (تقدير):"));
                bar.Controls.Add(txtUncounted);
                bar.Controls.Add(UI.Lbl("ملاحظة:"));
                bar.Controls.Add(txtNote);
                var b = Btn("اعتماد اللقطة", Save, Color.FromArgb(200, 230, 200));
                b.Enabled = admin;
                if (!admin) Status("اعتماد اللقطة للمدير فقط.", true);
            }
            else
            {
                var b = Btn("إلغاء اللقطة (إن كانت خاطئة)...", VoidIt, Color.FromArgb(245, 215, 215));
                b.Enabled = admin;
            }
            Fill();
        }

        void Fill()
        {
            DataRow s = Capital.ActiveTakeover();
            var f = now ?? (now = Capital.Now());
            var t = new DataTable();
            t.Columns.Add("البند"); t.Columns.Add("عند الاستلام"); t.Columns.Add("الآن");
            void H(string x) { t.Rows.Add(x, "", ""); }

            if (s == null)
            {
                double cashSyp = Db.Num(txtCash.Text), cashUsd = Db.Num(txtUsd.Text), unc = Db.Num(txtUncounted.Text);
                double cash = cashSyp + cashUsd * f.Rate;
                string cntAt;
                int cnt = Capital.LastBaseCount(out cntAt);
                H("قبل الاعتماد: راجع الأرقام، واكتب النقد الموجود فعلاً في الصندوق");
                t.Rows.Add("آخر جرد افتتاحي أو كامل", cnt > 0 ? "رقم " + cnt + "، " + cntAt.Substring(0, Math.Min(16, cntAt.Length)) : "⚠ لا يوجد: اعمل جرداً افتتاحياً أولاً (أو اكتب تقديراً للبضاعة غير المجرودة)", "");
                t.Rows.Add("البضاعة بسعر الشراء (" + f.StockItems + " صنف)", M(f.StockValue), "");
                if (f.ByValueText != "") t.Rows.Add("   منها بضاعة بالقيمة: " + f.ByValueText, M(f.ByValue), "");
                if (f.ByValueMissing != "") t.Rows.Add("   ⚠ بضاعة بالقيمة لم تُكتب قيمتها (قيمتها 0 هنا)", f.ByValueMissing, "");
                if (f.NoCostInStock > 0) t.Rows.Add("   ⚠ أصناف في المخزون بلا سعر شراء (قيمتها 0 هنا)", f.NoCostInStock.ToString(), "");
                if (f.NegativeItems > 0) t.Rows.Add("   ⚠ أصناف مخزونها سالب (لا تُحسب)", f.NegativeItems.ToString(), "");
                t.Rows.Add("بضاعة غير مجرودة (تقدير متفق عليه)", M(unc), "");
                t.Rows.Add("الأصول الثابتة (" + f.AssetCount + "، بسعر الشراء)", M(f.Assets), "");
                t.Rows.Add("النقد المعدود", M(cash) + (cashUsd != 0 ? "  (" + U(cashUsd) + " بسعر " + f.Rate.ToString("0.##", Inv) + ")" : ""), "");
                t.Rows.Add("ديون الزبائن (لنا)", M(f.CustDebt), "");
                t.Rows.Add("ديون الموردين (علينا)", M(f.SupDebt) + (f.SupUsd != 0 ? "  (منها " + U(f.SupUsd) + ")" : ""), "");
                double cap = f.StockValue + unc + f.Assets + cash + f.CustDebt - f.SupDebt;
                t.Rows.Add("رأس المال عند الاستلام", M(cap), "");
                t.Rows.Add("بالدولار (سعر الصرف " + f.Rate.ToString("0.##", Inv) + ")", U(cap / f.Rate), "");
            }
            else
            {
                double rate = Db.D(s["Rate"]);
                string at = Convert.ToString(s["At"]);
                H("لقطة الاستلام رقم " + s["Id"] + "، " + at.Substring(0, 16) + (Convert.ToString(s["Note"]) != "" ? "، " + s["Note"] : "") + " (لا تُعدَّل)");
                t.Rows.Add("سعر الصرف", rate.ToString("0.##", Inv), f.Rate.ToString("0.##", Inv));
                t.Rows.Add("البضاعة بسعر الشراء", M(Db.D(s["StockValue"])) + " (" + s["StockItems"] + " صنف)", M(f.StockValue) + " (" + f.StockItems + " صنف)");
                t.Rows.Add("بضاعة غير مجرودة (تقدير)", M(Db.D(s["Uncounted"])), M(f.Uncounted) + (Db.D(s["Uncounted"]) > 0 && f.Uncounted == 0 ? " (دخلت في جرد كامل لاحق)" : ""));
                t.Rows.Add("الأصول الثابتة (رفوف ومعدات)", M(Db.D(s["Assets"])), M(f.Assets) + " (" + f.AssetCount + ")");
                t.Rows.Add("النقد", M(Db.D(s["Cash"])) + (Db.D(s["CashUsd"]) != 0 ? " (منه " + U(Db.D(s["CashUsd"])) + ")" : ""), M(f.Cash) + " (محسوب)");
                t.Rows.Add("ديون الزبائن (لنا)", M(Db.D(s["CustDebt"])), M(f.CustDebt));
                t.Rows.Add("ديون الموردين (علينا)", M(Db.D(s["SupDebt"])), M(f.SupDebt));
                t.Rows.Add("رأس المال", M(Db.D(s["Capital"])), M(f.Capital));
                t.Rows.Add("رأس المال بالدولار", U(Db.D(s["CapitalUsd"])), U(f.CapitalUsd));
                t.Rows.Add("النمو منذ الاستلام", "", M(f.Capital - Db.D(s["Capital"])) + "   |   " + U(f.CapitalUsd - Db.D(s["CapitalUsd"])));
                t.Rows.Add("النمو بالدولار يُظهر إن كان النمو حقيقياً أم من تغيّر سعر الصرف. النقد الآن = نقد الاستلام + كل ما قُبض ودُفع بعده.", "", "");
            }
            grid.DataSource = t;
            UI.Col(grid, 0).FillWeight = 46; UI.Col(grid, 1).FillWeight = 27; UI.Col(grid, 2).FillWeight = 27;
            foreach (DataGridViewRow r in grid.Rows)
            {
                string label = Convert.ToString(r.Cells[0].Value);
                if (Convert.ToString(r.Cells[1].Value) == "" && Convert.ToString(r.Cells[2].Value) == "")
                { r.DefaultCellStyle.BackColor = Color.LightSteelBlue; r.DefaultCellStyle.Font = new Font("Segoe UI", 12, FontStyle.Bold); }
                if (label.StartsWith("رأس المال") || label.StartsWith("النمو"))
                { r.DefaultCellStyle.Font = new Font("Segoe UI", 13, FontStyle.Bold); r.DefaultCellStyle.BackColor = Color.LightYellow; }
            }
            grid.ClearSelection();
        }

        void Save()
        {
            if (string.IsNullOrWhiteSpace(txtCash.Text)) { Status("اكتب النقد الموجود في الصندوق (ولو 0).", true); txtCash.Focus(); return; }
            double cashSyp = Db.Num(txtCash.Text), cashUsd = Db.Num(txtUsd.Text), unc = Db.Num(txtUncounted.Text);
            if (cashSyp < 0 || cashUsd < 0 || unc < 0) { Status("القيم لا تكون سالبة.", true); return; }
            if (Capital.LastBaseCount(out _) == 0 && unc == 0 &&
                !UI.Confirm(this, "لم يُعمل جرد افتتاحي أو كامل، ولم يُكتب تقدير للبضاعة غير المجرودة.\nقيمة البضاعة من المخزون الحالي في البرنامج (وفيه أصناف سالبة).\nالاعتماد على أي حال؟")) return;
            var f = Capital.Now();
            double cap = f.StockValue + unc + f.Assets + cashSyp + cashUsd * f.Rate + f.CustDebt - f.SupDebt;
            if (!UI.Confirm(this, (f.ByValueMissing != "" ? "⚠ لم تُكتب قيمة: " + f.ByValueMissing + " (من شاشة بضاعة بالقيمة)، فلن تدخل في رأس المال.\n\n" : "") + "اعتماد لقطة الاستلام؟\n\nرأس المال عند الاستلام: " + M(cap) + " (" + U(cap / f.Rate) + ")\n\n" +
                                  "هي نقطة الصفر للشراكة، ولا تُعدَّل بعد الاعتماد (يمكن إلغاؤها فقط مع ذكر السبب).")) return;
            try
            {
                int id = Capital.SaveTakeover(cashSyp, cashUsd, unc, txtNote.Text.Trim());
                Reload();
                Status("✓ اعتُمدت لقطة الاستلام رقم " + id + ".", false);
            }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        void VoidIt()
        {
            DataRow s = Capital.ActiveTakeover();
            if (s == null) return;
            string reason = Prompt.Ask("إلغاء لقطة الاستلام", "اللقطة تبقى في السجل ملغاة. سبب الإلغاء:", "");
            if (reason == null) return;
            if (reason.Trim() == "") { Status("اكتب سبب الإلغاء.", true); return; }
            if (!UI.Confirm(this, "إلغاء لقطة الاستلام رقم " + s["Id"] + "؟ بعدها يمكن اعتماد لقطة جديدة.")) return;
            Capital.VoidTakeover(Convert.ToInt32(s["Id"]), reason.Trim());
            Reload();
            Status("أُلغيت اللقطة. يمكنك اعتماد لقطة جديدة.", false);
        }
    }
}
