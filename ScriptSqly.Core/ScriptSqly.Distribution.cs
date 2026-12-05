using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// پخش مویرگی در Safir: ظروف امانی (DIST_CONTAINER*)، سهمیه فروش (DIST_SALES_QUOTA) و پیش‌ویزیتِ آفلاین (DIST_OFFLINE_ORDER).
        /// متن زیر باید مو‌به‌مو با Server/Database/116-distribution.sql در مخزن Safir یکی بماند
        /// (آزمونِ DistributionTests.Migration_matches_the_ScriptSqly_copy_and_is_registered). idempotent است.
        /// </summary>
        private static void DistributionScript(SqlConnection db)
        {
            ExecuteBatches(db, DistributionSql);
        }

        private const string DistributionSql = @"/* ═══════════════════════════════════════════════════════════════════
   پخش مویرگی در Safir (Server/Distribution، صفحه های /containers، /sales-quota و /previsit).

   DIST_CONTAINER       — تعریف ظروف امانی (سبد، پالت، بشکه، کارتن برگشتی ...) با مبلغ ودیعه هر عدد.
   DIST_CONTAINER_MOVE  — گردش ظروف هر مشتری: هر سطر یک تحویل (QTY_OUT) یا برگشت (QTY_IN) با تاریخ شمسی
                          و شماره مرجع اختیاری (فاکتور یا حواله). مانده = جمع QTY_OUT - جمع QTY_IN.
   DIST_SALES_QUOTA     — سهمیه فروش یک کالا در یک بازه تاریخ (مقدار به واحد اصلی کالا). دامنه:
                          0 هر مشتری جداگانه، 1 یک مشتری، 2 سفارش های یک کاربر (ویزیتور)، 3 جمع همه.
                          BLOCK = 1 یعنی پیش فاکتور بیش از سهمیه ثبت نمی شود؛ 0 فقط هشدار.
                          مصرف از پیش فاکتورهای (TAG 20) غیر لغو همان بازه شمرده می شود.
   DIST_OFFLINE_ORDER   — سفارش های پیش ویزیت آفلاین که ثبت شده اند (شناسه دستگاه ← شماره پیش فاکتور)،
                          تا ارسال دوباره همان سفارش، پیش فاکتور تکراری نسازد.

   فرم های دسترسی در TFORMS: DIST_CONTAINER (ظروف امانی) با سطح فرم فاکتور فروش (HEAD_LST_FROOSH)
   و DIST_QUOTA (سهمیه فروش) با سطح فرم اعلامیه قیمت (PRELMPR)؛ هر کاربر یک بار.

   نرم افزار ویندوزی این جدول ها را نمی خواند و هیچ جدول موجودی دست نمی خورد. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'[dbo].[DIST_CONTAINER]', N'U') IS NULL
CREATE TABLE [dbo].[DIST_CONTAINER] (
    ID         INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_DIST_CONTAINER PRIMARY KEY,
    TITLE      NVARCHAR(100) NOT NULL,
    DEPOSIT    FLOAT         NOT NULL CONSTRAINT DF_DIST_CONTAINER_DEPOSIT DEFAULT 0,  -- ودیعه هر عدد (ریال)
    ITEM_CODE  NVARCHAR(15)  NULL,                                                       -- کالایی که در این ظرف می رود (فقط برای نمایش)
    ACTIVE     BIT           NOT NULL CONSTRAINT DF_DIST_CONTAINER_ACTIVE DEFAULT 1,
    UID        INT           NULL,
    CRT        DATETIME      NOT NULL CONSTRAINT DF_DIST_CONTAINER_CRT DEFAULT GETDATE()
);
GO

