using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// أقسام الأصناف: تُختار من القائمة ولا تُكتب. حين كانت تُكتب صار باركود ممسوح قسماً، وصنع كل فرق إملائي قسماً مكرراً.
    /// لا جدول لها: القسم نص محفوظ مع الصنف، والقائمة هي الأقسام التي فيها أصناف، فالقسم الذي يفرغ يختفي وحده.
    /// القسم الجديد له زر يفحص الاسم قبل إضافته (AskNew).
    /// </summary>
    public static class ProductCategories
    {
        // أُضيف بالزر ولم يُحفظ فيه صنف بعد: يبقى في القوائم حتى إغلاق البرنامج
        static readonly List<string> added = new List<string>();

        public static List<string> All()
        {
            var names = new HashSet<string>(added);
            foreach (DataRow r in Db.Query("SELECT DISTINCT Category FROM Products WHERE IFNULL(Category,'')<>''").Rows) names.Add(Convert.ToString(r[0]));
            return names.OrderBy(n => n, StringComparer.CurrentCulture).ToList();
        }

        /// <summary>يملأ قائمة أقسام للاختيار فقط. أول سطر فارغ = بلا قسم.</summary>
        public static void Fill(ComboBox c)
        {
            c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.MaxDropDownItems = 20;
            c.Items.Add("");
            c.Items.AddRange(All().ToArray());
            LockWheel(c);
        }

        /// <summary>يختار قسماً بالاسم. اسم ليس في القائمة (قسم صنف رئيسي بلا تفريعات) يُضاف لها بدل أن يضيع الاختيار.</summary>
        public static void Pick(ComboBox c, string name)
        {
            name = name ?? "";
            if (!c.Items.Contains(name)) c.Items.Add(name);
            c.SelectedItem = name;
        }

        /// <summary>خانة القسم في نوافذ إضافة الأصناف: القائمة وبجانبها زر «قسم جديد»، والجديد يُختار فوراً.</summary>
        public static Control Field(ComboBox c)
        {
            Fill(c);
            int h = c.PreferredHeight + 2;
            var p = new Panel { Height = h, MinimumSize = new Size(0, h) };
            // خارج ترتيب Tab: إدخال الأصناف بالكيبورد يبقى كما كان (القسم ثم الخانة التي بعده)
            var btn = new Button { Text = "قسم جديد", Width = 110, Dock = DockStyle.Left, TabStop = false };
            btn.Click += (a, b) =>
            {
                string name = AskNew(c.FindForm());
                if (name != null) Pick(c, name);
                c.Focus();
            };
            c.Dock = DockStyle.Fill;
            p.Controls.Add(c);
            p.Controls.Add(btn);
            return p;
        }

        /// <summary>عجلة الماوس فوق قائمة مغلقة تبدّل الاختيار دون أن ينتبه أحد: تعمل فقط والقائمة مفتوحة.</summary>
        public static void LockWheel(ComboBox c)
        {
            c.MouseWheel -= StopWheel;      // مربع التعديل في الجدول يُعاد استخدامه لكل خلية
            c.MouseWheel += StopWheel;
        }

        static void StopWheel(object sender, MouseEventArgs e)
        {
            if (!((ComboBox)sender).DroppedDown) ((HandledMouseEventArgs)e).Handled = true;
        }

        /// <summary>سبب رفض اسم قسم جديد، أو null إن كان صالحاً. similar: أقسام قريبة منه، يُسأل عنها ولا تُرفض.</summary>
        static string Problem(string name, List<string> all, out List<string> similar)
        {
            similar = new List<string>();
            if (name == "") return "اكتب اسم القسم.";
            if (!name.Any(char.IsLetter) || Regex.IsMatch(name, @"\d{6}")) return "هذا رقم أو باركود، وليس اسم قسم.";
            var words = TextUtil.TokenList(TextUtil.Norm(name));
            foreach (string c in all)
            {
                var other = TextUtil.TokenList(TextUtil.Norm(c));
                if (words.Count == other.Count && words.All(other.Contains)) return "موجود في القائمة باسم: " + c;
                if (words.Any(w => other.Any(o => SmartSearch.Close(w, o)))) similar.Add(c);
            }
            return null;
        }

        /// <summary>نافذة «قسم جديد»: تعيد اسم القسم بعد أن صار في القوائم، أو null عند الإلغاء.</summary>
        public static string AskNew(IWin32Window owner)
        {
            var all = All();
            string result = null;
            using (var f = new Form { Text = "قسم جديد", Width = 500, Height = 290, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false })
            {
                UI.Rtl(f);
                var lbl = new Label { Dock = DockStyle.Top, Height = 64, Padding = new Padding(10, 10, 10, 0), Text = "اسم القسم الجديد. يظهر في القائمة فوراً، ويختفي منها عند إغلاق البرنامج إن لم تضع فيه أي صنف." };
                var txt = new TextBox { Dock = DockStyle.Top, Font = new Font("Segoe UI", 14), MaxLength = 40 };
                ScanField.GuardTyping(txt);
                var note = new Label { Dock = DockStyle.Fill, Padding = new Padding(10, 8, 10, 0), Font = new Font("Segoe UI", 10, FontStyle.Bold) };
                var ok = new Button { Text = "إضافة (Enter)", AutoSize = true, Height = 42, Font = new Font("Segoe UI", 12, FontStyle.Bold), BackColor = Color.FromArgb(214, 238, 214) };
                var cancel = new Button { Text = "إلغاء (Esc)", AutoSize = true, Height = 42, Font = new Font("Segoe UI", 12), DialogResult = DialogResult.Cancel };
                var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 60, Padding = new Padding(8, 8, 8, 0) };
                buttons.Controls.Add(ok);
                buttons.Controls.Add(cancel);
                Func<string> typed = () => Regex.Replace(txt.Text, @"\s+", " ").Trim();
                txt.TextChanged += (a, b) =>
                {
                    string problem = Problem(typed(), all, out var similar);
                    note.Text = typed() == "" ? "" : problem != null ? "⛔ " + problem : similar.Count > 0 ? "⚠ قريب من: " + string.Join("، ", similar) : "✓ اسم جديد";
                    note.ForeColor = problem != null ? Color.Firebrick : similar.Count > 0 ? Color.DarkOrange : Color.DarkGreen;
                };
                ok.Click += (a, b) =>
                {
                    string name = typed(), problem = Problem(name, all, out var similar);
                    if (problem != null) { UI.Warn(f, problem); txt.Focus(); txt.SelectAll(); return; }
                    if (similar.Count > 0 && !UI.Confirm(f, "يوجد قسم قريب من هذا الاسم:\n" + string.Join("\n", similar) + "\n\nهل \"" + name + "\" قسم مختلف فعلاً؟\n(لا = أعود لتعديل الاسم)")) { txt.Focus(); return; }
                    added.Add(name);
                    result = name;
                    f.DialogResult = DialogResult.OK;
                };
                f.Controls.Add(note);
                f.Controls.Add(txt);
                f.Controls.Add(lbl);
                f.Controls.Add(buttons);
                f.AcceptButton = ok; f.CancelButton = cancel;
                f.Shown += (a, b) => txt.Focus();
                f.ShowDialog(owner);
            }
            return result;
        }
    }
}
