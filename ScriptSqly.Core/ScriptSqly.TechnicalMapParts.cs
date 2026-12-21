using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// مستر کارکت (نسخه تحت وب): مپ شماره فنی گروه کالا با بیش از ۱۰ بخش (CHECK ِ TCOD_MAP_GRP_BYGROUP.MPP).
        /// متن زیر باید مو‌به‌مو با Server/Database/137-technical-map-parts.sql در مخزن Safir یکی بماند. idempotent است.
        /// </summary>
        private static void TechnicalMapPartsScript(SqlConnection db)
        {
            ExecuteBatches(db, TechnicalMapPartsSql);
        }

        private const string TechnicalMapPartsSql = @"/* ═══════════════════════════════════════════════════════════════════
   مپ شماره فنی گروه کالا با بیش از ۱۰ بخش (مستر کارکت، نسخه تحت وب):

   TCOD_MAP_GRP_BYGROUP.MPP — CHECK بی نام «۱ تا ۱۰» (TechnicalCodeMapGroups) جای خود را به
                        CK_TCOD_MAP_GRP_BYGROUP_MPP «۱ تا ۹۹» می دهد؛ همان قاعده مپ عمومی در سفیر.
                        سقف واقعی طول شماره فنی (N_FANI، ۳۰ رقم) است و در برنامه سنجیده می شود.

   هیچ داده ای عوض نمی شود و CHECK ِ SIZEF سر جایش می ماند. idempotent است.
   نرم افزار ویندوزی مپ بیش از ۱۰ بخش را نمی خواند؛ تا بخش یازدهم تعریف نشود برای آن چیزی عوض نمی شود.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.TCOD_MAP_GRP_BYGROUP', N'U') IS NOT NULL
   AND OBJECT_ID(N'dbo.CK_TCOD_MAP_GRP_BYGROUP_MPP', N'C') IS NULL
BEGIN
    SET XACT_ABORT ON;
    BEGIN TRY
        BEGIN TRANSACTION;

        -- نام CHECK قدیمی را SQL Server ساخته و در هر دیتابیس فرق دارد؛ از روی خود ستون MPP پیدا می شود.
        DECLARE @drop nvarchar(max) = N'';
        SELECT @drop += N'ALTER TABLE dbo.TCOD_MAP_GRP_BYGROUP DROP CONSTRAINT ' + QUOTENAME(c.name) + N';'
        FROM sys.check_constraints c
        WHERE c.parent_object_id = OBJECT_ID(N'dbo.TCOD_MAP_GRP_BYGROUP', N'U')
          AND c.parent_column_id = COLUMNPROPERTY(c.parent_object_id, N'MPP', 'ColumnId');
        EXEC sys.sp_executesql @drop;

        ALTER TABLE dbo.TCOD_MAP_GRP_BYGROUP WITH CHECK
            ADD CONSTRAINT CK_TCOD_MAP_GRP_BYGROUP_MPP CHECK (MPP BETWEEN 1 AND 99);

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
