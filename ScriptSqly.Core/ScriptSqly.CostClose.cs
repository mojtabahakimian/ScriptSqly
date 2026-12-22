using Dapper;
using Microsoft.Data.SqlClient;
using System;
using System.Data;
using System.IO;
using System.Text.RegularExpressions;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        // GENERATED from Server/Database/*.sql in the Safir repo.
        // Do not edit by hand: change the .sql file and re-sync, otherwise
        // the customer database drifts from the development one.
        private static void CostCloseScript(SqlConnection db)
        {
            // Order matters: blocks 10-13 create the tables and procedures
            // the later blocks depend on.

            // --- 10-schema.sql ---
            string baseSchema = @"
/* ═══════════════════════════════════════════════════════════════════
   فاز ۱ — فایل ۱ از ۳ : ساختار جداول

   زیرساخت CC_ و پیش‌نیاز شناسهٔ ثابت سطر فرمول نصب می‌شود.
   قابل اجرای مکرر: ستون‌های موجود و داده‌های قبلی حفظ می‌شوند.

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر
   نصب فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

-- بدون این دو، CC_ItemCost که ستون محاسباتی PERSISTED دارد (TotalCost)
-- در صورت خاموش بودن QUOTED_IDENTIFIER پیش‌فرض نشست/پایگاه، همان خطای
-- 1934 را که در رویه‌ها دیدیم، هنگام خودِ CREATE TABLE می‌دهد.
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

-- روی دیتابیس‌های قدیمی، این ستون قبلاً در انتهای آپدیت اضافه می‌شد؛
-- رویه‌های CC زودتر نصب می‌شوند و از همان ابتدا به آن نیاز دارند.
IF OBJECT_ID(N'dbo.DTL_MANF',N'U') IS NOT NULL
    AND COL_LENGTH(N'dbo.DTL_MANF',N'ID') IS NULL
    ALTER TABLE dbo.DTL_MANF ADD ID BIGINT IDENTITY(1,1) NOT NULL;
GO

/* ───────────────────────── اجرا و گام‌ها ───────────────────────── */

IF OBJECT_ID('dbo.CC_Run','U') IS NULL
CREATE TABLE dbo.CC_Run (
    RunId          INT IDENTITY(1,1) PRIMARY KEY,
    FiscalYear     SMALLINT      NOT NULL,
    PeriodMonth    TINYINT       NOT NULL,          -- ۱ تا ۱۲ = HEAD_MANF.GHEYMAT
    DateFrom       BIGINT        NOT NULL,          -- 14050401
    DateTo         BIGINT        NOT NULL,          -- 14050431
    RunNo          SMALLINT      NOT NULL,          -- شماره اجرا در همان ماه
    PrevRunId      INT           NULL,
    IsLatest       BIT           NOT NULL DEFAULT 1,
    RunKind        TINYINT       NOT NULL,          -- 1=آزمایشی 2=قطعی
    Status         TINYINT       NOT NULL,          -- 0=پیش‌نویس 1=درحال‌اجرا 2=متوقف
                                                    -- 3=تکمیل 4=خطا 5=بازگردانی‌شده
    FormulasDirty  BIT           NOT NULL DEFAULT 0,
    StartedAtUtc   DATETIME2     NULL,
    FinishedAtUtc  DATETIME2     NULL,
    StartedByUser  NVARCHAR(50)  NOT NULL,
    ApprovedByUser NVARCHAR(50)  NULL,
    ApprovedAtUtc  DATETIME2     NULL,
    Note           NVARCHAR(500) NULL,
    CreatedAtUtc   DATETIME2     NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_CC_Run_Period')
    CREATE INDEX IX_CC_Run_Period ON dbo.CC_Run(FiscalYear, PeriodMonth, Status);
GO

IF OBJECT_ID('dbo.CC_RunStep','U') IS NULL
CREATE TABLE dbo.CC_RunStep (
    RunStepId     INT IDENTITY(1,1) PRIMARY KEY,
    RunId         INT           NOT NULL REFERENCES dbo.CC_Run(RunId),
    StepCode      VARCHAR(10)   NOT NULL,
    StepTitle     NVARCHAR(120) NOT NULL,
    SeqNo         SMALLINT      NOT NULL,
    -- INT و نه TINYINT: حلقه‌ی همگرایی S07A↔S11 در هر اجرا تا ۴۰ دور می‌رود و
    -- این شمارنده بین اجراهای مکررِ همان Run انباشته می‌شود. روی یک ران واقعی
    -- (اردیبهشت ۱۴۰۵) S07A به ۲۵۵ رسید و دور بعد با
    -- «Arithmetic overflow error for data type tinyint, value = 256»
    -- کل بستن ماه را متوقف کرد. ۲۵۵ در استفاده‌ی عادی قابل‌دسترس است.
    Attempt       INT           NOT NULL DEFAULT 1,
    Status        TINYINT       NOT NULL,           -- 0=درانتظار 1=درحال‌اجرا 2=موفق
                                                    -- 3=هشدار 4=خطا 5=رد‌شده
    StartedAtUtc  DATETIME2     NULL,
    FinishedAtUtc DATETIME2     NULL,
    DurationMs    INT           NULL,
    RowsAffected  INT           NULL,
    ResultJson    NVARCHAR(MAX) NULL,
    ErrorMessage  NVARCHAR(MAX) NULL,
    CONSTRAINT UQ_CC_RunStep UNIQUE (RunId, StepCode, Attempt)
);
GO

IF OBJECT_ID('dbo.CC_RunLog','U') IS NULL
CREATE TABLE dbo.CC_RunLog (
    LogId       BIGINT IDENTITY(1,1) PRIMARY KEY,
    RunId       INT            NULL,
    StepCode    VARCHAR(10)    NULL,
    LoggedAtUtc DATETIME2      NOT NULL DEFAULT SYSUTCDATETIME(),
    Severity    TINYINT        NOT NULL,            -- 0=ریز 1=اطلاع 2=هشدار 3=خطا
    Message     NVARCHAR(2000) NOT NULL,
    ContextJson NVARCHAR(MAX)  NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_CC_RunLog_Run')
    CREATE INDEX IX_CC_RunLog_Run ON dbo.CC_RunLog(RunId, LogId);
GO

/* ───────────────────────── اسنپ‌شات و بازگردانی ───────────────────────── */

IF OBJECT_ID('dbo.CC_Snapshot','U') IS NULL
CREATE TABLE dbo.CC_Snapshot (
    SnapshotId    INT IDENTITY(1,1) PRIMARY KEY,
    RunId         INT       NOT NULL,
    StepCode      VARCHAR(10) NOT NULL,
    TableName     SYSNAME   NOT NULL,
    BackupTable   SYSNAME   NOT NULL,
    RowsCopied    INT       NOT NULL,
    TakenAtUtc    DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    RestoredAtUtc DATETIME2 NULL
);
GO

/* ───────────────────────── قواعد تشخیص و استثناها ───────────────────────── */

IF OBJECT_ID('dbo.CC_CheckRule','U') IS NULL
CREATE TABLE dbo.CC_CheckRule (
    RuleCode        VARCHAR(12)   NOT NULL PRIMARY KEY,
    RuleName        NVARCHAR(120) NOT NULL,
    StepCode        VARCHAR(10)   NOT NULL,
    ExType          TINYINT       NOT NULL,
    DefaultSeverity TINYINT       NOT NULL,        -- 1=هشدار 2=مسدودکننده
    Threshold       FLOAT         NULL,
    RemedyText      NVARCHAR(600) NOT NULL,
    IsActive        BIT           NOT NULL DEFAULT 1,
    SortOrder       SMALLINT      NOT NULL
);
GO

IF OBJECT_ID('dbo.CC_Exception','U') IS NULL
CREATE TABLE dbo.CC_Exception (
    ExceptionId    BIGINT IDENTITY(1,1) PRIMARY KEY,
    RunId          INT            NULL,
    StepCode       VARCHAR(10)    NOT NULL,
    RuleCode       VARCHAR(12)    NULL,
    ExType         TINYINT        NOT NULL,
    Severity       TINYINT        NOT NULL,
    Anbar          INT            NULL,
    Code           BIGINT         NULL,
    DocNumber      INT            NULL,
    DocTag         INT            NULL,
    DocDate        BIGINT         NULL,
    Amount         FLOAT          NULL,
    Description    NVARCHAR(500)  NOT NULL,
    IsResolved     BIT            NOT NULL DEFAULT 0,
    ResolvedBy     NVARCHAR(50)   NULL,
    ResolvedAtUtc  DATETIME2      NULL,
    ResolutionNote NVARCHAR(500)  NULL,
    CreatedAtUtc   DATETIME2      NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
IF COL_LENGTH('dbo.CC_Exception','RuleCode') IS NULL
    ALTER TABLE dbo.CC_Exception ADD RuleCode VARCHAR(12) NULL;
GO
-- نسخهٔ جاری S00 این ستون را قبل از اجرای فایل 13 مصرف می‌کند.
IF COL_LENGTH('dbo.CC_Exception','RefList') IS NULL
    ALTER TABLE dbo.CC_Exception ADD RefList NVARCHAR(2000) NULL;
GO
/* جهتِ مغایرتِ افتتاحیه، وقتی S05 تشخیصش داده — NULL يعني اين مغايرت
   ربطي به افتتاحيه ندارد و از گردشِ خودِ ماه است.
       1 = MissingOpening — کاردکس موجودي اول دوره دارد، سند ندارد
       2 = ExtraOpening   — سند افتتاحيه هست، کاردکس موجودي اول دوره ندارد

   ⚠️ چرا ستون و نه استنتاجِ دوباره در گزارش: S05 اين را همان‌جا که
   CHK-02 را مي‌سازد دقيق مي‌داند (CTEهاي MissingOpening/ExtraOpening)،
   ولي تا امروز نتيجه فقط داخلِ متنِ Description مي‌نشست و دور ريخته
   مي‌شد. صفحه‌ي مغايرت‌ها مجبور بود خودش از نو حدس بزند و معيارِ
   ضعيف‌تري داشت. نگاه کنيد CostCloseController.GetExceptions. */
IF COL_LENGTH('dbo.CC_Exception','OpeningKind') IS NULL
    ALTER TABLE dbo.CC_Exception ADD OpeningKind TINYINT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_CC_Exception_Run')
    CREATE INDEX IX_CC_Exception_Run
        ON dbo.CC_Exception(RunId, StepCode, IsResolved, Severity);
GO

/* استثناهایی که کاربر یک‌بار پذیرفته و نباید هر ماه تکرار شوند */
IF OBJECT_ID('dbo.CC_AcceptedException','U') IS NULL
CREATE TABLE dbo.CC_AcceptedException (
    Id           INT IDENTITY(1,1) PRIMARY KEY,
    RuleCode     VARCHAR(12)   NOT NULL,
    Code         BIGINT        NULL,        -- کالا؛ NULL يعني همه
    FNUMB        INT           NULL,        -- فرمول؛ NULL يعني همه
    Reason       NVARCHAR(400) NOT NULL,
    AcceptedBy   NVARCHAR(50)  NOT NULL,
    AcceptedAtUtc DATETIME2    NOT NULL DEFAULT SYSUTCDATETIME(),
    IsActive     BIT           NOT NULL DEFAULT 1
);
GO
-- CHK-01/CHK-02 بر خلاف CHK-03/CHK-04 روی جفت (انبار، کالا) کار می‌کنند،
-- نه فقط کالا — بدون این ستون، پذیرفتن یک مغایرت برای یک انبار خاص،
-- همان کد را در همه‌ی انبارها هم بی‌صدا خاموش می‌کرد. NULL يعني همه‌ی
-- انبارها (عيناً همان قرارداد Code/FNUMB بالا).
IF COL_LENGTH('dbo.CC_AcceptedException','Anbar') IS NULL
    ALTER TABLE dbo.CC_AcceptedException ADD Anbar INT NULL;
GO

/* ───────────────────────── واحدهای تولیدی ───────────────────────── */

IF OBJECT_ID('dbo.CC_Unit','U') IS NULL
CREATE TABLE dbo.CC_Unit (
    UnitId     INT IDENTITY(1,1) PRIMARY KEY,
    UnitName   NVARCHAR(60) NOT NULL,
    Depatman   INT          NULL,
    SplitMode  TINYINT      NOT NULL DEFAULT 1,   -- 1=يک ضريب 2=دو ضريب
    IsActive   BIT          NOT NULL DEFAULT 1,
    SeqNo      SMALLINT     NOT NULL DEFAULT 1
);
GO

IF OBJECT_ID('dbo.CC_UnitAnbar','U') IS NULL
CREATE TABLE dbo.CC_UnitAnbar (
    UnitId       INT      NOT NULL REFERENCES dbo.CC_Unit(UnitId),
    Anbar        INT      NOT NULL,
    AnbarRole    TINYINT  NOT NULL,   -- 1=مواد مصرفي توليد 2=مواد اوليه
                                      -- 3=محصول 4=ساير
    DoStockCount BIT      NOT NULL DEFAULT 1,
    SeqNo        SMALLINT NOT NULL DEFAULT 1,
    PRIMARY KEY (UnitId, Anbar)
);
GO

IF OBJECT_ID('dbo.CC_UnitAcc','U') IS NULL
CREATE TABLE dbo.CC_UnitAcc (
    Id         INT           IDENTITY(1,1) PRIMARY KEY,
    UnitId     INT           NOT NULL REFERENCES dbo.CC_Unit(UnitId),
    HesKol     INT           NOT NULL,
    HesMoin    INT           NULL,   -- خالی = همه معین‌های این کل
    HesTafsili INT           NULL,   -- خالی = همه تفصیلی‌های همان معین
    CostKind   TINYINT       NOT NULL,          -- 1=دستمزد 2=سربار
    Ratio      DECIMAL(9,6)  NOT NULL DEFAULT 1,
    IsActive   BIT           NOT NULL DEFAULT 1,
    Note       NVARCHAR(200) NULL,
    CONSTRAINT UQ_CC_UnitAcc UNIQUE (UnitId, HesKol, HesMoin, HesTafsili)
);
GO

-- روی نصب‌های قدیمی‌تر که این جدول را بدون سطح معین/تفصیلی دارند
IF COL_LENGTH('dbo.CC_UnitAcc','HesMoin') IS NULL
    ALTER TABLE dbo.CC_UnitAcc ADD HesMoin INT NULL;
GO
IF COL_LENGTH('dbo.CC_UnitAcc','HesTafsili') IS NULL
    ALTER TABLE dbo.CC_UnitAcc ADD HesTafsili INT NULL;
GO
IF EXISTS (SELECT 1 FROM sys.key_constraints
           WHERE name = 'UQ_CC_UnitAcc' AND parent_object_id = OBJECT_ID('dbo.CC_UnitAcc'))
   AND NOT EXISTS (SELECT 1 FROM sys.index_columns ic
                   JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
                   JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                   WHERE i.name = 'UQ_CC_UnitAcc' AND c.name = 'HesMoin')
BEGIN
    ALTER TABLE dbo.CC_UnitAcc DROP CONSTRAINT UQ_CC_UnitAcc;
    ALTER TABLE dbo.CC_UnitAcc ADD CONSTRAINT UQ_CC_UnitAcc
        UNIQUE (UnitId, HesKol, HesMoin, HesTafsili);
END
GO

-- نگاشت انبار به حساب موجودی جنسی (کل/معین)، برای CHK-02.
-- TCOD_ANBAR هیچ ستون حسابداری ندارد و این نگاشت شرکت‌به‌شرکت فرق
-- می‌کند (هر انبار زیر یک معین جداگانه در حسابداری ثبت می‌شود، نه یک
-- معین ثابت مشترک) — پس باید از تنظیمات وارد شود، نه هاردکد در کد.
IF OBJECT_ID('dbo.CC_AnbarHes','U') IS NULL
CREATE TABLE dbo.CC_AnbarHes (
    Anbar    INT           NOT NULL PRIMARY KEY,
    HesKol   INT           NOT NULL,
    HesMoin  INT           NOT NULL,
    Note     NVARCHAR(200) NULL
);
GO

/* ضریب جذب دستمزد به تفکیک (واحد تولیدی، کالا) — مثلاً بر مبنای وزن،
   حجم یا ارزش فروش، هرچه کاربر تعیین کند؛ یک کالا می‌تواند در واحدهای
   مختلف (یزد، تهران، ...) ضریب متفاوت داشته باشد. ممکن است برای کل
   سال یکسان بماند — بدون بُعد ماه/تاریخ عمداً. مبنای تقسیمِ دستمزد
   واقعیِ هر واحد بین کالاهای همان واحد در گام S07B (نگاه کنید
   CC_sp_S07B_SyncLaborRate). CODE هم‌نوع STUF_DEF.CODE/HEAD_MANF.CODE
   است (هر دو nvarchar(30)) تا JOIN بدون CAST انجام شود.

   Coefficient عمداً NULL می‌پذیرد: ردیف‌ها با
   POST labor-rates/sync-from-formulas از روی HEAD_MANF خودکار ساخته
   می‌شوند (Coefficient=NULL، یعنی «هنوز بررسی نشده»)؛ کاربر فقط عدد
   ضریب را پر می‌کند. S07B ردیف‌های NULL/صفر را از تقسیم کنار می‌گذارد.

   IsFixed: بعضی کالاها کارمزدی تولید می‌شوند و نرخشان (HEAD_MANF.
   IMBIBE_MANF) باید همیشه ثابت بماند — نه S07B (تقسیم بر اساس ضریب) و
   نه S10 (ضریب تعدیل یکنواخت) نباید دست‌شان بزنند. تأیید کاربر: این
   ویژگی هم به (واحد، کالا) وابسته است، نه فقط کالا — یک کالا ممکن است
   در یک واحد کارمزدی باشد و در واحد دیگر نه.

   OverheadCoefficient: ضریب جذبِ سربار (IMBIBE_SAR)، مستقل از ضریب
   دستمزد — چون معیارِ درستِ سربار می‌تواند با معیارِ دستمزد فرق کند.
   عمداً NULL می‌پذیرد و در محاسبه به ضریب دستمزد بازمی‌گردد (تأیید
   کاربر: «فعلاً از دستمزد براش مقدار بده») — یعنی تا وقتی کاربر
   مقدار مستقلی برای یک ردیف وارد نکند، همان ضریب دستمزد برای سربارش
   هم استفاده می‌شود. */
IF OBJECT_ID('dbo.CC_LaborAbsorptionRate','U') IS NULL
CREATE TABLE dbo.CC_LaborAbsorptionRate (
    UnitId              INT           NOT NULL,
    CODE                NVARCHAR(30)  NOT NULL,
    Coefficient         FLOAT         NULL,
    OverheadCoefficient FLOAT         NULL,
    IsFixed             BIT           NOT NULL DEFAULT 0,
    Note                NVARCHAR(200) NULL,
    CONSTRAINT PK_CC_LaborAbsorptionRate PRIMARY KEY (UnitId, CODE),
    CONSTRAINT FK_CC_LaborAbsorptionRate_Unit FOREIGN KEY (UnitId) REFERENCES dbo.CC_Unit(UnitId)
);
GO

/* ───────────────────────── نتایج محاسبه ───────────────────────── */

IF OBJECT_ID('dbo.CC_ItemCost','U') IS NULL
CREATE TABLE dbo.CC_ItemCost (
    Id           BIGINT IDENTITY(1,1) PRIMARY KEY,
    RunId        INT      NULL,
    PeriodMonth  TINYINT  NOT NULL,
    Code         BIGINT   NOT NULL,
    LowLevelCode SMALLINT NOT NULL,
    SourceKind   TINYINT  NOT NULL,      -- 1=ميانگين انبار 2=فرمول 3=بدون منبع
    FNUMB        INT      NULL,
    MaterialCost FLOAT    NOT NULL DEFAULT 0,
    WageCost     FLOAT    NOT NULL DEFAULT 0,
    OverheadCost FLOAT    NOT NULL DEFAULT 0,
    TotalCost    AS (MaterialCost + WageCost + OverheadCost) PERSISTED,
    CalculatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_CC_ItemCost_Lookup')
    CREATE INDEX IX_CC_ItemCost_Lookup ON dbo.CC_ItemCost(PeriodMonth, Code, RunId);
GO

IF OBJECT_ID('dbo.CC_FormulaChange','U') IS NULL
CREATE TABLE dbo.CC_FormulaChange (
    ChangeId     BIGINT IDENTITY(1,1) PRIMARY KEY,
    RunId        INT           NOT NULL,
    StepCode     VARCHAR(10)   NOT NULL,
    FNUMB        INT           NOT NULL,
    ParentCode   BIGINT        NULL,
    ChildCode    BIGINT        NULL,
    FieldName    VARCHAR(20)   NOT NULL,   -- SMABL MABLK MEGHK PERT
                                           -- IMBIBE_MANF IMBIBE_SAR
    OldValue     FLOAT         NULL,
    NewValue     FLOAT         NULL,
    Reason       NVARCHAR(200) NULL,
    ChangedAtUtc DATETIME2     NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_CC_FormulaChange_Run')
    CREATE INDEX IX_CC_FormulaChange_Run ON dbo.CC_FormulaChange(RunId, StepCode, FNUMB);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_CC_FormulaChange_Code')
    CREATE INDEX IX_CC_FormulaChange_Code ON dbo.CC_FormulaChange(ChildCode, RunId);
GO

/* ───────────────────────── انحراف و تصمیم‌ها ───────────────────────── */

IF OBJECT_ID('dbo.CC_Variance','U') IS NULL
CREATE TABLE dbo.CC_Variance (
    VarianceId     BIGINT IDENTITY(1,1) PRIMARY KEY,
    RunId          INT    NOT NULL,
    Anbar          INT    NOT NULL,
    Code           BIGINT NOT NULL,
    QtyVariance    FLOAT  NOT NULL,
    UnitRate       FLOAT  NULL,
    AmountVariance FLOAT  NULL,
    ConsumedQty    FLOAT  NULL,
    IsKeyItem      BIT    NOT NULL DEFAULT 0,
    CONSTRAINT UQ_CC_Variance UNIQUE (RunId, Anbar, Code)
);
GO

IF OBJECT_ID('dbo.CC_VarianceDecision','U') IS NULL
CREATE TABLE dbo.CC_VarianceDecision (
    DecisionId   BIGINT IDENTITY(1,1) PRIMARY KEY,
    RunId        INT           NOT NULL,
    Code         BIGINT        NOT NULL,
    Mode         TINYINT       NOT NULL,   -- 1=اختصاص 2=تسهيم 3=بدون تخصيص
    TargetCode   BIGINT        NULL,       -- کليد پايدار بين ماه‌ها
    TargetFNUMB  INT           NULL,       -- فرمول ماه جاري، مشتق از TargetCode
    AppliedQty   FLOAT         NULL,
    DecidedBy    NVARCHAR(50)  NOT NULL,
    DecidedAtUtc DATETIME2     NOT NULL DEFAULT SYSUTCDATETIME(),
    Note         NVARCHAR(300) NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_CC_VarDecision_Code')
    CREATE INDEX IX_CC_VarDecision_Code ON dbo.CC_VarianceDecision(Code, RunId);
GO
-- محافظ ساختاری: یک تصمیم به ازای هر (اجرا،کالا). بدون این، اگر جایی
-- (کلاینت/SaveDecisions/S09a) به‌اشتباه دوباره INSERT کند بدون DELETE
-- قبلی، ردیف‌های تکراری بی‌صدا وارد می‌شوند و CC_sp_S09_ApplyDecisions
-- سهم انحراف را غیرقطعی/چندبار اعمال می‌کند — دقیقاً همان چیزی که در
-- اجرای ۱۶ باعث شد «باقیمانده» با هر بار «اعمال و محاسبه مجدد» بدتر شود.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='UQ_CC_VarianceDecision')
    CREATE UNIQUE INDEX UQ_CC_VarianceDecision ON dbo.CC_VarianceDecision(RunId, Code);
GO

/* ───────────────────────── هزینه تبدیل و حاشیه سود ───────────────────────── */

IF OBJECT_ID('dbo.CC_ConversionCost','U') IS NULL
CREATE TABLE dbo.CC_ConversionCost (
    Id               INT IDENTITY(1,1) PRIMARY KEY,
    RunId            INT           NOT NULL,
    UnitId           INT           NOT NULL,
    CostKind         TINYINT       NOT NULL,   -- 0=کل 1=دستمزد 2=سربار
    AbsorbedAmount   DECIMAL(19,0) NOT NULL,
    AbsorbedFromWip  DECIMAL(19,0) NULL,
    ActualAmount     DECIMAL(19,0) NOT NULL,
    ActualDetailJson NVARCHAR(MAX) NULL,
    AdjustFactor     DECIMAL(18,8) NOT NULL,
    ApprovedBy       NVARCHAR(50)  NULL,
    CONSTRAINT UQ_CC_ConversionCost UNIQUE (RunId, UnitId, CostKind)
);
GO

IF OBJECT_ID('dbo.CC_MarginTarget','U') IS NULL
CREATE TABLE dbo.CC_MarginTarget (
    Id             INT IDENTITY(1,1) PRIMARY KEY,
    Code           BIGINT       NOT NULL,
    TargetKind     TINYINT      NOT NULL,   -- 1=سود صفر 2=درصد مشخص 3=آزاد 4=سود صفر با پخش خودکار
    TargetPct      DECIMAL(9,4) NULL,
    BalancingCode  BIGINT       NULL,
    BalancingFNUMB INT          NULL,
    IsActive       BIT          NOT NULL DEFAULT 1,
    Note           NVARCHAR(300) NULL
);
GO

PRINT N'ساختار جداول ايجاد شد.';

SELECT  t.name AS جدول,
        (SELECT SUM(p.rows) FROM sys.partitions p
         WHERE p.object_id = t.object_id AND p.index_id IN (0,1)) AS تعداد_سطر
FROM    sys.tables t
WHERE   t.name LIKE 'CC[_]%'
ORDER BY t.name;
GO
";
            TryExecuteCostCloseBatch(db, baseSchema,
                "جدول‌های پایه CC_*",
                "اسکریپت 10-schema.sql را اجرا کنید.");

            // --- 11-seed-data.sql ---
            string seedData = @"
/* ═══════════════════════════════════════════════════════════════════
   فاز ۱ — فایل ۲ از ۳ : داده اولیه

   قواعد تشخیص، واحدهای تولیدی، و استثناهای پذیرفته‌شده.
   قابل اجرای مکرر.

   ⚠ بخش واحدهای تولیدی را بر اساس واقعیت کارخانه ویرایش کنید.
     مقادیر فعلی نمونه‌اند و از گزارش موجودی خودتان استخراج شده‌اند.

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر
   نصب فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

/* ───────────────────────── قواعد تشخیص ───────────────────────── */

MERGE dbo.CC_CheckRule AS t
USING (VALUES
 ('CHK-01', N'کاردکس منفی', 'S05', 1, 2, -0.001,
  N'تاریخ رسید یا حواله را جابه‌جا کنید تا موجودی در هیچ لحظه‌ای منفی نشود.', 10),

 ('CHK-02', N'مغایرت کارت انبار و حسابداری', 'S05', 2, 2, NULL,
  N'معمولاً حواله‌ای است که فاکتورش صادر نشده، یا تاریخ فاکتور در ماه بعد افتاده. تاریخ‌ها را یکسان کنید.', 20),

 ('CHK-03', N'فرمول بدون نرخ جذب هزینه تبدیل', 'S00', 9, 1, NULL,
  N'در فرمول، «جذب هزینه دستمزد» را پر کنید. اگر عمداً صفر است (محصول فرعی مانند آب پنیر خالص)، آن را در فهرست استثناهای پذیرفته‌شده ثبت کنید تا دیگر هشدار ندهد.', 30),

 ('CHK-04', N'کالای تولیدشده بدون فرمول ماه', 'S00', 12, 2, NULL,
  N'نسخه ماه جاری فرمول ساخته نشده است. با «کپی فرمول» نسخه ماه را بسازید.', 40),

 ('CHK-05', N'ماده بدون منبع نرخ', 'S00', 4, 1, NULL,
  N'این ماده نه فرمول دارد و نه گردش خروج در ماه، بنابراین نرخش صفر می‌ماند و صفر را به همه کالاهای بالادست منتقل می‌کند. یک نرخ برایش تعیین کنید.', 50),

 ('CHK-06', N'حلقه در ساختار فرمول', 'S00', 5, 2, NULL,
  N'کالا مستقیم یا غیرمستقیم خودش را مصرف می‌کند. تا این حلقه شکسته نشود، محاسبه نرخ ممکن نیست.', 60),

 ('CHK-07', N'مانده نامتوازن مواد در حساب کالای در جریان ساخت', 'S00', 13, 1, 0.001,
  N'اگر یک طرف صفر باشد، حواله جا افتاده است. آستانه یک در هزار است؛ کمتر از آن گِردکردن طبیعی است و نیاز به اقدام ندارد.', 70),

 ('CHK-08', N'اختلاف جذب برگه تولید با سند', 'S10', 10, 1, NULL,
  N'سند حسابداری وقتی صادر شده که فرمول نرخ دیگری داشته است. برگه تولید را بازسازی کنید.', 80),

 ('CHK-09', N'نرخ منتشرنشده نیمه‌ساخته', 'S11', 14, 2, 0.001,
  N'بهای خودِ فرمول این کالا با نرخی که در فرمول کالاهای بالادست دارد نمی‌خواند؛ یعنی انتشار نرخ کامل نشده. پس از اجرای کامل محاسبه نرخ، این قاعده باید صفر شود.', 90),

 ('CHK-10', N'مانده حساب کالای در جریان ساخت', 'S10', 8, 1, 10000000,
  N'فرض «کالای در جریان ساخت صفر» نقض شده است. آستانه ده میلیون ریال تنظیم شده تا باقیمانده گِردکردن هشدار کاذب ندهد.', 100),

 ('CHK-11', N'انحراف روی ماده مصرف‌نشده', 'S09', 11, 1, NULL,
  N'این ماده در هیچ فرمولی مصرف نشده ولی انحراف دارد. برگه انتقال یا انبارِ انبارگردانی را بررسی کنید.', 110),

 ('CHK-12', N'فرمول مقصد ماه قبل موجود نیست', 'S09', 15, 1, NULL,
  N'تصمیم ماه قبل قابل ادامه نیست چون کالای مقصد امسال فرمول ندارد. پیش‌فرض روی تسهیم به نسبت مصرف قرار گرفت.', 120),

 ('CHK-13', N'حواله با مقدار صفر', 'S07', 16, 2, NULL,
  N'ماده در فرمول مقدار دارد ولی حواله‌اش با مقدار صفر صادر شده؛ یعنی فرمول پس از صدور حواله ویرایش شده است. خروج مواد باید بازسازی شود.', 130),

 ('CHK-15', N'فرمول با مقدار منفی', 'S00', 17, 2, NULL,
  N'مقدار منفی در یک سطر فرمول قابل قبول نیست و باعث می‌شود مانده حساب کالای در جریان ساخت هرگز متوازن نشود. با دکمه اصلاح، آن سطر را صفر یا حذف کنید.', 75),

 ('CHK-16', N'برگه تولید به انبار بدون واحد تعریف‌شده', 'S00', 18, 1, NULL,
  N'در تنظیمات ← واحدهای تولیدی، این انبار را به واحد مربوطه اضافه کنید. نقشش هر چه باشد مهم نیست — چون برگه تولید به آن می‌خورد، خودش به‌عنوان انبار محصولِ همان واحد شناخته می‌شود. ولی تا وقتی به هیچ واحدی وصل نباشد، معلوم نیست این تولید کار کدام واحد بوده و هزینه تبدیلش در هیچ واحدی جذب نمی‌شود و مانده حساب کالای در جریان ساخت کاذب می‌ماند.', 45),

 ('CHK-17', N'شمارش دوم/سوم انبارگردانی بدون مغایرت شمارش اول', 'S00', 19, 2, NULL,
  N'شمارش اول این کالا با موجودی سیستم برابر بوده، پس نباید وارد شمارش دوم/سوم می‌شد. ستون NUM2/NUM3 را که اشتباه پر شده صفر کنید — این عدد مستقیم مقدار پایان‌دوره‌ی کالا را در موتور نرخ غلط می‌کند.', 46),

 ('CHK-18', N'فاصله بیش از یک ماه بین فاکتور و حواله/رسید یا برگشت', 'S00', 20, 2, NULL,
  N'مشخص نیست کدام تاریخ درست است — از دکمه‌ی «اصلاح تاریخ» کنار همین ردیف استفاده کنید و تاریخ درست را انتخاب کنید تا سند دیگر با آن یکی شود.', 47),

 ('CHK-19', N'تاریخ فاکتور با تاریخ سند حسابداری‌اش یکی نیست', 'S00', 21, 1, NULL,
  N'از دکمه‌ی «اصلاح تاریخ» کنار همین ردیف استفاده کنید و تاریخ درست را انتخاب کنید — معمولاً بعد از اصلاح تاریخ یک فاکتور (CHK-18) پیش می‌آید، چون آن اصلاح فقط فاکتور/حواله را عوض می‌کند، نه سند حسابداریِ از قبل صادرشده را.', 48),

 ('CHK-20', N'نرخ میانگین منفی', 'S00', 22, 1, NULL,
  N'این نرخ منفی معمولاً پیامد یک کاردکس منفی (CHK-01) در تاریخی نزدیک همین سند است. آن مغایرت را بررسی و در صورت لزوم فیِ این سند را دستی به نرخ واقعیِ همان لحظه اصلاح کنید.', 49),

 ('CHK-21', N'تاریخ برگشت فروش با تاریخ سند حسابداری‌اش یکی نیست', 'S00', 23, 1, NULL,
  N'از دکمه‌ی «اصلاح تاریخ» کنار همین ردیف استفاده کنید و تاریخ درست را انتخاب کنید — تا وقتی این دو یکی نشوند، کاردکس این حواله را در ماهِ خودش می‌بیند ولی حسابداری در ماهِ دیگر، و CHK-02 مغایرتِ کاذب نشان می‌دهد.', 50),

 ('CHK-23', N'برگه بدون فاکتور یا سند حسابداری', 'S00', 25, 1, NULL,
  N'کالا از انبار رفته یا آمده و کاردکس آن را شمرده، ولی نه فاکتوری برایش بریده شده نه سندی — یا برعکس، فاکتور و سند هست و برگه‌ی انبار نیست. تا وقتی این دو طرف کامل نشوند، بهای تمام‌شده و حسابداری یکی را می‌بینند و دیگری را نه، و CHK-02 همین را به‌صورت مغایرت نشان می‌دهد بدون اینکه ریشه‌اش را بگوید.', 52)
) AS s (RuleCode, RuleName, StepCode, ExType, DefaultSeverity, Threshold, RemedyText, SortOrder)
ON t.RuleCode = s.RuleCode
-- ⚠️ Threshold عمداً از WHEN MATCHED بیرون است: کاربر می‌تواند از تنظیمات
-- برنامه آستانه‌ی هر قاعده را عوض کند (مثلاً CHK-01)؛ اگر این Seed دوباره
-- اجرا شود، نباید آن تنظیم دستی را با مقدار پیش‌فرض پاک کند. Threshold
-- فقط در INSERT اولیه (ردیف جدید) از مقدار پیش‌فرض بالا پر می‌شود.
WHEN MATCHED THEN UPDATE SET
    t.RuleName = s.RuleName, t.StepCode = s.StepCode, t.ExType = s.ExType,
    t.DefaultSeverity = s.DefaultSeverity,
    t.RemedyText = s.RemedyText, t.SortOrder = s.SortOrder
WHEN NOT MATCHED THEN INSERT
    (RuleCode, RuleName, StepCode, ExType, DefaultSeverity, Threshold, RemedyText, SortOrder)
    VALUES (s.RuleCode, s.RuleName, s.StepCode, s.ExType, s.DefaultSeverity,
            s.Threshold, s.RemedyText, s.SortOrder);
GO


/* ───────────────────────── استثنای پذیرفته‌شده ─────────────────────────
   آب پنیر خالص محصول فرعی است و عمداً هزینه تبدیل جذب نمی‌کند.
   تأیید شده توسط کاربر.
   ─────────────────────────────────────────────────────────────────────── */

IF NOT EXISTS (SELECT 1 FROM dbo.CC_AcceptedException
               WHERE RuleCode = 'CHK-03' AND Code = 1787)
INSERT dbo.CC_AcceptedException (RuleCode, Code, FNUMB, Reason, AcceptedBy)
VALUES ('CHK-03', 1787, NULL,
        N'آب پنیر خالص محصول فرعی است و عمداً هزینه تبدیل جذب نمی‌کند.',
        N'مدیر مالی');
GO


/* ───────────────────────── واحدهای تولیدی ─────────────────────────
   ⚠ این بخش نمونه است. انبارها را با واقعیت کارخانه تطبیق دهید.
     نقش ۱ (مواد مصرفی تولید) مبنای محاسبه انحراف است و باید
     برای هر واحد دقیقاً یک انبار داشته باشد.
   ─────────────────────────────────────────────────────────────────── */

IF NOT EXISTS (SELECT 1 FROM dbo.CC_Unit)
BEGIN
    INSERT dbo.CC_Unit (UnitName, Depatman, SplitMode, IsActive, SeqNo)
    VALUES (N'واحد اصلی', NULL, 1, 1, 1),
           (N'واحد یزد',  NULL, 1, 1, 2);

    DECLARE @u1 INT = (SELECT UnitId FROM dbo.CC_Unit WHERE UnitName = N'واحد اصلی');
    DECLARE @u2 INT = (SELECT UnitId FROM dbo.CC_Unit WHERE UnitName = N'واحد یزد');

    INSERT dbo.CC_UnitAnbar (UnitId, Anbar, AnbarRole, DoStockCount, SeqNo)
    VALUES (@u1,   7, 1, 1, 1),      -- مواد مصرفي توليد ← مبناي انحراف
           (@u1,   1, 2, 1, 2),      -- مواد اوليه
           (@u1,   2, 3, 1, 3),      -- کالاي ساخته شده
           (@u1,   8, 4, 1, 4),
           (@u2, 810, 1, 1, 1),      -- مواد مصرفي توليد يزد
           (@u2, 811, 2, 1, 2),      -- مواد اوليه يزد
           (@u2, 807, 3, 1, 3);      -- محصول يزد

    -- نگاشت سرفصل‌هاي هزينه تبديل واقعي، بر اساس تراز خودتان
    INSERT dbo.CC_UnitAcc (UnitId, HesKol, CostKind, Ratio, Note)
    VALUES (@u1, 711, 1, 1.000, N'هزينه دستمزد توليد'),
           (@u1, 712, 1, 0.700, N'هزينه دستمزد خدمات — سهم توليدي'),
           (@u1, 713, 1, 0.600, N'هزينه دستمزد اداري — سهم توليدي'),
           (@u1, 721, 2, 1.000, N'ساير هزينه‌هاي توليد'),
           (@u1, 723, 2, 0.400, N'ساير هزينه‌هاي اداري — سهم توليدي'),
           (@u1, 745, 2, 0.250, N'مرکز هزينه ضايعات و ساير'),
           (@u2, 743, 2, 1.000, N'هزينه‌هاي واحد يزد');
END
GO

/* ───────────────────────── ثبت فرم‌ها در TFORMS ─────────────────────────
   نام‌ها دقیقاً باید با Shared/Constants/CostForms.cs یکی باشند — همان
   جدولی که Pay2AccessService/Pay2Authorize برای دسترسی می‌خواند. الگو
   عیناً از pay2_acl_migration.sql گرفته شده (GRP=10 برای این ماژول، تا
   با گروه ۹ که PAY2 استفاده می‌کند تداخل نکند).

   بدون این بخش، صفحهٔ مدیریت دسترسی هیچ ردیفی برای این ماژول نشان
   نمی‌دهد و وقتی AclEnforced روشن باشد هیچ‌کس نمی‌تواند به آن دسترسی
   بگیرد.
   ─────────────────────────────────────────────────────────────────────── */

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_DASHBOARD')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_DASHBOARD', N'داشبورد بستن ماه بهای تمام‌شده', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_RUN')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_RUN', N'پیشرفت اجرای بستن ماه', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_EXCEPTIONS')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_EXCEPTIONS', N'مغایرت‌های بستن ماه', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_VARIANCE')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_VARIANCE', N'تصمیم انحراف', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_CONVERSION')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_CONVERSION', N'هزینه تبدیل', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_MARGIN')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_MARGIN', N'سود و زیان کالا', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_HISTORY')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_HISTORY', N'سوابق اجراها', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_SETTINGS')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_SETTINGS', N'تنظیمات بستن ماه', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_ACT_START')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_ACT_START', N'شروع اجرای بستن ماه', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_ACT_AUTOFIX')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_ACT_AUTOFIX', N'اصلاح خودکار داده', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_ACT_RESOLVE')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_ACT_RESOLVE', N'بستن استثنا', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_ACT_DECIDE')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_ACT_DECIDE', N'ثبت تصمیم انحراف', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_ACT_APPLY_RATE')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_ACT_APPLY_RATE', N'اعمال ضریب تعدیل', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_ACT_ROLLUP')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_ACT_ROLLUP', N'اجرای موتور نرخ', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_ACT_ROLLBACK')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_ACT_ROLLBACK', N'بازگردانی از اسنپ‌شات', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_ACT_APPROVE')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_ACT_APPROVE', N'تأیید نهایی و قفل ماه', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_ACT_EXPORT')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_ACT_EXPORT', N'خروجی اکسل', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_ACT_REBUILD_DOCS')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_ACT_REBUILD_DOCS', N'بازسازی سند حواله خروج مواد', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_ACT_POST_CORRECTION')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_ACT_POST_CORRECTION', N'سند اصلاحی مغایرت کارت انبار/حسابداری', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

-- ⚠️ اصلاح (تأیید کاربر): این دو قبلاً زیرِ Pay2Perm.Upd روی ACT_RESOLVE
-- بودند و هرگز از صفحه‌ی «عملیات حساس» (که فقط یک تیکِ Run دارد) قابل‌اعطا
-- نبودند. حالا فرمِ مستقلِ خودشان را دارند — نگاه کنید CostForms.cs.
IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_ACT_RESOLVE_PERMANENT')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_ACT_RESOLVE_PERMANENT', N'پذیرش دائمی مغایرت', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'COST_ACT_FIX_DATE')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'COST_ACT_FIX_DATE', N'اصلاح تاریخ مغایرِ سند', 3, 10, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

PRINT N'فرم‌های ماژول بستن ماه بهای تمام‌شده در TFORMS ثبت شدند.';
GO

PRINT N'داده اوليه ثبت شد.';

SELECT RuleCode AS کد, RuleName AS قاعده, StepCode AS گام,
       CASE DefaultSeverity WHEN 2 THEN N'مسدودکننده' ELSE N'هشدار' END AS شدت
FROM   dbo.CC_CheckRule ORDER BY SortOrder;

SELECT u.UnitName AS واحد, a.Anbar AS انبار,
       CASE a.AnbarRole WHEN 1 THEN N'مبناي انحراف' WHEN 2 THEN N'مواد اوليه'
                        WHEN 3 THEN N'محصول' ELSE N'ساير' END AS نقش,
       CASE a.DoStockCount WHEN 1 THEN N'بله' ELSE N'خير' END AS انبارگرداني
FROM   dbo.CC_Unit u JOIN dbo.CC_UnitAnbar a ON a.UnitId = u.UnitId
ORDER BY u.SeqNo, a.SeqNo;
GO
";
            TryExecuteCostCloseBatch(db, seedData,
                "قواعد تشخیص و واحدهای تولیدی",
                "اسکریپت 11-seed-data.sql را اجرا کنید (به CC_CheckRule و CC_Unit نیاز دارد).");

            // --- 12-procedures-phase1.sql ---
            string phase1Procs = @"
/* ═══════════════════════════════════════════════════════════════════
   فاز ۱ — فایل ۳ از ۳ : رویه‌ها

   مدیریت اجرا، اسنپ‌شات و بازگردانی، و گام‌های S00 تا S04.
   قابل اجرای مکرر (همه با CREATE OR ALTER).

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر
   نصب فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

-- بدون این دو، رویه‌هایی که به CC_ItemCost/CC_ItemMargin می‌نویسند
-- (ستون‌های محاسباتی PERSISTED) با خطای 1934 شکست می‌خورند.
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

/* ═══════════════ مدیریت اجرا ═══════════════ */

CREATE OR ALTER PROCEDURE dbo.CC_sp_RunCreate
    @FiscalYear SMALLINT,
    @Month      TINYINT,
    @DateFrom   BIGINT,
    @DateTo     BIGINT,
    @RunKind    TINYINT,          -- 1=آزمايشي 2=قطعي
    @UserName   NVARCHAR(50),
    @Note       NVARCHAR(500) = NULL,
    @RunId      INT OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    IF EXISTS (SELECT 1 FROM dbo.CC_Run
               WHERE FiscalYear = @FiscalYear AND PeriodMonth = @Month
                 AND RunKind = 2 AND Status = 3 AND ApprovedAtUtc IS NOT NULL)
    BEGIN
        RAISERROR(N'براي اين ماه يک اجراي قطعي تأييدشده وجود دارد.', 16, 1);
        RETURN;
    END

    IF EXISTS (SELECT 1 FROM dbo.CC_Run
               WHERE FiscalYear = @FiscalYear AND PeriodMonth = @Month AND Status = 1)
    BEGIN
        RAISERROR(N'يک اجرا براي اين ماه در حال انجام است.', 16, 1);
        RETURN;
    END

    BEGIN TRAN;

    DECLARE @no SMALLINT =
        ISNULL((SELECT MAX(RunNo) FROM dbo.CC_Run
                WHERE FiscalYear = @FiscalYear AND PeriodMonth = @Month), 0) + 1;

    DECLARE @prev INT =
        (SELECT TOP 1 RunId FROM dbo.CC_Run
         WHERE FiscalYear = @FiscalYear AND PeriodMonth = @Month
         ORDER BY RunNo DESC);

    UPDATE dbo.CC_Run SET IsLatest = 0
    WHERE FiscalYear = @FiscalYear AND PeriodMonth = @Month;

    INSERT dbo.CC_Run (FiscalYear, PeriodMonth, DateFrom, DateTo, RunNo,
                       PrevRunId, IsLatest, RunKind, Status, StartedByUser, Note)
    VALUES (@FiscalYear, @Month, @DateFrom, @DateTo, @no,
            @prev, 1, @RunKind, 0, @UserName, @Note);

    SET @RunId = SCOPE_IDENTITY();

    INSERT dbo.CC_RunLog (RunId, Severity, Message)
    VALUES (@RunId, 1, CONCAT(N'اجراي شماره ', @no, N' براي دوره ',
                              @FiscalYear, '/', @Month, N' ايجاد شد'));

    COMMIT;
END
GO


CREATE OR ALTER PROCEDURE dbo.CC_sp_StepStart
    @RunId    INT,
    @StepCode VARCHAR(10),
    @Title    NVARCHAR(120),
    @SeqNo    SMALLINT
AS
BEGIN
    SET NOCOUNT ON;

    -- INT و نه TINYINT — نگاه کنید توضیح ستون Attempt در 10-schema.sql.
    -- با TINYINT، رسیدن شمارنده به ۲۵۵ باعث می‌شد این عبارت سرریز کند و
    -- کل اجرا با خطای «Arithmetic overflow ... value = 256» متوقف شود.
    DECLARE @try INT =
        ISNULL((SELECT MAX(Attempt) FROM dbo.CC_RunStep
                WHERE RunId = @RunId AND StepCode = @StepCode), 0) + 1;

    INSERT dbo.CC_RunStep (RunId, StepCode, StepTitle, SeqNo, Attempt, Status, StartedAtUtc)
    VALUES (@RunId, @StepCode, @Title, @SeqNo, @try, 1, SYSUTCDATETIME());

    UPDATE dbo.CC_Run
       SET Status = 1, StartedAtUtc = ISNULL(StartedAtUtc, SYSUTCDATETIME())
     WHERE RunId = @RunId;
END
GO


CREATE OR ALTER PROCEDURE dbo.CC_sp_StepFinish
    @RunId     INT,
    @StepCode  VARCHAR(10),
    @Status    TINYINT,                     -- 2=موفق 3=هشدار 4=خطا 5=رد‌شده
    @Rows      INT           = NULL,
    @Result    NVARCHAR(MAX) = NULL,
    @Error     NVARCHAR(MAX) = NULL
AS
BEGIN
    SET NOCOUNT ON;

    UPDATE  s
       SET  s.Status        = @Status,
            s.FinishedAtUtc = SYSUTCDATETIME(),
            s.DurationMs    = DATEDIFF(MILLISECOND, s.StartedAtUtc, SYSUTCDATETIME()),
            s.RowsAffected  = @Rows,
            s.ResultJson    = @Result,
            s.ErrorMessage  = @Error
    FROM    dbo.CC_RunStep s
    JOIN   (SELECT RunId, StepCode, MAX(Attempt) AS Attempt
            FROM   dbo.CC_RunStep
            WHERE  RunId = @RunId AND StepCode = @StepCode
            GROUP BY RunId, StepCode) x
           ON x.RunId = s.RunId AND x.StepCode = s.StepCode AND x.Attempt = s.Attempt;

    IF @Status = 4
        UPDATE dbo.CC_Run SET Status = 4 WHERE RunId = @RunId;
END
GO


CREATE OR ALTER PROCEDURE dbo.CC_sp_SetFormulasDirty
    @RunId INT, @Dirty BIT
AS
BEGIN
    SET NOCOUNT ON;
    UPDATE dbo.CC_Run SET FormulasDirty = @Dirty WHERE RunId = @RunId;
END
GO


/* ═══════════════ اسنپ‌شات و بازگردانی ═══════════════ */

CREATE OR ALTER PROCEDURE dbo.CC_sp_Snapshot
    @RunId    INT,
    @StepCode VARCHAR(10),
    @Month    TINYINT,
    @DT1      BIGINT,
    @DT2      BIGINT
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    DECLARE @bak SYSNAME, @sql NVARCHAR(MAX), @n INT;

    ---- DTL_MANF : فقط فرمول‌هاي ماه
    SET @bak = CONCAT('CC_BAK_DTL_MANF_R', @RunId, '_', @StepCode);
    IF OBJECT_ID('dbo.' + @bak, 'U') IS NOT NULL
        EXEC('DROP TABLE dbo.' + @bak);
    SET @sql = N'SELECT d.* INTO dbo.' + QUOTENAME(@bak) + N'
                 FROM dbo.DTL_MANF d
                 JOIN dbo.HEAD_MANF h ON h.FNUMB = d.FNUMB AND h.GHEYMAT = @m';
    EXEC sp_executesql @sql, N'@m TINYINT', @m = @Month;
    SET @n = @@ROWCOUNT;
    INSERT dbo.CC_Snapshot (RunId, StepCode, TableName, BackupTable, RowsCopied)
    VALUES (@RunId, @StepCode, 'DTL_MANF', @bak, @n);

    ---- HEAD_MANF : فقط فرمول‌هاي ماه
    SET @bak = CONCAT('CC_BAK_HEAD_MANF_R', @RunId, '_', @StepCode);
    IF OBJECT_ID('dbo.' + @bak, 'U') IS NOT NULL
        EXEC('DROP TABLE dbo.' + @bak);
    SET @sql = N'SELECT h.* INTO dbo.' + QUOTENAME(@bak) + N'
                 FROM dbo.HEAD_MANF h WHERE h.GHEYMAT = @m';
    EXEC sp_executesql @sql, N'@m TINYINT', @m = @Month;
    SET @n = @@ROWCOUNT;
    INSERT dbo.CC_Snapshot (RunId, StepCode, TableName, BackupTable, RowsCopied)
    VALUES (@RunId, @StepCode, 'HEAD_MANF', @bak, @n);

    ---- DEED_HED : اسنپ‌شات کامل اسناد بازه، به‌همراه اسناد پس از @DT2 هم —
    -- چون شاخهٔ جابه‌جايي CC_sp_S04_SortDeeds مي‌تواند شمارهٔ اسناد بعد از
    -- پايان ماه را هم عوض کند تا با شمارهٔ تازهٔ اسناد اين ماه تلاقي نکند؛
    -- اگر آن اسناد اينجا اسنپ‌شات نشوند، Rollback راهي براي برگرداندن
    -- شماره‌شان ندارد. ستون‌ها هم کامل ذخيره مي‌شوند (نه فقط base/N_S/DATE_S)
    -- تا اگر CC_sp_S03_DeleteEmptyDeeds سندي را کامل حذف کرد، Rollback
    -- بتواند کل سطر را دوباره درج کند، نه فقط شماره‌اش را برگرداند.
    SET @bak = CONCAT('CC_BAK_DEED_HED_R', @RunId, '_', @StepCode);
    IF OBJECT_ID('dbo.' + @bak, 'U') IS NOT NULL
        EXEC('DROP TABLE dbo.' + @bak);
    SET @sql = N'SELECT * INTO dbo.' + QUOTENAME(@bak) + N'
                 FROM dbo.DEED_HED WHERE DATE_S >= @a';
    EXEC sp_executesql @sql, N'@a BIGINT', @a = @DT1;
    SET @n = @@ROWCOUNT;
    INSERT dbo.CC_Snapshot (RunId, StepCode, TableName, BackupTable, RowsCopied)
    VALUES (@RunId, @StepCode, 'DEED_HED', @bak, @n);

    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message)
    VALUES (@RunId, @StepCode, 1, N'اسنپ‌شات گرفته شد');

    SELECT TableName AS جدول, BackupTable AS جدول_پشتيبان, RowsCopied AS تعداد_سطر
    FROM   dbo.CC_Snapshot
    WHERE  RunId = @RunId AND StepCode = @StepCode;
END
GO


/* ═══════════════ حسابِ کلِ «کالای در جریان ساخت» ═══════════════
   CHK-07 (همین فایل)، S10 (15-rate-engine-production.sql) و صفحه‌ی «هزینه
   تبدیل» این کل را می‌خوانند. قبلاً ۷۵۱ ِ ثابت بود (کلِ یزد)؛ شرکتی با
   کلِ دیگر (آرمان سرام: ۳۵) هیچ گردشی نمی‌دید و بی‌صدا صفر می‌گرفت.
   همان قاعده‌ی Server/Hesabdari/AutoAccounts.cs: در حالتِ مدرن
   (SAZMAN.AUTO_MODERN = 1) کلِ ردیفِ CONKAL ِ AUTO_HES، وگرنه SAZMAN.CONKAL.
   AUTO_MODERN و AUTO_HES را 56-auto-accounts-modern.sql می‌سازد و شاید هنوز
   نباشند، پس آن بخش پویاست. */
CREATE OR ALTER PROCEDURE dbo.CC_sp_WipKol
    @Kol INT OUTPUT
AS
BEGIN
    SET NOCOUNT ON;

    SET @Kol = (SELECT TOP 1 CAST(CONKAL AS INT) FROM dbo.SAZMAN);

    IF COL_LENGTH('dbo.SAZMAN', 'AUTO_MODERN') IS NOT NULL AND OBJECT_ID('dbo.AUTO_HES', 'U') IS NOT NULL
        EXEC sp_executesql N'
            IF (SELECT TOP 1 CAST(ISNULL(AUTO_MODERN, 0) AS bit) FROM dbo.SAZMAN) = 1
                SELECT @Kol = HES_K FROM dbo.AUTO_HES WHERE COL = N''CONKAL'';',
            N'@Kol INT OUTPUT', @Kol = @Kol OUTPUT;
END
GO


/* ═══════════════ S00 — بازبینی ابتدای ماه ═══════════════ */

CREATE OR ALTER PROCEDURE dbo.CC_sp_S00_Preflight
    @Month TINYINT,
    @DT1   BIGINT,
    @DT2   BIGINT,
    @RunId INT = NULL
AS
BEGIN
    SET NOCOUNT ON;

    DELETE dbo.CC_Exception
    WHERE  StepCode = 'S00' AND ISNULL(RunId, -1) = ISNULL(@RunId, -1);

    ---- CHK-03 : فرمول بدون نرخ جذب
    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, Code, DocNumber, DocDate, Amount, Description)
    SELECT  @RunId, 'S00', 'CHK-03', 9, r.DefaultSeverity,
            MIN(CAST(pl.CODE AS BIGINT)), hm.FNUMB, MAX(h.DATE_N), SUM(pl.MEGHK),
            CONCAT(N'فرمول ', hm.FNUMB, N' نرخ جذب هزينه تبديل ندارد')
    FROM    dbo.HEAD_LST  h
    JOIN    dbo.INVO_LST  pl ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
    JOIN    dbo.HEAD_MANF hm ON hm.FNUMB  = TRY_CAST(pl.N_KOL AS INT)
    CROSS   JOIN dbo.CC_CheckRule r
    WHERE   r.RuleCode = 'CHK-03' AND r.IsActive = 1
      AND   h.TAG = 9 AND h.DATE_N BETWEEN @DT1 AND @DT2
      AND   ISNULL(hm.IMBIBE_MANF,0) + ISNULL(hm.IMBIBE_SAR,0) = 0
      AND   NOT EXISTS (SELECT 1 FROM dbo.CC_AcceptedException ae
                        WHERE ae.RuleCode = 'CHK-03' AND ae.IsActive = 1
                          AND (ae.Code IS NULL
                               OR ae.Code = CAST(pl.CODE AS BIGINT)))
    GROUP BY hm.FNUMB, r.DefaultSeverity;

    ---- CHK-04 : کالاي توليدشده بدون فرمول ماه
    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, Code, Description)
    SELECT  DISTINCT @RunId, 'S00', 'CHK-04', 12, 2, CAST(pl.CODE AS BIGINT),
            N'کالا در اين ماه توليد شده ولي فرمول ماه را ندارد'
    FROM    dbo.HEAD_LST h
    JOIN    dbo.INVO_LST pl ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
    WHERE   h.TAG = 9 AND h.DATE_N BETWEEN @DT1 AND @DT2
      AND   NOT EXISTS (SELECT 1 FROM dbo.HEAD_MANF hm
                        WHERE CAST(hm.CODE AS BIGINT) = CAST(pl.CODE AS BIGINT)
                          AND hm.GHEYMAT = @Month);

    ---- CHK-05 : ماده بدون منبع نرخ
    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, Code, Description)
    SELECT  DISTINCT @RunId, 'S00', 'CHK-05', 4, 1, CAST(d.CODE AS BIGINT),
            N'ماده بدون منبع نرخ — نرخ صفر به کالاهاي بالادست منتقل مي‌شود'
    FROM    dbo.DTL_MANF  d
    JOIN    dbo.HEAD_MANF h ON h.FNUMB = d.FNUMB AND h.GHEYMAT = @Month
    WHERE   NOT EXISTS (SELECT 1 FROM dbo.HEAD_MANF p
                        WHERE CAST(p.CODE AS BIGINT) = CAST(d.CODE AS BIGINT)
                          AND p.GHEYMAT = @Month)
      AND   NOT EXISTS (SELECT 1 FROM dbo.KALAS k
                        WHERE k.code = CAST(d.CODE AS BIGINT)
                          AND k.TAG = 10 AND k.MM = @Month AND k.MEGHk <> 0);

    ---- CHK-15 : فرمول با مقدار منفی
    -- مقدار منفی در فرمول یعنی مانده حساب کالای در جریان ساخت (۷۵۱) هرگز
    -- متوازن نمی‌شود (CHK-07)؛ چون خروج مواد از روی همین عدد بازتولید
    -- می‌شود. کد سطر (DTL_MANF.id) در DocNumber ذخیره می‌شود تا اصلاح
    -- خودکار دقیقاً همان سطر را هدف بگیرد.
    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, Code, DocNumber, Amount, Description)
    SELECT  @RunId, 'S00', 'CHK-15', 17, 2, CAST(d.CODE AS BIGINT),
            CAST(d.id AS INT), d.MEGH,
            CONCAT(N'فرمول ', h.FNUMB, N' مقدار منفی دارد: ', d.MEGH)
    FROM    dbo.DTL_MANF  d
    JOIN    dbo.HEAD_MANF h ON h.FNUMB = d.FNUMB AND h.GHEYMAT = @Month
    WHERE   d.MEGH < 0 OR d.MEGHk < 0;

    ---- CHK-16 : برگه تولید به انباري که به هيچ واحد توليدي وصل نيست.
    -- بدون اين تشخيص، S10 اين برگه‌ها را در جذب هيچ واحدي نمي‌بيند و
    -- مانده حساب ۷۵۱ کاذب مي‌شود (همان چيزي که روي انبار ۱۵ رخ داد).
    --
    -- ⚠️ قبلاً نقشِ «محصول» هم شرط بود، و انباري که در واحد بود ولي نقشش
    -- «ساير» بود اينجا گزارش مي‌شد. تصميم صاحب پروژه: نقش را از خودِ
    -- برگه‌ي توليد بخوان، نه از تنظيمات — اگر محصول در اين انبار
    -- مي‌نشيند، انبارِ محصول است. آن استنتاج حالا در نماي
    -- CC_vw_UnitProductAnbar است (فايل ۳۵) و موتور نرخ هم از همان
    -- مي‌خواند، پس اين قاعده ديگر بابتش هشدار نمي‌دهد.
    --
    -- آنچه مي‌ماند همان يک حالتي است که واقعاً قابل حل نيست: انباري که
    -- در هيچ واحدي نيست. برگه فقط انبار را ثبت مي‌کند نه واحد را، و
    -- نگاشتِ انبار⇄واحد جاي ديگري وجود ندارد؛ پس واحدش قابل حدس زدن
    -- نيست و بايد در تنظيمات تعريف شود.
    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, Code, Anbar, DocNumber, DocDate, Description)
    SELECT DISTINCT @RunId, 'S00', 'CHK-16', 18, 1,
           TRY_CAST(pl.CODE AS BIGINT), pl.ANBAR, h.NUMBER, h.DATE_N,
           CONCAT(N'برگه تولید شماره ', h.NUMBER, N' به انبار ', pl.ANBAR,
                  N' وارد شده، ولی این انبار به هیچ واحد تولیدی وصل نیست')
    FROM   dbo.HEAD_LST h
    JOIN   dbo.INVO_LST pl ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
    WHERE  h.TAG = 9 AND h.DATE_N BETWEEN @DT1 AND @DT2
      AND  pl.ANBAR IS NOT NULL
      AND  NOT EXISTS (SELECT 1 FROM dbo.CC_UnitAnbar ua
                        JOIN dbo.CC_Unit u ON u.UnitId = ua.UnitId
                        WHERE ua.Anbar = pl.ANBAR AND u.IsActive = 1);

    ---- CHK-17 : شمارش دوم/سوم انبارگردانی بدون مغایرت شمارش اول
    -- طبق فرآیند واقعی انبارگردانی (تأیید کاربر): کالایی که شمارش اول
    -- (NUM1) آن با موجودی سیستم (MOG) برابر است، اصلاً نباید وارد دور
    -- دوم/سوم شمارش شود؛ NUM2/NUM3 فقط برای کالاهایی پر می‌شود که شمارش
    -- اول‌شان مغایرت داشته. اگر با این حال NUM2 یا NUM3 مقدار داشته باشد،
    -- یعنی عدد در ستون اشتباهی ثبت شده — دقیقاً همان چیزی که روی کد
    -- ۳۷۴ (شیر خام)، برگه انبارگردانی ۱۰۴ پیدا شد: MOG=0، NUM1=0 (بدون
    -- مغایرت)، ولی NUM3=29633 — این عدد از راه (MOG-NUM3) وارد موتور نرخ
    -- می‌شود و مقدار پایان‌دوره‌ی کالا را در همان انبار به‌کلی غلط می‌کند.
    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, Code, Anbar, DocNumber, DocDate, Amount, Description)
    SELECT  @RunId, 'S00', 'CHK-17', 19, 2,
            TRY_CAST(al.CODE AS BIGINT), ah.GRD_ANBAR, ah.GRD_NUM, ah.GRD_DATE,
            CASE WHEN ISNULL(al.NUM3,0) <> 0 THEN al.NUM3 ELSE al.NUM2 END,
            CONCAT(N'برگه انبارگردانی ', ah.GRD_NUM, N' / انبار ', ah.GRD_ANBAR,
                   N': شمارش اول (', al.NUM1, N') با موجودی سیستم (', al.MOG,
                   N') برابر بوده ولی شمارش ', CASE WHEN ISNULL(al.NUM3,0) <> 0 THEN N'سوم' ELSE N'دوم' END,
                   N' مقدار دارد (', CASE WHEN ISNULL(al.NUM3,0) <> 0 THEN al.NUM3 ELSE al.NUM2 END,
                   N') — احتمالاً در ستون اشتباه ثبت شده.')
    FROM    dbo.ANBGRD_LST  al
    JOIN    dbo.ANBGRD_HEAD ah ON ah.GRD_NUM = al.GRD_NUM
    WHERE   ah.GRD_DATE BETWEEN @DT1 AND @DT2
      AND   ah.N_S IS NOT NULL
      AND   al.NUM1 IS NOT NULL AND al.NUM1 = al.MOG
      AND   (ISNULL(al.NUM2,0) <> 0 OR ISNULL(al.NUM3,0) <> 0)
      AND   NOT EXISTS (SELECT 1 FROM dbo.CC_AcceptedException ae
                        WHERE ae.RuleCode = 'CHK-17' AND ae.IsActive = 1
                          AND (ae.Anbar IS NULL OR ae.Anbar = ah.GRD_ANBAR)
                          AND (ae.Code  IS NULL OR ae.Code  = TRY_CAST(al.CODE AS BIGINT)));

    /* ─── CHK-18 : فاکتور فروش در ماهی متفاوت از حواله انبارش ───
       طبق دستور کاربر (پیدا شده از راه فاکتور فروش ۲۴۶۵/کد ۳۴۰۲: تاریخ
       فاکتور ۲۸/۲ ولی حواله‌ی انبار ۲۰/۳): وقتی فاکتور فروش و حواله‌ی
       انبارِ همان فاکتور در دو ماهِ شمسیِ متفاوت ثبت شده‌اند، معلوم
       نیست کدام درست است — باید اپراتور تصمیم بگیرد، نه بازسازی خودکار.

       ⚠️ معیار ابتدا «بیش از ۳۰ روز فاصله» بود، ولی نمونه‌ی محرکِ همین
       قاعده (فاکتور ۲۴۶۵) فقط ۲۳ روز واقعی فاصله دارد (۲۸ اردیبهشت تا
       ۲۰ خرداد) — چون این دو تاریخ درست کنارِ مرز ماه افتاده‌اند، نه
       چون فاصله‌ی زیادی دارند. معیار درست، طبق تأیید کاربر، «ماهِ شمسیِ
       متفاوت» است، نه شمارشِ روز — دقیقاً همان چیزی که برای بستنِ ماه
       اهمیت دارد (کدام ماهِ حسابداری صاحبِ این سند است). DATE_N به‌صورت
       عدد فشرده‌ی YYYYMMDD ذخیره می‌شود، پس DATE_N/100 دقیقاً YYYYMM
       (سال+ماه) را می‌دهد — تقسیم صحیح، بدون نیاز به تبدیل تقویم.

       ⚠️ دومین اصلاح (بعد از تأیید کاربر): برگشت فروش/خرید عمداً حذف
       شد. تصور اولیه این بود که تاریخ برگشت هم باید نزدیک تاریخ سند
       اصلی باشد — غلط بود. کاربر توضیح داد: «برگشت فروش‌های مستقیم که
       یعنی مستقیماً از حواله فروش استفاده می‌کنند تاریخشان ربطی به
       تاریخ حواله ندارد» — مشتری هر وقت جنس را برگرداند برمی‌گرداند،
       ماه‌ها بعد از خرید هم کاملاً طبیعی است؛ این قاعده برای سنجش‌شان
       غلط بود و روی نمونه‌ی واقعی (برگشت ۵: برگشت ۱۶/۲ برای فروش ۳۱/۱)
       مغایرت کاذب ساخت.

       RefList حاوی یک JSON کوچک است («سند الف»/«سند ب» و جدول/شماره/برچسبِ
       هرکدام) تا دکمه‌ی اصلاح بتواند دقیقاً بفهمد کدام ردیف از کدام جدول
       را باید به تاریخ دیگری تغییر دهد. خرید (TAG=۱) عمداً اینجا نیست:
       بر خلاف فروش، اینجا فاکتور خرید و رسید انبار یک سند واحدند (یک
       تاریخ)، نه دو سند جدا برای مقایسه. */
    ;WITH DateDrift AS (
        -- فاکتور فروش (TAG=13) در برابر حواله انبار فروش (TAG=2)
        -- ⚠️ NUMBER در HEAD_LST از نوع FLOAT است؛ بدون CAST به BIGINT، FOR
        -- JSON PATH پایین‌تر آن را به نماد علمی (مثلاً «۲.۴۶۵e+۳») می‌نویسد
        -- که در سمت C# به‌عنوان long قابل‌خواندن نیست.
        SELECT  N'sale' AS Kind,
                CAST(inv.NUMBER AS BIGINT) AS ANumber, 13 AS ATag, N'HEAD_LST' AS ATable, inv.DATE_N AS ADate,
                CAST(vch.NUMBER AS BIGINT) AS BNumber, 2  AS BTag, N'HEAD_LST' AS BTable, vch.DATE_N AS BDate,
                CONCAT(N'فاکتور فروش ', inv.NUMBER, N': تاریخ فاکتور ',
                       FORMAT(inv.DATE_N,'0000/00/00'), N' با تاریخ حواله انبار ',
                       FORMAT(vch.DATE_N,'0000/00/00'), N' در ماه متفاوتی ثبت شده‌اند')
        AS Description,
                CASE WHEN inv.DATE_N/100 <> vch.DATE_N/100 THEN 1 ELSE 0 END AS DifferentMonth
        FROM    dbo.HEAD_LST inv
        JOIN    dbo.HEAD_LST vch ON vch.NUMBER = inv.NUMBER AND vch.TAG = 2
        WHERE   inv.TAG = 13
          AND   (inv.DATE_N BETWEEN @DT1 AND @DT2 OR vch.DATE_N BETWEEN @DT1 AND @DT2)
    )
    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, DocNumber, DocTag, DocDate, Amount, RefList, Description)
    SELECT  @RunId, 'S00', 'CHK-18', 20, 1,
            d.ANumber, d.ATag, d.ADate, d.BDate,
            (SELECT d.Kind AS kind,
                    d.ANumber AS aNumber, d.ATag AS aTag, d.ATable AS aTable, d.ADate AS aDate,
                    d.BNumber AS bNumber, d.BTag AS bTag, d.BTable AS bTable, d.BDate AS bDate
             FOR JSON PATH, WITHOUT_ARRAY_WRAPPER),
            d.Description
    FROM    DateDrift d
    WHERE   d.DifferentMonth = 1
      AND   NOT EXISTS (SELECT 1 FROM dbo.CC_AcceptedException ae
                        WHERE ae.RuleCode = 'CHK-18' AND ae.IsActive = 1
                          AND (ae.Anbar IS NULL) AND (ae.Code IS NULL));

    /* ─── CHK-19 : تاریخ فاکتور فروش با تاریخ سند حسابداری‌اش دقیقاً یکی نیست ───
       پیدا شده وقتی CHK-18 (فاکتور ۲۴۶۵) با دکمه‌ی «اصلاح تاریخ» درست شد:
       تاریخ فاکتور (HEAD_LST/TAG=13) و حواله انبار (TAG=2) با هم یکی
       شدند (هر دو ۲۰/۳)، ولی خودِ سند حسابداریِ پست‌شده (DEED_HED،
       از راه DEED_DTL.NUMBER=فاکتور و TAG=13) هنوز تاریخ قدیم را داشت
       (۲۸/۲) — چون اصلاح CHK-18 فقط HEAD_LST/BACK_HEAD را می‌نویسد، نه
       سند حسابداری را. طبق دستور کاربر این دو باید «دقیقاً یکی» باشند،
       نه فقط هم‌ماه — همان آستانه‌ی یک‌ریالی/بدون‌اغماضِ CHK-02، اینجا
       روی روز.

       ⚠️ DISTINCT لازم است: یک فاکتور معمولاً چند ردیفِ DEED_DTL دارد
       (بستانکار مشتری، بستانکار فروش، بدهکار/بستانکار بهای تمام‌شده،
       …) که همه زیر همان یک N_S/TAG=13 هستند — بدون DISTINCT، همان یک
       فاکتور به تعداد ردیف‌هایش (مثلاً ۴ بار) تکراری درج می‌شد. */
    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, DocNumber, DocTag, DocDate, Amount, RefList, Description)
    SELECT  DISTINCT
            @RunId, 'S00', 'CHK-19', 21, 1,
            CAST(inv.NUMBER AS BIGINT), 13, inv.DATE_N, h.DATE_S,
            (SELECT N'invoiceVsAccounting' AS kind,
                    CAST(inv.NUMBER AS BIGINT) AS aNumber, 13 AS aTag, N'HEAD_LST' AS aTable, inv.DATE_N AS aDate,
                    CAST(d.N_S AS BIGINT) AS bNumber, 0 AS bTag, N'DEED_HED' AS bTable, h.DATE_S AS bDate
             FOR JSON PATH, WITHOUT_ARRAY_WRAPPER),
            CONCAT(N'فاکتور فروش ', inv.NUMBER, N': تاریخ فاکتور ',
                   FORMAT(inv.DATE_N,'0000/00/00'), N' با تاریخ سند حسابداری ',
                   FORMAT(h.DATE_S,'0000/00/00'), N' (سند ', d.N_S, N') یکی نیست')
    FROM    dbo.HEAD_LST inv
    JOIN    dbo.DEED_DTL d ON d.NUMBER = inv.NUMBER AND d.TAG = 13
    JOIN    dbo.DEED_HED h ON h.N_S = d.N_S
    WHERE   inv.TAG = 13
      AND   (inv.DATE_N BETWEEN @DT1 AND @DT2 OR h.DATE_S BETWEEN @DT1 AND @DT2)
      AND   inv.DATE_N <> h.DATE_S
      AND   NOT EXISTS (SELECT 1 FROM dbo.CC_AcceptedException ae
                        WHERE ae.RuleCode = 'CHK-19' AND ae.IsActive = 1
                          AND (ae.Anbar IS NULL) AND (ae.Code IS NULL));

    /* ─── CHK-21 : تاریخ برگشت فروش با تاریخ سند حسابداری‌اش یکی نیست ───
       پیدا شده روی کد ۳۵۱۰ / انبار ۸۱۳: حواله‌ی برگشت فروش شماره ۳۲۱
       (HEAD_LST.TAG=24) تاریخِ ۱۴۰۵/۰۱/۲۳ دارد، ولی سندِ حسابداریِ همان
       برگشت با تاریخِ ۱۴۰۵/۰۲/۲۳ پست شده — یک ماه دیرتر. نتیجه: کاردکس
       این حواله را جزوِ فروردین حساب کرد (چون تاریخِ خودِ حواله را
       می‌بیند) ولی حسابداری اصلاً در فروردین دیده نمی‌شد — CHK-02 یک
       مغایرتِ ۳۳,۸۱۰,۰۰۰ ریالی نشان داد.

       دقیقاً همان الگوی CHK-19 (فاکتور فروش TAG=13 در برابر سندش)، ولی
       CHK-19 برگشتِ فروش را پوشش نمی‌دهد. تفاوتِ مهم: برخلافِ فاکتورِ
       فروش که زیرِ همان TAG=13 در DEED_DTL هم پست می‌شود، سندِ
       حسابداریِ برگشتِ فروش زیرِ TAG=25 پست می‌شود، نه TAG=24 — تأییدشده
       با دادهٔ واقعی (SaleReturnRebuildService.RunPass2Async، همان
       تفکیکِ TAG=24/25 که در §2.3 مستندِ هم‌ترازیِ AUTO_BAZ آمده). */
    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, DocNumber, DocTag, DocDate, Amount, RefList, Description)
    SELECT  DISTINCT
            @RunId, 'S00', 'CHK-21', 23, 1,
            CAST(inv.NUMBER AS BIGINT), 24, inv.DATE_N, h.DATE_S,
            (SELECT N'saleReturnVsAccounting' AS kind,
                    CAST(inv.NUMBER AS BIGINT) AS aNumber, 24 AS aTag, N'HEAD_LST' AS aTable, inv.DATE_N AS aDate,
                    CAST(d.N_S AS BIGINT) AS bNumber, 0 AS bTag, N'DEED_HED' AS bTable, h.DATE_S AS bDate
             FOR JSON PATH, WITHOUT_ARRAY_WRAPPER),
            CONCAT(N'برگشت فروش ', inv.NUMBER, N': تاریخ حواله ',
                   FORMAT(inv.DATE_N,'0000/00/00'), N' با تاریخ سند حسابداری ',
                   FORMAT(h.DATE_S,'0000/00/00'), N' (سند ', d.N_S, N') یکی نیست')
    FROM    dbo.HEAD_LST inv
    JOIN    dbo.DEED_DTL d ON d.NUMBER = inv.NUMBER AND d.TAG = 25
    JOIN    dbo.DEED_HED h ON h.N_S = d.N_S
    WHERE   inv.TAG = 24
      AND   (inv.DATE_N BETWEEN @DT1 AND @DT2 OR h.DATE_S BETWEEN @DT1 AND @DT2)
      AND   inv.DATE_N <> h.DATE_S
      AND   NOT EXISTS (SELECT 1 FROM dbo.CC_AcceptedException ae
                        WHERE ae.RuleCode = 'CHK-21' AND ae.IsActive = 1
                          AND (ae.Anbar IS NULL) AND (ae.Code IS NULL));

    /* ─── CHK-21 (بخش دوم) : تاریخ حواله برگشت با تاریخ سربرگ خودش یکی نیست ───
       بخش اول بالا حواله (TAG=24) را با *سند حسابداری* مقایسه می‌کند و برای
       آن به DEED_DTL جوین می‌زند. ولی وقتی سند حسابداری اصلاً صادر نشده،
       آن جوین هیچ سطری نمی‌دهد و کنترل بی‌صدا رد می‌شود — دقیقاً همان
       حالتی که مغایرت را می‌سازد.

       نمونه‌ی واقعی (کد ۳۵۱۰ / انبار ۸۱۳ / فروردین ۱۴۰۵): سند ۳۲۱ در
       HEAD_LST دو تاریخ دارد — قلم کالا (TAG=24) به تاریخ ۱۴۰۵/۰۱/۲۳ و
       سربرگ (TAG=25) به تاریخ ۱۴۰۵/۰۲/۲۳. کاردکس تاریخِ TAG=24 را می‌بیند
       پس حرکت را در فروردین می‌شمارد، ولی SaleReturnRebuildService سند را
       از سربرگ TAG=25 می‌سازد که خارج از دوره است — پس هیچ سندی صادر
       نشد (DEED_DTL برای این شماره صفر ردیف دارد) و CHK-02 مغایرت
       ۳۳,۸۱۰,۰۰۰ ریالی نشان داد.

       این بخش ناسازگاری را یک مرحله زودتر می‌گیرد: مقایسه‌ی دو تاریخِ
       خودِ HEAD_LST، بدون هیچ وابستگی به اینکه سند صادر شده باشد یا نه. */
    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, DocNumber, DocTag, DocDate, Amount, RefList, Description)
    SELECT  DISTINCT
            @RunId, 'S00', 'CHK-21', 23, 1,
            CAST(h24.NUMBER AS BIGINT), 24, h24.DATE_N,
            (SELECT SUM(L.MABL_K) FROM dbo.INVO_LST L
             WHERE L.NUMBER = h24.NUMBER AND L.TAG = 24),
            (SELECT N'saleReturnHeaderDates' AS kind,
                    CAST(h24.NUMBER AS BIGINT) AS aNumber, 24 AS aTag, N'HEAD_LST' AS aTable, h24.DATE_N AS aDate,
                    CAST(h25.NUMBER AS BIGINT) AS bNumber, 25 AS bTag, N'HEAD_LST' AS bTable, h25.DATE_N AS bDate
             FOR JSON PATH, WITHOUT_ARRAY_WRAPPER),
            CONCAT(N'برگشت فروش ', h24.NUMBER, N': تاریخ قلم کالا ',
                   FORMAT(h24.DATE_N,'0000/00/00'), N' با تاریخ سربرگ ',
                   FORMAT(h25.DATE_N,'0000/00/00'),
                   N' یکی نیست — کاردکس از تاریخ قلم و سند حسابداری از تاریخ سربرگ ساخته می‌شود',
                   CASE WHEN NOT EXISTS (SELECT 1 FROM dbo.DEED_DTL dd
                                         WHERE dd.NUMBER = h24.NUMBER AND dd.TAG = 25)
                        THEN N' (تا این لحظه هیچ سند حسابداری برای آن صادر نشده)'
                        ELSE N'' END)
    FROM    dbo.HEAD_LST h24
    JOIN    dbo.HEAD_LST h25 ON h25.NUMBER = h24.NUMBER AND h25.TAG = 25
    WHERE   h24.TAG = 24
      AND   (h24.DATE_N BETWEEN @DT1 AND @DT2 OR h25.DATE_N BETWEEN @DT1 AND @DT2)
      AND   h24.DATE_N <> h25.DATE_N
      AND   NOT EXISTS (SELECT 1 FROM dbo.CC_AcceptedException ae
                        WHERE ae.RuleCode = 'CHK-21' AND ae.IsActive = 1
                          AND (ae.Anbar IS NULL) AND (ae.Code IS NULL));

    /* ─── CHK-23 : برگه‌ی ورود/خروجی که فاکتور یا سند حسابداری ندارد ───

       کالا از انبار رفته یا آمده، کاردکس آن را شمرده، ولی هیچ‌کس بابتش
       نه فاکتوری بریده نه سندی زده. بهای تمام‌شده از کاردکس ساخته
       می‌شود و حسابداری از سند؛ وقتی یکی هست و دیگری نیست، CHK-02
       مغایرت نشان می‌دهد بدون اینکه بگوید ریشه‌اش «برگه‌ی ناتمام» است.
       این کنترل همان ریشه را یک مرحله زودتر و با نام می‌گوید.

       ⚠️ سند روی *فاکتور* می‌نشیند نه روی حواله. روی همین پایگاه، هر
       ۲۵۹۰ حواله‌ی فروشِ بدون N_S فاکتوری دارند که N_S دارد — یعنی
       کاملاً سالم‌اند. اگر معیار را «N_S خودِ برگه» می‌گذاشتیم، دو هزار
       و پانصد هشدارِ کاذب می‌داد. پس سند را روی زوجِ برگه/فاکتور
       می‌سنجیم، نه روی برگه‌ی تنها.

       زوج‌ها: رسید خرید (۱) با فاکتور خرید (۱۲)، حواله فروش (۲) با
       فاکتور فروش (۱۳)، قلم برگشت فروش (۲۴) با سربرگش (۲۵).
       برگه‌هایی که اصلاً مفهومِ فاکتور ندارند (انتقالی ۵، ورود تولید ۹،
       حواله خروج مواد ۱۰ و ۱۱) فقط از نظر سند سنجیده می‌شوند. */
    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, DocNumber, DocTag, DocDate, Amount, Description)
    SELECT  @RunId, 'S00', 'CHK-23', 25, 1,
            CAST(h.NUMBER AS BIGINT), h.TAG, h.DATE_N,
            (SELECT SUM(L.MABL_K) FROM dbo.INVO_LST L
             WHERE L.NUMBER = h.NUMBER AND L.TAG = h.TAG),
            CONCAT(ISNULL(tc.BARGAH, N'برگه'), N' ', h.NUMBER, N' مورخ ',
                   FORMAT(h.DATE_N, '0000/00/00'), N': ',
                   CASE WHEN pair.TagCode IS NOT NULL AND inv.NUMBER IS NULL
                        THEN N'فاکتوری برایش صادر نشده و سند حسابداری هم ندارد'
                        ELSE N'سند حسابداری برایش صادر نشده' END,
                   N' — کاردکس این حرکت را می‌شمارد ولی حسابداری نه')
    FROM    dbo.HEAD_LST h
    LEFT    JOIN dbo.TAGCOD tc ON tc.CODE = h.TAG
    OUTER   APPLY (SELECT CASE h.TAG WHEN 1 THEN 12 WHEN 2 THEN 13
                                     WHEN 24 THEN 25 END AS TagCode) pair
    LEFT    JOIN dbo.HEAD_LST inv ON pair.TagCode IS NOT NULL
                                 AND inv.TAG = pair.TagCode
                                 AND inv.NUMBER = h.NUMBER
    WHERE   h.TAG IN (1, 2, 5, 9, 10, 11, 24, 26, 32, 33)
      AND   h.DATE_N BETWEEN @DT1 AND @DT2
      AND   (h.N_S IS NULL OR h.N_S = 0)
      AND   (inv.N_S IS NULL OR inv.N_S = 0)
      AND   NOT EXISTS (SELECT 1 FROM dbo.CC_AcceptedException ae
                        WHERE ae.RuleCode = 'CHK-23' AND ae.IsActive = 1
                          AND (ae.Anbar IS NULL) AND (ae.Code IS NULL));

    /* ─── CHK-23 (بخش دوم) : فاکتوری که برگه‌ی انبارش نیست ───

       بخش اول برگه‌ی بی‌فاکتور را می‌گیرد؛ این یکی عکسش است و بدتر:
       فاکتور هست، سند حسابداری هم خورده، ولی هیچ حواله یا رسیدی در
       انبار نیست. یعنی حسابداری این حرکت را ثبت کرده و کاردکس اصلاً
       نمی‌بیندش — درست برعکسِ حالت اول، و باز هم CHK-02.

       ⚠️ اینجا برخلاف بخش اول، *داشتنِ* سند مشکل را بزرگ‌تر می‌کند نه
       کوچک‌تر، پس شرطِ نداشتنِ سند را نمی‌گذاریم. نمونه‌ی واقعی روی
       همین پایگاه: فاکتور فروش ۶۲۶۵ مورخ ۱۴۰۵/۰۶/۰۱ سند ۱۶۱۰۱ دارد
       ولی حواله‌ی فروشی به آن شماره وجود ندارد. */
    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, DocNumber, DocTag, DocDate, Amount, Description)
    SELECT  @RunId, 'S00', 'CHK-23', 25, 1,
            CAST(i.NUMBER AS BIGINT), i.TAG, i.DATE_N,
            (SELECT SUM(L.MABL_K) FROM dbo.INVO_LST L
             WHERE L.NUMBER = i.NUMBER AND L.TAG = i.TAG),
            CONCAT(CASE i.TAG WHEN 13 THEN N'فاکتور فروش' ELSE N'فاکتور خرید' END,
                   N' ', i.NUMBER, N' مورخ ', FORMAT(i.DATE_N, '0000/00/00'),
                   N': ',
                   CASE i.TAG WHEN 13 THEN N'حواله‌ی انباری' ELSE N'رسید انباری' END,
                   N' به این شماره وجود ندارد',
                   CASE WHEN i.N_S > 0
                        THEN CONCAT(N' — ولی سند حسابداری ', i.N_S,
                                    N' برایش صادر شده؛ حسابداری این حرکت را دارد و کاردکس ندارد')
                        ELSE N'' END)
    FROM    dbo.HEAD_LST i
    WHERE   i.TAG IN (12, 13)
      AND   i.DATE_N BETWEEN @DT1 AND @DT2
      AND   NOT EXISTS (SELECT 1 FROM dbo.HEAD_LST d
                        WHERE d.NUMBER = i.NUMBER
                          AND d.TAG = CASE i.TAG WHEN 13 THEN 2 ELSE 1 END)
      AND   NOT EXISTS (SELECT 1 FROM dbo.CC_AcceptedException ae
                        WHERE ae.RuleCode = 'CHK-23' AND ae.IsActive = 1
                          AND (ae.Anbar IS NULL) AND (ae.Code IS NULL));

    /* ─── CHK-20 : نرخ میانگین منفی ───
       پیدا شده روی کد ۳۴۶۱/انبار۱: فروش ۱۴۰۵/۰۲/۰۹ کاردکس را وقتی فقط
       ۰٫۴ واحد موجودی بود منفی کرد (۹۹٫۶-، همان مغایرتی که CHK-01 با
       DocDate=۱۴۰۵۰۲۰۹ گزارش می‌کند)؛ سطرِ اولِ انبارگردانیِ بعدی
       (سند ۲۰۰، ۱۴۰۵/۰۳/۱۰) همان مانده‌ی منفی را تصحیح کرد ولی با
       نرخ ۳,۶۷۰,۰۱۶- ثبت شد — یک «قیمت منفی»، بدون معنای اقتصادی،
       که از کجا آمده روشن نبود تا این مسیر دنبال شد.

       CHK-01 فقط خودِ مانده‌ی منفیِ ریشه را گزارش می‌کند؛ این‌جا
       پیامدِ نرخیِ آن را نشان می‌دهیم — نرخ منفی در دو منبع ممکن
       است ثبت شود: INVO_LST.AVRAGE/AVRAGE2 (سطرهای عادی کاردکس) یا
       ANBGRD_LST.MABL (سند انبارگردانی/شمارش فیزیکی). تأیید کاربر:
       فقط هشدار (Severity=1)، نه دروازه‌ی مسدودکننده — فعلاً فقط
       دیده شود، اصلاح دستی جداگانه‌ای در کار نیست. */
    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, Anbar, Code, DocNumber, DocTag, DocDate, Amount, Description)
    SELECT  @RunId, 'S00', 'CHK-20', 22, 1,
            CASE WHEN il.TAG = 5 THEN CAST(il.ANBARF AS INT) ELSE il.ANBAR END,
            TRY_CAST(il.CODE AS BIGINT), CAST(il.NUMBER AS BIGINT), il.TAG, hl.DATE_N,
            CASE WHEN il.TAG = 5 THEN il.AVRAGE2 ELSE il.AVRAGE END,
            CONCAT(N'نرخ میانگین منفی: کد ', il.CODE, N'/انبار ',
                   CASE WHEN il.TAG = 5 THEN il.ANBARF ELSE il.ANBAR END,
                   N' در سند شماره ', il.NUMBER, N' مورخ ', FORMAT(hl.DATE_N, '0000/00/00'),
                   N' نرخ ', FORMAT(CASE WHEN il.TAG = 5 THEN il.AVRAGE2 ELSE il.AVRAGE END, 'N0'),
                   N' ثبت شده — معمولاً پیامد یک کاردکس منفی (CHK-01) در تاریخی نزدیک همین سند است.')
    FROM    dbo.INVO_LST il
    JOIN    dbo.HEAD_LST hl ON hl.TAG = il.TAG AND hl.NUMBER = il.NUMBER
    WHERE   hl.DATE_N BETWEEN @DT1 AND @DT2
      AND   ((il.TAG IN (1, 7, 9, 24, 32, 33) AND il.AVRAGE < 0)
          OR (il.TAG = 5 AND il.ANBARF IS NOT NULL AND il.AVRAGE2 < 0))
      AND   NOT EXISTS (SELECT 1 FROM dbo.CC_AcceptedException ae
                        WHERE ae.RuleCode = 'CHK-20' AND ae.IsActive = 1
                          AND (ae.Anbar IS NULL OR ae.Anbar = CASE WHEN il.TAG = 5 THEN CAST(il.ANBARF AS INT) ELSE il.ANBAR END)
                          AND (ae.Code  IS NULL OR ae.Code  = TRY_CAST(il.CODE AS BIGINT)));

    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, Anbar, Code, DocNumber, DocDate, Amount, Description)
    SELECT  @RunId, 'S00', 'CHK-20', 22, 1,
            ah.GRD_ANBAR, TRY_CAST(al.CODE AS BIGINT), ah.GRD_NUM, ah.GRD_DATE, al.MABL,
            CONCAT(N'نرخ میانگین منفی: کد ', al.CODE, N'/انبار ', ah.GRD_ANBAR,
                   N' در سند انبارگردانی شماره ', ah.GRD_NUM, N' مورخ ', FORMAT(ah.GRD_DATE, '0000/00/00'),
                   N' نرخ ', FORMAT(al.MABL, 'N0'),
                   N' ثبت شده — معمولاً پیامد یک کاردکس منفی (CHK-01) در تاریخی نزدیک همین سند است.')
    FROM    dbo.ANBGRD_LST al
    JOIN    dbo.ANBGRD_HEAD ah ON ah.GRD_NUM = al.GRD_NUM
    WHERE   ah.N_S IS NOT NULL
      AND   ah.GRD_DATE BETWEEN @DT1 AND @DT2
      AND   al.MABL < 0
      AND   NOT EXISTS (SELECT 1 FROM dbo.CC_AcceptedException ae
                        WHERE ae.RuleCode = 'CHK-20' AND ae.IsActive = 1
                          AND (ae.Anbar IS NULL OR ae.Anbar = ah.GRD_ANBAR)
                          AND (ae.Code  IS NULL OR ae.Code  = TRY_CAST(al.CODE AS BIGINT)));

    ---- CHK-06 : حلقه در ساختار فرمول
    IF OBJECT_ID('tempdb..#E') IS NOT NULL DROP TABLE #E;
    SELECT DISTINCT CAST(h.CODE AS BIGINT) AS P, CAST(d.CODE AS BIGINT) AS C
    INTO   #E
    FROM   dbo.HEAD_MANF h
    JOIN   dbo.DTL_MANF  d ON d.FNUMB = h.FNUMB
    WHERE  h.GHEYMAT = @Month AND h.CODE IS NOT NULL AND d.CODE IS NOT NULL
      AND  CAST(h.CODE AS BIGINT) <> CAST(d.CODE AS BIGINT);
    CREATE CLUSTERED INDEX IX_E ON #E(P, C);

    ;WITH W AS (
        SELECT P AS Root, C, 1 AS L,
               CAST('/' + CAST(P AS VARCHAR(20)) + '/' AS VARCHAR(4000)) AS Pt
        FROM   #E
        UNION ALL
        SELECT w.Root, e.C, w.L + 1,
               CAST(w.Pt + CAST(e.P AS VARCHAR(20)) + '/' AS VARCHAR(4000))
        FROM   W w JOIN #E e ON e.P = w.C
        WHERE  w.L < 20
          AND  w.Pt NOT LIKE '%/' + CAST(e.C AS VARCHAR(20)) + '/%'
    )
    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, Code, Description)
    SELECT DISTINCT @RunId, 'S00', 'CHK-06', 5, 2, Root,
           N'حلقه در ساختار فرمول — محاسبه نرخ ممکن نيست'
    FROM   W WHERE C = Root
    OPTION (MAXRECURSION 0);

    DROP TABLE #E;

    ---- CHK-07 : مانده نامتوازن مواد در حساب کالای در جریان ساخت (آستانه نسبي)
    DECLARE @th FLOAT =
        ISNULL((SELECT Threshold FROM dbo.CC_CheckRule WHERE RuleCode='CHK-07'), 0.001);
    DECLARE @KolWip INT;
    EXEC dbo.CC_sp_WipKol @KolWip OUTPUT;

    -- DocNumber عمداً پر نمی‌شود: این قاعده مانده یک کالا را در کل بازه بررسی
    -- می‌کند، نه یک سند مشخص را؛ ستون HES_M (کد معین حسابداری) شمارهٔ برگهٔ
    -- تولید نیست و نمایشش به کاربر گمراه‌کننده بود.
    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, Code, Amount, Description)
    SELECT  @RunId, 'S00', 'CHK-07', 13,
            CASE WHEN SUM(d.BED) = 0 OR SUM(d.BES) = 0 THEN 2 ELSE 1 END,
            TRY_CAST(d.HES_T AS BIGINT),
            SUM(d.BED) - SUM(d.BES),
            CASE WHEN SUM(d.BED) = 0
                 THEN N'ماده با توليد خارج شده ولي با حواله وارد نشده'
                 WHEN SUM(d.BES) = 0
                 THEN N'ماده با حواله وارد شده ولي با توليد خارج نشده'
                 ELSE N'مانده نامتوازن مواد در حساب کالاي در جريان ساخت' END
    FROM    dbo.DEED_DTL d
    JOIN    dbo.DEED_HED hd ON hd.N_S = d.N_S
    WHERE   d.HES_K = @KolWip AND d.HES_T <> 99999999
      AND   hd.DATE_S BETWEEN @DT1 AND @DT2
    GROUP BY d.HES_M, d.HES_T
    HAVING  (SUM(d.BED) = 0 AND SUM(d.BES) <> 0)
         OR (SUM(d.BES) = 0 AND SUM(d.BED) <> 0)
         OR (ABS(SUM(d.BED) - SUM(d.BES))
             / NULLIF((SUM(d.BED) + SUM(d.BES)) / 2.0, 0) > @th);

    ---- CHK-09 : نرخ منتشرنشده نيمه‌ساخته
    --
    -- ⚠️ يک کالا مي‌تواند در همان ماه بيش از يک فرمول فعال داشته باشد
    -- (مثلاً روزهاي مختلف با ترکيب مواد متفاوت توليد شده باشد) — طبق تأييد
    -- صاحب پروژه، اين حالت طبيعي است، نه خطاي داده. نسخه‌ي قبلي اين چک هر
    -- (Code,FNUMB) را جدا با نرخ منتشرشده مقايسه مي‌کرد، در حالي‌که موتور
    -- نرخ (S11) فقط يک بهاي واحد به بالادست منتشر مي‌کند — نتيجه: فرمول‌هاي
    -- «غيرمنتخب» هميشه به‌عنوان مغايرت کاذب باقي مي‌ماندند، حتي بعد از
    -- بازسازي نرخ. حالا بهاي «خودِ» کالا ميانگين موزونِ بهاي همه‌ي
    -- فرمول‌هاي فعالش است، وزن‌دهي‌شده با مقدار واقعيِ توليدشده زيرِ هرکدام
    -- (از TAG=9 در همين بازه) — دقيقاً همان معياري که S11 هم استفاده مي‌کند.
    DECLARE @th9 FLOAT =
        ISNULL((SELECT Threshold FROM dbo.CC_CheckRule WHERE RuleCode='CHK-09'), 0.001);

    ;WITH FormulaCost AS (
        SELECT  hm.FNUMB, CAST(hm.CODE AS BIGINT) AS Code,
                SUM(ISNULL(d.MABLK,0)) + MAX(ISNULL(hm.IMBIBE_MANF,0))
                                       + MAX(ISNULL(hm.IMBIBE_SAR,0)) AS Baha,
                ISNULL(p.Qty, 0) AS Qty
        FROM    dbo.HEAD_MANF hm
        JOIN    dbo.DTL_MANF  d ON d.FNUMB = hm.FNUMB
        CROSS   APPLY (
                    SELECT SUM(pl.MEGHk) AS Qty
                    FROM   dbo.HEAD_LST h
                    JOIN   dbo.INVO_LST pl ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
                    WHERE  h.TAG = 9 AND h.DATE_N BETWEEN @DT1 AND @DT2
                      AND  TRY_CAST(pl.N_KOL AS INT) = hm.FNUMB
                ) p
        WHERE   hm.GHEYMAT = @Month
        GROUP BY hm.FNUMB, CAST(hm.CODE AS BIGINT), p.Qty
    ),
    -- ⚠️ اصلاح (کشف‌شده روی کدهای ۲۷۳۵/۲۸۸۹ و ۲۲ کد نیمه‌ساخته‌ی دیگر):
    -- برای کالای نیمه‌ساخته‌ای که هم فرمول دارد هم همین ماه به‌عنوان
    -- ماده‌ی اولیه‌ی کالای دیگری از انبار حواله خورده (TAG=10)، S11
    -- عمداً میانگینِ واقعیِ انبار را جایگزینِ جمعِ فرمول می‌کند (نگاه کنید
    -- CC_sp_S11_PropagateRates, بخشِ «نرخ مواد خریدنی» — تأیید کاربر،
    -- دقیقاً همان چیزی که مغایرت حساب ۷۷۱ را رفع کرد). این چک قبلاً این
    -- override را نمی‌دانست، پس «بهای خودِ کالا» را همیشه از جمعِ فرمول
    -- حساب می‌کرد — درحالی‌که S11 مقدارِ دیگری (میانگینِ انبار) را منتشر
    -- کرده بود؛ نتیجه یک مغایرتِ کاذبِ دائمی بود که هیچ تعداد اجرای S11
    -- رفعش نمی‌کرد، چون خودِ معیارِ مقایسه اشتباه بود، نه همگرایی.
    KalasAvg AS (
        SELECT  CAST(k.CODE AS BIGINT) AS Code,
                SUM(k.MABL_K) / NULLIF(SUM(k.MEGHk), 0) AS Nerkh
        FROM    dbo.KALAS k
        WHERE   k.TAG = 10 AND k.MM = @Month AND k.MEGHk <> 0
        GROUP BY CAST(k.CODE AS BIGINT)
    ),
    Khod AS (
        -- اگر هيچ‌کدام از فرمول‌هاي اين کالا در بازه توليد واقعي نداشتند
        -- (تعريف شده ولي هنوز مصرف نشده)، ميانگين ساده جايگزين وزن مي‌شود.
        SELECT  f.Code,
                COALESCE(ka.Nerkh,
                         CASE WHEN SUM(f.Qty) > 0 THEN SUM(f.Baha * f.Qty) / SUM(f.Qty)
                              ELSE AVG(f.Baha) END) AS Baha
        FROM    FormulaCost f
        LEFT    JOIN KalasAvg ka ON ka.Code = f.Code
        GROUP BY f.Code, ka.Nerkh
    ),
    DarValed AS (
        SELECT CAST(d.CODE AS BIGINT) AS Code,
               AVG(d.SMABL) AS Nerkh, COUNT(DISTINCT d.FNUMB) AS Valedha
        FROM   dbo.DTL_MANF d
        JOIN   dbo.HEAD_MANF hm ON hm.FNUMB = d.FNUMB AND hm.GHEYMAT = @Month
        GROUP BY CAST(d.CODE AS BIGINT)
    )
    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, Code, Amount, Description)
    SELECT  @RunId, 'S00', 'CHK-09', 14, 2, k.Code, k.Baha - v.Nerkh,
            CONCAT(N'نرخ منتشر نشده — بهاي فرمول ', CAST(ROUND(k.Baha,0) AS BIGINT),
                   N' ولي نرخ در ', v.Valedha, N' فرمول بالادست ',
                   CAST(ROUND(v.Nerkh,0) AS BIGINT))
    FROM    Khod k
    JOIN    DarValed v ON v.Code = k.Code
    WHERE   ABS(k.Baha - v.Nerkh) / NULLIF(k.Baha, 0) > @th9;

    ---- خلاصه
    SELECT  e.RuleCode AS قاعده, r.RuleName AS عنوان,
            CASE e.Severity WHEN 2 THEN N'مسدودکننده' ELSE N'هشدار' END AS شدت,
            COUNT(*) AS تعداد
    FROM    dbo.CC_Exception e
    LEFT    JOIN dbo.CC_CheckRule r ON r.RuleCode = e.RuleCode
    WHERE   e.StepCode = 'S00' AND ISNULL(e.RunId,-1) = ISNULL(@RunId,-1)
    GROUP BY e.RuleCode, r.RuleName, e.Severity
    ORDER BY e.Severity DESC, e.RuleCode;
END
GO


/* ═══════════════ S03 — حذف اسناد حسابداری خالی ═══════════════ */

CREATE OR ALTER PROCEDURE dbo.CC_sp_S03_DeleteEmptyDeeds
    @RunId INT,
    @DT1   BIGINT,
    @DT2   BIGINT,
    @WhatIf BIT = 1                  -- ۱ = فقط گزارش، بدون حذف
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    IF OBJECT_ID('tempdb..#Empty') IS NOT NULL DROP TABLE #Empty;

    -- «خالی» یعنی نه فقط بدون ردیف DEED_DTL، بلکه هیچ جدول دیگری هم به آن
    -- ارجاع ندهد. طبق sys.foreign_keys، هشت جدول به DEED_HED.N_S کلید
    -- خارجی دارند (DEED_DTL, HEAD_LST, ANBGRD_HEAD, CHKREC_H, CHREC_HP,
    -- WORKHEAD, MO_DTL, PGET_HED, HEAD_LST_TMP_WPF). سندی که هنوز از
    -- کاردکس انبار یا هرکدام دیگر ارجاع می‌شود واقعاً خالی نیست، حتی اگر
    -- DEED_DTL نداشته باشد — نباید حذفش کرد، و مطلقاً نباید ارجاع آن
    -- جدول‌ها را NULL کرد تا حذف زور بشود؛ آن ارجاع همان چیزی است که
    -- ردگیری سند حسابداری را از رکورد انبار ممکن می‌کند.
    SELECT h.N_S, h.DATE_S
    INTO   #Empty
    FROM   dbo.DEED_HED h
    WHERE  h.DATE_S BETWEEN @DT1 AND @DT2
      AND  NOT EXISTS (SELECT 1 FROM dbo.DEED_DTL    d WHERE d.N_S = h.N_S)
      AND  NOT EXISTS (SELECT 1 FROM dbo.HEAD_LST    x WHERE x.N_S = h.N_S)
      AND  NOT EXISTS (SELECT 1 FROM dbo.ANBGRD_HEAD x WHERE x.N_S = h.N_S)
      AND  NOT EXISTS (SELECT 1 FROM dbo.CHKREC_H    x WHERE x.N_S = h.N_S)
      AND  NOT EXISTS (SELECT 1 FROM dbo.CHREC_HP    x WHERE x.N_S = h.N_S)
      AND  NOT EXISTS (SELECT 1 FROM dbo.WORKHEAD    x WHERE x.N_S = h.N_S)
      AND  NOT EXISTS (SELECT 1 FROM dbo.MO_DTL      x WHERE x.N_S = h.N_S)
      AND  NOT EXISTS (SELECT 1 FROM dbo.PGET_HED    x WHERE x.N_S = h.N_S);

    -- HEAD_LST_TMP_WPF ممکن است روی همهٔ نصب‌ها نباشد؛ اگر هست همان قاعده.
    IF OBJECT_ID('dbo.HEAD_LST_TMP_WPF', 'U') IS NOT NULL
        DELETE e FROM #Empty e
        WHERE EXISTS (SELECT 1 FROM dbo.HEAD_LST_TMP_WPF t WHERE t.N_S = e.N_S);

    DECLARE @n INT = (SELECT COUNT(*) FROM #Empty);

    IF @WhatIf = 1
    BEGIN
        SELECT N_S AS شماره_سند, DATE_S AS تاريخ FROM #Empty ORDER BY DATE_S, N_S;
        SELECT @n AS تعداد_سند_قابل_حذف, N'حالت گزارش — چيزي حذف نشد' AS وضعيت;
        RETURN;
    END

    BEGIN TRAN;

    DELETE h FROM dbo.DEED_HED h JOIN #Empty e ON e.N_S = h.N_S;

    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message, ContextJson)
    VALUES (@RunId, 'S03', 1, CONCAT(N'حذف اسناد خالي: ', @n, N' سند'),
            (SELECT N_S, DATE_S FROM #Empty FOR JSON PATH));

    COMMIT;

    -- ستون انگلیسی برای مصرف برنامه‌ای (CoreSteps.cs / S03_DeleteEmptyDeeds).
    -- Dapper روی نام‌مستعار فارسی نگاشت نمی‌کند و بی‌صدا صفر برمی‌گرداند؛
    -- شرح فارسی در CC_RunLog بالا ثبت شده است.
    SELECT @n AS Value;
END
GO


/* ═══════════════ S04 — مرتب‌سازی اسناد ═══════════════ */

CREATE OR ALTER PROCEDURE dbo.CC_sp_S04_SortDeeds
    @RunId     INT,
    @DT1       BIGINT,
    @DT2       BIGINT,
    @WholeYear BIT = 0,
    @WhatIf    BIT = 1
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    IF OBJECT_ID('tempdb..#Map') IS NOT NULL DROP TABLE #Map;

    DECLARE @seed FLOAT =
        CASE WHEN @WholeYear = 1 THEN 0
             ELSE ISNULL((SELECT MAX(N_S) FROM dbo.DEED_HED WHERE DATE_S < @DT1), 0) END;

    -- کل جدول را می‌آوریم (نه فقط بازهٔ ماه) چون برای جلوگیری از تلاقی با
    -- اسناد ماه‌های بعدی باید بدانیم شمارهٔ فعلی‌شان چیست؛ اسناد بیرون بازه
    -- در ستون NewNS همان شمارهٔ فعلی خودشان را می‌گیرند (دست‌نخورده).
    SELECT  base,
            DATE_S,
            N_S AS OldNS,
            CASE WHEN @WholeYear = 1 OR DATE_S BETWEEN @DT1 AND @DT2
                 THEN @seed + ROW_NUMBER() OVER (
                          PARTITION BY CASE WHEN @WholeYear = 1
                                             OR DATE_S BETWEEN @DT1 AND @DT2
                                        THEN 1 ELSE 0 END
                          ORDER BY DATE_S ASC, N_S ASC)
                 ELSE N_S END AS NewNS
    INTO    #Map
    FROM    dbo.DEED_HED;

    -- اگر بازهٔ شمارهٔ جدید ماه جاری با شمارهٔ فعلی اولین سند ماه‌های بعدی
    -- تلاقی کند، همهٔ اسناد بعد از @DT2 را به یک اندازه جلو می‌بریم؛ چون
    -- همه با هم جابه‌جا می‌شوند، ترتیب و فاصلهٔ نسبی‌شان دست‌نخورده می‌ماند
    -- و تلاقی تازه‌ای ایجاد نمی‌شود.
    IF @WholeYear = 0
    BEGIN
        DECLARE @maxNewInMonth FLOAT =
            ISNULL((SELECT MAX(NewNS) FROM #Map WHERE DATE_S BETWEEN @DT1 AND @DT2), @seed);
        DECLARE @minAfterMonth FLOAT =
            ISNULL((SELECT MIN(OldNS) FROM #Map WHERE DATE_S > @DT2), 0);

        IF @minAfterMonth > 0 AND @maxNewInMonth >= @minAfterMonth
        BEGIN
            DECLARE @shift FLOAT = (@maxNewInMonth - @minAfterMonth) + 1;
            UPDATE #Map SET NewNS = OldNS + @shift WHERE DATE_S > @DT2;
        END
    END

    CREATE UNIQUE CLUSTERED INDEX IX_Map ON #Map(base);

    DECLARE @total INT   = (SELECT COUNT(*) FROM #Map);
    DECLARE @changed INT = (SELECT COUNT(*) FROM #Map WHERE OldNS <> NewNS);

    IF @WhatIf = 1
    BEGIN
        SELECT TOP 100 base, OldNS AS شماره_فعلي, NewNS AS شماره_جديد
        FROM   #Map WHERE OldNS <> NewNS ORDER BY NewNS;
        SELECT @total AS کل_اسناد, @changed AS تعداد_تغيير,
               N'حالت گزارش — چيزي تغيير نکرد' AS وضعيت;
        RETURN;
    END

    BEGIN TRAN;

    -- تريگرهاي Audit را فقط براي همين نشست کنار مي‌گذاريم
    EXEC sp_set_session_context @key = N'cc_bulk', @value = 1;

    -- ۹ جدول فرزند با ON UPDATE CASCADE خودکار به‌روز مي‌شوند.
    -- دو مرحله‌اي: چون شمارهٔ جدید یک سند می‌تواند برابر شمارهٔ فعلیِ سند
    -- دیگری باشد که هنوز عوض نشده (Shift یا جابه‌جایی داخل ماه)، یک
    -- UPDATE مستقیم وسط کار به PRIMARY KEY تکراری می‌خورد. اول همه را به
    -- یک بازهٔ منفیِ ناهم‌پوشان می‌بریم، بعد به مقدار نهایی.
    UPDATE  h
       SET  h.N_S = -1000000.0 - m.NewNS
    FROM    dbo.DEED_HED h
    JOIN    #Map m ON m.base = h.base
    WHERE   h.N_S <> m.NewNS;

    UPDATE  h
       SET  h.N_S = m.NewNS
    FROM    dbo.DEED_HED h
    JOIN    #Map m ON m.base = h.base
    WHERE   h.N_S < 0;

    EXEC sp_set_session_context @key = N'cc_bulk', @value = 0;

    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message, ContextJson)
    VALUES (@RunId, 'S04', 1, N'بازشماره‌گذاري اسناد انجام شد',
            (SELECT @total AS total, @changed AS changed FOR JSON PATH));

    COMMIT;

    -- ستون انگلیسی برای مصرف برنامه‌ای (CoreSteps.cs / S04_SortDeeds).
    -- Value = تعداد اسناد بازشماره‌شده؛ شرح فارسی در CC_RunLog بالا ثبت شد.
    SELECT @changed AS Value, @total AS Total;
END
GO


PRINT N'رويه‌هاي فاز ۱ ايجاد شدند.';

SELECT  name AS رويه, create_date AS تاريخ_ايجاد, modify_date AS آخرين_تغيير
FROM    sys.procedures
WHERE   name LIKE 'CC[_]sp[_]%'
ORDER BY name;
GO
";
            TryExecuteCostCloseBatch(db, phase1Procs,
                "CC_sp_RunCreate، CC_sp_StepStart/Finish، CC_sp_Snapshot، S00/S03/S04",
                "اسکریپت 12-procedures-phase1.sql را اجرا کنید.");

            // --- 13-chk04-and-autofix.sql ---
            string chk04AutoFix = @"
/* ═══════════════════════════════════════════════════════════════════
   دو تغییر بر اساس درخواست کاربر

   ۱) CHK-04 حالا شماره برگه‌های تولید را هم می‌دهد، نه فقط کد کالا
   ۲) رویه اصلاح خودکار: فرمول همان ماه را به برگه‌ها نسبت می‌دهد

   قابل اجرای مکرر.

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر
   نصب فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

/* ستون جدید برای نگهداری فهرست برگه‌ها و امکان اصلاح خودکار */
IF COL_LENGTH('dbo.CC_Exception','RefList') IS NULL
    ALTER TABLE dbo.CC_Exception ADD RefList NVARCHAR(2000) NULL;
GO
IF COL_LENGTH('dbo.CC_Exception','CanAutoFix') IS NULL
    ALTER TABLE dbo.CC_Exception ADD CanAutoFix BIT NOT NULL DEFAULT 0;
GO
IF COL_LENGTH('dbo.CC_CheckRule','FixProcName') IS NULL
    ALTER TABLE dbo.CC_CheckRule ADD FixProcName SYSNAME NULL;
GO
IF COL_LENGTH('dbo.CC_CheckRule','FixButtonText') IS NULL
    ALTER TABLE dbo.CC_CheckRule ADD FixButtonText NVARCHAR(60) NULL;
GO

UPDATE dbo.CC_CheckRule
   SET FixProcName   = 'CC_sp_Fix_MissingFormula',
       FixButtonText = N'اصلاح خودکار برگه'
 WHERE RuleCode = 'CHK-04';
GO


/* ═══════════════════════════════════════════════════════════════════
   CHK-04 — نسخه‌ای که شماره برگه می‌دهد

   یک سطر به ازای هر کالا، با فهرست برگه‌های متأثر.
   ═══════════════════════════════════════════════════════════════════ */
CREATE OR ALTER PROCEDURE dbo.CC_sp_Chk04_MissingFormula
    @Month TINYINT,
    @DT1   BIGINT,
    @DT2   BIGINT,
    @RunId INT = NULL
AS
BEGIN
    SET NOCOUNT ON;

    DELETE dbo.CC_Exception
    WHERE  RuleCode = 'CHK-04' AND ISNULL(RunId,-1) = ISNULL(@RunId,-1);

    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, Code, DocTag,
         DocNumber, DocDate, Amount, RefList, CanAutoFix, Description)
    SELECT  @RunId, 'S00', 'CHK-04', 12, 2,
            CAST(pl.CODE AS BIGINT),
            9,
            MIN(h.NUMBER),                       -- اولين برگه
            MIN(h.DATE_N),
            SUM(pl.MEGHK),                       -- جمع مقدار توليد متأثر
            -- WITHIN GROUP نیازمند compatibility >= 110 است؛ همان فهرست
            -- مرتب و با حفظ تکرارها را برای دیتابیس‌های قدیمی نیز می‌سازیم.
            STUFF((SELECT ', ' + CAST(h2.NUMBER AS VARCHAR(12))
                FROM dbo.HEAD_LST h2
                JOIN dbo.INVO_LST pl2 ON pl2.NUMBER = h2.NUMBER AND pl2.TAG = 9
                WHERE h2.TAG = 9 AND h2.DATE_N BETWEEN @DT1 AND @DT2
                  AND CAST(pl2.CODE AS BIGINT) = CAST(pl.CODE AS BIGINT)
                  AND NOT EXISTS (SELECT 1 FROM dbo.HEAD_MANF hm2
                      WHERE hm2.FNUMB = TRY_CAST(pl2.N_KOL AS INT) AND hm2.GHEYMAT = @Month)
                ORDER BY h2.NUMBER
                FOR XML PATH(''), TYPE).value('.', 'varchar(max)'), 1, 2, ''),
            -- اصلاح خودکار فقط وقتي ممکن است که فرمول ماه واقعاً وجود داشته باشد
            CASE WHEN EXISTS (SELECT 1 FROM dbo.HEAD_MANF hm
                              WHERE CAST(hm.CODE AS BIGINT) = CAST(pl.CODE AS BIGINT)
                                AND hm.GHEYMAT = @Month)
                 THEN 1 ELSE 0 END,
            CONCAT(N'کالا در ', COUNT(DISTINCT h.NUMBER),
                   N' برگه توليد شده ولي فرمول ماه ', @Month, N' به آن نسبت داده نشده')
    FROM    dbo.HEAD_LST h
    JOIN    dbo.INVO_LST pl ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
    WHERE   h.TAG = 9 AND h.DATE_N BETWEEN @DT1 AND @DT2
      AND   NOT EXISTS (
                SELECT 1 FROM dbo.HEAD_MANF hm
                WHERE hm.FNUMB = TRY_CAST(pl.N_KOL AS INT)
                  AND hm.GHEYMAT = @Month)
    GROUP BY CAST(pl.CODE AS BIGINT);

    SELECT  e.Code       AS کد_کالا,
            s.NAME       AS نام_کالا,
            e.Amount     AS جمع_مقدار_توليد,
            e.RefList    AS برگه_ها,
            CASE e.CanAutoFix WHEN 1 THEN N'بله' ELSE N'خير — فرمول ماه وجود ندارد' END
                         AS اصلاح_خودکار
    FROM    dbo.CC_Exception e
    LEFT    JOIN dbo.STUF_DEF s ON CAST(s.CODE AS BIGINT) = e.Code
    WHERE   e.RuleCode = 'CHK-04' AND ISNULL(e.RunId,-1) = ISNULL(@RunId,-1)
    ORDER BY e.Amount DESC;
END
GO


/* ═══════════════════════════════════════════════════════════════════
   اصلاح خودکار — دکمه‌ای که کاربر می‌زند

   فرمول همان ماه را پیدا و به برگه‌های تولید نسبت می‌دهد.
   @ExceptionId داده شود  → فقط همان یک کالا
   @ExceptionId خالی      → همه کالاهای قابل اصلاح

   @WhatIf = 1 پیش‌فرض است: فقط نشان می‌دهد چه چیزی تغییر خواهد کرد.
   ═══════════════════════════════════════════════════════════════════ */
CREATE OR ALTER PROCEDURE dbo.CC_sp_Fix_MissingFormula
    @Month       TINYINT,
    @DT1         BIGINT,
    @DT2         BIGINT,
    @RunId       INT           = NULL,
    @ExceptionId BIGINT        = NULL,
    @UserName    NVARCHAR(50)  = N'system',
    @WhatIf      BIT           = 1
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    ---- کالاهاي هدف
    IF OBJECT_ID('tempdb..#Target') IS NOT NULL DROP TABLE #Target;
    CREATE TABLE #Target (Code BIGINT PRIMARY KEY);

    INSERT #Target(Code)
    SELECT DISTINCT e.Code
    FROM   dbo.CC_Exception e
    WHERE  e.RuleCode = 'CHK-04'
      AND  e.IsResolved = 0
      AND  e.CanAutoFix = 1
      AND  ISNULL(e.RunId,-1) = ISNULL(@RunId,-1)
      AND  (@ExceptionId IS NULL OR e.ExceptionId = @ExceptionId);

    ---- نگاشت کالا به فرمول ماه
    ---- اگر يک کالا چند فرمول در همان ماه داشته باشد، تازه‌ترين انتخاب مي‌شود
    IF OBJECT_ID('tempdb..#Map') IS NOT NULL DROP TABLE #Map;

    SELECT  t.Code,
            f.FNUMB,
            f.Chand
    INTO    #Map
    FROM    #Target t
    CROSS   APPLY (
                SELECT TOP 1
                       hm.FNUMB,
                       COUNT(*) OVER () AS Chand
                FROM   dbo.HEAD_MANF hm
                WHERE  CAST(hm.CODE AS BIGINT) = t.Code
                  AND  hm.GHEYMAT = @Month
                ORDER BY hm.DATE_ACTIV DESC, hm.FNUMB DESC
            ) f;

    ---- سطرهايي که تغيير خواهند کرد
    IF OBJECT_ID('tempdb..#Rows') IS NOT NULL DROP TABLE #Rows;

    -- کليد تطبيق id است نه (NUMBER, RADIF): ستون RADIF در INVO_LST
    -- nullable است و روي داده‌ي واقعي مي‌تواند خالي باشد؛ آن‌وقت شرط
    -- «r.Radif = pl.RADIF» در UPDATE هرگز برقرار نمي‌شود (NULL = NULL
    -- در SQL نادرست است) و اصلاح خودکار بي‌صدا هيچ سطري را عوض
    -- نمي‌کند، درحالي‌که تعداد را گزارش مي‌دهد و استثنا را هم مي‌بندد.
    -- id کليد اصلي جدول است و اين حالت را کاملاً حذف مي‌کند.
    SELECT  pl.id               AS InvoId,
            h.NUMBER            AS ProdNo,
            h.DATE_N            AS ProdDate,
            pl.RADIF            AS Radif,
            CAST(pl.CODE AS BIGINT) AS Code,
            pl.N_KOL            AS OldFnumb,
            m.FNUMB             AS NewFnumb,
            pl.MEGHK            AS Meghdar,
            m.Chand             AS ChandFormul
    INTO    #Rows
    FROM    dbo.HEAD_LST h
    JOIN    dbo.INVO_LST pl ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
    JOIN    #Map m ON m.Code = CAST(pl.CODE AS BIGINT)
    WHERE   h.TAG = 9 AND h.DATE_N BETWEEN @DT1 AND @DT2
      AND   NOT EXISTS (SELECT 1 FROM dbo.HEAD_MANF hm
                        WHERE hm.FNUMB = TRY_CAST(pl.N_KOL AS INT)
                          AND hm.GHEYMAT = @Month);

    ---- هشدار: کالايي که در ماه بيش از يک فرمول دارد نياز به انتخاب کاربر دارد
    IF EXISTS (SELECT 1 FROM #Rows WHERE ChandFormul > 1)
        SELECT DISTINCT
               r.Code AS کد_کالا, s.NAME AS نام_کالا, r.ChandFormul AS تعداد_فرمول_ماه,
               N'اين کالا در اين ماه بيش از يک فرمول دارد؛ تازه‌ترين انتخاب شد' AS هشدار
        FROM   #Rows r LEFT JOIN dbo.STUF_DEF s ON CAST(s.CODE AS BIGINT) = r.Code
        WHERE  r.ChandFormul > 1;

    DECLARE @n INT = (SELECT COUNT(*) FROM #Rows);

    IF @WhatIf = 1
    BEGIN
        SELECT  ProdNo    AS شماره_برگه,
                ProdDate  AS تاريخ,
                Code      AS کد_کالا,
                OldFnumb  AS فرمول_فعلي,
                NewFnumb  AS فرمول_جديد,
                Meghdar   AS مقدار
        FROM    #Rows
        ORDER BY ProdDate, ProdNo;

        SELECT @n AS تعداد_سطر_قابل_اصلاح, N'حالت گزارش — چيزي تغيير نکرد' AS وضعيت;
        RETURN;
    END

    BEGIN TRAN;

    -- کدهايي که واقعاً عوض شدند را نگه مي‌داريم تا فقط استثناي همان‌ها
    -- بسته شود. اگر UPDATE به هر دليلي سطري را نگيرد، نبايد استثنا را
    -- «رفع‌شده» علامت بزنيم و عدد قابل‌اصلاح را به‌عنوان عدد اصلاح‌شده
    -- گزارش کنيم — کاربر بايد ببيند که کاري انجام نشده.
    DECLARE @Applied TABLE (Code BIGINT);

    UPDATE  pl
       SET  pl.N_KOL = r.NewFnumb
    OUTPUT  CAST(inserted.CODE AS BIGINT) INTO @Applied(Code)
    FROM    dbo.INVO_LST pl
    JOIN    #Rows r ON r.InvoId = pl.id
    WHERE   pl.TAG = 9;

    DECLARE @appliedRows INT = @@ROWCOUNT;

    ---- ثبت در سابقه
    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message, ContextJson)
    SELECT  @RunId, 'S00', CASE WHEN @appliedRows = 0 AND @n > 0 THEN 2 ELSE 1 END,
            CASE WHEN @appliedRows = 0 AND @n > 0
                 THEN CONCAT(N'اصلاح خودکار هيچ سطري را عوض نکرد (', @n,
                             N' سطر نامزد بود) — توسط ', @UserName)
                 ELSE CONCAT(N'اصلاح خودکار فرمول برگه‌هاي توليد: ', @appliedRows,
                             N' سطر توسط ', @UserName) END,
            (SELECT ProdNo, Code, OldFnumb, NewFnumb FROM #Rows FOR JSON PATH);

    ---- استثناها بسته مي‌شوند — فقط براي کدهايي که واقعاً اصلاح شدند
    UPDATE  e
       SET  e.IsResolved     = 1,
            e.ResolvedBy     = @UserName,
            e.ResolvedAtUtc  = SYSUTCDATETIME(),
            e.ResolutionNote = N'اصلاح خودکار — فرمول ماه به برگه‌ها نسبت داده شد'
    FROM    dbo.CC_Exception e
    WHERE   e.RuleCode = 'CHK-04'
      AND   ISNULL(e.RunId,-1) = ISNULL(@RunId,-1)
      AND   EXISTS (SELECT 1 FROM @Applied a WHERE a.Code = e.Code);

    ---- خروج مواد بايد بازسازي شود، چون فرمول برگه عوض شد
    IF @RunId IS NOT NULL AND @appliedRows > 0
        UPDATE dbo.CC_Run SET FormulasDirty = 1 WHERE RunId = @RunId;

    COMMIT;

    SELECT @appliedRows AS تعداد_سطر_اصلاح_شده, @n AS تعداد_سطر_نامزد;
END
GO


/* ═══════════════════════════════════════════════════════════════════
   CHK-15 — اصلاح فرمول با مقدار منفی

   @ExceptionId الزامی است: هر سطر فرمول منفی جدا اصلاح می‌شود، نه گروهی،
   چون هر سطر می‌تواند تصمیم متفاوتی بخواهد (صفر یا حذف). شناسه سطر
   (DTL_MANF.id) در CC_Exception.DocNumber ذخیره شده — نگاه کنید به
   CC_sp_S00_Preflight بخش CHK-15.

   @Action = 'zero'   → مقدار (MEGH/MEGHk/MABLK/SMABL) صفر می‌شود، سطر می‌ماند
   @Action = 'delete' → کل سطر فرمول حذف می‌شود

   @WhatIf = 1 پیش‌فرض است: فقط نشان می‌دهد چه چیزی تغییر خواهد کرد.
   ═══════════════════════════════════════════════════════════════════ */
CREATE OR ALTER PROCEDURE dbo.CC_sp_Fix_NegativeFormulaQty
    @ExceptionId BIGINT,
    @Action      VARCHAR(10),
    @RunId       INT           = NULL,
    @UserName    NVARCHAR(50)  = N'system',
    @WhatIf      BIT           = 1
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    IF @Action NOT IN ('zero', 'delete')
    BEGIN
        RAISERROR(N'مقدار @Action باید zero یا delete باشد.', 16, 1);
        RETURN;
    END

    DECLARE @DtlId BIGINT, @Code BIGINT;

    SELECT  @DtlId = e.DocNumber, @Code = e.Code
    FROM    dbo.CC_Exception e
    WHERE   e.ExceptionId = @ExceptionId AND e.RuleCode = 'CHK-15';

    IF @DtlId IS NULL
    BEGIN
        RAISERROR(N'این استثنا یافت نشد یا مربوط به CHK-15 نیست.', 16, 1);
        RETURN;
    END

    IF NOT EXISTS (SELECT 1 FROM dbo.DTL_MANF WHERE id = @DtlId)
    BEGIN
        -- سطر قبلاً حذف يا اصلاح شده — فقط استثنا را ببند
        IF @WhatIf = 0
            UPDATE dbo.CC_Exception
               SET IsResolved = 1, ResolvedBy = @UserName, ResolvedAtUtc = SYSUTCDATETIME(),
                   ResolutionNote = N'سطر فرمول از قبل اصلاح شده بود'
             WHERE ExceptionId = @ExceptionId;

        SELECT 0 AS تغيير_يافت, N'سطر فرمول از قبل اصلاح يا حذف شده بود' AS وضعيت;
        RETURN;
    END

    IF @WhatIf = 1
    BEGIN
        SELECT  d.id AS شناسه_سطر, h.FNUMB AS شماره_فرمول, d.CODE AS کد_ماده,
                d.MEGH AS مقدار_فعلي, d.MEGHk AS مقدار_کوچک_فعلي,
                CASE @Action WHEN 'zero' THEN N'مقدار صفر مي‌شود'
                             ELSE N'کل سطر فرمول حذف مي‌شود' END AS عمليات
        FROM    dbo.DTL_MANF d
        JOIN    dbo.HEAD_MANF h ON h.FNUMB = d.FNUMB
        WHERE   d.id = @DtlId;
        RETURN;
    END

    BEGIN TRAN;

    DECLARE @Fnumb INT;
    SELECT @Fnumb = FNUMB FROM dbo.DTL_MANF WHERE id = @DtlId;

    IF @Action = 'zero'
        UPDATE dbo.DTL_MANF
           SET MEGH = 0, MEGHk = 0, MABLK = 0, SMABL = 0
         WHERE id = @DtlId;
    ELSE
        DELETE dbo.DTL_MANF WHERE id = @DtlId;

    UPDATE dbo.CC_Exception
       SET IsResolved = 1, ResolvedBy = @UserName, ResolvedAtUtc = SYSUTCDATETIME(),
           ResolutionNote = CASE @Action WHEN 'zero' THEN N'مقدار سطر فرمول صفر شد'
                                          ELSE N'سطر فرمول حذف شد' END
     WHERE ExceptionId = @ExceptionId;

    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message)
    VALUES (@RunId, 'S00', 1,
            CONCAT(N'اصلاح فرمول با مقدار منفي — فرمول ', @Fnumb, N', کالا ', @Code,
                   CASE @Action WHEN 'zero' THEN N' — مقدار صفر شد' ELSE N' — سطر حذف شد' END,
                   N' توسط ', @UserName));

    IF @RunId IS NOT NULL
        UPDATE dbo.CC_Run SET FormulasDirty = 1 WHERE RunId = @RunId;

    COMMIT;

    SELECT 1 AS تغيير_يافت, N'انجام شد' AS وضعيت;
END
GO


PRINT N'CHK-04 و اصلاح خودکار آماده شد.';

/* نمونه:
   EXEC dbo.CC_sp_Chk04_MissingFormula  @Month=5, @DT1=14050501, @DT2=14050531;
   EXEC dbo.CC_sp_Fix_MissingFormula    @Month=5, @DT1=14050501, @DT2=14050531, @WhatIf=1;
   EXEC dbo.CC_sp_Fix_MissingFormula    @Month=5, @DT1=14050501, @DT2=14050531, @WhatIf=0,
                                        @UserName=N'مدير مالي';
*/
GO
";
            TryExecuteCostCloseBatch(db, chk04AutoFix,
                "CC_sp_Chk04_MissingFormula و CC_sp_Fix_MissingFormula",
                "اسکریپت 13-chk04-and-autofix.sql را اجرا کنید (به CC_Exception و CC_CheckRule نیاز دارد).");

            // --- 36-tagcod-tartib-seed.sql ---
            // پيش از دروازه، چون CHK-01/CHK-02 همين ستون را مي‌خوانند.
            string tagcodTartib = @"
/* ═══════════════════════════════════════════════════════════════════
   TAGCOD.tartib — پرکردن خودکار وقتی خالی است

   ── چرا لازم شد ──
   tartib ترتیبِ پردازشِ انواع برگه در یک روز را می‌دهد و پایه‌ی
   محاسبه‌ی موجودی تجمعی در CHK-01 (کاردکس منفی) و رتبه‌بندی نرخ در
   CHK-02 است. ولی داده‌ی پایه‌ی هر شرکت است و هیچ‌جا ساخته نمی‌شد.

   روی شرکتِ «پودر مروارید» (newpoodr1405) این ستون برای همه‌ی انواع
   برگه NULL بود. نتیجه‌اش کاردکس منفیِ کاذب شد: کد ۹۵۶ (شیر اسکیم)،
   انبار ۷، ۱۴۰۵/۰۱/۰۱ — حواله خروج شماره ۱ قبل از انتقالی-ورود شماره ۲
   پردازش می‌شد و مانده را ۳۱٬۶۲۵− نشان می‌داد، در حالی که کارت کالای
   واقعی همان روز صفر است.

   ── مقادیر از کجا آمده‌اند ──
   عیناً از یک پایگاه سالم که این ستون در آن پر است. اعتبارش را خودِ
   داده تأیید می‌کند: ترتیبِ این اعداد دقیقاً همان ترتیبِ الفباییِ
   BARGAH *با فاصله‌های ابتدایی* است — یعنی همان مکانیزمی که سیستم
   قدیمی برای ترتیب استفاده می‌کند و گزارش‌های مرجع dbo.KA_KH و
   dbo.MOGHA_ANBAR بر پایه‌ی آن کار می‌کنند. پس این دو منبع مستقل یک
   جواب می‌دهند، و آنچه اینجا نوشته می‌شود همان چیزی است که کارت کالای
   واقعی نشان می‌دهد.

   ── محافظه‌کاری ──
   فقط ردیف‌هایی که tartib آنها NULL است پر می‌شوند. اگر شرکتی این ستون
   را خودش (حتی متفاوت) تنظیم کرده باشد، دست نمی‌خورد — ترتیبِ برگه‌ها
   تصمیمِ آن شرکت است، نه تصمیمِ ما.

   ── بدون هشدار ──
   طبق تصمیم صاحب پروژه، این وضعیت استثنا تولید نمی‌کند؛ فقط درست
   می‌شود. کاربر قرار نیست بابت داده‌ای که اصلاً به او تحویل داده نشده
   پیام بگیرد.

   ── وقتی خودِ ستون نیست ──
   روی Arman1405 جدولِ TAGCOD اصلاً ستونِ tartib نداشت. آن‌وقت همین
   اسکریپت هم با «Invalid column name 'tartib'» می‌شکست — شرطِ
   COL_LENGTH جلوی خطای کامپایلِ دسته را نمی‌گیرد — و رویه‌های CC_
   بعدی هم که t.tartib را می‌خوانند ساخته نمی‌شدند. پس ستون در دسته‌ی
   جدا ساخته می‌شود و بعد مثل NULL پر می‌شود؛ همان کاری که مهاجرتِ
   دنافراز هم می‌کند. WPF (AUTO_BAZ) بدون ستون همین اعداد را با CASE
   می‌سازد؛ فقط برگه‌هایی که آن CASE نمی‌شناسد (مثل ۰، اول دوره) به‌جای
   ۲۵ همان جایی می‌نشینند که در پایگاه‌های سالم می‌نشینند.

   نکته: عمداً هیچ «USE <database>» اینجا نیست.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

IF OBJECT_ID('dbo.TAGCOD', 'U') IS NOT NULL AND COL_LENGTH('dbo.TAGCOD', 'tartib') IS NULL
    ALTER TABLE dbo.TAGCOD ADD tartib INT NULL;
GO

IF COL_LENGTH('dbo.TAGCOD', 'tartib') IS NOT NULL
BEGIN
    ;WITH Marja (CODE, tartib) AS (
        SELECT * FROM (VALUES
            ( 0,  1),   -- موجودی اول دوره
            (12,  2),   -- خرید
            ( 7,  3),   -- تولید-ورود
            ( 1,  4),   -- رسید خرید
            (17,  5),   -- کسری انبار
            ( 4,  6),   -- برگشت فروش
            (22,  7),   -- برگشت فروش (مقدار مرجوعی)
            (24,  8),   -- برگشت فروش
            ( 9,  9),   -- حواله ورود
            ( 6, 10),   -- انتقالی - ورود
            (26, 11),   -- برگشت خرید آزاد
            (27, 12),   -- فاکتور برگشت خرید آزاد
            (18, 13),   -- اضافه انبار
            ( 5, 14),   -- انتقالی - خروج
            ( 3, 15),   -- برگشت خرید
            (20, 16),   -- پیش‌فاکتور
            ( 8, 17),   -- تولید - خروج
            ( 2, 18),   -- حواله فروش
            (10, 19),   -- حواله خروج
            (11, 20),   -- حواله خروج سایر
            (14, 21),   -- فروش
            (15, 22),   -- سایر
            (13, 23)    -- فروش
        ) v (CODE, tartib)
    )
    UPDATE  t
    SET     t.tartib = m.tartib
    FROM    dbo.TAGCOD t
    JOIN    Marja m ON m.CODE = t.CODE
    WHERE   t.tartib IS NULL;

    /* نوع برگه‌ای که در فهرست مرجع نیست ولی در این پایگاه وجود دارد.
       ترتیبش از خودِ BARGAH می‌آید — همان مکانیزمِ سیستم قدیمی — و بعد
       از همه‌ی ردیف‌های شناخته‌شده می‌نشیند، تا ترتیبِ آنها را به‌هم
       نزند.

       ⚠️ BARGAH عمداً LTRIM نمی‌شود: فاصله‌های ابتدایی خودشان حاملِ
       ترتیب‌اند. */
    IF EXISTS (SELECT 1 FROM dbo.TAGCOD WHERE tartib IS NULL)
    BEGIN
        DECLARE @Max INT = ISNULL((SELECT MAX(tartib) FROM dbo.TAGCOD), 0);

        ;WITH Baghi AS (
            SELECT  CODE, tartib,
                    rn = ROW_NUMBER() OVER (ORDER BY BARGAH, CODE)
            FROM    dbo.TAGCOD
            WHERE   tartib IS NULL
        )
        UPDATE Baghi SET tartib = @Max + rn;
    END
END
GO

PRINT N'TAGCOD.tartib بررسی و در صورت خالی بودن پر شد.';
GO
";
            TryExecuteCostCloseBatch(db, tagcodTartib,
                "TAGCOD.tartib",
                "اين اسکريپت به جدول پايه‌ي dbo.TAGCOD نياز دارد.");

            // --- 14-s05-gate.sql ---
            string s05Gate = @"
/* ═══════════════════════════════════════════════════════════════════
   S05 — دروازه اعتبارسنجی

   دو کنترلی که امروز با دابل‌کلیک روی گزارش موجودی می‌گیرید:
     CHK-01  کاردکس منفی
     CHK-02  مغایرت کارت انبار و حسابداری
     CHK-13  حواله با مقدار صفر

   نتیجه مستقیم در CC_Exception می‌نشیند و صفحه مغایرت‌ها نشانش می‌دهد.

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر
   نصب فرق می‌کند (YAZDSEPAR{YEAR} در تولید، SafirTest* در محیط تست).
   اسکریپت را روی پایگاه هدف اجرا کنید. بقیه اسکریپت‌های
   Server/Database/ هم همین قرارداد را دارند.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

CREATE OR ALTER PROCEDURE dbo.CC_sp_S05_Gate
    @RunId INT,
    @Month TINYINT,
    @DT1   BIGINT,
    @DT2   BIGINT
AS
BEGIN
    SET NOCOUNT ON;

    DELETE dbo.CC_Exception
    WHERE  RunId = @RunId AND RuleCode IN ('CHK-01','CHK-02','CHK-13');

    /* ─────────────────────────────────────────────────────────────
       طبقه‌بندی جهت TAG (ورود/خروج انبار) — منبع مرجع، نه حدس

       نسخهٔ قبلی این دو کنترل با یک حدس چهارتایی (TAG IN (1,7,9,24)
       = ورود، هر چیز دیگری = خروج) کار می‌کرد. کاربر تأیید کرد که
       هم CHK-01 و هم CHK-02 هر دو با شمار خیلی بالا (به ترتیب ۱۹۹ و
       ۱۱۸۳ مورد) غلط بودند، و کارت کالای واقعی هرگز منفی نمی‌شود؛
       یعنی آن حدس اشتباه بود.

       این نسخه از سه تابع واقعیِ همین دیتابیس که «کارت کالا» و
       CC_sp_S07 (انبارگردانی) از قبل به آنها اعتماد دارند کپی شده:
       dbo.AK_MOGO_AVL_KOL/_SUB (ورودی‌ها)، dbo.AK_MOGO_FR/_SUB
       (خروجی‌ها)، و dbo.MOGUDI/dbo.AKMOGUDI_KOL_ANBAR (موجودی نقطه‌ای
       — پایه گزارش کارت کالا). طبقه‌بندی TAG دقیقاً از همان‌جا آمده:

         ورود:  ۱ رسید خرید، ۷ تولید-ورود، ۹ حواله ورود، ۲۴ برگشت فروش
                ۲۲ برگشت فروش (فقط مقدار مرجوعی)
                ۵ انتقالی — طرف انبار فرعی (ستون ANBARF) = ورود مقصد
         خروج:  ۲ حواله فروش، ۸ تولید-خروج، ۱۰ حواله خروج،
                ۱۱ حواله خروج سایر، ۲۶ برگشت خرید آزاد
                ۵ انتقالی — طرف انبار اصلی (ستون ANBAR) = خروج مبدأ
                ۲۰ پیش‌فاکتور تسویه‌شده (فقط TAMIR=1 یا ۴)

       این لیست خودِ ۴ TAG قدیمی را هم دربردارد؛ فقط دیگر «هرچیز غیر
       از این ۴تا خروج است» فرض نمی‌شود — TAG هایی که در هیچ‌کدام از
       دو طرف رویه‌های مرجع نیامده‌اند (۱۲,۱۳,۱۴,۱۵,۱۷,۱۸,۲۷) اصلاً
       در این محاسبه شرکت نمی‌کنند، دقیقاً چون منبع مرجع هم شرکتشان
       نمی‌دهد. TAG=6 «انتقالی-ورود» هم عمداً نیامده — طرف دیگرِ همان
       سند TAG=5 است و اگر هر دو حساب شوند، انتقال دوبار شمرده می‌شود.

       انبارگردانی (ANBGRD_LST/ANBGRD_HEAD) اینجا رویداد‌به‌رویداد
       اعمال می‌شود (نه با قاعدهٔ جمع‌کلِ عجیب رویه‌های مرجع که کل
       اختلاف یک کالا/انبار را یک‌جا یا کاملاً ورود یا کاملاً خروج
       حساب می‌کند) — چون این کنترل به ترتیب واقعی رویدادها نیاز
       دارد، نه فقط مانده نهایی.

       ⚠️ اصلاح دوم (بعد از تأیید کاربر که کاردکس منفی هنوز غلط بود):
       AK_MOGO_AVL_KOL_SUB/AK_MOGO_FR_SUB (منبع بالا) فقط «مانده‌ی
       نهایی تا یک تاریخ» را درست می‌دهند، نه ترتیب. TAG=3 (برگشت
       خرید) و TAG=4 (برگشت فروش) اصلاً به این شکل در HEAD_LST/INVO_LST
       ثبت نمی‌شوند؛ آن دو تابع به‌جایش MEGH_MAR را همان لحظه، مستقیم
       روی سند اصلی (خرید/فروش) کسر می‌کنند — یعنی مقدار برگشتی از
       همان تاریخِ سند اصلی از مانده کم می‌شود، نه از تاریخ واقعیِ خودِ
       برگشت. برای «مانده‌ی نهایی» (CHK-02، یا مانده ابتدای دوره) این
       فرقی نمی‌کند چون فقط جمع نهایی مهم است؛ اما برای این کنترل که
       به ترتیب واقعی نیاز دارد، دقیقاً همین فرق باعث منفیِ کاذب یا
       واقعیِ نادیده‌گرفته‌شده می‌شود — یک حواله همین ماه ممکن است روی
       مانده‌ای بنشیند که زودتر از موعد (در تاریخ خرید اصلی، نه تاریخ
       برگشت) کم شده.

       منبع واقعیِ ترتیب‌دار، تابع dbo.KA_KH است (پایه‌ی گزارش «کارت
       کالا» که طبق تأیید کاربر هرگز منفی نمی‌شود). آنجا TAG=3/4 از
       جدول جداگانه‌ی dbo.BACK_HEAD می‌آیند: BACK_HEAD.ta=1 یعنی برگشت
       خرید (⇒TAG=3، NUMBER1 به همان سند خرید در INVO_LST اشاره می‌کند)
       و BACK_HEAD.ta=2 یعنی برگشت فروش (⇒TAG=4). BACK_HEAD.DATE_N
       تاریخ واقعیِ خودِ برگشت است. به همین دلیل اینجا هم TAG(1,7,9,24)
       و TAG(2,5,8,10,11,26) دیگر MEGH_MAR را کم نمی‌کنند (تا دوبار
       حساب نشود) و به‌جایش دو شاخه‌ی جدید از BACK_HEAD اضافه شده که
       دقیقاً در تاریخ خودِ برگشت اثر می‌گذارند — عیناً مطابق KA_KH.

       همین جابه‌جاییِ تاریخ روی مانده‌ی ابتدای دوره (dbo.MOGUDI) هم اثر
       دارد: MOGUDI هم از همان دو تابع مرجع می‌آید، پس اگر سند اصلی قبل
       از @DT1 باشد ولی برگشتش در همین دوره (یا بعدش) ثبت شده باشد،
       MOGUDI آن را زودتر از موعد کم/زیاد کرده. OpeningBackHeadFix پایین
       دقیقاً همین موارد را پیدا و برمی‌گرداند تا در #PM (در تاریخ واقعی
       خودشان) دوباره اعمال شوند.
       ───────────────────────────────────────────────────────────── */

    /* ─────────────────────────────────────────────────────────────
       CHK-01 — کاردکس منفی

       موجودی تجمعی هر کالا در هر انبار به ترتیب تاریخ محاسبه و
       هر جا منفی شد علامت می‌خورد.

       موجودی ابتدای دوره: چون تراکنش‌های ماه‌های قبل هم روی موجودی
       اثر دارند (و اگر نادیده گرفته شوند، اولین حوالهٔ همین ماه
       کاذباً منفی به‌نظر می‌رسد)، مانده ابتدای دوره از dbo.MOGUDI —
       همان تابع مرجعِ کارت کالا — در تاریخ یک روز قبل از @DT1 خوانده
       می‌شود، نه از صفر. (DATE_N به‌صورت اعداد ۸رقمی YYYYMMDD ذخیره
       شده؛ DT1-1 حسابی همیشه زیر اولین تاریخ واقعی همان ماه و بالای
       آخرین تاریخ واقعی ماه قبل می‌افتد، چون هیچ تاریخ واقعی روز/ماه
       صفر وجود ندارد — نیازی به تقویم شمسی نیست.)

       ترتیب داخل یک روز: NUMBER به‌تنهایی بین انواع مختلف برگه
       دنباله‌ی واحد و قابل‌اتکایی نیست (هرکدام شماره‌گذاری مستقل
       خودشان را دارند).

       ⚠️ چهارمین اصلاح (بعد از تأیید کاربر): منبع درستِ ترتیب داخل یک
       روز، TAGCOD.BARGAH (متن) نیست — TAGCOD.tartib است، یک ستون عددی
       که دقیقاً برای همین منظور طراحی شده. مقایسه‌ی متنیِ BARGAH (چه
       خام، چه با LTRIM) چون به فاصله‌های ابتدایی ناهمسان و ترتیب
       الفبایی وابسته است، با ترتیب واقعی کسب‌وکار یکی نیست — مثلاً
       «انتقالی-ورود» (tartib=10) باید قبل از «برگشت خرید آزاد»
       (tartib=11) بیاید، ولی این دو به‌عنوان متن با هم می‌آمیزند. با
       گزارش واقعی کارت کالا تأیید شد که فقط tartib ترتیب درست را می‌دهد.

       ⚠️ هشتمین اصلاح — چیزی که آن اصلاح چهارم فرض گرفته بود و همه‌جا
       درست نبود: TAGCOD.tartib داده‌ی پایه‌ی هر شرکت است، نه چیزی که
       ScriptSqly بسازد. روی شرکتِ «پودر مروارید» (newpoodr1405) این ستون
       برای *همه‌ی* انواع برگه NULL است. آن‌وقت ISNULL(...,0) همه را
       هم‌رتبه می‌کند و ترتیب می‌افتد روی NUMBER — یعنی دقیقاً همان چیزی
       که چند خط بالاتر خودمان نوشته‌ایم قابل اتکا نیست، چون هر نوع برگه
       شماره‌گذاری مستقل دارد.

       نتیجه‌ی واقعی روی کد ۹۵۶ (شیر اسکیم)، انبار ۷، ۱۴۰۵/۰۱/۰۱:
       حواله خروج شماره ۱ قبل از انتقالی-ورود شماره ۲ پردازش می‌شد و
       مانده را −۳۱٬۶۲۵ نشان می‌داد، در حالی که کارت کالای واقعی همان روز
       ۰ است.

       راه‌حل: BARGAH به‌عنوان کلیدِ *بعد از* tartib اضافه شد — نه به‌جای
       آن. اگر شرکتی tartib داشته باشد، هیچ چیز عوض نمی‌شود (کلید سوم فقط
       ردیف‌های هم‌رتبه را مرتب می‌کند). اگر نداشته باشد، همان ترتیبی
       حاکم می‌شود که dbo.KA_KH و dbo.MOGHA_ANBAR — یعنی خودِ گزارش‌های
       مرجع — استفاده می‌کنند.

       ⚠️ BARGAH عمداً LTRIM نمی‌شود. فاصله‌های ابتدایی همان مکانیزمِ
       ترتیبِ سیستم قدیمی‌اند: «‏ انتقالی - ورود» یک فاصله دارد و
       «حواله خروج» صفر، پس ورود جلو می‌افتد. با LTRIM این نشانه پاک
       می‌شود و «اضافه انبار» اولِ روز می‌آمد — که روی همین کالا یک
       منفیِ کاذبِ ۲۰۴− می‌ساخت.


       فقط اولین نقطه منفی هر کالا/انبار در همین دوره گزارش می‌شود؛
       بقیه دنباله همان یک مشکل‌اند و فهرست را شلوغ می‌کنند.

       ⚠️ هفتمین اصلاح: آستانه دیگر عدد ثابت -0.0001 نیست — از
       CC_CheckRule.Threshold (قابل تنظیم در تنظیمات برنامه) خوانده
       می‌شود. چون MEGHk/MABL از نوع FLOAT هستند، بعضی کالاها به‌خاطر
       نسبت‌های تبدیل واحد یه باقیمانده‌ی واقعیِ خیلی کوچک دارند که هرگز
       دقیقاً صفر نمی‌شود؛ این آستانه برای فیلتر همین نویز است، نه برای
       نادیده گرفتن کمبود واقعی. پیش‌فرض -0.001.
       ───────────────────────────────────────────────────────────── */
    /* آستانه از «واحد» به «ريال» تغيير کرد: آستانه‌ي مطلقِ واحد نمي‌تواند
       هم‌زمان براي کالاي تُني و کالاي گرمي درست باشد. مايه پنير (۲۱۸۶)
       حواله‌هايش ۰٫۰۰۲ واحد است، پس ۰٫۰۱- بيش از سه برابرِ يک حواله بود و
       کلِ گردشش زير آستانه مي‌افتاد. */
    DECLARE @Chk01Rial DECIMAL(18,2) =
        ISNULL((SELECT Threshold FROM dbo.CC_CheckRule WHERE RuleCode = 'CHK-01'), 1000);

    DECLARE @Chk01QtyFloor DECIMAL(18,9) = -0.000001;

    IF OBJECT_ID('tempdb..#Nerkh') IS NOT NULL DROP TABLE #Nerkh;

    SELECT  Anbar, code, Nerkh
    INTO    #Nerkh
    FROM   (SELECT i.ANBAR AS Anbar, TRY_CAST(i.CODE AS BIGINT) AS code,
                   i.AVRAGE AS Nerkh,
                   ROW_NUMBER() OVER (
                       PARTITION BY i.ANBAR, TRY_CAST(i.CODE AS BIGINT)
                       ORDER BY h.DATE_N DESC, i.ID DESC) AS rn
            FROM   dbo.INVO_LST i
            JOIN   dbo.HEAD_LST h ON h.NUMBER = i.NUMBER AND h.TAG = i.TAG
            WHERE  i.AVRAGE > 0) x
    WHERE  rn = 1;

    CREATE CLUSTERED INDEX IX_Nerkh ON #Nerkh(Anbar, code);

    IF OBJECT_ID('tempdb..#PM') IS NOT NULL DROP TABLE #PM;

    -- ستون‌ها صریحاً تعریف می‌شوند (نه SELECT…INTO) چون شاخهٔ انبارگردانی
    -- برای TAG مقدار NULL دارد و نمی‌خواهیم NOT NULL این ستون از شاخهٔ
    -- اول به‌صورت ضمنی استنتاج شود.
    --
    -- ⚠️ ششمین اصلاح: Meghdar عمداً DECIMAL است، نه FLOAT. MEGHk/MABL در
    -- خودِ INVO_LST از نوع FLOAT هستند، و جمع تجمعیِ FLOAT روی صدها ردیف
    -- یک ماه همیشه یک باقیمانده‌ی خیلی کوچک (مثلاً ۰٫۰۰۴) به‌جای صفر
    -- دقیق می‌گذارد — حتی وقتی ریاضی واقعی باید دقیقاً صفر شود. تبدیل به
    -- DECIMAL درست همینجا (قبل از SUM OVER)، نه بعدش، این خطای انباشتی
    -- را از ریشه حذف می‌کند.
    CREATE TABLE #PM (
        Anbar   INT             NULL,
        code    BIGINT          NULL,
        DATE_N  BIGINT          NULL,
        NUMBER  FLOAT           NULL,
        TAG     FLOAT           NULL,
        Meghdar DECIMAL(18,6)   NULL
    );

    INSERT #PM
    SELECT  il.ANBAR AS Anbar, TRY_CAST(il.CODE AS BIGINT) AS code,
            hl.DATE_N, hl.NUMBER, il.TAG, il.MEGHk AS Meghdar
    FROM    dbo.INVO_LST il
    JOIN    dbo.HEAD_LST hl ON hl.TAG = il.TAG AND hl.NUMBER = il.NUMBER
    WHERE   il.TAG IN (1, 7, 9, 24, 32, 33)
      AND   hl.DATE_N BETWEEN @DT1 AND @DT2;

    INSERT #PM
    SELECT  il.ANBAR, TRY_CAST(il.CODE AS BIGINT), hl.DATE_N, hl.NUMBER, il.TAG, il.MEGH_MAR
    FROM    dbo.INVO_LST il
    JOIN    dbo.HEAD_LST hl ON hl.TAG = il.TAG AND hl.NUMBER = il.NUMBER
    WHERE   il.TAG = 22
      AND   hl.DATE_N BETWEEN @DT1 AND @DT2;

    -- ⚠️ سومین اصلاح (بعد از تأیید کاربر با گزارش واقعی کارت کالا):
    -- طرف مقصدِ انتقالی (ANBARF) عمداً TAG=6 درج می‌شود، نه TAG=5 خودِ
    -- سند. دلیل: BARGAH طرف مقصد باید «انتقالی - ورود» باشد نه «انتقالی
    -- - خروج»، وگرنه ترتیب همان روز (پایین، ORDER BY ... LTRIM(BARGAH))
    -- غلط می‌شود. عیناً مطابق dbo.KA_KH که همین طرف را با «6 AS TA» برمی‌گرداند.
    INSERT #PM
    SELECT  CAST(il.ANBARF AS INT), TRY_CAST(il.CODE AS BIGINT), hl.DATE_N, hl.NUMBER,
            CAST(6 AS FLOAT), il.MEGHk
    FROM    dbo.INVO_LST il
    JOIN    dbo.HEAD_LST hl ON hl.TAG = il.TAG AND hl.NUMBER = il.NUMBER
    WHERE   il.TAG = 5
      AND   il.ANBARF IS NOT NULL
      AND   hl.DATE_N BETWEEN @DT1 AND @DT2;

    INSERT #PM
    SELECT  il.ANBAR, TRY_CAST(il.CODE AS BIGINT), hl.DATE_N, hl.NUMBER, il.TAG,
            -il.MEGHk
    FROM    dbo.INVO_LST il
    JOIN    dbo.HEAD_LST hl ON hl.TAG = il.TAG AND hl.NUMBER = il.NUMBER
    WHERE   il.TAG IN (2, 5, 8, 10, 11, 26)
      AND   hl.DATE_N BETWEEN @DT1 AND @DT2;

    -- تبدیل کالا (TAG 30): یک سطر، دو سر — عیناً مثل dbo.MOGHA_ANBAR.
    -- خروج مبدأ از (CODE، ANBAR، MEGHk)؛ ورود مقصد از (N_RASID، ANBARF،
    -- MEGH_MAR) که اینجا «مرجوعی» نیست، مقدار ورود است. سمت ورود TAG=31
    -- می‌گیرد تا tartib «تبدیل - ورود» را بگیرد — همان ترفند TAG=6 بالا.
    INSERT #PM
    SELECT  il.ANBAR, TRY_CAST(il.CODE AS BIGINT), hl.DATE_N, hl.NUMBER, il.TAG, -il.MEGHk
    FROM    dbo.INVO_LST il
    JOIN    dbo.HEAD_LST hl ON hl.TAG = il.TAG AND hl.NUMBER = il.NUMBER
    WHERE   il.TAG = 30
      AND   hl.DATE_N BETWEEN @DT1 AND @DT2;

    INSERT #PM
    SELECT  CAST(il.ANBARF AS INT), TRY_CAST(il.N_RASID AS BIGINT), hl.DATE_N, hl.NUMBER,
            CAST(31 AS FLOAT), il.MEGH_MAR
    FROM    dbo.INVO_LST il
    JOIN    dbo.HEAD_LST hl ON hl.TAG = il.TAG AND hl.NUMBER = il.NUMBER
    WHERE   il.TAG = 30
      AND   il.N_RASID IS NOT NULL AND il.ANBARF IS NOT NULL
      AND   hl.DATE_N BETWEEN @DT1 AND @DT2;

    INSERT #PM
    SELECT  il.ANBAR, TRY_CAST(il.CODE AS BIGINT), hl.DATE_N, hl.NUMBER, il.TAG, -il.MEGHk
    FROM    dbo.INVO_LST il
    JOIN    dbo.HEAD_LST hl ON hl.TAG = il.TAG AND hl.NUMBER = il.NUMBER
    WHERE   il.TAG = 20
      AND   (hl.TAMIR = 1 OR hl.TAMIR = 4)
      AND   hl.DATE_N BETWEEN @DT1 AND @DT2;

    -- ⚠️ پنجمین اصلاح: TAG این ردیف NULL نمی‌ماند — دقیقاً مثل UIIF در
    -- dbo.KA_KH باید TAG=18 (اضافه انبار) یا TAG=17 (کسری انبار) بگیرد،
    -- وگرنه در LEFT JOIN با TAGCOD هیچ tartib‌ای پیدا نمی‌کند، ISNULL آن
    -- را ۰ می‌گذارد، و همیشه اول همان روز پردازش می‌شود — حتی اگر واقعاً
    -- باید بعد از سند دیگری از همان روز بیاید (تأیید شد با گزارش واقعی
    -- کارت کالا: سند «اضافه انبار» زودتر از سند انتقالی-ورود همان روز
    -- پردازش می‌شد و مانده را کاذباً منفی نشان می‌داد).
    INSERT #PM
    SELECT  ah.GRD_ANBAR, TRY_CAST(al.CODE AS BIGINT), ah.GRD_DATE, ah.GRD_NUM,
            CASE WHEN (al.MOG - ISNULL(al.NUM3, 0)) > 0 THEN CAST(18 AS FLOAT) ELSE CAST(17 AS FLOAT) END,
            -(al.MOG - ISNULL(al.NUM3, 0))
    FROM    dbo.ANBGRD_LST al
    JOIN    dbo.ANBGRD_HEAD ah ON ah.GRD_NUM = al.GRD_NUM
    WHERE   ah.N_S IS NOT NULL
      AND   ah.GRD_ANBAR IS NOT NULL
      AND   ((al.MOG - ISNULL(al.NUM3, 0)) * -1 <> 0)   -- مطابق dbo.KA_KH: ردیف بدون اختلاف واقعی حذف شود
      AND   ah.GRD_DATE BETWEEN @DT1 AND @DT2;

    -- TAG=3 برگشت خرید — از BACK_HEAD (ta=1)، در تاریخ واقعیِ خودِ
    -- برگشت، نه تاریخ سند خرید اصلی. مطابق dbo.KA_KH.
    INSERT #PM
    SELECT  il.ANBAR, TRY_CAST(il.CODE AS BIGINT), bh.DATE_N, bh.NUMBER,
            CAST(3 AS FLOAT), -il.MEGH_MAR
    FROM    dbo.BACK_HEAD bh
    JOIN    dbo.INVO_LST il ON il.TAG = bh.ta AND il.NUMBER = bh.NUMBER1
    WHERE   bh.ta = 1
      AND   il.MEGH_MAR <> 0
      AND   bh.DATE_N BETWEEN @DT1 AND @DT2;

    -- TAG=4 برگشت فروش — از BACK_HEAD (ta=2)، همان منطق.
    INSERT #PM
    SELECT  il.ANBAR, TRY_CAST(il.CODE AS BIGINT), bh.DATE_N, bh.NUMBER,
            CAST(4 AS FLOAT), il.MEGH_MAR
    FROM    dbo.BACK_HEAD bh
    JOIN    dbo.INVO_LST il ON il.TAG = bh.ta AND il.NUMBER = bh.NUMBER1
    WHERE   bh.ta = 2
      AND   il.MEGH_MAR <> 0
      AND   bh.DATE_N BETWEEN @DT1 AND @DT2;

    ;WITH DistinctAnbars AS (
        SELECT DISTINCT Anbar FROM #PM WHERE Anbar IS NOT NULL
    ),
    OpeningBackHeadFix AS (
        -- اصلاح مانده ابتدای دوره: MOGUDI مقدار برگشتی را در تاریخ سند
        -- اصلاح (نه تاریخ واقعی برگشت) کم/زیاد کرده. اگر سند اصلی قبل
        -- از @DT1 بوده ولی خودِ برگشت در @DT1 یا بعدش ثبت شده، آن اثر
        -- زودهنگام اینجا خنثی می‌شود تا در #PM (بالا) در تاریخ درست
        -- دوباره اعمال شود.
        SELECT  il.ANBAR AS Anbar, TRY_CAST(il.CODE AS BIGINT) AS code,
                SUM(CASE WHEN bh.ta = 1 THEN  il.MEGH_MAR
                         WHEN bh.ta = 2 THEN -il.MEGH_MAR
                    END) AS Fix
        FROM    dbo.BACK_HEAD bh
        JOIN    dbo.INVO_LST il ON il.TAG = bh.ta AND il.NUMBER = bh.NUMBER1
        JOIN    dbo.HEAD_LST hl ON hl.TAG = il.TAG AND hl.NUMBER = il.NUMBER
        WHERE   bh.ta IN (1, 2)
          AND   il.MEGH_MAR <> 0
          AND   hl.DATE_N < @DT1
          AND   bh.DATE_N >= @DT1
        GROUP BY il.ANBAR, TRY_CAST(il.CODE AS BIGINT)
    ),
    Opening AS (
        -- مانده ابتدای دوره از تابع مرجع کارت کالا، فقط برای جفت‌های
        -- (انبار، کالا) که واقعاً در همین دوره حرکت دارند.
        SELECT  m.ANBAR AS Anbar, TRY_CAST(m.CODE AS BIGINT) AS code,
                m.MAND + ISNULL(f.Fix, 0) AS OpeningBalance
        FROM    DistinctAnbars da
        CROSS   APPLY dbo.MOGUDI(@DT1 - 1, CAST(da.Anbar AS NVARCHAR(50))) m
        LEFT    JOIN OpeningBackHeadFix f
               ON f.Anbar = m.ANBAR AND f.code = TRY_CAST(m.CODE AS BIGINT)
    ),
    AllMovement AS (
        SELECT  o.Anbar, o.code, CAST(0 AS BIGINT) AS DATE_N, CAST(0 AS FLOAT) AS NUMBER,
                CAST(NULL AS FLOAT) AS TAG, CAST(0 AS INT) AS Tartib,
                CAST(N'' AS NVARCHAR(100)) AS Bargah,
                CAST(o.OpeningBalance AS DECIMAL(18,6)) AS Meghdar
        FROM    Opening o
        WHERE   EXISTS (SELECT 1 FROM #PM p WHERE p.Anbar = o.Anbar AND p.code = o.code)

        UNION ALL
        SELECT  p.Anbar, p.code, p.DATE_N, p.NUMBER, p.TAG,
                ISNULL(tc.tartib, 0) AS Tartib,
                CAST(ISNULL(tc.BARGAH, N'') AS NVARCHAR(100)) AS Bargah,
                p.Meghdar
        FROM    #PM p
        LEFT    JOIN dbo.TAGCOD tc ON tc.CODE = p.TAG
        WHERE   p.Anbar IS NOT NULL AND p.code IS NOT NULL
    ),
    Tajamoi AS (
        SELECT  Anbar, code, DATE_N, NUMBER, TAG, Tartib, Bargah,
                SUM(Meghdar) OVER (
                    PARTITION BY Anbar, code
                    ORDER BY DATE_N, Tartib, Bargah, NUMBER
                    ROWS UNBOUNDED PRECEDING) AS Mande
        FROM    AllMovement
    ),
    AvvalinManfi AS (
        SELECT  t.Anbar, t.code, t.DATE_N, t.NUMBER, t.TAG, t.Tartib, t.Mande,
                ISNULL(n.Nerkh, 0) AS Nerkh,
                ROW_NUMBER() OVER (
                    PARTITION BY t.Anbar, t.code
                    ORDER BY t.DATE_N, t.Tartib, t.Bargah, t.NUMBER) AS rn
        FROM    Tajamoi t
        LEFT    JOIN #Nerkh n ON n.Anbar = t.Anbar AND n.code = t.code
        WHERE   t.Mande < @Chk01QtyFloor
          AND   (   (n.Nerkh IS NOT NULL AND ABS(t.Mande) * n.Nerkh > @Chk01Rial)
                 OR (n.Nerkh IS NULL     AND t.Mande < -0.01) )
    )
    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity,
         Anbar, Code, DocNumber, DocTag, DocDate, Amount, Description)
    SELECT  @RunId, 'S05', 'CHK-01', 1, 2,
            m.Anbar, m.code, m.NUMBER, m.TAG, m.DATE_N, m.Mande,
            CONCAT(N'انبار ', m.Anbar, N' (', ISNULL(a.NAMES, N'نامشخص'), N'): موجودی در تاریخ ',
                   m.DATE_N / 10000, '/',
                   FORMAT(m.DATE_N / 100 % 100, '00'), '/',
                   FORMAT(m.DATE_N % 100, '00'),
                   N' منفی می‌شود')
    FROM    AvvalinManfi m
    LEFT    JOIN dbo.TCOD_ANBAR a ON a.CODE = m.Anbar
    WHERE   m.rn = 1
      AND   m.DATE_N BETWEEN @DT1 AND @DT2
      -- پذیرش دائمی (CC_AcceptedException) — عيناً همان مکانیزم
      -- CHK-03/CHK-04، به‌علاوه‌ی Anbar چون این کنترل روی جفت
      -- (انبار،کالا) کار می‌کند نه فقط کالا. چون این جدول مقید به
      -- RunId/ماه نیست، یک پذیرش هم دیگر در همین اجرا مسدود نمی‌کند
      -- هم در ماه‌های بعد دوباره ظاهر نمی‌شود.
      AND   NOT EXISTS (SELECT 1 FROM dbo.CC_AcceptedException ae
                        WHERE ae.RuleCode = 'CHK-01' AND ae.IsActive = 1
                          AND (ae.Anbar IS NULL OR ae.Anbar = m.Anbar)
                          AND (ae.Code  IS NULL OR ae.Code  = m.code));

    DROP TABLE #PM;

    /* ─────────────────────────────────────────────────────────────
       CHK-02 — مغایرت کارت انبار و حسابداری

       مانده ریالی کارت انبار با مانده حساب موجودی جنسی مقایسه
       می‌شود. کارت انبار اینجا مستقیماً از INVO_LST/HEAD_LST با
       همان طبقه‌بندی TAG بالا محاسبه می‌شود (نه KALAS، که فقط یک ویو
       گزارشی روی همین جدول‌هاست) — چون CHK-02 برخلاف CHK-01 فقط به
       مانده نهایی نیاز دارد، نه ترتیب تراکنش‌ها، آستانهٔ زمانی همان
       «<= @DT2» قبلی است (تجمعی از ابتدای تاریخچه، نه فقط این ماه).

       هر انبار زیر یک معین جداگانه در حسابداری ثبت می‌شود، نه یک
       معین ثابت مشترک برای همهٔ انبارها (تفصیلی طبق ساختار خودِ
       دیتابیس فقط زیر یک معین مشخص یکتاست: TDETA_HES.PK =
       (N_KOL,NUMBER,TNUMBER)). نگاشت واقعیِ انبار⇄معین از CC_AnbarHes
       (تنظیمات) خوانده می‌شود، نه هاردکد، چون شرکت‌به‌شرکت فرق می‌کند.

       آستانه یک ریال است چون این دو باید دقیقاً یکی باشند.

       ⚠️ اصلاح دوم: مثل CHK-01، برگشت خرید (TAG=3) و برگشت فروش
       (TAG=4) هیچ‌جای این محاسبه نبودند — چون اصلاً روی HEAD_LST ثبت
       نمی‌شوند، بلکه از dbo.BACK_HEAD می‌آیند (نگاه کنید توضیح CHK-01
       بالا). برخلاف CHK-01، اینجا نیازی به حذف چیزی از شاخه‌های TAG=1/2
       نبود چون آن‌ها همیشه MABL_K کامل را بدون کسر MEGH_MAR گرفته‌اند؛
       فقط دو شاخه‌ی جدید اضافه شده.

       ⚠️ سومین اصلاح (بعد از تأیید کاربر با گزارش واقعی کارت کالا و
       سند حسابداری): موجودی اول دوره (dbo.STUF_FSK.MABL_A) اصلاً در
       KartAnbar جمع نمی‌شد — یعنی «فقط گردش» با «افتتاحیه + گردش»ِ
       حسابداری مقایسه می‌شد. برای هر کالایی که موجودی اول دوره‌ی
       غیرصفر دارد (نه فقط یک مورد خاص)، این دقیقاً به‌اندازه‌ی همان
       موجودی اول دوره مغایرت کاذب می‌ساخت. حالا یک شاخه‌ی جدید همان
       مبلغ را از STUF_FSK اضافه می‌کند — دقیقاً مثل Opening در CHK-01.
       ───────────────────────────────────────────────────────────── */
    IF NOT EXISTS (SELECT 1 FROM dbo.CC_AnbarHes)
    BEGIN
        -- بدون نگاشت انبار⇄معین نمی‌توان درست مقایسه کرد؛ به‌جای هزاران
        -- مورد کاذب، یک هشدار واحد می‌گوید چه باید تنظیم شود.
        INSERT dbo.CC_Exception
            (RunId, StepCode, RuleCode, ExType, Severity, Description)
        VALUES
            (@RunId, 'S05', 'CHK-02', 2, 1,
             N'نگاشت انبار به حساب موجودی (کل/معین) در تنظیمات ثبت نشده؛ این کنترل غیرفعال است.');
    END
    ELSE
    BEGIN
        /* ─────────────────────────────────────────────────────────
           چهارمین اصلاح (بعد از تأیید کاربر با dbo.MOGHA_ANBAR — تابع
           مرجعِ همین گزارش «مانده کارت انبار» که سیستم اصلی استفاده
           می‌کند): ارزش کارت انبار جمعِ خامِ MABL_K هر تراکنش نیست؛
           «مانده مقدار × آخرین نرخ میانگین ثبت‌شده» است.

           چرا فرق دارد: بازسازی نرخ میانگین (S07A) برای TAG=۲/۲۲/۲۴/۲۶
           (INVO_LST) و TAG مجازی ۳/۴ (BACK_HEAD) فقط ستون AVRAGE/AVRAGE2
           را به‌روز می‌کند — نه MABL_K/MABL خودِ ردیف را؛ این عیناً رفتار
           C0_TASK اصلی است (فقط TAG=۵/۹/۱۰/۱۱ و انبارگردانی MABL_K را هم
           بازنویسی می‌کنند). نتیجه: MABL_K روی ردیف فروش، ارزش لحظه‌ی صدور
           فاکتور را نگه می‌دارد، نه نرخ میانگینِ اصلاح‌شده — و سند
           حسابداری (GENSANADFROOSH و مشابه) همیشه AVRAGE تازه را پست
           می‌کند، نه MABL_K را. جمع‌زدن MABL_K خام برای «کارت انبار» پس
           با گذر زمان (و هر بار که S07A نرخ را عوض می‌کند) از حسابداری
           واگرا می‌شود، حتی وقتی هیچ‌کدام واقعاً اشتباه نیستند.

           راه‌حل mirror شده از dbo.MOGHA_ANBAR: فقط «مقدار» هر تراکنش جمع
           زده می‌شود (نه مبلغ)؛ مبلغ نهایی = مانده‌مقدار × آخرین AVRAGE/
           AVRAGE2 ثبت‌شده روی این (کالا، انبار) تا @DT2 — با همان ترتیب
           tie-break کد اصلی (DATE_N، سپس TAGCOD.tartib، سپس NUMBER؛ عیناً
           BARGAH اصلی ولی با tartib عددی به‌جای متن، به همان دلیلی که
           برای CHK-01 قبلاً تصحیح شد) و بازگشت به STUF_FSK.FI_A وقتی هیچ
           تراکنشی ثبت نشده.

           روی کد ۳۳۰۱/انبار ۲ تست شد: مانده مقدار ۲۰۸۰ × آخرین نرخ
           ۳,۲۹۲,۹۸۶.۷۴ = ۶,۸۴۹,۴۱۲,۴۱۴ — دقیقاً برابر سمت حسابداری.
           ───────────────────────────────────────────────────────── */
        ;WITH AnbarQtyMovement AS (
            SELECT  il.ANBAR AS Anbar, TRY_CAST(il.CODE AS BIGINT) AS code, il.MEGHk AS Meg
            FROM    dbo.INVO_LST il
            JOIN    dbo.HEAD_LST hl ON hl.TAG = il.TAG AND hl.NUMBER = il.NUMBER
            WHERE   il.TAG IN (1, 7, 9, 24, 32, 33)
              AND   hl.DATE_N <= @DT2
              AND   il.ANBAR IN (SELECT Anbar FROM dbo.CC_AnbarHes)

            UNION ALL
            SELECT  il.ANBAR, TRY_CAST(il.CODE AS BIGINT), il.MEGH_MAR
            FROM    dbo.INVO_LST il
            JOIN    dbo.HEAD_LST hl ON hl.TAG = il.TAG AND hl.NUMBER = il.NUMBER
            WHERE   il.TAG = 22
              AND   hl.DATE_N <= @DT2
              AND   il.MEGH_MAR <> 0
              AND   il.ANBAR IN (SELECT Anbar FROM dbo.CC_AnbarHes)

            UNION ALL
            SELECT  CAST(il.ANBARF AS INT), TRY_CAST(il.CODE AS BIGINT), il.MEGHk
            FROM    dbo.INVO_LST il
            JOIN    dbo.HEAD_LST hl ON hl.TAG = il.TAG AND hl.NUMBER = il.NUMBER
            WHERE   il.TAG = 5
              AND   il.ANBARF IS NOT NULL
              AND   hl.DATE_N <= @DT2
              AND   CAST(il.ANBARF AS INT) IN (SELECT Anbar FROM dbo.CC_AnbarHes)

            UNION ALL
            SELECT  il.ANBAR, TRY_CAST(il.CODE AS BIGINT), -il.MEGHk
            FROM    dbo.INVO_LST il
            JOIN    dbo.HEAD_LST hl ON hl.TAG = il.TAG AND hl.NUMBER = il.NUMBER
            WHERE   il.TAG IN (2, 5, 8, 10, 11, 26)
              AND   hl.DATE_N <= @DT2
              AND   il.ANBAR IN (SELECT Anbar FROM dbo.CC_AnbarHes)

            UNION ALL
            -- تبدیل کالا (TAG 30) — خروج مبدأ
            SELECT  il.ANBAR, TRY_CAST(il.CODE AS BIGINT), -il.MEGHk
            FROM    dbo.INVO_LST il
            JOIN    dbo.HEAD_LST hl ON hl.TAG = il.TAG AND hl.NUMBER = il.NUMBER
            WHERE   il.TAG = 30
              AND   hl.DATE_N <= @DT2
              AND   il.ANBAR IN (SELECT Anbar FROM dbo.CC_AnbarHes)

            UNION ALL
            -- تبدیل کالا (TAG 30) — ورود مقصد (کالا N_RASID، مقدار MEGH_MAR)
            SELECT  CAST(il.ANBARF AS INT), TRY_CAST(il.N_RASID AS BIGINT), il.MEGH_MAR
            FROM    dbo.INVO_LST il
            JOIN    dbo.HEAD_LST hl ON hl.TAG = il.TAG AND hl.NUMBER = il.NUMBER
            WHERE   il.TAG = 30
              AND   il.N_RASID IS NOT NULL AND il.ANBARF IS NOT NULL
              AND   hl.DATE_N <= @DT2
              AND   CAST(il.ANBARF AS INT) IN (SELECT Anbar FROM dbo.CC_AnbarHes)

            UNION ALL
            SELECT  il.ANBAR, TRY_CAST(il.CODE AS BIGINT), -il.MEGHk
            FROM    dbo.INVO_LST il
            JOIN    dbo.HEAD_LST hl ON hl.TAG = il.TAG AND hl.NUMBER = il.NUMBER
            WHERE   il.TAG = 20
              AND   (hl.TAMIR = 1 OR hl.TAMIR = 4)
              AND   hl.DATE_N <= @DT2
              AND   il.ANBAR IN (SELECT Anbar FROM dbo.CC_AnbarHes)

            UNION ALL
            SELECT  ah.GRD_ANBAR, TRY_CAST(al.CODE AS BIGINT),
                    -(al.MOG - ISNULL(al.NUM3, 0))
            FROM    dbo.ANBGRD_LST al
            JOIN    dbo.ANBGRD_HEAD ah ON ah.GRD_NUM = al.GRD_NUM
            WHERE   ah.N_S IS NOT NULL
              AND   ah.GRD_DATE <= @DT2
              AND   ah.GRD_ANBAR IN (SELECT Anbar FROM dbo.CC_AnbarHes)

            UNION ALL
            -- TAG=3 برگشت خرید (از BACK_HEAD؛ کالا از انبار خارج می‌شود)
            SELECT  il.ANBAR, TRY_CAST(il.CODE AS BIGINT), -il.MEGH_MAR
            FROM    dbo.BACK_HEAD bh
            JOIN    dbo.INVO_LST il ON il.TAG = bh.ta AND il.NUMBER = bh.NUMBER1
            WHERE   bh.ta = 1
              AND   il.MEGH_MAR <> 0
              AND   bh.DATE_N <= @DT2
              AND   il.ANBAR IN (SELECT Anbar FROM dbo.CC_AnbarHes)

            UNION ALL
            -- TAG=4 برگشت فروش (از BACK_HEAD؛ کالا به انبار برمی‌گردد)
            SELECT  il.ANBAR, TRY_CAST(il.CODE AS BIGINT), il.MEGH_MAR
            FROM    dbo.BACK_HEAD bh
            JOIN    dbo.INVO_LST il ON il.TAG = bh.ta AND il.NUMBER = bh.NUMBER1
            WHERE   bh.ta = 2
              AND   il.MEGH_MAR <> 0
              AND   bh.DATE_N <= @DT2
              AND   il.ANBAR IN (SELECT Anbar FROM dbo.CC_AnbarHes)

            UNION ALL
            -- موجودی اول دوره (فقط مقدار؛ ارزش از آخرین نرخ میانگین می‌آید)
            SELECT  f.ANBAR, TRY_CAST(f.CODE AS BIGINT), f.MOGODI_A
            FROM    dbo.STUF_FSK f
            WHERE   f.ANBAR IN (SELECT Anbar FROM dbo.CC_AnbarHes)
        ),
        AnbarQty AS (
            SELECT  Anbar, code, SUM(Meg) AS Mand
            FROM    AnbarQtyMovement
            WHERE   Anbar IS NOT NULL AND code IS NOT NULL
            GROUP BY Anbar, code
        ),
        LastAvgSource AS (
            -- عیناً dbo.MOGHA_ANBAR.lastav_base: AVRAGE برای TAG۱/۷/۹/۲۴
            -- (ورود مستقیم)، AVRAGE2 برای TAG=۵ مقصد (ورود از انتقالی).
            SELECT  il.ANBAR AS Anbar, TRY_CAST(il.CODE AS BIGINT) AS code, il.AVRAGE AS Rate,
                    hl.DATE_N, t.tartib, t.BARGAH, il.NUMBER, il.ID
            FROM    dbo.INVO_LST il
            JOIN    dbo.HEAD_LST hl ON il.NUMBER = hl.NUMBER AND il.TAG = hl.TAG
            JOIN    dbo.TAGCOD t ON il.TAG = t.CODE
            WHERE   hl.DATE_N <= @DT2
              AND   il.TAG IN (1, 7, 9, 24)
              AND   il.ANBAR IN (SELECT Anbar FROM dbo.CC_AnbarHes)

            UNION ALL
            -- برگشت به انبار (TAG 32/33): AVRAGE نرخِ منجمدِ خروج است؛ میانگینِ بعد از ورود در AVRAGE2
            SELECT  il.ANBAR, TRY_CAST(il.CODE AS BIGINT), il.AVRAGE2,
                    hl.DATE_N, t.tartib, t.BARGAH, il.NUMBER, il.ID
            FROM    dbo.INVO_LST il
            JOIN    dbo.HEAD_LST hl ON il.NUMBER = hl.NUMBER AND il.TAG = hl.TAG
            JOIN    dbo.TAGCOD t ON il.TAG = t.CODE
            WHERE   hl.DATE_N <= @DT2
              AND   il.TAG IN (32, 33)
              AND   il.ANBAR IN (SELECT Anbar FROM dbo.CC_AnbarHes)

            UNION ALL
            SELECT  CAST(il.ANBARF AS INT), TRY_CAST(il.CODE AS BIGINT), il.AVRAGE2,
                    hl.DATE_N, t.tartib, t.BARGAH, il.NUMBER, il.ID
            FROM    dbo.INVO_LST il
            JOIN    dbo.HEAD_LST hl ON il.NUMBER = hl.NUMBER AND il.TAG = hl.TAG
            JOIN    dbo.TAGCOD t ON il.TAG = t.CODE
            WHERE   hl.DATE_N <= @DT2
              AND   il.TAG = 5
              AND   il.ANBARF IS NOT NULL
              AND   CAST(il.ANBARF AS INT) IN (SELECT Anbar FROM dbo.CC_AnbarHes)

            UNION ALL
            -- تبدیل کالا: نرخ مقصد در AVRAGE2؛ ترتیب از TAGCOD کد ۳۱
            -- (تبدیل - ورود)، عیناً مثل dbo.MOGHA_ANBAR.lastav_base.
            SELECT  CAST(il.ANBARF AS INT), TRY_CAST(il.N_RASID AS BIGINT), il.AVRAGE2,
                    hl.DATE_N, t.tartib, t.BARGAH, il.NUMBER, il.ID
            FROM    dbo.INVO_LST il
            JOIN    dbo.HEAD_LST hl ON il.NUMBER = hl.NUMBER AND il.TAG = hl.TAG
            JOIN    dbo.TAGCOD t ON t.CODE = 31
            WHERE   hl.DATE_N <= @DT2
              AND   il.TAG = 30
              AND   il.N_RASID IS NOT NULL AND il.ANBARF IS NOT NULL
              AND   CAST(il.ANBARF AS INT) IN (SELECT Anbar FROM dbo.CC_AnbarHes)
        ),
        -- وقتی یک سند، یک کالا را در چند ردیف با نرخ‌های متفاوت ثبت کرده
        -- (مثلاً دو محموله‌ی هم‌روز با نرخ فرق)، این ردیف‌ها در
        -- (DATE_N،tartib،NUMBER) کاملاً هم‌تراز می‌شوند. قبلاً با
        -- ROW_NUMBER() بدون تای‌برک نهایی، یکی‌شان دلبخواهی انتخاب می‌شد —
        -- نتیجه‌ی CHK-02 بدون هیچ تغییری در داده، بین دو اجرای پشت‌سرهم
        -- عوض می‌شد (روی کد ۳۰۹۲/انبار۳: سند ۸۹۱ دو ردیف دارد — ۱۱ واحد
        -- با نرخ ۱,۵۸۰,۳۲۹ روی id کوچک‌تر، ۳۴۷ واحد با نرخ ۱,۷۰۰,۱۴۰ روی
        -- id بزرگ‌تر).
        --
        -- id DESC (ردیفی که آخر نوشته شده) درست است، نه ASC: نرخِ روی
        -- id بزرگ‌تر (۱,۷۰۰,۱۴۰) دقیقاً همان نرخی است که تمام اسناد
        -- انتقالِ *بعد* از سند ۸۹۱ (AVRAGE2شان) استفاده کرده‌اند —
        -- یعنی موتور نرخ میانگین، بعد از پردازش هر دو ردیفِ همین سند به
        -- ترتیب، روی همین عدد نهایی نشسته. با id DESC، مانده‌ی کارت
        -- انبار دقیقاً با حسابداری برابر شد (۱۰,۱۶۴,۳۸۹,۴۷۱ = ۱۰,۱۶۴,۳۸۹,۴۷۱،
        -- تا ریال). جالب این‌جاست که dbo.MOGHA_ANBAR (مرجع رسمی گزارش
        -- کارت انبار) هم همین باگ را دارد — بدون تای‌برک، این‌جا id
        -- کوچک‌تر را برمی‌گرداند و ۷۰۰+ میلیون مغایرت کاذب می‌سازد؛ فقط
        -- چون تا حالا این حالت (چند ردیف هم‌سند با نرخ فرق) به‌ندرت پیش
        -- اومده کسی متوجه نشده بود.
        LastAvgRanked AS (
            SELECT  Anbar, code, Rate,
                    ROW_NUMBER() OVER (PARTITION BY Anbar, code
                                        ORDER BY DATE_N DESC, tartib DESC, BARGAH DESC,
                                                 NUMBER DESC, ID DESC) AS rn
            FROM    LastAvgSource
        ),
        KartAnbar AS (
            SELECT  q.Anbar, q.code,
                    ROUND(q.Mand, 2) * ISNULL(la.Rate, f.FI_A) AS Mande
            FROM    AnbarQty q
            LEFT    JOIN LastAvgRanked la ON la.Anbar = q.Anbar AND la.code = q.code AND la.rn = 1
            LEFT    JOIN dbo.STUF_FSK  f  ON f.ANBAR = q.Anbar AND TRY_CAST(f.CODE AS BIGINT) = q.code
        ),
        Hesabdari AS (
            SELECT  am.Anbar, TRY_CAST(d.HES_T AS BIGINT) AS code,
                    SUM(d.BED) - SUM(d.BES) AS Mande
            FROM    dbo.DEED_DTL d
            JOIN    dbo.DEED_HED  h  ON h.N_S = d.N_S
            JOIN    dbo.CC_AnbarHes am ON am.HesKol = d.HES_K AND am.HesMoin = d.HES_M
            WHERE   h.DATE_S <= @DT2
            GROUP BY am.Anbar, TRY_CAST(d.HES_T AS BIGINT)
        ),
        -- تشخیص خودکارِ علتِ محتمل، تا اپراتور مجبور نباشد دستی SQL بزند:
        -- کدهایی که STUF_FSK موجودی اول دوره‌ی غیرصفر دارند ولی هیچ سند
        -- افتتاحیه‌ای زیر همان حساب (کل/معین/تفصیلی) در حسابداری ثبت
        -- نشده — دقیقاً همان الگویی که روی کد ۳۱۰۰/انبار۴ پیدا شد.
        -- این حالت را نمی‌شود خودکار اصلاح کرد (فقط تیم انبار/حسابداری
        -- می‌داند آن موجودی واقعی بوده یا نه)، پس فقط توضیح داده می‌شود.
        MissingOpening AS (
            SELECT DISTINCT am.Anbar, TRY_CAST(f.CODE AS BIGINT) AS code
            FROM    dbo.STUF_FSK f
            JOIN    dbo.CC_AnbarHes am ON am.Anbar = f.ANBAR
            WHERE   f.MOGODI_A <> 0
              AND   NOT EXISTS (
                        SELECT 1 FROM dbo.DEED_DTL d
                        JOIN   dbo.DEED_HED h ON h.N_S = d.N_S
                        WHERE  d.HES_K = am.HesKol AND d.HES_M = am.HesMoin
                          AND  TRY_CAST(d.HES_T AS BIGINT) = TRY_CAST(f.CODE AS BIGINT)
                          AND  d.SHARH LIKE N'%افتتاحيه%'
                    )
        ),
        -- جهتِ معکوسِ MissingOpening: سند افتتاحیه در حسابداری هست ولی
        -- کاردکس برای همان کالا/انبار موجودی اول دوره ندارد (MOGODI_A=0
        -- یا اصلاً ردیفی در STUF_FSK نیست). تا امروز فقط جهتِ اول تشخیص
        -- داده می‌شد و این حالت بدون هیچ توضیحی گزارش می‌شد.
        --
        -- روی داده‌ی واقعی (فروردین ۱۴۰۵، انبار ۸۰۷ «انبار محصول یزد»)
        -- سه کالا دقیقاً همین وضع را داشتند و مبلغ مغایرت مو‌به‌مو برابر
        -- سند افتتاحیه بود:
        --     ۲۸۸۲ → ۱۲,۶۰۷,۲۴۰   ۳۱۴۲ → ۲۵,۱۱۷,۰۶۸   ۳۳۴۲ → ۲۹,۲۷۹,۸۱۷
        -- مثل جهتِ اول، این هم خودکار قابل اصلاح نیست: فقط انبار/حسابداری
        -- می‌داند کدام سمت درست است.
        ExtraOpening AS (
            SELECT  DISTINCT am.Anbar, TRY_CAST(d.HES_T AS BIGINT) AS code
            FROM    dbo.DEED_DTL d
            JOIN    dbo.DEED_HED h ON h.N_S = d.N_S
            JOIN    dbo.CC_AnbarHes am ON am.HesKol = d.HES_K AND am.HesMoin = d.HES_M
            WHERE   d.SHARH LIKE N'%افتتاحيه%'
              AND   NOT EXISTS (
                        SELECT 1 FROM dbo.STUF_FSK f
                        WHERE  f.ANBAR = am.Anbar
                          AND  TRY_CAST(f.CODE AS BIGINT) = TRY_CAST(d.HES_T AS BIGINT)
                          AND  f.MOGODI_A <> 0
                    )
        )
        INSERT dbo.CC_Exception
            (RunId, StepCode, RuleCode, ExType, Severity, Anbar, Code, Amount, Description)
        SELECT  @RunId, 'S05', 'CHK-02', 2, 2,
                ISNULL(k.Anbar, hh.Anbar), ISNULL(k.code, hh.code),
                ISNULL(k.Mande, 0) - ISNULL(hh.Mande, 0),
                -- ⚠ علت، *اول* جمله می‌آید نه آخرش. قبلاً کلمه‌ی «افتتاحیه»
                -- ته یک جمله‌ی بلند بود و کاربر باید تا انتها می‌خواند تا
                -- بفهمد این مغایرت اصلاً از گردش ماه نیست. حالا اولین چیزی
                -- که بعد از نام انبار دیده می‌شود همین است.
                CONCAT(N'انبار ', ISNULL(k.Anbar, hh.Anbar),
                       N' (', ISNULL(a.NAMES, N'نامشخص'), N'): ',
                       CASE WHEN mo.code IS NOT NULL OR eo.code IS NOT NULL
                            THEN N'⚠ مغایرت مربوط به افتتاحیه است، نه گردش این ماه. '
                            ELSE N'' END,
                       N'کارت انبار ', FORMAT(ISNULL(k.Mande, 0), 'N0'),
                       N' در برابر حسابداری ', FORMAT(ISNULL(hh.Mande, 0), 'N0'),
                       CASE WHEN mo.code IS NOT NULL
                            THEN N' — موجودی اول دوره در کاردکس ثبت شده (STUF_FSK) ولی سند افتتاحیهٔ آن هرگز در حسابداری صادر نشده. تصمیم با انبار/حسابداری است؛ بازسازی خودکار درستش نمی‌کند.'
                            WHEN eo.code IS NOT NULL
                            THEN N' — سند افتتاحیه در حسابداری صادر شده ولی کاردکس موجودی اول دوره‌ای ندارد (STUF_FSK صفر است). مبلغ مغایرت معمولاً دقیقاً برابر همان سند افتتاحیه است. تصمیم با انبار/حسابداری است که کدام سمت درست است؛ بازسازی خودکار درستش نمی‌کند.'
                            ELSE N'' END)
        FROM    KartAnbar k
        FULL    OUTER JOIN Hesabdari hh ON hh.Anbar = k.Anbar AND hh.code = k.code
        LEFT    JOIN dbo.TCOD_ANBAR a ON a.CODE = ISNULL(k.Anbar, hh.Anbar)
        LEFT    JOIN MissingOpening mo ON mo.Anbar = ISNULL(k.Anbar, hh.Anbar) AND mo.code = ISNULL(k.code, hh.code)
        LEFT    JOIN ExtraOpening   eo ON eo.Anbar = ISNULL(k.Anbar, hh.Anbar) AND eo.code = ISNULL(k.code, hh.code)
        WHERE   ABS(ISNULL(k.Mande, 0) - ISNULL(hh.Mande, 0)) > 1
          -- پذیرش دائمی — نگاه کنید توضیح بالای CHK-01. برای همین دلیل
          -- این‌جا هم اضافه شد: مورد شناخته‌شده‌ی «موجودی اول دوره سند
          -- افتتاحیه ندارد» (MissingOpening) دقیقاً همان چیزی است که
          -- معمولاً با این دکمه پذیرفته می‌شود.
          AND   NOT EXISTS (SELECT 1 FROM dbo.CC_AcceptedException ae
                            WHERE ae.RuleCode = 'CHK-02' AND ae.IsActive = 1
                              AND (ae.Anbar IS NULL OR ae.Anbar = ISNULL(k.Anbar, hh.Anbar))
                              AND (ae.Code  IS NULL OR ae.Code  = ISNULL(k.code, hh.code)));
    END

    /* ─────────────────────────────────────────────────────────────
       CHK-13 — حواله با مقدار صفر

       ماده‌ای که در فرمول مقدار دارد ولی حواله‌اش صفر است، یعنی
       فرمول پس از صدور حواله ویرایش شده و خروج مواد بازسازی نشده.
       این همان چیزی است که برای کالای ۲۸۴۱ در ماه تیر رخ داد.
       ───────────────────────────────────────────────────────────── */
    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity,
         Anbar, Code, DocNumber, DocDate, Amount, Description)
    SELECT  DISTINCT @RunId, 'S05', 'CHK-13', 16, 2,
            i.ANBAR, CAST(i.CODE AS BIGINT), h.NUMBER, h.DATE_N, 0,
            N'حواله با مقدار صفر برای ماده‌ای که در فرمول ماه مقدار دارد'
    FROM    dbo.INVO_LST i
    JOIN    dbo.HEAD_LST h ON h.NUMBER = i.NUMBER AND h.TAG = i.TAG
    WHERE   h.TAG = 10
      AND   h.DATE_N BETWEEN @DT1 AND @DT2
      AND   ISNULL(i.MEGHK, 0) = 0
      AND   EXISTS (
                SELECT 1
                FROM   dbo.DTL_MANF d
                JOIN   dbo.HEAD_MANF hm ON hm.FNUMB = d.FNUMB AND hm.GHEYMAT = @Month
                WHERE  CAST(d.CODE AS BIGINT) = CAST(i.CODE AS BIGINT)
                  AND  d.MEGHk > 0);

    /* ─────────────────────────── خلاصه ─────────────────────────── */
    SELECT  e.RuleCode                                            AS قاعده,
            r.RuleName                                            AS عنوان,
            CASE e.Severity WHEN 2 THEN N'مسدودکننده'
                            ELSE N'هشدار' END                     AS شدت,
            COUNT(*)                                              AS تعداد
    FROM    dbo.CC_Exception e
    LEFT    JOIN dbo.CC_CheckRule r ON r.RuleCode = e.RuleCode
    WHERE   e.RunId = @RunId AND e.StepCode = 'S05' AND e.IsResolved = 0
    GROUP BY e.RuleCode, r.RuleName, e.Severity
    ORDER BY e.Severity DESC, e.RuleCode;
END
GO

/* رویه آزمایشی قدیمی که جای خود را به CC_sp_S00_Preflight داده است. */
DROP PROCEDURE IF EXISTS dbo.CC_sp_Preflight;
GO

PRINT N'رويه دروازه اعتبارسنجي ايجاد شد.';
GO
";
            TryExecuteCostCloseBatch(db, s05Gate,
                "CC_sp_S05_Gate",
                "اسکریپت‌های 10-schema.sql تا 13-chk04-and-autofix.sql را اول اجرا کنید.");

            // --- 35-product-anbar-derived.sql ---
            // عمداً پيش از موتور نرخ: رويه‌هاي آن به اين نما ارجاع مي‌دهند.
            // (SQL Server نامِ نما را موقع ساختِ رويه حل نمي‌کند، ولي
            //  ترتيبِ درست، خطاي زمانِ اجرا را هم منتفي مي‌کند.)
            string productAnbarView = @"
/* ═══════════════════════════════════════════════════════════════════
   انبار «محصول» — از واقعیت، نه فقط از تنظیمات

   تا اینجا «انبار محصولِ یک واحد» فقط یعنی ردیفی در CC_UnitAnbar با
   AnbarRole = 3. اگر کاربر انبار را به واحد وصل می‌کرد ولی نقشش را
   «سایر» می‌گذاشت، برگه‌های تولیدی که به همان انبار می‌رفتند در جذب
   هزینه‌ی تبدیل هیچ واحدی دیده نمی‌شدند و مانده‌ی ۷۵۱ کاذب می‌شد.

   تصمیم (تأیید صاحب پروژه): اتصالِ انبار⇄واحد از تنظیمات بیاید — چون
   جای دیگری وجود ندارد و از روی برگه قابل استنتاج نیست — ولی اینکه
   «آیا محصول اینجا می‌نشیند» از خودِ برگه‌های تولید خوانده شود. اگر
   برگه‌ی تولید محصول را در این انبار می‌ریزد، این انبارِ محصول است،
   هرچه در تنظیمات نوشته شده باشد.

   ⚠️ این تعریف کاملاً افزایشی است: هر انباری که قبلاً محصول حساب
      می‌شد، هنوز هم می‌شود. فقط انبارهایی اضافه می‌شوند که واقعاً
      برگه‌ی تولید می‌گیرند. پس هیچ محاسبه‌ی درستی از دست نمی‌رود.

   ⚠️ IsActive عمداً اینجا فیلتر نشده. بعضی از مصرف‌کننده‌های این نما
      قبلاً واحد غیرفعال را هم می‌دیدند و بعضی نه؛ اگر اینجا فیلتر
      می‌کردیم، رفتار دسته‌ی اول بی‌سروصدا عوض می‌شد. هرکس که به
      IsActive نیاز دارد، خودش CC_Unit را join می‌کند — همان‌طور که
      قبلاً می‌کرد.

   ⚠️ شواهدِ برگه بازه‌ی تاریخی ندارد: «هر وقت که بوده». اگر ماه‌به‌ماه
      حساب می‌شد، یک انبار در ماهی محصول بود و در ماهی نه، و نرخ‌ها
      بین دو ماه بی‌دلیل می‌پریدند.
   ═══════════════════════════════════════════════════════════════════ */

CREATE OR ALTER VIEW dbo.CC_vw_UnitProductAnbar
AS
    WITH ProdAnbar AS (
        /* انبارهایی که دست‌کم یک بار برگه‌ی تولید گرفته‌اند. یک بار
           محاسبه می‌شود و بعد به همه‌ی ردیف‌های CC_UnitAnbar وصل، نه
           اینکه برای هر ردیف جدا اسکن شود. */
        SELECT DISTINCT pl.ANBAR
        FROM   dbo.HEAD_LST h
        JOIN   dbo.INVO_LST pl ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
        WHERE  h.TAG = 9 AND pl.ANBAR IS NOT NULL
    )
    SELECT  ua.UnitId,
            ua.Anbar,
            /* ۰ = نقشش در تنظیمات «محصول» است، ۱ = از روی برگه‌ها
               استنتاج شده. برای گزارش و عیب‌یابی. */
            IsDerived = CAST(CASE WHEN ua.AnbarRole = 3 THEN 0 ELSE 1 END AS BIT)
    FROM    dbo.CC_UnitAnbar ua
    WHERE   ua.AnbarRole = 3
       OR   EXISTS (SELECT 1 FROM ProdAnbar p WHERE p.ANBAR = ua.Anbar);
GO
";
            TryExecuteCostCloseBatch(db, productAnbarView,
                "CC_vw_UnitProductAnbar",
                "اسکریپت 10-schema.sql را اول اجرا کنید (به CC_UnitAnbar نیاز دارد).");

            // --- 15-rate-engine-production.sql ---
            string rateEngine = @"
/* ═══════════════════════════════════════════════════════════════════
   مرحله ۴ — موتور نرخ، نسخه تولیدی

   تفاوت با نسخه آزمون بازگشتی (فایل 03):
     ۱) در DTL_MANF و HEAD_MANF می‌نویسد، نه فقط در CC_ItemCost
     ۲) هر تغییر در CC_FormulaChange ثبت می‌شود
     ۳) @RunId می‌گیرد و به سابقه اجرا وصل است
     ۴) S10 (تراز هزینه تبدیل) هم اینجاست

   ترتیب اجرا: S10 سپس S11
   چون ضریب تعدیل مستقل از نرخ مواد است، یک بار محاسبه کافی است
   و دیگر نیازی به قرار گرفتن داخل حلقه ندارد.

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر
   نصب فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

-- بدون این دو، S11 که در CC_ItemCost (ستون محاسباتی PERSISTED) DELETE/INSERT
-- می‌کند با خطای 1934 شکست می‌خورد.
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

/* ═══════════════════════════════════════════════════════════════════
   S07B — تخصیص دستمزد و سربار به تفکیک کالا، بر اساس ضریب جذب

   کاربر برای هر کالا یک «ضریب جذب دستمزد» دستی وارد می‌کند
   (dbo.CC_LaborAbsorptionRate — مثلاً بر مبنای وزن: کالای ۱ کیلوگرمی
   ضریب ۱، کالای ۲ کیلوگرمی ضریب ۲ و...، ولی مبنا هرچه کاربر بخواهد
   می‌تواند باشد) و اختیاراً یک «ضریب جذب سربار» مستقل (چون معیارِ
   درستِ سربار می‌تواند با دستمزد فرق کند؛ تأیید کاربر: «فعلاً از
   دستمزد براش مقدار بده» — یعنی وقتی ضریب سربار خالی است، همان ضریب
   دستمزد جایگزینش می‌شود). دستمزد/سربارِ واقعیِ هر واحد تولیدی
   (مثلاً یزد) — مستقیم از حساب ۷۵۱، فیلترشده با HES_M (کدِ کالای
   تولیدشده) به کدهایی که همان واحد تولید کرده (نگاه کنید توضیح پایین‌تر).

   ⚠️ فرمولِ نرخِ واحدِ هر کالا (تأیید صریحِ کاربر، منطقِ حسابداریِ
   صنعتی): نرخِ دستمزدِ هر واحدِ کالا باید با افزایشِ حجمِ تولیدِ
   همان کالا کاهش یابد — یعنی هرچه یک کالا بیشتر تولید شود، هزینه‌ی
   دستمزدِ همان مقدارِ ثابت روی تعدادِ بیشتری واحد جذب می‌شود، پس نرخِ
   هر واحدش کمتر می‌شود؛ نه این‌که نرخِ واحد ثابت بماند و فقط جمعِ کل
   با حجم بالا برود. فرمول دقیق:

       نرخِ واحدِ کالا = ضریبِ کالا ÷ (مجموعِ سادهٔ ضرایبِ همه‌ی
                          کالاهای تولیدشده‌ی همین واحد این ماه ×
                          مقدارِ تولیدِ خودِ همین کالا این ماه)
                          × دستمزدِ واقعیِ واحد

   نکته‌ی مهم: «مجموعِ ضرایب» اینجا سادهٔ (بدون وزن‌دهی به مقدار) است —
   هر کد فقط یک‌بار با ضریبِ خودش جمع می‌شود، نه ضریب×مقدارش (که نسخه‌ی
   قبلی این فایل بود و باعث می‌شد نرخِ واحد اصلاً به مقدارِ تولیدِ خودِ
   همان کالا وابسته نباشد — با تستِ واقعی روی کد ۱۷۸۶/آب‌پنیر کشف و
   تصحیح شد).

   ⚠️ رفتار ضریب خالی/صفر (تأیید کاربر، کد ۳۷۳ خرداد ۱۴۰۵ کشف شد):
   خالی (NULL) یعنی «هنوز بررسی نشده» — این کالا از تقسیم و از مخرج
   کسر کنار می‌ماند و مقدار فعلیِ IMBIBE_MANF/IMBIBE_SAR دست‌نخورده
   می‌ماند. صفرِ صریح (Coefficient=0) اما یعنی «کاربر عمداً این کالا
   را از جذب دستمزد کنار گذاشته» — IMBIBE_MANF/IMBIBE_SAR همین کالا
   صراحتاً صفر می‌شود (نه این‌که دست‌نخورده بماند)، وگرنه یک نرخِ
   قدیمیِ باقی‌مانده از زمانی که ضریب هنوز صفر نشده بود، برای همیشه
   به‌جا می‌ماند و کسی متوجه نمی‌شود.

   عمداً قبل از S07A اجرا می‌شود (SeqNo=72، بین S07=70 و S07A=75) تا
   محاسبه‌ی نرخ میانگین/تولید همان ماه از همین مقدار استفاده کند.

   ⚠️ عمداً کنار پلاگ اصلاحی S10 (تأیید کاربر): چون همین دستمزد/سربارِ
   واقعیِ ۷۵۱ مبنای تقسیم است، انتظار می‌رود ضریب k در S10 نزدیک ۱ در
   بیاید — S10 همچنان به‌عنوان یک لایه‌ی تطبیق نهایی (گرد کردن/موارد
   خاص) دست‌نخورده باقی می‌ماند، نه این‌که حذف شود.

   ⚠️ اصلاح (کد ۳۶۸/۲۰/... واحد یزد، خرداد ۱۴۰۵ کشف شد): اگر یک واحد
   اصلاً نگاشت حساب دستمزد/سربار (CC_UnitAcc.CostKind) نداشته باشد،
   @actWage/@actOh همیشه صفر می‌ماند — بدون گارد، فرمول کالاهای
   ضریب‌دار همین واحد صفر می‌شدند (نابودیِ واقعیِ داده، نه خطای
   بی‌ضرر). حالا وقتی واقعی صفر است ولی کالایی با ضریب هست، هیچ‌کاری
   نمی‌کنیم و فقط هشدار می‌دهیم.

   ⚠️ کالای هم‌زمان چندواحدی (تأیید کاربر، کد ۳۷۳ خرداد ۱۴۰۵ کشف شد):
   HEAD_MANF فقط یک ردیف به‌ازای (CODE, GHEYMAT) دارد — نمی‌تواند
   هم‌زمان نرخ دو واحد را نگه دارد. اگر یک کد در چند واحد تولید شود
   (مثلاً کد ۳۷۳: عمدتاً انبار ۳/واحد اصلی، ولی کمی هم انبار ۸۰۸/یزد)
   و دو واحد برای همان فرمول نرخ‌های متفاوت پیشنهاد بدهند، دیگر
   به‌صورت کورسر (که هرکدام آخر اجرا شود بی‌سروصدا آن یکی را رونویسی
   می‌کرد) پیش نمی‌رویم؛ به‌جایش همه‌ی واحدها یک‌جا (Set-based) پردازش
   می‌شوند، پیشنهادِ هر واحد برای هر فرمول جمع‌آوری می‌شود، و فقط اگر
   پیشنهادها برابر باشند (یا فقط یک واحد پیشنهاد داده باشد) اعمال
   می‌شود؛ در صورت تعارض، هیچ‌کدام اعمال نمی‌شود و فقط هشدار ثبت
   می‌شود.
   ═══════════════════════════════════════════════════════════════════ */
CREATE OR ALTER PROCEDURE dbo.CC_sp_S07B_SyncLaborRate
    @RunId INT, @Month INT, @DT1 BIGINT, @DT2 BIGINT
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @Total INT = 0;

    -- ۱) دستمزد/سربارِ واقعیِ هر واحد.
    --
    -- ⚠️ اصلاح (تأیید کاربر: «تو داری دستمزد کارخونه را زیاد میزنی که
    -- در ۷۵۱ خودشو نشون میده»): قبلاً این عدد از خودِ حساب ۷۵۱ (تفصیلی
    -- ۹۹۹۹۹۹۹۹) می‌آمد — ولی ۷۵۱ خودش نتیجه‌ی همین فرمول‌هاست (هر برگه‌ی
    -- ورود کالا به انبار، با نرخِ IMBIBE_MANFِ همان لحظه، به ۷۵۱ می‌زند)؛
    -- یعنی اگر نرخِ قبلی زیاد بوده، ۷۵۱ هم زیاد شده و دوباره از رویِ آن
    -- نرخِ بعدی ساختن یعنی تکرارِ همان خطا (حلقه‌ی خودتغذیه). منبعِ
    -- مستقل و واقعی همان چیزی است که S10 هم زیرِ عنوانِ «واقعی» استفاده
    -- می‌کند: CC_UnitAcc (حساب‌های ۷۱۱-۷۴۵ و مشابه، طبقِ تنظیماتِ کاربر)،
    -- نه ۷۵۱.
    SELECT  m.UnitId,
            ISNULL(SUM(CASE WHEN m.CostKind = 1 THEN t.Amount * m.Ratio ELSE 0 END), 0) AS ActWage,
            ISNULL(SUM(CASE WHEN m.CostKind = 2 THEN t.Amount * m.Ratio ELSE 0 END), 0) AS ActOh
    INTO    #UnitActual
    FROM    dbo.CC_UnitAcc m
    CROSS   APPLY (
                SELECT SUM(d.BED) - SUM(d.BES) AS Amount
                FROM   dbo.DEED_DTL d
                JOIN   dbo.DEED_HED hd ON hd.N_S = d.N_S
                WHERE  hd.DATE_S BETWEEN @DT1 AND @DT2
                  AND  d.HES_K = m.HesKol
                  AND  (m.HesMoin    IS NULL OR d.HES_M = m.HesMoin)
                  AND  (m.HesTafsili IS NULL OR d.HES_T = m.HesTafsili)
            ) t
    WHERE   m.IsActive = 1
    GROUP BY m.UnitId;

    -- ۲) مقدارِ کلِ تولیدِ همین ماه به‌تفکیکِ (واحد، کد)، به‌همراه ضریبِ
    --    وزنِ هر واحدِ MEGHk (کاربر: «مقدار ممکنه وزن نباشه مثلا ۱۸۰
    --    گرم باشه و تعداد زیاد» — یعنی MEGHk خام برای کالاهایی که با
    --    «عدد/بسته» شمرده می‌شوند با کالاهایی که با «کیلوگرم» شمرده
    --    می‌شوند قابلِ‌جمع نیست). WeightFactor از dbo.stuf_def_nfani.
    --    COLN6 می‌آید — همان ستونی که در گزارشِ KALAS خودِ کاربر با
    --    `SUM(CAST(COLN6 AS FLOAT)*MEGHk)` به‌عنوان «وزن» جمع می‌زند
    --    (مثلاً پنیر ۱۸۰گرمی → COLN6=۰.۱۸). وقتی این ستون خالی/غیرِعددی
    --    است یا صفر/منفی، ۱ فرض می‌شود (یعنی MEGHk خودش از قبل واحدِ
    --    وزنی است، مثلِ کالاهای کیلوگرمی که COLN6=۱ دارند).
    SELECT  cua.UnitId, hm.CODE, SUM(pl.MEGHK) AS Qty,
            MAX(ISNULL(NULLIF(TRY_CAST(nf.COLN6 AS FLOAT), 0), 1)) AS WeightFactor
    INTO    #CodeQty
    FROM    dbo.HEAD_LST  h
    JOIN    dbo.INVO_LST  pl  ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
    JOIN    dbo.HEAD_MANF hm  ON hm.FNUMB  = TRY_CAST(pl.N_KOL AS INT) AND hm.GHEYMAT = @Month
    JOIN    dbo.CC_vw_UnitProductAnbar cua ON cua.Anbar = pl.ANBAR
    JOIN    dbo.CC_Unit   u   ON u.UnitId  = cua.UnitId AND u.IsActive = 1
    LEFT    JOIN dbo.stuf_def_nfani nf ON nf.CODE = hm.CODE
    WHERE   h.TAG = 9 AND h.DATE_N BETWEEN @DT1 AND @DT2
    GROUP BY cua.UnitId, hm.CODE;

    -- مجموعِ وزنیِ ضرایب هر واحد در همین ماه — Σ(ضریب × مقدار ×
    -- ضریبِ‌وزن)، فقط کالاهایی که کاربر برایشان ضریب صریحِ غیرصفر ثبت
    -- کرده. این «مخرجِ مشترک» است: باعث می‌شود نرخِ هر کالا فقط تابعِ
    -- ضریبِ خودش باشد (نه مقدارِ تولیدش)، ولی جمعِ دستمزدِ همه‌ی
    -- کالاها با دستمزدِ واقعی برابر بماند (نگاه کنید توضیحِ فرمولِ
    -- پایین‌تر). ضریب سربارِ مؤثر = ISNULL(OverheadCoefficient, Coefficient).
    SELECT  cq.UnitId,
            ISNULL(SUM(r.Coefficient * cq.Qty * cq.WeightFactor), 0) AS TotalWeight,
            ISNULL(SUM(CASE WHEN ISNULL(r.OverheadCoefficient, r.Coefficient) <> 0
                             THEN ISNULL(r.OverheadCoefficient, r.Coefficient) * cq.Qty * cq.WeightFactor
                             ELSE 0 END), 0) AS TotalWeightOh
    INTO    #UnitWeight
    FROM    #CodeQty cq
    JOIN    dbo.CC_LaborAbsorptionRate r ON r.CODE = cq.CODE AND r.UnitId = cq.UnitId AND r.IsFixed = 0
    WHERE   r.Coefficient IS NOT NULL AND r.Coefficient <> 0
    GROUP BY cq.UnitId;

    -- ⚠️ کالاهای «کارمزدی» (IsFixed=1) از استخرِ تقسیم‌شونده کسر می‌شوند
    -- (تأیید صریحِ کاربر): نرخِ این کالاها ثابت می‌ماند و دست نمی‌خورد،
    -- ولی خودشان هم بخشی از دستمزدِ واقعیِ حسابِ ۷۵۱ را مصرف کرده‌اند —
    -- اگر همین سهم از دستمزدِ واقعی کسر نشود، بقیه‌ی کالاها (که ضریب
    -- دارند) کلِ دستمزدِ واقعی را بینِ خودشان تقسیم می‌کنند، درحالی‌که
    -- کالاهای کارمزدی هم جداگانه دستمزدِ ثابتِ خودشان را نگه داشته‌اند —
    -- یعنی جمعِ کلِ دستمزدِ همه‌ی کالاها بیشتر از دستمزدِ واقعی می‌شود.
    -- پس دستمزد/سربارِ باقی‌مانده برای تقسیم = دستمزدِ واقعی − Σ(مقدار
    -- تولیدِ هر کالای کارمزدی × نرخِ ثابتِ فعلی‌اش).
    SELECT  r.UnitId,
            ISNULL(SUM(q.Qty * hm.IMBIBE_MANF), 0) AS FixedWage,
            ISNULL(SUM(q.Qty * hm.IMBIBE_SAR),  0) AS FixedOh
    INTO    #FixedTotals
    FROM    dbo.CC_LaborAbsorptionRate r
    JOIN    #CodeQty q  ON q.UnitId = r.UnitId AND q.CODE = TRY_CAST(r.CODE AS BIGINT)
    JOIN    dbo.HEAD_MANF hm ON hm.CODE = r.CODE AND hm.GHEYMAT = @Month
    WHERE   r.IsFixed = 1
    GROUP BY r.UnitId;

    -- هشدار صفر بودن واقعی وقتی وزنی هست — ماجرای یزد/خرداد که باعث
    -- شد این گارد اضافه شود.
    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message)
    SELECT @RunId, 'S07B', 2,
           CONCAT(N'واحد ', w.UnitId, N': دستمزد واقعی این واحد (طبق CC_UnitAcc) صفر آمد (احتمالاً نگاشتِ حساب‌ها برای این واحد ناقص است یا هیچ کدی توسط این واحد در این ماه تولید نشده) — تقسیم دستمزد رد شد تا IMBIBE_MANF صفر نشود.')
    FROM   #UnitWeight w
    LEFT   JOIN #UnitActual a ON a.UnitId = w.UnitId
    WHERE  w.TotalWeight <> 0 AND ISNULL(a.ActWage, 0) = 0;

    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message)
    SELECT @RunId, 'S07B', 2,
           CONCAT(N'واحد ', w.UnitId, N': سربار واقعی این واحد (طبق CC_UnitAcc، CostKind=2) صفر آمد (احتمالاً برای این واحد نگاشتِ سربار تعریف نشده یا هیچ کدی توسط این واحد در این ماه تولید نشده) — تقسیم سربار رد شد تا IMBIBE_SAR صفر نشود.')
    FROM   #UnitWeight w
    LEFT   JOIN #UnitActual a ON a.UnitId = w.UnitId
    WHERE  w.TotalWeightOh <> 0 AND ISNULL(a.ActOh, 0) = 0;

    -- هشدار وقتی سهمِ کالاهای کارمزدی از دستمزدِ واقعی بیشتر است —
    -- یعنی چیزی در نرخِ ثابتِ آن‌ها یا در خودِ دستمزدِ واقعی مشکوک
    -- است؛ باقی‌مانده منفی می‌شد، پس تقسیم برای بقیه‌ی کالاها هم رد
    -- شد (نه فقط صفر شدنِ کارمزدی‌ها، که اصلاً دست‌نخورده‌اند).
    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message)
    SELECT @RunId, 'S07B', 2,
           CONCAT(N'واحد ', a.UnitId, N': مجموعِ دستمزدِ کالاهای کارمزدی (', FORMAT(ft.FixedWage, 'N0'),
                  N') از دستمزدِ واقعیِ کلِ واحد (', FORMAT(a.ActWage, 'N0'),
                  N') بیشتر است — تقسیمِ دستمزد برای بقیه‌ی کالاها رد شد.')
    FROM   #UnitActual a
    JOIN   #FixedTotals ft ON ft.UnitId = a.UnitId
    WHERE  a.ActWage - ft.FixedWage <= 0 AND ft.FixedWage <> 0;

    -- هشدار: کالایی که این ماه تولید شده ولی هیچ سطری در
    -- CC_LaborAbsorptionRate ندارد.
    --
    -- ⚠️ چرا لازم است: JOIN به CC_LaborAbsorptionRate در ساخت #Proposals
    -- (پایین) از نوع INNER است، پس چنین کالایی اصلاً وارد محاسبه نمی‌شود و
    -- IMBIBE_MANF/IMBIBE_SAR فرمولش روی مقدار قبلی — معمولاً صفر — می‌ماند.
    -- تا امروز این حالت هیچ خطا و هیچ هشداری نمی‌داد، پس فقط وقتی کشف
    -- می‌شد که کسی دستی سراغ خودِ فرمول برود.
    --
    -- نمونه‌ی واقعی: کد ۳۱۷۰ «پنیر پیتزا موزارلا ۱ کیلویی نازلی»، فرمول
    -- ۸۲۶۰۳۱۶۸۸ مرداد ۱۴۰۵ — هر دو نرخ صفر، بدون هیچ نشانه‌ای.
    --
    -- عمداً فقط هشدار است نه خطا: نبودِ ضریب برای کالای تازه طبیعی است و
    -- نباید جلوی بستنِ ماه را بگیرد؛ فقط باید دیده شود.
    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message)
    SELECT @RunId, 'S07B', 2,
           CONCAT(N'کالای ', cq.CODE, N' «', ISNULL(sd.NAME, N'؟'), N'» در واحد ', cq.UnitId,
                  N' این ماه تولید شده ولی ضریب جذب دستمزد/سربار برایش تعریف نشده — ',
                  N'دستمزد و سربار فرمولش دست‌نخورده ماند. ',
                  N'از بخش «نرخ جذب دستمزد» ضریبش را ثبت کنید.')
    FROM   #CodeQty cq
    LEFT   JOIN dbo.STUF_DEF sd ON sd.CODE = cq.CODE
    WHERE  NOT EXISTS (SELECT 1 FROM dbo.CC_LaborAbsorptionRate r
                       WHERE r.CODE = cq.CODE AND r.UnitId = cq.UnitId);

    -- ۳) پیشنهادِ نرخ هر (واحد، فرمول) این ماه (تأیید کاربر: نرخِ پایه
    --    = دستمزدِ واقعی ÷ مجموعِ وزنی، بعد در ضریب و وزنِ خودِ کالا
    --    ضرب می‌شود — نه تقسیم بر مقدارِ تولیدِ خودِ کالا. نتیجه: دو
    --    کالای هم‌ضریب/هم‌وزن نرخِ واحدِ یکسان می‌گیرند، ولی چون نرخ در
    --    مقدار ضرب می‌شود، جمعِ دستمزدشان به‌نسبتِ تولید فرق می‌کند):
    --      IsFixed=1        → NULL (کارمزدی، هرگز دست نمی‌خورد)
    --      Coefficient=0    → 0    (کاربر عمداً کنار گذاشته)
    --      Coefficient=NULL → NULL (هنوز بررسی نشده، دست نمی‌خورد)
    --      باقی‌ماندهٔ واقعی (پس از کسرِ سهمِ کارمزدی‌ها) صفر/منفی، یا
    --      مقدارِ خودِ کالا صفر → NULL (نرخ ناقص می‌شد، دست نمی‌خورد —
    --                                  هشدار بالا)
    --      وگرنه            → باقی‌ماندهٔ واقعی × ضریب × ضریبِ‌وزنِ خودِ
    --                          کالا ÷ مجموعِ وزنی
    ;WITH ThisMonthFormula AS (
        SELECT DISTINCT hm.FNUMB, hm.CODE, cua.UnitId
        FROM   dbo.HEAD_LST h
        JOIN   dbo.INVO_LST pl ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
        JOIN   dbo.HEAD_MANF hm ON hm.FNUMB = TRY_CAST(pl.N_KOL AS INT) AND hm.GHEYMAT = @Month
        JOIN   dbo.CC_vw_UnitProductAnbar cua ON cua.Anbar = pl.ANBAR
        JOIN   dbo.CC_Unit u ON u.UnitId = cua.UnitId AND u.IsActive = 1
        WHERE  h.TAG = 9 AND h.DATE_N BETWEEN @DT1 AND @DT2
    )
    SELECT  f.FNUMB, f.CODE, f.UnitId,
            CASE WHEN r.IsFixed = 1                                      THEN NULL
                 WHEN r.Coefficient = 0                                  THEN 0
                 WHEN r.Coefficient IS NULL                              THEN NULL
                 WHEN ISNULL(a.ActWage, 0) - ISNULL(ft.FixedWage, 0) <= 0
                      OR ISNULL(w.TotalWeight, 0) = 0 OR ISNULL(q.Qty, 0) = 0 THEN NULL
                 ELSE (a.ActWage - ISNULL(ft.FixedWage, 0)) * r.Coefficient * q.WeightFactor / w.TotalWeight
            END AS ProposedWage,
            CASE WHEN r.IsFixed = 1                                      THEN NULL
                 WHEN ISNULL(r.OverheadCoefficient, r.Coefficient) = 0    THEN 0
                 WHEN ISNULL(r.OverheadCoefficient, r.Coefficient) IS NULL THEN NULL
                 WHEN ISNULL(a.ActOh, 0) - ISNULL(ft.FixedOh, 0) <= 0
                      OR ISNULL(w.TotalWeightOh, 0) = 0 OR ISNULL(q.Qty, 0) = 0 THEN NULL
                 ELSE (a.ActOh - ISNULL(ft.FixedOh, 0)) * ISNULL(r.OverheadCoefficient, r.Coefficient) * q.WeightFactor / w.TotalWeightOh
            END AS ProposedOh
    INTO    #Proposals
    FROM    ThisMonthFormula f
    JOIN    dbo.CC_LaborAbsorptionRate r ON r.CODE = f.CODE AND r.UnitId = f.UnitId
    LEFT    JOIN #UnitActual a ON a.UnitId = f.UnitId
    LEFT    JOIN #UnitWeight w ON w.UnitId = f.UnitId
    LEFT    JOIN #CodeQty   q ON q.UnitId = f.UnitId AND q.CODE = f.CODE
    LEFT    JOIN #FixedTotals ft ON ft.UnitId = f.UnitId;

    DELETE FROM #Proposals WHERE ProposedWage IS NULL AND ProposedOh IS NULL;

    -- ۴) تعارض بین واحدها روی یک فرمولِ مشترک (کد چندواحدی): اگر
    --    پیشنهادهای واحدهای مختلف برای همین فرمول فرق کنند، هیچ‌کدام
    --    اعمال نمی‌شود و فقط هشدار ثبت می‌شود — دستمزد/سربار جداگانه
    --    بررسی می‌شوند چون ممکن است فقط یکی از این دو تعارض داشته باشد.
    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message)
    SELECT @RunId, 'S07B', 2,
           CONCAT(N'کالای ', CODE, N' هم‌زمان در چند واحد تولید می‌شود و ضریب دستمزدشان به نرخ‌های متفاوت می‌رسد (',
                  FORMAT(MinW, 'N2'), N' در برابر ', FORMAT(MaxW, 'N2'),
                  N') — چون فرمول این کالا فقط یک نرخ می‌تواند داشته باشد، دستمزدش دست‌نخورده ماند.')
    FROM   (SELECT FNUMB, CODE, MIN(ProposedWage) AS MinW, MAX(ProposedWage) AS MaxW, COUNT(*) AS N
            FROM   #Proposals WHERE ProposedWage IS NOT NULL GROUP BY FNUMB, CODE) wa
    WHERE  wa.N > 1 AND ABS(wa.MaxW - wa.MinW) > 0.01;

    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message)
    SELECT @RunId, 'S07B', 2,
           CONCAT(N'کالای ', CODE, N' هم‌زمان در چند واحد تولید می‌شود و ضریب سربارشان به نرخ‌های متفاوت می‌رسد (',
                  FORMAT(MinO, 'N2'), N' در برابر ', FORMAT(MaxO, 'N2'),
                  N') — چون فرمول این کالا فقط یک نرخ می‌تواند داشته باشد، سربارش دست‌نخورده ماند.')
    FROM   (SELECT FNUMB, CODE, MIN(ProposedOh) AS MinO, MAX(ProposedOh) AS MaxO, COUNT(*) AS N
            FROM   #Proposals WHERE ProposedOh IS NOT NULL GROUP BY FNUMB, CODE) oa
    WHERE  oa.N > 1 AND ABS(oa.MaxO - oa.MinO) > 0.01;

    -- ۵) اعمال — فقط جایی که تعارضی نیست (تک‌واحدی، یا همه‌ی واحدها
    --    یک نرخ پیشنهاد داده‌اند).
    DECLARE @WageRows INT = 0, @OhRows INT = 0;

    UPDATE hm
       SET hm.IMBIBE_MANF = wa.MinW
    FROM   dbo.HEAD_MANF hm
    JOIN   (SELECT FNUMB, CODE, MIN(ProposedWage) AS MinW, MAX(ProposedWage) AS MaxW
            FROM   #Proposals WHERE ProposedWage IS NOT NULL GROUP BY FNUMB, CODE) wa
           ON wa.FNUMB = hm.FNUMB AND wa.CODE = hm.CODE
    WHERE  hm.GHEYMAT = @Month
      AND  ABS(wa.MaxW - wa.MinW) <= 0.01;

    SET @WageRows = @@ROWCOUNT;
    SET @Total   += @WageRows;

    UPDATE hm
       SET hm.IMBIBE_SAR = oa.MinO
    FROM   dbo.HEAD_MANF hm
    JOIN   (SELECT FNUMB, CODE, MIN(ProposedOh) AS MinO, MAX(ProposedOh) AS MaxO
            FROM   #Proposals WHERE ProposedOh IS NOT NULL GROUP BY FNUMB, CODE) oa
           ON oa.FNUMB = hm.FNUMB AND oa.CODE = hm.CODE
    WHERE  hm.GHEYMAT = @Month
      AND  ABS(oa.MaxO - oa.MinO) <= 0.01;

    SET @OhRows = @@ROWCOUNT;

    -- ⚠️ قبلاً @Total = @WageRows + @OhRows بود — چون تقریباً هر فرمول
    -- هم‌زمان هم دستمزدش هم سربارش آپدیت می‌شود، این عدد هر فرمول را
    -- دوبار می‌شمرد (مثلاً ۹۴+۹۴=۱۸۸ برای ۹۴ فرمولِ واقعی) و در پیام
    -- «X فرمول به‌روزرسانی شد» (RateEngineSteps.cs) گمراه‌کننده بود.
    -- حالا @Total = تعدادِ فرمولِ یکتایی که حداقل یکی از دو مقدارش
    -- عوض شده، مطابق همان (FNUMB, CODE)ای که در دو UPDATE بالا هدف
    -- قرار گرفت.
    SELECT @Total = COUNT(*)
    FROM (
        SELECT FNUMB, CODE
        FROM   (SELECT FNUMB, CODE, MIN(ProposedWage) AS MinW, MAX(ProposedWage) AS MaxW
                FROM   #Proposals WHERE ProposedWage IS NOT NULL GROUP BY FNUMB, CODE) wa
        WHERE  ABS(wa.MaxW - wa.MinW) <= 0.01
        UNION
        SELECT FNUMB, CODE
        FROM   (SELECT FNUMB, CODE, MIN(ProposedOh) AS MinO, MAX(ProposedOh) AS MaxO
                FROM   #Proposals WHERE ProposedOh IS NOT NULL GROUP BY FNUMB, CODE) oa
        WHERE  ABS(oa.MaxO - oa.MinO) <= 0.01
    ) touched;

    -- ⚠️ قبلاً فقط در حالت هشدار/تعارض چیزی در CC_RunLog ثبت می‌شد —
    -- یک اجرای موفقِ بی‌مشکل هیچ ردی در لاگ اجرا نمی‌گذاشت (تأیید
    -- کاربر: «لاگ نمی‌زنه»). حالا همیشه یک خلاصه ثبت می‌شود، عیناً
    -- سبکِ لاگِ S10.
    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message)
    VALUES (@RunId, 'S07B', 1,
            CONCAT(N'دستمزد ', @WageRows, N' فرمول و سربار ', @OhRows, N' فرمول به‌روزرسانی شد (', @Total, N' فرمولِ یکتا).'));

    DROP TABLE #UnitActual;
    DROP TABLE #CodeQty;
    DROP TABLE #UnitWeight;
    DROP TABLE #FixedTotals;
    DROP TABLE #Proposals;

    SELECT @Total AS Value;
END
GO

/* ═══════════════════════════════════════════════════════════════════
   S10 — تراز هزینه تبدیل به تفکیک واحد تولیدی

   جذب‌شده = Σ (مقدار تولید × نرخ جذب فرمول)
   واقعی   = Σ (مانده سرفصل × ضریب سهم)   طبق CC_UnitAcc
   ضریب    = واقعی ÷ جذب‌شده

   کنترل متقابل: به شرط صفر بودن کار در جریان، جذب باید با
   گردش بستانکار حساب کالای در جریان ساخت (CC_sp_WipKol؛ یزد ۷۵۱)
   با تفصیلی 99999999 برابر باشد.
   ═══════════════════════════════════════════════════════════════════ */
CREATE OR ALTER PROCEDURE dbo.CC_sp_S10_BalanceConversion
    @RunId INT,
    @Month TINYINT,
    @DT1   BIGINT,
    @DT2   BIGINT,
    @WhatIf BIT = 0
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    DECLARE @TafDastmozd BIGINT = 99999999;   -- دستمزد (و روي اين پايگاه‌داده: سربار هم همين‌جا)
    DECLARE @TafSarbar   BIGINT = 99999998;   -- سربار، فقط وقتي نصب از دستمزد جدايش کرده باشد
    DECLARE @UnitId INT, @SplitMode TINYINT;
    DECLARE @KolWip INT;                       -- کالاي در جريان ساخت؛ قبلاً ۷۵۱ ِ ثابت (12-procedures-phase1.sql)
    EXEC dbo.CC_sp_WipKol @KolWip OUTPUT;

    -- تشخيص واحد از روي دپارتمان کنار گذاشته شد: دپارتمان را اپراتور دستي
    -- روي برگه مي‌زند و اشتباه تايپي رايج است. ملاک مطمئن، انباري است که
    -- محصول توليدشده وارد آن مي‌شود — نماي CC_vw_UnitProductAnbar، که هم
    -- نقشِ «محصول» در تنظيمات را مي‌پذيرد و هم انباري که واقعاً برگه‌ي
    -- توليد مي‌گيرد (فايل ۳۵)
    -- — همان چيزي که در تنظيمات واحدها از قبل تعريف شده و کاربر تأييد
    -- کرد بايد ملاک باشد (نه Depatman). CHK-16 (S00) از قبل هر انباري که
    -- برگه توليد دارد ولي به هيچ واحدي وصل نيست را هشدار مي‌دهد.
    --
    -- ريسک مشابهِ حالت قبلي (Depatman=NULL تکراري) اينجا اين است: اگر يک
    -- انبارِ «محصول» به بيش از يک واحد فعال وصل باشد، هر دو دقيقاً همان
    -- برگه‌ها را پردازش مي‌کنند و چون اين حلقه IMBIBE_MANF/IMBIBE_SAR را
    -- مستقيماً در HEAD_MANF ويرايش مي‌کند، واحد دوم رويِ مقدارِ از‌قبل‌
    -- تعديل‌شده‌ي واحد اول دوباره ضريب مي‌زند — فرمول‌ها خراب مي‌شوند.
    IF EXISTS (
        SELECT ua.Anbar
        FROM   dbo.CC_vw_UnitProductAnbar ua
        JOIN   dbo.CC_Unit      u  ON u.UnitId = ua.UnitId AND u.IsActive = 1
        GROUP  BY ua.Anbar
        HAVING COUNT(DISTINCT ua.UnitId) > 1
    )
    BEGIN
        RAISERROR(N'يک انبار محصول (نقش «محصول») به بيش از يک واحد توليدي فعال وصل است؛ اين باعث پردازش دوباره‌ي همان برگه‌ها و خراب شدن فرمول‌ها مي‌شود. نگاشت انبار⇄واحد را در تنظیمات اصلاح کنيد.', 16, 1);
        RETURN;
    END

    DELETE dbo.CC_ConversionCost WHERE RunId = @RunId;
    DELETE dbo.CC_Exception WHERE RunId = @RunId AND StepCode = 'S10' AND RuleCode = 'CHK-08';

    DECLARE cUnit CURSOR LOCAL FAST_FORWARD FOR
        SELECT UnitId, SplitMode
        FROM   dbo.CC_Unit WHERE IsActive = 1 ORDER BY SeqNo;

    OPEN cUnit;
    FETCH NEXT FROM cUnit INTO @UnitId, @SplitMode;

    WHILE @@FETCH_STATUS = 0
    BEGIN
        ---- ۱) جذب‌شده از برگه‌هاي توليد اين واحد (بر اساس انبار محصول)
        DECLARE @absWage FLOAT, @absOh FLOAT;

        -- کالاهای کارمزدی از این جمع کنار می‌مانند (تأیید کاربر): نرخِ
        -- S07B هم دقیقاً همین کار را می‌کند — دستمزدِ واقعیِ CC_UnitAcc
        -- را منهایِ سهمِ کارمزدی‌ها بین بقیه تقسیم می‌کند؛ پس «جذب‌شده»
        -- باید همان محدوده (فقط غیرکارمزدی) را داشته باشد تا با «واقعی»
        -- (که حالا S07B هم از همین CC_UnitAcc می‌گیرد، نه از ۷۵۱) در یک
        -- پاس دقیقاً جفت شود، بدون نیاز به همگراییِ چندمرحله‌ای.
        SELECT  @absWage = ISNULL(SUM(pl.MEGHK * ISNULL(hm.IMBIBE_MANF,0)), 0),
                @absOh   = ISNULL(SUM(pl.MEGHK * ISNULL(hm.IMBIBE_SAR ,0)), 0)
        FROM    dbo.HEAD_LST  h
        JOIN    dbo.INVO_LST  pl ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
        JOIN    dbo.HEAD_MANF hm ON hm.FNUMB  = TRY_CAST(pl.N_KOL AS INT)
                                AND hm.GHEYMAT = @Month
        WHERE   h.TAG = 9 AND h.DATE_N BETWEEN @DT1 AND @DT2
          AND   pl.ANBAR IN (SELECT Anbar FROM dbo.CC_vw_UnitProductAnbar
                              WHERE UnitId = @UnitId)
          AND   NOT EXISTS (
                    SELECT 1 FROM dbo.CC_LaborAbsorptionRate fx
                    WHERE fx.UnitId = @UnitId AND fx.CODE = hm.CODE AND fx.IsFixed = 1
                );

        DECLARE @absTotal FLOAT = @absWage + @absOh;

        ---- ۲) کنترل متقابل با حساب ۷۵۱، به تفکيک واحد و به تفکيک دستمزد/سربار
        -- HES_M روي اين رديف‌ها کدِ خودِ کالاي توليدشده است (نه يک معينِ
        -- عمومي) — کاربر تأييد کرد و مستقيماً تست شد: تمام HES_M هاي اين
        -- تفصيلي دقيقاً با STUF_DEF.CODE مطابقت دارند. پس مي‌شود دقيقاً
        -- همان مجموعه کدهايي را که اين واحد در همين بازه توليد کرده
        -- (زيرکوئري پايين، عيناً منطق جذب‌شده در بالا) فيلتر کرد و مانده
        -- ۷۵۱ را per-واحد گرفت، نه فقط جمع کل شرکت.
        --
        -- ⚠️ @TafSarbar (سربار، ۹۹۹۹۹۹۹۸) روي اين پايگاه‌داده استفاده
        -- نمي‌شود — همه‌ي دستمزد و سربار زير همان @TafDastmozd (۹۹۹۹۹۹۹۹)
        -- ثبت مي‌شوند (کاربر تأييد کرد). ولي روي نصب‌هاي ديگر ممکن است
        -- اين دو را جدا کنند؛ اگر اينجا فقط @TafDastmozd را چک مي‌کرديم،
        -- روي چنان پايگاه‌داده‌اي سهمِ سربار از مانده ۷۵۱ اصلاً ديده
        -- نمي‌شد و کنترل CHK-08 دقيقاً به‌اندازه‌ي سربار غلط مي‌شد. پس هر
        -- دو تفصيلي را جدا جمع مي‌زنيم؛ هر کدام که در اين پايگاه‌داده
        -- خالي باشد صفر مي‌ماند و به کنترل کل آسيبي نمي‌زند.
        --
        -- ⚠️ اصلاح (تأیید کاربر، کد ۳۷۳ خرداد ۱۴۰۵ کشف شد، عیناً همان
        -- تصحیح در S07B بالاتر): وقتی یک کد هم‌زمان در چند واحد تولید
        -- می‌شود، IN ساده مبلغِ کامل ۷۵۱ آن کد را به هر واحدی که کد را
        -- تولید کرده کامل می‌افزود (دوبارشماری در CHK-08). حالا مبلغ هر
        -- کد به نسبتِ سهمِ مقداریِ (MEGHK) این واحد از کل تولید همان کد
        -- در همین ماه تقسیم می‌شود.
        DECLARE @absWipWage FLOAT, @absWipOh FLOAT, @absWip FLOAT;

        ;WITH CodeAmt AS (
            SELECT  TRY_CAST(d.HES_M AS BIGINT) AS CODE,
                    SUM(CASE WHEN d.HES_T = @TafDastmozd THEN d.BES - d.BED ELSE 0 END) AS WageAmt,
                    SUM(CASE WHEN d.HES_T = @TafSarbar   THEN d.BES - d.BED ELSE 0 END) AS OhAmt
            FROM    dbo.DEED_DTL d
            JOIN    dbo.DEED_HED hd ON hd.N_S = d.N_S
            WHERE   d.HES_K = @KolWip AND d.HES_T IN (@TafDastmozd, @TafSarbar)
              AND   hd.DATE_S BETWEEN @DT1 AND @DT2
            GROUP BY TRY_CAST(d.HES_M AS BIGINT)
        ),
        CodeQty AS (
            SELECT  TRY_CAST(pl.CODE AS BIGINT) AS CODE, cua.UnitId, SUM(pl.MEGHK) AS Qty
            FROM    dbo.HEAD_LST h
            JOIN    dbo.INVO_LST pl      ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
            JOIN    dbo.CC_vw_UnitProductAnbar cua ON cua.Anbar  = pl.ANBAR
            JOIN    dbo.CC_Unit u        ON u.UnitId   = cua.UnitId AND u.IsActive = 1
            WHERE   h.TAG = 9 AND h.DATE_N BETWEEN @DT1 AND @DT2
            GROUP BY TRY_CAST(pl.CODE AS BIGINT), cua.UnitId
        ),
        CodeTotalQty AS (
            SELECT CODE, SUM(Qty) AS TotalQty FROM CodeQty GROUP BY CODE
        )
        -- ⚠️ اصلاح (تأیید کاربر: «کنترلِ از ۷۵۱ باید کاملِ تفصیلی ۹۹۹۹۹۹۹۹
        -- را جمع بزند، کارمزدی‌ها هم توش باشد»): یک نسخه‌ی قبلی این‌جا
        -- سهمِ کالاهای کارمزدی را هم کنار می‌گذاشت تا با «جذب‌شده» (که
        -- عمداً کارمزدی‌ها را کنار می‌گذارد) هم‌محدوده شود — ولی این خودِ
        -- «کنترل از ۷۵۱» را اشتباه می‌کرد: این ستون قرار است یک کنترلِ
        -- مستقل و کاملِ گردشِ واقعیِ حساب باشد، نه مقیدشده به همان
        -- محدوده‌ای که روشِ جذب فعلاً استفاده می‌کند. پس هیچ کدی
        -- (کارمزدی یا نه) از این جمع کنار گذاشته نمی‌شود.
        SELECT  @absWipWage = ISNULL(SUM(ca.WageAmt * cq.Qty / ctq.TotalQty), 0),
                @absWipOh   = ISNULL(SUM(ca.OhAmt   * cq.Qty / ctq.TotalQty), 0)
        FROM    CodeAmt ca
        JOIN    CodeQty cq       ON cq.CODE  = ca.CODE AND cq.UnitId = @UnitId
        JOIN    CodeTotalQty ctq ON ctq.CODE = ca.CODE
        WHERE   ctq.TotalQty <> 0;

        SET @absWip = @absWipWage + @absWipOh;

        ---- ۳) واقعي از تراز، طبق نگاشت قابل ويرايش کاربر
        DECLARE @actWage FLOAT, @actOh FLOAT;

        -- CROSS APPLY نه JOIN روي جمعِ از‌قبل‌گروه‌بندی‌شده، چون هر سطر
        -- CC_UnitAcc ممکن است سطح معین/تفصیلی متفاوتی مشخص کرده باشد؛
        -- خالی‌بودن هرکدام یعنی «همهٔ آن سطح» (نگاشت گسترده‌تر، مثل قبل).
        SELECT  @actWage = ISNULL(SUM(CASE WHEN m.CostKind = 1
                                           THEN t.Amount * m.Ratio ELSE 0 END), 0),
                @actOh   = ISNULL(SUM(CASE WHEN m.CostKind = 2
                                           THEN t.Amount * m.Ratio ELSE 0 END), 0)
        FROM    dbo.CC_UnitAcc m
        CROSS   APPLY (
                    SELECT SUM(d.BED) - SUM(d.BES) AS Amount
                    FROM   dbo.DEED_DTL d
                    JOIN   dbo.DEED_HED hd ON hd.N_S = d.N_S
                    WHERE  hd.DATE_S BETWEEN @DT1 AND @DT2
                      AND  d.HES_K = m.HesKol
                      AND  (m.HesMoin    IS NULL OR d.HES_M = m.HesMoin)
                      AND  (m.HesTafsili IS NULL OR d.HES_T = m.HesTafsili)
                ) t
        WHERE   m.IsActive = 1 AND m.UnitId = @UnitId;

        -- ⚠️ اصلاح (تأیید کاربر: نرخِ S07B هم دستمزدِ واقعی را منهایِ
        -- سهمِ کارمزدی‌ها می‌کند قبل از تقسیم): «جذب‌شده» بالا عمداً
        -- کارمزدی‌ها را ندارد، پس «واقعی» هم باید همین سهم کم شود، وگرنه
        -- ضریب k یک تفاوتِ کاذب (دقیقاً به‌اندازه‌ی دستمزدِ کارمزدی‌ها)
        -- نشان می‌دهد و همه‌ی نرخ‌های غیرکارمزدی را غلط تعدیل می‌کند.
        DECLARE @fixedWage FLOAT, @fixedOh FLOAT;

        SELECT  @fixedWage = ISNULL(SUM(pl.MEGHK * ISNULL(hm.IMBIBE_MANF,0)), 0),
                @fixedOh   = ISNULL(SUM(pl.MEGHK * ISNULL(hm.IMBIBE_SAR ,0)), 0)
        FROM    dbo.HEAD_LST  h
        JOIN    dbo.INVO_LST  pl ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
        JOIN    dbo.HEAD_MANF hm ON hm.FNUMB  = TRY_CAST(pl.N_KOL AS INT)
                                AND hm.GHEYMAT = @Month
        JOIN    dbo.CC_LaborAbsorptionRate fx ON fx.UnitId = @UnitId AND fx.CODE = hm.CODE AND fx.IsFixed = 1
        WHERE   h.TAG = 9 AND h.DATE_N BETWEEN @DT1 AND @DT2
          AND   pl.ANBAR IN (SELECT Anbar FROM dbo.CC_vw_UnitProductAnbar
                              WHERE UnitId = @UnitId);

        SET @actWage = @actWage - @fixedWage;
        SET @actOh   = @actOh   - @fixedOh;

        DECLARE @actTotal FLOAT = @actWage + @actOh;

        ---- ۴) ضريب تعديل
        DECLARE @kWage FLOAT = 1, @kOh FLOAT = 1;

        IF @absTotal <> 0
        BEGIN
            IF @SplitMode = 1                    -- يک ضريب براي کل هزينه تبديل
            BEGIN
                DECLARE @k FLOAT = @actTotal / @absTotal;
                SET @kWage = @k;
                SET @kOh   = @k;
            END
            ELSE                                 -- دو ضريب مجزا
            BEGIN
                SET @kWage = CASE WHEN @absWage <> 0 THEN @actWage / @absWage ELSE 1 END;
                SET @kOh   = CASE WHEN @absOh   <> 0 THEN @actOh   / @absOh   ELSE 1 END;
            END
        END

        ---- ۵) ثبت نتيجه
        INSERT dbo.CC_ConversionCost
            (RunId, UnitId, CostKind, AbsorbedAmount, AbsorbedFromWip,
             ActualAmount, AdjustFactor, ActualDetailJson)
        VALUES
            (@RunId, @UnitId, 0, @absTotal, @absWip, @actTotal,
             CASE WHEN @absTotal <> 0 THEN @actTotal / @absTotal ELSE 1 END,
             (SELECT m.HesKol, m.HesMoin, m.HesTafsili, m.CostKind, m.Ratio
              FROM   dbo.CC_UnitAcc m
              WHERE  m.UnitId = @UnitId AND m.IsActive = 1
              FOR JSON PATH)),
            (@RunId, @UnitId, 1, @absWage, @absWipWage, @actWage, @kWage, NULL),
            (@RunId, @UnitId, 2, @absOh,   @absWipOh,   @actOh,   @kOh,   NULL);

        ---- ۶) هشدار اختلاف کنترلي
        --
        -- ⚠️ اصلاح (همان باگِ CHK-09، اینجا هم پیدا شد): @absWip بالا عمداً
        -- کاملِ ۷۵۱ است (تأیید کاربر، برای ستونِ نمایشیِ «کنترل از ۷۵۱»)،
        -- ولی @absTotal («جذب‌شده») عمداً کارمزدی‌ها را ندارد — این دو
        -- همیشه به‌اندازه‌ی دستمزدِ کارمزدی‌ها فرق دارند و مقایسه‌ی مستقیم‌شان
        -- همیشه یک هشدارِ کاذب می‌سازد. اینجا برای خودِ این چک یک نسخه‌ی
        -- کارمزدی‌نتّشده از ۷۵۱ می‌سازیم — دقیقاً همان استثنایی که @absWage
        -- بالا هم دارد.
        DECLARE @absWipFixed FLOAT;

        ;WITH CodeAmt2 AS (
            SELECT  TRY_CAST(d.HES_M AS BIGINT) AS CODE,
                    SUM(CASE WHEN d.HES_T = @TafDastmozd THEN d.BES - d.BED ELSE 0 END) AS WageAmt,
                    SUM(CASE WHEN d.HES_T = @TafSarbar   THEN d.BES - d.BED ELSE 0 END) AS OhAmt
            FROM    dbo.DEED_DTL d
            JOIN    dbo.DEED_HED hd ON hd.N_S = d.N_S
            WHERE   d.HES_K = @KolWip AND d.HES_T IN (@TafDastmozd, @TafSarbar)
              AND   hd.DATE_S BETWEEN @DT1 AND @DT2
            GROUP BY TRY_CAST(d.HES_M AS BIGINT)
        ),
        CodeQty2 AS (
            SELECT  TRY_CAST(pl.CODE AS BIGINT) AS CODE, cua.UnitId, SUM(pl.MEGHK) AS Qty
            FROM    dbo.HEAD_LST h
            JOIN    dbo.INVO_LST pl      ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
            JOIN    dbo.CC_vw_UnitProductAnbar cua ON cua.Anbar  = pl.ANBAR
            JOIN    dbo.CC_Unit u        ON u.UnitId   = cua.UnitId AND u.IsActive = 1
            WHERE   h.TAG = 9 AND h.DATE_N BETWEEN @DT1 AND @DT2
            GROUP BY TRY_CAST(pl.CODE AS BIGINT), cua.UnitId
        ),
        CodeTotalQty2 AS (
            SELECT CODE, SUM(Qty) AS TotalQty FROM CodeQty2 GROUP BY CODE
        )
        SELECT  @absWipFixed = ISNULL(SUM(ca.WageAmt * cq.Qty / ctq.TotalQty), 0)
                              + ISNULL(SUM(ca.OhAmt   * cq.Qty / ctq.TotalQty), 0)
        FROM    CodeAmt2 ca
        JOIN    CodeQty2 cq       ON cq.CODE  = ca.CODE AND cq.UnitId = @UnitId
        JOIN    CodeTotalQty2 ctq ON ctq.CODE = ca.CODE
        WHERE   ctq.TotalQty <> 0
          AND   NOT EXISTS (
                    SELECT 1 FROM dbo.CC_LaborAbsorptionRate fx
                    WHERE fx.UnitId = @UnitId AND TRY_CAST(fx.CODE AS BIGINT) = ca.CODE AND fx.IsFixed = 1
                );

        /* ⚠️ آستانه از CC_CheckRule مي‌آيد، نه عددِ هاردکد.
           قبلاً ۱۰٬۰۰۰٬۰۰۰ ثابت بود؛ ولي قاعده‌ي صاحب پروژه اين است که
           «انحراف زير ۱۰۰۰ ريال صفر حساب مي‌شود»، و او جذب دستمزد را در
           گامِ سوم به صفر مي‌رساند — با سقفِ ده‌ميليوني، اختلافِ نُه‌ميليوني
           هرگز ديده نمي‌شد و آن گام بي‌سروصدا ناتمام مي‌ماند.
           پيش‌فرضِ ۱۰۰۰ با يک UPDATE روي Threshold قابل تغيير است. */
        DECLARE @thr08 FLOAT =
            ISNULL((SELECT Threshold FROM dbo.CC_CheckRule WHERE RuleCode = 'CHK-08'), 1000);

        IF ABS(@absWipFixed - @absTotal) > @thr08
            INSERT dbo.CC_Exception
                (RunId, StepCode, RuleCode, ExType, Severity, Amount, Description)
            VALUES (@RunId, 'S10', 'CHK-08', 10, 1, @absWipFixed - @absTotal,
                    CONCAT(N'اختلاف جذب: برگه‌هاي توليد ', FORMAT(@absTotal, 'N0'),
                           N' در برابر حساب ', @KolWip, N' (بدونِ کارمزدی‌ها) ', FORMAT(@absWipFixed, 'N0')));

        ---- ۷) اعمال ضريب روي فرمول‌هاي کالاهاي توليدشده در اين واحد
        IF @WhatIf = 0 AND (@kWage <> 1 OR @kOh <> 1)
        BEGIN
            BEGIN TRAN;

            UPDATE  hm
               SET  hm.IMBIBE_MANF = hm.IMBIBE_MANF * @kWage,
                    hm.IMBIBE_SAR  = hm.IMBIBE_SAR  * @kOh
            OUTPUT  @RunId, 'S10', inserted.FNUMB,
                    TRY_CAST(inserted.CODE AS BIGINT), NULL, 'IMBIBE_MANF',
                    deleted.IMBIBE_MANF, inserted.IMBIBE_MANF,
                    CONCAT(N'ضريب تعديل هزينه تبديل ', FORMAT(@kWage, 'N5'))
              INTO  dbo.CC_FormulaChange
                    (RunId, StepCode, FNUMB, ParentCode, ChildCode,
                     FieldName, OldValue, NewValue, Reason)
            FROM    dbo.HEAD_MANF hm
            WHERE   hm.GHEYMAT = @Month
              AND   EXISTS (
                        SELECT 1
                        FROM   dbo.HEAD_LST h
                        JOIN   dbo.INVO_LST pl ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
                        WHERE  h.TAG = 9 AND h.DATE_N BETWEEN @DT1 AND @DT2
                          AND  TRY_CAST(pl.N_KOL AS INT) = hm.FNUMB
                          AND  pl.ANBAR IN (SELECT Anbar FROM dbo.CC_vw_UnitProductAnbar
                                            WHERE UnitId = @UnitId))
              AND   NOT EXISTS (
                        SELECT 1 FROM dbo.CC_LaborAbsorptionRate fx
                        WHERE fx.UnitId = @UnitId AND fx.CODE = hm.CODE AND fx.IsFixed = 1
                   );

            INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message)
            VALUES (@RunId, 'S10', 1,
                    CONCAT(N'واحد ', @UnitId, N': ضريب تعديل ',
                           FORMAT(@kWage, 'N5'), N' روي ', @@ROWCOUNT, N' فرمول'));

            COMMIT;
        END

        FETCH NEXT FROM cUnit INTO @UnitId, @SplitMode;
    END

    CLOSE cUnit;
    DEALLOCATE cUnit;

    ---- خلاصه
    SELECT  u.UnitName                          AS واحد,
            CASE c.CostKind WHEN 0 THEN N'کل هزينه تبديل'
                            WHEN 1 THEN N'دستمزد'
                            ELSE N'سربار' END   AS نوع,
            c.AbsorbedAmount                    AS جذب_شده,
            c.AbsorbedFromWip                   AS کنترل_از_حساب_ساخت,
            c.ActualAmount                      AS واقعي,
            c.AdjustFactor                      AS ضريب
    FROM    dbo.CC_ConversionCost c
    JOIN    dbo.CC_Unit u ON u.UnitId = c.UnitId
    WHERE   c.RunId = @RunId
    ORDER BY u.SeqNo, c.CostKind;
END
GO


/* ═══════════════════════════════════════════════════════════════════
   S11 — انتشار نرخ، نسخه تولیدی

   سطح‌بندی درخت فرمول، سپس محاسبه از عمیق‌ترین سطح به سطح صفر.
   نتیجه در DTL_MANF نوشته و در CC_FormulaChange ثبت می‌شود.

   یک پاس، قطعی، بدون تکرار.
   ⚠️ يک کالا مي‌تواند در همان ماه بيش از يک فرمول فعال داشته باشد (مثلاً
   روزهاي مختلف با ترکيب مواد متفاوت توليد شده باشد) — طبق تأييد صاحب
   پروژه اين طبيعي است، نه خطاي داده. نسخه‌ي قبلي فقط يک فرمول را با
   TOP 1 (آخرين DATE_ACTIV/FNUMB) براي محاسبه و انتشار انتخاب مي‌کرد؛
   بهاي «خودِ» کالا حالا ميانگين موزونِ بهاي همه‌ي فرمول‌هاي فعالش است،
   وزن‌دهي‌شده با مقدار واقعيِ توليدشده زيرِ هرکدام در بازه‌ي @DT1..@DT2
   (از HEAD_LST/INVO_LST TAG=9، N_KOL=FNUMB). اگر هيچ‌کدام توليد واقعي
   نداشتند (فرمول تعريف شده ولي هنوز مصرف نشده)، ميانگين ساده جايگزين
   وزن مي‌شود — دقيقاً همان قاعده‌اي که CHK-09 در S00 هم استفاده مي‌کند.
   ═══════════════════════════════════════════════════════════════════ */

/* قاعده‌ي CHK-22 عمداً همين‌جاست و نه در seed جدا: تنها جايي که ثبتش
   مي‌کند همين رويه است، و اگر seed جدا بماند مي‌شود همان تلهٔ
   «اسکريپت نصف‌ونيمه» که قبلاً هم خورده‌ايم. */
MERGE dbo.CC_CheckRule AS t
USING (VALUES
 ('CHK-22', N'ميانگين انبار منفي — به‌عنوان نرخ پذيرفته نشد', 'S11', 24, 2,
  N'نرخِ موادِ هر واحد نمي‌تواند منفي باشد. ريشه‌اش معمولاً کاردکسِ منفي (CHK-01) يا سندي است که مقدارش ثبت شده ولي مبلغش نه. تا وقتي اين درست نشود بهاي اين کالا از فرمول/آخرين ميانگين مي‌آيد، نه از گردشِ اين ماه.', 51)
) AS s (RuleCode, RuleName, StepCode, ExType, DefaultSeverity, RemedyText, SortOrder)
ON t.RuleCode = s.RuleCode
WHEN MATCHED THEN UPDATE SET
    t.RuleName = s.RuleName, t.StepCode = s.StepCode, t.ExType = s.ExType,
    t.DefaultSeverity = s.DefaultSeverity,
    t.RemedyText = s.RemedyText, t.SortOrder = s.SortOrder
WHEN NOT MATCHED THEN INSERT
    (RuleCode, RuleName, StepCode, ExType, DefaultSeverity, RemedyText, SortOrder)
    VALUES (s.RuleCode, s.RuleName, s.StepCode, s.ExType, s.DefaultSeverity,
            s.RemedyText, s.SortOrder);
GO

CREATE OR ALTER PROCEDURE dbo.CC_sp_S11_PropagateRates
    @RunId  INT,
    @Month  TINYINT,
    @DT1    BIGINT,
    @DT2    BIGINT,
    @WhatIf BIT = 0
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    /* ─── ۱) يال‌هاي درخت ─── */
    IF OBJECT_ID('tempdb..#Edge') IS NOT NULL DROP TABLE #Edge;

    SELECT  DISTINCT
            CAST(h.CODE AS BIGINT) AS Parent,
            CAST(d.CODE AS BIGINT) AS Child
    INTO    #Edge
    FROM    dbo.HEAD_MANF h
    JOIN    dbo.DTL_MANF  d ON d.FNUMB = h.FNUMB
    WHERE   h.GHEYMAT = @Month
      AND   h.CODE IS NOT NULL AND d.CODE IS NOT NULL
      AND   CAST(h.CODE AS BIGINT) <> CAST(d.CODE AS BIGINT);

    CREATE CLUSTERED INDEX IX_Edge ON #Edge(Parent, Child);

    /* ─── ۲) تشخيص حلقه؛ بدون اين، محاسبه بي‌نهايت مي‌شود ─── */
    IF OBJECT_ID('tempdb..#Cycle') IS NOT NULL DROP TABLE #Cycle;
    CREATE TABLE #Cycle (Code BIGINT PRIMARY KEY);

    ;WITH Walk AS (
        SELECT  Parent AS Root, Child, 1 AS Lvl,
                CAST('/' + CAST(Parent AS VARCHAR(20)) + '/' AS VARCHAR(4000)) AS Pt
        FROM    #Edge
        UNION ALL
        SELECT  w.Root, e.Child, w.Lvl + 1,
                CAST(w.Pt + CAST(e.Parent AS VARCHAR(20)) + '/' AS VARCHAR(4000))
        FROM    Walk w JOIN #Edge e ON e.Parent = w.Child
        WHERE   w.Lvl < 20
          AND   w.Pt NOT LIKE '%/' + CAST(e.Child AS VARCHAR(20)) + '/%'
    )
    INSERT #Cycle(Code)
    SELECT DISTINCT Root FROM Walk WHERE Child = Root
    OPTION (MAXRECURSION 0);

    IF EXISTS (SELECT 1 FROM #Cycle)
    BEGIN
        INSERT dbo.CC_Exception
            (RunId, StepCode, RuleCode, ExType, Severity, Code, Description)
        SELECT @RunId, 'S11', 'CHK-06', 5, 2, Code,
               N'حلقه در ساختار فرمول — محاسبه نرخ ممکن نيست'
        FROM   #Cycle;

        RAISERROR(N'حلقه در ساختار فرمول يافت شد؛ محاسبه متوقف شد.', 16, 1);
        RETURN;
    END

    /* ─── ۳) سطح‌بندي ─── */
    IF OBJECT_ID('tempdb..#C') IS NOT NULL DROP TABLE #C;

    CREATE TABLE #C (
        Code       BIGINT PRIMARY KEY,
        Llc        SMALLINT NOT NULL DEFAULT 0,
        HasFormula BIT      NOT NULL DEFAULT 0,
        Src        TINYINT  NOT NULL DEFAULT 1,
        Mat        FLOAT    NOT NULL DEFAULT 0,
        Wage       FLOAT    NOT NULL DEFAULT 0,
        Oh         FLOAT    NOT NULL DEFAULT 0
    );

    INSERT #C (Code)
    SELECT Parent FROM #Edge UNION SELECT Child FROM #Edge;

    DECLARE @changed INT = 1, @guard INT = 0;

    WHILE @changed > 0 AND @guard < 30
    BEGIN
        UPDATE  c
           SET  c.Llc = x.NewLlc
        FROM    #C c
        JOIN   (SELECT e.Child, MAX(p.Llc) + 1 AS NewLlc
                FROM   #Edge e JOIN #C p ON p.Code = e.Parent
                GROUP BY e.Child) x ON x.Child = c.Code
        WHERE   x.NewLlc > c.Llc;

        SET @changed = @@ROWCOUNT;
        SET @guard  += 1;
    END

    CREATE INDEX IX_C_Llc ON #C(Llc);

    /* ─── ۳ب) فرمول‌هاي هر کالا در اين ماه — ممکن است بيش از يکي باشد ───
       #F جايگزينِ ستون تکيِ #C.FNUMB قبلي است: هر رديف يک فرمول فعال است،
       با مقدار واقعيِ توليدشده زيرش (Qty) که وزنِ ميانگين‌گيري مي‌شود. */
    IF OBJECT_ID('tempdb..#F') IS NOT NULL DROP TABLE #F;

    CREATE TABLE #F (
        FNUMB INT    PRIMARY KEY,
        Code  BIGINT NOT NULL,
        Qty   FLOAT  NOT NULL DEFAULT 0,
        Wage  FLOAT  NOT NULL DEFAULT 0,
        Oh    FLOAT  NOT NULL DEFAULT 0,
        Mat   FLOAT  NOT NULL DEFAULT 0
    );
    CREATE INDEX IX_F_Code ON #F(Code);

    INSERT #F (FNUMB, Code, Qty, Wage, Oh)
    SELECT  hm.FNUMB, CAST(hm.CODE AS BIGINT),
            ISNULL(p.Qty, 0), ISNULL(hm.IMBIBE_MANF, 0), ISNULL(hm.IMBIBE_SAR, 0)
    FROM    dbo.HEAD_MANF hm
    CROSS   APPLY (
                SELECT SUM(pl.MEGHk) AS Qty
                FROM   dbo.HEAD_LST h
                JOIN   dbo.INVO_LST pl ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
                WHERE  h.TAG = 9 AND h.DATE_N BETWEEN @DT1 AND @DT2
                  AND  TRY_CAST(pl.N_KOL AS INT) = hm.FNUMB
            ) p
    WHERE   hm.GHEYMAT = @Month AND hm.CODE IS NOT NULL
      AND   EXISTS (SELECT 1 FROM #C c WHERE c.Code = CAST(hm.CODE AS BIGINT));

    UPDATE  c SET c.HasFormula = 1, c.Src = 2
    FROM    #C c
    WHERE   EXISTS (SELECT 1 FROM #F f WHERE f.Code = c.Code);

    /* ─── ۴) نرخ مواد خريدني: ميانگين وزني خروج از انبار ───
       عمداً روي کالاهاي بدون فرمول محدود نيست: نيمه‌ساخته‌اي که خودش هم
       اين ماه از انبار حواله خورده (مثل هر ماده‌ي اوليه‌ي ديگر) بايد
       دقيقاً همان ميانگين واقعيِ انبارش را به‌عنوان نرخِ «خودش وقتي در
       فرمولِ کالاي ديگري مصرف مي‌شود» بگيرد — نه نرخِ تازه‌محاسبه‌شده‌ي
       زنجيره‌ي BOM. کاربر تأييد کرد اين دقيقاً همان چيزي است که مغايرت
       حساب ۷۷۱ را ايجاد مي‌کرد: MaterialIssueRebuildService مبلغ واقعيِ
       حواله (بر مبناي AVRAGE واقعيِ انبار در لحظه‌ي هر تراکنش) را با
       SMABL مقايسه مي‌کند؛ اگر SMABL از ميانگين همان انبار بيايد، دو طرف
       از يک منبع مشتق مي‌شوند و طبيعتاً هم‌خوان مي‌مانند — برخلاف نرخِ
       لحظه‌ايِ بازسازي‌شده‌ي BOM که فقط آخرين قيمتِ اجزا را منعکس مي‌کند،
       نه ميانگينِ واقعيِ کل ماه. نتيجه در ۵-ج پايين‌تر override نمي‌شود
       (شرط Src<>1 آنجا).

       ⚠️ ميرايي (damping) — فيکسِ ناپايداريِ کدهاي چندسطحيِ خودمصرف:
       براي کالايي که هم فرمول دارد هم اين ماه به‌عنوان ماده‌ي اوليه‌ي
       کالاي ديگري حواله خروج مي‌شود (مثل ۳۷۳→۱۷۳۲→۳۳۶۵)، رسيدِ توليدِ
       همين کالا (Case ۹ در AverageRateRebuildService) از SMABL همين
       دورِ S11 قيمت مي‌گيرد؛ آن رسيد وارد ميانگين انبارش مي‌شود؛ همين جا
       آن ميانگين به‌عنوان نرخ رسمي‌اش برمي‌گردد. با S07A تنها (بدون S11
       ميانِ هر دور) اين خودش پايدار و سريع همگراست (تست عملي روي کد
       ۳۳۶۵: ۷۰۷ ریال → ۳۰ → ۳). اما وقتي S11 دوباره‌محاسبه‌شده را به
       DTL_MANF مي‌نويسد و S07A دوباره از همان مي‌خواند، هر سطح از زنجيره
       (۳۷۳، سپس ۱۷۳۲، سپس ۳۳۶۵) کمي تقويتش مي‌کند و رويِ‌هم زنجيره‌ي
       سه‌سطحي واگرا مي‌شود (روي ران ۱۷: ۶۸۶→۱۴۰۹→۲۶۳۴، تقريباً دو برابرِ
       هر دور — سقفِ ۵ دورِ حلقه‌ي همگراييِ CloseOrchestrator با هشدار
       متوقفش مي‌کرد، بدون رسيدن به جواب واقعي).
       راه‌حل: هر دور فقط کسري از تغيير را قبول مي‌کنيم (successive
       under-relaxation، تکنيک استاندارد براي رام‌کردن محاسبه‌ي تکراريِ
       خودارجاع)، نه کل آن را — مقدار قبلي از خودِ CC_ItemCost همين
       RunId مي‌آيد (هنوز پاک نشده؛ DELETE در پايين همين رويه است). دور
       اول (که هنوز رکورد قبلي نيست) کامل پذيرفته مي‌شود؛ از دور دوم به
       بعد فقط ۳۵٪ از تغيير اعمال مي‌شود. */
    /* ⚠️ ميرايي خاموش است: ۱٫۰ يعني کلِ تغييرِ هر دور پذيرفته مي‌شود
       (۱۴۰۵/۰۸/۰۴، مرحله‌ي ۰ طرحِ «حل‌گر داده‌ستانده‌ي نرخ»). شرط‌هاي پايين
       ديگر اثري ندارند؛ حذفشان کارِ گامِ پاک‌سازي است.
       ── چرا ──
       نرخ‌ها يک دستگاهِ خطيِ نامنفي‌اند (x = A·x + b). براي چنين دستگاهي
       ميرايي نسبتِ همگرايي را بهتر نمي‌کند: ρ((1−α)I + αA) ≥ ρ(A).
       ── اندازه‌گيري روي YAZDSEPAR1405 ──
       ماه ۲ از نقطه‌ي شروعِ اجراي ۷ (۶۳۶ خطِ فرمول، به‌طور ميانگين ۷۹٪ دور
       از جواب): بي‌ميرايي ۱۵ پاس (۷ دقيقه)، با ميرايي ۲۲ پاس (۱۱ دقيقه).
       نرخِ هر ۲۴۴ کالا در دو حالت عيناً يکي شد. */
    DECLARE @Damping FLOAT = 1.0;

    /* ⚠️ ميرايي فقط روي جهشِ بزرگ، نه روي هر تغيير.
       ── مسئله ──
       ميرايي براي رام‌کردنِ واگرايي اضافه شد، ولي بي‌قيدوشرط روي *همه*
       اعمال مي‌شد. نتيجه‌اش روي کالاي سالم يک دنباله‌ي هندسيِ بيهوده بود:
       روي کد ۱۷۹۶ (کيسه شيري چاپ‌دار) فاصله ۱۴ → ۹ → ۶ → ۴ ريال شد،
       هر دور ۲۰ ثانيه، در حالي که همان دورِ اول مي‌شد مستقيم روي جواب
       نشست. هر دورِ اضافه S07A را هم با خودش مي‌کشد.

       ── چرا اين شرط امن است ──
       امضاي واگرايي جهشِ بزرگ است: زنجيره‌ي ۳۷۳→۱۷۳۲→۳۳۶۵ هر دور تقريباً
       دو برابر مي‌شد (۶۸۶→۱۴۰۹→۲۶۳۴، يعني تغييرِ ~۱۰۰٪). تصحيحِ عاديِ
       يک نرخ چنين نيست. پس بالاي ۱۰٪ ميرا مي‌شود — همان‌جا که محافظت
       لازم است — و زيرِ آن مستقيم پذيرفته مي‌شود.

       ── اگر اشتباه کنم چه مي‌شود ──
       بدترين حالت اين است که پذيرشِ کاملِ يک تغييرِ کوچک باعثِ نوسان
       (ping-pong) شود. آن حالت را تشخيصِ «جا زدن» در CloseOrchestrator
       مي‌گيرد (سه دورِ پياپي بدون کوچک‌شدن فاصله) و اجرا را با نامِ کالاي
       مقصر متوقف مي‌کند — نه اينکه بي‌صدا تا سقفِ ۴۰ دور بسوزد. */
    DECLARE @DampAbove FLOAT = 0.10;

    /* ⚠️ و ميرايي فقط براي کالايي که واقعاً توليد مي‌شود.
       ── چرا ──
       ميرايي حلقه‌ي بازخورد را رام مي‌کند: خروجيِ کالا به ورودي خودش
       برمي‌گردد و بدون ترمز واگرا مي‌شود. کالايي که توليد نمي‌شود چنين
       حلقه‌اي ندارد — نرخش مستقيم از ميانگين انبار مي‌آيد (Src=1) و آن
       عدد قطعي است، پس بايد همان پاس اول پذيرفته شود.

       کد ۲۰۲۱ روي newpoodr1405: نرخ واقعي‌اش صفر است، ولي چون از
       ۱۵٬۷۲۳ شروع کرده بود و جهش به صفر ۱۰۰٪ است، هر پاس فقط ۳۵٪ فاصله
       را مي‌بست — ۱۵٬۷۲۳ → ۱۰٬۲۲۰ → ۶٬۶۴۳ → … و رسيدن به زير يک ريال
       ~۲۱ پاس مي‌خواست. اين کالا هيچ‌وقت توليد نمي‌شود، فقط خريده
       مي‌شود؛ هيچ چيزي براي واگرا شدن ندارد.

       #F.Qty مقدارِ واقعاً توليدشده‌ي همين ماه است (از برگه‌هاي توليدي
       که N_KOL آنها به FNUMB اشاره مي‌کند) — همان ملاکي که در بازسازي
       نرخ ميانگين هم براي «توليدي بودن» به کار مي‌رود. */

    /* ─── دروازه‌ي «نرخِ ممکن» ───
       ⚠️ فيکسِ واگراييِ کد ۳۳۶۵ (ماه ۵، ران ۱۰ — روي داده‌ي واقعي تشخيص
       داده شد): ميانگينِ انبارِ اين کالا يک بار منفي درآمد. همان عدد
       به‌عنوان SMABL در فرمول نوشته شد؛ رسيدِ توليدِ هر کالايي که ۳۳۶۵
       مصرف مي‌کند منفي شد؛ ميانگينِ انبارِ آن کالاها هم منفي شد؛ و دورِ
       بعد همان اعداد دوباره به‌عنوان «نرخ» برگشتند. يک عددِ بد به ۳۱ کالا
       سرايت کرد و حلقه‌ي همگرايي هرگز تمام نشد.

       نرخِ موادِ هر واحد نه منفي مي‌شود و نه نجومي — اين مسئله‌ي تلورانس
       نيست، يک تناقض است. عددِ ناممکن پذيرفته نمي‌شود: کالا به مسيرِ
       عاديِ خودش برمي‌گردد (کاسکيدِ فرمول، يا آخرين ميانگينِ کاردکس) و
       استثنا ثبت مي‌شود تا کاربر ببيندش، نه اينکه بي‌صدا در بها بنشيند.

       ── چرا سقف ۲^۵۳ و نه يک عددِ تجربي ──
       وسوسه‌ي اول اين بود که سقف را از داده در بياوريم (مثلاً گران‌ترين
       خريدِ تاريخِ شرکت ضربدر هزار). ولي آن يک حدسِ تجاري است و با رشدِ
       قيمت‌ها بايد دستکاري شود. ۲^۵۳ يک حقيقتِ محاسباتي است: FLOAT بالاي
       آن عددِ صحيح را دقيق نگه نمي‌دارد، پس عددِ ريالِ بزرگ‌تر از آن ديگر
       حسابداري نيست، نويز است. براي مقياس: گران‌ترين خريدِ ثبت‌شده در
       اين پايگاه ۲۴۰ ميليون ريال بر واحد است — ۳۷ ميليون برابر زيرِ اين
       سقف. هيچ نرخِ واقعي به آن نزديک نمي‌شود.

       و ميرايي فقط ميانِ دو مقدارِ *ممکن* معنا دارد. وقتي مقدارِ قبلي
       خودش خراب است، ۳۵٪ـ۳۵٪ برگشتن از ۱e15 حدود ۷۷ دور طول مي‌کشد —
       بيشتر از سقفِ حلقه، پس اجرا با همان عددِ خراب تمام مي‌شد. از
       مقدارِ مسموم مستقيم به هدف مي‌پريم. */
    DECLARE @RateCeiling FLOAT = 9007199254740992;   -- ۲^۵۳

    IF OBJECT_ID('tempdb..#Z') IS NOT NULL DROP TABLE #Z;

    SELECT  k.code                                  AS Code,
            SUM(k.MABL_K) / NULLIF(SUM(k.MEGHk), 0) AS fi
    INTO    #Z
    FROM    dbo.KALAS k
    WHERE   k.TAG = 10 AND k.MM = @Month AND k.MEGHk <> 0
    GROUP BY k.code;

    DELETE dbo.CC_Exception WHERE RunId = @RunId AND RuleCode = 'CHK-22';

    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, Code, Amount, Description)
    SELECT  @RunId, 'S11', 'CHK-22', 24, 2, z.Code, z.fi,
            CASE WHEN z.fi <= 0
                 THEN N'ميانگين انبارِ اين کالا منفي درآمد و به‌عنوان نرخ پذيرفته نشد'
                 ELSE N'ميانگين انبارِ اين کالا خارج از هر مقياسِ ممکن است و پذيرفته نشد'
            END
    FROM    #Z z
    WHERE   z.fi IS NOT NULL
      AND  (z.fi < 0 OR ABS(z.fi) >= @RateCeiling
            -- صفر فقط براي کالايي مشکوک است که توليد مي‌شود؛ براي کالاي
            -- خريدني، صفر يک نرخِ واقعي است نه نرخِ گم‌شده.
            OR (z.fi = 0 AND EXISTS (SELECT 1 FROM #F f
                                     WHERE f.Code = z.Code AND f.Qty > 0)));


    UPDATE  c
       SET  c.Mat = CASE
                      -- ميرايي فقط وقتي مقدارِ قبلي خودش ممکن باشد، و
                      -- فقط وقتي جهش به‌اندازه‌ي کافي بزرگ باشد که خطرِ
                      -- واگرايي داشته باشد. تغييرِ کوچک همان دور کامل
                      -- پذيرفته مي‌شود.
                      WHEN prev.MaterialCost > 0
                       AND prev.MaterialCost < @RateCeiling
                       AND ABS(z.fi - prev.MaterialCost) > @DampAbove * prev.MaterialCost
                       -- و فقط کالايي که همين ماه واقعاً توليد شده
                       AND EXISTS (SELECT 1 FROM #F f
                                   WHERE f.Code = c.Code AND f.Qty > 0)
                      THEN prev.MaterialCost + @Damping * (z.fi - prev.MaterialCost)
                      ELSE z.fi
                    END,

            c.Src = 1
    FROM    #C c
    JOIN    #Z z ON z.Code = c.Code
    LEFT    JOIN dbo.CC_ItemCost prev
            ON  prev.RunId = @RunId AND prev.Code = c.Code
    /* ⚠️ صفر هم يک نرخ است.
       قبلاً شرط z.fi > 0 بود، يعني ميانگينِ صفر «نرخ ندارد» خوانده
       مي‌شد و کالا به آبشار BOM برمي‌گشت. براي کالايي که توليد نمي‌شود
       اين غلط است: اگر همه‌ي خريدهايش صفر بوده، نرخش صفر است و فرمولِ
       بلااستفاده‌اش نبايد جايش را بگيرد.
       کد ۲۰۲۱: ميانگين انبار صفر، ولي فرمولِ هرگز-اجرانشده‌اش ۱۵٬۷۲۳ —
       و همان ۱۵٬۷۲۳ برمي‌گشت. */
    WHERE   z.fi < @RateCeiling
      AND  (z.fi > 0
            OR (z.fi = 0 AND NOT EXISTS (SELECT 1 FROM #F f
                                         WHERE f.Code = c.Code AND f.Qty > 0)));


    ---- بدون گردش در ماه: آخرين نرخ ميانگين ثبت‌شده
    UPDATE  c
       SET  c.Mat = lp.AVRAGE
    FROM    #C c
    CROSS   APPLY (SELECT TOP 1 i.AVRAGE
                   FROM   dbo.INVO_LST i
                   JOIN   dbo.HEAD_LST h ON h.NUMBER = i.NUMBER AND h.TAG = i.TAG
                   WHERE  CAST(i.CODE AS BIGINT) = c.Code AND i.AVRAGE > 0
                   ORDER BY h.DATE_N DESC, i.NUMBER DESC) lp
    WHERE   c.HasFormula = 0 AND c.Mat = 0;

    UPDATE #C SET Src = 3 WHERE HasFormula = 0 AND Mat = 0;

    /* ─── ۵) محاسبه از عميق‌ترين سطح به سطح صفر ───
       چون فرزندها هميشه سطح عميق‌تري از والد دارند، وقتي به والد
       مي‌رسيم بهاي همه اجزايش قبلاً محاسبه شده است. */

    DECLARE @lvl SMALLINT = (SELECT MAX(Llc) FROM #C);
    DECLARE @totalChanges INT = 0;

    WHILE @lvl >= 0
    BEGIN
        IF @WhatIf = 0
        BEGIN
            BEGIN TRAN;

            ---- ۵-الف) نرخ اجزا در فرمول والدهاي اين سطح
            UPDATE  d
               SET  d.SMABL = ch.Mat + ch.Wage + ch.Oh,
                    d.MABLK = (ch.Mat + ch.Wage + ch.Oh) * d.MEGHk
            OUTPUT  @RunId, 'S11', inserted.FNUMB,
                    NULL, TRY_CAST(inserted.CODE AS BIGINT), 'SMABL',
                    deleted.SMABL, inserted.SMABL,
                    N'انتشار نرخ — سطح‌بندي BOM'
              INTO  dbo.CC_FormulaChange
                    (RunId, StepCode, FNUMB, ParentCode, ChildCode,
                     FieldName, OldValue, NewValue, Reason)
            FROM    dbo.DTL_MANF  d
            JOIN    dbo.HEAD_MANF hm ON hm.FNUMB = d.FNUMB AND hm.GHEYMAT = @Month
            JOIN    #C p  ON p.Code  = CAST(hm.CODE AS BIGINT) AND p.Llc = @lvl
            JOIN    #C ch ON ch.Code = CAST(d.CODE  AS BIGINT)
            WHERE   ABS(ISNULL(d.SMABL, 0) - (ch.Mat + ch.Wage + ch.Oh)) > 0.5;

            SET @totalChanges += @@ROWCOUNT;

            COMMIT;
        END

        ---- ۵-ب) بهاي هر فرمولِ اين سطح = مجموع اجزاي همان فرمول
        UPDATE  f
           SET  f.Mat = ISNULL(a.MatCost, 0)
        FROM    #F f
        JOIN    #C p ON p.Code = f.Code AND p.Llc = @lvl
        CROSS   APPLY (SELECT SUM(d.MEGHk * (ch.Mat + ch.Wage + ch.Oh)) AS MatCost
                       FROM   dbo.DTL_MANF d
                       JOIN   #C ch ON ch.Code = CAST(d.CODE AS BIGINT)
                       WHERE  d.FNUMB = f.FNUMB) a;

        ---- ۵-ج) بهاي «خودِ» کالا = ميانگين موزونِ همه‌ي فرمول‌هايش با
        ---- مقدار واقعيِ توليدشده (Qty)؛ بدون هيچ توليدي، ميانگين ساده.
        ---- وقتي Mat از گام ۴ (ميانگين واقعيِ انبار) تعيين شده، Wage/Oh
        ---- را هم از BOM نمي‌گيرد و صفر مي‌ماند — نه فقط Mat را دست
        ---- نمي‌زند: نرخ انباري از MABL_K واقعيِ ثبت‌شده مي‌آيد که همان
        ---- لحظه‌ي توليد (TAG=9) از قبل دستمزد/سربار را داخلش دارد (نگاه
        ---- کنید AverageRateRebuildService, case 9: produced = IMBIBE_MANF
        ---- + IMBIBE_SAR + SumOfMABLK). اگر اينجا دوباره w.Wage/w.Oh را
        ---- روي همان کد جمع بزنيم، دستمزد/سربار دوبار حساب مي‌شود — دقيقاً
        ---- همان چيزي که مغايرت ۷۷۱ را نصفه رفع کرده بود (Mat درست شد ولي
        ---- Wage هنوز از BOM اضافه مي‌آمد).
        /* ⚠️ «نرخ از انبار آمده» با «نرخ صفر است» يکي نيست.
           شرط c.Mat <> 0 هر دو را يکسان مي‌ديد: کالايي که ميانگين انبارش
           واقعاً صفر است، اينجا دوباره بهاي BOM را مي‌گرفت — همان چيزي
           که گام ۴ تازه ردش کرده بود.
           ملاک درست خودِ Src است: ۱ يعني نرخ از ميانگين انبار تعيين شده،
           هرچه باشد. کد ۲۰۲۱: انبارش صفر است ولي فرمولِ هرگز-اجرانشده‌اش
           ۱۵٬۷۲۳ — و همان برمي‌گشت. */
        UPDATE  c
           SET  c.Wage = CASE WHEN c.Src = 1 THEN 0 ELSE w.Wage END,
                c.Oh   = CASE WHEN c.Src = 1 THEN 0 ELSE w.Oh   END,
                c.Mat  = CASE WHEN c.Src = 1 THEN c.Mat ELSE w.Mat END
        FROM    #C c
        CROSS   APPLY (
                    SELECT
                        CASE WHEN SUM(f.Qty) > 0 THEN SUM(f.Mat  * f.Qty) / SUM(f.Qty) ELSE AVG(f.Mat)  END AS Mat,
                        CASE WHEN SUM(f.Qty) > 0 THEN SUM(f.Wage * f.Qty) / SUM(f.Qty) ELSE AVG(f.Wage) END AS Wage,
                        CASE WHEN SUM(f.Qty) > 0 THEN SUM(f.Oh   * f.Qty) / SUM(f.Qty) ELSE AVG(f.Oh)   END AS Oh
                    FROM #F f WHERE f.Code = c.Code
                ) w
        WHERE   c.Llc = @lvl AND c.HasFormula = 1;

        SET @lvl -= 1;
    END

    /* ─── ۵-د) مبلغ کل سطرها بدون گرد کردن ───
       MABLK = SMABL × MEGHk با اعشار. سند ورود محصول آن را در تعداد تولید
       ضرب و بعد گرد می‌کند؛ گردِ واحد در اینجا برای مواد ارزان (نمک) از یک
       در هزار بیشتر می‌شد و CHK-07 می‌ساخت. */
    IF @WhatIf = 0
        UPDATE  d
           SET  d.MABLK = d.SMABL * d.MEGHk
        FROM    dbo.DTL_MANF  d
        JOIN    dbo.HEAD_MANF hm ON hm.FNUMB = d.FNUMB AND hm.GHEYMAT = @Month
        WHERE   d.SMABL IS NOT NULL
          AND   ABS(ISNULL(d.MABLK, 0) - d.SMABL * d.MEGHk) > 0.001;

    /* ─── ۶) ثبت نتيجه در CC_ItemCost ───
       FNUMB اينجا فقط براي نمايش در گزارش است؛ وقتي کالا چند فرمول همان
       ماه دارد، فرمولي که بيشترين مقدار واقعي زيرش توليد شده به‌عنوان
       نماينده انتخاب مي‌شود (بهاي واقعي همچنان ميانگين موزونِ همه است،
       نه فقط همين يکي). */
    DELETE dbo.CC_ItemCost WHERE RunId = @RunId;

    INSERT dbo.CC_ItemCost
        (RunId, PeriodMonth, Code, LowLevelCode, SourceKind, FNUMB,
         MaterialCost, WageCost, OverheadCost)
    SELECT  @RunId, @Month, c.Code, c.Llc, c.Src, rep.FNUMB, c.Mat, c.Wage, c.Oh
    FROM    #C c
    OUTER   APPLY (SELECT TOP 1 f.FNUMB FROM #F f WHERE f.Code = c.Code
                    ORDER BY f.Qty DESC, f.FNUMB DESC) rep;

    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message, ContextJson)
    VALUES (@RunId, 'S11', 1,
            CONCAT(N'انتشار نرخ: ', @totalChanges, N' نرخ به‌روز شد'),
            (SELECT MAX(Llc) AS maxLevel, COUNT(*) AS items,
                    SUM(CASE WHEN Src = 3 THEN 1 ELSE 0 END) AS noSource
             FROM #C FOR JSON PATH));

    /* ─── ۷) آزمون سلامت: CHK-09 بايد صفر شود ───
       Khod اينجا از خودِ #C خوانده مي‌شود (يعني همان بهاي موزوني که تازه
       محاسبه و منتشر شد)، نه دوباره از HEAD_MANF/DTL_MANF به تفکيک FNUMB —
       وگرنه هر فرمولِ «غيرمنتخب» يک کالاي چندفرمولي هميشه کاذب فلگ مي‌شد. */
    DELETE dbo.CC_Exception WHERE RunId = @RunId AND RuleCode = 'CHK-09';

    ;WITH DarValed AS (
        SELECT CAST(d.CODE AS BIGINT) AS Code, AVG(d.SMABL) AS Nerkh
        FROM   dbo.DTL_MANF d
        JOIN   dbo.HEAD_MANF hm ON hm.FNUMB = d.FNUMB AND hm.GHEYMAT = @Month
        GROUP BY CAST(d.CODE AS BIGINT)
    )
    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, Code, Amount, Description)
    SELECT  @RunId, 'S11', 'CHK-09', 14, 2, c.Code, (c.Mat + c.Wage + c.Oh) - v.Nerkh,
            N'نرخ پس از اجراي موتور هنوز منتشر نشده — نياز به بررسي'
    FROM    #C c
    JOIN    DarValed v ON v.Code = c.Code
    WHERE   c.HasFormula = 1
      AND   ABS((c.Mat + c.Wage + c.Oh) - v.Nerkh) / NULLIF((c.Mat + c.Wage + c.Oh), 0) > 0.001;

    /* ─── خلاصه ─── */
    SELECT  Llc                                          AS سطح,
            COUNT(*)                                     AS تعداد_کالا,
            SUM(CASE WHEN Src = 3 THEN 1 ELSE 0 END)     AS بدون_منبع_نرخ
    FROM    #C
    GROUP BY Llc ORDER BY Llc;

    SELECT  @totalChanges AS تعداد_نرخ_به‌روز_شده,
            (SELECT COUNT(*) FROM dbo.CC_Exception
             WHERE RunId = @RunId AND RuleCode = 'CHK-09' AND IsResolved = 0)
                          AS نرخ_منتشر_نشده_باقيمانده;
END
GO


PRINT N'موتور نرخ توليدي (S10 و S11) ايجاد شد.';

/* نمونه:
   EXEC dbo.CC_sp_S10_BalanceConversion @RunId=1, @Month=5,
                                        @DT1=14050501, @DT2=14050531, @WhatIf=1;
   EXEC dbo.CC_sp_S11_PropagateRates    @RunId=1, @Month=5,
                                        @DT1=14050501, @DT2=14050531, @WhatIf=1;
*/
GO
";
            TryExecuteCostCloseBatch(db, rateEngine,
                "CC_sp_S07B_SyncLaborRate، CC_sp_S10_BalanceConversion و CC_sp_S11_PropagateRates",
                "اسکریپت 15-rate-engine-production.sql را اجرا کنید (به CC_ConversionCost, CC_UnitAcc, CC_ItemCost نیاز دارد).");

            // --- 16-rollback.sql ---
            string rollback = @"
/* ═══════════════════════════════════════════════════════════════════
   بازگردانی از اسنپ‌شات

   هر گام نویسنده پیش از اجرا اسنپ‌شات می‌گیرد. این رویه آن را
   برمی‌گرداند و اجرا را به وضعیت «بازگردانی‌شده» می‌برد.

   بدون این، اجرای موتور روی داده واقعی ریسک دارد.

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر
   نصب فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

CREATE OR ALTER PROCEDURE dbo.CC_sp_Rollback
    @RunId    INT,
    @StepCode VARCHAR(10) = NULL,   -- خالي = بازگرداني کل اجرا (قديمي‌ترين اسنپ‌شات)
    @UserName NVARCHAR(50) = N'system',
    @WhatIf   BIT = 1
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    ---- دورهٔ تأييدشده قفل است
    -- CC_sp_S14_ApproveClose به کاربر مي‌گويد «دوره تأييد و قفل شد»؛ اگر
    -- بازگرداني بتواند بعد از آن اجرا شود، آن قفل واقعي نيست و يک بستنِ
    -- رسميِ تأييدشده بي‌صدا باطل مي‌شود. تأييد بايد اول برداشته شود.
    IF EXISTS (SELECT 1 FROM dbo.CC_Run
               WHERE RunId = @RunId AND ApprovedAtUtc IS NOT NULL)
    BEGIN
        RAISERROR(N'اين اجرا تأييد و قفل شده است؛ بازگرداني ممکن نيست.', 16, 1);
        RETURN;
    END

    ---- اسنپ‌شات‌هاي قابل استفاده
    -- MIN و نه MAX: در يک اجراي کامل چند گام اسنپ‌شات مي‌گيرند (S02, S09,
    -- S10, S11) و هرکدام هر سه جدول را نگه مي‌دارند. S03 و S04 که اسناد را
    -- حذف و بازشماره مي‌کنند بين اسنپ‌شات S02 و اسنپ‌شات S09 اجرا مي‌شوند،
    -- پس اسنپ‌شات‌هاي بعدي وضعيتِ «بعد از S03/S04» را در خود دارند. اگر
    -- بازگرداني کل اجرا از آخرين اسنپ‌شات انجام شود، حذف و بازشماره‌گذاري
    -- هرگز برنمي‌گردد — درحالي‌که هم دکمهٔ رابط کاربري و هم نام اين رويه به
    -- کاربر قول «بازگشت به وضعيت پيش از اجرا» را مي‌دهند. قديمي‌ترين
    -- اسنپ‌شات همان وضعيت پيش از اجراست. براي بازگرداني يک گام مشخص هم
    -- درست است، چون هر گام براي هر جدول فقط يک اسنپ‌شات دارد.
    IF OBJECT_ID('tempdb..#Snap') IS NOT NULL DROP TABLE #Snap;

    SELECT  s.SnapshotId, s.TableName, s.BackupTable, s.RowsCopied, s.StepCode
    INTO    #Snap
    FROM    dbo.CC_Snapshot s
    JOIN   (SELECT TableName, MIN(SnapshotId) AS Id
            FROM   dbo.CC_Snapshot
            WHERE  RunId = @RunId
              AND (@StepCode IS NULL OR StepCode = @StepCode)
              AND  RestoredAtUtc IS NULL
            GROUP BY TableName) x ON x.Id = s.SnapshotId;

    IF NOT EXISTS (SELECT 1 FROM #Snap)
    BEGIN
        SELECT N'اسنپ‌شات قابل بازگرداني يافت نشد' AS پيام;
        RETURN;
    END

    ---- بررسي وجود واقعي جداول پشتيبان
    DECLARE @missing NVARCHAR(MAX) = NULL;

    SELECT  @missing = STRING_AGG(BackupTable, ', ')
    FROM    #Snap
    WHERE   OBJECT_ID('dbo.' + BackupTable, 'U') IS NULL;

    IF @missing IS NOT NULL
    BEGIN
        RAISERROR(N'جدول پشتيبان يافت نشد: %s', 16, 1, @missing);
        RETURN;
    END

    IF @WhatIf = 1
    BEGIN
        SELECT  TableName   AS جدول,
                BackupTable AS جدول_پشتيبان,
                RowsCopied  AS تعداد_سطر,
                StepCode    AS گام
        FROM    #Snap ORDER BY TableName;

        SELECT N'حالت گزارش — چيزي بازگردانده نشد' AS وضعيت;
        RETURN;
    END

    BEGIN TRAN;

    DECLARE @tbl SYSNAME, @bak SYSNAME, @sql NVARCHAR(MAX), @n INT = 0, @inserted INT;

    DECLARE cSnap CURSOR LOCAL FAST_FORWARD FOR
        SELECT TableName, BackupTable FROM #Snap;

    OPEN cSnap;
    FETCH NEXT FROM cSnap INTO @tbl, @bak;

    WHILE @@FETCH_STATUS = 0
    BEGIN
        IF @tbl = 'DTL_MANF'
        BEGIN
            SET @sql = N'
                UPDATE  d
                   SET  d.SMABL = b.SMABL,
                        d.MABLK = b.MABLK,
                        d.MEGHk = b.MEGHk,
                        d.PERT  = b.PERT
                FROM    dbo.DTL_MANF d
                JOIN    dbo.' + QUOTENAME(@bak) + N' b
                        ON b.FNUMB = d.FNUMB AND b.CODE = d.CODE';
            EXEC sp_executesql @sql;
            SET @n += @@ROWCOUNT;
        END
        ELSE IF @tbl = 'HEAD_MANF'
        BEGIN
            SET @sql = N'
                UPDATE  h
                   SET  h.IMBIBE_MANF = b.IMBIBE_MANF,
                        h.IMBIBE_SAR  = b.IMBIBE_SAR
                FROM    dbo.HEAD_MANF h
                JOIN    dbo.' + QUOTENAME(@bak) + N' b ON b.FNUMB = h.FNUMB';
            EXEC sp_executesql @sql;
            SET @n += @@ROWCOUNT;
        END
        ELSE IF @tbl = 'DEED_HED'
        BEGIN
            -- بازگرداني شماره اسناد و اسناد حذف‌شده؛ ۹ جدول فرزند خودکار دنبال
            -- مي‌آيند. سه مرحله، به همان دليلي که CC_sp_S04_SortDeeds دو-مرحله‌اي
            -- است: اگر شمارهٔ اصليِ يک سند برابر شمارهٔ فعليِ سند ديگري باشد که
            -- هنوز به حالت اصلي‌اش برنگشته، UPDATE يا INSERT مستقيم به
            -- PRIMARY KEY تکراري مي‌خورد.
            EXEC sp_set_session_context @key = N'cc_bulk', @value = 1;

            -- ۱) هر سندي که شماره‌اش فرق کرده را به يک بازهٔ منفيِ ناهم‌پوشان
            --    مي‌بريم تا شمارهٔ اصلي‌اش براي درج سندهاي حذف‌شده (مرحلهٔ ۲) و
            --    بازگرداني خودش (مرحلهٔ ۳) آزاد و بدون برخورد باشد.
            SET @sql = N'
                UPDATE  h
                   SET  h.N_S = -3000000.0 - h.N_S
                FROM    dbo.DEED_HED h
                JOIN    dbo.' + QUOTENAME(@bak) + N' b ON b.base = h.base
                WHERE   h.N_S <> b.N_S';
            EXEC sp_executesql @sql;

            -- ۲) سندهايي که CC_sp_S03_DeleteEmptyDeeds کامل حذف کرده بود را با
            --    همان base و همان مقادير همهٔ ستون‌ها دوباره درج مي‌کنيم. امن
            --    است چون مرحلهٔ ۱ هر شمارهٔ زندهٔ همپوشان را قبلاً کنار زده.
            -- @@ROWCOUNT را بلافاصله بعد از INSERT، داخل همان دستهٔ پویا، در
            -- @inserted می‌ریزیم — چون SET IDENTITY_INSERT OFF که بعدش لازم
            -- است خودش یک دستور SET است و @@ROWCOUNT را در نشستِ فراخوان صفر
            -- می‌کند (رفتار واقعی SQL Server، با آزمایش مستقیم تأیید شد). بدون
            -- این، بازگردانیِ سندی که فقط حذف شده بود (بدون تغییر شماره) به
            -- کاربر «۰ سطر بازگردانده شد» نشان می‌داد، با اینکه سند واقعاً
            -- برگشته بود.
            SET @sql = N'
                SET IDENTITY_INSERT dbo.DEED_HED ON;
                INSERT INTO dbo.DEED_HED
                    (N_S, DATE_S, SHARH_S, NO_S, ANBAR, N_FACTOR, GHATEI, USER_NAME,
                     base, SGN1, SGN2, SGN3, SGN4, OKF, sgn1usid, sgn2usid, sgn3usid,
                     CRT, UID, BAYEG)
                SELECT b.N_S, b.DATE_S, b.SHARH_S, b.NO_S, b.ANBAR, b.N_FACTOR, b.GHATEI,
                       b.USER_NAME, b.base, b.SGN1, b.SGN2, b.SGN3, b.SGN4, b.OKF,
                       b.sgn1usid, b.sgn2usid, b.sgn3usid, b.CRT, b.UID, b.BAYEG
                FROM   dbo.' + QUOTENAME(@bak) + N' b
                WHERE  NOT EXISTS (SELECT 1 FROM dbo.DEED_HED h WHERE h.base = b.base);
                SET @ins = @@ROWCOUNT;
                SET IDENTITY_INSERT dbo.DEED_HED OFF;';
            EXEC sp_executesql @sql, N'@ins INT OUTPUT', @ins = @inserted OUTPUT;
            SET @n += @inserted;

            -- ۳) سندهاي مرحلهٔ ۱ را از بازهٔ منفي به شمارهٔ اصلي‌شان برمي‌گردانيم.
            SET @sql = N'
                UPDATE  h
                   SET  h.N_S = b.N_S
                FROM    dbo.DEED_HED h
                JOIN    dbo.' + QUOTENAME(@bak) + N' b ON b.base = h.base
                WHERE   h.N_S < 0';
            EXEC sp_executesql @sql;
            SET @n += @@ROWCOUNT;

            EXEC sp_set_session_context @key = N'cc_bulk', @value = 0;
        END

        FETCH NEXT FROM cSnap INTO @tbl, @bak;
    END

    CLOSE cSnap;
    DEALLOCATE cSnap;

    ---- علامت‌گذاري اسنپ‌شات‌ها
    -- در بازگرداني کل اجرا، اسنپ‌شات‌هاي مياني (S09/S10/S11) هم مصرف‌شده
    -- حساب مي‌شوند؛ وگرنه بازگرداني دوباره، قديمي‌ترينِ باقيمانده يعني وضعيت
    -- «بعد از S03/S04» را روي داده‌اي که همين الان درست برگشته مي‌نويسد.
    UPDATE  s
       SET  s.RestoredAtUtc = SYSUTCDATETIME()
    FROM    dbo.CC_Snapshot s
    WHERE   s.RunId = @RunId
      AND   s.RestoredAtUtc IS NULL
      AND  (@StepCode IS NULL OR s.StepCode = @StepCode);

    ---- تغييرات ثبت‌شده باطل مي‌شوند
    DELETE dbo.CC_FormulaChange
    WHERE  RunId = @RunId
      AND (@StepCode IS NULL OR StepCode = @StepCode);

    ---- وضعيت اجرا
    UPDATE dbo.CC_Run
       SET Status = 5,                       -- بازگردانی‌شده
           FormulasDirty = 0,
           FinishedAtUtc = SYSUTCDATETIME()
     WHERE RunId = @RunId;

    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message)
    VALUES (@RunId, @StepCode, 2,
            CONCAT(N'بازگرداني توسط ', @UserName, N': ', @n, N' سطر'));

    COMMIT;

    SELECT @n AS تعداد_سطر_بازگردانده_شده;
END
GO


/* ═══════════════════════════════════════════════════════════════════
   پاکسازی اسنپ‌شات‌های قدیمی
   جداول CC_BAK_* بعد از ۹۰ روز حذف می‌شوند.
   ═══════════════════════════════════════════════════════════════════ */
CREATE OR ALTER PROCEDURE dbo.CC_sp_PurgeSnapshots
    @OlderThanDays INT = 90,
    @WhatIf        BIT = 1
AS
BEGIN
    SET NOCOUNT ON;

    IF OBJECT_ID('tempdb..#Old') IS NOT NULL DROP TABLE #Old;

    SELECT  SnapshotId, BackupTable, TakenAtUtc
    INTO    #Old
    FROM    dbo.CC_Snapshot
    WHERE   TakenAtUtc < DATEADD(DAY, -@OlderThanDays, SYSUTCDATETIME());

    IF @WhatIf = 1
    BEGIN
        SELECT BackupTable AS جدول, TakenAtUtc AS تاريخ FROM #Old;
        SELECT COUNT(*) AS تعداد_قابل_حذف FROM #Old;
        RETURN;
    END

    DECLARE @bak SYSNAME;
    DECLARE cOld CURSOR LOCAL FAST_FORWARD FOR SELECT BackupTable FROM #Old;

    OPEN cOld;
    FETCH NEXT FROM cOld INTO @bak;

    WHILE @@FETCH_STATUS = 0
    BEGIN
        IF OBJECT_ID('dbo.' + @bak, 'U') IS NOT NULL
            EXEC('DROP TABLE dbo.' + @bak);

        FETCH NEXT FROM cOld INTO @bak;
    END

    CLOSE cOld;
    DEALLOCATE cOld;

    DELETE s FROM dbo.CC_Snapshot s JOIN #Old o ON o.SnapshotId = s.SnapshotId;

    SELECT COUNT(*) AS تعداد_حذف_شده FROM #Old;
END
GO

PRINT N'رويه‌هاي بازگرداني و پاکسازي ايجاد شدند.';
GO
";
            TryExecuteCostCloseBatch(db, rollback,
                "CC_sp_Rollback و CC_sp_PurgeSnapshots",
                "اسکریپت 16-rollback.sql را اجرا کنید (به CC_Snapshot نیاز دارد).");

            // --- 17-variance-steps.sql ---
            string varianceSteps = @"
/* ═══════════════════════════════════════════════════════════════════
   S07 تا S09 — بازتولید، انحراف، و تخصیص

   S07  بازتولید خروج مواد + انبارگردانی  (بازنویسی مجموعه‌ای)
   S08  محاسبه انحراف مصرف
   S09  تخصیص انحراف با تصمیم کاربر
   S09a تولید پیشنهاد پیش‌فرض از ماه قبل

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر
   نصب فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

/* ═══════════════════════════════════════════════════════════════════
   S07 — بازتولید خروج مواد و انبارگردانی

   جایگزین اسکریپت فعلی با دو کرسر تودرتو و sp_executesql.
   خروج مواد یک INSERT مجموعه‌ای است؛ انبارگردانی کرسر روز دارد
   چون dbo.MOGUDI تابع جدولی پارامتری است.

   انبارها از CC_UnitAnbar خوانده می‌شوند، نه از کد. با این کار
   باگ تکرار انبار ۸ در اسکریپت فعلی موضوعیت خود را از دست می‌دهد.
   ═══════════════════════════════════════════════════════════════════ */
CREATE OR ALTER PROCEDURE dbo.CC_sp_S07_RebuildIssue
    @RunId  INT,
    @Month  TINYINT,
    @DT1    BIGINT,
    @DT2    BIGINT,
    @WhatIf BIT = 0
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    /* ─── بخش يک: خروج مواد ─── */
    IF OBJECT_ID('tempdb..#Prod') IS NOT NULL DROP TABLE #Prod;

    SELECT  h.NUMBER  AS ProdNo,
            h.NUMBER1 AS IssueNo
    INTO    #Prod
    FROM    dbo.HEAD_LST h
    WHERE   h.TAG = 9
      AND   h.DATE_N BETWEEN @DT1 AND @DT2
      AND   EXISTS (SELECT 1 FROM dbo.HEAD_LST x
                    WHERE x.NUMBER = h.NUMBER1 AND x.TAG = 10);

    CREATE CLUSTERED INDEX IX_Prod ON #Prod(IssueNo);

    IF @WhatIf = 1
    BEGIN
        SELECT  COUNT(*) AS تعداد_برگه_توليد,
                (SELECT COUNT(*) FROM dbo.INVO_LST i
                 JOIN #Prod p ON p.IssueNo = i.NUMBER AND i.TAG = 10) AS سطر_فعلي_خروج
        FROM    #Prod;
        RETURN;
    END

    BEGIN TRAN;

    DELETE  i
    FROM    dbo.INVO_LST i
    JOIN    #Prod p ON p.IssueNo = i.NUMBER AND i.TAG = 10;

    DECLARE @deleted INT = @@ROWCOUNT;

    INSERT dbo.INVO_LST
        (NUMBER, TAG, ANBAR, CODE, VAHED_K, MEGH, MEGHK,
         N_RASID, MABL, AVRAGE, MABL_K)
    SELECT  p.IssueNo, 10, dm.ANBAR, dm.CODE, dm.VAHED_K,
            (dm.MEGH  + dm.PERT) * pl.MEGHK,
            (dm.MEGHK + dm.PERT) * pl.MEGHK,
            dm.FNUMB, 1, 1,
            (dm.MEGHK + dm.PERT) * pl.MEGHK
    FROM    #Prod p
    JOIN    dbo.INVO_LST  pl ON pl.NUMBER = p.ProdNo AND pl.TAG = 9
    JOIN    dbo.HEAD_MANF hm ON hm.FNUMB  = TRY_CAST(pl.N_KOL AS INT)
                            AND hm.GHEYMAT = @Month
    JOIN    dbo.DTL_MANF  dm ON dm.FNUMB  = hm.FNUMB;

    DECLARE @inserted INT = @@ROWCOUNT;

    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message, ContextJson)
    VALUES (@RunId, 'S07', 1,
            CONCAT(N'بازتوليد خروج مواد: ', @deleted, N' حذف، ', @inserted, N' درج'),
            (SELECT @deleted AS deleted, @inserted AS inserted FOR JSON PATH));

    COMMIT;

    /* ─── بخش دو: انبارگرداني ─── */
    DECLARE @anb INT, @grdNum INT, @grdDate INT, @countRows INT = 0;

    -- NUM3 مقدارِ شمارشِ فیزیکیِ واقعی است (برای انبارهایی که واقعاً
    -- شمارش دستی دارند، نه اسنپ‌شاتِ خودکارِ روزانه) — این رویه نمی‌تواند
    -- آن را بازتولید کند. DELETE پایین آن را همراه کل ردیف پاک می‌کرد و
    -- INSERT بعدی هرگز NUM3 را دوباره نمی‌گذاشت، پس هر بار اجرای این گام
    -- بی‌صدا پاکش می‌کرد — دقیقاً همان چیزی که برای سند ۷۲ (انبار ۳)
    -- رخ داد و کاربر تأیید کرد باگ بوده. قبل از DELETE نگهش می‌داریم و
    -- بعد از INSERT دوباره رویش می‌گذاریم.
    IF OBJECT_ID('tempdb..#Num3') IS NOT NULL DROP TABLE #Num3;

    SELECT  l.GRD_NUM, l.CODE, l.NUM3
    INTO    #Num3
    FROM    dbo.ANBGRD_LST  l
    JOIN    dbo.ANBGRD_HEAD h ON h.GRD_NUM = l.GRD_NUM
    WHERE   h.GRD_DATE BETWEEN @DT1 AND @DT2
      AND   l.NUM3 IS NOT NULL AND l.NUM3 <> 0
      AND   h.GRD_ANBAR IN (SELECT ua.Anbar FROM dbo.CC_UnitAnbar ua
                             JOIN dbo.CC_Unit u ON u.UnitId = ua.UnitId AND u.IsActive = 1
                             WHERE ua.DoStockCount = 1);

    CREATE CLUSTERED INDEX IX_Num3 ON #Num3(GRD_NUM, CODE);

    DECLARE cAnb CURSOR LOCAL FAST_FORWARD FOR
        SELECT   ua.Anbar
        FROM     dbo.CC_UnitAnbar ua
        JOIN     dbo.CC_Unit u ON u.UnitId = ua.UnitId AND u.IsActive = 1
        WHERE    ua.DoStockCount = 1
        GROUP BY ua.Anbar, ua.SeqNo      -- يک انبار در دو واحد = يک بار پردازش
        ORDER BY ua.SeqNo;

    OPEN cAnb;
    FETCH NEXT FROM cAnb INTO @anb;

    WHILE @@FETCH_STATUS = 0
    BEGIN
        DELETE  l
        FROM    dbo.ANBGRD_LST l
        JOIN    dbo.ANBGRD_HEAD h ON h.GRD_NUM = l.GRD_NUM
        WHERE   h.GRD_ANBAR = @anb AND h.GRD_DATE BETWEEN @DT1 AND @DT2;

        DECLARE cDay CURSOR LOCAL FAST_FORWARD FOR
            SELECT GRD_NUM, GRD_DATE
            FROM   dbo.ANBGRD_HEAD
            WHERE  GRD_ANBAR = @anb AND GRD_DATE BETWEEN @DT1 AND @DT2
            ORDER BY GRD_DATE;

        OPEN cDay;
        FETCH NEXT FROM cDay INTO @grdNum, @grdDate;

        WHILE @@FETCH_STATUS = 0
        BEGIN
            INSERT dbo.ANBGRD_LST (CODE, MOG, GRD_NUM)
            SELECT CODE, MAND, @grdNum FROM dbo.MOGUDI(@grdDate, @anb);

            SET @countRows += @@ROWCOUNT;
            FETCH NEXT FROM cDay INTO @grdNum, @grdDate;
        END

        CLOSE cDay;
        DEALLOCATE cDay;

        FETCH NEXT FROM cAnb INTO @anb;
    END

    CLOSE cAnb;
    DEALLOCATE cAnb;

    UPDATE  l
       SET  l.NUM3 = n.NUM3
    FROM    dbo.ANBGRD_LST l
    JOIN    #Num3 n ON n.GRD_NUM = l.GRD_NUM AND n.CODE = l.CODE;

    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message)
    VALUES (@RunId, 'S07', 1, CONCAT(N'انبارگرداني: ', @countRows, N' سطر'));

    -- ستون‌های انگلیسی برای مصرف برنامه‌ای (CostCloseController/S07_RebuildIssue)؛
    -- برای بازبینی دستی در SSMS از دو خلاصه بالا (INSERT به CC_RunLog) استفاده کنید.
    SELECT @deleted AS Deleted, @inserted AS Inserted, @countRows AS StockCount;
END
GO


/* ═══════════════════════════════════════════════════════════════════
   S08 — محاسبه انحراف مصرف

   مانده انبار مواد مصرفی تولید = انحراف مصرف
   (به شرط صفر بودن کالای در جریان ساخت)

   همان zanbekht{MM}، ولی با مبلغ ریالی و درصد نسبت به مصرف،
   تا بتوان بر اساس اهمیت مرتب کرد.
   ═══════════════════════════════════════════════════════════════════ */
CREATE OR ALTER PROCEDURE dbo.CC_sp_S08_CalcVariance
    @RunId INT,
    @Month TINYINT,
    @DT1   BIGINT,
    @DT2   BIGINT
AS
BEGIN
    SET NOCOUNT ON;

    DELETE dbo.CC_Variance WHERE RunId = @RunId;

    ---- انبارهاي «مبناي انحراف» هر واحد
    INSERT dbo.CC_Variance
        (RunId, Anbar, Code, QtyVariance, UnitRate, AmountVariance, ConsumedQty)
    SELECT  @RunId,
            h.GRD_ANBAR,
            l.CODE,
            SUM(l.MOG - ISNULL(l.NUM3, 0))                     AS QtyVar,
            MAX(ic.TotalCost)                                  AS Rate,
            SUM(l.MOG - ISNULL(l.NUM3, 0)) * MAX(ic.TotalCost) AS AmtVar,
            MAX(u.Consumed)                                    AS Consumed
    FROM    dbo.ANBGRD_LST  l
    JOIN    dbo.ANBGRD_HEAD h ON h.GRD_NUM = l.GRD_NUM
    JOIN    dbo.CC_UnitAnbar ua ON ua.Anbar = h.GRD_ANBAR AND ua.AnbarRole = 1
    LEFT    JOIN dbo.CC_ItemCost ic ON ic.Code = l.CODE AND ic.RunId = @RunId
    OUTER   APPLY (
                SELECT SUM(pl.MEGHK * d.MEGHk) AS Consumed
                FROM   dbo.HEAD_LST  hl
                JOIN   dbo.INVO_LST  pl ON pl.NUMBER = hl.NUMBER AND pl.TAG = 9
                JOIN   dbo.HEAD_MANF hm ON hm.FNUMB  = TRY_CAST(pl.N_KOL AS INT)
                                       AND hm.GHEYMAT = @Month
                JOIN   dbo.DTL_MANF  d  ON d.FNUMB   = hm.FNUMB
                                       AND CAST(d.CODE AS BIGINT) = l.CODE
                WHERE  hl.TAG = 9 AND hl.DATE_N BETWEEN @DT1 AND @DT2
            ) u
    WHERE   h.GRD_DATE BETWEEN @DT1 AND @DT2
    GROUP BY h.GRD_ANBAR, l.CODE
    HAVING  ABS(SUM(l.MOG - ISNULL(l.NUM3, 0))) > 0.0001;

    ---- کالاي کليدي: بالاي يک درصد کل انحراف
    DECLARE @total FLOAT =
        (SELECT SUM(ABS(ISNULL(AmountVariance, 0)))
         FROM dbo.CC_Variance WHERE RunId = @RunId);

    IF @total > 0
        UPDATE dbo.CC_Variance
           SET IsKeyItem = 1
         WHERE RunId = @RunId
           AND ABS(ISNULL(AmountVariance, 0)) > @total * 0.01;

    ---- CHK-11: انحراف روي ماده‌اي که در هيچ فرمولي مصرف نشده
    /* آستانه لازم است: قبلاً هر رديفِ انحراف گزارش مي‌شد، حتي صفر. */
    DECLARE @thr11 FLOAT =
        ISNULL((SELECT Threshold FROM dbo.CC_CheckRule WHERE RuleCode = 'CHK-11'), 1000);

    DELETE dbo.CC_Exception WHERE RunId = @RunId AND RuleCode = 'CHK-11';

    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, Anbar, Code, Amount, Description)
    SELECT  @RunId, 'S08', 'CHK-11', 11, 1, v.Anbar, v.Code, v.AmountVariance,
            N'انحراف روي ماده‌اي که در هيچ فرمول اين ماه مصرف نشده'
    FROM    dbo.CC_Variance v
    WHERE   v.RunId = @RunId
      AND   ISNULL(v.ConsumedQty, 0) = 0
      AND   ABS(ISNULL(v.AmountVariance, 0)) > @thr11;

    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message, ContextJson)
    SELECT  @RunId, 'S08', 1,
            CONCAT(N'انحراف مصرف: ', COUNT(*), N' کالا، جمع ',
                   FORMAT(SUM(ISNULL(AmountVariance,0)), 'N0'), N' ريال'),
            (SELECT COUNT(*) AS items,
                    SUM(CASE WHEN IsKeyItem = 1 THEN 1 ELSE 0 END) AS keyItems,
                    SUM(ISNULL(AmountVariance,0)) AS netAmount
             FROM dbo.CC_Variance WHERE RunId = @RunId FOR JSON PATH)
    FROM    dbo.CC_Variance WHERE RunId = @RunId;

    -- ستون‌های انگلیسی برای مصرف برنامه‌ای (S08_CalcVariance.VarianceSummary)
    SELECT  COUNT(*)                                        AS Items,
            SUM(CASE WHEN IsKeyItem = 1 THEN 1 ELSE 0 END)  AS KeyItems,
            SUM(ISNULL(AmountVariance, 0))                  AS NetAmount,
            SUM(ABS(ISNULL(AmountVariance, 0)))             AS GrossAmount
    FROM    dbo.CC_Variance WHERE RunId = @RunId;
END
GO


/* ═══════════════════════════════════════════════════════════════════
   S09a — تولید پیشنهاد پیش‌فرض

   زنجیره سه‌مرحله‌ای:
     ۱) فرمول مقصد ماه قبل امسال هم هست  → همان تصمیم (Manual)
     ۲) نیست ولی ماده مصرف شده           → تسهیم (Prorata)
     ۳) ماده اصلاً مصرف نشده             → بدون تخصیص (Ignore)

   کلید حمل تصمیم بین ماه‌ها TargetCode است نه TargetFNUMB، چون
   GHEYMAT شماره ماه است و فرمول هر ماه FNUMB جداگانه دارد.
   ═══════════════════════════════════════════════════════════════════ */
CREATE OR ALTER PROCEDURE dbo.CC_sp_S09a_SeedDecisions
    @RunId INT,
    @Month TINYINT,
    @DT1   BIGINT,
    @DT2   BIGINT
AS
BEGIN
    SET NOCOUNT ON;

    DELETE dbo.CC_VarianceDecision WHERE RunId = @RunId;

    -- CC_Variance يک رديف به ازای هر (RunId,Anbar,Code) دارد؛ اگر مستقيم
    -- ازش INSERT کنيم، کالاهای چندانباره چند بار seed می‌شوند و همان
    -- مشکلِ تکرارِ CC_VarianceDecision که در Client/GetVariances/S09 رفع
    -- شد اينجا هم دوباره رخ می‌دهد. اول به ازای هر کد جمع می‌زنيم.
    ;WITH VarByCode AS (
        SELECT  Code, SUM(ConsumedQty) AS ConsumedQty
        FROM    dbo.CC_Variance
        WHERE   RunId = @RunId
        GROUP BY Code
    ),
    Prev AS (
        SELECT  d.Code, d.Mode, d.TargetCode,
                ROW_NUMBER() OVER (PARTITION BY d.Code
                                   ORDER BY d.DecisionId DESC) AS rn
        FROM    dbo.CC_VarianceDecision d
        JOIN    dbo.CC_Run r ON r.RunId = d.RunId
        WHERE   r.Status = 3            -- فقط از اجراهاي تکميل‌شده
          AND   d.RunId <> @RunId
    )
    INSERT dbo.CC_VarianceDecision
        (RunId, Code, Mode, TargetCode, TargetFNUMB, DecidedBy, Note)
    SELECT  @RunId,
            v.Code,
            CASE
              WHEN p.Mode = 1 AND hm.FNUMB IS NOT NULL THEN 1   -- ادامه تصميم قبلي
              WHEN ISNULL(v.ConsumedQty, 0) > 0         THEN 2   -- تسهيم
              ELSE 3                                             -- بدون تخصيص
            END,
            CASE WHEN hm.FNUMB IS NOT NULL THEN p.TargetCode END,
            hm.FNUMB,
            N'system',
            CASE
              WHEN p.Mode = 1 AND hm.FNUMB IS NOT NULL
                   THEN N'مثل ماه قبل'
              WHEN p.Mode = 1 AND hm.FNUMB IS NULL
                   THEN N'فرمول مقصد ماه قبل امسال نيست — تسهيم'
              WHEN ISNULL(v.ConsumedQty, 0) = 0
                   THEN N'ماده در هيچ فرمولي مصرف نشده — بررسي شود'
              ELSE N'تصميم جديد'
            END
    FROM    VarByCode v
    LEFT    JOIN Prev p ON p.Code = v.Code AND p.rn = 1
    OUTER   APPLY (SELECT TOP 1 h.FNUMB
                   FROM   dbo.HEAD_MANF h
                   WHERE  CAST(h.CODE AS BIGINT) = p.TargetCode
                     AND  h.GHEYMAT = @Month
                   ORDER BY h.FNUMB DESC) hm;

    ---- CHK-12: تصميم ماه قبل قابل ادامه نيست
    DELETE dbo.CC_Exception WHERE RunId = @RunId AND RuleCode = 'CHK-12';

    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, Code, Description)
    SELECT  @RunId, 'S09', 'CHK-12', 15, 1, d.Code,
            N'فرمول مقصد ماه قبل در اين ماه وجود ندارد؛ پيش‌فرض روي تسهيم رفت'
    FROM    dbo.CC_VarianceDecision d
    WHERE   d.RunId = @RunId
      AND   d.Note LIKE N'%امسال نيست%';

    SELECT  CASE Mode WHEN 1 THEN N'اختصاص'
                      WHEN 2 THEN N'تسهيم'
                      ELSE N'بدون تخصيص' END AS حالت,
            COUNT(*) AS تعداد
    FROM    dbo.CC_VarianceDecision
    WHERE   RunId = @RunId
    GROUP BY Mode ORDER BY Mode;
END
GO


/* ═══════════════════════════════════════════════════════════════════
   S09 — اعمال تصمیم‌ها

   Manual   کل انحراف کالا به یک فرمول مشخص
   Prorata  تسهیم بین فرمول‌هایی که آن ماده را مصرف کرده‌اند
   Ignore   دست‌نخورده در حساب ۷۷۲ می‌ماند

   تغییر روی MEGHk انجام می‌شود، به ازای یک واحد محصول:
   مقدار افزوده = سهم انحراف ÷ مقدار تولید همان محصول
   ═══════════════════════════════════════════════════════════════════ */
CREATE OR ALTER PROCEDURE dbo.CC_sp_S09_ApplyDecisions
    @RunId  INT,
    @Month  TINYINT,
    @DT1    BIGINT,
    @DT2    BIGINT,
    @WhatIf BIT = 0
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    ---- مقدار توليد هر فرمول در ماه
    IF OBJECT_ID('tempdb..#Prod') IS NOT NULL DROP TABLE #Prod;

    SELECT  TRY_CAST(pl.N_KOL AS INT) AS FNUMB,
            SUM(pl.MEGHK)             AS ProdQty
    INTO    #Prod
    FROM    dbo.HEAD_LST h
    JOIN    dbo.INVO_LST pl ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
    WHERE   h.TAG = 9 AND h.DATE_N BETWEEN @DT1 AND @DT2
      AND   TRY_CAST(pl.N_KOL AS INT) IS NOT NULL
    GROUP BY TRY_CAST(pl.N_KOL AS INT)
    HAVING  SUM(pl.MEGHK) > 0;

    CREATE UNIQUE CLUSTERED INDEX IX_Prod ON #Prod(FNUMB);

    ---- سهم هر فرمول از انحراف هر ماده
    IF OBJECT_ID('tempdb..#Share') IS NOT NULL DROP TABLE #Share;

    -- CC_Variance يک رديف به ازای هر (RunId,Anbar,Code) دارد؛ تصميم‌ها
    -- در سطح کالا هستند، نه انبار. جوين مستقيم به CC_Variance برای
    -- کالاهای چندانباره چند رديف #Share توليد می‌کرد و UPDATE پايين
    -- فقط يکی را (به‌صورت غيرقطعی) اعمال می‌کرد — انحراف انبارهای
    -- ديگر آن کالا اصلاً به فرمول نمی‌رسيد و «باقيمانده» هرگز صفر
    -- نمی‌شد. اول به ازای هر کد جمع می‌زنيم.
    ;WITH VarByCode AS (
        SELECT  Code, SUM(QtyVariance) AS QtyVariance
        FROM    dbo.CC_Variance
        WHERE   RunId = @RunId
        GROUP BY Code
    ),
    Usage AS (
        SELECT  d.FNUMB,
                CAST(d.CODE AS BIGINT) AS Code,
                p.ProdQty * d.MEGHk    AS UsedQty
        FROM    dbo.DTL_MANF  d
        JOIN    dbo.HEAD_MANF hm ON hm.FNUMB = d.FNUMB AND hm.GHEYMAT = @Month
        JOIN    #Prod p ON p.FNUMB = d.FNUMB
        WHERE   d.MEGHk > 0
    )
    SELECT  u.FNUMB,
            u.Code,
            v.QtyVariance,
            dc.Mode,
            CASE
              -- اختصاص: کل انحراف به همان يک فرمول
              WHEN dc.Mode = 1 AND u.FNUMB = dc.TargetFNUMB THEN 1.0
              -- تسهيم: به نسبت مصرف
              WHEN dc.Mode = 2
                   THEN u.UsedQty / NULLIF(SUM(u.UsedQty) OVER (PARTITION BY u.Code), 0)
              ELSE 0
            END AS Ratio
    INTO    #Share
    FROM    Usage u
    JOIN    VarByCode                v  ON v.Code  = u.Code
    JOIN    dbo.CC_VarianceDecision  dc ON dc.Code = u.Code AND dc.RunId = @RunId
    WHERE   dc.Mode IN (1, 2);

    DELETE #Share WHERE Ratio IS NULL OR Ratio = 0;

    IF @WhatIf = 1
    BEGIN
        SELECT  s.FNUMB                              AS شماره_فرمول,
                s.Code                               AS کد_ماده,
                st.NAME                              AS نام_ماده,
                CASE s.Mode WHEN 1 THEN N'اختصاص'
                            ELSE N'تسهيم' END        AS حالت,
                s.QtyVariance                        AS کل_انحراف,
                s.Ratio                              AS سهم,
                s.QtyVariance * s.Ratio              AS مقدار_سهم,
                p.ProdQty                            AS مقدار_توليد,
                s.QtyVariance * s.Ratio / p.ProdQty  AS افزايش_در_فرمول
        FROM    #Share s
        JOIN    #Prod  p  ON p.FNUMB = s.FNUMB
        LEFT    JOIN dbo.STUF_DEF st ON TRY_CAST(st.CODE AS BIGINT) = s.Code
        ORDER BY ABS(s.QtyVariance * s.Ratio) DESC;
        RETURN;
    END

    BEGIN TRAN;

    -- ⚠ هر سه ستون با هم، طبق قراردادی که فرم فرمولِ نرم‌افزار قدیمی دارد:
    --     MEGHk = MEGH * VAHEDS.NESBAT
    --     MABLK = (PERT + MEGHk) * SMABL
    --
    -- نسخه‌ی قبلی فقط MEGHk را می‌نوشت (چون S11 برای بها همان را می‌خواند) و
    -- «مقدار» را دست‌نخورده می‌گذاشت. ولی MEGH مرده نیست: خودِ S07 در همین
    -- فایل، مقدارِ فیزیکیِ حواله‌ی خروج را از روی (dm.MEGH + dm.PERT)
    -- می‌سازد. نتیجه این بود که هر بار اجرای S09 دو ستون را از هم دورتر
    -- می‌کرد و انحراف بین اجراها انباشته می‌شد — پس از یک پاکسازیِ کامل،
    -- تنها چند بار اجرای دوباره‌ی گام‌ها ۳۱ ردیف تازه ناهماهنگ ساخت.
    -- MABLK هم PERT را جا انداخته بود.
    UPDATE  d
       SET  d.MEGH  = d.MEGH  + (s.QtyVariance * s.Ratio / p.ProdQty) / vv.NESBAT,
            d.MEGHk = d.MEGHk + (s.QtyVariance * s.Ratio / p.ProdQty),
            d.MABLK = (ISNULL(d.SMABL, 0) *
                            (ISNULL(d.PERT, 0) + d.MEGHk
                             + (s.QtyVariance * s.Ratio / p.ProdQty)))
    OUTPUT  @RunId, 'S09', inserted.FNUMB,
            NULL, TRY_CAST(inserted.CODE AS BIGINT), 'MEGHk',
            deleted.MEGHk, inserted.MEGHk,
            N'تخصيص انحراف مصرف'
      INTO  dbo.CC_FormulaChange
            (RunId, StepCode, FNUMB, ParentCode, ChildCode,
             FieldName, OldValue, NewValue, Reason)
    FROM    dbo.DTL_MANF d
    JOIN    #Share s ON s.FNUMB = d.FNUMB
                    AND s.Code  = CAST(d.CODE AS BIGINT)
    JOIN    #Prod  p ON p.FNUMB = d.FNUMB
    -- JOIN و نه LEFT JOIN: بدون نسبتِ واحد نمی‌شود «مقدار» را حساب کرد و
    -- نوشتنِ عدد حدسی بدتر از رد کردنِ آن ردیف است. همان کالاها در CHK
    -- به‌عنوان «واحد ناقص» دیده می‌شوند.
    JOIN    dbo.VAHEDS vv ON TRY_CAST(vv.CODE AS BIGINT) = TRY_CAST(d.CODE AS BIGINT)
                         AND vv.VAHED = d.VAHED_K
                         AND vv.NESBAT <> 0;

    DECLARE @n INT = @@ROWCOUNT;

    ---- ثبت مقدار اعمال‌شده در تصميم‌ها
    UPDATE  dc
       SET  dc.AppliedQty = x.Applied
    FROM    dbo.CC_VarianceDecision dc
    JOIN   (SELECT Code, SUM(QtyVariance * Ratio) AS Applied
            FROM   #Share GROUP BY Code) x ON x.Code = dc.Code
    WHERE   dc.RunId = @RunId;

    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message)
    VALUES (@RunId, 'S09', 1,
            CONCAT(N'تخصيص انحراف: ', @n, N' سطر فرمول به‌روز شد'));

    COMMIT;

    -- ستون انگلیسی برای مصرف برنامه‌ای (S09_ApplyDecisions.ApplyResult)
    SELECT @n AS Value;
END
GO


PRINT N'رويه‌هاي S07 تا S09 ايجاد شدند.';
GO
";
            TryExecuteCostCloseBatch(db, varianceSteps,
                "CC_sp_S07_RebuildIssue، CC_sp_S08_CalcVariance، CC_sp_S09_ApplyDecisions، CC_sp_S09a_SeedDecisions",
                "اسکریپت 17-variance-steps.sql را اجرا کنید (به CC_Variance, CC_VarianceDecision, CC_UnitAnbar نیاز دارد).");

            // --- 18-margin-report-approve.sql ---
            string marginReportApprove = @"
/* ═══════════════════════════════════════════════════════════════════
   S12 تا S14 — سود کالا، گزارش هیئت‌مدیره، تأیید نهایی

   S12  سود و زیان به تفکیک کالا + اعمال هدف حاشیه
   S13  داده گزارش اکسل
   S14  تأیید و قفل دوره

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر
   نصب فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

-- بدون این دو، S12 که در CC_ItemMargin (ستون محاسباتی PERSISTED) DELETE/INSERT
-- می‌کند با خطای 1934 شکست می‌خورد.
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

/* جدول نتیجه سود کالا */
IF OBJECT_ID('dbo.CC_ItemMargin','U') IS NULL
CREATE TABLE dbo.CC_ItemMargin (
    Id            BIGINT IDENTITY(1,1) PRIMARY KEY,
    RunId         INT      NOT NULL,
    Code          BIGINT   NOT NULL,
    QtySold       FLOAT    NOT NULL DEFAULT 0,
    WeightKg      FLOAT    NULL,
    SalesAmount   FLOAT    NOT NULL DEFAULT 0,   -- مبلغ خالص فروش
    CostAmount    FLOAT    NOT NULL DEFAULT 0,   -- بهاي تمام‌شده کالاي فروش‌رفته
    Profit        AS (SalesAmount - CostAmount) PERSISTED,
    UnitCost      FLOAT    NULL,
    UnitPrice     FLOAT    NULL,
    CalculatedAt  DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_CC_ItemMargin UNIQUE (RunId, Code)
);
GO


/* ═══════════════════════════════════════════════════════════════════
   S12 — محاسبه سود و زیان کالا

   فروش    از فاکتورهای TAG=2
   بها     از حساب قیمت تمام‌شده (GHEYMAT) به تفکیک کالا
   ═══════════════════════════════════════════════════════════════════ */
CREATE OR ALTER PROCEDURE dbo.CC_sp_S12_CalcMargin
    @RunId INT,
    @Month TINYINT,
    @DT1   BIGINT,
    @DT2   BIGINT
AS
BEGIN
    SET NOCOUNT ON;

    DELETE dbo.CC_ItemMargin WHERE RunId = @RunId;

    ;WITH Forush AS (
        SELECT  CAST(i.CODE AS BIGINT)                       AS Code,
                SUM(i.MEGHk)                                 AS Qty,
                SUM(i.MEGH)                                  AS Weight,
                SUM(i.MABL_K - ISNULL(i.N_MOIN, 0))          AS NetSales
        FROM    dbo.INVO_LST i
        JOIN    dbo.HEAD_LST h ON h.NUMBER = i.NUMBER AND h.TAG = i.TAG
        WHERE   i.TAG = 2 AND h.DATE_N BETWEEN @DT1 AND @DT2
        GROUP BY CAST(i.CODE AS BIGINT)
    ),
    Baha AS (
        -- بهاي تمام‌شده کالاي فروش‌رفته از سند حسابداري
        SELECT  TRY_CAST(d.HES_M AS BIGINT) AS Code,
                SUM(d.BED) - SUM(d.BES)     AS Cost
        FROM    dbo.DEED_DTL d
        JOIN    dbo.DEED_HED h ON h.N_S = d.N_S
        WHERE   d.TAG = 13
          AND   h.DATE_S BETWEEN @DT1 AND @DT2
          AND   TRY_CAST(d.HES_M AS BIGINT) IS NOT NULL
        GROUP BY TRY_CAST(d.HES_M AS BIGINT)
    )
    INSERT dbo.CC_ItemMargin
        (RunId, Code, QtySold, WeightKg, SalesAmount, CostAmount, UnitCost, UnitPrice)
    SELECT  @RunId,
            f.Code,
            f.Qty,
            f.Weight,
            f.NetSales,
            ISNULL(b.Cost, ISNULL(ic.TotalCost, 0) * f.Qty),
            /* کفِ مقداري، نه «مخالف صفر»: مقدارِ يک‌ميليونيمِ واحد واقعي
               نيست و تقسيم بر آن نرخِ نجومي مي‌سازد. */
            CASE WHEN ABS(f.Qty) > 0.000001
                 THEN ISNULL(b.Cost, ISNULL(ic.TotalCost,0) * f.Qty) / f.Qty END,
            CASE WHEN ABS(f.Qty) > 0.000001 THEN f.NetSales / f.Qty END
    FROM    Forush f
    LEFT    JOIN Baha b ON b.Code = f.Code
    LEFT    JOIN dbo.CC_ItemCost ic ON ic.Code = f.Code AND ic.RunId = @RunId
    WHERE   f.Qty <> 0;

    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message, ContextJson)
    SELECT  @RunId, 'S12', 1,
            CONCAT(N'سود کالا: ', COUNT(*), N' کالا، ',
                   SUM(CASE WHEN Profit < 0 THEN 1 ELSE 0 END), N' زيان‌ده'),
            (SELECT COUNT(*) AS items,
                    SUM(CASE WHEN Profit < 0 THEN 1 ELSE 0 END) AS lossItems,
                    SUM(SalesAmount) AS totalSales,
                    SUM(CostAmount)  AS totalCost,
                    SUM(SalesAmount) - SUM(CostAmount) AS totalProfit
             FROM dbo.CC_ItemMargin WHERE RunId = @RunId FOR JSON PATH)
    FROM    dbo.CC_ItemMargin WHERE RunId = @RunId;

    -- ستون‌های انگلیسی برای مصرف برنامه‌ای (S12_CalcMargin.MarginSummary)
    SELECT  COUNT(*)                                              AS Items,
            SUM(CASE WHEN Profit < 0 THEN 1 ELSE 0 END)           AS LossItems,
            SUM(SalesAmount)                                      AS TotalSales,
            SUM(CostAmount)                                       AS TotalCost,
            SUM(SalesAmount) - SUM(CostAmount)                    AS TotalProfit
    FROM    dbo.CC_ItemMargin WHERE RunId = @RunId;
END
GO


/* ═══════════════════════════════════════════════════════════════════
   S12b — اعمال هدف حاشیه سود

   وقتی زیان یک کالا صفر می‌شود، مبلغ آن از بهای تمام‌شده‌اش کم می‌شود.
   این مبلغ یا (الف) به یک کالاي متعادل‌کننده‌ي دستيِ واحد اضافه مي‌شود
   (TargetKind=1/2 با BalancingCode مشخص)، يا (ب) با «پخش خودکار»
   (TargetKind=4) متناسب با سود، بين همه‌ي کالاهاي سودده و بدون هدفِ
   موجود در آن اجرا پخش مي‌شود — چون يک کالاي زيان‌ده معمولاً از ظرفيتِ
   يک کالاي سودده‌ي تنها بيشتر است.

   تغییر روی IMBIBE_MANF فرمول انجام می‌گیرد، چون تنها جزئی است
   که مستقل از مواد قابل تنظیم است.
   ═══════════════════════════════════════════════════════════════════ */
CREATE OR ALTER PROCEDURE dbo.CC_sp_S12b_ApplyMarginTargets
    @RunId  INT,
    @Month  TINYINT,
    @DT1    BIGINT,
    @DT2    BIGINT,
    @WhatIf BIT = 1
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    IF OBJECT_ID('tempdb..#Adj') IS NOT NULL DROP TABLE #Adj;

    ---- مبلغ تعديل لازم براي هر کالاي هدف‌دار (دستي يا خودکار)
    SELECT  m.Code,
            t.TargetKind,
            t.TargetPct,
            t.BalancingCode,
            m.SalesAmount,
            m.CostAmount,
            m.QtySold,
            CASE t.TargetKind
                 WHEN 1 THEN m.CostAmount - m.SalesAmount                    -- سود صفر
                 WHEN 2 THEN m.CostAmount - m.SalesAmount * (1 - t.TargetPct/100.0)
                 WHEN 4 THEN m.CostAmount - m.SalesAmount                    -- سود صفر + پخش خودکار
                 ELSE 0 END AS AdjustAmount
    INTO    #Adj
    FROM    dbo.CC_ItemMargin m
    JOIN    dbo.CC_MarginTarget t ON t.Code = m.Code AND t.IsActive = 1
    WHERE   m.RunId = @RunId
      AND   t.TargetKind IN (1, 2, 4)
      AND   m.QtySold <> 0;

    DELETE #Adj WHERE ABS(AdjustAmount) < 1;

    ---- استخر پخش خودکار: کالاهاي سودده‌اي که خودشان هدف يا
    -- متعادل‌کننده‌ي دستيِ کسي نيستند (تا تعارض با تخصيص دستي پيش نيايد)
    IF OBJECT_ID('tempdb..#Pool') IS NOT NULL DROP TABLE #Pool;

    SELECT  m.Code, m.Profit, m.QtySold
    INTO    #Pool
    FROM    dbo.CC_ItemMargin m
    WHERE   m.RunId = @RunId
      AND   m.Profit > 0
      AND   m.QtySold <> 0
      AND   m.Code NOT IN (SELECT Code FROM #Adj)
      AND   m.Code NOT IN (SELECT BalancingCode FROM #Adj WHERE BalancingCode IS NOT NULL);

    DECLARE @TotalAutoAdjust FLOAT = (SELECT ISNULL(SUM(AdjustAmount), 0) FROM #Adj WHERE TargetKind = 4);
    DECLARE @TotalPoolProfit FLOAT = (SELECT ISNULL(SUM(Profit), 0) FROM #Pool);

    IF @TotalAutoAdjust > @TotalPoolProfit
    BEGIN
        SELECT  @TotalAutoAdjust AS مجموع_زيان_پخش_خودکار,
                @TotalPoolProfit AS مجموع_سود_استخر;

        RAISERROR(N'مجموع زيان کالاهاي «پخش خودکار» از مجموع سود کالاهاي سودده‌ي موجود (استخر) بيشتر است؛ بدون منفي‌شدن نرخ جذب امکان پخش کامل نيست — يک يا چند کالا را از حالت «پخش خودکار» خارج کنيد يا اهداف دستي را کاهش دهيد.', 16, 1);
        RETURN;
    END

    IF OBJECT_ID('tempdb..#AutoShare') IS NOT NULL DROP TABLE #AutoShare;

    SELECT  p.Code,
            p.QtySold AS Qty,
            (p.Profit / NULLIF(@TotalPoolProfit, 0)) * @TotalAutoAdjust AS Amount
    INTO    #AutoShare
    FROM    #Pool p
    WHERE   @TotalAutoAdjust <> 0;

    ---- تجميع مبلغ افزايشيِ هر متعادل‌کننده — دستي و سهم پخش خودکار با هم
    IF OBJECT_ID('tempdb..#BalancerAgg') IS NOT NULL DROP TABLE #BalancerAgg;

    SELECT  Code, SUM(Amount) AS Amount, MAX(Qty) AS Qty
    INTO    #BalancerAgg
    FROM (
        SELECT  a.BalancingCode AS Code, a.AdjustAmount AS Amount, bm.QtySold AS Qty
        FROM    #Adj a
        JOIN    dbo.CC_ItemMargin bm ON bm.Code = a.BalancingCode AND bm.RunId = @RunId
        WHERE   a.BalancingCode IS NOT NULL AND bm.QtySold <> 0
        UNION ALL
        SELECT  Code, Amount, Qty FROM #AutoShare
    ) u
    GROUP BY Code;

    ---- هشدار: کالاي متعادل‌کننده زيان‌ده مي‌شود
    IF OBJECT_ID('tempdb..#Warn') IS NOT NULL DROP TABLE #Warn;

    SELECT  ba.Code                    AS BalancingCode,
            ba.Amount                  AS AdjustAmount,
            bm.Profit                  AS BalancerProfitBefore,
            bm.Profit - ba.Amount      AS BalancerProfitAfter
    INTO    #Warn
    FROM    #BalancerAgg ba
    JOIN    dbo.CC_ItemMargin bm ON bm.Code = ba.Code AND bm.RunId = @RunId
    WHERE   bm.Profit - ba.Amount < 0
      AND   bm.Profit >= 0;

    ---- نگهبان: نرخ جذب منفي
    -- هشدار #Warn بالا فقط سودِ کالاي متعادل‌کننده را مي‌سنجد، نه نرخي که
    -- واقعاً نوشته مي‌شود. اگر مبلغ تعديل از جذب فعلي بزرگ‌تر باشد،
    -- IMBIBE_MANF منفي مي‌شود — نرخ جذب دستمزدِ منفي در بهاي تمام‌شده
    -- بي‌معناست و S11 همان را به کل درخت محصول منتشر مي‌کند. اين حالت
    -- روي داده واقعي ديده شد: کالايي که نرخ کاردکسش صفر بود (CHK-14) با
    -- هدف «سود صفر»، جذب متعادل‌کننده را به عدد منفي برد.
    IF OBJECT_ID('tempdb..#Neg') IS NOT NULL DROP TABLE #Neg;

    SELECT q.Code, q.Naghsh, q.NerkhBefore, q.NerkhAfter
    INTO   #Neg
    FROM (
        SELECT  CAST(hm.CODE AS BIGINT) AS Code,
                N'کالاي هدف' AS Naghsh,
                hm.IMBIBE_MANF AS NerkhBefore,
                hm.IMBIBE_MANF - (a.AdjustAmount / NULLIF(a.QtySold, 0)) AS NerkhAfter
        FROM    dbo.HEAD_MANF hm
        JOIN    #Adj a ON CAST(hm.CODE AS BIGINT) = a.Code
        WHERE   hm.GHEYMAT = @Month
        UNION ALL
        SELECT  CAST(hm.CODE AS BIGINT),
                N'متعادل‌کننده',
                hm.IMBIBE_MANF,
                hm.IMBIBE_MANF + (ba.Amount / NULLIF(ba.Qty, 0))
        FROM    dbo.HEAD_MANF hm
        JOIN    #BalancerAgg ba ON CAST(hm.CODE AS BIGINT) = ba.Code
        WHERE   hm.GHEYMAT = @Month
    ) q
    WHERE  q.NerkhAfter < 0;

    IF @WhatIf = 1
    BEGIN
        SELECT  a.Code               AS کد_کالا,
                s.NAME               AS نام_کالا,
                a.SalesAmount        AS فروش,
                a.CostAmount         AS بها,
                a.SalesAmount - a.CostAmount AS سود_فعلي,
                a.AdjustAmount       AS مبلغ_تعديل,
                a.TargetKind         AS نوع_هدف,
                a.BalancingCode      AS کالاي_متعادل_کننده,
                sb.NAME              AS نام_متعادل_کننده
        FROM    #Adj a
        LEFT    JOIN dbo.STUF_DEF s  ON TRY_CAST(s.CODE  AS BIGINT) = a.Code
        LEFT    JOIN dbo.STUF_DEF sb ON TRY_CAST(sb.CODE AS BIGINT) = a.BalancingCode
        ORDER BY ABS(a.AdjustAmount) DESC;

        ---- سهم هر کالا از پخش خودکار — براي پيش‌نمايش
        SELECT  au.Code            AS کد_کالا,
                s.NAME             AS نام_کالا,
                au.Amount          AS سهم_از_پخش_خودکار,
                pm.Profit          AS سود_قبل,
                pm.Profit - au.Amount AS سود_بعد
        FROM    #AutoShare au
        JOIN    dbo.CC_ItemMargin pm ON pm.Code = au.Code AND pm.RunId = @RunId
        LEFT    JOIN dbo.STUF_DEF s ON TRY_CAST(s.CODE AS BIGINT) = au.Code
        ORDER BY au.Amount DESC;

        SELECT  w.BalancingCode           AS متعادل_کننده,
                w.BalancerProfitBefore    AS سود_قبل,
                w.BalancerProfitAfter     AS سود_بعد,
                N'کالاي متعادل‌کننده زيان‌ده مي‌شود' AS هشدار
        FROM    #Warn w;

        SELECT  n.Code        AS کد_کالا,
                n.Naghsh      AS نقش,
                n.NerkhBefore AS نرخ_جذب_فعلي,
                n.NerkhAfter  AS نرخ_جذب_پس_از_اعمال,
                N'نرخ جذب منفي مي‌شود — اعمال نخواهد شد' AS خطا
        FROM    #Neg n;

        RETURN;
    END

    IF EXISTS (SELECT 1 FROM #Neg)
    BEGIN
        SELECT  n.Code        AS کد_کالا,
                n.Naghsh      AS نقش,
                n.NerkhBefore AS نرخ_جذب_فعلي,
                n.NerkhAfter  AS نرخ_جذب_پس_از_اعمال
        FROM    #Neg n;

        RAISERROR(N'اعمال هدف حاشيه سود، نرخ جذب را منفي مي‌کند و بهاي تمام‌شده را خراب مي‌کند؛ کالاي متعادل‌کننده يا هدف را تغيير دهيد.', 16, 1);
        RETURN;
    END

    BEGIN TRAN;

    ---- کاهش بهاي کالاي هدف: تعديل نرخ جذب دستمزد فرمول
    UPDATE  hm
       SET  hm.IMBIBE_MANF = hm.IMBIBE_MANF - (a.AdjustAmount / NULLIF(a.QtySold, 0))
    OUTPUT  @RunId, 'S12', inserted.FNUMB,
            TRY_CAST(inserted.CODE AS BIGINT), NULL, 'IMBIBE_MANF',
            deleted.IMBIBE_MANF, inserted.IMBIBE_MANF,
            N'هدف حاشيه سود'
      INTO  dbo.CC_FormulaChange
            (RunId, StepCode, FNUMB, ParentCode, ChildCode,
             FieldName, OldValue, NewValue, Reason)
    FROM    dbo.HEAD_MANF hm
    JOIN    #Adj a ON CAST(hm.CODE AS BIGINT) = a.Code
    WHERE   hm.GHEYMAT = @Month;

    DECLARE @n1 INT = @@ROWCOUNT;

    ---- افزايش بهاي کالاي متعادل‌کننده (دستي يا خودکار) به همان مبلغ
    UPDATE  hm
       SET  hm.IMBIBE_MANF = hm.IMBIBE_MANF + (ba.Amount / NULLIF(ba.Qty, 0))
    OUTPUT  @RunId, 'S12', inserted.FNUMB,
            TRY_CAST(inserted.CODE AS BIGINT), NULL, 'IMBIBE_MANF',
            deleted.IMBIBE_MANF, inserted.IMBIBE_MANF,
            N'جذب اثر معکوس هدف حاشيه سود'
      INTO  dbo.CC_FormulaChange
            (RunId, StepCode, FNUMB, ParentCode, ChildCode,
             FieldName, OldValue, NewValue, Reason)
    FROM    dbo.HEAD_MANF hm
    JOIN    #BalancerAgg ba ON CAST(hm.CODE AS BIGINT) = ba.Code
    WHERE   hm.GHEYMAT = @Month;

    DECLARE @n2 INT = @@ROWCOUNT;

    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message)
    VALUES (@RunId, 'S12', 1,
            CONCAT(N'هدف حاشيه سود: ', @n1, N' کالاي هدف، ', @n2, N' متعادل‌کننده (دستي+پخش خودکار)'));

    COMMIT;

    SELECT @n1 AS کالاي_هدف, @n2 AS متعادل_کننده;
END
GO


/* ═══════════════════════════════════════════════════════════════════
   S13 — داده گزارش هیئت‌مدیره

   شیت‌های موجود گزارش اکسل شما، به‌علاوه شیت جدید «خلاصه اجرا».
   خروجی چند مجموعه است که سمت سرور با ClosedXML به اکسل تبدیل می‌شود.
   ═══════════════════════════════════════════════════════════════════ */
CREATE OR ALTER PROCEDURE dbo.CC_sp_S13_ReportData
    @RunId INT
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @Month TINYINT, @DT1 BIGINT, @DT2 BIGINT;
    SELECT @Month = PeriodMonth, @DT1 = DateFrom, @DT2 = DateTo
    FROM   dbo.CC_Run WHERE RunId = @RunId;

    ---- ۱) سود کالا به کالا
    SELECT  m.Code                        AS کد_کالا,
            s.NAME                        AS نام_کالا,
            @Month                        AS ماه,
            m.WeightKg                    AS وزن_به_کيلو,
            m.QtySold                     AS مقدار_کل,
            m.SalesAmount                 AS مبلغ_خالص,
            m.CostAmount                  AS مبلغ_ريالي,
            m.Profit                      AS سود,
            /* ⚠️ آستانه، نه فقط «مخالف صفر». کالايي با يک ريال فروش
               درصدِ ۴۳ ميلياردي مي‌گرفت؛ عددي که نه خوانا بود و نه در
               اکسل جا مي‌شد (خروجي را با OverflowException مي‌انداخت).
               همان قاعده‌ي «زير ۱۰۰۰ ريال صفر است». */
            CASE WHEN ABS(m.SalesAmount) >= 1000
                 THEN ROUND(m.Profit / m.SalesAmount * 100, 0) END AS درصد
    FROM    dbo.CC_ItemMargin m
    LEFT    JOIN dbo.STUF_DEF s ON TRY_CAST(s.CODE AS BIGINT) = m.Code
    WHERE   m.RunId = @RunId
    ORDER BY m.Profit;

    ---- ۲) خلاصه اجرا — شيت جديدي که امروز وجود ندارد
    SELECT  r.RunId                       AS شماره_اجرا,
            r.FiscalYear                  AS سال,
            r.PeriodMonth                 AS ماه,
            r.RunNo                       AS نوبت,
            CASE r.RunKind WHEN 2 THEN N'قطعي' ELSE N'آزمايشي' END AS نوع,
            r.StartedByUser               AS کاربر,
            r.ApprovedByUser              AS تأييدکننده,
            (SELECT COUNT(*) FROM dbo.CC_FormulaChange WHERE RunId = @RunId)
                                          AS تعداد_تغيير_فرمول,
            (SELECT SUM(ISNULL(AmountVariance,0)) FROM dbo.CC_Variance WHERE RunId = @RunId)
                                          AS انحراف_مصرف,
            (SELECT COUNT(*) FROM dbo.CC_Exception
             WHERE RunId = @RunId AND IsResolved = 0)
                                          AS استثناي_باز
    FROM    dbo.CC_Run r WHERE r.RunId = @RunId;

    ---- ۳) هزينه تبديل به تفکيک واحد
    SELECT  u.UnitName                    AS واحد,
            CASE c.CostKind WHEN 0 THEN N'کل' WHEN 1 THEN N'دستمزد'
                            ELSE N'سربار' END AS نوع,
            c.AbsorbedAmount              AS جذب_شده,
            c.ActualAmount                AS واقعي,
            c.AdjustFactor                AS ضريب
    FROM    dbo.CC_ConversionCost c
    JOIN    dbo.CC_Unit u ON u.UnitId = c.UnitId
    WHERE   c.RunId = @RunId
    ORDER BY u.SeqNo, c.CostKind;

    ---- ۴) بيشترين تغيير نرخ — پاسخ به «چرا اين عدد عوض شد؟»
    SELECT  TOP 100
            f.FNUMB                       AS شماره_فرمول,
            sp.NAME                       AS کالاي_توليدي,
            sc.NAME                       AS ماده,
            f.FieldName                   AS فيلد,
            f.OldValue                    AS مقدار_قبل,
            f.NewValue                    AS مقدار_بعد,
            f.Reason                      AS علت
    FROM    dbo.CC_FormulaChange f
    LEFT    JOIN dbo.STUF_DEF sp ON TRY_CAST(sp.CODE AS BIGINT) = f.ParentCode
    LEFT    JOIN dbo.STUF_DEF sc ON TRY_CAST(sc.CODE AS BIGINT) = f.ChildCode
    WHERE   f.RunId = @RunId
    ORDER BY ABS(ISNULL(f.NewValue,0) - ISNULL(f.OldValue,0)) DESC;
END
GO


/* ═══════════════════════════════════════════════════════════════════
   S14 — تأیید نهایی و قفل دوره
   ═══════════════════════════════════════════════════════════════════ */
CREATE OR ALTER PROCEDURE dbo.CC_sp_S14_Approve
    @RunId    INT,
    @UserName NVARCHAR(50)
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    DECLARE @kind TINYINT, @status TINYINT, @year SMALLINT, @month TINYINT;

    SELECT @kind = RunKind, @status = Status,
           @year = FiscalYear, @month = PeriodMonth
    FROM   dbo.CC_Run WHERE RunId = @RunId;

    IF @kind <> 2
    BEGIN
        RAISERROR(N'فقط اجراي قطعي قابل تأييد است.', 16, 1);
        RETURN;
    END

    IF @status <> 3
    BEGIN
        RAISERROR(N'اجرا هنوز تکميل نشده است.', 16, 1);
        RETURN;
    END

    IF EXISTS (SELECT 1 FROM dbo.CC_Exception
               WHERE RunId = @RunId AND Severity = 2 AND IsResolved = 0)
    BEGIN
        RAISERROR(N'استثناي مسدودکننده باز وجود دارد.', 16, 1);
        RETURN;
    END

    IF EXISTS (SELECT 1 FROM dbo.CC_Run
               WHERE FiscalYear = @year AND PeriodMonth = @month
                 AND RunKind = 2 AND ApprovedAtUtc IS NOT NULL AND RunId <> @RunId)
    BEGIN
        RAISERROR(N'براي اين ماه قبلاً يک اجراي قطعي تأييد شده است.', 16, 1);
        RETURN;
    END

    BEGIN TRAN;

    UPDATE dbo.CC_Run
       SET ApprovedByUser = @UserName,
           ApprovedAtUtc  = SYSUTCDATETIME()
     WHERE RunId = @RunId;

    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message)
    VALUES (@RunId, 'S14', 1,
            CONCAT(N'تأييد نهايي دوره ', @year, '/', @month, N' توسط ', @UserName));

    COMMIT;

    SELECT N'دوره تأييد و قفل شد' AS وضعيت;
END
GO


PRINT N'رويه‌هاي S12 تا S14 ايجاد شدند.';
GO
";
            TryExecuteCostCloseBatch(db, marginReportApprove,
                "CC_sp_S12_CalcMargin، CC_sp_S12b_ApplyMarginTargets، CC_sp_S13_ReportData، CC_sp_S14_Approve",
                "اسکریپت 18-margin-report-approve.sql را اجرا کنید (به CC_ItemMargin, CC_MarginTarget, CC_ConversionCost نیاز دارد).");

            // --- 19-margin-fix-kalas.sql ---
            string marginFixKalas = @"
/* ═══════════════════════════════════════════════════════════════════
   اصلاح S12 — محاسبه سود بر مبنای کاردکس

   ── چه چیزی غلط بود ──
   نسخه قبلی بهای تمام‌شده را از سند حسابداری (DEED_DTL با TAG=13)
   می‌گرفت. آن عدد، بهای لحظه صدور سند است.

   ── روش درست ──
   AVRAGE در KALAS میانگین متحرک واقعی کاردکس است و MABRIAL همان
   AVRAGE × MEGHk. برای سنجش سود این درست است، چون بهای واقعی
   موجودی را نشان می‌دهد نه بهای لحظه‌ای.

   سود = مبلغ خالص (KHFR) − مبلغ ریالی (MABRIAL)

   ستون‌های KALAS که استفاده می‌شوند:
     TAGCODE = 2   فاکتور فروش
     TAGCODE = 4, 24  برگشت از فروش (از فاکتور، و آزاد) — کسر از فروش و بها
     KHFR          MABL_K − N_MOIN  (مبلغ خالص پس از تخفیف)
     MABRIAL       AVRAGE × MEGHk   (بهای تمام‌شده از کاردکس)
     MEGHk         مقدار کل
     MEGH          وزن به کیلو

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر
   نصب فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.

   ⚠ حتماً پس از 18-margin-report-approve.sql اجرا شود — نسخه S12
   آن فایل را جایگزین می‌کند.
   ═══════════════════════════════════════════════════════════════════ */

-- بدون این دو، S12 که در CC_ItemMargin (ستون محاسباتی PERSISTED) DELETE/INSERT
-- می‌کند با خطای 1934 شکست می‌خورد — دقیقاً همان خطایی که تست واقعی گرفت.
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

/* ستون‌های جدید برای تفکیک تخفیف و برگشت */
IF COL_LENGTH('dbo.CC_ItemMargin','GrossSales') IS NULL
    ALTER TABLE dbo.CC_ItemMargin ADD GrossSales FLOAT NULL;
GO
IF COL_LENGTH('dbo.CC_ItemMargin','Discount') IS NULL
    ALTER TABLE dbo.CC_ItemMargin ADD Discount FLOAT NULL;
GO
IF COL_LENGTH('dbo.CC_ItemMargin','ReturnAmount') IS NULL
    ALTER TABLE dbo.CC_ItemMargin ADD ReturnAmount FLOAT NULL;
GO
IF COL_LENGTH('dbo.CC_ItemMargin','ReturnQty') IS NULL
    ALTER TABLE dbo.CC_ItemMargin ADD ReturnQty FLOAT NULL;
GO


CREATE OR ALTER PROCEDURE dbo.CC_sp_S12_CalcMargin
    @RunId INT,
    @Month TINYINT,
    @DT1   BIGINT,
    @DT2   BIGINT
AS
BEGIN
    SET NOCOUNT ON;

    DELETE dbo.CC_ItemMargin WHERE RunId = @RunId;

    /* ─── بازه‌ی تاریخِ ماه، نه KALAS.MM ───
       قبلاً از KALAS با شرط MM = @Month خوانده می‌شد. MM آنجا
       dbo.Umonth(DATE_N) است و KALAS روی kalas_sub دوازده جدولِ دیگر را
       OUTER JOIN می‌کند؛ پس این شرط روی هیچ ایندکسی نمی‌نشیند و هر بار
       کل سال خوانده می‌شود. روی سرورِ مشتری (مهر ۱۴۰۵) همین باعث شد S12 که
       حدود ۹۰ ثانیه طول می‌کشید، سه بار پشتِ سرِ هم به سقفِ ۱۵ دقیقه بخورد
       — بدون هیچ قفلی، فقط CPU.
       حالا مستقیم از kalas_sub (منبعِ خودِ KALAS) با بازه‌ی DATE_N خوانده
       می‌شود. از JOINهای KALAS فقط دو INNER JOIN (TAGCOD و STUF_DEF) سطر
       کم می‌کنند و همان دو مانده‌اند. بازه دقیقاً معنای MM را دارد (رقم‌های
       ماه در سالِ @DT1) و خروجی روی ماه‌های ۱ تا ۶ با نسخه‌ی KALAS یکی است. */
    DECLARE @Lo BIGINT = (@DT1 / 10000) * 10000 + @Month * 100;
    DECLARE @Hi BIGINT = @Lo + 99;

    /* ─── فروش: TAGCODE = 2 ─── */
    ;WITH Forush AS (
        SELECT  CAST(s.CODE AS BIGINT)       AS Code,
                SUM(k.MEGHk)                 AS Qty,
                SUM(k.MEGH)                  AS Weight,
                SUM(k.MABL_K)                AS Gross,      -- پيش از تخفيف
                SUM(ISNULL(k.N_MOIN, 0))     AS Discount,   -- تخفيف
                SUM(k.KHFR)                  AS NetSales,   -- مبلغ خالص
                SUM(k.mabrial)               AS CostRial    -- AVRAGE × MEGHk
        FROM    dbo.kalas_sub k
        JOIN    dbo.TAGCOD   tg ON tg.CODE = k.TAG
        JOIN    dbo.STUF_DEF s  ON s.CODE  = k.CODE
        WHERE   k.TAG = 2
          AND   k.DATE_N BETWEEN @Lo AND @Hi
        GROUP BY CAST(s.CODE AS BIGINT)
    ),
    /* ─── برگشت از فروش: TAGCODE = 4 (برگشت از فاکتور) و 24 (رسیدِ برگشت از فروشِ آزاد) ───
       هر دو در دفاتر به ۵۱۲ می‌روند. قبلاً فقط ۴ کم می‌شد؛ مهر ۱۴۰۵ برگشتِ آزاد
       (۷٫۸ میلیارد روی کپیِ محلی) در فروشِ S12 مانده بود و سودِ صورت‌های مالی را
       بالاتر از دفاتر نشان می‌داد. */
    Bargasht AS (
        SELECT  CAST(s.CODE AS BIGINT) AS Code,
                SUM(k.MEGHk)     AS Qty,
                SUM(k.KHFR)      AS NetAmount,
                SUM(k.mabrial)   AS CostRial
        FROM    dbo.kalas_sub k
        JOIN    dbo.TAGCOD   tg ON tg.CODE = k.TAG
        JOIN    dbo.STUF_DEF s  ON s.CODE  = k.CODE
        WHERE   k.TAG IN (4, 24)
          AND   k.DATE_N BETWEEN @Lo AND @Hi
        GROUP BY CAST(s.CODE AS BIGINT)
    )
    /* FULL JOIN: برگشتِ کالایی که در همین ماه فروشی نداشته هم سطر می‌گیرد
       (فروش و بهای منفی)؛ با LEFT JOIN بی‌صدا حذف می‌شد. */
    INSERT dbo.CC_ItemMargin
        (RunId, Code, QtySold, WeightKg, SalesAmount, CostAmount,
         UnitCost, UnitPrice, GrossSales, Discount, ReturnAmount, ReturnQty)
    SELECT  @RunId,
            COALESCE(f.Code, b.Code),
            ISNULL(f.Qty, 0)      - ISNULL(b.Qty, 0),
            f.Weight,
            ISNULL(f.NetSales, 0) - ISNULL(b.NetAmount, 0),      -- فروش خالص پس از برگشت
            ISNULL(f.CostRial, 0) - ISNULL(b.CostRial, 0),       -- بهاي واقعي از کاردکس
            CASE WHEN ISNULL(f.Qty, 0) - ISNULL(b.Qty,0) <> 0
                 THEN (ISNULL(f.CostRial, 0) - ISNULL(b.CostRial,0))
                      / (ISNULL(f.Qty, 0) - ISNULL(b.Qty,0)) END,
            CASE WHEN ISNULL(f.Qty, 0) - ISNULL(b.Qty,0) <> 0
                 THEN (ISNULL(f.NetSales, 0) - ISNULL(b.NetAmount,0))
                      / (ISNULL(f.Qty, 0) - ISNULL(b.Qty,0)) END,
            f.Gross,
            f.Discount,
            ISNULL(b.NetAmount, 0),
            ISNULL(b.Qty, 0)
    FROM    Forush f
    FULL    JOIN Bargasht b ON b.Code = f.Code
    WHERE   ISNULL(f.Qty, 0) <> 0 OR ISNULL(b.Qty, 0) <> 0
    OPTION  (RECOMPILE);   -- @Lo/@Hi متغیرند؛ بدون RECOMPILE تخمینِ تعدادِ سطرها کور است

    /* ─── هشدار: کالاي فروش‌رفته بدون نرخ کاردکس ───
       اگر MABRIAL صفر باشد يعني AVRAGE در کاردکس صفر است و
       سود آن کالا کاملاً غلط محاسبه مي‌شود. */
    DELETE dbo.CC_Exception WHERE RunId = @RunId AND RuleCode = 'CHK-14';

    IF NOT EXISTS (SELECT 1 FROM dbo.CC_CheckRule WHERE RuleCode = 'CHK-14')
        INSERT dbo.CC_CheckRule
            (RuleCode, RuleName, StepCode, ExType, DefaultSeverity,
             RemedyText, SortOrder)
        VALUES ('CHK-14', N'فروش بدون نرخ کاردکس', 'S12', 17, 1,
                N'اين کالا فروخته شده ولي ميانگين نرخ در کاردکس صفر است، پس بهاي تمام‌شده و سودش صفر محاسبه مي‌شود. کاردکس کالا را بررسي کنيد؛ معمولاً يعني رسيد بدون مبلغ ثبت شده.',
                140);

    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, Code, Amount, Description)
    SELECT  @RunId, 'S12', 'CHK-14', 17, 1, m.Code, m.SalesAmount,
            N'کالا فروخته شده ولي نرخ کاردکسش صفر است — سود غيرواقعي'
    FROM    dbo.CC_ItemMargin m
    WHERE   m.RunId = @RunId
      AND   m.CostAmount = 0
      AND   m.SalesAmount <> 0;

    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message, ContextJson)
    SELECT  @RunId, 'S12', 1,
            CONCAT(N'سود کالا: ', COUNT(*), N' کالا، سود کل ',
                   FORMAT(SUM(SalesAmount) - SUM(CostAmount), 'N0'), N' ريال'),
            (SELECT COUNT(*) AS items,
                    SUM(CASE WHEN Profit < 0 THEN 1 ELSE 0 END) AS lossItems,
                    SUM(SalesAmount) AS sales,
                    SUM(CostAmount)  AS cost
             FROM dbo.CC_ItemMargin WHERE RunId = @RunId FOR JSON PATH)
    FROM    dbo.CC_ItemMargin WHERE RunId = @RunId;

    -- ستون‌های انگلیسی برای مصرف برنامه‌ای (S12_CalcMargin.MarginSummary)؛
    -- خلاصه‌ی خواناترِ فارسی (فروش ناخالص/تخفیف/برگشت) در CC_RunLog بالا ثبت شد.
    SELECT  COUNT(*)                                    AS Items,
            SUM(CASE WHEN Profit < 0 THEN 1 ELSE 0 END) AS LossItems,
            SUM(SalesAmount)                            AS TotalSales,
            SUM(CostAmount)                              AS TotalCost,
            SUM(SalesAmount) - SUM(CostAmount)          AS TotalProfit
    FROM    dbo.CC_ItemMargin WHERE RunId = @RunId;
END
GO


/* ═══════════════════════════════════════════════════════════════════
   مقایسه: روش کاردکس در برابر روش سند حسابداری

   برای اطمینان از درستی تغییر. اگر اختلاف بزرگ بود، یعنی سند
   حسابداری با کاردکس نمی‌خواند و خودِ آن یک یافته است.
   ═══════════════════════════════════════════════════════════════════ */
CREATE OR ALTER PROCEDURE dbo.CC_sp_CompareMarginMethods
    @Month TINYINT,
    @DT1   BIGINT,
    @DT2   BIGINT
AS
BEGIN
    SET NOCOUNT ON;

    ;WITH AzKardex AS (
        SELECT  k.CODE AS Code,
                SUM(k.KHFR)    AS NetSales,
                SUM(k.MABRIAL) AS Cost
        FROM    dbo.KALAS k
        WHERE   k.TAGCODE = 2 AND k.MM = @Month
        GROUP BY k.CODE
    ),
    AzSanad AS (
        SELECT  TRY_CAST(d.HES_M AS BIGINT) AS Code,
                SUM(d.BED) - SUM(d.BES)     AS Cost
        FROM    dbo.DEED_DTL d
        JOIN    dbo.DEED_HED h ON h.N_S = d.N_S
        WHERE   d.TAG = 13 AND h.DATE_S BETWEEN @DT1 AND @DT2
          AND   TRY_CAST(d.HES_M AS BIGINT) IS NOT NULL
        GROUP BY TRY_CAST(d.HES_M AS BIGINT)
    )
    SELECT  TOP 50
            k.Code                            AS کد_کالا,
            s.NAME                            AS نام_کالا,
            ROUND(k.NetSales, 0)              AS فروش_خالص,
            ROUND(k.Cost, 0)                  AS بها_از_کاردکس,
            ROUND(ISNULL(sn.Cost, 0), 0)      AS بها_از_سند,
            ROUND(k.Cost - ISNULL(sn.Cost,0), 0) AS اختلاف,
            ROUND(k.NetSales - k.Cost, 0)     AS سود_روش_کاردکس,
            ROUND(k.NetSales - ISNULL(sn.Cost,0), 0) AS سود_روش_سند
    FROM    AzKardex k
    LEFT    JOIN AzSanad sn ON sn.Code = k.Code
    LEFT    JOIN dbo.STUF_DEF s ON TRY_CAST(s.CODE AS BIGINT) = k.Code
    WHERE   ABS(k.Cost - ISNULL(sn.Cost, 0)) > 1000
    ORDER BY ABS(k.Cost - ISNULL(sn.Cost, 0)) DESC;

    ;WITH AzKardex AS (
        SELECT SUM(k.MABRIAL) AS Cost FROM dbo.KALAS k
        WHERE k.TAGCODE = 2 AND k.MM = @Month
    ),
    AzSanad AS (
        SELECT SUM(d.BED) - SUM(d.BES) AS Cost
        FROM   dbo.DEED_DTL d JOIN dbo.DEED_HED h ON h.N_S = d.N_S
        WHERE  d.TAG = 13 AND h.DATE_S BETWEEN @DT1 AND @DT2
    )
    SELECT  ROUND((SELECT Cost FROM AzKardex), 0) AS جمع_بها_کاردکس,
            ROUND((SELECT Cost FROM AzSanad),  0) AS جمع_بها_سند,
            ROUND((SELECT Cost FROM AzKardex) -
                  (SELECT Cost FROM AzSanad), 0)  AS اختلاف_کل;
END
GO


PRINT N'S12 با منطق کاردکس بازنويسي شد.';

/* نمونه:
   EXEC dbo.CC_sp_CompareMarginMethods @Month=4, @DT1=14050401, @DT2=14050431;
*/
GO
";
            TryExecuteCostCloseBatch(db, marginFixKalas,
                "CC_sp_S12_CalcMargin (نسخه کاردکس)، CC_sp_CompareMarginMethods",
                "اسکریپت 19-margin-fix-kalas.sql را اجرا کنید (به دیدگاه KALAS و ستون‌های KHFR/MABRIAL/TAGCODE/MM نیاز دارد).");

            // --- 20-material-rebalance.sql ---
            string materialRebalance = @"
/* ═══════════════════════════════════════════════════════════════════
   جابه‌جایی مقدار مصرف ماده بین دو فرمول (اصلاح روی مواد، نه هزینه تبدیل)

   کاربرد: وقتی یک کالای فروش‌رفته (مثلاً پنیر اولیه) زیان‌ده است چون
   مصرف یک ماده‌ی کلیدی (مثلاً شیر اسکیم) در فرمولش بالاست، به‌جای
   دست‌کاری نرخ جذب دستمزد (IMBIBE_MANF در S12b که برای این حالت لور
   درستی نیست)، مقدار فیزیکی مصرف آن ماده از فرمول کالای فروش‌رفته کم
   و به فرمول کالای هم‌خانواده‌ای که در تولید مصرف می‌شود (نه فروخته
   می‌شود) اضافه می‌شود — جمع کل مصرف فیزیکی آن ماده در ماه ثابت
   می‌ماند، پس S08/S09 (انحراف مصرف) چیزی نمی‌بیند.

   دقیقاً همان الگوی محاسبه‌ی «مقدار تولید هر فرمول» را که
   CC_sp_S09_ApplyDecisions استفاده می‌کند به کار می‌بریم، تا مقدار
   فیزیکیِ ورودی کاربر (کیلو/لیتر ماده) به دلتای MEGHk هر فرمول تبدیل
   شود؛ چون MEGHk (نه MEGH) همان فیلدی است که S11 برای محاسبه‌ی بهای
   تمام‌شده واقعاً می‌خواند.
   ═══════════════════════════════════════════════════════════════════ */
CREATE OR ALTER PROCEDURE dbo.CC_sp_RebalanceMaterialQty
    @RunId          INT,
    @Month          TINYINT,
    @DT1            BIGINT,
    @DT2            BIGINT,
    @MaterialCode   BIGINT,
    @FromParentCode BIGINT,
    @ToParentCode   BIGINT,
    @Qty            FLOAT,      -- مقدار فیزیکی ماده که جابه‌جا می‌شود (واحد کاردکس ماده)
    @WhatIf         BIT = 1,
    -- فهرست FNUMB فرمول‌هایی که کاربر تیک زده (با کاما). NULL یعنی همه‌ی
    -- فرمول‌های هر دو کالا که این ماده را مصرف می‌کنند و سند تولید دارند.
    @SelectedFNUMBs NVARCHAR(MAX) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    IF @Qty IS NULL OR @Qty <= 0
    BEGIN
        RAISERROR(N'مقدار جابه‌جایی باید عددی مثبت باشد.', 16, 1);
        RETURN;
    END

    IF @FromParentCode = @ToParentCode
    BEGIN
        RAISERROR(N'فرمول مبدأ و مقصد نمی‌توانند یکی باشند.', 16, 1);
        RETURN;
    END

    ---- مقدار توليد هر فرمول در اين ماه — عيناً منطق CC_sp_S09_ApplyDecisions
    IF OBJECT_ID('tempdb..#Prod') IS NOT NULL DROP TABLE #Prod;

    SELECT  TRY_CAST(pl.N_KOL AS INT) AS FNUMB,
            SUM(pl.MEGHK)             AS ProdQty
    INTO    #Prod
    FROM    dbo.HEAD_LST h
    JOIN    dbo.INVO_LST pl ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
    WHERE   h.TAG = 9 AND h.DATE_N BETWEEN @DT1 AND @DT2
      AND   TRY_CAST(pl.N_KOL AS INT) IS NOT NULL
    GROUP BY TRY_CAST(pl.N_KOL AS INT)
    HAVING  SUM(pl.MEGHK) > 0;

    ---- فرمول‌های دو طرف
    -- ⚠ یک کالا می‌تواند در یک ماه بیش از یک فرمول داشته باشد. نمونه‌ی واقعی:
    -- کد ۳۷۳ «شیر اسکیم» در اردیبهشت ۱۴۰۵ دو فرمول دارد (FNUMB ۲۳۷۳ و
    -- ۸۲۶۰۳۱۴۸۲). نسخه‌ی قبلی اینجا «SELECT TOP 1 ... » بدون ORDER BY داشت،
    -- یعنی خودسرانه و غیرقطعی یکی را برمی‌داشت و کسر می‌توانست از فرمول
    -- اشتباه برداشته شود — بدون اینکه کاربر بفهمد کدام انتخاب شده.
    --
    -- منطق درست: همه‌ی فرمول‌های آن کالا با هم و «به یک میزان» تغییر کنند،
    -- یعنی دلتای MEGHk یکسان روی هرکدام. چون
    --     جمع مقدار جابه‌جاشده = دلتا × Σ(مقدار تولید) = @Qty
    -- کل مصرف فیزیکی ماده در ماه ثابت می‌ماند و S08/S09 (انحراف مصرف)
    -- چیزی نمی‌بیند — همان تضمینی که این ابزار از ابتدا می‌داد، ولی حالا
    -- برای حالت چندفرمولی هم برقرار است.
    --
    -- فرمولی که در این بازه سند تولید ندارد کنار گذاشته می‌شود، نه اینکه
    -- کل عملیات را رد کند: بدون تولید، تغییر MEGHk آن هیچ مصرف فیزیکی‌ای
    -- را در این ماه جابه‌جا نمی‌کند.
    IF OBJECT_ID('tempdb..#Sel') IS NOT NULL DROP TABLE #Sel;

    SELECT  d.FNUMB,
            d.CODE,
            TRY_CAST(hm.CODE AS BIGINT) AS ParentCode,
            CASE WHEN TRY_CAST(hm.CODE AS BIGINT) = @FromParentCode
                 THEN -1 ELSE 1 END     AS Dir,
            d.MEGH,
            d.MEGHk,
            ISNULL(d.PERT, 0)           AS Pert,
            -- نسبتِ واحدِ ردیف به واحد اصلیِ کالا. مرجعش VAHEDS است — دقیقاً
            -- همان چیزی که فرم فرمولِ نرم‌افزار قدیمی می‌خواند:
            --     Me.MEGHk = Me.MEGH * VAHEDS.NESBAT
            -- (نه VAH_SUB؛ آن دو در ۱۵ ردیف با هم اختلاف دارند.)
            vv.NESBAT                   AS UnitRatio,
            ISNULL(d.SMABL, 0)          AS Rate,
            p.ProdQty
    INTO    #Sel
    FROM    dbo.DTL_MANF d
    JOIN    dbo.HEAD_MANF hm ON hm.FNUMB = d.FNUMB AND hm.GHEYMAT = @Month
    JOIN    #Prod p ON p.FNUMB = d.FNUMB
    LEFT    JOIN dbo.VAHEDS vv
            ON TRY_CAST(vv.CODE AS BIGINT) = TRY_CAST(d.CODE AS BIGINT)
           AND vv.VAHED = d.VAHED_K
    WHERE   TRY_CAST(d.CODE AS BIGINT) = @MaterialCode
      AND   TRY_CAST(hm.CODE AS BIGINT) IN (@FromParentCode, @ToParentCode)
      AND   p.ProdQty > 0
      AND   (@SelectedFNUMBs IS NULL
             OR d.FNUMB IN (SELECT TRY_CAST(x.Item.value('.', 'nvarchar(4000)') AS INT)
                FROM (SELECT CAST(N'<i>' + REPLACE(
                    (SELECT @SelectedFNUMBs AS [text()] FOR XML PATH('')),
                    N',', N'</i><i>') + N'</i>' AS XML) AS XmlValues) v
                CROSS APPLY v.XmlValues.nodes('/i') x(Item)
                WHERE TRY_CAST(x.Item.value('.', 'nvarchar(4000)') AS INT) IS NOT NULL));

    IF NOT EXISTS (SELECT 1 FROM #Sel WHERE Dir = -1)
       OR NOT EXISTS (SELECT 1 FROM #Sel WHERE Dir = 1)
    BEGIN
        RAISERROR(N'برای یکی از دو کالا هیچ فرمولی پیدا نشد که هم این ماده را مصرف کند و هم در این بازه سند تولید داشته باشد.', 16, 1);
        RETURN;
    END

    IF EXISTS (SELECT 1 FROM #Sel GROUP BY FNUMB HAVING COUNT(*) > 1)
    BEGIN
        RAISERROR(N'این ماده در یکی از فرمول‌ها بیش از یک ردیف (چند انبار) دارد؛ این حالت با این ابزار پشتیبانی نمی‌شود — دستی اصلاح کنید.', 16, 1);
        RETURN;
    END

    -- همان بررسی‌ای که فرم فرمولِ نرم‌افزار قدیمی هم دارد: بدون نسبتِ واحد
    -- نمی‌شود «مقدار» را از «مقدار کل» به دست آورد. سکوت کردن اینجا یعنی
    -- نوشتنِ یک عدد حدسی در فرمول.
    IF EXISTS (SELECT 1 FROM #Sel WHERE UnitRatio IS NULL OR UnitRatio = 0)
    BEGIN
        RAISERROR(N'واحد تعریف‌شده ناقص است و نسبت آن مشخص نگردیده — در بخش تعریف کالا آن را اصلاح کنید.', 16, 1);
        RETURN;
    END

    DECLARE @FromProdQty FLOAT, @ToProdQty FLOAT;

    -- جدا، نه با CASE داخل یک SUM: آن شکل برای هر سطرِ طرف مقابل یک NULL
    -- می‌سازد و SQL Server هشدار «Null value is eliminated by an aggregate»
    -- می‌دهد — بی‌ضرر ولی در لاگ‌ها گمراه‌کننده.
    SELECT @FromProdQty = SUM(ProdQty) FROM #Sel WHERE Dir = -1;
    SELECT @ToProdQty   = SUM(ProdQty) FROM #Sel WHERE Dir =  1;

    IF OBJECT_ID('tempdb..#Rows') IS NOT NULL DROP TABLE #Rows;

    -- دلتای «مقدار» = دلتای «مقدار کل» ÷ نسبت واحد. @Qty در واحد کاردکس
    -- (واحد اصلی) است، پس مستقیماً روی MEGHk می‌نشیند و برای MEGH باید به
    -- واحد خودِ ردیف برگردانده شود — عکسِ همان MEGHk = MEGH × NESBAT.
    SELECT  s.FNUMB, s.CODE, s.MEGH, s.MEGHk, s.Pert, s.Rate,
            s.ParentCode, s.ProdQty, s.UnitRatio,
            d.Delta,
            d.Delta / s.UnitRatio AS MeghDelta
    INTO    #Rows
    FROM    #Sel s
    CROSS   APPLY (SELECT s.Dir * @Qty / CASE WHEN s.Dir = -1 THEN @FromProdQty
                                                              ELSE @ToProdQty END) AS d(Delta);

    IF EXISTS (SELECT 1 FROM #Rows WHERE MEGHk + Delta < 0 OR MEGH + MeghDelta < 0)
    BEGIN
        RAISERROR(N'این مقدار بیشتر از مصرف فعلیِ فرمول مبدأ است — عدد کوچک‌تری وارد کنید.', 16, 1);
        RETURN;
    END

    -- خروجی — چه پیش‌نمایش (WhatIf=1) چه بعد از اعمال (WhatIf=0)، از روی همین
    -- #Rows محاسبه می‌شود (مقادیر پیش از UPDATE در آن ثابت مانده)، تا کلاینت
    -- (Dapper → RebalancePreviewDto) یک شکل واحد ببیند. نام ستون‌ها انگلیسی‌اند
    -- چون قرار است روی یک DTO تایپ‌شده map شوند، نه فقط برای نمایش خام.
    IF @WhatIf = 0
    BEGIN
        BEGIN TRAN;

        -- ⚠ هر سه ستون با هم، طبق همان قراردادی که فرم فرمولِ نرم‌افزار
        -- قدیمی رعایت می‌کند:
        --     MEGHk = MEGH * VAHEDS.NESBAT
        --     MABLK = (PERT + MEGHk) * SMABL
        --
        -- نسخه‌ی قبلی فقط MEGHk را جابه‌جا می‌کرد (چون S11 برای بهای
        -- تمام‌شده همان را می‌خواند) و «مقدار» را دست‌نخورده می‌گذاشت، پس هر
        -- بار اجرا این دو ستون را از هم دورتر می‌کرد. MABLK هم PERT را جا
        -- انداخته بود؛ روی ردیف‌هایی با ضایعاتِ غیرصفر مبلغ را کم می‌داد.
        --
        -- سمت راستِ SET همیشه مقدارِ *پیش از* به‌روزرسانی را می‌خواند، پس
        -- هر سه از روی مقادیر قدیمی + دلتا حساب می‌شوند.
        UPDATE  d
           SET  d.MEGH  = d.MEGH  + r.MeghDelta,
                d.MEGHk = d.MEGHk + r.Delta,
                d.MABLK = (ISNULL(d.PERT, 0) + d.MEGHk + r.Delta) * r.Rate
        OUTPUT  @RunId, 'MANUAL', inserted.FNUMB,
                r.ParentCode, TRY_CAST(inserted.CODE AS BIGINT), 'MEGHk',
                deleted.MEGHk, inserted.MEGHk,
                N'جابه‌جایی مصرف ماده بین فرمول‌ها'
          INTO  dbo.CC_FormulaChange
                (RunId, StepCode, FNUMB, ParentCode, ChildCode,
                 FieldName, OldValue, NewValue, Reason)
        FROM    dbo.DTL_MANF d
        JOIN    #Rows r ON r.FNUMB = d.FNUMB AND r.CODE = d.CODE;

        COMMIT;
    END

    -- FNUMB هم برمی‌گردد چون یک کالا می‌تواند چند فرمول داشته باشد و بدون آن
    -- دو سطرِ خروجی با نام یکسان تفکیک‌ناپذیر می‌شوند.
    SELECT  r.FNUMB                         AS FNUMB,
            r.ParentCode                    AS ParentCode,
            s.NAME                          AS ParentName,
            r.MEGH                          AS MEGHBefore,
            r.MEGH + r.MeghDelta            AS MEGHAfter,
            r.MEGHk                         AS MEGHkBefore,
            r.MEGHk + r.Delta               AS MEGHkAfter,
            r.Rate                          AS Rate,
            r.Rate * r.MEGHk                AS CostPerUnitBefore,
            r.Rate * (r.MEGHk + r.Delta)    AS CostPerUnitAfter,
            r.ProdQty                       AS ProdQty
    FROM    #Rows r
    LEFT    JOIN dbo.STUF_DEF s ON TRY_CAST(s.CODE AS BIGINT) = r.ParentCode
    ORDER BY r.ParentCode, r.FNUMB;
END
GO

PRINT N'رويه CC_sp_RebalanceMaterialQty ايجاد شد.';
GO
";
            TryExecuteCostCloseBatch(db, materialRebalance,
                "CC_sp_RebalanceMaterialQty (جابه‌جایی مقدار ماده بین فرمول‌ها)",
                "اسکریپت 20-material-rebalance.sql را اجرا کنید (به DTL_MANF/VAHEDS و CC_FormulaChange نیاز دارد).");

            // --- 21-mogha-anbar-tiebreak-fix.sql ---
            string moghaAnbarFix = @"
/* ═══════════════════════════════════════════════════════════════════
   رفع مغایرت غیرقطعی dbo.MOGHA_ANBAR — تای‌برک آخرین نرخ

   dbo.MOGHA_ANBAR («کارت انبار»، مرجع رسمی این گزارش در کل سیستم و
   پایه‌ی CHK-02 در ماژول بستن ماه) آخرین نرخ هر (کالا،انبار) را با
   ROW_NUMBER() OVER (ORDER BY DATE_N DESC, BARGAH DESC, NUMBER DESC)
   پیدا می‌کند. وقتی یک سند، یک کالا را در چند ردیف با نرخ‌های متفاوت
   ثبت کرده باشد (مثلاً دو محموله‌ی هم‌روز با نرخ فرق)، این سه ستون
   کاملاً هم‌تراز می‌شوند — و بدون یک تای‌برک نهایی، SQL Server ترتیب
   بین ردیف‌های هم‌رتبه را تضمین نمی‌کند. نتیجه: MABLK همین تابع، بدون
   هیچ تغییری در داده، بین دو اجرای پشت‌سرهم می‌توانست عوض شود.

   کشف شد روی کد ۳۰۹۲/انبار۳ (سند تولید شماره ۸۹۱، ۱۱ واحد با نرخ
   ۱,۵۸۰,۳۲۹ روی id کوچک‌تر، ۳۴۷ واحد با نرخ ۱,۷۰۰,۱۴۰ روی id بزرگ‌تر) —
   بین اجراهای CHK-02 گاهی ۹۰۰+ میلیون ریال مغایرتِ کاذب می‌ساخت.

   رفع: id DESC (آخرین ردیفی که نوشته شده) به‌عنوان تای‌برک نهایی. تأیید
   شد که نرخِ روی id بزرگ‌تر دقیقاً همان نرخی است که تمام اسناد *بعدی*
   (AVRAGE2شان) واقعاً استفاده کرده‌اند — یعنی موتور نرخ میانگین، بعد از
   پردازش هر دو ردیفِ همین سند به ترتیب، روی همین عدد نهایی نشسته. با
   این تای‌برک، مانده‌ی MABLK دقیقاً با مانده‌ی حسابداری برابر شد
   (۱۰,۱۶۴,۳۸۹,۴۷۱ = ۱۰,۱۶۴,۳۸۹,۴۷۱، تا ریال) — نه فقط پایدار.

   همان تای‌برک در Server/Database/14-s05-gate.sql (LastAvgRanked، مبنای
   CHK-02) هم اضافه شده — این دو باید هم‌زمان دیپلوی شوند وگرنه CHK-02 و
   گزارش کارت انبار اصلی دوباره از هم فاصله می‌گیرند.

   طبق AGENTS.md، این فایل دقیقاً باید با نسخه‌ی
   External/ScriptSqly/ScriptSqly.Core/ScriptSqly.Main.cs (تابع
   MOGHA_ANBAR) همگام بماند.
   ═══════════════════════════════════════════════════════════════════ */
CREATE OR ALTER FUNCTION [dbo].[MOGHA_ANBAR] (@dt2 INT, @ANBAR INT, @KOL INT)
RETURNS TABLE
AS
RETURN (
    WITH
    avl_sub AS (
        -- موجودی اولیه
        SELECT CODE, SUM(MOGODI_A) AS MEG, SUM(MABL_A) AS SumOfMABL_A, ANBAR
        FROM dbo.STUF_FSK
        GROUP BY CODE, ANBAR
        HAVING ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))

        UNION ALL

        -- خرید، برگشت فروش، تولید، سایر ورودی (TAG 1,7,9,24)
        SELECT i.CODE, SUM(i.MEGHk), SUM(i.MABL_K), i.ANBAR
        FROM dbo.HEAD_LST h INNER JOIN dbo.INVO_LST i ON h.TAG = i.TAG AND h.NUMBER = i.NUMBER
        WHERE i.TAG IN (1, 7, 9, 24, 32, 33) AND h.DATE_N <= @dt2
        GROUP BY i.CODE, i.ANBAR
        HAVING i.ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))

        UNION ALL

        -- ایجاد موجودی (TAG 22)
        SELECT i.CODE, SUM(i.MEGH_MAR), SUM(i.MABL * i.MEGH_MAR), i.ANBAR
        FROM dbo.HEAD_LST h INNER JOIN dbo.INVO_LST i ON h.TAG = i.TAG AND h.NUMBER = i.NUMBER
        WHERE i.TAG = 22 AND h.DATE_N <= @dt2 AND i.MEGH_MAR <> 0
        GROUP BY i.CODE, i.ANBAR
        HAVING i.ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))

        UNION ALL

        -- ورودی از انتقال (TAG 5 - انبار مقصد)
        SELECT i.CODE, SUM(i.MEGHk), SUM(i.MABL_K), i.ANBARF
        FROM dbo.HEAD_LST h INNER JOIN dbo.INVO_LST i ON h.TAG = i.TAG AND h.NUMBER = i.NUMBER
        WHERE i.TAG = 5 AND h.DATE_N <= @dt2
        GROUP BY i.CODE, i.ANBARF
        HAVING i.ANBARF LIKE CAST(@ANBAR AS NVARCHAR(10))

        UNION ALL

        -- ورودی از تبدیل کالا (TAG 30 — انبار و کالای مقصد)
        --
        -- ⚠️ برخلاف همه‌ی شاخه‌های بالا، کد کالا از N_RASID می‌آید نه از
        -- CODE: روی برگه‌ی تبدیل، CODE کالای مبدأ است و کالای مقصد در
        -- N_RASID نشسته. مقدارش هم MEGH_MAR است، که اینجا «مرجوعی»
        -- نیست — مقدارِ ورود است (توضیح در 41-item-conversion.sql).
        SELECT i.N_RASID, SUM(i.MEGH_MAR), SUM(i.MABL_K), CAST(i.ANBARF AS INT)
        FROM dbo.HEAD_LST h INNER JOIN dbo.INVO_LST i ON h.TAG = i.TAG AND h.NUMBER = i.NUMBER
        WHERE i.TAG = 30 AND h.DATE_N <= @dt2
              AND i.N_RASID IS NOT NULL AND i.ANBARF IS NOT NULL AND i.MEGH_MAR > 0
        GROUP BY i.N_RASID, CAST(i.ANBARF AS INT)
        HAVING CAST(i.ANBARF AS INT) LIKE CAST(@ANBAR AS NVARCHAR(10))

        UNION ALL

        -- انبارگردانی (ورودی)
        SELECT l.CODE, SUM((l.MOG - l.NUM3) * -1), SUM(ABS(l.MOG - l.NUM3) * l.MABL), a.GRD_ANBAR
        FROM dbo.ANBGRD_LST l INNER JOIN dbo.ANBGRD_HEAD a ON l.GRD_NUM = a.GRD_NUM
        WHERE a.GRD_DATE <= @dt2 AND a.N_S IS NOT NULL
              AND a.GRD_ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))
        GROUP BY l.CODE, a.GRD_ANBAR
        HAVING SUM((l.MOG - l.NUM3) * -1) >= 0

        UNION ALL

        -- برگشت فروش (TAG مجازی 4): کالا از مشتری به انبار برمی‌گردد (ورودی)
        SELECT i.CODE, SUM(i.MEGH_MAR), SUM(i.MABL * i.MEGH_MAR), i.ANBAR
        FROM dbo.BACK_HEAD bh
             INNER JOIN dbo.INVO_LST i ON bh.ta = i.TAG AND bh.NUMBER1 = i.NUMBER
        WHERE bh.ta + 2 = 4 AND i.MEGH_MAR <> 0 AND bh.DATE_N <= @dt2
        GROUP BY i.CODE, i.ANBAR
        HAVING i.ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))
    ),
    avl AS (
        SELECT CODE, SUM(NULLIF(MEG, 0)) AS SMEGH, SUM(SumOfMABL_A) AS SMABLA, ANBAR
        FROM avl_sub
        GROUP BY CODE, ANBAR
    ),
    fr_sub AS (
        -- فروش، انتقال، برگشت خرید، سایر خروجی (TAG 2,5,8,10,11,26)
        SELECT i.CODE, SUM(i.MEGHk) AS MEG, i.ANBAR
        FROM dbo.HEAD_LST h INNER JOIN dbo.INVO_LST i ON h.TAG = i.TAG AND h.NUMBER = i.NUMBER
        WHERE i.TAG IN (2, 5, 8, 10, 11, 26) AND h.DATE_N <= @dt2
        GROUP BY i.CODE, i.ANBAR
        HAVING i.ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))

        UNION ALL

        -- خروجی از تبدیل کالا (TAG 30 — انبار و کالای مبدأ)
        --
        -- عمداً جدا از فهرست بالا: آن‌جا فرمول MEGHk است و درست هم هست،
        -- ولی اگر ۳۰ را داخلش می‌گذاشتیم، شاخه‌ی ورودِ بالا هم همان
        -- ردیف را با CODE مبدأ می‌دید و کالای مبدأ دو بار شمرده می‌شد.
        SELECT i.CODE, SUM(i.MEGHk), i.ANBAR
        FROM dbo.HEAD_LST h INNER JOIN dbo.INVO_LST i ON h.TAG = i.TAG AND h.NUMBER = i.NUMBER
        WHERE i.TAG = 30 AND h.DATE_N <= @dt2
        GROUP BY i.CODE, i.ANBAR
        HAVING i.ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))

        UNION ALL

        -- انبارگردانی (خروجی)
        SELECT l.CODE, SUM(l.MOG - l.NUM3), a.GRD_ANBAR
        FROM dbo.ANBGRD_LST l INNER JOIN dbo.ANBGRD_HEAD a ON l.GRD_NUM = a.GRD_NUM
        WHERE a.GRD_DATE <= @dt2 AND a.N_S IS NOT NULL
              AND a.GRD_ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))
        GROUP BY l.CODE, a.GRD_ANBAR
        HAVING SUM(l.MOG - l.NUM3) > 0

        UNION ALL

        -- تعمیر (TAG 20)
        SELECT i.CODE, SUM(i.MEGHK), i.ANBAR
        FROM dbo.HEAD_LST h INNER JOIN dbo.INVO_LST i ON h.TAG = i.TAG AND h.NUMBER = i.NUMBER
        WHERE i.TAG = 20 AND h.DATE_N <= @dt2 AND (h.TAMIR = 1 OR h.TAMIR = 4)
        GROUP BY i.CODE, i.ANBAR
        HAVING i.ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))

        UNION ALL

        -- برگشت خرید (TAG مجازی 3): کالا به تأمین‌کننده برمی‌گردد (خروجی)
        SELECT i.CODE, SUM(i.MEGH_MAR) AS MEG, i.ANBAR
        FROM dbo.BACK_HEAD bh
             INNER JOIN dbo.INVO_LST i ON bh.ta = i.TAG AND bh.NUMBER1 = i.NUMBER
        WHERE bh.ta + 2 = 3 AND i.MEGH_MAR <> 0 AND bh.DATE_N <= @dt2
        GROUP BY i.CODE, i.ANBAR
        HAVING i.ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))
    ),
    fr AS (
        SELECT CODE, SUM(MEG) AS MEG, ANBAR
        FROM fr_sub
        GROUP BY CODE, ANBAR
    ),
    -- مرتب‌سازی مطابق کارت انبار: DATE_N، BARGAH (از TAGCOD)، NUMBER
    lastav_base AS (
        SELECT i.CODE, i.ANBAR, i.AVRAGE AS AVRAGE, h.DATE_N, t.BARGAH, i.NUMBER, i.ID
        FROM dbo.INVO_LST i
             INNER JOIN dbo.HEAD_LST h ON i.NUMBER = h.NUMBER AND i.TAG = h.TAG
             INNER JOIN dbo.TAGCOD t ON i.TAG = t.CODE
        WHERE h.DATE_N <= @dt2 AND i.TAG IN (1, 7, 9, 24)

        UNION ALL

        -- برگشت به انبار (TAG 32/33): AVRAGE نرخِ منجمدِ خروج است؛ میانگینِ بعد از ورود در AVRAGE2
        SELECT i.CODE, i.ANBAR, i.AVRAGE2, h.DATE_N, t.BARGAH, i.NUMBER, i.ID
        FROM dbo.INVO_LST i
             INNER JOIN dbo.HEAD_LST h ON i.NUMBER = h.NUMBER AND i.TAG = h.TAG
             INNER JOIN dbo.TAGCOD t ON i.TAG = t.CODE
        WHERE h.DATE_N <= @dt2 AND i.TAG IN (32, 33)

        UNION ALL

        -- وارده از انتقال (ANBARF = انبار مقصد)
        SELECT i.CODE, i.ANBARF, i.AVRAGE2, h.DATE_N, t.BARGAH, i.NUMBER, i.ID
        FROM dbo.INVO_LST i
             INNER JOIN dbo.HEAD_LST h ON i.NUMBER = h.NUMBER AND i.TAG = h.TAG
             INNER JOIN dbo.TAGCOD t ON i.TAG = t.CODE
        WHERE h.DATE_N <= @dt2 AND i.TAG = 5

        UNION ALL

        -- وارده از تبدیل کالا: نرخِ کالای مقصد در AVRAGE2 نشسته، همان‌جا
        -- که انتقالی هم می‌نشیند. BARGAH از TAGCOD کد ۳۱ می‌آید چون این
        -- رویداد سمتِ *ورود* است و باید با ورودها مرتب شود، نه با خروجِ
        -- همان برگه.
        SELECT i.N_RASID, CAST(i.ANBARF AS INT), i.AVRAGE2, h.DATE_N, t.BARGAH, i.NUMBER, i.ID
        FROM dbo.INVO_LST i
             INNER JOIN dbo.HEAD_LST h ON i.NUMBER = h.NUMBER AND i.TAG = h.TAG
             INNER JOIN dbo.TAGCOD t ON t.CODE = 31
        WHERE h.DATE_N <= @dt2 AND i.TAG = 30
              AND i.N_RASID IS NOT NULL AND i.ANBARF IS NOT NULL
    ),
    lastav AS (
        SELECT CODE, ANBAR, AVRAGE,
               ROW_NUMBER() OVER (PARTITION BY CODE, ANBAR ORDER BY DATE_N DESC, BARGAH DESC, NUMBER DESC, ID DESC) AS rn
        FROM lastav_base
    ),
    kart_anbar AS (
        SELECT
            sf.CODE,
            sf.ANBAR,
            ROUND(ISNULL(ISNULL(avl.SMEGH, 0) - ISNULL(fr.MEG, 0), 0), 2) AS MAND,
            ISNULL(
                COALESCE(la.AVRAGE, sf.FI_A, 0) *
                ROUND(ISNULL(ISNULL(avl.SMEGH, 0) - ISNULL(fr.MEG, 0), 0), 2),
                0
            ) AS MABLK
        FROM dbo.STUF_FSK sf
        INNER JOIN avl ON sf.CODE = avl.CODE AND sf.ANBAR = avl.ANBAR
        LEFT  JOIN fr  ON sf.CODE = fr.CODE  AND sf.ANBAR = fr.ANBAR
        LEFT  JOIN (SELECT CODE, ANBAR, AVRAGE FROM lastav WHERE rn = 1) la
               ON sf.CODE = la.CODE AND sf.ANBAR = la.ANBAR
        WHERE sf.ANBAR = @ANBAR
    ),
    hesab AS (
        SELECT d.HES_K, d.HES_M, SUM(d.BED - d.BES) AS mand, d.HES_T, d.HES
        FROM dbo.DEED_DTL d INNER JOIN dbo.DEED_HED h ON d.N_S = h.N_S
        WHERE h.DATE_S <= @dt2 AND d.HES_K = @KOL AND d.HES_M = @ANBAR
        GROUP BY d.HES_K, d.HES_M, d.HES_T, d.HES
    )
    SELECT
        ka.CODE,
        ROUND(ka.MABLK, 0)                                                             AS MABLK,
        ka.MAND,
        ISNULL(he.mand, 0)                                                             AS mab,
        CASE WHEN (ka.MABLK - ISNULL(he.mand, 0)) > 0
             THEN ROUND(ka.MABLK - ISNULL(he.mand, 0), 0)
             ELSE 0 END                                                                AS tafBED,
        CASE WHEN (ka.MABLK - ISNULL(he.mand, 0)) <= 0
             THEN ROUND(ka.MABLK - ISNULL(he.mand, 0), 0) * -1
             ELSE 0 END                                                                AS TAFBES,
        he.HES_T,
        he.HES_K,
        he.HES_M,
        he.HES
    FROM kart_anbar ka
    LEFT JOIN hesab he ON ka.CODE = he.HES_T
);
GO

PRINT N'تابع MOGHA_ANBAR با تای‌برک id DESC بازنویسی شد.';
GO
";
            TryExecuteCostCloseBatch(db, moghaAnbarFix,
                "تابع MOGHA_ANBAR",
                "اسکریپت 21-mogha-anbar-tiebreak-fix.sql را اجرا کنید.");

            // --- 22-runstep-attempt-int.sql ---
            string runStepAttemptInt = @"
/* ═══════════════════════════════════════════════════════════════════
   عریض کردن CC_RunStep.Attempt از TINYINT به INT

   ── چه چیزی خراب بود ──
   Attempt با TINYINT تعریف شده بود (سقف ۲۵۵). شماره‌ی تلاش در
   CC_sp_StepStart این‌طور حساب می‌شود:

       MAX(Attempt) برای همان RunId/StepCode  +  ۱

   یعنی شمارنده بین اجراهای مکررِ یک Run انباشته می‌شود و هرگز صفر
   نمی‌شود. حلقه‌ی همگرایی S07A↔S11 در هر اجرا تا ۴۰ دور می‌رود
   (MaxS11Cycles در CloseOrchestrator)، پس چند بار «اجرای مجدد گام‌ها»
   روی یک ماه کافی است تا از ۲۵۵ رد شود.

   روی ران واقعی اردیبهشت ۱۴۰۵ (RunId=6) دقیقاً همین شد: S07A به
   Attempt=255 رسید و دور بعد کل بستن ماه با این خطا متوقف شد:

       Arithmetic overflow error for data type tinyint, value = 256.
       Cannot insert the value NULL into column 'Attempt' ...

   (سرریزِ محاسبه، مقدار را NULL کرد و INSERT روی ستون NOT NULL شکست.)

   ── چرا INT و نه SMALLINT ──
   SMALLINT فقط سقف را به ۳۲٬۷۶۷ می‌برد؛ همان مسئله را دورتر می‌کند نه
   حل. INT با RunStepId هم‌نوع است و عملاً بی‌سقف.

   ⚠ محدودیت UQ_CC_RunStep روی (RunId, StepCode, Attempt) است، پس باید
   قبل از تغییر نوع ستون حذف و بعد دوباره ساخته شود.

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر نصب
   فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

/* هر سه مرحله جدا و شرطی‌اند تا اسکریپت idempotent باشد و وضعیت
   نیمه‌مهاجرت را هم ترمیم کند (اگر اجرای قبلی وسط کار شکست خورده و
   محدودیت یکتا حذف شده ولی نوع ستون عوض نشده باشد). */

-- ۱) محدودیت یکتا شامل Attempt است، پس باید موقتاً برداشته شود
IF EXISTS (SELECT 1 FROM sys.key_constraints
           WHERE name = 'UQ_CC_RunStep'
             AND parent_object_id = OBJECT_ID('dbo.CC_RunStep'))
BEGIN
    ALTER TABLE dbo.CC_RunStep DROP CONSTRAINT UQ_CC_RunStep;
    PRINT N'UQ_CC_RunStep موقتاً حذف شد.';
END
GO

-- ۲) تبدیل نوع ستون
--    ⚠ قید DEFAULT هم به ستون وابسته است و ALTER COLUMN را بلاک می‌کند
--    (خطای 5074). نامش خودکار ساخته شده (مثل DF__CC_RunSte__Attem__2CA81010)
--    و در هر نصب فرق می‌کند، پس باید از کاتالوگ خوانده شود نه هاردکد.
IF EXISTS (SELECT 1
           FROM   sys.columns
           WHERE  object_id = OBJECT_ID('dbo.CC_RunStep')
             AND  name      = 'Attempt'
             AND  system_type_id = TYPE_ID('tinyint'))
BEGIN
    PRINT N'در حال تبدیل CC_RunStep.Attempt از TINYINT به INT ...';

    DECLARE @df SYSNAME, @sql NVARCHAR(MAX);

    SELECT @df = dc.name
    FROM   sys.default_constraints dc
    JOIN   sys.columns c ON c.object_id = dc.parent_object_id
                        AND c.column_id = dc.parent_column_id
    WHERE  dc.parent_object_id = OBJECT_ID('dbo.CC_RunStep')
      AND  c.name = 'Attempt';

    IF @df IS NOT NULL
    BEGIN
        SET @sql = N'ALTER TABLE dbo.CC_RunStep DROP CONSTRAINT ' + QUOTENAME(@df);
        EXEC sp_executesql @sql;
    END

    ALTER TABLE dbo.CC_RunStep ALTER COLUMN Attempt INT NOT NULL;

    -- این بار با نام ثابت، تا دفعه‌ی بعد لازم نباشد از کاتالوگ پیدایش کنیم
    ALTER TABLE dbo.CC_RunStep
        ADD CONSTRAINT DF_CC_RunStep_Attempt DEFAULT 1 FOR Attempt;

    PRINT N'نوع ستون به INT تبدیل شد.';
END
ELSE
    PRINT N'CC_RunStep.Attempt از قبل TINYINT نیست — تبدیل لازم نبود.';
GO

-- ۳) بازگرداندن محدودیت یکتا
IF NOT EXISTS (SELECT 1 FROM sys.key_constraints
               WHERE name = 'UQ_CC_RunStep'
                 AND parent_object_id = OBJECT_ID('dbo.CC_RunStep'))
BEGIN
    ALTER TABLE dbo.CC_RunStep
        ADD CONSTRAINT UQ_CC_RunStep UNIQUE (RunId, StepCode, Attempt);
    PRINT N'UQ_CC_RunStep بازگردانده شد.';
END
GO

/* CC_sp_StepStart هم متغیر داخلی‌اش TINYINT بود و مستقل از نوعِ ستون
   سرریز می‌کرد؛ نسخه‌ی اصلاح‌شده در 12-procedures-phase1.sql است و باید
   دوباره اجرا شود. برای اینکه این فایل به‌تنهایی هم کامل باشد، همان
   نسخه اینجا تکرار شده است. */
CREATE OR ALTER PROCEDURE dbo.CC_sp_StepStart
    @RunId    INT,
    @StepCode VARCHAR(10),
    @Title    NVARCHAR(120),
    @SeqNo    SMALLINT
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @try INT =
        ISNULL((SELECT MAX(Attempt) FROM dbo.CC_RunStep
                WHERE RunId = @RunId AND StepCode = @StepCode), 0) + 1;

    INSERT dbo.CC_RunStep (RunId, StepCode, StepTitle, SeqNo, Attempt, Status, StartedAtUtc)
    VALUES (@RunId, @StepCode, @Title, @SeqNo, @try, 1, SYSUTCDATETIME());

    UPDATE dbo.CC_Run
       SET Status = 1, StartedAtUtc = ISNULL(StartedAtUtc, SYSUTCDATETIME())
     WHERE RunId = @RunId;
END
GO

PRINT N'اسکریپت 22-runstep-attempt-int.sql اجرا شد.';
GO
";
            TryExecuteCostCloseBatch(db, runStepAttemptInt,
                "پهن کردن CC_RunStep.Attempt از TINYINT به INT",
                "اسکریپت 22-runstep-attempt-int.sql را اجرا کنید (به CC_RunStep نیاز دارد).");

            // --- 23-fix-dtl-manf-megh.sql ---
            string fixDtlManfMegh = @"
/* ═══════════════════════════════════════════════════════════════════
   همگام‌سازی DTL_MANF.MEGH («مقدار») با MEGHk («مقدار کل»)

   ── قرارداد ──
   فرم فرمولِ نرم‌افزار قدیمی این رابطه را نگه می‌دارد:

       MEGHk = MEGH * VAHEDS.NESBAT        (نسبت واحد ردیف به واحد اصلی)
       MABLK = (PERT + MEGHk) * SMABL

   ── چه چیزی خراب شده بود ──
   گام‌های بستن ماه و ابزار «جابه‌جایی مصرف ماده بین فرمول‌ها» فقط MEGHk را
   می‌نوشتند و MEGH را دست‌نخورده می‌گذاشتند، چون S11 برای بهای تمام‌شده
   همان MEGHk را می‌خواند. ولی MEGH مرده نیست: در S07
   (17-variance-steps.sql) حواله‌ی خروج مواد از روی هر دو ساخته می‌شود —

       INVO_LST.MEGH  = (dm.MEGH  + dm.PERT) * مقدار توليد
       INVO_LST.MEGHK = (dm.MEGHK + dm.PERT) * مقدار توليد

   پس مقدارِ فیزیکیِ ثبت‌شده در حواله‌ها با مبنای بها نمی‌خواند و کاربر در
   فرم فرمول ستون «مقدار» را کهنه می‌بیند. انحراف بین اجراها انباشته می‌شد.

   ── جهت اصلاح ──
   MEGHk مرجع است (تأیید صاحب پروژه): تنظیماتی که S09/S11 و بستن ماه روی
   MEGHk نوشته‌اند درست‌اند و نباید برگردند. پس

       MEGH := MEGHk / NESBAT

   نه برعکس. بازمحاسبه‌ی MEGHk از روی MEGH همه‌ی آن تنظیمات را پاک می‌کرد.

   ── دامنه ──
   ردیف‌هایی که نسبت واحدشان در VAHEDS تعریف نشده کنار گذاشته می‌شوند —
   بدون نسبت، «مقدار» قابل استخراج نیست و نوشتن عدد حدسی بدتر از نساختن
   آن است. تعدادشان در گزارش پایان اسکریپت می‌آید.

   ⚠ پیش از هر تغییر، ردیف‌های متأثر در CC_BAK_DTL_MANF_MEGHFIX نگهداری
   می‌شوند تا برگرداندن ممکن بماند.

   ⚠ پس از اجرا باید S07 دوباره اجرا شود تا حواله‌های خروج مواد با مقدار
   اصلاح‌شده بازتولید شوند؛ وگرنه DTL_MANF درست است ولی INVO_LST کهنه.

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر نصب فرق
   می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET XACT_ABORT ON
GO

BEGIN TRAN;

/* ── ۱) پشتیبان ────────────────────────────────────────────────── */
IF OBJECT_ID('dbo.CC_BAK_DTL_MANF_MEGHFIX','U') IS NOT NULL
    DROP TABLE dbo.CC_BAK_DTL_MANF_MEGHFIX;

SELECT  d.ID, d.FNUMB, d.CODE, d.ANBAR, d.VAHED_K,
        d.MEGH  AS MEGH_Old,
        d.MEGHk AS MEGHk_Old,
        d.PERT, d.SMABL, d.MABLK AS MABLK_Old,
        vv.NESBAT,
        SYSUTCDATETIME() AS BackedUpAtUtc
INTO    dbo.CC_BAK_DTL_MANF_MEGHFIX
FROM    dbo.DTL_MANF d
JOIN    dbo.VAHEDS vv
        ON TRY_CAST(vv.CODE AS BIGINT) = TRY_CAST(d.CODE AS BIGINT)
       AND vv.VAHED = d.VAHED_K
WHERE   vv.NESBAT <> 0
  AND   ABS(d.MEGHk - d.MEGH * vv.NESBAT) > 1e-9;

DECLARE @affected INT = @@ROWCOUNT;

/* ── ۲) اصلاح ──────────────────────────────────────────────────── */
UPDATE  d
   SET  d.MEGH = d.MEGHk / vv.NESBAT
FROM    dbo.DTL_MANF d
JOIN    dbo.VAHEDS vv
        ON TRY_CAST(vv.CODE AS BIGINT) = TRY_CAST(d.CODE AS BIGINT)
       AND vv.VAHED = d.VAHED_K
WHERE   vv.NESBAT <> 0
  AND   ABS(d.MEGHk - d.MEGH * vv.NESBAT) > 1e-9;

COMMIT;
GO

/* ── ۳) گزارش ──────────────────────────────────────────────────── */
SELECT  (SELECT COUNT(*) FROM dbo.CC_BAK_DTL_MANF_MEGHFIX) AS اصلاح_شد,

        (SELECT COUNT(*)
         FROM   dbo.DTL_MANF d
         JOIN   dbo.VAHEDS vv
                ON TRY_CAST(vv.CODE AS BIGINT) = TRY_CAST(d.CODE AS BIGINT)
               AND vv.VAHED = d.VAHED_K
         WHERE  vv.NESBAT <> 0
           AND  ABS(d.MEGHk - d.MEGH * vv.NESBAT) > 1e-9) AS باقيمانده_ناهماهنگ,

        (SELECT COUNT(*)
         FROM   dbo.DTL_MANF d
         LEFT   JOIN dbo.VAHEDS vv
                ON TRY_CAST(vv.CODE AS BIGINT) = TRY_CAST(d.CODE AS BIGINT)
               AND vv.VAHED = d.VAHED_K
         WHERE  vv.NESBAT IS NULL OR vv.NESBAT = 0) AS بدون_نسبت_واحد;
GO

PRINT N'اسکریپت 23-fix-dtl-manf-megh.sql اجرا شد. پشتیبان: CC_BAK_DTL_MANF_MEGHFIX';
PRINT N'⚠ اکنون S07 را دوباره اجرا کنید تا حواله‌های خروج مواد بازتولید شوند.';
GO
";
            TryExecuteCostCloseBatch(db, fixDtlManfMegh,
                "ترمیم DTL_MANF.MEGH بر پایه MEGHk و نسبت واحد",
                "اسکریپت 23-fix-dtl-manf-megh.sql را اجرا کنید (به DTL_MANF/VAHEDS نیاز دارد).");

            // --- 24-cost-forms-selfheal.sql ---
            string costFormsSelfHeal = @"
/* ═══════════════════════════════════════════════════════════════════
   خودترمیمیِ فرم‌ها و دسترسی‌های ماژول بهای تمام‌شده

   ── مسئله‌ای که این اسکریپت حل می‌کند ──
   ۱. هر بار فرم تازه‌ای به Shared/Constants/CostForms.cs اضافه می‌شود، باید
      ردیفش در TFORMS هم ساخته شود. تا امروز این کار با ۲۱ بلوک تکراریِ
      «IF NOT EXISTS … INSERT» در 11-seed-data.sql انجام می‌شد؛ جا افتادنِ
      یکی از آن‌ها هیچ خطایی نمی‌دهد، فقط آن قابلیت بی‌صدا برای همه قفل
      می‌شود.

   ۲. مهم‌تر: ساختنِ فرم در TFORMS به‌تنهایی کافی نیست. کاربری که از قبل به
      ماژول دسترسی داشته، روی فرمِ تازه هیچ ردیفی در SAL_CHEK ندارد و با
      ACL_ENFORCE=1 پاسخِ ۴۰۳ می‌گیرد — بدون اینکه بفهمد چرا. نمونه‌ی
      واقعی: کاربر ۱۱۴ روی YAZDSEPAR1405 به COST_ACT_FIX_DATE و
      COST_ACT_RESOLVE_PERMANENT دسترسی نداشت، چون آن دو فرم بعد از
      تنظیم دسترسی‌های او اضافه شده بودند.

   ── قاعده‌ی اعطای خودکار ──
   COST_DASHBOARD «فرمِ ورودیِ» ماژول است. هر کاربری که روی آن ردیف دارد،
   کاربرِ این ماژول شمرده می‌شود و هر فرمِ COST_ که ردیفش را ندارد با
   *همان* سطح دسترسیِ COST_DASHBOARD برایش ساخته می‌شود — نه بیشتر.
   کاربری که COST_DASHBOARD ندارد اصلاً دست نمی‌خورد، پس این اسکریپت به
   هیچ‌کس دسترسیِ تازه‌ای نمی‌دهد که از قبل نداشته باشد.

   اجرای دوباره بی‌خطر است: هرچه از قبل درست باشد دست‌نخورده می‌ماند.

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر نصب فرق
   می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET XACT_ABORT ON
GO

BEGIN TRAN;

/* ── ۱) فهرست مرجع فرم‌ها — باید با CostForms.cs یکی بماند ────────── */
DECLARE @Forms TABLE (FormName NVARCHAR(100) PRIMARY KEY, Caption NVARCHAR(200));

INSERT INTO @Forms (FormName, Caption) VALUES
    (N'COST_DASHBOARD',             N'داشبورد بستن ماه بهای تمام‌شده'),
    (N'COST_RUN',                   N'پیشرفت اجرای بستن ماه'),
    (N'COST_EXCEPTIONS',            N'مغایرت‌های بستن ماه'),
    (N'COST_VARIANCE',              N'تصمیم انحراف'),
    (N'COST_CONVERSION',            N'هزینه تبدیل'),
    (N'COST_ITEM_CONV',             N'تبدیل کالا به کالا'),
    (N'COST_MARGIN',                N'سود و زیان کالا'),
    (N'COST_HISTORY',               N'سوابق اجراها'),
    (N'COST_SETTINGS',              N'تنظیمات بستن ماه'),
    (N'COST_ACT_START',             N'شروع اجرای بستن ماه'),
    (N'COST_ACT_AUTOFIX',           N'اصلاح خودکار داده'),
    (N'COST_ACT_RESOLVE',           N'بستن استثنا'),
    (N'COST_ACT_DECIDE',            N'ثبت تصمیم انحراف'),
    (N'COST_ACT_APPLY_RATE',        N'اعمال ضریب تعدیل'),
    (N'COST_ACT_ROLLUP',            N'اجرای موتور نرخ'),
    (N'COST_ACT_ROLLBACK',          N'بازگردانی از اسنپ‌شات'),
    (N'COST_ACT_APPROVE',           N'تأیید نهایی و قفل ماه'),
    (N'COST_ACT_EXPORT',            N'خروجی اکسل'),
    (N'COST_ACT_REBUILD_DOCS',      N'بازسازی سند حواله خروج مواد'),
    (N'COST_ACT_POST_CORRECTION',   N'سند اصلاحی مغایرت کارت انبار/حسابداری'),
    (N'COST_ACT_RESOLVE_PERMANENT', N'پذیرش دائمی مغایرت'),
    (N'COST_ACT_FIX_DATE',          N'اصلاح تاریخ مغایرِ سند');

/* ── ۲) فرم‌های جاافتاده را به TFORMS اضافه کن ───────────────────────
   IDH با ROW_NUMBER تخصیص می‌یابد، نه با MAX(IDH)+1 داخل یک INSERT
   چندسطری — آن شکل به همه‌ی سطرها یک شناسه‌ی یکسان می‌دهد. */
DECLARE @maxIdh INT = (SELECT ISNULL(MAX(IDH), 0) FROM dbo.TFORMS);

INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
SELECT  f.FormName, f.Caption, 3, 10,
        @maxIdh + ROW_NUMBER() OVER (ORDER BY f.FormName),
        GETDATE()
FROM    @Forms f
WHERE   NOT EXISTS (SELECT 1 FROM dbo.TFORMS t WHERE t.FORMNAME = f.FormName);

DECLARE @formsAdded INT = @@ROWCOUNT;

/* ── ۳) عنوانِ فرم‌های موجود را با فهرست مرجع هم‌راستا کن ──────────── */
UPDATE  t
   SET  t.CAPTION = f.Caption
FROM    dbo.TFORMS t
JOIN    @Forms f ON f.FormName = t.FORMNAME
WHERE   ISNULL(t.CAPTION, N'') <> f.Caption;

DECLARE @captionsFixed INT = @@ROWCOUNT;

/* ── ۴) دسترسی‌های جاافتاده را برای کاربرانِ همین ماژول بساز ────────
   سطح دسترسی از COST_DASHBOARD همان کاربر کپی می‌شود. */
INSERT INTO dbo.SAL_CHEK (USERCO, [OBJECT], [RUN], [SEE], [INP], [UPD], [DEL], CRT)
SELECT  d.USERCO, t.IDH, d.[RUN], d.[SEE], d.[INP], d.[UPD], d.[DEL], GETDATE()
FROM    dbo.SAL_CHEK d
JOIN    dbo.TFORMS dash ON dash.IDH = d.[OBJECT]
                       AND dash.FORMNAME = N'COST_DASHBOARD'
CROSS   JOIN dbo.TFORMS t
JOIN    @Forms f ON f.FormName = t.FORMNAME
WHERE   NOT EXISTS (SELECT 1 FROM dbo.SAL_CHEK sc
                    WHERE sc.USERCO = d.USERCO AND sc.[OBJECT] = t.IDH);

DECLARE @permsAdded INT = @@ROWCOUNT;

COMMIT;
GO

/* ── ۵) گزارش ──────────────────────────────────────────────────── */
SELECT  (SELECT COUNT(*) FROM dbo.TFORMS WHERE FORMNAME LIKE 'COST[_]%') AS فرم_موجود,

        (SELECT COUNT(*)
         FROM   dbo.SAL_CHEK sc
         JOIN   dbo.TFORMS t ON t.IDH = sc.[OBJECT]
         WHERE  t.FORMNAME = N'COST_DASHBOARD')                          AS کاربر_ماژول,

        (SELECT COUNT(*)
         FROM   dbo.SAL_CHEK d
         JOIN   dbo.TFORMS dash ON dash.IDH = d.[OBJECT]
                               AND dash.FORMNAME = N'COST_DASHBOARD'
         CROSS  JOIN dbo.TFORMS t
         WHERE  t.FORMNAME LIKE 'COST[_]%'
           AND  NOT EXISTS (SELECT 1 FROM dbo.SAL_CHEK sc
                            WHERE sc.USERCO = d.USERCO
                              AND sc.[OBJECT] = t.IDH))                  AS دسترسي_جاافتاده;
GO

PRINT N'اسکریپت 24-cost-forms-selfheal.sql اجرا شد.';
GO
";
            TryExecuteCostCloseBatch(db, costFormsSelfHeal,
                "افزودن فرم‌های COST_* و دسترسی‌هایشان",
                "اسکریپت 24-cost-forms-selfheal.sql را اجرا کنید (به TFORMS و SAL_CHEK نیاز دارد).");

            // --- 25-rebalance-suggest.sql ---
            string rebalanceSuggest = @"
/* ═══════════════════════════════════════════════════════════════════
   موتور پیشنهادِ جابه‌جایی مواد برای صفر کردن زیان کالا

   ── قاعده‌ی حاکم (تصمیم صاحب پروژه) ──
   دستمزد (IMBIBE_MANF) و سربار (IMBIBE_SAR) هرگز برای تنظیم سود کالا
   دست‌کاری نمی‌شوند. تنها اهرم مجاز «مقدار مواد» است، و هر مقداری که از
   فرمولی کم می‌شود باید به فرمول کالای دیگری اضافه شود که همان ماده را
   مصرف می‌کند — تا جمع مصرف فیزیکی ماه ثابت بماند و S08/S09 انحرافی
   نبینند. اجرای واقعیِ انتقال با CC_sp_RebalanceMaterialQty انجام
   می‌شود؛ این رویه فقط «چه چیزی را از کجا به کجا» پیشنهاد می‌دهد.

   ── عمق زنجیره: هر عددی، نه فقط ۲ ──
   @MaxDepth=1 یعنی فقط مواد مستقیمِ فرمولِ کالای زیان‌ده؛ هر واحد بیشتر
   یک سطح پایین‌تر در درختِ نیمه‌ساخته‌ها می‌رود. پیمایش بازگشتی است، پس
   ۳ و ۴ و ۵ هم واقعاً کار می‌کنند (نسخه‌ی قبلی سخت‌کدشده روی ۲ بود و
   گزینه‌ی «۳» در واسط هیچ اثری نداشت). سقف ۸ فقط برای مهار حلقه است.

   ⚠ اثرِ سطوح پایین‌تر رقیق است: کم کردن ماده از فرمولِ یک نیمه‌ساخته،
   بهای آن را برای *همه‌ی* مصرف‌کنندگانش کم می‌کند نه فقط کالای زیان‌ده.
   DilutionPct حاصل‌ضربِ سهم در تمام حلقه‌های زنجیره است.

   ── مقصدها: نیمه‌ساخته هم مجاز است ──
   نسخه‌ی قبلی مقصد را به کالاهایی محدود می‌کرد که در CC_ItemMargin سود
   مثبت داشتند، یعنی فقط کالاهای *فروش‌رفته*. روشِ متعارفِ کاربر دقیقاً
   بیرون از آن دایره بود: «از شیر خام کم کن و به شیر اسکیم بریز» — و شیر
   اسکیم (۳۷۳) نیمه‌ساخته است، هرگز فروخته نمی‌شود و در CC_ItemMargin
   سطر ندارد، پس هیچ‌وقت پیشنهاد نمی‌شد.

   حالا هر کالای دارای فرمول می‌تواند مقصد باشد. ظرفیتش از روی سودِ
   کالاهای فروش‌رفته‌ی *پایین‌دستش* حساب می‌شود: اگر ΔV ریال روی مقصد
   بنشیند، هر مصرف‌کننده‌ی نهایی c سهمی به‌اندازه‌ی absorb_c از آن را
   می‌گیرد، پس سقف = MIN(Profit_c / absorb_c). برای یک کالای فروش‌رفته‌ی
   ساده absorb خودش ۱ است و این دقیقاً همان «ظرفیت = سود» قبلی می‌شود.

   ── بازگشتِ بار به کالای زیان‌ده (BouncePct) ──
   قید سختِ قبلی «مقصد نباید در درختِ ورودی‌های کالای هدف باشد» هم برداشته
   شد، چون همان قید بود که شیر اسکیم را حذف می‌کرد (۳۶۸ خودش شیر اسکیم
   مصرف می‌کند). به‌جایش سهمی که از راه همان مصرف به کالای هدف *برمی‌گردد*
   محاسبه و گزارش می‌شود: BouncePct. تسکینِ خالص = ΔV × (۱ − Bounce)،
   و ستون Capacity همین عددِ خالص است. مقصدی که ≥۹۸٪ برگردد کنار می‌رود.

   ── هشدار زیان‌دهِ پایین‌دست (LoserCount) ──
   اگر کالای زیان‌دهِ دیگری هم پایین‌دستِ مقصد باشد، هر مبلغی زیانش را
   بیشتر می‌کند. چنین کالایی در MIN بالا نمی‌آید (سقف را صفر می‌کرد)، ولی
   شمارشش برمی‌گردد تا کاربر کورکورانه انتخاب نکند.

   ── گاف شناخته‌شده ──
   نسبتِ «فروش‌رفته به تولیدشده»ی خودِ کالای مبدأ در محاسبه نیست: اگر
   ۳۶۸ بیش از فروشش تولید شده باشد، برداشتنِ V ریال از فرمولش کمتر از V
   از بهای فروش‌رفته‌اش کم می‌کند. عمداً وارد نشد تا با محاسبه‌ی مقدارِ
   انتقال در rebalance-apply هم‌خوان بماند؛ هر دو با هم باید اصلاح شوند.

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر نصب
   فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

/* ───────────────── حافظه‌ی انتخاب‌های کاربر ───────────────── */
IF OBJECT_ID('dbo.CC_RebalancePref','U') IS NULL
CREATE TABLE dbo.CC_RebalancePref (
    Id            INT IDENTITY(1,1) PRIMARY KEY,
    SourceCode    BIGINT   NOT NULL,   -- کالای زیان‌ده
    MaterialCode  BIGINT   NOT NULL,   -- ماده‌ای که جابه‌جا می‌شود
    TargetCode    BIGINT   NOT NULL,   -- کالای مقصد
    SharePct      FLOAT    NULL,       -- سهم این مقصد وقتی چند مقصد هست (NULL = خودکار)
    IsActive      BIT      NOT NULL DEFAULT 1,
    Note          NVARCHAR(200) NULL,
    CRT           DATETIME NOT NULL DEFAULT GETDATE(),
    UID           INT      NULL,
    CONSTRAINT UQ_CC_RebalancePref UNIQUE (SourceCode, MaterialCode, TargetCode)
);
GO

/* انتخاب‌ها معمولاً بین ماه‌ها معتبر می‌مانند (تصمیم صاحب پروژه)، پس
   عمداً به سال/ماه مقید نیستند: نشان داده می‌شوند و فقط با درخواست صریح
   کاربر دوباره محاسبه می‌شوند. */
GO


CREATE OR ALTER PROCEDURE dbo.CC_sp_RebalanceSuggest
    @RunId      INT,
    @Month      TINYINT,
    @DT1        BIGINT,
    @DT2        BIGINT,
    @SourceCode BIGINT,
    @MaxDepth   TINYINT = 2
AS
BEGIN
    SET NOCOUNT ON;

    -- سقف ۸: پیمایش بازگشتی است و فرمول‌ها می‌توانند حلقه بسازند
    -- (نیمه‌ساخته‌ای که برگشتی خودش را مصرف کند). عمقِ محدود تنها مهارِ
    -- مطمئنی است که CTE بازگشتیِ SQL Server بدون «مجموعه‌ی دیده‌شده‌ها»
    -- در اختیار می‌گذارد.
    IF @MaxDepth IS NULL OR @MaxDepth < 1 SET @MaxDepth = 1;
    IF @MaxDepth > 8 SET @MaxDepth = 8;

    ---- کسری: مبلغی که باید از بهای کالای هدف خارج شود تا سودش صفر شود
    DECLARE @Deficit FLOAT, @SourceProfit FLOAT;

    SELECT  @SourceProfit = Profit
    FROM    dbo.CC_ItemMargin
    WHERE   RunId = @RunId AND Code = @SourceCode;

    IF @SourceProfit IS NULL
    BEGIN
        RAISERROR(N'این کالا در سود و زیانِ این اجرا وجود ندارد (شاید فروشی نداشته).', 16, 1);
        RETURN;
    END

    SET @Deficit = CASE WHEN @SourceProfit < 0 THEN -@SourceProfit ELSE 0 END;

    ---- مقدار تولید هر فرمول در این ماه — عیناً منطق CC_sp_S09_ApplyDecisions
    IF OBJECT_ID('tempdb..#Prod') IS NOT NULL DROP TABLE #Prod;

    SELECT  TRY_CAST(pl.N_KOL AS INT) AS FNUMB,
            SUM(pl.MEGHK)             AS ProdQty
    INTO    #Prod
    FROM    dbo.HEAD_LST h
    JOIN    dbo.INVO_LST pl ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
    WHERE   h.TAG = 9 AND h.DATE_N BETWEEN @DT1 AND @DT2
      AND   TRY_CAST(pl.N_KOL AS INT) IS NOT NULL
    GROUP BY TRY_CAST(pl.N_KOL AS INT)
    HAVING  SUM(pl.MEGHK) > 0;

    ---- فرمول‌های فعالِ این ماه (فقط آن‌ها که سند تولید دارند)
    IF OBJECT_ID('tempdb..#F') IS NOT NULL DROP TABLE #F;

    SELECT  hm.FNUMB,
            TRY_CAST(hm.CODE AS BIGINT) AS ParentCode,
            p.ProdQty
    INTO    #F
    FROM    dbo.HEAD_MANF hm
    JOIN    #Prod p ON p.FNUMB = hm.FNUMB
    WHERE   hm.GHEYMAT = @Month;

    ---- ── گرافِ «چه چیزی چه چیزی را مصرف می‌کند» ──────────────────────
    -- یک بار ساخته می‌شود و هر دو پیمایش (بالادست برای نامزدها، پایین‌دست
    -- برای ظرفیتِ مقصدها) روی همین می‌نشینند. Qty در واحدِ اصلیِ خودِ ماده
    -- است، چون MEGHk همان واحد را دارد.
    IF OBJECT_ID('tempdb..#Use') IS NOT NULL DROP TABLE #Use;

    SELECT  f.ParentCode,
            TRY_CAST(d.CODE AS BIGINT) AS ChildCode,
            SUM(d.MEGHk * f.ProdQty)   AS Qty,
            MAX(ISNULL(d.SMABL, 0))    AS Rate
    INTO    #Use
    FROM    #F f
    JOIN    dbo.DTL_MANF d ON d.FNUMB = f.FNUMB
    WHERE   TRY_CAST(d.CODE AS BIGINT) IS NOT NULL
    GROUP BY f.ParentCode, TRY_CAST(d.CODE AS BIGINT);

    CREATE INDEX IX_Use_Parent ON #Use (ParentCode);
    CREATE INDEX IX_Use_Child  ON #Use (ChildCode);

    -- کل تولیدِ ماهِ هر کالای دارای فرمول (مخرجِ همه‌ی نسبت‌های رقت)
    IF OBJECT_ID('tempdb..#ProdByCode') IS NOT NULL DROP TABLE #ProdByCode;

    SELECT  ParentCode, SUM(ProdQty) AS ProdQty
    INTO    #ProdByCode
    FROM    #F
    GROUP BY ParentCode;

    CREATE INDEX IX_PBC ON #ProdByCode (ParentCode);

    ---- ── نامزدها: پیمایشِ بالادستِ درختِ کالای زیان‌ده ────────────────
    IF OBJECT_ID('tempdb..#Cand') IS NOT NULL DROP TABLE #Cand;

    WITH up AS (
        -- سطح ۱: مواد مستقیمِ فرمولِ کالای هدف، بدون رقت
        SELECT  u.ChildCode          AS MaterialCode,
                1                    AS Depth,
                u.Qty                AS Qty,
                u.Rate               AS Rate,
                CAST(1.0 AS FLOAT)   AS Dilution,
                CAST(NULL AS BIGINT) AS ViaCode
        FROM    #Use u
        WHERE   u.ParentCode = @SourceCode

        UNION ALL

        -- هر سطح پایین‌تر: رقتِ انباشته × سهمی از تولیدِ این نیمه‌ساخته که
        -- به مصرف‌کننده‌ی بالادستی‌اش می‌رسد.
        -- ⚠ سقفِ ۱: مصرف می‌تواند از تولیدِ همان ماه بیشتر باشد (برداشت از
        -- موجودی اول دوره) و کسر از ۱ رد کند؛ بیش از صد درصدِ اثر بی‌معناست.
        SELECT  u2.ChildCode,
                up.Depth + 1,
                u2.Qty,
                u2.Rate,
                up.Dilution * CASE WHEN up.Qty / p.ProdQty > 1 THEN 1
                                   ELSE up.Qty / p.ProdQty END,
                up.MaterialCode
        FROM    up
        JOIN    #ProdByCode p ON p.ParentCode = up.MaterialCode AND p.ProdQty > 0
        JOIN    #Use u2       ON u2.ParentCode = up.MaterialCode
        WHERE   up.Depth < @MaxDepth
          AND   up.Dilution > 0.0005          -- زیر این، اثر عملاً صفر است
          AND   u2.ChildCode <> @SourceCode   -- حلقه‌ی بدیهی به خودِ کالا
    )
    SELECT  MaterialCode,
            MIN(Depth)                    AS Depth,
            SUM(Qty)                      AS AvailableQty,
            MAX(Rate)                     AS Rate,
            SUM(Qty * Rate)               AS RemovableValue,
            SUM(Qty * Rate * Dilution)    AS EffectiveValue
    INTO    #Cand
    FROM    up
    WHERE   MaterialCode <> @SourceCode
    GROUP BY MaterialCode
    HAVING  SUM(Qty) > 0 AND MAX(Rate) > 0
    OPTION (MAXRECURSION 32);

    -- «از داخلِ …» برای نمایش: نیمه‌ساخته‌ی کم‌عمق‌ترین مسیر
    ALTER TABLE #Cand ADD ViaCode BIGINT NULL;

    WITH up2 AS (
        SELECT  u.ChildCode AS MaterialCode, 1 AS Depth, CAST(NULL AS BIGINT) AS ViaCode,
                CAST(1.0 AS FLOAT) AS Dilution, u.Qty AS Qty
        FROM    #Use u WHERE u.ParentCode = @SourceCode
        UNION ALL
        SELECT  u2.ChildCode, up2.Depth + 1, up2.MaterialCode,
                up2.Dilution * CASE WHEN up2.Qty / p.ProdQty > 1 THEN 1
                                    ELSE up2.Qty / p.ProdQty END,
                u2.Qty
        FROM    up2
        JOIN    #ProdByCode p ON p.ParentCode = up2.MaterialCode AND p.ProdQty > 0
        JOIN    #Use u2       ON u2.ParentCode = up2.MaterialCode
        WHERE   up2.Depth < @MaxDepth AND up2.Dilution > 0.0005
          AND   u2.ChildCode <> @SourceCode
    )
    UPDATE  c
       SET  c.ViaCode = v.ViaCode
    FROM    #Cand c
    CROSS   APPLY (SELECT TOP 1 ViaCode FROM up2
                   WHERE  up2.MaterialCode = c.MaterialCode
                   ORDER  BY Depth) v
    OPTION (MAXRECURSION 32);

    ---- ── مقصدهای بالقوه ───────────────────────────────────────────────
    -- هر کالایی که همین ماده را مصرف می‌کند و خودش کالای زیان‌ده نیست —
    -- چه فروش‌رفته باشد چه نیمه‌ساخته. کالاهایی که هدفِ فعالِ حاشیه سود
    -- دارند کنار می‌روند تا زنجیره‌ی تعدیل‌های تودرتو ساخته نشود.
    IF OBJECT_ID('tempdb..#DestRaw') IS NOT NULL DROP TABLE #DestRaw;

    SELECT  DISTINCT c.MaterialCode, u.ParentCode AS TargetCode
    INTO    #DestRaw
    FROM    #Cand c
    JOIN    #Use u ON u.ChildCode = c.MaterialCode
    WHERE   u.ParentCode <> @SourceCode
      AND   NOT EXISTS (SELECT 1 FROM dbo.CC_MarginTarget t
                        WHERE t.Code = u.ParentCode AND t.IsActive = 1);

    ---- ── جذبِ پایین‌دست: ΔV روی مقصد، چقدرش به هر کالای فروش‌رفته می‌رسد ──
    -- از هر مقصد رو به بالا در گراف حرکت می‌کنیم (مصرف‌کننده‌های مقصد،
    -- مصرف‌کننده‌های آن‌ها، …) و سهم را در هر گام ضرب می‌کنیم. خودِ مقصد با
    -- سهم ۱ در مجموعه هست، پس یک کالای فروش‌رفته‌ی ساده absorb=1 می‌گیرد و
    -- ظرفیتش دقیقاً «سودش» می‌شود — همان رفتار قبلی.
    IF OBJECT_ID('tempdb..#Node') IS NOT NULL DROP TABLE #Node;
    SELECT DISTINCT TargetCode AS Node INTO #Node FROM #DestRaw;

    IF OBJECT_ID('tempdb..#Down') IS NOT NULL DROP TABLE #Down;

    WITH dn AS (
        SELECT  n.Node, n.Node AS Descendant, CAST(1.0 AS FLOAT) AS Share, 0 AS Lvl
        FROM    #Node n
        UNION ALL
        SELECT  dn.Node, u.ParentCode,
                dn.Share * CASE WHEN u.Qty / p.ProdQty > 1 THEN 1
                                ELSE u.Qty / p.ProdQty END,
                dn.Lvl + 1
        FROM    dn
        JOIN    #ProdByCode p ON p.ParentCode = dn.Descendant AND p.ProdQty > 0
        JOIN    #Use u        ON u.ChildCode = dn.Descendant
        WHERE   dn.Lvl < 8 AND dn.Share > 0.0005
    )
    SELECT  Node, Descendant, SUM(Share) AS Share
    INTO    #Down
    FROM    dn
    GROUP BY Node, Descendant
    OPTION (MAXRECURSION 64);

    CREATE INDEX IX_Down ON #Down (Node);

    -- جذبِ نهایی به تفکیک کالای فروش‌رفته. عاملِ فروش/تولید: بهایی که وارد
    -- کالایی می‌شود فقط به‌نسبتِ مقدارِ فروش‌رفته‌اش در سود ماه اثر دارد؛
    -- بقیه در موجودی می‌نشیند. بدون سندِ تولید (تولید ماه‌های قبل) عامل ۱
    -- گرفته می‌شود تا مقصد بی‌دلیل حذف نشود.
    IF OBJECT_ID('tempdb..#Absorb') IS NOT NULL DROP TABLE #Absorb;

    SELECT  d.Node,
            d.Descendant                AS Code,
            m.Profit,
            d.Share * CASE WHEN p.ProdQty > 0 AND m.QtySold / p.ProdQty < 1
                           THEN m.QtySold / p.ProdQty ELSE 1 END AS Absorb
    INTO    #Absorb
    FROM    #Down d
    JOIN    dbo.CC_ItemMargin m ON m.RunId = @RunId AND m.Code = d.Descendant
    LEFT    JOIN #ProdByCode p  ON p.ParentCode = d.Descendant
    WHERE   m.QtySold <> 0;

    ---- ── ظرفیتِ خالصِ هر مقصد ───────────────────────────────────────────
    IF OBJECT_ID('tempdb..#Dest') IS NOT NULL DROP TABLE #Dest;

    SELECT  r.MaterialCode,
            r.TargetCode,
            agg.GrossCapacity,
            agg.BouncePct,
            agg.LoserCount,
            -- تسکینِ خالصی که این مقصد می‌تواند بدهد
            agg.GrossCapacity * (1.0 - agg.BouncePct / 100.0) AS Capacity,
            CASE WHEN sm.Code IS NULL THEN 1 ELSE 0 END AS IsSemi
    INTO    #Dest
    FROM    #DestRaw r
    LEFT    JOIN dbo.CC_ItemMargin sm
            ON sm.RunId = @RunId AND sm.Code = r.TargetCode AND sm.QtySold <> 0
    -- سه زیرپرس‌وجوی جدا و نه یک CROSS APPLY با چند تجمیع: شکل دوم برای
    -- هر سطرِ بی‌ربط یک NULL می‌سازد و «Null value is eliminated by an
    -- aggregate» در لاگ می‌نشیند — بی‌ضرر ولی گمراه‌کننده.
    CROSS   APPLY (
        SELECT
            -- سقف: تنگ‌ترین مصرف‌کننده‌ی سودده. کالای زیان‌ده‌ی هدف در این
            -- MIN نمی‌آید؛ اثرش جداگانه به‌صورت Bounce حساب می‌شود.
            (SELECT MIN(a.Profit / a.Absorb) FROM #Absorb a
             WHERE  a.Node = r.TargetCode AND a.Code <> @SourceCode
               AND  a.Profit > 0 AND a.Absorb > 0)                       AS GrossCapacity,
            ISNULL((SELECT MAX(a.Absorb) FROM #Absorb a
                    WHERE a.Node = r.TargetCode AND a.Code = @SourceCode), 0)
                                                             * 100.0     AS BouncePct,
            (SELECT COUNT(*) FROM #Absorb a
             WHERE  a.Node = r.TargetCode AND a.Code <> @SourceCode
               AND  a.Profit <= 0 AND a.Absorb > 0)                      AS LoserCount
    ) agg
    WHERE   agg.GrossCapacity > 0
      -- مقصدی که تقریباً همه‌ی بار را به خودِ کالای زیان‌ده برمی‌گرداند
      -- بی‌فایده است. نمونه‌ی واقعی: کالای ۳۳۶۵ و مقصدِ ۱۷۳۲.
      AND   agg.BouncePct < 98;

    ---- ── جمع‌بندی و رتبه‌بندی ───────────────────────────────────────
    SELECT  c.MaterialCode,
            s.NAME                                   AS MaterialName,
            c.Depth,
            c.ViaCode,
            sv.NAME                                  AS ViaName,
            c.AvailableQty,
            c.Rate,
            c.RemovableValue,
            CASE WHEN c.RemovableValue > 0
                 THEN c.EffectiveValue / c.RemovableValue * 100.0
                 ELSE 0 END                          AS DilutionPct,
            c.EffectiveValue,
            ISNULL(dd.DestCount, 0)                  AS DestCount,
            ISNULL(dd.DestCapacity, 0)               AS DestCapacity,
            @Deficit                                 AS Deficit,
            -- چقدر از کسری با این ماده واقعاً پوشش داده می‌شود
            CASE WHEN ISNULL(dd.DestCount, 0) = 0 THEN 0
                 ELSE (SELECT MIN(v) FROM (VALUES
                          (@Deficit),
                          (c.EffectiveValue),
                          (ISNULL(dd.DestCapacity, 0))) AS x(v))
            END                                      AS Coverage,
            CASE WHEN pref.TargetCode IS NOT NULL THEN 1 ELSE 0 END AS IsRemembered,
            pref.TargetCode                          AS RememberedTarget
    FROM    #Cand c
    LEFT    JOIN (SELECT MaterialCode, COUNT(*) AS DestCount,
                         SUM(Capacity) AS DestCapacity
                  FROM   #Dest GROUP BY MaterialCode) dd
            ON dd.MaterialCode = c.MaterialCode
    LEFT    JOIN dbo.STUF_DEF s  ON TRY_CAST(s.CODE  AS BIGINT) = c.MaterialCode
    LEFT    JOIN dbo.STUF_DEF sv ON TRY_CAST(sv.CODE AS BIGINT) = c.ViaCode
    LEFT    JOIN dbo.CC_RebalancePref pref
            ON pref.SourceCode = @SourceCode
           AND pref.MaterialCode = c.MaterialCode
           AND pref.IsActive = 1
    ORDER BY
            -- ۱) انتخابِ به‌خاطرسپرده‌ی کاربر همیشه اول
            CASE WHEN pref.TargetCode IS NOT NULL THEN 0 ELSE 1 END,
            -- ۲) موادی که کسری را کامل می‌پوشانند
            CASE WHEN ISNULL(dd.DestCount,0) > 0
                  AND c.EffectiveValue >= @Deficit
                  AND ISNULL(dd.DestCapacity,0) >= @Deficit THEN 0 ELSE 1 END,
            -- ۳) کمترین تعداد مقصد
            ISNULL(dd.DestCount, 0),
            -- ۴) بیشترین پوشش
            c.EffectiveValue DESC;

    ---- مقصدهای هر ماده — برای نمایش در دیالوگ انتخاب
    SELECT  d.MaterialCode,
            d.TargetCode,
            st.NAME      AS TargetName,
            d.Capacity,
            d.GrossCapacity,
            d.BouncePct,
            d.LoserCount,
            d.IsSemi,
            CASE WHEN pref.TargetCode IS NOT NULL THEN 1 ELSE 0 END AS IsRemembered
    FROM    #Dest d
    LEFT    JOIN dbo.STUF_DEF st ON TRY_CAST(st.CODE AS BIGINT) = d.TargetCode
    LEFT    JOIN dbo.CC_RebalancePref pref
            ON pref.SourceCode = @SourceCode
           AND pref.MaterialCode = d.MaterialCode
           AND pref.TargetCode = d.TargetCode
           AND pref.IsActive = 1
    -- بدونِ زیان‌دهِ پایین‌دست اول، بعد بیشترین ظرفیتِ خالص
    ORDER BY d.MaterialCode, d.LoserCount, d.Capacity DESC;
END
GO

PRINT N'رويه CC_sp_RebalanceSuggest (عمق آزاد + مقصد نيمه‌ساخته) به‌روز شد.';
GO
";
            TryExecuteCostCloseBatch(db, rebalanceSuggest,
                "CC_RebalancePref و CC_sp_RebalanceSuggest (عمق آزاد + مقصد نیمه‌ساخته)",
                "اسکریپت 25-rebalance-suggest.sql را اجرا کنید (به CC_ItemMargin و CC_MarginTarget نیاز دارد).");

            // --- 26-margin-by-unit.sql ---
            string marginByUnit = @"
/* ═══════════════════════════════════════════════════════════════════
   سود و زیان کالا به تفکیک واحد تولید

   ── چرا جدول جدا و نه تغییر CC_ItemMargin ──
   گرین (grain) جدول CC_ItemMargin «یک سطر به‌ازای هر کالا در هر اجرا»
   است و کلی کد به همین شکل تکیه دارد: S12b، تابلوی سود و زیان،
   CC_MarginTarget، CHK-14، و گزارش هیئت‌مدیره. اگر گرین را به
   (کالا × واحد) تغییر بدهیم همه‌ی آن‌ها بی‌صدا دو‌برابر می‌شمارند.
   پس گزارش تفکیکی در جدول خودش می‌نشیند و گزارش فعلی دست‌نخورده
   می‌ماند — «علاوه بر»، نه «به‌جای».

   ── دیمنشن واحد از کجا می‌آید ──
   KALAS.DEPATMAN وسوسه‌انگیز است ولی *کد بخش فروش* است نه واحد تولید
   (روی داده‌ی واقعی مقادیری مثل ۲۰، ۲۱، ۸۰۲۰۳۰۹ دارد، درحالی‌که
   CC_Unit.Depatman فقط ۱ و ۲ است). دیمنشن درست KALAS.ANBARCODE است که
   از CC_UnitAnbar به واحد نگاشت می‌شود:

       واحد ۱ (کارخانه یزدسپار) → انبارهای ۷,۸,۱,۲,۳,۱۰,۱۴,۱۵
       واحد ۲ (یزد)             → انبارهای ۸۱۰,۸۱۱,۸۰۷,۸۰۸

   فروشی که از انباری بیاید که به هیچ واحدی نگاشت ندارد با UnitId=NULL
   ثبت می‌شود تا بی‌صدا گم نشود — جمعِ تفکیکی باید با جمع کل بخواند.

   ── هم‌خوانی با گزارش کل ──
   منطق محاسبه عیناً همان CC_sp_S12_CalcMargin است (فروش TAGCODE=2،
   برگشت TAGCODE=4 و 24، بها از MABRIAL کاردکس)، فقط با یک کلید گروه‌بندی
   بیشتر. پس جمعِ سطرهای هر کالا روی همه‌ی واحدها باید با سطر همان کالا
   در CC_ItemMargin برابر باشد.

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر نصب
   فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

IF OBJECT_ID('dbo.CC_ItemMarginUnit','U') IS NULL
CREATE TABLE dbo.CC_ItemMarginUnit (
    RunId        INT    NOT NULL,
    UnitId       INT    NULL,          -- NULL = انبارِ بدون نگاشت واحد
    Code         BIGINT NOT NULL,
    QtySold      FLOAT  NULL,
    WeightKg     FLOAT  NULL,
    SalesAmount  FLOAT  NULL,
    CostAmount   FLOAT  NULL,
    UnitCost     FLOAT  NULL,
    UnitPrice    FLOAT  NULL,
    GrossSales   FLOAT  NULL,
    Discount     FLOAT  NULL,
    ReturnAmount FLOAT  NULL,
    ReturnQty    FLOAT  NULL,
    Profit AS (ISNULL(SalesAmount,0) - ISNULL(CostAmount,0)) PERSISTED
);
GO

-- ⚠ کلید یکتا، نه PRIMARY KEY: ستون UnitId عمداً NULL می‌پذیرد (فروش از
-- انباری که به هیچ واحدی نگاشت ندارد) و SQL Server ستون NULLable را در
-- PRIMARY KEY قبول نمی‌کند. در UNIQUE INDEX، مقادیر NULL با هم برابر
-- شمرده می‌شوند — که دقیقاً همان چیزی است که می‌خواهیم: به‌ازای هر
-- (اجرا، کالا) حداکثر یک سطرِ «بدون واحد».
IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = 'UX_CC_ItemMarginUnit'
                 AND object_id = OBJECT_ID('dbo.CC_ItemMarginUnit'))
    CREATE UNIQUE INDEX UX_CC_ItemMarginUnit
        ON dbo.CC_ItemMarginUnit (RunId, Code, UnitId);
GO


CREATE OR ALTER PROCEDURE dbo.CC_sp_S12u_MarginByUnit
    @RunId INT,
    @Month TINYINT,
    @DT1   BIGINT,
    @DT2   BIGINT
AS
BEGIN
    SET NOCOUNT ON;

    DELETE dbo.CC_ItemMarginUnit WHERE RunId = @RunId;

    /* بازه‌ی تاریخِ ماه به‌جای KALAS.MM — دلیلش کنارِ همین کد در
       CC_sp_S12_CalcMargin (19-margin-fix-kalas.sql) آمده است. */
    DECLARE @Lo BIGINT = (@DT1 / 10000) * 10000 + @Month * 100;
    DECLARE @Hi BIGINT = @Lo + 99;

    /* نگاشت انبار → واحد. یک انبار نباید به دو واحد بخورد؛ اگر خورد،
       کوچک‌ترین UnitId برداشته می‌شود تا سطر دوباره‌شماری نشود. */
    ;WITH AnbarUnit AS (
        SELECT Anbar, MIN(UnitId) AS UnitId
        FROM   dbo.CC_UnitAnbar
        GROUP BY Anbar
    ),
    /* ─── فروش: TAGCODE = 2 ─── */
    Forush AS (
        SELECT  CAST(s.CODE AS BIGINT)       AS Code,
                au.UnitId                    AS UnitId,
                SUM(k.MEGHk)                 AS Qty,
                SUM(k.MEGH)                  AS Weight,
                SUM(k.MABL_K)                AS Gross,
                SUM(ISNULL(k.N_MOIN, 0))     AS Discount,
                SUM(k.KHFR)                  AS NetSales,
                SUM(k.mabrial)               AS CostRial
        FROM    dbo.kalas_sub k
        JOIN    dbo.TAGCOD   tg ON tg.CODE = k.TAG
        JOIN    dbo.STUF_DEF s  ON s.CODE  = k.CODE
        LEFT    JOIN dbo.TCOD_ANBAR ta ON ta.CODE = k.ANBAR   -- = KALAS.ANBARCODE
        LEFT    JOIN AnbarUnit au ON au.Anbar = ta.CODE
        WHERE   k.TAG = 2
          AND   k.DATE_N BETWEEN @Lo AND @Hi
        GROUP BY CAST(s.CODE AS BIGINT), au.UnitId
    ),
    /* ─── برگشت از فروش: TAGCODE = 4 و 24 (برگشت از فروشِ آزاد) — همان CC_sp_S12_CalcMargin ─── */
    Bargasht AS (
        SELECT  CAST(s.CODE AS BIGINT) AS Code,
                au.UnitId        AS UnitId,
                SUM(k.MEGHk)     AS Qty,
                SUM(k.KHFR)      AS NetAmount,
                SUM(k.mabrial)   AS CostRial
        FROM    dbo.kalas_sub k
        JOIN    dbo.TAGCOD   tg ON tg.CODE = k.TAG
        JOIN    dbo.STUF_DEF s  ON s.CODE  = k.CODE
        LEFT    JOIN dbo.TCOD_ANBAR ta ON ta.CODE = k.ANBAR   -- = KALAS.ANBARCODE
        LEFT    JOIN AnbarUnit au ON au.Anbar = ta.CODE
        WHERE   k.TAG IN (4, 24)
          AND   k.DATE_N BETWEEN @Lo AND @Hi
        GROUP BY CAST(s.CODE AS BIGINT), au.UnitId
    )
    /* FULL JOIN مثلِ CC_sp_S12_CalcMargin؛ اینجا برگشت به انبارِ واحدی جز واحدِ فروش
       هم دیگر گم نمی‌شود، پس جمعِ واحدها با جمعِ کل می‌خواند. */
    INSERT dbo.CC_ItemMarginUnit
        (RunId, UnitId, Code, QtySold, WeightKg, SalesAmount, CostAmount,
         UnitCost, UnitPrice, GrossSales, Discount, ReturnAmount, ReturnQty)
    SELECT  @RunId,
            CASE WHEN f.Code IS NOT NULL THEN f.UnitId ELSE b.UnitId END,
            COALESCE(f.Code, b.Code),
            ISNULL(f.Qty, 0)      - ISNULL(b.Qty, 0),
            f.Weight,
            ISNULL(f.NetSales, 0) - ISNULL(b.NetAmount, 0),
            ISNULL(f.CostRial, 0) - ISNULL(b.CostRial, 0),
            CASE WHEN ISNULL(f.Qty, 0) - ISNULL(b.Qty,0) <> 0
                 THEN (ISNULL(f.CostRial, 0) - ISNULL(b.CostRial,0))
                      / (ISNULL(f.Qty, 0) - ISNULL(b.Qty,0)) END,
            CASE WHEN ISNULL(f.Qty, 0) - ISNULL(b.Qty,0) <> 0
                 THEN (ISNULL(f.NetSales, 0) - ISNULL(b.NetAmount,0))
                      / (ISNULL(f.Qty, 0) - ISNULL(b.Qty,0)) END,
            f.Gross,
            f.Discount,
            ISNULL(b.NetAmount, 0),
            ISNULL(b.Qty, 0)
    FROM    Forush f
    FULL    JOIN Bargasht b ON b.Code = f.Code
                           AND ISNULL(b.UnitId, -1) = ISNULL(f.UnitId, -1)
    WHERE   ISNULL(f.Qty, 0) <> 0 OR ISNULL(b.Qty, 0) <> 0
    OPTION  (RECOMPILE);

    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message, ContextJson)
    SELECT  @RunId, 'S12', 1,
            CONCAT(N'سود کالا به تفکیک واحد: ', COUNT(DISTINCT ISNULL(UnitId,-1)),
                   N' واحد، ', COUNT(*), N' سطر'),
            (SELECT ISNULL(u.UnitId,-1) AS unitId,
                    MAX(ISNULL(cu.UnitName, N'بدون واحد')) AS unitName,
                    COUNT(*) AS items,
                    SUM(CASE WHEN u.Profit < 0 THEN 1 ELSE 0 END) AS lossItems,
                    SUM(u.SalesAmount) AS sales,
                    SUM(u.CostAmount)  AS cost,
                    SUM(u.Profit)      AS profit
             FROM   dbo.CC_ItemMarginUnit u
             LEFT   JOIN dbo.CC_Unit cu ON cu.UnitId = u.UnitId
             WHERE  u.RunId = @RunId
             GROUP  BY ISNULL(u.UnitId,-1)
             FOR JSON PATH)
    FROM    dbo.CC_ItemMarginUnit WHERE RunId = @RunId;
END
GO

PRINT N'جدول CC_ItemMarginUnit و رويه CC_sp_S12u_MarginByUnit ايجاد شدند.';
GO
";
            TryExecuteCostCloseBatch(db, marginByUnit,
                "CC_ItemMarginUnit و CC_sp_S12u_MarginByUnit",
                "اسکریپت 26-margin-by-unit.sql را اجرا کنید (به kalas_sub، TCOD_ANBAR و CC_UnitAnbar نیاز دارد).");

            // --- 27-formula-copy.sql ---
            string formulaCopy = @"
/* ═══════════════════════════════════════════════════════════════════
   CHK-04 — وقتی کالا برای ماهِ جاری هیچ فرمولی ندارد

   ── مسئله ──
   اصلاح خودکارِ موجود (CC_sp_Fix_MissingFormula) فقط وقتی کار می‌کند که
   فرمولی با GHEYMAT برابرِ ماهِ جاری از قبل وجود داشته باشد؛ کارش صرفاً
   نسبت‌دادنِ آن به برگه‌های تولید است. اگر چنین فرمولی نباشد،
   CanAutoFix=0 می‌شود و کاربر هیچ راهی ندارد.

   نمونه‌ی واقعی (تیر ۱۴۰۵): کد ۲۸۱۲ «پنیر پیتزا پامپارو ۱۸۰ گرمی
   شادنوش» یازده فرمول دارد — ماه‌های ۰، ۲، ۳، ۵، ۷ تا ۱۲ — ولی برای
   ماه ۴ هیچ‌کدام.

   ── چرا «نسبت دادنِ فرمولِ ماه دیگر» جواب نمی‌دهد ──
   خودِ شرطِ CHK-04 این است که برگه به فرمولی با GHEYMAT = ماهِ جاری
   اشاره کند. اگر برگه را به فرمولِ ماه ۳ وصل کنیم، کنترل همچنان مغایرت
   نشان می‌دهد و S11 هم نرخِ ماه را روی آن منتشر نمی‌کند. پس فرمول باید
   به ماهِ جاری **کپی** شود، نه فقط اشاره داده شود.

   ── قاعده‌ی صاحب پروژه ──
   «فرمول را از ماه قبل بگیرد؛ اگر ماه قبل نداشت، لیست فرمول‌های آن کالا
   بدون توجه به ماه را بیاورد و کاربر خودش انتخاب کند.»

   پس CC_sp_FormulaOptions همه‌ی فرمول‌های کالا را با رتبه‌ی پیشنهاد
   برمی‌گرداند (ماه قبل اول)، و انتخاب نهایی با کاربر است.

   ── نکته‌ی مهم درباره‌ی GHEYMAT ──
   GHEYMAT فقط شماره‌ی ماه است (۱ تا ۱۲)، بدون سال — فرمول‌ها قالبِ
   ماهانه‌اند و بین سال‌ها دوباره استفاده می‌شوند. روی داده‌ی واقعی،
   فرمولِ «ماه ۳»ِ کد ۲۸۱۲ تاریخ فعال‌سازی ۱۴۰۴/۰۳/۲۰ دارد و برای خرداد
   ۱۴۰۵ هم همان به کار می‌رود. پس «ماه قبل» یعنی GHEYMAT = @Month - 1،
   و برای فروردین یعنی ۱۲ (اسفند).

   ── دستمزد و سربار ──
   IMBIBE_MANF/IMBIBE_SAR عیناً از فرمولِ مبدأ کپی می‌شوند و دست‌کاری
   نمی‌شوند؛ S07B بعداً خودش نرخِ واقعیِ ماه را رویشان می‌نشاند.

   نکته: عمداً هیچ «USE <database>» اینجا نیست.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

/* ───────────────────────────────────────────────────────────────────
   فهرست فرمول‌های یک کالا، برای انتخاب کاربر
   ─────────────────────────────────────────────────────────────────── */
CREATE OR ALTER PROCEDURE dbo.CC_sp_FormulaOptions
    @Code  BIGINT,
    @Month TINYINT
AS
BEGIN
    SET NOCOUNT ON;

    -- ماهِ قبل، با چرخشِ سال: قبلِ فروردین، اسفند است.
    DECLARE @Prev TINYINT = CASE WHEN @Month <= 1 THEN 12 ELSE @Month - 1 END;

    SELECT  hm.FNUMB                                   AS Fnumb,
            CAST(hm.GHEYMAT AS INT)                    AS Mah,
            hm.DATE_ACTIV                              AS DateActiv,
            hm.IMBIBE_MANF                             AS Wage,
            hm.IMBIBE_SAR                              AS Overhead,
            (SELECT COUNT(*) FROM dbo.DTL_MANF d WHERE d.FNUMB = hm.FNUMB) AS LineCount,
            CASE WHEN CAST(hm.GHEYMAT AS INT) = @Prev THEN 1 ELSE 0 END    AS IsPrevMonth,
            -- آیا این فرمول در ماهِ خودش واقعاً استفاده شده؟ فرمولی که
            -- هیچ‌وقت تولیدی نداشته احتمالاً متروک است و نباید اول
            -- پیشنهاد شود.
            CASE WHEN EXISTS (SELECT 1 FROM dbo.INVO_LST pl
                              WHERE pl.TAG = 9 AND TRY_CAST(pl.N_KOL AS INT) = hm.FNUMB)
                 THEN 1 ELSE 0 END                     AS EverUsed
    FROM    dbo.HEAD_MANF hm
    WHERE   TRY_CAST(hm.CODE AS BIGINT) = @Code
      -- فرمولی که از قبل مالِ همین ماه است اینجا بی‌معناست: در آن حالت
      -- اصلاً کپی لازم نیست و CC_sp_Fix_MissingFormula کار می‌کند.
      AND   CAST(hm.GHEYMAT AS INT) <> @Month
    ORDER BY
            -- ۱) ماه قبل، همان چیزی که صاحب پروژه پیش‌فرض خواست
            CASE WHEN CAST(hm.GHEYMAT AS INT) = @Prev THEN 0 ELSE 1 END,
            -- ۲) فرمولی که واقعاً استفاده شده
            CASE WHEN EXISTS (SELECT 1 FROM dbo.INVO_LST pl
                              WHERE pl.TAG = 9 AND TRY_CAST(pl.N_KOL AS INT) = hm.FNUMB)
                 THEN 0 ELSE 1 END,
            -- ۳) تازه‌ترین
            hm.DATE_ACTIV DESC, hm.FNUMB DESC;
END
GO


/* ───────────────────────────────────────────────────────────────────
   کپیِ یک فرمول به ماهِ جاری و نسبت‌دادنش به برگه‌های تولید
   ─────────────────────────────────────────────────────────────────── */
CREATE OR ALTER PROCEDURE dbo.CC_sp_Fix_CopyFormulaToMonth
    @Code         BIGINT,
    @Month        TINYINT,
    @SourceFnumb  INT,
    @DT1          BIGINT,
    @DT2          BIGINT,
    @RunId        INT          = NULL,
    @ExceptionId  BIGINT       = NULL,
    @UserName     NVARCHAR(50) = N'system',
    @WhatIf       BIT          = 1
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    ---- اعتبارسنجی
    IF NOT EXISTS (SELECT 1 FROM dbo.HEAD_MANF
                   WHERE FNUMB = @SourceFnumb AND TRY_CAST(CODE AS BIGINT) = @Code)
    BEGIN
        RAISERROR(N'فرمول انتخاب‌شده متعلق به این کالا نیست.', 16, 1);
        RETURN;
    END

    IF EXISTS (SELECT 1 FROM dbo.HEAD_MANF
               WHERE TRY_CAST(CODE AS BIGINT) = @Code AND CAST(GHEYMAT AS INT) = @Month)
    BEGIN
        RAISERROR(N'این کالا برای این ماه از قبل فرمول دارد؛ از «اصلاح خودکار» استفاده کنید، نه کپی.', 16, 1);
        RETURN;
    END

    ---- برگه‌های تولیدی که باید به فرمول تازه وصل شوند
    IF OBJECT_ID('tempdb..#Rows') IS NOT NULL DROP TABLE #Rows;

    -- کلید تطبیق id است نه (NUMBER, RADIF) — به همان دلیلی که در
    -- CC_sp_Fix_MissingFormula مستند شده: RADIF می‌تواند NULL باشد.
    SELECT  pl.id      AS InvoId,
            h.NUMBER   AS ProdNo,
            h.DATE_N   AS ProdDate,
            pl.N_KOL   AS OldFnumb,
            pl.MEGHK   AS Meghdar
    INTO    #Rows
    FROM    dbo.HEAD_LST h
    JOIN    dbo.INVO_LST pl ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
    WHERE   h.TAG = 9
      AND   h.DATE_N BETWEEN @DT1 AND @DT2
      AND   TRY_CAST(pl.CODE AS BIGINT) = @Code
      AND   NOT EXISTS (SELECT 1 FROM dbo.HEAD_MANF hm
                        WHERE hm.FNUMB = TRY_CAST(pl.N_KOL AS INT)
                          AND CAST(hm.GHEYMAT AS INT) = @Month);

    DECLARE @n INT = (SELECT COUNT(*) FROM #Rows);

    IF @WhatIf = 1
    BEGIN
        SELECT  r.ProdNo   AS شماره_برگه,
                r.ProdDate AS تاریخ,
                @Code      AS کد_کالا,
                r.OldFnumb AS فرمول_فعلی,
                r.Meghdar  AS مقدار
        FROM    #Rows r
        ORDER BY r.ProdNo;

        -- نامِ ستون‌ها عمداً بدون «أ»: کاراکترهای همزه‌دار در identifierهای
        -- SQL وقتی فایل بدون codepage درست خوانده شود خطای نحوی می‌سازند.
        SELECT  @n           AS تعداد_سطر_قابل_اصلاح,
                @SourceFnumb AS فرمول_مبدا,
                (SELECT CAST(GHEYMAT AS INT) FROM dbo.HEAD_MANF WHERE FNUMB = @SourceFnumb)
                             AS ماه_مبدا,
                (SELECT COUNT(*) FROM dbo.DTL_MANF WHERE FNUMB = @SourceFnumb)
                             AS تعداد_ردیف_فرمول,
                N'حالت گزارش — چیزی تغییر نکرد' AS وضعیت;
        RETURN;
    END

    BEGIN TRAN;

    ---- شماره‌ی فرمول تازه.
    -- FNUMB کلید اصلیِ غیرهویتی است و نرم‌افزار قدیمی هم با MAX+1 جلو
    -- می‌رود. UPDLOCK/HOLDLOCK جلوی گرفتنِ شماره‌ی تکراری توسط دو کاربر
    -- هم‌زمان را می‌گیرد.
    DECLARE @NewFnumb INT;
    SELECT  @NewFnumb = ISNULL(MAX(FNUMB), 0) + 1
    FROM    dbo.HEAD_MANF WITH (UPDLOCK, HOLDLOCK);

    -- نامِ ماهِ مقصد. CHOOSE با ايندکس ۱ شروع مي‌شود، پس @Month مستقيماً
    -- مي‌نشيند. اگر مقدارِ بيرون از ۱..۱۲ بيايد NULL برمي‌گردد و TOZIH
    -- خالي مي‌ماند — بهتر از نوشتنِ نامِ ماهِ اشتباه.
    DECLARE @MonthName NVARCHAR(20) = CHOOSE(@Month,
        N'فروردین', N'اردیبهشت', N'خرداد', N'تیر', N'مرداد', N'شهریور',
        N'مهر', N'آبان', N'آذر', N'دی', N'بهمن', N'اسفند');

    ---- سربرگ فرمول
    -- DATE_ACTIV روی اولین روزِ همین دوره می‌نشیند تا فرمول از ابتدای ماه
    -- معتبر باشد؛ اگر تاریخِ مبدأ کپی شود، فرمول «از آینده» یا «از سالِ
    -- قبل» به نظر می‌رسد و گزارش‌های تاریخی را گمراه می‌کند.
    INSERT dbo.HEAD_MANF
        (FNUMB, CODE, DATE_ACTIV, IMBIBE_MANF, IMBIBE_SAR, GHEYMAT,
         NAMES, N_KOL, NUMBER, TNUMBER, SA_HOUR, SA_NHOU, TOZIH, CRT, UID)
    SELECT  @NewFnumb, hm.CODE, @DT1, hm.IMBIBE_MANF, hm.IMBIBE_SAR, @Month,
            hm.NAMES, hm.N_KOL, hm.NUMBER, hm.TNUMBER, hm.SA_HOUR, hm.SA_NHOU,
            -- توضیحات فقط نامِ ماهِ *مقصد*. قبلاً توضیحِ فرمولِ مبدأ به
            -- اضافه‌ی «[کپی از فرمول ۱۲۳ ماه ۴]» نوشته می‌شد؛ روی کالایی
            -- که چند بار کپی می‌شد این رشته هر بار درازتر و ناخواناتر
            -- می‌شد و ماهِ نوشته‌شده هم ماهِ مبدأ بود نه ماهی که فرمول
            -- برایش ساخته شده — یعنی دقیقاً برعکسِ چیزی که خواننده
            -- می‌خواهد بداند.
            @MonthName,
            GETDATE(), NULL
    FROM    dbo.HEAD_MANF hm
    WHERE   hm.FNUMB = @SourceFnumb;

    ---- ردیف‌های فرمول
    INSERT dbo.DTL_MANF
        (FNUMB, CODE, ANBAR, VAHED_K, MEGH, MEGHk, PERT, SMABL, MABLK, TOZIH, CRT, UID)
    SELECT  @NewFnumb, d.CODE, d.ANBAR, d.VAHED_K, d.MEGH, d.MEGHk, d.PERT,
            d.SMABL, d.MABLK, d.TOZIH, GETDATE(), NULL
    FROM    dbo.DTL_MANF d
    WHERE   d.FNUMB = @SourceFnumb;

    ---- وصل کردن برگه‌های تولید به فرمول تازه
    DECLARE @applied INT = 0;

    UPDATE  pl
       SET  pl.N_KOL = @NewFnumb
    FROM    dbo.INVO_LST pl
    JOIN    #Rows r ON r.InvoId = pl.id;

    SET @applied = @@ROWCOUNT;

    ---- بستن استثنا
    UPDATE  e
       SET  e.IsResolved = 1, e.ResolvedBy = @UserName, e.ResolvedAtUtc = SYSUTCDATETIME(),
            e.ResolutionNote = CONCAT(N'فرمول ', @SourceFnumb, N' به ماه ', @Month,
                                      N' کپی شد (فرمول تازه ', @NewFnumb, N') و ',
                                      @applied, N' برگه به آن وصل شد.')
    FROM    dbo.CC_Exception e
    WHERE   e.RuleCode = 'CHK-04'
      AND   e.Code = @Code
      AND   ISNULL(e.RunId, -1) = ISNULL(@RunId, -1)
      AND   (@ExceptionId IS NULL OR e.ExceptionId = @ExceptionId);

    ---- خروج مواد باید بازسازی شود، چون فرمولِ برگه عوض شد
    IF @RunId IS NOT NULL AND @applied > 0
        UPDATE dbo.CC_Run SET FormulasDirty = 1 WHERE RunId = @RunId;

    COMMIT;

    SELECT  @applied  AS تعداد_سطر_اصلاح_شده,
            @NewFnumb AS فرمول_جدید,
            @n        AS تعداد_سطر_نامزد;
END
GO

PRINT N'رويه‌هاي CC_sp_FormulaOptions و CC_sp_Fix_CopyFormulaToMonth ايجاد شدند.';
GO
";
            TryExecuteCostCloseBatch(db, formulaCopy,
                "CC_sp_FormulaOptions و CC_sp_Fix_CopyFormulaToMonth",
                "اسکریپت 27-formula-copy.sql را اجرا کنید (به HEAD_MANF/DTL_MANF و CC_Exception نیاز دارد).");

            // --- 28-financial-statements.sql ---
            string financialStatements = @"
/* ═══════════════════════════════════════════════════════════════════
   صورت‌های مالیِ بهای تمام‌شده

   سه جدول، همه از داده‌ی همین اجرا، به شکلِ استاندارد حسابداری ۱ و یادداشتِ
   «بهای تمام‌شده‌ی درآمدهای عملیاتی» ِ نمونه صورت‌های مالیِ سازمان حسابرسی:
     ۱) بهای تمام‌شده‌ی کالای تولیدشده  (COGM) — بخشِ اولِ یادداشت
     ۲) بهای تمام‌شده‌ی کالای فروش‌رفته   (COGS) — بخشِ دومِ یادداشت
     ۳) صورت سود و زیان (طبقه‌بندی بر اساسِ کارکرد) تا سودِ خالص

   سطرهای «(افزایش) کاهشِ کالای در جریان ساخت»، «هزینه‌های جذب‌نشده» و «ضایعاتِ
   غیرعادی» ِ یادداشتِ استاندارد عمداً نیستند: بستنِ ماه کالای در جریان ساخت را
   جدا نگه نمی‌دارد، همه‌ی دستمزد و سربارِ واقعی را جذب می‌کند (ضریبِ k در
   CC_ConversionCost) و ضایعات را جدا نمی‌شناسد. سطرِ صفرِ همیشگی «صفر» نیست،
   «حساب‌نشده» است؛ پس نشان داده نمی‌شود.

   ── منبع هر رقم ──
   موجودی اول/پایان دوره : کاردکس، «مانده‌مقدار × آخرین نرخ میانگین» —
                           عیناً قاعده‌ی گزارشِ «موجودی به تفکیک انبار»
                           (با تبدیل کالا، برگشتِ روی سطر و انبارگردانی؛
                           بی رزروِ پیش‌فاکتور)، نه جمعِ خامِ MABL_K
                           (S07A فقط AVRAGE را به‌روز می‌کند نه MABL_K).
   خرید دوره             : INVO_LST TAG=1 به انبارهای مواد
   خرید کالای ساخته‌شده   : INVO_LST TAG=1 به انبارهای محصول — بی آن، کالایی
                           که آماده خریده و فروخته شده در موجودی و فروش
                           بود ولی در بها نه (آذر ۱۴۰۵: ۱۲۶ میلیارد)
   سایر خروج‌ها          : گردشی که از انبارهای مواد و محصول (نقش ۱ تا ۳)
                           بیرون می‌رود یا به آن‌ها برمی‌گردد ولی نه خرید است،
                           نه تولید و نه فروش: انتقال به/از انبارهای «سایر» و
                           بی‌نقش، خروج سایر (TAG=11)، برگشت خرید آزاد
                           (TAG=26) و تبدیل کالا از/به بیرونِ این انبارها.
                           بی این سطر، کالای نمونه یا ضایعات در بهای فروش‌رفته
                           می‌نشست (مهر ۱۴۰۵ روی کپی محلی: ۳۳ میلیارد خالص)
   دستمزد و سربار        : CC_ConversionCost.ActualAmount — یعنی رقمِ
                           واقعیِ حسابداری، نه جذب‌شده
   فروش و بهای فروش‌رفته  : CC_ItemMargin (خروجی S12)

   ── تله‌ای که این صورت عمداً پنهانش نمی‌کند ──
   انبارها نقش دارند (CC_UnitAnbar.AnbarRole): ۱=مواد مصرفی تولید،
   ۲=مواد اولیه، ۳=محصول، ۴=سایر. روی داده‌ی واقعی (خرداد ۱۴۰۵) دیده شد
   که ۱٬۰۸۱ میلیارد ریال از انبارِ *محصول* به انبارِ مصرفی برمی‌گردد —
   یعنی نیمه‌ساخته‌ای که دوباره وارد تولید می‌شود.

   اگر آن مبلغ ساده در «مواد مستقیم» بنشیند، دستمزد و سرباری که در
   مرحله‌ی قبل داخلش رفته دوباره شمرده می‌شود و صورت متورم می‌شود. پس
   به‌عنوان یک سطرِ اطلاعیِ جدا گزارش می‌گردد، نه قاطیِ مواد.

   ── خط تطبیق ──
   آخرین سطرِ صورت دوم، COGS محاسبه‌شده از گردشِ انبار را با جمعِ
   CC_ItemMargin.CostAmount می‌سنجد. این دو باید بخوانند؛ اختلافشان
   یعنی جایی از زنجیره‌ی انبار→بها ناسازگار است. عمداً «تطبیق» است نه
   «تصحیح»: عدد را دستکاری نمی‌کنیم، اختلاف را نشان می‌دهیم.

   نکته: عمداً هیچ «USE <database>» اینجا نیست.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

/* ───────── سرفصل‌های هزینه‌های دوره ─────────
   دستمزد و سربار در CC_UnitAcc تعریف می‌شوند چون به «واحد تولیدی»
   می‌چسبند. هزینه‌های فروش و اداری این‌طور نیستند — هزینه‌ی دوره‌اند و
   به کل شرکت تعلق دارند، پس جدول خودشان را دارند.

   الگوی سطح حساب عیناً همان CC_UnitAcc است: معین/تفصیلی خالی یعنی
   «همه‌ی زیرمجموعه‌های سطح بالاتر»، و Ratio برای وقتی است که فقط سهمی
   از یک حساب به این طبقه تعلق دارد. */
IF OBJECT_ID('dbo.CC_ExpenseAcc','U') IS NULL
CREATE TABLE dbo.CC_ExpenseAcc (
    Id          INT           IDENTITY(1,1) PRIMARY KEY,
    ExpenseKind TINYINT       NOT NULL,   -- 1=فروش 2=اداری 3=مالی 4=ساير 5=غيرعملياتي 6=ماليات
    HesKol      INT           NOT NULL,
    HesMoin     INT           NULL,       -- خالی = همه معین‌های این کل
    HesTafsili  INT           NULL,       -- خالی = همه تفصیلی‌های همان معین
    Ratio       DECIMAL(9,6)  NOT NULL DEFAULT 1,
    IsActive    BIT           NOT NULL DEFAULT 1,
    Note        NVARCHAR(200) NULL,
    CONSTRAINT UQ_CC_ExpenseAcc UNIQUE (ExpenseKind, HesKol, HesMoin, HesTafsili)
);
GO

CREATE OR ALTER PROCEDURE dbo.CC_sp_FinancialStatements
    @RunId INT
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @Month TINYINT, @DT1 BIGINT, @DT2 BIGINT, @Year SMALLINT;
    SELECT  @Month = PeriodMonth, @DT1 = DateFrom, @DT2 = DateTo, @Year = FiscalYear
    FROM    dbo.CC_Run WHERE RunId = @RunId;

    IF @DT1 IS NULL
    BEGIN
        RAISERROR(N'اجرا پیدا نشد.', 16, 1);
        RETURN;
    END

    ---- ارزش موجودی هر (انبار،کالا) در یک تاریخ ─────────────────────
    -- دو بار لازم است (ابتدا و پایان دوره)، پس یک جدول موقت با ستون
    -- Cut نگه می‌داریم به‌جای دو بلوک تکراری.
    --
    -- ⚠️ اصلاح (آذر ۱۴۰۵، اختلافِ ۳۴۶ میلیاردی با سود و زیان): نسخه‌ی قبلی
    -- موجودی را با فهرستِ برگه‌های خودش می‌ساخت و «تبدیل کالا» (TAG=30، هر
    -- دو سر)، برگشت‌های روی سطر (MEGH_MAR، از جمله TAG=22) و انبارگردانی را
    -- نمی‌شناخت؛ موجودیِ محصولِ پایانِ آذر ۵۳۷ میلیارد درآمد در حالی که
    -- «موجودی به تفکیک انبار» ۴۰۳ میلیارد نشان می‌داد. حالا مقدار و نرخ عیناً
    -- همان قاعده‌ی گزارشِ «موجودی به تفکیک انبار» است (InventoryService.
    -- StockFixSql در سفیر، هم‌عدد با mogudi_tafkik)، با یک تفاوتِ عمدی:
    -- رزروِ پیش‌فاکتور (TAG=20) کم نمی‌شود، چون رزرو گردشِ کالا نیست و
    -- ارزشِ موجودیِ دفتری را عوض نمی‌کند.
    IF OBJECT_ID('tempdb..#Inv') IS NOT NULL DROP TABLE #Inv;
    CREATE TABLE #Inv (Cut BIGINT, Anbar INT, Code NVARCHAR(50), Qty FLOAT, Rate FLOAT);

    IF OBJECT_ID('tempdb..#Anb') IS NOT NULL DROP TABLE #Anb;
    SELECT DISTINCT Anbar INTO #Anb FROM dbo.CC_UnitAnbar;

    DECLARE @Open BIGINT = @DT1 - 1;   -- تاریخ‌ها عدد YYYYMMDD اند؛ روزِ صفر
                                       -- وجود ندارد پس این همیشه بین دو ماه می‌افتد
    DECLARE @cut BIGINT, @i INT = 0;

    WHILE @i < 2
    BEGIN
        SET @cut = CASE WHEN @i = 0 THEN @Open ELSE @DT2 END;

        ;WITH Mv AS (
            -- موجودی اول سال
            SELECT RTRIM(f.CODE) AS Code, CAST(f.ANBAR AS INT) AS Anbar, f.MOGODI_A AS Q
            FROM   dbo.STUF_FSK f
            WHERE  f.ANBAR IN (SELECT Anbar FROM #Anb)
            UNION ALL
            -- سمتِ انبارِ خودِ سطر: ورود، خروج، برگشتِ روی سطر و سمتِ خروجِ تبدیل
            SELECT RTRIM(il.CODE), CAST(il.ANBAR AS INT),
                   CASE WHEN il.TAG IN (1, 7, 9, 24, 32, 33)      THEN il.MEGHk - ISNULL(il.MEGH_MAR, 0)
                        WHEN il.TAG = 22                          THEN ISNULL(il.MEGH_MAR, 0)
                        WHEN il.TAG IN (2, 5, 8, 10, 11, 26)      THEN ISNULL(il.MEGH_MAR, 0) - il.MEGHk
                        ELSE -il.MEGHk END                        -- TAG=30: سمتِ خروجِ تبدیل
            FROM   dbo.INVO_LST il JOIN dbo.HEAD_LST h ON h.NUMBER = il.NUMBER AND h.TAG = il.TAG
            WHERE  h.DATE_N <= @cut
              AND  il.TAG IN (1, 7, 9, 24, 22, 2, 5, 8, 10, 11, 26, 30, 32, 33)
              AND  il.ANBAR IN (SELECT Anbar FROM #Anb)
            UNION ALL
            -- انتقال: سمتِ انبارِ مقصد
            SELECT RTRIM(il.CODE), CAST(il.ANBARF AS INT), il.MEGHk - ISNULL(il.MEGH_MAR, 0)
            FROM   dbo.INVO_LST il JOIN dbo.HEAD_LST h ON h.NUMBER = il.NUMBER AND h.TAG = il.TAG
            WHERE  il.TAG = 5 AND h.DATE_N <= @cut
              AND  il.ANBARF IN (SELECT Anbar FROM #Anb)
            UNION ALL
            -- تبدیل کالا: سمتِ ورود، کالای مقصد (N_RASID) در انبارِ مقصد
            SELECT RTRIM(il.N_RASID), CAST(il.ANBARF AS INT), il.MEGH_MAR
            FROM   dbo.INVO_LST il JOIN dbo.HEAD_LST h ON h.NUMBER = il.NUMBER AND h.TAG = il.TAG
            WHERE  il.TAG = 30 AND il.N_RASID IS NOT NULL AND il.MEGH_MAR > 0
              AND  h.DATE_N <= @cut
              AND  il.ANBARF IN (SELECT Anbar FROM #Anb)
            UNION ALL
            -- انبارگردانیِ سنددار
            SELECT RTRIM(l.CODE), CAST(g.GRD_ANBAR AS INT), l.NUM3 - l.MOG
            FROM   dbo.ANBGRD_LST l JOIN dbo.ANBGRD_HEAD g ON g.GRD_NUM = l.GRD_NUM
            WHERE  g.GRD_DATE <= @cut AND g.N_S IS NOT NULL
              AND  g.GRD_ANBAR IN (SELECT Anbar FROM #Anb)
        ),
        Q AS (
            -- جمعِ decimal: جمعِ float ِ مقدارهای بزرگ گرد کردن را جابه‌جا می‌کرد
            SELECT Code, Anbar, SUM(CAST(Q AS DECIMAL(38, 10))) AS Qty
            FROM   Mv
            WHERE  Code IS NOT NULL AND Anbar IS NOT NULL
            GROUP BY Code, Anbar
        ),
        Src AS (
            -- آخرین نرخ میانگین: سمتِ انبارِ سطر AVRAGE، سمتِ انبارِ مقصد AVRAGE2
            -- (در تبدیل کالا مالِ کالای مقصد)، عیناً مثلِ «موجودی به تفکیک انبار»
            SELECT RTRIM(il.CODE) AS Code, CAST(il.ANBAR AS INT) AS Anbar, il.AVRAGE AS Av, h.DATE_N, il.NUMBER
            FROM   dbo.INVO_LST il JOIN dbo.HEAD_LST h ON h.NUMBER = il.NUMBER AND h.TAG = il.TAG
            WHERE  h.DATE_N <= @cut AND il.TAG NOT IN (20, 23)
              AND  il.ANBAR IN (SELECT Anbar FROM #Anb)
            UNION
            SELECT RTRIM(CASE WHEN il.TAG = 30 THEN il.N_RASID ELSE il.CODE END), CAST(il.ANBARF AS INT),
                   il.AVRAGE2, h.DATE_N, il.NUMBER
            FROM   dbo.INVO_LST il JOIN dbo.HEAD_LST h ON h.NUMBER = il.NUMBER AND h.TAG = il.TAG
            WHERE  h.DATE_N <= @cut AND il.TAG NOT IN (20, 23) AND il.ANBARF IS NOT NULL
              AND  (il.TAG <> 30 OR il.N_RASID IS NOT NULL)
              AND  il.ANBARF IN (SELECT Anbar FROM #Anb)
        ),
        R AS (
            -- هم‌تاریخ و هم‌شماره: میانگینِ کوچک‌تر، مثلِ همان گزارش
            SELECT Code, Anbar, Av,
                   ROW_NUMBER() OVER (PARTITION BY Code, Anbar ORDER BY DATE_N DESC, NUMBER DESC, Av) AS rn
            FROM   Src
        )
        INSERT #Inv (Cut, Anbar, Code, Qty, Rate)
        SELECT @cut, q.Anbar, q.Code, CAST(q.Qty AS FLOAT),
               COALESCE(r.Av, f.FI_A, 0)
        FROM   Q q
        LEFT   JOIN R r ON r.Code = q.Code AND r.Anbar = q.Anbar AND r.rn = 1
        LEFT   JOIN dbo.STUF_FSK f ON f.ANBAR = q.Anbar AND RTRIM(f.CODE) = q.Code
        WHERE  ABS(q.Qty) > 0.0001
        OPTION (RECOMPILE);

        SET @i += 1;
    END

    ---- ارزش موجودی به تفکیک نقش انبار ─────────────────────────────
    IF OBJECT_ID('tempdb..#ByRole') IS NOT NULL DROP TABLE #ByRole;

    SELECT  i.Cut, ua.AnbarRole AS Role,
            SUM(i.Qty * ISNULL(i.Rate, 0)) AS Val
    INTO    #ByRole
    FROM    #Inv i
    JOIN    (SELECT Anbar, MIN(AnbarRole) AS AnbarRole
             FROM dbo.CC_UnitAnbar GROUP BY Anbar) ua ON ua.Anbar = i.Anbar
    GROUP BY i.Cut, ua.AnbarRole;

    DECLARE @MatOpen  FLOAT = ISNULL((SELECT SUM(Val) FROM #ByRole WHERE Cut=@Open AND Role IN (1,2)), 0),
            @MatClose FLOAT = ISNULL((SELECT SUM(Val) FROM #ByRole WHERE Cut=@DT2  AND Role IN (1,2)), 0),
            @FgOpen   FLOAT = ISNULL((SELECT SUM(Val) FROM #ByRole WHERE Cut=@Open AND Role = 3),     0),
            @FgClose  FLOAT = ISNULL((SELECT SUM(Val) FROM #ByRole WHERE Cut=@DT2  AND Role = 3),     0);

    ---- خرید دوره: رسید خرید به انبارهای مواد
    DECLARE @Purchase FLOAT = ISNULL((
        SELECT SUM(il.MABL_K)
        FROM   dbo.INVO_LST il
        JOIN   dbo.HEAD_LST h ON h.NUMBER=il.NUMBER AND h.TAG=il.TAG
        JOIN   (SELECT Anbar, MIN(AnbarRole) AS AnbarRole
                FROM dbo.CC_UnitAnbar GROUP BY Anbar) ua ON ua.Anbar = il.ANBAR
        WHERE  il.TAG = 1 AND ua.AnbarRole IN (1,2)
          AND  h.DATE_N BETWEEN @DT1 AND @DT2), 0);

    ---- خرید کالای ساخته‌شده/بازرگانی: رسید خرید مستقیم به انبارهای محصول.
    -- در «بهای کالای تولیدشده» نیست (تولید نشده) ولی در موجودیِ محصول و فروش
    -- هست؛ پس در یادداشتِ کالای فروش‌رفته کنارِ بهای تولید می‌آید.
    DECLARE @PurchaseFg FLOAT = ISNULL((
        SELECT SUM(il.MABL_K)
        FROM   dbo.INVO_LST il
        JOIN   dbo.HEAD_LST h ON h.NUMBER=il.NUMBER AND h.TAG=il.TAG
        JOIN   (SELECT Anbar, MIN(AnbarRole) AS AnbarRole
                FROM dbo.CC_UnitAnbar GROUP BY Anbar) ua ON ua.Anbar = il.ANBAR
        WHERE  il.TAG = 1 AND ua.AnbarRole = 3
          AND  h.DATE_N BETWEEN @DT1 AND @DT2), 0);

    ---- نیمه‌ساخته‌ی بازگشتی: انتقال از انبار محصول به انبار مصرفی.
    -- سطر اطلاعی است، نه جزئی از مواد — دلیلش بالای همین فایل.
    DECLARE @Recirc FLOAT = ISNULL((
        SELECT SUM(il.MABL_K)
        FROM   dbo.INVO_LST il
        JOIN   dbo.HEAD_LST h ON h.NUMBER=il.NUMBER AND h.TAG=il.TAG
        JOIN   (SELECT Anbar, MIN(AnbarRole) AS AnbarRole FROM dbo.CC_UnitAnbar GROUP BY Anbar) us
               ON us.Anbar = il.ANBAR
        JOIN   (SELECT Anbar, MIN(AnbarRole) AS AnbarRole FROM dbo.CC_UnitAnbar GROUP BY Anbar) ud
               ON ud.Anbar = CAST(il.ANBARF AS INT)
        WHERE  il.TAG = 5 AND us.AnbarRole = 3 AND ud.AnbarRole = 1
          AND  h.DATE_N BETWEEN @DT1 AND @DT2), 0);

    ---- سایر خروج‌ها: گردشِ مرزِ انبارهای مواد و محصول، جز خرید و تولید و فروش.
    -- مثبت = بیرون رفته (از موجودی کم شده ولی بهای فروش‌رفته نیست)
    DECLARE @OtherOut FLOAT = ISNULL((
        SELECT SUM(CASE WHEN s.InGrp = 1 AND d.InGrp = 0 THEN  ISNULL(il.MABL_K, 0)
                        WHEN s.InGrp = 0 AND d.InGrp = 1 THEN -ISNULL(il.MABL_K, 0)
                        ELSE 0 END)
        FROM   dbo.INVO_LST il
        JOIN   dbo.HEAD_LST h ON h.NUMBER=il.NUMBER AND h.TAG=il.TAG
        CROSS  APPLY (SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.CC_UnitAnbar ua
                                               WHERE ua.Anbar = il.ANBAR AND ua.AnbarRole IN (1,2,3))
                                  THEN 1 ELSE 0 END AS InGrp) s
        CROSS  APPLY (SELECT CASE WHEN il.TAG IN (5, 30) AND EXISTS (SELECT 1 FROM dbo.CC_UnitAnbar ua
                                               WHERE ua.Anbar = CAST(il.ANBARF AS INT) AND ua.AnbarRole IN (1,2,3))
                                  THEN 1 ELSE 0 END AS InGrp) d
        WHERE  il.TAG IN (5, 11, 26, 30)
          AND  h.DATE_N BETWEEN @DT1 AND @DT2), 0);

    ---- دستمزد و سربارِ واقعی
    DECLARE @Wage FLOAT = ISNULL((SELECT SUM(ActualAmount) FROM dbo.CC_ConversionCost
                                  WHERE RunId=@RunId AND CostKind=1), 0),
            @Oh   FLOAT = ISNULL((SELECT SUM(ActualAmount) FROM dbo.CC_ConversionCost
                                  WHERE RunId=@RunId AND CostKind=2), 0);

    DECLARE @MatAvail FLOAT = @MatOpen + @Purchase,
            @MatUsed  FLOAT = @MatOpen + @Purchase - @MatClose;
    DECLARE @MfgCost  FLOAT = @MatUsed + @Wage + @Oh;
    DECLARE @COGM     FLOAT = @MfgCost;          -- WIP جدا نگه‌داری نمی‌شود
    DECLARE @COGS     FLOAT = @FgOpen + @COGM + @PurchaseFg - @OtherOut - @FgClose;

    ---- ارقام سود و زیان از S12
    DECLARE @Sales FLOAT = ISNULL((SELECT SUM(SalesAmount) FROM dbo.CC_ItemMargin WHERE RunId=@RunId), 0),
            @S12Cost FLOAT = ISNULL((SELECT SUM(CostAmount) FROM dbo.CC_ItemMargin WHERE RunId=@RunId), 0);

    ---- تطبیقِ فروش با دفاتر
    -- فروشِ S12 از کاردکسِ فاکتورها و برگشت‌هاست. دفاتر (کل‌های فروش، برگشت از فروش و تخفیفاتِ
    -- «مشخصات سیستم»: SAZMAN.FROSH/MFROSH/TFROSH) چیزهایی هم دارند که در کاردکس نیست — مثلاً
    -- تخفیفی که با سندِ دستی خورده (مهر ۱۴۰۵: ۱٫۴ میلیارد روی کپیِ محلی). مثلِ تطبیقِ بهای
    -- فروش‌رفته، عدد دستکاری نمی‌شود؛ اختلاف فقط نشان داده می‌شود.
    DECLARE @KFrosh INT, @KMFrosh INT, @KTFrosh INT;
    SELECT TOP 1 @KFrosh = CAST(FROSH AS INT), @KMFrosh = CAST(MFROSH AS INT), @KTFrosh = CAST(TFROSH AS INT)
    FROM   dbo.SAZMAN;
    DECLARE @LedgerSales FLOAT = ISNULL((
        SELECT SUM(d.BES) - SUM(d.BED)
        FROM   dbo.DEED_DTL d
        JOIN   dbo.DEED_HED hd ON hd.N_S = d.N_S
        WHERE  hd.DATE_S BETWEEN @DT1 AND @DT2
          AND  d.HES_K IN (@KFrosh, @KMFrosh, @KTFrosh)), 0);

    /* ═══ ۱) بهای تمام‌شده‌ی کالای تولیدشده (بخشِ اولِ یادداشتِ بهای تمام‌شده) ═══
       شماره‌ی ردیف‌ها ثابت‌اند و FinancialConsolidator و FinCharts به آن‌ها تکیه دارند. */
    SELECT * FROM (VALUES
        (10, N'موجودی مواد اول دوره',                @MatOpen,  0),
        (20, N'خرید مواد طی دوره',                   @Purchase, 0),
        (30, N'مواد آماده مصرف',                     @MatAvail, 1),
        (40, N'کسر: موجودی مواد پایان دوره',         -@MatClose, 0),
        (50, N'مواد مستقیم مصرفی',                   @MatUsed,  1),
        (60, N'دستمزد مستقیم تولید',                 @Wage,     0),
        (70, N'سربار تولید',                         @Oh,       0),
        (75, N'جمع هزینه‌های تولید',                 @MfgCost,  1),
        (80, N'بهای تمام‌شده کالای تولیدشده',         @COGM,     2),
        (90, N'ــ اطلاعی: نیمه‌ساخته بازگشتی به تولید', @Recirc, 3)
    ) v(ردیف, شرح, مبلغ, نوع)
    ORDER BY ردیف;

    /* ═══ ۲) بهای تمام‌شده‌ی کالای فروش‌رفته (بخشِ دومِ یادداشت) ═══
       شکلِ یادداشتِ استاندارد: کالای تولیدشده ± تغییرِ موجودیِ کالای ساخته‌شده. دو موجودی
       سطرِ اطلاعی‌اند (همان تغییر را می‌سازند و جزوِ جمع نیستند). */
    SELECT * FROM (VALUES
        (10, N'بهای تمام‌شده کالای تولیدشده',          @COGM,    0),
        (15, N'خرید کالای ساخته‌شده و بازرگانی',       @PurchaseFg, 0),
        (20, N'(افزایش) کاهش موجودی کالای ساخته‌شده',  @FgOpen - @FgClose, 0),
        (25, N'کسر: سایر خروج‌ها (انتقال به سایر انبارها، خروج سایر، تبدیل)', -@OtherOut, 0),
        (30, N'بهای تمام‌شده کالای فروش‌رفته',          @COGS,    2),
        (40, N'ــ موجودی کالای ساخته‌شده اول دوره',     @FgOpen,  3),
        (50, N'ــ موجودی کالای ساخته‌شده پایان دوره',   @FgClose, 3),
        (60, N'ــ تطبیق: بهای فروش‌رفته طبق سود و زیان', @S12Cost, 3),
        (70, N'ــ اختلاف',                              @COGS - @S12Cost, 3)
    ) v(ردیف, شرح, مبلغ, نوع)
    ORDER BY ردیف;

    /* ═══ ۳) صورت سود و زیان (استاندارد حسابداری ۱، طبقه‌بندی بر اساسِ کارکرد) ═══
       هزینه‌های مالی بعد از سودِ عملیاتی‌اند، نه داخلِ هزینه‌های دوره؛ اقلامِ غیرعملیاتی
       (طبقه‌ی ۵) و مالیات (طبقه‌ی ۶) فقط اگر در «سرفصل‌های هزینه» تعریف شده باشند عدد دارند.
       هزینه‌های دوره از CC_ExpenseAcc می‌آیند. مانده‌ی هر سرفصل عیناً
       مثل CC_UnitAcc حساب می‌شود: بدهکار منهای بستانکار در بازه‌ی همین
       اجرا، ضربدر Ratio. سرفصلی که تعریف نشده باشد صفر می‌ماند و سطرش
       هم نمایش داده می‌شود تا معلوم باشد جایش خالی است، نه اینکه بی‌صدا
       از صورت حذف شود. */
    IF OBJECT_ID('tempdb..#Exp') IS NOT NULL DROP TABLE #Exp;

    SELECT  m.ExpenseKind AS Kind,
            ISNULL(SUM(t.Amount * m.Ratio), 0) AS Amount
    INTO    #Exp
    FROM    dbo.CC_ExpenseAcc m
    CROSS   APPLY (
                SELECT SUM(d.BED) - SUM(d.BES) AS Amount
                FROM   dbo.DEED_DTL d
                JOIN   dbo.DEED_HED hd ON hd.N_S = d.N_S
                WHERE  hd.DATE_S BETWEEN @DT1 AND @DT2
                  AND  d.HES_K = m.HesKol
                  AND  (m.HesMoin    IS NULL OR d.HES_M = m.HesMoin)
                  AND  (m.HesTafsili IS NULL OR d.HES_T = m.HesTafsili)
            ) t
    WHERE   m.IsActive = 1
    GROUP BY m.ExpenseKind;

    DECLARE @ExpSell  FLOAT = ISNULL((SELECT Amount FROM #Exp WHERE Kind=1), 0),
            @ExpAdmin FLOAT = ISNULL((SELECT Amount FROM #Exp WHERE Kind=2), 0),
            @ExpFin   FLOAT = ISNULL((SELECT Amount FROM #Exp WHERE Kind=3), 0),
            @ExpOther FLOAT = ISNULL((SELECT Amount FROM #Exp WHERE Kind=4), 0),
            @NonOp    FLOAT = ISNULL((SELECT Amount FROM #Exp WHERE Kind=5), 0),   -- بدهکار − بستانکار: درآمد منفی است
            @Tax      FLOAT = ISNULL((SELECT Amount FROM #Exp WHERE Kind=6), 0);

    DECLARE @Gross     FLOAT = @Sales - @S12Cost;
    DECLARE @Operating FLOAT = @Gross - @ExpSell - @ExpAdmin - @ExpOther;
    DECLARE @PreTax    FLOAT = @Operating - @ExpFin - @NonOp;
    DECLARE @Net       FLOAT = @PreTax - @Tax;

    SELECT * FROM (VALUES
        (10,  N'درآمدهای عملیاتی',                       @Sales,     0),
        (20,  N'بهای تمام‌شده درآمدهای عملیاتی',          -@S12Cost,  0),
        (30,  N'سود (زیان) ناخالص',                      @Gross,     1),
        (40,  N'هزینه‌های فروش',                          -@ExpSell,  0),
        (50,  N'هزینه‌های اداری و عمومی',                 -@ExpAdmin, 0),
        (60,  N'سایر هزینه‌های عملیاتی',                  -@ExpOther, 0),
        (70,  N'سود (زیان) عملیاتی',                     @Operating, 1),
        (80,  N'هزینه‌های مالی',                          -@ExpFin,   0),
        (90,  N'سایر درآمدها و هزینه‌های غیرعملیاتی',     -@NonOp,    0),
        (100, N'سود (زیان) قبل از مالیات',               @PreTax,    1),
        (110, N'هزینه مالیات بر درآمد',                   -@Tax,      0),
        (120, N'سود (زیان) خالص',                        @Net,       2),
        (200, N'ــ درصد سود ناخالص',
              CASE WHEN @Sales <> 0 THEN ROUND(@Gross / @Sales * 100, 1) END, 3),
        (210, N'ــ درصد سود عملیاتی',
              CASE WHEN @Sales <> 0 THEN ROUND(@Operating / @Sales * 100, 1) END, 3),
        (220, N'ــ درصد سود خالص',
              CASE WHEN @Sales <> 0 THEN ROUND(@Net / @Sales * 100, 1) END, 3),
        (230, N'ــ تطبیق: فروش خالص طبق دفاتر',          @LedgerSales, 3),
        (240, N'ــ اختلاف فروش با دفاتر',                 @Sales - @LedgerSales, 3)
    ) v(ردیف, شرح, مبلغ, نوع)
    ORDER BY ردیف;

    /* ═══ ۴) تفکیک سرفصل‌های هزینه — تا معلوم باشد هر رقم از کجا آمده ═══ */
    SELECT  CASE m.ExpenseKind WHEN 1 THEN N'فروش' WHEN 2 THEN N'اداری'
                               WHEN 3 THEN N'مالی' WHEN 5 THEN N'غیرعملیاتی'
                               WHEN 6 THEN N'مالیات' ELSE N'ساير' END AS طبقه,
            m.HesKol      AS کل,
            m.HesMoin     AS معین,
            m.HesTafsili  AS تفصیلی,
            m.Ratio       AS ضریب,
            ISNULL(t.Amount, 0)            AS مانده_حساب,
            ISNULL(t.Amount, 0) * m.Ratio  AS سهم_این_طبقه,
            m.Note        AS یادداشت
    FROM    dbo.CC_ExpenseAcc m
    CROSS   APPLY (
                SELECT SUM(d.BED) - SUM(d.BES) AS Amount
                FROM   dbo.DEED_DTL d
                JOIN   dbo.DEED_HED hd ON hd.N_S = d.N_S
                WHERE  hd.DATE_S BETWEEN @DT1 AND @DT2
                  AND  d.HES_K = m.HesKol
                  AND  (m.HesMoin    IS NULL OR d.HES_M = m.HesMoin)
                  AND  (m.HesTafsili IS NULL OR d.HES_T = m.HesTafsili)
            ) t
    WHERE   m.IsActive = 1
    ORDER BY m.ExpenseKind, m.HesKol, m.HesMoin, m.HesTafsili;
END
GO

PRINT N'رويه CC_sp_FinancialStatements ايجاد شد.';
GO
";
            TryExecuteCostCloseBatch(db, financialStatements,
                "CC_ExpenseAcc و CC_sp_FinancialStatements",
                "اسکریپت 28-financial-statements.sql را اجرا کنید (به CC_ItemMargin, CC_ConversionCost و CC_UnitAnbar نیاز دارد).");

            // --- 29-margin-by-produnit.sql ---
            string marginByProdUnit = @"
/* ═══════════════════════════════════════════════════════════════════
   سود و زیان کالا به تفکیک «واحدِ تولیدکننده»

   ── چرا این جدا از CC_ItemMarginUnit است ──
   جدول CC_ItemMarginUnit کالا را به انبارِ *فروش* نسبت می‌دهد
   (KALAS.ANBARCODE). این برای سؤال «هر واحد چقدر فروخت» درست است،
   ولی جواب سؤال «هر واحد چه چیزی تولید کرد و آن تولید چقدر سود داد»
   نیست — کالایی که در یزدسپار تولید و از انبار یزد فروخته می‌شود،
   آنجا کامل به یزد نسبت داده می‌شود.

   روی اجرای ۸ (خرداد ۱۴۰۵) این تفاوت واقعی است:

       تولید واحد ۱ → فروش از انبار واحد ۱ : ۳۸ کالا
       تولید واحد ۱ → فروش از انبار واحد ۲ : ۱۶ کالا، ۳۶٫۶ میلیارد
       تولید واحد ۲ → فروش از انبار واحد ۲ : ۳۲ کالا
       بدون تولید در این ماه               : ۳۳ کالا، ۹۸٫۷ میلیارد

   آن سطر دوم همان چیزی است که در گزارشِ انبارِ فروش زیر نام یزد
   می‌نشیند در حالی که یزد تولیدش نکرده.

   ── واحدِ تولید از کجا می‌آید ──
   از انبارِ خودِ رسید تولید: HEAD_LST.TAG = 9 و INVO_LST.TAG = 9،
   ستون INVO_LST.ANBAR، که با همان CC_UnitAnbar به واحد نگاشت می‌شود.
   عیناً همان تعریفی که S09/S11 و موتور پیشنهاد تعادل از تولید دارند،
   تا این گزارش با بقیه‌ی زنجیره یک زبان داشته باشد.

   ── کالایی که در دو واحد تولید شده ──
   خرداد ۱۴۰۵: ۱۰۰ کالا از ۱۰۱ کالا فقط در یک واحد تولید شده‌اند و
   یکی در هر دو. آن یکی حذف یا به یک واحد چسبانده نمی‌شود — سود و
   فروشش به نسبتِ *مقدار تولید* بین دو واحد تقسیم می‌شود. هر انتخاب
   دیگری یا کالا را دوبار می‌شمرد یا یک واحد را بی‌دلیل بدهکار می‌کرد.

   ── ماهِ تولید مهم نیست، واحدِ تولید مهم است ──
   کالایی که تیر در یزد تولید و مرداد فروخته شده، تولیدِ یزد است. پس
   جست‌وجوی رسید تولید محدود به همین ماه نیست: اگر همین دوره تولید
   داشته باشد همان ملاک است، وگرنه کل سابقه تا پایان دوره نگاه می‌شود.
   ترتیبش برعکس نیست چون کالایی که تولیدش امسال از یک واحد به واحد دیگر
   منتقل شده باید به واحد فعلی برود، نه واحد قدیمی.

   ── کالایی که هرگز تولید نشده ──
   کالای بازرگانی با ProdUnitId = NULL ثبت می‌شود، نه اینکه کنار گذاشته
   شود. دلیلش همان دلیلِ «بدون واحد» در CC_ItemMarginUnit است: جمعِ
   تفکیکی باید مو‌به‌مو با CC_ItemMargin بخواند، وگرنه گزارش بی‌صدا
   بخشی از فروش را گم می‌کند.

   ── مبلغ‌ها از کجا می‌آیند ──
   از خودِ CC_ItemMargin، نه محاسبه‌ی دوباره از KALAS. یعنی «فروشِ کل
   این کالا» بین واحدهای تولیدکننده‌اش تقسیم می‌شود. اگر اینجا هم مثل
   CC_ItemMarginUnit از انبار فروش شروع می‌کردیم، دو دیمنشن قاطی
   می‌شدند و هیچ‌کدام از دو سؤال جواب درست نمی‌گرفت.

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر نصب
   فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

IF OBJECT_ID('dbo.CC_ItemMarginProdUnit','U') IS NULL
CREATE TABLE dbo.CC_ItemMarginProdUnit (
    RunId        INT    NOT NULL,
    UnitId       INT    NULL,          -- NULL = این ماه تولیدی نداشته
    Code         BIGINT NOT NULL,
    ProdQty      FLOAT  NULL,          -- مقدار تولیدِ همین واحد از این کالا
    ProdShare    FLOAT  NULL,          -- سهم همین واحد از کل تولید (۰ تا ۱)
    QtySold      FLOAT  NULL,
    WeightKg     FLOAT  NULL,
    SalesAmount  FLOAT  NULL,
    CostAmount   FLOAT  NULL,
    UnitCost     FLOAT  NULL,
    UnitPrice    FLOAT  NULL,
    GrossSales   FLOAT  NULL,
    Discount     FLOAT  NULL,
    ReturnAmount FLOAT  NULL,
    ReturnQty    FLOAT  NULL,
    Profit AS (ISNULL(SalesAmount,0) - ISNULL(CostAmount,0)) PERSISTED
);
GO

-- کلید یکتا و نه PRIMARY KEY، دقیقاً به همان دلیلِ CC_ItemMarginUnit:
-- UnitId عمداً NULL می‌پذیرد و SQL Server ستون NULLable را در
-- PRIMARY KEY نمی‌پذیرد.
IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = 'UX_CC_ItemMarginProdUnit'
                 AND object_id = OBJECT_ID('dbo.CC_ItemMarginProdUnit'))
    CREATE UNIQUE INDEX UX_CC_ItemMarginProdUnit
        ON dbo.CC_ItemMarginProdUnit (RunId, Code, UnitId);
GO


CREATE OR ALTER PROCEDURE dbo.CC_sp_S12p_MarginByProdUnit
    @RunId INT,
    @Month TINYINT,
    @DT1   BIGINT,
    @DT2   BIGINT
AS
BEGIN
    SET NOCOUNT ON;

    DELETE dbo.CC_ItemMarginProdUnit WHERE RunId = @RunId;

    /* نگاشت انبار → واحد. یک انبار نباید به دو واحد بخورد؛ اگر خورد،
       کوچک‌ترین UnitId برداشته می‌شود تا سطر دوباره‌شماری نشود. */
    ;WITH AnbarUnit AS (
        SELECT Anbar, MIN(UnitId) AS UnitId
        FROM   dbo.CC_UnitAnbar
        GROUP BY Anbar
    ),
    /* ─── رسیدهای تولید تا پایان همین دوره ───
       ⚠ عمداً محدود به همین ماه نیست. سؤال «کدام واحد این کالا را
       می‌سازد» با «کدام واحد این ماه ساخت» یکی نیست: کالایی که تیر در
       یزد تولید و مرداد فروخته شده، باز هم تولیدِ یزد است. وقتی این
       فیلتر روی ماه بود، چنین کالایی زیر «بدون تولید» می‌افتاد —
       روی اجرای ۱۰، ۹ کالا به ارزش ۶٫۴ میلیارد. */
    Hist AS (
        SELECT  TRY_CAST(pl.CODE AS BIGINT) AS Code,
                au.UnitId                   AS UnitId,
                pl.MEGHK                    AS Qty,
                -- لایه ۰ = تولیدِ همین دوره، ۱ = تولیدِ قبل از آن
                CASE WHEN h.DATE_N BETWEEN @DT1 AND @DT2 THEN 0 ELSE 1 END AS Tier
        FROM    dbo.HEAD_LST h
        JOIN    dbo.INVO_LST pl ON pl.NUMBER = h.NUMBER AND pl.TAG = 9
        LEFT    JOIN AnbarUnit au ON au.Anbar = pl.ANBAR
        WHERE   h.TAG = 9
          AND   h.DATE_N <= @DT2
          AND   TRY_CAST(pl.CODE AS BIGINT) IS NOT NULL
    ),
    /* تولیدِ همین دوره اگر باشد ملاک است، وگرنه کل سابقه تا پایان دوره.
       عکسش — همیشه کل سابقه — کالایی را که تولیدش امسال از یک واحد به
       واحد دیگر منتقل شده به واحد قدیمی می‌چسباند. */
    Tier AS (
        SELECT Code, MIN(Tier) AS Tier FROM Hist GROUP BY Code
    ),
    /* مقدار منفی (اصلاحیه) با هم جمع می‌شود ولی سطرِ خالص صفر یا منفی
       کنار می‌رود: سهم منفی از تولید، سود را وارونه پخش می‌کرد. */
    Prod AS (
        SELECT  h.Code, h.UnitId, SUM(h.Qty) AS ProdQty
        FROM    Hist h
        JOIN    Tier t ON t.Code = h.Code AND t.Tier = h.Tier
        GROUP BY h.Code, h.UnitId
        HAVING  SUM(h.Qty) > 0
    ),
    Share AS (
        SELECT  p.Code,
                p.UnitId,
                p.ProdQty,
                p.ProdQty / SUM(p.ProdQty) OVER (PARTITION BY p.Code) AS ProdShare
        FROM    Prod p
    )
    INSERT dbo.CC_ItemMarginProdUnit
        (RunId, UnitId, Code, ProdQty, ProdShare,
         QtySold, WeightKg, SalesAmount, CostAmount, UnitCost, UnitPrice,
         GrossSales, Discount, ReturnAmount, ReturnQty)
    SELECT  @RunId,
            sh.UnitId,
            m.Code,
            sh.ProdQty,
            sh.ProdShare,
            m.QtySold      * ISNULL(sh.ProdShare, 1),
            m.WeightKg     * ISNULL(sh.ProdShare, 1),
            m.SalesAmount  * ISNULL(sh.ProdShare, 1),
            m.CostAmount   * ISNULL(sh.ProdShare, 1),
            -- نرخ واحد نسبت است، نه مبلغ: با تقسیم سهم عوض نمی‌شود و
            -- عمداً همان عدد کالا می‌ماند تا با گزارش کل یکی بخواند.
            m.UnitCost,
            m.UnitPrice,
            m.GrossSales   * ISNULL(sh.ProdShare, 1),
            m.Discount     * ISNULL(sh.ProdShare, 1),
            m.ReturnAmount * ISNULL(sh.ProdShare, 1),
            m.ReturnQty    * ISNULL(sh.ProdShare, 1)
    FROM    dbo.CC_ItemMargin m
    LEFT    JOIN Share sh ON sh.Code = m.Code
    WHERE   m.RunId = @RunId;

    INSERT dbo.CC_RunLog (RunId, StepCode, Severity, Message, ContextJson)
    SELECT  @RunId, 'S12', 1,
            CONCAT(N'سود کالا به تفکیک واحد تولید: ',
                   COUNT(DISTINCT ISNULL(UnitId,-1)), N' واحد، ',
                   COUNT(*), N' سطر'),
            (SELECT ISNULL(u.UnitId,-1) AS unitId,
                    MAX(ISNULL(cu.UnitName, N'بدون تولید در این ماه')) AS unitName,
                    COUNT(*) AS items,
                    SUM(CASE WHEN u.Profit < 0 THEN 1 ELSE 0 END) AS lossItems,
                    SUM(u.SalesAmount) AS sales,
                    SUM(u.CostAmount)  AS cost,
                    SUM(u.Profit)      AS profit
             FROM   dbo.CC_ItemMarginProdUnit u
             LEFT   JOIN dbo.CC_Unit cu ON cu.UnitId = u.UnitId
             WHERE  u.RunId = @RunId
             GROUP  BY ISNULL(u.UnitId,-1)
             FOR JSON PATH)
    FROM    dbo.CC_ItemMarginProdUnit WHERE RunId = @RunId;
END
GO

PRINT N'جدول CC_ItemMarginProdUnit و رويه CC_sp_S12p_MarginByProdUnit ايجاد شدند.';
GO
";
            TryExecuteCostCloseBatch(db, marginByProdUnit,
                "CC_ItemMarginProdUnit و CC_sp_S12p_MarginByProdUnit",
                "اسکريپت 29-margin-by-produnit.sql را اجرا کنيد (به CC_ItemMargin و CC_UnitAnbar نياز دارد).");

            // --- 30-ai-assistant.sql ---
            string aiAssistant = @"
/* ═══════════════════════════════════════════════════════════════════
   دستیار هوش مصنوعی — جدول‌های دسترسی و لاگ

   ── قاعده‌ی بنیادی ──
   دسترسیِ چت هیچ‌وقت از دسترسیِ خودِ کاربر بیشتر نمی‌شود:

       دسترسی مؤثر = مجوز چتِ کاربر  ∩  دسترسی کاربر در برنامه

   لایه‌ی دوم همان Pay2AccessService است و در کد اجرا می‌شود، نه اینجا.
   این جدول فقط لایه‌ی اول است: ادمین می‌گوید چت برای این کاربر چقدر
   باز باشد. اگر ادمین اشتباهاً همه‌چیز را باز بگذارد، باز هم کاربر از
   محدوده‌ی خودش بیرون نمی‌رود.

   ── چرا سطرِ نبودن یعنی «ممنوع» ──
   کاربری که سطر ندارد چت ندارد. پیش‌فرضِ باز، یعنی هر کاربر تازه‌ای که
   فردا تعریف شود بی‌سروصدا به کل داده دسترسی پیدا کند.

   ── چرا فقط دستور دادن به مدل کافی نیست ──
   ستون Mode می‌گوید چت اجازه‌ی نوشتن دارد یا نه، ولی تضمینِ واقعی در
   کد است: اتصالِ ابزارها با کاربرِ db_datareader باز می‌شود، پس حتی
   اگر مدل UPDATE بسازد، خودِ SQL Server ردش می‌کند. این ستون برای
   تصمیمِ رابط کاربری است، نه سدّ آخر.

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر نصب
   فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

IF OBJECT_ID('dbo.AI_UserAccess','U') IS NULL
CREATE TABLE dbo.AI_UserAccess (
    UserCo        INT      NOT NULL PRIMARY KEY,   -- همان USERCO در سیستم دسترسی
    IsEnabled     BIT      NOT NULL DEFAULT 0,
    -- ۰ = فقط خواندن، ۱ = خواندن + پیشنهاد عمل با تأیید کاربر
    Mode          TINYINT  NOT NULL DEFAULT 0,
    -- کوئری آزاد فقط برای کاربر خبره؛ پیش‌فرض بسته است و چت فقط
    -- ابزارهای آماده را دارد
    AllowRawSql   BIT      NOT NULL DEFAULT 0,
    -- سقف سطرِ هر ابزار. جلوی «کل فروش سه سال را بده» را می‌گیرد که هم
    -- سرور را می‌خواباند هم کل داده را به بیرون می‌فرستد
    MaxRows       INT      NOT NULL DEFAULT 500,
    -- سقف پیام روزانه — کنترل هزینه‌ی سرویس ابری
    DailyMessages INT      NOT NULL DEFAULT 100,
    -- فرم‌هایی که حتی با وجود دسترسیِ کاربر، از چت خارج‌اند. لیست با
    -- کاما. پیش‌فرض حقوق و دستمزد است: محتوای آن به سرویس ابری می‌رود
    -- و باید تصمیمِ آگاهانه باشد، نه اتفاقی.
    BlockedForms  NVARCHAR(1000) NULL DEFAULT N'PAY2_PAYROLL,PAY2_EMPLOYEE',
    Note          NVARCHAR(400)  NULL,
    UpdatedBy     NVARCHAR(100)  NULL,
    UpdatedAtUtc  DATETIME2      NOT NULL DEFAULT SYSUTCDATETIME()
);
GO

/* ── لاگ ──
   هر پیام، هر ابزاری که صدا زده شد، و اینکه مجاز بود یا رد شد. بدون
   این، روزی که کسی بپرسد «این عدد از کجا آمد» یا «چه کسی این داده را
   دید» جوابی نداریم.

   ToolName خالی یعنی خودِ پیامِ کاربر؛ پرشده یعنی یک فراخوانی ابزار. */
IF OBJECT_ID('dbo.AI_ChatLog','U') IS NULL
CREATE TABLE dbo.AI_ChatLog (
    Id           BIGINT IDENTITY(1,1) PRIMARY KEY,
    ConversationId UNIQUEIDENTIFIER NOT NULL,
    UserCo       INT            NOT NULL,
    UserName     NVARCHAR(100)  NULL,
    AtUtc        DATETIME2      NOT NULL DEFAULT SYSUTCDATETIME(),
    Kind         TINYINT        NOT NULL,   -- 0=پیام کاربر 1=پاسخ مدل 2=ابزار
    ToolName     NVARCHAR(60)   NULL,
    -- ورودی ابزار یا متن پیام. عمداً کامل ذخیره می‌شود: خلاصه‌ی لاگ در
    -- بازرسیِ بعدی بی‌فایده است.
    Payload      NVARCHAR(MAX)  NULL,
    RowsReturned INT            NULL,
    Allowed      BIT            NOT NULL DEFAULT 1,
    DenyReason   NVARCHAR(200)  NULL,
    DurationMs   INT            NULL
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = 'IX_AI_ChatLog_User' AND object_id = OBJECT_ID('dbo.AI_ChatLog'))
    CREATE INDEX IX_AI_ChatLog_User ON dbo.AI_ChatLog (UserCo, AtUtc DESC);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = 'IX_AI_ChatLog_Conv' AND object_id = OBJECT_ID('dbo.AI_ChatLog'))
    CREATE INDEX IX_AI_ChatLog_Conv ON dbo.AI_ChatLog (ConversationId, Id);
GO


/* شمارش پیام‌های امروزِ کاربر — برای سقف روزانه.
   فقط Kind = 0 شمرده می‌شود: ابزارها پیامِ کاربر نیستند و یک سؤال که
   پنج ابزار صدا می‌زند نباید پنج برابر حساب شود. */
CREATE OR ALTER FUNCTION dbo.AI_fn_TodayMessageCount (@UserCo INT)
RETURNS INT
AS
BEGIN
    RETURN (SELECT COUNT(*)
            FROM   dbo.AI_ChatLog
            WHERE  UserCo = @UserCo
              AND  Kind   = 0
              AND  AtUtc >= CAST(CAST(SYSUTCDATETIME() AS DATE) AS DATETIME2));
END
GO

PRINT N'جدول‌های AI_UserAccess و AI_ChatLog ايجاد شدند.';
GO
";
            TryExecuteCostCloseBatch(db, aiAssistant,
                "AI_UserAccess و AI_ChatLog",
                "اسکريپت 30-ai-assistant.sql را اجرا کنيد (دسترسي و لاگ دستيار هوش مصنوعي).");

            // --- 31-ai-config.sql ---
            string aiConfig = @"
/* ═══════════════════════════════════════════════════════════════════
   تنظیمات سرویس هوش مصنوعی

   ── چرا در پایگاه و نه فقط appsettings ──
   روی نصبِ مشتری کسی به فایل تنظیمات یا متغیر محیطیِ سرور دسترسی ندارد.
   عوض کردن آدرس درگاه یا کلید نباید به حضور برنامه‌نویس نیاز داشته باشد.

   ── ترتیب اولویت ──
   ۱) این جدول  ۲) متغیر محیطی  ۳) appsettings
   متغیر محیطی عمداً بالاتر از appsettings مانده: جایی که تیم فنی ترجیح
   می‌دهد کلید اصلاً وارد پایگاه نشود، همان مسیر قبلی کار می‌کند.

   ── کلید ──
   ⚠ ApiKey فقط نوشتنی است. هیچ اندپوینتی آن را برنمی‌گرداند؛ صفحه‌ی
   تنظیمات تنها می‌گوید کلیدی ثبت شده و چهار نویسه‌ی آخرش چیست. کسی که
   دسترسی ویرایش دارد می‌تواند کلید تازه بگذارد ولی کلید فعلی را
   نمی‌بیند — دیدنِ آن هیچ کاربردی در رابط کاربری ندارد و فقط راهی برای
   بیرون رفتنش می‌سازد.

   ⚠ رمزنگاری نشده ذخیره می‌شود. هرکس به خودِ پایگاه دسترسی مستقیم دارد
   می‌تواند بخواندش. اگر این پذیرفتنی نیست، کلید را در متغیر محیطی سرور
   بگذارید و این ستون را خالی رها کنید — همان اولویت بالاتر.

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر نصب
   فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

IF OBJECT_ID('dbo.AI_Config','U') IS NULL
CREATE TABLE dbo.AI_Config (
    -- تک‌سطری. CHECK جلوی سطر دوم را می‌گیرد، وگرنه معلوم نبود کدام
    -- تنظیمات معتبر است و دو نفر می‌توانستند دو سطر بسازند.
    Id             TINYINT      NOT NULL PRIMARY KEY DEFAULT 1
                   CONSTRAINT CK_AI_Config_Single CHECK (Id = 1),

    IsEnabled      BIT           NOT NULL DEFAULT 0,
    Provider       NVARCHAR(20)  NOT NULL DEFAULT N'openai',   -- openai | anthropic
    BaseUrl        NVARCHAR(300) NULL,
    Model          NVARCHAR(120) NULL,
    ApiKey         NVARCHAR(400) NULL,
    TimeoutSeconds INT           NOT NULL DEFAULT 120,
    MaxToolLoops   INT           NOT NULL DEFAULT 4,

    UpdatedBy      NVARCHAR(100) NULL,
    UpdatedAtUtc   DATETIME2     NOT NULL DEFAULT SYSUTCDATETIME()
);
GO

-- سطر پیش‌فرض، غیرفعال. تا وقتی ادمین آدرس و کلید را ندهد، دستیار با
-- همان مقادیر appsettings کار می‌کند و این جدول در مسیر نمی‌آید.
IF NOT EXISTS (SELECT 1 FROM dbo.AI_Config WHERE Id = 1)
    INSERT dbo.AI_Config (Id, IsEnabled) VALUES (1, 0);
GO

PRINT N'جدول AI_Config ايجاد شد.';
GO
";
            TryExecuteCostCloseBatch(db, aiConfig,
                "AI_Config",
                "اسکريپت 31-ai-config.sql را اجرا کنيد (تنظيمات سرويس هوش مصنوعي).");

            // --- 32-ai-conversation.sql ---
            string aiConversation = @"
/* ═══════════════════════════════════════════════════════════════════
   تاریخچه‌ی گفتگوهای دستیار

   ── چرا جدول تازه و نه خواندن از AI_ChatLog ──
   خودِ پیام‌ها از قبل در AI_ChatLog هستند و دوباره ذخیره نمی‌شوند؛
   این جدول فقط «سرِ» گفتگوست: عنوان، مالک، و زمان آخرین پیام. بدون آن
   برای ساختن فهرست باید هر بار روی کلِ لاگ گروه‌بندی می‌شد، و عنوانی
   هم که کاربر تغییر داده جایی برای نشستن نداشت.

   ── مالکیت ──
   UserCo روی سرِ گفتگو ثبت می‌شود تا هر کاربر فقط گفتگوهای خودش را
   ببیند. این کنترل در کد هم هست؛ ستون اینجا برای همان است، نه تزئین.

   ── حذف ──
   حذف واقعی است، هم سرِ گفتگو و هم پیام‌هایش. «حذف نرم» اینجا معنی
   نداشت: کاربری که گفتگو را پاک می‌کند انتظار دارد متنش برود، و
   نگه‌داشتنِ پنهانی‌اش با همان دلیلی که لاگ را ساختیم جور درنمی‌آید —
   بازرسی باید عمدی باشد، نه از راه چیزی که کاربر فکر می‌کند پاک شده.

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر نصب
   فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

IF OBJECT_ID('dbo.AI_Conversation','U') IS NULL
CREATE TABLE dbo.AI_Conversation (
    ConversationId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
    UserCo         INT            NOT NULL,
    UserName       NVARCHAR(100)  NULL,

    -- عنوان از اولین سؤال ساخته می‌شود و کاربر می‌تواند عوضش کند.
    Title          NVARCHAR(200)  NOT NULL,

    CreatedAtUtc   DATETIME2      NOT NULL DEFAULT SYSUTCDATETIME(),
    -- زمان آخرین پیام؛ فهرست بر همین مرتب می‌شود، نه بر زمان ساخت.
    UpdatedAtUtc   DATETIME2      NOT NULL DEFAULT SYSUTCDATETIME()
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = 'IX_AI_Conversation_User'
                 AND object_id = OBJECT_ID('dbo.AI_Conversation'))
    CREATE INDEX IX_AI_Conversation_User
        ON dbo.AI_Conversation (UserCo, UpdatedAtUtc DESC);
GO


/* سرِ گفتگو را می‌سازد اگر نباشد، و در هر حال زمانش را جلو می‌برد.
   عنوان فقط بار اول از متن سؤال گرفته می‌شود؛ اگر کاربر بعداً عوضش
   کرده باشد، پیام بعدی نباید دوباره رویش بنویسد. */
CREATE OR ALTER PROCEDURE dbo.AI_sp_TouchConversation
    @ConversationId UNIQUEIDENTIFIER,
    @UserCo         INT,
    @UserName       NVARCHAR(100) = NULL,
    @FirstQuestion  NVARCHAR(MAX) = NULL
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (SELECT 1 FROM dbo.AI_Conversation WHERE ConversationId = @ConversationId)
    BEGIN
        UPDATE dbo.AI_Conversation
        SET    UpdatedAtUtc = SYSUTCDATETIME()
        WHERE  ConversationId = @ConversationId;

        RETURN;
    END

    -- عنوانِ خودکار: خطِ اول سؤال، کوتاه‌شده. سؤال چندخطی در فهرست
    -- ردیف‌ها را به هم می‌ریخت.
    DECLARE @title NVARCHAR(200) =
        LTRIM(RTRIM(LEFT(REPLACE(REPLACE(ISNULL(@FirstQuestion, N''), CHAR(13), N' '),
                                 CHAR(10), N' '), 120)));

    IF @title = N'' SET @title = N'گفتگوی بدون عنوان';

    INSERT dbo.AI_Conversation (ConversationId, UserCo, UserName, Title)
    VALUES (@ConversationId, @UserCo, @UserName, @title);
END
GO

PRINT N'جدول AI_Conversation و رويه AI_sp_TouchConversation ايجاد شدند.';
GO
";
            TryExecuteCostCloseBatch(db, aiConversation,
                "AI_Conversation و AI_sp_TouchConversation",
                "اسکريپت 32-ai-conversation.sql را اجرا کنيد (تاريخچه گفتگوهاي دستيار).");

            // --- 33-gate-blocking-rules.sql ---
            string gateBlocking = @"
/* کدام کنترل اجازه دارد اجرا را متوقف کند.

   تا امروز دروازه‌ي S05 هر استثنايي با Severity=2 را مسدودکننده
   مي‌شمرد — ده قاعده اين شدت را دارند، و روي يک ماهِ واقعي يعني
   ايستادن پشتِ CHK-02 (۲۲۳ مورد) و CHK-17 (۴۸ مورد).

   ولي CHK-02 در گامِ ششمِ کارِ صاحب پروژه رفع مي‌شود، بعد از صدور
   اسناد گروهي؛ تا آن اسناد نباشند مغايرتِ کاردکس و حسابداري اصلاً
   معنا ندارد. قاعده‌ي او: کاردکس منفي توقف ايجاد کند، بقيه نه.

   Severity براي نمايش است. اگر همان معيارِ توقف هم باشد، هر بار که
   اهميتِ نمايشيِ چيزي بالا برود ناخواسته اجرا هم متوقف مي‌شود. دو
   تصميمِ جدا، دو ستون. */
IF COL_LENGTH('dbo.CC_CheckRule', 'IsBlocking') IS NULL
    ALTER TABLE dbo.CC_CheckRule
        ADD IsBlocking BIT NOT NULL CONSTRAINT DF_CC_CheckRule_IsBlocking DEFAULT (0);
GO

UPDATE dbo.CC_CheckRule SET IsBlocking = 1 WHERE RuleCode =  'CHK-01';
UPDATE dbo.CC_CheckRule SET IsBlocking = 0 WHERE RuleCode <> 'CHK-01';
GO

PRINT N'قاعده‌ي توقف: فقط کاردکس منفي (CHK-01) اجرا را متوقف مي‌کند.';
GO
";
            TryExecuteCostCloseBatch(db, gateBlocking,
                "CC_CheckRule.IsBlocking",
                "اسکريپت 33-gate-blocking-rules.sql را اجرا کنيد (به CC_CheckRule نياز دارد).");

            // --- 34-run-heartbeat.sql ---
            string runHeartbeat = @"
/* ضربانِ اجرا: صف در حافظه‌ي پروسه است، پس اگر سرور وسط يک اجرا
   ري‌استارت شود CC_Run.Status روي «در حال اجرا» مي‌ماند — براي هميشه.
   StartedAtUtc نمي‌گويد هنوز زنده است؛ اين ستون مي‌گويد. */
IF COL_LENGTH('dbo.CC_Run', 'LastHeartbeatUtc') IS NULL
    ALTER TABLE dbo.CC_Run ADD LastHeartbeatUtc DATETIME2 NULL;
GO

CREATE OR ALTER PROCEDURE dbo.CC_sp_ReleaseStaleRuns
    @StaleMinutes INT = 15
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @freed TABLE (RunId INT, Silent INT);

    UPDATE  r
       SET  r.Status = 2,
            r.Note   = LEFT(ISNULL(r.Note + N' | ', N'')
                       + N'به‌صورت خودکار متوقف شد: '
                       + CAST(DATEDIFF(MINUTE,
                              ISNULL(r.LastHeartbeatUtc, r.StartedAtUtc),
                              SYSUTCDATETIME()) AS NVARCHAR(10))
                       + N' دقيقه بي‌ضربان (سرور احتمالاً ري‌استارت شده).', 500)
    OUTPUT  inserted.RunId,
            DATEDIFF(MINUTE, ISNULL(deleted.LastHeartbeatUtc, deleted.StartedAtUtc),
                     SYSUTCDATETIME())
    INTO    @freed
    FROM    dbo.CC_Run r
    WHERE   r.Status = 1
      AND   DATEDIFF(MINUTE,
                     ISNULL(r.LastHeartbeatUtc, r.StartedAtUtc),
                     SYSUTCDATETIME()) >= @StaleMinutes;

    INSERT  dbo.CC_RunLog (RunId, StepCode, Severity, Message)
    SELECT  f.RunId, NULL, 2,
            CONCAT(N'اجرا ', f.Silent, N' دقيقه هيچ نشانه‌ي حياتي نداشت و ',
                   N'به «متوقف‌شده» تغيير کرد. با «ادامه اجرا» مي‌توانيد ادامه دهيد.')
    FROM    @freed f;

    SELECT RunId, Silent AS SilentMinutes FROM @freed;
END
GO

PRINT N'ضربانِ اجرا و CC_sp_ReleaseStaleRuns آماده شد.';
GO
";
            TryExecuteCostCloseBatch(db, runHeartbeat,
                "CC_Run.LastHeartbeatUtc و CC_sp_ReleaseStaleRuns",
                "اسکريپت 34-run-heartbeat.sql را اجرا کنيد (به CC_Run نياز دارد).");

            // --- 37-ai-config-proxy.sql ---
            string aiConfigProxy = @"
/* ═══════════════════════════════════════════════════════════════════
   دستیار هوش مصنوعی: پروکسی و مدل جایگزین

   ── پروکسی ──
   از ایران، سرویس‌های خارجی فقط از پشت پروکسی (مثلاً v2rayN روی
   http://127.0.0.1:10809) در دسترس‌اند. پروکسی فقط روی ارتباطِ دستیار با
   مدل اعمال می‌شود، نه روی کل سرور؛ بقیه‌ی برنامه و SQL Server مستقیم
   می‌مانند. خالی = بدون پروکسی.

   ── مدل جایگزین ──
   اگر مدل اصلی خطا داد یا جواب نداد، همان درخواست یک بار با این مدل (روی
   همان آدرس و کلید) فرستاده می‌شود. خالی = بدون جایگزین.

   فقط دو ستونِ nullable به جدولِ خود Safir اضافه می‌شود؛ رفتار نصب‌های
   فعلی عوض نمی‌شود.

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر نصب
   فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

IF COL_LENGTH('dbo.AI_Config', 'ProxyUrl') IS NULL
    ALTER TABLE dbo.AI_Config ADD ProxyUrl NVARCHAR(300) NULL;
GO

IF COL_LENGTH('dbo.AI_Config', 'FallbackModel') IS NULL
    ALTER TABLE dbo.AI_Config ADD FallbackModel NVARCHAR(120) NULL;
GO

PRINT N'ستون‌هاي ProxyUrl و FallbackModel به AI_Config اضافه شد.';
GO
";
            TryExecuteCostCloseBatch(db, aiConfigProxy,
                "AI_Config.ProxyUrl و FallbackModel",
                "اسکريپت 37-ai-config-proxy.sql را اجرا کنيد (به AI_Config نياز دارد).");

            // --- 38-ai-readonly-role.sql ---
            string aiReadonlyRole = @"
/* ═══════════════════════════════════════════════════════════════════
   دستیار هوش مصنوعی: نقشِ فقط‌خواندنی

   ── چرا ──
   ابزار run_sql دستیار کوئریِ نوشته‌ی مدل را اجرا می‌کند. نگهبانِ کد
   (AiSqlGuard) فقط SELECT می‌پذیرد و جدول‌های حساس را رد می‌کند، ولی سدّ
   واقعی باید خودِ SQL Server باشد: کاربری که اصلاً اجازه‌ی نوشتن و دیدنِ
   آن جدول‌ها را ندارد.

   ── این اسکریپت فقط «نقش» را می‌سازد ──
   login در سطح سرور است و رمز می‌خواهد؛ آن را مدیر سرور با
   tools/ai_readonly_login.sql جدا می‌سازد و بعد
   ConnectionStrings:AiReadOnly را در تنظیمات Safir می‌گذارد. تا وقتی آن
   نباشد، دستیار با اتصالِ عادی برنامه کار می‌کند و رفتار عوض نمی‌شود.

   ── چه چیزی بسته است ──
   رمز و نام کاربران (SALA_DTL و viewهای SALS/SALSUSER)، مجوزها (SAL_CHEK)،
   کلید و لاگ دستیار (AI_*)، حقوق پرسنل (PAY2_* و V_PAY2_*)، حقوق قدیمیِ WPF
   (PERSONEL، PHOKM، WORKING، … و تابع‌های فیش و لیست حقوق) — همان
   فهرستِ AiSqlGuard. اجرای رویه (EXECUTE) هم بسته است.
   ⚠ جدولِ PAY2 تازه‌ای که بعداً ساخته شود خودکار بسته نمی‌شود؛ بعد از هر
   به‌روزرسانیِ حقوق، این اسکریپت را دوباره اجرا کنید (تکرارش بی‌خطر است).

   اگر کاربرِ اجراکننده اجازه‌ی ساختن نقش نداشته باشد، فقط پیام می‌دهد و
   بقیه‌ی به‌روزرسانی را متوقف نمی‌کند.

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر نصب
   فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

BEGIN TRY
    IF DATABASE_PRINCIPAL_ID('safir_ai_reader') IS NULL
        CREATE ROLE safir_ai_reader;

    GRANT SELECT ON SCHEMA::dbo TO safir_ai_reader;
    DENY  EXECUTE ON SCHEMA::dbo TO safir_ai_reader;

    -- جدول‌های حساس: کاربران، دستیار، حقوق جدید (PAY2) و حقوق قدیمی WPF
    DECLARE @denied TABLE (object_id INT PRIMARY KEY);
    INSERT @denied (object_id)
    SELECT o.object_id
    FROM   sys.objects o
    WHERE  o.type IN ('U', 'V', 'IF', 'TF')
      AND  (o.name IN (N'SALA_DTL', N'SAL_CHEK', N'SALS', N'SALSUSER',
                       N'AI_Config', N'AI_UserAccess', N'AI_ChatLog', N'AI_Conversation',
                       N'PERSONEL', N'PHOKM', N'PGHARAR', N'WORKING', N'WORKHEAD', N'PVAM', N'PVAM_BAZ',
                       N'SALARY_BEDTT', N'SALARY_BESTT', N'SALARY_EYDY', N'ONE_SALARY', N'PMORAKH',
                       N'PLIST_MALIAT', N'DSKKAR00', N'DSKWOR00')
            OR o.name IN (N'LASTHOKM', N'LASTHOK2', N'SELECT_HOKM')
            OR o.name LIKE N'PAY2[_]%'
            OR o.name LIKE N'V[_]PAY2[_]%'
            -- تابع‌های فیش و لیست حقوق WPF. عمداً نه «هر چیزی که این جدول‌ها را می‌خواند»:
            -- آن قاعده QSL_INVOICE_FROOSH، RASID_ANBAR و چند view فروش و انبار دیگر را هم
            -- می‌بست، چون فقط برای نام کاربر به SALA_DTL وصل‌اند.
            OR o.name LIKE N'LIST[_]SALARY%'
            OR o.name LIKE N'LISTSALARY%'
            OR o.name LIKE N'Q[_]FISH[_]%');

    DECLARE @sql NVARCHAR(MAX) = N'';
    SELECT @sql += N'DENY SELECT ON ' + QUOTENAME(SCHEMA_NAME(o.schema_id)) + N'.' + QUOTENAME(o.name)
                 + N' TO safir_ai_reader;' + NCHAR(10)
    FROM   sys.objects o
    JOIN   @denied x ON x.object_id = o.object_id;

    EXEC sys.sp_executesql @sql;

    PRINT N'نقش safir_ai_reader آماده شد.';
END TRY
BEGIN CATCH
    PRINT N'نقش safir_ai_reader ساخته نشد (احتمالاً مجوز کافی نیست): ' + ERROR_MESSAGE();
END CATCH
GO
";
            TryExecuteCostCloseBatch(db, aiReadonlyRole,
                "نقش safir_ai_reader",
                "اسکريپت 38-ai-readonly-role.sql را اجرا کنيد.");

            // --- 39-ai-config-mask-names.sql ---
            string aiMaskNames = @"
/* ═══════════════════════════════════════════════════════════════════
   دستیار هوش مصنوعی: پنهان کردن نام‌ها از مدل

   وقتی روشن است، نام مشتری، کالا و حساب در خروجیِ ابزارها قبل از رفتن به
   سرویسِ مدل با شناسه (مثل N-0001) جایگزین می‌شود و Safir پیش از نمایش
   جواب، نام واقعی را برمی‌گرداند. جدول تبدیل فقط در حافظه‌ی سرور Safir است.
   برای مدلِ محلی (داخل شبکه) می‌شود خاموشش کرد.

   پیش‌فرض: روشن (۱).

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر نصب
   فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

IF COL_LENGTH('dbo.AI_Config', 'MaskNames') IS NULL
    ALTER TABLE dbo.AI_Config ADD MaskNames BIT NOT NULL
        CONSTRAINT DF_AI_Config_MaskNames DEFAULT 1;
GO

PRINT N'ستون MaskNames به AI_Config اضافه شد.';
GO
";
            TryExecuteCostCloseBatch(db, aiMaskNames,
                "AI_Config.MaskNames",
                "اسکريپت 39-ai-config-mask-names.sql را اجرا کنيد (به AI_Config نياز دارد).");

            // --- 40-ai-knowledge.sql ---
            string aiKnowledge = @"
/* ═══════════════════════════════════════════════════════════════════
   دستیار هوش مصنوعی: دانش کسب‌وکار (یادداشت‌های حسابدار)

   چیزهایی که در ساختار پایگاه نیست و مدل نباید حدسشان بزند — «مشتری‌ها زیر
   کل ۱۱۵اند»، «حساب ۱۲۸ جاری شرکاست و در بدهکاران نمی‌آید»، «گزارش فروش
   ویزیتور از ویو X درمی‌آید». حسابدارِ همین شرکت از صفحه‌ی تنظیمات دستیار
   می‌نویسد، پس برای هر مشتری جداست.

   AlwaysInPrompt = 1 : در پرامپتِ هر گفتگو می‌آید (قاعده‌های کوتاه و مهم).
   AlwaysInPrompt = 0 : فقط با ابزار business_notes جست‌وجو می‌شود.

   نکته: عمداً هیچ «USE <database>» اینجا نیست — نام پایگاه در هر نصب
   فرق می‌کند. اسکریپت را روی پایگاه هدف اجرا کنید.
   ═══════════════════════════════════════════════════════════════════ */

IF OBJECT_ID('dbo.AI_Knowledge','U') IS NULL
CREATE TABLE dbo.AI_Knowledge (
    Id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AI_Knowledge PRIMARY KEY,
    Title          NVARCHAR(200)  NOT NULL,
    Body           NVARCHAR(4000) NOT NULL,
    AlwaysInPrompt BIT            NOT NULL CONSTRAINT DF_AI_Knowledge_Always DEFAULT 0,
    IsActive       BIT            NOT NULL CONSTRAINT DF_AI_Knowledge_Active DEFAULT 1,
    UpdatedBy      NVARCHAR(100)  NULL,
    UpdatedAtUtc   DATETIME2      NOT NULL CONSTRAINT DF_AI_Knowledge_At DEFAULT SYSUTCDATETIME()
);
GO

PRINT N'جدول AI_Knowledge ايجاد شد.';
GO
";
            TryExecuteCostCloseBatch(db, aiKnowledge,
                "جدول AI_Knowledge",
                "اسکريپت 40-ai-knowledge.sql را اجرا کنيد.");

            // --- 41-item-conversion.sql ---
            string itemConversion = @"
/* ═══════════════════════════════════════════════════════════════════
   تبدیل کالا به کالا — برگه‌ی TAG=30

   ── چه کاری است ──
   مقداری از یک کالا از انباری خارج می‌شود و کالای *دیگری* به انبار
   دیگری وارد می‌شود: خامه ۲۸٪ می‌رود و خامه ۶۵٪ می‌آید. چیزی تولید
   نشده و چیزی خریده نشده — همان ارزش، زیر نام دیگری، جای دیگری.

   ── چرا برگه‌ی تازه و نه رسید/فاکتور خرید ──
   تا امروز این کار با یک حواله خروج سایر و یک رسید خرید انجام می‌شد.
   کار می‌کرد ولی نباید می‌کرد: فاکتور خرید فقط یک سند حسابداری نیست،
   به گزارش‌های دارایی هم می‌رود. یک جابه‌جاییِ داخلی نباید به شکل خریدِ
   ساختگی در اظهارنامه بنشیند. پس برگه‌ی خودش را دارد.

   ── ساختار: یک سربرگ، یک سطر ──
   سربرگ مثل انتقالی است — ANBAR مبدأ، ANBARF مقصد — و *یک* سطر هر دو
   سر را نگه می‌دارد:

     CODE      کالای مبدأ        ANBAR     انبار مبدأ
     MEGHk     مقدار خروج        VAHED_K   واحد کالای مبدأ
     N_RASID   کالای مقصد        ANBARF    انبار مقصد
     MEGH_MAR  مقدار ورود
     MABL_K    ارزش — یکی، برای هر دو سر
     AVRAGE    میانگین مبدأ پس از خروج
     AVRAGE2   میانگین مقصد پس از ورود

   دقیقاً همان قراردادی که انتقالی (TAG=5) دارد؛ فقط کد کالا هم عوض
   می‌شود، پس دو ستونِ بی‌استفاده روی همین سطر آن را حمل می‌کنند.

   ⚠️ MEGH_MAR اینجا «مقدار مرجوعی» نیست. در ویوهای قدیمیِ موجودی
   (MOG_FR_SUB و بستگانش) فرمول SUM(MEGHk - MEGH_MAR) فقط روی
   TAG IN (2,8,10,11,26) اجرا می‌شود و TAG=30 اصلاً داخل آن فهرست
   نیست — پس این ستون روی این برگه آزاد است. هر شاخه‌ای که بعداً برای
   TAG=30 به آن ویوها اضافه شود باید *خودش* این را بداند و فقط MEGHk
   را کم کند.

   ── چرا یک MABL_K و نه دو تا ──
   چون آن‌وقت نمی‌توانند با هم اختلاف پیدا کنند. روشِ قدیمی دو مبلغ
   جدا داشت و بازسازی نرخ میانگین فقط یکی‌شان را به‌روز می‌کرد؛ نتیجه
   روی پایگاه پودر مروارید ۴٬۷۶۰٬۸۷۲ ریال مانده روی حساب واسط بود، از
   یک تبدیل. با یک ستون، تراز یک خاصیتِ ساختار است نه چیزی که باید
   نگهبانی شود.

   ── حسابداری ──
   مستقیم انبار به انبار، عیناً مثل انتقالی: موجودی انبار مبدأ
   بستانکار، موجودی انبار مقصد بدهکار، هر دو به همان MABL_K. هیچ حساب
   واسطی درگیر نمی‌شود، پس هیچ مانده‌ای هم نمی‌تواند رویش بماند.

   نکته: عمداً هیچ «USE <database>» اینجا نیست.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

/* ───────────────────── ثبت نوع برگه در TAGCOD ─────────────────────

   ۳۰ خروج است و ۳۱ ورود. سطر ۳۱ هیچ‌وقت در INVO_LST نوشته نمی‌شود —
   موتور نرخ میانگین آن را از روی همان سطر ۳۰ می‌سازد، عیناً همان‌طور
   که انتقالیِ ورود (۶) را از انتقالیِ خروج (۵) می‌سازد. ولی باید در
   TAGCOD باشد، چون tartib آن ترتیبِ پردازشِ سمتِ ورود را در همان روز
   تعیین می‌کند.

   tartib از روی همسایه‌های منطقی‌اش انتخاب شده: ورود (۳۱) با انتقالیِ
   ورود هم‌رتبه است و خروج (۳۰) با انتقالیِ خروج — یعنی در یک روز، اول
   ورودها و بعد خروج‌ها، همان قاعده‌ای که کارت کالای واقعی دارد.

   BARGAH عمداً با همان فاصله‌های ابتدایی نوشته می‌شود که بقیه‌ی ردیف‌ها
   دارند؛ سیستم قدیمی ترتیب را از همین رشته درمی‌آورد. */

MERGE dbo.TAGCOD AS t
USING (VALUES
    (30, N'تبديل - خروج'),
    (31, N' تبديل - ورود')
) AS s (CODE, BARGAH)
ON t.CODE = s.CODE
WHEN NOT MATCHED THEN INSERT (CODE, BARGAH) VALUES (s.CODE, s.BARGAH);
GO

/* tartib فقط وقتی نوشته می‌شود که خالی باشد — همان محافظه‌کاریِ
   36-tagcod-tartib-seed.sql: ترتیبِ برگه‌ها تصمیمِ هر شرکت است. */
IF COL_LENGTH('dbo.TAGCOD', 'tartib') IS NOT NULL
BEGIN
    UPDATE dbo.TAGCOD SET tartib = 10 WHERE CODE = 31 AND tartib IS NULL;
    UPDATE dbo.TAGCOD SET tartib = 14 WHERE CODE = 30 AND tartib IS NULL;
END
GO

/* ───────────────────── نمای برگه‌های تبدیل ───────────────────── */

IF OBJECT_ID('dbo.CC_vw_ItemConversion','V') IS NOT NULL
    DROP VIEW dbo.CC_vw_ItemConversion;
GO

/* ⚠️ LEFT JOIN و نه INNER — عمدی.

   برگه دو تکه دارد: سربرگ (HEAD_LST) و ردیف (INVO_LST). اگر ردیف پاک
   شود — چه با نرم‌افزار قدیمی، چه با یک اجرای نیمه‌کاره — سربرگ تنها
   می‌ماند. با INNER JOIN آن سربرگ از چشم این صفحه *ناپدید* می‌شد:
   نه دیده می‌شد، نه پاک می‌شد، و شماره‌اش هم برای همیشه مصرف شده بود.

   با LEFT JOIN همان سربرگ با ستون‌های خالی ظاهر می‌شود، IsComplete
   آن false است و کاربر می‌تواند پاکش کند. */

CREATE VIEW dbo.CC_vw_ItemConversion
AS
SELECT  ConversionId  = ISNULL(i.id, 0),
        Number        = h.NUMBER,
        DateN         = h.DATE_N,
        SanadNo       = h.N_S,

        FromCode      = i.CODE,
        FromName      = sf.NAME,
        FromUnit      = vf.NAMES,
        FromAnbar     = ISNULL(i.ANBAR, h.ANBAR),
        FromAnbarName = af.NAMES,
        FromQty       = ISNULL(i.MEGHk, 0),
        FromRate      = i.MABL,

        ToCode        = i.N_RASID,
        ToName        = st.NAME,
        ToUnit        = vt.NAMES,
        ToAnbar       = ISNULL(CAST(i.ANBARF AS INT), h.ANBARF),
        ToAnbarName   = at.NAMES,
        ToQty         = i.MEGH_MAR,

        /* ارزش یکی است و همان است که هر دو سر می‌گیرند. نرخ مقصد از
           تقسیمِ همین بر مقدارِ ورود درمی‌آید — تایپ نمی‌شود. */
        Value         = ISNULL(i.MABL_K, 0),
        ToRate        = CASE WHEN ISNULL(i.MEGH_MAR, 0) = 0 THEN 0
                             ELSE i.MABL_K / i.MEGH_MAR END,

        FromAverage   = i.AVRAGE,
        ToAverage     = i.AVRAGE2,

        Note          = h.MOLAH,
        CreatedBy     = h.USER_NAME,
        CreatedAt     = h.CRT
FROM    dbo.HEAD_LST h
LEFT    JOIN dbo.INVO_LST   i  ON i.NUMBER = h.NUMBER AND i.TAG = h.TAG
LEFT    JOIN dbo.STUF_DEF   sf ON sf.CODE = i.CODE
LEFT    JOIN dbo.STUF_DEF   st ON st.CODE = i.N_RASID
LEFT    JOIN dbo.TCOD_VAHEDS vf ON vf.CODE = sf.VAHED
LEFT    JOIN dbo.TCOD_VAHEDS vt ON vt.CODE = st.VAHED
LEFT    JOIN dbo.TCOD_ANBAR af ON af.CODE = i.ANBAR
LEFT    JOIN dbo.TCOD_ANBAR at ON at.CODE = CAST(i.ANBARF AS INT)
WHERE   h.TAG = 30;
GO

/* ─────────────────────── CHK-24 : برگه‌ی ناقص ───────────────────────

   با یک سطر، دو سرِ تبدیل نمی‌توانند نامتوازن شوند — ولی می‌توانند
   *ناقص* باشند: کد کالای مقصد خالی، مقدار ورود صفر، یا کالایی که در
   STUF_DEF نیست. هر سه یعنی کالا از انبار رفته و هیچ‌جا وارد نشده، و
   هر سه بی‌صدا هستند اگر کسی نگاهشان نکند.

   این رویه از S05 صدا زده می‌شود (همان‌جا که بقیه‌ی کنترل‌ها هستند). */

IF OBJECT_ID('dbo.CC_sp_CheckConversions','P') IS NOT NULL
    DROP PROCEDURE dbo.CC_sp_CheckConversions;
GO

CREATE PROCEDURE dbo.CC_sp_CheckConversions
    @RunId INT,
    @DT1   BIGINT,
    @DT2   BIGINT
AS
BEGIN
    SET NOCOUNT ON;

    INSERT dbo.CC_Exception
        (RunId, StepCode, RuleCode, ExType, Severity, Anbar, Code,
         DocNumber, DocTag, DocDate, Amount, Description)
    SELECT  @RunId, 'S05', 'CHK-24', 26, 2,
            v.FromAnbar, TRY_CAST(v.FromCode AS BIGINT),
            CAST(v.Number AS INT), 30, v.DateN,
            v.Value,
            CONCAT(N'برگه تبدیل ', CAST(v.Number AS BIGINT),
                   N' مورخ ', FORMAT(v.DateN, '0000/00/00'), N': ',
                   CASE
                     WHEN v.FromCode IS NULL
                          THEN N'سربرگ بدون ردیف است — هیچ کالایی رویش ثبت نشده'
                     WHEN NULLIF(LTRIM(RTRIM(ISNULL(v.ToCode, N''))), N'') IS NULL
                          THEN N'کالای مقصد مشخص نشده'
                     WHEN v.ToName IS NULL
                          THEN CONCAT(N'کالای مقصد «', v.ToCode, N'» در فهرست کالاها نیست')
                     WHEN ISNULL(v.ToQty, 0) <= 0
                          THEN N'مقدار ورود صفر است'
                     ELSE N'انبار مقصد مشخص نشده'
                   END,
                   CASE WHEN v.FromCode IS NULL THEN N''
                        ELSE CONCAT(N' — ', v.FromName, N' از انبار خارج شده و هیچ‌جا وارد نمی‌شود')
                   END)
    FROM    dbo.CC_vw_ItemConversion v
    WHERE   v.DateN BETWEEN @DT1 AND @DT2
      AND   (v.FromCode IS NULL
         OR  NULLIF(LTRIM(RTRIM(ISNULL(v.ToCode, N''))), N'') IS NULL
         OR  v.ToName IS NULL
         OR  ISNULL(v.ToQty, 0) <= 0
         OR  v.ToAnbar IS NULL)
      AND   NOT EXISTS (SELECT 1 FROM dbo.CC_AcceptedException ae
                        WHERE ae.RuleCode = 'CHK-24' AND ae.IsActive = 1
                          AND (ae.Anbar IS NULL OR ae.Anbar = v.FromAnbar)
                          AND (ae.Code  IS NULL OR ae.Code  = TRY_CAST(v.FromCode AS BIGINT)));
END
GO

/* ───────────────────────── ثبت قاعده ─────────────────────────

   مسدودکننده است (Severity=2) و این عمدی است: برخلاف بقیه‌ی کنترل‌ها
   که گزارشِ وضعیت‌اند، این یکی یعنی موجودی از بین رفته. ادامه‌ی بستن
   ماه روی آن، یک ماهِ کامل روی عددِ غلط می‌سازد — همان معیاری که برای
   CHK-01 هست. */

MERGE dbo.CC_CheckRule AS t
USING (VALUES
 ('CHK-24', N'برگه تبدیل ناقص', 'S05', 26, 2, NULL,
  N'کالای مقصد و مقدار ورود را روی برگه تبدیل کامل کنید. تا وقتی مقصد مشخص نباشد، کالای خارج‌شده هیچ‌جا وارد نمی‌شود و موجودی کم می‌ماند.', 240)
) AS s (RuleCode, RuleName, StepCode, ExType, DefaultSeverity, Threshold, RemedyText, SortOrder)
ON t.RuleCode = s.RuleCode
WHEN MATCHED THEN UPDATE SET
    t.RuleName = s.RuleName, t.StepCode = s.StepCode, t.ExType = s.ExType,
    t.DefaultSeverity = s.DefaultSeverity, t.Threshold = s.Threshold,
    t.RemedyText = s.RemedyText, t.SortOrder = s.SortOrder
WHEN NOT MATCHED THEN INSERT
    (RuleCode, RuleName, StepCode, ExType, DefaultSeverity, Threshold, RemedyText, SortOrder)
    VALUES (s.RuleCode, s.RuleName, s.StepCode, s.ExType, s.DefaultSeverity,
            s.Threshold, s.RemedyText, s.SortOrder);
GO

IF COL_LENGTH('dbo.CC_CheckRule', 'IsBlocking') IS NOT NULL
    UPDATE dbo.CC_CheckRule SET IsBlocking = 1 WHERE RuleCode = 'CHK-24';
GO

PRINT N'تبدیل کالا: TAGCOD 30/31، نما، کنترل CHK-24 آماده شد.';
GO
";
            TryExecuteCostCloseBatch(db, itemConversion,
                "تبديل کالا به کالا",
                "اسکريپت 41-item-conversion.sql را اجرا کنيد.");

            // --- 42-legacy-views-tag30.sql ---
            string legacyViewsTag30 = @"
/* ═══════════════════════════════════════════════════════════════════
   یاد دادن TAG=30 (تبدیل کالا) به ویوهای قدیمیِ موجودی

   ── مسئله ──
   موجودی در این پایگاه از یک خانواده ویو و تابع درمی‌آید که فهرستِ
   نوع برگه‌ها را *هاردکد* دارند:

     خروج :  TAG = 2 OR 5 OR 8 OR 10 OR 11 OR 26
     ورود  :  TAG = 1 OR 7 OR 9 OR 24
     ورودِ انتقالی : TAG = 5، گروه‌بندی روی ANBARF

   برگه‌ی تبدیل (۳۰) در هیچ‌کدام نیست، پس تا امروز نه از انبار مبدأ کم
   می‌شود و نه به انبار مقصد اضافه — از نظر این گزارش‌ها اصلاً اتفاق
   نیفتاده است.

   ── چرا شاخه‌ی جدا و نه اضافه‌کردن ۳۰ به همان فهرست‌ها ──
   چون فرمولِ آن شاخه‌ها SUM(MEGHk - MEGH_MAR) است و روی برگه‌ی تبدیل،
   MEGH_MAR «مقدار مرجوعی» نیست — مقدارِ ورودِ کالای مقصد است. اگر ۳۰
   را داخل همان فهرست بیندازیم، خروجِ کالای مبدأ به‌اندازه‌ی مقدارِ
   ورودِ کالای مقصد کم گزارش می‌شود. بی‌صدا و در همه‌ی گزارش‌ها.

   پس هر شیء دو شاخه‌ی تازه می‌گیرد:
     خروج : TAG = 30، گروه روی (CODE، ANBAR)،  مقدار = MEGHk
     ورود : TAG = 30، گروه روی (N_RASID، ANBARF)، مقدار = MEGH_MAR

   ── محافظه‌کاری ──
   این اسکریپت ویوهای شرکت را بازنویسی می‌کند، و ویوها بین نصب‌ها فرق
   دارند. پس هر کدام فقط وقتی دست می‌خورد که:
     ۱. قبلاً TAG=30 را نداشته باشد (اجرای دوباره بی‌اثر است)، و
     ۲. تعریفِ فعلی‌اش همان امضای شناخته‌شده را داشته باشد.
   اگر نصبی ویو را خودش عوض کرده باشد، دست‌نخورده می‌ماند و اسکریپت
   نامش را چاپ می‌کند تا دستی بررسی شود. ساکت رد نمی‌شود.

   کارت کالا (KA_KH) هم اینجاست، ولی با روش دیگری: تعریفش بازنویسی
   نمی‌شود، فقط دو UNION به انتهای بدنه‌اش اضافه می‌شود. کارت کالا بین
   نصب‌ها ستون‌های متفاوتی دارد و بازنویسیِ کاملش یعنی پاک‌کردنِ
   تغییراتِ همان شرکت.

   MOGHA_ANBAR اینجا نیست چون خودمان صاحبش هستیم —
   21-mogha-anbar-tiebreak-fix.sql تعریفش را می‌سازد و شاخه‌های تبدیل
   همان‌جا اضافه شده‌اند.

   گزارش‌های تاریخ‌دارِ تراز انبار (AK_MOGO_FR_SUB، AK_MOGO_AVL_KOL_SUB،
   MOG_FR_A_sub) هم با همان روشِ KA_KH اصلاح می‌شوند — یک شاخه به انتهای
   بدنه، بدون بازنویسی.

   ⚠️ بیرون از دسترسِ این اسکریپت: نرم‌افزار AUTO_BAZ مخزن دیگری است و
   هر جا خودش فهرست TAG دارد باید جداگانه به‌روز شود.

   نکته: عمداً هیچ «USE <database>» اینجا نیست.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO


/* ───────── ۱) MOG_FR_SUB — خروج، در سطح کد کالا ───────── */

IF OBJECT_ID('dbo.MOG_FR_SUB','V') IS NOT NULL
BEGIN
    DECLARE @d1 NVARCHAR(MAX) = OBJECT_DEFINITION(OBJECT_ID('dbo.MOG_FR_SUB'));

    IF @d1 LIKE '%TAG = 30%'
        PRINT N'MOG_FR_SUB از قبل TAG=30 را می‌شناسد.';
    ELSE IF @d1 NOT LIKE '%TAG = 11%'
        PRINT N'⚠ MOG_FR_SUB تعریف غیرمنتظره دارد — دست نخورد.';
    ELSE
    BEGIN
        EXEC(N'
ALTER VIEW [dbo].[MOG_FR_SUB]
AS
SELECT     CODE, SUM(MEGHk - MEGH_MAR) AS MEG, SUM((MEGHk - MEGH_MAR) * AVRAGE) AS SumOfMABL_K
FROM         dbo.INVO_LST
WHERE     (TAG = 2) OR (TAG = 8) OR (TAG = 10) OR (TAG = 11) OR (TAG = 26)
GROUP BY CODE
UNION
/* تبدیل کالا — سمت خروج. MEGH_MAR اینجا مقدارِ ورودِ کالای مقصد است،
   پس عمداً کم نمی‌شود. */
SELECT     CODE, SUM(MEGHk) AS MEG, SUM(MEGHk * AVRAGE) AS SumOfMABL_K
FROM         dbo.INVO_LST
WHERE     TAG = 30
GROUP BY CODE
UNION
SELECT     dbo.ANBGRD_LST.CODE, SUM((dbo.ANBGRD_LST.MOG - dbo.ANBGRD_LST.NUM3)) AS MEG, SUM(dbo.ANBGRD_LST.MABL) AS mablk
FROM         dbo.ANBGRD_LST INNER JOIN
                      dbo.ANBGRD_HEAD ON dbo.ANBGRD_LST.GRD_NUM = dbo.ANBGRD_HEAD.GRD_NUM
WHERE     (NOT (dbo.ANBGRD_HEAD.N_S IS NULL)) AND ((dbo.ANBGRD_LST.MOG - dbo.ANBGRD_LST.NUM3) > 0)
GROUP BY dbo.ANBGRD_LST.CODE');
        PRINT N'MOG_FR_SUB به‌روز شد.';
    END
END
GO

/* ───────── ۲) MOGO_AVL_KOL_SUB — ورود، در سطح کد کالا ───────── */

IF OBJECT_ID('dbo.MOGO_AVL_KOL_SUB','V') IS NOT NULL
BEGIN
    DECLARE @d2 NVARCHAR(MAX) = OBJECT_DEFINITION(OBJECT_ID('dbo.MOGO_AVL_KOL_SUB'));

    IF @d2 LIKE '%TAG = 30%'
        PRINT N'MOGO_AVL_KOL_SUB از قبل TAG=30 را می‌شناسد.';
    ELSE IF @d2 NOT LIKE '%TAG = 24%'
        PRINT N'⚠ MOGO_AVL_KOL_SUB تعریف غیرمنتظره دارد — دست نخورد.';
    ELSE
    BEGIN
        EXEC(N'
ALTER VIEW [dbo].[MOGO_AVL_KOL_SUB]
AS
SELECT     CODE, SUM(MOGODI_A) AS MEG, SUM(MABL_A) AS SumOfMABL_A, 0 AS AA
FROM         dbo.STUF_FSK
GROUP BY CODE
UNION
SELECT     CODE, SUM(MEGHk - MEGH_MAR) AS MEG, SUM(MABL_K) AS SumOfMABL_K, 1 AS AA
FROM         dbo.INVO_LST
WHERE     (TAG = 1) OR (TAG = 7) OR (TAG = 9) OR (TAG = 24)
GROUP BY CODE
UNION
SELECT     CODE, SUM(MEGHk) AS MEG, SUM(MABL_K) AS SumOfMABL_K, 1 AS AA
FROM         dbo.INVO_LST
WHERE     (TAG = 22)
GROUP BY CODE
UNION
/* تبدیل کالا — سمت ورود. کد کالای مقصد در N_RASID و مقدارش در
   MEGH_MAR است؛ ارزشش همان MABL_K است چون یک مبلغ برای هر دو سر. */
SELECT     N_RASID, SUM(MEGH_MAR) AS MEG, SUM(MABL_K) AS SumOfMABL_K, 3 AS AA
FROM         dbo.INVO_LST
WHERE     TAG = 30 AND N_RASID IS NOT NULL AND MEGH_MAR > 0
GROUP BY N_RASID
UNION
SELECT     dbo.ANBGRD_LST.CODE, (dbo.ANBGRD_LST.MOG - dbo.ANBGRD_LST.NUM3) * - 1 AS MEG, 0 AS mabl, 2 AS aa
FROM         dbo.ANBGRD_LST INNER JOIN
                      dbo.ANBGRD_HEAD ON dbo.ANBGRD_LST.GRD_NUM = dbo.ANBGRD_HEAD.GRD_NUM
WHERE     ((dbo.ANBGRD_LST.MOG - dbo.ANBGRD_LST.NUM3) * - 1 > 0) AND (dbo.ANBGRD_HEAD.N_S IS NOT NULL)');
        PRINT N'MOGO_AVL_KOL_SUB به‌روز شد.';
    END
END
GO

/* ───────── ۳) B_MOG_FR_sub — خروج، در سطح انبار ───────── */

IF OBJECT_ID('dbo.B_MOG_FR_sub','V') IS NOT NULL
BEGIN
    DECLARE @d3 NVARCHAR(MAX) = OBJECT_DEFINITION(OBJECT_ID('dbo.B_MOG_FR_sub'));

    IF @d3 LIKE '%TAG = 30%'
        PRINT N'B_MOG_FR_sub از قبل TAG=30 را می‌شناسد.';
    ELSE IF @d3 NOT LIKE '%TAG = 11%'
        PRINT N'⚠ B_MOG_FR_sub تعریف غیرمنتظره دارد — دست نخورد.';
    ELSE
    BEGIN
        EXEC(N'
ALTER VIEW [dbo].[B_MOG_FR_sub]
AS
SELECT     CODE, SUM(MEGHk - MEGH_MAR) AS MEG, ANBAR
FROM         dbo.INVO_LST
WHERE     (TAG = 2) OR (TAG = 5) OR (TAG = 8) OR (TAG = 10) OR (TAG = 11) OR (TAG = 26)
GROUP BY ANBAR, CODE
UNION
SELECT     CODE, SUM(MEGHk) AS MEG, ANBAR
FROM         dbo.INVO_LST
WHERE     TAG = 30
GROUP BY ANBAR, CODE
UNION
SELECT     dbo.ANBGRD_LST.CODE, (dbo.ANBGRD_LST.MOG - dbo.ANBGRD_LST.NUM3) AS MEG, dbo.ANBGRD_HEAD.GRD_ANBAR AS anbar
FROM         dbo.ANBGRD_LST INNER JOIN
                      dbo.ANBGRD_HEAD ON dbo.ANBGRD_LST.GRD_NUM = dbo.ANBGRD_HEAD.GRD_NUM
WHERE     ((dbo.ANBGRD_LST.MOG - dbo.ANBGRD_LST.NUM3) >= 0 AND (NOT (dbo.ANBGRD_HEAD.N_S IS NULL)))');
        PRINT N'B_MOG_FR_sub به‌روز شد.';
    END
END
GO

/* ───────── ۴) B_MOG_KOL_SUB — ورود، در سطح انبار ───────── */

IF OBJECT_ID('dbo.B_MOG_KOL_SUB','V') IS NOT NULL
BEGIN
    DECLARE @d4 NVARCHAR(MAX) = OBJECT_DEFINITION(OBJECT_ID('dbo.B_MOG_KOL_SUB'));

    IF @d4 LIKE '%TAG = 30%'
        PRINT N'B_MOG_KOL_SUB از قبل TAG=30 را می‌شناسد.';
    ELSE IF @d4 NOT LIKE '%TAG = 24%'
        PRINT N'⚠ B_MOG_KOL_SUB تعریف غیرمنتظره دارد — دست نخورد.';
    ELSE
    BEGIN
        EXEC(N'
ALTER VIEW [dbo].[B_MOG_KOL_SUB]
AS
SELECT     ANBAR, CODE, SUM(MEGHk - MEGH_MAR) AS MEG, 0 AS AA
FROM         dbo.INVO_LST
WHERE     (TAG = 1) OR (TAG = 7) OR (TAG = 9) OR (TAG = 24)
GROUP BY ANBAR, CODE
UNION
SELECT     ANBAR, CODE, SUM(MOGODI_A) AS MEG, 1 AS AA
FROM         dbo.STUF_FSK
GROUP BY ANBAR, CODE
UNION
SELECT     ANBARF, CODE, SUM(MEGHk - MEGH_MAR) AS MEG, 2 AS AA
FROM         dbo.INVO_LST
WHERE     (TAG = 5)
GROUP BY ANBARF, CODE
UNION
SELECT     ANBAR, CODE, SUM(MEGH_MAR) AS MEG, 0 AS AA
FROM         dbo.INVO_LST
WHERE     (TAG = 22)
GROUP BY ANBAR, CODE
UNION
/* تبدیل کالا — سمت ورود: انبار مقصد، کد مقصد، مقدارِ ورود. */
SELECT     CAST(ANBARF AS INT), N_RASID, SUM(MEGH_MAR) AS MEG, 3 AS AA
FROM         dbo.INVO_LST
WHERE     TAG = 30 AND N_RASID IS NOT NULL AND ANBARF IS NOT NULL AND MEGH_MAR > 0
GROUP BY CAST(ANBARF AS INT), N_RASID');
        PRINT N'B_MOG_KOL_SUB به‌روز شد.';
    END
END
GO

/* ───────── ۵) mogudi_1 — ورودِ یک انبار ───────── */

IF OBJECT_ID('dbo.mogudi_1','IF') IS NOT NULL
BEGIN
    DECLARE @d5 NVARCHAR(MAX) = OBJECT_DEFINITION(OBJECT_ID('dbo.mogudi_1'));

    IF @d5 LIKE '%TAG = 30%'
        PRINT N'mogudi_1 از قبل TAG=30 را می‌شناسد.';
    ELSE IF @d5 NOT LIKE '%TAG = 24%'
        PRINT N'⚠ mogudi_1 تعریف غیرمنتظره دارد — دست نخورد.';
    ELSE
    BEGIN
        EXEC(N'
ALTER FUNCTION [dbo].[mogudi_1] (@Forms___F_MENU_ANBAR___MANBAR int)
RETURNS TABLE
AS
RETURN ( SELECT CODE, SUM(MOGODI_A) AS MEG, ANBAR, 0 AS AA
 FROM dbo.STUF_FSK GROUP BY CODE, ANBAR
 HAVING (ANBAR = @Forms___F_MENU_ANBAR___MANBAR)
 UNION
 SELECT CODE, SUM(MEGHk - MEGH_MAR) AS MEG, ANBAR, 1 AS AA
 FROM dbo.INVO_LST
 WHERE (TAG = 1) OR (TAG = 7) OR (TAG = 9) OR (TAG = 24)
 GROUP BY CODE, ANBAR HAVING (ANBAR = @Forms___F_MENU_ANBAR___MANBAR)
 UNION
 SELECT CODE, SUM(MEGH_MAR) AS MEG, ANBAR, 1 AS AA
 FROM dbo.INVO_LST WHERE (TAG = 22)
 GROUP BY CODE, ANBAR HAVING (ANBAR = @Forms___F_MENU_ANBAR___MANBAR)
 UNION
 SELECT CODE, SUM(MEGHk - MEGH_MAR) AS MEG, ANBARF, 2 AS AA
 FROM dbo.INVO_LST WHERE (TAG = 5)
 GROUP BY CODE, ANBARF HAVING (ANBARF = @Forms___F_MENU_ANBAR___MANBAR)
 UNION
 SELECT N_RASID, SUM(MEGH_MAR) AS MEG, CAST(ANBARF AS INT), 4 AS AA
 FROM dbo.INVO_LST
 WHERE TAG = 30 AND N_RASID IS NOT NULL AND MEGH_MAR > 0
 GROUP BY N_RASID, CAST(ANBARF AS INT)
 HAVING (CAST(ANBARF AS INT) = @Forms___F_MENU_ANBAR___MANBAR)
 UNION
 SELECT dbo.ANBGRD_LST.CODE, SUM((dbo.ANBGRD_LST.MOG - dbo.ANBGRD_LST.NUM3) * - 1) AS MEG, dbo.ANBGRD_HEAD.GRD_ANBAR AS anbar, 3 AS AA
 FROM dbo.ANBGRD_LST INNER JOIN dbo.ANBGRD_HEAD ON dbo.ANBGRD_LST.GRD_NUM = dbo.ANBGRD_HEAD.GRD_NUM
 WHERE (NOT (dbo.ANBGRD_HEAD.N_S IS NULL)) AND (dbo.ANBGRD_HEAD.GRD_ANBAR = @Forms___F_MENU_ANBAR___MANBAR)
 GROUP BY dbo.ANBGRD_LST.CODE, dbo.ANBGRD_HEAD.GRD_ANBAR
 HAVING (SUM((dbo.ANBGRD_LST.MOG - dbo.ANBGRD_LST.NUM3) * - 1) >= 0) )');
        PRINT N'mogudi_1 به‌روز شد.';
    END
END
GO

/* ───────── ۶) mogudi_2 — خروجِ یک انبار ───────── */

IF OBJECT_ID('dbo.mogudi_2','IF') IS NOT NULL
BEGIN
    DECLARE @d6 NVARCHAR(MAX) = OBJECT_DEFINITION(OBJECT_ID('dbo.mogudi_2'));

    IF @d6 LIKE '%TAG = 30%'
        PRINT N'mogudi_2 از قبل TAG=30 را می‌شناسد.';
    ELSE IF @d6 NOT LIKE '%TAG = 11%'
        PRINT N'⚠ mogudi_2 تعریف غیرمنتظره دارد — دست نخورد.';
    ELSE
    BEGIN
        EXEC(N'
ALTER FUNCTION [dbo].[mogudi_2] (@Forms___F_MENU_ANBAR___MANBAR int)
RETURNS TABLE
AS
RETURN (SELECT CODE, SUM(MEGHk - MEGH_MAR) AS MEG, ANBAR, 0 AS kk
 FROM dbo.INVO_LST
 WHERE (TAG = 2 OR TAG = 5 OR TAG = 8 OR TAG = 10 OR TAG = 11 OR TAG = 26)
 GROUP BY CODE, ANBAR HAVING (ANBAR = @Forms___F_MENU_ANBAR___MANBAR)
 UNION
 SELECT CODE, SUM(MEGHk) AS MEG, ANBAR, 2 AS kk
 FROM dbo.INVO_LST WHERE TAG = 30
 GROUP BY CODE, ANBAR HAVING (ANBAR = @Forms___F_MENU_ANBAR___MANBAR)
 UNION
 SELECT dbo.ANBGRD_LST.CODE, SUM(dbo.ANBGRD_LST.MOG - dbo.ANBGRD_LST.NUM3) AS MEG, dbo.ANBGRD_HEAD.GRD_ANBAR, 1 AS kk
 FROM dbo.ANBGRD_LST INNER JOIN dbo.ANBGRD_HEAD ON dbo.ANBGRD_LST.GRD_NUM = dbo.ANBGRD_HEAD.GRD_NUM
 WHERE (NOT (dbo.ANBGRD_HEAD.N_S IS NULL)) AND (dbo.ANBGRD_HEAD.GRD_ANBAR = @Forms___F_MENU_ANBAR___MANBAR)
 GROUP BY dbo.ANBGRD_LST.CODE, dbo.ANBGRD_HEAD.GRD_ANBAR
 HAVING (SUM(dbo.ANBGRD_LST.MOG - dbo.ANBGRD_LST.NUM3) > 0)
 UNION
 SELECT dbo.INVO_LST.CODE, SUM(dbo.INVO_LST.MEGHk) AS MEG, dbo.INVO_LST.ANBAR, 4 AS AA
 FROM dbo.HEAD_LST INNER JOIN dbo.INVO_LST ON dbo.HEAD_LST.TAG = dbo.INVO_LST.TAG AND dbo.HEAD_LST.NUMBER = dbo.INVO_LST.NUMBER
 WHERE (dbo.INVO_LST.TAG = 20) AND (dbo.HEAD_LST.TAMIR = 1)
 GROUP BY dbo.INVO_LST.CODE, dbo.INVO_LST.ANBAR
 HAVING (dbo.INVO_LST.ANBAR = @Forms___F_MENU_ANBAR___MANBAR) )');
        PRINT N'mogudi_2 به‌روز شد.';
    END
END
GO

/* ───────── ۷) KA_KH — کارت کالا ─────────

   این همان چیزی است که کاربر باز می‌کند تا ببیند یک کالا کِی و با چه
   نرخی آمده و رفته. تا امروز برگه‌ی تبدیل در آن اصلاً ردیفی نداشت —
   نه در کارتِ کالای مبدأ و نه در کارتِ کالای مقصد.

   دو ردیف اضافه می‌شود، هرکدام از یک سرِ همان یک سطر:

     خروج : انبار و کد مبدأ، مقدار منفی، نرخ = AVRAGE،
            BEDNAME = نام انبار مقصد («به کجا رفت»)
     ورود : انبار و کد مقصد، مقدار مثبت، نرخ = MABL_K ÷ MEGH_MAR،
            BEDNAME = نام انبار مبدأ («از کجا آمد»)

   ⚠️ نرخِ سمت ورود عمداً MABL نیست. MABL نرخِ کالای *مبدأ* است؛ نرخِ
   کالای مقصد از تقسیم مبلغ بر مقدارِ ورود درمی‌آید. همان الگوی TAG=5
   که آن هم AVRAGE2 را برای سمت مقصد نشان می‌دهد. */

IF OBJECT_ID('dbo.KA_KH','IF') IS NOT NULL
BEGIN
    DECLARE @d7 NVARCHAR(MAX) = OBJECT_DEFINITION(OBJECT_ID('dbo.KA_KH'));

    IF @d7 LIKE '%TAG = 30%'
        PRINT N'KA_KH از قبل TAG=30 را می‌شناسد.';
    ELSE IF @d7 NOT LIKE '%BEDNAME%' OR @d7 NOT LIKE '%TAG = 11%'
        PRINT N'⚠ KA_KH تعریف غیرمنتظره دارد — دست نخورد.';
    ELSE
    BEGIN
        DECLARE @newKaKh NVARCHAR(MAX) =
            REPLACE(@d7, 'CREATE FUNCTION', 'ALTER FUNCTION');

        /* آخرین پرانتزِ بسته‌ی بدنه را پیدا می‌کنیم و دو UNION را
           درست پیش از آن می‌گذاریم. کلِ تعریف بازنویسی نمی‌شود — هرچه
           این نصب دارد سرِ جایش می‌ماند و فقط دو شاخه اضافه می‌شود.
           اگر ساختار آن‌قدر فرق داشته باشد که این پرانتز پیدا نشود،
           دست نمی‌زنیم. */
        DECLARE @cut INT = LEN(@newKaKh) - CHARINDEX(')', REVERSE(@newKaKh));

        IF @cut <= 0
            PRINT N'⚠ KA_KH تعریف غیرمنتظره دارد — دست نخورد.';
        ELSE
        BEGIN
            SET @newKaKh =
                LEFT(@newKaKh, @cut) + N'
        UNION
        /* تبدیل کالا — سمت خروج (کارتِ کالای مبدأ) */
        SELECT     i.ANBAR, i.CODE, i.MEGHk * -1 AS MEG, i.MABL, i.MABL_K, h.TAG,
                   i.MEGHk, h.DATE_N, i.NUMBER, ta.NAMES AS BEDNAME, i.AVRAGE, h.FNUMCO,
                   i.id, ISNULL(i.MANDAH, N''  '') AS mol
        FROM       dbo.HEAD_LST h
                   INNER JOIN dbo.INVO_LST i ON h.TAG = i.TAG AND h.NUMBER = i.NUMBER
                   LEFT OUTER JOIN dbo.TCOD_ANBAR ta ON ta.CODE = CAST(i.ANBARF AS INT)
        WHERE      h.TAG = 30
        UNION
        /* تبدیل کالا — سمت ورود (کارتِ کالای مقصد) */
        SELECT     CAST(i.ANBARF AS INT), i.N_RASID, i.MEGH_MAR AS MEG,
                   CASE WHEN ISNULL(i.MEGH_MAR, 0) = 0 THEN 0 ELSE i.MABL_K / i.MEGH_MAR END,
                   i.MABL_K, 31 AS TAG,
                   i.MEGH_MAR, h.DATE_N, i.NUMBER, ta.NAMES AS BEDNAME, i.AVRAGE2, h.FNUMCO,
                   i.id, ISNULL(i.MANDAH, N''  '') AS mol
        FROM       dbo.HEAD_LST h
                   INNER JOIN dbo.INVO_LST i ON h.TAG = i.TAG AND h.NUMBER = i.NUMBER
                   LEFT OUTER JOIN dbo.TCOD_ANBAR ta ON ta.CODE = i.ANBAR
        WHERE      h.TAG = 30 AND i.N_RASID IS NOT NULL AND i.ANBARF IS NOT NULL
   ' + SUBSTRING(@newKaKh, @cut + 1, LEN(@newKaKh));

            BEGIN TRY
                EXEC sp_executesql @newKaKh;
                PRINT N'KA_KH به‌روز شد.';
            END TRY
            BEGIN CATCH
                PRINT N'⚠ KA_KH به‌روز نشد: ' + ERROR_MESSAGE();
            END CATCH
        END
    END
END
GO


/* ───────── ۸ تا ۱۰) گزارش‌های تاریخ‌دارِ تراز انبار ─────────

   AK_MOGO_FR_SUB و AK_MOGO_AVL_KOL_SUB زوجِ خروج/ورودِ فرم تراز انبار
   هستند و MOG_FR_A_sub سمتِ خروجِ نسخه‌ی دیگرِ همان فرم. هر سه تابعِ
   جدولیِ درون‌خطی‌اند و بدنه‌شان با یک پرانتزِ بسته تمام می‌شود، پس
   مثل KA_KH فقط یک شاخه به انتهایشان اضافه می‌شود — تعریفشان بازنویسی
   نمی‌شود.

   ⚠️ ستونِ سومِ AK_MOGO_FR_SUB در خودِ کدِ اصلی ناهمگون است: شاخه‌ی
   اصلی AVG(MABL) می‌دهد و شاخه‌ی تعمیر SUM(MABL_K). ما از شاخه‌ی اصلی
   تقلید می‌کنیم، چون همان است که این تابع را تعریف می‌کند. */

DECLARE @tail NVARCHAR(MAX), @body NVARCHAR(MAX), @cut2 INT;

/* ── ۸) AK_MOGO_FR_SUB — خروج ── */
IF OBJECT_ID('dbo.AK_MOGO_FR_SUB','IF') IS NOT NULL
BEGIN
    SET @body = OBJECT_DEFINITION(OBJECT_ID('dbo.AK_MOGO_FR_SUB'));

    IF @body LIKE '%TAG = 30%'
        PRINT N'AK_MOGO_FR_SUB از قبل TAG=30 را می‌شناسد.';
    ELSE IF @body NOT LIKE '%@Forms___F_MENU_ANBAR___MANBAR%'
        PRINT N'⚠ AK_MOGO_FR_SUB تعریف غیرمنتظره دارد — دست نخورد.';
    ELSE
    BEGIN
        SET @body = REPLACE(@body, 'CREATE FUNCTION', 'ALTER FUNCTION');
        SET @cut2 = LEN(@body) - CHARINDEX(')', REVERSE(@body));

        IF @cut2 <= 0
            PRINT N'⚠ AK_MOGO_FR_SUB ساختار غیرمنتظره دارد — دست نخورد.';
        ELSE
        BEGIN
            SET @tail = SUBSTRING(@body, @cut2 + 1, LEN(@body));
            SET @body = LEFT(@body, @cut2) + N'
   UNION
   /* تبدیل کالا — سمت خروج (کالا و انبار مبدأ) */
   SELECT     i.CODE, SUM(i.MEGHk) AS MEG, AVG(i.MABL) AS AvgOfMABL, i.ANBAR, 5 AS kk
   FROM       dbo.HEAD_LST h INNER JOIN dbo.INVO_LST i ON h.TAG = i.TAG AND h.NUMBER = i.NUMBER
   WHERE      i.TAG = 30 AND h.DATE_N <= @Forms___F_MENU_ANBAR___DT2
   GROUP BY   i.CODE, i.ANBAR
   HAVING     (i.ANBAR LIKE @Forms___F_MENU_ANBAR___MANBAR)
' + @tail;

            BEGIN TRY
                EXEC sp_executesql @body;
                PRINT N'AK_MOGO_FR_SUB به‌روز شد.';
            END TRY
            BEGIN CATCH
                PRINT N'⚠ AK_MOGO_FR_SUB به‌روز نشد: ' + ERROR_MESSAGE();
            END CATCH
        END
    END
END
GO

/* ── ۹) AK_MOGO_AVL_KOL_SUB — ورود ── */
DECLARE @tail9 NVARCHAR(MAX), @body9 NVARCHAR(MAX), @cut9 INT;

IF OBJECT_ID('dbo.AK_MOGO_AVL_KOL_SUB','IF') IS NOT NULL
BEGIN
    SET @body9 = OBJECT_DEFINITION(OBJECT_ID('dbo.AK_MOGO_AVL_KOL_SUB'));

    IF @body9 LIKE '%TAG = 30%'
        PRINT N'AK_MOGO_AVL_KOL_SUB از قبل TAG=30 را می‌شناسد.';
    ELSE IF @body9 NOT LIKE '%@Forms___F_MENU_ANBAR___MANBAR%'
        PRINT N'⚠ AK_MOGO_AVL_KOL_SUB تعریف غیرمنتظره دارد — دست نخورد.';
    ELSE
    BEGIN
        SET @body9 = REPLACE(@body9, 'CREATE FUNCTION', 'ALTER FUNCTION');
        SET @cut9 = LEN(@body9) - CHARINDEX(')', REVERSE(@body9));

        IF @cut9 <= 0
            PRINT N'⚠ AK_MOGO_AVL_KOL_SUB ساختار غیرمنتظره دارد — دست نخورد.';
        ELSE
        BEGIN
            SET @tail9 = SUBSTRING(@body9, @cut9 + 1, LEN(@body9));
            SET @body9 = LEFT(@body9, @cut9) + N'
   UNION
   /* تبدیل کالا — سمت ورود (کالا و انبار مقصد) */
   SELECT     i.N_RASID, SUM(i.MEGH_MAR) AS MEG, SUM(i.MABL_K) AS SumOfMABL_K,
              CAST(i.ANBARF AS INT), 4 AS AA
   FROM       dbo.HEAD_LST h INNER JOIN dbo.INVO_LST i ON h.TAG = i.TAG AND h.NUMBER = i.NUMBER
   WHERE      i.TAG = 30 AND h.DATE_N <= @Forms___F_MENU_ANBAR___DT2
              AND i.N_RASID IS NOT NULL AND i.ANBARF IS NOT NULL AND i.MEGH_MAR > 0
   GROUP BY   i.N_RASID, CAST(i.ANBARF AS INT)
   HAVING     (CAST(i.ANBARF AS INT) LIKE @Forms___F_MENU_ANBAR___MANBAR)
' + @tail9;

            BEGIN TRY
                EXEC sp_executesql @body9;
                PRINT N'AK_MOGO_AVL_KOL_SUB به‌روز شد.';
            END TRY
            BEGIN CATCH
                PRINT N'⚠ AK_MOGO_AVL_KOL_SUB به‌روز نشد: ' + ERROR_MESSAGE();
            END CATCH
        END
    END
END
GO

/* ── ۱۰) MOG_FR_A_sub — خروج، با ارزش ──

   فرمولِ ارزشِ این تابع SUM(AVRAGE*MEGHk - ISNULL(AVRAGE2,0)*MEGH_MAR)
   است، یعنی مرجوعی را از خروج کم می‌کند. روی برگه‌ی تبدیل MEGH_MAR
   مرجوعی نیست، پس شاخه‌ی ما فقط AVRAGE*MEGHk را می‌دهد.

   سمتِ ورودِ همین فرم از AK_MOGO_AVL_KOL_SUB می‌آید که بالاتر اصلاح
   شد. */
DECLARE @tailA NVARCHAR(MAX), @bodyA NVARCHAR(MAX), @cutA INT;

IF OBJECT_ID('dbo.MOG_FR_A_sub','IF') IS NOT NULL
BEGIN
    SET @bodyA = OBJECT_DEFINITION(OBJECT_ID('dbo.MOG_FR_A_sub'));

    IF @bodyA LIKE '%TAG = 30%'
        PRINT N'MOG_FR_A_sub از قبل TAG=30 را می‌شناسد.';
    ELSE IF @bodyA NOT LIKE '%@FORMS___F_MENU_ANBAR_TARAZ___DT2%'
        PRINT N'⚠ MOG_FR_A_sub تعریف غیرمنتظره دارد — دست نخورد.';
    ELSE
    BEGIN
        SET @bodyA = REPLACE(@bodyA, 'CREATE FUNCTION', 'ALTER FUNCTION');
        SET @cutA = LEN(@bodyA) - CHARINDEX(')', REVERSE(@bodyA));

        IF @cutA <= 0
            PRINT N'⚠ MOG_FR_A_sub ساختار غیرمنتظره دارد — دست نخورد.';
        ELSE
        BEGIN
            SET @tailA = SUBSTRING(@bodyA, @cutA + 1, LEN(@bodyA));
            SET @bodyA = LEFT(@bodyA, @cutA) + N'
 UNION
 /* تبدیل کالا — سمت خروج */
 SELECT     i.ANBAR, i.CODE, SUM(i.MEGHk) AS MEG, SUM(i.AVRAGE * i.MEGHk) AS avgofmabl
 FROM       dbo.HEAD_LST h INNER JOIN dbo.INVO_LST i ON h.TAG = i.TAG AND h.NUMBER = i.NUMBER
 WHERE      i.TAG = 30 AND h.DATE_N <= @FORMS___F_MENU_ANBAR_TARAZ___DT2
 GROUP BY   i.ANBAR, i.CODE
' + @tailA;

            BEGIN TRY
                EXEC sp_executesql @bodyA;
                PRINT N'MOG_FR_A_sub به‌روز شد.';
            END TRY
            BEGIN CATCH
                PRINT N'⚠ MOG_FR_A_sub به‌روز نشد: ' + ERROR_MESSAGE();
            END CATCH
        END
    END
END
GO

PRINT N'ویوهای موجودی، کارت کالا و تراز انبار: TAG=30 بررسی شد.';
GO
";
            TryExecuteCostCloseBatch(db, legacyViewsTag30,
                "ويوهاي موجودي - TAG=30",
                "اسکريپت 42-legacy-views-tag30.sql را اجرا کنيد.");

            // --- 44-conversion-sanad-nos30.sql ---
            string conversionSanadNos30 = @"
/* ═══════════════════════════════════════════════════════════════════
   سند تبدیل کالا (TAG=30): نوع سند ۱۰ ← ۳۰

   ── چرا ──
   سند برگه‌ی تبدیل تا امروز با NO_S=10 ثبت می‌شد، که نوعِ سند انتقالی
   است؛ پس در دفتر با سندهای انتقالی قاطی دیده می‌شد. از این به بعد
   ConversionRebuildService با NO_S=30 ثبت می‌کند و این اسکریپت سندهای
   قبلی را هم به ۳۰ می‌برد.

   ── چه سندی عوض می‌شود ──
   فقط سربرگی که یک برگه‌ی TAG=30 به آن اشاره می‌کند *و* هیچ آرتیکلِ
   غیرِ تبدیل رویش نیست — سند انتقالیِ واقعی دست نمی‌خورد.
   اجرای دوباره بی‌اثر است.
   ═══════════════════════════════════════════════════════════════════ */

UPDATE  d
SET     NO_S = 30
FROM    dbo.DEED_HED d
WHERE   d.NO_S = 10
  AND   EXISTS     (SELECT 1 FROM dbo.HEAD_LST h WHERE h.TAG = 30 AND h.N_S = d.N_S)
  AND   NOT EXISTS (SELECT 1 FROM dbo.DEED_DTL x WHERE x.N_S = d.N_S AND ISNULL(x.TAG, 0) <> 30);
GO

PRINT N'سند تبدیل کالا: نوع سند ۳۰ شد.';
GO
";
            TryExecuteCostCloseBatch(db, conversionSanadNos30,
                "نوع سند تبديل کالا (۳۰)",
                "اسکريپت 44-conversion-sanad-nos30.sql را اجرا کنيد.");
        }

        private static void TryExecuteCostCloseBatch(SqlConnection db, string script, string what, string hint)
        {
            try
            {
                ExecuteBatches(db, script);
                Console.WriteLine($"[CostCloseScript] {what} OK.");
            }
            catch (SqlException ex) when (ex.Message.Contains("Invalid object name 'dbo.CC_"))
            {
                Console.WriteLine($"[CostCloseScript] base CC_* tables missing for {what} - {hint}");
            }
        }
    }
}
