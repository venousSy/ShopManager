using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using QRCoder;

namespace ShopManager
{
    /// <summary>
    /// هوية المحل في المطبوعات: إشارة واتساب بجانب رقم الهاتف، وباركود QR لصفحة فيسبوك مع اسمها.
    /// كل الرسم بوحدات الـ Graphics الحالية (1/100 إنش في الإيصالات، بكسل في صور واتساب)، فالمقاسات تُمرَّر من المستدعي.
    /// </summary>
    public static class Brand
    {
        public const string DefaultFacebookUrl = "https://www.facebook.com/profile.php?id=61597187850157";
        static readonly Color WaGreen = Color.FromArgb(37, 211, 102), FbBlue = Color.FromArgb(24, 119, 242);

        public static string FacebookUrl { get { return Db.Get("facebook_url", "").Trim(); } }
        public static string FacebookName { get { return Db.Get("facebook_name", "").Trim(); } }
        /// <summary>رقم المحل عليه واتساب: تُرسم إشارة واتساب بجانبه.</summary>
        public static bool PhoneIsWhatsApp { get { return Db.Get("phone_whatsapp", "1") == "1"; } }
        /// <summary>باركود فيسبوك أسفل إيصال البيع وكشف الحساب.</summary>
        public static bool ShowFacebook { get { return FacebookUrl != "" && Db.Get("facebook_on_receipt", "1") == "1"; } }

        /// <summary>رابط مكتوب بلا http (facebook.com/...) يصبح رابطاً كاملاً يفتحه الموبايل عند المسح.</summary>
        public static string NormalizeUrl(string s)
        {
            s = (s ?? "").Trim();
            if (s == "") return "";
            if (!s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                s = "https://" + s;
            return s;
        }

        // ---------------- باركود QR ----------------
        static string qrText; static bool[,] qrMods;

        /// <summary>مربعات الباركود (مع هامش أبيض بعرض مربعين). يُحفظ آخر رابط كي لا يُعاد حسابه في القياس ثم الرسم.</summary>
        static bool[,] QrModules(string text)
        {
            if (qrMods != null && qrText == text) return qrMods;
            using (var gen = new QRCodeGenerator())
            using (QRCodeData d = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M))
            {
                var mm = d.ModuleMatrix;          // يتضمن هامشاً أبيض بعرض 4 مربعات من كل جهة
                const int cut = 2;                // نبقي مربعين: يكفيان للماسح والورق أبيض حوله أصلاً
                int n = mm.Count - 2 * cut;
                var res = new bool[n, n];
                for (int r = 0; r < n; r++)
                    for (int c = 0; c < n; c++) res[r, c] = mm[r + cut][c + cut];
                qrText = text; qrMods = res;
                return res;
            }
        }

        /// <summary>
        /// يرسم الباركود مستطيلات (رسم متجهي حادّ على أي دقة طابعة، بلا تنعيم رمادي).
        /// كل سلسلة مربعات سوداء متتالية في الصف مستطيل واحد، ممدود قليلاً للأسفل كي لا تظهر خطوط بيضاء بين الصفوف.
        /// </summary>
        public static void DrawQr(Graphics g, string text, RectangleF r)
        {
            bool[,] m = QrModules(text);
            int n = m.GetLength(0);
            float u = Math.Min(r.Width, r.Height) / n;
            GraphicsState st = g.Save();
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.None;
            g.FillRectangle(Brushes.White, r.X, r.Y, u * n, u * n);
            for (int row = 0; row < n; row++)
            {
                int c = 0;
                while (c < n)
                {
                    if (!m[row, c]) { c++; continue; }
                    int start = c;
                    while (c < n && m[row, c]) c++;
                    g.FillRectangle(Brushes.Black, r.X + start * u, r.Y + row * u, (c - start) * u + u * 0.04f, u * 1.04f);
                }
            }
            g.Restore(st);
        }

        // ---------------- الإشارات ----------------
        /// <summary>الطابعة الحرارية: أبيض/أسود صافٍ بلا تنعيم (الرمادي يُطبع نقاطاً باهتة).</summary>
        static bool Thermal(Graphics g) { return g.TextRenderingHint == System.Drawing.Text.TextRenderingHint.SingleBitPerPixelGridFit; }

