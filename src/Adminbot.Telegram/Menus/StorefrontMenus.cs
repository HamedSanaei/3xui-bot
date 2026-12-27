using System.Text;
using Adminbot.Telegram.Formatting;
using Telegram.Bot.Types.ReplyMarkups;

namespace Adminbot.Telegram.Menus;

/// <summary>
/// Pure builders for owned-bot and tenant-storefront home menus, account-management keyboards, welcome text, and
/// owned feature summaries.
/// </summary>
/// <remarks>
/// These builders perform no authorization, database reads, or Telegram transport I/O. Callers supply the current
/// role, live global switch, and storefront approval flags already resolved by their own authorization boundaries.
/// </remarks>
public static class StorefrontMenus
{
    /// <summary>Builds the owned-bot customer home reply keyboard or the minimal <c>/start</c> fallback inside a tenant context.</summary>
    /// <param name="isTenantFallback">True when shared payment inquiry executes under a tenant bot context and must only offer <c>/start</c>.</param>
    /// <param name="renewAction">Exact owned renewal button label.</param>
    /// <param name="connectionGuideCommand">Shared connection-guide reply label.</param>
    /// <param name="versionMenuCommand">Shared product-version history reply label.</param>
    /// <returns>A resized two-column owned home keyboard, or the single-button tenant <c>/start</c> return keyboard.</returns>
    /// <remarks>
    /// Owned regular customers and colleagues share this six-row two-column layout. Tenant fallback prevents shared
    /// payment inquiry from exposing owned wallet or referral actions in a storefront chat.
    /// </remarks>
    /// <example><code>var markup = StorefrontMenus.BuildOwnedHomeKeyboard(false, "🔄 تمدید اکانت", "📲 راهنمای اتصال", "🆕 تغییرات ربات");</code></example>
    public static ReplyKeyboardMarkup BuildOwnedHomeKeyboard(
        bool isTenantFallback,
        string renewAction,
        string connectionGuideCommand,
        string versionMenuCommand)
    {
        if (isTenantFallback)
            return new ReplyKeyboardMarkup(new[] { new KeyboardButton[] { "/start" } }) { ResizeKeyboard = true };

        var rows = new[]
        {
            new KeyboardButton[] { "💳خرید اکانت جدید", "💰شارژ حساب کاربری" },
            new KeyboardButton[] { "📋 تعرفه‌ها", "📒 تراکنش‌های من" },
            new KeyboardButton[] { "⚙️ مدیریت اکانت", renewAction },
            new KeyboardButton[] { "🌟اکانت تست", "🎁 دعوت از دوستان" },
            new KeyboardButton[] { "💻 ارتباط با ادمین", "🏠منو" },
            new KeyboardButton[] { connectionGuideCommand, versionMenuCommand }
        };

        return new ReplyKeyboardMarkup(rows) { ResizeKeyboard = true };
    }

    /// <summary>Builds the owned super-admin home keyboard including read-only product release history.</summary>
    /// <param name="versionMenuCommand">Shared product-version history reply label.</param>
    /// <returns>Navigation keyboard; presence of buttons never grants administrative authorization.</returns>
    /// <example><code>var adminKeyboard = StorefrontMenus.BuildOwnedAdminHomeKeyboard("🆕 تغییرات ربات");</code></example>
    public static ReplyKeyboardMarkup BuildOwnedAdminHomeKeyboard(string versionMenuCommand) =>
        new(new[]
        {
            new[] { new KeyboardButton("➕ Create New Account") },
            new[] { new KeyboardButton("🔄 Renew Existing Account") },
            new[] { new KeyboardButton("ℹ️ Get Account Info") },
            new[] { new KeyboardButton("🗽 Admin") },
            new[] { new KeyboardButton("📑 Menu"), new KeyboardButton(versionMenuCommand) }
        });

