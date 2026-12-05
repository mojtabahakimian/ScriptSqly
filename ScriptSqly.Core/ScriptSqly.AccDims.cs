using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// بعد تحلیلی روی ردیف سند در سفیر (مهاجرت ۱۲۳): SAFIR_ACC_DIM (پروژه، قرارداد، برچسب) و SAFIR_DEED_DTL_DIM (پیوند ردیف سند).
        ///
        /// متن زیر باید مو‌به‌مو با Server/Database/123-acc-dimensions.sql در مخزن Safir یکی بماند.
        /// DEED_DTL دست نمی‌خورد (نه ستون، نه کلید خارجی)؛ idempotent است.
        /// </summary>
        private static void AccDimsScript(SqlConnection db)
        {
            ExecuteBatches(db, AccDimsSql);
        }

        private const string AccDimsSql = @"/* ═══════════════════════════════════════════════════════════════════
   بعد تحلیلی روی ردیف سند (فقط سفیر): پروژه، قرارداد و برچسب، بی شلوغ کردن درخت حساب.

   • SAFIR_ACC_DIM: هر مقدار یک بعد. KIND: ۱ پروژه، ۲ قرارداد، ۳ برچسب. نام در هر نوع یکتاست.
     مقدار استفاده‌شده حذف نمی‌شود، فقط غیرفعال می‌شود (ACTIVE = 0) تا گزارش‌های قبلی بمانند.
   • SAFIR_DEED_DTL_DIM: کدام ردیف سند (DEED_DTL.id) چه بعدی دارد؛ از هر نوع حداکثر یکی.
     عمداً کلید خارجی به DEED_DTL ندارد: جدول DEED_DTL و هر کاری که WPF روی آن می‌کند (درج، اصلاح،
     حذف و TRUNCATE) دست نمی‌خورد. ردیفی که WPF حذف کند پیوندش یتیم می‌ماند و گزارش‌ها با JOIN به
     DEED_DTL آن را نمی‌بینند؛ سفیر خودش هنگام حذف ردیف یا سند پیوندها را پاک می‌کند.
   مجوز: تعریف با فرم «سرفصل حساب‌ها» (TOTA_HES_SHEET)، ثبت روی ردیف با فرم سند (DEED_HEAD)، گزارش با
   مجوز تراز کل و معین. فرم تازه ندارد. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'[dbo].[SAFIR_ACC_DIM]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[SAFIR_ACC_DIM] (
        [ID]        INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_SAFIR_ACC_DIM] PRIMARY KEY,
        [KIND]      TINYINT        NOT NULL,
        [NAME]      NVARCHAR(100)  NOT NULL,
        [CODE]      NVARCHAR(20)   NULL,
        [TOZIH]     NVARCHAR(255)  NULL,
        [ACTIVE]    BIT            NOT NULL CONSTRAINT [DF_SAFIR_ACC_DIM_ACTIVE] DEFAULT (1),
        [USERCO]    INT            NULL,
        [CRT]       DATETIME       NOT NULL CONSTRAINT [DF_SAFIR_ACC_DIM_CRT] DEFAULT (GETDATE()),
        CONSTRAINT [CK_SAFIR_ACC_DIM_KIND] CHECK ([KIND] BETWEEN 1 AND 3)
    );
    CREATE UNIQUE INDEX [UX_SAFIR_ACC_DIM_NAME] ON [dbo].[SAFIR_ACC_DIM] ([KIND], [NAME]);
END;
GO

IF OBJECT_ID(N'[dbo].[SAFIR_DEED_DTL_DIM]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[SAFIR_DEED_DTL_DIM] (
        [DTL_ID]    BIGINT   NOT NULL,
        [KIND]      TINYINT  NOT NULL,
        [DIM_ID]    INT      NOT NULL CONSTRAINT [FK_SAFIR_DEED_DTL_DIM_DIM] REFERENCES [dbo].[SAFIR_ACC_DIM] ([ID]),
        CONSTRAINT [PK_SAFIR_DEED_DTL_DIM] PRIMARY KEY CLUSTERED ([DTL_ID], [KIND])
    );
    CREATE INDEX [IX_SAFIR_DEED_DTL_DIM_DIM] ON [dbo].[SAFIR_DEED_DTL_DIM] ([DIM_ID]) INCLUDE ([DTL_ID]);
END;
GO

PRINT N'بعد تحلیلی: جدول‌های SAFIR_ACC_DIM و SAFIR_DEED_DTL_DIM آماده شد.';
GO";
    }
}
