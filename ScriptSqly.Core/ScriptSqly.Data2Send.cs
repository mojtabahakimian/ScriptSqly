using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// مستر کارکت (نسخه تحت وب): ارسال فاکتور به دیتای دو (STUF_DEF.DATA2_CODE، SAFIR_DATA2_LINK و فرم SAFIR_DATA2).
        /// متن زیر باید مو‌به‌مو با Server/Database/141-data2-send.sql در مخزن Safir یکی بماند. idempotent است.
        /// </summary>
        private static void Data2SendScript(SqlConnection db)
        {
            ExecuteBatches(db, Data2SendSql);
        }

        private const string Data2SendSql = @"/* ═══════════════════════════════════════════════════════════════════
   ارسال فاکتور به دیتای دو (مستر کارکت، نسخه تحت وب، مهاجرت ۱۴۱):

   • STUF_DEF.DATA2_CODE: «کد معادل در دیتای دو». خالی یعنی همان کد خود کالا. چند کالای مشابه می توانند یک کد معادل داشته
     باشند تا در دیتای دو زیر یک کد ثبت شوند. در TR_STUF_DEF هم می آید تا سابقه اصلاح کالا کامل بماند.
   • SAFIR_DATA2_LINK: هر فاکتور این دیتابیس با کدام شماره در کدام دیتابیس ثبت شده است (جلوگیری از ارسال دوباره).
     SRC_TAG برابر ۱۳ فاکتور فروش و ۱۲ فاکتور خرید است. SRC_CRT و TARGET_CRT هویت برگه اند: شماره ای که حذف و دوباره
     ساخته شود، برگه دیگری است. کلید خارجی به HEAD_LST ندارد.
   • فرم SAFIR_DATA2 «ارسال به دیتای دو»: SEE دیدن، INP ارسال، UPD انتخاب دیتابیس مقصد. مجوز اولیه از فرم
     «تعیین سطح دسترسی» کپی می شود.

   خود دیتابیس مقصد در USEROPTION است (USERID = 0، FRM = SAFIR، FLD = DATA2). idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'[dbo].[STUF_DEF]', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.STUF_DEF', N'DATA2_CODE') IS NULL
    ALTER TABLE [dbo].[STUF_DEF] ADD [DATA2_CODE] NVARCHAR(15) NULL;
GO

IF OBJECT_ID(N'[dbo].[TR_STUF_DEF]', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.TR_STUF_DEF', N'DATA2_CODE') IS NULL
    ALTER TABLE [dbo].[TR_STUF_DEF] ADD [DATA2_CODE] NVARCHAR(15) NULL;
GO

IF OBJECT_ID(N'[dbo].[SAFIR_DATA2_LINK]', N'U') IS NULL
    CREATE TABLE [dbo].[SAFIR_DATA2_LINK] (
        [SRC_TAG]        INT            NOT NULL,
        [SRC_NUMBER]     FLOAT          NOT NULL,
        [TARGET_DB]      NVARCHAR(128)  NOT NULL,
        [SRC_CRT]        DATETIME       NULL,
        [TARGET_NUMBER]  FLOAT          NOT NULL,
        [TARGET_NUMBER1] FLOAT          NULL,
        [TARGET_CRT]     DATETIME       NULL,
        [AMOUNT]         FLOAT          NULL,
        [USERCO]         INT            NULL,
        [USER_NAME]      NVARCHAR(40)   NULL,
        [CRT]            DATETIME       NOT NULL CONSTRAINT [DF_SAFIR_DATA2_LINK_CRT] DEFAULT (GETDATE()),
        CONSTRAINT [PK_SAFIR_DATA2_LINK] PRIMARY KEY CLUSTERED ([SRC_TAG], [SRC_NUMBER], [TARGET_DB]),
        CONSTRAINT [CK_SAFIR_DATA2_LINK_TAG] CHECK ([SRC_TAG] IN (12, 13))
    );
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
BEGIN
    DECLARE @Grp INT = ISNULL((SELECT TOP 1 GRP FROM [dbo].[TFORMS] WHERE FORMNAME = N'F_USER_PERMITION FORMS'), 1);
    IF NOT EXISTS (SELECT 1 FROM [dbo].[TFORMS] WHERE FORMNAME = N'SAFIR_DATA2')
        INSERT INTO [dbo].[TFORMS] (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
        VALUES (N'SAFIR_DATA2', N'ارسال به دیتای دو', 3, @Grp,
                (SELECT ISNULL(MAX(IDH), 0) + 1 FROM [dbo].[TFORMS]), GETDATE());
END;
GO

IF OBJECT_ID(N'[dbo].[TFORMS]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SAL_CHEK]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[SALA_DTL]', N'U') IS NOT NULL
BEGIN
    DECLARE @AdminId INT = (SELECT TOP 1 IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'F_USER_PERMITION FORMS');

    INSERT INTO [dbo].[SAL_CHEK] (USERCO, [OBJECT], RUN, SEE, INP, UPD, DEL, CRT)
    SELECT D.IDD, F.IDH,
           ISNULL(P.RUN, 0), ISNULL(P.SEE, 0), ISNULL(P.INP, 0), ISNULL(P.UPD, 0), ISNULL(P.DEL, 0),
           GETDATE()
    FROM [dbo].[SALA_DTL] D
    CROSS JOIN (SELECT IDH FROM [dbo].[TFORMS] WHERE FORMNAME = N'SAFIR_DATA2') F
    OUTER APPLY (SELECT TOP 1 S.RUN, S.SEE, S.INP, S.UPD, S.DEL
                 FROM [dbo].[SAL_CHEK] S
                 WHERE S.USERCO = D.IDD AND S.[OBJECT] = @AdminId) P
    WHERE D.IDD IS NOT NULL
      AND NOT EXISTS (
          SELECT 1 FROM [dbo].[SAL_CHEK] E
          WHERE E.USERCO = D.IDD AND E.[OBJECT] = F.IDH
      );
END;
GO

PRINT N'ارسال به دیتای دو: ستون DATA2_CODE، جدول SAFIR_DATA2_LINK و فرم SAFIR_DATA2 آماده شد.';
GO
";
    }
}
