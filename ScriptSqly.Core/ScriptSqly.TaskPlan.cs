using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// برنامه کار در کارتابل Safir: مهلت، پیشرفت، برچسب، تاییدکننده، چک لیست و کار تکرارشونده (SAFIR_TASK_PLAN، SAFIR_TASK_CHECK، SAFIR_TASK_RECUR).
        /// متن زیر باید مو‌به‌مو با Server/Database/126-task-plan.sql در مخزن Safir یکی بماند. idempotent است.
        /// </summary>
        private static void TaskPlanScript(SqlConnection db)
        {
            ExecuteBatches(db, TaskPlanSql);
        }

        private const string TaskPlanSql = @"/* ═══════════════════════════════════════════════════════════════════
   برنامه کار در کارتابل اتوماسیون Safir (/automation/tasks، Server/Automation/TaskPlanStore).

   جدول TASKS مال نرم افزار ویندوزی است و دست نمی خورد؛ هر چه سفیر به یک کار اضافه می کند
   در این جدول های کناری است و کار بی ردیف کناری همان کار قدیمی است.

   SAFIR_TASK_PLAN   — یک ردیف برای هر کار (TaskId = TASKS.IDNUM):
                       DueDate مهلت انجام (شمسی ۸ رقمی)، Progress درصد پیشرفت (۰ تا ۱۰۰)،
                       Tags برچسب ها (با ویرگول)، ApproverId تاییدکننده (SALA_DTL.IDD)،
                       ApprovedBy/ApprovedAtUtc تایید، ApprovalTaskId کار «تایید» ساخته شده برای
                       تاییدکننده، ApprovalOf (در ردیف همان کار تایید) شماره کار اصلی،
                       RecurId کار تکرارشونده ای که این کار را ساخته، DueNotified اعلان سررسید
                       فرستاده شده است.
   SAFIR_TASK_CHECK  — چک لیست هر کار: عنوان، انجام شد، ترتیب.
   SAFIR_TASK_RECUR  — کار تکرارشونده: الگوی کار (مجری، شرح، اولویت، گیرنده، تاییدکننده،
                       برچسب ها، چک لیست با یک خط برای هر قلم)، Freq ۱ روزانه، ۲ هفتگی، ۳ ماهانه،
                       هر EveryN بار، NextDate تاریخ ساخت بعدی، DueDays مهلت بعد از ساخت.
                       ساختن کار را TaskPlanWorker انجام می دهد.

   فرم تازه ای ندارد: هر کس کار را می بیند برنامه اش را هم می بیند. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.SAFIR_TASK_RECUR', N'U') IS NULL
