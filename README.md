# Adminbot

[معماری مصوب](docs/architecture/overview.md) · [نقشهٔ راه](docs/refactoring/ROADMAP.md) · [وضعیت پیشرفت](docs/refactoring/PROGRESS.md) · [راهنمای توسعه](CONTRIBUTING.md)

`Adminbot` یک ربات تلگرامی مدیریت فروش، شارژ کیف پول، ساخت و تمدید اکانت‌های `3x-ui` و مدیریت کاربران است. این پروژه با `ASP.NET Core` و `Entity Framework Core` ساخته شده و برای سناریوهای فروش سرویس، پرداخت آنلاین و مدیریت پنل‌های `XUI` طراحی شده است.

## قابلیت‌ها

- ساخت و تمدید اکانت‌های نسخه جدید پنل `3x-ui`
- پشتیبانی از سرویس‌های حجمی و پلن‌های نامحدود با مصرف منصفانه
- ساخت اکانت نامحدود با شروع اعتبار از اولین اتصال
- ذخیره متادیتای کامل سفارش داخل `comment` اکانت پنل
- شارژ کیف پول کاربران از طریق پرداخت آنلاین
- پرداخت ارز دیجیتال با `NOWPayments`
- پرداخت ریالی با `HooshPay`
- دریافت و اعتبارسنجی `IPN` برای پرداخت‌ها
- جلوگیری از شارژ دوباره یک پرداخت تاییدشده
- بررسی دستی وضعیت پرداخت از داخل ربات
- مدیریت موجودی کیف پول کاربران
- مسیرهای مدیریتی برای ادمین‌ها و همکاران
- لاگ فعالیت کاربران و لاگ پرداخت‌ها
- پشتیبانی از ساخت انبوه اکانت
- پشتیبانی از QR Code برای لینک اشتراک

## پرداخت‌ها

### `HooshPay`

پرداخت ریالی `HooshPay` در مسیر شارژ کیف پول فعال است. هنگام ساخت فاکتور، کارمزد درگاه با مقدار زیر از کاربر دریافت می‌شود:

```json
{
  "fee_mode": "buyer"
}
```

مسیر دریافت وب‌هوک:

```text
https://payment.tofanservice.ir/hooshpay-ipn
```

کلیدهای لازم در فایل `Data/configuration.json`:

```json
{
  "hooshPayApiKey": "",
  "hooshPayIpnSecretKey": "",
  "hooshPayBaseUrl": "https://pay.hooshnet.com",
  "hooshPayIpnUrl": "https://payment.tofanservice.ir/hooshpay-ipn",
  "hooshPayReturnUrl": ""
}
```

### `NOWPayments`

پرداخت ارز دیجیتال از طریق `NOWPayments` انجام می‌شود و وضعیت پرداخت از طریق `IPN` یا بررسی دستی داخل ربات قابل پیگیری است.

## دیتابیس‌ها

پروژه از دو دیتابیس جدا استفاده می‌کند:

- `users.db`
  برای وضعیت کاربران ربات، پرداخت‌ها و اطلاعات جریان خرید
- `credentials.db`
  برای موجودی و اطلاعات اصلی کاربران

پاداش‌های دعوت، وضعیت پردازش و کلیدهای idempotency آن‌ها فقط در `users.db` ذخیره می‌شوند.
مدل و schema دیتابیس `credentials.db` برای قابلیت دعوت تغییر نمی‌کند.

## دعوت از دوستان در ربات‌های Owned

سیستم referral بین تمام owned botها مشترک است. هر کاربر تلگرام فقط یک معرف دارد، معرف اول قابل تغییر نیست،
خودمعرفی مجاز نیست و tenant botها در این سیستم شرکت نمی‌کنند. تنظیمات کامل و بدون مقدار پنهان:

```json
{
  "referral": {
    "enabled": true,
    "minimumEligiblePaymentAmountToman": 100000,
    "firstPayment": {
      "referrerRewardPercent": 20,
      "referredRewardPercent": 10,
      "referredMinimumRewardToman": 50000,
      "referredMaximumRewardToman": 0
    },
    "subsequentPayments": {
      "referrerRewardPercent": 10
    }
  }
}
```