        /// <summary>إشارة واتساب في مربع ضلعه s: فقاعة كلام دائرية بذيل أسفل اليسار وسماعة هاتف داخلها.</summary>
        public static void WhatsAppIcon(Graphics g, float x, float y, float s, bool color)
        {
            GraphicsState st = g.Save();
            g.SmoothingMode = Thermal(g) ? SmoothingMode.None : SmoothingMode.AntiAlias;
            Color c = color ? WaGreen : Color.Black;
            float t = s * 0.085f;                                  // سماكة خط الفقاعة
            float cx = x + s * 0.54f, cy = y + s * 0.46f, R = s * 0.40f;
            using (var bubble = new GraphicsPath())
            using (var pen = new Pen(c, t) { LineJoin = LineJoin.Round })
            {
                // قوس من 150° مع عقارب الساعة حتى 110°: الفجوة بينهما أسفل اليسار هي مكان الذيل
                bubble.AddArc(cx - R, cy - R, 2 * R, 2 * R, 150, 320);
                bubble.AddLine(Polar(cx, cy, R, 110), new PointF(x + s * 0.06f, y + s * 0.94f));
                bubble.CloseFigure();
                g.DrawPath(pen, bubble);
            }
            using (var phone = Handset(cx, cy, R * 1.05f))
            using (var br = new SolidBrush(c))
                g.FillPath(br, phone);
            g.Restore(st);
        }

        static PointF Polar(float cx, float cy, float r, float deg)
        {
            double a = deg * Math.PI / 180;
            return new PointF(cx + r * (float)Math.Cos(a), cy + r * (float)Math.Sin(a));
        }

        /// <summary>
        /// سماعة هاتف مصمتة (السماعة أعلى اليسار والميكروفون أسفل اليمين)، في مربع ضلعه side حول (cx,cy).
        /// الشكل منقول من أيقونة Material Design «call» (رخصة Apache 2.0) على شبكة 24×24، والمساحة المرسومة منها 3..21.
        /// </summary>
        static GraphicsPath Handset(float cx, float cy, float side)
        {
            float k = side / 18f;
            Func<float, float, PointF> P = (px, py) => new PointF(cx + (px - 12) * k, cy + (py - 12) * k);
            var p = new GraphicsPath();
            p.AddBezier(P(20.01f, 15.38f), P(18.78f, 15.38f), P(17.59f, 15.18f), P(16.48f, 14.82f));
            p.AddLine(P(16.48f, 14.82f), P(15.47f, 15.06f));
            p.AddLine(P(15.47f, 15.06f), P(13.90f, 17.03f));
            p.AddBezier(P(13.90f, 17.03f), P(11.07f, 15.68f), P(8.42f, 13.13f), P(7.01f, 10.20f));
            p.AddLine(P(7.01f, 10.20f), P(8.96f, 8.54f));
            p.AddBezier(P(8.96f, 8.54f), P(9.23f, 8.26f), P(9.31f, 7.87f), P(9.20f, 7.52f));
            p.AddBezier(P(9.20f, 7.52f), P(8.83f, 6.41f), P(8.64f, 5.22f), P(8.64f, 3.99f));
            p.AddBezier(P(8.64f, 3.99f), P(8.64f, 3.45f), P(8.19f, 3.00f), P(7.65f, 3.00f));
            p.AddLine(P(7.65f, 3.00f), P(4.19f, 3.00f));
            p.AddBezier(P(4.19f, 3.00f), P(3.65f, 3.00f), P(3.00f, 3.24f), P(3.00f, 3.99f));
            p.AddBezier(P(3.00f, 3.99f), P(3.00f, 13.28f), P(10.73f, 21.00f), P(20.01f, 21.00f));
            p.AddBezier(P(20.01f, 21.00f), P(20.72f, 21.00f), P(21.00f, 20.37f), P(21.00f, 19.82f));
            p.AddLine(P(21.00f, 19.82f), P(21.00f, 16.37f));
            p.AddBezier(P(21.00f, 16.37f), P(21.00f, 15.83f), P(20.55f, 15.38f), P(20.01f, 15.38f));
            p.CloseFigure();
            return p;
        }

        /// <summary>إشارة فيسبوك في مربع ضلعه s: دائرة مصمتة بداخلها حرف f أبيض يخرج من أسفلها.</summary>
        public static void FacebookIcon(Graphics g, float x, float y, float s, bool color)
        {
            GraphicsState st = g.Save();
            g.SmoothingMode = Thermal(g) ? SmoothingMode.None : SmoothingMode.AntiAlias;
            using (var circle = new GraphicsPath())
            using (var br = new SolidBrush(color ? FbBlue : Color.Black))
            using (var pen = new Pen(Color.White, s * 0.15f))
            {
                circle.AddEllipse(x, y, s, s);
                g.FillPath(br, circle);
                g.SetClip(circle, CombineMode.Intersect);
                float sx = x + s * 0.56f;                               // جذع الحرف
                g.DrawLine(pen, sx, y + s * 1.05f, sx, y + s * 0.40f);
                g.DrawArc(pen, sx, y + s * 0.22f, s * 0.36f, s * 0.36f, 180, 90);   // انحناءة الرأس نحو اليمين
                g.DrawLine(pen, sx + s * 0.18f, y + s * 0.22f, x + s * 0.80f, y + s * 0.22f);
                g.DrawLine(pen, x + s * 0.38f, y + s * 0.53f, x + s * 0.76f, y + s * 0.53f);   // الشرطة الأفقية
            }
            g.Restore(st);
        }

