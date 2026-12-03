using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// «پرکاربردهای من» در صفحه اصلی Safir (جدول SAFIR_USER_FAVORITE).
        /// متن زیر باید مو‌به‌مو با Server/Database/101-user-favorites.sql در مخزن Safir یکی بماند.
        /// </summary>
        private static void UserFavoritesScript(SqlConnection db)
        {
            ExecuteBatches(db, UserFavoritesSql);
        }

        private const string UserFavoritesSql = @"/* ═══════════════════════════════════════════════════════════════════
   «پرکاربردهای من» در صفحه اصلی Safir (Server/Controllers/FavoritesController).

   SAFIR_USER_FAVORITE — هر ردیف یک میان بر یک کاربر: نشانی صفحه (Href، مثل
                         /automation/tasks) و جای آن. عنوان و آیکون ذخیره نمی شود؛
                         Safir آن را از فهرست منو می خواند. حداکثر ۱۲ ردیف برای هر کاربر
                         (سرور می سنجد).

   نرم افزار ویندوزی این جدول را نمی خواند. idempotent است.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.SAFIR_USER_FAVORITE', N'U') IS NULL
CREATE TABLE dbo.SAFIR_USER_FAVORITE (
    UserCo        INT            NOT NULL,     -- SALA_DTL.IDD کاربر
    Href          NVARCHAR(200)  NOT NULL,
    SortOrder     INT            NOT NULL CONSTRAINT DF_SAFIR_USER_FAVORITE_Sort DEFAULT 0,
    CreatedAtUtc  DATETIME2      NOT NULL CONSTRAINT DF_SAFIR_USER_FAVORITE_Created DEFAULT SYSUTCDATETIME(),
    CONSTRAINT PK_SAFIR_USER_FAVORITE PRIMARY KEY (UserCo, Href)
);
GO

PRINT N'«پرکاربردهای من»: جدول SAFIR_USER_FAVORITE آماده شد.';
GO";
    }
}
