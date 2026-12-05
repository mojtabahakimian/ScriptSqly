using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// حسابداری پروژه و پیمانکاری در Safir (جدول های PRJ_CONTRACT، PRJ_STATEMENT، PRJ_CONFIG و فرم PRJ_CONTRACT).
        /// متن زیر باید مو‌به‌مو با Server/Database/119-project-contracts.sql در مخزن Safir یکی بماند.
        /// </summary>
        private static void ProjectContractsScript(SqlConnection db)
        {
            ExecuteBatches(db, ProjectContractsSql);
        }

        private const string ProjectContractsSql = @"/* ═══════════════════════════════════════════════════════════════════
   حسابداری پروژه و پیمانکاری در Safir (Server/Contracts، صفحه /contracts)

   • PRJ_CONTRACT   — هر پیمان: شماره، طرف قرارداد (حساب آخرین سطح)، نوع (۱ = واگذارشده به پیمانکار،
                       ما کارفرماییم؛ ۲ = دریافتی، ما پیمانکاریم)، مبلغ، پیش پرداخت و درصدهای کسور
                       (حسن انجام کار، بیمه، مالیات تکلیفی ماده ۱۰۴، ارزش افزوده). حساب پروژه (PROJECT_HES)
                       اختیاری است و جای حساب هزینه یا درآمد پیش فرض می نشیند.
                       OPEN_* جمع صورت وضعیت های سال های قبل است (انتقال از سال قبل).
   • PRJ_STATEMENT  — صورت وضعیت های هر پیمان با مبلغ کارکرد و کسور محاسبه شده، و سند پیش نویس آن
                       (DEED_BASE، پیوند با DEED_HED.base نه N_S؛ همان دلیل Pay2DeedLink).
   • PRJ_CONFIG     — حساب های سند صورت وضعیت.
   • فرم PRJ_CONTRACT در TFORMS (گروه فرم AMVAL)؛ مجوز اولیه هر کاربر از روی AMVAL کپی می شود.

   نرم افزار ویندوزی این جدول ها را نمی خواند؛ فقط ردیف فرم در TFORMS/SAL_CHEK می آید. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.PRJ_CONTRACT', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PRJ_CONTRACT (
        ID int IDENTITY(1,1) NOT NULL CONSTRAINT PK_PRJ_CONTRACT PRIMARY KEY,
        CNO nvarchar(30) NOT NULL,
        TITLE nvarchar(200) NOT NULL,
        KIND tinyint NOT NULL,
        PARTY_HES nvarchar(50) NOT NULL,
        PROJECT_HES nvarchar(50) NULL,
        CDATE bigint NOT NULL,
        START_DATE bigint NULL,
        END_DATE bigint NULL,
        AMOUNT float NOT NULL CONSTRAINT DF_PRJ_CONTRACT_AMOUNT DEFAULT 0,
        ADVANCE float NOT NULL CONSTRAINT DF_PRJ_CONTRACT_ADVANCE DEFAULT 0,
        RETAIN_PCT float NOT NULL CONSTRAINT DF_PRJ_CONTRACT_RETAIN DEFAULT 10,
        INSUR_PCT float NOT NULL CONSTRAINT DF_PRJ_CONTRACT_INSUR DEFAULT 5,
        TAX_PCT float NOT NULL CONSTRAINT DF_PRJ_CONTRACT_TAX DEFAULT 3,
        VAT_PCT float NOT NULL CONSTRAINT DF_PRJ_CONTRACT_VAT DEFAULT 10,
        CLOSED bit NOT NULL CONSTRAINT DF_PRJ_CONTRACT_CLOSED DEFAULT 0,
        DESCRIPTION nvarchar(500) NULL,
        OPEN_SEQ int NOT NULL CONSTRAINT DF_PRJ_CONTRACT_OPEN_SEQ DEFAULT 0,
        OPEN_GROSS float NOT NULL CONSTRAINT DF_PRJ_CONTRACT_OPEN_GROSS DEFAULT 0,
        OPEN_RETAIN float NOT NULL CONSTRAINT DF_PRJ_CONTRACT_OPEN_RETAIN DEFAULT 0,
        OPEN_INSUR float NOT NULL CONSTRAINT DF_PRJ_CONTRACT_OPEN_INSUR DEFAULT 0,
        OPEN_TAX float NOT NULL CONSTRAINT DF_PRJ_CONTRACT_OPEN_TAX DEFAULT 0,
        OPEN_ADV_REC float NOT NULL CONSTRAINT DF_PRJ_CONTRACT_OPEN_ADV DEFAULT 0,
        OPEN_NET float NOT NULL CONSTRAINT DF_PRJ_CONTRACT_OPEN_NET DEFAULT 0,
        USER_NAME nvarchar(100) NULL,
        UID int NULL,
        CRT datetime NOT NULL CONSTRAINT DF_PRJ_CONTRACT_CRT DEFAULT GETDATE(),
        CONSTRAINT UQ_PRJ_CONTRACT_CNO UNIQUE (CNO),
        CONSTRAINT CK_PRJ_CONTRACT_KIND CHECK (KIND IN (1, 2))
    );
