using System;
using System.IO;
using System.Windows.Forms;

namespace ShopManager
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            ApplicationConfiguration.Initialize();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => ReportError(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => ReportError(e.ExceptionObject as Exception);
            // للفحص: ShopManager.exe --receipt-png <رقم الفاتورة> <ملف.png> يرسم الإيصال صورةً ويخرج
            string[] args = Environment.GetCommandLineArgs();
            if (args.Length == 4 && args[1] == "--receipt-png")
            {
                Db.Init();
                InvoicePrinter.SaveReceiptPng(int.Parse(args[2]), args[3]);
                return;
            }
            if (!SingleInstance.Claim()) return;                 // البرنامج شغال: تظهر نسخته من جانب الساعة بدل نسخة ثانية
            if (!System.IO.File.Exists(Db.DbPath)) Db.Init();   // جهاز جديد: ملف فارغ قبل الاستلام أو الرفع الأول
            if (!Shift.Startup()) return;                        // استلام ملف البيانات إن كانت المزامنة مفعّلة
            Audit.StartSession(SyncConfig.Load().Machine);       // سجل التعديلات: الجهاز، ولا مستخدم قبل الدخول
            using (Audit.Scope("صيانة تلقائية عند التشغيل"))
                Db.Init();
            if (Shift.ReceiveNote != null) Audit.Event(Shift.ReceiveNote[0], Shift.ReceiveNote[1], "Shifts", null, SyncConfig.Load().Machine);
            AuditArchive.Run();                                  // سجل التعديلات الأقدم من أسبوع → ملف أرشيف (مرة في اليوم)
            Shift.EnsureStarted(SyncConfig.Load());
            try
            {
                if (!LoginForm.Run()) return;                    // اسم المستخدم + رمز من 4 أرقام
                Application.Run(new MainForm());
            }
            finally
            {
                if (Session.User != null) Audit.Event("خروج", "أُغلق البرنامج");
                Audit.EndSession();                              // ما يُعدَّل على الملف بعد الإغلاق = "خارج البرنامج"
            }
        }

        /// <summary>يسجّل الخطأ في errors.log بجانب البرنامج ويعرض موضعه بدقة، دون إغلاق البرنامج.</summary>
        static void ReportError(Exception ex)
        {
            if (ex == null) return;
            if (Session.ReadOnly && ex is System.Data.SQLite.SQLiteException sx && sx.ResultCode == System.Data.SQLite.SQLiteErrorCode.Auth)
            {
                UI.Warn(null, "حسابك للمشاهدة فقط، فلم يتغيّر شيء.");
                return;
            }
            string full = ex.ToString();
            try
            {
                File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "errors.log"),
                    Clock.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n" + full + "\r\n\r\n");
            }
            catch { }
            string shown = full.Length > 1800 ? full.Substring(0, 1800) + "..." : full;
            MessageBox.Show("حدث خطأ غير متوقع (سُجّل في الملف errors.log بجانب البرنامج). أرسل هذا النص للمساعدة:\n\n" + shown,
                "خطأ", MessageBoxButtons.OK, MessageBoxIcon.Error, MessageBoxDefaultButton.Button1,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
        }
    }
}
