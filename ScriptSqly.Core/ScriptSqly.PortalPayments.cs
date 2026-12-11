using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// پرتال مشتری Safir (۱۳۲): جدول SAFIR_PORTAL_PAY — چک صیادی و فیش واریزی که مشتری در پرتال ثبت می کند و کاربر شرکت تایید یا رد می کند.
        /// متن زیر باید مو‌به‌مو با Server/Database/132-portal-payments.sql در مخزن Safir یکی بماند. idempotent است.
        /// </summary>
        private static void PortalPaymentsScript(SqlConnection db)
        {
            ExecuteBatches(db, PortalPaymentsSql);
        }

        private const string PortalPaymentsSql = @"/* ═══════════════════════════════════════════════════════════════════
   پرتال مشتری (Server/Portal/PortalPayService): مشتری خودش چک صیادی یا فیش واریزی ثبت می کند.

   SAFIR_PORTAL_PAY — هر ردیف یک درخواست مشتری که کاربر شرکت تایید یا رد می کند.
   KIND        ۱ چک، ۲ فیش واریزی
   STATUS      ۰ در انتظار بررسی، ۱ تایید و ثبت در خزانه، ۲ رد، ۳ در حال ثبت (قفل کوتاه هنگام تایید)
   SAYADI      شناسه ۱۶ رقمی صیاد (چک)؛ SAYAD_CHECK: NULL بررسی نشده، ۱ استعلام درست، ۰ استعلام ناجور، ۲ سرویس در دسترس نبود
   DUE_DATE    سررسید چک یا تاریخ واریز فیش (شمسی عددی)
   DEST_HES    حساب بانکی شرکت که فیش به آن واریز شده
   FILE_DATA   عکس چک یا فیش (jpg یا png)
   TREASURY_ID خزانه ای که با تایید ساخته شد (PGET_HED.ID)؛ سند همان خزانه است.
   یک شناسه صیاد یا یک شماره پیگیری روی یک حساب فقط یک بار در انتظار یا تایید شده می ماند (فهرست یکتای فیلتردار).
   هیچ جدول موجودی دست نمی خورد؛ idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'[dbo].[SAFIR_PORTAL_PAY]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[SAFIR_PORTAL_PAY] (
        [ID]           BIGINT         IDENTITY(1,1) NOT NULL,
        [HES]          NVARCHAR(100)  NOT NULL,
        [MOBILE]       NVARCHAR(20)   NULL,
        [KIND]         TINYINT        NOT NULL,
        [STATUS]       TINYINT        NOT NULL CONSTRAINT [DF_SAFIR_PORTAL_PAY_STATUS] DEFAULT (0),
        [AMOUNT]       FLOAT          NOT NULL,
        [DUE_DATE]     BIGINT         NOT NULL,
        [SAYADI]       NVARCHAR(16)   NULL,
        [SERIAL]       NVARCHAR(30)   NULL,
        [BANK]         INT            NULL,
        [BRANCH_CODE]  INT            NULL,
        [BRANCH_NAME]  NVARCHAR(50)   NULL,
        [OWNER_NAME]   NVARCHAR(190)  NULL,
        [ACCOUNT_NO]   NVARCHAR(50)   NULL,
        [TRACK_NO]     NVARCHAR(50)   NULL,
        [DEST_HES]     NVARCHAR(60)   NULL,
        [NOTE]         NVARCHAR(300)  NULL,
        [FILE_DATA]    VARBINARY(MAX) NULL,
        [FILE_EXT]     NVARCHAR(10)   NULL,
        [SAYAD_CHECK]  TINYINT        NULL,
        [SAYAD_MSG]    NVARCHAR(400)  NULL,
        [SAYAD_AT]     DATETIME       NULL,
        [REVIEW_UID]   INT            NULL,
        [REVIEW_AT]    DATETIME       NULL,
        [REVIEW_NOTE]  NVARCHAR(300)  NULL,
        [TREASURY_ID]  INT            NULL,
        [IP]           NVARCHAR(64)   NULL,
        [CRT]          DATETIME       NOT NULL CONSTRAINT [DF_SAFIR_PORTAL_PAY_CRT] DEFAULT (GETDATE()),
        CONSTRAINT [PK_SAFIR_PORTAL_PAY] PRIMARY KEY CLUSTERED ([ID])
    );
END;
GO

IF OBJECT_ID(N'[dbo].[SAFIR_PORTAL_PAY]', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_PORTAL_PAY_HES' AND object_id = OBJECT_ID(N'[dbo].[SAFIR_PORTAL_PAY]'))
    CREATE NONCLUSTERED INDEX [IX_SAFIR_PORTAL_PAY_HES] ON [dbo].[SAFIR_PORTAL_PAY] ([HES], [CRT]);
GO

IF OBJECT_ID(N'[dbo].[SAFIR_PORTAL_PAY]', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_PORTAL_PAY_STATUS' AND object_id = OBJECT_ID(N'[dbo].[SAFIR_PORTAL_PAY]'))
    CREATE NONCLUSTERED INDEX [IX_SAFIR_PORTAL_PAY_STATUS] ON [dbo].[SAFIR_PORTAL_PAY] ([STATUS], [CRT]);
GO

IF OBJECT_ID(N'[dbo].[SAFIR_PORTAL_PAY]', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_SAFIR_PORTAL_PAY_SAYADI' AND object_id = OBJECT_ID(N'[dbo].[SAFIR_PORTAL_PAY]'))
    CREATE UNIQUE NONCLUSTERED INDEX [UX_SAFIR_PORTAL_PAY_SAYADI] ON [dbo].[SAFIR_PORTAL_PAY] ([SAYADI])
        WHERE [SAYADI] IS NOT NULL AND [STATUS] IN (0, 1, 3);
GO

IF OBJECT_ID(N'[dbo].[SAFIR_PORTAL_PAY]', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_SAFIR_PORTAL_PAY_TRACK' AND object_id = OBJECT_ID(N'[dbo].[SAFIR_PORTAL_PAY]'))
    CREATE UNIQUE NONCLUSTERED INDEX [UX_SAFIR_PORTAL_PAY_TRACK] ON [dbo].[SAFIR_PORTAL_PAY] ([DEST_HES], [TRACK_NO])
        WHERE [TRACK_NO] IS NOT NULL AND [STATUS] IN (0, 1, 3);
GO

PRINT N'پرتال مشتری: جدول SAFIR_PORTAL_PAY (چک صیادی و فیش واریزی مشتری) آماده شد.';
GO";
    }
}
