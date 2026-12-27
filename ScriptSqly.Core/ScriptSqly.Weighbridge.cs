using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// توزین باسکول (مهاجرت ۱۴۵): SAFIR_WEIGH، SAFIR_WEIGH_DOC و SAFIR_WEIGH_READING و فرم‌های SAFIR_SCALE و SAFIR_SCALE_MANUAL.
        /// سندها، کالا و جدول‌های حساب دست نمی‌خورند.
        ///
        /// متن زیر باید مو‌به‌مو با Server/Database/145-weighbridge.sql در مخزن Safir یکی بماند. idempotent است.
        /// </summary>
        private static void WeighbridgeScript(SqlConnection db)
        {
            ExecuteBatches(db, WeighbridgeSql);
        }

        private const string WeighbridgeSql = @"/* ═══════════════════════════════════════════════════════════════════
   توزین باسکول (مهاجرت ۱۴۵): قبض دو مرحله‌ای، دفتر وزن‌های باسکول و وصل قبض به رسید و حواله انبار
   (Server/Scale/ScaleService).

   • SAFIR_WEIGH: قبض. W1 و W2 توزین اول و دوم به کیلوگرم؛ HOW: 1 باسکول، 2 دستی، 3 آزمایشی؛ SRC نام باسکول یا دلیل وزن دستی.
     وزن‌ها بعد از ثبت عوض نمی‌شوند؛ قبض اشتباه باطل می‌شود و می‌ماند.
   • SAFIR_WEIGH_DOC: سندهای هر قبض (TAG و NUMBER ِ HEAD_LST: 1 رسید خرید، 2 حواله فروش). حذف سند فقط همین پیوند را پاک می‌کند.
   • SAFIR_WEIGH_READING: هر وزن پایداری که برنامه کنار باسکول فرستاده؛ PASS یعنی یک بار آمدن خودرو روی باسکول.
   به سندها، کالا و حساب‌ها هیچ ستونی اضافه نمی‌شود. تنظیم‌ها در GENERAL_OPTIONS است (SCALE_TOLERANCE و SCALE_MIN_KG).
   فرم SAFIR_SCALE مجوز اولیه‌اش را از رسید و حواله انبار می‌گیرد؛ SAFIR_SCALE_MANUAL (وزن دستی) به هیچ‌کس داده نمی‌شود. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.SAFIR_WEIGH', N'U') IS NULL
