using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// إرسال فاتورة بيع أو كشف حساب على واتساب كصورة.
    /// واتساب لا يسمح لبرنامج بالإرسال وحده، فالطريقة: تُحفظ الصورة (مجلد whatsapp بجانب البرنامج) وتُنسخ إلى الحافظة،
    /// ثم يُفتح واتساب (على محادثة الزبون مباشرة إن كان رقمه مسجّلاً)، والمستخدم يلصق Ctrl+V ويضغط إرسال.
    /// </summary>
    public static class WhatsApp
    {
        public sealed class StmtRow
        {
            public string Date = "", Text = ""; public double Debit, Credit, Balance; public bool Fold;
            /// <summary>تفاصيل فاتورة البيع تحت سطرها: [0] البيان ("شيبس × 2")، [1] المبلغ ("3,000" أو "هدية" أو "-500" للخصم).</summary>
            public List<string[]> Items = new List<string[]>();
        }

        /// <summary>حدّ أسطر صورة الكشف: إن زادت تُرسل آخرها مسبوقة بسطر "رصيد منقول".</summary>
        public const int MaxStatementRows = 60;

        const string StoreAppId = @"shell:AppsFolder\5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App";

        // ---------------- الإرسال ----------------

        public static void SendSale(IWin32Window owner, int saleId)
        {
            using (Bitmap img = InvoicePrinter.SaleImage(saleId))
            {
                if (img == null) { UI.Warn(owner, "الفاتورة رقم " + saleId + " غير موجودة."); return; }
                string phone = Convert.ToString(Db.Scalar("SELECT IFNULL(c.Phone,'') FROM Sales s LEFT JOIN Customers c ON c.Id=s.CustomerId WHERE s.Id=@p0", saleId));
                Send(owner, img, phone, "فاتورة البيع رقم " + saleId, "فاتورة " + saleId);
            }
        }

        /// <param name="noPhoneHint">ما يُقال للمستخدم إن لم يكن هناك رقم (الافتراضي: افتح محادثة الزبون).</param>
        public static void Send(IWin32Window owner, Bitmap img, string phone, string what, string fileName, string noPhoneHint = null)
        {
            string file = "";
            try
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "whatsapp");
                Directory.CreateDirectory(dir);
                file = Path.Combine(dir, SafeName(fileName) + " " + Clock.Now.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture) + ".png");
                img.Save(file, ImageFormat.Png);
            }
            catch { file = ""; }      // الحفظ للأرشيف فقط؛ الإرسال يكمل من الحافظة

            try
            {
                var data = new DataObject();
                data.SetImage(img);
                using (var ms = new MemoryStream())
                {
                    img.Save(ms, ImageFormat.Png);
                    data.SetData("PNG", false, ms);
                    Clipboard.SetDataObject(data, true, 5, 150);
                }
            }
            catch (Exception ex)
            {
                UI.Warn(owner, "تعذّر نسخ الصورة: " + ex.Message + (file != "" ? "\nالصورة محفوظة هنا ويمكنك إرسالها يدوياً:\n" + file : ""));
                return;
            }

            string num = NormalizePhone(phone);
            Audit.Event("إرسال واتساب", what + (num != "" ? " إلى الرقم " + phone : " (بلا رقم مسجّل)"), "App", null, what);
            UI.Info(owner, "صورة " + what + " جاهزة ومنسوخة." + "\n\n" +
                (num != "" ? "سيُفتح واتساب على محادثة الرقم " + phone + "." : "سيُفتح واتساب: " + (noPhoneHint ?? "افتح محادثة الزبون (رقمه غير مسجّل في البرنامج؛ تقدر تضيفه من الزبائن ← تعديل).")) +
                "\nبعدها اضغط Ctrl+V داخل المحادثة ثم إرسال." +
                (file != "" ? "\n\nالصورة محفوظة أيضاً في مجلد whatsapp بجانب البرنامج." : ""));
            if (!Open(num))
                UI.Warn(owner, "لم يُفتح واتساب تلقائياً. افتحه يدوياً والصق الصورة (Ctrl+V) في محادثة الزبون.");
        }

        /// <summary>يفتح واتساب: على محادثة الرقم إن وُجد، وإلا البرنامج نفسه.</summary>
        static bool Open(string num)
        {
            var tries = new List<string>();
            if (num != "") tries.Add("whatsapp://send?phone=" + num);
            else tries.Add(StoreAppId);
            tries.Add("whatsapp://");
            foreach (string t in tries)
            {
                try
                {
                    if (t.StartsWith("shell:")) Process.Start(new ProcessStartInfo("explorer.exe", t) { UseShellExecute = true });
                    else Process.Start(new ProcessStartInfo(t) { UseShellExecute = true });
                    return true;
                }
                catch { }
            }
            return false;
        }

        /// <summary>رقم بصيغة دولية بلا + ولا أصفار أولى. أرقام سوريا: 09xxxxxxxx أو 9xxxxxxxx ← 9639xxxxxxxx.</summary>
        public static string NormalizePhone(string phone)
        {
            var sb = new StringBuilder();
            foreach (char ch in phone ?? "")
            {
                if (ch >= '0' && ch <= '9') sb.Append(ch);
                else if (ch >= '٠' && ch <= '٩') sb.Append((char)('0' + ch - '٠'));   // أرقام عربية ٠-٩
                else if (ch >= '۰' && ch <= '۹') sb.Append((char)('0' + ch - '۰'));   // أرقام فارسية
            }
            string s = sb.ToString();
            if (s.StartsWith("00")) s = s.Substring(2);
            if (s.Length == 10 && s.StartsWith("09")) s = "963" + s.Substring(1);
            else if (s.Length == 9 && s.StartsWith("9")) s = "963" + s;
            return s.Length >= 8 ? s : "";
        }

        static string SafeName(string s)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s.Trim();
        }

        // ---------------- صورة كشف الحساب ----------------

        /// <summary>صورة كشف حساب بعرض 1000 نقطة: اسم المحل، "كشف حساب"، الزبون والتاريخ، الجدول، ثم الرصيد المطلوب.</summary>
        /// <summary>إن زادت الأسطر عن الحد: آخرها فقط، مسبوقة بسطر "رصيد منقول". للصورة وللطباعة.</summary>
        internal static List<StmtRow> CapRows(List<StmtRow> rows, int max)
        {
            var list = rows.ToList();
            if (list.Count <= max) return list;
            var carry = list[list.Count - max - 1];
            list = list.Skip(list.Count - max).ToList();
            list.Insert(0, new StmtRow { Date = carry.Date, Text = "رصيد منقول (ما قبل هذه الحركات)", Balance = carry.Balance, Fold = true });
            return list;
        }

        public static Bitmap StatementImage(string customer, List<StmtRow> rows, double balance)
        {
            var list = CapRows(rows, MaxStatementRows);
            const int W = 1000;
            float h;
            using (var b0 = new Bitmap(1, 1))
            using (var g0 = Graphics.FromImage(b0))
                h = DrawStatement(g0, W, customer, list, balance, false);
            var bmp = new Bitmap(W, (int)Math.Ceiling(h));
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                DrawStatement(g, W, customer, list, balance, true);
            }
            return bmp;
        }

        static float DrawStatement(Graphics g, int W, string customer, List<StmtRow> rows, double balance, bool draw)
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            const string F = "Tahoma";
            const float M = 24;
            float inner = W - 2 * M;
            string shop = Db.Get("shop_name", ""), phone = Db.Get("shop_phone", "");
            using (var fShop = new Font(F, 22, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fBanner = new Font(F, 18, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fInfo = new Font(F, 15, GraphicsUnit.Pixel))
            using (var fInfoB = new Font(F, 15, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fCell = new Font(F, 14, GraphicsUnit.Pixel))
            using (var fCellB = new Font(F, 14, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fBig = new Font(F, 22, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var ctr = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var rtl = new StringFormat { FormatFlags = StringFormatFlags.DirectionRightToLeft, Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
            using (var ltrRight = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            using (var ltrLeft = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            using (var grid = new Pen(Color.FromArgb(190, 190, 190), 1))
            using (var headBg = new SolidBrush(Color.FromArgb(232, 232, 232)))
            using (var foldBg = new SolidBrush(Color.FromArgb(221, 235, 250)))
            using (var altBg = new SolidBrush(Color.FromArgb(248, 248, 248)))
            using (var dark = new SolidBrush(Color.FromArgb(40, 40, 40)))
            using (var fSub = new Font(F, 13, GraphicsUnit.Pixel))
            using (var subBrush = new SolidBrush(Color.FromArgb(70, 70, 70)))
            using (var subBg = new SolidBrush(Color.FromArgb(252, 250, 240)))
            {
                float y = 18;
                Func<string, Font, float, float> hText = (s, f, w) => g.MeasureString(s, f, (int)Math.Max(1, w), rtl).Height;

                if (!string.IsNullOrWhiteSpace(shop))
                {
                    float hs = g.MeasureString(shop, fShop).Height + 4;
                    if (draw) g.DrawString(shop, fShop, Brushes.Black, new RectangleF(M, y, inner, hs), ctr);
                    y += hs;
                }
                if (!string.IsNullOrWhiteSpace(phone)) y += Brand.PhoneLine(g, phone, fInfo, M, inner, y, draw, true) + 2;
                y += 6;
                float hb = g.MeasureString("كشف حساب", fBanner).Height + 10;
                if (draw)
                {
                    g.FillRectangle(dark, M, y, inner, hb);
                    g.DrawString("كشف حساب", fBanner, Brushes.White, new RectangleF(M, y, inner, hb), ctr);
                }
                y += hb + 8;

                float hi = Math.Max(hText("الزبون: " + customer, fInfoB, inner * 0.6f), 24);
                if (draw)
                {
                    g.DrawString("الزبون: " + customer, fInfoB, Brushes.Black, new RectangleF(M + inner * 0.4f, y, inner * 0.6f, hi), rtl);
                    g.DrawString(Clock.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), fInfo, Brushes.Black, new RectangleF(M, y, inner * 0.4f, hi), ltrLeft);
                }
                y += hi + 8;

                // الجدول من اليمين: التاريخ | البيان | عليه | المدفوع | الرصيد
                float[] fr = { 0.17f, 0.38f, 0.15f, 0.15f, 0.15f };
                string[] heads = { "التاريخ", "البيان", "عليه", "المدفوع", "الرصيد" };
                Func<int, RectangleF> col = null;
                float rowY = 0, rowH = 0;
                col = i =>
                {
                    float xr = M + inner;
                    for (int j = 0; j < i; j++) xr -= inner * fr[j];
                    float w = inner * fr[i];
                    return new RectangleF(xr - w, rowY, w, rowH);
                };
                Action<Brush> cellsBg = br => { if (draw && br != null) g.FillRectangle(br, M, rowY, inner, rowH); };
                Action cellsBorder = () =>
                {
                    if (!draw) return;
                    for (int i = 0; i < fr.Length; i++) { var r = col(i); g.DrawRectangle(grid, r.X, r.Y, r.Width, r.Height); }
                };
                Func<RectangleF, RectangleF> pad = r => new RectangleF(r.X + 5, r.Y + 2, r.Width - 10, r.Height - 4);

                rowY = y; rowH = 32;
                cellsBg(headBg);
                if (draw) for (int i = 0; i < heads.Length; i++) g.DrawString(heads[i], fCellB, Brushes.Black, col(i), ctr);
                cellsBorder();
                y += rowH;

                for (int n = 0; n < rows.Count; n++)
                {
                    var r = rows[n];
                    Font ft = r.Fold ? fCellB : fCell;
                    float wText = inner * fr[1] - 10;
                    rowY = y;
                    rowH = Math.Max(28, hText(r.Text, ft, wText) + 10);
                    cellsBg(r.Fold ? foldBg : (n % 2 == 1 ? altBg : null));
                    if (draw)
                    {
                        g.DrawString(r.Date, ft, Brushes.Black, pad(col(0)), ltrRight);
                        g.DrawString(r.Text, ft, Brushes.Black, pad(col(1)), rtl);
                        g.DrawString(r.Debit == 0 && r.Fold && r.Text.StartsWith("رصيد منقول") ? "" : r.Debit.ToString(Money.Format), ft, Brushes.Black, col(2), ctr);
                        g.DrawString(r.Credit == 0 && r.Fold && r.Text.StartsWith("رصيد منقول") ? "" : r.Credit.ToString(Money.Format), ft, Brushes.Black, col(3), ctr);
                        g.DrawString(r.Balance.ToString(Money.Format), fCellB, Brushes.Black, col(4), ctr);
                    }
                    cellsBorder();
                    y += rowH;

                    // أصناف الفاتورة تحت سطرها: الاسم في البيان ومبلغه في "عليه"، بخط أصغر ولون رمادي، بلا حدود بينها
                    if (r.Items.Count == 0) continue;
                    float subW = wText - 14, block = 4;
                    foreach (var it in r.Items) block += hText("- " + it[0], fSub, subW) + 4;
                    rowY = y; rowH = block;
                    cellsBg(subBg);
                    cellsBorder();
                    float iy = y + 2;
                    foreach (var it in r.Items)
                    {
                        string s = "- " + it[0];
                        float ih = hText(s, fSub, subW) + 4;
                        if (draw)
                        {
                            RectangleF c1 = col(1), c2 = col(2);
                            g.DrawString(s, fSub, subBrush, new RectangleF(c1.X + 5, iy, subW, ih), rtl);
                            g.DrawString(it[1], fSub, subBrush, new RectangleF(c2.X, iy, c2.Width, ih), ctr);
                        }
                        iy += ih;
                    }
                    y += block;
                }
                if (rows.Count == 0)
                {
                    rowY = y; rowH = 30;
                    if (draw) g.DrawString("لا توجد حركات", fCell, Brushes.Black, new RectangleF(M, y, inner, rowH), ctr);
                    y += rowH;
                }

                // الرصيد في مربع بارز
                y += 14;
                string label = balance > 0.005 ? "المطلوب" : balance < -0.005 ? "له عندنا" : "الحساب مُصفّى";
                string value = Math.Abs(balance) > 0.005 ? Math.Abs(balance).ToString(Money.Format) + " ل.س" : "0";
                float hBig = g.MeasureString(value, fBig).Height + 14;
                if (draw)
                {
                    g.FillRectangle(dark, M, y, inner, hBig);
                    g.DrawString(label, fBig, Brushes.White, new RectangleF(M + inner * 0.5f, y, inner * 0.5f - 12, hBig), rtl);
                    g.DrawString(value, fBig, Brushes.White, new RectangleF(M + 12, y, inner * 0.5f, hBig), ltrLeft);
                }
                y += hBig + 12;
                float ht = g.MeasureString("شكراً لتعاملكم معنا", fInfo).Height + 4;
                if (draw) g.DrawString("شكراً لتعاملكم معنا", fInfo, Brushes.Black, new RectangleF(M, y, inner, ht), ctr);
                if (Brand.ShowFacebook)
                {
                    y += ht + 8;
                    // في منتصف الصورة بعرض النصف تقريباً: الباركود وبجانبه العنوان واسم الصفحة
                    ht = Brand.FacebookBlock(g, M + inner * 0.22f, inner * 0.56f, y, 150, fInfoB, fBanner, fInfo, draw, true);
                }
                return y + ht + 18;
            }
        }
    }
}
