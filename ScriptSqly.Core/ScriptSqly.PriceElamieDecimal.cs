using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// اعلامیه قیمت: تبدیل ستون PRICE1 در PRICE_ELAMIE_DTL (و TR_PRICE_ELAMIE_DTL در صورت وجود)
        /// از real به DECIMAL(19, 2) (مهاجرت 148).
        ///
        /// متن زیر باید مو به مو با Server/Database/148-price-elamie-decimal.sql در مخزن Safir یکی بماند. idempotent است.
        /// </summary>
        private static void PriceElamieDecimalScript(SqlConnection db)
        {
            ExecuteBatches(db, PriceElamieDecimalSql);
        }

        private const string PriceElamieDecimalSql = @"/* ═══════════════════════════════════════════════════════════════════
   اعلامیه قیمت: تبدیل ستون PRICE1 از real به DECIMAL(19, 2) (مهاجرت 148)

   • ستون PRICE1 در PRICE_ELAMIE_DTL از قدیم real (4 بایتی با دقت 24 بیت) بود و مبالغ بالای
     16,777,216 ریال را گرد می کرد (مثلا 15,000,000,000 به صورت 15,000,000,512 ذخیره می شد).
   • این اسکریپت در صورت real بودن ستون، قید پیش فرض متصل به آن را در یک تراکنش برمی دارد،
     ستون را با حفظ nullable/not-null به DECIMAL(19, 2) تغییر می دهد و قید پیش فرض را برمی گرداند.
   • در صورت وجود جدول سابقه TR_PRICE_ELAMIE_DTL با ستون real، آن را هم هماهنگ می کند.
   • idempotent است؛ اگر ستون قبلا decimal یا غیر از real باشد تغییری نمی دهد.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'[dbo].[PRICE_ELAMIE_DTL]', N'U') IS NOT NULL
BEGIN
    DECLARE @typeName sysname = NULL;
    DECLARE @isNullable bit = 0;

    SELECT @typeName = ty.name, @isNullable = c.is_nullable
    FROM sys.columns c
    JOIN sys.types ty ON ty.user_type_id = c.user_type_id
    WHERE c.object_id = OBJECT_ID(N'[dbo].[PRICE_ELAMIE_DTL]')
      AND c.name = N'PRICE1';

    IF @typeName = N'real'
    BEGIN
        DECLARE @hasOverflow bit = 0;
        EXEC sys.sp_executesql
            N'IF EXISTS (SELECT 1 FROM [dbo].[PRICE_ELAMIE_DTL] WHERE ABS(CAST([PRICE1] AS float)) >= 99999999999999999.0) SET @ov = 1;',
            N'@ov bit OUTPUT',
            @ov = @hasOverflow OUTPUT;

        IF @hasOverflow = 1
        BEGIN
            RAISERROR(N'تبدیل ستون PRICE_ELAMIE_DTL.PRICE1 به DECIMAL(19, 2) ممکن نیست: حداقل یک ردیف خارج از بازه مجاز است.', 16, 1);
            RETURN;
        END;

        DECLARE @dfName sysname = NULL;
        DECLARE @dfDef nvarchar(max) = NULL;
        SELECT TOP 1 @dfName = dc.name, @dfDef = dc.definition
        FROM sys.default_constraints dc
        JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
        WHERE dc.parent_object_id = OBJECT_ID(N'[dbo].[PRICE_ELAMIE_DTL]')
          AND c.name = N'PRICE1';

        DECLARE @nullClause nvarchar(10) = CASE WHEN @isNullable = 1 THEN N'NULL' ELSE N'NOT NULL' END;
        DECLARE @sql nvarchar(max);

        BEGIN TRY
            BEGIN TRANSACTION;

            IF @dfName IS NOT NULL
            BEGIN
                SET @sql = N'ALTER TABLE [dbo].[PRICE_ELAMIE_DTL] DROP CONSTRAINT ' + QUOTENAME(@dfName) + N';';
                EXEC sys.sp_executesql @sql;
            END;

            SET @sql = N'ALTER TABLE [dbo].[PRICE_ELAMIE_DTL] ALTER COLUMN [PRICE1] DECIMAL(19, 2) ' + @nullClause + N';';
            EXEC sys.sp_executesql @sql;

            IF @dfName IS NOT NULL AND @dfDef IS NOT NULL
            BEGIN
                SET @sql = N'ALTER TABLE [dbo].[PRICE_ELAMIE_DTL] ADD CONSTRAINT ' + QUOTENAME(@dfName) + N' DEFAULT ' + @dfDef + N' FOR [PRICE1];';
                EXEC sys.sp_executesql @sql;
            END;

            COMMIT TRANSACTION;
        END TRY
        BEGIN CATCH
            IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
            THROW;
        END CATCH;
    END;