CREATE TABLE dbo.SAFIR_WEIGH (
    ID          INT            IDENTITY(1,1) NOT NULL CONSTRAINT PK_SAFIR_WEIGH PRIMARY KEY,
    NO          INT            NOT NULL CONSTRAINT UX_SAFIR_WEIGH_NO UNIQUE,
    DATE_N      BIGINT         NOT NULL,   -- تاریخ شمسی توزین اول
    KIND        TINYINT        NOT NULL,   -- 1 ورود بار، 2 خروج بار، 3 فقط توزین
    PLATE       NVARCHAR(40)   NOT NULL,
    PLATE_KEY   NVARCHAR(40)   NOT NULL,   -- پلاک یک‌شکل برای پیدا کردن قبض باز همان خودرو
    DRIVER      NVARCHAR(50)   NULL,
    DRIVER_MOB  NVARCHAR(25)   NULL,
    TRUCK       NVARCHAR(50)   NULL,
    BARNAMEH    NVARCHAR(25)   NULL,
    HES         NVARCHAR(50)   NULL,
    PARTY       NVARCHAR(200)  NULL,
    CODE        NVARCHAR(15)   NULL,
    GOODS       NVARCHAR(200)  NULL,
    ANBAR       INT            NULL,
    REQ_NO      FLOAT          NULL,       -- شماره درخواست خرید
    W1          FLOAT          NOT NULL,
    AT1         DATETIME       NOT NULL,
    HOW1        TINYINT        NOT NULL,
    SRC1        NVARCHAR(200)  NULL,
    BY1         NVARCHAR(50)   NULL,
    W2          FLOAT          NULL,
    AT2         DATETIME       NULL,
    HOW2        TINYINT        NULL,
    SRC2        NVARCHAR(200)  NULL,
    BY2         NVARCHAR(50)   NULL,
    CLOSED      BIT            NOT NULL CONSTRAINT DF_SAFIR_WEIGH_CLOSED DEFAULT (0),
    DEDUCT      FLOAT          NOT NULL CONSTRAINT DF_SAFIR_WEIGH_DEDUCT DEFAULT (0),
    DEDUCT_WHY  NVARCHAR(200)  NULL,
    NOTE        NVARCHAR(500)  NULL,
    CANCEL_AT   DATETIME       NULL,
    CANCEL_BY   NVARCHAR(50)   NULL,
    CANCEL_WHY  NVARCHAR(200)  NULL,
    USERCO      INT            NULL,
    CRT         DATETIME       NOT NULL CONSTRAINT DF_SAFIR_WEIGH_CRT DEFAULT (GETDATE()),
    UPD         DATETIME       NOT NULL CONSTRAINT DF_SAFIR_WEIGH_UPD DEFAULT (GETDATE())
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_WEIGH_DATE' AND object_id = OBJECT_ID(N'dbo.SAFIR_WEIGH'))
    CREATE INDEX IX_SAFIR_WEIGH_DATE ON dbo.SAFIR_WEIGH (DATE_N);
GO

/* تغییر کد کالا در قبض هم می‌آید؛ با حذف کالا قبض می‌ماند و فقط کدش خالی می‌شود. */
IF OBJECT_ID(N'dbo.STUF_DEF', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_SAFIR_WEIGH_STUF_DEF')
BEGIN TRY
    ALTER TABLE dbo.SAFIR_WEIGH ADD CONSTRAINT FK_SAFIR_WEIGH_STUF_DEF
        FOREIGN KEY (CODE) REFERENCES dbo.STUF_DEF (CODE) ON UPDATE CASCADE ON DELETE SET NULL;
END TRY
BEGIN CATCH
    PRINT N'کلید خارجی SAFIR_WEIGH به کالا ساخته نشد: ' + ERROR_MESSAGE();
END CATCH;
GO

IF OBJECT_ID(N'dbo.SAFIR_WEIGH_DOC', N'U') IS NULL
CREATE TABLE dbo.SAFIR_WEIGH_DOC (
    WEIGH_ID    INT            NOT NULL CONSTRAINT FK_SAFIR_WEIGH_DOC_WEIGH REFERENCES dbo.SAFIR_WEIGH (ID),
    TAG         FLOAT          NOT NULL,
    NUMBER      FLOAT          NOT NULL,
    USERCO      INT            NULL,
    CRT         DATETIME       NOT NULL CONSTRAINT DF_SAFIR_WEIGH_DOC_CRT DEFAULT (GETDATE()),
    CONSTRAINT PK_SAFIR_WEIGH_DOC PRIMARY KEY (WEIGH_ID, TAG, NUMBER)
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_WEIGH_DOC_NUMBER' AND object_id = OBJECT_ID(N'dbo.SAFIR_WEIGH_DOC'))
    CREATE INDEX IX_SAFIR_WEIGH_DOC_NUMBER ON dbo.SAFIR_WEIGH_DOC (NUMBER, TAG);
GO

/* سندی که حذف شود قبض را آزاد می‌کند؛ وگرنه سند تازه با همان شماره به قبض قدیمی می‌چسبید. */
IF OBJECT_ID(N'dbo.HEAD_LST', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_SAFIR_WEIGH_DOC_HEAD_LST')
BEGIN TRY
    ALTER TABLE dbo.SAFIR_WEIGH_DOC ADD CONSTRAINT FK_SAFIR_WEIGH_DOC_HEAD_LST
        FOREIGN KEY (NUMBER, TAG) REFERENCES dbo.HEAD_LST (NUMBER, TAG) ON UPDATE CASCADE ON DELETE CASCADE;
END TRY
BEGIN CATCH
    PRINT N'کلید خارجی SAFIR_WEIGH_DOC به سندها ساخته نشد: ' + ERROR_MESSAGE();
END CATCH;
GO

IF OBJECT_ID(N'dbo.SAFIR_WEIGH_READING', N'U') IS NULL
CREATE TABLE dbo.SAFIR_WEIGH_READING (
    ID          BIGINT           IDENTITY(1,1) NOT NULL CONSTRAINT PK_SAFIR_WEIGH_READING PRIMARY KEY,
    RID         UNIQUEIDENTIFIER NOT NULL CONSTRAINT UX_SAFIR_WEIGH_READING_RID UNIQUE,   -- شناسه‌ای که خود برنامه ساخته؛ دوباره فرستادن دو بار نمی‌نشیند
    PASS        UNIQUEIDENTIFIER NOT NULL,
    DEV         NVARCHAR(20)     NOT NULL,
    DEV_NAME    NVARCHAR(60)     NOT NULL,
    KG          FLOAT            NOT NULL,
    KG_AT       DATETIME         NOT NULL,
    TEST        BIT              NOT NULL CONSTRAINT DF_SAFIR_WEIGH_READING_TEST DEFAULT (0),
    WEIGH_ID    INT              NULL CONSTRAINT FK_SAFIR_WEIGH_READING_WEIGH REFERENCES dbo.SAFIR_WEIGH (ID),
    CRT         DATETIME         NOT NULL CONSTRAINT DF_SAFIR_WEIGH_READING_CRT DEFAULT (GETDATE())
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_WEIGH_READING_AT' AND object_id = OBJECT_ID(N'dbo.SAFIR_WEIGH_READING'))
    CREATE INDEX IX_SAFIR_WEIGH_READING_AT ON dbo.SAFIR_WEIGH_READING (KG_AT);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_WEIGH_READING_PASS' AND object_id = OBJECT_ID(N'dbo.SAFIR_WEIGH_READING'))
    CREATE INDEX IX_SAFIR_WEIGH_READING_PASS ON dbo.SAFIR_WEIGH_READING (PASS, ID) INCLUDE (WEIGH_ID);
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
BEGIN
    DECLARE @Grp INT = ISNULL((SELECT TOP 1 GRP FROM [dbo].[TFORMS] WHERE FORMNAME = N'HEAD_LST_RASID'), 3);
    IF NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'SAFIR_SCALE')
        INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
        VALUES (N'SAFIR_SCALE', N'توزین باسکول', 3, @Grp, (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());
    IF NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'SAFIR_SCALE_MANUAL')
        INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
        VALUES (N'SAFIR_SCALE_MANUAL', N'وزن دستی باسکول', 3, @Grp, (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());
END;
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SAL_CHEK]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SALA_DTL]', N'U') IS NOT NULL
BEGIN
    INSERT INTO [dbo].[SAL_CHEK] (USERCO, [OBJECT], RUN, SEE, INP, UPD, DEL, CRT)
    SELECT D.IDD, F.IDH, ISNULL(P.RUN, 0), ISNULL(P.SEE, 0), ISNULL(P.INP, 0), ISNULL(P.UPD, 0), ISNULL(P.DEL, 0), GETDATE()
    FROM [dbo].[SALA_DTL] D
    CROSS JOIN [dbo].[TFORMS] F
    OUTER APPLY (SELECT MAX(CASE WHEN ISNULL(S.RUN, 0) <> 0 THEN 1 ELSE 0 END) RUN, MAX(CASE WHEN ISNULL(S.SEE, 0) <> 0 THEN 1 ELSE 0 END) SEE,
                        MAX(CASE WHEN ISNULL(S.INP, 0) <> 0 THEN 1 ELSE 0 END) INP, MAX(CASE WHEN ISNULL(S.UPD, 0) <> 0 THEN 1 ELSE 0 END) UPD,
                        MAX(CASE WHEN ISNULL(S.DEL, 0) <> 0 THEN 1 ELSE 0 END) DEL
                 FROM [dbo].[SAL_CHEK] S JOIN [dbo].[TFORMS] R ON R.IDH = S.[OBJECT] AND R.FORMNAME IN (N'HEAD_LST_RASID', N'HEAD_LST_HAVL')
                 WHERE S.USERCO = D.IDD AND F.FORMNAME = N'SAFIR_SCALE') P
    WHERE D.IDD IS NOT NULL
      AND F.FORMNAME IN (N'SAFIR_SCALE', N'SAFIR_SCALE_MANUAL')
      AND NOT EXISTS (SELECT 1 FROM [dbo].[SAL_CHEK] E WHERE E.USERCO = D.IDD AND E.[OBJECT] = F.IDH);
END;
GO

PRINT N'توزین باسکول: جدول‌های SAFIR_WEIGH_* و فرم‌های SAFIR_SCALE و SAFIR_SCALE_MANUAL آماده شدند.';
GO
";
    }
}
