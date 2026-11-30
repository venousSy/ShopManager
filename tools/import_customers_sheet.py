"""
Import the customers Google Sheet (exported .xlsx) into ShopManager's shop.db.

Decisions agreed with the user (2026-11-30):
  * every line of every customer tab -> CustomerLedger (date, البيان, debit, credit), in sheet row order (Seq = row)
  * lines with a description but no amount -> kept as notes with 0 / 0
  * 'ابراهيم اسمندر' line 'كندر يدفع عند البيع' 0.09 -> amount 0
  * tab 'روان  ام روان' (not in any list) -> ignored;  tab 'الانسة سوزان' (one empty row) -> nothing to import
  * 'الاء رصيد' keeps its existing opening balance 50 (no tab in the sheet)
  * 'زينة' (current list only, 140 معسل اسطورة, no tab) -> new customer with one undated line
  * customers only in the current list (with tabs) -> created
  * three sales from 30 Nov were typed in both places -> the program invoice stays, the sheet line is skipped:
        ابو الزين 'اندومي وكيك' 185 (sale 47), ابو جعفر 'دخان 5' 700 (sale 51), سليمان شبيب 'كابتن بلاك' 210 (sale 59)
    sale 59 was saved as paid cash but was really on credit -> Paid 0, Remaining 210
  * 'حالة الحساب' column of the current list -> Customers.Note
  * opening balances (from the 24 Nov CSV) are zeroed, except 'الاء رصيد'
  * the laptop was on Pacific time (UTC-8) while Syria is UTC+3: every full timestamp the program wrote
    gets +11 hours (once; guarded by Settings 'tz_fix_syria_done')
  * frozen flags are recalculated with the app's own rule (balance > 0 and no movement for freeze_days)

Usage: python import_sheet.py <sheet.xlsx> <shop.db> [--apply] [--report report.tsv]
Without --apply everything runs inside a transaction that is rolled back (dry run).
"""
import sys, re, datetime, sqlite3, argparse, openpyxl

sys.stdout.reconfigure(encoding="utf-8")
ap = argparse.ArgumentParser()
ap.add_argument("xlsx"); ap.add_argument("db")
ap.add_argument("--apply", action="store_true")
ap.add_argument("--report")
ap.add_argument("--skip-tz", action="store_true", help="do not shift program timestamps")
ap.add_argument("--sync-state", help="sync_state.json next to the exe: its ShiftStart gets the same +11h")
args = ap.parse_args()

LIST_CUR = "قائمة العملاء"                       # the list that is still being maintained (has the newest customers)
LIST_UPD = "قائمة العملاء - النسخة المحدّثة"      # the list the program's 132 customers came from
IGNORE_TABS = {"روان  ام روان", "الانسة سوزان"}
ZERO_LINES = {("ابراهيم اسمندر", "كندر يدفع عند البيع", 0.09)}
# (tab, description, amount, date prefix) -> program sale id that already holds this debt
DUPLICATES = {
    ("ابو الزين", "اندومي وكيك", 185.0, "2026-11-30"): 47,
    ("ابو جعفر", "دخان 5", 700.0, "2026-11-30"): 51,
    ("سليمان شبيب", "كابتن بلاك", 210.0, "2026-11-30"): 59,
}
SALE_TO_CREDIT = {59: ("سليمان شبيب", 210.0)}
KEEP_OPENING = {"الاء رصيد"}
LIST_ONLY = {"زينة": ("معسل اسطورة", 140.0)}     # list entries with a typed balance and no tab
TZ_HOURS = 11

problems = []        # anything here aborts the run
notes = []           # informational


def fail(msg):
    problems.append(msg)


wbf = openpyxl.load_workbook(args.xlsx, data_only=False)
wbv = openpyxl.load_workbook(args.xlsx, data_only=True)


def read_list(title):
    ws, wv = wbf[title], wbv[title]
    out = []
    for r in range(3, ws.max_row + 1):
        a = ws.cell(r, 1).value
        if a is None or str(a).strip() == "":
            continue
        c = ws.cell(r, 3).value
        m = re.search(r"SUM\('([^']+)'!C:C\)", str(c)) if isinstance(c, str) else None
        out.append({"row": r, "name": str(a).strip(), "tab": m.group(1) if m else None,
                    "val": wv.cell(r, 3).value, "status": wv.cell(r, 4).value})
    return out


cur_list, upd_list = read_list(LIST_CUR), read_list(LIST_UPD)
list_tabs = {}
for x in upd_list + cur_list:
    if x["tab"]:
        list_tabs.setdefault(x["tab"], x["name"])          # updated-list name wins (that is the program's name)
