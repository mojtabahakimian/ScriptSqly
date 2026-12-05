using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// بخش و شعبه‌ی سند حسابداری (SAFIR_DEED_UNIT: هر سند به کدام واحد ِ DEPART تعلق دارد؛ کلید DEED_HED.base).
        /// متن زیر باید مو‌به‌مو با Server/Database/102-deed-unit.sql در مخزن Safir یکی بماند.
        /// </summary>
        private static void DeedUnitScript(SqlConnection db)
        {
            ExecuteBatches(db, DeedUnitSql);
        }

        private const string DeedUnitSql = @"/* ═══════════════════════════════════════════════════════════════════
   بخش و شعبه‌ی سند حسابداری (فقط سفیر)

   • SAFIR_DEED_UNIT: هر سند حسابداری به کدام واحد سازمانی (بخش یا شعبه) تعلق دارد.
     واحدها همان جدولِ DEPART ِ WPF اند («تعریف واحدهای تابعه سازمان»، با کد شعبه در BBC)؛ جدولِ تازه‌ای
     برای بخش ساخته نمی‌شود. کاربر هم واحدش را از همان DEFAULTDEP.TFSAZMAN دارد.
   • کلید BASE است (DEED_HED.base، identity)، نه N_S: اگر شماره‌ی سندها جابه‌جا شود (UPDATE ِ N_S)
     بخشِ سند با خودِ سند می‌ماند و به سندِ دیگری نمی‌چسبد.
   • هیچ ستونی به DEED_HED یا DEED_DTL اضافه نمی‌شود تا هر INSERT/SELECT ِ WPF روی این دو جدول
     (و کپیِ سوابق در TR_DEED_HED) دست‌نخورده بماند. سندِ بی‌ردیف در این جدول در گزارش‌ها واحدِ پیش‌فرضِ
     کاربرِ ثبت‌کننده (DEFAULTDEP ِ DEED_HED.UID) را می‌گیرد.
   • بی کلیدِ خارجی به DEED_HED: حذفِ سند در WPF با این جدول گیر نمی‌کند؛ ردیفِ یتیم در گزارش‌ها
     به هیچ سندی وصل نمی‌شود و بی‌اثر است.
   مجوز: همان فرمِ سند حسابداری (برای تعیین) و فرم‌های تراز (برای گزارش)؛ فرمِ تازه ندارد.
   idempotent است. نکته: عمداً هیچ «USE <database>» اینجا نیست.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'[dbo].[SAFIR_DEED_UNIT]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[SAFIR_DEED_UNIT] (
        [BASE]      INT            NOT NULL CONSTRAINT [PK_SAFIR_DEED_UNIT] PRIMARY KEY,
        [DEPATMAN]  INT            NOT NULL,
        [USER_NAME] NVARCHAR(100)  NULL,
        [SET_AT]    DATETIME2(0)   NOT NULL CONSTRAINT [DF_SAFIR_DEED_UNIT_SET_AT] DEFAULT (SYSDATETIME())
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_DEED_UNIT_DEPATMAN' AND object_id = OBJECT_ID(N'[dbo].[SAFIR_DEED_UNIT]'))
    CREATE INDEX [IX_SAFIR_DEED_UNIT_DEPATMAN] ON [dbo].[SAFIR_DEED_UNIT] ([DEPATMAN]);
GO

PRINT N'بخش و شعبه‌ی سند: جدول SAFIR_DEED_UNIT آماده شد.';
GO
";
    }
}
