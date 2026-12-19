using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// مستر کارکت (نسخه تحت وب): وصل نامه به حساب مشتری (SAFIR_LETTER.CompCod).
        /// متن زیر باید مو‌به‌مو با Server/Database/136-dabir-letter-customer.sql در مخزن Safir یکی بماند. idempotent است.
        /// </summary>
        private static void DabirLetterCustomerScript(SqlConnection db)
        {
            ExecuteBatches(db, DabirLetterCustomerSql);
        }

        private const string DabirLetterCustomerSql = @"/* ═══════════════════════════════════════════════════════════════════
   وصل نامه به حساب مشتری (مستر کارکت، نسخه تحت وب):

   SAFIR_LETTER.CompCod — کد حساب مشتری («کل-معین-تفصیلی[-...]»، TDETA_HES تا TDETA_HES4)،
                        همان فهرستی که فیلد «گیرنده (مشتری)» کارتابل اتوماسیون نشان می دهد.
                        «وصل به پرونده» صفحه نامه از این به بعد این ستون را پر می کند؛
                        CrmCompanyId (مهاجرت ۱۲۸) برای نامه هایی که قبلا وصل شده اند می ماند.

   نرم افزار ویندوزی این ستون را نمی خواند. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.SAFIR_LETTER', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.SAFIR_LETTER', N'CompCod') IS NULL
    ALTER TABLE dbo.SAFIR_LETTER ADD CompCod NVARCHAR(50) NULL;
GO

IF OBJECT_ID(N'dbo.SAFIR_LETTER', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.SAFIR_LETTER', N'CompCod') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_LETTER_CompCod' AND object_id = OBJECT_ID(N'dbo.SAFIR_LETTER'))
    EXEC sp_executesql N'CREATE INDEX IX_SAFIR_LETTER_CompCod ON dbo.SAFIR_LETTER (CompCod) WHERE CompCod IS NOT NULL;';
GO
";
    }
}
