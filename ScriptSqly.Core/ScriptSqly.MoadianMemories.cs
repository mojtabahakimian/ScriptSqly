using Microsoft.Data.SqlClient;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// چند حافظه مالیاتی در یک دیتابیس (MOADIAN_MEMORY و نگاشت بخش به حافظه MOADIAN_MEMORY_DEPART).
        /// متن زیر باید مو‌به‌مو با Server/Database/115-moadian-memories.sql در مخزن Safir یکی بماند.
        /// </summary>
        private static void MoadianMemoriesScript(SqlConnection db)
        {
            ExecuteBatches(db, MoadianMemoriesSql);
        }

        private const string MoadianMemoriesSql = @"/* ═══════════════════════════════════════════════════════════════════
   چند حافظه مالیاتی در یک دیتابیس (هلدینگ یا واحدهای استانی):
   • MOADIAN_MEMORY: حافظه های دیگر، هر کدام با شناسه اصلی و آزمایشی، کلید خصوصی و گواهی امضای خودش.
   • MOADIAN_MEMORY_DEPART: هر بخش (DEPART.DEPATMAN) حداکثر به یک حافظه؛ یک حافظه چند بخش.

   حافظه پیش فرض همان SAZMAN می ماند: فاکتوری که بخشش به حافظه ای وصل نیست مثل قبل با SAZMAN می رود
   و نرم افزار ویندوزی تا این جدول ها خالی اند هیچ فرقی نمی بیند.
   idempotent است و داده ای عوض نمی کند.
   ═══════════════════════════════════════════════════════════════════ */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO
SET XACT_ABORT ON;
GO

IF OBJECT_ID(N'[dbo].[MOADIAN_MEMORY]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[MOADIAN_MEMORY](
        [ID] [int] IDENTITY(1,1) NOT NULL,
        [TITLE] [nvarchar](100) NOT NULL,
        [MEMORYID] [nvarchar](6) NULL,
        [MEMORYIDsand] [nvarchar](6) NULL,
        [PRIVIATEKEY] [nvarchar](max) NULL,
        [Dcertificate] [nvarchar](max) NULL,
        [ACTIVE] [bit] NOT NULL CONSTRAINT [DF_MOADIAN_MEMORY_ACTIVE] DEFAULT (1),
        [CRT] [datetime] NOT NULL CONSTRAINT [DF_MOADIAN_MEMORY_CRT] DEFAULT (GETDATE()),
        [UID] [int] NULL,
        CONSTRAINT [PK_MOADIAN_MEMORY] PRIMARY KEY CLUSTERED ([ID] ASC)
    );
END;
GO

IF OBJECT_ID(N'[dbo].[MOADIAN_MEMORY_DEPART]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[MOADIAN_MEMORY_DEPART](
        [DEPATMAN] [int] NOT NULL,
        [MEM_ID] [int] NOT NULL,
        CONSTRAINT [PK_MOADIAN_MEMORY_DEPART] PRIMARY KEY CLUSTERED ([DEPATMAN] ASC),
        CONSTRAINT [FK_MOADIAN_MEMORY_DEPART_MEM] FOREIGN KEY ([MEM_ID]) REFERENCES [dbo].[MOADIAN_MEMORY] ([ID]) ON DELETE CASCADE
    );
    CREATE NONCLUSTERED INDEX [IX_MOADIAN_MEMORY_DEPART_MEM] ON [dbo].[MOADIAN_MEMORY_DEPART] ([MEM_ID]);
END;
GO

PRINT N'جدول های چند حافظه مالیاتی (MOADIAN_MEMORY و MOADIAN_MEMORY_DEPART) آماده شد.';
GO";
    }
}
