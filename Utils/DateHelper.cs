using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

using Adminbot.Telegram.Formatting;

namespace Adminbot.Utils
{
    static class DateHelper
    {
        /// <summary>Formats an already localized time with the Persian calendar for display.</summary>
        /// <param name="GregorianDate">Date and wall clock in the caller's chosen time zone, within the Persian calendar range.</param>
        /// <returns>Year, month and day followed by a 24-hour clock to the minute.</returns>
        /// <remarks>Does not convert UTC or select a time zone. Preserve the original timestamp for ordering.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">The date is outside the calendar's supported range.</exception>
        /// <example><code>var displayDate = localTime.ConvertToHijriShamsi();</code></example>
        public static string ConvertToHijriShamsi(this DateTime GregorianDate)
        {
            PersianCalendar pc = new PersianCalendar();
            return string.Format("{0:0000}/{1:00}/{2:00} - {3:00}:{4:00}",
                pc.GetYear(GregorianDate),
                pc.GetMonth(GregorianDate),
                pc.GetDayOfMonth(GregorianDate),
                GregorianDate.Hour,
                GregorianDate.Minute);
        }

        /// <summary>Formats a whole-toman value using the shared Persian Telegram currency helper.</summary>
        /// <param name="value">Monetary amount in whole Iranian toman.</param>
        /// <returns>Formatted <c>fa-IR</c> numeric text followed by <c> تومان</c>.</returns>
        public static string FormatCurrency(this long value) => TelegramHtml.FormatTomanFa(value);
    }
}
