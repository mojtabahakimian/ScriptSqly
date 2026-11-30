using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// فرم‌های SANAD_AMALKARD (صدور سند عملکرد) و WIN_ZCHRBI (پارامترهای خرید شیر) در TFORMS/SAL_CHEK.
        /// متن زیر باید مو‌به‌مو با Server/Database/99-special-f1-forms.sql در مخزن Safir یکی بماند.
        /// </summary>
        private static void SpecialF1FormsScript(SqlConnection db)
        {
            ExecuteBatches(db, SpecialF1FormsSql);
        }

        private const string SpecialF1FormsSql = @"/* ═══════════════════════════════════════════════════════════════════
   فرم‌های «صدور سند عملکرد» (SANAD_AMALKARD) و «پارامترهای خرید شیر» (WIN_ZCHRBI)
   در نرم‌افزار ویندوزی و اکسس از کلید مخفی Ctrl+F1 باز می‌شدند؛ در سفیر با گزینه‌ی
   مشخص در منو و مجوز جدا در TFORMS/SAL_CHEK تعریف می‌شوند.

   • SANAD_AMALKARD: در گروه حسابداری (GRP فرم SANAD_EKHTETAMIYAH)، مجوز اولیه از روی
     SANAD_EKHTETAMIYAH کپی می‌شود (SEE دیدن، INP صدور سند).
   • WIN_ZCHRBI: در گروه انبار (GRP فرم HEAD_LST_RASID)، مجوز اولیه از روی
     HEAD_LST_RASID کپی می‌شود (SEE دیدن گزارش و اکسل).

   ردیف موجود در SAL_CHEK هرگز دوباره نوشته نمی‌شود؛ idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO
SET XACT_ABORT ON;
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
BEGIN
    DECLARE @AccGrp INT = ISNULL((SELECT TOP 1 GRP FROM [dbo].[TFORMS] WHERE FORMNAME = N'SANAD_EKHTETAMIYAH'), 2);
    DECLARE @InvGrp INT = ISNULL((SELECT TOP 1 GRP FROM [dbo].[TFORMS] WHERE FORMNAME = N'HEAD_LST_RASID'), 6);

    IF NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'SANAD_AMALKARD')
        INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
        VALUES (N'SANAD_AMALKARD', N'صدور سند عملکرد', 3, @AccGrp,
                (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());

    IF NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'WIN_ZCHRBI')
        INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
        VALUES (N'WIN_ZCHRBI', N'پارامترهای خرید شیر', 3, @InvGrp,
                (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());
END;
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SAL_CHEK]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SALA_DTL]', N'U') IS NOT NULL
BEGIN
    DECLARE @CloseId INT = (SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'SANAD_EKHTETAMIYAH');
    DECLARE @RasidId INT = (SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'HEAD_LST_RASID');
    DECLARE @AmalId  INT = (SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'SANAD_AMALKARD');
    DECLARE @ZchrId  INT = (SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'WIN_ZCHRBI');

    IF @AmalId IS NOT NULL
        INSERT INTO [dbo].[SAL_CHEK] (USERCO, [OBJECT], RUN, SEE, INP, UPD, DEL, CRT)
        SELECT D.IDD, @AmalId,
               ISNULL(P.RUN, 0), ISNULL(P.SEE, 0), ISNULL(P.INP, 0), ISNULL(P.UPD, 0), ISNULL(P.DEL, 0),
               GETDATE()
        FROM [dbo].[SALA_DTL] D
        OUTER APPLY (SELECT TOP 1 S.RUN, S.SEE, S.INP, S.UPD, S.DEL
                     FROM [dbo].[SAL_CHEK] S
                     WHERE S.USERCO = D.IDD AND S.[OBJECT] = @CloseId) P
        WHERE D.IDD IS NOT NULL
          AND NOT EXISTS (
              SELECT 1 FROM [dbo].[SAL_CHEK] E
              WHERE E.USERCO = D.IDD AND E.[OBJECT] = @AmalId
          );

    IF @ZchrId IS NOT NULL
        INSERT INTO [dbo].[SAL_CHEK] (USERCO, [OBJECT], RUN, SEE, INP, UPD, DEL, CRT)
        SELECT D.IDD, @ZchrId,
               ISNULL(P.RUN, 0), ISNULL(P.SEE, 0), ISNULL(P.INP, 0), ISNULL(P.UPD, 0), ISNULL(P.DEL, 0),
               GETDATE()
        FROM [dbo].[SALA_DTL] D
        OUTER APPLY (SELECT TOP 1 S.RUN, S.SEE, S.INP, S.UPD, S.DEL
                     FROM [dbo].[SAL_CHEK] S
                     WHERE S.USERCO = D.IDD AND S.[OBJECT] = @RasidId) P
        WHERE D.IDD IS NOT NULL
          AND NOT EXISTS (
              SELECT 1 FROM [dbo].[SAL_CHEK] E
              WHERE E.USERCO = D.IDD AND E.[OBJECT] = @ZchrId
          );
END;
GO

PRINT N'فرم‌های SANAD_AMALKARD و WIN_ZCHRBI آماده شدند.';
GO
";
    }
}
