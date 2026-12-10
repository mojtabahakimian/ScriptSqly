using Dapper;
using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// منابع انسانی فراتر از حقوق در Safir: جذب و استخدام، ارزیابی عملکرد و آموزش (PAY2_HR_*، فرم PAY2_HR).
        /// متن زیر باید مو‌به‌مو با Server/Database/111-pay2-hr.sql در مخزن Safir یکی بماند.
        /// </summary>
        private static void Pay2HrScript(SqlConnection db)
        {
            // بدون جدول‌های حقوق، درجِ شاخص‌های پیش‌فرض با خطای 208 کلِ ارتقا را متوقف می‌کند (شرطِ OBJECT_ID داخلِ همان
            // دسته جلوی کامپایل را نمی‌گیرد).
            if (db.ExecuteScalar<int>("SELECT CASE WHEN OBJECT_ID(N'dbo.PAY2_EMPLOYEE', N'U') IS NULL OR OBJECT_ID(N'dbo.PAY2_WORKSHOP', N'U') IS NULL THEN 0 ELSE 1 END") == 0)
                return;
            ExecuteBatches(db, Pay2HrSql);
        }

        private const string Pay2HrSql = @"/* ═══════════════════════════════════════════════════════════════════
   منابع انسانی (فقط سفیر): جذب و استخدام، ارزیابی عملکرد و آموزش پرسنل، در زبانه‌ی «منابع انسانی» ِ حقوق و دستمزد
   (Server/Controllers/Pay2HrController.cs).

   PAY2_HR_VACANCY      — درخواستِ جذب (آگهی) در یک کارگاه: عنوان، شغل، تعداد، تاریخِ باز و بسته شدن، وضعیت.
   PAY2_HR_CANDIDATE    — متقاضیِ هر درخواست و مرحله‌اش؛ متقاضیِ «استخدام شد» به ردیفِ PAY2_EMPLOYEE ِ همان کارگاه وصل می‌شود.
   PAY2_HR_EVAL_CRIT    — شاخص‌های ارزیابی با وزن (برای همه‌ی کارگاه‌ها). شش شاخصِ پیش‌فرض فقط وقتی جدول خالی است درج می‌شود.
   PAY2_HR_EVAL         — هر ارزیابیِ یک پرسنل در یک دوره (مثلاً «۱۴۰۵ نیمه اول») با امتیازِ کل از ۱۰۰.
   PAY2_HR_EVAL_SCORE   — امتیازِ ۱ تا ۵ ِ هر شاخص؛ عنوان و وزنِ شاخص در همان لحظه کپی می‌شود تا عوض کردنِ شاخص ارزیابیِ قبلی را عوض نکند.
   PAY2_HR_COURSE       — دوره‌ی آموزشی در یک کارگاه: عنوان، برگزارکننده، تاریخ، ساعت، هزینه.
   PAY2_HR_COURSE_EMP   — شرکت‌کنندگانِ دوره: حضور، نمره و شماره‌ی گواهی.

   • فرمِ PAY2_HR «منابع انسانی (جذب، ارزیابی، آموزش)»: «مشاهده» = دیدن، «ورود» = ثبت، «اصلاح» = ویرایش و شاخص‌ها،
     «حذف» = حذف. مثلِ بقیه‌ی فرم‌های حقوق پشتِ ACL_ENFORCE است؛ هر کاربر همان مجوزهای PAY2_EMPLOYEE ِ خودش را
     می‌گیرد (کسی که پرونده‌ی پرسنل را دارد این را هم دارد).
   • جدول‌های پرسنل با ON DELETE CASCADE به PAY2_EMPLOYEE وصل‌اند تا حذفِ پرسنل (اگر مجاز باشد) گیر نکند.
   هیچ جدولِ موجودی دست نمی‌خورد و نرم‌افزار ویندوزی این جدول‌ها را نمی‌خواند. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.PAY2_EMPLOYEE', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.PAY2_WORKSHOP', N'U') IS NOT NULL