cur_by_name = {x["name"]: x for x in cur_list}

AR_TIME = re.compile(r"(\d{1,2}):(\d{2}):(\d{2})\s*(ص|م)\s+(\d{4})/0?/?(\d{1,2})/(\d{1,2})")


def parse_date(v):
    """-> 'YYYY-MM-DD HH:MM:SS' or None (caller carries the previous date forward)."""
    if isinstance(v, datetime.datetime):
        return v.strftime("%Y-%m-%d %H:%M:%S")
    if isinstance(v, str):
        m = AR_TIME.search(v)
        if m:
            h, mi, s, ampm, y, mo, d = m.groups()
            h = int(h) % 12 + (12 if ampm == "م" else 0)
            return f"{int(y):04d}-{int(mo):02d}-{int(d):02d} {h:02d}:{int(mi):02d}:{int(s):02d}"
    return None


def num(v):
    if isinstance(v, (int, float)) and not isinstance(v, bool):
        return float(v)
    if isinstance(v, str) and v.strip():
        try:
            return float(v.strip().replace(",", ""))
        except ValueError:
            fail(f"text in an amount cell: {v!r}")
    return None


# ---------- parse all tabs ----------
ledgers = {}          # tab -> list of rows
sheet_totals = {}     # tab -> SUM(C)-SUM(D) exactly as the sheet computes it
dup_hits = {k: 0 for k in DUPLICATES}
zero_hits = {k: 0 for k in ZERO_LINES}
carried = undated = 0
for ws in wbv.worksheets:
    t = ws.title
    if t in (LIST_CUR, LIST_UPD):
        continue
    if t in IGNORE_TABS:
        notes.append(f"ignored tab {t!r}")
        continue
    if t not in list_tabs:
        fail(f"tab {t!r} is not referenced by either customer list - ask the user")
        continue
    hdr = [ws.cell(4, k).value for k in (2, 3, 4)]
    if hdr != ["البيان", "قيمة الدين", "الدفعات"] and t != "زين عمارة":
        fail(f"unexpected header in {t!r}: {hdr}")
    rows, last_date, tot = [], None, 0.0
    for r in range(1, ws.max_row + 1):
        a, b, c, d = (ws.cell(r, k).value for k in (1, 2, 3, 4))
        if r < 5:      # title rows: the sheet's SUM(C:C) would still count a number here
            if any(isinstance(v, (int, float)) and not isinstance(v, bool) for v in (c, d)):
                fail(f"{t}!row{r} has a number above the data area")
            continue
        cn, dn = num(c), num(d)
        tot += (cn or 0) - (dn or 0)
        desc = str(b).strip() if b is not None else ""
        if desc == "" and cn is None and dn is None:
            continue
        date = parse_date(a)
        if date is None:
            if a not in (None, "") and not (isinstance(a, str) and a.strip() == ""):
                notes.append(f"{t}!A{r} not a date ({a!r}) -> previous date {last_date}")
            date = last_date
            if date is None:
                undated += 1
            else:
                carried += 1
        else:
            last_date = date
        debit, credit = cn or 0.0, dn or 0.0
        if debit < 0:                     # 'واصل بسكوتة تجريبية' -50 in the debt column = 50 received
            credit, debit = credit - debit, 0.0
            notes.append(f"{t}!row{r} negative debt {cn} -> payment {credit} ({desc})")
        if credit < 0:
            debit, credit = debit - credit, 0.0
            notes.append(f"{t}!row{r} negative payment {dn} -> debt {debit} ({desc})")
        key0 = (t, desc, round(debit, 4))
        if key0 in zero_hits:
            zero_hits[key0] += 1
            notes.append(f"{t}!row{r} {desc!r} {debit} -> 0 (user)")
            debit = 0.0
        dkey = next((k for k in DUPLICATES if k[0] == t and k[1] == desc and k[2] == debit and credit == 0
                     and (date or "").startswith(k[3])), None)
        if dkey:
            dup_hits[dkey] += 1
            notes.append(f"{t}!row{r} {desc!r} {debit} skipped: already program sale {DUPLICATES[dkey]}")
            continue
        rows.append({"seq": r, "date": date, "note": desc, "debit": debit, "credit": credit, "src": f"sheet:{t}!{r}"})
    ledgers[t] = rows
    sheet_totals[t] = tot

for k, n in dup_hits.items():
    if n != 1:
        fail(f"duplicate rule {k} matched {n} rows (expected exactly 1)")
for k, n in zero_hits.items():
    if n != 1:
        fail(f"zero rule {k} matched {n} rows (expected exactly 1)")
