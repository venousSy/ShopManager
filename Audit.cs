using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.Linq;
using System.Text;

namespace ShopManager
{
    /// <summary>
    /// سجل التعديلات: من عدّل أو حذف ماذا ومتى وعلى أي جهاز ومن أي شاشة.
    ///
    /// يعمل بمشغّلات (triggers) داخل قاعدة البيانات، فيلتقط كل تعديل وحذف أياً كان مصدره
    /// (أي شاشة، شبكة الأصناف، التراجع، أو أداة من خارج البرنامج). المشغّلات تقرأ السياق من جدول Settings:
    ///   session_user     : المستخدم الذي سجّل الدخول (يُمسح عند إغلاق البرنامج: ما يُعدَّل بعدها = "خارج البرنامج")
    ///   session_machine  : اسم الجهاز
    ///   audit_screen     : عنوان النافذة النشطة
    ///   audit_op/opid    : العملية الجارية (مثل "إلغاء فاتورة بيع 12") ورقمها، تجمع كل أسطر السجل الناتجة عنها
    ///   audit_auto_stock : أثناء البيع والشراء والمرتجعات: تغيّر المخزون نتيجة طبيعية للفاتورة فلا يُسجَّل
    ///
    /// الإضافات لا تُنسخ في السجل: كل صف يحمل "أضافه" (UserId). التعديل يحفظ الأعمدة التي تغيّرت فقط
    /// {"عمود":[قبل,بعد]}، والحذف يحفظ الصف كاملاً. السجل لا يُعدَّل ولا يُحذف (مشغّل يمنع ذلك).
    /// </summary>
    public static class Audit
    {
        public const string KUser = "session_user", KMachine = "session_machine", KScreen = "audit_screen",
            KOp = "audit_op", KOpId = "audit_opid", KAutoStock = "audit_auto_stock", KBulk = "audit_bulk",
            KDocLines = "audit_doc_lines", KArchiving = "audit_archiving";

        /// <summary>أسطر الفواتير: عند تعديل الفاتورة تُحذف وتُكتب من جديد، والفرق المقروء يُكتب بسطر «تعديل فاتورة» (DiffLines)،
        /// فلا يُنسخ كل سطر محذوف في السجل (انظر DeleteDocLines). حذف الفاتورة كلها (الإلغاء) يبقى مسجّلاً سطراً سطراً.</summary>
        static readonly HashSet<string> DocLineTables = new HashSet<string> { "SaleItems", "PurchaseItems" };

        /// <summary>
        /// أعمدة قد تتغيّر جماعياً (إعادة التسعير بعد تغيير سعر الصرف...). أثناء Bulk لا يُسجَّل تغيّرها صفاً صفاً
        /// ولا تغيّر "آخر تعديل"، بل يُكتب سطر واحد مختصر للعملية كلها.
        /// </summary>
        static readonly HashSet<string> BulkCols = new HashSet<string> { "Products.SellPrice", "SaleItems.UnitCost", "SaleReturnItems.UnitCost", "Products.Stock" };

        /// <summary>الجداول المراقبة، وتعبير اسم مقروء لكل صف ({R} = OLD أو NEW) ليبقى السجل مفهوماً حتى لو حُذف الأصل أو غُيّر اسمه.</summary>
        static readonly Dictionary<string, string> Tables = new Dictionary<string, string>
        {
            { "Products", "{R}.Name" },
            { "Customers", "{R}.Name" },
            { "Suppliers", "{R}.Name" },
            { "ProductGroups", "{R}.Name" },
            { "Users", "{R}.Name" },
            { "Sales", "(SELECT Name FROM Customers WHERE Id={R}.CustomerId)" },
            { "SaleItems", "{R}.Name" },
            { "Purchases", "(SELECT Name FROM Suppliers WHERE Id={R}.SupplierId)" },
            { "PurchaseItems", "(SELECT Name FROM Products WHERE Id={R}.ProductId)" },
            { "SaleReturns", "(SELECT Name FROM Customers WHERE Id={R}.CustomerId)" },
            { "SaleReturnItems", "{R}.Name" },
            { "PurchaseReturns", "(SELECT Name FROM Suppliers WHERE Id={R}.SupplierId)" },
            { "PurchaseReturnItems", "(SELECT Name FROM Products WHERE Id={R}.ProductId)" },
            { "Payments", "CASE {R}.PartyType WHEN 'C' THEN (SELECT Name FROM Customers WHERE Id={R}.PartyId) ELSE (SELECT Name FROM Suppliers WHERE Id={R}.PartyId) END" },
            { "Expenses", "{R}.Description" },
            { "CustomerLedger", "(SELECT Name FROM Customers WHERE Id={R}.CustomerId)" },
            { "PackBarcodes", "(SELECT Name FROM Products WHERE Id={R}.ProductId)" },
            { "ProductAliases", "{R}.Alias" },
            { "Shifts", "{R}.Machine" },
            { "Offers", "IFNULL(NULLIF({R}.Title,''),'عرض ' || {R}.Id)" },
            { "OfferDays", "IFNULL((SELECT NULLIF(Title,'') FROM Offers WHERE Id={R}.OfferId),'عرض ' || {R}.OfferId) || ' ‎' || {R}.Day" },
            { "OfferItems", "(SELECT Name FROM Products WHERE Id={R}.ProductId)" },
            // أسطر الجرد لا تُراقب (تتغيّر مع كل مسح)؛ الجلسة تُراقب، وتثبيتها سطر جماعي واحد على المخزون
            { "StockCounts", "IFNULL(NULLIF({R}.Title,''),'جرد ' || {R}.Id)" },
            { "CapitalSnapshots", "'لقطة رأس المال ' || {R}.Id" },
            { "Partners", "{R}.Name" },
            { "PartnerMoves", "(SELECT Name FROM Partners WHERE Id={R}.PartnerId)" },
            { "RecurringExpenses", "{R}.Description" },
            { "StockLosses", "{R}.Name" },
            { "FixedAssets", "{R}.Name" },
            { "Closings", "'إقفال ' || {R}.Label" },
            { "ValueGroups", "{R}.Name" },
            { "ValueGroupItems", "(SELECT Name FROM Products WHERE Id={R}.ProductId)" },
            { "ValueCounts", "(SELECT Name FROM ValueGroups WHERE Id={R}.ValueGroupId)" },
            { "CashDays", "'عدّ الصندوق ' || substr({R}.At,1,16)" },
            { "SafeMoves", "'حركة الخزنة ' || {R}.Id" },
        };

