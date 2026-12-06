using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// صورتجلسه Safir: جلسه، حاضران با امضای الکترونیک و مصوبات متصل به کارتابل (SAFIR_MEETING، SAFIR_MEETING_MEMBER، SAFIR_MEETING_ITEM و فرم MEETING).
        /// متن زیر باید مو‌به‌مو با Server/Database/127-meetings.sql در مخزن Safir یکی بماند. idempotent است.
        /// </summary>
        private static void MeetingsScript(SqlConnection db)
        {
            ExecuteBatches(db, MeetingsSql);
        }

        private const string MeetingsSql = @"/* ═══════════════════════════════════════════════════════════════════
   صورتجلسه Safir (/meetings، Server/Meetings/MeetingService).

   SAFIR_MEETING         — هر ردیف یک جلسه: عنوان، تاریخ (شمسی ۸ رقمی)، ساعت شروع و پایان
                           (hhmm)، محل، رئیس و دبیر جلسه (SALA_DTL.IDD)، دستور جلسه، شرح
                           مذاکرات و گیرنده اختیاری (CUST_HESAB.hes، پرونده مشتری).
                           وضعیت: ۰ پیش نویس، ۱ نهایی (قفل). ContentHash اثر انگشت SHA-256 متن،
                           حاضران و مصوبات در لحظه نهایی شدن است (MeetingRules.ContentHash).
   SAFIR_MEETING_MEMBER  — حاضران و غایبان: همکار (UserId) یا مهمان بیرونی (GuestName)؛
                           امضای الکترونیک هر همکار حاضر بعد از نهایی شدن (SignedAtUtc، SignHash).
   SAFIR_MEETING_ITEM    — مصوبات: متن، مسئول اجرا، مهلت. با نهایی شدن برای هر مصوبه ای که
                           مسئول دارد یک کار در کارتابل اتوماسیون ساخته می شود (TaskId؛ TASKS.skid = 902).

   فرم MEETING «صورتجلسه» در TFORMS/SAL_CHEK: SEE دیدن همه جلسه ها، INP ثبت جلسه،
   UPD اصلاح جلسه دیگران و نهایی کردن، DEL حذف پیش نویس. بی مجوز هم هر کس جلسه هایی را
   که رئیس، دبیر، عضو یا ثبت کننده آن است می بیند. مجوز اولیه از فرم «تعیین سطح دسترسی»
   (F_USER_PERMITION FORMS) کپی می شود و ردیف موجود SAL_CHEK هرگز دوباره نوشته نمی شود.

   نرم افزار ویندوزی این جدول ها را نمی خواند. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.SAFIR_MEETING', N'U') IS NULL
