using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// مستر کارکت (نسخه تحت وب): سابقه انتقال همه‌ی برگه‌ها به دیتای دو (SAFIR_DATA2_LOG).
        /// متن زیر باید مو‌به‌مو با Server/Database/143-data2-log.sql در مخزن Safir یکی بماند. idempotent است.
        /// </summary>
        private static void Data2LogScript(SqlConnection db)
        {
            ExecuteBatches(db, Data2LogSql);
        }

        private const string Data2LogSql = @"/* ═══════════════════════════════════════════════════════════════════
   سابقه انتقال به دیتای دو (مستر کارکت، نسخه تحت وب، مهاجرت ۱۴۳):

   • SAFIR_DATA2_LOG: هر ارسال موفق یک سطر دارد و پاک نمی شود. SRC_KIND نوع برگه است: زیر ۱۰۰ همان TAG سربرگ HEAD_LST،
     ۱۰۱ خزانه (PGET_HED)، ۱۰۲ سند (DEED_HED) و ۱۰۳ فرمول ساخت (HEAD_MANF).
   • SRC_CRT و TARGET_CRT هویت برگه اند: شماره ای که حذف و دوباره ساخته شود، برگه دیگری است. اخطار ارسال تکراری از همین
     جدول است. RESEND یعنی کاربر اخطار را دیده و باز هم فرستاده است.
   • سابقه نسخه قبلی از SAFIR_DATA2_LINK (مهاجرت ۱۴۱) یک بار، هنگام ساخت جدول، منتقل می شود؛ آن جدول دیگر به کار نمی رود.

   idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'[dbo].[SAFIR_DATA2_LOG]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[SAFIR_DATA2_LOG] (
        [ID]             INT IDENTITY(1, 1) NOT NULL,
        [SRC_KIND]       INT            NOT NULL,
        [SRC_NUMBER]     FLOAT          NOT NULL,
        [SRC_NUMBER1]    FLOAT          NULL,
        [SRC_DATE]       BIGINT         NULL,
        [SRC_CRT]        DATETIME       NULL,
        [PARTY]          NVARCHAR(200)  NULL,
        [AMOUNT]         FLOAT          NULL,
        [TARGET_DB]      NVARCHAR(128)  NOT NULL,
        [TARGET_NUMBER]  FLOAT          NOT NULL,
        [TARGET_NUMBER1] FLOAT          NULL,
        [TARGET_CRT]     DATETIME       NULL,
        [RESEND]         BIT            NOT NULL CONSTRAINT [DF_SAFIR_DATA2_LOG_RESEND] DEFAULT (0),
        [USERCO]         INT            NULL,
        [USER_NAME]      NVARCHAR(40)   NULL,
        [CRT]            DATETIME       NOT NULL CONSTRAINT [DF_SAFIR_DATA2_LOG_CRT] DEFAULT (GETDATE()),
        CONSTRAINT [PK_SAFIR_DATA2_LOG] PRIMARY KEY CLUSTERED ([ID])
    );
    CREATE INDEX [IX_SAFIR_DATA2_LOG_SRC] ON [dbo].[SAFIR_DATA2_LOG] ([SRC_KIND], [SRC_NUMBER], [TARGET_DB]);

    IF OBJECT_ID(N'[dbo].[SAFIR_DATA2_LINK]', N'U') IS NOT NULL AND OBJECT_ID(N'[dbo].[HEAD_LST]', N'U') IS NOT NULL
        INSERT INTO [dbo].[SAFIR_DATA2_LOG] (SRC_KIND, SRC_NUMBER, SRC_NUMBER1, SRC_DATE, SRC_CRT, AMOUNT, TARGET_DB, TARGET_NUMBER, TARGET_NUMBER1, TARGET_CRT, USERCO, USER_NAME, CRT)
        SELECT l.SRC_TAG, l.SRC_NUMBER, ISNULL(h.NUMBER1, l.SRC_NUMBER), h.DATE_N, l.SRC_CRT, l.AMOUNT, l.TARGET_DB, l.TARGET_NUMBER, l.TARGET_NUMBER1, l.TARGET_CRT, l.USERCO, l.USER_NAME, l.CRT
        FROM [dbo].[SAFIR_DATA2_LINK] l
        LEFT JOIN [dbo].[HEAD_LST] h ON h.NUMBER = l.SRC_NUMBER AND h.TAG = l.SRC_TAG AND ISNULL(h.CRT, 0) = ISNULL(l.SRC_CRT, 0)
        ORDER BY l.CRT;
END;
GO

PRINT N'سابقه انتقال به دیتای دو: جدول SAFIR_DATA2_LOG آماده شد.';
GO
";
    }
}
