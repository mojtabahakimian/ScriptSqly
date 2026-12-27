using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// پیام در پرتال مشتری (مهاجرت ۱۴۶): MSG_KEY در SAFIR_PORTAL_CUST، شناسه پایدار گفتگوی هر مشتری با شرکت.
        /// خود پیام‌ها در دیتابیس گفتگو (SafirChat) هستند. هیچ ردیفی کم یا زیاد نمی‌شود.
        ///
        /// متن زیر باید مو‌به‌مو با Server/Database/146-portal-messages.sql در مخزن Safir یکی بماند. idempotent است.
        /// </summary>
        private static void PortalMessagesScript(SqlConnection db)
        {
            ExecuteBatches(db, PortalMessagesSql);
        }

        private const string PortalMessagesSql = @"/* ═══════════════════════════════════════════════════════════════════════════════════════════════
   پیام در پرتال مشتری (مهاجرت ۱۴۶): شناسه پایدار هر مشتری پرتال (Server/Portal/PortalMsgService).

   MSG_KEY — شناسه یکتای ردیف مشتری در SAFIR_PORTAL_CUST. گفتگوی او با شرکت با همین شناسه پیدا می‌شود، نه با کد حساب:
   کد حساب عوض می‌شود و کد حساب حذف‌شده دوباره به مشتری دیگری داده می‌شود. با این شناسه پیام‌ها دنبال همان مشتری
   می‌روند و مشتری تازه پیام‌های نفر قبلی را نمی‌بیند. در سال مالی جدید همراه ردیف کپی می‌شود.

   خود پیام‌ها و فایل‌ها در این دیتابیس نیستند؛ در دیتابیس گفتگو (SafirChat، جدول‌های PTL_*) هستند.
   روشن و خاموش بودن آن در SAFIR_PORTAL_CONFIG است (MSG_ON، MSG_SMS).
   idempotent است؛ ردیف‌های موجود فقط شناسه می‌گیرند.
   ═══════════════════════════════════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.SAFIR_PORTAL_CUST', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.SAFIR_PORTAL_CUST', N'MSG_KEY') IS NULL
    ALTER TABLE dbo.SAFIR_PORTAL_CUST ADD MSG_KEY UNIQUEIDENTIFIER NOT NULL CONSTRAINT DF_SAFIR_PORTAL_CUST_MSG_KEY DEFAULT (NEWID());
GO

IF COL_LENGTH(N'dbo.SAFIR_PORTAL_CUST', N'MSG_KEY') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_SAFIR_PORTAL_CUST_MSG_KEY' AND object_id = OBJECT_ID(N'dbo.SAFIR_PORTAL_CUST'))
    CREATE UNIQUE NONCLUSTERED INDEX UX_SAFIR_PORTAL_CUST_MSG_KEY ON dbo.SAFIR_PORTAL_CUST (MSG_KEY);
GO

PRINT N'پرتال مشتری: شناسه گفتگوی هر مشتری آماده شد.';
GO
";
    }
}
