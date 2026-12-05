using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// فرم ساز و گردش کار Safir (جدول های SAFIR_BPM_FORM، SAFIR_BPM_REQ، SAFIR_BPM_LOG و فرم BPM_DESIGN).
        /// متن زیر باید مو‌به‌مو با Server/Database/117-bpm-forms.sql در مخزن Safir یکی بماند.
        /// </summary>
        private static void BpmFormsScript(SqlConnection db)
        {
            ExecuteBatches(db, BpmFormsSql);
        }

        private const string BpmFormsSql = @"/* ═══════════════════════════════════════════════════════════════════
   فرم ساز و گردش کار (BPMS) Safir — Server/Bpm و صفحه /bpm.

   SAFIR_BPM_FORM — فرمی که خود سازمان طراحی می کند: فیلدها (FIELDS) و مرحله های تایید
                    (STEPS) هر دو JSON. هر ویرایش VER را یکی بالا می برد.
   SAFIR_BPM_REQ  — هر درخواست ثبت شده. عنوان، فیلدها و مرحله های فرم همان لحظه در خود
                    درخواست کپی می شود تا ویرایش بعدی فرم درخواست های در جریان را عوض نکند.
                    STATUS: 1 در جریان، 2 تایید نهایی، 3 رد، 4 لغو به دست ثبت کننده.
                    STEP شماره مرحله جاری (از 0)، APPROVER تایید کننده همان مرحله و TASK_ID
                    کار همان مرحله در کارتابل اتوماسیون (TASKS).
   SAFIR_BPM_LOG  — سابقه هر درخواست: ثبت، تایید، رد، لغو و یادداشت هر کدام.

   فرم BPM_DESIGN (فقط سفیر): «اجرا» یا «ورود» = طراحی و ویرایش فرم ها، «دیدن» = دیدن
   درخواست های همه. ردیف هر کاربر با همه مجوزها صفر ساخته می شود.

   نرم افزار ویندوزی این جدول ها را نمی خواند؛ فقط کار هر مرحله مثل کارهای دیگر در TASKS
   (کارتابل) دیده می شود. هیچ جدول موجودی دست نمی خورد؛ idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.SAFIR_BPM_FORM', N'U') IS NULL
CREATE TABLE dbo.SAFIR_BPM_FORM (
    ID          INT IDENTITY(1, 1) NOT NULL CONSTRAINT PK_SAFIR_BPM_FORM PRIMARY KEY,
    TITLE       NVARCHAR(150)  NOT NULL,
    DESCR       NVARCHAR(1000) NULL,
    FIELDS      NVARCHAR(MAX)  NOT NULL,
    STEPS       NVARCHAR(MAX)  NOT NULL,
    ACTIVE      BIT            NOT NULL CONSTRAINT DF_SAFIR_BPM_FORM_ACTIVE DEFAULT 1,
    VER         INT            NOT NULL CONSTRAINT DF_SAFIR_BPM_FORM_VER DEFAULT 1,
    CREATED_BY  INT            NOT NULL,     -- SALA_DTL.IDD
    CRT         DATETIME       NOT NULL CONSTRAINT DF_SAFIR_BPM_FORM_CRT DEFAULT GETDATE(),
    UPD_BY      INT            NULL,
    UPD         DATETIME       NULL
);
GO