        /// <summary>جداول يُضاف لها عمود "أضافه" (UserId). الفواتير والدفعات والمصاريف والورديات أُضيف لها سابقاً في Db.Init.</summary>
        static readonly string[] CreatorTables = { "Products", "Customers", "Suppliers", "ProductGroups", "CustomerLedger", "PackBarcodes", "ProductAliases", "Users", "Offers" };

        /// <summary>جداول لها "آخر تعديل: من ومتى" (EditedBy, EditedAt).</summary>
        static readonly string[] EditedTables = { "Products", "Customers", "Suppliers", "Sales", "Purchases", "Payments", "Expenses" };

        /// <summary>أعمدة لا تُعدّ تعديلاً لـ"آخر تعديل" (تتغيّر آلياً).</summary>
        static readonly Dictionary<string, string[]> NotAnEdit = new Dictionary<string, string[]>
        {
            { "Customers", new[] { "Frozen", "FrozenDate" } },   // التجميد التلقائي للديون القديمة
        };

        /// <summary>أعمدة سرية: يُسجَّل أنها تغيّرت دون قيمتها.</summary>
        static readonly Dictionary<string, string[]> Masked = new Dictionary<string, string[]>
        {
            { "Users", new[] { "PinHash", "PinSalt" } },
        };

        /// <summary>مفاتيح الإعدادات التي لا تُسجَّل (حالة داخلية تتغيّر باستمرار).</summary>
        const string SettingsKeep =
            "{K} NOT LIKE 'session\\_%' ESCAPE '\\' AND {K} NOT LIKE 'audit\\_%' ESCAPE '\\' AND {K} NOT LIKE 'products\\_hidden\\_cols\\_%' ESCAPE '\\' " +
            "AND {K} NOT LIKE 'tz\\_fix%' ESCAPE '\\' AND {K} NOT IN ('group_sync_off','daily_bal_last')";

        static string Setting(string k) { return "(SELECT V FROM Settings WHERE K='" + k + "')"; }
        static string UserExpr { get { return "(SELECT CAST(V AS INTEGER) FROM Settings WHERE K='" + KUser + "')"; } }
        const string NowExpr = "datetime('now','" + Clock.SqlOffset + "')";
        static readonly string AutoStockOff = "NOT EXISTS (SELECT 1 FROM Settings WHERE K='" + KAutoStock + "')";

