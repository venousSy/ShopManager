using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Text;

namespace ShopManager
{
    /// <summary>الوصول لقاعدة البيانات (SQLite): ملف shop.db بجانب البرنامج.</summary>
    public static class Db
    {
        public static readonly string DbPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "shop.db");

        public static SQLiteConnection Open()
        {
            var c = new SQLiteConnection("Data Source=" + DbPath + ";Version=3;");
            c.Open();
            if (Session.ReadOnly) c.Authorize += DenyWrites;
            return c;
        }

        /// <summary>
        /// مستخدم "مشاهدة فقط": تُرفض كل كتابة عدا الإعدادات (سياق الجلسة، آخر إرسال يومي) وسجل التعديلات (دخول، خروج، طباعة).
        /// قائمة مسموح لا قائمة ممنوع: أي جدول جديد مقفل تلقائياً.
        /// </summary>
        static void DenyWrites(object sender, AuthorizerEventArgs e)
        {
            switch (e.ActionCode)
            {
                case SQLiteAuthorizerActionCode.Insert:
                case SQLiteAuthorizerActionCode.Update:
                case SQLiteAuthorizerActionCode.Delete:
                    if (e.Argument1 != "Settings" && e.Argument1 != "AuditLog") e.ReturnCode = SQLiteAuthorizerReturnCode.Deny;
                    break;
            }
        }

        public static SQLiteCommand Cmd(SQLiteConnection c, string sql, object[] p, SQLiteTransaction tx = null)
        {
            var cmd = new SQLiteCommand(sql, c, tx);
            for (int i = 0; i < p.Length; i++)
                cmd.Parameters.AddWithValue("@p" + i, p[i] == null ? DBNull.Value : p[i]);
            return cmd;
        }

        public static DataTable Query(string sql, params object[] p)
        {
            using (var c = Open())
            using (var cmd = Cmd(c, sql, p))
            using (var r = cmd.ExecuteReader())
            {
                var t = new DataTable();
                t.Load(r);
                return t;
            }
        }

        public static object Scalar(string sql, params object[] p)
        {
            using (var c = Open())
            using (var cmd = Cmd(c, sql, p))
                return cmd.ExecuteScalar();
        }

        public static int Exec(string sql, params object[] p)
        {
            using (var c = Open())
            using (var cmd = Cmd(c, sql, p))
                return cmd.ExecuteNonQuery();
        }

        public static int ExecTx(SQLiteConnection c, SQLiteTransaction tx, string sql, params object[] p)
        {
            using (var cmd = Cmd(c, sql, p, tx))
                return cmd.ExecuteNonQuery();
        }

        public static object ScalarTx(SQLiteConnection c, SQLiteTransaction tx, string sql, params object[] p)
        {
            using (var cmd = Cmd(c, sql, p, tx))
                return cmd.ExecuteScalar();
        }

        public static long LastId(SQLiteConnection c, SQLiteTransaction tx)
        {
            return Convert.ToInt64(ScalarTx(c, tx, "SELECT last_insert_rowid()"));
        }

        // ---------- تحويل الأرقام ----------
        public static double D(object o)
        {
            if (o == null || o is DBNull) return 0;
            try { return Convert.ToDouble(o, CultureInfo.InvariantCulture); }
            catch { return Num(Convert.ToString(o)); }
        }