END;
GO

IF OBJECT_ID(N'[dbo].[TR_PRICE_ELAMIE_DTL]', N'U') IS NOT NULL
BEGIN
    DECLARE @trTypeName sysname = NULL;
    DECLARE @trIsNullable bit = 1;

    SELECT @trTypeName = ty.name, @trIsNullable = c.is_nullable
    FROM sys.columns c
    JOIN sys.types ty ON ty.user_type_id = c.user_type_id
    WHERE c.object_id = OBJECT_ID(N'[dbo].[TR_PRICE_ELAMIE_DTL]')
      AND c.name = N'PRICE1';

    IF @trTypeName = N'real'
    BEGIN
        DECLARE @trHasOverflow bit = 0;
        EXEC sys.sp_executesql
            N'IF EXISTS (SELECT 1 FROM [dbo].[TR_PRICE_ELAMIE_DTL] WHERE ABS(CAST([PRICE1] AS float)) >= 99999999999999999.0) SET @ov = 1;',
            N'@ov bit OUTPUT',
            @ov = @trHasOverflow OUTPUT;

        IF @trHasOverflow = 0
        BEGIN
            DECLARE @trDfName sysname = NULL;
            DECLARE @trDfDef nvarchar(max) = NULL;
            SELECT TOP 1 @trDfName = dc.name, @trDfDef = dc.definition
            FROM sys.default_constraints dc
            JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
            WHERE dc.parent_object_id = OBJECT_ID(N'[dbo].[TR_PRICE_ELAMIE_DTL]')
              AND c.name = N'PRICE1';

            DECLARE @trNullClause nvarchar(10) = CASE WHEN @trIsNullable = 1 THEN N'NULL' ELSE N'NOT NULL' END;
            DECLARE @trSql nvarchar(max);

            BEGIN TRY
                BEGIN TRANSACTION;

                IF @trDfName IS NOT NULL
                BEGIN
                    SET @trSql = N'ALTER TABLE [dbo].[TR_PRICE_ELAMIE_DTL] DROP CONSTRAINT ' + QUOTENAME(@trDfName) + N';';
                    EXEC sys.sp_executesql @trSql;
                END;

                SET @trSql = N'ALTER TABLE [dbo].[TR_PRICE_ELAMIE_DTL] ALTER COLUMN [PRICE1] DECIMAL(19, 2) ' + @trNullClause + N';';
                EXEC sys.sp_executesql @trSql;

                IF @trDfName IS NOT NULL AND @trDfDef IS NOT NULL
                BEGIN
                    SET @trSql = N'ALTER TABLE [dbo].[TR_PRICE_ELAMIE_DTL] ADD CONSTRAINT ' + QUOTENAME(@trDfName) + N' DEFAULT ' + @trDfDef + N' FOR [PRICE1];';
                    EXEC sys.sp_executesql @trSql;
                END;

                COMMIT TRANSACTION;
            END TRY
            BEGIN CATCH
                IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
                THROW;
            END CATCH;
        END;
    END;
END;
GO

PRINT N'اعلامیه قیمت: ستون PRICE1 به DECIMAL(19, 2) بررسی و آماده شد.';
GO
";
    }
}