        // ---------------- كتل جاهزة للمطبوعات ----------------
        /// <summary>
        /// سطر هاتف المحل في منتصف العرض، وإشارة واتساب على يمين الرقم إن كان عليه واتساب. يعيد الارتفاع.
        /// </summary>
        public static float PhoneLine(Graphics g, string phone, Font f, float L, float W, float y, bool draw, bool color = false)
        {
            bool wa = PhoneIsWhatsApp;
            float lh = g.MeasureString("0", f).Height;
            float icon = wa ? lh * 0.95f : 0, gap = wa ? lh * 0.25f : 0;
            using (var sf = new StringFormat { Alignment = StringAlignment.Center })
            {
                float avail = Math.Max(1, W - icon - gap);
                SizeF sz = g.MeasureString(phone, f, (int)avail, sf);
                float tw = Math.Min(avail, sz.Width), x0 = L + (W - (tw + gap + icon)) / 2;
                if (draw)
                {
                    g.DrawString(phone, f, Brushes.Black, new RectangleF(x0, y, tw + 1, sz.Height + 1), sf);
                    if (wa) WhatsAppIcon(g, x0 + tw + gap, y + (lh - icon) / 2, icon, color);
                }
                return Math.Max(sz.Height, icon);
            }
        }

        /// <summary>
        /// كتلة فيسبوك: الباركود يميناً (ضلعه qr)، وبجانبه: [f] تابعونا على فيسبوك، اسم الصفحة، وتلميح المسح.
        /// تُرسم بين L و L+W وتعيد ارتفاعها. لا شيء إن لم يُحدَّد رابط الصفحة.
        /// </summary>
        public static float FacebookBlock(Graphics g, float L, float W, float y, float qr, Font fTitle, Font fName, Font fHint, bool draw, bool color = false)
        {
            string url = FacebookUrl, name = FacebookName;
            if (url == "") return 0;
            const string title = "تابعونا على فيسبوك", hint = "امسح الرمز بكاميرا الموبايل";
            float gap = qr * 0.10f, tw = W - qr - gap;
            using (var rtl = new StringFormat { FormatFlags = StringFormatFlags.DirectionRightToLeft, Alignment = StringAlignment.Center })
            {
                float icon = g.MeasureString("ف", fTitle).Height * 0.9f, ig = icon * 0.3f, sp = icon * 0.2f;
                float titleW = Math.Max(1, tw - icon - ig);
                SizeF s1 = g.MeasureString(title, fTitle, (int)titleW, rtl);
                float h1 = Math.Max(s1.Height, icon);
                float h2 = name == "" ? 0 : g.MeasureString(name, fName, (int)tw, rtl).Height;
                float h3 = g.MeasureString(hint, fHint, (int)tw, rtl).Height;
                float th = h1 + (name == "" ? 0 : sp + h2) + sp + h3;
                float H = Math.Max(qr, th);
                if (draw)
                {
                    DrawQr(g, url, new RectangleF(L + W - qr, y + (H - qr) / 2, qr, qr));
                    float ty = y + (H - th) / 2;
                    // العنوان وإشارة f على يمينه، والمجموعة في منتصف عمود النص
                    float t1 = Math.Min(s1.Width, titleW), gw = t1 + ig + icon, gx = L + (tw - gw) / 2;
                    g.DrawString(title, fTitle, Brushes.Black, new RectangleF(gx, ty + (h1 - s1.Height) / 2, t1 + 1, s1.Height + 1), rtl);
                    FacebookIcon(g, gx + t1 + ig, ty + (h1 - icon) / 2, icon, color);
                    ty += h1 + sp;
                    if (name != "")
                    {
                        g.DrawString(name, fName, Brushes.Black, new RectangleF(L, ty, tw, h2 + 1), rtl);
                        ty += h2 + sp;
                    }
                    g.DrawString(hint, fHint, Brushes.Black, new RectangleF(L, ty, tw, h3 + 1), rtl);
                }
                return H;
            }
        }
    }
}