        // ---------------- إنشاء الجدول والمشغّلات ----------------
        /// <summary>يُستدعى في آخر Db.Init (بعد كل الترحيلات): يعيد بناء المشغّلات من أعمدة الجداول الحالية.</summary>
        public static void Install()
        {
            Db.Exec("CREATE TABLE IF NOT EXISTS AuditLog(Id INTEGER PRIMARY KEY AUTOINCREMENT, At TEXT, UserId INTEGER, Machine TEXT, Screen TEXT, " +
                    "OpId TEXT, Op TEXT, Tbl TEXT, RowKey TEXT, Label TEXT, Action TEXT, Changes TEXT)");
            // Action: U تعديل، D حذف، I إضافة (إعدادات)، E حدث، B تعديل جماعي (سطر واحد لعدة صفوف، انظر Bulk)
            Db.Exec("CREATE INDEX IF NOT EXISTS ix_audit_at ON AuditLog(At)");
            Db.Exec("CREATE INDEX IF NOT EXISTS ix_audit_row ON AuditLog(Tbl, RowKey)");
            Db.Exec("CREATE INDEX IF NOT EXISTS ix_audit_user ON AuditLog(UserId)");
            Db.Exec("CREATE INDEX IF NOT EXISTS ix_audit_op ON AuditLog(OpId)");
            Db.Exec("CREATE TRIGGER IF NOT EXISTS tr_auditlog_noupdate BEFORE UPDATE ON AuditLog BEGIN SELECT RAISE(ABORT,'سجل التعديلات لا يمكن تعديله'); END");
            // الحذف ممنوع إلا للأرشفة (AuditArchive): تنقل الأسطر القديمة لملف أرشيف وتتحقق منه ثم تحذفها بعلامة audit_archiving في نفس المعاملة
            Db.Exec("DROP TRIGGER IF EXISTS tr_auditlog_nodelete");
            Db.Exec("CREATE TRIGGER IF NOT EXISTS tr_auditlog_nodelete2 BEFORE DELETE ON AuditLog WHEN NOT EXISTS (SELECT 1 FROM Settings WHERE K='" + KArchiving + "') " +
                    "BEGIN SELECT RAISE(ABORT,'سجل التعديلات لا يمكن حذفه'); END");

            foreach (var t in CreatorTables)
            {
                if (!Exists(t)) continue;
                AddColumn(t, "UserId", "INTEGER");
                Db.Exec("CREATE TRIGGER IF NOT EXISTS tr_" + t + "_user AFTER INSERT ON " + t + " WHEN NEW.UserId IS NULL BEGIN " +
                        "UPDATE " + t + " SET UserId=" + UserExpr + " WHERE rowid=NEW.rowid; END");
            }
            foreach (var t in EditedTables)
            {
                if (!Exists(t)) continue;
                AddColumn(t, "EditedBy", "INTEGER");
                AddColumn(t, "EditedAt", "TEXT");
            }

            // المشغّلات تُبنى من أعمدة الجدول الحالية، فتُحذف وتُعاد في كل تشغيل (عمود جديد يدخل السجل تلقائياً)
            using (var c = Db.Open())
            using (var tx = c.BeginTransaction())
            {
                var old = new List<string>();
                using (var cmd = Db.Cmd(c, "SELECT name FROM sqlite_master WHERE type='trigger' AND (name LIKE 'tr\\_audit\\_%' ESCAPE '\\' OR name LIKE 'tr\\_edited\\_%' ESCAPE '\\')", new object[0], tx))
                using (var rd = cmd.ExecuteReader())
                    while (rd.Read()) old.Add(rd.GetString(0));
                foreach (var n in old) Db.ExecTx(c, tx, "DROP TRIGGER IF EXISTS " + n);

                foreach (var kv in Tables)
                {
                    if (!Exists(kv.Key, c, tx)) continue;
                    var cols = Columns(kv.Key, c, tx);
                    foreach (var sql in TableTriggers(kv.Key, kv.Value, cols)) Db.ExecTx(c, tx, sql);
                }
                foreach (var sql in SettingsTriggers()) Db.ExecTx(c, tx, sql);
                tx.Commit();
            }
        }

        static string Ctx(string tbl, string keyExpr, string labelExpr, string action, string changes)
        {
            return "INSERT INTO AuditLog(At,UserId,Machine,Screen,OpId,Op,Tbl,RowKey,Label,Action,Changes) VALUES(" +
                   NowExpr + "," + UserExpr + "," + Setting(KMachine) + "," + Setting(KScreen) + "," + Setting(KOpId) + "," + Setting(KOp) + ",'" +
                   tbl + "'," + keyExpr + "," + labelExpr + ",'" + action + "'," + changes + ");";
        }

        /// <summary>شرط "تغيّر هذا العمود" (المخزون في الأصناف يُستثنى أثناء البيع والشراء).</summary>
        static string Changed(string table, string col)
        {
            string c = "OLD.\"" + col + "\" IS NOT NEW.\"" + col + "\"";
            if (table == "Products" && col == "Stock") c = "(" + c + " AND " + AutoStockOff + ")";
            // تعديل جماعي جارٍ على هذا العمود: له سطر واحد (Bulk)، ولا يُعدّ "آخر تعديل" للصف
            if (BulkCols.Contains(table + "." + col))
                c = "(" + c + " AND NOT EXISTS (SELECT 1 FROM Settings WHERE K='" + KBulk + "' AND instr(V,'|" + table + "." + col + "|')>0))";
            // تعبئة "أضافه" بعد الإضافة مباشرة (مشغّل tr_X_user) ليست تعديلاً؛ تغييره بعد ذلك يُسجَّل
            if (col == "UserId") c = "(" + c + " AND OLD.\"UserId\" IS NOT NULL)";
            return c;
        }