for x in cur_list + upd_list:
    if not x["tab"] and x["name"] not in LIST_ONLY and x["name"] not in KEEP_OPENING \
            and x["val"] not in (None, 0, 0.0):
        fail(f"list entry {x['name']!r} has a typed balance {x['val']} and no tab - ask the user")

# ---------- database ----------
con = sqlite3.connect(args.db, isolation_level=None)
con.execute("PRAGMA foreign_keys=OFF")
cur = con.cursor()
cur.execute("BEGIN IMMEDIATE")
q = lambda sql, *p: cur.execute(sql, p).fetchall()
one = lambda sql, *p: (cur.execute(sql, p).fetchone() or [None])[0]

# same DDL as Db.Init
cur.execute("CREATE TABLE IF NOT EXISTS CustomerLedger(Id INTEGER PRIMARY KEY AUTOINCREMENT, CustomerId INTEGER NOT NULL, Seq INTEGER, Date TEXT, "
            "Note TEXT, Debit REAL DEFAULT 0, Credit REAL DEFAULT 0, Source TEXT)")
cur.execute("CREATE INDEX IF NOT EXISTS ix_custledger_cust ON CustomerLedger(CustomerId, Seq)")
if "Note" not in [r[1] for r in q("PRAGMA table_info(Customers)")]:
    cur.execute("ALTER TABLE Customers ADD COLUMN Note TEXT")

if one("SELECT COUNT(*) FROM CustomerLedger WHERE Source LIKE 'sheet:%'"):
    cur.execute("ROLLBACK")
    print("PROBLEM: the sheet was already imported into this database - nothing changed")
    sys.exit(2)

# ---- 1. program timestamps +11h (once) ----
TS_COLS = [("Sales", "Date"), ("SaleReturns", "Date"), ("Purchases", "Date"), ("PurchaseReturns", "Date"),
           ("Payments", "Date"), ("Shifts", "StartAt"), ("Shifts", "EndAt")]
tz_done = one("SELECT V FROM Settings WHERE K='tz_fix_syria_done'")
shift_sync_state = False
if args.skip_tz:
    notes.append("timestamps NOT shifted (--skip-tz)")
elif tz_done:
    notes.append(f"timestamps already shifted on {tz_done}")
else:
    for tb, col in TS_COLS:
        n = cur.execute(f"UPDATE {tb} SET {col}=strftime('%Y-%m-%d %H:%M:%S', {col}, '+{TZ_HOURS} hours') "
                        f"WHERE length({col})=19").rowcount
        notes.append(f"+{TZ_HOURS}h on {tb}.{col}: {n} rows")
    ne = one("SELECT COUNT(*) FROM Expenses")
    if ne:
        notes.append(f"Expenses has {ne} rows with date only - not shifted")
    cur.execute("INSERT OR REPLACE INTO Settings(K,V) VALUES('tz_fix_syria_done', ?)",
                ((datetime.datetime.now(datetime.timezone.utc).replace(tzinfo=None) + datetime.timedelta(hours=3)).strftime("%Y-%m-%d %H:%M:%S"),))
    shift_sync_state = True

# ---- 2. customers: map tabs, create missing ----
prog = {n.strip(): i for i, n in q("SELECT Id, Name FROM Customers")}
created = []


def ensure_customer(name):
    if name in prog:
        return prog[name]
    cur.execute("INSERT INTO Customers(Name, OpeningBalance) VALUES(?, 0)", (name,))
    prog[name] = cur.lastrowid
    created.append(name)
    return prog[name]


tab_cust = {t: ensure_customer(list_tabs[t]) for t in ledgers}
for name, (desc, amt) in LIST_ONLY.items():
    x = cur_by_name.get(name)
    if not x or x["tab"] or abs((x["val"] or 0) - amt) > 1e-9:
        fail(f"list-only entry {name!r} changed in the sheet: {x}")
        continue
    ensure_customer(name)

# ---- 3. the duplicates: program sale must exist as expected ----
for k, sid in DUPLICATES.items():
    row = q("SELECT c.Name, s.Net, s.Paid, s.Remaining FROM Sales s JOIN Customers c ON c.Id=s.CustomerId WHERE s.Id=?", sid)
    if not row or row[0][0].strip() != list_tabs[k[0]] or abs(row[0][1] - k[2]) > 1e-9:
        fail(f"program sale {sid} does not match {k}: {row}")