IF OBJECT_ID(N'dbo.SAFIR_BPM_REQ', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.SAFIR_BPM_REQ (
        ID          BIGINT IDENTITY(1, 1) NOT NULL CONSTRAINT PK_SAFIR_BPM_REQ PRIMARY KEY,
        FORM_ID     INT            NOT NULL CONSTRAINT FK_SAFIR_BPM_REQ_FORM REFERENCES dbo.SAFIR_BPM_FORM (ID),
        FORM_VER    INT            NOT NULL,
        TITLE       NVARCHAR(150)  NOT NULL,
        FIELDS      NVARCHAR(MAX)  NOT NULL,
        STEPS       NVARCHAR(MAX)  NOT NULL,
        DATA        NVARCHAR(MAX)  NOT NULL,
        REQUESTER   INT            NOT NULL,     -- SALA_DTL.IDD
        STATUS      TINYINT        NOT NULL CONSTRAINT CK_SAFIR_BPM_REQ_STATUS CHECK (STATUS BETWEEN 1 AND 4),
        STEP        INT            NULL,
        APPROVER    INT            NULL,
        TASK_ID     BIGINT         NULL,
        CRT         DATETIME       NOT NULL CONSTRAINT DF_SAFIR_BPM_REQ_CRT DEFAULT GETDATE(),
        DONE_AT     DATETIME       NULL
    );
    CREATE INDEX IX_SAFIR_BPM_REQ_APPROVER ON dbo.SAFIR_BPM_REQ (APPROVER, STATUS);
    CREATE INDEX IX_SAFIR_BPM_REQ_REQUESTER ON dbo.SAFIR_BPM_REQ (REQUESTER, ID DESC);
    CREATE INDEX IX_SAFIR_BPM_REQ_FORM ON dbo.SAFIR_BPM_REQ (FORM_ID, STATUS);
END;
GO

IF OBJECT_ID(N'dbo.SAFIR_BPM_LOG', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.SAFIR_BPM_LOG (
        ID          BIGINT IDENTITY(1, 1) NOT NULL CONSTRAINT PK_SAFIR_BPM_LOG PRIMARY KEY,
        REQ_ID      BIGINT         NOT NULL CONSTRAINT FK_SAFIR_BPM_LOG_REQ REFERENCES dbo.SAFIR_BPM_REQ (ID) ON DELETE CASCADE,
        STEP        INT            NULL,
        STEP_TITLE  NVARCHAR(150)  NULL,
        USERCO      INT            NOT NULL,
        ACTION      TINYINT        NOT NULL,     -- 1 ثبت، 2 تایید، 3 رد، 4 لغو
        NOTE        NVARCHAR(1000) NULL,
        CRT         DATETIME       NOT NULL CONSTRAINT DF_SAFIR_BPM_LOG_CRT DEFAULT GETDATE()
    );
    CREATE INDEX IX_SAFIR_BPM_LOG_REQ ON dbo.SAFIR_BPM_LOG (REQ_ID, ID);
END;
GO

IF OBJECT_ID(N'dbo.TFORMS', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'BPM_DESIGN')
BEGIN
    DECLARE @Grp INT = ISNULL((SELECT TOP 1 GRP FROM dbo.TFORMS WHERE FORMNAME = N'SAZMAN'), 0);
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'BPM_DESIGN', N'فرم ساز و گردش کار (فقط سفیر)', 3, @Grp,
            (SELECT ISNULL(MAX(IDH), 0) + 1 FROM dbo.TFORMS), GETDATE());
END;
GO

IF OBJECT_ID(N'dbo.TFORMS', N'U') IS NOT NULL
   AND OBJECT_ID(N'dbo.SAL_CHEK', N'U') IS NOT NULL
   AND OBJECT_ID(N'dbo.SALA_DTL', N'U') IS NOT NULL
BEGIN
    INSERT INTO dbo.SAL_CHEK (USERCO, [OBJECT], RUN, SEE, INP, UPD, DEL, CRT)
    SELECT D.IDD, F.IDH, 0, 0, 0, 0, 0, GETDATE()
    FROM dbo.SALA_DTL D
    CROSS JOIN dbo.TFORMS F
    WHERE F.FORMNAME = N'BPM_DESIGN'
      AND D.IDD IS NOT NULL
      AND NOT EXISTS (
          SELECT 1 FROM dbo.SAL_CHEK E
          WHERE E.USERCO = D.IDD AND E.[OBJECT] = F.IDH
      );
END;
GO

PRINT N'فرم ساز و گردش کار: جدول های SAFIR_BPM_FORM، SAFIR_BPM_REQ، SAFIR_BPM_LOG و فرم BPM_DESIGN آماده شد.';
GO";
    }
}
