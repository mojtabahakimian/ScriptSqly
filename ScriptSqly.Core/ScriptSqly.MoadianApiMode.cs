using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// حالت اتصال به سامانه مودیان (SAZMAN.MOADIAN_USE_V2: پیش فرض 0 = نسخه 1 بدون گواهی امضا، 1 = نسخه 2 با گواهی امضا).
        /// متن زیر باید مو‌به‌مو با Server/Database/100-moadian-api-mode.sql در مخزن Safir یکی بماند.
        /// </summary>
        private static void MoadianApiModeScript(SqlConnection db)
        {
            ExecuteBatches(db, MoadianApiModeSql);
        }

        private const string MoadianApiModeSql = @"/* ═══════════════════════════════════════════════════════════════════
   حالت اتصال به سامانه مودیان (SAZMAN.MOADIAN_USE_V2):
   • 0 (پیش فرض): بدون گواهی امضا (وب سرویس نسخه 1 - رفتار فعلی، بدون تغییر).
   • 1: با گواهی امضا (وب سرویس نسخه 2 - کلید خصوصی + گواهی X.509).

   idempotent است و تنظیم شرکت های فعلی را دست نمی زند (همه روی 0 می مانند).
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO
SET XACT_ABORT ON;
GO

IF OBJECT_ID(N'[dbo].[SAZMAN]', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.SAZMAN', N'MOADIAN_USE_V2') IS NULL
BEGIN
    ALTER TABLE [dbo].[SAZMAN]
        ADD [MOADIAN_USE_V2] [bit] NOT NULL
        CONSTRAINT [DF_SAZMAN_MOADIAN_USE_V2] DEFAULT (0);
END;
GO

PRINT N'ستون حالت اتصال به سامانه مودیان (SAZMAN.MOADIAN_USE_V2) با پیش فرض نسخه 1 آماده شد.';
GO";
    }
}
