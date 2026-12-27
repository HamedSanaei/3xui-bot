using System.Globalization;
using Adminbot.Telegram.Formatting;
using Telegram.Bot.Types.ReplyMarkups;

namespace Adminbot.Telegram.Payments;

/// <summary>
/// Pure customer-facing Tetraminator invoice guidance and keyboard builder shared by owned and tenant bots.
/// </summary>
/// <remarks>
/// Both links belong to the same single provider invoice. This builder performs no invoice creation, persistence,
/// settlement, or authorization check.
/// </remarks>
public static class TetraminatorPresentation
{
    /// <summary>Customer guidance shown on first delivery and redisplay without implying two invoices.</summary>
    public const string Guidance = "برای پرداخت این فاکتور، فقط از یکی از لینک‌های زیر استفاده کنید و از پرداخت مجدد همان فاکتور خودداری کنید.";

    /// <summary>Builds bot-then-online payment buttons followed by inquiry and optional tenant return controls.</summary>
    /// <param name="paymentLink">Optional provider bot URL; blank omits this button.</param>
    /// <param name="gatewayLink">Optional online gateway URL; blank omits this button.</param>
    /// <param name="checkCallback">Existing owned or tenant inquiry callback, never an authorization grant.</param>
    /// <param name="returnCallback">Optional storefront return callback; owned flows pass <c>null</c>.</param>
    /// <returns>Inline keyboard preserving both routes in provider field order.</returns>
    /// <example><code>var markup = TetraminatorPresentation.BuildKeyboard(botUrl, gatewayUrl, "tmchk_12");</code></example>
    public static InlineKeyboardMarkup BuildKeyboard(
        string? paymentLink,
        string? gatewayLink,
        string checkCallback,
        string? returnCallback = null)
    {
        var rows = new List<InlineKeyboardButton[]>();
        if (!string.IsNullOrWhiteSpace(paymentLink))
            rows.Add(new[] { InlineKeyboardButton.WithUrl("🤖 پرداخت از طریق ربات", paymentLink.Trim()) });
        if (!string.IsNullOrWhiteSpace(gatewayLink))
            rows.Add(new[] { InlineKeyboardButton.WithUrl("🌐 پرداخت از طریق درگاه آنلاین", gatewayLink.Trim()) });
        rows.Add(new[] { InlineKeyboardButton.WithCallbackData("بررسی وضعیت پرداخت", checkCallback) });
        if (!string.IsNullOrWhiteSpace(returnCallback))
            rows.Add(new[] { InlineKeyboardButton.WithCallbackData("بازگشت به فروشگاه", returnCallback) });
        return new InlineKeyboardMarkup(rows);
    }
}

/// <summary>
/// Pure customer-facing AtlasPay direct-card and fallback payment message and keyboard builders.
/// </summary>
/// <remarks>
/// Formats only ephemeral provider-returned values for Telegram display. Never persists card details, alters payment
/// totals, or authorizes settlement.
/// </remarks>
public static class AtlasPayPresentation
{
    private static readonly TimeZoneInfo TehranTimeZone = ResolveTehranTimeZone();

    /// <summary>Ephemeral direct-card fields returned by AtlasPay order creation.</summary>
    /// <param name="CardNumber">Exact 16-digit destination card number.</param>
    /// <param name="CardHolderName">Optional card holder display name.</param>
    /// <param name="BankName">Optional destination bank name.</param>
    /// <param name="TotalAmountToman">Exact provider payable total in Iranian toman including fee.</param>
    /// <param name="PaymentDeadlineAt">Provider payment deadline timestamp.</param>
    /// <param name="TrackingCode">Optional provider tracking code.</param>
    public sealed record DirectPaymentView(
        string CardNumber,
        string? CardHolderName,
        string? BankName,
        long TotalAmountToman,
        DateTimeOffset PaymentDeadlineAt,
        string? TrackingCode);

