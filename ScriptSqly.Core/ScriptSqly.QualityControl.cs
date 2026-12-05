using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// کنترل کیفیت در Safir (جدول‌های QC_* و فرم‌های QC_INSPECT، QC_DECIDE و QC_SETUP).
        /// متن زیر باید مو‌به‌مو با Server/Database/102-quality-control.sql در مخزن Safir یکی بماند.
        /// </summary>
        private static void QualityControlScript(SqlConnection db)
        {
            ExecuteBatches(db, QualityControlSql);
        }

        private const string QualityControlSql = @"/* ═══════════════════════════════════════════════════════════════════
   کنترل کیفیت در Safir (Server/Quality، صفحه‌ی /quality): نمونه‌برداری، آزمون، و قبول یا رد محموله و محصول.

   • QC_PARAM       — آزمون‌ها (پارامترها): نام، واحد، نوع (۱ عددی، ۲ قبول/رد، ۳ متنی) و روش یا استاندارد آزمون.
   • QC_PLAN        — طرح بازرسی: برای کدام مرحله (۱ ورود مواد و خرید، ۲ حین تولید، ۳ محصول نهایی، ۴ سایر) و کدام کالا
                      (CODE خالی = همه‌ی کالاهای آن مرحله که طرح ویژه ندارند)، با روش نمونه‌برداری.
   • QC_PLAN_PARAM  — آزمون‌های هر طرح با حد پایین و بالا و اجباری بودن.
   • QC_INSP        — هر بازرسی: کالا، مرحله، برگه‌ی انبار مرتبط (DOC_TAG/DOC_NUMBER ِ HEAD_LST، اختیاری)، شماره‌ی سری،
                      مقدار محموله و نمونه، و تصمیم (RESULT: ۰ در انتظار، ۱ قبول، ۲ قبول مشروط، ۳ رد) با مقدار قبول و رد.
   • QC_INSP_RESULT — نتیجه‌ی هر آزمون؛ حدها هنگام ساختن بازرسی از طرح کپی می‌شوند تا تغییر بعدی طرح سابقه را عوض نکند.
   • QC_LOG         — سابقه‌ی ساختن، تصمیم و بازگشایی هر بازرسی.
   • فرم‌های QC_INSPECT، QC_DECIDE و QC_SETUP در TFORMS (کنار «رسید انبار»)، با ردیف بسته‌ی SAL_CHEK برای همه‌ی کاربران
     تا در «تعیین سطح دسترسی» دیده و داده شوند.

   نرم‌افزار ویندوزی این جدول‌ها را نمی‌خواند و هیچ جدول، ویو، رویه یا تریگر قبلی عوض نمی‌شود. FK به HEAD_LST نیست تا حذف
   برگه سابقه‌ی کیفیت را پاک نکند. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.QC_PARAM', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.QC_PARAM (
        ID int IDENTITY(1, 1) NOT NULL CONSTRAINT PK_QC_PARAM PRIMARY KEY,
        NAME nvarchar(100) NOT NULL,
        UNIT nvarchar(30) NULL,
        KIND tinyint NOT NULL CONSTRAINT DF_QC_PARAM_KIND DEFAULT 1,
        METHOD nvarchar(200) NULL,
        ACTIVE bit NOT NULL CONSTRAINT DF_QC_PARAM_ACTIVE DEFAULT 1,
        CRT datetime NOT NULL CONSTRAINT DF_QC_PARAM_CRT DEFAULT GETDATE(),
        UID int NULL
    );
END;
GO