for sid, (name, amt) in SALE_TO_CREDIT.items():
    row = q("SELECT c.Name, s.Net, s.Paid, s.Remaining FROM Sales s JOIN Customers c ON c.Id=s.CustomerId WHERE s.Id=?", sid)
    if row and row[0][0].strip() == name and abs(row[0][1] - amt) < 1e-9 and abs(row[0][2] - amt) < 1e-9:
        cur.execute("UPDATE Sales SET Paid=0, Remaining=Net WHERE Id=?", (sid,))
        notes.append(f"sale {sid} ({name} {amt}) changed from paid cash to credit")
    elif row and row[0][0].strip() == name and abs(row[0][3] - amt) < 1e-9:
        notes.append(f"sale {sid} already on credit")
    else:
        fail(f"sale {sid} is not the expected paid {name} {amt}: {row}")

# any OTHER program credit sale that might also be written in the sheet?
for sid, cname, date, net, rem in q("SELECT s.Id, c.Name, s.Date, s.Net, s.Remaining FROM Sales s JOIN Customers c ON c.Id=s.CustomerId"):
    if sid in DUPLICATES.values():
        continue
    tab = next((t for t, n in list_tabs.items() if n == cname.strip() and t in ledgers), None)
    if not tab:
        continue
    sd = datetime.datetime.strptime(date, "%Y-%m-%d %H:%M:%S")
    for x in ledgers[tab]:
        if x["date"] and abs(x["debit"] - net) < 1e-9:
            xd = datetime.datetime.strptime(x["date"], "%Y-%m-%d %H:%M:%S")
            if abs((xd - sd).total_seconds()) <= 3 * 3600:
                (fail if rem > 0 else notes.append)(
                    f"possible double entry: program sale {sid} {cname} {net} (remaining {rem}) at {date} vs sheet {x['src']} {x['note']!r} at {x['date']}")

# ---- 4. ledger rows ----
n_rows = 0
for t, rows in ledgers.items():
    cid = tab_cust[t]
    for x in rows:
        cur.execute("INSERT INTO CustomerLedger(CustomerId, Seq, Date, Note, Debit, Credit, Source) VALUES(?,?,?,?,?,?,?)",
                    (cid, x["seq"], x["date"], x["note"], x["debit"], x["credit"], x["src"]))
        n_rows += 1
for name, (desc, amt) in LIST_ONLY.items():
    if name in prog:
        cur.execute("INSERT INTO CustomerLedger(CustomerId, Seq, Date, Note, Debit, Credit, Source) VALUES(?,?,?,?,?,?,?)",
                    (prog[name], 1, None, desc, amt, 0.0, f"sheet:{LIST_CUR}!A{cur_by_name[name]['row']}"))
        n_rows += 1

# ---- 5. opening balances ----
for i, n, ob in q("SELECT Id, Name, OpeningBalance FROM Customers"):
    if n.strip() in KEEP_OPENING:
        continue
    cur.execute("UPDATE Customers SET OpeningBalance=0, OpeningDate=NULL WHERE Id=?", (i,))

# ---- 6. notes (حالة الحساب) ----
n_notes = 0
for x in cur_list:
    st = str(x["status"]).strip() if x["status"] is not None else ""
    if st and x["name"] in prog:
        cur.execute("UPDATE Customers SET Note=? WHERE Id=?", (st, prog[x["name"]]))
        n_notes += 1
    elif st:
        fail(f"status for unknown customer {x['name']!r}: {st!r}")

# ---- 7. balances, last movement, frozen flags (same SQL as Sql.CustBal / Sql.CustLast) ----
BAL = ("(IFNULL(c.OpeningBalance,0)"
       " + IFNULL((SELECT SUM(IFNULL(Debit,0)-IFNULL(Credit,0)) FROM CustomerLedger WHERE CustomerId=c.Id),0)"
       " + IFNULL((SELECT SUM(Remaining) FROM Sales WHERE CustomerId=c.Id),0)"
       " - IFNULL((SELECT SUM(Amount) FROM Payments WHERE PartyType='C' AND PartyId=c.Id),0)"
       " - IFNULL((SELECT SUM(DebtReduction) FROM SaleReturns WHERE CustomerId=c.Id),0))")
LAST = ("MAX(IFNULL((SELECT MAX(substr(Date,1,10)) FROM Sales WHERE CustomerId=c.Id),''),"
        "IFNULL((SELECT MAX(substr(IFNULL(Date,''),1,10)) FROM CustomerLedger WHERE CustomerId=c.Id),''),"
        "IFNULL((SELECT MAX(substr(Date,1,10)) FROM Payments WHERE PartyType='C' AND PartyId=c.Id),''),"
        "IFNULL((SELECT MAX(substr(Date,1,10)) FROM SaleReturns WHERE CustomerId=c.Id),''),"
        "IFNULL(c.OpeningDate,''))")
