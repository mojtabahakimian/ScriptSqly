using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// گلوگاه های کنترلی Safir (۱۲۹): ستون های وضعیت و پرداخت وام در PAY2_LOAN و فرم های LOAN_OK و LOAN_OK_CEO.
        /// متن زیر باید مو‌به‌مو با Server/Database/129-control-gates.sql در مخزن Safir یکی بماند. idempotent است.
        /// </summary>
        private static void ControlGatesScript(SqlConnection db)
        {
            ExecuteBatches(db, ControlGatesSql);
        }

        private const string ControlGatesSql = @"/* ═══════════════════════════════════════════════════════════════════
   گلوگاه های کنترلی (Server/Gates): وام کارکنان «درخواست، تایید، پرداخت از خزانه».

   ستون های تازه PAY2_LOAN (همه NULL پذیر؛ ردیف های موجود دست نمی خورند):
   GATE_STATUS  — NULL بی قفل (همه وام های قبلی)، ۱ منتظر تایید، ۲ منتظر تایید مدیر عامل،
                  ۳ منتظر پرداخت از خزانه، ۴ پرداخت شده، ۹ رد شده. تا پرداخت نشده IS_ACTIVE = 0
                  است تا قسطی از حقوق کم نشود (SP محاسبه فقط IS_ACTIVE = 1 را می خواند).
   GATE_OK_BY / GATE_OK_AT    — تایید کننده و زمان تایید.
   GATE_CEO_BY / GATE_CEO_AT  — تایید مدیر عامل (وقتی مبلغ از سقف تنظیم شده بیشتر است).
   GATE_NOTE    — دلیل رد.
   PAID_TR / PAID_IDH — سطر خزانه ای که وام را پرداخت کرده (PGET_HED.ID و PGET_LST.IDH).

   فرم های LOAN_OK «تایید وام کارکنان» و LOAN_OK_CEO «تایید وام کارکنان (مدیر عامل)» در TFORMS؛
   مجوز اولیه از فرم «تعیین سطح دسترسی» کپی می شود و ردیف موجود SAL_CHEK دوباره نوشته نمی شود.
   کلیدهای روشن و خاموش در GENERAL_OPTIONS اند (GATE_LOAN، GATE_LOAN_CEO_MIN، GATE_STOCK) و
   مهاجرت لازم ندارند. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.PAY2_LOAN', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.PAY2_LOAN', N'GATE_STATUS') IS NULL
    ALTER TABLE dbo.PAY2_LOAN ADD
        GATE_STATUS TINYINT       NULL,
        GATE_OK_BY  INT           NULL,
        GATE_OK_AT  DATETIME      NULL,
        GATE_CEO_BY INT           NULL,
        GATE_CEO_AT DATETIME      NULL,
        GATE_NOTE   NVARCHAR(200) NULL,
        PAID_TR     INT           NULL,
        PAID_IDH    INT           NULL;
GO

IF OBJECT_ID(N'dbo.PAY2_LOAN', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_PAY2_LOAN_PAID_IDH' AND object_id = OBJECT_ID(N'dbo.PAY2_LOAN'))
    CREATE INDEX IX_PAY2_LOAN_PAID_IDH ON dbo.PAY2_LOAN (PAID_IDH) WHERE PAID_IDH IS NOT NULL;
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
BEGIN
    DECLARE @Grp INT = ISNULL((SELECT TOP 1 GRP FROM [dbo].[TFORMS] WHERE FORMNAME = N'F_USER_PERMITION FORMS'), 1);

    IF NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'LOAN_OK')
        INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
        VALUES (N'LOAN_OK', N'تایید وام کارکنان', 3, @Grp,
                (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());

    IF NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'LOAN_OK_CEO')
        INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
        VALUES (N'LOAN_OK_CEO', N'تایید وام کارکنان (مدیر عامل)', 3, @Grp,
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
    CROSS JOIN (SELECT IDH FROM [dbo].[TFORMS] WHERE FORMNAME IN (N'LOAN_OK', N'LOAN_OK_CEO')) F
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

PRINT N'گلوگاه های کنترلی: ستون های وضعیت وام و فرم های LOAN_OK و LOAN_OK_CEO آماده شدند.';
GO";
    }
}