    /// <summary>Builds the direct card-to-card HTML message using the exact provider total.</summary>
    /// <param name="payment">Ephemeral direct-card payment details returned by AtlasPay.</param>
    /// <returns>HTML-formatted Persian instructions ready for <c>ParseMode.Html</c>.</returns>
    public static string BuildDirectPaymentText(DirectPaymentView payment)
    {
        ArgumentNullException.ThrowIfNull(payment);
        var toman = payment.TotalAmountToman.ToString("0", CultureInfo.InvariantCulture);
        var rial = (payment.TotalAmountToman * 10m).ToString("0", CultureInfo.InvariantCulture);
        var deadline = FormatTehranShamsiDeadline(payment.PaymentDeadlineAt);
        var lines = new List<string>
        {
            "💳 <b>اطلاعات پرداخت مستقیم اطلس‌پی</b>",
            "",
            $"💰 مبلغ دقیق: <code>{TelegramHtml.Encode(toman)} تومان</code>",
            $"💵 معادل بانکی: <code>{TelegramHtml.Encode(rial)} ریال</code>",
            $"💳 شماره‌کارت: <code>{TelegramHtml.Encode(payment.CardNumber)}</code>"
        };

        if (!string.IsNullOrWhiteSpace(payment.CardHolderName))
            lines.Add($"👤 به نام: <b>{TelegramHtml.Encode(payment.CardHolderName)}</b>");
        if (!string.IsNullOrWhiteSpace(payment.BankName))
            lines.Add($"🏦 بانک: <b>{TelegramHtml.Encode(payment.BankName)}</b>");

        lines.Add($"⏱ مهلت پرداخت: <code>{TelegramHtml.Encode(deadline)}</code>");
        if (!string.IsNullOrWhiteSpace(payment.TrackingCode))
            lines.Add($"🔖 شماره پیگیری: <code>{TelegramHtml.Encode(payment.TrackingCode)}</code>");

        lines.Add("");
        lines.Add("🚨 <b>مهم: مبلغ را دقیقاً و ریال‌به‌ریال واریز کنید.</b>");
        lines.Add($"اگر اپ بانکی مبلغ را به ریال می‌گیرد، دقیقاً <code>{TelegramHtml.Encode(rial)} ریال</code> وارد کنید.");
        lines.Add("حتی <b>۱ تومان</b> کمتر یا بیشتر، رند کردن مبلغ یا تغییر رقم آخر می‌تواند تأیید خودکار را با مشکل مواجه کند.");
        lines.Add("این مبلغ نهایی است و کارمزد اطلس‌پی داخل آن محاسبه شده؛ چیزی به آن اضافه یا از آن کم نکنید.");
        lines.Add("");
        lines.Add("✅ پس از واریز حدود ۲ دقیقه برای تأیید خودکار صبر کنید.");
        lines.Add("اگر تأیید خودکار انجام نشد، از دکمه «ارسال رسید / مشکل در تأیید» استفاده کنید.");

        return string.Join("\n", lines);
    }

    /// <summary>Builds the link-only fallback HTML message when direct card display is not enabled for the merchant.</summary>
    /// <param name="totalAmountToman">Exact provider payable total in Iranian toman.</param>
    /// <param name="paymentDeadlineAtUtc">Optional UTC payment deadline; <c>null</c> displays <c>نامشخص</c>.</param>
    /// <param name="trackingCode">Optional provider tracking code.</param>
    /// <returns>HTML-formatted fallback guidance ready for <c>ParseMode.Html</c>.</returns>
    public static string BuildLinkFallbackText(long totalAmountToman, DateTime? paymentDeadlineAtUtc, string? trackingCode)
    {
        var deadline = paymentDeadlineAtUtc.HasValue
            ? FormatTehranShamsiDeadline(new DateTimeOffset(
                DateTime.SpecifyKind(paymentDeadlineAtUtc.Value, DateTimeKind.Utc)))
            : "نامشخص";
        var lines = new List<string>
        {
            "⚠️ <b>پیش از پرداخت لطفاً موارد زیر را با دقت بررسی کنید:</b>",
            "",
            BuildExactAmountWarning(totalAmountToman),
            $"⏱ مهلت پرداخت: <code>{TelegramHtml.Encode(deadline)}</code>"
        };
        if (!string.IsNullOrWhiteSpace(trackingCode))
            lines.Add($"🔖 شماره پیگیری: <code>{TelegramHtml.Encode(trackingCode.Trim())}</code>");
        lines.Add("");
        lines.Add("شماره‌کارت مقصد داخل صفحه اطلس‌پی نمایش داده می‌شود. پس از واریز، اگر تأیید خودکار انجام نشد همان صفحه برای ارسال رسید در دسترس است.");
        return string.Join("\n", lines);
    }

