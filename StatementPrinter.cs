using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Printing;
using System.Globalization;

namespace ShopManager
{
    /// <summary>
    /// طباعة كشف حساب زبون على طابعة الإيصالات 80mm، كما يظهر في شاشة الكشف (الأسطر المطوية سطر واحد).
    /// أعمدة من اليمين: البيان (والتاريخ تحته) | عليه | دفع | الرصيد، ثم الرصيد المطلوب بخط كبير.
    /// </summary>
    public static class StatementPrinter
    {
        /// <summary>حدّ الأسطر المطبوعة: إن زادت تُطبع آخرها مسبوقة بسطر "رصيد منقول".</summary>
        public const int MaxRows = 100;
        const int PaperWidth = 315;      // 80mm بوحدة 1/100 إنش
        const float MaxWidth = 279;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <param name="preview">معاينة على الشاشة بدل الطباعة. إن لم تكن هناك طابعة حقيقية تُفتح المعاينة دائماً.</param>
        public static void Print(System.Windows.Forms.IWin32Window owner, string customer, List<WhatsApp.StmtRow> rows, double balance, bool preview)
        {
            var list = WhatsApp.CapRows(rows, MaxRows);
            string shop = Db.Get("shop_name", ""), phone = Db.Get("shop_phone", "");
            string when = Clock.Now.ToString("yyyy-MM-dd  HH:mm", Inv);

            float height;
            using (var bmp = new Bitmap(1, 1))
            using (var mg = Graphics.FromImage(bmp))
            {
                mg.PageUnit = GraphicsUnit.Document; mg.PageScale = 3f;   // 1/100 إنش مثل الطابعة
                height = Draw(mg, shop, phone, customer, when, list, balance, 2, MaxWidth, false);
            }

            var doc = new PrintDocument { DocumentName = "كشف حساب " + customer };
            Audit.WhenPrinted(doc, "طباعة كشف حساب", "كشف حساب " + customer + "، الرصيد " + Audit.M(balance) + " ل.س، " + list.Count + " سطر", "Customers", null, customer);
            string printer = Db.Get("receipt_printer", "");
            if (printer != "")
            {
                doc.PrinterSettings.PrinterName = printer;
                if (!doc.PrinterSettings.IsValid) doc.PrinterSettings = new PrinterSettings();
            }
            if (!preview && DailyBalances.IsVirtual(doc.PrinterSettings.PrinterName)) preview = true;
            doc.DefaultPageSettings.PaperSize = new PaperSize("Receipt 80mm", PaperWidth, (int)Math.Ceiling(height) + 40);
            doc.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);
            doc.PrintPage += (a, e) =>
            {
                float avail = e.PageSettings.PrintableArea.Width;
                float W = Math.Min(avail > 50 ? avail : MaxWidth, MaxWidth) - 4;
                Draw(e.Graphics, shop, phone, customer, when, list, balance, 2, W, true);
                e.HasMorePages = false;
            };

            if (preview)
            {
                using (var dlg = new System.Windows.Forms.PrintPreviewDialog { Document = doc, Width = 520, Height = 800 })
                    dlg.ShowDialog(owner);
                return;
            }
            try
            {
                doc.PrintController = new StandardPrintController();
                doc.Print();
            }
            catch (Exception ex)
            {
                UI.Warn(owner, "تعذّرت طباعة كشف الحساب: " + ex.Message + "\nتأكد أن طابعة الإيصالات موصولة ومشغّلة.");
            }
        }