END;
GO

IF OBJECT_ID(N'dbo.PRJ_STATEMENT', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PRJ_STATEMENT (
        ID int IDENTITY(1,1) NOT NULL CONSTRAINT PK_PRJ_STATEMENT PRIMARY KEY,
        CONTRACT_ID int NOT NULL CONSTRAINT FK_PRJ_STATEMENT_CONTRACT FOREIGN KEY REFERENCES dbo.PRJ_CONTRACT (ID),
        SEQ int NOT NULL,
        SDATE bigint NOT NULL,
        FINAL bit NOT NULL CONSTRAINT DF_PRJ_STATEMENT_FINAL DEFAULT 0,
        GROSS float NOT NULL,
        RETAIN float NOT NULL,
        INSUR float NOT NULL,
        TAX float NOT NULL,
        ADV_REC float NOT NULL,
        VAT float NOT NULL,
        NET float NOT NULL,
        DEED_BASE int NULL,
        DESCRIPTION nvarchar(250) NULL,
        USER_NAME nvarchar(100) NULL,
        UID int NULL,
        CRT datetime NOT NULL CONSTRAINT DF_PRJ_STATEMENT_CRT DEFAULT GETDATE(),
        CONSTRAINT UQ_PRJ_STATEMENT_SEQ UNIQUE (CONTRACT_ID, SEQ)
    );
END;
GO

IF OBJECT_ID(N'dbo.PRJ_STATEMENT', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_PRJ_STATEMENT_SDATE' AND object_id = OBJECT_ID(N'dbo.PRJ_STATEMENT'))
    CREATE INDEX IX_PRJ_STATEMENT_SDATE ON dbo.PRJ_STATEMENT (SDATE);
GO

IF OBJECT_ID(N'dbo.PRJ_CONFIG', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PRJ_CONFIG (
        [KEY] nvarchar(40) NOT NULL CONSTRAINT PK_PRJ_CONFIG PRIMARY KEY,
        [VALUE] nvarchar(100) NULL
    );
END;
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'PRJ_CONTRACT')
BEGIN
    DECLARE @Grp int = ISNULL((SELECT TOP 1 GRP FROM [dbo].[TFORMS] WHERE FORMNAME = N'AMVAL'), 2);
    INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'PRJ_CONTRACT', N'پیمان ها و صورت وضعیت', 3, @Grp, (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());
END;
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SAL_CHEK]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SALA_DTL]', N'U') IS NOT NULL
BEGIN
    DECLARE @Amval int = (SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'AMVAL');
    DECLARE @Prj int = (SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'PRJ_CONTRACT');

    IF @Prj IS NOT NULL
        INSERT INTO [dbo].[SAL_CHEK] (USERCO, [OBJECT], RUN, SEE, INP, UPD, DEL, CRT)
        SELECT D.IDD, @Prj, ISNULL(P.RUN, 0), ISNULL(P.SEE, 0), ISNULL(P.INP, 0), ISNULL(P.UPD, 0), ISNULL(P.DEL, 0), GETDATE()
        FROM [dbo].[SALA_DTL] D
        OUTER APPLY (SELECT TOP 1 S.RUN, S.SEE, S.INP, S.UPD, S.DEL
                     FROM [dbo].[SAL_CHEK] S
                     WHERE S.USERCO = D.IDD AND S.[OBJECT] = @Amval) P
        WHERE D.IDD IS NOT NULL
          AND NOT EXISTS (SELECT 1 FROM [dbo].[SAL_CHEK] E WHERE E.USERCO = D.IDD AND E.[OBJECT] = @Prj);
END;
GO

PRINT N'پیمان ها و صورت وضعیت: جدول های PRJ_CONTRACT، PRJ_STATEMENT، PRJ_CONFIG و فرم PRJ_CONTRACT آماده شد.';
GO";
    }
}