        static IEnumerable<string> TableTriggers(string t, string label, List<string> cols)
        {
            string key = t == "PackBarcodes" ? "Barcode" : "Id";
            if (!cols.Contains(key)) yield break;
            string[] mask;
            Masked.TryGetValue(t, out mask);
            mask = mask ?? new string[0];
            string Lbl(string r) => label.Replace("{R}", r);

            // التعديل: الأعمدة التي تغيّرت فقط {"عمود":[قبل,بعد]}. json_patch مع '{}' يحذف المفاتيح التي قيمتها null (الأعمدة التي لم تتغيّر).
            // StockSetAt يتغيّر مع المخزون المكتوب باليد فقط، وذاك مسجّل
            var watched = cols.Where(x => x != "EditedBy" && x != "EditedAt" && x != "StockSetAt").ToList();
            var pairs = new List<string>();
            foreach (var col in watched)
            {
                string val = mask.Contains(col) ? "json_array('***','*** (تغيّر)')" : "json_array(OLD.\"" + col + "\",NEW.\"" + col + "\")";
                pairs.Add("'" + col + "',CASE WHEN " + Changed(t, col) + " THEN " + val + " END");
            }
            string any = string.Join(" OR ", watched.Select(x => Changed(t, x)));
            yield return "CREATE TRIGGER tr_audit_u_" + t + " AFTER UPDATE ON " + t + " WHEN " + any + " BEGIN " +
                         Ctx(t, "NEW.\"" + key + "\"", Lbl("NEW"), "U", "json_patch('{}',json_object(" + string.Join(",", pairs) + "))") + " END";

            // الحذف: الصف كاملاً
            var all = cols.Select(col => "'" + col + "'," + (mask.Contains(col) ? "CASE WHEN OLD.\"" + col + "\" IS NULL THEN NULL ELSE '***' END" : "OLD.\"" + col + "\""));
            string docWhen = DocLineTables.Contains(t) ? " WHEN NOT EXISTS (SELECT 1 FROM Settings WHERE K='" + KDocLines + "' AND V='" + t + "')" : "";
            yield return "CREATE TRIGGER tr_audit_d_" + t + " AFTER DELETE ON " + t + docWhen + " BEGIN " +
                         Ctx(t, "OLD.\"" + key + "\"", Lbl("OLD"), "D", "json_object(" + string.Join(",", all) + ")") + " END";

            // آخر تعديل: من ومتى
            if (EditedTables.Contains(t) && cols.Contains("EditedBy"))
            {
                string[] skip;
                NotAnEdit.TryGetValue(t, out skip);
                skip = skip ?? new string[0];
                var real = watched.Where(x => x != "UserId" && !skip.Contains(x)).Select(x => Changed(t, x));
                yield return "CREATE TRIGGER tr_edited_" + t + " AFTER UPDATE ON " + t + " WHEN " + string.Join(" OR ", real) + " BEGIN " +
                             "UPDATE " + t + " SET EditedBy=" + UserExpr + ", EditedAt=" + NowExpr + " WHERE rowid=NEW.rowid; END";
            }
        }

        /// <summary>
        /// الإعدادات (مثل سعر الصرف وحد الدين). Db.Set يكتب بـ UPSERT فيصل التعديل كـ UPDATE بقيمته القديمة.
        /// (INSERT OR REPLACE لا يُطلق مشغّل الحذف، فلا تُعرف القيمة القديمة؛ يُسجَّل كإضافة بالقيمة الجديدة.)
        /// </summary>
        static IEnumerable<string> SettingsTriggers()
        {
            string keepNew = SettingsKeep.Replace("{K}", "NEW.K"), keepOld = SettingsKeep.Replace("{K}", "OLD.K");
            yield return "CREATE TRIGGER tr_audit_i_Settings AFTER INSERT ON Settings WHEN " + keepNew + " BEGIN " +
                         Ctx("Settings", "NEW.K", "NEW.K", "I", "json_object('V',json_array(NULL,NEW.V))") + " END";
            yield return "CREATE TRIGGER tr_audit_u_Settings AFTER UPDATE ON Settings WHEN " + keepNew + " AND OLD.V IS NOT NEW.V BEGIN " +
                         Ctx("Settings", "NEW.K", "NEW.K", "U", "json_object('V',json_array(OLD.V,NEW.V))") + " END";
            yield return "CREATE TRIGGER tr_audit_d_Settings AFTER DELETE ON Settings WHEN " + keepOld + " BEGIN " +
                         Ctx("Settings", "OLD.K", "OLD.K", "D", "json_object('V',OLD.V)") + " END";
        }