CREATE TABLE dbo.SAFIR_MEETING (
    Id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_SAFIR_MEETING PRIMARY KEY,
    Title          NVARCHAR(300)  NOT NULL,
    MeetDate       BIGINT         NOT NULL,
    StartTime      INT            NULL,
    EndTime        INT            NULL,
    Place          NVARCHAR(200)  NULL,
    ChairId        INT            NULL,
    SecretaryId    INT            NULL,
    Agenda         NVARCHAR(MAX)  NULL,
    Notes          NVARCHAR(MAX)  NULL,
    CompCod        NVARCHAR(50)   NULL,
    Status         TINYINT        NOT NULL CONSTRAINT DF_SAFIR_MEETING_Status DEFAULT 0,
    ContentHash    CHAR(64)       NULL,
    FinalizedBy    INT            NULL,
    FinalizedAtUtc DATETIME2      NULL,
    CreatedBy      INT            NOT NULL,
    CreatedAtUtc   DATETIME2      NOT NULL CONSTRAINT DF_SAFIR_MEETING_Created DEFAULT SYSUTCDATETIME(),
    UpdatedBy      INT            NULL,
    UpdatedAtUtc   DATETIME2      NULL,
    CONSTRAINT CK_SAFIR_MEETING_Status CHECK (Status IN (0, 1))
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_MEETING_Date' AND object_id = OBJECT_ID(N'dbo.SAFIR_MEETING'))
    CREATE INDEX IX_SAFIR_MEETING_Date ON dbo.SAFIR_MEETING (MeetDate DESC, Id DESC);
GO

IF OBJECT_ID(N'dbo.SAFIR_MEETING_MEMBER', N'U') IS NULL
CREATE TABLE dbo.SAFIR_MEETING_MEMBER (
    Id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_SAFIR_MEETING_MEMBER PRIMARY KEY,
    MeetingId      INT            NOT NULL CONSTRAINT FK_SAFIR_MEETING_MEMBER_Meeting REFERENCES dbo.SAFIR_MEETING (Id) ON DELETE CASCADE,
    UserId         INT            NULL,
    GuestName      NVARCHAR(150)  NULL,
    Present        BIT            NOT NULL CONSTRAINT DF_SAFIR_MEETING_MEMBER_Present DEFAULT 1,
    Ord            INT            NOT NULL CONSTRAINT DF_SAFIR_MEETING_MEMBER_Ord DEFAULT 0,
    SignedAtUtc    DATETIME2      NULL,
    SignHash       CHAR(64)       NULL,
    CONSTRAINT CK_SAFIR_MEETING_MEMBER_Who CHECK (UserId IS NOT NULL OR GuestName IS NOT NULL)
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_MEETING_MEMBER_Meeting' AND object_id = OBJECT_ID(N'dbo.SAFIR_MEETING_MEMBER'))
    CREATE INDEX IX_SAFIR_MEETING_MEMBER_Meeting ON dbo.SAFIR_MEETING_MEMBER (MeetingId, Ord, Id);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_MEETING_MEMBER_User' AND object_id = OBJECT_ID(N'dbo.SAFIR_MEETING_MEMBER'))
    CREATE INDEX IX_SAFIR_MEETING_MEMBER_User ON dbo.SAFIR_MEETING_MEMBER (UserId) INCLUDE (MeetingId) WHERE UserId IS NOT NULL;
GO

IF OBJECT_ID(N'dbo.SAFIR_MEETING_ITEM', N'U') IS NULL
CREATE TABLE dbo.SAFIR_MEETING_ITEM (
    Id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_SAFIR_MEETING_ITEM PRIMARY KEY,
    MeetingId      INT            NOT NULL CONSTRAINT FK_SAFIR_MEETING_ITEM_Meeting REFERENCES dbo.SAFIR_MEETING (Id) ON DELETE CASCADE,
    Ord            INT            NOT NULL CONSTRAINT DF_SAFIR_MEETING_ITEM_Ord DEFAULT 0,
    ItemText       NVARCHAR(1000) NOT NULL,
    OwnerId        INT            NULL,
    DueDate        BIGINT         NULL,
    TaskId         BIGINT         NULL
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_MEETING_ITEM_Meeting' AND object_id = OBJECT_ID(N'dbo.SAFIR_MEETING_ITEM'))
    CREATE INDEX IX_SAFIR_MEETING_ITEM_Meeting ON dbo.SAFIR_MEETING_ITEM (MeetingId, Ord, Id);
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
BEGIN
    DECLARE @Grp INT = ISNULL((SELECT TOP 1 GRP FROM [dbo].[TFORMS] WHERE FORMNAME = N'F_USER_PERMITION FORMS'), 1);

    IF NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'MEETING')
        INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
        VALUES (N'MEETING', N'صورتجلسه', 3, @Grp,
                (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());
END;
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SAL_CHEK]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SALA_DTL]', N'U') IS NOT NULL
BEGIN
    DECLARE @AdminId   INT = (SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'F_USER_PERMITION FORMS');
    DECLARE @MeetingId INT = (SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'MEETING');

    IF @MeetingId IS NOT NULL
        INSERT INTO [dbo].[SAL_CHEK] (USERCO, [OBJECT], RUN, SEE, INP, UPD, DEL, CRT)
        SELECT D.IDD, @MeetingId,
               ISNULL(P.RUN, 0), ISNULL(P.SEE, 0), ISNULL(P.INP, 0), ISNULL(P.UPD, 0), ISNULL(P.DEL, 0),
               GETDATE()
        FROM [dbo].[SALA_DTL] D
        OUTER APPLY (SELECT TOP 1 S.RUN, S.SEE, S.INP, S.UPD, S.DEL
                     FROM [dbo].[SAL_CHEK] S
                     WHERE S.USERCO = D.IDD AND S.[OBJECT] = @AdminId) P
        WHERE D.IDD IS NOT NULL
          AND NOT EXISTS (
              SELECT 1 FROM [dbo].[SAL_CHEK] E
              WHERE E.USERCO = D.IDD AND E.[OBJECT] = @MeetingId
          );
END;
GO

PRINT N'صورتجلسه: جدول های SAFIR_MEETING* و فرم MEETING آماده شدند.';
GO
";
    }
}
