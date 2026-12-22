using System;
using System.Globalization;

namespace ShopManager
{
    /// <summary>
    /// انضباط المبالغ. المبالغ تُخزَّن REAL، وأنصاص الليرة والقروش حقيقية (فاتورة 747.5، دفعة 105.5)، فلا تحويل لأرقام صحيحة. بدلاً من ذلك:
    ///   - كل مبلغ بالليرة يُقرَّب لقرشين قبل الحفظ (R)، وكل كلفة لستة أرقام عشرية (Cost)، فلا تُحفظ بقايا الحساب (91.50000000000001).
    ///   - المقارنات بهامش نصف قرش (Zero / Pos)، فلا يصير فرق حساب صغير ديناً أو رصيداً.
    ///   - العرض يُظهر الكسر إن وُجد (F): 747.5 تظهر 747.5 لا 748، و750 تظهر 750.
    /// </summary>
    public static class Money
    {
        /// <summary>نصف قرش: ما دونه صفر.</summary>
        public const double Eps = 0.005;
        /// <summary>نفس الهامش للـ SQL (مثل Bal > 0.005).</summary>
        public const string SqlEps = "0.005";
        /// <summary>تنسيق العرض: فاصل الآلاف، والكسر حتى قرشين إن وُجد.</summary>
        public const string Format = "#,0.##";

        /// <summary>مبلغ بالليرة (أو بالدولار في الفواتير): لقرشين.</summary>
        public static double R(double v) { return Math.Round(v, 2, MidpointRounding.AwayFromZero); }

        /// <summary>كلفة القطعة (قد تكون 0.347083$): لستة أرقام عشرية، تزيل بقايا الحساب فقط.</summary>
        public static double Cost(double v) { return Math.Round(v, 6, MidpointRounding.AwayFromZero); }

        public static bool Zero(double v) { return Math.Abs(v) < Eps; }

        /// <summary>موجب فعلاً (ليس بقايا حساب).</summary>
        public static bool Pos(double v) { return v >= Eps; }

        /// <summary>للعرض والطباعة: 1,234 أو 747.5 أو 2.22. الصفر الصغير (‎-0.001) يظهر 0.</summary>
        public static string F(double v)
        {
            if (Zero(v)) v = 0;
            return v.ToString(Format, CultureInfo.CurrentCulture);
        }

        /// <summary>رصيد زبون بالكلام بدل إشارة السالب (تنقلب بجانب العربية): "50 ل.س (عليه)" أو "50 ل.س (له عندنا)".</summary>
        public static string CustBal(double bal)
        {
            return Pos(bal) ? F(bal) + " ل.س (عليه)" : Pos(-bal) ? F(-bal) + " ل.س (له عندنا)" : "0 ل.س";
        }

        /// <summary>
        /// أكبر مبلغ يُقبل في خانة يكتبها المستخدم (دفعة، مدفوع، مبلغ صنف مفتوح، خصم من الدين).
        /// باركود من 13 رقماً دخل خانة مبلغ صار دفعة بـ 6,215,261,012,011 (2026-12-03). أكبر دفعة حقيقية حينها 4,340.
        /// </summary>
        public const double MaxEntry = 10000000;

        public static bool TooBig(double v) { return Math.Abs(v) > MaxEntry; }

        public static string TooBigText(double v)
        {
            return "المبلغ " + F(v) + " كبير بشكل غير منطقي (الحد " + F(MaxEntry) + ").\nغالباً دخل باركود في خانة المبلغ. اكتب المبلغ الصحيح.";
        }

        /// <summary>تنسيق Excel للمبلغ: بلا فاصلة عشرية للعدد الصحيح، وبالكسر إن وُجد.</summary>
        public static string ExcelFormat(double v) { return Math.Abs(v - Math.Round(v)) < Eps ? "#,##0" : "#,##0.##"; }
    }
}