        static bool Exists(string table, SQLiteConnection c = null, SQLiteTransaction tx = null)
        {
            const string q = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=@p0";
            return (c == null ? Db.Scalar(q, table) : Db.ScalarTx(c, tx, q, table)) != null;
        }

        static List<string> Columns(string table, SQLiteConnection c, SQLiteTransaction tx)
        {
            var l = new List<string>();
            using (var cmd = Db.Cmd(c, "PRAGMA table_info(" + table + ")", new object[0], tx))
            using (var rd = cmd.ExecuteReader())
                while (rd.Read()) l.Add(Convert.ToString(rd["name"]));
            return l;
        }

        static void AddColumn(string table, string col, string type)
        {
            foreach (DataRow r in Db.Query("PRAGMA table_info(" + table + ")").Rows)
                if (Convert.ToString(r["name"]) == col) return;
            Db.Exec("ALTER TABLE " + table + " ADD COLUMN " + col + " " + type);
        }

        // ---------------- الجلسة ----------------
        static void Put(string k, string v)
        {
            Db.Exec("INSERT INTO Settings(K,V) VALUES(@p0,@p1) ON CONFLICT(K) DO UPDATE SET V=excluded.V", k, v);
        }

        static void PutTx(SQLiteConnection c, SQLiteTransaction tx, string k, string v)
        {
            Db.ExecTx(c, tx, "INSERT INTO Settings(K,V) VALUES(@p0,@p1) ON CONFLICT(K) DO UPDATE SET V=excluded.V", k, v);
        }

        /// <summary>عند تشغيل البرنامج (بعد استلام الملف إن وُجدت مزامنة): لا مستخدم بعد، وبقايا جلسة سابقة انقطعت تُمسح.</summary>
        public static void StartSession(string machine)
        {
            try
            {
                Db.Exec("DELETE FROM Settings WHERE K IN ('" + KUser + "','" + KScreen + "','" + KOp + "','" + KOpId + "','" + KAutoStock + "','" + KBulk + "','" + KDocLines + "','" + KArchiving + "')");
                Put(KMachine, string.IsNullOrWhiteSpace(machine) ? Environment.MachineName : machine);
                lastScreen = null;
            }
            catch { }
        }

        /// <summary>عند إغلاق البرنامج: أي تعديل على الملف بعد الإغلاق يُسجَّل "خارج البرنامج".</summary>
        public static void EndSession()
        {
            try { Db.Exec("DELETE FROM Settings WHERE K IN ('" + KUser + "','" + KMachine + "','" + KScreen + "','" + KOp + "','" + KOpId + "','" + KAutoStock + "','" + KBulk + "','" + KDocLines + "','" + KArchiving + "')"); }
            catch { }
        }

        static string lastScreen;

        /// <summary>يُستدعى عند تنشيط أي نافذة (من UI.Rtl): يُكتب فقط إن تغيّر العنوان.</summary>
        public static void Screen(string title)
        {
            title = (title ?? "").Trim();
            if (title == "" || title == lastScreen) return;
            try { Put(KScreen, title); lastScreen = title; }
            catch { }   // لا يجوز أن يعطّل تسجيلُ الشاشة العمل
        }

        static string NewOpId() { return Guid.NewGuid().ToString("N").Substring(0, 12); }

        // ---------------- الأحداث (Action = 'E') ----------------
        // ما لا يغيّر سطراً في الجداول، أو تغييره غير مقروء وحده: الدخول، الطباعة، واتساب، التصدير، الورديات،
        // ملخص تعديل الفاتورة، الموافقات. Op = اسم الحدث، Changes = {"msg": "..."}. داخل عملية يأخذ رقمها فيُعرض معها.

        static string EventSql
        {
            get
            {
                return "INSERT INTO AuditLog(At,UserId,Machine,Screen,OpId,Op,Tbl,RowKey,Label,Action,Changes) VALUES(" +
                       NowExpr + "," + UserExpr + "," + Setting(KMachine) + "," + Setting(KScreen) + ",IFNULL(" + Setting(KOpId) + ",@p0),@p1,@p2,@p3,@p4,'E',json_object('msg',@p5))";
            }
        }

        static object[] EventArgs(string op, string msg, string tbl, object key, string label)
        {
            return new object[] { NewOpId(), op, tbl ?? "App", key == null ? null : Convert.ToString(key, System.Globalization.CultureInfo.InvariantCulture), label, msg ?? "" };
        }

        /// <summary>حدث مستقل. لا يرمي خطأ أبداً: فشل التسجيل لا يجوز أن يوقف العمل.</summary>
        public static void Event(string op, string msg, string tbl = "App", object key = null, string label = null)
        {
            try { Db.Exec(EventSql, EventArgs(op, msg, tbl, key, label)); }
            catch (Exception ex) { LogError(ex); }
        }

