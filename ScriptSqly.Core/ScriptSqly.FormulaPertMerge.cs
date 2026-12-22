using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// مستر کارکت (نسخه تحت وب): حذف ستون پرت از فرمول ساخت؛ پرت به مقدار کل DTL_MANF اضافه می شود.
        /// متن زیر باید مو‌به‌مو با Server/Database/139-formula-pert-merge.sql در مخزن Safir یکی بماند. idempotent است.
        /// </summary>
        private static void FormulaPertMergeScript(SqlConnection db)
        {
            ExecuteBatches(db, FormulaPertMergeSql);
        }

        private const string FormulaPertMergeSql = @"/* ═══════════════════════════════════════════════════════════════════
   حذف ستون پرت از فرمول ساخت (مستر کارکت، نسخه تحت وب، ۱.۰.۰.۷۲۰):

   DTL_MANF.PERT — پرتِ هر سطر به مقدار کل (MEGHk) اضافه و خودش صفر می شود.
                   MEGH  = MEGHk تازه ÷ نسبت واحد (VAHEDS.NESBAT؛ بی نسبت: MEGH + PERT)
                   MABLK = ROUND(SMABL × MEGHk تازه)

   مقدار خروج مواد عوض نمی شود: خروج تا امروز هم (MEGHk + PERT) بود.
   ولی سند ورود محصول و انتشار نرخ بستن ماه حالا همان مقدار را می بینند؛
   پیش از این پرت را نمی دیدند و حساب ۷۵۱ مانده می گرفت (CHK-07).

   ستون PERT در جدول می ماند (صفر)؛ فقط صفحه ها آن را نشان نمی دهند. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.DTL_MANF', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.DTL_MANF', N'PERT') IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.DTL_MANF WHERE ISNULL(PERT, 0) <> 0)
BEGIN
    SET XACT_ABORT ON;
    BEGIN TRY
        BEGIN TRANSACTION;

        UPDATE  d
           SET  d.MEGH  = CASE WHEN ISNULL(v.NESBAT, 0) <> 0
                                THEN (ISNULL(d.MEGHk, 0) + d.PERT) / v.NESBAT
                                ELSE ISNULL(d.MEGH, 0) + d.PERT END,
                d.MEGHk = ISNULL(d.MEGHk, 0) + d.PERT,
                d.MABLK = ROUND(ISNULL(d.SMABL, 0) * (ISNULL(d.MEGHk, 0) + d.PERT), 0),
                d.PERT  = 0
        FROM    dbo.DTL_MANF d
        OUTER APPLY (SELECT TOP 1 x.NESBAT FROM dbo.VAHEDS x
                     WHERE x.CODE = d.CODE AND x.VAHED = d.VAHED_K) v
        WHERE   ISNULL(d.PERT, 0) <> 0;

        COMMIT TRANSACTION;
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH;
END;
GO
";
    }
}
