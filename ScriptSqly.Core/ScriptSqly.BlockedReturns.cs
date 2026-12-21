using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        private static void BlockedReturnsScript(SqlConnection db)
        {
            ExecuteBatches(db, BlockedReturnsSql);
        }

        private const string BlockedReturnsSql = @"-- A missing SAL_CHEK grant must deny access, including for existing users.
IF OBJECT_ID(N'dbo.TFORMS', N'U') IS NOT NULL
BEGIN
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    SELECT N'RETBLK', N'ثبت برگشت فروش و برگشت فروش آزاد برای مشتری مسدود', 3,
           ISNULL((SELECT TOP 1 GRP FROM dbo.TFORMS WHERE FORMNAME = N'HEAD_LST_FROOSH_BACK'), 5),
           (SELECT ISNULL(MAX(IDH), 0) + 1 FROM dbo.TFORMS WITH (UPDLOCK, HOLDLOCK)), GETDATE()
    WHERE NOT EXISTS (SELECT 1 FROM dbo.TFORMS WITH (UPDLOCK, HOLDLOCK) WHERE FORMNAME = N'RETBLK');
END;
";
    }
}
