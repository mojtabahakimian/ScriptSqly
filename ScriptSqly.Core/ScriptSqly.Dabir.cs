using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// دبیرخانه و مکاتبات اداری Safir (جدول‌های SAFIR_LETTER* و فرم‌های DABIR_LETTER و DABIR_SIGN).
        /// متن زیر باید مو‌به‌مو با Server/Database/118-dabir.sql در مخزن Safir یکی بماند.
        /// </summary>
        private static void DabirScript(SqlConnection db)
        {
            ExecuteBatches(db, DabirSql);
        }

        private const string DabirSql = @"/* ═══════════════════════════════════════════════════════════════════
   دبیرخانه و مکاتبات اداری Safir (/dabir، Server/Dabir/DabirService).

   SAFIR_LETTER       — هر ردیف یک نامه: وارده (۱)، صادره (۲) یا داخلی (۳). شماره اندیکاتور
                        (مثلا 1405/ص/12) از سال تاریخ نامه، نوع و شماره ترتیبی همان سال و نوع
                        ساخته می شود و یکتاست (UX_SAFIR_LETTER_No). وضعیت: ۰ پیش نویس، ۱ ثبت شده،
                        ۲ امضا شده، ۳ ارسال شده، ۸ باطل. SignHash اثر انگشت SHA-256 متن و
                        پیوست ها در لحظه امضاست (DabirRules.SignHash).
   SAFIR_LETTER_REF   — ارجاع نامه به کاربر (کارتابل نامه ها): دیده شد، اقدام شد.
   SAFIR_LETTER_FILE  — پیوست ها (اسکن نامه وارده، ضمیمه ها)، حداکثر ۱۰ مگابایت هر فایل.
   SAFIR_LETTER_LOG   — سابقه هر نامه: ثبت، اصلاح، شماره، امضا، ارجاع، ارسال، بایگانی، ابطال.

   فرم ها در TFORMS/SAL_CHEK:
   • DABIR_LETTER «دبیرخانه و مکاتبات اداری»: SEE دیدن همه نامه های غیرمحرمانه، INP ثبت نامه،
     UPD اصلاح نامه دیگران، ارسال و بایگانی، DEL حذف و ابطال.
   • DABIR_SIGN «امضای نامه های اداری».
   مجوز اولیه هر دو از روی فرم «تعیین سطح دسترسی» (F_USER_PERMITION FORMS) کپی می شود.
   ردیف موجود در SAL_CHEK هرگز دوباره نوشته نمی شود.

   نرم افزار ویندوزی این جدول ها و فرم ها را نمی خواند. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO
SET XACT_ABORT ON;
GO