پرداخت‌های کمتر از حداقل، پرداخت موقت، tenant، شارژ دستی، هدیه، کیف پول سایت و پرداخت ناموفق اولین پرداخت
واجدشرایط را مصرف نمی‌کنند. فایل نمونه بدون secret در `Data/configuration.example.json` قرار دارد.
فایل نمونه فقط یک قالب توضیحی است و فهرست کامل کلیدها نیست. هرگز فایل `Data/configuration.json` تولید را بر اساس آن هرس (prune) نکنید و با `jq` از فهرست کلیدها بازسازی نکنید؛ کلیدهای ضروری مثل `xuiV3ApiBaseUrl` و `loggerChannel` حذف می‌شوند و بات دیگر نمی‌تواند به پنل وصل شود یا لاگ بفرستد.
تمام کلیدهای بخش `referral` حتی در حالت غیرفعال باید صریحاً در کانفیگ وجود داشته باشند؛ نبودن هر کلید در startup خطا می‌دهد.

## تنظیمات مهم

در قالب فعلی، تنظیمات اصلی در مسیر زیر است. برای استفاده از [قالب چندفایلی](docs/configuration/README.md) ابتدا برابری دو قالب را بررسی کنید؛ نیازی به تغییر فایل‌های فعلی نیست.

```text
Data/configuration.json
```

تنظیمات مهم:

- `botToken`
- `loggerChannel`
- `backupChannel`
- `xuiV3ApiBaseUrl`
- `xuiV3ApiToken`
- `xuiV3SubLinkBaseUrl`
- `xuiV3ServicePlansPath`
- `nowPaymentApiKey`
- `nowpaymentIpnUrl`
- `hooshPayApiKey`
- `hooshPayIpnSecretKey`
- `hooshPayIpnUrl`
- `referral`

اعتبارسنجی کانال جوین اجباری پیش از روشن‌شدن فروشگاه، با توکن همان ربات انجام می‌شود؛ خاموش‌بودن فروشگاه مانع این بررسی نیست و به‌تنهایی مجوز ارسال پیام یا شروع دریافت آپدیت نمی‌دهد.

خطاهای طولانیِ تنظیم قیمت‌گذاری در پیام ویرایشگر کامل نمایش داده می‌شوند؛ alert دکمه از سقف ۲۰۰ کاراکتر تلگرام عبور نمی‌کند. قیمت‌گذاری دستی ناقص فعال نمی‌شود و پیش‌نویس برای اصلاح باقی می‌ماند.

## پلن‌های سرویس

پلن‌های سرویس نسخه ۳ در فایل زیر نگهداری می‌شوند:

```text
Data/xui-v3-service-plans.json
```

در پلن‌های نامحدود:

- حجم قابل انتخاب توسط کاربر نیست
- مقدار مصرف منصفانه از `fairUsageGb` خوانده می‌شود
- تعداد کاربر مجاز از `maxUsers` خوانده می‌شود
- مدت اعتبار از `days` خوانده می‌شود
- اعتبار با مقدار منفی `expiryTime` به پنل ارسال می‌شود تا از اولین اتصال شروع شود

## اجرا

از ریشهٔ مخزن، ابتدا نسخهٔ Release را بسازید و مشخصات آن را بدون اتصال به تلگرام ببینید:

```bash
dotnet restore Adminbot.sln
dotnet build Adminbot.sln -c Release --no-restore
dotnet run --project src/Adminbot.Host/Adminbot.Host.csproj -c Release --no-build -- --release-info
```

تنها میزبان اجرایی `Adminbot.Host` است. اجرای دستور زیر، برخلاف بررسی بالا، سرویس واقعی را راه‌اندازی می‌کند. برای توسعه از تنظیمات و داده‌های آزمایشی جداگانه استفاده کنید و نمونهٔ دوم را با همان توکن‌ها یا دیتابیس اجرا نکنید.

```bash
dotnet run --project src/Adminbot.Host/Adminbot.Host.csproj -c Release --no-build
```

[آزمون‌ها و انتشار لینوکس](CONTRIBUTING.md#verify-this-checkout) · [راهنمای استقرار و بازگشت](docs/deployment.md)

## نکات امنیتی

- فایل `Data/configuration.json` شامل secretهاست و نباید در مخزن عمومی منتشر شود.
- کلیدهای `HooshPay`، `NOWPayments` و توکن ربات تلگرام را در محیط امن نگهداری کنید.
- قبل از انتشار عمومی، مسیرهای پرداخت، دامنه‌ها و callbackها را با محیط production خود هماهنگ کنید.
