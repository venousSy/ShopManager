using System;
using System.Data;
using System.Drawing;
using System.Drawing.Printing;
using System.Globalization;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// كشف يومي بأرصدة الزبائن المدينين: الاسم | الرصيد | آخر حركة فقط (بلا ملاحظة ولا تنبيه ولا حالة)،
    /// يُطبع إيصالاً واحداً متصلاً على طابعة الإيصالات 80mm كل يوم في الساعة المحددة بتوقيت البرنامج (دمشق).
    /// </summary>
    public static class DailyBalances
    {
        const string KeyEnabled = "daily_bal_print", KeyTime = "daily_bal_time", KeyLast = "daily_bal_last";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static bool Enabled { get { return Db.Get(KeyEnabled, "1") == "1"; } set { Db.Set(KeyEnabled, value ? "1" : "0"); } }
        public static string TimeText { get { return Db.Get(KeyTime, "23:15"); } set { Db.Set(KeyTime, value); } }

        public static bool TryParseTime(string s, out TimeSpan t)
        {
            t = TimeSpan.Zero;
            DateTime d;
            if (!DateTime.TryParseExact((s ?? "").Trim(), new[] { "H:mm", "HH:mm", "H" }, Inv, DateTimeStyles.None, out d)) return false;
            t = d.TimeOfDay;
            return true;
        }

        /// <summary>
        /// يُستدعى كل نصف دقيقة من الشاشة الرئيسية. يطبع مرة واحدة في اليوم عند بلوغ الساعة المحددة،
        /// أو عند فتح البرنامج بعدها في اليوم نفسه إن لم يُطبع بعد. التاريخ يُحفظ في القاعدة قبل الطباعة
        /// كي لا يتكرر الطبع كل دقيقة إذا تعطلت الطابعة، ولا يطبعه الجهاز الآخر بعد استلام الوردية.
        /// </summary>
        public static void Tick()
        {
            if (!Enabled) return;
            TimeSpan at;
            if (!TryParseTime(TimeText, out at)) return;
            DateTime now = Clock.Now;
            if (now.TimeOfDay < at) return;
            string today = now.ToString("yyyy-MM-dd", Inv);
            if (Db.Get(KeyLast, "") == today) return;
            Db.Set(KeyLast, today);
            Log("طباعة تلقائية (الموعد " + TimeText + ")");
            Print(false, true);
        }

        /// <summary>سجلّ قصير لكل محاولة طباعة في daily_print.log بجانب البرنامج، لمعرفة ما جرى إن لم يخرج الورق.</summary>
        static void Log(string msg)
        {
            try
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "daily_print.log"),
                    Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) + "  " + msg + "\r\n");
            }
            catch { }
        }

        /// <summary>الزبائن الذين عليهم رصيد مستحق، بالترتيب الأبجدي.</summary>
        static DataTable Load()
        {
            return Db.Query("SELECT Name, Bal, LastDate FROM (" + Sql.CustomerBaseSql() + ") WHERE Bal > 0.5 AND Archived=0 ORDER BY Name");
        }

        /// <param name="preview">معاينة على الشاشة بدل الطباعة.</param>
        /// <param name="automatic">طباعة الساعة المحددة: لا تُفتح نافذة حفظ ملف إن لم تكن هناك طابعة حقيقية.</param>
        public static void Print(bool preview, bool automatic = false)
        {
            DataTable t;
            try { t = Load(); }
            catch (Exception ex) { Log("فشل حساب الأرصدة: " + ex.Message); if (!automatic) UI.Warn(null, "تعذّر حساب الأرصدة: " + ex.Message); return; }
            string shop = Db.Get("shop_name");
            string when = Clock.Now.ToString("yyyy-MM-dd  HH:mm", Inv);

            float height;
            using (var bmp = new Bitmap(1, 1))
            using (var mg = Graphics.FromImage(bmp))
            {
                mg.PageUnit = GraphicsUnit.Document; mg.PageScale = 3f;   // 1/100 إنش مثل الطابعة
                height = Draw(mg, t, shop, when, 2, MaxWidth, false);
            }

            var doc = new PrintDocument { DocumentName = "أرصدة الزبائن" };
            Audit.WhenPrinted(doc, "طباعة أرصدة الزبائن", (automatic ? "الطباعة اليومية التلقائية: " : "") + t.Rows.Count + " زبون");
            string printer = Db.Get("receipt_printer", "");
            if (printer != "")
            {
                doc.PrinterSettings.PrinterName = printer;
                if (!doc.PrinterSettings.IsValid) doc.PrinterSettings = new PrinterSettings();
            }
            if (!preview && IsVirtual(doc.PrinterSettings.PrinterName))
            {
                if (automatic) { Log("لم يُطبع: لا توجد طابعة إيصالات حقيقية (" + doc.PrinterSettings.PrinterName + ")"); return; }   // لا طابعة إيصالات: لا نفتح "حفظ كملف" وحدها في الساعة المحددة
                preview = true;
            }
            doc.DefaultPageSettings.PaperSize = new PaperSize("Receipt 80mm", PaperWidth, (int)Math.Ceiling(height) + 40);
            doc.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);
            doc.PrintPage += (a, e) =>
            {
                float avail = e.PageSettings.PrintableArea.Width;
                float W = Math.Min(avail > 50 ? avail : MaxWidth, MaxWidth) - 4;
                Draw(e.Graphics, t, shop, when, 2, W, true);
                e.HasMorePages = false;
            };

            if (preview)
            {
                using (var dlg = new PrintPreviewDialog { Document = doc, Width = 520, Height = 800 }) dlg.ShowDialog();
                return;
            }
            try
            {
                doc.PrintController = new StandardPrintController();
                doc.Print();
                Log("أُرسل إلى الطابعة " + doc.PrinterSettings.PrinterName + ": " + t.Rows.Count + " زبون");
            }
            catch (Exception ex)
            {
                Log("فشلت الطباعة على " + doc.PrinterSettings.PrinterName + ": " + ex.Message);
                UI.Warn(null, "تعذّرت طباعة كشف أرصدة الزبائن: " + ex.Message + "\nتأكد أن طابعة الإيصالات موصولة ومشغّلة.");
            }
        }

        const int PaperWidth = 315;      // 80mm بوحدة 1/100 إنش
        const float MaxWidth = 279;

        internal static bool IsVirtual(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            foreach (var k in new[] { "pdf", "xps", "onenote", "fax", "send to", "document writer" })
                if (n.Contains(k)) return true;
            return false;
        }

        /// <summary>يرسم الكشف (أو يقيسه فقط) ويعيد ارتفاعه. أعمدة من اليمين: الاسم | الرصيد | آخر حركة.</summary>
        static float Draw(Graphics g, DataTable t, string shop, string when, float L, float W, bool draw)
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.SingleBitPerPixelGridFit;   // حراري: أبيض/أسود صافٍ
            const string F = "Tahoma";
            using (var fShop = new Font(F, 14, FontStyle.Bold))
            using (var fBanner = new Font(F, 11, FontStyle.Bold))
            using (var fHead = new Font(F, 9, FontStyle.Bold))
            using (var fItem = new Font(F, 9, FontStyle.Bold))
            using (var fDate = new Font(F, 8))
            using (var fTotal = new Font(F, 10, FontStyle.Bold))
            using (var ctr = new StringFormat { Alignment = StringAlignment.Center })
            using (var right = new StringFormat { FormatFlags = StringFormatFlags.DirectionRightToLeft, Alignment = StringAlignment.Near })
            using (var num = new StringFormat { Alignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            using (var solid = new Pen(Color.Black, 1.5f))
            using (var thin = new Pen(Color.Black, 0.6f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot })
            {
                float y = 4;
                Func<string, Font, StringFormat, float, float, Brush, float> textAt = (s, f, sf, x, w, br) =>
                {
                    int wi = (int)Math.Max(1, w);
                    SizeF sz = g.MeasureString(s, f, wi, sf);
                    if (draw) g.DrawString(s, f, br, new RectangleF(x + (w - wi), y, wi, sz.Height + 1), sf);
                    return sz.Height;
                };
                Func<string, Font, StringFormat, float, float, float> text = (s, f, sf, x, w) => textAt(s, f, sf, x, w, Brushes.Black);
                Action<Pen, float> rule = (p, gap) => { y += gap; if (draw) g.DrawLine(p, L, y, L + W, y); y += gap; };

                // ---- الرأس ----
                if (!string.IsNullOrWhiteSpace(shop)) y += text(shop, fShop, ctr, L, W);
                y += 4;
                float bh = g.MeasureString("أرصدة الزبائن", fBanner, (int)W, ctr).Height + 6;
                if (draw) g.FillRectangle(Brushes.Black, L, y, W, bh);
                y += 3; textAt("أرصدة الزبائن", fBanner, ctr, L, W, Brushes.White); y += bh - 3;
                y += 2;
                y += text(when, fDate, num, L, W);   // التاريخ وحده في سطره (بعد الحروف العربية ينقلب ترتيبه)

                // ---- الجدول ----
                float cName = W * 0.48f, cBal = W * 0.27f, cDate = W - cName - cBal;
                float xName = L + W - cName, xBal = xName - cBal, xDate = L;
                rule(solid, 3);
                float hh = text("الاسم", fHead, right, xName, cName);
                text("الرصيد", fHead, ctr, xBal, cBal);
                text("آخر حركة", fHead, ctr, xDate, cDate);
                y += hh;
                rule(solid, 2);

                double total = 0;
                for (int i = 0; i < t.Rows.Count; i++)
                {
                    DataRow r = t.Rows[i];
                    double bal = Db.D(r["Bal"]);
                    total += bal;
                    float h1 = text(Convert.ToString(r["Name"]), fItem, right, xName, cName - 2);
                    float h2 = text(bal.ToString(Money.Format), fItem, num, xBal, cBal);
                    text(Convert.ToString(r["LastDate"]), fDate, num, xDate, cDate);
                    y += Math.Max(h1, h2) + 1;
                    if (i < t.Rows.Count - 1) rule(thin, 1.5f);
                }
                rule(solid, 3);

                // ---- المجموع ----
                float l1 = text("عدد الزبائن", fTotal, right, L + W * 0.45f, W * 0.55f);
                text(t.Rows.Count.ToString(), fTotal, num, L, W * 0.45f);
                y += l1;
                float l2 = text("المجموع (ل.س)", fTotal, right, L + W * 0.45f, W * 0.55f);   // العملة في العنوان: بجانب الرقم ينقلب ترتيبها
                text(total.ToString(Money.Format), fTotal, num, L, W * 0.45f);
                y += l2;
                return y + 30;   // فراغ قبل القصّ
            }
        }
    }
}
