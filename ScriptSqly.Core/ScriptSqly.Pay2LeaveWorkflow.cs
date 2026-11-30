using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        private static void Pay2LeaveWorkflowScript(SqlConnection db)
        {
            ExecuteBatches(db, Pay2LeaveWorkflowSql);
        }

        private const string Pay2LeaveWorkflowSql = @"SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.PAY2_LEAVE', N'U') IS NULL RETURN;
BEGIN TRY
    BEGIN TRAN;

    IF OBJECT_ID(N'dbo.PAY2_LEAVE_FLOW', N'U') IS NULL
        CREATE TABLE dbo.PAY2_LEAVE_FLOW (
            LEV_ID int NOT NULL PRIMARY KEY,
            WS_ID int NOT NULL,
            APPROVER_USER_ID int NULL,
            TASK_ID bigint NULL,
            REQUESTED_APPROVAL bit NOT NULL,
            APPLIED bit NOT NULL DEFAULT (0),
            APPROVED_AT datetime2 NULL,
            CONSTRAINT FK_PAY2_LEAVE_FLOW_LEAVE FOREIGN KEY (LEV_ID) REFERENCES dbo.PAY2_LEAVE(LEV_ID) ON DELETE CASCADE
        );
    ELSE
    BEGIN
        DECLARE @fkName sysname, @delAction tinyint;
        SELECT TOP 1 @fkName = fk.name, @delAction = fk.delete_referential_action
        FROM sys.foreign_keys fk
        WHERE fk.parent_object_id = OBJECT_ID(N'dbo.PAY2_LEAVE_FLOW')
          AND fk.referenced_object_id = OBJECT_ID(N'dbo.PAY2_LEAVE');
        IF @fkName IS NOT NULL AND @delAction <> 1
        BEGIN
            EXEC(N'ALTER TABLE dbo.PAY2_LEAVE_FLOW DROP CONSTRAINT [' + @fkName + N'];');
            SET @fkName = NULL;
        END;
        IF @fkName IS NULL
            EXEC(N'ALTER TABLE dbo.PAY2_LEAVE_FLOW WITH CHECK ADD CONSTRAINT FK_PAY2_LEAVE_FLOW_LEAVE FOREIGN KEY (LEV_ID) REFERENCES dbo.PAY2_LEAVE(LEV_ID) ON DELETE CASCADE;');
    END;

    IF OBJECT_ID(N'dbo.PAY2_LEAVE_MONTH', N'U') IS NULL
        CREATE TABLE dbo.PAY2_LEAVE_MONTH (
            LEV_ID int NOT NULL REFERENCES dbo.PAY2_LEAVE_FLOW(LEV_ID) ON DELETE CASCADE,
            PERIOD_DATE bigint NOT NULL,
            WS_ID int NOT NULL,
            DAYS smallint NOT NULL CHECK (DAYS BETWEEN 0 AND 31),
            EXTRA_MINUTES smallint NOT NULL CHECK (EXTRA_MINUTES BETWEEN 0 AND 1439),
            MINS_PER_DAY int NOT NULL CHECK (MINS_PER_DAY > 0),
            PRIMARY KEY (LEV_ID, PERIOD_DATE)
        );
    ELSE IF COL_LENGTH(N'dbo.PAY2_LEAVE_MONTH', N'WS_ID') IS NULL
    BEGIN
        EXEC(N'ALTER TABLE dbo.PAY2_LEAVE_MONTH ADD WS_ID int NULL;');
        EXEC(N'UPDATE M SET WS_ID = F.WS_ID FROM dbo.PAY2_LEAVE_MONTH M JOIN dbo.PAY2_LEAVE_FLOW F ON F.LEV_ID = M.LEV_ID WHERE M.WS_ID IS NULL;');
        EXEC(N'ALTER TABLE dbo.PAY2_LEAVE_MONTH ALTER COLUMN WS_ID int NOT NULL;');
    END;

    IF OBJECT_ID(N'dbo.PAY2_LEAVE_BAL_SEED', N'U') IS NULL
        CREATE TABLE dbo.PAY2_LEAVE_BAL_SEED (
            EMP_ID int NOT NULL,
            [YEAR] smallint NOT NULL,
            PRIMARY KEY (EMP_ID, [YEAR]),
            FOREIGN KEY (EMP_ID, [YEAR]) REFERENCES dbo.PAY2_LEAVE_BAL(EMP_ID, [YEAR]) ON DELETE CASCADE
        );

    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.PAY2_LEAVE_FLOW') AND name = N'IX_PAY2_LEAVE_FLOW_Approver')
        CREATE INDEX IX_PAY2_LEAVE_FLOW_Approver ON dbo.PAY2_LEAVE_FLOW(APPROVER_USER_ID, APPLIED, LEV_ID);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.PAY2_LEAVE_MONTH') AND name = N'IX_PAY2_LEAVE_MONTH_Period')
        CREATE INDEX IX_PAY2_LEAVE_MONTH_Period ON dbo.PAY2_LEAVE_MONTH(PERIOD_DATE, LEV_ID) INCLUDE (DAYS, EXTRA_MINUTES, MINS_PER_DAY);

    EXEC(N'CREATE OR ALTER VIEW dbo.PAY2_FINAL_LEAVE_MONTH AS
        SELECT L.EMP_ID, M.WS_ID, M.PERIOD_DATE, L.LEV_TYPE, M.DAYS, M.EXTRA_MINUTES,
               CONVERT(decimal(12,6), M.DAYS + M.EXTRA_MINUTES / CONVERT(decimal(12,6), M.MINS_PER_DAY)) AS EQUIVALENT_DAYS
        FROM dbo.PAY2_LEAVE_MONTH M
        JOIN dbo.PAY2_LEAVE_FLOW F ON F.LEV_ID = M.LEV_ID AND F.APPLIED = 1
        JOIN dbo.PAY2_LEAVE L ON L.LEV_ID = F.LEV_ID AND L.STATUS = 4;');

    EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_PAY2_LEAVE_FLOW_UPDATE ON dbo.PAY2_LEAVE AFTER UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            IF EXISTS (SELECT 1 FROM inserted I JOIN deleted D ON D.LEV_ID = I.LEV_ID
                       JOIN dbo.PAY2_LEAVE_FLOW F ON F.LEV_ID = I.LEV_ID
                       WHERE I.EMP_ID <> D.EMP_ID OR I.LEV_TYPE <> D.LEV_TYPE OR I.START_DATE <> D.START_DATE
                          OR I.END_DATE <> D.END_DATE OR I.REQ_DAYS <> D.REQ_DAYS OR I.REQ_HOURS <> D.REQ_HOURS
                          OR I.REQ_MINUTES <> D.REQ_MINUTES OR I.STATUS <> CASE WHEN F.APPLIED = 1 THEN 4 ELSE 1 END)
                THROW 51098, N''تغییر مدت یا وضعیت این مرخصی باید از گردش ثبت مرخصی سفیر انجام شود.'', 1;
        END;');

    EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_PAY2_LEAVE_FLOW_DELETE ON dbo.PAY2_LEAVE_FLOW AFTER DELETE AS
        BEGIN
            SET NOCOUNT ON;
            IF EXISTS (SELECT 1 FROM deleted WHERE APPLIED = 1)
                THROW 51098, N''حذف مستقیم مرخصی نهایی‌شده مجاز نیست؛ برای اصلاح یا برگشت در ماه باز از بخش پرسنل سفیر اقدام کنید.'', 1;

            UPDATE T SET STATUS = 3
            FROM dbo.TASKS T
            JOIN deleted D ON D.TASK_ID = T.IDNUM
            WHERE T.STATUS = 1;
        END;');

    EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_PAY2_LEAVE_BAL_WORKFLOW_GUARD ON dbo.PAY2_LEAVE_BAL AFTER UPDATE, DELETE AS
        BEGIN
            SET NOCOUNT ON;
            IF OBJECT_ID(N''dbo.PAY2_LEAVE_FLOW'', N''U'') IS NULL OR OBJECT_ID(N''dbo.PAY2_LEAVE_MONTH'', N''U'') IS NULL RETURN;

            DECLARE @msg nvarchar(300);
            ;WITH AutoUsed AS (
                SELECT L.EMP_ID, CONVERT(smallint, M.PERIOD_DATE / 10000) AS [YEAR],
                       SUM(CONVERT(bigint, M.DAYS) * M.MINS_PER_DAY + M.EXTRA_MINUTES) AS MIN_USED
                FROM dbo.PAY2_LEAVE_MONTH M
                JOIN dbo.PAY2_LEAVE_FLOW F ON F.LEV_ID = M.LEV_ID AND F.APPLIED = 1
                JOIN dbo.PAY2_LEAVE L ON L.LEV_ID = F.LEV_ID AND L.STATUS = 4
                WHERE L.LEV_TYPE IN (1, 6)
                GROUP BY L.EMP_ID, CONVERT(smallint, M.PERIOD_DATE / 10000)
            )
            SELECT TOP 1 @msg = CASE WHEN I.EMP_ID IS NULL
                    THEN N''سال '' + CAST(D.[YEAR] AS nvarchar(10)) + N'' دارای مرخصی نهایی‌شده است و حذف مانده آن ممکن نیست؛ ابتدا مرخصی‌های نهایی آن سال را از پرسنل حذف کنید.''
                    ELSE N''حداقل '' + CAST(A.MIN_USED AS nvarchar(20)) + N'' دقیقه از مصرف سال '' + CAST(D.[YEAR] AS nvarchar(10)) + N'' مربوط به مرخصی‌های نهایی‌شده است و نمی‌تواند کمتر شود.''
                END
            FROM deleted D
            JOIN AutoUsed A ON A.EMP_ID = D.EMP_ID AND A.[YEAR] = D.[YEAR]
            LEFT JOIN inserted I ON I.EMP_ID = D.EMP_ID AND I.[YEAR] = D.[YEAR]
            WHERE I.EMP_ID IS NULL OR (CONVERT(bigint, I.USED_MIN) < CONVERT(bigint, D.USED_MIN) AND CONVERT(bigint, I.USED_MIN) < A.MIN_USED);

            IF @msg IS NOT NULL THROW 51098, @msg, 1;
        END;');

    EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_PAY2_EMPLOYEE_WS_LEAVE_SYNC ON dbo.PAY2_EMPLOYEE AFTER UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            IF NOT UPDATE(WS_ID) RETURN;
            IF OBJECT_ID(N''dbo.PAY2_LEAVE_FLOW'', N''U'') IS NULL OR OBJECT_ID(N''dbo.PAY2_LEAVE_MONTH'', N''U'') IS NULL RETURN;

            UPDATE F SET WS_ID = I.WS_ID
            FROM dbo.PAY2_LEAVE_FLOW F
            JOIN dbo.PAY2_LEAVE L ON L.LEV_ID = F.LEV_ID
            JOIN inserted I ON I.EMP_ID = L.EMP_ID
            JOIN deleted D ON D.EMP_ID = I.EMP_ID
            WHERE I.WS_ID <> D.WS_ID AND F.APPLIED = 0;

            UPDATE M SET WS_ID = I.WS_ID
            FROM dbo.PAY2_LEAVE_MONTH M
            JOIN dbo.PAY2_LEAVE_FLOW F ON F.LEV_ID = M.LEV_ID
            JOIN dbo.PAY2_LEAVE L ON L.LEV_ID = F.LEV_ID
            JOIN inserted I ON I.EMP_ID = L.EMP_ID
            JOIN deleted D ON D.EMP_ID = I.EMP_ID
            WHERE I.WS_ID <> D.WS_ID AND F.APPLIED = 0;

            DECLARE @closedPeriod bigint;
            SELECT TOP 1 @closedPeriod = M.PERIOD_DATE
            FROM dbo.PAY2_LEAVE_MONTH M
            JOIN dbo.PAY2_LEAVE_FLOW F ON F.LEV_ID = M.LEV_ID AND F.APPLIED = 1
            JOIN dbo.PAY2_LEAVE L ON L.LEV_ID = F.LEV_ID
            JOIN inserted I ON I.EMP_ID = L.EMP_ID
            JOIN deleted D ON D.EMP_ID = I.EMP_ID AND M.WS_ID = D.WS_ID
            WHERE I.WS_ID <> D.WS_ID
              AND NOT EXISTS (
                  SELECT 1 FROM dbo.PAY2_PERIOD P
                  WHERE P.WS_ID = D.WS_ID AND P.PERIOD_DATE = M.PERIOD_DATE
                    AND (P.STATUS <> 1 OR EXISTS (SELECT 1 FROM dbo.PAY2_ATTENDANCE A WHERE A.PER_ID = P.PER_ID AND A.EMP_ID = L.EMP_ID AND A.LOCKED = 1))
              )
              AND EXISTS (
                  SELECT 1 FROM dbo.PAY2_PERIOD P2
                  WHERE P2.WS_ID = I.WS_ID AND P2.PERIOD_DATE = M.PERIOD_DATE
                    AND (P2.STATUS <> 1 OR EXISTS (SELECT 1 FROM dbo.PAY2_ATTENDANCE A2 WHERE A2.PER_ID = P2.PER_ID AND A2.EMP_ID = L.EMP_ID AND A2.LOCKED = 1))
              );
            IF @closedPeriod IS NOT NULL
            BEGIN
                DECLARE @cerr nvarchar(250) = N''کارکرد دوره '' + CAST(@closedPeriod / 100 AS nvarchar(20)) + N'' در کارگاه مقصد بسته است و کارمند مرخصی باز در این دوره دارد.'';
                THROW 51098, @cerr, 1;
            END;

            UPDATE M SET WS_ID = I.WS_ID
            FROM dbo.PAY2_LEAVE_MONTH M
            JOIN dbo.PAY2_LEAVE_FLOW F ON F.LEV_ID = M.LEV_ID AND F.APPLIED = 1
            JOIN dbo.PAY2_LEAVE L ON L.LEV_ID = F.LEV_ID
            JOIN inserted I ON I.EMP_ID = L.EMP_ID
            JOIN deleted D ON D.EMP_ID = I.EMP_ID AND M.WS_ID = D.WS_ID
            WHERE I.WS_ID <> D.WS_ID
              AND NOT EXISTS (
                  SELECT 1 FROM dbo.PAY2_PERIOD P
                  WHERE P.WS_ID = D.WS_ID AND P.PERIOD_DATE = M.PERIOD_DATE
                    AND (P.STATUS <> 1 OR EXISTS (SELECT 1 FROM dbo.PAY2_ATTENDANCE A WHERE A.PER_ID = P.PER_ID AND A.EMP_ID = L.EMP_ID AND A.LOCKED = 1))
              );

            UPDATE F SET WS_ID = I.WS_ID
            FROM dbo.PAY2_LEAVE_FLOW F
            JOIN dbo.PAY2_LEAVE L ON L.LEV_ID = F.LEV_ID
            JOIN inserted I ON I.EMP_ID = L.EMP_ID
            JOIN deleted D ON D.EMP_ID = I.EMP_ID
            WHERE I.WS_ID <> D.WS_ID AND F.APPLIED = 1 AND F.WS_ID = D.WS_ID
              AND NOT EXISTS (SELECT 1 FROM dbo.PAY2_LEAVE_MONTH M WHERE M.LEV_ID = F.LEV_ID AND M.WS_ID <> I.WS_ID);
        END;');

    -- Keep the manual attendance deduction and its existing reversal. Automatic leave has already been deducted.
    DECLARE @body nvarchar(max) = OBJECT_DEFINITION(OBJECT_ID(N'dbo.SP_PAY2_CALC_RUN'));
    DECLARE @attendance nvarchar(200) = N'SET @PER_START = @PERIOD_DATE + 1;';
    DECLARE @deduction nvarchar(200) = N'SET @LEAVE_MIN_USED = CAST(@LEAVE_DAYS * 440 AS INT);';
    IF @body IS NULL THROW 51098, N'موتور محاسبه حقوق برای مهاجرت مرخصی پیدا نشد.', 1;
    IF CHARINDEX(N'PAY2_FINAL_LEAVE_MONTH', @body) = 0
    BEGIN
        IF CHARINDEX(@attendance, @body) = 0 OR CHARINDEX(@deduction, @body) = 0
            OR CHARINDEX(@attendance, @body, CHARINDEX(@attendance, @body) + 1) > 0
            OR CHARINDEX(@deduction, @body, CHARINDEX(@deduction, @body) + 1) > 0
            THROW 51098, N'نسخه موتور محاسبه حقوق با مهاجرت مرخصی سازگار نیست.', 1;

        DECLARE @header int = CHARINDEX(N'PROCEDURE [dbo].[SP_PAY2_CALC_RUN]', @body);
        IF @header = 0 THROW 51098, N'تعریف موتور محاسبه حقوق قابل شناسایی نیست.', 1;

        SET @body = N'ALTER ' + SUBSTRING(@body, @header, LEN(@body));
        SET @body = REPLACE(@body, @attendance, N'
        SET @LEAVE_DAYS = ISNULL(@LEAVE_DAYS, 0) + ISNULL((
            SELECT SUM(M.EQUIVALENT_DAYS) FROM dbo.PAY2_FINAL_LEAVE_MONTH M
            WHERE M.EMP_ID = @EMP_ID AND M.WS_ID = @WS_ID AND M.PERIOD_DATE = @PERIOD_DATE AND M.LEV_TYPE IN (1, 6)
        ), 0);
        ' + @attendance);
        SET @body = REPLACE(@body, @deduction, N'
        SET @LEAVE_MIN_USED = ISNULL((SELECT CAST(A.LEAVE_DAYS * 440 AS INT) FROM dbo.PAY2_ATTENDANCE A
                                     WHERE A.PER_ID = @PER_ID AND A.EMP_ID = @EMP_ID), 0);');
        EXEC sys.sp_executesql @body;
    END;

    -- A future-year leave can create the balance before the annual transfer.
    SET @body = OBJECT_DEFINITION(OBJECT_ID(N'dbo.SP_PAY2_CARRYOVER_LEAVE'));
    IF @body IS NULL THROW 51098, N'رویه انتقال مانده مرخصی پیدا نشد.', 1;
    IF CHARINDEX(N'PAY2_LEAVE_BAL_SEED', @body) = 0
    BEGIN
        DECLARE @carryHeader int = CHARINDEX(N'PROCEDURE [dbo].[SP_PAY2_CARRYOVER_LEAVE]', @body);
        DECLARE @carryAnchor nvarchar(200) = N'INSERT INTO PAY2_LEAVE_BAL (EMP_ID, YEAR, ENTITLEMENT_MIN, USED_MIN, CARRIED_IN_MIN)';
        IF @carryHeader = 0 OR CHARINDEX(@carryAnchor, @body) = 0
            OR CHARINDEX(@carryAnchor, @body, CHARINDEX(@carryAnchor, @body) + 1) > 0
            THROW 51098, N'نسخه رویه انتقال مانده با مهاجرت مرخصی سازگار نیست.', 1;
        SET @body = N'ALTER ' + SUBSTRING(@body, @carryHeader, LEN(@body));
        SET @body = REPLACE(@body, @carryAnchor, N'
        UPDATE Target SET CARRIED_IN_MIN = Previous.CARRIED_OUT_MIN, UPDATED_AT = GETDATE()
        FROM dbo.PAY2_LEAVE_BAL Target
        JOIN dbo.PAY2_LEAVE_BAL_SEED Seed ON Seed.EMP_ID = Target.EMP_ID AND Seed.[YEAR] = Target.[YEAR]
        JOIN dbo.PAY2_LEAVE_BAL Previous ON Previous.EMP_ID = Target.EMP_ID AND Previous.[YEAR] = @FROM_YEAR
        JOIN dbo.PAY2_EMPLOYEE E ON E.EMP_ID = Target.EMP_ID
        WHERE Target.[YEAR] = @TO_YEAR AND Target.CARRIED_IN_MIN = 0 AND (@WS_ID IS NULL OR E.WS_ID = @WS_ID);

        DELETE Seed FROM dbo.PAY2_LEAVE_BAL_SEED Seed
        JOIN dbo.PAY2_LEAVE_BAL Previous ON Previous.EMP_ID = Seed.EMP_ID AND Previous.[YEAR] = @FROM_YEAR
        JOIN dbo.PAY2_EMPLOYEE E ON E.EMP_ID = Seed.EMP_ID
        WHERE Seed.[YEAR] = @TO_YEAR AND (@WS_ID IS NULL OR E.WS_ID = @WS_ID);
        ' + @carryAnchor);
        EXEC sys.sp_executesql @body;
    END;

    COMMIT;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK;
    THROW;
END CATCH;";
    }
}