    /// <summary>
    /// Builds the owned-bot account-management submenu by packing role- and switch-eligible actions into two-column rows.
    /// </summary>
    /// <param name="isColleague"><c>true</c> when the authenticated customer profile has colleague privileges.</param>
    /// <param name="downloadsEnabled">Live global latest-client-download availability at render time.</param>
    /// <param name="walletViewAction">Owned wallet-view reply label.</param>
    /// <param name="renewAction">Owned renewal reply label.</param>
    /// <param name="myConfigsAction">Owned my-configs reply label.</param>
    /// <param name="tutorialsAction">Owned miscellaneous-tutorials reply label.</param>
    /// <param name="appleApnCommand">Apple APN profile generator reply label.</param>
    /// <param name="downloadCommand">Shared client-download reply label, included only when <paramref name="downloadsEnabled"/> is true.</param>
    /// <param name="ownerMenuButton">Colleague storefront-owner panel label, included only when <paramref name="isColleague"/> is true.</param>
    /// <returns>A resized, one-time reply keyboard packed two buttons per row with at most one final singleton row.</returns>
    /// <remarks>Visibility filtering runs before pairing so optional buttons never create sparse middle rows.</remarks>
    public static ReplyKeyboardMarkup BuildOwnedAccountManagementKeyboard(
        bool isColleague,
        bool downloadsEnabled,
        string walletViewAction,
        string renewAction,
        string myConfigsAction,
        string tutorialsAction,
        string appleApnCommand,
        string downloadCommand,
        string ownerMenuButton)
    {
        var buttons = new List<KeyboardButton>(13)
        {
            walletViewAction, renewAction,
            myConfigsAction, "🔎 جستجوی اکانت",
            tutorialsAction, appleApnCommand
        };

        // Apply visibility before pairing so optional actions cannot leave full-width rows in the middle.
        if (downloadsEnabled)
            buttons.Add(downloadCommand);

        buttons.Add("حذف اکانت های منقضی");
        buttons.Add(isColleague ? "📌 قابلیت‌های ربات" : "🤝 درخواست همکاری");
        if (!isColleague)
            buttons.Add("📌 قابلیت‌های ربات");
        buttons.Add("💳خرید اکانت جدید");
        if (isColleague)
        {
            buttons.Add("💰شارژ حساب کاربری");
            buttons.Add(ownerMenuButton);
        }

        buttons.Add("منوی اصلی");
        return new ReplyKeyboardMarkup(buttons.Chunk(2)) { ResizeKeyboard = true, OneTimeKeyboard = true };
    }

    /// <summary>Builds the inline shortcut shown immediately after an owned renewal starts.</summary>
    /// <param name="myAccountsCallback">Existing owned account-list callback payload.</param>
    /// <returns>Single-button inline keyboard that lists the sender's accounts inside the active renewal flow.</returns>
    public static InlineKeyboardMarkup BuildOwnedRenewStartKeyboard(string myAccountsCallback) =>
        new(new[] { new[] { InlineKeyboardButton.WithCallbackData("اکانت های من", myAccountsCallback) } });

    /// <summary>Builds the tenant customer home reply keyboard for one storefront's freshly resolved capabilities.</summary>
    /// <param name="walletApproved"><c>true</c> only when the exact storefront satisfies both super-admin grant and owner opt-in.</param>
    /// <param name="downloadsEnabled">Live global latest-client-download availability at render time.</param>
    /// <param name="connectionGuideCommand">Shared connection-guide reply label.</param>
    /// <param name="versionMenuCommand">Shared product-version history reply label.</param>
    /// <param name="appleApnCommand">Apple APN profile generator reply label.</param>
    /// <param name="downloadCommand">Shared client-download reply label, included only when <paramref name="downloadsEnabled"/> is true.</param>
    /// <returns>A resized tenant home keyboard preserving all customer labels and optional wallet/download rows.</returns>
    public static ReplyKeyboardMarkup BuildTenantHomeKeyboard(
        bool walletApproved,
        bool downloadsEnabled,
        string connectionGuideCommand,
        string versionMenuCommand,
        string appleApnCommand,
        string downloadCommand)
    {
        var rows = new List<KeyboardButton[]>
        {
            new KeyboardButton[] { "💳 خرید اکانت", "📋 تعرفه‌ها" },
            new KeyboardButton[] { "اکانت‌های من", "🔄 تمدید اکانت" },
            new KeyboardButton[] { "جستجوی اکانت", connectionGuideCommand },
            new KeyboardButton[] { "🌟اکانت تست", "💬 پشتیبانی" },
            new KeyboardButton[] { versionMenuCommand }
        };

        if (walletApproved)
            rows.Add(new KeyboardButton[] { "💰 کیف پول", "📒 تراکنش‌های من" });

        if (downloadsEnabled)
            rows.Add(new KeyboardButton[] { appleApnCommand, downloadCommand });
        else
            rows.Add(new KeyboardButton[] { appleApnCommand });

        return new ReplyKeyboardMarkup(rows) { ResizeKeyboard = true };
    }

    /// <summary>Builds the HTML-safe storefront home welcome text for one tenant bot.</summary>
    /// <param name="customWelcome">Optional owner-configured welcome text; escaped before HTML rendering.</param>
    /// <param name="brandName">Optional storefront brand display name used when <paramref name="customWelcome"/> is blank.</param>
    /// <param name="username">Optional storefront bot username fallback when both custom welcome and brand name are blank.</param>
    /// <returns>HTML-formatted Persian welcome message ready for <c>ParseMode.Html</c>.</returns>
    public static string BuildTenantWelcomeHtml(string? customWelcome, string? brandName, string? username)
    {
        var welcome = string.IsNullOrWhiteSpace(customWelcome)
            ? $"به فروشگاه {brandName ?? username} خوش آمدید."
            : customWelcome;

        return $"{TelegramHtml.Encode(welcome)}\n\nبرای خرید اکانت یا دیدن تعرفه‌ها از دکمه‌های پایین استفاده کنید.";
    }

