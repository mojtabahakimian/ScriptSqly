using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// بودجه حساب‌ها و مقایسه با عملکرد در Safir (جدول ACC_BUDGET و فرم ACC_BUDGET).
        /// متن زیر باید مو‌به‌مو با Server/Database/112-account-budget.sql در مخزن Safir یکی بماند.
        /// </summary>
        private static void AccountBudgetScript(SqlConnection db)
        {
            ExecuteBatches(db, AccountBudgetSql);
        }

        private const string AccountBudgetSql = @"/* ═══════════════════════════════════════════════════════════════════
   بودجه حساب‌ها و مقایسه با عملکرد در Safir (/budget، Server/Controllers/BudgetController).

   • ACC_BUDGET — بودجه‌ی هر حساب کل (HES_M = 0) یا معین در دوازده ماهِ همین سال مالی (M1 تا M12).
                  هر سال مالی دیتابیسِ خودش را دارد، پس ستونِ سال ندارد و «ایجاد سال مالی جدید» آن را نمی‌برد.
                  NATURE: ۱ = بدهکار (هزینه، دارایی؛ عملکرد = بدهکار − بستانکار)،
                          ۲ = بستانکار (درآمد؛ عملکرد = بستانکار − بدهکار).
                  برای یک کل، یا خودِ کل بودجه دارد یا معین‌هایش (سرور می‌سنجد) تا جمع دو بار شمرده نشود.
   • فرمِ ACC_BUDGET «بودجه حساب‌ها» در TFORMS (گروهِ حسابداری، همان گروهِ TNAM): دیدن SEE، ثبت INP، اصلاح UPD، حذف DEL.
     مجوزِ اولیه از فرمِ BUDGET0 (بودجه ِ نرم‌افزار ویندوزی) کپی می‌شود و اگر نبود از TNAM.
     ردیفِ موجود در SAL_CHEK هرگز دوباره نوشته نمی‌شود.

   جدول‌های BUGET_MAIN و BUGET_DEFAULT ِ WPF (پیش‌بینیِ ورودِ نقدی از فروش و چک) دست نمی‌خورند.
   نرم‌افزار ویندوزی ACC_BUDGET را نمی‌خواند. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO
SET XACT_ABORT ON;
GO

IF OBJECT_ID(N'dbo.ACC_BUDGET', N'U') IS NULL
CREATE TABLE dbo.ACC_BUDGET (
    ID      INT IDENTITY(1, 1) NOT NULL CONSTRAINT PK_ACC_BUDGET PRIMARY KEY,
    HES_K   INT            NOT NULL,                 -- TOTA_HES.NUMBER
    HES_M   INT            NOT NULL CONSTRAINT DF_ACC_BUDGET_HES_M DEFAULT 0,   -- DETA_HES.NUMBER؛ ۰ = کلِ حساب
    NATURE  TINYINT        NOT NULL CONSTRAINT DF_ACC_BUDGET_NATURE DEFAULT 1,
    M1  FLOAT NOT NULL CONSTRAINT DF_ACC_BUDGET_M1  DEFAULT 0,
    M2  FLOAT NOT NULL CONSTRAINT DF_ACC_BUDGET_M2  DEFAULT 0,
    M3  FLOAT NOT NULL CONSTRAINT DF_ACC_BUDGET_M3  DEFAULT 0,
    M4  FLOAT NOT NULL CONSTRAINT DF_ACC_BUDGET_M4  DEFAULT 0,
    M5  FLOAT NOT NULL CONSTRAINT DF_ACC_BUDGET_M5  DEFAULT 0,
    M6  FLOAT NOT NULL CONSTRAINT DF_ACC_BUDGET_M6  DEFAULT 0,
    M7  FLOAT NOT NULL CONSTRAINT DF_ACC_BUDGET_M7  DEFAULT 0,
    M8  FLOAT NOT NULL CONSTRAINT DF_ACC_BUDGET_M8  DEFAULT 0,
    M9  FLOAT NOT NULL CONSTRAINT DF_ACC_BUDGET_M9  DEFAULT 0,
    M10 FLOAT NOT NULL CONSTRAINT DF_ACC_BUDGET_M10 DEFAULT 0,
    M11 FLOAT NOT NULL CONSTRAINT DF_ACC_BUDGET_M11 DEFAULT 0,
    M12 FLOAT NOT NULL CONSTRAINT DF_ACC_BUDGET_M12 DEFAULT 0,
    NOTE    NVARCHAR(200)  NULL,
    CRT     DATETIME       NOT NULL CONSTRAINT DF_ACC_BUDGET_CRT DEFAULT GETDATE(),
    UID     INT            NULL,
    UPD     DATETIME       NULL,
    UPD_UID INT            NULL,
    CONSTRAINT UX_ACC_BUDGET_HES UNIQUE (HES_K, HES_M),
    CONSTRAINT CK_ACC_BUDGET_NATURE CHECK (NATURE IN (1, 2))
);
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'ACC_BUDGET')
BEGIN
    DECLARE @AccGrp INT = ISNULL((SELECT TOP 1 GRP FROM [dbo].[TFORMS] WHERE FORMNAME = N'TNAM'), 2);
    INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'ACC_BUDGET', N'بودجه حساب‌ها', 3, @AccGrp,
            (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());
END;
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SAL_CHEK]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SALA_DTL]', N'U') IS NOT NULL
BEGIN
    DECLARE @BudgetId INT = (SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'ACC_BUDGET');
    DECLARE @SourceId INT = ISNULL((SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'BUDGET0'),
                                   (SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'TNAM'));

    IF @BudgetId IS NOT NULL
        INSERT INTO [dbo].[SAL_CHEK] (USERCO, [OBJECT], RUN, SEE, INP, UPD, DEL, CRT)
        SELECT D.IDD, @BudgetId,
               ISNULL(P.RUN, 0), ISNULL(P.SEE, 0), ISNULL(P.INP, 0), ISNULL(P.UPD, 0), ISNULL(P.DEL, 0),
               GETDATE()
        FROM [dbo].[SALA_DTL] D
        OUTER APPLY (SELECT TOP 1 S.RUN, S.SEE, S.INP, S.UPD, S.DEL
                     FROM [dbo].[SAL_CHEK] S
                     WHERE S.USERCO = D.IDD AND S.[OBJECT] = @SourceId) P
        WHERE D.IDD IS NOT NULL
          AND NOT EXISTS (
              SELECT 1 FROM [dbo].[SAL_CHEK] E
              WHERE E.USERCO = D.IDD AND E.[OBJECT] = @BudgetId
          );
END;
GO

PRINT N'«بودجه حساب‌ها»: جدول ACC_BUDGET و فرم ACC_BUDGET آماده شد.';
GO";
    }
}
