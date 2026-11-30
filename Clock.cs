using System;

namespace ShopManager
{
    /// <summary>
    /// ساعة البرنامج: توقيت سوريا دائماً (UTC+3 طوال السنة منذ 2022)، مهما كانت المنطقة الزمنية في ويندوز.
    /// كل الكود يستعمل Clock.Now / Clock.Today بدل DateTime.Now / DateTime.Today،
    /// واستعلامات SQLite تستعمل date('now', SyriaOffset) بدل 'localtime'.
    /// </summary>
    public static class Clock
    {
        public const int OffsetHours = 3;
        public const string SqlOffset = "+3 hours";

        public static DateTime Now { get { return DateTime.SpecifyKind(DateTime.UtcNow.AddHours(OffsetHours), DateTimeKind.Unspecified); } }
        public static DateTime Today { get { return Now.Date; } }
    }
}
