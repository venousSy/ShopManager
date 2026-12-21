using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ShopManager
{
    /// <summary>
    /// أرشيف سجل التعديلات: ما هو أقدم من N يوم (الإعدادات، افتراضي 7) يُنقل من shop.db إلى ملف أرشيف مستقل
    /// فيبقى الملف الأساسي صغيراً وسريعاً، والقديم يُفتح عند الحاجة من شاشة السجل («تضمين الأرشيف»).
    ///
    /// النقل لا الحذف: يُكتب ملف الأرشيف أولاً ويُتحقق منه (العدد ومجموع الأرقام والأحجام) ثم تُحذف الأسطر نفسها فقط من shop.db.
    /// كل تشغيل يكتب ملفاً جديداً باسم مدته (audit_من_إلى_آخررقم.db) ولا يُعدَّل بعدها (للقراءة فقط)،
    /// فلا يتعارض جهازان على ملف واحد. الملفات تُحفظ بجانب البرنامج (audit_archive) وتُنسخ لمجلد المزامنة ليراها الجهاز الآخر.
    /// </summary>
    public static class AuditArchive
    {
        public const string KKeepDays = "log_keep_days";             // يظهر في سجل الإعدادات إن غُيّر
        const string KLast = "audit_archive_last";                   // تاريخ آخر أرشفة (مرة في اليوم)، لا يُسجَّل
        public const int DefaultKeep = 7;
        const string Cols = "Id,At,UserId,Machine,Screen,OpId,Op,Tbl,RowKey,Label,Action,Changes";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string LocalDir { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "audit_archive"); } }

        static string SyncDir
        {
            get
            {
                try { var cfg = SyncConfig.Load(); return cfg.Enabled ? Path.Combine(cfg.Folder, "audit_archive") : null; }
                catch { return null; }
            }
        }

        public static int KeepDays
        {
            get
            {
                int d;
                return int.TryParse(Db.Get(KKeepDays, DefaultKeep.ToString(Inv)), NumberStyles.Integer, Inv, out d) && d >= 1 ? Math.Min(d, 3650) : DefaultKeep;
            }
        }

        static bool IsArchiveName(string file)
        {
            string n = Path.GetFileName(file);
            return n.StartsWith("audit_", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".db", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>كل ملفات الأرشيف (المحلية ومجلد المزامنة، بلا تكرار بالاسم).</summary>
        public static List<string> Files()
        {
            var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in new[] { LocalDir, SyncDir })
            {
                try
                {
                    if (dir == null || !Directory.Exists(dir)) continue;
                    foreach (var f in Directory.GetFiles(dir, "audit_*.db"))
                        if (IsArchiveName(f) && !byName.ContainsKey(Path.GetFileName(f))) byName[Path.GetFileName(f)] = f;
                }
                catch { }
            }
            return byName.Values.OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// عند التشغيل (بعد Db.Init، والجهاز يحمل الملف): مرة في اليوم ينقل الأسطر الأقدم من KeepDays يوماً.
        /// لا يرمي خطأ أبداً؛ أي فشل يُكتب في errors.log ويبقى السجل كما هو. يعيد عدد الأسطر المنقولة.
        /// </summary>
        public static int Run(bool force = false)
        {
            try
            {
                ShareFiles();
                string today = Clock.Today.ToString("yyyy-MM-dd", Inv);
                if (!force && Db.Get(KLast, "") == today) return 0;
                // أيام كاملة: اليوم الحالي و KeepDays-1 قبله تبقى في البرنامج
                string cut = Clock.Today.AddDays(-(KeepDays - 1)).ToString("yyyy-MM-dd", Inv);
                int n = Move(cut);
                Db.Set(KLast, today);
                return n;
            }
            catch (Exception ex) { LogError(ex); return 0; }
        }

        /// <summary>ينقل كل ما قبل التاريخ cut (yyyy-MM-dd) إلى ملف أرشيف جديد. يعيد عدد الأسطر المنقولة.</summary>
        public static int Move(string cut)
        {
            long count, maxId, sumId, sumLen; string minAt, maxAt;
            using (var c = Db.Open())
            using (var cmd = Db.Cmd(c, "SELECT COUNT(*), MAX(Id), TOTAL(Id), TOTAL(length(IFNULL(Changes,''))), MIN(At), MAX(At) FROM AuditLog WHERE At < @p0", new object[] { cut }))
            using (var rd = cmd.ExecuteReader())
            {
                rd.Read();
                count = rd.GetInt64(0);
                if (count == 0) return 0;
                maxId = rd.GetInt64(1); sumId = (long)rd.GetDouble(2); sumLen = (long)rd.GetDouble(3);
                minAt = rd.GetString(4); maxAt = rd.GetString(5);
            }
            // الشرط نفسه في كل خطوة: قبل cut وحتى آخر رقم عُدّ (ما يُضاف أثناء النقل لا يدخل)
            const string Where = "At < @p0 AND Id <= @p1";

            Directory.CreateDirectory(LocalDir);
            string name = "audit_" + minAt.Substring(0, 10) + "_" + maxAt.Substring(0, 10) + "_" + maxId + ".db";
            string final = Path.Combine(LocalDir, name), tmp = final + ".tmp";
            if (File.Exists(final)) throw new IOException("ملف الأرشيف موجود مسبقاً: " + final);
            if (File.Exists(tmp)) File.Delete(tmp);

            // 1) كتابة ملف الأرشيف (shop.db لا يتغيّر في هذه الخطوة)
            using (var a = new SQLiteConnection("Data Source=" + tmp + ";Version=3;"))
            {
                a.Open();
                using (var tx = a.BeginTransaction())
                {
                    Db.ExecTx(a, tx, "CREATE TABLE AuditLog(Id INTEGER PRIMARY KEY, At TEXT, UserId INTEGER, Machine TEXT, Screen TEXT, " +
                                     "OpId TEXT, Op TEXT, Tbl TEXT, RowKey TEXT, Label TEXT, Action TEXT, Changes TEXT)");
                    Db.ExecTx(a, tx, "CREATE TABLE ArchiveInfo(K TEXT PRIMARY KEY, V TEXT)");
                    Db.ExecTx(a, tx, "INSERT INTO ArchiveInfo VALUES('created',@p0),('machine',@p1),('cut',@p2),('rows',@p3)",
                        Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv), Db.Get(Audit.KMachine, Environment.MachineName), cut, count.ToString(Inv));
                    tx.Commit();
                }
                Db.ExecTx(a, null, "ATTACH DATABASE @p0 AS src", Db.DbPath);
                using (var tx = a.BeginTransaction())
                {
                    Db.ExecTx(a, tx, "INSERT INTO main.AuditLog(" + Cols + ") SELECT " + Cols + " FROM src.AuditLog WHERE " + Where, cut, maxId);
                    tx.Commit();
                }
                Db.ExecTx(a, null, "DETACH DATABASE src");
                Db.ExecTx(a, null, "CREATE INDEX ix_audit_at ON AuditLog(At)");
                Db.ExecTx(a, null, "CREATE INDEX ix_audit_row ON AuditLog(Tbl, RowKey)");
                Db.ExecTx(a, null, "CREATE INDEX ix_audit_op ON AuditLog(OpId)");
            }
            SQLiteConnection.ClearAllPools();

            // 2) التحقق من الملف بفتحه من جديد
            using (var a = new SQLiteConnection("Data Source=" + tmp + ";Version=3;Read Only=True;"))
            {
                a.Open();
                using (var cmd = new SQLiteCommand("SELECT COUNT(*), TOTAL(Id), TOTAL(length(IFNULL(Changes,''))), (SELECT quick_check FROM pragma_quick_check) FROM AuditLog", a))
                using (var rd = cmd.ExecuteReader())
                {
                    rd.Read();
                    if (rd.GetInt64(0) != count || (long)rd.GetDouble(1) != sumId || (long)rd.GetDouble(2) != sumLen || rd.GetString(3) != "ok")
                        throw new InvalidDataException("ملف الأرشيف لا يطابق السجل، لم يُحذف شيء: " + tmp);
                }
            }
            SQLiteConnection.ClearAllPools();
            File.Move(tmp, final);
            File.SetAttributes(final, File.GetAttributes(final) | FileAttributes.ReadOnly);

            // 3) حذف الأسطر نفسها من shop.db (مسموح فقط بعلامة الأرشفة داخل المعاملة)
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                Db.ExecTx(c, tx, "INSERT INTO Settings(K,V) VALUES(@p0,'1') ON CONFLICT(K) DO UPDATE SET V='1'", Audit.KArchiving);
                int del = Db.ExecTx(c, tx, "DELETE FROM AuditLog WHERE " + Where, cut, maxId);
                Db.ExecTx(c, tx, "DELETE FROM Settings WHERE K=@p0", Audit.KArchiving);
                if (del != count) { tx.Rollback(); throw new InvalidDataException("عدد المحذوف (" + del + ") لا يطابق المؤرشف (" + count + ")، أُلغي الحذف."); }
                tx.Commit();
            }
            Audit.Event("أرشفة سجل التعديلات", "نُقل " + count + " سطر (من " + minAt.Substring(0, 10) + " إلى " + maxAt.Substring(0, 10) + ") إلى الملف " + name);

            ShareFiles();
            try { Db.Exec("VACUUM"); } catch (Exception ex) { LogError(ex); }   // تصغير الملف فعلاً
            return (int)count;
        }

        /// <summary>ينسخ ملفات الأرشيف الناقصة بين مجلد البرنامج ومجلد المزامنة (بالاتجاهين). الملفات لا تتغيّر بعد كتابتها.</summary>
        static void ShareFiles()
        {
            string sync = SyncDir;
            if (sync == null) return;
            try
            {
                if (!Directory.Exists(Path.GetDirectoryName(sync))) return;   // مجلد المزامنة غير متاح الآن
                Directory.CreateDirectory(sync);
                Directory.CreateDirectory(LocalDir);
                Copy(LocalDir, sync);
                Copy(sync, LocalDir);
            }
            catch (Exception ex) { LogError(ex); }
        }

        static void Copy(string from, string to)
        {
            foreach (var f in Directory.GetFiles(from, "audit_*.db"))
            {
                if (!IsArchiveName(f)) continue;
                string dst = Path.Combine(to, Path.GetFileName(f));
                if (File.Exists(dst)) continue;
                string t = dst + ".tmp";
                File.Copy(f, t, true);
                File.Move(t, dst);
            }
        }

        /// <summary>
        /// يجمع كل ملفات الأرشيف في ملف مؤقت واحد (لشاشة السجل). أي ملف لا يُقرأ يُتخطّى.
        /// يعيد مسار الملف المؤقت (يحذفه المستدعي)، أو null إن لم يوجد أرشيف.
        /// </summary>
        public static string BuildMerged(out int files, out long rows)
        {
            files = 0; rows = 0;
            var list = Files();
            if (list.Count == 0) return null;
            string merged = Path.Combine(Path.GetTempPath(), "shop_audit_all_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".db");
            using (var m = new SQLiteConnection("Data Source=" + merged + ";Version=3;"))
            {
                m.Open();
                Db.ExecTx(m, null, "PRAGMA journal_mode=OFF");
                Db.ExecTx(m, null, "CREATE TABLE AuditLog(Id INTEGER PRIMARY KEY, At TEXT, UserId INTEGER, Machine TEXT, Screen TEXT, " +
                                   "OpId TEXT, Op TEXT, Tbl TEXT, RowKey TEXT, Label TEXT, Action TEXT, Changes TEXT)");
                foreach (var f in list)
                {
                    try
                    {
                        Db.ExecTx(m, null, "ATTACH DATABASE @p0 AS f", f);   // الملف للقراءة فقط، والقراءة لا تكتب فيه
                        try
                        {
                            // الرقم نفسه في ملفين (نسخة أُرشفت مرتين بعد انقطاع) يُحفظ مرة واحدة
                            Db.ExecTx(m, null, "INSERT OR IGNORE INTO main.AuditLog(" + Cols + ") SELECT " + Cols + " FROM f.AuditLog");
                            files++;
                        }
                        finally { Db.ExecTx(m, null, "DETACH DATABASE f"); }
                    }
                    catch (Exception ex) { LogError(ex); }
                }
                Db.ExecTx(m, null, "CREATE INDEX ix_at ON AuditLog(At)");
                Db.ExecTx(m, null, "CREATE INDEX ix_row ON AuditLog(Tbl, RowKey)");
                Db.ExecTx(m, null, "CREATE INDEX ix_op ON AuditLog(OpId)");
                using (var cmd = new SQLiteCommand("SELECT COUNT(*) FROM AuditLog", m))   // أمر غير مُغلق يُبقي الملف مقفلاً
                    rows = Convert.ToInt64(cmd.ExecuteScalar());
            }
            SQLiteConnection.ClearAllPools();
            return merged;
        }

        static void LogError(Exception ex)
        {
            try
            {
                File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "errors.log"),
                    Clock.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [audit archive]\r\n" + ex + "\r\n\r\n");
            }
            catch { }
        }
    }
}
