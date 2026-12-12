using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// محاسبه حقوق Safir (۱۳۴): ANSI_WARNINGS در SP_PAY2_CALC_RUN دور برگشت پیش نویس و به روزرسانی PAY2_LOAN روشن می شود،
        /// چون ایندکس فیلتردار IX_PAY2_LOAN_PAID_IDH ِ مهاجرت ۱۲۹ با ANSI_WARNINGS خاموش Msg 1934 می داد و محاسبه حقوق می ایستاد.
        /// متن زیر باید مو‌به‌مو با Server/Database/134-pay2-loan-ansi-warnings.sql در مخزن Safir یکی بماند. idempotent است.
        /// </summary>
        private static void Pay2LoanAnsiWarningsScript(SqlConnection db)
        {
            ExecuteBatches(db, Pay2LoanAnsiWarningsSql);
        }

        private const string Pay2LoanAnsiWarningsSql = @"/* ═══════════════════════════════════════════════════════════════════
   محاسبه حقوق بعد از مهاجرت ۱۲۹: آن مهاجرت ایندکس فیلتردار IX_PAY2_LOAN_PAID_IDH را روی PAY2_LOAN ساخت.
   SP_PAY2_CALC_RUN در ابتدای کار ANSI_WARNINGS را خاموش می کند و SQL Server به روزرسانی جدول دارای ایندکس
   فیلتردار را با ANSI_WARNINGS خاموش رد می کند (Msg 1934)؛ پس «محاسبه حقوق» و «بازمحاسبه» با خطای
   «UPDATE failed because the following SET options have incorrect settings: 'ANSI_WARNINGS'» می ایستاد.

   در SP_PAY2_CALC_RUN فقط دو جا ANSI_WARNINGS روشن و بعد دوباره خاموش می شود؛ باقی محاسبه همان رفتار قبلی را دارد:
   - دور EXEC SP_PAY2_REVERT_RUN (بازمحاسبه روی پیش نویس قبلی؛ آن رویه اقساط PAY2_LOAN را برمی گرداند).
     روشن کردن داخل خود SP_PAY2_REVERT_RUN کافی نبود (آزمایش روی SQL Server 2025).
   - دور به روزرسانی اقساط (PAY2_LOAN_SCHED و PAY2_LOAN).

   متن رویه جا به جا وصله می شود (مثل مهاجرت مرخصی ScriptSqly.Pay2LeaveWorkflow) چون هر دیتابیس نسخه وصله شده
   خودش را دارد. متن باید مو‌به‌مو با ScriptSqly.Pay2LoanAnsiWarnings.cs در External/ScriptSqly یکی بماند. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.SP_PAY2_CALC_RUN', N'P') IS NOT NULL
BEGIN
    DECLARE @body nvarchar(max) = OBJECT_DEFINITION(OBJECT_ID(N'dbo.SP_PAY2_CALC_RUN'));
    DECLARE @revert nvarchar(200) = N'EXEC SP_PAY2_REVERT_RUN @RUN_ID = @PREV_RUN_ID, @REVERT_BY = @CALC_BY;';
    DECLARE @loanStart nvarchar(200) = N'UPDATE PAY2_LOAN_SCHED SET RUN_ID = @NEW_RUN_ID';
    DECLARE @loanEnd nvarchar(200) = N'SET @LEAVE_MIN_USED =';
    IF CHARINDEX(N'SET ANSI_WARNINGS ON;', @body) = 0
    BEGIN
        IF CHARINDEX(@revert, @body) = 0 OR CHARINDEX(@loanStart, @body) = 0 OR CHARINDEX(@loanEnd, @body) = 0
            OR CHARINDEX(@revert, @body, CHARINDEX(@revert, @body) + 1) > 0
            OR CHARINDEX(@loanStart, @body, CHARINDEX(@loanStart, @body) + 1) > 0
            OR CHARINDEX(@loanEnd, @body, CHARINDEX(@loanEnd, @body) + 1) > 0
            OR CHARINDEX(@loanEnd, @body) < CHARINDEX(@loanStart, @body)
            THROW 51134, N'نسخه موتور محاسبه حقوق با مهاجرت ANSI_WARNINGS وام سازگار نیست.', 1;

        DECLARE @header int = CHARINDEX(N'PROCEDURE [dbo].[SP_PAY2_CALC_RUN]', @body);
        IF @header = 0 THROW 51134, N'تعریف موتور محاسبه حقوق قابل شناسایی نیست.', 1;

        SET @body = N'ALTER ' + SUBSTRING(@body, @header, LEN(@body));
        SET @body = REPLACE(@body, @revert, N'SET ANSI_WARNINGS ON; -- PAY2_LOAN ایندکس فیلتردار دارد (مهاجرت ۱۳۴)
                ' + @revert + N'
                SET ANSI_WARNINGS OFF;');
        SET @body = REPLACE(@body, @loanStart, N'SET ANSI_WARNINGS ON; -- PAY2_LOAN ایندکس فیلتردار دارد (مهاجرت ۱۳۴)
        ' + @loanStart);
        SET @body = REPLACE(@body, @loanEnd, N'SET ANSI_WARNINGS OFF;
        ' + @loanEnd);
        EXEC sys.sp_executesql @body;
    END;
END;
GO";
    }
}
