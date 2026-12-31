using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// گزارش خطا: جدول‌های پایه BugReports و BugReportComments (مهاجرت ۱۴۷).
        /// پیش از BugReportTypeScript (۷۵) و مهاجرت‌های النا (۸۲، ۸۳، ۹۱) اجرا می‌شود تا روی دیتابیس‌هایی
        /// که این جدول‌ها را ندارند، هم گزارش خطا و هم النا آماده شوند.
        ///
        /// متن زیر باید مو‌به‌مو با Server/Database/147-bug-reports-base.sql در مخزن Safir یکی بماند. idempotent است.
        /// </summary>
        private static void BugReportsBaseScript(SqlConnection db)
        {
            ExecuteBatches(db, BugReportsBaseSql);
        }

        private const string BugReportsBaseSql = @"/* ═══════════════════════════════════════════════════════════════════
   گزارش خطا: جدول‌های پایه BugReports و BugReportComments (مهاجرت ۱۴۷)

   • پیش از این فقط روی دیتابیس سرور گزارش‌ها از مسیر Server/Scripts/002..005 ساخته می‌شدند و
     مهاجرت‌های بعدی گزارش خطا و «النا» (۷۵، ۷۹، ۸۲، ۸۳، ۹۱) با شرط وجود BugReports رد می‌شدند.
   • با این اسکریپت، اگر روی یک دیتابیس جدول‌های پایه نباشند ساخته می‌شوند و سپس مهاجرت‌های
     بعدی (ReportType، Tags، Attachments، Software، النا و پرسش‌های النا) بلافاصله اجرا می‌شوند.
   • idempotent است؛ اگر جدول یا ستون از قبل باشد تغییری نمی‌دهد.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'[dbo].[BugReports]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[BugReports] (
        [Id]                    INT IDENTITY(1,1) NOT NULL,
        [CreatedAt]             DATETIME          NOT NULL CONSTRAINT [DF_BugReports_CreatedAt] DEFAULT (GETDATE()),
        [CreatedBy]             NVARCHAR(100)     NULL,
        [CustomerName]          NVARCHAR(200)     NULL,
        [ContactInfo]           NVARCHAR(100)     NULL,
        [AppVersion]            NVARCHAR(50)      NULL,
        [FrontendVersion]       NVARCHAR(50)      NULL,
        [BackendVersion]        NVARCHAR(50)      NULL,
        [PageUrl]               NVARCHAR(500)     NULL,
        [Route]                 NVARCHAR(200)     NULL,
        [ModuleName]            NVARCHAR(100)     NULL,
        [MenuName]              NVARCHAR(100)     NULL,
        [DatabaseName]          NVARCHAR(100)     NULL,
        [ServerName]            NVARCHAR(100)     NULL,
        [EnvironmentName]       NVARCHAR(50)      NULL,
        [Severity]              NVARCHAR(50)      NOT NULL,
        [Category]              NVARCHAR(100)     NULL,
        [HappensAlways]         BIT               NOT NULL CONSTRAINT [DF_BugReports_HappensAlways] DEFAULT (0),
        [IsBlocking]            BIT               NOT NULL CONSTRAINT [DF_BugReports_IsBlocking] DEFAULT (0),
        [TestedOnAnotherDevice] BIT               NOT NULL CONSTRAINT [DF_BugReports_TestedOnAnotherDevice] DEFAULT (0),
        [HasRecentChanges]      BIT               NOT NULL CONSTRAINT [DF_BugReports_HasRecentChanges] DEFAULT (0),
        [ReproduceSteps]        NVARCHAR(MAX)     NOT NULL,
        [ExpectedResult]        NVARCHAR(MAX)     NOT NULL,
        [ActualResult]          NVARCHAR(MAX)     NOT NULL,
        [UserDescription]       NVARCHAR(MAX)     NOT NULL,
        [BrowserInfo]           NVARCHAR(200)     NULL,
        [OperatingSystem]       NVARCHAR(100)     NULL,
        [ScreenSize]            NVARCHAR(50)      NULL,
        [UserAgent]             NVARCHAR(500)     NULL,
        [ApiEndpoint]           NVARCHAR(500)     NULL,
        [HttpStatusCode]        INT               NULL,
        [ErrorMessage]          NVARCHAR(MAX)     NULL,
        [StackTrace]            NVARCHAR(MAX)     NULL,
        [TraceId]               NVARCHAR(100)     NULL,
        [Status]                NVARCHAR(50)      NOT NULL CONSTRAINT [DF_BugReports_Status] DEFAULT (N'New'),
        [AdminNote]             NVARCHAR(MAX)     NULL,
        [UserNote]              NVARCHAR(MAX)     NULL,
        CONSTRAINT [PK_BugReports] PRIMARY KEY CLUSTERED ([Id])
    );
END;
GO

IF OBJECT_ID(N'[dbo].[BugReports]', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.BugReports', N'IsBlocking') IS NULL
    ALTER TABLE [dbo].[BugReports] ADD [IsBlocking] BIT NOT NULL CONSTRAINT [DF_BugReports_IsBlocking] DEFAULT (0);
GO

IF OBJECT_ID(N'[dbo].[BugReports]', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.BugReports', N'TestedOnAnotherDevice') IS NULL
    ALTER TABLE [dbo].[BugReports] ADD [TestedOnAnotherDevice] BIT NOT NULL CONSTRAINT [DF_BugReports_TestedOnAnotherDevice] DEFAULT (0);
GO

IF OBJECT_ID(N'[dbo].[BugReports]', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.BugReports', N'HasRecentChanges') IS NULL
    ALTER TABLE [dbo].[BugReports] ADD [HasRecentChanges] BIT NOT NULL CONSTRAINT [DF_BugReports_HasRecentChanges] DEFAULT (0);
GO

IF OBJECT_ID(N'[dbo].[BugReports]', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.BugReports', N'AdminNote') IS NULL
    ALTER TABLE [dbo].[BugReports] ADD [AdminNote] NVARCHAR(MAX) NULL;
GO

IF OBJECT_ID(N'[dbo].[BugReports]', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.BugReports', N'UserNote') IS NULL
    ALTER TABLE [dbo].[BugReports] ADD [UserNote] NVARCHAR(MAX) NULL;
GO

IF OBJECT_ID(N'[dbo].[BugReports]', N'U') IS NOT NULL AND OBJECT_ID(N'[dbo].[BugReportComments]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[BugReportComments] (
        [Id]          INT IDENTITY(1,1) NOT NULL,
        [BugReportId] INT               NOT NULL,
        [UserId]      NVARCHAR(100)     NOT NULL,
        [UserName]    NVARCHAR(200)     NULL,
        [IsAdmin]     BIT               NOT NULL CONSTRAINT [DF_BugReportComments_IsAdmin] DEFAULT (0),
        [CommentText] NVARCHAR(MAX)     NOT NULL,
        [CreatedAt]   DATETIME          NOT NULL CONSTRAINT [DF_BugReportComments_CreatedAt] DEFAULT (GETDATE()),
        CONSTRAINT [PK_BugReportComments] PRIMARY KEY CLUSTERED ([Id]),
        CONSTRAINT [FK_BugReportComments_BugReports] FOREIGN KEY ([BugReportId]) REFERENCES [dbo].[BugReports] ([Id]) ON DELETE CASCADE
    );
END;
GO

PRINT N'گزارش خطا: جدول‌های پایه BugReports و BugReportComments آماده شد.';
GO
";
    }
}