    /// <summary>Builds the owned-bot capabilities guide in Telegram HTML for regular customers or colleagues.</summary>
    /// <param name="isColleague"><c>true</c> for the colleague section; <c>false</c> for the cooperation-request section.</param>
    /// <returns>HTML-formatted Persian capabilities overview safe for <c>ParseMode.Html</c>.</returns>
    public static string BuildOwnedCapabilitiesHtml(bool isColleague)
    {
        var roleText = isColleague ? "همکار" : "کاربر عادی";
        var builder = new StringBuilder();

        builder.AppendLine("📌 <b>قابلیت‌های مهم ربات</b>");
        builder.AppendLine();
        builder.AppendLine($"نوع حساب شما: <code>{TelegramHtml.Encode(roleText)}</code>");
        builder.AppendLine();
        builder.AppendLine("با این ربات می‌توانید:");
        builder.AppendLine();
        builder.AppendLine("🛒 <b>خرید اکانت</b>");
        builder.AppendLine("انتخاب سرویس نت عادی، نت ملی یا نامحدود با مصرف منصفانه، تعداد اکانت و ثبت کامنت اختصاصی.");
        builder.AppendLine();
        builder.AppendLine("📋 <b>تعرفه‌های داینامیک</b>");
        builder.AppendLine("تعرفه‌ها همیشه بر اساس نوع حساب شما، یعنی کاربر عادی یا همکار، نمایش داده می‌شود.");
        builder.AppendLine();
        builder.AppendLine("👤 <b>مدیریت اکانت‌ها و کانفیگ‌ها</b>");
        builder.AppendLine("مشاهده کانفیگ‌های من، صفحه‌بندی همه اکانت‌ها، جستجو، جزئیات، تمدید، حذف تکی و تغییر لینک.");
        builder.AppendLine();
        builder.AppendLine("🔎 <b>جستجوی سریع</b>");
        builder.AppendLine("جستجو با نام اکانت، بخشی از کامنت یا UUID کامل کانفیگ.");
        builder.AppendLine();
        builder.AppendLine("🔄 <b>تمدید سریع و تغییر لینک</b>");
        builder.AppendLine("دکمه تمدید مستقیماً در صفحه اصلی و مدیریت اکانت‌ها در دسترس است؛ می‌توانید نام/کانفیگ را بفرستید یا از دکمه «اکانت های من» اکانت را انتخاب کنید. تغییر لینک هم در صورت لو رفتن اطلاعات اکانت در دسترس است.");
        builder.AppendLine();
        builder.AppendLine("⏰ <b>هشدار انقضا</b>");
        builder.AppendLine("برای اکانت‌های قابل تمدید، ۷ روز، ۳ روز و ۱ روز قبل از انقضا پیام یادآوری همراه با دکمه تمدید ارسال می‌شود.");
        builder.AppendLine();
        builder.AppendLine("🧹 <b>حذف اکانت‌های منقضی</b>");
        builder.AppendLine("نمایش و حذف یکجای اکانت‌هایی که حجم یا زمان آن‌ها تمام شده است.");
        builder.AppendLine();
        builder.AppendLine("💰 <b>کیف پول، شارژ و تراکنش‌ها</b>");
        builder.AppendLine("مشاهده کیف پول و تاریخچه تراکنش‌ها و شارژ از درگاه‌های مرکزی فعال شامل HooshPay، Tetraminator، UniquePay، AtlasPay و NOWPayments. اگر نمایش مستقیم اطلاعات پرداخت از سمت AtlasPay برای فروشگاه فعال باشد، شماره‌کارت، صاحب کارت، بانک و مبلغ دقیق تومان/ریال داخل همین ربات نمایش داده می‌شود؛ لینک AtlasPay نیز برای ارسال رسید یا رفع مشکل تأیید باقی می‌ماند.");
        builder.AppendLine();
        builder.AppendLine("🌟 <b>اکانت تست</b>");
        builder.AppendLine("دریافت تست دوره‌ای برای بررسی کیفیت سرویس‌ها، در صورت داشتن شرایط.");
        builder.AppendLine();
        builder.AppendLine("📥 <b>دانلود نرم‌افزارهای پیشنهادی</b>");
        builder.AppendLine("از زیرمنوی مدیریت اکانت، آخرین نسخه مناسب کلاینت‌های Windows و Android و لینک iOS را دریافت می‌کنید؛ این گزینه وقتی مدیر قابلیت دانلود را فعال کرده باشد نمایش داده می‌شود.");
        builder.AppendLine();
        builder.AppendLine("📱 <b>ساخت پروفایل APN آیفون برای IPv6</b>");
        builder.AppendLine("از زیرمنوی مدیریت اکانت، اپراتور همراه اول، ایرانسل، رایتل یا شاتل موبایل را انتخاب می‌کنید و فایل mobileconfig همیشه به‌صورت IPv4 + IPv6 ساخته می‌شود؛ برای APN سفارشی هم فقط خود APN را وارد می‌کنید و سؤال جداگانه‌ای برای نوع IP یا نام پروفایل وجود ندارد.");
        builder.AppendLine();
        builder.AppendLine("🎁 <b>دعوت از دوستان</b>");
        builder.AppendLine("دریافت لینک معرفی، مشاهده آمار دعوت و دریافت پاداش طبق قوانین فعال سیستم.");

        if (isColleague)
        {
            builder.AppendLine();
            builder.AppendLine("💎 <b>امکانات همکاران</b>");
            builder.AppendLine("قیمت همکار، ساخت چند اکانت در یک سفارش و دسترسی سریع به اکانت‌ها با شماره اکانت.");
            builder.AppendLine("فعالسازی ربات فروشگاهی اختصاصی، خرید و تمدید با درگاه‌های مرکزی فعال، کیف پول یا کارت‌به‌کارت همکار.");
            builder.AppendLine("کیف پول مشتری فروشگاه فقط پس از اعطای مجوز سوپرادمین و فعال‌سازی صریح مالک همان Tenant قابل استفاده است.");
            builder.AppendLine("مدیریت آموزش‌های فروشگاه، پیام عمومی فقط به مشتریان همان tenant، گزارش سفارش‌ها، آمار روزانه و ثبت سود یا کسر هزینه در ledger.");
        }
        else
        {
            builder.AppendLine();
            builder.AppendLine("🤝 <b>درخواست همکاری</b>");
            builder.AppendLine("اگر فروش هفتگی شما به حد نصاب برسد، می‌توانید از بخش مدیریت اکانت درخواست همکاری ثبت کنید.");
        }

        builder.AppendLine();
        builder.AppendLine("📋 <b>دستورهای عمومی و اکانت</b>");
        builder.AppendLine();
        builder.AppendLine("🔹 <code>/start</code>");
        builder.AppendLine("شروع مجدد ربات، پاک کردن وضعیت موقت کاربر و برگشت به منوی اصلی.");
        builder.AppendLine();
        builder.AppendLine("🔹 <code>/refresh</code>");
        builder.AppendLine("تازه‌سازی ربات، پاک کردن وضعیت موقت و برگشت به منوی اصلی؛ با همان رفتار دستور /start.");
        builder.AppendLine();
        builder.AppendLine("🔹 <code>/renew_EMAIL</code>");
        builder.AppendLine("شروع تمدید اکانت با نام اکانت یا همان ایمیل.");
        builder.AppendLine("مثال:");
        builder.AppendLine("<code>/renew_vniaccXXXXX</code>");
        builder.AppendLine();
        builder.AppendLine("🔹 <code>/enable_EMAIL</code>");
        builder.AppendLine("فعال کردن اکانت با نام اکانت یا ایمیل.");
        builder.AppendLine("ابتدا از پنل نسخه ۳ انجام می‌شود و در صورت نیاز مسیر قدیمی نسخه ۲ بررسی می‌شود.");
        builder.AppendLine("مثال:");
        builder.AppendLine("<code>/enable_vniaccXXXXX</code>");
        builder.AppendLine();
        builder.AppendLine("🔹 <code>/disable_EMAIL</code>");
        builder.AppendLine("غیرفعال کردن اکانت با نام اکانت یا ایمیل.");
        builder.AppendLine("ابتدا از پنل نسخه ۳ انجام می‌شود و در صورت نیاز مسیر قدیمی نسخه ۲ بررسی می‌شود.");
        builder.AppendLine("مثال:");
        builder.AppendLine("<code>/disable_vniaccXXXXX</code>");
        builder.AppendLine();
        builder.AppendLine("🔹 <code>/account_NUMBER</code>");
        builder.AppendLine("جستجوی اکانت همکار بر اساس شماره اکانت.");
        builder.AppendLine("این دستور فقط برای همکاران فعال است.");
        builder.AppendLine("مثال:");
        builder.AppendLine("<code>/account_34</code>");
        builder.AppendLine();
        builder.AppendLine("همچنین می‌توانید فقط عدد اکانت را بدون پیشوند ارسال کنید:");
        builder.AppendLine("<code>34</code>");
        builder.AppendLine();
        builder.AppendLine("برای شروع، از دکمه‌های پایین صفحه استفاده کنید.");
        return builder.ToString();
    }
}
