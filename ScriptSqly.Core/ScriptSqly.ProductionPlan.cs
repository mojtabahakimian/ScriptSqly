using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// برنامه‌ریزی تولید (MRP) و ظرفیت خط در سفیر: MRP_WORKCENTER، MRP_PLAN، MRP_PLAN_LINE و فرمِ PROD_PLAN.
        ///
        /// متن زیر باید مو‌به‌مو با Server/Database/113-production-plan.sql در مخزن Safir یکی بماند
        /// (آزمونِ MrpTests.Migration_matches_the_ScriptSqly_copy_and_is_registered همین را می‌سنجد).
        /// idempotent است.
        /// </summary>
        private static void ProductionPlanScript(SqlConnection db)
        {
            ExecuteBatches(db, ProductionPlanSql);
        }

        private const string ProductionPlanSql = @"/* ═══════════════════════════════════════════════════════════════════
   برنامه‌ریزی تولید (MRP) و ظرفیت خط — فقط مستر کارکت

   • MRP_WORKCENTER: خط یا ماشینِ تولید با ظرفیتش: ساعتِ کار در روز، روزهای کاری در هفته (۷ همه، ۶ بی جمعه، ۵ بی پنجشنبه
     و جمعه) و راندمان (درصد). ACTIVE = 0 یعنی دیگر در انتخاب نمی‌آید.
   • MRP_PLAN: برنامه‌ی تولیدِ یک بازه (DATE_FROM..DATE_TO، شمسیِ yyyymmdd). STATUS: 0 پیش‌نویس، 1 قطعی (سطرها قفل)، 2 بسته.
   • MRP_PLAN_LINE: هر سطر یک محصول با مقدار (واحدِ اصلیِ کالا، مثلِ INVO_LST.MEGHk)، فرمولِ اختیاری (HEAD_MANF.FNUMB؛
     خالی = فرمولِ همان ماه یا آخرین فرمولِ کالا)، خطِ تولیدِ اختیاری و تاریخِ تحویلِ اختیاری.
   نیازمندیِ مواد، بارِ ظرفیت و پیشرفت ذخیره نمی‌شوند؛ هر بار از فرمول‌ها (HEAD_MANF/DTL_MANF)، موجودی (AK_MOGO_AVL_KOL −
   AK_MOGO_FR) و برگه‌های ورودِ کالای ساخته‌شده (INVO_LST.TAG = 9) حساب می‌شوند. جدولِ WPF دست نمی‌خورد.
   • TFORMS: فرمِ PROD_PLAN؛ مجوزِ هر کاربر همان مجوزش روی «ایجاد فرمول ساخت» (HEAD_MANF). ردیفِ موجود دست نمی‌خورد.
   idempotent است. نکته: عمداً هیچ «USE <database>» اینجا نیست.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'[dbo].[MRP_WORKCENTER]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[MRP_WORKCENTER] (
        [ID]         INT IDENTITY(1,1) NOT NULL,
        [NAME]       NVARCHAR(100)  NOT NULL,
        [HOURS_DAY]  DECIMAL(5,2)   NOT NULL CONSTRAINT [DF_MRP_WORKCENTER_HOURS_DAY] DEFAULT (8),
        [DAYS_WEEK]  TINYINT        NOT NULL CONSTRAINT [DF_MRP_WORKCENTER_DAYS_WEEK] DEFAULT (6),
        [EFFICIENCY] TINYINT        NOT NULL CONSTRAINT [DF_MRP_WORKCENTER_EFFICIENCY] DEFAULT (100),
        [ACTIVE]     BIT            NOT NULL CONSTRAINT [DF_MRP_WORKCENTER_ACTIVE] DEFAULT (1),
        [TOZIH]      NVARCHAR(200)  NULL,
        [CRT]        DATETIME2(0)   NOT NULL CONSTRAINT [DF_MRP_WORKCENTER_CRT] DEFAULT (SYSDATETIME()),
        [UID]        INT            NULL,
        CONSTRAINT [PK_MRP_WORKCENTER] PRIMARY KEY CLUSTERED ([ID]),
        CONSTRAINT [UQ_MRP_WORKCENTER_NAME] UNIQUE ([NAME])
    );
