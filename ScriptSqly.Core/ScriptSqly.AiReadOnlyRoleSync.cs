using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// مشاور ارشد: DENY ِ نقشِ safir_ai_reader با فهرستِ ممنوعِ AiSqlGuard ِ Safir هم‌سان می‌شود (جدول‌هایی که بعد از مهاجرتِ ۳۸ آمدند).
        /// ته فهرست اجرا می‌شود تا جدول‌های ساخته‌شده در همان دور هم بسته شوند.
        /// متن زیر باید مو‌به‌مو با Server/Database/125-ai-readonly-role-sync.sql در مخزن Safir یکی بماند.
        /// </summary>
        private static void AiReadOnlyRoleSyncScript(SqlConnection db)
        {
            ExecuteBatches(db, AiReadOnlyRoleSyncSql);
        }

        private const string AiReadOnlyRoleSyncSql = @"/* ═══════════════════════════════════════════════════════════════════
   مشاور ارشد: هم‌سان کردن نقش فقط‌خواندنی (safir_ai_reader) با AiSqlGuard

   ── چرا ──
   مهاجرت ۳۸ نقش را ساخت، ولی جدول‌هایی که بعدا به فهرست ممنوع AiSqlGuard
   (Server/Ai/AiSqlTools.cs) اضافه شدند در DENY آن نیامدند: هش رمز ورود وب
   (SAFIR_USER_AUTH)، کد پرتال مشتری، شکایت‌ها، کلید اتصال‌ها (AI_Provider،
   AI_Route)، گزارش‌های ذخیره‌شده، خروجی لیست حقوق WPF (SALA2، SALAA،
   SALARY_LISTKOL)، سطل زباله‌ی TR_*، پرونده‌های TRACE_COMPLAINT و TRACE_RECALL و نامه‌های دبیرخانه (SAFIR_LETTER*).
   سد واقعی همین نقش است؛ پس فهرستش باید با نگهبان کد یکی باشد.

   ── چرا ته فهرست ──
   این اسکریپت آخر اجرا می‌شود تا جدول‌هایی که مهاجرت‌های بعد از ۳۸ می‌سازند
   (مثلا SAFIR_USER_AUTH یا PAY2 تازه) همان دور اول بسته شوند.

   ── قاعده ──
   هر نام یا پیشوندی که به AiSqlGuard.DeniedTables یا DeniedPrefixes اضافه
   شود، باید اینجا هم بیاید (AiReadOnlyRoleSyncTests همین را می‌سنجد).
   «TR_» + هر نام یا پیشوند ممنوع هم بسته است، مثل AiSqlGuard.DeniedName.

   فقط DENY اضافه می‌کند؛ اگر نقش نباشد (مهاجرت ۳۸ اجرا نشده یا مجوز نبوده)
   کاری نمی‌کند. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

BEGIN TRY
    IF DATABASE_PRINCIPAL_ID('safir_ai_reader') IS NULL
        PRINT N'نقش safir_ai_reader وجود ندارد؛ هم‌سان‌سازی لازم نیست.';
    ELSE
    BEGIN
        -- همان AiSqlGuard.DeniedTables
        DECLARE @names TABLE (name SYSNAME PRIMARY KEY);
        INSERT @names (name) VALUES
            (N'SALA_DTL'), (N'SAL_CHEK'),
            (N'SAFIR_USER_AUTH'), (N'SAFIR_PORTAL_OTP'), (N'CustomerComplaints'),
            (N'SALS'), (N'SALSUSER'),
            (N'AI_Config'), (N'AI_UserAccess'), (N'AI_ChatLog'), (N'AI_Conversation'),
            (N'AI_Provider'), (N'AI_Route'), (N'AI_SavedReport'),
            (N'PERSONEL'), (N'PHOKM'), (N'PGHARAR'), (N'WORKING'), (N'WORKHEAD'), (N'PVAM'), (N'PVAM_BAZ'),
            (N'SALARY_BEDTT'), (N'SALARY_BESTT'), (N'SALARY_EYDY'), (N'ONE_SALARY'), (N'PMORAKH'), (N'PLIST_MALIAT'),
            (N'DSKKAR00'), (N'DSKWOR00'),
            (N'SALA2'), (N'SALAA'), (N'SALARY_LISTKOL'),
            (N'LASTHOKM'), (N'LASTHOK2'), (N'SELECT_HOKM');

        -- همان AiSqlGuard.DeniedPrefixes
        DECLARE @prefixes TABLE (prefix SYSNAME PRIMARY KEY);
        INSERT @prefixes (prefix) VALUES
            (N'PAY2_'), (N'V_PAY2_'), (N'LIST_SALARY'), (N'LISTSALARY'), (N'Q_FISH_'),
            (N'TRACE_COMPLAINT'), (N'TRACE_RECALL'), (N'SAFIR_LETTER'), (N'SAFIR_LEGAL');

        DECLARE @denied TABLE (object_id INT PRIMARY KEY);
        INSERT @denied (object_id)
        SELECT o.object_id
        FROM   sys.objects o
        -- نام بی «TR_» ِ اول، مثل AiSqlGuard.DeniedName
        CROSS APPLY (SELECT CASE WHEN o.name LIKE N'TR[_]%' THEN SUBSTRING(o.name, 4, 128) ELSE o.name END AS bare) n
        WHERE  o.type IN ('U', 'V', 'IF', 'TF')
          AND  SCHEMA_NAME(o.schema_id) = N'dbo'
          AND  (EXISTS (SELECT 1 FROM @names x WHERE x.name = n.bare)
                OR EXISTS (SELECT 1 FROM @prefixes p WHERE n.bare LIKE REPLACE(p.prefix, N'_', N'[_]') + N'%'));

        DECLARE @sql NVARCHAR(MAX) = N'';
        SELECT @sql += N'DENY SELECT ON ' + QUOTENAME(SCHEMA_NAME(o.schema_id)) + N'.' + QUOTENAME(o.name)
                     + N' TO safir_ai_reader;' + NCHAR(10)
        FROM   sys.objects o
        JOIN   @denied x ON x.object_id = o.object_id;

        IF LEN(@sql) > 0 EXEC sys.sp_executesql @sql;

        PRINT N'نقش safir_ai_reader با فهرست ممنوع مشاور ارشد هم‌سان شد.';
    END;
END TRY
BEGIN CATCH
    PRINT N'هم‌سان‌سازی نقش safir_ai_reader انجام نشد (احتمالا مجوز کافی نیست): ' + ERROR_MESSAGE();
END CATCH
GO";
    }
}
