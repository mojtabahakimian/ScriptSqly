using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// مسئول و دسته‌بندی حساب مشتری در سفیر (مهاجرت ۱۳۵): SAFIR_CUST_CAT، SAFIR_CUST_LABEL، SAFIR_CUST_ACC_LABEL،
        /// SAFIR_CUST_ACC_OWNER و SAFIR_CUST_TAG_LOG. جدول‌های حساب (TDETA_HES تا TDETA_HES4) و اسناد دست نمی‌خورند.
        ///
        /// متن زیر باید مو‌به‌مو با Server/Database/135-customer-tags.sql در مخزن Safir یکی بماند. idempotent است.
        /// </summary>
        private static void CustomerTagsScript(SqlConnection db)
        {
            ExecuteBatches(db, CustomerTagsSql);
        }

        private const string CustomerTagsSql = @"/* ═══════════════════════════════════════════════════════════════════
   مسئول و دسته‌بندی حساب مشتری (فقط سفیر، مهاجرت ۱۳۵): کدینگ حساب دست نمی‌خورد.

   • SAFIR_CUST_CAT: دسته‌ها (مثلا «وضعیت مشتری»)؛ MULTI = 1 یعنی چندانتخابی.
   • SAFIR_CUST_LABEL: گزینه‌های هر دسته با رنگ (مثلا «رسمی»، «نزد وکیل»). گزینه استفاده‌شده حذف نمی‌شود، غیرفعال می‌شود.
   • SAFIR_CUST_ACC_LABEL: کدام حساب (HES) کدام گزینه را دارد. در دسته تک‌انتخابی حداکثر یکی (سرویس سفیر می‌سنجد).
   • SAFIR_CUST_ACC_OWNER: مسئول پیگیری هر حساب (USERCOD = SALA_DTL.IDD).
   • SAFIR_CUST_TAG_LOG: سابقه هر تغییر (قبل، بعد، کاربر، زمان، دلیل و شناسه نوبت گروهی).
   هیچ ستونی به TDETA_HES تا TDETA_HES4، CUST_HESAB یا اسناد اضافه نمی‌شود و کلید خارجی به آن‌ها ندارد.
   • هویت: ACC_CRT (CRT ِ ردیف حساب) و USER_CRT (CRT ِ SALA_DTL) هنگام ثبت ذخیره می‌شوند. حسابی که حذف و با همان کد دوباره
     ساخته شود، یا کاربری که شناسه‌اش دوباره داده شود (MAX(IDD) + 1)، برچسب و مسئولیتِ قبلی را به ارث نمی‌برد.
   مجوز: تعریف دسته با فرم «سرفصل حساب‌ها» (TOTA_HES_SHEET)؛ ثبت روی حساب و ثبت گروهی با فرم تازه CUST_TAGS
   «مسئول و دسته‌بندی مشتری» (UPD). مجوز اولیه از فرم «تعیین سطح دسترسی» کپی می‌شود. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'[dbo].[SAFIR_CUST_CAT]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[SAFIR_CUST_CAT] (
        [ID]        INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_SAFIR_CUST_CAT] PRIMARY KEY,
        [NAME]      NVARCHAR(60)   NOT NULL,
        [MULTI]     BIT            NOT NULL CONSTRAINT [DF_SAFIR_CUST_CAT_MULTI] DEFAULT (0),
        [ORD]       INT            NOT NULL CONSTRAINT [DF_SAFIR_CUST_CAT_ORD] DEFAULT (0),
        [ACTIVE]    BIT            NOT NULL CONSTRAINT [DF_SAFIR_CUST_CAT_ACTIVE] DEFAULT (1),
        [USERCO]    INT            NULL,
        [CRT]       DATETIME       NOT NULL CONSTRAINT [DF_SAFIR_CUST_CAT_CRT] DEFAULT (GETDATE())
    );
    CREATE UNIQUE INDEX [UX_SAFIR_CUST_CAT_NAME] ON [dbo].[SAFIR_CUST_CAT] ([NAME]);
END;
GO

IF OBJECT_ID(N'[dbo].[SAFIR_CUST_LABEL]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[SAFIR_CUST_LABEL] (
        [ID]        INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_SAFIR_CUST_LABEL] PRIMARY KEY,
        [CAT_ID]    INT            NOT NULL CONSTRAINT [FK_SAFIR_CUST_LABEL_CAT] REFERENCES [dbo].[SAFIR_CUST_CAT] ([ID]),
        [NAME]      NVARCHAR(60)   NOT NULL,
        [COLOR]     VARCHAR(7)     NOT NULL CONSTRAINT [DF_SAFIR_CUST_LABEL_COLOR] DEFAULT ('#64748b'),
        [ORD]       INT            NOT NULL CONSTRAINT [DF_SAFIR_CUST_LABEL_ORD] DEFAULT (0),
        [ACTIVE]    BIT            NOT NULL CONSTRAINT [DF_SAFIR_CUST_LABEL_ACTIVE] DEFAULT (1),
        [USERCO]    INT            NULL,
        [CRT]       DATETIME       NOT NULL CONSTRAINT [DF_SAFIR_CUST_LABEL_CRT] DEFAULT (GETDATE())
    );
    CREATE UNIQUE INDEX [UX_SAFIR_CUST_LABEL_NAME] ON [dbo].[SAFIR_CUST_LABEL] ([CAT_ID], [NAME]);
END;
GO

