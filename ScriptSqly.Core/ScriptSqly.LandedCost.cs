using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// «برگه هزینه خرید» در Safir — تسهیم هزینه‌های جانبی خرید روی بهای کالا (SAFIR_LANDED_COST، _RECEIPT، _ALLOC و فرم SAFIR_LANDED_COST).
        /// متن زیر باید مو‌به‌مو با Server/Database/102-landed-cost.sql در مخزن Safir یکی بماند.
        /// </summary>
        private static void LandedCostScript(SqlConnection db)
        {
            ExecuteBatches(db, LandedCostSql);
        }

        private const string LandedCostSql = @"/* ═══════════════════════════════════════════════════════════════════
   «برگه هزینه خرید» — تسهیم هزینه‌های جانبی خرید (حمل، بیمه، گمرک و ترخیص، اصلاح بها)
   روی بهای کالای رسیدهای انبار خرید (Server/LandedCost/LandedCostService).

   SAFIR_LANDED_COST          — سربرگ برگه: تاریخ، نوع، مبلغ، روش تسهیم، حساب بستانکار و شماره سند
                                (N_S خالی = پیش‌نویس؛ پر = ثبت‌شده و در نرخ میانگین اثر دارد).
   SAFIR_LANDED_COST_RECEIPT  — رسیدهای خرید (HEAD_LST.NUMBER ِ TAG 1) که برگه روی آن‌هاست.
   SAFIR_LANDED_COST_ALLOC    — سهم هر سطر رسید (INVO_LST.id) از مبلغ برگه.

   مبلغ سطر رسید و فاکتور فروشنده (INVO_LST.MABL_K) دست نمی‌خورد. بازسازی نرخ میانگین سفیر (S07A) سهم
   برگه‌های ثبت‌شده را به ارزش ورود همان سطر اضافه می‌کند.
   فرم دسترسی SAFIR_LANDED_COST در گروه فاکتور خرید؛ مجوز اولیه از HEAD_LST_KHAREED کپی می‌شود.

   نرم افزار ویندوزی این جدول‌ها را نمی‌خواند. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.SAFIR_LANDED_COST', N'U') IS NULL
CREATE TABLE dbo.SAFIR_LANDED_COST (
    ID          INT            IDENTITY(1,1) NOT NULL CONSTRAINT PK_SAFIR_LANDED_COST PRIMARY KEY,
    DATE_N      BIGINT         NOT NULL,
    KIND        TINYINT        NOT NULL,
    TITLE       NVARCHAR(200)  NULL,
    AMOUNT      FLOAT          NOT NULL,
    METHOD      TINYINT        NOT NULL,
    CREDIT_HES  NVARCHAR(60)   NOT NULL,
    N_S         FLOAT          NULL,       -- DEED_HED.N_S ِ سند برگه؛ خالی = پیش‌نویس
    USER_NAME   NVARCHAR(50)   NULL,
    UID         INT            NULL,
    CRT         DATETIME2      NOT NULL CONSTRAINT DF_SAFIR_LANDED_COST_CRT DEFAULT SYSDATETIME(),
    POSTED_AT   DATETIME2      NULL
);
GO

IF OBJECT_ID(N'dbo.SAFIR_LANDED_COST_RECEIPT', N'U') IS NULL
CREATE TABLE dbo.SAFIR_LANDED_COST_RECEIPT (
    COST_ID     INT            NOT NULL CONSTRAINT FK_SAFIR_LANDED_COST_RECEIPT_COST
                               REFERENCES dbo.SAFIR_LANDED_COST (ID) ON DELETE CASCADE,
    NUMBER      FLOAT          NOT NULL,   -- HEAD_LST.NUMBER ِ رسید (TAG 1)
    CONSTRAINT PK_SAFIR_LANDED_COST_RECEIPT PRIMARY KEY (COST_ID, NUMBER)
);
GO

IF OBJECT_ID(N'dbo.SAFIR_LANDED_COST_ALLOC', N'U') IS NULL
CREATE TABLE dbo.SAFIR_LANDED_COST_ALLOC (
    COST_ID     INT            NOT NULL CONSTRAINT FK_SAFIR_LANDED_COST_ALLOC_COST
                               REFERENCES dbo.SAFIR_LANDED_COST (ID) ON DELETE CASCADE,
    INVO_ID     BIGINT         NOT NULL,   -- INVO_LST.id ِ سطر رسید
    AMOUNT      FLOAT          NOT NULL,
    CONSTRAINT PK_SAFIR_LANDED_COST_ALLOC PRIMARY KEY (COST_ID, INVO_ID)
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_LANDED_COST_ALLOC_INVO' AND object_id = OBJECT_ID(N'dbo.SAFIR_LANDED_COST_ALLOC'))
    CREATE INDEX IX_SAFIR_LANDED_COST_ALLOC_INVO ON dbo.SAFIR_LANDED_COST_ALLOC (INVO_ID) INCLUDE (AMOUNT);
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'SAFIR_LANDED_COST')
BEGIN
    DECLARE @Grp INT = ISNULL((SELECT TOP 1 GRP FROM [dbo].[TFORMS] WHERE FORMNAME = N'HEAD_LST_KHAREED'), 4);
    INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'SAFIR_LANDED_COST', N'برگه هزینه خرید و تسهیم روی بهای کالا (فقط سفیر)', 3, @Grp,
            (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());
END;
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SAL_CHEK]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SALA_DTL]', N'U') IS NOT NULL
BEGIN
    DECLARE @FactId INT = (SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'HEAD_LST_KHAREED');
    DECLARE @CostId INT = (SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'SAFIR_LANDED_COST');

    IF @CostId IS NOT NULL
        INSERT INTO [dbo].[SAL_CHEK] (USERCO, [OBJECT], RUN, SEE, INP, UPD, DEL, CRT)
        SELECT D.IDD, @CostId,
               ISNULL(P.RUN, 0), ISNULL(P.SEE, 0), ISNULL(P.INP, 0), ISNULL(P.UPD, 0), ISNULL(P.DEL, 0),
               GETDATE()
        FROM [dbo].[SALA_DTL] D
        OUTER APPLY (SELECT TOP 1 S.RUN, S.SEE, S.INP, S.UPD, S.DEL
                     FROM [dbo].[SAL_CHEK] S
                     WHERE S.USERCO = D.IDD AND S.[OBJECT] = @FactId) P
        WHERE D.IDD IS NOT NULL
          AND NOT EXISTS (
              SELECT 1 FROM [dbo].[SAL_CHEK] E
              WHERE E.USERCO = D.IDD AND E.[OBJECT] = @CostId
          );
END;
GO

PRINT N'«برگه هزینه خرید»: جدول‌های SAFIR_LANDED_COST و فرم SAFIR_LANDED_COST آماده شدند.';
GO";
    }
}
