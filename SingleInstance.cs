using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace ShopManager
{
    /// <summary>
    /// نسخة واحدة فقط من البرنامج لكل مستخدم ويندوز. فتح البرنامج مرة ثانية لا يشغّل نسخة جديدة،
    /// بل يرسل إشارة للنسخة الشغالة فتظهر من جانب الساعة (أو تظهر شاشة الدخول إن كانت مفتوحة).
    /// </summary>
    public static class SingleInstance
    {
        // Local\ = لكل جلسة ويندوز: مستخدم آخر على نفس الجهاز يستطيع تشغيل نسخته
        const string MutexName = @"Local\ShopManager_SingleInstance_7f3c1e";
        static Mutex mutex;
        static Listener listener;
        static readonly int WakeMsg = RegisterWindowMessage("ShopManager_Wake_7f3c1e");

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
        static readonly IntPtr HWND_BROADCAST = (IntPtr)0xffff;
        const int ASFW_ANY = -1;

        /// <summary>
        /// true: هذه أول نسخة فتتابع التشغيل. false: يوجد نسخة شغالة، أُرسلت لها إشارة الظهور، وهذه تخرج.
        /// </summary>
        public static bool Claim()
        {
            mutex = new Mutex(true, MutexName, out bool first);
            if (!first)
            {
                // هذه النسخة شغّلها المستخدم للتو فيحق لها نقل الواجهة الأمامية؛ تعطي هذا الحق للنسخة الشغالة
                AllowSetForegroundWindow(ASFW_ANY);
                PostMessage(HWND_BROADCAST, WakeMsg, IntPtr.Zero, IntPtr.Zero);
                mutex.Dispose();
                mutex = null;
                return false;
            }
            listener = new Listener();
            return true;
        }

        /// <summary>
        /// نافذة مخفية تعيش طوال عمر البرنامج، منذ ما قبل شاشة الدخول، فتلتقط الإشارة في أي مرحلة.
        /// (نافذة من نوع message-only لا تصلها الرسائل الموجّهة للجميع، لذلك هي نافذة عادية غير ظاهرة.)
        /// </summary>
        sealed class Listener : NativeWindow
        {
            public Listener() { CreateHandle(new CreateParams { Caption = "ShopManager_Wake" }); }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WakeMsg) { Wake(); return; }
                base.WndProc(ref m);
            }
        }

        static void Wake()
        {
            var forms = Application.OpenForms.Cast<Form>().ToList();
            // نافذة حوار مفتوحة (شاشة الدخول، الاستلام، رسالة سؤال...): هي التي تظهر، فلا يمكن العمل بغيرها
            var modal = forms.LastOrDefault(f => f.Visible && f.Modal);
            if (modal != null) { Foreground.Bring(modal); return; }
            var main = forms.OfType<MainForm>().FirstOrDefault();
            if (main != null) { main.ShowFromTray(); return; }
            var any = forms.LastOrDefault(f => f.Visible);
            if (any != null) Foreground.Bring(any);
        }
    }
}