        /// <summary>يرسم الكشف (أو يقيسه فقط) ويعيد ارتفاعه.</summary>
        static float Draw(Graphics g, string shop, string phone, string customer, string when,
                          List<WhatsApp.StmtRow> rows, double balance, float L, float W, bool draw)
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.SingleBitPerPixelGridFit;   // حراري: أبيض/أسود صافٍ
            const string F = "Tahoma";
            using (var fShop = new Font(F, 14, FontStyle.Bold))
            using (var fBanner = new Font(F, 11, FontStyle.Bold))
            using (var fName = new Font(F, 11, FontStyle.Bold))
            using (var fHead = new Font(F, 8, FontStyle.Bold))
            using (var fItem = new Font(F, 8, FontStyle.Bold))
            using (var fNum = new Font(F, 8, FontStyle.Bold))
            using (var fNumSmall = new Font(F, 6.5f, FontStyle.Bold))
            using (var fDate = new Font(F, 7))
            using (var fSub = new Font(F, 7.5f))
            using (var fTotal = new Font(F, 10, FontStyle.Bold))
            using (var fBig = new Font(F, 15, FontStyle.Bold))
            using (var ctr = new StringFormat { Alignment = StringAlignment.Center })
            using (var ctrRtl = new StringFormat { Alignment = StringAlignment.Center, FormatFlags = StringFormatFlags.DirectionRightToLeft })
            using (var numRight = new StringFormat { Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.NoWrap })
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
                // رقم في عمود ضيق: خط أصغر إن لم يتسع، بدل أن يُقصّ
                Func<string, float, float, float> number = (s, x, w) =>
                    text(s, g.MeasureString(s, fNum).Width <= w ? fNum : fNumSmall, num, x, w);
                Action<Pen, float> rule = (p, gap) => { y += gap; if (draw) g.DrawLine(p, L, y, L + W, y); y += gap; };
                Func<double, string> amt = v => Math.Abs(v) < 0.005 ? "" : v.ToString(Money.Format);

                // ---- الرأس ----
                if (!string.IsNullOrWhiteSpace(shop)) y += text(shop, fShop, ctr, L, W);
                if (!string.IsNullOrWhiteSpace(phone)) y += Brand.PhoneLine(g, phone, fDate, L, W, y, draw);
                y += 4;
                float bh = g.MeasureString("كشف حساب", fBanner, (int)W, ctr).Height + 6;
                if (draw) g.FillRectangle(Brushes.Black, L, y, W, bh);
                y += 3; textAt("كشف حساب", fBanner, ctr, L, W, Brushes.White); y += bh - 3;
                y += 3;
                y += text(customer, fName, ctr, L, W);
                y += text(when, fDate, num, L, W);   // التاريخ وحده في سطره (بعد الحروف العربية ينقلب ترتيبه)

                // ---- الجدول ----
                float cText = W * 0.40f, cNum = (W - cText) / 3f;
                float xText = L + W - cText, xDebit = xText - cNum, xCredit = xDebit - cNum, xBal = L;
                rule(solid, 3);
                float hh = text("البيان", fHead, right, xText, cText);
                text("عليه", fHead, ctr, xDebit, cNum);
                text("دفع", fHead, ctr, xCredit, cNum);
                text("الرصيد", fHead, ctr, xBal, cNum);
                y += hh;
                rule(solid, 2);

                for (int i = 0; i < rows.Count; i++)
                {
                    var r = rows[i];
                    float top = y;
                    float hn = Math.Max(number(amt(r.Debit), xDebit, cNum),
                               Math.Max(number(amt(r.Credit), xCredit, cNum), number(r.Balance.ToString(Money.Format), xBal, cNum)));
                    // البيان ثم التاريخ تحته في سطر مستقل (التاريخ بعد حروف عربية ينقلب)
                    y += text((r.Fold ? "▪ " : "") + r.Text, fItem, right, xText, cText - 2);
                    string day = r.Date.Length >= 10 ? r.Date.Substring(0, 10) : r.Date;
                    if (day != "" && !r.Fold) y += text(day, fDate, numRight, xText, cText - 2);
                    y = Math.Max(y, top + hn) + 1;
                    // أصناف الفاتورة: الاسم في عمود البيان (مزاح قليلاً)، ومبلغه في عمود "عليه"
                    foreach (var it in r.Items)
                    {
                        float ih = text("- " + it[0], fSub, right, xText, cText - 8);
                        text(it[1], fSub, num, xDebit, cNum);
                        y += ih;
                    }
                    if (r.Items.Count > 0) y += 2;
                    if (i < rows.Count - 1) rule(thin, 1.5f);
                }
                rule(solid, 3);

                // ---- الرصيد ----
                string lbl = balance > 0.005 ? "المطلوب منه (ل.س)" : balance < -0.005 ? "رصيد له (ل.س)" : "الحساب مُصفّى";
                y += text(lbl, fTotal, ctrRtl, L, W);   // RTL وإلا انعكست الأقواس
                if (Math.Abs(balance) >= 0.005) y += text(Math.Abs(balance).ToString(Money.Format), fBig, num, L, W);
                if (Brand.ShowFacebook)
                {
                    rule(solid, 4);
                    y += Brand.FacebookBlock(g, L, W, y, 90, fHead, fTotal, fDate, draw);
                }
                return y + 30;   // فراغ قبل القصّ
            }
        }
    }
}
