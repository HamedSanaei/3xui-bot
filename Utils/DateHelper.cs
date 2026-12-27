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
        public static string ConvertToHijriShamsi(this DateTime GregorianDate)
        {
            // DateTime d = GregorianDate;
            // PersianCalendar pc = new PersianCalendar();
            // return string.Format("{0}/{1}/{2} - {3}:{4}", pc.GetYear(d), pc.GetMonth(d), pc.GetDayOfMonth(d), GregorianDate.Hour, GregorianDate.Minute);
            // //Console.WriteLine(string.Format("{0}/{1}/{2}", pc.GetYear(d), pc.GetMonth(d), pc.GetDayOfMonth(d)));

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