BEGIN
    IF OBJECT_ID(N'dbo.PAY2_HR_VACANCY', N'U') IS NULL
        CREATE TABLE dbo.PAY2_HR_VACANCY (
            VAC_ID      INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PAY2_HR_VACANCY PRIMARY KEY,
            WS_ID       INT            NOT NULL CONSTRAINT FK_PAY2_HR_VACANCY_WS REFERENCES dbo.PAY2_WORKSHOP(WS_ID),
            TITLE       NVARCHAR(100)  NOT NULL,
            JOB_ID      INT            NULL,
            HEADCOUNT   SMALLINT       NOT NULL CONSTRAINT DF_PAY2_HR_VACANCY_HEAD DEFAULT 1 CONSTRAINT CK_PAY2_HR_VACANCY_HEAD CHECK (HEADCOUNT BETWEEN 1 AND 999),
            OPEN_DATE   BIGINT         NOT NULL,
            CLOSE_DATE  BIGINT         NULL,
            STATUS      TINYINT        NOT NULL CONSTRAINT DF_PAY2_HR_VACANCY_STATUS DEFAULT 1 CONSTRAINT CK_PAY2_HR_VACANCY_STATUS CHECK (STATUS BETWEEN 1 AND 3),
            NOTES       NVARCHAR(500)  NULL,
            CRT         DATETIME       NOT NULL CONSTRAINT DF_PAY2_HR_VACANCY_CRT DEFAULT GETDATE(),
            [UID]       INT            NULL
        );

    IF OBJECT_ID(N'dbo.PAY2_HR_CANDIDATE', N'U') IS NULL
        CREATE TABLE dbo.PAY2_HR_CANDIDATE (
            CAND_ID         INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PAY2_HR_CANDIDATE PRIMARY KEY,
            VAC_ID          INT            NOT NULL CONSTRAINT FK_PAY2_HR_CANDIDATE_VAC REFERENCES dbo.PAY2_HR_VACANCY(VAC_ID) ON DELETE CASCADE,
            FULL_NAME       NVARCHAR(100)  NOT NULL,
            MOBILE          NVARCHAR(15)   NULL,
            NATIONAL_CODE   NVARCHAR(10)   NULL,
            EDU_TEXT        NVARCHAR(100)  NULL,
            APPLY_DATE      BIGINT         NOT NULL,
            INTERVIEW_DATE  BIGINT         NULL,
            STAGE           TINYINT        NOT NULL CONSTRAINT DF_PAY2_HR_CANDIDATE_STAGE DEFAULT 1 CONSTRAINT CK_PAY2_HR_CANDIDATE_STAGE CHECK (STAGE BETWEEN 1 AND 7),
            SCORE           TINYINT        NULL CONSTRAINT CK_PAY2_HR_CANDIDATE_SCORE CHECK (SCORE BETWEEN 0 AND 100),
            EMP_ID          INT            NULL CONSTRAINT FK_PAY2_HR_CANDIDATE_EMP REFERENCES dbo.PAY2_EMPLOYEE(EMP_ID) ON DELETE SET NULL,
            NOTES           NVARCHAR(500)  NULL,
            CRT             DATETIME       NOT NULL CONSTRAINT DF_PAY2_HR_CANDIDATE_CRT DEFAULT GETDATE(),
            [UID]           INT            NULL
        );

    IF OBJECT_ID(N'dbo.PAY2_HR_EVAL_CRIT', N'U') IS NULL
        CREATE TABLE dbo.PAY2_HR_EVAL_CRIT (
            CRIT_ID     INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PAY2_HR_EVAL_CRIT PRIMARY KEY,
            TITLE       NVARCHAR(100)  NOT NULL,
            WEIGHT      TINYINT        NOT NULL CONSTRAINT CK_PAY2_HR_EVAL_CRIT_WEIGHT CHECK (WEIGHT BETWEEN 1 AND 100),
            SORT_ORDER  SMALLINT       NOT NULL CONSTRAINT DF_PAY2_HR_EVAL_CRIT_SORT DEFAULT 100,
            IS_ACTIVE   BIT            NOT NULL CONSTRAINT DF_PAY2_HR_EVAL_CRIT_ACTIVE DEFAULT 1,
            CRT         DATETIME       NOT NULL CONSTRAINT DF_PAY2_HR_EVAL_CRIT_CRT DEFAULT GETDATE(),
            [UID]       INT            NULL
        );

    IF OBJECT_ID(N'dbo.PAY2_HR_EVAL', N'U') IS NULL
        CREATE TABLE dbo.PAY2_HR_EVAL (
            EVAL_ID         INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PAY2_HR_EVAL PRIMARY KEY,
            EMP_ID          INT            NOT NULL CONSTRAINT FK_PAY2_HR_EVAL_EMP REFERENCES dbo.PAY2_EMPLOYEE(EMP_ID) ON DELETE CASCADE,
            PERIOD_TITLE    NVARCHAR(50)   NOT NULL,
            EVAL_DATE       BIGINT         NOT NULL,
            EVALUATOR       NVARCHAR(100)  NULL,
            TOTAL_SCORE     DECIMAL(5,1)   NOT NULL,
            STRENGTHS       NVARCHAR(500)  NULL,
            IMPROVEMENTS    NVARCHAR(500)  NULL,
            CRT             DATETIME       NOT NULL CONSTRAINT DF_PAY2_HR_EVAL_CRT DEFAULT GETDATE(),
            [UID]           INT            NULL,
            CONSTRAINT UQ_PAY2_HR_EVAL_EMP_PERIOD UNIQUE (EMP_ID, PERIOD_TITLE)
        );

    IF OBJECT_ID(N'dbo.PAY2_HR_EVAL_SCORE', N'U') IS NULL
        CREATE TABLE dbo.PAY2_HR_EVAL_SCORE (
            EVAL_ID     INT            NOT NULL CONSTRAINT FK_PAY2_HR_EVAL_SCORE_EVAL REFERENCES dbo.PAY2_HR_EVAL(EVAL_ID) ON DELETE CASCADE,
            CRIT_ID     INT            NOT NULL,
            CRIT_TITLE  NVARCHAR(100)  NOT NULL,
            WEIGHT      TINYINT        NOT NULL,
            SCORE       TINYINT        NOT NULL CONSTRAINT CK_PAY2_HR_EVAL_SCORE_SCORE CHECK (SCORE BETWEEN 1 AND 5),
            CONSTRAINT PK_PAY2_HR_EVAL_SCORE PRIMARY KEY (EVAL_ID, CRIT_ID)
        );

    IF OBJECT_ID(N'dbo.PAY2_HR_COURSE', N'U') IS NULL
        CREATE TABLE dbo.PAY2_HR_COURSE (
            COURSE_ID   INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PAY2_HR_COURSE PRIMARY KEY,
            WS_ID       INT            NOT NULL CONSTRAINT FK_PAY2_HR_COURSE_WS REFERENCES dbo.PAY2_WORKSHOP(WS_ID),
            TITLE       NVARCHAR(150)  NOT NULL,
            PROVIDER    NVARCHAR(100)  NULL,
            START_DATE  BIGINT         NOT NULL,
            END_DATE    BIGINT         NULL,
            HOURS       DECIMAL(6,1)   NOT NULL CONSTRAINT CK_PAY2_HR_COURSE_HOURS CHECK (HOURS > 0 AND HOURS <= 9999),
            COST        BIGINT         NOT NULL CONSTRAINT DF_PAY2_HR_COURSE_COST DEFAULT 0 CONSTRAINT CK_PAY2_HR_COURSE_COST CHECK (COST >= 0),
            NOTES       NVARCHAR(500)  NULL,
            CRT         DATETIME       NOT NULL CONSTRAINT DF_PAY2_HR_COURSE_CRT DEFAULT GETDATE(),
            [UID]       INT            NULL
        );

    IF OBJECT_ID(N'dbo.PAY2_HR_COURSE_EMP', N'U') IS NULL
        CREATE TABLE dbo.PAY2_HR_COURSE_EMP (
            COURSE_ID   INT            NOT NULL CONSTRAINT FK_PAY2_HR_COURSE_EMP_COURSE REFERENCES dbo.PAY2_HR_COURSE(COURSE_ID) ON DELETE CASCADE,
            EMP_ID      INT            NOT NULL CONSTRAINT FK_PAY2_HR_COURSE_EMP_EMP REFERENCES dbo.PAY2_EMPLOYEE(EMP_ID) ON DELETE CASCADE,
            ATTENDED    BIT            NOT NULL CONSTRAINT DF_PAY2_HR_COURSE_EMP_ATT DEFAULT 1,
            SCORE       TINYINT        NULL CONSTRAINT CK_PAY2_HR_COURSE_EMP_SCORE CHECK (SCORE BETWEEN 0 AND 100),
            CERT_NO     NVARCHAR(50)   NULL,
            CONSTRAINT PK_PAY2_HR_COURSE_EMP PRIMARY KEY (COURSE_ID, EMP_ID)
        );

    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.PAY2_HR_VACANCY') AND name = N'IX_PAY2_HR_VACANCY_WS')
        CREATE INDEX IX_PAY2_HR_VACANCY_WS ON dbo.PAY2_HR_VACANCY(WS_ID, STATUS);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.PAY2_HR_CANDIDATE') AND name = N'IX_PAY2_HR_CANDIDATE_VAC')
        CREATE INDEX IX_PAY2_HR_CANDIDATE_VAC ON dbo.PAY2_HR_CANDIDATE(VAC_ID, STAGE);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.PAY2_HR_EVAL') AND name = N'IX_PAY2_HR_EVAL_DATE')
        CREATE INDEX IX_PAY2_HR_EVAL_DATE ON dbo.PAY2_HR_EVAL(EVAL_DATE, EMP_ID);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.PAY2_HR_COURSE') AND name = N'IX_PAY2_HR_COURSE_WS')
        CREATE INDEX IX_PAY2_HR_COURSE_WS ON dbo.PAY2_HR_COURSE(WS_ID, START_DATE);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.PAY2_HR_COURSE_EMP') AND name = N'IX_PAY2_HR_COURSE_EMP_EMP')
        CREATE INDEX IX_PAY2_HR_COURSE_EMP_EMP ON dbo.PAY2_HR_COURSE_EMP(EMP_ID);
