using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// اموال در Safir: تجدید ارزیابی، کاهش ارزش و تغییر روش یا نرخ استهلاک (جدول AMVAL_ADJ کنار AMVAL ِ WPF).
        ///
        /// متن زیر باید مو‌به‌مو با Server/Database/110-amval-revaluation.sql در مخزن Safir یکی بماند
        /// (آزمون AmvalTests.Revaluation_migration_matches_the_ScriptSqly_copy همین را می‌سنجد). idempotent است.
        /// </summary>
        private static void AmvalRevaluationScript(SqlConnection db)
        {
            ExecuteBatches(db, AmvalRevaluationSql);
        }

        private const string AmvalRevaluationSql = @"/* ═══════════════════════════════════════════════════════════════════
   اموال در Safir: تجدید ارزیابی، کاهش ارزش و تغییر روش یا نرخ استهلاک هر دارایی

   AMVAL_ADJ — هر ردیف یک رویداد برای یک دارایی، به ترتیب تاریخ:
               KIND 1 = تجدید ارزیابی، 2 = کاهش ارزش، 3 = فقط تغییر روش یا نرخ.
               BOOK_BEFORE / BOOK_AFTER ارزش دفتری پیش و پس از رویداد است؛ اختلافش
               (BOOK_AFTER − BOOK_BEFORE) = SURPLUS (سهم مازاد تجدید ارزیابی) + PL (سهم سود و زیان).
               METHOD / RATE روش و ضریب از ماه رویداد به بعد است و PREV_* مقدار پیشین، برای برگرداندن.
               سند پیش نویسش با DEED_HED.base پیوند دارد (DEED_BASE)، مثل AMVAL_DEPR_RUN.
   کلید خارجی به AMVAL بی cascade است: دارایی با رویداد، مثل دارایی با استهلاک، در WPF هم حذف نمی شود.
   جدول AMVAL ِ WPF دست نمی خورد؛ Safir فقط calmethod و rate را به روش تازه و arzesh را به ارزش دفتری می برد.
   جدول فقط وقتی ساخته می شود که AMVAL باشد. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

IF OBJECT_ID(N'dbo.AMVAL', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.AMVAL_ADJ', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AMVAL_ADJ (
        ID int IDENTITY(1,1) NOT NULL CONSTRAINT PK_AMVAL_ADJ PRIMARY KEY,
        BARCHASB float NOT NULL CONSTRAINT FK_AMVAL_ADJ_AMVAL FOREIGN KEY REFERENCES dbo.AMVAL (barchasb),
        KIND tinyint NOT NULL,
        DATE bigint NOT NULL,
        BOOK_BEFORE float NOT NULL,
        BOOK_AFTER float NOT NULL,
        SURPLUS float NOT NULL CONSTRAINT DF_AMVAL_ADJ_SURPLUS DEFAULT 0,
        PL float NOT NULL CONSTRAINT DF_AMVAL_ADJ_PL DEFAULT 0,
        PREV_METHOD int NULL,
        PREV_RATE float NULL,
        METHOD int NULL,
        RATE float NULL,
        DEED_BASE int NULL,
        SHARH nvarchar(250) NULL,
        USER_NAME nvarchar(100) NULL,
        UID int NULL,
        CRT datetime NOT NULL CONSTRAINT DF_AMVAL_ADJ_CRT DEFAULT GETDATE()
    );
END;
GO

IF OBJECT_ID(N'dbo.AMVAL_ADJ', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AMVAL_ADJ_BARCHASB' AND object_id = OBJECT_ID(N'dbo.AMVAL_ADJ'))
    CREATE INDEX IX_AMVAL_ADJ_BARCHASB ON dbo.AMVAL_ADJ (BARCHASB, DATE);
GO
";
    }
}