        /// <summary>حدث داخل معاملة: يُحفظ معها أو يُلغى معها.</summary>
        public static void EventTx(SQLiteConnection c, SQLiteTransaction tx, string op, string msg, string tbl = "App", object key = null, string label = null)
        {
            try { Db.ExecTx(c, tx, EventSql, EventArgs(op, msg, tbl, key, label)); }
            catch (Exception ex) { LogError(ex); }
        }

        /// <summary>يسجّل الطباعة على الورق فقط (لا المعاينة)، ويشمل زر الطباعة داخل نافذة المعاينة.</summary>
        public static void WhenPrinted(System.Drawing.Printing.PrintDocument doc, string op, string msg, string tbl = "App", object key = null, string label = null)
        {
            doc.EndPrint += (s, e) =>
            {
                if (e.PrintAction == System.Drawing.Printing.PrintAction.PrintToPrinter && !e.Cancel)
                    Event(op, msg + " — على الطابعة: " + doc.PrinterSettings.PrinterName, tbl, key, label);
            };
        }

        internal static void LogError(Exception ex, string what = "audit event")
        {
            try
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "errors.log"),
                    Clock.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + what + "]\r\n" + ex + "\r\n\r\n");
            }
            catch { }
        }

        // ---------------- أعمدة "أضافه" و"آخر تعديل" في الشاشات ----------------
        /// <summary>
        /// يضيف لجدول العرض عمودين للعرض فقط: من أضاف الصف، ومن عدّله آخر مرة ومتى (إن كان للجدول ذلك).
        /// لا يمسّ حالة الصفوف إن لم تتغيّر القيمة؛ الجداول المربوطة بالحفظ تستدعي AcceptChanges بعده.
        /// </summary>
        public static void FillWho(DataTable t, string table, string idCol, string addedCol, string editedCol)
        {
            bool edited = editedCol != null && EditedTables.Contains(table);
            if (!t.Columns.Contains(addedCol)) t.Columns.Add(addedCol, typeof(string));
            if (edited && !t.Columns.Contains(editedCol)) t.Columns.Add(editedCol, typeof(string));
            var map = new Dictionary<long, string[]>();
            try
            {
                foreach (DataRow r in Db.Query("SELECT x.Id + 0 AS K, IFNULL(a.Name,'') AS A" +
                                               (edited ? ", IFNULL(e.Name,'') AS E, IFNULL(substr(x.EditedAt,1,16),'') AS EA" : "") +
                                               " FROM " + table + " x LEFT JOIN Users a ON a.Id=x.UserId" + (edited ? " LEFT JOIN Users e ON e.Id=x.EditedBy" : "")).Rows)
                    map[Convert.ToInt64(r["K"])] = new[] { Convert.ToString(r["A"]), edited ? (Convert.ToString(r["E"]) + " " + Convert.ToString(r["EA"])).Trim() : "" };
            }
            catch (Exception ex) { LogError(ex); return; }
            foreach (DataRow r in t.Rows)
            {
                if (r.RowState == DataRowState.Deleted || r.RowState == DataRowState.Detached) continue;
                object idv = r[idCol];
                if (idv == null || idv is DBNull) continue;
                string[] v;
                if (!map.TryGetValue(Convert.ToInt64(idv), out v)) v = new[] { "", "" };
                if (!Equals(r[addedCol] is DBNull ? "" : r[addedCol], v[0])) r[addedCol] = v[0];
                if (edited && !Equals(r[editedCol] is DBNull ? "" : r[editedCol], v[1])) r[editedCol] = v[1];
            }
        }

        // ---------------- صياغة الملخصات ----------------
        static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;
        public static string Q(double v) { return v.ToString("0.##", Inv); }
        public static string M(double v) { return v.ToString("#,0.##", Inv); }

        /// <summary>سطر فاتورة للمقارنة: المفتاح يجمع أسطر الصنف نفسه (والهدية منفصلة).</summary>
        public sealed class DocLine { public string Key, Name; public double Qty, Price; }

        /// <summary>الفرق بين أسطر فاتورة قبل التعديل وبعده، بصياغة مقروءة. فارغ إن لم يتغيّر شيء.</summary>
        public static List<string> DiffLines(IEnumerable<DocLine> before, IEnumerable<DocLine> after)
        {
            Func<IEnumerable<DocLine>, Dictionary<string, DocLine>> group = ls =>
            {
                var d = new Dictionary<string, DocLine>();
                foreach (var l in ls)
                {
                    DocLine x;
                    if (d.TryGetValue(l.Key, out x)) { x.Qty += l.Qty; x.Price = l.Price; }
                    else d[l.Key] = new DocLine { Key = l.Key, Name = l.Name, Qty = l.Qty, Price = l.Price };
                }
                return d;
            };
            var b = group(before); var a = group(after);
            var outp = new List<string>();
            foreach (var kv in a)
                if (!b.ContainsKey(kv.Key))
                    outp.Add("أُضيف: " + kv.Value.Name + " × " + Q(kv.Value.Qty) + " بسعر " + M(kv.Value.Price));
            foreach (var kv in b)
            {
                DocLine n;
                if (!a.TryGetValue(kv.Key, out n)) { outp.Add("حُذف: " + kv.Value.Name + " × " + Q(kv.Value.Qty) + " بسعر " + M(kv.Value.Price)); continue; }
                var parts = new List<string>();
                if (Math.Abs(kv.Value.Qty - n.Qty) > 1e-9) parts.Add("الكمية " + Q(kv.Value.Qty) + " ← " + Q(n.Qty));
                if (Math.Abs(kv.Value.Price - n.Price) > 1e-6) parts.Add("السعر " + M(kv.Value.Price) + " ← " + M(n.Price));
                if (parts.Count > 0) outp.Add(kv.Value.Name + ": " + string.Join("، ", parts));
            }
            return outp;
        }

        /// <summary>يضيف "العنوان: قبل ← بعد" إن اختلفت القيمتان.</summary>
        public static void DiffField(List<string> outp, string title, string before, string after)
        {
            before = before ?? ""; after = after ?? "";
            if (before != after) outp.Add(title + ": " + (before == "" ? "—" : before) + " ← " + (after == "" ? "—" : after));
        }

        public static void DiffMoney(List<string> outp, string title, double before, double after)
        {
            if (Math.Abs(before - after) > 1e-6) outp.Add(title + ": " + M(before) + " ← " + M(after));
        }

        // ---------------- العمليات ----------------
        /// <summary>
        /// عملية خارج معاملة (كل أمر بإتصاله): using (Audit.Scope("...")) { ... }.
        /// داخل عملية أخرى لا يغيّر اسمها (التراجع عن إلغاء فاتورة يبقى "تراجع: ...").
        /// </summary>
        public static IDisposable Scope(string op)
        {
            bool own = false;
            try
            {
                if (Db.Scalar("SELECT 1 FROM Settings WHERE K='" + KOpId + "'") == null)
                {
                    Put(KOpId, NewOpId());
                    Put(KOp, op);
                    own = true;
                }
            }
            catch { }
            return new Closer(() =>
            {
                if (!own) return;
                try { Db.Exec("DELETE FROM Settings WHERE K IN ('" + KOp + "','" + KOpId + "')"); } catch { }
            });
        }

        sealed class Closer : IDisposable
        {
            Action a;
            public Closer(Action a) { this.a = a; }
            public void Dispose() { var x = a; a = null; x?.Invoke(); }
        }

        /// <summary>
        /// عملية داخل معاملة: تُكتب علاماتها في نفس المعاملة (إن فشلت وأُلغيت تختفي معها).
        /// autoStock: تغيّر المخزون فيها نتيجة الفاتورة فلا يُسجَّل.
        /// الاستخدام: var tag = Audit.Tag(c, tx, "...", true); ...; tag.Close(); tx.Commit();
        /// </summary>
        public static TxTag Tag(SQLiteConnection c, SQLiteTransaction tx, string op, bool autoStock)
        {
            var t = new TxTag(c, tx);
            if (Db.ScalarTx(c, tx, "SELECT 1 FROM Settings WHERE K='" + KOpId + "'") == null)
            {
                PutTx(c, tx, KOpId, NewOpId());
                PutTx(c, tx, KOp, op);
                t.ownOp = true;
            }
            if (autoStock && Db.ScalarTx(c, tx, "SELECT 1 FROM Settings WHERE K='" + KAutoStock + "'") == null)
            {
                PutTx(c, tx, KAutoStock, "1");
                t.ownStock = true;
            }
            return t;
        }

        public sealed class TxTag
        {
            readonly SQLiteConnection c;
            readonly SQLiteTransaction tx;
            internal bool ownOp, ownStock;
            internal TxTag(SQLiteConnection c, SQLiteTransaction tx) { this.c = c; this.tx = tx; }

            /// <summary>اسم أدق بعد معرفة الرقم (مثل رقم الفاتورة الجديدة). لا يغيّر اسم عملية خارجية.</summary>
            public void Rename(string op)
            {
                if (ownOp) PutTx(c, tx, KOp, op);
            }

            /// <summary>قبل tx.Commit(): تُزال العلامات التي وضعتها هذه العملية فقط.</summary>
            public void Close()
            {
                if (ownStock) Db.ExecTx(c, tx, "DELETE FROM Settings WHERE K='" + KAutoStock + "'");
                if (ownOp) Db.ExecTx(c, tx, "DELETE FROM Settings WHERE K IN ('" + KOp + "','" + KOpId + "')");
                ownOp = ownStock = false;
            }
        }

        /// <summary>
        /// يحذف أسطر فاتورة قبل إعادة كتابتها عند التعديل دون نسخ كل سطر في السجل؛ المستدعي يكتب سطر «تعديل فاتورة» بالفرق.
        /// العلامة داخل المعاملة: إن فشل الحفظ وأُلغيت المعاملة تختفي معها.
        /// </summary>
        public static int DeleteDocLines(SQLiteConnection c, SQLiteTransaction tx, string table, string fkCol, long docId)
        {
            if (!DocLineTables.Contains(table)) throw new ArgumentException(table);
            PutTx(c, tx, KDocLines, table);
            int n = Db.ExecTx(c, tx, "DELETE FROM " + table + " WHERE " + fkCol + "=@p0", docId);
            Db.ExecTx(c, tx, "DELETE FROM Settings WHERE K='" + KDocLines + "'");
            return n;
        }

        // ---------------- التعديل الجماعي (Action = 'B') ----------------
        /// <summary>
        /// تعديل عمود واحد في صفوف كثيرة بسطر سجل واحد بدل سطر لكل صف:
        ///   var b = Audit.Bulk.Begin(c, tx, "...", "Products", "SellPrice");  ...UPDATE...;  int n = b.End(extra);  tx.Commit();
        /// Begin يأخذ لقطة للعمود (جدول مؤقت على نفس الاتصال) ويضع علامة audit_bulk في نفس المعاملة،
        /// فإن فشلت العملية وأُلغيت المعاملة تختفي العلامة معها ولا يبقى السجل مطفأً.
        /// End يقارن بعد التعديل (فيشمل ما غيّرته مشغّلات أخرى كمزامنة سعر التفريعات) ويكتب:
        ///   {"col":"SellPrice", ...extra, "n":عدد الصفوف, "p":[[Id,قبل,بعد],...]}   ولا يكتب شيئاً إن لم يتغيّر صف.
        /// العمود يجب أن يكون في BulkCols، وإلا سُجّل صفاً صفاً أيضاً.
        /// </summary>
        public sealed class Bulk
        {
            const string Snap = "temp.audit_bulk_snap";
            readonly SQLiteConnection c;
            readonly SQLiteTransaction tx;
            readonly string table, col;
            TxTag tag;
            bool done;

            Bulk(SQLiteConnection c, SQLiteTransaction tx, string table, string col) { this.c = c; this.tx = tx; this.table = table; this.col = col; }

            public static Bulk Begin(SQLiteConnection c, SQLiteTransaction tx, string op, string table, string col)
            {
                var b = new Bulk(c, tx, table, col);
                b.tag = Tag(c, tx, op, false);
                Db.ExecTx(c, tx, "DROP TABLE IF EXISTS " + Snap);
                Db.ExecTx(c, tx, "CREATE TEMP TABLE audit_bulk_snap AS SELECT Id + 0 AS K, \"" + col + "\" AS V FROM " + table);
                PutTx(c, tx, KBulk, "|" + table + "." + col + "|");
                return b;
            }

            /// <summary>يكتب السطر المختصر ويزيل العلامة واللقطة. extra: كائن JSON يُضاف للسطر (مثل {"rate":[160,159]}) أو null. يعيد عدد الصفوف المتغيّرة.</summary>
            public int End(string extra = null)
            {
                if (done) return 0;
                done = true;
                string diff = " FROM " + Snap + " s JOIN " + table + " t ON t.Id = s.K WHERE s.V IS NOT t.\"" + col + "\"";
                int n = Convert.ToInt32(Db.ScalarTx(c, tx, "SELECT COUNT(*)" + diff));
                if (n > 0)
                {
                    string body = "json_object('col','" + col + "','n'," + n + ",'p',(SELECT json_group_array(json_array(K,V,N)) FROM " +
                                  "(SELECT s.K AS K, s.V AS V, t.\"" + col + "\" AS N" + diff + " ORDER BY s.K)))";
                    // extra أولاً ثم الأساسي: json_patch يضيف المفاتيح الجديدة في آخر الكائن، فيبقى col/n/p في الآخر
                    string changes = "json_patch(json(@p0)," + body + ")";
                    Db.ExecTx(c, tx, "INSERT INTO AuditLog(At,UserId,Machine,Screen,OpId,Op,Tbl,RowKey,Label,Action,Changes) VALUES(" +
                                     NowExpr + "," + UserExpr + "," + Setting(KMachine) + "," + Setting(KScreen) + "," + Setting(KOpId) + "," + Setting(KOp) +
                                     ",'" + table + "',NULL,NULL,'B'," + changes + ")", string.IsNullOrEmpty(extra) ? "{}" : extra);
                }
                Db.ExecTx(c, tx, "DELETE FROM Settings WHERE K='" + KBulk + "'");
                Db.ExecTx(c, tx, "DROP TABLE IF EXISTS " + Snap);
                tag.Close();
                return n;
            }
        }
    }
}