IF OBJECT_ID(N'dbo.QC_PLAN', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.QC_PLAN (
        ID int IDENTITY(1, 1) NOT NULL CONSTRAINT PK_QC_PLAN PRIMARY KEY,
        NAME nvarchar(100) NOT NULL,
        STAGE tinyint NOT NULL,
        CODE nvarchar(15) NULL,
        SAMPLE nvarchar(200) NULL,
        NOTE nvarchar(300) NULL,
        ACTIVE bit NOT NULL CONSTRAINT DF_QC_PLAN_ACTIVE DEFAULT 1,
        CRT datetime NOT NULL CONSTRAINT DF_QC_PLAN_CRT DEFAULT GETDATE(),
        UID int NULL,
        UPD datetime NULL,
        UPD_UID int NULL
    );
    CREATE INDEX IX_QC_PLAN_STAGE ON dbo.QC_PLAN (STAGE, CODE);
END;
GO

IF OBJECT_ID(N'dbo.QC_PLAN_PARAM', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.QC_PLAN_PARAM (
        PLAN_ID int NOT NULL CONSTRAINT FK_QC_PLAN_PARAM_PLAN REFERENCES dbo.QC_PLAN (ID) ON DELETE CASCADE,
        PARAM_ID int NOT NULL CONSTRAINT FK_QC_PLAN_PARAM_PARAM REFERENCES dbo.QC_PARAM (ID),
        MIN_V float NULL,
        MAX_V float NULL,
        REQUIRED bit NOT NULL CONSTRAINT DF_QC_PLAN_PARAM_REQUIRED DEFAULT 1,
        SORT int NOT NULL CONSTRAINT DF_QC_PLAN_PARAM_SORT DEFAULT 0,
        CONSTRAINT PK_QC_PLAN_PARAM PRIMARY KEY (PLAN_ID, PARAM_ID)
    );
END;
GO

IF OBJECT_ID(N'dbo.QC_INSP', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.QC_INSP (
        ID int IDENTITY(1, 1) NOT NULL CONSTRAINT PK_QC_INSP PRIMARY KEY,
        DATE_N bigint NOT NULL,
        STAGE tinyint NOT NULL,
        CODE nvarchar(15) NOT NULL,
        PLAN_ID int NULL,
        DOC_TAG int NULL,
        DOC_NUMBER float NULL,
        ANBAR int NULL,
        CUST_NO nvarchar(40) NULL,
        LOT_NO nvarchar(60) NULL,
        QTY float NULL,
        SAMPLE_QTY float NULL,
        NOTE nvarchar(500) NULL,
        RESULT tinyint NOT NULL CONSTRAINT DF_QC_INSP_RESULT DEFAULT 0,
        ACC_QTY float NULL,
        REJ_QTY float NULL,
        DECISION_NOTE nvarchar(500) NULL,
        DECIDED_UID int NULL,
        DECIDED_AT datetime NULL,
        CRT datetime NOT NULL CONSTRAINT DF_QC_INSP_CRT DEFAULT GETDATE(),
        UID int NULL,
        UPD datetime NULL,
        UPD_UID int NULL
    );
    CREATE INDEX IX_QC_INSP_DATE ON dbo.QC_INSP (DATE_N, ID);
    CREATE INDEX IX_QC_INSP_CODE ON dbo.QC_INSP (CODE, DATE_N);
    CREATE INDEX IX_QC_INSP_DOC ON dbo.QC_INSP (DOC_TAG, DOC_NUMBER);
END;
GO

IF OBJECT_ID(N'dbo.QC_INSP_RESULT', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.QC_INSP_RESULT (
        INSP_ID int NOT NULL CONSTRAINT FK_QC_INSP_RESULT_INSP REFERENCES dbo.QC_INSP (ID) ON DELETE CASCADE,
        PARAM_ID int NOT NULL CONSTRAINT FK_QC_INSP_RESULT_PARAM REFERENCES dbo.QC_PARAM (ID),
        MIN_V float NULL,
        MAX_V float NULL,
        REQUIRED bit NOT NULL CONSTRAINT DF_QC_INSP_RESULT_REQUIRED DEFAULT 1,
        SORT int NOT NULL CONSTRAINT DF_QC_INSP_RESULT_SORT DEFAULT 0,
        VAL float NULL,
        TXT nvarchar(200) NULL,
        OK bit NULL,
        CONSTRAINT PK_QC_INSP_RESULT PRIMARY KEY (INSP_ID, PARAM_ID)
    );
END;
GO

IF OBJECT_ID(N'dbo.QC_LOG', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.QC_LOG (
        ID int IDENTITY(1, 1) NOT NULL CONSTRAINT PK_QC_LOG PRIMARY KEY,
        INSP_ID int NOT NULL,
        ACT nvarchar(30) NOT NULL,
        NOTE nvarchar(500) NULL,
        CRT datetime NOT NULL CONSTRAINT DF_QC_LOG_CRT DEFAULT GETDATE(),
        UID int NULL
    );
    CREATE INDEX IX_QC_LOG_INSP ON dbo.QC_LOG (INSP_ID, ID);
END;
GO

/* ── فرم‌های دسترسی، کنار «رسید انبار» ── */
IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
BEGIN
    DECLARE @Grp int = ISNULL((SELECT TOP 1 GRP FROM [dbo].[TFORMS] WHERE FORMNAME = N'HEAD_LST_RASID'), 1);

    IF NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'QC_INSPECT')
        INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
        VALUES (N'QC_INSPECT', N'کنترل کیفیت: نمونه‌برداری و ثبت نتیجه آزمون', 3, @Grp,
                (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());

    IF NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'QC_DECIDE')
        INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
        VALUES (N'QC_DECIDE', N'کنترل کیفیت: قبول یا رد محموله و محصول', 3, @Grp,
                (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());

    IF NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'QC_SETUP')
        INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
        VALUES (N'QC_SETUP', N'کنترل کیفیت: تعریف آزمون‌ها و طرح بازرسی', 3, @Grp,
                (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());
END
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SAL_CHEK]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SALA_DTL]', N'U') IS NOT NULL
BEGIN
    INSERT INTO [dbo].[SAL_CHEK] (USERCO, [OBJECT], RUN, SEE, INP, UPD, DEL, CRT)
    SELECT D.IDD, F.IDH, 0, 0, 0, 0, 0, GETDATE()
    FROM [dbo].[SALA_DTL] D
    CROSS JOIN [dbo].[TFORMS] F
    WHERE F.FORMNAME IN (N'QC_INSPECT', N'QC_DECIDE', N'QC_SETUP')
      AND NOT EXISTS (
          SELECT 1 FROM [dbo].[SAL_CHEK] E
          WHERE E.USERCO = D.IDD AND E.[OBJECT] = F.IDH
      );
END
GO

PRINT N'کنترل کیفیت: جدول‌های QC_* و فرم‌های QC_INSPECT، QC_DECIDE و QC_SETUP آماده شد.';
GO";
    }
}
