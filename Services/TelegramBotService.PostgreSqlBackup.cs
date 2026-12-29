using Adminbot.Domain;
using Adminbot.Domain.Access;
using Adminbot.Domain.Logging;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

/// <summary>Private platform administration of the PostgreSQL dump clock, never a tenant backup route.</summary>
public partial class TelegramBotService
{
    /// <summary>Entry in the owned administrator reply keyboard.</summary>
    private const string BackupPanelAction = "🗄 زمان‌بندی بکاپ";

    /// <summary>Global clock supplied only on the PostgreSQL engine.</summary>
    private readonly PostgreSqlBackupSchedule _backupSchedule;

    /// <summary>Displays or changes the global dump clock from a private owned administrator chat.</summary>
    /// <param name="client">Current owned Telegram transport, used for the control message only.</param>
    /// <param name="message">Private incoming command or callback panel; null on inaccessible callbacks.</param>
    /// <param name="callback">Optional inline action. Authorization always uses the actual sender.</param>
    /// <param name="token">Update cancellation for the Telegram control response.</param>
    /// <returns>True when the backup namespace was consumed, even on denial.</returns>
    /// <remarks>Only the server dispatcher selects a destination. No user, path, channel or provider can be passed here.</remarks>
    private async Task<bool> HandleBackupPanelAsync(ITelegramBotClient client, Message message,
        CallbackQuery callback, CancellationToken token)
    {
        if (callback == null ? message?.Text is not (BackupPanelAction or "/pgbackup")
            : callback.Data?.StartsWith("pgbk:", StringComparison.Ordinal) != true) return false;
        var actor = callback?.From ?? message?.From;
        if (message == null || actor == null || actor.IsBot ||
            !BotOwnershipKindParser.TryParse(BotContextAccessor.CurrentBotType, out var kind) ||
            !TelegramAccessPolicy.CanAccessPrivateOwnedSuperAdminControl(kind, message.Chat.Type == ChatType.Private,
                message.Chat.Id, actor.Id, _appConfig.AdminsUserIds))
        {
            if (callback != null) await SafeAnswerCallbackQueryAsync(client, callback.Id, "دسترسی ندارید.", true, cancellationToken: token);
            return true;
        }
        if (_backupSchedule == null)
        {
            const string inactive = "موتور فعلی SQLite است. زمان‌بندی فایل dump بعد از فعال‌سازی PostgreSQL در دسترس است.";
            if (callback == null) await client.SendMessage(message.Chat.Id, inactive, cancellationToken: token);
            else await SafeAnswerCallbackQueryAsync(client, callback.Id, inactive, true, cancellationToken: token);
            return true;
        }
        if (callback != null)
        {
            var parts = callback.Data.Split(':');
            var changed = false;
            try
            {
                changed = parts.Length == 3 && Guid.TryParseExact(parts[1], "N", out var revision)
                    && _backupSchedule.Change(revision, parts[2]);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await SafeAnswerCallbackQueryAsync(client, callback.Id, "ذخیرهٔ تنظیمات انجام نشد.", true, cancellationToken: token);
                return true;
            }
            await SafeAnswerCallbackQueryAsync(client, callback.Id, changed ? "درخواست ثبت شد." :
                "پنل به‌روز شد؛ تغییری ثبت نشد.", false, cancellationToken: token);
        }
        var panel = BackupPanel(_backupSchedule.Current);
        if (callback == null)
            await client.SendMessage(message.Chat.Id, panel.Text, replyMarkup: panel.Buttons, cancellationToken: token);
        else
        {
            try
            {
                await client.EditMessageText(message.Chat.Id, message.MessageId, panel.Text,
                    replyMarkup: panel.Buttons, cancellationToken: token);
            }
            catch (Telegram.Bot.Exceptions.ApiRequestException ex) when (
                TenantBotService.ISTELEGRAMMESSAGENOTMODIFIED(ex.ErrorCode, ex.Message)) { }
        }
        return true;
    }

    /// <summary>Builds revision-bound interval buttons and Tehran-time delivery evidence.</summary>
    /// <param name="state">Immutable schedule from shared Data, without archive or destination details.</param>
    /// <returns>Plain control text and a closed callback keyboard for authorized admins only.</returns>
    /// <remarks>Manual requests do not enable a paused schedule. Refresh never queues an upload.</remarks>
    internal static (string Text, InlineKeyboardMarkup Buttons) BackupPanel(BackupTiming state)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");
        string Stamp(DateTime? utc) => utc is DateTime value
            ? TimeZoneInfo.ConvertTimeFromUtc(value, zone).ToString("yyyy-MM-dd HH:mm") : "—";
        InlineKeyboardButton Button(string text, string key) =>
            InlineKeyboardButton.WithCallbackData(text, $"pgbk:{state.Revision:N}:{key}");
        var interval = state.Hours == 0 ? "متوقف" : $"هر {state.Hours} ساعت";
        return ($"🗄 بکاپ PostgreSQL\n\n🕒 برنامه: {interval}\n✅ آخرین ارسال موفق: {Stamp(state.LastUtc)}\n" +
            $"📅 نوبت بعدی: {Stamp(state.NextUtc)} (به وقت تهران)\n" +
            (state.Failed ? "⏳ ارسال قبلی هنوز تأیید نشده است.\n" : "") +
            "\nفایل .dump فقط به کانال بکاپ فعلی ارسال می‌شود. بکاپ فوری، برنامهٔ متوقف را فعال نمی‌کند.",
            new InlineKeyboardMarkup(new[]
            {
                new[] { Button("۱ ساعت", "1"), Button("۳ ساعت", "3"), Button("۶ ساعت", "6") },
                new[] { Button("۱۲ ساعت", "12"), Button("۲۴ ساعت", "24") },
                new[] { Button("⏸ توقف زمان‌بندی", "0"), Button("📤 بکاپ فوری", "now") },
                new[] { Button("🔄 تازه‌سازی", "refresh") }
            }));
    }
}