    /// <summary>Builds the exact provider-total warning for link-only fallback flows.</summary>
    /// <param name="totalAmountToman">Exact provider payable total in Iranian toman.</param>
    /// <returns>HTML warning block showing exact toman and rial figures.</returns>
    public static string BuildExactAmountWarning(long totalAmountToman)
    {
        var toman = totalAmountToman.ToString("0", CultureInfo.InvariantCulture);
        var rial = (totalAmountToman * 10m).ToString("0", CultureInfo.InvariantCulture);
        return $"💰 مبلغ دقیق قابل پرداخت: <code>{TelegramHtml.Encode(toman)} تومان</code>\n" +
               $"💵 مبلغ دقیق بانکی: <code>{TelegramHtml.Encode(rial)} ریال</code>\n\n" +
               "🚨 <b>مبلغ را دقیقاً و ریال‌به‌ریال واریز کنید.</b>\n" +
               $"اگر اپ بانکی مبلغ را به ریال می‌گیرد، دقیقاً <code>{TelegramHtml.Encode(rial)} ریال</code> وارد کنید.\n" +
               "حتی ۱ تومان اختلاف یا رند کردن مبلغ می‌تواند تأیید خودکار را با مشکل مواجه کند.";
    }

    /// <summary>Builds AtlasPay inline controls; direct-card mode demotes the link to receipt/recovery fallback.</summary>
    /// <param name="customerStartLink">Optional provider payment/receipt URL.</param>
    /// <param name="checkCallback">Optional payment-status inquiry callback.</param>
    /// <param name="directCard"><c>true</c> for direct-card label; <c>false</c> for link-payment label.</param>
    /// <returns>Inline keyboard preserving existing button labels and order.</returns>
    public static InlineKeyboardMarkup BuildKeyboard(string? customerStartLink, string? checkCallback, bool directCard)
    {
        var rows = new List<InlineKeyboardButton[]>();
        if (!string.IsNullOrWhiteSpace(customerStartLink))
        {
            rows.Add(new[]
            {
                InlineKeyboardButton.WithUrl(
                    directCard ? "🧾 ارسال رسید / مشکل در تأیید" : "💳 پرداخت با اطلس‌پی | کارمزد ۱۲٪ | ریالی",
                    customerStartLink)
            });
        }

        if (!string.IsNullOrWhiteSpace(checkCallback))
            rows.Add(new[] { InlineKeyboardButton.WithCallbackData("🔄 بررسی وضعیت پرداخت", checkCallback) });

        return new InlineKeyboardMarkup(rows);
    }

    /// <summary>Formats an AtlasPay UTC deadline as a Solar Hijri date in Tehran local time.</summary>
    /// <param name="deadline">Provider payment deadline timestamp.</param>
    /// <returns>Formatted <c>yyyy/MM/dd - HH:mm (ساعت تهران)</c> deadline string.</returns>
    public static string FormatTehranShamsiDeadline(DateTimeOffset deadline)
    {
        var tehran = TimeZoneInfo.ConvertTime(deadline, TehranTimeZone);
        var local = tehran.DateTime;
        var calendar = new PersianCalendar();
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{calendar.GetYear(local):0000}/{calendar.GetMonth(local):00}/{calendar.GetDayOfMonth(local):00} - {tehran:HH:mm} (ساعت تهران)");
    }

    /// <summary>Resolves the Tehran timezone across Linux and Windows hosts, falling back to fixed UTC+03:30.</summary>
    /// <returns>Resolved Tehran <see cref="TimeZoneInfo"/>.</returns>
    private static TimeZoneInfo ResolveTehranTimeZone()
    {
        foreach (var id in new[] { "Asia/Tehran", "Iran Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }

        // Iran has used a fixed UTC+03:30 offset since abolishing DST in 2022.
        return TimeZoneInfo.CreateCustomTimeZone(
            "TehranFallback",
            TimeSpan.FromMinutes(210),
            "Tehran",
            "Tehran");
    }
}
