using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// پرتال مشتری Safir (۱۳۰): ستون های ANBAR و PRICE_KEY در SAFIR_PORTAL_CUST (انبار و کلیدواژه اعلامیه هر مشتری).
        /// متن زیر باید مو‌به‌مو با Server/Database/130-portal-cust-defaults.sql در مخزن Safir یکی بماند. idempotent است.
        /// </summary>
        private static void PortalCustDefaultsScript(SqlConnection db)
        {
            ExecuteBatches(db, PortalCustDefaultsSql);
        }

        private const string PortalCustDefaultsSql = @"/* ═══════════════════════════════════════════════════════════════════
   پرتال مشتری (Server/Portal): انبار و کلیدواژه اعلامیه برای هر مشتری.

   ستون های تازه SAFIR_PORTAL_CUST (هر دو NULL پذیر؛ ردیف های موجود دست نمی خورند):
   ANBAR      — انبار سفارش های پرتال همین مشتری (TCOD_ANBAR.CODE). NULL = خودکار: انباری که مشتری
                بیشترین خرید را از آن داشته، وگرنه انبار پیش فرض کارشناس.
   PRICE_KEY  — کلیدواژه اعلامیه قیمت و تخفیف (مثلا «عامل ۱۰۰٪»): تازه ترین اعلامیه ای که این کلمه ها
                در نامش هست. NULL = خودکار از نام و نوع مشتری.

   «مدیر واحد» بررسی کننده سفارش ها و روشن و خاموش بودن انتخاب خودکار اعلامیه در SAFIR_PORTAL_CONFIG اند
   (REVIEWER، PRICE_MATCH) و ستون لازم ندارند. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.SAFIR_PORTAL_CUST', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.SAFIR_PORTAL_CUST', N'ANBAR') IS NULL
    ALTER TABLE dbo.SAFIR_PORTAL_CUST ADD ANBAR INT NULL;
GO

IF OBJECT_ID(N'dbo.SAFIR_PORTAL_CUST', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.SAFIR_PORTAL_CUST', N'PRICE_KEY') IS NULL
    ALTER TABLE dbo.SAFIR_PORTAL_CUST ADD PRICE_KEY NVARCHAR(100) NULL;
GO

PRINT N'پرتال مشتری: ستون های انبار و کلیدواژه اعلامیه آماده شدند.';
GO";
    }
}
