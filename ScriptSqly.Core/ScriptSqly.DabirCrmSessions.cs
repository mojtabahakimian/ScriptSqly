using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// مستر کارکت (نسخه تحت وب): نامه متصل به پرونده CRM، پاراف نامه، پیوست پرونده CRM و نشست های ورود وب
        /// (SAFIR_LETTER.CrmCompanyId، SAFIR_LETTER_PARAF، CRM_COMPANY_FILE، SAFIR_USER_SESSION).
        /// متن زیر باید مو‌به‌مو با Server/Database/128-dabir-crm-sessions.sql در مخزن Safir یکی بماند. idempotent است.
        /// </summary>
        private static void DabirCrmSessionsScript(SqlConnection db)
        {
            ExecuteBatches(db, DabirCrmSessionsSql);
        }

        private const string DabirCrmSessionsSql = @"/* ═══════════════════════════════════════════════════════════════════
   گروه ج ِ فهرست میزیتو (مستر کارکت، نسخه تحت وب):

   SAFIR_LETTER.CrmCompanyId — نامه به پرونده مشتری CRM (COPMANES.ID) وصل می شود؛
                        در پرونده CRM فهرست نامه های همان مشتری دیده می شود.
   SAFIR_LETTER_PARAF  — پاراف نامه پیش از امضا: هر همکاری که نامه به او ارجاع شده یا
                        امضاکننده است، یک بار پاراف می کند (UX_SAFIR_LETTER_PARAF).
   CRM_COMPANY_FILE    — پیوست و اسناد پرونده مشتری CRM، حداکثر ۱۰ مگابایت هر فایل.
   SAFIR_USER_SESSION  — نشست های ورود وب: هر ورود یک Sid (claim «sid» در توکن)؛
                        کاربر فهرست دستگاه هایش را می بیند و نشست دیگر را می بندد
                        (RevokedAtUtc؛ Server/Auth/SessionGuard.cs رد می کند).

   نرم افزار ویندوزی این جدول ها و ستون را نمی خواند. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO
SET XACT_ABORT ON;
GO

IF OBJECT_ID(N'dbo.SAFIR_LETTER', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.SAFIR_LETTER', N'CrmCompanyId') IS NULL
    ALTER TABLE dbo.SAFIR_LETTER ADD CrmCompanyId INT NULL;
GO

IF OBJECT_ID(N'dbo.SAFIR_LETTER', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_LETTER_Crm' AND object_id = OBJECT_ID(N'dbo.SAFIR_LETTER'))
    CREATE INDEX IX_SAFIR_LETTER_Crm ON dbo.SAFIR_LETTER (CrmCompanyId) WHERE CrmCompanyId IS NOT NULL;
GO

IF OBJECT_ID(N'dbo.SAFIR_LETTER', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.SAFIR_LETTER_PARAF', N'U') IS NULL
CREATE TABLE dbo.SAFIR_LETTER_PARAF (
    Id            INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_SAFIR_LETTER_PARAF PRIMARY KEY,
    LetterId      INT            NOT NULL CONSTRAINT FK_SAFIR_LETTER_PARAF_Letter REFERENCES dbo.SAFIR_LETTER (Id) ON DELETE CASCADE,
    UserCo        INT            NOT NULL,
    Note          NVARCHAR(300)  NULL,
    AtUtc         DATETIME2      NOT NULL CONSTRAINT DF_SAFIR_LETTER_PARAF_At DEFAULT SYSUTCDATETIME()
);
GO

IF OBJECT_ID(N'dbo.SAFIR_LETTER_PARAF', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_SAFIR_LETTER_PARAF' AND object_id = OBJECT_ID(N'dbo.SAFIR_LETTER_PARAF'))
    CREATE UNIQUE INDEX UX_SAFIR_LETTER_PARAF ON dbo.SAFIR_LETTER_PARAF (LetterId, UserCo);
GO

IF OBJECT_ID(N'dbo.CRM_COMPANY_FILE', N'U') IS NULL
CREATE TABLE dbo.CRM_COMPANY_FILE (
    Id            INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CRM_COMPANY_FILE PRIMARY KEY,
    CompanyId     INT            NOT NULL,              -- COPMANES.ID (کلید خارجی نیست: حذف پرونده فایل ها را خودش پاک می کند)
    FileName      NVARCHAR(200)  NOT NULL,
    ContentType   NVARCHAR(100)  NULL,
    Size          INT            NOT NULL,
    Sha256        CHAR(64)       NOT NULL,
    Note          NVARCHAR(300)  NULL,
    Data          VARBINARY(MAX) NOT NULL,
    AddedBy       INT            NOT NULL,
    AddedAtUtc    DATETIME2      NOT NULL CONSTRAINT DF_CRM_COMPANY_FILE_Added DEFAULT SYSUTCDATETIME()
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CRM_COMPANY_FILE_Company' AND object_id = OBJECT_ID(N'dbo.CRM_COMPANY_FILE'))
    CREATE INDEX IX_CRM_COMPANY_FILE_Company ON dbo.CRM_COMPANY_FILE (CompanyId, Id);
GO

IF OBJECT_ID(N'dbo.SAFIR_USER_SESSION', N'U') IS NULL
CREATE TABLE dbo.SAFIR_USER_SESSION (
    Sid           UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_SAFIR_USER_SESSION PRIMARY KEY,
    IDD           INT            NOT NULL,              -- SALA_DTL.IDD
    Amr           NVARCHAR(20)   NULL,                  -- pwd، totp، support
    Ip            NVARCHAR(64)   NULL,
    UserAgent     NVARCHAR(400)  NULL,
    CreatedAtUtc  DATETIME2      NOT NULL CONSTRAINT DF_SAFIR_USER_SESSION_Created DEFAULT SYSUTCDATETIME(),
    ExpiresAtUtc  DATETIME2      NOT NULL,
    LastSeenUtc   DATETIME2      NULL,
    RevokedAtUtc  DATETIME2      NULL,
    RevokedBy     INT            NULL
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SAFIR_USER_SESSION_User' AND object_id = OBJECT_ID(N'dbo.SAFIR_USER_SESSION'))
    CREATE INDEX IX_SAFIR_USER_SESSION_User ON dbo.SAFIR_USER_SESSION (IDD, ExpiresAtUtc DESC);
GO
";
    }
}