IF OBJECT_ID(N'dbo.SAFIR_LETTER', N'U') IS NULL
CREATE TABLE dbo.SAFIR_LETTER (
    Id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_SAFIR_LETTER PRIMARY KEY,
    Kind           TINYINT        NOT NULL,              -- ۱ وارده، ۲ صادره، ۳ داخلی
    Status         TINYINT        NOT NULL CONSTRAINT DF_SAFIR_LETTER_Status DEFAULT 0,
    NoYear         INT            NULL,                  -- سال شماره (از تاریخ نامه)
    NoSeq          INT            NULL,                  -- شماره ترتیبی همان سال و نوع
    IndicatorNo    NVARCHAR(40)   NULL,
    LetterDate     BIGINT         NOT NULL,              -- تاریخ نامه، شمسی ۸ رقمی
    Subject        NVARCHAR(300)  NOT NULL,
    Body           NVARCHAR(MAX)  NULL,
    Party          NVARCHAR(200)  NULL,                  -- فرستنده (وارده) یا گیرنده (صادره و داخلی)
    PartyNo        NVARCHAR(60)   NULL,                  -- شماره نامه طرف مقابل (وارده)
    PartyDate      BIGINT         NULL,
    Priority       TINYINT        NOT NULL CONSTRAINT DF_SAFIR_LETTER_Priority DEFAULT 0,  -- ۰ عادی، ۱ فوری، ۲ آنی
    Secret         BIT            NOT NULL CONSTRAINT DF_SAFIR_LETTER_Secret DEFAULT 0,
    ReplyToId      INT            NULL,
    ArchiveFile    NVARCHAR(100)  NULL,
    ArchivedAtUtc  DATETIME2      NULL,
    ArchivedBy     INT            NULL,
    SentDate       BIGINT         NULL,
    SendMethod     NVARCHAR(100)  NULL,
    SignedBy       INT            NULL,
    SignerTitle    NVARCHAR(100)  NULL,
    SignedAtUtc    DATETIME2      NULL,
    SignHash       CHAR(64)       NULL,
    VoidNote       NVARCHAR(500)  NULL,
    CreatedBy      INT            NOT NULL,              -- SALA_DTL.IDD
    CreatedAtUtc   DATETIME2      NOT NULL CONSTRAINT DF_SAFIR_LETTER_Created DEFAULT SYSUTCDATETIME(),
    UpdatedBy      INT            NULL,
    UpdatedAtUtc   DATETIME2      NULL,
    CONSTRAINT FK_SAFIR_LETTER_Reply FOREIGN KEY (ReplyToId) REFERENCES dbo.SAFIR_LETTER (Id),
    CONSTRAINT CK_SAFIR_LETTER_Kind CHECK (Kind IN (1, 2, 3))
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_SAFIR_LETTER_No' AND object_id = OBJECT_ID(N'dbo.SAFIR_LETTER'))
    CREATE UNIQUE INDEX UX_SAFIR_LETTER_No ON dbo.SAFIR_LETTER (Kind, NoYear, NoSeq) WHERE NoSeq IS NOT NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_LETTER_Date' AND object_id = OBJECT_ID(N'dbo.SAFIR_LETTER'))
    CREATE INDEX IX_SAFIR_LETTER_Date ON dbo.SAFIR_LETTER (LetterDate DESC, Id DESC);
GO

IF OBJECT_ID(N'dbo.SAFIR_LETTER_REF', N'U') IS NULL
CREATE TABLE dbo.SAFIR_LETTER_REF (
    Id            INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_SAFIR_LETTER_REF PRIMARY KEY,
    LetterId      INT            NOT NULL CONSTRAINT FK_SAFIR_LETTER_REF_Letter REFERENCES dbo.SAFIR_LETTER (Id) ON DELETE CASCADE,
    FromUser      INT            NOT NULL,
    ToUser        INT            NOT NULL,
    Note          NVARCHAR(500)  NULL,
    CreatedAtUtc  DATETIME2      NOT NULL CONSTRAINT DF_SAFIR_LETTER_REF_Created DEFAULT SYSUTCDATETIME(),
    SeenAtUtc     DATETIME2      NULL,
    DoneAtUtc     DATETIME2      NULL,
    DoneNote      NVARCHAR(500)  NULL
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_LETTER_REF_To' AND object_id = OBJECT_ID(N'dbo.SAFIR_LETTER_REF'))
    CREATE INDEX IX_SAFIR_LETTER_REF_To ON dbo.SAFIR_LETTER_REF (ToUser, DoneAtUtc) INCLUDE (LetterId);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_LETTER_REF_Letter' AND object_id = OBJECT_ID(N'dbo.SAFIR_LETTER_REF'))
    CREATE INDEX IX_SAFIR_LETTER_REF_Letter ON dbo.SAFIR_LETTER_REF (LetterId) INCLUDE (FromUser, ToUser);
GO

IF OBJECT_ID(N'dbo.SAFIR_LETTER_FILE', N'U') IS NULL
CREATE TABLE dbo.SAFIR_LETTER_FILE (
    Id            INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_SAFIR_LETTER_FILE PRIMARY KEY,
    LetterId      INT            NOT NULL CONSTRAINT FK_SAFIR_LETTER_FILE_Letter REFERENCES dbo.SAFIR_LETTER (Id) ON DELETE CASCADE,
    FileName      NVARCHAR(200)  NOT NULL,
    ContentType   NVARCHAR(100)  NULL,
    Size          INT            NOT NULL,
    Sha256        CHAR(64)       NOT NULL,
    Data          VARBINARY(MAX) NOT NULL,
    AddedBy       INT            NOT NULL,
    AddedAtUtc    DATETIME2      NOT NULL CONSTRAINT DF_SAFIR_LETTER_FILE_Added DEFAULT SYSUTCDATETIME()
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_LETTER_FILE_Letter' AND object_id = OBJECT_ID(N'dbo.SAFIR_LETTER_FILE'))
    CREATE INDEX IX_SAFIR_LETTER_FILE_Letter ON dbo.SAFIR_LETTER_FILE (LetterId);
GO

IF OBJECT_ID(N'dbo.SAFIR_LETTER_LOG', N'U') IS NULL
CREATE TABLE dbo.SAFIR_LETTER_LOG (
    Id            INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_SAFIR_LETTER_LOG PRIMARY KEY,
    LetterId      INT            NOT NULL CONSTRAINT FK_SAFIR_LETTER_LOG_Letter REFERENCES dbo.SAFIR_LETTER (Id) ON DELETE CASCADE,
    UserCo        INT            NOT NULL,
    Action        NVARCHAR(40)   NOT NULL,
    Note          NVARCHAR(500)  NULL,
    AtUtc         DATETIME2      NOT NULL CONSTRAINT DF_SAFIR_LETTER_LOG_At DEFAULT SYSUTCDATETIME()
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_LETTER_LOG_Letter' AND object_id = OBJECT_ID(N'dbo.SAFIR_LETTER_LOG'))
    CREATE INDEX IX_SAFIR_LETTER_LOG_Letter ON dbo.SAFIR_LETTER_LOG (LetterId, Id);
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
BEGIN
    DECLARE @Grp INT = ISNULL((SELECT TOP 1 GRP FROM [dbo].[TFORMS] WHERE FORMNAME = N'F_USER_PERMITION FORMS'), 1);

    IF NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'DABIR_LETTER')
        INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
        VALUES (N'DABIR_LETTER', N'دبیرخانه و مکاتبات اداری', 3, @Grp,
                (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());

    IF NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'DABIR_SIGN')
        INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
        VALUES (N'DABIR_SIGN', N'امضای نامه های اداری', 3, @Grp,
                (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());
END;
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SAL_CHEK]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SALA_DTL]', N'U') IS NOT NULL
BEGIN
    DECLARE @AdminId  INT = (SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'F_USER_PERMITION FORMS');
    DECLARE @LetterId INT = (SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'DABIR_LETTER');
    DECLARE @SignId   INT = (SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'DABIR_SIGN');

    IF @LetterId IS NOT NULL
        INSERT INTO [dbo].[SAL_CHEK] (USERCO, [OBJECT], RUN, SEE, INP, UPD, DEL, CRT)
        SELECT D.IDD, @LetterId,
               ISNULL(P.RUN, 0), ISNULL(P.SEE, 0), ISNULL(P.INP, 0), ISNULL(P.UPD, 0), ISNULL(P.DEL, 0),
               GETDATE()
        FROM [dbo].[SALA_DTL] D
        OUTER APPLY (SELECT TOP 1 S.RUN, S.SEE, S.INP, S.UPD, S.DEL
                     FROM [dbo].[SAL_CHEK] S
                     WHERE S.USERCO = D.IDD AND S.[OBJECT] = @AdminId) P
        WHERE D.IDD IS NOT NULL
          AND NOT EXISTS (
              SELECT 1 FROM [dbo].[SAL_CHEK] E
              WHERE E.USERCO = D.IDD AND E.[OBJECT] = @LetterId
          );

    IF @SignId IS NOT NULL
        INSERT INTO [dbo].[SAL_CHEK] (USERCO, [OBJECT], RUN, SEE, INP, UPD, DEL, CRT)
        SELECT D.IDD, @SignId,
               ISNULL(P.RUN, 0), ISNULL(P.SEE, 0), ISNULL(P.INP, 0), ISNULL(P.UPD, 0), ISNULL(P.DEL, 0),
               GETDATE()
        FROM [dbo].[SALA_DTL] D
        OUTER APPLY (SELECT TOP 1 S.RUN, S.SEE, S.INP, S.UPD, S.DEL
                     FROM [dbo].[SAL_CHEK] S
                     WHERE S.USERCO = D.IDD AND S.[OBJECT] = @AdminId) P
        WHERE D.IDD IS NOT NULL
          AND NOT EXISTS (
              SELECT 1 FROM [dbo].[SAL_CHEK] E
              WHERE E.USERCO = D.IDD AND E.[OBJECT] = @SignId
          );
END;
GO

PRINT N'دبیرخانه: جدول های SAFIR_LETTER* و فرم های DABIR_LETTER و DABIR_SIGN آماده شدند.';
GO";
    }
}