CREATE TABLE dbo.SAFIR_TASK_RECUR (
    Id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_SAFIR_TASK_RECUR PRIMARY KEY,
    Personel       INT            NOT NULL,              -- مجری، SALA_DTL.IDD
    TaskText       NVARCHAR(4000) NOT NULL,
    Priority       INT            NOT NULL CONSTRAINT DF_SAFIR_TASK_RECUR_Priority DEFAULT 2,
    CompCod        NVARCHAR(50)   NOT NULL,              -- گیرنده (مثل TASKS.COMP_COD)
    ApproverId     INT            NULL,
    Tags           NVARCHAR(300)  NULL,
    Checklist      NVARCHAR(MAX)  NULL,                  -- یک خط برای هر قلم
    Freq           TINYINT        NOT NULL,              -- ۱ روزانه، ۲ هفتگی، ۳ ماهانه
    EveryN         INT            NOT NULL CONSTRAINT DF_SAFIR_TASK_RECUR_EveryN DEFAULT 1,
    NextDate       BIGINT         NOT NULL,              -- شمسی ۸ رقمی
    DueDays        INT            NULL,
    Active         BIT            NOT NULL CONSTRAINT DF_SAFIR_TASK_RECUR_Active DEFAULT 1,
    LastTaskId     BIGINT         NULL,
    CreatedBy      INT            NOT NULL,
    CreatedByName  NVARCHAR(100)  NULL,
    CreatedAtUtc   DATETIME2      NOT NULL CONSTRAINT DF_SAFIR_TASK_RECUR_Created DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_SAFIR_TASK_RECUR_Freq CHECK (Freq IN (1, 2, 3)),
    CONSTRAINT CK_SAFIR_TASK_RECUR_EveryN CHECK (EveryN BETWEEN 1 AND 365)
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_TASK_RECUR_Next' AND object_id = OBJECT_ID(N'dbo.SAFIR_TASK_RECUR'))
    CREATE INDEX IX_SAFIR_TASK_RECUR_Next ON dbo.SAFIR_TASK_RECUR (Active, NextDate);
GO

IF OBJECT_ID(N'dbo.SAFIR_TASK_PLAN', N'U') IS NULL
CREATE TABLE dbo.SAFIR_TASK_PLAN (
    TaskId         BIGINT         NOT NULL CONSTRAINT PK_SAFIR_TASK_PLAN PRIMARY KEY,
    DueDate        BIGINT         NULL,
    Progress       TINYINT        NULL,
    Tags           NVARCHAR(300)  NULL,
    ApproverId     INT            NULL,
    ApprovedBy     INT            NULL,
    ApprovedAtUtc  DATETIME2      NULL,
    ApprovalTaskId BIGINT         NULL,
    ApprovalOf     BIGINT         NULL,
    RecurId        INT            NULL,
    DueNotified    BIT            NOT NULL CONSTRAINT DF_SAFIR_TASK_PLAN_DueNotified DEFAULT 0,
    UpdatedBy      INT            NULL,
    UpdatedAtUtc   DATETIME2      NOT NULL CONSTRAINT DF_SAFIR_TASK_PLAN_Updated DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_SAFIR_TASK_PLAN_Progress CHECK (Progress IS NULL OR Progress <= 100)
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_TASK_PLAN_Due' AND object_id = OBJECT_ID(N'dbo.SAFIR_TASK_PLAN'))
    CREATE INDEX IX_SAFIR_TASK_PLAN_Due ON dbo.SAFIR_TASK_PLAN (DueDate) INCLUDE (DueNotified) WHERE DueDate IS NOT NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_TASK_PLAN_Approver' AND object_id = OBJECT_ID(N'dbo.SAFIR_TASK_PLAN'))
    CREATE INDEX IX_SAFIR_TASK_PLAN_Approver ON dbo.SAFIR_TASK_PLAN (ApproverId) WHERE ApproverId IS NOT NULL AND ApprovedAtUtc IS NULL;
GO

IF OBJECT_ID(N'dbo.SAFIR_TASK_CHECK', N'U') IS NULL
CREATE TABLE dbo.SAFIR_TASK_CHECK (
    Id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_SAFIR_TASK_CHECK PRIMARY KEY,
    TaskId         BIGINT         NOT NULL,
    Title          NVARCHAR(300)  NOT NULL,
    Done           BIT            NOT NULL CONSTRAINT DF_SAFIR_TASK_CHECK_Done DEFAULT 0,
    Ord            INT            NOT NULL CONSTRAINT DF_SAFIR_TASK_CHECK_Ord DEFAULT 0,
    DoneBy         INT            NULL,
    DoneAtUtc      DATETIME2      NULL
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_TASK_CHECK_Task' AND object_id = OBJECT_ID(N'dbo.SAFIR_TASK_CHECK'))
    CREATE INDEX IX_SAFIR_TASK_CHECK_Task ON dbo.SAFIR_TASK_CHECK (TaskId, Ord, Id);
GO

PRINT N'کارتابل: جدول های SAFIR_TASK_PLAN، SAFIR_TASK_CHECK و SAFIR_TASK_RECUR آماده شدند.';
GO
";
    }
}
