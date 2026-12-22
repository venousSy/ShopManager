using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Drawing.Printing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace ShopManager
{
    // ============================================================================================
    // تقرير الأداء خارج الشاشة: إيصال 80mm، صورة واتساب، ملف Excel.
    // الإيصال والصورة يُبنيان من «مستند» واحد (قائمة عناصر: نص، جدول، أشرطة، جدول حراري)
    // ثم يرسمه PerfRender بأسلوبين: أبيض وأسود صغير للطابعة الحرارية، وملوّن عريض للصورة.
    // ============================================================================================

    public abstract class PerfBlock { }

    public enum PerfRole { Title, Heading, Body, Small, Big }

    public sealed class PerfText : PerfBlock
    {
        public string Text;
        public PerfRole Role = PerfRole.Body;
        public bool Center, Bold, Banner;
    }

    /// <summary>جدول من اليمين: العمود الأول نص عربي، والباقي أرقام في الوسط.</summary>
    public sealed class PerfTable : PerfBlock
    {
        /// <summary>عناوين الأعمدة. null = بلا سطر عناوين.</summary>
        public string[] Heads;
        public float[] Weights;
        public List<string[]> Rows = new List<string[]>();
        public HashSet<int> Bold = new HashSet<int>();
        /// <summary>خلفية سطر (الصورة فقط): الأفضل أخضر، الأضعف أحمر، المجموع أزرق.</summary>
        public Dictionary<int, Color> Back = new Dictionary<int, Color>();
        /// <summary>لون نص خانة (الصورة فقط): نسب التغيّر بالأخضر/الأحمر. (سطر، عمود) ← لون أو null.</summary>
        public Func<int, int, Color?> Ink;
    }

    /// <summary>أشرطة أفقية: التسمية يميناً، والشريط يبدأ من اليمين، والقيمة يساراً.</summary>
    public sealed class PerfBars : PerfBlock
    {
        public List<Tuple<string, double, string, bool>> Items = new List<Tuple<string, double, string, bool>>();   // تسمية، قيمة، نص، ساخن
    }

    /// <summary>جدول حراري أيام × ساعات (الصورة فقط).</summary>
    public sealed class PerfHeat : PerfBlock
    {
        public string[] RowLabels, ColLabels;
        public long[][] Values;
        public HashSet<int> Hot = new HashSet<int>();   // سطر×100+عمود
    }

    public sealed class PerfDoc
    {
        public string Name = "";
        public List<PerfBlock> Blocks = new List<PerfBlock>();
        public PerfDoc Text(string s, PerfRole role = PerfRole.Body, bool center = false, bool bold = false, bool banner = false)
        {
            Blocks.Add(new PerfText { Text = s, Role = role, Center = center, Bold = bold, Banner = banner });
            return this;
        }
    }

    /// <summary>يبني المستند من التقرير. receipt: نسخة مختصرة للورق الضيق.</summary>
    public static class PerfDocBuilder
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly Color Up = Color.FromArgb(0, 128, 60), Down = Color.FromArgb(200, 40, 40);
        static readonly Color TotalBack = Color.FromArgb(221, 235, 247), BestBack = Color.FromArgb(220, 245, 225), WorstBack = Color.FromArgb(252, 225, 225);

        static string N(double v) { return v.ToString(Money.Format); }

        public static string KindName(PerfKind k)
        {
            switch (k)
            {
                case PerfKind.Day: return "تقرير اليوم";
                case PerfKind.Week: return "تقرير الأسبوع";
                case PerfKind.Month: return "تقرير الشهر";
                default: return "تقرير فترة";
            }
        }

        /// <summary>اسم قصير للملفات والطباعة: «تقرير اليوم 2026-12-02».</summary>
        public static string FileName(PerfPeriod p)
        {
            string d = p.First.ToString("yyyy-MM-dd", Inv);
            if (p.Kind == PerfKind.Month) d = p.First.ToString("yyyy-MM", Inv);
            else if (p.Kind != PerfKind.Day) d += " إلى " + p.Last.ToString("yyyy-MM-dd", Inv);
            return KindName(p.Kind) + " " + d;
        }

        /// <summary>نص «مقابل معدّله»: نسبة، أو «يتجمّع 2/5»، أو «—».</summary>
        public static string VsBaseline(PerfUser u, bool invoices)
        {
            var b = u.Baseline;
            if (b == null) return "—";
            if (!b.Ready) return "يتجمّع " + b.Windows + "/" + b.Needed;
            return BizDay.Change(invoices ? u.Invoices : u.Net, invoices ? b.AvgInv : b.AvgNet);
        }

        static Color? Sign(string s)
        {
            s = (s ?? "").Trim('‎');
            if (s.StartsWith("+") || s == "جديد") return Up;
            if (s.StartsWith("-")) return Down;
            return null;
        }

        public static PerfDoc Build(PerfReport rep, bool receipt, bool withProfit)
        {
            var p = rep.Period;
            var t = rep.Total;
            bool baseline = p.Kind != PerfKind.Custom, multi = p.Kind != PerfKind.Day;
            var doc = new PerfDoc { Name = FileName(p) };

            // ---- الرأس ----
            string shop = Db.Get("shop_name", "");
            if (!string.IsNullOrWhiteSpace(shop)) doc.Text(shop, PerfRole.Title, true);
            doc.Text(KindName(p.Kind), PerfRole.Heading, true, true, true);
            doc.Text(p.Title + (rep.InProgress ? " (لم ينتهِ بعد)" : ""), PerfRole.Body, true, true);
            doc.Text(p.Bounds, PerfRole.Small, true);
            doc.Text("الزبائن (الفواتير): " + N(t.Invoices), PerfRole.Big, true, true);
            doc.Text("صافي المبيعات: " + N(t.Revenue) + " ل.س", PerfRole.Big, true, true);
            if (withProfit)
            {
                doc.Text("مجمل الربح: " + N(t.Profit) + " ل.س", PerfRole.Body, true, true);
                doc.Text("صافي الربح بعد المصاريف: " + N(rep.NetProfit) + " ل.س", PerfRole.Body, true, true);
            }
            if (rep.Users.Count == 0)
            {
                doc.Text("لا توجد مبيعات في هذه الفترة.", PerfRole.Body, true);
                Footer(doc);
                return doc;
            }

            // ---- المستخدمون ----
            doc.Text("المستخدمون", PerfRole.Heading, false, true);
            var users = new PerfTable();
            var list = rep.Users.ToList();
            if (list.Count > 1) list.Add(t);
            if (receipt)
            {
                users.Heads = baseline ? new[] { "المستخدم", "فواتير", "مبيعات", "متوسط", "مقابل معدّله" } : new[] { "المستخدم", "فواتير", "مبيعات", "متوسط" };
                users.Weights = baseline ? new[] { 29f, 14, 22, 15, 20 } : new[] { 34f, 18, 28, 20 };
                foreach (var u in list)
                {
                    var r = new List<string> { u.Name, N(u.Invoices), N(u.Revenue), N(u.Avg) };
                    if (baseline) r.Add(u.Id == -1 ? "" : VsBaseline(u, true));
                    users.Rows.Add(r.ToArray());
                }
            }
            else
            {
                var heads = new List<string> { "المستخدم", "الزبائن (الفواتير)", "صافي المبيعات", "متوسط الفاتورة", "ساعات البيع", "فواتير بالساعة" };
                var w = new List<float> { 20, 12, 13, 11, 10, 10 };
                if (baseline) { heads.Add("الفواتير مقابل معدّله"); heads.Add("المبيعات مقابل معدّله"); w.Add(12); w.Add(12); }
                if (withProfit) { heads.Add("الربح"); w.Add(11); }
                users.Heads = heads.ToArray(); users.Weights = w.ToArray();
                foreach (var u in list)
                {
                    var r = new List<string> { u.Name, N(u.Invoices), N(u.Revenue), N(u.Avg),
                        u.SellHours > 0 ? u.SellHours.ToString("0.0", Inv) : "—", u.HasRate ? u.InvPerHour.ToString("0.0", Inv) : "—" };
                    if (baseline) { r.Add(u.Id == -1 ? "" : VsBaseline(u, true)); r.Add(u.Id == -1 ? "" : VsBaseline(u, false)); }
                    if (withProfit) r.Add(N(u.Profit));
                    users.Rows.Add(r.ToArray());
                }
                int first = 6;
                users.Ink = (row, col) => baseline && (col == first || col == first + 1) ? Sign(users.Rows[row][col]) : null;
            }
            if (list.Count > 1) { users.Bold.Add(list.Count - 1); users.Back[list.Count - 1] = TotalBack; }
            doc.Blocks.Add(users);
            if (receipt)
            {
                // ساعات البيع والمال: أسطر قصيرة بدل جدول عريض
                var hours = rep.Users.Where(u => u.Id != 0 && u.SellHours > 0)
                    .Select(u => u.Name + " " + u.SellHours.ToString("0.0", Inv) + " س" + (u.HasRate ? " (" + u.InvPerHour.ToString("0.0", Inv) + " فاتورة/س)" : ""));
                if (hours.Any()) doc.Text("ساعات البيع: " + string.Join("، ", hours), PerfRole.Small);
                foreach (var u in rep.Users)
                {
                    var parts = new List<string> { "نقدي " + N(u.Cash), "دين " + N(u.Credit) };
                    if (Math.Abs(u.CustPay) > 0.5) parts.Add("دفعات " + N(u.CustPay));
                    if (Math.Abs(u.Discount) > 0.5) parts.Add("خصم " + N(u.Discount));
                    if (Math.Abs(u.RetTotal) > 0.5) parts.Add("مرتجع " + N(u.RetTotal));
                    if (u.GiftLines > 0) parts.Add("هدايا " + u.GiftLines);
                    if (withProfit) parts.Add("ربح " + N(u.Profit));
                    doc.Text(u.Name + ": " + string.Join(" · ", parts), PerfRole.Small);
                }
            }
            else
            {
                var money = new PerfTable
                {
                    Heads = new[] { "المستخدم", "نقدي", "دين", "دفعات محصّلة", "الخصومات", "الهدايا", "المرتجعات" },
                    Weights = new[] { 20f, 14, 13, 14, 12, 14, 13 }
                };
                foreach (var u in list)
                    money.Rows.Add(new[] { u.Name, N(u.Cash), N(u.Credit), N(u.CustPay), N(u.Discount), u.GiftLines == 0 ? "" : u.GiftLines + " بتكلفة " + N(u.GiftCost), N(u.RetTotal) });
                if (list.Count > 1) { money.Bold.Add(list.Count - 1); money.Back[list.Count - 1] = TotalBack; }
                doc.Blocks.Add(money);
            }

            // ---- المقارنة ----
            var prev = rep.Prev;
            if (prev != null)
            {
                doc.Text("مقارنة مع " + p.CompareLabel + ": " + prev.Period.RangeText, PerfRole.Heading, false, true);
                if (prev.Period.Capped) doc.Text("حتى نفس الوقت (الساعة " + prev.Period.Until.ToString("H:mm", Inv) + ")، لأن الفترة الحالية لم تنتهِ", PerfRole.Small);
                var cmp = new PerfTable { Heads = new[] { "البند", "الآن", "للمقارنة", "التغيّر" }, Weights = new[] { 34f, 22, 22, 22 } };
                Action<string, double, double> row = (label, cur, old) => cmp.Rows.Add(new[] { label, N(cur), N(old), BizDay.Change(cur, old) });
                row("الفواتير", t.Invoices, prev.Total.Invoices);
                row("صافي المبيعات", t.Revenue, prev.Total.Revenue);
                row("متوسط الفاتورة", t.Avg, prev.Total.Avg);
                var ids = rep.Users.Select(u => u.Id).Concat(prev.Users.Select(u => u.Id)).Where(id => id != 0).Distinct().ToList();
                if (ids.Count > 1)
                    foreach (int id in ids)
                    {
                        var a = rep.User(id); var b = prev.User(id);
                        string name = a != null ? a.Name : b.Name;
                        if (!receipt) row(name + ": الفواتير", a != null ? a.Invoices : 0, b != null ? b.Invoices : 0);
                        row(name + ": المبيعات", a != null ? a.Revenue : 0, b != null ? b.Revenue : 0);
                    }
                if (withProfit)
                {
                    row("مجمل الربح", t.Profit, prev.Total.Profit);
                    row("المصاريف", rep.Expenses, prev.Expenses);
                    row("صافي الربح", rep.NetProfit, prev.NetProfit);
                }
                if (!receipt)
                    cmp.Ink = (r, c) =>
                    {
                        if (c != 3) return null;
                        var col = Sign(cmp.Rows[r][3]);
                        return cmp.Rows[r][0] == "المصاريف" && col.HasValue ? (col == Up ? Down : Up) : col;   // المصاريف: الأقل أفضل
                    };
                doc.Blocks.Add(cmp);
            }

            // ---- أوقات الذروة ----
            doc.Text("أوقات الذروة", PerfRole.Heading, false, true);
            var peaks = rep.PeakHours(3);
            for (int i = 0; i < peaks.Count; i++)
                doc.Text((i + 1) + ") " + BizDay.HourLabel(peaks[i]) + ": " + rep.HourInv[peaks[i]] + " فاتورة، " + N(rep.HourNet[peaks[i]]) + " ل.س", PerfRole.Body, false, i == 0);
            var bars = new PerfBars();
            var hot = new HashSet<int>(peaks);
            foreach (int h in rep.ActiveHours())
                // الرقم بجانب الشريط = عدد الفواتير فقط (رقمان متجاوران كانا يُقرآن بالعكس)؛ مبالغ أزحم الساعات في الأسطر أعلاه
                bars.Items.Add(Tuple.Create(BizDay.HourLabel(h), (double)rep.HourInv[h], rep.HourInv[h].ToString(Inv), hot.Contains(h)));
            doc.Blocks.Add(bars);
            if (multi)
            {
                var cells = rep.PeakCells(3);
                if (cells.Count > 0)
                    doc.Text("الأزحم في الفترة: " + string.Join("، ", cells.Select(c => BizDay.WeekdayNames[c.Key] + " " + BizDay.HourLabel(c.Value) + " (" + rep.HeatInv[c.Key, c.Value] + ")")), PerfRole.Small, false, true);
                if (!receipt) doc.Blocks.Add(Heat(rep));
            }

            // ---- يوماً بيوم ----
            if (multi)
            {
                var past = rep.Days.Where(d => !d.Future).ToList();
                var best = rep.BestDay; var worst = rep.WorstDay;
                Func<PerfDay, string> dayName = d => BizDay.WeekdayNames[(int)d.Date.DayOfWeek] + " " + BizDay.ShowShort(d.Date);
                if (receipt && p.Kind != PerfKind.Week)
                {
                    // الشهر على الورق: أفضل 3 وأضعف 3 أيام فقط
                    doc.Text("أفضل الأيام", PerfRole.Heading, false, true);
                    var top = new PerfTable { Heads = new[] { "اليوم", "فواتير", "مبيعات" }, Weights = new[] { 46f, 22, 32 } };
                    foreach (var d in past.Where(d => d.Invoices > 0).OrderByDescending(d => d.Net).Take(3)) top.Rows.Add(new[] { dayName(d), N(d.Invoices), N(d.Net) });
                    doc.Blocks.Add(top);
                    doc.Text("أضعف الأيام", PerfRole.Heading, false, true);
                    var low = new PerfTable { Heads = top.Heads, Weights = top.Weights };
                    foreach (var d in past.OrderBy(d => d.Net).Take(3)) low.Rows.Add(new[] { dayName(d), N(d.Invoices), N(d.Net) });
                    doc.Blocks.Add(low);
                }
                else
                {
                    doc.Text("يوماً بيوم", PerfRole.Heading, false, true);
                    var sellers = receipt ? new List<PerfUser>() : rep.Users.Where(u => u.Id != 0 && u.DaysWorked > 0).ToList();
                    if (sellers.Count < 2) sellers.Clear();
                    var days = new PerfTable
                    {
                        Heads = new[] { "اليوم", "فواتير", "مبيعات" }.Concat(sellers.Select(u => "مبيعات " + u.Name)).ToArray(),
                        Weights = new[] { 30f, 16, 22 }.Concat(sellers.Select(u => 18f)).ToArray()
                    };
                    foreach (var d in rep.Days)
                    {
                        var r = new List<string> { dayName(d), d.Future ? "" : N(d.Invoices), d.Future ? "" : N(d.Net) };
                        foreach (var u in sellers) { PerfCell c; r.Add(d.Future ? "" : d.ByUser.TryGetValue(u.Id, out c) ? N(c.Net) : "0"); }
                        int i = days.Rows.Count;
                        days.Rows.Add(r.ToArray());
                        if (best != null && d.Date == best.Date) { days.Bold.Add(i); days.Back[i] = BestBack; }
                        else if (worst != null && d.Date == worst.Date) days.Back[i] = WorstBack;
                    }
                    doc.Blocks.Add(days);
                    if (receipt && best != null) doc.Text("الأفضل: " + dayName(best) + (worst != null ? "    الأضعف: " + dayName(worst) : ""), PerfRole.Small);
                }
            }

            // ---- أفضل الأصناف ----
            if (rep.TopByAmount.Count > 0)
            {
                int n = receipt ? 5 : 10;
                doc.Text("أفضل الأصناف بالمبلغ", PerfRole.Heading, false, true);
                var items = new PerfTable
                {
                    Heads = receipt ? new[] { "الصنف", "كمية", "مبلغ" } : (withProfit ? new[] { "الصنف", "الكمية", "المبلغ", "في فواتير", "الربح" } : new[] { "الصنف", "الكمية", "المبلغ", "في فواتير" }),
                    Weights = receipt ? new[] { 56f, 18, 26 } : (withProfit ? new[] { 44f, 13, 15, 13, 15 } : new[] { 50f, 15, 18, 17 })
                };
                foreach (var it in rep.TopByAmount.Take(n))
                {
                    var r = new List<string> { it.Name, it.Qty.ToString("0.##", Inv), N(it.Amount) };
                    if (!receipt) { r.Add(N(it.Invoices)); if (withProfit) r.Add(N(it.Profit)); }
                    items.Rows.Add(r.ToArray());
                }
                doc.Blocks.Add(items);
                if (!receipt)
                {
                    doc.Text("الأعلى بالكمية", PerfRole.Heading, false, true);
                    var qty = new PerfTable { Heads = new[] { "الصنف", "الكمية", "المبلغ", "في فواتير" }, Weights = new[] { 50f, 15, 18, 17 } };
                    foreach (var it in rep.TopByQty.Take(5)) qty.Rows.Add(new[] { it.Name, it.Qty.ToString("0.##", Inv), N(it.Amount), N(it.Invoices) });
                    doc.Blocks.Add(qty);
                }
            }

            if (withProfit && t.ZeroCostSales > 0.5)
                doc.Text("تنبيه: مبيعات بلا سعر تكلفة " + N(t.ZeroCostSales) + " ل.س، رِبحها محسوب كاملاً.", PerfRole.Small);
            Footer(doc);
            return doc;
        }

        static PerfHeat Heat(PerfReport rep)
        {
            var hours = rep.ActiveHours();
            var heat = new PerfHeat { ColLabels = hours.Select(h => BizDay.HourShort(h, true)).ToArray() };
            var labels = new List<string>(); var vals = new List<long[]>();
            for (int d = 0; d < 7; d++)
            {
                if (rep.WeekdayCount[d] == 0) continue;
                labels.Add(BizDay.WeekdayNames[d]);
                vals.Add(hours.Select(h => rep.HeatInv[d, h]).ToArray());
            }
            heat.RowLabels = labels.ToArray(); heat.Values = vals.ToArray();
            var dayIndex = new List<int>();
            for (int d = 0; d < 7; d++) if (rep.WeekdayCount[d] > 0) dayIndex.Add(d);
            foreach (var c in rep.PeakCells(3))
            {
                int r = dayIndex.IndexOf(c.Key), col = hours.IndexOf(c.Value);
                if (r >= 0 && col >= 0) heat.Hot.Add(r * 100 + col);
            }
            return heat;
        }

        internal static void Footer(PerfDoc doc)
        {
            string who = Session.User != null ? Session.User.Name : "";
            doc.Text("أُنتج على جهاز " + HandoverReport.ThisMachine() + (who != "" ? "، المستخدم: " + who : ""), PerfRole.Small, true);
            doc.Text(Clock.Now.ToString("yyyy-MM-dd  HH:mm", Inv), PerfRole.Small, true);   // التاريخ وحده: بعد الحروف العربية ينقلب
        }
    }

    /// <summary>أسلوب الرسم: الطابعة الحرارية (نقاط، 1/100 إنش، أسود فقط) أو الصورة (بكسل، ألوان).</summary>
    public sealed class PerfStyle
    {
        public bool Receipt;
        public float Width, Margin;
        public GraphicsUnit Unit;
        public float Title, Heading, Body, Small, Big, Cell;
        public float Gap;

        public static PerfStyle ForReceipt(float width)
        {
            return new PerfStyle { Receipt = true, Width = width, Margin = 2, Unit = GraphicsUnit.Point, Title = 13, Heading = 9.5f, Body = 8, Small = 7, Big = 10.5f, Cell = 7.5f, Gap = 3 };
        }

        public static PerfStyle ForImage()
        {
            return new PerfStyle { Receipt = false, Width = 1000, Margin = 24, Unit = GraphicsUnit.Pixel, Title = 26, Heading = 18, Body = 16, Small = 13, Big = 21, Cell = 14, Gap = 8 };
        }
    }

    /// <summary>يرسم المستند (أو يقيسه فقط) ويعيد ارتفاعه.</summary>
    public static class PerfRender
    {
        const string F = "Tahoma";

        public static float Draw(Graphics g, PerfDoc doc, PerfStyle st, bool draw)
        {
            g.TextRenderingHint = st.Receipt ? System.Drawing.Text.TextRenderingHint.SingleBitPerPixelGridFit : System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            var fonts = new Dictionary<string, Font>();
            Func<float, bool, Font> font = (size, bold) =>
            {
                string k = size.ToString(CultureInfo.InvariantCulture) + (bold ? "b" : "");
                Font f;
                if (!fonts.TryGetValue(k, out f)) fonts[k] = f = new Font(F, size, bold || st.Receipt ? FontStyle.Bold : FontStyle.Regular, st.Unit);   // الحراري: كله عريض
                return f;
            };
            using (var rtl = new StringFormat { FormatFlags = StringFormatFlags.DirectionRightToLeft, Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
            using (var ctrRtl = new StringFormat { FormatFlags = StringFormatFlags.DirectionRightToLeft, Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var num = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            using (var solid = new Pen(Color.Black, st.Receipt ? 1.5f : 2))
            using (var grid = new Pen(st.Receipt ? Color.Black : Color.FromArgb(200, 200, 200), st.Receipt ? 0.5f : 1))
            {
                float L = st.Margin, W = st.Width - 2 * st.Margin, y = st.Receipt ? 4 : 18;
                try
                {
                    foreach (var b in doc.Blocks)
                    {
                        if (b is PerfText) y = DrawText(g, (PerfText)b, st, font, rtl, ctrRtl, L, W, y, draw);
                        else if (b is PerfTable) y = DrawTable(g, (PerfTable)b, st, font, rtl, num, solid, grid, L, W, y, draw);
                        else if (b is PerfBars) y = DrawBars(g, (PerfBars)b, st, font, rtl, num, L, W, y, draw);
                        else if (b is PerfHeat) y = DrawHeat(g, (PerfHeat)b, st, font, rtl, num, grid, L, W, y, draw);
                    }
                }
                finally { foreach (var f in fonts.Values) f.Dispose(); }
                return y + (st.Receipt ? 30 : 20);   // فراغ قبل القصّ
            }
        }

        static float Size(PerfStyle st, PerfRole r)
        {
            switch (r)
            {
                case PerfRole.Title: return st.Title;
                case PerfRole.Heading: return st.Heading;
                case PerfRole.Small: return st.Small;
                case PerfRole.Big: return st.Big;
                default: return st.Body;
            }
        }

        static float DrawText(Graphics g, PerfText t, PerfStyle st, Func<float, bool, Font> font, StringFormat rtl, StringFormat ctr,
                              float L, float W, float y, bool draw)
        {
            var f = font(Size(st, t.Role), t.Bold || t.Role == PerfRole.Title || t.Role == PerfRole.Heading);
            var sf = t.Center ? ctr : rtl;
            bool heading = t.Role == PerfRole.Heading && !t.Banner;
            if (heading) y += st.Gap * 2;
            float pad = t.Banner ? st.Gap : 0;
            float h = g.MeasureString(t.Text, f, (int)Math.Max(1, W - 2 * pad), sf).Height + 2 * pad;
            if (draw)
            {
                var rect = new RectangleF(L + pad, y, W - 2 * pad, h);
                if (t.Banner)
                {
                    using (var bg = new SolidBrush(st.Receipt ? Color.Black : Color.FromArgb(31, 78, 120)))
                        g.FillRectangle(bg, L, y, W, h);
                    g.DrawString(t.Text, f, Brushes.White, new RectangleF(L + pad, y + pad, W - 2 * pad, h - 2 * pad), sf);
                }
                else
                {
                    using (var br = new SolidBrush(heading && !st.Receipt ? Color.FromArgb(31, 78, 120) : Color.Black))
                        g.DrawString(t.Text, f, br, rect, sf);
                }
            }
            y += h + (t.Banner ? st.Gap : 1);
            if (heading && draw)
                using (var p = new Pen(st.Receipt ? Color.Black : Color.FromArgb(31, 78, 120), st.Receipt ? 1 : 2))
                    g.DrawLine(p, L, y, L + W, y);
            if (heading) y += st.Gap;
            return y;
        }

        static float DrawTable(Graphics g, PerfTable t, PerfStyle st, Func<float, bool, Font> font, StringFormat rtl, StringFormat num,
                               Pen solid, Pen grid, float L, float W, float y, bool draw)
        {
            float sum = t.Weights.Sum();
            var widths = t.Weights.Select(w => W * w / sum).ToArray();
            Func<int, float> xOf = i => { float x = L + W; for (int j = 0; j <= i; j++) x -= widths[j]; return x; };   // من اليمين
            float pad = st.Receipt ? 1.5f : 6;
            // سطر العناوين يلتفّ بين الكلمات في الوسط («الفواتير / مقابل معدّله») بدل أن يُقصّ
            var headFmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.DirectionRightToLeft };

            Func<string[], bool, Color?, int, float> drawRow = (cells, bold, back, rowIndex) =>
            {
                var fText = font(st.Cell, bold);
                bool head = rowIndex < 0;
                float h = 0;
                for (int i = 0; i < cells.Length && i < widths.Length; i++)
                {
                    string s = cells[i] ?? "";
                    // العمود الأول والعناوين تلتفّ؛ الأرقام في سطر واحد بخط أصغر إن لم تتسع
                    float hi = head ? g.MeasureString(s, HeadFont(g, s, fText, widths[i] - 2 * pad, font, st), (int)Math.Max(1, widths[i] - 2 * pad), headFmt).Height
                             : i == 0 ? g.MeasureString(s, fText, (int)Math.Max(1, widths[i] - 2 * pad), rtl).Height
                             : g.MeasureString(s, FitFont(g, s, fText, widths[i] - 2 * pad, font, st, bold)).Height;
                    h = Math.Max(h, hi);
                }
                h += 2 * pad;
                if (draw)
                {
                    if (back.HasValue && !st.Receipt) using (var br = new SolidBrush(back.Value)) g.FillRectangle(br, L, y, W, h);
                    for (int i = 0; i < cells.Length && i < widths.Length; i++)
                    {
                        var rect = new RectangleF(xOf(i) + pad, y + pad, widths[i] - 2 * pad, h - 2 * pad);
                        Color ink = Color.Black;
                        if (rowIndex >= 0 && t.Ink != null && !st.Receipt) { var c = t.Ink(rowIndex, i); if (c.HasValue) ink = c.Value; }
                        using (var br = new SolidBrush(ink))
                        {
                            string s = cells[i] ?? "";
                            if (head) g.DrawString(s, HeadFont(g, s, fText, rect.Width, font, st), br, rect, headFmt);
                            else if (i == 0) g.DrawString(s, fText, br, rect, rtl);
                            else g.DrawString(s, FitFont(g, s, fText, rect.Width, font, st, bold), br, rect, num);
                        }
                        if (!st.Receipt) g.DrawRectangle(grid, xOf(i), y, widths[i], h);
                    }
                }
                return h;
            };

            if (st.Receipt && draw) g.DrawLine(solid, L, y, L + W, y);
            if (t.Heads != null) y += drawRow(t.Heads, true, st.Receipt ? (Color?)null : Color.FromArgb(232, 232, 232), -1);
            if (st.Receipt && t.Heads != null) { if (draw) g.DrawLine(solid, L, y, L + W, y); y += 1; }
            for (int r = 0; r < t.Rows.Count; r++)
            {
                Color back;
                Color? bg = t.Back.TryGetValue(r, out back) ? back : (r % 2 == 1 && !st.Receipt ? Color.FromArgb(248, 248, 248) : (Color?)null);
                bool bold = t.Bold.Contains(r);
                if (st.Receipt && bold && draw) g.DrawLine(grid, L, y, L + W, y);
                y += drawRow(t.Rows[r], bold, bg, r);
            }
            if (st.Receipt && draw) g.DrawLine(solid, L, y, L + W, y);
            headFmt.Dispose();
            return y + st.Gap;
        }

        /// <summary>خط العنوان: يصغر حتى تتسع أطول كلمة فيه، كي يلتفّ بين الكلمات لا داخلها («متوس / ط»).</summary>
        static Font HeadFont(Graphics g, string s, Font f, float w, Func<float, bool, Font> font, PerfStyle st)
        {
            string longest = (s ?? "").Split(new[] { ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries).OrderByDescending(x => x.Length).FirstOrDefault() ?? "";
            return FitFont(g, longest, f, w, font, st, true);
        }

        /// <summary>خط أصغر للرقم الذي لا يتسع في عموده، بدل قصّه.</summary>
        static Font FitFont(Graphics g, string s, Font f, float w, Func<float, bool, Font> font, PerfStyle st, bool bold)
        {
            if (g.MeasureString(s, f).Width <= w) return f;
            var small = font(st.Cell * 0.85f, bold);
            if (g.MeasureString(s, small).Width <= w) return small;
            return font(st.Cell * 0.72f, bold);
        }

        static float DrawBars(Graphics g, PerfBars bars, PerfStyle st, Func<float, bool, Font> font, StringFormat rtl, StringFormat num,
                              float L, float W, float y, bool draw)
        {
            if (bars.Items.Count == 0) return y;
            double max = bars.Items.Max(i => i.Item2);
            float wLabel = W * (st.Receipt ? 0.36f : 0.18f), wValue = W * (st.Receipt ? 0.14f : 0.08f), wBar = W - wLabel - wValue;
            foreach (var it in bars.Items)
            {
                var f = font(st.Cell, it.Item4);
                float h = Math.Max(g.MeasureString(it.Item1, f).Height, st.Receipt ? 10 : 22) + (st.Receipt ? 1 : 4);
                if (draw)
                {
                    g.DrawString(it.Item1, f, Brushes.Black, new RectangleF(L + W - wLabel, y, wLabel, h), rtl);
                    float len = max > 0 ? (float)((wBar - 6) * it.Item2 / max) : 0;
                    if (len > 0)
                    {
                        Color c = st.Receipt ? Color.Black : (it.Item4 ? Color.FromArgb(230, 145, 30) : Color.FromArgb(91, 141, 214));
                        float bh = h * (st.Receipt ? 0.55f : 0.6f);
                        using (var br = new SolidBrush(c))
                            g.FillRectangle(br, L + wValue + wBar - 3 - len, y + (h - bh) / 2, len, bh);
                        if (st.Receipt && !it.Item4)   // الحراري: الشريط العادي مفرّغ، والأزحم مصمت
                            using (var white = new SolidBrush(Color.White))
                                if (len > 2 && bh > 2) g.FillRectangle(white, L + wValue + wBar - 3 - len + 0.8f, y + (h - bh) / 2 + 0.8f, len - 1.6f, bh - 1.6f);
                    }
                    g.DrawString(it.Item3, f, Brushes.Black, new RectangleF(L, y, wValue, h), num);
                }
                y += h;
            }
            return y + st.Gap;
        }

        static float DrawHeat(Graphics g, PerfHeat heat, PerfStyle st, Func<float, bool, Font> font, StringFormat rtl, StringFormat num,
                              Pen grid, float L, float W, float y, bool draw)
        {
            if (heat.ColLabels.Length == 0) return y;
            float wDay = W * 0.12f, wCell = (W - wDay) / heat.ColLabels.Length;
            var fHead = font(st.Cell * 0.8f, true);
            var fCell = font(st.Cell * 0.9f, false);
            var fCellB = font(st.Cell * 0.9f, true);
            float hHead = g.MeasureString("12-1\nص", fHead).Height + 6, hRow = g.MeasureString("0", fCell).Height + 10;
            long max = heat.Values.Length == 0 ? 0 : heat.Values.Max(r => r.Length == 0 ? 0 : r.Max());
            if (draw)
            {
                using (var hb = new SolidBrush(Color.FromArgb(232, 232, 232))) g.FillRectangle(hb, L, y, W, hHead);
                for (int c = 0; c < heat.ColLabels.Length; c++)
                {
                    float x = L + W - wDay - (c + 1) * wCell;
                    g.DrawString(heat.ColLabels[c], fHead, Brushes.Black, new RectangleF(x, y, wCell, hHead), num);
                    g.DrawRectangle(grid, x, y, wCell, hHead);
                }
                g.DrawRectangle(grid, L + W - wDay, y, wDay, hHead);
            }
            y += hHead;
            for (int r = 0; r < heat.RowLabels.Length; r++)
            {
                if (draw)
                {
                    g.DrawString(heat.RowLabels[r], fCellB, Brushes.Black, new RectangleF(L + W - wDay + 4, y, wDay - 8, hRow), rtl);
                    g.DrawRectangle(grid, L + W - wDay, y, wDay, hRow);
                    for (int c = 0; c < heat.ColLabels.Length; c++)
                    {
                        float x = L + W - wDay - (c + 1) * wCell;
                        long v = heat.Values[r][c];
                        if (v > 0)
                        {
                            double fr = max > 0 ? (double)v / max : 0;
                            using (var br = new SolidBrush(Color.FromArgb(255, (int)(245 - 120 * fr), (int)(230 - 200 * fr))))
                                g.FillRectangle(br, x, y, wCell, hRow);
                            g.DrawString(v.ToString(CultureInfo.InvariantCulture), heat.Hot.Contains(r * 100 + c) ? fCellB : fCell,
                                         fr > 0.6 ? Brushes.White : Brushes.Black, new RectangleF(x, y, wCell, hRow), num);
                        }
                        g.DrawRectangle(grid, x, y, wCell, hRow);
                    }
                }
                y += hRow;
            }
            return y + st.Gap;
        }
    }

    /// <summary>الطباعة والصورة والإكسل لتقرير الأداء.</summary>
    public static class PerfOutput
    {
        public const string KeyPrintProfit = "report_print_profit", KeyWhatsApp = "report_whatsapp_phone";
        const int PaperWidth = 315;      // 80mm بوحدة 1/100 إنش
        const float MaxWidth = 279;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>الربح على الورق: فقط إن فُعّل في الإعدادات، ولمن يملك صلاحية الأرباح (الورقة يراها أي أحد).</summary>
        public static bool ReceiptProfit { get { return Session.Can(Perm.Profits) && Db.Get(KeyPrintProfit, "0") == "1"; } }

        /// <summary>ارتفاع الإيصال بوحدة 1/100 إنش.</summary>
        public static float ReceiptHeight(PerfDoc doc)
        {
            using (var bmp = new Bitmap(1, 1))
            using (var mg = Graphics.FromImage(bmp))
            {
                mg.PageUnit = GraphicsUnit.Document; mg.PageScale = 3f;   // 1/100 إنش مثل الطابعة
                return PerfRender.Draw(mg, doc, PerfStyle.ForReceipt(MaxWidth), false);
            }
        }

        /// <summary>يطبع الإيصال أو يعرض معاينته. automatic: لا رسائل ولا معاينة (للطباعة التلقائية)، ويعيد false إن لم يُطبع.</summary>
        public static bool Print(IWin32Window owner, PerfReport rep, bool preview, bool automatic = false)
        {
            return Print(owner, PerfDocBuilder.Build(rep, true, ReceiptProfit), "طباعة تقرير الأداء", preview, automatic);
        }

        /// <summary>طباعة أي مستند على ورق 80mm (تقرير الأداء، تقرير الإقفال الشهري). auditOp: اسم العملية في سجل التعديلات.</summary>
        public static bool Print(IWin32Window owner, PerfDoc doc, string auditOp, bool preview, bool automatic = false)
        {
            float height = ReceiptHeight(doc);
            using (var pd = new PrintDocument { DocumentName = doc.Name })
            {
                Audit.WhenPrinted(pd, auditOp, doc.Name + (automatic ? " (تلقائياً)" : ""));
                string printer = Db.Get("receipt_printer", "");
                if (printer != "")
                {
                    pd.PrinterSettings.PrinterName = printer;
                    if (!pd.PrinterSettings.IsValid) pd.PrinterSettings = new PrinterSettings();
                }
                if (!preview && DailyBalances.IsVirtual(pd.PrinterSettings.PrinterName))
                {
                    if (automatic) return false;   // لا طابعة إيصالات حقيقية: لا نفتح «حفظ كملف» وحدها
                    preview = true;
                }
                pd.DefaultPageSettings.PaperSize = new PaperSize("Receipt 80mm", PaperWidth, (int)Math.Ceiling(height) + 40);
                pd.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);
                pd.PrintPage += (a, e) =>
                {
                    float avail = e.PageSettings.PrintableArea.Width;
                    float w = Math.Min(avail > 50 ? avail : MaxWidth, MaxWidth) - 4;
                    PerfRender.Draw(e.Graphics, doc, PerfStyle.ForReceipt(w), true);
                    e.HasMorePages = false;
                };
                if (preview)
                {
                    using (var dlg = new PrintPreviewDialog { Document = pd, Width = 520, Height = 860 })
                        dlg.ShowDialog(owner);
                    return true;
                }
                try
                {
                    pd.PrintController = new StandardPrintController();
                    pd.Print();
                    return true;
                }
                catch (Exception ex)
                {
                    if (!automatic) UI.Warn(owner, "تعذّرت طباعة التقرير: " + ex.Message + "\nتأكد أن طابعة الإيصالات موصولة ومشغّلة.");
                    return false;
                }
            }
        }

        /// <summary>صورة التقرير بعرض 1000 نقطة.</summary>
        public static Bitmap Image(PerfReport rep, bool withProfit)
        {
            return Image(PerfDocBuilder.Build(rep, false, withProfit));
        }

        public static Bitmap Image(PerfDoc doc)
        {
            var st = PerfStyle.ForImage();
            float h;
            using (var b0 = new Bitmap(1, 1))
            using (var g0 = Graphics.FromImage(b0))
                h = PerfRender.Draw(g0, doc, st, false);
            var bmp = new Bitmap((int)st.Width, (int)Math.Ceiling(h));
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                PerfRender.Draw(g, doc, st, true);
            }
            return bmp;
        }

        public static void SendWhatsApp(IWin32Window owner, PerfReport rep)
        {
            using (var img = Image(rep, Session.Can(Perm.Profits)))
            {
                string name = PerfDocBuilder.FileName(rep.Period);
                WhatsApp.Send(owner, img, Db.Get(KeyWhatsApp, ""), name, name,
                    "افتح المحادثة التي تريد إرسال التقرير إليها (رقم واتساب التقارير يُكتب في الإعدادات).");
            }
        }

        // ---------------- Excel ----------------

        static string Plain(string s) { return (s ?? "").Replace("‎", ""); }

        /// <summary>أوراق الإكسل: كل جداول الشاشة. أعمدة المبالغ أسماؤها فيها «ل.س» كي تُنسَّق بفواصل الآلاف.</summary>
        public static ExcelSheet[] Sheets(PerfReport rep, bool withProfit)
        {
            var p = rep.Period;
            string title = PerfDocBuilder.KindName(p.Kind) + ": " + Plain(p.Title) + (rep.InProgress ? " (لم ينتهِ بعد)" : "");
            bool baseline = p.Kind != PerfKind.Custom, multi = p.Kind != PerfKind.Day;
            var sheets = new List<ExcelSheet>();

            var u = new DataTable();
            foreach (var c in new[] { "المستخدم" }) u.Columns.Add(c, typeof(string));
            u.Columns.Add("الزبائن (الفواتير)", typeof(long));
            u.Columns.Add("صافي المبيعات (ل.س)", typeof(double));
            u.Columns.Add("متوسط الفاتورة (ل.س)", typeof(double));
            u.Columns.Add("ساعات البيع", typeof(double));
            u.Columns.Add("فواتير بالساعة", typeof(double));
            u.Columns.Add("مبيعات بالساعة (ل.س)", typeof(double));
            if (baseline) { u.Columns.Add("الفواتير مقابل معدّله", typeof(string)); u.Columns.Add("المبيعات مقابل معدّله", typeof(string)); }
            u.Columns.Add("نقدي (ل.س)", typeof(double));
            u.Columns.Add("دين (ل.س)", typeof(double));
            u.Columns.Add("دفعات محصّلة (ل.س)", typeof(double));
            u.Columns.Add("الخصومات (ل.س)", typeof(double));
            u.Columns.Add("الهدايا", typeof(long));
            u.Columns.Add("تكلفة الهدايا (ل.س)", typeof(double));
            u.Columns.Add("المرتجعات (ل.س)", typeof(double));
            if (withProfit) u.Columns.Add("الربح (ل.س)", typeof(double));
            var list = rep.Users.ToList();
            if (list.Count > 1) list.Add(rep.Total);
            foreach (var x in list)
            {
                var r = u.NewRow();
                r["المستخدم"] = x.Name; r["الزبائن (الفواتير)"] = x.Invoices; r["صافي المبيعات (ل.س)"] = Math.Round(x.Revenue); r["متوسط الفاتورة (ل.س)"] = Math.Round(x.Avg);
                r["ساعات البيع"] = Math.Round(x.SellHours, 1);
                if (x.HasRate) { r["فواتير بالساعة"] = Math.Round(x.InvPerHour, 1); r["مبيعات بالساعة (ل.س)"] = Math.Round(x.NetPerHour); }
                if (baseline && x.Id != -1) { r["الفواتير مقابل معدّله"] = Plain(PerfDocBuilder.VsBaseline(x, true)); r["المبيعات مقابل معدّله"] = Plain(PerfDocBuilder.VsBaseline(x, false)); }
                r["نقدي (ل.س)"] = Math.Round(x.Cash); r["دين (ل.س)"] = Math.Round(x.Credit); r["دفعات محصّلة (ل.س)"] = Math.Round(x.CustPay);
                r["الخصومات (ل.س)"] = Math.Round(x.Discount); r["الهدايا"] = x.GiftLines; r["تكلفة الهدايا (ل.س)"] = Math.Round(x.GiftCost);
                r["المرتجعات (ل.س)"] = Math.Round(x.RetTotal);
                if (withProfit) r["الربح (ل.س)"] = Math.Round(x.Profit);
                u.Rows.Add(r);
            }
            sheets.Add(new ExcelSheet { Name = "المستخدمون", Table = u, Title = title });

            var sellers = rep.Users.Where(x => rep.HourInvByUser.ContainsKey(x.Id)).ToList();
            var h = new DataTable();
            h.Columns.Add("الساعة", typeof(string));
            h.Columns.Add("الفواتير", typeof(long));
            h.Columns.Add("المبيعات (ل.س)", typeof(double));
            if (sellers.Count > 1) foreach (var x in sellers) h.Columns.Add("فواتير " + x.Name, typeof(long));
            foreach (int hr in rep.ActiveHours())
            {
                var r = h.NewRow();
                r["الساعة"] = BizDay.HourLabel(hr); r["الفواتير"] = rep.HourInv[hr]; r["المبيعات (ل.س)"] = Math.Round(rep.HourNet[hr]);
                if (sellers.Count > 1) foreach (var x in sellers) r["فواتير " + x.Name] = rep.HourInvByUser[x.Id][hr];
                h.Rows.Add(r);
            }
            sheets.Add(new ExcelSheet { Name = "الذروة كل ساعة", Table = h, Title = title });

            if (multi)
            {
                var hours = rep.ActiveHours();
                var hm = new DataTable();
                hm.Columns.Add("اليوم", typeof(string));
                foreach (int hr in hours) hm.Columns.Add(BizDay.HourShort(hr), typeof(long));
                hm.Columns.Add("المجموع", typeof(long));
                for (int d = 0; d < 7; d++)
                {
                    if (rep.WeekdayCount[d] == 0) continue;
                    var r = hm.NewRow();
                    r["اليوم"] = BizDay.WeekdayNames[d] + (rep.WeekdayCount[d] > 1 ? " (" + rep.WeekdayCount[d] + " أيام)" : "");
                    long s = 0;
                    foreach (int hr in hours) { r[BizDay.HourShort(hr)] = rep.HeatInv[d, hr]; s += rep.HeatInv[d, hr]; }
                    r["المجموع"] = s;
                    hm.Rows.Add(r);
                }
                sheets.Add(new ExcelSheet { Name = "أيام × ساعات", Table = hm, Title = title + " (عدد الفواتير)" });

                var ds = rep.Users.Where(x => x.Id != 0 && x.DaysWorked > 0).ToList();
                var dd = new DataTable();
                dd.Columns.Add("التاريخ", typeof(string));
                dd.Columns.Add("اليوم", typeof(string));
                dd.Columns.Add("الفواتير", typeof(long));
                dd.Columns.Add("المبيعات (ل.س)", typeof(double));
                if (ds.Count > 1) foreach (var x in ds) { dd.Columns.Add("فواتير " + x.Name, typeof(long)); dd.Columns.Add("مبيعات " + x.Name + " (ل.س)", typeof(double)); }
                foreach (var d in rep.Days)
                {
                    var r = dd.NewRow();
                    r["التاريخ"] = d.Date.ToString("yyyy-MM-dd", Inv); r["اليوم"] = BizDay.WeekdayNames[(int)d.Date.DayOfWeek];
                    if (!d.Future)
                    {
                        r["الفواتير"] = d.Invoices; r["المبيعات (ل.س)"] = Math.Round(d.Net);
                        if (ds.Count > 1)
                            foreach (var x in ds)
                            {
                                PerfCell c; d.ByUser.TryGetValue(x.Id, out c);
                                r["فواتير " + x.Name] = c != null ? c.Invoices : 0;
                                r["مبيعات " + x.Name + " (ل.س)"] = c != null ? Math.Round(c.Net) : 0;
                            }
                    }
                    dd.Rows.Add(r);
                }
                sheets.Add(new ExcelSheet { Name = "يوماً بيوم", Table = dd, Title = title });
            }

            sheets.Add(new ExcelSheet { Name = "الأصناف بالمبلغ", Table = ItemsTable(rep.TopByAmount, withProfit), Title = title });
            sheets.Add(new ExcelSheet { Name = "الأصناف بالكمية", Table = ItemsTable(rep.TopByQty, withProfit), Title = title });

            if (rep.Prev != null)
            {
                var prev = rep.Prev;
                var c = new DataTable();
                c.Columns.Add("البند", typeof(string));
                c.Columns.Add("هذه الفترة (عدد أو ل.س)", typeof(double));
                c.Columns.Add("للمقارنة (عدد أو ل.س)", typeof(double));
                c.Columns.Add("التغيّر", typeof(string));
                Action<string, double, double> row = (label, cur, old) => c.Rows.Add(label, Math.Round(cur), Math.Round(old), Plain(BizDay.Change(cur, old)));
                row("الزبائن (الفواتير)", rep.Total.Invoices, prev.Total.Invoices);
                row("صافي المبيعات", rep.Total.Revenue, prev.Total.Revenue);
                row("متوسط الفاتورة", rep.Total.Avg, prev.Total.Avg);
                foreach (int id in rep.Users.Select(x => x.Id).Concat(prev.Users.Select(x => x.Id)).Where(id => id != 0).Distinct())
                {
                    var a = rep.User(id); var b = prev.User(id);
                    string name = a != null ? a.Name : b.Name;
                    row(name + ": الفواتير", a != null ? a.Invoices : 0, b != null ? b.Invoices : 0);
                    row(name + ": صافي المبيعات", a != null ? a.Revenue : 0, b != null ? b.Revenue : 0);
                }
                if (withProfit)
                {
                    row("مجمل الربح", rep.Total.Profit, prev.Total.Profit);
                    row("المصاريف", rep.Expenses, prev.Expenses);
                    row("صافي الربح", rep.NetProfit, prev.NetProfit);
                }
                sheets.Add(new ExcelSheet
                {
                    Name = "المقارنة", Table = c,
                    Title = "مقارنة مع " + p.CompareLabel + ": " + Plain(prev.Period.RangeText) + (prev.Period.Capped ? " (حتى نفس الوقت)" : "")
                });
            }
            return sheets.ToArray();
        }

        static DataTable ItemsTable(List<PerfItem> list, bool withProfit)
        {
            var t = new DataTable();
            t.Columns.Add("#", typeof(long));
            t.Columns.Add("الصنف", typeof(string));
            t.Columns.Add("الكمية", typeof(double));
            t.Columns.Add("المبلغ (ل.س)", typeof(double));
            t.Columns.Add("في فواتير", typeof(long));
            if (withProfit) t.Columns.Add("الربح (ل.س)", typeof(double));
            long i = 0;
            foreach (var it in list)
            {
                var r = t.NewRow();
                r["#"] = ++i; r["الصنف"] = it.Name; r["الكمية"] = Math.Round(it.Qty, 2); r["المبلغ (ل.س)"] = Math.Round(it.Amount); r["في فواتير"] = it.Invoices;
                if (withProfit) r["الربح (ل.س)"] = Math.Round(it.Profit);
                t.Rows.Add(r);
            }
            return t;
        }

        public static void SaveExcel(IWin32Window owner, PerfReport rep)
        {
            ExcelExport.Save(owner, PerfDocBuilder.FileName(rep.Period), Sheets(rep, Session.Can(Perm.Profits)));
        }
    }
}