END;
GO

IF OBJECT_ID(N'dbo.PAY2_HR_EVAL_CRIT', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM dbo.PAY2_HR_EVAL_CRIT)
    INSERT INTO dbo.PAY2_HR_EVAL_CRIT (TITLE, WEIGHT, SORT_ORDER) VALUES
        (N'کیفیت کار', 30, 10),
        (N'کمیت و سرعت انجام کار', 20, 20),
        (N'نظم و انضباط', 15, 30),
        (N'همکاری و کار گروهی', 15, 40),
        (N'ابتکار و یادگیری', 10, 50),
        (N'رعایت ایمنی و مقررات', 10, 60);
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'PAY2_HR')
BEGIN
    DECLARE @Grp INT = ISNULL((SELECT TOP 1 GRP FROM [dbo].[TFORMS] WHERE FORMNAME = N'PAY2_EMPLOYEE'), 9);
    INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'PAY2_HR', N'منابع انسانی (جذب، ارزیابی، آموزش)', 3, @Grp,
            (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());
END;
GO

-- هر کاربر همان مجوزهای «پرونده پرسنل» (PAY2_EMPLOYEE) ِ خودش را می‌گیرد؛ کاربری که ردیف ندارد با صفر ساخته می‌شود.
IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SAL_CHEK]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SALA_DTL]', N'U') IS NOT NULL
BEGIN
    INSERT INTO [dbo].[SAL_CHEK] (USERCO, [OBJECT], RUN, SEE, INP, UPD, DEL, CRT)
    SELECT D.IDD, F.IDH,
           ISNULL(E.RUN, 0), ISNULL(E.SEE, 0), ISNULL(E.INP, 0), ISNULL(E.UPD, 0), ISNULL(E.DEL, 0), GETDATE()
    FROM [dbo].[SALA_DTL] D
    CROSS JOIN [dbo].[TFORMS] F
    OUTER APPLY (
        SELECT TOP 1 SC.RUN, SC.SEE, SC.INP, SC.UPD, SC.DEL
        FROM [dbo].[SAL_CHEK] SC
        JOIN [dbo].[TFORMS] EF ON EF.IDH = SC.[OBJECT] AND EF.FORMNAME = N'PAY2_EMPLOYEE'
        WHERE SC.USERCO = D.IDD
    ) E
    WHERE F.FORMNAME = N'PAY2_HR'
      AND D.IDD IS NOT NULL
      AND NOT EXISTS (
          SELECT 1 FROM [dbo].[SAL_CHEK] X
          WHERE X.USERCO = D.IDD AND X.[OBJECT] = F.IDH
      );
END;
GO

PRINT N'منابع انسانی: جدول‌های PAY2_HR_* و فرم PAY2_HR آماده شد.';
GO";
    }
}
