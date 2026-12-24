using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// سامانه جامع تجارت (مهاجرت ۱۴۲): SAFIR_NTSW_ITEM، PARTY، ANBAR، DOC، EXPORT، TEMPLATE و CONFIG و فرم SAFIR_NTSW.
        /// فاکتور، کالا، انبار و جدول‌های حساب دست نمی‌خورند.
        ///
        /// متن زیر باید مو‌به‌مو با Server/Database/142-ntsw.sql در مخزن Safir یکی بماند. idempotent است.
        /// </summary>
        private static void NtswScript(SqlConnection db)
        {
            ExecuteBatches(db, NtswSql);
        }

        private const string NtswSql = @"/* ═══════════════════════════════════════════════════════════════════
   سامانه جامع تجارت (مهاجرت ۱۴۲): آماده کردن فایل اکسل فروش و جابه‌جایی برای ntsw.ir و پیگیری ثبت هر سند
   (Server/Ntsw/NtswService).

   • SAFIR_NTSW_ITEM: شناسه کالا در سامانه برای هر کد کالا، ضریب تبدیل به واحد سامانه و «مشمول نیست».
   • SAFIR_NTSW_PARTY: کد نقش تجاری، نوع خریدار و کدپستی مقصد هر مشتری (HES کلید خارجی ندارد).
   • SAFIR_NTSW_ANBAR: کدپستی هر انبار.
   • SAFIR_NTSW_DOC: وضعیت ثبت هر سند (TAG و NUMBER ِ HEAD_LST)، شماره پیگیری، بارنامه و خریدار خاص همان سند.
   • SAFIR_NTSW_EXPORT: فایل‌های ساخته‌شده. SAFIR_NTSW_TEMPLATE: قالب روز سامانه. SAFIR_NTSW_CONFIG: تنظیم‌ها.
   هیچ ستونی به فاکتور، کالا، انبار یا حساب‌ها اضافه نمی‌شود.
   فرم دسترسی SAFIR_NTSW در گروه فاکتور فروش؛ مجوز اولیه از HEAD_LST_FROOSH کپی می‌شود. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.SAFIR_NTSW_ITEM', N'U') IS NULL
CREATE TABLE dbo.SAFIR_NTSW_ITEM (
    CODE        NVARCHAR(15)   NOT NULL CONSTRAINT PK_SAFIR_NTSW_ITEM PRIMARY KEY,
    TRADE_ID    NVARCHAR(13)   NULL,       -- خالی = همان STUF_DEF.sstid
    EXEMPT      BIT            NOT NULL CONSTRAINT DF_SAFIR_NTSW_ITEM_EXEMPT DEFAULT (0),
    FACTOR      DECIMAL(18,6)  NULL,       -- یک واحد اصلی کالا = چند واحد سامانه؛ خالی = ۱
    USERCO      INT            NULL,
    UPD         DATETIME       NOT NULL CONSTRAINT DF_SAFIR_NTSW_ITEM_UPD DEFAULT (GETDATE())
);
GO