freeze_days = int(float(one("SELECT V FROM Settings WHERE K='freeze_days'") or 20)) or 20
today = (datetime.datetime.now(datetime.timezone.utc).replace(tzinfo=None) + datetime.timedelta(hours=3)).date()          # Syria
cutoff = (today - datetime.timedelta(days=freeze_days)).isoformat()
state = q(f"SELECT c.Id, c.Name, {BAL}, {LAST}, IFNULL(c.Frozen,0), c.FrozenDate FROM Customers c")
fr_new, fr_off, fr_kept = [], [], []
for i, n, bal, last, frozen, fdate in state:
    stale = bal > 0.0001 and last != "" and last <= cutoff
    if stale and not frozen:
        cur.execute("UPDATE Customers SET Frozen=1, FrozenDate=? WHERE Id=?", (today.isoformat(), i)); fr_new.append(n)
    elif not stale and frozen:
        cur.execute("UPDATE Customers SET Frozen=0, FrozenDate=NULL WHERE Id=?", (i,)); fr_off.append(n)
    elif stale:
        fr_kept.append(n)

# ---- 8. reconcile every customer against the sheet ----
bal_by_name = {n.strip(): (bal, last) for i, n, bal, last, f, fd in state}
lines = ["customer\ttab\tsheet_balance\tprogram_balance\tledger_lines\tlast_movement\tdiff"]
expected_total = 0.0
for t in ledgers:
    name = list_tabs[t]
    exp = sheet_totals[t]
    for (zt, zd, za) in ZERO_LINES:
        if zt == t:
            exp -= za
    got, last = bal_by_name[name]
    diff = round(got - exp, 6)
    if abs(diff) > 1e-6:
        fail(f"balance mismatch {name}: sheet {exp} program {got}")
    # also compare with the value the list itself shows
    lv = cur_by_name.get(name, {}).get("val")
    if lv is None:
        lv = next((x["val"] for x in upd_list if x["name"] == name), None)
    if isinstance(lv, (int, float)) and abs(lv - sheet_totals[t]) > 1e-6:
        fail(f"list value for {name} is {lv} but the tab sums to {sheet_totals[t]}")
    lines.append(f"{name}\t{t}\t{exp:.2f}\t{got:.2f}\t{len(ledgers[t])}\t{last}\t{diff}")
for name in list(LIST_ONLY) + sorted(KEEP_OPENING) + ["شركة هيلوكس", "علي احمد بوظة"]:
    if name in bal_by_name:
        got, last = bal_by_name[name]
        lines.append(f"{name}\t(no tab)\t\t{got:.2f}\t\t{last}\t")
pos_total = sum(b for b, l in bal_by_name.values() if b > 0)
neg = {n: b for n, (b, l) in bal_by_name.items() if b < -0.0001}

print(f"ledger rows inserted: {n_rows}   (dates carried forward from the line above: {carried}, no date at all: {undated})")
print(f"customers created: {created}")
print(f"notes set: {n_notes}")
print(f"frozen: newly {len(fr_new)} {fr_new}")
print(f"frozen: unfrozen {len(fr_off)} {fr_off}")
print(f"frozen: still frozen {len(fr_kept)}")
print(f"customers: {len(bal_by_name)}   total owed to the shop (positive balances): {pos_total:,.2f}   credits: {neg}")
for n_ in notes:
    print("note:", n_)
if args.report:
    with open(args.report, "w", encoding="utf-8-sig") as f:
        f.write("\n".join(lines) + "\n")
if problems:
    for p in problems:
        print("PROBLEM:", p)
    cur.execute("ROLLBACK")
    print("ROLLED BACK - nothing changed")
    sys.exit(2)
if args.apply:
    cur.execute("COMMIT")
    print("APPLIED")
    if shift_sync_state and args.sync_state:
        import json, os
        if os.path.exists(args.sync_state):
            raw = open(args.sync_state, encoding="utf-8-sig").read()
            st = json.loads(raw)
            ss = st.get("ShiftStart")
            if ss and len(ss) == 19:
                new = (datetime.datetime.strptime(ss, "%Y-%m-%d %H:%M:%S") + datetime.timedelta(hours=TZ_HOURS)).strftime("%Y-%m-%d %H:%M:%S")
                open(args.sync_state, "w", encoding="utf-8").write(raw.replace(f'"{ss}"', f'"{new}"', 1))
                print(f"sync_state.json ShiftStart {ss} -> {new}")
else:
    cur.execute("ROLLBACK")
    print("DRY RUN OK - rolled back")
