using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// حسابداری بخش عمومی در Safir: نگاشت حساب‌ها به کدینگ بخش عمومی و فصل بودجه (GOV_ACC_MAP) و اعتبارات مصوب (GOV_BUDGET).
        ///
        /// متن زیر باید مو‌به‌مو با Server/Database/122-gov-accounting.sql در مخزن Safir یکی بماند
        /// (آزمونِ GovAccountingTests.Migration_matches_the_ScriptSqly_copy همین را می‌سنجد). idempotent است.
        /// </summary>
        private static void GovAccountingScript(SqlConnection db)
        {
            ExecuteBatches(db, GovAccountingSql);
        }

        private const string GovAccountingSql = @"/* ═══════════════════════════════════════════════════════════════════
   حسابداری بخش عمومی در Safir (Server/Hesabdari/GovAccountingService.cs، صفحه /gov-accounting)

   • GOV_ACC_MAP — نگاشت هر حساب کل (MOIN = 0) یا معین به کد حساب در کدینگ بخش عمومی
                   (GOV_CODE، GOV_TITLE؛ همان کدینگ ابلاغی خزانه داری برای سامانه سنا/سناما)
                   و فصل بودجه (CHAPTER: REV، CH1 تا CH7، CAP، FIN؛ خالی = بودجه ای نیست).
   • GOV_BUDGET  — اعتبار مصوب و تخصیص یافته هر فصل بودجه در هر سال مالی (YEA).

   عملکرد بودجه از همان اسناد حسابداری ساخته می شود؛ سند و دفتر جدا ندارد.
   نرم افزار ویندوزی این دو جدول را نمی خواند. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.GOV_ACC_MAP', N'U') IS NULL
CREATE TABLE dbo.GOV_ACC_MAP (
    KOL        INT            NOT NULL,
    MOIN       INT            NOT NULL CONSTRAINT DF_GOV_ACC_MAP_MOIN DEFAULT 0,
    GOV_CODE   NVARCHAR(30)   NULL,
    GOV_TITLE  NVARCHAR(200)  NULL,
    CHAPTER    NVARCHAR(10)   NOT NULL CONSTRAINT DF_GOV_ACC_MAP_CHAPTER DEFAULT N'',
    CRT        DATETIME       NOT NULL CONSTRAINT DF_GOV_ACC_MAP_CRT DEFAULT GETDATE(),
    UID        INT            NULL,
    CONSTRAINT PK_GOV_ACC_MAP PRIMARY KEY (KOL, MOIN)
);
GO

IF OBJECT_ID(N'dbo.GOV_BUDGET', N'U') IS NULL
CREATE TABLE dbo.GOV_BUDGET (
    YEA        INT            NOT NULL,
    CHAPTER    NVARCHAR(10)   NOT NULL,
    APPROVED   FLOAT          NOT NULL CONSTRAINT DF_GOV_BUDGET_APPROVED DEFAULT 0,
    ALLOCATED  FLOAT          NOT NULL CONSTRAINT DF_GOV_BUDGET_ALLOCATED DEFAULT 0,
    CRT        DATETIME       NOT NULL CONSTRAINT DF_GOV_BUDGET_CRT DEFAULT GETDATE(),
    UID        INT            NULL,
    CONSTRAINT PK_GOV_BUDGET PRIMARY KEY (YEA, CHAPTER)
);
GO

PRINT N'حسابداری بخش عمومی: جدول های GOV_ACC_MAP و GOV_BUDGET آماده شد.';
GO
";
    }
}