IF OBJECT_ID(N'[dbo].[DIST_CONTAINER_MOVE]', N'U') IS NULL
CREATE TABLE [dbo].[DIST_CONTAINER_MOVE] (
    ID         INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_DIST_CONTAINER_MOVE PRIMARY KEY,
    CONT_ID    INT           NOT NULL CONSTRAINT FK_DIST_CONTAINER_MOVE_CONT REFERENCES [dbo].[DIST_CONTAINER] (ID),
    CUST_NO    NVARCHAR(40)  NOT NULL,       -- CUST_HESAB.hes
    FDATE      BIGINT        NOT NULL,       -- yyyymmdd شمسی
    QTY_OUT    FLOAT         NOT NULL CONSTRAINT DF_DIST_CONTAINER_MOVE_OUT DEFAULT 0,
    QTY_IN     FLOAT         NOT NULL CONSTRAINT DF_DIST_CONTAINER_MOVE_IN DEFAULT 0,
    REF_NO     NVARCHAR(40)  NULL,
    NOTE       NVARCHAR(200) NULL,
    UID        INT           NULL,
    USER_NAME  NVARCHAR(40)  NULL,
    CRT        DATETIME      NOT NULL CONSTRAINT DF_DIST_CONTAINER_MOVE_CRT DEFAULT GETDATE()
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_DIST_CONTAINER_MOVE_CUST' AND object_id = OBJECT_ID(N'[dbo].[DIST_CONTAINER_MOVE]'))
CREATE INDEX IX_DIST_CONTAINER_MOVE_CUST ON [dbo].[DIST_CONTAINER_MOVE] (CUST_NO, CONT_ID) INCLUDE (QTY_OUT, QTY_IN, FDATE);
GO

IF OBJECT_ID(N'[dbo].[DIST_SALES_QUOTA]', N'U') IS NULL
CREATE TABLE [dbo].[DIST_SALES_QUOTA] (
    ID         INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_DIST_SALES_QUOTA PRIMARY KEY,
    TITLE      NVARCHAR(100) NULL,
    ITEM_CODE  NVARCHAR(15)  NOT NULL,       -- STUF_DEF.CODE
    FROM_DATE  BIGINT        NOT NULL,
    TO_DATE    BIGINT        NOT NULL,
    SCOPE      TINYINT       NOT NULL CONSTRAINT DF_DIST_SALES_QUOTA_SCOPE DEFAULT 0,
    CUST_NO    NVARCHAR(40)  NULL,           -- فقط SCOPE = 1
    USER_ID    INT           NULL,           -- فقط SCOPE = 2 (SALA_DTL.IDD)
    MAX_QTY    FLOAT         NOT NULL,       -- به واحد اصلی کالا
    BLOCK      BIT           NOT NULL CONSTRAINT DF_DIST_SALES_QUOTA_BLOCK DEFAULT 1,
    ACTIVE     BIT           NOT NULL CONSTRAINT DF_DIST_SALES_QUOTA_ACTIVE DEFAULT 1,
    UID        INT           NULL,
    CRT        DATETIME      NOT NULL CONSTRAINT DF_DIST_SALES_QUOTA_CRT DEFAULT GETDATE()
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_DIST_SALES_QUOTA_ITEM' AND object_id = OBJECT_ID(N'[dbo].[DIST_SALES_QUOTA]'))
CREATE INDEX IX_DIST_SALES_QUOTA_ITEM ON [dbo].[DIST_SALES_QUOTA] (ITEM_CODE, FROM_DATE, TO_DATE);
GO

IF OBJECT_ID(N'[dbo].[DIST_OFFLINE_ORDER]', N'U') IS NULL
CREATE TABLE [dbo].[DIST_OFFLINE_ORDER] (
    CLIENT_ID    UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_DIST_OFFLINE_ORDER PRIMARY KEY,
    NUMBER       FLOAT            NOT NULL,  -- HEAD_LST.NUMBER پیش فاکتور (TAG 20)
    UID          INT              NULL,
    DEVICE_TIME  DATETIME2        NULL,      -- زمان ثبت روی گوشی
    CRT          DATETIME         NOT NULL CONSTRAINT DF_DIST_OFFLINE_ORDER_CRT DEFAULT GETDATE()
);
GO

/* فرم های دسترسی */
IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'DIST_CONTAINER')
BEGIN
    DECLARE @Grp1 INT = ISNULL((SELECT TOP 1 GRP FROM [dbo].[TFORMS] WHERE FORMNAME = N'HEAD_LST_FROOSH'), 0);
    INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'DIST_CONTAINER', N'ظروف امانی مشتریان', 3, @Grp1,
            (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());
END;
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'DIST_QUOTA')
BEGIN
    DECLARE @Grp2 INT = ISNULL((SELECT TOP 1 GRP FROM [dbo].[TFORMS] WHERE FORMNAME = N'PRELMPR'), 0);
    INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'DIST_QUOTA', N'سهمیه فروش کالا', 3, @Grp2,
            (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());
END;
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SAL_CHEK]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SALA_DTL]', N'U') IS NOT NULL
BEGIN
    INSERT INTO [dbo].[SAL_CHEK] (USERCO, [OBJECT], RUN, SEE, INP, UPD, DEL, CRT)
    SELECT D.IDD, F.IDH,
           ISNULL(P.RUN, 0), ISNULL(P.SEE, 0), ISNULL(P.INP, 0), ISNULL(P.UPD, 0), ISNULL(P.DEL, 0),
           GETDATE()
    FROM [dbo].[SALA_DTL] D
    CROSS JOIN [dbo].[TFORMS] F
    OUTER APPLY (SELECT TOP 1 S.RUN, S.SEE, S.INP, S.UPD, S.DEL
                 FROM [dbo].[SAL_CHEK] S
                 JOIN [dbo].[TFORMS] SF ON SF.IDH = S.[OBJECT]
                 WHERE S.USERCO = D.IDD
                   AND SF.FORMNAME = CASE F.FORMNAME WHEN N'DIST_CONTAINER' THEN N'HEAD_LST_FROOSH' ELSE N'PRELMPR' END) P
    WHERE F.FORMNAME IN (N'DIST_CONTAINER', N'DIST_QUOTA')
      AND NOT EXISTS (
          SELECT 1 FROM [dbo].[SAL_CHEK] E
          WHERE E.USERCO = D.IDD AND E.[OBJECT] = F.IDH
      );
END;
GO

PRINT N'پخش مویرگی: ظروف امانی، سهمیه فروش و پیش ویزیت آفلاین آماده شد.';
GO";
    }
}