IF OBJECT_ID(N'[dbo].[SAFIR_CUST_ACC_LABEL]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[SAFIR_CUST_ACC_LABEL] (
        [HES]       NVARCHAR(50)   NOT NULL,
        [LABEL_ID]  INT            NOT NULL CONSTRAINT [FK_SAFIR_CUST_ACC_LABEL_LABEL] REFERENCES [dbo].[SAFIR_CUST_LABEL] ([ID]),
        [ACC_CRT]   DATETIME       NULL,
        [USERCO]    INT            NULL,
        [CRT]       DATETIME       NOT NULL CONSTRAINT [DF_SAFIR_CUST_ACC_LABEL_CRT] DEFAULT (GETDATE()),
        CONSTRAINT [PK_SAFIR_CUST_ACC_LABEL] PRIMARY KEY CLUSTERED ([HES], [LABEL_ID])
    );
    CREATE INDEX [IX_SAFIR_CUST_ACC_LABEL_LABEL] ON [dbo].[SAFIR_CUST_ACC_LABEL] ([LABEL_ID]) INCLUDE ([HES]);
END;
GO

IF OBJECT_ID(N'[dbo].[SAFIR_CUST_ACC_OWNER]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[SAFIR_CUST_ACC_OWNER] (
        [HES]       NVARCHAR(50)   NOT NULL CONSTRAINT [PK_SAFIR_CUST_ACC_OWNER] PRIMARY KEY,
        [USERCOD]   INT            NOT NULL,
        [ACC_CRT]   DATETIME       NULL,
        [USER_CRT]  DATETIME       NULL,
        [USERCO]    INT            NULL,
        [CRT]       DATETIME       NOT NULL CONSTRAINT [DF_SAFIR_CUST_ACC_OWNER_CRT] DEFAULT (GETDATE())
    );
    CREATE INDEX [IX_SAFIR_CUST_ACC_OWNER_USER] ON [dbo].[SAFIR_CUST_ACC_OWNER] ([USERCOD]) INCLUDE ([HES]);
END;
GO

IF OBJECT_ID(N'[dbo].[SAFIR_CUST_TAG_LOG]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[SAFIR_CUST_TAG_LOG] (
        [ID]        BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_SAFIR_CUST_TAG_LOG] PRIMARY KEY,
        [HES]       NVARCHAR(50)   NOT NULL,
        [KIND]      TINYINT        NOT NULL,
        [CAT_ID]    INT            NULL,
        [OLD_VAL]   NVARCHAR(400)  NULL,
        [NEW_VAL]   NVARCHAR(400)  NULL,
        [REASON]    NVARCHAR(255)  NULL,
        [BATCH]     UNIQUEIDENTIFIER NULL,
        [USERCO]    INT            NULL,
        [CRT]       DATETIME       NOT NULL CONSTRAINT [DF_SAFIR_CUST_TAG_LOG_CRT] DEFAULT (GETDATE()),
        CONSTRAINT [CK_SAFIR_CUST_TAG_LOG_KIND] CHECK ([KIND] BETWEEN 1 AND 2)
    );
    CREATE INDEX [IX_SAFIR_CUST_TAG_LOG_HES] ON [dbo].[SAFIR_CUST_TAG_LOG] ([HES], [ID]);
END;
GO

/* نسخه آزمایشی پیش از ستون‌های هویت */
IF COL_LENGTH(N'dbo.SAFIR_CUST_ACC_LABEL', N'ACC_CRT') IS NULL
    ALTER TABLE [dbo].[SAFIR_CUST_ACC_LABEL] ADD [ACC_CRT] DATETIME NULL;
IF COL_LENGTH(N'dbo.SAFIR_CUST_ACC_OWNER', N'ACC_CRT') IS NULL
    ALTER TABLE [dbo].[SAFIR_CUST_ACC_OWNER] ADD [ACC_CRT] DATETIME NULL;
IF COL_LENGTH(N'dbo.SAFIR_CUST_ACC_OWNER', N'USER_CRT') IS NULL
    ALTER TABLE [dbo].[SAFIR_CUST_ACC_OWNER] ADD [USER_CRT] DATETIME NULL;
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
BEGIN
    DECLARE @Grp INT = ISNULL((SELECT TOP 1 GRP FROM [dbo].[TFORMS] WHERE FORMNAME = N'F_USER_PERMITION FORMS'), 1);
    IF NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'CUST_TAGS')
        INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
        VALUES (N'CUST_TAGS', N'مسئول و دسته‌بندی مشتری', 3, @Grp,
                (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());
END;
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SAL_CHEK]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SALA_DTL]', N'U') IS NOT NULL
BEGIN
    DECLARE @AdminId INT = (SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'F_USER_PERMITION FORMS');

    INSERT INTO [dbo].[SAL_CHEK] (USERCO, [OBJECT], RUN, SEE, INP, UPD, DEL, CRT)
    SELECT D.IDD, F.IDH,
           ISNULL(P.RUN, 0), ISNULL(P.SEE, 0), ISNULL(P.INP, 0), ISNULL(P.UPD, 0), ISNULL(P.DEL, 0),
           GETDATE()
    FROM [dbo].[SALA_DTL] D
    CROSS JOIN (SELECT IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'CUST_TAGS') F
    OUTER APPLY (SELECT TOP 1 S.RUN, S.SEE, S.INP, S.UPD, S.DEL
                 FROM [dbo].[SAL_CHEK] S
                 WHERE S.USERCO = D.IDD AND S.[OBJECT] = @AdminId) P
    WHERE D.IDD IS NOT NULL
      AND NOT EXISTS (
          SELECT 1 FROM [dbo].[SAL_CHEK] E
          WHERE E.USERCO = D.IDD AND E.[OBJECT] = F.IDH
      );
END;
GO

PRINT N'مسئول و دسته‌بندی مشتری: جدول‌های SAFIR_CUST_* و فرم CUST_TAGS آماده شد.';
GO";
    }
}