        /// <summary>يقرأ رقماً من نص المستخدم (يقبل الأرقام العربية والفواصل).</summary>
        public static double Num(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return 0;
            var sb = new StringBuilder();
            foreach (char ch in s.Trim())
            {
                if (ch >= '\u0660' && ch <= '\u0669') sb.Append((char)('0' + (ch - '\u0660')));
                else if (ch >= '\u06F0' && ch <= '\u06F9') sb.Append((char)('0' + (ch - '\u06F0')));
                else if (ch == '\u066B') sb.Append('.');
                else if (ch == ',' || ch == '\u066C' || ch == ' ' || ch == '\u00A0') { }
                else sb.Append(ch);
            }
            double v;
            return double.TryParse(sb.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        // ---------- الإعدادات ----------
        public static string Get(string key, string def = "")
        {
            var o = Scalar("SELECT V FROM Settings WHERE K=@p0", key);
            return (o == null || o is DBNull) ? def : Convert.ToString(o);
        }

        public static void Set(string key, string val)
        {
            // UPSERT لا INSERT OR REPLACE: يصل التعديل كـ UPDATE فيرى سجل التعديلات القيمة القديمة
            Exec("INSERT INTO Settings(K,V) VALUES(@p0,@p1) ON CONFLICT(K) DO UPDATE SET V=excluded.V", key, val);
            if (key == "rate") NoteRate();
        }

        /// <summary>
        /// يسجّل سعر الصرف الحالي في تاريخه إن تغيّر (يُستدعى أيضاً عند فتح البرنامج، فيلتقط تغييراً جاء من طريق آخر).
        /// ليس مشغّلاً (trigger) على الإعدادات: كان سيحتاج استثناءً من قفل مستخدم "مشاهدة فقط".
        /// </summary>
        static void NoteRate()
        {
            Exec("INSERT INTO RateHistory(At,Rate) SELECT @p0,@p1 WHERE IFNULL((SELECT Rate FROM RateHistory ORDER BY At DESC, Id DESC LIMIT 1),0)<>@p1",
                 Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), Rate);
        }

        /// <summary>سعر صرف الدولار بالليرة.</summary>
        public static double Rate
        {
            get { double r = Num(Get("rate", "151")); return r <= 0 ? 1 : r; }
        }


        // ---------- التسعير التلقائي ----------
        /// <summary>سعر البيع بالليرة = تقريب لأقرب 5 من (التكلفة × (1+نسبة الربح) × سعر الصرف إن كانت بالدولار).</summary>
        public static double AutoPrice(double cost, string cur, double margin, double rate)
        {
            double v = cost * (1 + margin) * (cur == "USD" ? rate : 1);
            return Math.Floor(v / 5 + 0.5) * 5;
        }

        /// <summary>
        /// يعيد تسعير الأصناف المشتراة بالدولار ذات نسبة الربح بعد تغيير سعر الصرف. يعيد عدد الأصناف المحدّثة.
        /// أصناف الليرة لا يؤثر عليها سعر الصرف، فلا تُمسّ (كي لا تُقرَّب أسعارها اليدوية لأقرب 5).
        /// يُسجَّل بسطر واحد في سجل التعديلات (Audit.Bulk) ولا يغيّر "آخر تعديل" للأصناف.
        /// يعيد عدد الأصناف التي تغيّر سعرها فعلاً. oldRate (إن عُرف) يُحفظ في السطر ليظهر "160 ← 159".
        /// </summary>
        public const string RepriceOp = "إعادة تسعير أصناف الدولار بعد تغيير سعر الصرف";

        public static int RecalcPrices(double rate, double oldRate = 0)
        {
            using (var c = Open())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var b = Audit.Bulk.Begin(c, tx, RepriceOp, "Products", "SellPrice");
                    ExecTx(c, tx, "UPDATE Products SET SellPrice = ROUND(CostPrice*(1+Margin)*@p0/5.0)*5 WHERE CostCurrency='USD' AND IFNULL(Margin,-1)>=0 AND IFNULL(CostPrice,0)>0", rate);
                    string extra = oldRate > 0
                        ? "{\"rate\":[" + oldRate.ToString("R", CultureInfo.InvariantCulture) + "," + rate.ToString("R", CultureInfo.InvariantCulture) + "]}"
                        : "{\"rate\":[null," + rate.ToString("R", CultureInfo.InvariantCulture) + "]}";
                    int n = b.End(extra);
                    tx.Commit();
                    return n;
                }
                catch { tx.Rollback(); throw; }
            }
        }

        // ---------- لقطات الجداول للتراجع ----------
        public static DataTable Snapshot(string table)
        {
            return Query("SELECT * FROM " + table);
        }

        public static void InsertRow(SQLiteConnection c, SQLiteTransaction tx, string table, DataRow r)
        {
            var names = new System.Collections.Generic.List<string>();
            var ps = new System.Collections.Generic.List<string>();
            var vals = new System.Collections.Generic.List<object>();
            for (int i = 0; i < r.Table.Columns.Count; i++)
            {
                names.Add(r.Table.Columns[i].ColumnName);
                ps.Add("@p" + i);
                vals.Add(r[i] is DBNull ? null : r[i]);
            }
            ExecTx(c, tx, "INSERT INTO " + table + "(" + string.Join(",", names) + ") VALUES(" + string.Join(",", ps) + ")", vals.ToArray());
        }

        public static void Restore(string table, DataTable snap)
        {
            using (var c = Open())
            using (var tx = c.BeginTransaction())
            {
                ExecTx(c, tx, "DELETE FROM " + table);
                foreach (DataRow r in snap.Rows) InsertRow(c, tx, table, r);
                tx.Commit();
            }
        }

        /// <summary>
        /// تراجع دقيق: لقطة قبل الإجراء وأخرى بعده، والتراجع يعكس الفرق بينهما فقط
        /// (الصفوف والأعمدة التي غيّرها هذا الإجراء)، فلا يمسّ ما حدث بعده من بيع أو إضافة في نوافذ أخرى.
        /// الاستخدام: var ch = Db.TableChange.Begin("Products"); ...الإجراء...; undo.Push("...", ch.End());
        /// </summary>
        public sealed class TableChange
        {
            readonly string table;
            readonly DataTable before;
            TableChange(string table) { this.table = table; before = Snapshot(table); }

            public static TableChange Begin(string table) { return new TableChange(table); }

            /// <summary>يلتقط الحالة بعد الإجراء ويعيد عملية التراجع.
            /// bulkOp/bulkCol: إن كان الإجراء تعديلاً جماعياً لعمود (مثل إعادة التسعير) يُسجَّل التراجع عنه بسطر واحد كذلك.</summary>
            public Action End(string bulkOp = null, string bulkCol = null)
            {
                DataTable after = Snapshot(table);
                string t = table; DataTable b = before;
                return () => Revert(t, b, after, bulkOp, bulkCol);
            }
        }

        static string KeyOf(DataTable t) { return t.Columns.Contains("Id") ? "Id" : "K"; }

        static Dictionary<string, DataRow> Index(DataTable t, string key)
        {
            var d = new Dictionary<string, DataRow>();
            foreach (DataRow r in t.Rows) d[Convert.ToString(r[key], CultureInfo.InvariantCulture)] = r;
            return d;
        }

        /// <summary>يعكس الفرق بين لقطتين: يحذف ما أُضيف، ويعيد ما حُذف، ويرجع قيم الأعمدة التي تغيّرت فقط.</summary>
        public static void Revert(string table, DataTable before, DataTable after, string bulkOp = null, string bulkCol = null)
        {
            string key = KeyOf(before);
            var b = Index(before, key);
            var a = Index(after, key);
            using (var c = Open())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var bulk = bulkOp != null && bulkCol != null && key == "Id" ? Audit.Bulk.Begin(c, tx, bulkOp, table, bulkCol) : null;
                    // مزامنة سعر التفريعات متوقفة طوال التراجع (داخل نفس المعاملة فلا يراها أحد)
                    if (table == "Products") ExecTx(c, tx, "INSERT OR REPLACE INTO Settings(K,V) VALUES('group_sync_off','1')");
                    foreach (var kv in a)
                        if (!b.ContainsKey(kv.Key))
                            ExecTx(c, tx, "DELETE FROM " + table + " WHERE " + key + "=@p0", kv.Value[key]);
                    foreach (var kv in b)
                    {
                        DataRow br = kv.Value;
                        DataRow ar;
                        if (!a.TryGetValue(kv.Key, out ar))
                        {
                            // أُعيد إدراجه فقط إن لم يُنشأ صف بنفس المفتاح لاحقاً
                            if (ScalarTx(c, tx, "SELECT 1 FROM " + table + " WHERE " + key + "=@p0", br[key]) == null)
                                InsertRow(c, tx, table, br);
                            continue;
                        }
                        foreach (DataColumn col in before.Columns)
                        {
                            if (col.ColumnName == key) continue;
                            if (Equals(br[col.ColumnName], ar[col.ColumnName])) continue;
                            ExecTx(c, tx, "UPDATE " + table + " SET " + col.ColumnName + "=@p0 WHERE " + key + "=@p1",
                                br[col.ColumnName] is DBNull ? null : br[col.ColumnName], br[key]);
                        }
                    }
                    if (table == "Products") ExecTx(c, tx, "DELETE FROM Settings WHERE K='group_sync_off'");
                    if (bulk != null) bulk.End();
                    tx.Commit();
                }
                catch { tx.Rollback(); throw; }
            }
        }

        // ---------- ملخص مقروء لسجل التعديلات عند الإلغاء ----------
        /// <summary>رأس الفاتورة أو المرتجع وأصنافه في سطر واحد (يُقرأ قبل الحذف).</summary>
        static string DocSummary(SQLiteConnection c, SQLiteTransaction tx, bool sale, long id, bool isReturn)
        {
            string head, items;
            if (!isReturn)
            {
                head = sale
                    ? "SELECT s.Date, IFNULL(c.Name,'نقدي'), s.Net, s.Paid, IFNULL(u.Name,''), 'ل.س' FROM Sales s LEFT JOIN Customers c ON c.Id=s.CustomerId LEFT JOIN Users u ON u.Id=s.UserId WHERE s.Id=@p0"
                    : "SELECT p.Date, IFNULL(s.Name,'—'), p.Net, p.Paid, IFNULL(u.Name,''), CASE WHEN p.Currency='USD' THEN '$' ELSE 'ل.س' END FROM Purchases p LEFT JOIN Suppliers s ON s.Id=p.SupplierId LEFT JOIN Users u ON u.Id=p.UserId WHERE p.Id=@p0";
                items = sale
                    ? "SELECT Name, Qty, UnitPrice FROM SaleItems WHERE SaleId=@p0 ORDER BY Id"
                    : "SELECT IFNULL(pr.Name,'صنف ' || pi.ProductId), pi.Qty, pi.UnitCost FROM PurchaseItems pi LEFT JOIN Products pr ON pr.Id=pi.ProductId WHERE pi.PurchaseId=@p0 ORDER BY pi.Id";
            }
            else
            {
                head = sale
                    ? "SELECT r.Date, IFNULL(c.Name,'نقدي'), r.Total, r.RefundCash, IFNULL(u.Name,''), 'ل.س', r.SaleId, r.DebtReduction FROM SaleReturns r LEFT JOIN Customers c ON c.Id=r.CustomerId LEFT JOIN Users u ON u.Id=r.UserId WHERE r.Id=@p0"
                    : "SELECT r.Date, IFNULL(s.Name,'—'), r.Total, r.RefundCash, IFNULL(u.Name,''), CASE WHEN r.Currency='USD' THEN '$' ELSE 'ل.س' END, r.PurchaseId, r.DebtReduction FROM PurchaseReturns r LEFT JOIN Suppliers s ON s.Id=r.SupplierId LEFT JOIN Users u ON u.Id=r.UserId WHERE r.Id=@p0";
                items = sale
                    ? "SELECT Name, Qty, UnitPrice FROM SaleReturnItems WHERE ReturnId=@p0 ORDER BY Id"
                    : "SELECT IFNULL(pr.Name,'صنف ' || ri.ProductId), ri.Qty, ri.UnitCost FROM PurchaseReturnItems ri LEFT JOIN Products pr ON pr.Id=ri.ProductId WHERE ri.ReturnId=@p0 ORDER BY ri.Id";
            }
            var sb = new StringBuilder();
            using (var cmd = Cmd(c, head, new object[] { id }, tx))
            using (var rd = cmd.ExecuteReader())
            {
                if (!rd.Read()) return "";
                string cur = Convert.ToString(rd[5]);
                sb.Append(sale ? "الزبون: " : "المورد: ").Append(Convert.ToString(rd[1]));
                sb.Append("، التاريخ: ").Append(Convert.ToString(rd[0]));
                if (!isReturn)
                    sb.Append("، الصافي: ").Append(Audit.M(D(rd[2]))).Append(' ').Append(cur).Append("، المدفوع: ").Append(Audit.M(D(rd[3])));
                else
                    sb.Append("، على الفاتورة ").Append(Convert.ToString(rd[6])).Append("، القيمة: ").Append(Audit.M(D(rd[2]))).Append(' ').Append(cur)
                      .Append("، من الدين: ").Append(Audit.M(D(rd[7]))).Append("، نقداً: ").Append(Audit.M(D(rd[3])));
                if (Convert.ToString(rd[4]) != "") sb.Append("، سجّلها: ").Append(Convert.ToString(rd[4]));
            }
            var parts = new List<string>();
            using (var cmd = Cmd(c, items, new object[] { id }, tx))
            using (var rd = cmd.ExecuteReader())
                while (rd.Read()) parts.Add(Convert.ToString(rd[0]) + " × " + Audit.Q(D(rd[1])) + " بسعر " + Audit.M(D(rd[2])));
            if (parts.Count > 0) sb.Append(". الأصناف: ").Append(string.Join("، ", parts));
            return sb.ToString();
        }

        // ---------- إلغاء فاتورة وإعادتها ----------
        public static void CancelInvoice(bool sale, int id)
        {
            using (var c = Open())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var tag = Audit.Tag(c, tx, "إلغاء فاتورة " + (sale ? "بيع " : "مشتريات ") + id, true);
                    long returns = Convert.ToInt64(ScalarTx(c, tx, sale ? "SELECT COUNT(*) FROM SaleReturns WHERE SaleId=@p0" : "SELECT COUNT(*) FROM PurchaseReturns WHERE PurchaseId=@p0", id));
                    if (returns > 0)
                        throw new InvalidOperationException("على هذه الفاتورة مرتجعات. ألغِ المرتجع من صفحة المرتجعات أولاً ثم ألغِ الفاتورة.");
                    Audit.EventTx(c, tx, "إلغاء فاتورة " + (sale ? "بيع " : "مشتريات ") + id, DocSummary(c, tx, sale, id, false), sale ? "Sales" : "Purchases", id);
                    var items = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<int, double>>();
                    string sel = sale ? "SELECT ProductId, Qty FROM SaleItems WHERE SaleId=@p0" : "SELECT ProductId, Qty FROM PurchaseItems WHERE PurchaseId=@p0";
                    using (var cmd = Cmd(c, sel, new object[] { id }, tx))
                    using (var rd = cmd.ExecuteReader())
                    {
                        while (rd.Read()) items.Add(new System.Collections.Generic.KeyValuePair<int, double>(Convert.ToInt32(rd[0]), D(rd[1])));
                    }
                    foreach (var it in items)
                        ExecTx(c, tx, "UPDATE Products SET Stock=IFNULL(Stock,0)" + (sale ? "+" : "-") + "@p0 WHERE Id=@p1", it.Value, it.Key);
                    if (sale) { ExecTx(c, tx, "DELETE FROM SaleItems WHERE SaleId=@p0", id); ExecTx(c, tx, "DELETE FROM Sales WHERE Id=@p0", id); }
                    else { ExecTx(c, tx, "DELETE FROM PurchaseItems WHERE PurchaseId=@p0", id); ExecTx(c, tx, "DELETE FROM Purchases WHERE Id=@p0", id); }
                    tag.Close();
                    tx.Commit();
                }
                catch { tx.Rollback(); throw; }
            }
        }

        public static void RestoreInvoice(bool sale, DataTable hdr, DataTable items)
        {
            using (var c = Open())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var tag = Audit.Tag(c, tx, "إعادة فاتورة " + (sale ? "بيع" : "مشتريات") + " ملغاة", true);
                    foreach (DataRow r in hdr.Rows) InsertRow(c, tx, sale ? "Sales" : "Purchases", r);
                    foreach (DataRow r in items.Rows)
                    {
                        InsertRow(c, tx, sale ? "SaleItems" : "PurchaseItems", r);
                        double q = D(r["Qty"]);
                        ExecTx(c, tx, "UPDATE Products SET Stock=IFNULL(Stock,0)" + (sale ? "-" : "+") + "@p0 WHERE Id=@p1", q, Convert.ToInt32(r["ProductId"]));
                    }
                    foreach (DataRow r in hdr.Rows)
                    {
                        long hid = Convert.ToInt64(r["Id"]);
                        Audit.EventTx(c, tx, "إعادة فاتورة " + (sale ? "بيع " : "مشتريات ") + hid + " بعد إلغائها", DocSummary(c, tx, sale, hid, false), sale ? "Sales" : "Purchases", hid);
                    }
                    tag.Close();
                    tx.Commit();
                }
                catch { tx.Rollback(); throw; }
            }
        }


        // ---------- ديون الزبائن: الحد والتجميد ----------
        /// <summary>حدّ الدين (يوضع بجانبه إشارة تحذير). الافتراضي 200,000.</summary>
        public static double DebtLimit
        {
            get { double v = Num(Get("debt_limit", "200000")); return v <= 0 ? 200000 : v; }
        }

        /// <summary>عدد الأيام بلا حركة قبل تجميد الدين. الافتراضي 20.</summary>
        /// <summary>أقل نسبة ربح (من سعر الشراء) قبل التنبيه في فاتورة المشتريات، كسراً: 0.08 = 8%.</summary>
        public static double MinMargin
        {
            get { double v = Num(Get("min_margin", "8")); return (v < 0 ? 8 : v) / 100.0; }
        }

        public static int FreezeDays
        {
            get { int v = (int)Num(Get("freeze_days", "20")); return v <= 0 ? 20 : v; }
        }

        /// <summary>كم يوماً قبل انتهاء الصلاحية يُنبَّه إلى الصنف (افتراضياً 30).</summary>
        public static int ExpiryWarnDays
        {
            get { int v = (int)Num(Get("expiry_warn_days", "30")); return v <= 0 ? 30 : v; }
        }

        public static double CustomerBalance(int customerId)
        {
            return D(Scalar("SELECT " + Sql.CustBal("@p0"), customerId));
        }

        public static void Unfreeze(int customerId)
        {
            Exec("UPDATE Customers SET Frozen=0, FrozenDate=NULL WHERE Id=@p0 AND IFNULL(Frozen,0)=1", customerId);
        }

        /// <summary>حركة جديدة على الزبون (بيع، دفعة، مرتجع): تُعيد دينه إلى الجاري وتُخرجه من الأرشيف.</summary>
        public static void Touch(int customerId)
        {
            Unfreeze(customerId);
            Exec("UPDATE Customers SET Archived=0, ArchivedAt=NULL WHERE Id=@p0 AND IFNULL(Archived,0)=1", customerId);
        }

        public static bool IsArchived(int customerId)
        {
            return Convert.ToInt32(Scalar("SELECT IFNULL(Archived,0) FROM Customers WHERE Id=@p0", customerId) ?? 0) == 1;
        }

        /// <summary>يجمّد ديون الزبائن التي مضى عليها أكثر من N يوم بلا حركة، ويعيدها (للتنبيه).</summary>
        public static DataTable FreezeStaleDebts()
        {
            DataTable t = Query(Sql.StaleDebts(), "-" + FreezeDays + " day");
            string today = Clock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (t.Rows.Count > 0)
                using (Audit.Scope("تجميد تلقائي للديون بلا حركة منذ " + FreezeDays + " يوماً"))
                    foreach (DataRow r in t.Rows)
                        Exec("UPDATE Customers SET Frozen=1, FrozenDate=@p1 WHERE Id=@p0", Convert.ToInt32(r["Id"]), today);
            return t;
        }

        // ---------- المرتجعات ----------
        public static void CancelReturn(bool sale, long id)
        {
            using (var c = Open())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var tag = Audit.Tag(c, tx, "إلغاء مرتجع " + (sale ? "مبيعات " : "مشتريات ") + id, true);
                    Audit.EventTx(c, tx, "إلغاء مرتجع " + (sale ? "مبيعات " : "مشتريات ") + id, DocSummary(c, tx, sale, id, true), sale ? "SaleReturns" : "PurchaseReturns", id);
                    var items = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<int, double>>();
                    string sel = sale ? "SELECT ProductId, Qty FROM SaleReturnItems WHERE ReturnId=@p0" : "SELECT ProductId, Qty FROM PurchaseReturnItems WHERE ReturnId=@p0";
                    using (var cmd = Cmd(c, sel, new object[] { id }, tx))
                    using (var rd = cmd.ExecuteReader())
                    {
                        while (rd.Read()) items.Add(new System.Collections.Generic.KeyValuePair<int, double>(Convert.ToInt32(rd[0]), D(rd[1])));
                    }
                    foreach (var it in items)
                        ExecTx(c, tx, "UPDATE Products SET Stock=IFNULL(Stock,0)" + (sale ? "-" : "+") + "@p0 WHERE Id=@p1", it.Value, it.Key);
                    if (sale) { ExecTx(c, tx, "DELETE FROM SaleReturnItems WHERE ReturnId=@p0", id); ExecTx(c, tx, "DELETE FROM SaleReturns WHERE Id=@p0", id); }
                    else { ExecTx(c, tx, "DELETE FROM PurchaseReturnItems WHERE ReturnId=@p0", id); ExecTx(c, tx, "DELETE FROM PurchaseReturns WHERE Id=@p0", id); }
                    tag.Close();
                    tx.Commit();
                }
                catch { tx.Rollback(); throw; }
            }
        }

        public static void RestoreReturn(bool sale, DataTable hdr, DataTable items)
        {
            using (var c = Open())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var tag = Audit.Tag(c, tx, "إعادة مرتجع " + (sale ? "مبيعات" : "مشتريات") + " ملغى", true);
                    foreach (DataRow r in hdr.Rows) InsertRow(c, tx, sale ? "SaleReturns" : "PurchaseReturns", r);
                    foreach (DataRow r in items.Rows)
                    {
                        InsertRow(c, tx, sale ? "SaleReturnItems" : "PurchaseReturnItems", r);
                        ExecTx(c, tx, "UPDATE Products SET Stock=IFNULL(Stock,0)" + (sale ? "+" : "-") + "@p0 WHERE Id=@p1", D(r["Qty"]), Convert.ToInt32(r["ProductId"]));
                    }
                    foreach (DataRow r in hdr.Rows)
                    {
                        long hid = Convert.ToInt64(r["Id"]);
                        Audit.EventTx(c, tx, "إعادة مرتجع " + (sale ? "مبيعات " : "مشتريات ") + hid + " بعد إلغائه", DocSummary(c, tx, sale, hid, true), sale ? "SaleReturns" : "PurchaseReturns", hid);
                    }
                    tag.Close();
                    tx.Commit();
                }
                catch { tx.Rollback(); throw; }
            }
        }

        // ---------- إنشاء الجداول ----------
        public static void Init()
        {
            string[] ddl =
            {
                "CREATE TABLE IF NOT EXISTS Settings(K TEXT PRIMARY KEY, V TEXT)",
                "CREATE TABLE IF NOT EXISTS Products(Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL UNIQUE, Barcode TEXT, Category TEXT, CostPrice REAL DEFAULT 0, CostCurrency TEXT DEFAULT 'SYP', SellPrice REAL DEFAULT 0, Stock REAL DEFAULT 0, MinStock REAL DEFAULT 0, Margin REAL DEFAULT -1)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_prod_barcode ON Products(Barcode) WHERE Barcode IS NOT NULL AND Barcode<>''",
                "CREATE TABLE IF NOT EXISTS Customers(Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL UNIQUE, Phone TEXT, Frozen INTEGER DEFAULT 0, FrozenDate TEXT, OpeningBalance REAL DEFAULT 0, OpeningDate TEXT)",
                "CREATE TABLE IF NOT EXISTS Suppliers(Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL UNIQUE, Phone TEXT)",
                "CREATE TABLE IF NOT EXISTS Sales(Id INTEGER PRIMARY KEY AUTOINCREMENT, Date TEXT, CustomerId INTEGER, Total REAL, Discount REAL, Net REAL, Paid REAL, Remaining REAL, PrevBalance REAL DEFAULT 0)",
                "CREATE TABLE IF NOT EXISTS SaleItems(Id INTEGER PRIMARY KEY AUTOINCREMENT, SaleId INTEGER, ProductId INTEGER, Name TEXT, Qty REAL, UnitPrice REAL, UnitCost REAL)",
                "CREATE TABLE IF NOT EXISTS Purchases(Id INTEGER PRIMARY KEY AUTOINCREMENT, Date TEXT, SupplierId INTEGER, InvoiceNo TEXT, Currency TEXT, Rate REAL, Total REAL, Discount REAL, Net REAL, Paid REAL, Remaining REAL, NetSYP REAL, PaidSYP REAL, RemainingSYP REAL)",
                "CREATE TABLE IF NOT EXISTS PurchaseItems(Id INTEGER PRIMARY KEY AUTOINCREMENT, PurchaseId INTEGER, ProductId INTEGER, Qty REAL, UnitCost REAL)",
                "CREATE TABLE IF NOT EXISTS Expenses(Id INTEGER PRIMARY KEY AUTOINCREMENT, Date TEXT, Description TEXT, Category TEXT, Amount REAL DEFAULT 0)",
                "CREATE TABLE IF NOT EXISTS ProductAliases(Id INTEGER PRIMARY KEY AUTOINCREMENT, Alias TEXT NOT NULL, Norm TEXT NOT NULL UNIQUE, ProductId INTEGER)",
                "CREATE TABLE IF NOT EXISTS SaleReturns(Id INTEGER PRIMARY KEY AUTOINCREMENT, Date TEXT, SaleId INTEGER, CustomerId INTEGER, Total REAL, DebtReduction REAL, RefundCash REAL)",
                "CREATE TABLE IF NOT EXISTS SaleReturnItems(Id INTEGER PRIMARY KEY AUTOINCREMENT, ReturnId INTEGER, ProductId INTEGER, Name TEXT, Qty REAL, UnitPrice REAL, UnitCost REAL)",
                "CREATE TABLE IF NOT EXISTS PurchaseReturns(Id INTEGER PRIMARY KEY AUTOINCREMENT, Date TEXT, PurchaseId INTEGER, SupplierId INTEGER, Currency TEXT, Rate REAL, Total REAL, DebtReduction REAL, RefundCash REAL)",
                "CREATE TABLE IF NOT EXISTS PurchaseReturnItems(Id INTEGER PRIMARY KEY AUTOINCREMENT, ReturnId INTEGER, ProductId INTEGER, Qty REAL, UnitCost REAL)",
                "CREATE TABLE IF NOT EXISTS Payments(Id INTEGER PRIMARY KEY AUTOINCREMENT, Date TEXT, PartyType TEXT, PartyId INTEGER, Amount REAL, Note TEXT, Currency TEXT DEFAULT 'SYP', Rate REAL DEFAULT 1)",
                "CREATE TABLE IF NOT EXISTS Shifts(Id INTEGER PRIMARY KEY AUTOINCREMENT, Machine TEXT, StartAt TEXT, EndAt TEXT, Invoices INTEGER, NetSales REAL, CashExpected REAL, CashCounted REAL)",
                "CREATE TABLE IF NOT EXISTS Users(Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL UNIQUE, PinHash TEXT, PinSalt TEXT, Perms TEXT DEFAULT '', Active INTEGER DEFAULT 1)",
                // فهارس لتسريع حساب الأرصدة والفواتير مع كبر البيانات
                "CREATE INDEX IF NOT EXISTS ix_sales_customer ON Sales(CustomerId)",
                "CREATE INDEX IF NOT EXISTS ix_sales_date ON Sales(Date)",
                "CREATE INDEX IF NOT EXISTS ix_saleitems_sale ON SaleItems(SaleId)",
                "CREATE INDEX IF NOT EXISTS ix_purchases_supplier ON Purchases(SupplierId)",
                "CREATE INDEX IF NOT EXISTS ix_purchaseitems_purchase ON PurchaseItems(PurchaseId)",
                "CREATE INDEX IF NOT EXISTS ix_payments_party ON Payments(PartyType, PartyId)",
                "CREATE INDEX IF NOT EXISTS ix_salereturns_sale ON SaleReturns(SaleId)",
                "CREATE INDEX IF NOT EXISTS ix_salereturns_customer ON SaleReturns(CustomerId)",
                "CREATE INDEX IF NOT EXISTS ix_salereturnitems_ret ON SaleReturnItems(ReturnId)",
                "CREATE INDEX IF NOT EXISTS ix_purchasereturns_purchase ON PurchaseReturns(PurchaseId)",
                "CREATE INDEX IF NOT EXISTS ix_purchasereturns_supplier ON PurchaseReturns(SupplierId)",
                "CREATE INDEX IF NOT EXISTS ix_purchasereturnitems_ret ON PurchaseReturnItems(ReturnId)"
            };
            foreach (var s in ddl) Exec(s);

            // ترحيل: قاعدة بيانات قديمة بلا عمودي العملة وسعر الصرف في الدفعات
            bool hasCur = false, hasRate = false;
            foreach (DataRow r in Query("PRAGMA table_info(Payments)").Rows)
            {
                string n = Convert.ToString(r["name"]);
                if (n == "Currency") hasCur = true;
                if (n == "Rate") hasRate = true;
            }
            bool hasMargin = false;
            foreach (DataRow r in Query("PRAGMA table_info(Products)").Rows)
                if (Convert.ToString(r["name"]) == "Margin") hasMargin = true;
            bool hasFrozen = false;
            foreach (DataRow r in Query("PRAGMA table_info(Customers)").Rows)
                if (Convert.ToString(r["name"]) == "Frozen") hasFrozen = true;
            if (!hasFrozen)
            {
                Exec("ALTER TABLE Customers ADD COLUMN Frozen INTEGER DEFAULT 0");
                Exec("ALTER TABLE Customers ADD COLUMN FrozenDate TEXT");
            }
            bool hasOpening = false;
            foreach (DataRow r in Query("PRAGMA table_info(Customers)").Rows)
                if (Convert.ToString(r["name"]) == "OpeningBalance") hasOpening = true;
            if (!hasOpening)
            {
                Exec("ALTER TABLE Customers ADD COLUMN OpeningBalance REAL DEFAULT 0");
                Exec("ALTER TABLE Customers ADD COLUMN OpeningDate TEXT");
            }
            bool hasPrev = false;
            foreach (DataRow r in Query("PRAGMA table_info(Sales)").Rows)
                if (Convert.ToString(r["name"]) == "PrevBalance") hasPrev = true;
            if (!hasPrev) Exec("ALTER TABLE Sales ADD COLUMN PrevBalance REAL DEFAULT 0");
            if (!hasMargin) Exec("ALTER TABLE Products ADD COLUMN Margin REAL DEFAULT -1");
            // تاريخ الإنتاج وتاريخ انتهاء الصلاحية (اختياريان، نص yyyy-MM-dd أو NULL)
            bool hasExpiry = false;
            foreach (DataRow r in Query("PRAGMA table_info(Products)").Rows)
                if (Convert.ToString(r["name"]) == "ExpiryDate") hasExpiry = true;
            if (!hasExpiry)
            {
                Exec("ALTER TABLE Products ADD COLUMN ProdDate TEXT");
                Exec("ALTER TABLE Products ADD COLUMN ExpiryDate TEXT");
            }
            // التفريعات: صنف رئيسي (مثل "عصير سلس بلور") له تفريعات (برتقال، جوافة...)، كل تفريعة صنف عادي
            // بمخزونه وباركوده، والسعر مشترك: تعديل سعر أي تفريعة (من أي شاشة) يُنسخ لكل أخواتها بالمُشغّل.
            Exec("CREATE TABLE IF NOT EXISTS ProductGroups(Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL UNIQUE, Category TEXT)");
            bool hasGroup = false;
            foreach (DataRow r in Query("PRAGMA table_info(Products)").Rows)
                if (Convert.ToString(r["name"]) == "GroupId") hasGroup = true;
            if (!hasGroup) Exec("ALTER TABLE Products ADD COLUMN GroupId INTEGER");
            Exec("CREATE INDEX IF NOT EXISTS ix_products_group ON Products(GroupId)");
            // الإصدار 2: لا يعمل أثناء التراجع (Settings.group_sync_off)، لأن التراجع يعيد كل صف لقيمته بدقة،
            // ونسخ السعر في منتصفه كان يوزّعه على مجموعة كان المنتج فيها مؤقتاً.
            Exec("DROP TRIGGER IF EXISTS tr_products_group_price");
            Exec("CREATE TRIGGER IF NOT EXISTS tr_products_group_price_v2 AFTER UPDATE OF CostPrice, CostCurrency, Margin, SellPrice ON Products " +
                 "WHEN NEW.GroupId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM Settings WHERE K='group_sync_off') BEGIN " +
                 "UPDATE Products SET CostPrice=NEW.CostPrice, CostCurrency=NEW.CostCurrency, Margin=NEW.Margin, SellPrice=NEW.SellPrice " +
                 "WHERE GroupId=NEW.GroupId AND Id<>NEW.Id AND (IFNULL(CostPrice,0)<>IFNULL(NEW.CostPrice,0) OR IFNULL(CostCurrency,'')<>IFNULL(NEW.CostCurrency,'') " +
                 "OR IFNULL(Margin,-1)<>IFNULL(NEW.Margin,-1) OR IFNULL(SellPrice,0)<>IFNULL(NEW.SellPrice,0)); END");

            // أصناف تُسعَّر عند البيع (رصيد/وحدات، بزورات): تطلب الفاتورة المبلغ عند إضافتها، ولا يُنبَّه على مخزونها.
            // الكلفة المحفوظة مع البيع = المبلغ ÷ (1 + نسبة الربح) فيظهر ربحها في التقارير.
            bool hasOpen = false;
            foreach (DataRow r in Query("PRAGMA table_info(Products)").Rows)
                if (Convert.ToString(r["name"]) == "OpenPrice") hasOpen = true;
            if (!hasOpen)
            {
                Exec("ALTER TABLE Products ADD COLUMN OpenPrice INTEGER DEFAULT 0");
                Exec("INSERT OR IGNORE INTO Products(Name,Category,CostPrice,CostCurrency,SellPrice,Stock,MinStock,Margin) VALUES('رصيد / وحدات','متفرقات',0,'SYP',0,0,0,0.15)");
                Exec("INSERT OR IGNORE INTO Products(Name,Category,CostPrice,CostCurrency,SellPrice,Stock,MinStock,Margin) VALUES('بزورات','نقارش ومكسرات',0,'SYP',0,0,0,0.15)");
                Exec("UPDATE Products SET OpenPrice=1 WHERE Name IN ('رصيد / وحدات','بزورات')");
            }

            // عملة الشراء صارت قائمة منسدلة (SYP أو USD فقط): أي قيمة قديمة مكتوبة باليد تُوحَّد بنفس قاعدة الحفظ
            Exec("UPDATE Products SET CostCurrency = CASE WHEN UPPER(IFNULL(CostCurrency,'')) LIKE '%USD%' OR IFNULL(CostCurrency,'') LIKE '%$%' " +
                 "OR IFNULL(CostCurrency,'') LIKE '%دولار%' THEN 'USD' ELSE 'SYP' END WHERE IFNULL(CostCurrency,'') NOT IN ('USD','SYP')");

            // بند هدية في فاتورة المبيع: سعره 0 ويُطبع "هدية"، وكلفته تبقى فتظهر في الأرباح
            bool hasGift = false, hasSiBarcode = false;
            foreach (DataRow r in Query("PRAGMA table_info(SaleItems)").Rows)
            {
                if (Convert.ToString(r["name"]) == "Gift") hasGift = true;
                if (Convert.ToString(r["name"]) == "Barcode") hasSiBarcode = true;
            }
            if (!hasGift) Exec("ALTER TABLE SaleItems ADD COLUMN Gift INTEGER DEFAULT 0");
            // باركود سطر "إدخال سريع" (ProductId = 0): صنف بيع بعدد وسعر فقط، يُكمَل إدخاله لاحقاً فتُربط سطوره به
            if (!hasSiBarcode) Exec("ALTER TABLE SaleItems ADD COLUMN Barcode TEXT");
            Exec("CREATE INDEX IF NOT EXISTS ix_saleitems_barcode ON SaleItems(Barcode)");

            if (!hasCur) Exec("ALTER TABLE Payments ADD COLUMN Currency TEXT DEFAULT 'SYP'");
            if (!hasRate) Exec("ALTER TABLE Payments ADD COLUMN Rate REAL DEFAULT 1");

            // نطاق أرقام الحركات لكل وردية (لعرض تفاصيلها في سجل الورديات)، مثل: Sales=12-20;Payments=3-5
            bool hasMarks = false;
            foreach (DataRow r in Query("PRAGMA table_info(Shifts)").Rows)
                if (Convert.ToString(r["name"]) == "Marks") hasMarks = true;
            if (!hasMarks) Exec("ALTER TABLE Shifts ADD COLUMN Marks TEXT");

            // الدفتر القديم: كل سطر من صفحة الزبون في الشيت (قبل البدء بالبرنامج) ببيانه وتاريخه ومبلغه.
            // يدخل في رصيد الزبون وكشف حسابه وفواتير الدين، ولا يدخل في المبيعات ولا الأرباح ولا الصندوق.
            // Seq = ترتيب السطر في الصفحة (الترتيب الحقيقي؛ بعض تواريخ الشيت تغيّرت عند تعديل السطر لاحقاً).
            Exec("CREATE TABLE IF NOT EXISTS CustomerLedger(Id INTEGER PRIMARY KEY AUTOINCREMENT, CustomerId INTEGER NOT NULL, Seq INTEGER, Date TEXT, " +
                 "Note TEXT, Debit REAL DEFAULT 0, Credit REAL DEFAULT 0, Source TEXT)");
            Exec("CREATE INDEX IF NOT EXISTS ix_custledger_cust ON CustomerLedger(CustomerId, Seq)");
            // ملاحظة حرة على الزبون (مثل سقف الدين أو "واقف حتى إشعار آخر")
            bool hasNote = false, hasArch = false;
            foreach (DataRow r in Query("PRAGMA table_info(Customers)").Rows)
            {
                string cn = Convert.ToString(r["name"]);
                if (cn == "Note") hasNote = true;
                if (cn == "Archived") hasArch = true;
            }
            if (!hasNote) Exec("ALTER TABLE Customers ADD COLUMN Note TEXT");
            // أرشفة الزبون: يختفي من قائمة الزبائن واقتراحات الفاتورة وإيصال الأرصدة، ودينه يبقى محسوباً
            if (!hasArch)
            {
                Exec("ALTER TABLE Customers ADD COLUMN Archived INTEGER DEFAULT 0");
                Exec("ALTER TABLE Customers ADD COLUMN ArchivedAt TEXT");
            }
            // الأسطر التي يطويها المستخدم بنفسه في كشف حساب الزبون (من سطر إلى سطر، بمفتاح ثابت لكل سطر مثل S12 أو L345)
            Exec("CREATE TABLE IF NOT EXISTS StatementFolds(Id INTEGER PRIMARY KEY AUTOINCREMENT, CustomerId INTEGER NOT NULL, FromKey TEXT NOT NULL, ToKey TEXT NOT NULL)");

            // من قام بالعملية: عمود UserId يُملأ تلقائياً بالمستخدم الحالي (Settings.session_user) عند الإضافة.
            // الشرط "NEW.UserId IS NULL" يحفظ المستخدم الأصلي عند إعادة إدراج صف بالتراجع.
            foreach (var t in new[] { "Sales", "SaleReturns", "Payments", "Purchases", "PurchaseReturns", "Expenses", "Shifts" })
            {
                bool hasUser = false;
                foreach (DataRow r in Query("PRAGMA table_info(" + t + ")").Rows)
                    if (Convert.ToString(r["name"]) == "UserId") hasUser = true;
                if (!hasUser) Exec("ALTER TABLE " + t + " ADD COLUMN UserId INTEGER");
                Exec("CREATE TRIGGER IF NOT EXISTS tr_" + t + "_user AFTER INSERT ON " + t + " WHEN NEW.UserId IS NULL BEGIN " +
                     "UPDATE " + t + " SET UserId=(SELECT CAST(V AS INTEGER) FROM Settings WHERE K='session_user') WHERE Id=NEW.Id; END");
            }

            // باركود العلبة/الكرتونة: يُربط بالصنف المفرد مع عدد القطع وآخر سعر للعلبة وعملته.
            // المخزون والأسعار تبقى بالقطعة؛ سطر المشتريات يحفظ القطع وسعر القطعة، ومعه باركود العلبة وعدد قطعها لعرضه بالعلب عند التعديل.
            Exec("CREATE TABLE IF NOT EXISTS PackBarcodes(Barcode TEXT PRIMARY KEY, ProductId INTEGER NOT NULL, Pieces REAL NOT NULL, PackCost REAL DEFAULT 0, Currency TEXT DEFAULT 'SYP')");
            Exec("CREATE INDEX IF NOT EXISTS ix_packbarcodes_product ON PackBarcodes(ProductId)");
            bool hasPack = false;
            foreach (DataRow r in Query("PRAGMA table_info(PurchaseItems)").Rows)
                if (Convert.ToString(r["name"]) == "PackBarcode") hasPack = true;
            if (!hasPack)
            {
                Exec("ALTER TABLE PurchaseItems ADD COLUMN PackBarcode TEXT");
                Exec("ALTER TABLE PurchaseItems ADD COLUMN PackPieces REAL");
            }
            Exec("INSERT OR IGNORE INTO Settings(K,V) VALUES('min_margin','8')");

            Exec("INSERT OR IGNORE INTO Settings(K,V) VALUES('shop_name','اسم المحل')");
            Exec("INSERT OR IGNORE INTO Settings(K,V) VALUES('shop_phone','')");
            // صفحة المحل على فيسبوك: باركود QR أسفل إيصال البيع وكشف الحساب (يُغيَّر من الإعدادات)
            Exec("INSERT OR IGNORE INTO Settings(K,V) VALUES('facebook_url',@p0)", Brand.DefaultFacebookUrl);
            Exec("INSERT OR IGNORE INTO Settings(K,V) VALUES('rate','151')");
            Exec("INSERT OR IGNORE INTO Settings(K,V) VALUES('opening_cash','0')");
            Exec("INSERT OR IGNORE INTO Settings(K,V) VALUES('opening_capital','0')");
            Exec("INSERT OR IGNORE INTO Settings(K,V) VALUES('debt_limit','200000')");
            Exec("INSERT OR IGNORE INTO Settings(K,V) VALUES('freeze_days','20')");

            // أصناف لم تُسعَّر بعد (سعر البيع صفر) ونسبتها -1: النسبة الافتراضية 15%، ويُحسب سعر البيع إن كان لها سعر شراء.
            // الأصناف ذات السعر الثابت المكتوب يدوياً (سعر بيع > 0) لا تُمسّ.
            Exec("UPDATE Products SET Margin=0.15, SellPrice=CASE WHEN IFNULL(CostPrice,0)>0 THEN " +
                 "ROUND(CostPrice*1.15*(CASE WHEN CostCurrency='USD' THEN IFNULL((SELECT CAST(V AS REAL) FROM Settings WHERE K='rate'),1) ELSE 1 END)/5.0)*5 ELSE 0 END " +
                 "WHERE IFNULL(Margin,-1)<0 AND IFNULL(SellPrice,0)<=0");

            // العروض: أسعار مؤقتة لأصناف محددة في أيام مختارة (وساعات اختيارية). سعر الصنف الأصلي لا يتغيّر أبداً،
            // والفاتورة تأخذ سعر العرض الفعّال لحظة إضافة السطر (Offers.cs).
            Exec("CREATE TABLE IF NOT EXISTS Offers(Id INTEGER PRIMARY KEY AUTOINCREMENT, Title TEXT, FromTime TEXT, ToTime TEXT, Stopped INTEGER DEFAULT 0, UserId INTEGER, CreatedAt TEXT)");
            Exec("CREATE TABLE IF NOT EXISTS OfferDays(Id INTEGER PRIMARY KEY AUTOINCREMENT, OfferId INTEGER NOT NULL, Day TEXT NOT NULL)");
            Exec("CREATE UNIQUE INDEX IF NOT EXISTS ux_offerdays ON OfferDays(OfferId, Day)");
            Exec("CREATE INDEX IF NOT EXISTS ix_offerdays_day ON OfferDays(Day)");
            Exec("CREATE TABLE IF NOT EXISTS OfferItems(Id INTEGER PRIMARY KEY AUTOINCREMENT, OfferId INTEGER NOT NULL, ProductId INTEGER NOT NULL, OfferPrice REAL NOT NULL)");
            Exec("CREATE UNIQUE INDEX IF NOT EXISTS ux_offeritems ON OfferItems(OfferId, ProductId)");
            Exec("CREATE INDEX IF NOT EXISTS ix_offeritems_product ON OfferItems(ProductId)");
            // سطر الفاتورة المباع بعرض: السعر العادي وقتها (يُطبع مشطوباً) ورقم العرض. السطر العادي: كلاهما فارغ.
            bool hasListPrice = false;
            foreach (DataRow r in Query("PRAGMA table_info(SaleItems)").Rows)
                if (Convert.ToString(r["name"]) == "ListPrice") hasListPrice = true;
            if (!hasListPrice)
            {
                Exec("ALTER TABLE SaleItems ADD COLUMN ListPrice REAL");
                Exec("ALTER TABLE SaleItems ADD COLUMN OfferId INTEGER");
            }
            Exec("CREATE INDEX IF NOT EXISTS ix_saleitems_offer ON SaleItems(OfferId) WHERE OfferId IS NOT NULL");

            // الجرد (Stocktake.cs): جلسة جرد وأسطرها. BookQty = مخزون البرنامج لحظة عدّ الصنف، فالبيع لا يتوقف أثناء الجرد:
            // عند التثبيت Stock += Counted - BookQty (ما بيع بعد العدّ يبقى منقوصاً). Applied = الفرق الذي طُبّق فعلاً.
            Exec("CREATE TABLE IF NOT EXISTS StockCounts(Id INTEGER PRIMARY KEY AUTOINCREMENT, Kind TEXT NOT NULL, Title TEXT, StartedAt TEXT, ClosedAt TEXT, " +
                 "Status TEXT NOT NULL DEFAULT 'open', UserId INTEGER, ClosedBy INTEGER, Items INTEGER, Shortage REAL, Surplus REAL, NegFix REAL, Note TEXT)");
            Exec("CREATE TABLE IF NOT EXISTS StockCountLines(Id INTEGER PRIMARY KEY AUTOINCREMENT, CountId INTEGER NOT NULL, ProductId INTEGER NOT NULL, Name TEXT, " +
                 "BookQty REAL, Counted REAL, UnitCost REAL, Applied REAL, EnteredAt TEXT, UserId INTEGER)");
            Exec("CREATE UNIQUE INDEX IF NOT EXISTS ux_countlines ON StockCountLines(CountId, ProductId)");
            Exec("CREATE INDEX IF NOT EXISTS ix_countlines_product ON StockCountLines(ProductId)");

            // لقطات رأس المال (Capital.cs): لقطة الاستلام = نقطة صفر الشراكة. لا تُعدَّل ولا تُحذف؛ تُلغى فقط (Void + السبب).
            Exec("CREATE TABLE IF NOT EXISTS CapitalSnapshots(Id INTEGER PRIMARY KEY AUTOINCREMENT, Kind TEXT NOT NULL, At TEXT NOT NULL, Rate REAL, " +
                 "StockValue REAL, StockItems INTEGER, NoCostInStock INTEGER, NegativeItems INTEGER, Uncounted REAL, Cash REAL, CashSyp REAL, CashUsd REAL, " +
                 "CustDebt REAL, SupUsd REAL, SupSyp REAL, SupDebt REAL, Capital REAL, CapitalUsd REAL, CountId INTEGER, Note TEXT, UserId INTEGER, " +
                 "Void INTEGER DEFAULT 0, VoidReason TEXT, VoidAt TEXT, VoidBy INTEGER)");
            Exec("CREATE TRIGGER IF NOT EXISTS tr_capsnap_nodelete BEFORE DELETE ON CapitalSnapshots BEGIN SELECT RAISE(ABORT,'لقطة رأس المال لا تُحذف'); END");
            Exec("CREATE TRIGGER IF NOT EXISTS tr_capsnap_noupdate BEFORE UPDATE ON CapitalSnapshots WHEN IFNULL(OLD.Void,0)=1 " +
                 "OR NEW.Kind IS NOT OLD.Kind OR NEW.At IS NOT OLD.At OR NEW.Rate IS NOT OLD.Rate OR NEW.StockValue IS NOT OLD.StockValue " +
                 "OR NEW.Uncounted IS NOT OLD.Uncounted OR NEW.Cash IS NOT OLD.Cash OR NEW.CustDebt IS NOT OLD.CustDebt OR NEW.SupDebt IS NOT OLD.SupDebt " +
                 "OR NEW.Capital IS NOT OLD.Capital OR NEW.CapitalUsd IS NOT OLD.CapitalUsd OR NEW.UserId IS NOT OLD.UserId " +
                 "BEGIN SELECT RAISE(ABORT,'لقطة رأس المال لا تُعدَّل (يمكن إلغاؤها فقط)'); END");

            // الشركاء (Partners.cs): رأس المال بالدولار لصاحبه، والأرباح بالنسب. كل الأرصدة بالدولار.
            // Kind: capital_in إيداع رأس مال، withdraw سحب أرباح، share حصة ربح شهر مقفل، loss_share نصيب خسارة، loss_cover تغطية خسارة.
            // Cash=1: الحركة دخلت/خرجت من الصندوق فعلاً (تؤثر على النقد المحسوب والوردية). SnapshotId: رأس مال لقطة الاستلام.
            Exec("CREATE TABLE IF NOT EXISTS Partners(Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL UNIQUE, ProfitPct REAL NOT NULL DEFAULT 50, " +
                 "OwnsCapital INTEGER NOT NULL DEFAULT 0, LinkedUserId INTEGER, Active INTEGER NOT NULL DEFAULT 1, Note TEXT)");
            Exec("CREATE TABLE IF NOT EXISTS PartnerMoves(Id INTEGER PRIMARY KEY AUTOINCREMENT, Date TEXT NOT NULL, PartnerId INTEGER NOT NULL, Kind TEXT NOT NULL, " +
                 "AmountUsd REAL NOT NULL, Amount REAL, Currency TEXT, Rate REAL, Cash INTEGER NOT NULL DEFAULT 0, SnapshotId INTEGER, ClosingId INTEGER, Note TEXT, UserId INTEGER)");
            Exec("CREATE INDEX IF NOT EXISTS ix_partnermoves_partner ON PartnerMoves(PartnerId, Date)");

            // المرحلة 3 (Losses.cs): أنواع المصاريف، المصاريف الدورية، "مدفوع من" (0 = الصندوق، وإلا رقم الشريك من جيبه)،
            // التالف ومنتهي الصلاحية (StockLosses)، وشطب الديون المعدومة (دفعة زبون WriteOff=1 لا تدخل الصندوق).
            void AddCol(string table, string col, string def)
            {
                foreach (DataRow r in Query("PRAGMA table_info(" + table + ")").Rows)
                    if (Convert.ToString(r["name"]) == col) return;
                Exec("ALTER TABLE " + table + " ADD COLUMN " + col + " " + def);
            }
            AddCol("Expenses", "PaidBy", "INTEGER DEFAULT 0");
            AddCol("Expenses", "RecurringId", "INTEGER");
            AddCol("PartnerMoves", "ExpenseId", "INTEGER");
            AddCol("Payments", "WriteOff", "INTEGER DEFAULT 0");
            Exec("CREATE TABLE IF NOT EXISTS ExpenseCategories(Name TEXT PRIMARY KEY, Sort INTEGER DEFAULT 0)");
            if (Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ExpenseCategories")) == 0)
            {
                string[] cats = { "إيجار", "كهرباء", "أمبير", "مياه", "إنترنت", "رواتب", "نقل", "صيانة", "ضيافة", "متفرقات" };
                for (int i = 0; i < cats.Length; i++) Exec("INSERT OR IGNORE INTO ExpenseCategories(Name,Sort) VALUES(@p0,@p1)", cats[i], i);
            }
            Exec("CREATE TABLE IF NOT EXISTS RecurringExpenses(Id INTEGER PRIMARY KEY AUTOINCREMENT, Category TEXT, Description TEXT NOT NULL, " +
                 "EveryMonths INTEGER NOT NULL DEFAULT 1, NextDue TEXT NOT NULL, PaidBy INTEGER DEFAULT 0, LastAmount REAL, Active INTEGER NOT NULL DEFAULT 1)");
            Exec("CREATE TABLE IF NOT EXISTS StockLosses(Id INTEGER PRIMARY KEY AUTOINCREMENT, Date TEXT NOT NULL, ProductId INTEGER NOT NULL, Name TEXT, " +
                 "Qty REAL NOT NULL, UnitCost REAL NOT NULL DEFAULT 0, Reason TEXT NOT NULL, Note TEXT, UserId INTEGER)");
            Exec("CREATE INDEX IF NOT EXISTS ix_stocklosses_date ON StockLosses(Date)");

            // الأصول الثابتة (Assets.cs): رفوف ومعدات تُضاف لرأس المال بسعر شرائها بالدولار، لا مصروفاً.
            // PaidBy: 0 = الصندوق، رقم شريك = من جيبه (إيداع رأس مال باسمه)، -1 = موجود قبل الاستلام. Status: active / sold / written_off.
            Exec("CREATE TABLE IF NOT EXISTS FixedAssets(Id INTEGER PRIMARY KEY AUTOINCREMENT, Date TEXT NOT NULL, Name TEXT NOT NULL, Qty REAL NOT NULL DEFAULT 1, " +
                 "Amount REAL NOT NULL, Currency TEXT NOT NULL DEFAULT 'SYP', Rate REAL NOT NULL, AmountUsd REAL NOT NULL, PaidBy INTEGER NOT NULL DEFAULT 0, Note TEXT, UserId INTEGER, " +
                 "Status TEXT NOT NULL DEFAULT 'active', DisposedAt TEXT, DisposeSyp REAL, DisposeRate REAL, DisposeNote TEXT, ClosingId INTEGER)");
            AddCol("PartnerMoves", "AssetId", "INTEGER");
            AddCol("CapitalSnapshots", "Assets", "REAL DEFAULT 0");

            // الإقفال الشهري (Closing.cs): لقطة Kind='closing' بالنقد المعدود + سطر في Closings بالحساب والقرار، وحركات الشركاء بـ ClosingId.
            // ExpMark: آخر رقم مصروف لحظة اللقطة (المصاريف بتاريخ بلا وقت، فتُفصل الفترات بالرقم لا بالتاريخ).
            AddCol("CapitalSnapshots", "ExpMark", "INTEGER");
            Exec("CREATE TABLE IF NOT EXISTS Closings(Id INTEGER PRIMARY KEY AUTOINCREMENT, Label TEXT NOT NULL, SnapshotId INTEGER NOT NULL, PrevSnapshotId INTEGER NOT NULL, " +
                 "FromAt TEXT NOT NULL, ToAt TEXT NOT NULL, Rate REAL, StartUsd REAL, EndUsd REAL, GrowthUsd REAL, DepositsUsd REAL, WithdrawalsUsd REAL, ProfitUsd REAL, " +
                 "CarriedInUsd REAL, DistributableUsd REAL, LossAction TEXT, CarryOutUsd REAL, AssetsSplitUsd REAL, CashComputed REAL, CashCounted REAL, " +
                 "Note TEXT, UserId INTEGER, CreatedAt TEXT, Void INTEGER DEFAULT 0, VoidReason TEXT)");
            // ربح المبيعات بالليرة لفترة الإقفال (للشرح بجانب الربح بالدولار): محفوظ وقت الاعتماد، NULL في إقفال أقدم من هذه الميزة
            foreach (var col in new[] { "PnlSales", "PnlCogs", "PnlExpenses", "PnlDamages", "PnlBadDebts", "PnlAssetLoss", "PnlCountDiff" }) AddCol("Closings", col, "REAL");

            // بضاعة بالقيمة (ValueGoods.cs): أصناف تُباع بالمبلغ (موالح، عرق بلدي، نبيذ) تُكتب قيمتها بسعر الشراء بدل عدّها.
            // ValueCounts لا تُحذف؛ تُلغى فقط (Void). Expected = المتوقع حسابياً لحظة الكتابة، DiffSyp = الفرق عنه (يدخل في ربح الفترة، 0 لقيمة البداية).
            Exec("CREATE TABLE IF NOT EXISTS ValueGroups(Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, Currency TEXT NOT NULL DEFAULT 'SYP', " +
                 "Active INTEGER NOT NULL DEFAULT 1, CreatedAt TEXT, UserId INTEGER)");
            Exec("CREATE TABLE IF NOT EXISTS ValueGroupItems(Id INTEGER PRIMARY KEY AUTOINCREMENT, ValueGroupId INTEGER NOT NULL, ProductId INTEGER NOT NULL UNIQUE)");
            Exec("CREATE TABLE IF NOT EXISTS ValueCounts(Id INTEGER PRIMARY KEY AUTOINCREMENT, ValueGroupId INTEGER NOT NULL, Kind TEXT NOT NULL, At TEXT NOT NULL, Value REAL NOT NULL, " +
                 "Expected REAL, Rate REAL NOT NULL, DiffSyp REAL NOT NULL DEFAULT 0, Note TEXT, UserId INTEGER, Void INTEGER NOT NULL DEFAULT 0, VoidReason TEXT, VoidAt TEXT, VoidBy INTEGER)");
            Exec("CREATE INDEX IF NOT EXISTS ix_valuecounts_group ON ValueCounts(ValueGroupId, At)");
            // تاريخ سعر الصرف: مبيعات الليرة لبند بالدولار تُحوَّل بسعر يومها
            Exec("CREATE TABLE IF NOT EXISTS RateHistory(Id INTEGER PRIMARY KEY AUTOINCREMENT, At TEXT NOT NULL, Rate REAL NOT NULL)");
            Exec("CREATE INDEX IF NOT EXISTS ix_ratehistory_at ON RateHistory(At)");
            NoteRate();

            // الصندوق اليومي (DailyCash.cs): عدّ الدرج مع إغلاق الوردية، ومبلغ الصباح، وحركات الخزنة. كل عملة في عمودها.
            // لا تُحذف؛ تُلغى فقط (Void). Flow = حركة النقد بين العدّين بنداً بنداً، وMarks = المجموع منذ البداية لحظة العدّ (CashParts.Text).
            // SafeMoves: Syp/Usd بإشارة أثرها على الخزنة. DayId = نُقل مع ذلك العدّ، NULL = نُقل خلال النهار.
            Exec("CREATE TABLE IF NOT EXISTS CashDays(Id INTEGER PRIMARY KEY AUTOINCREMENT, Machine TEXT, ShiftStart TEXT, At TEXT NOT NULL, " +
                 "BaseKind TEXT, BaseAt TEXT, BaseSyp REAL, BaseUsd REAL, BaseRate REAL, Rate REAL NOT NULL, Flow TEXT, MoveSyp REAL, MoveUsd REAL, " +
                 "StartSyp REAL, StartUsd REAL, First INTEGER NOT NULL DEFAULT 0, Expected REAL, CountSyp REAL NOT NULL, CountUsd REAL NOT NULL, Diff REAL, " +
                 "ToSafeSyp REAL, ToSafeUsd REAL, LeftSyp REAL NOT NULL, LeftUsd REAL NOT NULL, Marks TEXT NOT NULL, MoveMark INTEGER NOT NULL DEFAULT 0, " +
                 "MorningAt TEXT, MorningSyp REAL, MorningUsd REAL, MorningRate REAL, MorningDiff REAL, MorningBy INTEGER, " +
                 "Note TEXT, UserId INTEGER, Void INTEGER NOT NULL DEFAULT 0, VoidReason TEXT, VoidAt TEXT, VoidBy INTEGER)");
            Exec("CREATE TABLE IF NOT EXISTS SafeMoves(Id INTEGER PRIMARY KEY AUTOINCREMENT, At TEXT NOT NULL, Kind TEXT NOT NULL, Syp REAL NOT NULL DEFAULT 0, Usd REAL NOT NULL DEFAULT 0, " +
                 "Rate REAL, DayId INTEGER, Note TEXT, UserId INTEGER, Void INTEGER NOT NULL DEFAULT 0)");
            // شام كاش وسيريتل كاش يُعدّان مع الدرج، ومجموعهما (ECash) هو بند الرصيد في البضاعة بالقيمة. NULL: عدّ أقدم من هذه الميزة أو بلا بند رصيد.
            // ECashRef = قيمة البند التي كتبها هذا العدّ (ValueCounts). Conv = نقد صار رصيداً بلا فاتورة (+) أو العكس (−)، يُنقل بين النقد المحسوب والبند.
            foreach (var col in new[] { "ShamSyp", "SyrSyp", "ECashIn", "ECashOut", "ECashInMark", "ECashOutMark", "Conv" })
                AddCol("CashDays", col, "REAL NOT NULL DEFAULT 0");
            AddCol("CashDays", "ECash", "REAL"); AddCol("CashDays", "BaseECash", "REAL");
            AddCol("CashDays", "ECashGroup", "INTEGER"); AddCol("CashDays", "ECashRef", "INTEGER");
            // الإقفال الشهري يعدّهما أيضاً: المكتوب في Closings، وقيمة البند التي كتبها (ECashRef)، والتحويل الذي اكتشفه مع القيمة نفسها. NULL: إقفال بلا بند رصيد.
            AddCol("Closings", "ShamSyp", "REAL"); AddCol("Closings", "SyrSyp", "REAL"); AddCol("Closings", "ECashRef", "INTEGER");
            AddCol("ValueCounts", "Conv", "REAL NOT NULL DEFAULT 0");

            // فاتورة مشتريات بالليرة فيها أصناف مسعّرة بالدولار: سعر الصرف الذي حُسبت به كلفتها. Rate يبقى 1 لأن مبالغ الفاتورة بالليرة.
            AddCol("Purchases", "UsdRate", "REAL");

            // آخر مرة كُتب فيها مخزون الصنف باليد (شاشة الأصناف أو CSV): كالجرد، فبيع سريع قبلها لا ينقصه عند ربطه (PendingProducts.KnownAt)
            AddCol("Products", "StockSetAt", "TEXT");

            // الحد الأعلى للطلب المكتوب باليد (Shortages.cs). NULL: يُحسب من المبيع، 0 مع MinStock=0: الصنف لا يُطلب
            AddCol("Products", "MaxStock", "REAL");

            // اختصارات فاتورة البيع (رصيد، بذر، عرق بلدي بأحجامه): أول تشغيل فقط
            QuickKeys.Seed();

            // سجل التعديلات: آخر خطوة، بعد كل الترحيلات (المشغّلات تُبنى من أعمدة الجداول الحالية)
            Audit.Install();
        }
    }
}
