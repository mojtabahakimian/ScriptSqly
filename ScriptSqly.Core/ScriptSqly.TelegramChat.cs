using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// مستر کارکت (نسخه تحت وب): افرادی که ربات تلگرام شرکت را Start کرده و شماره خود را فرستاده اند (SAFIR_TELEGRAM_CHAT).
        /// متن زیر باید مو‌به‌مو با Server/Database/144-telegram-chat.sql در مخزن Safir یکی بماند. idempotent است.
        /// </summary>
        private static void TelegramChatScript(SqlConnection db)
        {
            ExecuteBatches(db, TelegramChatSql);
        }

        private const string TelegramChatSql = @"/* ═══════════════════════════════════════════════════════════════════
   تلگرام (مستر کارکت، نسخه تحت وب، مهاجرت ۱۴۴):

   • SAFIR_TELEGRAM_CHAT: هر کسی که ربات تلگرام شرکت را Start کرده و شماره خودش را با دکمه ربات فرستاده است.
     BOT_ID همان عدد پیش از «:» در توکن ربات است؛ با عوض شدن ربات، اتصال های ربات قبلی به کار نمی روند.
   • MOBILE شماره ای است که خود تلگرام تایید کرده (فقط شماره خود فرستنده پذیرفته می شود)، به شکل 09xxxxxxxxx.
     ارسال به یک شماره در تلگرام از همین ستون است.
   • ACTIVE = 0 یعنی فرد ربات را بسته یا /stop زده است؛ دیگر پیامی برایش نمی رود.
   • تنظیم ربات و گیرندگان گزارش های خطا در GENERAL_OPTIONS است (TELEGRAM_GATEWAY رمزشده و BUGREPORT_TELEGRAM_TO).

   idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'[dbo].[SAFIR_TELEGRAM_CHAT]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[SAFIR_TELEGRAM_CHAT] (
        [ID]          INT IDENTITY(1, 1) NOT NULL,
        [BOT_ID]      BIGINT         NOT NULL,
        [CHAT_ID]     BIGINT         NOT NULL,
        [MOBILE]      VARCHAR(20)    NULL,
        [TG_USERNAME] NVARCHAR(64)   NULL,
        [TG_NAME]     NVARCHAR(130)  NULL,
        [ACTIVE]      BIT            NOT NULL CONSTRAINT [DF_SAFIR_TELEGRAM_CHAT_ACTIVE] DEFAULT (1),
        [CRT]         DATETIME       NOT NULL CONSTRAINT [DF_SAFIR_TELEGRAM_CHAT_CRT] DEFAULT (GETDATE()),
        [UPDATED]     DATETIME       NULL,
        CONSTRAINT [PK_SAFIR_TELEGRAM_CHAT] PRIMARY KEY CLUSTERED ([ID])
    );
    CREATE UNIQUE INDEX [UX_SAFIR_TELEGRAM_CHAT_BOT_CHAT] ON [dbo].[SAFIR_TELEGRAM_CHAT] ([BOT_ID], [CHAT_ID]);
    CREATE INDEX [IX_SAFIR_TELEGRAM_CHAT_MOBILE] ON [dbo].[SAFIR_TELEGRAM_CHAT] ([BOT_ID], [MOBILE]);
END;
GO

PRINT N'تلگرام: جدول SAFIR_TELEGRAM_CHAT آماده شد.';
GO
";
    }
}