END
GO

IF OBJECT_ID(N'[dbo].[MRP_PLAN]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[MRP_PLAN] (
        [ID]          INT IDENTITY(1,1) NOT NULL,
        [TITLE]       NVARCHAR(150)  NOT NULL,
        [DATE_FROM]   INT            NOT NULL,
        [DATE_TO]     INT            NOT NULL,
        [STATUS]      TINYINT        NOT NULL CONSTRAINT [DF_MRP_PLAN_STATUS] DEFAULT (0),
        [TOZIH]       NVARCHAR(400)  NULL,
        [CRT_BY]      INT            NULL,
        [CRT_BY_NAME] NVARCHAR(100)  NULL,
        [CRT]         DATETIME2(0)   NOT NULL CONSTRAINT [DF_MRP_PLAN_CRT] DEFAULT (SYSDATETIME()),
        [UPD_AT]      DATETIME2(0)   NULL,
        CONSTRAINT [PK_MRP_PLAN] PRIMARY KEY CLUSTERED ([ID])
    );
END
GO

IF OBJECT_ID(N'[dbo].[MRP_PLAN_LINE]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[MRP_PLAN_LINE] (
        [ID]       INT IDENTITY(1,1) NOT NULL,
        [PLAN_ID]  INT            NOT NULL,
        [CODE]     NVARCHAR(15)   NOT NULL,
        [QTY]      FLOAT          NOT NULL,
        [FNUMB]    INT            NULL,
        [WC_ID]    INT            NULL,
        [DUE_DATE] INT            NULL,
        [TOZIH]    NVARCHAR(200)  NULL,
        CONSTRAINT [PK_MRP_PLAN_LINE] PRIMARY KEY CLUSTERED ([ID]),
        CONSTRAINT [FK_MRP_PLAN_LINE_PLAN] FOREIGN KEY ([PLAN_ID]) REFERENCES [dbo].[MRP_PLAN] ([ID]) ON DELETE CASCADE,
        CONSTRAINT [FK_MRP_PLAN_LINE_WC] FOREIGN KEY ([WC_ID]) REFERENCES [dbo].[MRP_WORKCENTER] ([ID])
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_MRP_PLAN_LINE_PLAN' AND object_id = OBJECT_ID(N'[dbo].[MRP_PLAN_LINE]'))
    CREATE INDEX [IX_MRP_PLAN_LINE_PLAN] ON [dbo].[MRP_PLAN_LINE] ([PLAN_ID]) INCLUDE ([CODE], [QTY], [FNUMB], [WC_ID]);
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'PROD_PLAN')
BEGIN
    DECLARE @Grp int = ISNULL((SELECT TOP 1 GRP FROM [dbo].[TFORMS] WHERE FORMNAME = N'HEAD_MANF'), 3);
    INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'PROD_PLAN', N'برنامه ريزي توليد و نيازمندي مواد (MRP)', 3, @Grp, (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());

    IF OBJECT_ID(N'[dbo].[SAL_CHEK]', N'U') IS NOT NULL
        INSERT INTO [dbo].[SAL_CHEK] (USERCO, [OBJECT], RUN, SEE, INP, UPD, DEL, CRT)
        SELECT s.USERCO, f.IDH, s.RUN, s.SEE, s.INP, s.UPD, s.DEL, GETDATE()
        FROM [dbo].[SAL_CHEK] s
        JOIN [dbo].[TFORMS] fs ON fs.IDH = s.[OBJECT] AND fs.FORMNAME = N'HEAD_MANF'
        CROSS JOIN [dbo].[TFORMS] f
        WHERE f.FORMNAME = N'PROD_PLAN'
          AND NOT EXISTS (SELECT 1 FROM [dbo].[SAL_CHEK] e WHERE e.USERCO = s.USERCO AND e.[OBJECT] = f.IDH);
END
GO
";
    }
}