/* تغییر کد کالا تنظیمش را هم می‌برد و حذف کالا پاکش می‌کند؛ اگر نوع ستون کد در دیتابیس قدیمی فرق دارد، بی کلید کار می‌کند. */
IF OBJECT_ID(N'dbo.STUF_DEF', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_SAFIR_NTSW_ITEM_STUF_DEF')
BEGIN TRY
    ALTER TABLE dbo.SAFIR_NTSW_ITEM ADD CONSTRAINT FK_SAFIR_NTSW_ITEM_STUF_DEF
        FOREIGN KEY (CODE) REFERENCES dbo.STUF_DEF (CODE) ON UPDATE CASCADE ON DELETE CASCADE;
END TRY
BEGIN CATCH
    PRINT N'کلید خارجی SAFIR_NTSW_ITEM به کالا ساخته نشد: ' + ERROR_MESSAGE();
END CATCH;
GO

IF OBJECT_ID(N'dbo.SAFIR_NTSW_PARTY', N'U') IS NULL
CREATE TABLE dbo.SAFIR_NTSW_PARTY (
    HES         NVARCHAR(50)   NOT NULL CONSTRAINT PK_SAFIR_NTSW_PARTY PRIMARY KEY,
    ROLE_CODE   NVARCHAR(20)   NULL,
    KIND        TINYINT        NOT NULL CONSTRAINT DF_SAFIR_NTSW_PARTY_KIND DEFAULT (0),   -- 0 خودکار، 1 فعال اقتصادی، 2 مصرف‌کننده
    POSTAL      NVARCHAR(10)   NULL,
    USERCO      INT            NULL,
    UPD         DATETIME       NOT NULL CONSTRAINT DF_SAFIR_NTSW_PARTY_UPD DEFAULT (GETDATE())
);
GO

IF OBJECT_ID(N'dbo.SAFIR_NTSW_ANBAR', N'U') IS NULL
CREATE TABLE dbo.SAFIR_NTSW_ANBAR (
    ANBAR       INT            NOT NULL CONSTRAINT PK_SAFIR_NTSW_ANBAR PRIMARY KEY,
    POSTAL      NVARCHAR(10)   NOT NULL,
    USERCO      INT            NULL,
    UPD         DATETIME       NOT NULL CONSTRAINT DF_SAFIR_NTSW_ANBAR_UPD DEFAULT (GETDATE())
);
GO

IF OBJECT_ID(N'dbo.SAFIR_NTSW_DOC', N'U') IS NULL
CREATE TABLE dbo.SAFIR_NTSW_DOC (
    TAG          INT            NOT NULL,  -- HEAD_LST.TAG: 13 فروش، 5 جابه‌جایی، 12 و 15 خرید
    NUMBER       FLOAT          NOT NULL,
    STATUS       TINYINT        NOT NULL CONSTRAINT DF_SAFIR_NTSW_DOC_STATUS DEFAULT (0),
    KIND         TINYINT        NULL,      -- نوع خریدار فقط برای همین سند
    TRACK_NO     NVARCHAR(50)   NULL,
    EXPORT_ID    INT            NULL,
    HASH         CHAR(40)       NULL,      -- اثر آنچه گزارش شد؛ فرقش با امروز یعنی سند بعد از ثبت عوض شده
    SHIP         TINYINT        NULL,      -- 1 دارای بارنامه، 2 بدون بارنامه، 3 صدور بارنامه
    WB_NO        NVARCHAR(50)   NULL,
    WB_DATE      BIGINT         NULL,
    WB_SERIAL    NVARCHAR(50)   NULL,
    BUYER_ID     NVARCHAR(14)   NULL,
    BUYER_NAME   NVARCHAR(200)  NULL,
    BUYER_MOBILE NVARCHAR(11)   NULL,
    DEST_POSTAL  NVARCHAR(10)   NULL,
    NOTE         NVARCHAR(300)  NULL,
    USERCO       INT            NULL,
    UPD          DATETIME       NOT NULL CONSTRAINT DF_SAFIR_NTSW_DOC_UPD DEFAULT (GETDATE()),
    CONSTRAINT PK_SAFIR_NTSW_DOC PRIMARY KEY (TAG, NUMBER)
);
GO

IF OBJECT_ID(N'dbo.SAFIR_NTSW_EXPORT', N'U') IS NULL
CREATE TABLE dbo.SAFIR_NTSW_EXPORT (
    ID          INT            IDENTITY(1,1) NOT NULL CONSTRAINT PK_SAFIR_NTSW_EXPORT PRIMARY KEY,
    OP          TINYINT        NOT NULL,   -- 1 انتقال مالکیت، 2 فروش به مصرف‌کننده، 3 جابه‌جایی
    FILE_NAME   NVARCHAR(200)  NOT NULL,
    DATA        VARBINARY(MAX) NOT NULL,
    DOCS        INT            NOT NULL,
    ROWS_N      INT            NOT NULL,
    TOTAL       FLOAT          NOT NULL,
    USERCO      INT            NULL,
    USER_NAME   NVARCHAR(50)   NULL,
    CRT         DATETIME       NOT NULL CONSTRAINT DF_SAFIR_NTSW_EXPORT_CRT DEFAULT (GETDATE())
);
GO

IF OBJECT_ID(N'dbo.SAFIR_NTSW_TEMPLATE', N'U') IS NULL
CREATE TABLE dbo.SAFIR_NTSW_TEMPLATE (
    OP          TINYINT        NOT NULL CONSTRAINT PK_SAFIR_NTSW_TEMPLATE PRIMARY KEY,
    FILE_NAME   NVARCHAR(200)  NOT NULL,
    DATA        VARBINARY(MAX) NOT NULL,
    USERCO      INT            NULL,
    CRT         DATETIME       NOT NULL CONSTRAINT DF_SAFIR_NTSW_TEMPLATE_CRT DEFAULT (GETDATE())
);
GO

IF OBJECT_ID(N'dbo.SAFIR_NTSW_CONFIG', N'U') IS NULL
CREATE TABLE dbo.SAFIR_NTSW_CONFIG (
    CFG_KEY     NVARCHAR(50)   NOT NULL CONSTRAINT PK_SAFIR_NTSW_CONFIG PRIMARY KEY,
    CFG_VALUE   NVARCHAR(200)  NULL
);
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'SAFIR_NTSW')
BEGIN
    DECLARE @Grp INT = ISNULL((SELECT TOP 1 GRP FROM [dbo].[TFORMS] WHERE FORMNAME = N'HEAD_LST_FROOSH'), 4);
    INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'SAFIR_NTSW', N'سامانه جامع تجارت', 3, @Grp,
            (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());
END;
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SAL_CHEK]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SALA_DTL]', N'U') IS NOT NULL
BEGIN
    DECLARE @FactId INT = (SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'HEAD_LST_FROOSH');
    DECLARE @NtswId INT = (SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'SAFIR_NTSW');

    IF @NtswId IS NOT NULL
        INSERT INTO [dbo].[SAL_CHEK] (USERCO, [OBJECT], RUN, SEE, INP, UPD, DEL, CRT)
        SELECT D.IDD, @NtswId,
               ISNULL(P.RUN, 0), ISNULL(P.SEE, 0), ISNULL(P.INP, 0), ISNULL(P.UPD, 0), ISNULL(P.DEL, 0),
               GETDATE()
        FROM [dbo].[SALA_DTL] D
        OUTER APPLY (SELECT TOP 1 S.RUN, S.SEE, S.INP, S.UPD, S.DEL
                     FROM [dbo].[SAL_CHEK] S
                     WHERE S.USERCO = D.IDD AND S.[OBJECT] = @FactId) P
        WHERE D.IDD IS NOT NULL
          AND NOT EXISTS (
              SELECT 1 FROM [dbo].[SAL_CHEK] E
              WHERE E.USERCO = D.IDD AND E.[OBJECT] = @NtswId
          );
END;
GO

PRINT N'سامانه جامع تجارت: جدول‌های SAFIR_NTSW_* و فرم SAFIR_NTSW آماده شدند.';
GO
";
    }
}
