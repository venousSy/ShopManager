using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ShopManager
{
    /// <summary>نافذة تستقبل الباركود القادم من الماسح بنفسها (بدل كتابته حرفاً حرفاً في الخانة المحددة).</summary>
    public interface IScanTarget
    {
        void ReceiveScan(string code);
    }

    /// <summary>
    /// الخانات التي يُسمح للماسح أن يكتب فيها (في النوافذ التي لا تستقبل الباركود بنفسها عبر IScanTarget).
    /// الأصل المنع: أي خانة لم تُعلَّم هنا (المبالغ، الملاحظات، الإعدادات، والنوافذ الجديدة مستقبلاً) لا يُكتب فيها شيء.
    /// </summary>
    public static class ScanField
    {
        static readonly ConditionalWeakTable<Control, object> fields = new ConditionalWeakTable<Control, object>();
        static readonly ConditionalWeakTable<DataGridView, HashSet<string>> columns = new ConditionalWeakTable<DataGridView, HashSet<string>>();
        static readonly object Mark = new object();

        /// <summary>خانة باركود: الماسح يكتب فيها ثم Enter.</summary>
        public static T Allow<T>(T c) where T : Control { fields.AddOrUpdate(c, Mark); return c; }

        /// <summary>عمود باركود في جدول (بالاسم): يُقبل الماسح والخلية الحالية فيه، تُحرَّر أو لا.</summary>
        public static void AllowColumn(DataGridView g, string column) { columns.GetOrCreateValue(g).Add(column); }

        /// <summary>
        /// حماية خانة يكتبها الإنسان (مبلغ، مدفوع...) من ماسح مضبوط كلوحة مفاتيح (HID)، وهذا لا يمر بـ ScanRouter:
        /// 6 أحرف متتالية كل منها بعد أقل من 20ms من سابقه = ماسح، لا إنسان (تكرار المفتاح المضغوط نفسه ≥ 33ms).
        /// تُمسح الخانة ولا يُقبل باقي الأحرف، فيصل Enter الماسح إلى خانة فارغة يرفضها فحص المبلغ.
        /// </summary>
        public static void GuardTyping(TextBox t)
        {
            long last = 0; int run = 0;
            t.KeyPress += (a, e) =>
            {
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                run = last != 0 && (now - last) * 1000 <= BurstMs * System.Diagnostics.Stopwatch.Frequency ? run + 1 : 1;
                last = now;
                if (run < BurstRun) return;
                e.Handled = true;
                if (run == BurstRun)
                {
                    t.Clear();
                    ScanRouter.Refuse(t.FindForm(), "دخل رقم طويل بسرعة الماسح فمُسح.\nاكتب الرقم باليد.");
                }
            };
        }

        internal const int BurstMs = 20, BurstRun = 6;

        [DllImport("user32.dll")] static extern IntPtr GetFocus();

        /// <summary>المؤشر (التركيز) الآن في خانة باركود مسموحة؟</summary>
        public static bool FocusAccepts()
        {
            IntPtr h = GetFocus();
            return h != IntPtr.Zero && Accepts(Control.FromChildHandle(h));
        }

        public static bool Accepts(Control c)
        {
            if (c == null) return false;
            if (fields.TryGetValue(c, out _)) return c.Enabled && c.Visible && !(c is TextBoxBase tb && tb.ReadOnly);
            DataGridView g = c as DataGridView ?? (c as IDataGridViewEditingControl)?.EditingControlDataGridView;
            HashSet<string> set;
            return g != null && g.CurrentCell != null && !g.CurrentCell.ReadOnly && columns.TryGetValue(g, out set)
                && set.Contains(g.Columns[g.CurrentCell.ColumnIndex].Name);
        }
    }

    /// <summary>
    /// الماسح في وضع USB CDC: يظهر في ويندوز كمنفذ COM (\Device\USBSERxxx) ولا يكتب شيئاً على الشاشة.
    /// هذا الصنف يبحث عنه كل ثانيتين، يتصل به، ويعيد الاتصال إن فُصل وأُعيد وصله.
    /// كل باركود كامل يُرسل إلى ScanRouter على خيط الواجهة.
    /// </summary>
    public static class ScannerService
    {
        static SerialPort port;
        static System.Windows.Forms.Timer watch;
        static System.Threading.Timer flushTimer;
        static SynchronizationContext ui;
        static readonly StringBuilder buf = new StringBuilder();
        static readonly object gate = new object();

        /// <summary>اسم المنفذ المتصل الآن (مثل COM5) أو null.</summary>
        public static string PortName { get { var p = port; return p != null && p.IsOpen ? p.PortName : null; } }
        public static event Action StatusChanged;

        /// <summary>يُستدعى مرة واحدة على خيط الواجهة بعد إنشاء أول نافذة.</summary>
        public static void Start()
        {
            if (watch != null) return;
            ui = SynchronizationContext.Current;
            flushTimer = new System.Threading.Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
            watch = new System.Windows.Forms.Timer { Interval = 2000 };
            watch.Tick += (a, b) => Check();
            watch.Start();
            Check();
        }

        public static void Stop()
        {
            watch?.Stop();
            Close();
        }

        /// <summary>منافذ أجهزة USB CDC فقط. منافذ البلوتوث (BthModem) وغيرها لا تُفتح أبداً.</summary>
        static List<string> CdcPorts()
        {
            var list = new List<string>();
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM"))
                    if (k != null)
                        foreach (string n in k.GetValueNames())
                            if (n.IndexOf("USBSER", StringComparison.OrdinalIgnoreCase) >= 0 && k.GetValue(n) is string com)
                                list.Add(com);
            }
            catch { }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        static void Check()
        {
            var cdc = CdcPorts();
            var p = port;
            if (p != null)
            {
                // الماسح فُصل: يختفي منفذه من القائمة بينما يبقى IsOpen أحياناً صحيحاً
                if (!p.IsOpen || !cdc.Contains(p.PortName, StringComparer.OrdinalIgnoreCase)) { Close(); }
                else return;
            }
            foreach (string name in cdc)
            {
                try
                {
                    var sp = new SerialPort(name, 9600) { Encoding = Encoding.UTF8, DtrEnable = true, RtsEnable = true, ReadTimeout = 500 };
                    sp.DataReceived += OnData;
                    sp.Open();
                    port = sp;
                    StatusChanged?.Invoke();
                    return;
                }
                catch { /* المنفذ مشغول ببرنامج آخر أو لا يعمل: نجرّب في الدورة القادمة */ }
            }
        }

        static void Close()
        {
            var p = port;
            port = null;
            if (p == null) return;
            try { p.DataReceived -= OnData; p.Close(); } catch { }
            try { p.Dispose(); } catch { }
            lock (gate) buf.Clear();
            StatusChanged?.Invoke();
        }

        static void OnData(object sender, SerialDataReceivedEventArgs e)
        {
            string chunk;
            try { chunk = ((SerialPort)sender).ReadExisting(); } catch { return; }
            var done = new List<string>();
            lock (gate)
            {
                foreach (char c in chunk)
                {
                    if (c == '\r' || c == '\n' || c == '\t' || c == '\x03')
                    {
                        if (buf.Length > 0) { done.Add(buf.ToString()); buf.Clear(); }
                    }
                    else if (!char.IsControl(c)) buf.Append(c);
                }
                // ماسح مضبوط بلا لاحقة (Enter): ما يصل ثم يتوقف 120ms يُعدّ باركوداً كاملاً
                flushTimer.Change(buf.Length > 0 ? 120 : Timeout.Infinite, Timeout.Infinite);
            }
            foreach (string code in done) Deliver(code);
        }

        static void Flush()
        {
            string code;
            lock (gate)
            {
                if (buf.Length == 0) return;
                code = buf.ToString();
                buf.Clear();
            }
            Deliver(code);
        }

        static string lastCode;
        static long lastTick;
        const int RepeatMs = 600;

        static void Deliver(string code)
        {
            code = code.Trim();
            if (code == "") return;
            // الماسح يرسل القراءة نفسها 2-3 مرات خلال ربع ثانية (جُرّب على ماسح المحل): تُحسب مرة واحدة.
            // مسح نفس الصنف مرة ثانية باليد يأخذ أكثر من 600ms فيُحسب قطعة ثانية كالمعتاد.
            lock (gate)
            {
                long now = Environment.TickCount64;
                if (code == lastCode && now - lastTick < RepeatMs) { lastTick = now; return; }
                lastCode = code;
                lastTick = now;
            }
            ui?.Post(_ => ScanRouter.Route(code), null);
        }
    }

    /// <summary>
    /// أين يذهب الباركود:
    /// - البرنامج أمامك: إلى فاتورة البيع/الشراء المفتوحة، أو يُكتب في الخانة المحددة كما كان الماسح يفعل.
    /// - البرنامج في الخلفية (أو الشاشة الرئيسية أمامك): تظهر نافذة البيع بفاتورة جديدة فيها الصنف.
    /// </summary>
    public static class ScanRouter
    {
        public static NotifyIcon Tray;   // تضعه MainForm لعرض التنبيهات الصغيرة

        public static void Route(string code)
        {
            try { RouteCore(code); }
            catch (Exception ex)
            {
                try { System.IO.File.AppendAllText(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "errors.log"), Clock.Now.ToString("yyyy-MM-dd HH:mm:ss") + " scan " + code + "\r\n" + ex + "\r\n\r\n"); } catch { }
            }
        }

        static void RouteCore(string code)
        {
            Form active = Form.ActiveForm;   // null إن كان برنامج آخر أمام المستخدم
            if (active == null && Foreground.IsOurs())
            {
                // رسالة من رسائل البرنامج (MessageBox) أمام المستخدم: لا نفتح شيئاً حتى يجيب عليها
                System.Media.SystemSounds.Exclamation.Play();
                return;
            }
            if (active != null && !(active is MainForm))
            {
                if (active is IScanTarget t) { t.ReceiveScan(code); return; }
                // يُكتب كما لو كان الماسح لوحة مفاتيح، لكن فقط في خانة باركود (ربط الباركود، الأصناف، إضافة منتج...).
                // أي خانة أخرى (مبلغ دفعة، مدفوع، خصم من الدين، سعر الصرف...) يُرفض فيها: الباركود + Enter كان يسجّل دفعة بمبلغ الباركود.
                if (ScanField.FocusAccepts()) { Keyboard.Type(code); return; }
                Refuse(active);
                return;
            }

            // البرنامج في الخلفية أو الشاشة الرئيسية أمامك
            var forms = Application.OpenForms.Cast<Form>().ToList();
            var modal = forms.LastOrDefault(f => f.Visible && f.Modal);
            if (modal != null || Session.User == null)
            {
                if (modal != null) Foreground.Bring(modal);
                Tip("لم تُفتح فاتورة", Session.User == null ? "سجّل الدخول أولاً." : "أكمل النافذة المفتوحة أو أغلقها أولاً، ثم امسح مرة ثانية.");
                return;
            }
            if (!Session.Can(Perm.Sell))
            {
                Tip("لم تُفتح فاتورة", "المستخدم الحالي لا يملك صلاحية البيع.");
                return;
            }
            var sales = forms.OfType<SalesTabsForm>().FirstOrDefault();
            if (sales == null)
            {
                sales = new SalesTabsForm();
                var main = forms.OfType<MainForm>().FirstOrDefault();
                if (main != null) main.ShowPageFromTray(sales);
                else sales.Show();
            }
            else if (!sales.Visible) sales.Show();
            if (sales.WindowState == FormWindowState.Minimized) sales.WindowState = FormWindowState.Maximized;
            Foreground.Bring(sales);
            sales.ScanIntoNewInvoice(code);
        }

        static ToolTip refuseTip;
        public const string RefuseText = "الماسح لا يكتب في هذه الخانة.\nلإدخال باركود: ضع المؤشر في خانة الباركود ثم امسح.";

        /// <summary>باركود وصل والمؤشر في خانة ليست للباركود: صوت تنبيه ورسالة صغيرة داخل النافذة نفسها، ولا يُكتب شيء.</summary>
        internal static void Refuse(Form active, string text = RefuseText)
        {
            System.Media.SystemSounds.Exclamation.Play();
            LastRefused = active;
            if (active == null) return;
            try
            {
                if (refuseTip == null) refuseTip = new ToolTip { IsBalloon = false, ToolTipIcon = ToolTipIcon.Warning, ToolTipTitle = "تنبيه" };
                refuseTip.Show(text, active, Math.Max(10, active.ClientSize.Width / 2 - 180), 40, 3500);
            }
            catch { }
        }

        /// <summary>آخر نافذة رُفض فيها باركود (للفحص الآلي).</summary>
        public static Form LastRefused { get; internal set; }

        static void Tip(string title, string text)
        {
            if (Tray == null) return;
            Tray.BalloonTipTitle = title;
            Tray.BalloonTipText = text;
            Tray.BalloonTipIcon = ToolTipIcon.Warning;
            Tray.ShowBalloonTip(4000);
            System.Media.SystemSounds.Exclamation.Play();
        }
    }

    /// <summary>
    /// ويندوز يمنع برنامجاً في الخلفية من أن يقفز أمام المستخدم. الطريقة الرسمية المسموحة:
    /// ربط خيط إدخالنا مؤقتاً بخيط النافذة الأمامية (AttachThreadInput) ثم طلب الظهور.
    /// </summary>
    static class Foreground
    {
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr pid);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        /// <summary>النافذة الأمامية من نوافذ هذا البرنامج (ومنها رسائل MessageBox التي ليست Form).</summary>
        public static bool IsOurs()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            GetWindowThreadProcessId(fg, out uint pid);
            return pid == (uint)Environment.ProcessId;
        }

        public static void Bring(Form f)
        {
            IntPtr h = f.Handle;
            IntPtr fg = GetForegroundWindow();
            if (fg == h) return;
            uint fgThread = fg == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fg, IntPtr.Zero);
            uint me = GetCurrentThreadId();
            bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
            try
            {
                BringWindowToTop(h);
                SetForegroundWindow(h);
                f.Activate();
            }
            finally { if (attached) AttachThreadInput(me, fgThread, false); }
            if (GetForegroundWindow() != h)
            {
                // آخر حل: فوق الكل لحظة ثم عادي، فتظهر النافذة حتى لو بقي التركيز عند البرنامج الآخر
                f.TopMost = true;
                f.TopMost = false;
                f.Activate();
            }
        }
    }

    /// <summary>
    /// يكتب الباركود في الخانة المحددة داخل البرنامج ثم Enter، تماماً كما كان الماسح يفعل في وضع لوحة المفاتيح.
    /// الأرقام تُرسل كمفاتيح حقيقية (تعمل بأي لغة لوحة مفاتيح)، والحروف كنص Unicode
    /// فلا تنقلب إلى حروف عربية حين تكون اللغة عربية.
    /// </summary>
    static class Keyboard
    {
        [StructLayout(LayoutKind.Sequential)]
        struct INPUT { public uint type; public InputUnion u; }
        // الاتحاد بحجم أكبر أعضائه (MOUSEINPUT) حتى يطابق حجم INPUT ما يتوقعه ويندوز على 32 و64 بت
        [StructLayout(LayoutKind.Explicit)]
        struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }
        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);

        const uint KEYUP = 0x2, UNICODE = 0x4;

        public static void Type(string code)
        {
            var list = new List<INPUT>();
            foreach (char c in code)
            {
                if (c >= '0' && c <= '9') Key(list, (ushort)c, '\0', 0);
                else Key(list, 0, c, UNICODE);
            }
            Key(list, (ushort)Keys.Enter, '\0', 0);
            SendInput((uint)list.Count, list.ToArray(), Marshal.SizeOf<INPUT>());
        }

        static void Key(List<INPUT> list, ushort vk, char ch, uint flags)
        {
            list.Add(new INPUT { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = ch, dwFlags = flags } } });
            list.Add(new INPUT { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = ch, dwFlags = flags | KEYUP } } });
        }
    }

    /// <summary>إعداد هذا الجهاز فقط (في سجل ويندوز للمستخدم): تشغيل مع ويندوز والبقاء بالخلفية عند الإغلاق.</summary>
    public static class BackgroundMode
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "ShopManager";

        public static bool Enabled
        {
            get
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                        return k?.GetValue(RunName) is string s && s.IndexOf(Application.ExecutablePath, StringComparison.OrdinalIgnoreCase) >= 0;
                }
                catch { return false; }
            }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\"");
                    else if (k.GetValue(RunName) != null) k.DeleteValue(RunName);
                }
            }
        }
    }
}
