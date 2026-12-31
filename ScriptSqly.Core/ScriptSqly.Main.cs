using Dapper;
using Microsoft.Data.SqlClient;
using System;
using System.Data;
using System.IO;
using System.Text.RegularExpressions;

namespace ScriptSqly.Migrations
{
    public static partial class ScriptSqly
    {
        /// <summary>
        /// Update Database Via Scripts ...
        /// </summary>
        public static void LetsGo(string connectionString, bool isCustomCall = false, int _type_ = -1)
        {
            // Legacy runners use this entry point too. Acquire the same lock
            // before any database changes; the tracked call re-enters here.
            if (CurrentExecution.Value is null)
            {
                RunTracked(connectionString, isCustomCall, _type_);
                return;
            }
            using (var db = new SqlConnection(connectionString))
            {
                db.Open();

                // ساختار سابقه و ردیابی فعالیت کاربران.
                //
                // عمداً بیرون از بلوک isCustomCall است: این ساختار باید در هر
                // اجرا موجود باشد، نه فقط در اجراهای خاص. هزینه‌اش یک
                // رفت‌وبرگشت است، چون AuditScript اول با یک کوئری بررسی
                // می‌کند که همه چیز از قبل ساخته شده یا نه.
                AuditScript(db, isCustomCall);

                // ردیف‌های PGET_LST مرجع چاپ اسناد تاریخی خزانه هستند؛ جداول چک فقط
                // اطلاعات تکمیلی می‌دهند و تغییر وضعیت فعلی‌شان نباید ردیفی را حذف/تکرار کند.
                // شکست این اصلاح نباید ورود کاربر به برنامه را متوقف کند، ولی باید قابل پیگیری باشد.
                try
                {
                    TreasuryDocumentReportViewsScript(db, previewOnly: false);
                }
                catch (Exception ex)
                {
                    LogNonBlockingMigrationFailure(nameof(TreasuryDocumentReportViewsScript), db.Database, ex);
                }

                #region SALARY
                if (_type_ == 2) //مخصوص حقوق
                {
                    SalaryScript(true, db);
                    Pay2LeaveWorkflowScript(db);
                    Pay2LoanAnsiWarningsScript(db); //Safir: (۱۳۴) بعد از وصله مرخصی، چون SalaryScript رویه ها را از نو می سازد
                }
                #endregion

                if (_type_ == 2)
                {
                    CostCloseScript(db);
                }

                #region DENAFARAZ MIGRATION
                if (_type_ == 10) // تبدیل دنافراز به مسترکارکت
                {
                    DenaFarazMigration(db);
                }
                #endregion
                //try { db.Execute($@""); } catch { }

                var SanadCount = db.Query<double?>("SELECT COUNT(*) FROM dbo.DEED_HED").FirstOrDefault();

                if (SanadCount == null || SanadCount <= 0)
                {
                    isCustomCall = true;
                }

                if (isCustomCall)
                {
                    if (db.ExecuteScalar<int>("SELECT CASE WHEN OBJECT_ID(N'dbo.HEAD_LST',N'U') IS NULL THEN 0 ELSE 1 END") == 1)
                        TryInvoiceReportViewScript(db);
                    TechnicalCodeMapGroupsScript(db);
                    SmsMessageTextScript(db);
                    AmvalArchiveScript(db);
                    try { ExecuteMigration(db, "ALTER TABLE dbo.OTHER_DTL ALTER COLUMN TOZIH NVARCHAR(1000) NULL"); } catch { } //اضافه کردن توضیحات بیشتر به Ctrl + G سایر اطلاعا حواله انبار فروش

                    //نوع ارز سطرهای خزانه و سند ; در هر اجرا بررسی میشود چون فرم خزانه بدون این ستون کار نمیکند
                    foreach (var ARZKIND2_TABLE in new[] { "PGET_LST", "TR_PGET_LST", "DEED_DTL" })
                    {
                        try { ExecuteMigration(db, $@"IF COL_LENGTH('dbo.{ARZKIND2_TABLE}', 'ARZKIND2') IS NULL ALTER TABLE [dbo].[{ARZKIND2_TABLE}] ADD [ARZKIND2] [bigint] NULL"); } catch { }
                    }

                    //مرکز هزینهٔ سطرهای خزانه ; همین اول بررسی میشود تا خطای اسکریپت‌های اختیاری بعدی جلوی ساختش را نگیرد
                    foreach (var MHAZ_TABLE in new[] { "PGET_LST", "TR_PGET_LST" })
                    {
                        try { ExecuteMigration(db, $@"IF COL_LENGTH('dbo.{MHAZ_TABLE}', 'MHAZ_NO') IS NULL ALTER TABLE [dbo].[{MHAZ_TABLE}] ADD [MHAZ_NO] [int] NULL"); } catch { }
                    }

                    //ویوهای «SELECT جدول.*» (مثل pish_view) ستون‌هایی را که بعد از ساختشان به جدول اضافه شده نمی‌شناسند؛
                    //در DENAF_YAZD1405 فرم پیش‌فاکتور با «Invalid column name CRT/UID» باز نمی‌شد. نوسازی متادیتا بی‌خطر و تکرارپذیر است
                    foreach (var STAR_VIEW in new[] { "pish_view" })
                    {
                        try { ExecuteMigration(db, $@"IF OBJECT_ID(N'dbo.{STAR_VIEW}', N'V') IS NOT NULL EXEC sp_refreshview N'dbo.{STAR_VIEW}'"); } catch { }
                    }

                    SequentialKeyContentionScript(db);
                    DeedDtlBalanceCoveringIndex(db);

                    try
                    {
                        ExecuteMigration(db, @"IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[OSTAN_RPT]') AND type in (N'U'))
                                 BEGIN
                                     CREATE TABLE [dbo].[OSTAN_RPT] ( 
                                         ID INT IDENTITY(1, 1) PRIMARY KEY, 
                                         WeightInKilograms DECIMAL(18, 2), 
                                         TotalAmount DECIMAL(18, 2), 
                                         Province NVARCHAR(255), 
                                         ProvinceCode INT)
                                 END");
                    }
                    catch { }

                    #region ALTER OTHER_DTL

                    // Prevent truncation errors when saving longer truck plate/description values.
                    // NOTE: keep this idempotent; if the column already has a larger size the command is harmless.
                    try { ExecuteMigration(db, "ALTER TABLE dbo.OTHER_DTL ALTER COLUMN CAMIUN_NUM NVARCHAR(100) NULL"); } catch { }

                    #endregion

                    #region UPDATE CHEK VIEWS (TAFSILI 2, 3, 4)
                    try
                    {
                        ExecuteMigration(db, @"CREATE OR ALTER VIEW dbo.CHEK_PLIST AS
SELECT  dbo.PAY_GETP.N_SERI, dbo.PAY_GETP.BANK, dbo.PAY_GETP.DATE_S, dbo.PAY_GETP.DATE, dbo.PAY_GETP.SHOBEH, dbo.PAY_GETP.MABL,
        dbo.PAY_GETP.N_HESAB, dbo.PAY_GETP.N_S, dbo.TCOD_BANKS.NAMES, dbo.PAY_GETP.NAME_TAH, dbo.PAY_GETP.RADIF,
        dbo.PAY_GETP.N_KOL, dbo.PAY_GETP.N_MOIN, dbo.PAY_GETP.N_TAF,
        TRY_CAST(dbo.GETTAF2(dbo.PAY_GETP.HES1) AS INT) AS HES_T2,
        TRY_CAST(dbo.GETTAF3(dbo.PAY_GETP.HES1) AS INT) AS HES_T3,
        TRY_CAST(dbo.GETTAF4(dbo.PAY_GETP.HES1) AS INT) AS HES_T4,
        dbo.PAY_GETP.N_KOL2, dbo.PAY_GETP.N_MOIN2, dbo.PAY_GETP.N_TAF2,
        dbo.PAY_GETP.N_KOL3, dbo.PAY_GETP.N_MOIN3, dbo.PAY_GETP.N_TAF3,
        dbo.PAY_GETP.VAZ, dbo.PAY_GETP.HES1, dbo.PAY_GETP.HES2, dbo.PAY_GETP.HES3,
        dbo.PAY_GETP.CRT , dbo.PAY_GETP.UID, dbo.PAY_GETP.SAYADI
FROM    dbo.TCOD_BANKS INNER JOIN
        dbo.PAY_GETP ON dbo.TCOD_BANKS.CODE = dbo.PAY_GETP.BANK
WHERE   (dbo.PAY_GETP.N_KOL <> 911)");
                    }
                    catch { }

                    try
                    {
                        ExecuteMigration(db, @"CREATE OR ALTER VIEW dbo.CHKE_DLIST AS
SELECT  dbo.PAY_GETD.N_SERI, dbo.PAY_GETD.BANK, dbo.PAY_GETD.DATE_S, dbo.PAY_GETD.DATE, dbo.PAY_GETD.SHOBEH, dbo.PAY_GETD.MABL, dbo.PAY_GETD.NAME_TAH, dbo.PAY_GETD.N_HESAB, dbo.PAY_GETD.N_S,
        dbo.PAY_GETD.N_KOL, dbo.PAY_GETD.N_MOIN, dbo.PAY_GETD.N_TAF,
        TRY_CAST(dbo.GETTAF2(dbo.PAY_GETD.HES1) AS INT) AS HES_T2,
        TRY_CAST(dbo.GETTAF3(dbo.PAY_GETD.HES1) AS INT) AS HES_T3,
        TRY_CAST(dbo.GETTAF4(dbo.PAY_GETD.HES1) AS INT) AS HES_T4,
        dbo.PAY_GETD.N_KOL2, dbo.PAY_GETD.N_MOIN2, dbo.PAY_GETD.N_KOL3, dbo.PAY_GETD.N_MOIN3, dbo.PAY_GETD.NUMBER, dbo.PAY_GETD.TAG, dbo.PAY_GETD.ANBAR,
        dbo.PAY_GETD.RADIF, dbo.PAY_GETD.CUST_NO, dbo.PAY_GETD.VAZ, dbo.TCOD_BANKS.NAMES, dbo.PAY_GETD.N_TAF2, dbo.PAY_GETD.N_TAF3, dbo.CUST_HESAB.NAME, dbo.PAY_GETD.SANDUGH,
        dbo.PAY_GETD.LIST_NO AS SHOB_COD, dbo.PAY_GETD.KIND, dbo.CHRE_LSPH.RADIF AS LISTNO, ISNULL(VAGOZARI_LOG.DATE_V, dbo.CHRE_LSPH.DATE) AS DATE_VAGOZARI, dbo.PAY_GETD.HES1, dbo.PAY_GETD.HES2, dbo.PAY_GETD.HES3, dbo.Udatediff(dbo.PAY_GETD.DATE,
        dbo.PAY_GETD.DATE_S) AS modat, dbo.PAY_GETD.ESTELAM, dbo.Uday(dbo.PAY_GETD.DATE_S) AS DS, dbo.Umonth(dbo.PAY_GETD.DATE_S) AS MS, dbo.Uyear(dbo.PAY_GETD.DATE_S) AS YS,
        dbo.Uday(dbo.PAY_GETD.DATE) AS DD, dbo.Umonth(dbo.PAY_GETD.DATE) AS MD, dbo.Uyear(dbo.PAY_GETD.DATE) AS YD, dbo.PAY_GETD.SAYADI
FROM    dbo.TCOD_BANKS INNER JOIN
        dbo.PAY_GETD ON dbo.TCOD_BANKS.CODE = dbo.PAY_GETD.BANK LEFT OUTER JOIN
        dbo.CHRE_LSPH ON dbo.PAY_GETD.N_SERI = dbo.CHRE_LSPH.N_SERI AND dbo.PAY_GETD.BANK = dbo.CHRE_LSPH.BANK AND dbo.PAY_GETD.DATE_S = dbo.CHRE_LSPH.DATE_S OUTER APPLY
            (SELECT TOP 1 DATE_V
              FROM dbo.PAY_GETD_LOG
              WHERE N_SERI = dbo.PAY_GETD.N_SERI AND BANK = dbo.PAY_GETD.BANK AND DATE_S = dbo.PAY_GETD.DATE_S AND VAZ = 4
              ORDER BY DATETIM DESC) AS VAGOZARI_LOG LEFT OUTER JOIN
        dbo.CUST_HESAB ON ISNULL(dbo.PAY_GETD.HES1, RTRIM(CAST(dbo.PAY_GETD.N_KOL AS nvarchar)) + '-' + RTRIM(CAST(dbo.PAY_GETD.N_MOIN AS nvarchar)) + '-' + RTRIM(CAST(dbo.PAY_GETD.N_TAF AS nvarchar))) = dbo.CUST_HESAB.hes");
                    }
                    catch { }
                    #endregion

                    try { ExecuteMigration(db, $@"ALTER TABLE PAY_GETD
									   ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { } //برای پشت فاکتور و دریافت چک برای قادر به ذخیره با شرط آیدی
                    try { ExecuteMigration(db, $@"
INSERT INTO dbo.PRICE_PAYNO ([PPID], [PPAME], [TR_DATE], [USERNAME], [MODAT])
SELECT seed.[PPID], seed.[PPAME], seed.[TR_DATE], seed.[USERNAME], seed.[MODAT] FROM (VALUES
(0, N'آزاد', GETDATE(), N'System', 0)
) AS seed ([PPID], [PPAME], [TR_DATE], [USERNAME], [MODAT])
WHERE NOT EXISTS (SELECT 1 FROM dbo.PRICE_PAYNO AS target WHERE target.[PPID]=seed.[PPID]);
"); } catch { } //برای کمبوباکس نحوه پرداخت ازاد خالی نباشه

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.MODULE_D ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { } //برای سایر واحد ها قابل آپدیت کردن با آیدی

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.TAKHPERS ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { }

                    try { ExecuteMigration(db, $@"
IF OBJECT_ID(N'dbo.DEFAULTDEP',N'U') IS NULL
BEGIN
CREATE TABLE [dbo].[DEFAULTDEP](
	[TFSAZMAN] [int] NULL,
	[SHIFT] [int] NULL,
	[USERID] [int] NOT NULL,
	[CRT] [datetime] NULL,
	[UID] [int] NULL,
 CONSTRAINT [PK_DEFAULTDEP] PRIMARY KEY CLUSTERED 
(
	[USERID] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
) ON [PRIMARY]
END;
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.DEFAULTDEP') AND name=N'CRT' AND default_object_id<>0)
ALTER TABLE [dbo].[DEFAULTDEP] ADD  DEFAULT (getdate()) FOR [CRT]
"); } catch { }


                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.TCOD_MAP ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.TCOD_MAP_GRP ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.AZAE ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { }

                    try { ExecuteMigration(db, $@"
INSERT INTO GSCALE ([GSCACOD], [GSCANAME], [GSCAKIND])
SELECT seed.[GSCACOD], seed.[GSCANAME], seed.[GSCAKIND] FROM (VALUES
(1, N'پارامتر کيفي  ليکرت', 1),
(2, N'تحصيلات', 1),
(3, N'سن', 0),
(4, N'سابقه پروانه کسب', 0),
(5, N'سابقه فعاليت در آباديس', 1),
(6, N'تاهل-تجرد', 1),
(7, N'بله /خير', 0),
(8, N'ميانگين خريد ماهيانه  در 6 ماه گذشته', 0),
(9, N'سابقه کارشناس فروش در شرکت', 0),
(10, N'ميانگين فروش 6 ماهه کارشناس', 0),
(11, N'انظبات مالي', 0),
(12, N'پارامتر کيفي  ليکرت کارشناسان فروش', 0)
) AS seed ([GSCACOD], [GSCANAME], [GSCAKIND])
WHERE NOT EXISTS (SELECT 1 FROM GSCALE AS target WHERE target.[GSCACOD]=seed.[GSCACOD]);
"); } catch { }

                    try { ExecuteMigration(db, $@"
INSERT INTO GSCADTL ([GSCADTCOD], [GSCANAME], [GSCAGRADE], [GSCAFROM], [GSCATO], [GSCACOD])
SELECT seed.[GSCADTCOD], seed.[GSCANAME], seed.[GSCAGRADE], seed.[GSCAFROM], seed.[GSCATO], seed.[GSCACOD] FROM (VALUES
( 1, N'عالی', 100, 0, 0, 1 ),
									( 2, N'خیلی خوب', 83, 0, 0, 1 ), 
									( 3, N'خوب', 66, 0, 0, 1 ), 
									( 4, N'متوسط', 50, 0, 0, 1 ), 
									( 5, N'ضعیف', 33, 0, 0, 1 ), 
									( 6, N'خیلی ضعیف', 16, 0, 0, 1 ), 
									( 7, N'بد', 0, 0, 0, 1 ), 
									( 8, N'تا دیپلم', 20, 0, 0, 2 ), 
									( 9, N'فوق دیپلم', 40, 0, 0, 2 ), 
									( 10, N'لیسانس', 60, 0, 0, 2 ), 
									( 11, N'فوق لیسانس', 80, 0, 0, 2 ), 
									( 12, N'دکتری', 100, 0, 0, 2 ), 
									( 13, N'تا 30', 0, 0, 30, 3 ), 
									( 14, N'31', 5, 31, 31, 3 ), 
									( 15, N'32', 10, 32, 32, 3 ), 
									( 16, N'33', 15, 33, 33, 3 ), 
									( 17, N'34', 20, 34, 34, 3 ), 
									( 18, N'35', 25, 35, 35, 3 ), 
									( 19, N'36', 30, 36, 36, 3 ), 
									( 20, N'37', 35, 37, 37, 3 ), 
									( 21, N'38', 40, 38, 38, 3 ), 
									( 22, N'39', 45, 39, 39, 3 ), 
									( 23, N'40', 50, 40, 40, 3 ), 
									( 24, N'41', 55, 41, 41, 3 ), 
									( 25, N'42', 60, 42, 42, 3 ), 
									( 26, N'43', 65, 43, 43, 3 ), 
									( 27, N'44', 70, 44, 44, 3 ), 
									( 28, N'45', 75, 45, 45, 3 ), 
									( 29, N'46', 80, 46, 46, 3 ), 
									( 30, N'47', 85, 47, 47, 3 ), 
									( 31, N'48', 90, 48, 48, 3 ), 
									( 32, N'49', 95, 49, 49, 3 ), 
									( 33, N'50', 100, 50, 50, 3 ), 
									( 34, N'زیر 1 سال', 0, 1, 1, 4 ), 
									( 35, N'1 سال', 10, 1, 1, 4 ), 
									( 36, N'2 سال', 20, 2, 2, 4 ), 
									( 37, N'3 سال', 30, 3, 3, 4 ), 
									( 38, N'4 سال', 40, 4, 4, 4 ), 
									( 39, N'5 سال', 50, 5, 5, 4 ), 
									( 40, N'6 سال', 60, 6, 6, 4 ), 
									( 41, N'7 سال', 70, 7, 7, 4 ), 
									( 42, N'8 سال', 80, 8, 8, 4 ), 
									( 43, N'9 سال', 90, 9, 9, 4 ), 
									( 44, N'10 سال', 100, 10, 10, 4 ), 
									( 45, N'بیشتر 10 سال', 100, 11, 1000, 4 ), 
									( 46, N'بیشتر از 50', 100, 51, 1000, 3 ), 
									( 47, N'زیر 6 ماه', 0, 0, 0, 5 ), 
									( 48, N'6ماه', 10, 60, 1000, 5 ), 
									( 49, N'1 سال', 20, 0, 0, 5 ), 
									( 50, N'1.5 سال', 30, 0, 0, 5 ), 
									( 51, N'2 سال', 40, 0, 0, 5 ), 
									( 52, N'2.5 سال', 50, 0, 0, 5 ), 
									( 53, N'3 سال', 60, 0, 0, 5 ), 
									( 54, N'3.5 سال', 70, 0, 0, 5 ), 
									( 55, N'4 سال', 80, 0, 0, 5 ), 
									( 56, N'4.5 سال', 90, 0, 0, 5 ), 
									( 57, N'5 سال وبیشتر', 100, 0, 0, 5 ), 
									( 58, N'مجرد', 0, 0, 0, 6 ), 
									( 59, N'متاهل', 100, 0, 0, 6 ), 
									( 60, N'بله', 100, 0, 0, 7 ), 
									( 61, N'خیر', 0, 0, 0, 7 ), 
									( 62, N'زیر50 میلیون تومان', 0, 0, 0, 8 ), 
									( 63, N'از 50 تا 100 میلیون تومان', 10, 0, 0, 8 ), 
									( 64, N'از 100 تا 150 میلیون تومان', 20, 0, 0, 8 ), 
									( 65, N'از 150 تا 200 میلیون تومان', 30, 0, 0, 8 ), 
									( 66, N'از 200 تا 250 میلیون تومان', 40, 0, 0, 8 ), 
									( 67, N'از 250 تا 300 میلیون تومان', 50, 0, 0, 8 ), 
									( 68, N'از 300 تا 350 میلیون تومان', 60, 0, 0, 8 ), 
									( 69, N'از 350 تا 400 میلیون تومان', 70, 0, 0, 8 ), 
									( 70, N'از 400 تا 450 میلیون تومان', 80, 0, 0, 8 ), 
									( 71, N'از 450 تا 500 میلیون تومان', 90, 0, 0, 8 ), 
									( 72, N'از 500 میلیون تومان به بالا', 100, 0, 0, 8 ), 
									( 73, N'زیر 1 سال', 0, 0, 0, 9 ), 
									( 74, N'1 سال', 100, 0, 0, 9 ), 
									( 75, N'2 سال', 200, 0, 0, 9 ), 
									( 76, N'3 سال', 300, 0, 0, 9 ), 
									( 77, N'4 سال', 400, 0, 0, 9 ), 
									( 78, N'5 سال', 500, 0, 0, 9 ), 
									( 79, N'6 سال', 600, 0, 0, 9 ), 
									( 80, N'7 سال', 700, 0, 0, 9 ), 
									( 81, N'8 سال', 800, 0, 0, 9 ), 
									( 82, N'9 سال', 900, 0, 0, 9 ), 
									( 83, N'10 سال و بیشتر', 1000, 0, 0, 9 ), 
									( 84, N'زیر 200 میلیون تومان', 100, 0, 0, 10 ), 
									( 85, N'از 200 تا 400 میلیون تومان', 200, 0, 0, 10 ), 
									( 86, N'از 400 تا 600 میلیون تومان', 300, 0, 0, 10 ), 
									( 87, N'از 600 تا 800 میلیون تومان', 400, 0, 0, 10 ), 
									( 88, N'از 800 میلیون تا 1 میلیارد', 500, 0, 0, 10 ), 
									( 89, N'از 1 میلیارد تا 1.2 میلیارد', 600, 0, 0, 10 ), 
									( 90, N'از1.2  میلیارد تا 1.4 میلیارد', 700, 0, 0, 10 ), 
									( 91, N'از 1.4میلیارد تا 1.6 میلیارد', 800, 0, 0, 10 ), 
									( 92, N'از 1.6میلیارد تا 1.8 میلیارد', 900, 0, 0, 10 ), 
									( 93, N'از 1.8میلیارد تا 2 میلیارد', 1000, 0, 0, 10 ), 
									( 94, N'عالی', 1000, 0, 0, 11 ), 
									( 95, N'خیلی خوب', 830, 0, 0, 11 ), 
									( 96, N'خوب', 660, 0, 0, 11 ), 
									( 97, N'متوسط', 500, 0, 0, 11 ), 
									( 98, N'ضعیف', 330, 0, 0, 11 ), 
									( 99, N'خیلی ضعیف', 160, 0, 0, 11 ), 
									( 100, N'بد', 0, 0, 0, 11 ), 
									( 101, N'عالی', 1000, 0, 0, 12 ), 
									( 102, N'خیلی خوب', 830, 0, 0, 12 ), 
									( 103, N'خوب', 660, 0, 0, 12 ), 
									( 104, N'متوسط', 500, 0, 0, 12 ), 
									( 105, N'ضعیف', 330, 0, 0, 12 ), 
									( 106, N'خیلی ضعیف', 160, 0, 0, 12 ), 
									( 107, N'بد', 0, 0, 0, 12 )
) AS seed ([GSCADTCOD], [GSCANAME], [GSCAGRADE], [GSCAFROM], [GSCATO], [GSCACOD])
WHERE NOT EXISTS (SELECT 1 FROM GSCADTL AS target WHERE target.[GSCADTCOD]=seed.[GSCADTCOD]);
"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.TOTA_HES ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { } // سرفصل حساب های کل

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.DETA_HES ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { } // سرفصل حساب های معین

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.HEAD_MANF ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { }

                    try { ExecuteMigration(db, $@"
IF OBJECT_ID(N'dbo.TR_PAY_GETD',N'U') IS NULL
BEGIN
CREATE TABLE [dbo].[TR_PAY_GETD]
									(
									[N_SERI] [float] NULL,
									[BANK] [int] NULL,
									[DATE_S] [bigint] NULL,
									[DATE] [bigint] NULL,
									[SHOBEH] [nvarchar] (40) COLLATE Arabic_CI_AS NULL,
									[MABL] [float] NULL,
									[NAME_TAH] [nvarchar] (120) COLLATE Arabic_CI_AS NULL,
									[N_HESAB] [nvarchar] (100) COLLATE Arabic_CI_AS NULL,
									[N_S] [float] NULL,
									[N_KOL] [int] NULL,
									[N_MOIN] [int] NULL,
									[N_TAF] [int] NULL,
									[N_KOL2] [int] NULL,
									[N_MOIN2] [int] NULL,
									[N_TAF2] [int] NULL,
									[N_KOL3] [int] NULL,
									[N_MOIN3] [int] NULL,
									[N_TAF3] [int] NULL,
									[NUMBER] [float] NULL,
									[TAG] [float] NULL,
									[ANBAR] [float] NULL,
									[RADIF] [float] NULL,
									[CUST_NO] [nvarchar] (40) COLLATE Arabic_CI_AS NULL,
									[VAZ] [float] NULL,
									[LIST_NO] [int] NULL,
									[KIND] [int] NULL,
									[SANDUGH] [int] NULL,
									[HES1] [nvarchar] (80) COLLATE Arabic_CI_AS NULL,
									[HES2] [nvarchar] (80) COLLATE Arabic_CI_AS NULL,
									[HES3] [nvarchar] (80) COLLATE Arabic_CI_AS NULL,
									[ESTELAM] [nvarchar] (510) COLLATE Arabic_CI_AS NULL,
									[CRT] [datetime] NULL,
									[UID] [int] NULL,
									[SAYADI] [nvarchar] (32) COLLATE Arabic_CI_AS NULL,
									[ID] [bigint] NULL,
									[UP_DATE] [bigint] NOT NULL,
									[UP_TIME] [float] NOT NULL,
									[UP_USER_NAME] [nvarchar] (40) COLLATE Arabic_CI_AS NULL,
									[PC_NAME] [nvarchar] (50) COLLATE Arabic_CI_AS NULL,
									[IPADD] [nvarchar] (50) COLLATE Arabic_CI_AS NULL,
									[TRIDD] [int] NOT NULL IDENTITY(1, 1)
									) ON [PRIMARY]
END;
"); } catch { }

                    try { ExecuteMigration(db, $@"
IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.TR_PAY_GETD') AND type='PK')
ALTER TABLE [dbo].[TR_PAY_GETD] ADD CONSTRAINT [PK__TR_PAY_G__9FFE4EA46E02EDDB] PRIMARY KEY CLUSTERED ([TRIDD]) ON [PRIMARY]
"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.HEAD_MANF ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.TAKHFIF_DEF_DTL ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.CUSTKIND_TF ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.TCODE_MENUITEM ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.PAY_GETP ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { }

                    // وضعیت ثبت/تأیید صیادی چک‌ها؛ مستقل از شمارهٔ صیادی (SAYADI) و از گردش مالی.
                    // NULL = نامشخص، 0 = انجام نشده، 1 = انجام شده
                    try
                    {
                        ExecuteMigration(db, @"
IF COL_LENGTH('dbo.PAY_GETD','SAYADI_STATUS') IS NULL ALTER TABLE dbo.PAY_GETD ADD SAYADI_STATUS tinyint NULL;
IF COL_LENGTH('dbo.PAY_GETD','SAYADI_STATUS_DATE') IS NULL ALTER TABLE dbo.PAY_GETD ADD SAYADI_STATUS_DATE bigint NULL;
IF COL_LENGTH('dbo.PAY_GETD','SAYADI_STATUS_UID') IS NULL ALTER TABLE dbo.PAY_GETD ADD SAYADI_STATUS_UID int NULL;
IF COL_LENGTH('dbo.PAY_GETP','SAYADI_STATUS') IS NULL ALTER TABLE dbo.PAY_GETP ADD SAYADI_STATUS tinyint NULL;
IF COL_LENGTH('dbo.PAY_GETP','SAYADI_STATUS_DATE') IS NULL ALTER TABLE dbo.PAY_GETP ADD SAYADI_STATUS_DATE bigint NULL;
IF COL_LENGTH('dbo.PAY_GETP','SAYADI_STATUS_UID') IS NULL ALTER TABLE dbo.PAY_GETP ADD SAYADI_STATUS_UID int NULL;
");
                    }
                    catch { }

                    try { ExecuteMigration(db, $@"ALTER VIEW ANBARGRD_SUB2 AS  SELECT  dbo.ANBGRD_LST.MOG - dbo.ANBGRD_LST.NUM2 AS EKH, dbo.ANBGRD_LST.GRD_NUM, dbo.ANBGRD_LST.CODE, dbo.STUF_DEF.NAME AS nam, dbo.ANBGRD_LST.MOG, dbo.ANBGRD_LST.NUM1, dbo.ANBGRD_LST.NUM2, 
                         dbo.ANBGRD_LST.NUM3, dbo.ANBGRD_LST.MABL, dbo.TCOD_VAHEDS.NAMES, dbo.STUF_DEF.N_FANI, dbo.TCOD_STUFGROUP.NAMES AS grp
					     FROM            dbo.ANBGRD_LST INNER JOIN
					                              dbo.STUF_DEF ON dbo.ANBGRD_LST.CODE = dbo.STUF_DEF.CODE INNER JOIN
					                              dbo.TCOD_VAHEDS ON dbo.STUF_DEF.VAHED = dbo.TCOD_VAHEDS.CODE INNER JOIN
					                              dbo.TCOD_STUFGROUP ON dbo.STUF_DEF.RADAH = dbo.TCOD_STUFGROUP.CODE
					     WHERE        (dbo.ANBGRD_LST.MOG - dbo.ANBGRD_LST.NUM1 <> 0)"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER VIEW ANBARGRD_SUB3 AS  SELECT  dbo.ANBGRD_LST.MOG - dbo.ANBGRD_LST.NUM2 AS EKH, dbo.ANBGRD_LST.GRD_NUM, dbo.ANBGRD_LST.CODE, dbo.STUF_DEF.NAME AS nam, dbo.ANBGRD_LST.MOG, dbo.ANBGRD_LST.NUM1, dbo.ANBGRD_LST.NUM2, 
                         dbo.ANBGRD_LST.NUM3, dbo.ANBGRD_LST.MABL, dbo.TCOD_VAHEDS.NAMES, dbo.STUF_DEF.N_FANI, dbo.TCOD_STUFGROUP.NAMES AS grp
					     FROM            dbo.ANBGRD_LST INNER JOIN
					                              dbo.STUF_DEF ON dbo.ANBGRD_LST.CODE = dbo.STUF_DEF.CODE INNER JOIN
					                              dbo.TCOD_VAHEDS ON dbo.STUF_DEF.VAHED = dbo.TCOD_VAHEDS.CODE INNER JOIN
					                              dbo.TCOD_STUFGROUP ON dbo.STUF_DEF.RADAH = dbo.TCOD_STUFGROUP.CODE
					     WHERE        (dbo.ANBGRD_LST.MOG - dbo.ANBGRD_LST.NUM1 <> 0)"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.VISITOR_DTL ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { }

                    try { ExecuteMigration(db, $@"CREATE OR ALTER FUNCTION dbo.ExtractAccountPattern
									(
									    @InputString NVARCHAR(4000)
									)
									RETURNS NVARCHAR(100)
									AS
									BEGIN
									    DECLARE @Result NVARCHAR(100) = ''
									    DECLARE @Char NCHAR(1)
									    DECLARE @IsInPattern BIT = 0
									    DECLARE @i INT = 1
									
									    WHILE @i <= LEN(@InputString)
									    BEGIN
									        SET @Char = SUBSTRING(@InputString, @i, 1)
									        
									        IF @Char BETWEEN '0' AND '9' OR @Char = '-'
									        BEGIN
									            IF @IsInPattern = 0
									            BEGIN
									                SET @IsInPattern = 1
									                SET @Result = ''
									            END
									            SET @Result = @Result + @Char
									        END
									        ELSE
									        BEGIN
									            IF @IsInPattern = 1 AND RIGHT(@Result, 1) != '-' AND CHARINDEX('-', @Result) > 0
									            BEGIN
									                BREAK
									            END
									            SET @IsInPattern = 0
									        END
									
									        SET @i = @i + 1
									    END
									
									    -- Remove trailing dash if exists
									    IF RIGHT(@Result, 1) = '-'
									        SET @Result = LEFT(@Result, LEN(@Result) - 1)
									
									    -- Check if the result matches the expected pattern
									    IF @Result NOT LIKE '%[0-9]-%[0-9]%' OR @Result LIKE '%[^0-9-]%'
									        SET @Result = NULL
									
									    RETURN @Result
									END"); } catch { }



                    try { ExecuteMigration(db, @"
INSERT INTO dbo.TCOD_ARZ ([Code], [Title], [ISOCode], [CountryName])
SELECT seed.[Code], seed.[Title], seed.[ISOCode], seed.[CountryName] FROM (VALUES
(965, N'ADB Unit of Account', N'XUA', N'MEMBER COUNTRIES OF THE AFRICAN DEVELOPMENT BANK'),
(971, N'Afghani', N'AFN', N'AFGHANISTAN'),
(8,   N'Lek', N'ALL', N'ALBANIA'),
(12,  N'Algerian Dinar', N'DZD', N'ALGERIA'),
(973, N'Kwanza', N'AOA', N'ANGOLA'),
(32,  N'Argentine Peso', N'ARS', N'ARGENTINA'),
(51,  N'Armenian Dram', N'AMD', N'ARMENIA'),
(533, N'Aruban Florin', N'AWG', N'ARUBA'),
(36,  N'Australian Dollar', N'AUD', N'AUSTRALIA'),
(944, N'Azerbaijan Manat', N'AZN', N'AZERBAIJAN'),
(44,  N'Bahamian Dollar', N'BSD', N'BAHAMAS (THE)'),
(48,  N'Bahraini Dinar', N'BHD', N'BAHRAIN'),
(50,  N'Taka', N'BDT', N'BANGLADESH'),
(52,  N'Barbados Dollar', N'BBD', N'BARBADOS'),
(933, N'Belarusian Ruble', N'BYN', N'BELARUS'),
(84,  N'Belize Dollar', N'BZD', N'BELIZE'),
(60,  N'Bermudian Dollar', N'BMD', N'BERMUDA'),
(64,  N'Ngultrum', N'BTN', N'BHUTAN'),
(68,  N'Boliviano', N'BOB', N'BOLIVIA (PLURINATIONAL STATE OF)'),
(984, N'Mvdol', N'BOV', N'BOLIVIA (PLURINATIONAL STATE OF)'),
(977, N'Convertible Mark', N'BAM', N'BOSNIA AND HERZEGOVINA'),
(72,  N'Pula', N'BWP', N'BOTSWANA'),
(986, N'Brazilian Real', N'BRL', N'BRAZIL'),
(96,  N'Brunei Dollar', N'BND', N'BRUNEI DARUSSALAM'),
(975, N'Bulgarian Lev', N'BGN', N'BULGARIA'),
(108, N'Burundi Franc', N'BIF', N'BURUNDI'),
(132, N'Cabo Verde Escudo', N'CVE', N'CABO VERDE'),
(116, N'Riel', N'KHR', N'CAMBODIA'),
(124, N'Canadian Dollar', N'CAD', N'CANADA'),
(136, N'Cayman Islands Dollar', N'KYD', N'CAYMAN ISLANDS (THE)'),
(950, N'CFA Franc BEAC', N'XAF', N'CAMEROON'),
(952, N'CFA Franc BCEAO', N'XOF', N'BURKINA FASO'),
(953, N'CFP Franc', N'XPF', N'FRENCH POLYNESIA'),
(152, N'Chilean Peso', N'CLP', N'CHILE'),
(990, N'Unidad de Fomento', N'CLF', N'CHILE'),
(156, N'Yuan Renminbi', N'CNY', N'CHINA'),
(170, N'Colombian Peso', N'COP', N'COLOMBIA'),
(970, N'Unidad de Valor Real', N'COU', N'COLOMBIA'),
(174, N'Comorian Franc', N'KMF', N'COMOROS (THE)'),
(976, N'Congolese Franc', N'CDF', N'CONGO (THE DEMOCRATIC REPUBLIC OF THE)'),
(188, N'Costa Rican Colon', N'CRC', N'COSTA RICA'),
(192, N'Cuban Peso', N'CUP', N'CUBA'),
(931, N'Peso Convertible', N'CUC', N'CUBA'),
(203, N'Czech Koruna', N'CZK', N'CZECHIA'),
(208, N'Danish Krone', N'DKK', N'DENMARK'),
(262, N'Djibouti Franc', N'DJF', N'DJIBOUTI'),
(214, N'Dominican Peso', N'DOP', N'DOMINICAN REPUBLIC (THE)'),
(818, N'Egyptian Pound', N'EGP', N'EGYPT'),
(222, N'El Salvador Colon', N'SVC', N'EL SALVADOR'),
(232, N'Nakfa', N'ERN', N'ERITREA'),
(230, N'Ethiopian Birr', N'ETB', N'ETHIOPIA'),
(978, N'Euro', N'EUR', N'EUROPEAN UNION'),
(238, N'Falkland Islands Pound', N'FKP', N'FALKLAND ISLANDS (THE) [MALVINAS]'),
(242, N'Fiji Dollar', N'FJD', N'FIJI'),
(270, N'Dalasi', N'GMD', N'GAMBIA (THE)'),
(981, N'Lari', N'GEL', N'GEORGIA'),
(936, N'Ghana Cedi', N'GHS', N'GHANA'),
(292, N'Gibraltar Pound', N'GIP', N'GIBRALTAR'),
(320, N'Quetzal', N'GTQ', N'GUATEMALA'),
(324, N'Guinean Franc', N'GNF', N'GUINEA'),
(328, N'Guyana Dollar', N'GYD', N'GUYANA'),
(332, N'Gourde', N'HTG', N'HAITI'),
(340, N'Lempira', N'HNL', N'HONDURAS'),
(344, N'Hong Kong Dollar', N'HKD', N'HONG KONG'),
(348, N'Forint', N'HUF', N'HUNGARY'),
(352, N'Iceland Krona', N'ISK', N'ICELAND'),
(356, N'Indian Rupee', N'INR', N'INDIA'),
(360, N'Rupiah', N'IDR', N'INDONESIA'),
(364, N'Iranian Rial', N'IRR', N'IRAN (ISLAMIC REPUBLIC OF)'),
(368, N'Iraqi Dinar', N'IQD', N'IRAQ'),
(376, N'New Israeli Sheqel', N'ILS', N'ISRAEL'),
(388, N'Jamaican Dollar', N'JMD', N'JAMAICA'),
(392, N'Yen', N'JPY', N'JAPAN'),
(400, N'Jordanian Dinar', N'JOD', N'JORDAN'),
(398, N'Tenge', N'KZT', N'KAZAKHSTAN'),
(404, N'Kenyan Shilling', N'KES', N'KENYA'),
(408, N'North Korean Won', N'KPW', N'KOREA (THE DEMOCRATIC PEOPLE’S REPUBLIC OF)'),
(410, N'Won', N'KRW', N'KOREA (THE REPUBLIC OF)'),
(414, N'Kuwaiti Dinar', N'KWD', N'KUWAIT'),
(417, N'Som', N'KGS', N'KYRGYZSTAN'),
(418, N'Lao Kip', N'LAK', N'LAO PEOPLE’S DEMOCRATIC REPUBLIC (THE)'),
(422, N'Lebanese Pound', N'LBP', N'LEBANON'),
(426, N'Loti', N'LSL', N'LESOTHO'),
(430, N'Liberian Dollar', N'LRD', N'LIBERIA'),
(434, N'Libyan Dinar', N'LYD', N'LIBYA'),
(440, N'Lithuanian Litas', N'LTL', N'LITHUANIA'), -- تاریخی (اختیاری)
(446, N'Pataca', N'MOP', N'MACAO'),
(454, N'Malawi Kwacha', N'MWK', N'MALAWI'),
(458, N'Malaysian Ringgit', N'MYR', N'MALAYSIA'),
(462, N'Rufiyaa', N'MVR', N'MALDIVES'),
(478, N'Ouguiya', N'MRO', N'MAURITANIA'), -- تاریخی
(929, N'Ouguiya', N'MRU', N'MAURITANIA'),
(480, N'Mauritius Rupee', N'MUR', N'MAURITIUS'),
(484, N'Mexican Peso', N'MXN', N'MEXICO'),
(979, N'Mexican Unidad de Inversion (UDI)', N'MXV', N'MEXICO'),
(498, N'Moldovan Leu', N'MDL', N'MOLDOVA (THE REPUBLIC OF)'),
(496, N'Tugrik', N'MNT', N'MONGOLIA'),
(504, N'Moroccan Dirham', N'MAD', N'MOROCCO'),
(943, N'Mozambique Metical', N'MZN', N'MOZAMBIQUE'),
(104, N'Kyat', N'MMK', N'MYANMAR'),
(516, N'Namibia Dollar', N'NAD', N'NAMIBIA'),
(524, N'Nepalese Rupee', N'NPR', N'NEPAL'),
(532, N'Netherlands Antillean Guilder', N'ANG', N'CURAÇAO'),
(558, N'Cordoba Oro', N'NIO', N'NICARAGUA'),
(566, N'Naira', N'NGN', N'NIGERIA'),
(578, N'Norwegian Krone', N'NOK', N'NORWAY'),
(512, N'Rial Omani', N'OMR', N'OMAN'),
(586, N'Pakistan Rupee', N'PKR', N'PAKISTAN'),
(590, N'Balboa', N'PAB', N'PANAMA'),
(598, N'Kina', N'PGK', N'PAPUA NEW GUINEA'),
(600, N'Guarani', N'PYG', N'PARAGUAY'),
(604, N'Sol', N'PEN', N'PERU'),
(608, N'Philippine Peso', N'PHP', N'PHILIPPINES (THE)'),
(985, N'Zloty', N'PLN', N'POLAND'),
(634, N'Qatari Rial', N'QAR', N'QATAR'),
(946, N'Romanian Leu', N'RON', N'ROMANIA'),
(643, N'Russian Ruble', N'RUB', N'RUSSIAN FEDERATION (THE)'),
(646, N'Rwanda Franc', N'RWF', N'RWANDA'),
(654, N'Saint Helena Pound', N'SHP', N'SAINT HELENA, ASCENSION AND TRISTAN DA CUNHA'),
(682, N'Saudi Riyal', N'SAR', N'SAUDI ARABIA'),
(941, N'Serbian Dinar', N'RSD', N'SERBIA'),
(690, N'Seychelles Rupee', N'SCR', N'SEYCHELLES'),
(694, N'Leone', N'SLL', N'SIERRA LEONE'),
(925, N'Leone', N'SLE', N'SIERRA LEONE'),
(702, N'Singapore Dollar', N'SGD', N'SINGAPORE'),
(994, N'Sucre', N'XSU', N'SISTEMA UNITARIO DE COMPENSACION REGIONAL'),
(90,  N'Solomon Islands Dollar', N'SBD', N'SOLOMON ISLANDS'),
(706, N'Somali Shilling', N'SOS', N'SOMALIA'),
(710, N'Rand', N'ZAR', N'SOUTH AFRICA'),
(728, N'South Sudanese Pound', N'SSP', N'SOUTH SUDAN'),
(144, N'Sri Lanka Rupee', N'LKR', N'SRI LANKA'),
(938, N'Sudanese Pound', N'SDG', N'SUDAN (THE)'),
(968, N'Surinam Dollar', N'SRD', N'SURINAME'),
(748, N'Lilangeni', N'SZL', N'ESWATINI'),
(752, N'Swedish Krona', N'SEK', N'SWEDEN'),
(756, N'Swiss Franc', N'CHF', N'SWITZERLAND'),
(947, N'WIR Euro', N'CHE', N'SWITZERLAND'),
(948, N'WIR Franc', N'CHW', N'SWITZERLAND'),
(760, N'Syrian Pound', N'SYP', N'SYRIAN ARAB REPUBLIC'),
(901, N'New Taiwan Dollar', N'TWD', N'TAIWAN (PROVINCE OF CHINA)'),
(972, N'Somoni', N'TJS', N'TAJIKISTAN'),
(834, N'Tanzanian Shilling', N'TZS', N'TANZANIA, UNITED REPUBLIC OF'),
(764, N'Baht', N'THB', N'THAILAND'),
(776, N'Pa’anga', N'TOP', N'TONGA'),
(780, N'Trinidad and Tobago Dollar', N'TTD', N'TRINIDAD AND TOBAGO'),
(788, N'Tunisian Dinar', N'TND', N'TUNISIA'),
(949, N'Turkish Lira', N'TRY', N'TÜRKİYE'),
(934, N'Turkmenistan New Manat', N'TMT', N'TURKMENISTAN'),
(800, N'Uganda Shilling', N'UGX', N'UGANDA'),
(980, N'Hryvnia', N'UAH', N'UKRAINE'),
(784, N'UAE Dirham', N'AED', N'UNITED ARAB EMIRATES (THE)'),
(826, N'Pound Sterling', N'GBP', N'UNITED KINGDOM OF GREAT BRITAIN AND N. IRELAND'),
(840, N'US Dollar', N'USD', N'UNITED STATES OF AMERICA (THE)'),
(997, N'US Dollar (Next day)', N'USN', N'UNITED STATES OF AMERICA (THE)'),
(858, N'Peso Uruguayo', N'UYU', N'URUGUAY'),
(940, N'Uruguay Peso en Unidades Indexadas (UI)', N'UYI', N'URUGUAY'),
(927, N'Unidad Previsional', N'UYW', N'URUGUAY'),
(860, N'Uzbekistan Sum', N'UZS', N'UZBEKISTAN'),
(548, N'Vatu', N'VUV', N'VANUATU'),
(928, N'Bolívar Soberano', N'VES', N'VENEZUELA (BOLIVARIAN REPUBLIC OF)'),
(926, N'Bolívar Soberano', N'VED', N'VENEZUELA (BOLIVARIAN REPUBLIC OF)'),
(704, N'Dong', N'VND', N'VIET NAM'),
(886, N'Yemeni Rial', N'YER', N'YEMEN'),
(967, N'Zambian Kwacha', N'ZMW', N'ZAMBIA'),
(932, N'Zimbabwe Dollar', N'ZWL', N'ZIMBABWE'),
-- کدهای ویژه و صندوق‌ها
(955, N'Bond Markets Unit European Composite Unit (EURCO)', N'XBA', N'ZZ01_Bond Markets Unit European_EURCO'),
(956, N'Bond Markets Unit European Monetary Unit (EMU-6)', N'XBB', N'ZZ02_Bond Markets Unit European_EMU-6'),
(957, N'Bond Markets Unit European Unit of Account 9', N'XBC', N'ZZ03_Bond Markets Unit European_EUA-9'),
(958, N'Bond Markets Unit European Unit of Account 17', N'XBD', N'ZZ04_Bond Markets Unit European_EUA-17'),
(959, N'Gold', N'XAU', N'ZZ08_Gold'),
(961, N'Silver', N'XAG', N'ZZ11_Silver'),
(962, N'Platinum', N'XPT', N'ZZ10_Platinum'),
(964, N'Palladium', N'XPD', N'ZZ09_Palladium'),
(960, N'SDR (Special Drawing Right)', N'XDR', N'INTERNATIONAL MONETARY FUND (IMF)'),
(963, N'Codes specifically reserved for testing purposes', N'XTS', N'ZZ06_Testing_Code'),
(999, N'Codes for transactions with no currency involved', N'XXX', N'ZZ07_No_Currency'),
(951, N'East Caribbean Dollar', N'XCD', N'ANGUILLA')
) AS seed ([Code], [Title], [ISOCode], [CountryName])
WHERE NOT EXISTS (SELECT 1 FROM dbo.TCOD_ARZ AS target WHERE target.[Code]=seed.[Code]);
"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.TCOD_ARZ ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.HEAD_LST ADD ARZKIND2 bigint"); } catch { } //نوع ارز به صورت آیدی یکتا ID
                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.HEAD_LST ADD ARZCODING nvarchar(100) "); } catch { }  //کدینگ ارز String

                    try { ExecuteMigration(db, $@"CREATE OR ALTER PROCEDURE GET_NAME_HES
									    @code NVARCHAR(255)
									AS
									BEGIN
									    SET NOCOUNT ON;
									
									    DECLARE @name NVARCHAR(100);
									
									    DECLARE @parts INT = (LEN(@code) - LEN(REPLACE(@code, '-', ''))) + 1;
									
									    SELECT
									        @name = 
									        CASE 
									            WHEN @parts = 1 THEN
									                (SELECT NAME FROM dbo.TOTA_HES WHERE CAST(NUMBER AS NVARCHAR) = @code)
									            WHEN @parts = 2 THEN
									                (SELECT NAME FROM dbo.DETA_HES WHERE REPLACE(CAST(N_KOL AS NVARCHAR) + '-' + CAST(NUMBER AS NVARCHAR), ' ', '') = @code)
									            WHEN @parts = 3 THEN
									                (SELECT NAME FROM dbo.TDETA_HES WHERE REPLACE(CAST(N_KOL AS NVARCHAR) + '-' + CAST(NUMBER AS NVARCHAR) + '-' + CAST(TNUMBER AS NVARCHAR), ' ', '') = @code)
									            WHEN @parts = 4 THEN
									                (SELECT NAME FROM dbo.TDETA_HES2 WHERE REPLACE(CAST(N_KOL AS NVARCHAR) + '-' + CAST(NUMBER AS NVARCHAR) + '-' + CAST(TNUMBER AS NVARCHAR) + '-' + CAST(TNUMBER2 AS NVARCHAR), ' ', '') = @code)
									            WHEN @parts = 5 THEN
									                (SELECT NAME FROM dbo.TDETA_HES3 WHERE REPLACE(CAST(N_KOL AS NVARCHAR) + '-' + CAST(NUMBER AS NVARCHAR) + '-' + CAST(TNUMBER AS NVARCHAR) + '-' + CAST(TNUMBER2 AS NVARCHAR) + '-' + CAST(TNUMBER3 AS NVARCHAR), ' ', '') = @code)
									            WHEN @parts = 6 THEN
									                (SELECT NAME FROM dbo.TDETA_HES4 WHERE REPLACE(CAST(N_KOL AS NVARCHAR) + '-' + CAST(NUMBER AS NVARCHAR) + '-' + CAST(TNUMBER AS NVARCHAR) + '-' + CAST(TNUMBER2 AS NVARCHAR) + '-' + CAST(TNUMBER3 AS NVARCHAR) + '-' + CAST(TNUMBER4 AS NVARCHAR), ' ', '') = @code)
									            ELSE
									                'Account code format not recognized'
									        END;
									
									    IF @name IS NULL
									        SET @name = 'Account Not Found';
									
									    SELECT @name AS AccountName;
									END "); } catch { }

                    //لاگ حذف کردن
                    try { ExecuteMigration(db, $@"
IF OBJECT_ID(N'dbo.USER_AUDIT_LOG',N'U') IS NULL
BEGIN
CREATE TABLE [dbo].[USER_AUDIT_LOG](
										[ID] [BIGINT] IDENTITY(1,1) NOT NULL,
										[UserName] [NVARCHAR](100) NOT NULL,
										[WindowsUserName] [NVARCHAR](100) NULL,
										[ActionType] [NVARCHAR](50) NOT NULL,
										[TableName] [NVARCHAR](100) NOT NULL,
										[RecordID] [NVARCHAR](100) NULL,
										[OldValue] [NVARCHAR](MAX) NULL,
										[NewValue] [NVARCHAR](MAX) NULL,
										[IPAddress] [NVARCHAR](50) NULL,
										[MachineName] [NVARCHAR](100) NULL,
										[ApplicationVersion] [NVARCHAR](50) NULL,
										[WindowsVersion] [NVARCHAR](100) NULL,
										[ActionDateTime] [DATETIME2](7) NOT NULL,
										[AdditionalInfo] [NVARCHAR](MAX) NULL,
										[SessionID] [UNIQUEIDENTIFIER] NULL,
										[ProcessID] [INT] NULL,
										[ThreadID] [INT] NULL,
										[StackTrace] [NVARCHAR](MAX) NULL,
										[IsSuccess] [BIT] NOT NULL,
										[ErrorMessage] [NVARCHAR](MAX) NULL,
									PRIMARY KEY CLUSTERED 
									(
										[ID] ASC
									)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON [PRIMARY]
									) ON [PRIMARY] TEXTIMAGE_ON [PRIMARY]
END;
"); } catch { }

                    try { ExecuteMigration(db, $@"
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.USER_AUDIT_LOG') AND name=N'IsSuccess' AND default_object_id<>0)
ALTER TABLE [dbo].[USER_AUDIT_LOG] ADD  DEFAULT ((1)) FOR [IsSuccess]
"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE [dbo].[PAY_GETD] ALTER COLUMN [NAME_TAH] NVARCHAR(200) NULL"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.MESAGEP ADD IsNotifyCalled BIT NULL DEFAULT (0)"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.EVENTS ADD [FXTYPE] [NVARCHAR] (10) NULL"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.SAZMAN ADD SMSTYPE NVARCHAR(255) NULL DEFAULT 'TSMS' "); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.SMS_FORMATS ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.BLOCK_CUSTOMER ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE [dbo].[SALA_DTL] ADD [DEFAULT_NAHVA] [bigint] NULL"); } catch { }

                    //حل مشکل آدرس توی سطح های بالاتر تفضیلی
                    try
                    {
                        ExecuteMigration(db, 
                        $@"
						CREATE OR ALTER VIEW [dbo].[CUST_HESAB_DTL_EXTENDED]
						AS
						SELECT
						    dbo.TDETA_HES.TNUMBER,
						    dbo.TDETA_HES.NAME,
						    dbo.TDETA_HES.NUMBER,
						    dbo.TDETA_HES.N_KOL,
						    dbo.DETA_HES.NAME AS NMOIN,
						    dbo.TOTA_HES.NAME AS NKOL,
						    -- Corrected ADDRESS selection for Tafsili 1 and Tafsili 2
						    COALESCE(dbo.TDETA_HES2.ADDRESS, dbo.TDETA_HES.ADDRESS) AS ADDRESS,
						    RTRIM(CAST(dbo.TDETA_HES2.N_KOL AS nvarchar)) 
						    + '-' + RTRIM(CAST(dbo.TDETA_HES2.NUMBER AS nvarchar)) + '-' + RTRIM(CAST(dbo.TDETA_HES2.TNUMBER AS nvarchar)) 
						    + '-' + RTRIM(CAST(dbo.TDETA_HES2.TNUMBER2 AS nvarchar)) AS tnumber2, -- Hierarchical key for TDETA_HES2
						    dbo.TDETA_HES2.NAME AS TNAME,
						    dbo.TDETA_HES2.CODE_E
						FROM dbo.TOTA_HES
						INNER JOIN dbo.DETA_HES
						    INNER JOIN dbo.TDETA_HES
						        ON dbo.DETA_HES.NUMBER = dbo.TDETA_HES.NUMBER AND dbo.DETA_HES.N_KOL = dbo.TDETA_HES.N_KOL
						    ON dbo.TOTA_HES.NUMBER = dbo.DETA_HES.N_KOL
						LEFT OUTER JOIN dbo.TDETA_HES2
						    ON dbo.TDETA_HES.N_KOL = dbo.TDETA_HES2.N_KOL
						    AND dbo.TDETA_HES.NUMBER = dbo.TDETA_HES2.NUMBER
						    AND dbo.TDETA_HES.TNUMBER = dbo.TDETA_HES2.TNUMBER
						
						UNION
						
						SELECT
						    TOP 100 PERCENT dbo.TDETA_HES.TNUMBER,
						    dbo.TDETA_HES.NAME,
						    dbo.TDETA_HES.NUMBER,
						    dbo.TDETA_HES.N_KOL,
						    dbo.DETA_HES.NAME AS NMOIN,
						    dbo.TOTA_HES.NAME AS NKOL,
						    -- ADDRESS selection for Tafsili 3 (was already correct)
						    dbo.TDETA_HES3.ADDRESS,
						    RTRIM(CAST(dbo.TDETA_HES3.N_KOL AS nvarchar)) 
						    + '-' + RTRIM(CAST(dbo.TDETA_HES3.NUMBER AS nvarchar)) + '-' + RTRIM(CAST(dbo.TDETA_HES3.TNUMBER AS nvarchar)) 
						    + '-' + RTRIM(CAST(dbo.TDETA_HES3.TNUMBER2 AS nvarchar)) + '-' + RTRIM(CAST(dbo.TDETA_HES3.TNUMBER3 AS nvarchar)) AS TNUMBER2, -- Hierarchical key for TDETA_HES3
						    dbo.TDETA_HES3.NAME AS TNAME,
						    dbo.TDETA_HES3.CODE_E
						FROM dbo.DETA_HES
						INNER JOIN dbo.TOTA_HES
						    ON dbo.DETA_HES.N_KOL = dbo.TOTA_HES.NUMBER
						INNER JOIN dbo.TDETA_HES
						    ON dbo.DETA_HES.N_KOL = dbo.TDETA_HES.N_KOL AND dbo.DETA_HES.NUMBER = dbo.TDETA_HES.NUMBER
						INNER JOIN dbo.TDETA_HES2
						    ON dbo.TDETA_HES.N_KOL = dbo.TDETA_HES2.N_KOL
						    AND dbo.TDETA_HES.NUMBER = dbo.TDETA_HES2.NUMBER
						    AND dbo.TDETA_HES.TNUMBER = dbo.TDETA_HES2.TNUMBER
						INNER JOIN dbo.TDETA_HES3
						    ON dbo.TDETA_HES2.N_KOL = dbo.TDETA_HES3.N_KOL
						    AND dbo.TDETA_HES2.NUMBER = dbo.TDETA_HES3.NUMBER
						    AND dbo.TDETA_HES2.TNUMBER = dbo.TDETA_HES3.TNUMBER
						    AND dbo.TDETA_HES2.TNUMBER2 = dbo.TDETA_HES3.TNUMBER2
						ORDER BY dbo.TDETA_HES.NAME -- This ORDER BY applies to this part before UNION if TOP is used
						
						UNION
						
						SELECT
						    TOP 100 PERCENT dbo.TDETA_HES.TNUMBER,
						    dbo.TDETA_HES.NAME,
						    dbo.TDETA_HES.NUMBER,
						    dbo.TDETA_HES.N_KOL,
						    dbo.DETA_HES.NAME AS NMOIN,
						    dbo.TOTA_HES.NAME AS NKOL,
						    -- Corrected ADDRESS selection for Tafsili 4
						    dbo.TDETA_HES4.ADDRESS,
						    RTRIM(CAST(dbo.TDETA_HES4.N_KOL AS nvarchar)) 
						    + '-' + RTRIM(CAST(dbo.TDETA_HES4.NUMBER AS nvarchar)) + '-' + RTRIM(CAST(dbo.TDETA_HES4.TNUMBER AS nvarchar)) 
						    + '-' + RTRIM(CAST(dbo.TDETA_HES4.TNUMBER2 AS nvarchar)) + '-' + RTRIM(CAST(dbo.TDETA_HES4.TNUMBER3 AS nvarchar)) 
						    + '-' + RTRIM(CAST(dbo.TDETA_HES4.TNUMBER4 AS nvarchar)) AS TNUMBER2, -- Hierarchical key for TDETA_HES4
						    dbo.TDETA_HES4.NAME AS TNAME,
						    dbo.TDETA_HES4.CODE_E
						FROM dbo.DETA_HES
						INNER JOIN dbo.TOTA_HES
						    ON dbo.DETA_HES.N_KOL = dbo.TOTA_HES.NUMBER
						INNER JOIN dbo.TDETA_HES
						    ON dbo.DETA_HES.N_KOL = dbo.TDETA_HES.N_KOL AND dbo.DETA_HES.NUMBER = dbo.TDETA_HES.NUMBER
						INNER JOIN dbo.TDETA_HES2
						    ON dbo.TDETA_HES.N_KOL = dbo.TDETA_HES2.N_KOL
						    AND dbo.TDETA_HES.NUMBER = dbo.TDETA_HES2.NUMBER
						    AND dbo.TDETA_HES.TNUMBER = dbo.TDETA_HES2.TNUMBER
						INNER JOIN dbo.TDETA_HES3
						    ON dbo.TDETA_HES2.N_KOL = dbo.TDETA_HES3.N_KOL
						    AND dbo.TDETA_HES2.NUMBER = dbo.TDETA_HES3.NUMBER
						    AND dbo.TDETA_HES2.TNUMBER = dbo.TDETA_HES3.TNUMBER
						    AND dbo.TDETA_HES2.TNUMBER2 = dbo.TDETA_HES3.TNUMBER2
						INNER JOIN dbo.TDETA_HES4
						    ON dbo.TDETA_HES3.N_KOL = dbo.TDETA_HES4.N_KOL
						    AND dbo.TDETA_HES3.NUMBER = dbo.TDETA_HES4.NUMBER
						    AND dbo.TDETA_HES3.TNUMBER = dbo.TDETA_HES4.TNUMBER
						    AND dbo.TDETA_HES3.TNUMBER2 = dbo.TDETA_HES4.TNUMBER2
						    AND dbo.TDETA_HES3.TNUMBER3 = dbo.TDETA_HES4.TNUMBER3
						ORDER BY dbo.TDETA_HES.NAME -- This ORDER BY applies to the entire UNION result set ");
                    }
                    catch { }


                    try { ExecuteMigration(db, $@"
IF OBJECT_ID(N'dbo.CustomerComplaints',N'U') IS NULL
BEGIN
CREATE TABLE [dbo].[CustomerComplaints](
								    [ComplaintID] [int] IDENTITY(1,1) NOT NULL PRIMARY KEY,
								    [CustomerFirstName] [nvarchar](100) NOT NULL,
								    [CustomerLastName] [nvarchar](100) NOT NULL,
								    [CustomerMobile] [nvarchar](20) NOT NULL,
								    [CustomerEmail] [nvarchar](100) NULL,
								    [CustomerAddress] [nvarchar](500) NULL,
								    [ProductTypeComplaint] [nvarchar](100) NULL,
								    [PizzaType] [nvarchar](100) NULL,
								    [ProductWeight] [nvarchar](50) NULL,
								    [ProductionDate] [date] NULL,
								    [ExpiryDate] [date] NULL,
								    [ProductCode] [nvarchar](50) NULL,
								    [OtherDairyProductName] [nvarchar](100) NULL,
								    [PurchaseLocation] [nvarchar](200) NULL,
								    [PurchaseDate] [date] NULL,
								    [BatchNumber] [nvarchar](100) NULL,
								    [ComplaintRegisteredDate] [date] NULL,
								    [IsComplaintType_TasteSmell] [bit] NOT NULL DEFAULT 0,
								    [IsComplaintType_Packaging] [bit] NOT NULL DEFAULT 0,
								    [IsComplaintType_WrongExpiryDate] [bit] NOT NULL DEFAULT 0,
								    [IsComplaintType_NonConformity] [bit] NOT NULL DEFAULT 0,
								    [IsComplaintType_ForeignObject] [bit] NOT NULL DEFAULT 0,
								    [IsComplaintType_AbnormalTexture] [bit] NOT NULL DEFAULT 0,
								    [IsComplaintType_Mold] [bit] NOT NULL DEFAULT 0,
								    [IsComplaintType_Other] [bit] NOT NULL DEFAULT 0,
								    [ComplaintType_OtherDescription] [nvarchar](500) NULL,
								    [ComplaintDescription] [nvarchar](max) NOT NULL,
								    [CustomerActionTaken] [bit] NOT NULL DEFAULT 0,
								    [CustomerActionDescription] [nvarchar](max) NULL,
								    [RequestedResolution_Refund] [bit] NOT NULL DEFAULT 0,
								    [RequestedResolution_Replacement] [bit] NOT NULL DEFAULT 0,
								    [RequestedResolution_FurtherInvestigation] [bit] NOT NULL DEFAULT 0,
								    [RequestedResolution_Explanation] [nvarchar](max) NULL,
								    [InformationConfirmed] [bit] NOT NULL DEFAULT 0,
								    [SubmissionTimestamp] [datetime2](7) NOT NULL DEFAULT GETDATE(),
								    [ComplaintStatus] [nvarchar](50) NOT NULL DEFAULT N'جدید' -- e.g., جدید، در حال بررسی، بررسی شده، بسته شده
								   ) ON [PRIMARY] TEXTIMAGE_ON [PRIMARY];
END;
"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.HEAD_LST ALTER COLUMN SHARAYET NVARCHAR(MAX)"); } catch { }

                    //New 3
                    {
                        string script = @"
IF OBJECT_ID(N'dbo.RewardRules',N'U') IS NULL
BEGIN
CREATE TABLE [dbo].[RewardRules](
                                        [RuleID] [int] IDENTITY(1,1) NOT NULL,
                                        [ProductID_Target] [nvarchar](15) NOT NULL,
                                        [Quantity_Threshold] [int] NOT NULL,
                                        [Reward_Type] [nvarchar](50) NOT NULL,
                                        [Reward_ProductID] [nvarchar](15) NOT NULL,
                                        [Reward_Quantity] [int] NULL,
                                        [Reward_Discount_Percentage] [decimal](5, 2) NULL,
                                        [IsActive] [bit] NOT NULL,
                                        [StartDate] [bigint] NULL,
                                        [EndDate] [bigint] NULL,
                                        [Description] [nvarchar](200) NULL,
                                        [CRT] [datetime] NULL,
                                        [UID] [int] NULL,
                                       CONSTRAINT [PK__RewardRu__110458C21C0D3C6E] PRIMARY KEY CLUSTERED
                                      (
                                        [RuleID] ASC
                                      )WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
                                      ) ON [PRIMARY]
END;
                                      GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id=OBJECT_ID(N'dbo.RewardRules') AND name=N'FK_RewardRules_ProductID_Target')
ALTER TABLE [dbo].[RewardRules]  WITH CHECK ADD  CONSTRAINT [FK_RewardRules_ProductID_Target] FOREIGN KEY([ProductID_Target])
                                      REFERENCES [dbo].[STUF_DEF] ([CODE])
                                      GO

                                      ALTER TABLE [dbo].[RewardRules] CHECK CONSTRAINT [FK_RewardRules_ProductID_Target]
                                      GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id=OBJECT_ID(N'dbo.RewardRules') AND name=N'FK_RewardRules_Reward_ProductID')
ALTER TABLE [dbo].[RewardRules]  WITH CHECK ADD  CONSTRAINT [FK_RewardRules_Reward_ProductID] FOREIGN KEY([Reward_ProductID])
                                      REFERENCES [dbo].[STUF_DEF] ([CODE])
                                      GO

                                      ALTER TABLE [dbo].[RewardRules] CHECK CONSTRAINT [FK_RewardRules_Reward_ProductID]
                                      GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.RewardRules') AND name=N'Reward_Type' AND default_object_id<>0)
ALTER TABLE [dbo].[RewardRules] ADD  CONSTRAINT [DF_RewardRules_Reward_Type]  DEFAULT (N'محصول') FOR [Reward_Type]
                                      GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.RewardRules') AND name=N'IsActive' AND default_object_id<>0)
ALTER TABLE [dbo].[RewardRules] ADD  CONSTRAINT [DF__RewardRul__IsAct__1DF584E0]  DEFAULT ((1)) FOR [IsActive]
                                      GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.RewardRules') AND name=N'CRT' AND default_object_id<>0)
ALTER TABLE [dbo].[RewardRules] ADD  CONSTRAINT [DF__RewardRules__CRT__1EE9A919]  DEFAULT (getdate()) FOR [CRT]
                                      GO";

                        var commands = System.Text.RegularExpressions.Regex.Split(script, @"^[ \t]*GO[ \t]*;?[ \t]*\r?$", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        foreach (var cmdText in commands)
                        {
                            if (!string.IsNullOrWhiteSpace(cmdText))
                            {
                                try { ExecuteMigration(db, cmdText); } catch { }
                            }
                        }
                    }

                    //New 1
                    {
                        string script = @"
IF OBJECT_ID(N'dbo.InvoiceRewards',N'U') IS NULL
BEGIN
CREATE TABLE [dbo].[InvoiceRewards](
											[InvoiceRewardID] [bigint] IDENTITY(1,1) NOT NULL,
											[InvoiceNumber] [float] NOT NULL,
											[InvoiceTag] [float] NOT NULL,
											[CustomerID] [nvarchar](40) NULL,
											[RewardRuleID] [int] NOT NULL,
											[ProductCode_Earned] [nvarchar](15) NOT NULL,
											[Quantity_Earned] [int] NOT NULL,
											[Reward_Given_Type] [nvarchar](50) NOT NULL,
											[Reward_Given_ProductCode] [nvarchar](15) NULL,
											[Reward_Given_Quantity] [int] NULL,
											[Reward_Given_Discount_Amount] [float] NULL,
											[RewardDate] [bigint] NULL,
											[RecordedBy_UserID] [int] NULL,
											[CRT] [datetime] NULL,
											[UID] [int] NULL,
										 CONSTRAINT [PK__InvoiceR__80A1268F23AE5E36] PRIMARY KEY CLUSTERED 
										(
											[InvoiceRewardID] ASC
										)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
										) ON [PRIMARY]
END;
										GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id=OBJECT_ID(N'dbo.InvoiceRewards') AND name=N'FK_InvoiceRewards_HEAD_LST')
ALTER TABLE [dbo].[InvoiceRewards]  WITH CHECK ADD  CONSTRAINT [FK_InvoiceRewards_HEAD_LST] FOREIGN KEY([InvoiceNumber], [InvoiceTag])
										REFERENCES [dbo].[HEAD_LST] ([NUMBER], [TAG])
										GO
										
										ALTER TABLE [dbo].[InvoiceRewards] CHECK CONSTRAINT [FK_InvoiceRewards_HEAD_LST]
										GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id=OBJECT_ID(N'dbo.InvoiceRewards') AND name=N'FK_InvoiceRewards_RewardRule')
ALTER TABLE [dbo].[InvoiceRewards]  WITH CHECK ADD  CONSTRAINT [FK_InvoiceRewards_RewardRule] FOREIGN KEY([RewardRuleID])
										REFERENCES [dbo].[RewardRules] ([RuleID])
										GO
										
										ALTER TABLE [dbo].[InvoiceRewards] CHECK CONSTRAINT [FK_InvoiceRewards_RewardRule]
										GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.InvoiceRewards') AND name=N'CRT' AND default_object_id<>0)
ALTER TABLE [dbo].[InvoiceRewards] ADD  CONSTRAINT [DF__InvoiceRewa__CRT__268ACAE1]  DEFAULT (getdate()) FOR [CRT]
";

                        var commands = System.Text.RegularExpressions.Regex.Split(script, @"^[ \t]*GO[ \t]*;?[ \t]*\r?$", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        foreach (var cmdText in commands)
                        {
                            if (!string.IsNullOrWhiteSpace(cmdText))
                            {
                                try { ExecuteMigration(db, cmdText); } catch { }
                            }
                        }
                    }

                    //New 2
                    {
                        string script = @"
IF OBJECT_ID(N'dbo.PRICE_ELAMIETF_EXCEPTION',N'U') IS NULL
BEGIN
CREATE TABLE [dbo].[PRICE_ELAMIETF_EXCEPTION](
									[EXCEPTION_ID] [int] IDENTITY(1,1) NOT NULL,
									[PETID] [int] NOT NULL,
									[CODE] [nvarchar](15) NOT NULL,
									[EXCEPTION_TF1] [real] NOT NULL,
									[EXCEPTION_TF2] [real] NOT NULL,
									[TR_DATE] [datetime] NOT NULL,
									[USERNAME] [nvarchar](50) NOT NULL,
									[CRT] [datetime] NULL,
									[UID] [int] NULL,
								 CONSTRAINT [PK_PRICE_ELAMIETF_EXCEPTION] PRIMARY KEY CLUSTERED 
								(
									[EXCEPTION_ID] ASC
								)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY],
								 CONSTRAINT [UK_PRICE_ELAMIETF_EXCEPTION_RuleItem] UNIQUE NONCLUSTERED 
								(
									[PETID] ASC,
									[CODE] ASC
								)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
								) ON [PRIMARY]
END;
								GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id=OBJECT_ID(N'dbo.PRICE_ELAMIETF_EXCEPTION') AND name=N'FK_PRICE_ELAMIETF_EXCEPTION_DTL')
ALTER TABLE [dbo].[PRICE_ELAMIETF_EXCEPTION]  WITH CHECK ADD  CONSTRAINT [FK_PRICE_ELAMIETF_EXCEPTION_DTL] FOREIGN KEY([PETID])
								REFERENCES [dbo].[PRICE_ELAMIETF_DTL] ([PETID])
								ON UPDATE CASCADE
								GO
								
								ALTER TABLE [dbo].[PRICE_ELAMIETF_EXCEPTION] CHECK CONSTRAINT [FK_PRICE_ELAMIETF_EXCEPTION_DTL]
								GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id=OBJECT_ID(N'dbo.PRICE_ELAMIETF_EXCEPTION') AND name=N'FK_PRICE_ELAMIETF_EXCEPTION_STUF')
ALTER TABLE [dbo].[PRICE_ELAMIETF_EXCEPTION]  WITH CHECK ADD  CONSTRAINT [FK_PRICE_ELAMIETF_EXCEPTION_STUF] FOREIGN KEY([CODE])
								REFERENCES [dbo].[STUF_DEF] ([CODE])
								ON UPDATE CASCADE
								GO
								
								ALTER TABLE [dbo].[PRICE_ELAMIETF_EXCEPTION] CHECK CONSTRAINT [FK_PRICE_ELAMIETF_EXCEPTION_STUF]
								GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.PRICE_ELAMIETF_EXCEPTION') AND name=N'EXCEPTION_TF1' AND default_object_id<>0)
ALTER TABLE [dbo].[PRICE_ELAMIETF_EXCEPTION] ADD  CONSTRAINT [DF_PRICE_ELAMIETF_EXCEPTION_TF1]  DEFAULT ((0)) FOR [EXCEPTION_TF1]
								GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.PRICE_ELAMIETF_EXCEPTION') AND name=N'EXCEPTION_TF2' AND default_object_id<>0)
ALTER TABLE [dbo].[PRICE_ELAMIETF_EXCEPTION] ADD  CONSTRAINT [DF_PRICE_ELAMIETF_EXCEPTION_TF2]  DEFAULT ((0)) FOR [EXCEPTION_TF2]
								GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.PRICE_ELAMIETF_EXCEPTION') AND name=N'TR_DATE' AND default_object_id<>0)
ALTER TABLE [dbo].[PRICE_ELAMIETF_EXCEPTION] ADD  CONSTRAINT [DF_PRICE_ELAMIETF_EXCEPTION_TR_DATE]  DEFAULT (getdate()) FOR [TR_DATE]
								GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.PRICE_ELAMIETF_EXCEPTION') AND name=N'CRT' AND default_object_id<>0)
ALTER TABLE [dbo].[PRICE_ELAMIETF_EXCEPTION] ADD  CONSTRAINT [DF_PRICE_ELAMIETF_EXCEPTION_CRT]  DEFAULT (getdate()) FOR [CRT]
";

                        var commands = System.Text.RegularExpressions.Regex.Split(script, @"^[ \t]*GO[ \t]*;?[ \t]*\r?$", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        foreach (var cmdText in commands)
                        {
                            if (!string.IsNullOrWhiteSpace(cmdText))
                            {
                                try { ExecuteMigration(db, cmdText); } catch { }
                            }
                        }
                    }

                    //توابع قیمت گذاری از طریق استور پروسیجر

                    // CREATE OR ALTER below preserves the existing procedure if compilation fails.
                    try { ExecuteMigration(db, InvoicePricingAndDiscountDefinition); } catch { }

                    //فاکتورهای فروش صادراتی که بدون علامت SADER ذخیره شده بودند
                    try { db.Execute(ExportInvoiceSaderRepairSql); } catch { }

                    #region SP_JAYZEH
                    try
                    {
                        try { ExecuteMigration(db, @"IF OBJECT_ID('dbo.sp_ManageInvoiceRewards', 'P') IS NOT NULL PRINT N'Preserving sp_ManageInvoiceRewards for CREATE OR ALTER';"); } catch { }
                        ExecuteMigration(db, @"CREATE OR ALTER PROCEDURE [dbo].[sp_ManageInvoiceRewards]
								    @InvoiceNumber bigint,
								    @InvoiceTag bigint,
								    @IsRewardSystemActive BIT,
								    @PerformingUserID INT
								  AS
								  BEGIN
								      SET NOCOUNT ON;
								      SET XACT_ABORT ON;
								      
								      DECLARE @CustomerID NVARCHAR(40);
								      DECLARE @InvoiceTotalAmount FLOAT;
								      DECLARE @InvoiceDate BIGINT;
								      DECLARE @CurrentProductCode NVARCHAR(15);
								      DECLARE @TotalProductQuantityInInvoice FLOAT;
								      DECLARE @RewardRuleID INT;
								      DECLARE @RewardType NVARCHAR(50);
								      DECLARE @RewardProductID NVARCHAR(15);
								      DECLARE @RewardQuantity INT;
								      DECLARE @QuantityThreshold INT;
								      DECLARE @RewardDiscountPercentage DECIMAL(5,2);
								      DECLARE @AppliedDiscountAmount FLOAT;
								      DECLARE @NewInvoiceDetailID BIGINT;
								      DECLARE @AnbarIDForReward FLOAT;
								      DECLARE @InvoiceUserName NVARCHAR(40);
								      DECLARE @SourceProductLineID BIGINT;
								      DECLARE @CalculatedRewardQuantity INT; -- مقدار جایزه محاسبه شده
								      
								      BEGIN TRANSACTION;
								      BEGIN TRY
								          -- دریافت اطلاعات فاکتور
								          SELECT
								              @CustomerID = H.CUST_NO,
								              @InvoiceTotalAmount = H.MAS,
								              @InvoiceUserName = H.USER_NAME,
								              @InvoiceDate = H.DATE_N
								          FROM dbo.HEAD_LST AS H
								          WHERE H.NUMBER = @InvoiceNumber AND H.TAG = @InvoiceTag;
								  
								          IF @CustomerID IS NULL
								          BEGIN
								              RAISERROR('فاکتور با شماره و تگ مشخص شده یافت نشد.', 16, 1);
								              RETURN;
								          END;
								  
								          -- حذف جوایز قبلی
								          DECLARE previous_rewards_cursor CURSOR LOCAL FAST_FORWARD FOR
								          SELECT IL.CODE, IL.MEGH, IL.ANBAR
								          FROM dbo.INVO_LST AS IL
								          WHERE IL.NUMBER = @InvoiceNumber
								              AND IL.TAG = @InvoiceTag
								              AND ISNULL(IL.JAY, 0) > 0;
								  
								          OPEN previous_rewards_cursor;
								          FETCH NEXT FROM previous_rewards_cursor INTO @RewardProductID, @RewardQuantity, @AnbarIDForReward;
								          WHILE @@FETCH_STATUS = 0
								          BEGIN
								              IF @RewardProductID IS NOT NULL AND @RewardQuantity IS NOT NULL AND @AnbarIDForReward IS NOT NULL
								              BEGIN
								                  UPDATE dbo.STUF_STK
								                  SET MOGODI_A = MOGODI_A + @RewardQuantity
								                  WHERE CODE = @RewardProductID AND ANBAR = @AnbarIDForReward;
								              END
								              FETCH NEXT FROM previous_rewards_cursor INTO @RewardProductID, @RewardQuantity, @AnbarIDForReward;
								          END;
								          CLOSE previous_rewards_cursor;
								          DEALLOCATE previous_rewards_cursor;
								  
								          -- حذف سطرهای جایزه قبلی
								          DELETE FROM dbo.INVO_LST
								          WHERE NUMBER = @InvoiceNumber
								              AND TAG = @InvoiceTag
								              AND ISNULL(JAY, 0) > 0;
								  
								          DELETE FROM dbo.InvoiceRewards
								          WHERE InvoiceNumber = @InvoiceNumber AND InvoiceTag = @InvoiceTag;
								  
								          -- اعمال جوایز جدید
								          IF @IsRewardSystemActive = 1
								          BEGIN
								              DECLARE product_cursor CURSOR LOCAL FAST_FORWARD FOR
								              SELECT IL.CODE, IL.ANBAR
								              FROM dbo.INVO_LST AS IL
								              WHERE IL.NUMBER = @InvoiceNumber
								                  AND IL.TAG = @InvoiceTag
								                  AND ISNULL(IL.JAY, 0) = 0
								              GROUP BY IL.CODE, IL.ANBAR;
								  
								              OPEN product_cursor;
								              FETCH NEXT FROM product_cursor INTO @CurrentProductCode, @AnbarIDForReward;
								  
								              WHILE @@FETCH_STATUS = 0
								              BEGIN
								                  -- محاسبه مجموع مقدار کالا در فاکتور
								                  SELECT @TotalProductQuantityInInvoice = ISNULL(SUM(IL.MEGHk), 0)
								                  FROM dbo.INVO_LST AS IL
								                  WHERE IL.NUMBER = @InvoiceNumber
								                      AND IL.TAG = @InvoiceTag
								                      AND IL.CODE = @CurrentProductCode
								                      AND IL.ANBAR = @AnbarIDForReward
								                      AND ISNULL(IL.JAY, 0) = 0;
								  
								                  -- دریافت شناسه اولین ردیف کالای اصلی
								                  SELECT TOP 1 @SourceProductLineID = IL.id
								                  FROM dbo.INVO_LST AS IL
								                  WHERE IL.NUMBER = @InvoiceNumber
								                      AND IL.TAG = @InvoiceTag
								                      AND IL.CODE = @CurrentProductCode
								                      AND IL.ANBAR = @AnbarIDForReward
								                      AND ISNULL(IL.JAY, 0) = 0
								                  ORDER BY IL.id ASC;
								  
								                  -- پردازش تمام قوانین جایزه قابل اعمال
								                  DECLARE reward_rules_cursor CURSOR LOCAL FAST_FORWARD FOR
								                  SELECT 
								                      RR.RuleID, 
								                      RR.Reward_Type, 
								                      RR.Reward_ProductID, 
								                      RR.Reward_Quantity, 
								                      RR.Quantity_Threshold,
								                      RR.Reward_Discount_Percentage
								                  FROM dbo.RewardRules AS RR
								                  WHERE RR.ProductID_Target = @CurrentProductCode
								                      AND RR.IsActive = 1
								                      AND (RR.StartDate IS NULL OR RR.StartDate <= @InvoiceDate)
								                      AND (RR.EndDate IS NULL OR RR.EndDate >= @InvoiceDate)
								                      AND @TotalProductQuantityInInvoice >= RR.Quantity_Threshold
								                  ORDER BY RR.Quantity_Threshold DESC;
								  
								                  OPEN reward_rules_cursor;
								                  FETCH NEXT FROM reward_rules_cursor INTO 
								                      @RewardRuleID, @RewardType, @RewardProductID, 
								                      @RewardQuantity, @QuantityThreshold, @RewardDiscountPercentage;
								  
								                  WHILE @@FETCH_STATUS = 0 AND @SourceProductLineID IS NOT NULL
								                  BEGIN
								                      -- محاسبه مقدار جایزه بر اساس تعداد دفعات برآورده شدن threshold
								                      SET @CalculatedRewardQuantity = 
								                          (CAST(@TotalProductQuantityInInvoice AS INT) / @QuantityThreshold) * @RewardQuantity;
								  
								                      IF @RewardType = 'Product' AND @RewardProductID IS NOT NULL AND @CalculatedRewardQuantity > 0
								                      BEGIN
								                          -- Ensure the product exists in the warehouse (STUF_FSK) to prevent FK violation
								                          IF NOT EXISTS (SELECT 1 FROM dbo.STUF_FSK WHERE CODE = @RewardProductID AND ANBAR = @AnbarIDForReward)
								                          BEGIN
								                               INSERT INTO dbo.STUF_FSK (CODE, ANBAR, MOGODI_A, FI_A)
								                               VALUES (@RewardProductID, @AnbarIDForReward, 0, 0);
								                          END

								                          -- درج ردیف جایزه در INVO_LST
								                          INSERT INTO dbo.INVO_LST (
								                              NUMBER, TAG, ANBAR, RADIF, CODE, MEGH, MEGHk, MEGH_MAR, MANDAH, 
								                              MABL, MABL_K, FROM_A, N_RASID, MEGH_R, RADAH, SANAD_NO, CUST_NO, 
								                              ANBARF, VAHED_K, N_KOL, N_MOIN, N_TAF, AVRAGE, IMBAA, TOTALARZ, 
								                              VISITOR, TKHN, JAY, JAYO, CRT, UID
								                          )
								                          SELECT
								                              @InvoiceNumber, 
								                              @InvoiceTag, 
								                              @AnbarIDForReward,
								                              (SELECT ISNULL(MAX(RADIF), 0) + 1 FROM dbo.INVO_LST 
								                               WHERE NUMBER = @InvoiceNumber AND TAG = @InvoiceTag),
								                              @RewardProductID, 
								                              CAST(@CalculatedRewardQuantity AS FLOAT), -- مقدار محاسبه شده
								                              CAST(@CalculatedRewardQuantity AS FLOAT),
								                              0, NULL, 1, CAST(@CalculatedRewardQuantity AS FLOAT), 0, NULL, 0, NULL, NULL, NULL, NULL,
								                              (SELECT
								                                  CASE
								                                      WHEN ISNUMERIC(SDEF.VAHED) = 1
								                                      THEN CONVERT(FLOAT, SDEF.VAHED)
								                                      ELSE NULL
								                                  END
								                              FROM dbo.STUF_DEF SDEF WHERE SDEF.CODE = @RewardProductID),
								                              100, CAST(@CalculatedRewardQuantity AS FLOAT), NULL, 0, 0, 0, @InvoiceUserName, 0,
								                              @SourceProductLineID, 
								                              NULL, GETDATE(), @PerformingUserID;
								  
								                          SELECT @NewInvoiceDetailID = SCOPE_IDENTITY();
								  
								                          -- کسر از موجودی انبار
								                          UPDATE SF
								                          SET MOGODI_A = SF.MOGODI_A - @CalculatedRewardQuantity
								                          FROM dbo.STUF_STK AS SF
								                          WHERE SF.CODE = @RewardProductID AND SF.ANBAR = @AnbarIDForReward;
								  
								                          -- ثبت در جدول InvoiceRewards
								                          INSERT INTO dbo.InvoiceRewards (
								                              InvoiceNumber, InvoiceTag, CustomerID, RewardRuleID,
								                              ProductCode_Earned, Quantity_Earned, Reward_Given_Type,
								                              Reward_Given_ProductCode, Reward_Given_Quantity, Reward_Given_Discount_Amount,
								                              RewardDate, RecordedBy_UserID, CRT, UID
								                          )
								                          VALUES (
								                              @InvoiceNumber, @InvoiceTag, @CustomerID, @RewardRuleID,
								                              @CurrentProductCode, @TotalProductQuantityInInvoice, @RewardType,
								                              @RewardProductID, @CalculatedRewardQuantity, 0,
								                              @InvoiceDate, @PerformingUserID, GETDATE(), @PerformingUserID
								                          );
								                      END
								                      ELSE IF @RewardType = 'Discount'
								                      BEGIN
								                          SET @AppliedDiscountAmount = 0;
								                          -- منطق تخفیف در صورت نیاز
								                      END;
								  
								                      FETCH NEXT FROM reward_rules_cursor INTO 
								                          @RewardRuleID, @RewardType, @RewardProductID, 
								                          @RewardQuantity, @QuantityThreshold, @RewardDiscountPercentage;
								                  END;
								  
								                  CLOSE reward_rules_cursor;
								                  DEALLOCATE reward_rules_cursor;
								  
								                  FETCH NEXT FROM product_cursor INTO @CurrentProductCode, @AnbarIDForReward;
								              END;
								              CLOSE product_cursor;
								              DEALLOCATE product_cursor;
								          END;
								  
								          COMMIT TRANSACTION;
								          SELECT 'Reward management process completed successfully.' AS Result;
								  
								      END TRY
								      BEGIN CATCH
								          DECLARE @ErrorMessage NVARCHAR(4000) = ERROR_MESSAGE();
								          DECLARE @ErrorSeverity INT = ERROR_SEVERITY();
								          DECLARE @ErrorState INT = ERROR_STATE();
								  
								          IF @@TRANCOUNT > 0
								              ROLLBACK TRANSACTION;
								  
								          RAISERROR (@ErrorMessage, @ErrorSeverity, @ErrorState);
								          RETURN;
								      END CATCH;
								  END"
                        );
                    }
                    catch { }



                    //try { db.Execute(@"ALTER PROCEDURE [dbo].[sp_UpdateInvoicePricingAndDiscount]
                    //    @numb INT,
                    //    @tgg INT,
                    //    @PEPID_In INT,
                    //    @PEID_In INT,
                    //    @MODAT_PPID_In INT,
                    //    @TICMBAA_In BIT,
                    //    @CUST_KIND_In INT,
                    //    @DTT_In INT,
                    //    @DEPATMAN_In INT
                    //AS
                    //BEGIN
                    //    SET NOCOUNT ON;
                    //    BEGIN TRANSACTION;

                    //    DECLARE @effective_tgg INT;
                    //    DECLARE @CurrentPEPID INT;
                    //    DECLARE @CurrentPEID INT;

                    //    DECLARE @General_TF1 REAL;
                    //    DECLARE @General_TF2 REAL;
                    //    DECLARE @PETID INT; 

                    //    DECLARE @stf_total_discount FLOAT = 0;
                    //    DECLARE @MLBAA_total_vat FLOAT = 0;
                    //    DECLARE @ErrorMessage NVARCHAR(1000);

                    //    DECLARE @modat_from_price_payno INT;
                    //    DECLARE @current_mas_in_head_lst FLOAT;

                    //    SET @effective_tgg = CASE WHEN @tgg = 13 THEN 2 ELSE @tgg END;

                    //    -- بخش جدید: محاسبه و به‌روزرسانی MAS در HEAD_LST
                    //    IF @MODAT_PPID_In IS NOT NULL AND @MODAT_PPID_In <> 0
                    //    BEGIN
                    //        SELECT @modat_from_price_payno = COALESCE(MODAT, 0) 
                    //        FROM dbo.PRICE_PAYNO 
                    //        WHERE PPID = @MODAT_PPID_In;

                    //        -- خواندن مقدار فعلی MAS از HEAD_LST
                    //        SELECT @current_mas_in_head_lst = MAS 
                    //        FROM dbo.HEAD_LST 
                    //        WHERE ""NUMBER"" = @numb AND TAG = @tgg; 

                    //        IF @modat_from_price_payno <> ISNULL(@current_mas_in_head_lst, -1) -- مقایسه با مقدار فعلی، اگر MAS قبلا Null بوده با -1 مقایسه می‌شود تا آپدیت شود
                    //        BEGIN
                    //            UPDATE dbo.HEAD_LST 
                    //            SET MAS = @modat_from_price_payno 
                    //            WHERE ""NUMBER"" = @numb AND TAG = @tgg; 

                    //            IF @tgg = 13 -- اگر فاکتور فروش بود، MAS حواله مرتبط را نیز به‌روز کن
                    //            BEGIN
                    //                UPDATE dbo.HEAD_LST 
                    //                SET MAS = @modat_from_price_payno 
                    //                WHERE ""NUMBER"" = @numb AND TAG = 2; 
                    //            END
                    //        END
                    //    END
                    //    -- پایان بخش جدید

                    //    -- 1. تعیین PEPID (شناسه اعلامیه قیمت)
                    //    IF @PEPID_In IS NULL OR @PEPID_In = 0
                    //    BEGIN
                    //        SELECT TOP 1 @CurrentPEPID = PEPID 
                    //        FROM dbo.PRICE_ELAMIE 
                    //        WHERE PEPDATE <= @DTT_In AND PEPDEPART = @DEPATMAN_In 
                    //        ORDER BY PEPID DESC;
                    //    END
                    //    ELSE
                    //    BEGIN
                    //        SET @CurrentPEPID = @PEPID_In;
                    //    END

                    //    IF @CurrentPEPID IS NULL
                    //    BEGIN
                    //        IF EXISTS (SELECT 1 FROM dbo.INVO_LST WHERE ""NUMBER"" = @numb AND TAG = @effective_tgg AND ISNULL(JAY, 0) = 0)
                    //        BEGIN
                    //             UPDATE dbo.INVO_LST SET IMBAA = 0, N_KOL = 0, N_MOIN = 0, TKHN = 0, MABL_K = 0, MABL = 0 
                    //             WHERE ""NUMBER"" = @numb AND TAG = @effective_tgg;

                    //             SET @ErrorMessage = N'اعلامیه قیمت فعال برای تاریخ ' + CAST(@DTT_In AS NVARCHAR(10)) + N' و واحد ' + CAST(@DEPATMAN_In AS NVARCHAR(10)) + N' یافت نشد. قیمت‌ها به‌روز نشدند.';
                    //             RAISERROR(@ErrorMessage, 16, 1);
                    //             IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
                    //             RETURN -1; 
                    //        END
                    //    END

                    //    -- 2. تعیین PEID (شناسه اعلامیه تخفیف)
                    //    IF @PEID_In IS NULL OR @PEID_In = 0
                    //    BEGIN
                    //        SELECT TOP 1 @CurrentPEID = PEID 
                    //        FROM dbo.PRICE_ELAMIETF 
                    //        WHERE PEDATE <= @DTT_In AND PEPDEPART = @DEPATMAN_In 
                    //        ORDER BY PEID DESC;
                    //    END
                    //    ELSE
                    //    BEGIN
                    //        SET @CurrentPEID = @PEID_In;
                    //    END

                    //    -- 3. به‌روزرسانی PEPID و PEID در جدول HEAD_LST (اگر از قبل به‌روز نشده باشند یا تغییر کرده باشند)
                    //    UPDATE dbo.HEAD_LST 
                    //    SET PEPID = @CurrentPEPID, PEID = @CurrentPEID 
                    //    WHERE ""NUMBER"" = @numb AND TAG = @tgg 
                    //      AND (ISNULL(PEPID, -1) <> ISNULL(@CurrentPEPID, -1) OR ISNULL(PEID, -1) <> ISNULL(@CurrentPEID, -1) ); -- فقط در صورت تغییر آپدیت کن

                    //    IF @tgg = 13
                    //    BEGIN
                    //        UPDATE dbo.HEAD_LST 
                    //        SET PEPID = @CurrentPEPID, PEID = @CurrentPEID 
                    //        WHERE ""NUMBER"" = @numb AND TAG = 2
                    //          AND (ISNULL(PEPID, -1) <> ISNULL(@CurrentPEPID, -1) OR ISNULL(PEID, -1) <> ISNULL(@CurrentPEID, -1) );
                    //    END

                    //    -- 4. به‌روزرسانی قیمت‌ها در INVO_LST
                    //    IF @CurrentPEPID IS NOT NULL
                    //    BEGIN
                    //        DECLARE @MissingPriceProductCode_HAVEPRICE NVARCHAR(15);
                    //        DECLARE @MissingPriceProductName_HAVEPRICE NVARCHAR(80);

                    //        SELECT TOP 1 @MissingPriceProductCode_HAVEPRICE = il.CODE, @MissingPriceProductName_HAVEPRICE = sd.NAME
                    //        FROM dbo.INVO_LST il
                    //        JOIN dbo.STUF_DEF sd ON il.CODE = sd.CODE
                    //        LEFT JOIN dbo.PRICE_ELAMIE_DTL ped ON sd.PGID = ped.PGID AND ped.PEPID = @CurrentPEPID
                    //        WHERE il.""NUMBER"" = @numb AND il.TAG = @effective_tgg AND ped.PRICE1 IS NULL AND ISNULL(JAY, 0) = 0;

                    //        IF @MissingPriceProductCode_HAVEPRICE IS NOT NULL
                    //        BEGIN
                    //            SET @ErrorMessage = N'کالای : ''' + @MissingPriceProductCode_HAVEPRICE + N''' - ''' + ISNULL(@MissingPriceProductName_HAVEPRICE, N'') + N''' دارای گروه بندی قیمتی نیست یا گروه آن در اعلامیه قیمت با شناسه ' + CAST(@CurrentPEPID AS NVARCHAR(10)) + N' تعریف نشده.';
                    //            RAISERROR(@ErrorMessage, 16, 1);
                    //            IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
                    //            RETURN -2; 
                    //        END

                    //        UPDATE il
                    //        SET 
                    //            il.MABL = ped.PRICE1,
                    //            il.MABL_K = ROUND(ped.PRICE1 * il.MEGHk, 0)
                    //        FROM dbo.INVO_LST il
                    //        JOIN dbo.STUF_DEF sd ON il.CODE = sd.CODE
                    //        JOIN dbo.PRICE_ELAMIE_DTL ped ON sd.PGID = ped.PGID
                    //        WHERE il.""NUMBER"" = @numb 
                    //          AND il.TAG = @effective_tgg 
                    //          AND ped.PEPID = @CurrentPEPID AND ISNULL(JAY, 0) = 0;
                    //    END
                    //    ELSE 
                    //    BEGIN
                    //        IF EXISTS (SELECT 1 FROM dbo.INVO_LST WHERE ""NUMBER"" = @numb AND TAG = @effective_tgg AND ISNULL(JAY, 0) = 0)
                    //        BEGIN
                    //             UPDATE dbo.INVO_LST 
                    //             SET MABL = 0, MABL_K = 0, IMBAA = 0, N_KOL = 0, N_MOIN = 0, TKHN = 0 
                    //             WHERE ""NUMBER"" = @numb AND TAG = @effective_tgg;
                    //        END
                    //    END

                    //    -- 5. اعمال تخفیفات و محاسبه ارزش افزوده
                    //    IF @CurrentPEID IS NOT NULL 
                    //    BEGIN
                    //        SELECT 
                    //            @General_TF1 = COALESCE(TF1, 0), 
                    //            @General_TF2 = COALESCE(TF2, 0), 
                    //            @PETID = PETID
                    //        FROM dbo.PRICE_ELAMIETF_DTL 
                    //        WHERE PEID = @CurrentPEID
                    //          AND CUSTCODE = @CUST_KIND_In 
                    //          AND PPID = @MODAT_PPID_In;

                    //        IF @PETID IS NOT NULL 
                    //        BEGIN
                    //            WITH InvoiceLineCalculations AS (
                    //                SELECT 
                    //                    il.id AS invo_lst_id,
                    //                    il.CODE AS ProductCode,
                    //                    il.MABL_K AS Current_MABL_K,
                    //                    sd.CMBAA,
                    //                    sd.vra AS VatRate 
                    //                FROM dbo.INVO_LST il
                    //                JOIN dbo.STUF_DEF sd ON il.CODE = sd.CODE
                    //                WHERE il.""NUMBER"" = @numb AND il.TAG = @effective_tgg AND ISNULL(JAY, 0) = 0
                    //            ),
                    //            AppliedDiscounts AS (
                    //                SELECT
                    //                    ild.invo_lst_id,
                    //                    ild.Current_MABL_K,
                    //                    ild.CMBAA,
                    //                    ild.VatRate,
                    //                    COALESCE(exc.EXCEPTION_TF1, @General_TF1) AS TF1_Final,
                    //                    COALESCE(exc.EXCEPTION_TF2, @General_TF2) AS TF2_Final
                    //                FROM InvoiceLineCalculations ild
                    //                LEFT JOIN dbo.PRICE_ELAMIETF_EXCEPTION exc ON exc.PETID = @PETID AND exc.CODE = ild.ProductCode
                    //            ),
                    //            FinalLineValues AS (
                    //                SELECT
                    //                    ad.invo_lst_id,
                    //                    ad.TF1_Final,
                    //                    ad.TF2_Final,
                    //                    (ROUND(ad.Current_MABL_K * ad.TF1_Final / 100.0, 0) + 
                    //                     ROUND((ad.Current_MABL_K - ROUND(ad.Current_MABL_K * ad.TF1_Final / 100.0, 0)) * ad.TF2_Final / 100.0, 0))
                    //                    AS TotalLineDiscount,
                    //                    CASE 
                    //                        WHEN @TICMBAA_In = 1 AND ad.CMBAA = 1 AND ad.VatRate IS NOT NULL THEN 
                    //                            FLOOR((ad.Current_MABL_K - 
                    //                                   (ROUND(ad.Current_MABL_K * ad.TF1_Final / 100.0, 0) + 
                    //                                    ROUND((ad.Current_MABL_K - ROUND(ad.Current_MABL_K * ad.TF1_Final / 100.0, 0)) * ad.TF2_Final / 100.0, 0))
                    //                                  ) * ad.VatRate / 100.0)
                    //                        ELSE 0 
                    //                    END AS LineVAT
                    //                FROM AppliedDiscounts ad
                    //            )
                    //            UPDATE il
                    //            SET 
                    //                il.N_KOL = flv.TF1_Final,
                    //                il.TKHN = flv.TF2_Final,
                    //                il.N_MOIN = flv.TotalLineDiscount,
                    //                il.IMBAA = flv.LineVAT
                    //            FROM dbo.INVO_LST il
                    //            JOIN FinalLineValues flv ON il.id = flv.invo_lst_id;
                    //        END
                    //        ELSE 
                    //        BEGIN
                    //            UPDATE il
                    //            SET 
                    //                il.N_KOL = 0, il.N_MOIN = 0, il.TKHN = 0,
                    //                il.IMBAA = CASE 
                    //                    WHEN @TICMBAA_In = 1 AND sd.CMBAA = 1 AND sd.vra IS NOT NULL THEN 
                    //                        FLOOR(il.MABL_K * sd.vra / 100.0)
                    //                    ELSE 0 
                    //                END
                    //            FROM dbo.INVO_LST il
                    //            JOIN dbo.STUF_DEF sd ON il.CODE = sd.CODE
                    //            WHERE il.""NUMBER"" = @numb AND il.TAG = @effective_tgg AND ISNULL(il.JAY, 0) = 0;
                    //        END
                    //    END
                    //    ELSE 
                    //    BEGIN
                    //        UPDATE il
                    //        SET 
                    //            il.N_KOL = 0, il.N_MOIN = 0, il.TKHN = 0,
                    //            il.IMBAA = CASE 
                    //                WHEN @TICMBAA_In = 1 AND sd.CMBAA = 1 AND sd.vra IS NOT NULL THEN 
                    //                    FLOOR(il.MABL_K * sd.vra / 100.0)
                    //                ELSE 0 
                    //            END
                    //        FROM dbo.INVO_LST il
                    //        JOIN dbo.STUF_DEF sd ON il.CODE = sd.CODE
                    //        WHERE il.""NUMBER"" = @numb AND il.TAG = @effective_tgg AND ISNULL(il.JAY, 0) = 0;
                    //    END

                    //    SELECT 
                    //        @stf_total_discount = COALESCE(SUM(N_MOIN), 0), 
                    //        @MLBAA_total_vat = COALESCE(SUM(IMBAA), 0)
                    //    FROM dbo.INVO_LST 
                    //    WHERE ""NUMBER"" = @numb AND TAG = @effective_tgg;

                    //    -- 6. به‌روزرسانی نهایی سرفصل فاکتور HEAD_LST
                    //    UPDATE dbo.HEAD_LST 
                    //    SET 
                    //        MBAA = @MLBAA_total_vat, 
                    //        TAKHFIF = @stf_total_discount
                    //    WHERE ""NUMBER"" = @numb AND TAG = @tgg;

                    //    IF @tgg = 13
                    //    BEGIN
                    //        UPDATE dbo.HEAD_LST 
                    //        SET 
                    //            MBAA = @MLBAA_total_vat, 
                    //            TAKHFIF = @stf_total_discount
                    //        WHERE ""NUMBER"" = @numb AND TAG = 2;
                    //    END

                    //    IF @@ERROR <> 0
                    //    BEGIN
                    //        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
                    //        SET @ErrorMessage = N'خطایی در حین عملیات به‌روزرسانی رخ داد و تغییرات بازگردانده شد. کد خطای SQL: ' + CAST(@@ERROR AS NVARCHAR(10));
                    //        RAISERROR(@ErrorMessage, 16, 1);
                    //        RETURN -99; 
                    //    END

                    //    IF @@TRANCOUNT > 0 COMMIT TRANSACTION;
                    //    RETURN 0; -- موفقیت

                    //END
                    //"); } catch { }

                    ////try { db.Execute($@"ALTER TABLE dbo.Visit_route ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { }
                    #endregion

                    //جدولی برای ثبت تریتب کاربران برای ارجاع
                    try { ExecuteMigration(db, @"
IF OBJECT_ID(N'dbo.USER_PERSONEL_ORDER',N'U') IS NULL
BEGIN
CREATE TABLE USER_PERSONEL_ORDER (
									USER_ID      INT        NOT NULL,
									PERSONEL_ID  INT        NOT NULL,
									SORT_ORDER   INT        NOT NULL,
									PRIMARY KEY (USER_ID, PERSONEL_ID))
END;
"); } catch { }

                    //بررسی مالکیت فاکتور و محاسبه پورسانت به صورت هوشمند
                    //این بخش عمداً فقط با اجرای دستیِ اسکریپت (isCustomCall = true) فعال می‌شود، نه با
                    //لاگینِ عادی؛ به‌خواستِ صریحِ کاربر، چون تغییرِ ساختاریِ محاسبه‌ی پورسانت باید با اراده‌ی
                    //آگاهانه‌ی خودِ کاربر اجرا شود، نه خودکار و بی‌اطلاع در پسِ‌زمینه‌ی هر ورودِ ساده به برنامه.
                    {
                        //ستون لاگِ سطر پورسانت باید پیش از CREATE OR ALTER PROCEDURE پایین وجود داشته باشد؛ آن رویه
                        //مستقیماً "SET LOG = ..." می‌نویسد، و ارجاعِ مستقیم به ستونِ ناموجود باعثِ شکستِ فوریِ
                        //CREATE OR ALTER PROCEDURE می‌شود (برخلافِ COL_LENGTH که رشته می‌گیرد و دیرهنگام حل می‌شود).
                        //تستِ روی دیتابیسِ کاملاً تازه نشان داد: اگر این خط بعد از این بلوک بماند (جای اصلیِ
                        //قبلی‌اش، پایین‌ترِ همین متد)، اولین اجرای دستیِ اسکریپت رویه را نمی‌سازد و کاربر باید
                        //دوباره دستی اجرا کند تا خودش را ترمیم کند؛ اینجا از همان اولین بار درست کار می‌کند.
                        try { ExecuteMigration(db, @"IF COL_LENGTH('dbo.VISITOR_DTL','LOG') IS NULL
                                               ALTER TABLE dbo.VISITOR_DTL ADD [LOG] NVARCHAR(4000) NULL"); } catch { }

                        string sqlscript = @"
CREATE OR ALTER FUNCTION dbo.Fixp
(
    @st NVARCHAR(MAX)       -- رشتهٔ اصلی
)
RETURNS NVARCHAR(MAX)
AS
BEGIN
    DECLARE 
        @out NVARCHAR(MAX) = N'',
        @i   INT           = 1,
        @len INT           = LEN(@st),
        @keyA INT;

    WHILE @i <= @len
    BEGIN
        SET @keyA = UNICODE(SUBSTRING(@st, @i, 1));

        IF @keyA IN (1610,1609,1656,1744,1741)       SET @keyA = 1740;   -- ی، یاء، … → ی عربی
        ELSE IF @keyA IN (1603,1706,1890,1708,1707)  SET @keyA = 1705;   -- ک، ک گنده، … → ک عربی

        SET @out += NCHAR(@keyA);
        SET @i  += 1;
    END;

    RETURN @out;
END;
GO


CREATE OR ALTER FUNCTION dbo.CODESAL (@us NVARCHAR(MAX))
RETURNS NVARCHAR(MAX)
AS
BEGIN
    DECLARE 
        @out NVARCHAR(MAX) = N'',
        @i   INT = 1,
        @len INT = LEN(@us),
        @code INT;

    WHILE @i <= @len
    BEGIN
        SET @code = UNICODE(SUBSTRING(@us, @i, 1)) - 20;
        IF @code < 0 SET @code = 0;
        SET @out += NCHAR(@code);
        SET @i  += 1;
    END;

    RETURN @out;
END;
GO

CREATE OR ALTER FUNCTION dbo.GETUSERCOD
(
    @us NVARCHAR(400)      -- نام وارد‌شدهٔ کاربر
)
RETURNS INT
AS
BEGIN
    DECLARE @idd INT;

    SELECT TOP (1) 
           @idd = IDD
    FROM dbo.SALA_DTL
    WHERE SAL_NAME = dbo.CODESAL(dbo.Fixp(@us))
       OR SAL_NAME = dbo.CODESAL(@us);

    RETURN @idd;           -- NULL اگر پیدا نشود
END;
GO
PRINT N'Preserving CalculateVisitorPorsant for CREATE OR ALTER'
GO
CREATE OR ALTER PROCEDURE dbo.CalculateVisitorPorsant
	@NUMBER FLOAT,
	@TAG FLOAT,
	@LOG NVARCHAR(MAX) = NULL,     -- این پارامتر برای لاگ است
	@VisitorID NVARCHAR(40) = NULL -- این پارامتر اختیاری است
AS
BEGIN
	SET NOCOUNT ON;

	-- ========== ۱. تعریف متغیرهای اصلی ==========
	DECLARE @PORID INT;
	DECLARE @TotalPorsant FLOAT = 0;
	DECLARE @TotalMablk FLOAT = 0;
	DECLARE @Darsad FLOAT = 0;
	DECLARE @WarningMessage NVARCHAR(500);
	DECLARE @IdentificationMethod NVARCHAR(100);
	DECLARE @HovalehNumber FLOAT = @NUMBER; -- شماره حواله مبنا برای محاسبات
	DECLARE @CustomerID NVARCHAR(40);       -- حساب مشتریِ همین برگه
	DECLARE @AutoDetected BIT = 0;          -- ویزیتور توسط خودِ رویه شناسایی شد یا از بیرون داده شد
	-- طول امن ستون‌ها (به واحد کاراکتر؛ NVARCHAR یعنی /2)
	DECLARE @TOZIH_MAX INT = CASE WHEN COL_LENGTH('dbo.VISITOR_DTL','TOZIH') IS NULL THEN NULL ELSE COL_LENGTH('dbo.VISITOR_DTL','TOZIH')/2 END;
	DECLARE @LOG_MAX   INT = CASE WHEN COL_LENGTH('dbo.VISITOR_DTL','LOG')   IS NULL THEN NULL ELSE COL_LENGTH('dbo.VISITOR_DTL','LOG')  /2 END;
	DECLARE @CUST_MAX  INT = CASE WHEN COL_LENGTH('dbo.VISITOR_DTL','CUST_NO') IS NULL THEN NULL ELSE COL_LENGTH('dbo.VISITOR_DTL','CUST_NO')/2 END;
	
	-- نسخه‌ی امن برای نوشتن در جدول
	DECLARE @TOZIH_SAFE NVARCHAR(4000) = CASE WHEN @TOZIH_MAX IS NULL THEN ISNULL(@IdentificationMethod,N'') ELSE LEFT(ISNULL(@IdentificationMethod,N''), @TOZIH_MAX) END;
	DECLARE @LOG_SAFE   NVARCHAR(MAX)   = CASE WHEN @LOG_MAX   IS NULL THEN ISNULL(@LOG,N'')                  ELSE LEFT(ISNULL(@LOG,N''),   @LOG_MAX)   END;
	DECLARE @CUST_SAFE  NVARCHAR(100)   = CASE WHEN @CUST_MAX  IS NULL THEN @VisitorID                          ELSE LEFT(@VisitorID, @CUST_MAX)          END;

	-- ========== ۲. شناسایی و اعتبارسنجی ویزیتور ==========
	IF @VisitorID IS NULL OR @VisitorID = ''
	BEGIN
		-- === بخش شناسایی خودکار (اگر ویزیتور ورودی خالی باشد) ===
		PRINT N'پیام: حساب ویزیتور ارائه نشده است. شروع فرآیند شناسایی خودکار...';
		SET @AutoDetected = 1;

		-- حساب مشتریِ همین برگه؛ مبنای روش‌های مبتنی بر مشتری
		SELECT @CustomerID = CUST_NO
		FROM dbo.HEAD_LST
		WHERE NUMBER = @NUMBER
			  AND TAG = @TAG;

		-- روش ۱ (اولویت اول): ویزیتورِ «مسیر ویزیتِ» خودِ مشتری
		-- پورسانت به ویزیتوری تعلق دارد که مشتری در مسیر ویزیت او تعریف شده است، نه به کاربری
		-- که برگه را ثبت کرده؛ چون یک کاربر می‌تواند به جای ویزیتور دیگری پیش‌فاکتور/فاکتور بزند.
		IF @CustomerID IS NOT NULL AND @CustomerID <> ''
		BEGIN
			-- الف) مسیر ویزیتِ ثبت‌شده روی خودِ حساب مشتری
			SELECT TOP (1) @VisitorID = vr.HES
			FROM dbo.CUST_HESAB c
				JOIN dbo.Visit_route vr
					ON vr.ROUTE_NAME = c.ROUTE_NAME
			WHERE c.hes = @CustomerID
				  AND ISNULL(vr.HES, N'') <> N''
			ORDER BY CASE WHEN ISNULL(vr.RACTIVE, 0) = 1 THEN 0 ELSE 1 END;

			-- ب) اگر روی حساب مشتری مسیری ثبت نشده بود، از عضویتِ مشتری در مسیرها
			IF @VisitorID IS NULL OR @VisitorID = ''
				SELECT TOP (1) @VisitorID = vr.HES
				FROM dbo.Visit_route_dtl d
					JOIN dbo.Visit_route vr
						ON vr.ROUTE_NAME = d.ROUTE_NAME
				WHERE d.COUST_NO = @CustomerID
					  AND ISNULL(vr.HES, N'') <> N''
				ORDER BY CASE WHEN ISNULL(d.RACTIVE, 0) = 1 THEN 0 ELSE 1 END,
						 CASE WHEN ISNULL(vr.RACTIVE, 0) = 1 THEN 0 ELSE 1 END,
						 d.IDR DESC;

			IF @VisitorID IS NOT NULL
			   AND @VisitorID <> ''
				SET @IdentificationMethod = N'روش 1: ویزیتور مسیر ویزیت مشتری';
		END;

		-- روش ۲: از طریق UID در HEAD_LST
		IF @VisitorID IS NULL OR @VisitorID = ''
		BEGIN
			SELECT @VisitorID = s.HES
			FROM dbo.HEAD_LST h
				JOIN dbo.SALA_DTL s
					ON s.IDD = h.UID
			WHERE h.NUMBER = @NUMBER
				  AND h.TAG = @TAG;
			IF @VisitorID IS NOT NULL
			   AND @VisitorID <> ''
				SET @IdentificationMethod = N'روش 2: شناسایی از طریق شناسه کاربر (UID)';
		END;

		IF @VisitorID IS NULL
		   OR @VisitorID = ''
		BEGIN
			-- روش ۳: از طریق USER_NAME در HEAD_LST
			SELECT @VisitorID = s.HES
			FROM dbo.HEAD_LST h
				JOIN dbo.SALA_DTL s
					ON s.IDD = dbo.GETUSERCOD(h.USER_NAME)
			WHERE h.NUMBER = @NUMBER
				  AND h.TAG = @TAG;
			IF @VisitorID IS NOT NULL
			   AND @VisitorID <> ''
				SET @IdentificationMethod = N'روش 3: شناسایی از طریق نام کاربر در سربرگ';
		END;

		-- روش ۴: یافتن آخرین ویزیتور مشتری
		IF @VisitorID IS NULL OR @VisitorID = ''
		BEGIN
			IF @CustomerID IS NOT NULL
			BEGIN
				SELECT TOP 1
					   @VisitorID = vd.CUST_NO
				FROM dbo.VISITOR_DTL vd
					JOIN dbo.HEAD_LST h
						ON vd.NUMBER = h.NUMBER
				WHERE h.CUST_NO = @CustomerID
				ORDER BY vd.ID DESC;
				IF @VisitorID IS NOT NULL
				   AND @VisitorID <> ''
					SET @IdentificationMethod = N'روش 4: شناسایی بر اساس آخرین ویزیتور مشتری';
			END;
		END;

		-- روش ۵: ردیابی از طریق اتوماسیون (TASKS و EVENTS)
		IF @VisitorID IS NULL OR @VisitorID = ''
		BEGIN
			IF @TAG IN ( 2, 13 )
			BEGIN
				-- --- منطق مخصوص فرآیند فروش (حواله و فاکتور) ---
				SET @IdentificationMethod = N'روش 5 (اتوماسیون فروش): شناسایی مالک پیش‌فاکتور اصلی';

				DECLARE @TaskID_Sale INT,
						@TaskOwner_Sale NVARCHAR(50);
				SELECT TOP 1
					   @TaskID_Sale = IDNUM
				FROM dbo.EVENTS
				WHERE num = @HovalehNumber
					  AND tg IN ( 2, 13 );

				IF @TaskID_Sale IS NOT NULL
				BEGIN
					SELECT @TaskOwner_Sale = USERNAME
					FROM dbo.TASKS
					WHERE IDNUM = @TaskID_Sale;
					SELECT @VisitorID = HES
					FROM dbo.SALA_DTL
					WHERE IDD = dbo.GETUSERCOD(@TaskOwner_Sale);
				END;
			END;
			ELSE
			BEGIN
				-- --- منطق عمومی برای سایر انواع اسناد ---
				SET @IdentificationMethod = N'روش 5 (اتوماسیون عمومی): شناسایی مالک وظیفه اصلی';

				DECLARE @TaskID_General INT, @TaskOwner_General NVARCHAR(50);
				SELECT TOP 1
					   @TaskID_General = IDNUM
				FROM dbo.EVENTS
				WHERE num = @NUMBER
					  AND tg = @TAG;

				IF @TaskID_General IS NOT NULL
				BEGIN
					SELECT @TaskOwner_General = USERNAME
					FROM dbo.TASKS
					WHERE IDNUM = @TaskID_General;
					SELECT @VisitorID = HES
					FROM dbo.SALA_DTL
					WHERE IDD = dbo.GETUSERCOD(@TaskOwner_General);
				END;
			END;
		END;
	END;
	ELSE
	BEGIN
	--    -- === بخش اعتبارسنجی (اگر ویزیتور به صورت دستی وارد شده باشد) ===
		SET @IdentificationMethod = N'با دریافت حساب ویزیتور , اتوماتیک پورسانت محاسبه ا.';
	--    DECLARE @ProbableVisitorID NVARCHAR(40);
	--    -- اجرای الگوریتم شناسایی خودکار برای یافتن مالک محتمل
	--    SELECT @ProbableVisitorID = s.HES
	--    FROM dbo.HEAD_LST h
	--        JOIN dbo.SALA_DTL s
	--            ON s.IDD = dbo.GETUSERCOD(h.USER_NAME)
	--    WHERE h.NUMBER = @NUMBER AND h.TAG = @TAG;
	--    IF @ProbableVisitorID IS NULL OR @ProbableVisitorID = ''
	--        SELECT @ProbableVisitorID = s.HES
	--        FROM dbo.HEAD_LST h
	--            JOIN dbo.SALA_DTL s
	--                ON s.IDD = h.UID
	--        WHERE h.NUMBER = @NUMBER
	--              AND h.TAG = @TAG;
	--    -- (برای سادگی، دو روش اول که سریع‌تر هستند برای اعتبارسنجی کافی است)

	--    -- مقایسه و چاپ اخطار در صورت مغایرت
	--    IF @ProbableVisitorID IS NOT NULL
	--       AND @ProbableVisitorID <> @VisitorID
	--    BEGIN
	--        PRINT N'اخطار: حساب ویزیتور وارد شده (' + @VisitorID + N') با مالک محتمل فاکتور (' + @ProbableVisitorID
	--              + N') مطابقت ندارد.';
	--    END;
	END;

	-- اگر پس از تمام تلاش‌ها ویزیتور پیدا نشد، با خطا خارج شو
	IF @VisitorID IS NULL OR @VisitorID = ''
	BEGIN
		-- نبودِ مالک فقط وقتی هشدار است که برای همین فاکتور پورسانت خواسته شده باشد.
		-- مسیرِ ناقص یا سطر دستی نشانه تنظیم پورسانت است؛ گرید خالی به تنهایی معیار نیست.
		IF @AutoDetected = 1
			AND NOT EXISTS (SELECT 1 FROM dbo.VISITOR_DTL
				WHERE NUMBER = @NUMBER AND TAG = @TAG
				  AND (PORID IS NOT NULL OR ISNULL(DARSAD, 0) <> 0 OR ISNULL(PURSANT, 0) <> 0
					OR ISNULL(STAT, 0) = 1 OR ISNULL(TOZIH, N'') NOT LIKE N'روش%'))
			AND NOT EXISTS (SELECT 1 FROM dbo.CUST_HESAB
				WHERE hes = @CustomerID AND NULLIF(LTRIM(RTRIM(ROUTE_NAME)), N'') IS NOT NULL
				  AND ROUTE_NAME <> N'NULL')
			AND NOT EXISTS (SELECT 1 FROM dbo.Visit_route_dtl WHERE COUST_NO = @CustomerID)
			AND NOT EXISTS (SELECT 1 FROM dbo.HEAD_LST h JOIN dbo.SALA_DTL s
				ON s.IDD = h.UID OR s.IDD = dbo.GETUSERCOD(h.USER_NAME)
				WHERE h.NUMBER = @NUMBER AND h.TAG = @TAG AND s.PORID IS NOT NULL)
			RETURN;
		PRINT N'خطا: ویزیتور مالک این فاکتور شناسایی نشد. محاسبه متوقف شد.';
		RETURN;
	END;

	-- سطرهای صفرِ به‌جامانده از شناسایی قبلی (معمولاً به نامِ کاربرِ ثبت‌کننده) با شناسایی
	-- تازه بی‌اعتبار می‌شوند و باید برداشته شوند تا زیر یک فاکتور دو ویزیتور ثبت نشود.
	-- فقط سطری حذف می‌شود که برچسبِ روشِ شناسایی خودِ همین رویه را در TOZIH داشته باشد،
	-- هیچ درصد/مبلغی نگرفته باشد و «مبلغ ثابت» نخورده باشد؛ سطرهای دستیِ کاربر دست‌نخورده می‌مانند.
	-- شرطِ پرشدنِ LOG برداشته شد چون سطرهای قدیمی‌ترِ خودِ رویه (پیش از افزوده‌شدن ستون LOG)
	-- لاگ ندارند و با آن شرط برای همیشه زیر فاکتور باقی می‌ماندند.
	IF @AutoDetected = 1
		DELETE FROM dbo.VISITOR_DTL
		WHERE NUMBER = @NUMBER
			  AND TAG = @TAG
			  AND CUST_NO <> @VisitorID
			  AND ISNULL(STAT, 0) = 0
			  AND ISNULL(PURSANT, 0) = 0
			  AND ISNULL(DARSAD, 0) = 0
			  AND TOZIH LIKE N'روش%';

	-- روشِ شناسایی در ستون توضیحِ سطر ثبت می‌شود تا معلوم باشد این سطر را چه چیزی ساخته است.
	-- این مقدار تا امروز در زمان DECLARE و پیش از شناسایی ساخته می‌شد و همیشه خالی می‌ماند.
	SET @TOZIH_SAFE = CASE
						  WHEN @TOZIH_MAX IS NULL THEN ISNULL(@IdentificationMethod, N'')
						  ELSE LEFT(ISNULL(@IdentificationMethod, N''), @TOZIH_MAX)
					  END;

	-- ========== ۳. یافتن الگوی پورسانت ==========
	-- اولویت با چیزی است که همین حالا روی سطرِ خودِ فاکتور ثبت شده:
	--   • الگو انتخاب شده باشد  → همان الگو (نه الگوی پیش‌فرضِ ویزیتور).
	--   • الگو انتخاب نشده ولی درصد/مبلغ وارد شده باشد → یعنی کاربر آگاهانه بدون الگو
	--     کار می‌کند؛ مبلغ از «درصد × مبنای فاکتور» می‌آید و الگویی تحمیل نمی‌شود.
	--   • سطر نباشد یا خالی باشد → مثل گذشته، الگوی پیش‌فرضِ ویزیتور (SALA_DTL).
	-- تا امروز این رویه در هر سه حالت سراغ SALA_DTL.PORID می‌رفت و همان را روی
	-- VISITOR_DTL.PORID می‌نوشت؛ یعنی هم انتخابِ الگو روی فاکتور بی‌صدا بازنویسی
	-- می‌شد و هم درصدی که کاربر دستی زده بود با مبلغِ الگوی پیش‌فرض عوض می‌شد.
	DECLARE @NoPattern BIT = 0;
	DECLARE @RowDarsad FLOAT = NULL, @RowPursant FLOAT = NULL;

	SELECT TOP (1) @PORID = PORID,
				   @RowDarsad = ISNULL(DARSAD, 0),
				   @RowPursant = ISNULL(PURSANT, 0)
	FROM dbo.VISITOR_DTL
	WHERE NUMBER = @NUMBER
		  AND TAG = @TAG
		  AND CUST_NO = @VisitorID
	ORDER BY CASE WHEN PORID IS NOT NULL THEN 0 ELSE 1 END;   -- سطرِ دارای الگو مقدم است

	IF @PORID IS NULL
	   AND (ISNULL(@RowDarsad, 0) <> 0 OR ISNULL(@RowPursant, 0) <> 0)
		SET @NoPattern = 1;

	IF @PORID IS NULL AND @NoPattern = 0
		SELECT TOP (1) @PORID = PORID FROM dbo.SALA_DTL
		WHERE HES = @VisitorID AND PORID IS NOT NULL
		ORDER BY CRT DESC, IDD DESC;

	-- کاربرِ ویزیتور الگوی پیش‌فرض ندارد (یا ویزیتور اصلاً کاربر نیست): الگوی تعریف‌شده برای خودِ او.
	-- فقط وقتی او ویزیتورِ مسیرِ همین مشتری است؛ کاربرِ ثبت‌کننده‌ی بی‌الگوی پیش‌فرض با این کار پورسانت نمی‌گیرد.
	-- اول الگوی گروهِ همان مشتری، بعد الگوی «بدون گروه (همه)»، بعد تازه‌ترین. الگویی که تاریخش بعد از
	-- فاکتور (TAG 13 / 25؛ نبود، همین برگه) است کنار می‌ماند؛ الگوی بی‌کالا هم همین‌طور.
	IF @PORID IS NULL AND @NoPattern = 0
		SELECT TOP (1) @PORID = p.PORID
		FROM dbo.HEAD_LST h
			JOIN dbo.VISITORS_PORSANT p
				ON p.HES = @VisitorID
			LEFT JOIN dbo.CUST_HESAB c
				ON c.hes = h.CUST_NO
		WHERE h.NUMBER = @NUMBER
			  AND h.TAG = @TAG
			  AND ISNULL(p.VDATE, 0) <= ISNULL((SELECT TOP (1) f.DATE_N FROM dbo.HEAD_LST f WHERE f.NUMBER = @NUMBER
					AND f.TAG = CASE WHEN @TAG = 2 THEN 13 WHEN @TAG = 24 THEN 25 ELSE @TAG END), h.DATE_N)
			  AND (ISNULL(p.CUST_COD, 0) = 0 OR p.CUST_COD = c.CUST_COD)
			  AND EXISTS (SELECT 1 FROM dbo.VISITORS_PORSANT_KALA k WHERE k.PORID = p.PORID)
			  -- همان ویزیتوری که «روش ۱» انتخاب می‌کند: مسیرِ حسابِ مشتری، و فقط اگر نبود عضویت در مسیرها. عضویتِ
			  -- به‌جامانده از ویزیتورِ قبلی (مشتریِ جابه‌جاشده) کافی نیست.
			  AND @VisitorID = COALESCE(
					(SELECT TOP (1) vr.HES FROM dbo.CUST_HESAB rc JOIN dbo.Visit_route vr ON vr.ROUTE_NAME = rc.ROUTE_NAME
					 WHERE rc.hes = h.CUST_NO AND ISNULL(vr.HES, N'') <> N''
					 ORDER BY CASE WHEN ISNULL(vr.RACTIVE, 0) = 1 THEN 0 ELSE 1 END),
					(SELECT TOP (1) vr.HES FROM dbo.Visit_route_dtl d JOIN dbo.Visit_route vr ON vr.ROUTE_NAME = d.ROUTE_NAME
					 WHERE d.COUST_NO = h.CUST_NO AND ISNULL(vr.HES, N'') <> N''
					 ORDER BY CASE WHEN ISNULL(d.RACTIVE, 0) = 1 THEN 0 ELSE 1 END,
							  CASE WHEN ISNULL(vr.RACTIVE, 0) = 1 THEN 0 ELSE 1 END, d.IDR DESC))
		ORDER BY CASE WHEN ISNULL(p.CUST_COD, 0) <> 0 THEN 0 ELSE 1 END, p.VDATE DESC, p.PORID DESC;

	IF @PORID IS NULL AND @NoPattern = 0
	BEGIN
		-- شناسایی خودکار یک کاربرِ بدون الگوی پیش‌فرض، الزام به پورسانت نیست.
		-- فقط پس از شناسایی مالک و بررسی الگوی واقعی او تصمیم می‌گیریم؛ گرید خالی
		-- نباید شکست شناسایی یا خطای الگوی تنظیم‌شده را پنهان کند.
		-- سطر دستیِ خالی همچنان هشدار می‌گیرد؛ سطر صفرِ خودِ رویه نشانه فعال بودن پورسانت نیست.
		IF @AutoDetected = 1 AND @IdentificationMethod NOT LIKE N'روش 1:%' AND NOT EXISTS
		(
			SELECT 1 FROM dbo.VISITOR_DTL
			WHERE NUMBER = @NUMBER AND TAG = @TAG AND CUST_NO = @VisitorID
				AND (ISNULL(STAT, 0) = 1
					 OR ISNULL(TOZIH, N'') NOT LIKE N'روش%')
		)
			RETURN;

		PRINT N'خطا: الگوی پیش فرض پورسانت (PORID) برای حساب ویزیتور یافت نشد' + @VisitorID;
		UPDATE dbo.VISITOR_DTL
		SET LOG = ISNULL(@LOG, N'خطا: الگوی پیش فرض پورسانت برای حساب ویزیتور یافت نشد')
		WHERE NUMBER = @NUMBER AND TAG = @TAG AND CUST_NO = @VisitorID;

		-- حسابِ داده‌شده‌ی بی‌الگو (سفارشِ ویزیتور) سطرِ صفر نمی‌سازد؛ «روش ۴» آن را ویزیتورِ مشتری می‌گرفت
		IF @@ROWCOUNT = 0 AND @AutoDetected = 1
		BEGIN
			INSERT INTO dbo.VISITOR_DTL
			(
				NUMBER,
				TAG,
				CUST_NO,
				DARSAD,
				PURSANT,
				PORID,
				STAT,
				TOZIH,
				LOG
			)
			VALUES
			(@NUMBER, @TAG, @VisitorID, 0, 0, NULL, 0, @TOZIH_SAFE, ISNULL(@LOG, N'خطا: الگوی پیش فرض پورسانت برای حساب ویزیتور یافت نشد'));
		END;

		RETURN;
	END;

	-- ========== ۴. بررسی کالاهای فاقد الگو ==========
	-- نرخِ «قابل استفاده» هر کالا در این الگو. عیناً همان قاعده‌ای که سمت برنامه
	-- (AUTO_BAZ.Functions.CL_PORSANT_RULE) دارد:
	--   • سطر تکراری با نرخ یکسان → همان یک نرخ، نه دو برابر (LEFT JOIN مستقیم به
	--     VISITORS_PORSANT_KALA سهم آن کالا را دوبار حساب می‌کرد).
	--   • سطر تکراری با نرخ‌های ناهم‌خوان یا نرخِ خالی → «بدون نرخ»، چون معلوم نیست
	--     کدام درست است و حدس‌زدن یعنی نوشتن مبلغِ اشتباه در سند.
	-- COUNT(PORSANT) سطرهای NULL را نمی‌شمارد؛ برابری‌اش با COUNT(*) یعنی هیچ سطری بی‌نرخ نیست.
	-- (نرخ‌ها عمداً در جدولِ موقت ریخته نمی‌شوند و هر بار مستقیم از خودِ جدول خوانده
	--  می‌شوند: جدولِ موقت طول و Collation ستون CODE را تحمیل می‌کند و روی دیتابیس‌های
	--  قدیمیِ این برنامه می‌تواند خطای بریدنِ رشته یا تعارض Collation بدهد.)
	DECLARE @MissingItemName NVARCHAR(80);

	DECLARE @PreventWithoutPattern BIT = 0;
	SELECT TOP (1) @PreventWithoutPattern = CASE WHEN SUBSTRING(OPTIONSS, 69, 1) = N'5' THEN 1 ELSE 0 END
	FROM dbo.SAZMAN
	WHERE OPTIONSS IS NOT NULL;

	IF @NoPattern = 0
	BEGIN
		-- LOCAL: کرسر سراسری با نامِ ثابت، اگر دو کاربر هم‌زمان فاکتور ذخیره کنند
		-- خطای «کرسری با این نام از قبل هست» می‌دهد و کلِ محاسبه را می‌خواباند.
		DECLARE MissingItemsCursor CURSOR LOCAL FAST_FORWARD FOR
		SELECT ISNULL(SD.NAME, IL.CODE)
		FROM dbo.INVO_LST IL
			LEFT JOIN dbo.STUF_DEF SD
				ON IL.CODE = SD.CODE
			LEFT JOIN
			(
				SELECT CODE, MIN(PORSANT) AS PORSANT
				FROM dbo.VISITORS_PORSANT_KALA
				WHERE PORID = @PORID
				GROUP BY CODE
				HAVING COUNT(PORSANT) = COUNT(*) AND MIN(PORSANT) = MAX(PORSANT)
			) AS R
				ON R.CODE = IL.CODE
		WHERE IL.NUMBER = @NUMBER
			  AND IL.TAG = @TAG
			  AND (@TAG <> 24 OR ISNULL(IL.ANBAR, 0) <> 0)
			  AND ISNULL(IL.JAY, 0) = 0
			  AND (ISNULL(IL.MABL_K, 0) - ISNULL(IL.N_MOIN, 0)) <> 0
			  AND R.CODE IS NULL;
		OPEN MissingItemsCursor;
		FETCH NEXT FROM MissingItemsCursor
		INTO @MissingItemName;
		WHILE @@FETCH_STATUS = 0
		BEGIN
			IF @PreventWithoutPattern = 1
				PRINT N'خطا: کالای «' + @MissingItemName + N'» در این الگو نرخ ندارد و ثبت فاکتور مسدود است.';
			ELSE
				PRINT N'تذکر: کالای «' + @MissingItemName + N'» در این الگو نرخ ندارد و پورسانت برای این کالا محاسبه نشد.';
			FETCH NEXT FROM MissingItemsCursor
			INTO @MissingItemName;
		END;
		CLOSE MissingItemsCursor;
		DEALLOCATE MissingItemsCursor;
	END;

	-- ========== ۵. مبنای فاکتور و محاسبه پورسانت ==========
	-- مبنا عیناً همان چیزی است که فرم فاکتور و صدور سند استفاده می‌کنند:
	--     جمع اقلام − تخفیف سربرگ [+ ارزش افزوده اگر گزینه ۶۲ سازمان «۵» باشد]
	DECLARE @IncludeVat BIT = 0;
	SELECT TOP (1) @IncludeVat = CASE WHEN SUBSTRING(OPTIONSS, 62, 1) = N'5' THEN 1 ELSE 0 END
	FROM dbo.SAZMAN
	WHERE OPTIONSS IS NOT NULL;

	DECLARE @InvoiceBase FLOAT;
	DECLARE @SumMablk FLOAT = 0, @HeadTakhfif FLOAT = 0, @HeadMbaa FLOAT = 0;

	SELECT @SumMablk = SUM(ISNULL(MABL_K, 0))
	FROM dbo.INVO_LST
	WHERE NUMBER = @NUMBER AND TAG = @TAG
		  AND (@TAG <> 24 OR ISNULL(ANBAR, 0) <> 0);

	-- تخفیف و ارزش افزوده روی سربرگ «فاکتور فروش» (TAG = 13) می‌نشیند، نه روی سربرگ
	-- «حواله» (TAG = 2)؛ صدور سند هم از همان سطر می‌خواند. اگر سطر ۱۳ نبود (مسیرهای
	-- دیگر یا داده‌ی قدیمی)، سربرگ خودِ همین تگ ملاک است.
	SELECT TOP (1) @HeadTakhfif = ISNULL(TAKHFIF, 0), @HeadMbaa = ISNULL(MBAA, 0)
	FROM dbo.HEAD_LST
	WHERE NUMBER = @NUMBER
		  AND TAG = CASE WHEN @TAG = 2 THEN 13 WHEN @TAG = 24 THEN 25 ELSE @TAG END;

	IF @@ROWCOUNT = 0
		SELECT TOP (1) @HeadTakhfif = ISNULL(TAKHFIF, 0), @HeadMbaa = ISNULL(MBAA, 0)
		FROM dbo.HEAD_LST
		WHERE NUMBER = @NUMBER AND TAG = @TAG;

	SET @InvoiceBase = ISNULL(@SumMablk, 0) - @HeadTakhfif
					   + CASE WHEN @IncludeVat = 1 THEN @HeadMbaa ELSE 0 END;

	IF @NoPattern = 1
	BEGIN
		-- سطر بدون الگو: مبلغ = درصدِ همین سطر × مبنای فاکتور. همان قاعده‌ای که صدور
		-- سند و فرم فاکتور برای سطرهای بدون الگو اجرا می‌کنند.
		SET @Darsad = ISNULL(@RowDarsad, 0);
		SET @TotalPorsant = ROUND(@InvoiceBase * @Darsad / 100.0, 0);
		SET @TotalMablk = @InvoiceBase;
	END;
	ELSE
	BEGIN
		-- سطر دارای الگو: مبلغ = جمعِ سهمِ کالاهایی که در همین الگو نرخ دارند.
		-- گِردکردن ردیف‌به‌ردیف است، نه یک‌جا در انتها: صدور سند (GENSANADFROOSH) هم
		-- دقیقاً همین کار را می‌کند و گِردکردنِ یک‌جا چند ریال اختلاف می‌ساخت — همان چند
		-- ریالی که فاکتور را برای همیشه در فهرست «کنترل پورسانت فاکتور فروش» نگه می‌داشت.
		SELECT @TotalPorsant = SUM(ROUND((ISNULL(IL.MABL_K, 0) - ISNULL(IL.N_MOIN, 0)) * R.PORSANT / 100.0, 0)),
			   @TotalMablk = SUM(ISNULL(IL.MABL_K, 0) - ISNULL(IL.N_MOIN, 0))
		FROM dbo.INVO_LST AS IL
			INNER JOIN
			(
				-- سطر تکراری با نرخ یکسان → همان یک نرخ (نه دو برابر، که LEFT JOIN مستقیمِ
				-- قبلی می‌داد)؛ سطر تکراری با نرخ‌های ناهم‌خوان یا نرخِ خالی → «بدون نرخ»،
				-- چون معلوم نیست کدام درست است. COUNT(PORSANT) سطرهای NULL را نمی‌شمارد.
				SELECT CODE, MIN(PORSANT) AS PORSANT
				FROM dbo.VISITORS_PORSANT_KALA
				WHERE PORID = @PORID
				GROUP BY CODE
				HAVING COUNT(PORSANT) = COUNT(*) AND MIN(PORSANT) = MAX(PORSANT)
			) AS R
				ON R.CODE = IL.CODE
		WHERE IL.NUMBER = @NUMBER
			  AND IL.TAG = @TAG
			  AND (@TAG <> 24 OR ISNULL(IL.ANBAR, 0) <> 0)
			  AND ISNULL(IL.JAY, 0) = 0;

		SET @TotalPorsant = ISNULL(@TotalPorsant, 0);
		SET @TotalMablk = ISNULL(@TotalMablk, 0);

		-- الگو و درصد دستی دو روش جدا هستند؛ اقلام بدون نرخ سهمی ندارند.
		SET @Darsad = ISNULL(@RowDarsad, 0);
	END;

	-- ========== ۷. درج یا به‌روزرسانی نهایی با بررسی هوشمندانه STAT ==========

	-- ابتدا بررسی می‌کنیم که آیا رکوردی با مبلغ ثابت (STAT=1) از قبل وجود دارد
	IF EXISTS
	(
		SELECT 1
		FROM dbo.VISITOR_DTL
		WHERE NUMBER = @NUMBER
			  AND TAG = @TAG
			  AND CUST_NO = @VisitorID
			  AND STAT = 1
	)
	BEGIN
		-- اگر وجود داشت، از به‌روزرسانی صرف نظر کرده و هشدار می‌دهیم
		PRINT N'هشدار: به‌روزرسانی انجام نشد. مبلغ پورسانت برای این فاکتور به صورت ثابت ثبت شده و قابل تغییر خودکار نیست.';
		UPDATE dbo.VISITOR_DTL
		SET LOG = ISNULL(@LOG, N'هشدار: به‌روزرسانی انجام نشد. مبلغ پورسانت برای این فاکتور به صورت ثابت ثبت شده و قابل تغییر خودکار نیست.')
		WHERE NUMBER = @NUMBER AND TAG = @TAG AND CUST_NO = @VisitorID AND STAT = 1;
	END;
	ELSE
	BEGIN
		-- ========== ۷.۱ محافظ برابرِ دوبل‌شدنِ پورسانت ==========
		-- اگر سطرِ خودِ همین ویزیتور روی این فاکتور هنوز نیست (یعنی الان قرار است یک سطرِ *تازه*
		-- اضافه شود، نه بازمحاسبه‌ی سطرِ موجودش) ولی برای شخصِ دیگری از قبل پورسانتِ واقعی
		-- (مبلغ یا درصدِ غیرصفر) ثبت شده — چه دستیِ کاربر باشد چه محاسبه‌ی قبلی — افزودنِ خودکارِ
		-- یک نفرِ دیگر یعنی این فاکتور به‌جای یک نفر به دو نفر پورسانت می‌دهد، بدون این‌که کسی متوجه
		-- شود. سناریوی واقعی: فاکتورِ دو ماه پیش که همان لحظه دوباره ذخیره می‌شود.
		-- به‌جای درجِ خاموشِ مبلغ، سطر با مبلغِ صفر و پیامِ هشدار (که همین حالا در ستونِ توضیح/لاگِ
		-- فرم دیده می‌شود) درج/به‌روز می‌شود؛ خودِ ویزیتورِ درست معلوم می‌ماند ولی تصمیمِ نهایی
		-- (آیا واقعاً باید هر دو نفر پورسانت بگیرند؟) با کاربر است، نه با این رویه.
		-- این چک باید در *هر* اجرا انجام شود، نه فقط وقتیِ سطرِ ویزیتور هنوز وجود ندارد؛
		-- وگرنه ذخیره‌ی دوم همان فاکتور (سطرِ صفرِ هشدار از دفعه‌ی قبل موجود است) از این محافظ رد
		-- می‌شد و مسیرِ معمولیِ پایین، صفر را با مبلغِ واقعی جایگزین می‌کرد — یعنی دقیقاً همان
		-- دوبل‌شدنِ خاموش که قرار بود جلویش گرفته شود، فقط با یک ذخیره‌ی اضافه.
		DECLARE @ConflictCust NVARCHAR(40);
		SELECT TOP (1) @ConflictCust = CUST_NO
		FROM dbo.VISITOR_DTL
		WHERE NUMBER = @NUMBER
			  AND TAG = @TAG
			  AND CUST_NO <> @VisitorID
			  AND (ISNULL(PURSANT, 0) <> 0 OR ISNULL(DARSAD, 0) <> 0);

		IF @ConflictCust IS NOT NULL
		BEGIN
			-- TOP (1) عمداً اضافه شد: اگر به‌خاطر داده‌ی قدیمیِ ناهنجار (پیش از این تغییرات) بیش از یک
			-- سطر برای همین (NUMBER,TAG,CUST_NO) وجود داشته باشد، ساب‌کوئریِ اسکالر بدونِ TOP (1)
			-- با خطای Subquery returned more than 1 value کلِ اجرای رویه را متوقف می‌کرد.
			DECLARE @ExistingPursant FLOAT = (SELECT TOP (1) PURSANT FROM dbo.VISITOR_DTL WHERE NUMBER = @NUMBER AND TAG = @TAG AND CUST_NO = @VisitorID);
			DECLARE @ExistingDarsad  FLOAT = (SELECT TOP (1) DARSAD  FROM dbo.VISITOR_DTL WHERE NUMBER = @NUMBER AND TAG = @TAG AND CUST_NO = @VisitorID);

			IF ISNULL(@ExistingPursant, 0) <> 0 OR ISNULL(@ExistingDarsad, 0) <> 0
			BEGIN
				-- کاربر خودش قبلاً روی همین سطر دستی مبلغ/درصد وارد کرده — یعنی هشدارِ قبلی را دیده
				-- و آگاهانه پذیرفته که هر دو نفر پورسانت بگیرند. دست‌نخورده می‌ماند؛ محاسبه‌ی خودکار
				-- روی آن سوار نمی‌شود، فقط پیام برای شفافیت به‌روز می‌شود.
				PRINT N'توجه: پورسانتِ دستیِ ' + @VisitorID + N' کنارِ پورسانتِ ' + @ConflictCust + N' نگه داشته شد و بازمحاسبه نشد.';
				UPDATE dbo.VISITOR_DTL
				SET LOG = N'توجه: این مبلغ/درصد کنارِ پورسانتِ ' + @ConflictCust + N' نگه داشته شده و خودکار بازمحاسبه نمی‌شود؛ اگر اشتباه است دستی اصلاح کنید.'
				WHERE NUMBER = @NUMBER AND TAG = @TAG AND CUST_NO = @VisitorID;
			END
			ELSE
			BEGIN
				DECLARE @ConflictMsg NVARCHAR(500) = N'هشدار: پورسانتِ واقعی برای شخصِ دیگری (' + @ConflictCust
					+ N') قبلاً روی این فاکتور ثبت شده است. ویزیتورِ مسیرِ این مشتری (' + @VisitorID
					+ N') شناسایی شد، ولی برای جلوگیری از دوبل‌شدنِ ناخواسته‌ی پورسانت، مبلغش صفر ماند. '
					+ N'اگر واقعاً هر دو نفر باید پورسانت بگیرند، مبلغ/درصدِ این سطر را دستی وارد کنید.';

				PRINT @ConflictMsg;

				UPDATE dbo.VISITOR_DTL
				SET LOG = @ConflictMsg, TOZIH = @TOZIH_SAFE
				WHERE NUMBER = @NUMBER AND TAG = @TAG AND CUST_NO = @VisitorID;

				IF @@ROWCOUNT = 0
					INSERT INTO dbo.VISITOR_DTL (NUMBER, TAG, CUST_NO, DARSAD, PURSANT, PORID, STAT, TOZIH, LOG)
					VALUES (@NUMBER, @TAG, @VisitorID, 0, 0, NULL, 0, @TOZIH_SAFE, @ConflictMsg);
			END;

			RETURN;
		END;

		-- اگر مبلغ ثابت نبود و تعارضی هم نبود، عملیات به‌روزرسانی یا درج را انجام می‌دهیم
		-- @TotalPorsant از قبل ردیف‌به‌ردیف گِرد شده است
		UPDATE dbo.VISITOR_DTL
		SET PURSANT = @TotalPorsant,
			DARSAD = @Darsad,
			PORID = @PORID,
			LOG = @LOG_SAFE,
			TOZIH = @TOZIH_SAFE
		WHERE NUMBER = @NUMBER
			  AND TAG = @TAG
			  AND CUST_NO = @VisitorID;

		IF @@ROWCOUNT = 0
		BEGIN
			INSERT INTO dbo.VISITOR_DTL
			(
				NUMBER,
				TAG,
				CUST_NO,
				DARSAD,
				PURSANT,
				PORID,
				STAT,
				TOZIH,
				LOG
			)
			VALUES
			(@NUMBER, @TAG, @VisitorID, @Darsad, @TotalPorsant, @PORID, 0, @TOZIH_SAFE, @LOG_SAFE);
		END;

		-- فقط در صورتی که عملیات انجام شده باشد، پیام موفقیت را نمایش می‌دهیم
		PRINT N'محاسبه پورسانت با موفقیت برای شماره سند: ' + CAST(CAST(@NUMBER AS BIGINT) AS VARCHAR) + N' و ویزیتور: '
			  + @VisitorID + N' انجام شد.';
		PRINT N'روش شناسایی/تایید: ' + ISNULL(@IdentificationMethod, N'نامشخص');
		PRINT N'مبلغ مشمول الگو (Mablk): ' + CAST(ISNULL(@TotalMablk, 0) AS VARCHAR);
		PRINT N'مبنای کل فاکتور (Base): ' + CAST(ISNULL(@InvoiceBase, 0) AS VARCHAR);
		PRINT N'پورسانت کل (Porsant): ' + CAST(ISNULL(@TotalPorsant, 0) AS VARCHAR);
		PRINT N'درصد نهایی (Darsad): ' + CAST(ISNULL(@Darsad, 0) AS VARCHAR);
	END;
END;
";
                        //تقسیم روی خطِ مستقلِ GO. الگوی قبلی فقط با پایان‌خطِ ویندوزی (CRLF) کار می‌کرد و روی
                        //چک‌اوتِ LF کلِ اسکریپت یک Batch می‌شد و چون CREATE OR ALTER FUNCTION باید اولین دستور
                        //Batch باشد، بی‌صدا (داخل catch) شکست می‌خورد و توابع اصلاً ساخته نمی‌شدند.
                        var commands = System.Text.RegularExpressions.Regex.Split(
                            sqlscript, @"^[ \t]*GO[ \t]*;?[ \t]*\r?$",
                            System.Text.RegularExpressions.RegexOptions.Multiline |
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        foreach (var cmdText in commands)
                        {
                            if (!string.IsNullOrWhiteSpace(cmdText))
                            {
                                try { ExecuteMigration(db, cmdText); } catch { }
                            }
                        }
                    }



                    //Super Fast Index for Automation MAIN
                    try { ExecuteMigration(db, $@"
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.TASKS') AND name=N'IX_TASKS_Status1')
CREATE NONCLUSTERED INDEX IX_TASKS_Status1
									ON dbo.TASKS (STATUS, IDNUM)          -- برای فیلتر و ORDER BY
									INCLUDE (GR, PERSONEL, TASK, PERIORITY, STDATE, STTIME,
									         ENDATE, ENTIME, USERNAME, COMP_COD, SUMTIME,
									          ss, skid, num, tg, CTIM, USERCO, SEE)
"); } catch { }


                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.VISITOR_DTL ADD LOG NVARCHAR(4000) NULL"); } catch { }


                    //محاسبه/بازسازی پورسانت ویزیتور فاکتور فروش — پشتوانه‌ی پنجره‌ی «کنترل پورسانت فاکتور فروش»
                    //قاعده عیناً همان چیزی است که CL_HESABDARI_AUTO_BAZ.GENSANADFROOSH موقع صدور سند اجرا می‌کند:
                    //سطر مبلغ‌ثابت (STAT=1) هرگز فهرست/تغییر نمی‌شود؛ سطر دارای الگو (PORID) از جمع نرخ
                    //تک‌تک کالاهای دارای نرخ در آن الگو ساخته می‌شود؛ سطر بدون الگو از درصد × مبنای فاکتور.
                    //CREATE OR ALTER از SQL Server 2016 SP1 به بعد است و روی 2008 R2 خطای نحوی می‌دهد
                    //این بلوک روی هر لاگینِ هر کاربر اجرا می‌شود؛ مثل بقیه‌ی این فایل باید try/catch باشد
                    //تا یک خطای احتمالی اینجا کل زنجیره‌ی مهاجرتِ لاگین را نخواباند.
                    try
                    {
                        ExecuteMigration(db, @"IF OBJECT_ID(N'dbo.RecalcVisitorPorsant_ByDarsad', N'P') IS NOT NULL
                                         PRINT N'Preserving RecalcVisitorPorsant_ByDarsad for CREATE OR ALTER'");
                    }
                    catch { }

                    try
                    {
                        ExecuteMigration(db, @"CREATE OR ALTER PROCEDURE dbo.RecalcVisitorPorsant_ByDarsad
    @NUMBER       FLOAT  = NULL,   -- شماره فاکتور؛ NULL یعنی همه فاکتورها
    @TAG          FLOAT  = 2,      -- نوع سند؛ 2 = فاکتور فروش، NULL یعنی همه
    @FromDate     BIGINT = NULL,   -- تاریخ شمسی ۸ رقمی، مثلا 14050101
    @ToDate       BIGINT = NULL,
    @PREVIEW_ONLY BIT    = 1       -- پیش‌فرض: فقط لیست مغایرت‌ها، بدون هیچ تغییری
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    -- گزینه شماره ۶۲ تنظیمات سازمان: اگر «5» باشد، ارزش افزوده هم جزو مبنای پورسانتِ سطرهای بدون‌الگو است
    DECLARE @IncludeVat BIT = 0;
    SELECT TOP (1) @IncludeVat = CASE WHEN SUBSTRING(OPTIONSS, 62, 1) = N'5' THEN 1 ELSE 0 END
    FROM dbo.SAZMAN
    WHERE OPTIONSS IS NOT NULL;

    ;WITH BASE AS
    (
        -- مبنای فاکتور برای سطرهای بدون‌الگو: SUM(MABL_K) - TAKHFIF [+ MBAA اگر گزینه ۶۲ فعال باشد]
        SELECT NUMBER, TAG, SUM(ISNULL(MABL_K, 0)) AS SUM_MABL_K
        FROM dbo.INVO_LST
        GROUP BY NUMBER, TAG
    ),
    PATTERN AS
    (
        -- برای هر سطر دارای الگو: جمعِ سهمِ کالاهایی که در همان الگو نرخ دارند؛ کالای بدون نرخ سهمی نمی‌دهد
        SELECT vd.ID,
               SUM(ROUND((ISNULL(il.MABL_K, 0) - ISNULL(il.N_MOIN, 0)) * vpk.PORSANT / 100.0, 0)) AS PATTERN_AMOUNT,
               SUM(ISNULL(il.MABL_K, 0) - ISNULL(il.N_MOIN, 0)) AS PATTERN_MBK
        FROM dbo.VISITOR_DTL AS vd
            INNER JOIN dbo.INVO_LST AS il
                ON il.NUMBER = vd.NUMBER AND il.TAG = vd.TAG
            INNER JOIN dbo.VISITORS_PORSANT_KALA AS vpk
                ON vpk.CODE = il.CODE AND vpk.PORID = vd.PORID
        WHERE vd.PORID IS NOT NULL
        GROUP BY vd.ID
    )
    SELECT vd.ID,
           vd.NUMBER,
           vd.TAG,
           vd.CUST_NO,
           h.DATE_N,
           chv.NAME AS CUST_NAME,
           vd.PORID,
           CAST(CASE WHEN vd.PORID IS NOT NULL THEN 1 ELSE 0 END AS BIT) AS HAS_PATTERN,
           vd.DARSAD,
           ISNULL(vd.PURSANT, 0) AS OLD_PURSANT,
           CASE
               WHEN vd.PORID IS NOT NULL THEN ISNULL(p.PATTERN_AMOUNT, 0)
               ELSE ROUND(ISNULL(vd.DARSAD, 0) / 100.0
                          * (ISNULL(b.SUM_MABL_K, 0) - ISNULL(h.TAKHFIF, 0)
                             + CASE WHEN @IncludeVat = 1 THEN ISNULL(h.MBAA, 0) ELSE 0 END), 0)
           END AS NEW_PURSANT,
           CASE
               WHEN vd.PORID IS NOT NULL THEN NULL
               ELSE ISNULL(b.SUM_MABL_K, 0) - ISNULL(h.TAKHFIF, 0)
                    + CASE WHEN @IncludeVat = 1 THEN ISNULL(h.MBAA, 0) ELSE 0 END
           END AS NET_BASE,
           p.PATTERN_AMOUNT,
           CASE
               WHEN vd.PORID IS NOT NULL AND p.PATTERN_MBK IS NULL
                   THEN N'این ویزیتور برای هیچ‌کدام از کالاهای این فاکتور در این الگو نرخ ندارد'
               ELSE NULL
           END AS WARNING
    INTO #FIX
    FROM dbo.VISITOR_DTL AS vd
        INNER JOIN dbo.HEAD_LST AS h
            ON h.NUMBER = vd.NUMBER AND h.TAG = vd.TAG
        LEFT JOIN BASE AS b
            ON b.NUMBER = vd.NUMBER AND b.TAG = vd.TAG
        LEFT JOIN PATTERN AS p
            ON p.ID = vd.ID
        LEFT JOIN dbo.CUST_HESAB AS chv
            ON chv.hes = vd.CUST_NO
    WHERE ISNULL(vd.STAT, 0) = 0          -- سطرهای «مبلغ ثابت» هرگز دست نمی‌خورند و فهرست نمی‌شوند
          AND (@NUMBER IS NULL OR vd.NUMBER = @NUMBER)
          AND (@TAG IS NULL OR vd.TAG = @TAG)
          AND (@FromDate IS NULL OR h.DATE_N >= @FromDate)
          AND (@ToDate IS NULL OR h.DATE_N <= @ToDate);

    -- فقط مغایرت‌های واقعی؛ اختلاف زیر یک ریال ناشی از تفاوت گِردکردن است
    DELETE FROM #FIX
    WHERE ABS(OLD_PURSANT - NEW_PURSANT) < 0.5;

    IF @PREVIEW_ONLY = 1
    BEGIN
        SELECT * FROM #FIX ORDER BY DATE_N, NUMBER;
        DROP TABLE #FIX;
        RETURN;
    END;

    BEGIN TRANSACTION;

    UPDATE vd
    SET vd.PURSANT = f.NEW_PURSANT
    FROM dbo.VISITOR_DTL AS vd
        INNER JOIN #FIX AS f
            ON f.ID = vd.ID;

    COMMIT TRANSACTION;

    -- شماره فاکتورهایی که واقعاً تغییر کردند؛ سمتِ C# باید سند حسابداری همین فاکتورها را دوباره صادر کند
    SELECT DISTINCT NUMBER, TAG FROM #FIX;

    DROP TABLE #FIX;
END");
                    }
                    catch { }


                    try { ExecuteMigration(db, $@"CREATE OR ALTER FUNCTION dbo.Getusersemat
									(
									    @usid INT,
									    @fld NVARCHAR(50)
									)
									RETURNS NVARCHAR(100)
									AS
									BEGIN
									    DECLARE @ret NVARCHAR(100)
									
									    SELECT @ret = 
									        CASE 
									            WHEN ISNULL(
									                CASE @fld
									                    WHEN 'FFR_FROOSHTX' THEN FFR_FROOSHTX
									                    WHEN 'FFR_HESABTX'  THEN FFR_HESABTX
									                    WHEN 'FFR_MODIRTX'  THEN FFR_MODIRTX
									                END, ''
									            ) <> '' THEN 
									                CASE @fld
									                    WHEN 'FFR_FROOSHTX' THEN FFR_FROOSHTX
									                    WHEN 'FFR_HESABTX'  THEN FFR_HESABTX
									                    WHEN 'FFR_MODIRTX'  THEN FFR_MODIRTX
									                END
									            ELSE 
									                CASE @fld
									                    WHEN 'FFR_FROOSHTX' THEN N'فروش'
									                    WHEN 'FFR_HESABTX'  THEN N'حسابداري'
									                    WHEN 'FFR_MODIRTX'  THEN N'مدير عامل'
									                    ELSE N''
									                END
									        END
									    FROM SIGN
									    WHERE USERCO = @usid
									
									    RETURN ISNULL(@ret, N'')
									END"); } catch { }

                    try { ExecuteMigration(db, $@"CREATE OR ALTER FUNCTION dbo.GETUSERHES
									(
									    @US INT
									)
									RETURNS NVARCHAR(50)
									AS
									BEGIN
									    DECLARE @hes NVARCHAR(50)
									    SELECT @hes = hes FROM dbo.SALA_DTL WHERE idd = @US
									    RETURN ISNULL(@hes, '')
									END"); } catch { }

                    try { ExecuteMigration(db, $@"CREATE OR ALTER FUNCTION dbo.GETHESNAME
									(
									    @HES NVARCHAR(50)
									)
									RETURNS NVARCHAR(100)
									AS
									BEGIN
									    DECLARE @name NVARCHAR(100)
									    SELECT TOP 1 @name = NAME FROM dbo.CUST_HESAB WHERE hes = @HES
									    RETURN ISNULL(@name, '')
									END"); } catch { }

                    try { ExecuteMigration(db, $@"CREATE OR ALTER FUNCTION [dbo].[SplitInts]
									(
									    @List NVARCHAR(MAX),
									    @Delimiter CHAR(1)
									)
									RETURNS @Table TABLE (Number INT)
									AS
									BEGIN
									    DECLARE @Value NVARCHAR(100)
									    WHILE CHARINDEX(@Delimiter, @List) > 0
									    BEGIN
									        SET @Value = LTRIM(RTRIM(SUBSTRING(@List, 1, CHARINDEX(@Delimiter, @List) - 1)))
									        INSERT INTO @Table (Number) VALUES (CAST(@Value AS INT))
									        SET @List = SUBSTRING(@List, CHARINDEX(@Delimiter, @List) + 1, LEN(@List))
									    END
									    IF LTRIM(RTRIM(@List)) <> ''
									        INSERT INTO @Table (Number) VALUES (CAST(@List AS INT))
									    RETURN
									END
									"); } catch { }

                    // MOGHA_ANBAR is installed once, with its final definition below.


                    //SELECT * FROM dbo.VISITOR_DTL_KALA(0, 99991230, N'%')WHERE DEPATMAN = 20;
                    try { ExecuteMigration(db, $@"ALTER FUNCTION dbo.VISITOR_DTL_KALA
									(
									    @dt1 bigint,
									    @dt2 bigint,
									    @visitor nvarchar(40)
									)
									RETURNS TABLE
									AS
									RETURN
									(
									    SELECT TOP (100) PERCENT
									           il.CODE,
									           SUM(il.MEGHk)                 AS MEGHk,
									           SUM(il.MABL_K)               AS MABL_K,
									           SUM(il.IMBAA)                AS IMBAA,
									           SUM(il.N_MOIN)               AS N_MOIN,
									           sd.NAME                      AS kala,
									           ch.NAME                      AS VISITOR,
									           vd.CUST_NO,
									           SUM(il.MEGH_MAR)             AS MEGH_MAR,
									           SUM(il.MEGH_MAR * il.MABL)   AS MABMAR,
									           SUM(il.MABL_K - il.MEGH_MAR * il.MABL + il.IMBAA - il.N_MOIN) AS GHABEL,
									           ch.ADDRESS,
									           ch.TEL,
									           ch.TOZIH,
									           ch.MOBILE,
									           sd.MENUIT,
									           hl.DEPATMAN                  -- ⭐️ ستون جدید
									    FROM   dbo.HEAD_LST        AS hl
									           INNER JOIN dbo.INVO_LST   AS il ON hl.NUMBER = il.NUMBER AND hl.TAG = il.TAG
									           INNER JOIN dbo.VISITOR_DTL AS vd ON hl.NUMBER = vd.NUMBER AND hl.TAG = vd.TAG
									           INNER JOIN dbo.STUF_DEF    AS sd ON il.CODE   = sd.CODE
									           INNER JOIN dbo.TCOD_VAHEDS AS tv ON il.VAHED_K = tv.CODE
									           INNER JOIN dbo.CUST_HESAB  AS ch ON vd.CUST_NO = ch.hes
									    WHERE  hl.DATE_N BETWEEN @dt1 AND @dt2
									      AND  hl.TAG = 2
									    GROUP BY
									           il.CODE, sd.NAME, ch.NAME, vd.CUST_NO,
									           ch.ADDRESS, ch.TEL, ch.TOZIH, ch.MOBILE,
									           sd.MENUIT, hl.DEPATMAN       -- ⭐️ در GROUP BY هم اضافه شود
									    HAVING vd.CUST_NO LIKE @visitor
									)"); } catch { }

                    //تنظیمات عمومی بیشتر
                    try { ExecuteMigration(db, @"
IF OBJECT_ID(N'dbo.GENERAL_OPTIONS',N'U') IS NULL
BEGIN
CREATE TABLE [dbo].[GENERAL_OPTIONS] (
								       [OptionName]  NVARCHAR(100) PRIMARY KEY NOT NULL,
								       [OptionValue] NVARCHAR(500) NULL,
								       [Description] NVARCHAR(1000) NULL,
								       [LastUpdated] DATETIME DEFAULT GETDATE()
				
								   );
END;
"); } catch { }

                    //اضافه کردن ستون CRT (تاریخ ایجاد) به GENERAL_OPTIONS
                    try { ExecuteMigration(db, @"IF COL_LENGTH(N'dbo.GENERAL_OPTIONS',N'CRT') IS NULL
                                   ALTER TABLE [dbo].[GENERAL_OPTIONS]
                                   ADD [CRT] DATETIME NULL
                                   CONSTRAINT [DF__GENERAL_OPT__CRT__2C3B9588] DEFAULT (GETDATE());"); } catch { }
                    //اضافه کردن ستون UID (کد کاربر) به GENERAL_OPTIONS برای تنظیمات per-user
                    try { ExecuteMigration(db, @"IF COL_LENGTH(N'dbo.GENERAL_OPTIONS',N'UID') IS NULL
                                   ALTER TABLE [dbo].[GENERAL_OPTIONS]
                                   ADD [UID] bigint NULL;"); } catch { }



                    //باز گردانی اصلاحیه اشتباه برای این تابع , برش میگردونیم به چیزی که قبلا بود مثل اکسس
                    try { ExecuteMigration(db, @"ALTER FUNCTION [dbo].[Q_BEDEHBESTANHA_SUB]
								   (@DT bigint)
									RETURNS TABLE
									AS
									RETURN ( SELECT     dbo.DEED_DTL.HES_K, dbo.DEED_DTL.HES_M, dbo.DEED_DTL.HES_T, SUM(dbo.DEED_DTL.BED) AS SumOfBED, SUM(dbo.DEED_DTL.BES) 
									                      AS SumOfBES, SUM(dbo.DEED_DTL.BED - dbo.DEED_DTL.BES) AS BEDBES, dbo.TOTA_HES.NAME, dbo.DETA_HES.NAME AS MOIN, 
									                      dbo.TDETA_HES.NAME AS TAFZIL, dbo.TDETA_HES.ADDRESS, dbo.TDETA_HES.TEL, dbo.TDETA_HES.CODE_E, dbo.TDETA_HES.TOZIH, 
									                      dbo.DEED_DTL.HES, dbo.TDETA_HES.ECODE, dbo.TDETA_HES.CUST_COD, dbo.TDETA_HES.ROUTE_NAME, dbo.DEED_DTL.HES_T2, 
									                      dbo.DEED_DTL.HES_T3, dbo.DEED_DTL.HES_T4
									FROM         dbo.TOTA_HES INNER JOIN
									                      dbo.DETA_HES INNER JOIN
									                      dbo.TDETA_HES ON dbo.DETA_HES.NUMBER = dbo.TDETA_HES.NUMBER AND dbo.DETA_HES.N_KOL = dbo.TDETA_HES.N_KOL INNER JOIN
									                      dbo.DEED_HED INNER JOIN
									                      dbo.DEED_DTL ON dbo.DEED_HED.N_S = dbo.DEED_DTL.N_S ON dbo.TDETA_HES.TNUMBER = dbo.DEED_DTL.HES_T AND 
									                      dbo.TDETA_HES.NUMBER = dbo.DEED_DTL.HES_M AND dbo.TDETA_HES.N_KOL = dbo.DEED_DTL.HES_K ON 
									                      dbo.TOTA_HES.NUMBER = dbo.DETA_HES.N_KOL
									WHERE     (dbo.DEED_HED.DATE_S <= @DT)
									GROUP BY dbo.DEED_DTL.HES_K, dbo.DEED_DTL.HES_M, dbo.DEED_DTL.HES_T, dbo.TOTA_HES.NAME, dbo.DETA_HES.NAME, dbo.TDETA_HES.NAME, 
									                      dbo.TDETA_HES.ADDRESS, dbo.TDETA_HES.TEL, dbo.TDETA_HES.CODE_E, dbo.TDETA_HES.TOZIH, dbo.DEED_DTL.HES, dbo.TDETA_HES.ECODE, 
									                      dbo.TDETA_HES.CUST_COD, dbo.TDETA_HES.ROUTE_NAME, dbo.DEED_DTL.HES_T2, dbo.DEED_DTL.HES_T3, dbo.DEED_DTL.HES_T4
									HAVING      (SUM(dbo.DEED_DTL.BED - dbo.DEED_DTL.BES) <> 0) )"); } catch { }


                    //حالا تابع جدیدی که شامل صفر ها هم برای لیست بدهکاران وبستاناکران میشود :
                    try
                    {
                        // 1. ساختن تابع جدید با نام متفاوت که منطق اصلی و هر دو پارامتر را دارد
                        // (ابتدا چک میکنیم اگر وجود نداشت ساخته شود، سپس آلتر شود یا دراپ و کریت شود)
                        // برای سادگی در SQL 2008، فرض بر ایجاد تابع جدید است:

                        // اگر تابع جدید قبلا وجود دارد آن را حذف کن تا دوباره بسازیم
                        ExecuteMigration(db, "IF OBJECT_ID('dbo.Q_BEDEHBESTANHA_FULL') IS NOT NULL PRINT N'Preserving Q_BEDEHBESTANHA_FULL for CREATE OR ALTER'");

                        ExecuteMigration(db, @"
								CREATE OR ALTER FUNCTION [dbo].[Q_BEDEHBESTANHA_FULL]
								(
								    @DT bigint,
								    @IncludeZero bit = 0
								)
								RETURNS TABLE
								AS
								RETURN
								(
								    SELECT
								        dbo.DEED_DTL.HES_K,
								        dbo.DEED_DTL.HES_M,
								        dbo.DEED_DTL.HES_T,
								        SUM(dbo.DEED_DTL.BED) AS SumOfBED,
								        SUM(dbo.DEED_DTL.BES) AS SumOfBES,
								        SUM(dbo.DEED_DTL.BED - dbo.DEED_DTL.BES) AS BEDBES,
								        dbo.TOTA_HES.NAME,
								        dbo.DETA_HES.NAME AS MOIN,
								        dbo.TDETA_HES.NAME AS TAFZIL,
								        dbo.TDETA_HES.ADDRESS,
								        dbo.TDETA_HES.TEL,
								        dbo.TDETA_HES.CODE_E,
								        dbo.TDETA_HES.TOZIH,
								        dbo.DEED_DTL.HES,
								        dbo.TDETA_HES.ECODE,
								        dbo.TDETA_HES.CUST_COD,
								        dbo.TDETA_HES.ROUTE_NAME,
								        dbo.DEED_DTL.HES_T2,
								        dbo.DEED_DTL.HES_T3,
								        dbo.DEED_DTL.HES_T4
								    FROM dbo.TOTA_HES
								    INNER JOIN dbo.DETA_HES
								        INNER JOIN dbo.TDETA_HES
								            ON dbo.DETA_HES.NUMBER = dbo.TDETA_HES.NUMBER
								           AND dbo.DETA_HES.N_KOL  = dbo.TDETA_HES.N_KOL
								        INNER JOIN dbo.DEED_HED
								            INNER JOIN dbo.DEED_DTL
								                ON dbo.DEED_HED.N_S = dbo.DEED_DTL.N_S
								            ON dbo.TDETA_HES.TNUMBER = dbo.DEED_DTL.HES_T
								           AND dbo.TDETA_HES.NUMBER  = dbo.DEED_DTL.HES_M
								           AND dbo.TDETA_HES.N_KOL   = dbo.DEED_DTL.HES_K
								        ON dbo.TOTA_HES.NUMBER = dbo.DETA_HES.N_KOL
								    WHERE dbo.DEED_HED.DATE_S <= @DT
								    GROUP BY
								        dbo.DEED_DTL.HES_K, dbo.DEED_DTL.HES_M, dbo.DEED_DTL.HES_T,
								        dbo.TOTA_HES.NAME, dbo.DETA_HES.NAME, dbo.TDETA_HES.NAME,
								        dbo.TDETA_HES.ADDRESS, dbo.TDETA_HES.TEL, dbo.TDETA_HES.CODE_E,
								        dbo.TDETA_HES.TOZIH, dbo.DEED_DTL.HES, dbo.TDETA_HES.ECODE,
								        dbo.TDETA_HES.CUST_COD, dbo.TDETA_HES.ROUTE_NAME,
								        dbo.DEED_DTL.HES_T2, dbo.DEED_DTL.HES_T3, dbo.DEED_DTL.HES_T4
								    HAVING
								        (@IncludeZero = 1) OR (SUM(dbo.DEED_DTL.BED - dbo.DEED_DTL.BES) <> 0)
								)");

                    }
                    catch { }

                    //اتوماسیون
                    try { ExecuteMigration(db, @"
IF COL_LENGTH(N'dbo.MESAGEP',N'SNOOZE_COUNT') IS NULL
ALTER TABLE dbo.MESAGEP ADD SNOOZE_COUNT INT DEFAULT 0;
IF COL_LENGTH(N'dbo.MESAGEP',N'LAST_NOTIFY_TIME') IS NULL
ALTER TABLE dbo.MESAGEP ADD LAST_NOTIFY_TIME DATETIME NULL;
"); } catch { }

                    //مرکز هزینه
                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.TCOD_MARKAZHAZ ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { }

                    //ایجاد فرمول ساخت سطر
                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.DTL_MANF ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { }


                    //دفتر چک افزایش فضای نام حساب پرداختی
                    try { ExecuteMigration(db, $@"ALTER TABLE [dbo].[PAY_GETP] ALTER COLUMN [NAME_TAH] NVARCHAR(200) NULL"); } catch { }
                    try { ExecuteMigration(db, $@"ALTER TABLE [dbo].[PAY_GETP] ALTER COLUMN [N_HESAB] NVARCHAR(200) NULL"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE [dbo].[PAY_GETP] ALTER COLUMN [SHOBEH] NVARCHAR(50) NULL"); } catch { }
                    try { ExecuteMigration(db, $@"ALTER TABLE [dbo].[PAY_GETD] ALTER COLUMN [SHOBEH] NVARCHAR(50) NULL"); } catch { }

                    // ============================================================================
                    // بررسی و حذف رزرو قطعی پیش‌فاکتورهایی که زمان رزرو آن‌ها منقضی شده است (96 ساعت) : فقط برای رزرو عادی یعنی HEAD_LST.TAMIR = 1 || HEAD_LST_LOG.RESERVED = 1
                    // ============================================================================
                    if (isCustomCall) //برای اینکه با اطلاع و خواست کاربر این اجرا شود و نه خودکار در آپدیت
                    {
                        // 1. حذف پروسیجر در صورت وجود
                        try
                        {
                            ExecuteMigration(db, @"
                        IF OBJECT_ID(N'[dbo].[sp_CheckReservationTimeout]', N'P') IS NOT NULL
                        BEGIN
                            PRINT N'Preserving sp_CheckReservationTimeout for CREATE OR ALTER';
                        END");
                        }
                        catch { }
                        // 2. ایجاد پروسیجر بررسی تایم‌اوت رزرو
                        try
                        {
                            ExecuteMigration(db, @"
                        CREATE OR ALTER PROCEDURE [dbo].[sp_CheckReservationTimeout]
                        AS
                        BEGIN
                            SET NOCOUNT ON;
                            SET XACT_ABORT ON;
                            SET LOCK_TIMEOUT 5000;
                            DECLARE @OutputLog TABLE (NUMBER FLOAT);
                            BEGIN TRY
                                BEGIN TRANSACTION;
                                ;WITH TargetReservations AS (
                                    SELECT h.NUMBER, h.TAMIR
                                    FROM dbo.HEAD_LST h
                                    WHERE h.TAG = 20
                                      AND h.TAMIR = 1
                                      AND EXISTS (
                                          SELECT 1
                                          FROM dbo.HEAD_LST_LOG l
                                          WHERE l.NUMBER = h.NUMBER
                                            AND l.TAGG = 20
                                            AND l.UP_DATE < DATEADD(HOUR, -96, GETDATE())
                                      )
                                )
                                UPDATE TargetReservations
                                SET TAMIR = 0
                                OUTPUT inserted.NUMBER INTO @OutputLog(NUMBER);
                                INSERT INTO dbo.HEAD_LST_LOG (UP_DATE, NUMBER, TAGG, RESERVED, UP_USER_NAME, FIELDNAME)
                                SELECT GETDATE(), NUMBER, 20, 0, 'Auto_Job', 'TIMEOUT_CANCELED'
                                FROM @OutputLog;
                                COMMIT TRANSACTION;
                            END TRY
                            BEGIN CATCH
                                IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
                                IF ERROR_NUMBER() = 1222
                                BEGIN
                                    PRINT 'Table is locked by another user. Skipping execution.';
                                END
                                ELSE
                                BEGIN
                                    DECLARE @Err NVARCHAR(MAX) = ERROR_MESSAGE();
                                    RAISERROR(@Err, 16, 1);
                                END
                            END CATCH
                        END");
                        }
                        catch { }
                        // SQL Agent jobs are global to the instance; preserve each database's job.
                        try { ReservationTimeoutJobScript(db); } catch { }
                    }

                    //تعریف پورسانت ویزیتور
                    try { ExecuteMigration(db, $@"ALTER TABLE dbo.VISITORS_PORSANT_KALA ADD ID BIGINT IDENTITY(1,1) NOT NULL"); } catch { }

                    if (false) //isCustomCall
                    {
                        //                  //این کار فشار زیادی روی SQL Server 2008 ایجاد میکنه و باعث کرش میشه !
                        //                  bool allSuccess = true;
                        //                  List<string> failedSections = new List<string>();

                        //                  // FIX: تعریف یک رشته تنظیمات استاندارد برای استفاده در تمام کوئری‌های حساس
                        //                  string setOptions = "SET ANSI_NULLS ON; SET ANSI_PADDING ON; SET ANSI_WARNINGS ON; SET ARITHABORT ON; SET CONCAT_NULL_YIELDS_NULL ON; SET QUOTED_IDENTIFIER ON; SET NUMERIC_ROUNDABORT OFF; ";

                        //                  #region Optimization_TDETA_HES_AND_TAXDTL
                        //                  // 1. Correct Index on TAXDTL
                        //                  try
                        //                  {
                        //                      // FIX: اضافه کردن تنظیمات به ابتدای کوئری
                        //                      db.Execute($@"
                        // {setOptions}
                        // CREATE NONCLUSTERED INDEX [IX_TAXDTL_Success_Number_Include] 
                        // ON [dbo].[TAXDTL] ([NUMBER], [TheSuccess]) 
                        // INCLUDE ([Taxid], [Inno]) 
                        // WHERE [TheSuccess] = 1");
                        //                  }
                        //                  catch { allSuccess = false; failedSections.Add("TAXDTL Index"); }

                        //                  // 2. Computed Columns: CLEANUP OLD "BAD" COLUMNS
                        //                  try
                        //                  {
                        //                      db.Execute(@$"
                        //	BEGIN
                        //	    IF EXISTS (SELECT * FROM sys.indexes WHERE name='IX_TDETA_HES_CUST_NO_CALC' AND object_id = OBJECT_ID('dbo.TDETA_HES')) DROP INDEX [IX_TDETA_HES_CUST_NO_CALC] ON [dbo].[TDETA_HES];
                        //	    IF EXISTS (SELECT * FROM sys.columns WHERE name='CUST_NO_CALC' AND object_id = OBJECT_ID('dbo.TDETA_HES')) ALTER TABLE [dbo].[TDETA_HES] DROP COLUMN [CUST_NO_CALC];
                        //	END
                        //	BEGIN
                        //	    IF EXISTS (SELECT * FROM sys.indexes WHERE name='IX_TDETA_HES2_CUST_NO_CALC' AND object_id = OBJECT_ID('dbo.TDETA_HES2')) DROP INDEX [IX_TDETA_HES2_CUST_NO_CALC] ON [dbo].[TDETA_HES2];
                        //	    IF EXISTS (SELECT * FROM sys.columns WHERE name='CUST_NO_CALC' AND object_id = OBJECT_ID('dbo.TDETA_HES2')) ALTER TABLE [dbo].[TDETA_HES2] DROP COLUMN [CUST_NO_CALC];
                        //	END
                        //	BEGIN
                        //	    IF EXISTS (SELECT * FROM sys.indexes WHERE name='IX_TDETA_HES3_CUST_NO_CALC' AND object_id = OBJECT_ID('dbo.TDETA_HES3')) DROP INDEX [IX_TDETA_HES3_CUST_NO_CALC] ON [dbo].[TDETA_HES3];
                        //	    IF EXISTS (SELECT * FROM sys.columns WHERE name='CUST_NO_CALC' AND object_id = OBJECT_ID('dbo.TDETA_HES3')) ALTER TABLE [dbo].[TDETA_HES3] DROP COLUMN [CUST_NO_CALC];
                        //	END
                        //	BEGIN
                        //	    IF EXISTS (SELECT * FROM sys.indexes WHERE name='IX_TDETA_HES4_CUST_NO_CALC' AND object_id = OBJECT_ID('dbo.TDETA_HES4')) DROP INDEX [IX_TDETA_HES4_CUST_NO_CALC] ON [dbo].[TDETA_HES4];
                        //	    IF EXISTS (SELECT * FROM sys.columns WHERE name='CUST_NO_CALC' AND object_id = OBJECT_ID('dbo.TDETA_HES4')) ALTER TABLE [dbo].[TDETA_HES4] DROP COLUMN [CUST_NO_CALC];
                        //	END");
                        //                  }
                        //                  catch { allSuccess = false; failedSections.Add("Cleanup Old Columns"); }

                        //                  // 3. Create Correct Computed Columns
                        //                  // TDETA_HES (Level 3)
                        //                  try
                        //                  {
                        //                      // FIX: اضافه کردن setOptions
                        //                      db.Execute($@"
                        //{setOptions}
                        //ALTER TABLE dbo.TDETA_HES ADD CUST_NO_CALC AS 
                        //(rtrim(CONVERT(nvarchar(30),[N_KOL],0)) + N'-' + rtrim(CONVERT(nvarchar(30),[NUMBER],0)) + N'-' + rtrim(CONVERT(nvarchar(30),[TNUMBER],0))) PERSISTED;");
                        //                  }
                        //                  catch (Exception ex) { allSuccess = false; failedSections.Add("ALTER TABLE dbo.TDETA_HES"); CL_LMethods.DoWriteMyLog("ALTER TABLE dbo.TDETA_HES", ex); }

                        //                  try
                        //                  {
                        //                      // FIX: اضافه کردن setOptions
                        //                      db.Execute($@"
                        //{setOptions}
                        //CREATE INDEX IX_TDETA_HES_CUST_NO_CALC ON dbo.TDETA_HES(CUST_NO_CALC);");
                        //                  }
                        //                  catch { allSuccess = false; failedSections.Add("ALTER TABLE dbo.IX_TDETA_HES_CUST_NO_CALC"); }

                        //                  // TDETA_HES2 (Level 4)
                        //                  try
                        //                  {
                        //                      // FIX: اضافه کردن setOptions
                        //                      db.Execute($@"
                        //{setOptions}
                        //ALTER TABLE dbo.TDETA_HES2 ADD CUST_NO_CALC AS 
                        //(rtrim(CONVERT(nvarchar(30),[N_KOL],0)) + N'-' + rtrim(CONVERT(nvarchar(30),[NUMBER],0)) + N'-' + rtrim(CONVERT(nvarchar(30),[TNUMBER],0)) + N'-' + rtrim(CONVERT(nvarchar(30),[TNUMBER2],0))) PERSISTED;");
                        //                  }
                        //                  catch { allSuccess = false; failedSections.Add("ALTER TABLE dbo.TDETA_HES2"); }
                        //                  try
                        //                  {
                        //                      // FIX: اضافه کردن setOptions
                        //                      db.Execute($@"
                        //{setOptions}
                        //CREATE INDEX IX_TDETA_HES2_CUST_NO_CALC ON dbo.TDETA_HES2(CUST_NO_CALC);");
                        //                  }
                        //                  catch { allSuccess = false; failedSections.Add("ALTER TABLE dbo.IX_TDETA_HES2_CUST_NO_CALC"); }

                        //                  // TDETA_HES3 (Level 5)
                        //                  try
                        //                  {
                        //                      // FIX: اضافه کردن setOptions
                        //                      db.Execute($@"
                        //{setOptions}
                        //ALTER TABLE dbo.TDETA_HES3 ADD CUST_NO_CALC AS 
                        //(rtrim(CONVERT(nvarchar(30),[N_KOL],0)) + N'-' + rtrim(CONVERT(nvarchar(30),[NUMBER],0)) + N'-' + rtrim(CONVERT(nvarchar(30),[TNUMBER],0)) + N'-' + rtrim(CONVERT(nvarchar(30),[TNUMBER2],0)) + N'-' + rtrim(CONVERT(nvarchar(30),[TNUMBER3],0))) PERSISTED;");
                        //                  }
                        //                  catch { allSuccess = false; failedSections.Add("ALTER TABLE dbo.TDETA_HES3"); }
                        //                  try
                        //                  {
                        //                      // FIX: اضافه کردن setOptions
                        //                      db.Execute($@"
                        //{setOptions}
                        //CREATE INDEX IX_TDETA_HES3_CUST_NO_CALC ON dbo.TDETA_HES3(CUST_NO_CALC);");
                        //                  }
                        //                  catch { allSuccess = false; failedSections.Add("ALTER TABLE dbo.IX_TDETA_HES3_CUST_NO_CALC"); }

                        //                  // TDETA_HES4 (Level 6)
                        //                  try
                        //                  {
                        //                      // FIX: اضافه کردن setOptions
                        //                      db.Execute($@"
                        //{setOptions}
                        //ALTER TABLE dbo.TDETA_HES4 ADD CUST_NO_CALC AS 
                        //(rtrim(CONVERT(nvarchar(30),[N_KOL],0)) + N'-' + rtrim(CONVERT(nvarchar(30),[NUMBER],0)) + N'-' + rtrim(CONVERT(nvarchar(30),[TNUMBER],0)) + N'-' + rtrim(CONVERT(nvarchar(30),[TNUMBER2],0)) + N'-' + rtrim(CONVERT(nvarchar(30),[TNUMBER3],0)) + N'-' + rtrim(CONVERT(nvarchar(30),[TNUMBER4],0))) PERSISTED;");
                        //                  }
                        //                  catch { allSuccess = false; failedSections.Add("ALTER TABLE dbo.TDETA_HES4"); }
                        //                  try
                        //                  {
                        //                      // FIX: اضافه کردن setOptions
                        //                      db.Execute($@"
                        //{setOptions}
                        //CREATE INDEX IX_TDETA_HES4_CUST_NO_CALC ON dbo.TDETA_HES4(CUST_NO_CALC);");
                        //                  }
                        //                  catch { allSuccess = false; failedSections.Add("ALTER TABLE dbo.IX_TDETA_HES4_CUST_NO_CALC"); }
                        //                  #endregion

                        //                  //if (allSuccess)
                        //                  //{
                        //                  //    MessageBox.Show("تمامی عملیات بهینه‌سازی با موفقیت انجام شد.", "عملیات موفق");
                        //                  //}
                        //                  //else
                        //                  //{
                        //                  //    string failedList = string.Join("\n", failedSections);
                        //                  //    MessageBox.Show($"برخی از بخش‌ها با خطا مواجه شدند:\n{failedList}", "خطا در اجرا");
                        //                  //}
                    }

                    //ایجاد داده های مربوط به لیست کشور ها
                    try { ExecuteMigration(db, $@"
INSERT INTO TCOD_Countries ([Code], [CountriesName], [CodeIcon], [THREE_LETTER_CODE])
SELECT seed.[Code], seed.[CountriesName], seed.[CodeIcon], seed.[THREE_LETTER_CODE] FROM (VALUES
( 100001, N'آرژانتین', 64, N'ARG' ),
						                ( 100002, N'آروبا', 75, N'ABW' ), 
						                ( 100003, N'آفریقای جنوبی', 66, N'ZAF' ), 
						                ( 100004, N'آفریقای مرکزی', 65, N'CAF' ), 
						                ( 100005, N'آلبانی', 67, N'ALB' ), 
						                ( 100006, N'آلمان', 68, N'D' ), 
						                ( 100007, N'آنتیل هلند', 205, N'ANT' ), 
						                ( 100008, N'آندورا', 205, N'AND' ), 
						                ( 100009, N'آنگوئیلا', 205, N'AIA' ), 
						                ( 100010, N'آنگولا', 70, N'AGO' ), 
						                ( 100011, N'اتریش', 72, N'AUT' ), 
						                ( 100012, N'اتیوپی', 73, N'ETH' ), 
						                ( 100013, N'اردن', 205, N'JOR' ), 
						                ( 100014, N'ارمنستان', 74, N'ARM' ), 
						                ( 100015, N'اروگوئه', 205, NULL ), 
						                ( 100016, N'اریتره', 205, N'ERI' ), 
						                ( 100017, N'ازبکستان', 76, N'UZB' ), 
						                ( 100018, N'اسانسیون', 205, NULL ), 
						                ( 100019, N'اسپانیا', 77, N'ESP' ), 
						                ( 100020, N'استرالیا', 78, N'AUS' ), 
						                ( 100021, N'استونی', 79, N'EST' ), 
						                ( 100022, N'اسلواکی', 205, N'SVK' ), 
						                ( 100023, N'افغانستان', 81, N'AFG' ), 
						                ( 100028, N'اوکراین', 88, N'UKR' ), 
						                ( 100029, N'اکوادور', 83, N'ECU' ), 
						                ( 100030, N'الجزایر', 205, N'DZA' ), 
						                ( 100031, N'السالوادور', 84, N'SLV' ), 
						                ( 100032, N'امارات متحده عربی', 85, N'ARE' ), 
						                ( 100033, N'اندونزی', 205, N'IDN' ), 
						                ( 100034, N'انگلستان', 87, N'GBR' ), 
						                ( 100035, N'اوگاندا', 208, N'UGA' ), 
						                ( 100036, N'آمریکا', 69, N'USA' ), 
						                ( 100037, N'ایتالیا', 90, N'ITA' ), 
						                ( 100038, N'ایران', 91, N'IRN' ), 
						                ( 100039, N'ایرلند', 92, N'IRL' ), 
						                ( 100040, N'ایسلند', 93, N'ISL' ), 
						                ( 100041, N'باهاما', 95, NULL ), 
						                ( 100042, N'بحرین', 96, N'BHR' ), 
						                ( 100043, N'برزیل', 97, N'BRA' ), 
						                ( 100044, N'برمودا', 205, N'BMU' ), 
						                ( 100045, N'برمه', 98, N'MMR' ), 
						                ( 100046, N'برونئی', 99, N'BRN' ), 
						                ( 100047, N'بروندی', 205, N'BDI' ), 
						                ( 100048, N'بلیز', 100, N'BLZ' ), 
						                ( 100049, N'بلژیک', 101, N'BEL' ), 
						                ( 100050, N'بلغارستان', 102, N'BGR' ), 
						                ( 100051, N'بنگلادش', 103, N'BGD' ), 
						                ( 100052, N'بوتان', 205, N'BTN' ), 
						                ( 100053, N'بوتسوانا', 105, N'BWA' ), 
						                ( 100054, N'بورکینافاسو', 205, N'BFA' ), 
						                ( 100055, N'بوسنی وهرزگوین', 106, N'BIH' ), 
						                ( 100056, N'بولیوی', 107, N'BOL' ), 
						                ( 100057, N'بلاروس', 205, N'BLR' ), 
						                ( 100058, N'پاراگوئه', 108, N'PRY' ), 
						                ( 100059, N'پاکستان', 109, N'PAK' ), 
						                ( 100060, N'پاناما', 110, N'PAN' ), 
						                ( 100061, N'پرتغال', 111, N'PRT' ), 
						                ( 100062, N'پرتوریکو', 169, N'PRI' ), 
						                ( 100063, N'پرو', 112, N'PER' ), 
						                ( 100064, N'پلی‌نزیا', 205, N'PYF' ), 
						                ( 100065, N'تاجیکستان', 113, N'TJK' ), 
						                ( 100066, N'تانزانیا', 114, N'TZA' ), 
						                ( 100067, N'تایلند', 115, N'THA' ), 
						                ( 100068, N'تایوان', 116, N'TWN' ), 
						                ( 100069, N'ترکمنستان', 117, N'TKM' ), 
						                ( 100070, N'ترکیه', 118, N'TUR' ), 
						                ( 100071, N'ترینیداد و توباگو', 205, N'TTO' ), 
						                ( 100072, N'توگو', 119, N'TGO' ), 
						                ( 100073, N'تونس', 120, N'TUN' ), 
						                ( 100074, N'تونگا', 121, NULL ), 
						                ( 100075, N'جامائیکا', 122, N'JAM' ), 
						                ( 100077, N'جزایر سلیمان', 205, N'CYM' ), 
						                ( 100083, N'جزایر ویرجین انگلیس', 205, N'IOT' ), 
						                ( 100084, N'آذربایجان', 63, N'AZE' ), 
						                ( 100085, N'جیبوتی', 205, N'DJI' ), 
						                ( 100086, N'چاد', 125, N'TCD' ), 
						                ( 100087, N'جمهوری چک', 126, N'CZE' ), 
						                ( 100088, N'چین', 127, N'CHN' ), 
						                ( 100089, N'دانمارک', 128, N'DNK' ), 
						                ( 100090, N'دومینیکا', 205, N'DMA' ), 
						                ( 100091, N'دومینیکن', 124, N'DMA' ), 
						                ( 100092, N'رئونیون', 129, N'REU' ), 
						                ( 100093, N'رواندا', 130, N'RWA' ), 
						                ( 100094, N'روسیه', 131, N'RUS' ), 
						                ( 100095, N'رومانی', 132, N'ROU' ), 
						                ( 100096, N'زئیر', 133, NULL ), 
						                ( 100097, N'زامبیا', 134, N'ZMB' ), 
						                ( 100098, N'زلاندنو', 205, N'NZL' ), 
						                ( 100099, N'زیمباوه', 135, N'ZMB' ), 
						                ( 100100, N'ژاپن', 136, N'JPN' ), 
						                ( 100101, N'ساحل عاج', 205, NULL ), 
						                ( 100102, N'ساموای غربی', 205, N'WSM' ), 
						                ( 100103, N'ساموای آمریکا', 69, N'ASM' ), 
						                ( 100104, N'سریلانکا', 209, N'LKA' ), 
						                ( 100105, N'سن‌مارینو', 138, NULL ), 
						                ( 100106, N'سنت پیئرو', 205, N'SPM' ), 
						                ( 100107, N'سنت تام پرنسیب', 205, N'KNA' ), 
						                ( 100108, N'سنت کیتس', 205, N'KNA' ), 
						                ( 100109, N'سنت لوسیا', 205, N'LCA' ), 
						                ( 100110, N'سنگاپور', 139, N'SGP' ), 
						                ( 100111, N'سنگال', 140, N'SEN' ), 
						                ( 100112, N'سوئد', 141, N'SWE' ), 
						                ( 100113, N'سوئیس', 143, N'CHE' ), 
						                ( 100114, N'سوازیلند', 142, N'SWZ' ), 
						                ( 100115, N'سودان', 144, N'SDN' ), 
						                ( 100116, N'سورینام', 145, N'SUR' ), 
						                ( 100117, N'سوریه', 146, N'SYR' ), 
						                ( 100118, N'سومالی', 147, N'SOM' ), 
						                ( 100119, N'سیرالئون', 148, N'SLE' ), 
						                ( 100120, N'سیشل', 149, N'SYC' ), 
						                ( 100121, N'شیلی', 205, N'CHL' ), 
						                ( 100122, N'صربستان', 150, NULL ), 
						                ( 100123, N'عراق', 151, N'IRQ' ), 
						                ( 100124, N'عربستان سعودی', 152, N'SAU' ), 
						                ( 100125, N'عمان', 153, N'OMN' ), 
						                ( 100126, N'غنا', 155, N'GHA' ), 
						                ( 100127, N'فرانسه', 154, N'FRA' ), 
						                ( 100128, N'فنلاند', 157, N'FIN' ), 
						                ( 100129, N'فیجی', 158, N'FJI' ), 
						                ( 100130, N'فیلیپین', 156, N'PHL' ), 
						                ( 100131, N'قبرس', 205, N'CYP' ), 
						                ( 100132, N'قرقیزستان', 159, N'KGZ' ), 
						                ( 100133, N'قزاقستان', 160, N'KAZ' ), 
						                ( 100134, N'قطر', 205, N'QAT' ), 
						                ( 100135, N'کاستاریکا', 161, N'CRI' ), 
						                ( 100136, N'کالدونیای جدید', 205, N'NCL' ), 
						                ( 100137, N'کامبوج', 205, N'KHM' ), 
						                ( 100138, N'کامرون', 162, N'CMR' ), 
						                ( 100139, N'کانادا', 163, N'CAN' ), 
						                ( 100140, N'کرواسی', 210, N'HRV' ), 
						                ( 100141, N'کره جنوبی', 164, N'KOR' ), 
						                ( 100142, N'کره شمالی', 165, N'PRK' ), 
						                ( 100143, N'کلمبیا', 166, N'COL' ), 
						                ( 100144, N'کنگو', 167, N'COG' ), 
						                ( 100145, N'کنیا', 168, N'KEN' ), 
						                ( 100146, N'کوبا', 169, N'CUB' ), 
						                ( 100147, N'کومور', 205, N'COM' ), 
						                ( 100148, N'کویت', 170, N'KWT' ), 
						                ( 100149, N'کیپ ورد', 171, N'CPV' ), 
						                ( 100150, N'گابون', 172, N'GAB' ), 
						                ( 100151, N'گامبیا', 173, N'GMB' ), 
						                ( 100152, N'گرانادا', 205, N'GRD' ), 
						                ( 100153, N'گرجستان', 205, N'GEO' ), 
						                ( 100154, N'گرینلند', 205, N'GRL' ), 
						                ( 100155, N'گواتمالا', 174, N'GTM' ), 
						                ( 100156, N'گویان فرانسه', 205, N'GUF' ), 
						                ( 100157, N'گویان جرج تاون', 205, N'GUY' ), 
						                ( 100158, N'گینه استوائی', 176, N'GNQ' ), 
						                ( 100159, N'گینه بیسائو', 176, N'GNB' ), 
						                ( 100160, N'گینه جمهوری', 176, NULL ), 
						                ( 100161, N'گینه نو', 176, N'GIN' ), 
						                ( 100162, N'لائوس', 205, N'LAO' ), 
						                ( 100163, N'لبنان', 177, N'LBN' ), 
						                ( 100164, N'لتونی', 205, N'LVA' ), 
						                ( 100165, N'لسوتو', 178, N'LSO' ), 
						                ( 100166, N'لوگزامبورگ', 205, N'LUX' ), 
						                ( 100167, N'لهستان', 199, N'POL' ), 
						                ( 100168, N'لیبریا', 179, N'LBR' ), 
						                ( 100169, N'لیبی', 180, N'LBY' ), 
						                ( 100170, N'لیتوانی', 205, N'LTU' ), 
						                ( 100171, N'لیختن اشتاین', 205, N'LIE' ), 
						                ( 100172, N'ماداگاسکار', 181, N'MDG' ), 
						                ( 100173, N'ماکائو', 182, N'MAC' ), 
						                ( 100174, N'مالاوی', 183, N'MWI' ), 
						                ( 100175, N'مالت', 184, N'MLT' ), 
						                ( 100176, N'مالدیو', 185, N'MDV' ), 
						                ( 100177, N'مالزی', 186, N'MYS' ), 
						                ( 100178, N'مالی', 187, N'MLI' ), 
						                ( 100179, N'مجارستان', 205, N'HUN' ), 
						                ( 100180, N'مراکش', 205, N'MAR' ), 
						                ( 100181, N'مصر', 188, N'EGY' ), 
						                ( 100182, N'مغولستان', 205, NULL ), 
						                ( 100183, N'مقدونیه', 205, N'MKD' ), 
						                ( 100184, N'مکزیک', 189, N'MEX' ), 
						                ( 100185, N'موریتانی', 205, N'MRT' ), 
						                ( 100186, N'موریس', 205, N'MUS' ), 
						                ( 100187, N'موزامبیک', 190, N'MOZ' ), 
						                ( 100188, N'موناکو', 205, N'MCO' ), 
						                ( 100189, N'میانمار', 205, N'MMR' ), 
						                ( 100190, N'نامبیا', 192, N'NAM' ), 
						                ( 100191, N'نپال', 193, N'NPL' ), 
						                ( 100192, N'نروژ', 194, N'NOR' ), 
						                ( 100193, N'نیجر', 195, N'NER' ), 
						                ( 100194, N'نیجریه', 196, N'NGA' ), 
						                ( 100195, N'نیکاراگوئه', 197, NULL ), 
						                ( 100196, N'واتیکان', 205, N'VAT' ), 
						                ( 100197, N'ونزوئلا', 202, N'VEN' ), 
						                ( 100198, N'ویتنام', 203, N'VNM' ), 
						                ( 100199, N'هائیتی', 198, N'HTI' ), 
						                ( 100200, N'هلند', 206, N'NLD' ), 
						                ( 100201, N'هندوراس', 200, N'HND' ), 
						                ( 100202, N'هندوستان', 201, N'IND' ), 
						                ( 100203, N'هنگ کنگ', 205, N'HKG' ), 
						                ( 100204, N'یمن (صنعا)', 204, N'YEM' ), 
						                ( 100205, N'یمن (عدن)', 204, N'YEM' ), 
						                ( 100206, N'یونان', 205, N'GRC' ), 
						                ( 100207, N'فلسطین', 205, N'PSE' ), 
						                ( 100208, N'رژیم اشغالگر قدس', 205, N'ISR' ), 
						                ( 100209, N'مولداوی', 191, N'MDA' ), 
						                ( 100210, N'اسکاتلند', 205, NULL ), 
						                ( 100211, N'اسلونی', 80, N'SVN' ), 
						                ( 100212, N'کوزوو', 205, N'UNK' ), 
						                ( 100213, N'بنین', 104, NULL ), 
						                ( 100214, N'یوگسلاوی', 205, N'YUG' ), 
						                ( 100215, N'سازمان ملل متحد', 205, N'UNO' ), 
						                ( 100216, N'سنت وینسنت', 205, N'VCT' ), 
						                ( 100217, N'تیمور شرقی', 205, NULL )
) AS seed ([Code], [CountriesName], [CodeIcon], [THREE_LETTER_CODE])
WHERE NOT EXISTS (SELECT 1 FROM TCOD_Countries AS target WHERE target.[Code]=seed.[Code]);
"); } catch { }

                    try
                    {
                        // ---------------------------------------------------------
                        // Step 1: Drop the procedure if it already exists
                        // This ensures we can cleanly "CREATE" it again.
                        // ---------------------------------------------------------
                        //            string dropSql = @"
                        //    IF OBJECT_ID('[dbo].[sp_Mogudi_Tafkik_Optimized]') IS NOT NULL
                        //        PRINT N'Preserving sp_Mogudi_Tafkik_Optimized for CREATE OR ALTER';
                        //";
                        //            db.Execute(dropSql);

                        // ---------------------------------------------------------
                        // Step 2: Create the Stored Procedure
                        // ---------------------------------------------------------

                        // متن همان Server/Database/sp_mogudi_tafkik_optimized.sql ِ Safir است (قاعده‌های InventoryService.StockFixSql)؛
                        // مو‌به‌مو یکی بماند. فی، رزرو، بارگیری‌نشده، تبدیل کالا و فاصله‌های انبار در نسخه‌ی قبلی غلط بود.
                        ExecuteMigration(db, "SET QUOTED_IDENTIFIER ON; SET ANSI_NULLS ON;");
                        string createSql = $@"
                CREATE OR ALTER PROCEDURE [dbo].[sp_Mogudi_Tafkik_Optimized]
                    @Forms___F_MENU_ANBAR___DT2 BIGINT,
                    @Forms___F_MENU_ANBAR___MANBAR NVARCHAR(10)
                AS
                BEGIN
                    SET NOCOUNT ON;
                    DECLARE @to BIGINT = @Forms___F_MENU_ANBAR___DT2;
                    DECLARE @AnbarID INT = CASE WHEN @Forms___F_MENU_ANBAR___MANBAR <> '%' AND ISNUMERIC(@Forms___F_MENU_ANBAR___MANBAR) = 1
                                                THEN CAST(@Forms___F_MENU_ANBAR___MANBAR AS INT) END;

                    SELECT CODE, ANBAR, AV INTO #LastPrices
                    FROM (SELECT CODE, ANBAR, AV, ROW_NUMBER() OVER (PARTITION BY CODE, ANBAR ORDER BY DATE_N DESC, NUMBER DESC, AV) rn
                          FROM (SELECT i.CODE, CAST(i.ANBAR AS INT) ANBAR, i.AVRAGE AV, h.DATE_N, i.NUMBER, i.TAG
                                FROM dbo.INVO_LST i INNER JOIN dbo.HEAD_LST h ON i.NUMBER = h.NUMBER AND i.TAG = h.TAG
                                WHERE h.DATE_N <= @to AND i.TAG <> 20 AND i.TAG <> 23 AND (@AnbarID IS NULL OR i.ANBAR = @AnbarID)
                                UNION
                                SELECT CASE WHEN i.TAG = 30 THEN i.N_RASID ELSE i.CODE END, CAST(i.ANBARF AS INT), i.AVRAGE2, h.DATE_N, i.NUMBER, i.TAG
                                FROM dbo.INVO_LST i INNER JOIN dbo.HEAD_LST h ON i.NUMBER = h.NUMBER AND i.TAG = h.TAG
                                WHERE h.DATE_N <= @to AND i.TAG <> 20 AND i.TAG <> 23 AND i.ANBARF IS NOT NULL AND (i.TAG <> 30 OR i.N_RASID IS NOT NULL)
                                  AND (@AnbarID IS NULL OR i.ANBARF = @AnbarID)) s) t
                    WHERE rn = 1;
                    CREATE CLUSTERED INDEX IX_LastPrices ON #LastPrices(CODE, ANBAR);

                    SELECT T.CODE, T.ANBAR,
                           SUM(CASE WHEN T.K = 'Q' THEN T.V ELSE 0 END) AS QTY,
                           SUM(CASE WHEN T.K = 'NL' THEN T.V ELSE 0 END) AS MEGBARG,
                           SUM(CASE WHEN T.K = 'RES' THEN T.V ELSE 0 END) AS MEGHRES
                    INTO #FinalAggregates
                    FROM (
                        SELECT CODE, ANBAR, CAST(MOGODI_A AS DECIMAL(38, 10)) AS V, 'Q' AS K FROM dbo.STUF_FSK WHERE @AnbarID IS NULL OR ANBAR = @AnbarID
                        UNION ALL
                        SELECT i.CODE, i.ANBAR,
                               CAST(CASE WHEN i.TAG IN (1, 7, 9, 24, 32, 33) THEN i.MEGHk - i.MEGH_MAR
                                         WHEN i.TAG = 22 THEN i.MEGH_MAR
                                         WHEN i.TAG IN (2, 5, 8, 10, 11, 26) THEN i.MEGH_MAR - i.MEGHk
                                         WHEN i.TAG = 30 OR i.TAG = 20 AND h.TAMIR IN (1, 4) THEN -i.MEGHk
                                         ELSE 0 END AS DECIMAL(38, 10)), 'Q'
                        FROM dbo.INVO_LST i INNER JOIN dbo.HEAD_LST h ON i.NUMBER = h.NUMBER AND i.TAG = h.TAG
                        WHERE h.DATE_N <= @to AND (@AnbarID IS NULL OR i.ANBAR = @AnbarID)
                        UNION ALL
                        SELECT i.CODE, i.ANBAR, CAST(i.MEGHk AS DECIMAL(38, 10)), 'RES'
                        FROM dbo.INVO_LST i INNER JOIN dbo.HEAD_LST h ON i.NUMBER = h.NUMBER AND i.TAG = h.TAG
                        WHERE i.TAG = 20 AND h.TAMIR IN (1, 4) AND h.DATE_N <= @to AND (@AnbarID IS NULL OR i.ANBAR = @AnbarID)
                        UNION ALL
                        SELECT i.CODE, i.ANBAR, CAST(i.MEGHk AS DECIMAL(38, 10)), 'NL'
                        FROM dbo.INVO_LST i INNER JOIN dbo.HEAD_LST h ON i.NUMBER = h.NUMBER AND i.TAG = h.TAG
                        WHERE i.TAG = 2 AND h.TAMIR = 0 AND h.DATE_N <= @to AND (@AnbarID IS NULL OR i.ANBAR = @AnbarID)
                        UNION ALL
                        SELECT i.CODE, CAST(i.ANBARF AS INT), CAST(i.MEGHk - i.MEGH_MAR AS DECIMAL(38, 10)), 'Q'
                        FROM dbo.INVO_LST i INNER JOIN dbo.HEAD_LST h ON i.NUMBER = h.NUMBER AND i.TAG = h.TAG
                        WHERE i.TAG = 5 AND h.DATE_N <= @to AND (@AnbarID IS NULL OR i.ANBARF = @AnbarID)
                        UNION ALL
                        SELECT i.N_RASID, CAST(i.ANBARF AS INT), CAST(i.MEGH_MAR AS DECIMAL(38, 10)), 'Q'
                        FROM dbo.INVO_LST i INNER JOIN dbo.HEAD_LST h ON i.NUMBER = h.NUMBER AND i.TAG = h.TAG
                        WHERE i.TAG = 30 AND i.N_RASID IS NOT NULL AND i.ANBARF IS NOT NULL AND i.MEGH_MAR > 0
                          AND h.DATE_N <= @to AND (@AnbarID IS NULL OR i.ANBARF = @AnbarID)
                        UNION ALL
                        SELECT L.CODE, H.GRD_ANBAR, CAST(L.NUM3 - L.MOG AS DECIMAL(38, 10)), 'Q'
                        FROM dbo.ANBGRD_LST L INNER JOIN dbo.ANBGRD_HEAD H ON L.GRD_NUM = H.GRD_NUM
                        WHERE H.GRD_DATE <= @to AND H.N_S IS NOT NULL AND (@AnbarID IS NULL OR H.GRD_ANBAR = @AnbarID)
                    ) T
                    GROUP BY T.CODE, T.ANBAR;
                    CREATE CLUSTERED INDEX IX_FinalAggregates ON #FinalAggregates(CODE, ANBAR);

                    SELECT FA.CODE, M.MAND, ISNULL(FA.ANBAR, 0) AS ANBAR, A.NAMES AS ANBARN,
                           P.FII, P.FII * CAST(ISNULL(FA.QTY, 0) AS FLOAT) AS MABLK,
                           D.NAME, V.NAMES, CAST(FA.CODE AS BIGINT) AS VCOD, G.CODE AS GRCOD, G.NAMES AS GRNAME,
                           CAST(CASE WHEN ABS(NS.NESBAT) >= 1e-6 AND ABS(NS.NESBAT) < 1e12
                                     THEN ROUND(CAST(ISNULL(FA.QTY, 0) AS DECIMAL(28, 10)) / CAST(NS.NESBAT AS DECIMAL(20, 8)), 0)
                                     ELSE ROUND(CAST(ISNULL(FA.QTY, 0) AS FLOAT) / NS.NESBAT, 0) END AS FLOAT) AS MANDF,
                           D.N_FANI, ISNULL(N.FNESBAT, 1) AS NESBAT, CAST(ISNULL(FA.MEGBARG, 0) AS FLOAT) AS MEGHBAR,
                           M.MAND - ISNULL(S.B_SEF, 0) AS bsef,
                           M.MAND - ISNULL(S.N_SEF, 0) AS nsef,
                           M.MAND - ISNULL(S.MIN_M, 0) AS minm,
                           M.MAND - ISNULL(S.MAX_M, 0) AS maxm,
                           D.MAX_M, D.VAZN, M.MAND * ISNULL(D.VAZN, 0) AS VAZNK, MI.NAMES AS menuit, D.MABL_F, D.B_SEF,
                           M.MAND + CAST(ISNULL(FA.MEGBARG, 0) + ISNULL(FA.MEGHRES, 0) AS FLOAT) AS fisiclymand,
                           D.MAX_M AS MAX_M_Def, CAST(ISNULL(FA.MEGHRES, 0) AS FLOAT) AS MEGHRES, S.POSITION
                    FROM #FinalAggregates FA
                    CROSS APPLY (SELECT CAST(ROUND(ISNULL(FA.QTY, 0), 2) AS FLOAT) AS MAND) M
                    INNER JOIN dbo.STUF_DEF D ON FA.CODE = D.CODE
                    INNER JOIN dbo.TCOD_ANBAR A ON FA.ANBAR = A.CODE
                    INNER JOIN dbo.TCOD_VAHEDS V ON D.VAHED = V.CODE
                    LEFT JOIN #LastPrices LP ON FA.CODE = LP.CODE AND FA.ANBAR = LP.ANBAR
                    LEFT JOIN dbo.STUF_FSK S ON FA.CODE = S.CODE AND FA.ANBAR = S.ANBAR
                    CROSS APPLY (SELECT COALESCE(LP.AV, S.FI_A, 0) AS FII) P
                    LEFT JOIN dbo.TCOD_STUFGROUP G ON D.RADAH = G.CODE
                    LEFT JOIN dbo.TCODE_MENUITEM MI ON D.MENUIT = MI.CODE
                    LEFT JOIN dbo.FNESBAT N ON D.CODE = N.CODE
                    CROSS APPLY (SELECT CASE WHEN ISNULL(N.FNESBAT, 0) = 0 THEN 1 ELSE N.FNESBAT END AS NESBAT) NS
                    WHERE S.CODE IS NOT NULL OR ISNULL(FA.QTY, 0) <> 0 OR ISNULL(FA.MEGBARG, 0) <> 0 OR ISNULL(FA.MEGHRES, 0) <> 0
                    ORDER BY FA.CODE;
                END
            ";

                        ExecuteMigration(db, createSql);
                    }
                    catch (Exception ex)
                    {
                    }

                }

                if (isCustomCall)
                {
                    #region Blazor_WebAssemblly_Safir
                    BlazorDbScriptUpdate(db);
                    #endregion
                }

                //دسترسی «تغییر پورسانت فاکتور فروش امضاشده»
                if (isCustomCall)
                {
                    SignedPorsantPermissionScript(db);
                    PulsePermissionScript(db);
                    AccAuditScript(db); //رئیس حسابداری مجازی در Safir
                    AccAgentScript(db); //ایجنت رئیس حسابداری مجازی در Safir (پیش‌فرض خاموش)
                    AccAgentPeopleScript(db); //ایجنت: پرونده‌ی کاربران و یادگیری از بازخورد
                    AccAgentInvestigateScript(db); //ایجنت: تحلیلِ علتِ یافته‌های کنترل‌های ثابت
                    DashboardScript(db); //«داشبورد من» در Safir
                    FiscalYearsFormScript(db); //«سال‌های مالی» در Safir: فرمِ جدای دسترسی
                    MessageReactionsScript(db); //پیام‌های اتوماسیون در Safir: واکنش (شکلک)
                    AccAgentAccountAckScript(db); //ایجنت: «درست است» روی مانده‌های برخلافِ همیشه
                    OversightFormsScript(db); //Safir: دیدنِ پیام، گفتگوی دستیار و داشبوردِ کاربرانِ دیگر (MSGALL/AIALL/DSHALL)
                    ExportSalesAccountScript(db); //Safir: حسابِ خودگردانِ «فروش صادرات» (SAZMAN.SFROSH)
                    AutoAccountsModernScript(db); //حساب‌های خودگردانِ مدرن (SAZMAN.AUTO_MODERN + AUTO_HES)؛ Safir و MrCorrect
                    AdminFormsScript(db); //Safir: فرمِ جدای «به‌روزرسانی دیتابیس» و سه صفحه‌ی مدیریتِ دستیار (به‌جای PAY2_ADMIN_ACL)
                    AccClerkScript(db); //کارمند حسابداری مجازی در Safir (پیش‌فرض خاموش)
                    TarazAnbarQtyScript(db); //تراز انبار: مقدار برابرِ کارتِ کالا (UNION ALL و ورودِ تبدیل کالا در MOG_EN / MOG_FR_A_sub)
                    AmvalAssetsScript(db); //جمع‌داری اموال در Safir: استهلاک، خروج، تحویل‌گیرنده و جابه‌جایی (جدول‌های جدا کنارِ AMVAL)
                    BalanceSheetMapScript(db); //صورت وضعیت مالی (ترازنامه) در Safir: نگاشتِ حساب‌های کل به سطرهای استاندارد (ACC_BS_MAP)
                    AiAdvisorTitlesScript(db); //Safir: نامِ سه فرمِ دسترسیِ «مشاور ارشد هوشمند» (به‌جای «دستیار هوش مصنوعی») در TFORMS
                    GpsLocationScript(db); //Safir: «مسیر حرکت روی نقشه» — GPSLOCATION و ایندکسِ (FDATE, UID)
                    BankRecScript(db); //Safir: مغایرت‌گیریِ بانک — صورتحساب‌های واردشده و تطبیق با دفاتر (BANK_STMT، BANK_REC_*)
                    WpfRetireScript(db); //Safir/MrCorrect: از رده خارج کردنِ مسترکارکت — فرمِ استثنای WPFRUN در TFORMS
                    SafirUserAuthScript(db); //Safir: ورودِ وب — رمزِ هش‌شده‌ی جدا و کدِ دومِ اختیاری (SAFIR_USER_AUTH)
                    CustomerPortalScript(db); //Safir: پرتال مشتری — ورود با کدِ پیامکی، فقط اطلاعاتِ خودِ مشتری (SAFIR_PORTAL_*، فرمِ CUSTOMER_PORTAL)
                    LotTraceScript(db); //Safir: ردیابیِ سری ساخت و تاریخ انقضا (TRACE_*) با «دریافتِ شماره‌ی سریالِ کالا» (OPTIONSS[49])
                    LotTraceProductionScript(db); //Safir: ردیابیِ سری ساخت، تولید — سری‌های موادِ هر تولید (TRACE_GRP*)، پایدار در برابرِ بازسازیِ S07
                    LotTraceRecallScript(db); //Safir: ردیابیِ سری ساخت، شکایت و فراخوان — پرونده‌ی شکایت و فراخوانِ نسخه‌دار (TRACE_COMPLAINT*، TRACE_RECALL*)
                    CustomerBlockScript(db); //Safir: مسدودی حساب مشتریان — فرمِ جدای CUSTOMER_BLOCK برای لیست سیاه (BLOCK_CUSTOMER)
                    ComplaintOtpScript(db); //Safir: تأییدِ موبایلِ فرمِ عمومیِ شکایت با کدِ پیامکی (SAFIR_COMPLAINT_OTP)
                    CmmsScript(db); //Safir: نگهداری و تعمیرات (CMMS) — جدول‌های PM_* ِ Access اگر نباشند، CMMS_* و فرم‌های PMHYGIENE/PMCONFIG
                    CmmsCarryScript(db); //Safir: CMMS فازِ دو — CMMS_WO.PREV_MAT (موادِ سالِ قبلِ دستور کارِ منتقل‌شده) و کلیدهای صدورِ خودکار
                    LeaveRequiresApprovalScript(db); //Safir: مرخصی من — تنظیمِ نیاز به تأیید (LEAVE_REQUIRES_APPROVAL)
                    BugReportsBaseScript(db); //Safir: گزارش خطا — جدول‌های پایه BugReports و BugReportComments پیش از مهاجرت‌های ۷۵ تا ۹۱
                    BugReportTypeScript(db); //Safir: گزارش خطا — نوعِ گزارش (اشکال / درخواست امکان)، برچسب‌های مدیر و عکسِ پیوست (BugReportAttachments)
                    ClerkWatchScript(db); //Safir: کارمند حسابداری مجازی — پیگیری در پس‌زمینه «وقتی … ← آن‌وقت …» (VCL_Watch)، از جمله آزاد شدنِ خودکارِ مسدودی بعد از تسویه
                    UserAccessLimitedScript(db); //Safir: «تعیین سطح دسترسی محدود» — فرمِ USER_ACCESS_LIMITED، بی دست زدن به مدیرانِ دسترسی و فرم‌هایی که دسترسی می‌دهند
                    HeadLstNumber1IndexScript(db); //Safir: ایندکسِ HEAD_LST(NUMBER1, TAG) تا قفلِ سربرگِ برگه‌های انبار به کلِ جدول ارتقا نیابد (بن‌بست)
                    BugReportSoftwareScript(db); //Safir: گزارش خطا — «مربوط به کدام نرم‌افزار؟» (BugReports.Software: سفیر / مسترکارکت / Access)
                    WhatsAppSendScript(db); //Safir: ارسال به واتس‌اپ — فرمِ WHATSAPP_SEND و سوابقِ SAFIR_WA_SENDS (کاربر، گیرنده، سند، نتیجه)
                    AiSavedReportScript(db); //Safir: دستیار هوشمند — گزارش‌های ذخیره‌شده (AI_SavedReport) که دستیار با پرسش از کاربر می‌سازد
                    BugSupportAgentScript(db); //Safir: گزارش خطا — «النا» پشتیبانِ هوش مصنوعی (BugReportAi، کارنامه و تنظیمات؛ پیش‌فرض خاموش)
                    ElenaAskScript(db); //Safir: «از النا بپرسید» — پرسش‌های مستقیمِ کاربران از النا (BugReportAiAsk)؛ سقفِ روزانه و میزِ کار
                    AiConfigToolLoopsScript(db); //Safir: مشاور ارشد — پیش‌فرضِ سقف مراحل ابزار (AI_Config.MaxToolLoops) از ۴ به ۱۰
                    StockReturnScript(db); //Safir: برگشت به انبار — TAGCOD 32/33، فرم‌های HAVALAH_RETURN*، و ورودِ ۳۲/۳۳ در نماهای قدیمیِ موجودی و کارت کالا
                    AiProvidersScript(db); //Safir: مشاور ارشد — چند اتصال (AI_Provider) و «کدام قابلیت با کدام اتصال و مدل» (AI_Route)
                    ExportProformaScript(db); //Safir: پیش‌فاکتور صادراتی — فرمِ HEAD_LST_PISHFROOSH_SADERATI، اطلاعاتِ صادراتی (PROFORMA_EXPORT) و ترجمه‌های چاپِ انگلیسی/عربی (EXPORT_*)
                    EventFileViewScript(db); //Safir: اتوماسیون — چه کسی و کی پیوستِ رویدادِ یک کار را باز کرده (EVENT_FILE_VIEW)
                    ProformaRemoteOkScript(db); //Safir: پیش‌فاکتور — تأیید یا رد از راه دور با واتس‌اپ و پیامک (PROFORMA_REMOTE_OK)
                    CrmSmsTemplatesScript(db); //Safir: پیامک‌های آماده CRM — کلیدِ CRMSMS و جدولِ CRM_SMS_TEMPLATE؛ کاربر فقط از پیام‌های مدیر انتخاب می‌کند
                    ElenaAskClientScript(db); //Safir: «از النا بپرسید» — IP، مرورگر و شناسه‌ی دستگاهِ پرسنده (BugReportAiAsk.ClientIp، UserAgent و DeviceId)
                    EmailSendScript(db); //Safir: ارسال با ایمیل — فرمِ EMAIL_SEND و سوابقِ SAFIR_EMAIL_SENDS (کاربر، نشانی، سند، نتیجه)
                    EmailAuditScript(db); //Safir: سابقه‌ی محکمِ ارسال ایمیل (متن، اثرِ فایل، منبعِ نشانی) و SAFIR_MORINFO_LOG ِ تغییرِ «اطلاعات بیشتر» ِ مشتری
                    CrmEmailScript(db); //Safir: ایمیلِ مشتریِ CRM — ستونِ EMAIL در COPMANES
                    Pay2LeaveEntryScript(db); //Safir: ثبت مرخصی پرسنل — فرمِ PAY2_LEAVE_ENTRY (کارگزینی بی دیدنِ حقوق و حکم)
                    FloatTafsiliScript(db); //Safir: تفصیلی شناور — شخصِ شناور (SAFIR_FLOAT_TAF) و ستونِ اتصالِ TDETA_HES.FLOAT_CODE
                    FloatTafsiliLevelsScript(db); //Safir: تفصیلی شناور — ستونِ اتصالِ FLOAT_CODE روی تفصیلی‌های سطحِ ۲ تا ۴ (پرسنل)
                    Pay2LeaveWorkflowScript(db);
                    SpecialF1FormsScript(db); //Safir: فرم‌های SANAD_AMALKARD (صدور سند عملکرد) و WIN_ZCHRBI (پارامترهای خرید شیر)
                    MoadianApiModeScript(db); //Safir: حالت اتصال به سامانه مودیان (SAZMAN.MOADIAN_USE_V2: پیش فرض نسخه ۱، اختیاری نسخه ۲)
                    UserFavoritesScript(db); //Safir: «پرکاربردهای من» صفحه اصلی (SAFIR_USER_FAVORITE)
                    LandedCostScript(db); //Safir: برگه هزینه خرید — تسهیم حمل، بیمه، گمرک و اصلاح بها روی بهای کالا (SAFIR_LANDED_COST*)
                    AmvalRevaluationScript(db); //Safir: اموال — تجدید ارزیابی، کاهش ارزش و تغییر روش استهلاک (AMVAL_ADJ)
                    Pay2HrScript(db); //Safir: منابع انسانی — جذب و استخدام، ارزیابی عملکرد و آموزش پرسنل (PAY2_HR_*، فرم PAY2_HR)
                    AccountBudgetScript(db); //Safir: بودجه حساب‌ها و مقایسه با عملکرد (ACC_BUDGET و فرمِ ACC_BUDGET)
                    QualityControlScript(db); //Safir: کنترل کیفیت — نمونه‌برداری، آزمون و قبول یا رد محموله و محصول (QC_* و فرم‌های QC_INSPECT، QC_DECIDE، QC_SETUP)
                    DistributionScript(db); //Safir: پخش مویرگی — ظروف امانی، سهمیه فروش و پیش‌ویزیتِ آفلاین (DIST_*، فرم‌های DIST_CONTAINER و DIST_QUOTA)
                    BpmFormsScript(db); //Safir: فرم ساز و گردش کار (SAFIR_BPM_FORM، SAFIR_BPM_REQ، SAFIR_BPM_LOG و فرم BPM_DESIGN)
                    DabirScript(db); //Safir: دبیرخانه و مکاتبات اداری (SAFIR_LETTER*، فرم‌های DABIR_LETTER و DABIR_SIGN)
                    GovAccountingScript(db); //Safir: حسابداری بخش عمومی — نگاشت به کدینگ بخش عمومی و فصل بودجه (GOV_ACC_MAP) و اعتبارات مصوب (GOV_BUDGET)؛ مهاجرت ۱۲۲
                    DeedUnitScript(db); //Safir: بخش و شعبه‌ی سند حسابداری (SAFIR_DEED_UNIT؛ واحدها همان DEPART)
                    ProductionPlanScript(db); //Safir: برنامه‌ریزی تولید (MRP) و ظرفیت خط — MRP_WORKCENTER، MRP_PLAN، MRP_PLAN_LINE و فرمِ PROD_PLAN
                    MoadianMemoriesScript(db); //Safir: چند حافظه مالیاتی (MOADIAN_MEMORY و MOADIAN_MEMORY_DEPART؛ پیش فرض همان SAZMAN)
                    ProjectContractsScript(db); //Safir: حسابداری پروژه و پیمانکاری (PRJ_CONTRACT، PRJ_STATEMENT، PRJ_CONFIG و فرم PRJ_CONTRACT)
                    AccDimsScript(db); //Safir: بعد تحلیلی روی ردیف سند (۱۲۳) — پروژه، قرارداد، برچسب (SAFIR_ACC_DIM و SAFIR_DEED_DTL_DIM)
                    TaskPlanScript(db); //Safir: برنامه کار در کارتابل (۱۲۶) — مهلت، چک لیست، برچسب، تاییدکننده و کار تکرارشونده (SAFIR_TASK_PLAN، SAFIR_TASK_CHECK، SAFIR_TASK_RECUR)
                    MeetingsScript(db); //Safir: صورتجلسه (۱۲۷) — جلسه، حاضران و امضا، مصوبات متصل به کارتابل (SAFIR_MEETING* و فرم MEETING)
                    DabirCrmSessionsScript(db); //Safir: (۱۲۸) نامه متصل به پرونده CRM، پاراف، پیوست پرونده CRM، نشست های ورود وب
                    ControlGatesScript(db); //Safir: گلوگاه های کنترلی (۱۲۹) — وضعیت درخواست، تایید و پرداخت وام کارکنان (PAY2_LOAN.GATE_*) و فرم های LOAN_OK و LOAN_OK_CEO
                    PortalCustDefaultsScript(db); //Safir: پرتال مشتری (۱۳۰) — انبار و کلیدواژه اعلامیه هر مشتری (SAFIR_PORTAL_CUST.ANBAR، PRICE_KEY)
                    PortalPaymentsScript(db); //Safir: پرتال مشتری (۱۳۲) — چک صیادی و فیش واریزی مشتری (SAFIR_PORTAL_PAY)
                    SharesScript(db); //Safir: امور سهام (۱۳۳) — دفتر ثبت سهام، سرمایه، سود، مجامع و هیئت مدیره (SAFIR_SHR_*، فرم های SHR_*)
                    Pay2LoanAnsiWarningsScript(db); //Safir: (۱۳۴) ANSI_WARNINGS دور به روزرسانی PAY2_LOAN در SP_PAY2_CALC_RUN (ایندکس فیلتردار ۱۲۹ محاسبه حقوق را می ایستاند)
                    CustomerTagsScript(db); //Safir: مسئول و دسته‌بندی حساب مشتری (۱۳۵) — SAFIR_CUST_CAT، SAFIR_CUST_LABEL، SAFIR_CUST_ACC_LABEL، SAFIR_CUST_ACC_OWNER، SAFIR_CUST_TAG_LOG
                    DabirLetterCustomerScript(db); //Safir: (۱۳۶) وصل نامه دبیرخانه به حساب مشتری (SAFIR_LETTER.CompCod)
                    TechnicalMapPartsScript(db); //Safir: (۱۳۷) مپ شماره فنی گروه کالا با بیش از ۱۰ بخش (CHECK ِ TCOD_MAP_GRP_BYGROUP.MPP)
                    BlockedReturnsScript(db); // Safir 138: RETBLK
                    FormulaPertMergeScript(db); //Safir: (۱۳۹) حذف ستون پرت فرمول ساخت — PERT به MEGHk ِ DTL_MANF اضافه می شود
                    LegalScript(db); //Safir: دایره حقوقی (۱۴۰) — پرونده چک‌های برگشتی (SAFIR_LEGAL_*) و فرم‌های LEGAL_REFER و LEGAL_CASE
                    Data2SendScript(db); //Safir: (۱۴۱) ارسال فاکتور به دیتای دو — کد معادل کالا (STUF_DEF.DATA2_CODE)، SAFIR_DATA2_LINK و فرم SAFIR_DATA2
                    NtswScript(db); //Safir: سامانه جامع تجارت (۱۴۲) — تنظیم کالا، مشتری و انبار، وضعیت ثبت و فایل‌ها (SAFIR_NTSW_*) و فرم SAFIR_NTSW
                    Data2LogScript(db); //Safir: (۱۴۳) سابقه انتقال برگه‌ها به دیتای دو و اخطار ارسال تکراری (SAFIR_DATA2_LOG)
                    TelegramChatScript(db); //Safir: (۱۴۴) تلگرام — افرادی که ربات شرکت را Start کرده و شماره خود را فرستاده اند (SAFIR_TELEGRAM_CHAT)
                    WeighbridgeScript(db); //Safir: (۱۴۵) توزین باسکول — قبض، دفتر وزن‌ها و وصل به رسید و حواله (SAFIR_WEIGH_*) و فرم‌های SAFIR_SCALE
                    PortalMessagesScript(db); //Safir: (۱۴۶) پیام در پرتال مشتری — شناسه پایدار گفتگوی هر مشتری (SAFIR_PORTAL_CUST.MSG_KEY)
                    PriceElamieDecimalScript(db); //Safir: (148) تبدیل ستون PRICE1 اعلامیه قیمت از real به DECIMAL(19, 2)
                    AiReadOnlyRoleSyncScript(db); //Safir: مشاور ارشد (۱۲۵) — DENY ِ safir_ai_reader هم‌سان با فهرستِ ممنوعِ AiSqlGuard (همیشه آخر بماند)
                }

                //1405/03/05
                if (isCustomCall)
                {
                    //تابع تبدیل تاریخ جلالی به میلادی
                    try { ExecuteMigration(db, $@"CREATE OR ALTER FUNCTION dbo.fn_JalaliIntToGregorianDate (@JalaliInt BIGINT)
									RETURNS DATETIME
									AS
									BEGIN
									    DECLARE
									        @jy INT, @jm INT, @jd INT,
									        @gy INT, @gm INT, @gd INT,
									        @j_day_no INT, @g_day_no INT,
									        @leap INT,
									        @i INT,
									        @tmp INT;
									
									    IF @JalaliInt IS NULL OR @JalaliInt = 0
									        RETURN NULL;
									
									    -- Parse yyyymmdd
									    SET @jy = CAST(@JalaliInt / 10000 AS INT);
									    SET @jm = CAST((@JalaliInt / 100) % 100 AS INT);
									    SET @jd = CAST(@JalaliInt % 100 AS INT);
									
									    -- Basic validation
									    IF @jy < 1200 OR @jy > 1600 OR @jm < 1 OR @jm > 12 OR @jd < 1 OR @jd > 31
									        RETURN NULL;
									
									    -- Convert Jalali to day number
									    SET @jy = @jy - 979;
									    SET @jm = @jm - 1;
									    SET @jd = @jd - 1;
									
									    SET @j_day_no = 365 * @jy + (@jy / 33) * 8 + ((@jy % 33 + 3) / 4);
									
									    SET @i = 0;
									    WHILE @i < @jm
									    BEGIN
									        SET @j_day_no = @j_day_no +
									            CASE
									                WHEN @i < 6 THEN 31
									                WHEN @i < 11 THEN 30
									                ELSE 29
									            END;
									        SET @i = @i + 1;
									    END
									
									    SET @j_day_no = @j_day_no + @jd;
									
									    -- Jalali day number to Gregorian day number
									    SET @g_day_no = @j_day_no + 79;
									
									    SET @gy = 1600 + 400 * (@g_day_no / 146097);
									    SET @g_day_no = @g_day_no % 146097;
									
									    SET @leap = 1;
									    IF @g_day_no >= 36525
									    BEGIN
									        SET @g_day_no = @g_day_no - 1;
									        SET @gy = @gy + 100 * (@g_day_no / 36524);
									        SET @g_day_no = @g_day_no % 36524;
									
									        IF @g_day_no >= 365
									            SET @g_day_no = @g_day_no + 1;
									        ELSE
									            SET @leap = 0;
									    END
									
									    SET @gy = @gy + 4 * (@g_day_no / 1461);
									    SET @g_day_no = @g_day_no % 1461;
									
									    IF @g_day_no >= 366
									    BEGIN
									        SET @leap = 0;
									        SET @g_day_no = @g_day_no - 1;
									        SET @gy = @gy + (@g_day_no / 365);
									        SET @g_day_no = @g_day_no % 365;
									    END
									
									    -- Compute Gregorian month/day
									    DECLARE @g_days_in_month TABLE (m INT PRIMARY KEY, d INT);
									    INSERT INTO @g_days_in_month (m, d)
									    VALUES
									      (1,31),(2,28),(3,31),(4,30),(5,31),(6,30),
									      (7,31),(8,31),(9,30),(10,31),(11,30),(12,31);
									
									    IF @leap = 1
									        UPDATE @g_days_in_month SET d = 29 WHERE m = 2;
									
									    SET @gm = 1;
									    WHILE @gm <= 12
									    BEGIN
									        SELECT @tmp = d FROM @g_days_in_month WHERE m = @gm;
									        IF @g_day_no < @tmp BREAK;
									        SET @g_day_no = @g_day_no - @tmp;
									        SET @gm = @gm + 1;
									    END
									
									    SET @gd = @g_day_no + 1;
									
									    -- Return as datetime (SQL 2008: no DATEFROMPARTS)
									    RETURN CONVERT(DATETIME,
									        CAST(@gy AS VARCHAR(4)) + '-' +
									        RIGHT('00' + CAST(@gm AS VARCHAR(2)), 2) + '-' +
									        RIGHT('00' + CAST(@gd AS VARCHAR(2)), 2),
									        120
									    );
									END"); } catch { }

                    try { ExecuteMigration(db, @"
IF OBJECT_ID(N'dbo.Travelreason',N'U') IS NULL
BEGIN
CREATE TABLE [dbo].[Travelreason]
(
[Code] [int] NULL,
[TravelreasonName] [nvarchar] (25) COLLATE Arabic_CI_AS NULL,
[CRT] [datetime] NULL CONSTRAINT [DF__Travelreaso__CRT__5E7FE7D2] DEFAULT (getdate()),
[UID] [int] NULL
) ON [PRIMARY]
END;
"); } catch { }

                    //1405/01/08
                    //اصلاح محاسبه مبلغ موجودی در گزارش تراز یک انبار:
                    try { ExecuteMigration(db, @"ALTER FUNCTION [dbo].[TARAZ_ANBAR_KHAS](@FORMS___F_MENU_ANBAR_TARAZ___DT2 BIGINT, @ANB INT)
RETURNS TABLE
AS
RETURN(
    WITH BaseData AS (
        SELECT
            D.CODE,
            D.NAME,
            D.KINDK,
            D.VAHED,
            D.RADAH,
            D.N_FANI,
            A.CODE AS ANBAR_CODE,
            A.NAMES AS ANBAR_NAME,
            G.NAMES AS grname,
            ISNULL(FSK.MEG, 0) AS MEG, -- مقدار اولیه
            ISNULL(FSK.SumOfMABL_A, 0) AS SumOfMABL_A, -- مبلغ اولیه
            ISNULL(KH.SMEG, 0) AS MEGHKH, -- مقدار افزایش
            ISNULL(KH.SMABL_K, 0) AS MABKH_Raw, -- مبلغ خالص افزایشی طبق تراکنش‌ها
            ISNULL(FR.MEG, 0) AS MEGFR -- مقدار کاهش
        FROM dbo.STUF_DEF D
        INNER JOIN dbo.STUF_FSK SF ON D.CODE = SF.CODE AND SF.ANBAR = @ANB
        INNER JOIN dbo.TCOD_ANBAR A ON SF.ANBAR = A.CODE
        LEFT JOIN dbo.TCOD_STUFGROUP G ON D.RADAH = G.CODE
        LEFT JOIN dbo.MOG_FSK_A FSK ON D.CODE = FSK.CODE AND FSK.ANBAR = SF.ANBAR
        LEFT JOIN dbo.MOG_KH_A(@FORMS___F_MENU_ANBAR_TARAZ___DT2) KH ON D.CODE = KH.CODE AND KH.ANBAR = SF.ANBAR
        LEFT JOIN dbo.MOG_FR_A(@FORMS___F_MENU_ANBAR_TARAZ___DT2) FR ON D.CODE = FR.CODE AND FR.ANBAR = SF.ANBAR
        WHERE D.KINDK = 1
    )
    SELECT TOP 100 PERCENT
        B.CODE,
        B.MEG,
        B.SumOfMABL_A,
        B.MEGHKH,
        CAST(B.MABKH_Raw AS BIGINT) AS MABKH,
        B.MEGFR,
        
        -- محاسبه مبلغ کاهش (صادره) به عنوان رقم تراز کننده معادله
        CAST(B.SumOfMABL_A + B.MABKH_Raw - ((B.MEG + B.MEGHKH - B.MEGFR) * ISNULL((
                -- فراخوانی با 0 برای جلوگیری از بالا آمدن رکورد موجودی اولیه
                SELECT TOP 1 k.avrage
                FROM dbo.KA_KH(0) k
                WHERE k.CODE = B.CODE AND k.ANBAR = B.ANBAR_CODE
                  AND k.DATE_N <= @FORMS___F_MENU_ANBAR_TARAZ___DT2
                  AND k.avrage > 0
                ORDER BY k.DATE_N DESC, k.IDD DESC
            ), ISNULL(B.SumOfMABL_A / NULLIF(B.MEG, 0), 0))
        ) AS BIGINT) AS MABFR,
        
        (B.MEG + B.MEGHKH - B.MEGFR) AS MEGMA,
        
        -- محاسبه مبلغ نهایی دقیقاً مشابه کارت انبار با آخرین فی میانگین معتبر
        CAST((B.MEG + B.MEGHKH - B.MEGFR) * ISNULL((
                SELECT TOP 1 k.avrage
                FROM dbo.KA_KH(0) k
                WHERE k.CODE = B.CODE AND k.ANBAR = B.ANBAR_CODE
                  AND k.DATE_N <= @FORMS___F_MENU_ANBAR_TARAZ___DT2
                  AND k.avrage > 0
                ORDER BY k.DATE_N DESC, k.IDD DESC
            ), ISNULL(B.SumOfMABL_A / NULLIF(B.MEG, 0), 0))
        AS BIGINT) AS MABMA,
        
        B.NAME,
        B.ANBAR_CODE AS ANBAR,
        B.ANBAR_NAME AS NAMES,
        CAST(B.CODE AS INT) AS VCOD,
        B.KINDK,
        B.VAHED,
        B.RADAH,
        B.grname,
        B.N_FANI
    FROM BaseData B
    ORDER BY B.NAME
);"); } catch { }

                    //اصلاح محاسبه مبلغ موجودی در تراز کل انبار ها:
                    try { ExecuteMigration(db, @"ALTER VIEW [dbo].[TARAZ_ANBAR_KOL]
AS
-- 1. استخراج تمام تراکنش‌ها از تابع کارت انبار با مشخص کردن ردیف برای آخرین فی معتبر هر انبار
WITH Ledger AS (
    SELECT
        CODE,
        ANBAR,
        MEG,
        avrage,
        -- اولویت‌بندی برای پیدا کردن آخرین رکورد: 
        -- رکوردهای دارای فی معتبر (بزرگتر از صفر) در اولویت قرار می‌گیرند، سپس بر اساس تاریخ و شناسه نزولی مرتب می‌شوند
        ROW_NUMBER() OVER(
            PARTITION BY CODE, ANBAR 
            ORDER BY CASE WHEN avrage > 0 THEN 0 ELSE 1 END, DATE_N DESC, IDD DESC
        ) AS rn
    FROM dbo.KA_KH(0)
),

-- 2. محاسبه موجودی نهایی و پیدا کردن آخرین فی میانگین به تفکیک ""هر کالا در هر انبار""
WarehouseAgg AS (
    SELECT
        CODE,
        ANBAR,
        SUM(MEG) AS FinalQty, -- جمع جبری مقادیر وارده و صادره = مقدار نهایی در این انبار
        MAX(CASE WHEN rn = 1 AND avrage > 0 THEN avrage ELSE 0 END) AS LastAvg -- استخراج آخرین فی
    FROM Ledger
    GROUP BY CODE, ANBAR
),

-- 3. ارزش‌گذاری کالا در هر انبار و سپس جمع زدن آن‌ها برای رسیدن به ارزش واقعی کل کالا
ItemTrueValue AS (
    SELECT
        CODE,
        -- مبلغ نهایی کل = جمع (مقدار نهایی هر انبار × آخرین فی همان انبار)
        SUM(CAST(FinalQty * LastAvg AS BIGINT)) AS TrueTotalMABMA
    FROM WarehouseAgg
    GROUP BY CODE
),

-- 4. جمع‌آوری داده‌های پایه از ویوهای قبلی سیستم (جهت سازگاری با سایر بخش‌ها)
BaseData AS (
    SELECT
        D.CODE,
        D.NAME,
        D.KINDK,
        D.N_FANI,
        G.GHEMAT,
        ISNULL(FSK.MEG, 0) AS MEG,                 -- مقدار اولیه کل
        ISNULL(FSK.SumOfMABL_A, 0) AS SumOfMABL_A, -- مبلغ اولیه کل
        ISNULL(KH.MEG, 0) AS MEGHKH,               -- مقدار افزایشی کل
        ISNULL(KH.SumOfMABL_K, 0) AS MABKH_Raw,    -- مبلغ افزایشی کل
        ISNULL(FR.MEG, 0) AS MEGFR,                -- مقدار کاهشی کل
        ISNULL(ITV.TrueTotalMABMA, 0) AS TrueMABMA -- مبلغ موجودی نهایی دقیق (حاصل جمع انبارها)
    FROM dbo.STUF_DEF D
    LEFT OUTER JOIN dbo.MOG_FSK FSK ON D.CODE = FSK.CODE
    LEFT OUTER JOIN dbo.MOG_KH KH ON D.CODE = KH.CODE
    LEFT OUTER JOIN dbo.mog_fr FR ON D.CODE = FR.CODE
    LEFT OUTER JOIN dbo.GHEYMAT_TAMAM G ON D.CODE = G.CODE
    -- اتصال به جدول ارزش‌گذاری دقیق
    LEFT OUTER JOIN ItemTrueValue ITV ON D.CODE = ITV.CODE
    WHERE D.KINDK = 1
)

-- 5. خروجی نهایی و تراز کردن معادله حسابداری
SELECT TOP 100 PERCENT
    B.CODE,
    B.MEG,
    B.SumOfMABL_A,
    B.MEGHKH,
    CAST(B.MABKH_Raw AS BIGINT) AS MABKH,
    B.MEGFR,

    -- =================================================================================
    -- محاسبه مبلغ کاهش (صادره) کل به عنوان رقم تراز کننده
    -- مبلغ صادره = (مبلغ اولیه + مبلغ وارده) - مبلغ نهایی دقیق کل
    -- با این کار، هرگونه خطای گردکردن ریالی اعشار بین انبارها کاملاً خنثی می‌شود
    -- =================================================================================
    CAST(B.SumOfMABL_A + B.MABKH_Raw - B.TrueMABMA AS BIGINT) AS MABFR,

    (B.MEG + B.MEGHKH - B.MEGFR) AS MEGMA,

    -- جایگذاری مبلغ نهایی کل کالا که دقیقاً از جمع ارزش تک‌تک انبارها به دست آمده است
    CAST(B.TrueMABMA AS BIGINT) AS MABMA,

    B.NAME,
    CAST(B.CODE AS INT) AS VCOD,
    B.KINDK,
    B.GHEMAT,
    B.N_FANI
FROM BaseData B
ORDER BY B.NAME;"); } catch { }

                    // رفع تکرار ردیف‌ها در گزارش موجودی/تراز انبار:
                    // GHAEYMAT_TAMAM_SUB به ازای هر سند تولید (FNUMB) یک ردیف دارد، بنابراین اتصال
                    // مستقیم GHEYMAT_TAMAM روی CODE در AKMOGUDI_KOL_ANBAR، TARAZ_ANBAR_KOL و
                    // TARAZ_ANBAR_KHAS_GRP ردیف‌ها (و جمع‌های مبلغی) را چند برابر می‌کرد.
                    // اکنون فقط آخرین سند تولید هر کالا (بر اساس DATE_ACTIV سپس FNUMB) برگردانده می‌شود.
                    try { ExecuteMigration(db, @"CREATE OR ALTER VIEW [dbo].[GHEYMAT_TAMAM]
AS
SELECT T.CODE, T.GHEMAT, T.FNUMB
FROM (
    SELECT S.CODE,
           S.SumOfMABLK + S.SumOfIMBIBE_SAR + S.SumOfIMBIBE_MANF AS GHEMAT,
           S.FNUMB,
           ROW_NUMBER() OVER (PARTITION BY S.CODE ORDER BY ISNULL(H.DATE_ACTIV, 0) DESC, S.FNUMB DESC) AS RN
    FROM dbo.GHAEYMAT_TAMAM_SUB AS S
    LEFT OUTER JOIN dbo.HEAD_MANF AS H ON H.FNUMB = S.FNUMB
) AS T
WHERE T.RN = 1;"); } catch { }

                    try { ExecuteMigration(db, $@"ALTER TABLE [dbo].[PGET_LST] ADD [MHAZ_NO] [int] NULL"); } catch { } // اضافه کردن مرکز هزینه به خزانه
                    try { ExecuteMigration(db, $@"ALTER TABLE [dbo].[TR_PGET_LST] ADD [MHAZ_NO] [int] NULL"); } catch { } // اضافه کردن مرکز هزینه به جدول تاریخچه خزانه

                    try { ExecuteMigration(db, $@"CREATE OR ALTER FUNCTION [dbo].[MOGHA_ANBAR] (@dt2 INT, @ANBAR INT, @KOL INT)
RETURNS TABLE
AS
RETURN (
    WITH
    avl_sub AS (
        -- موجودی اولیه
        SELECT CODE, SUM(MOGODI_A) AS MEG, SUM(MABL_A) AS SumOfMABL_A, ANBAR
        FROM dbo.STUF_FSK
        GROUP BY CODE, ANBAR
        HAVING ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))

        UNION ALL

        -- خرید، برگشت فروش، تولید، سایر ورودی (TAG 1,7,9,24)
        SELECT i.CODE, SUM(i.MEGHk), SUM(i.MABL_K), i.ANBAR
        FROM dbo.HEAD_LST h INNER JOIN dbo.INVO_LST i ON h.TAG = i.TAG AND h.NUMBER = i.NUMBER
        WHERE i.TAG IN (1, 7, 9, 24, 32, 33) AND h.DATE_N <= @dt2
        GROUP BY i.CODE, i.ANBAR
        HAVING i.ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))

        UNION ALL

        -- ایجاد موجودی (TAG 22)
        SELECT i.CODE, SUM(i.MEGH_MAR), SUM(i.MABL * i.MEGH_MAR), i.ANBAR
        FROM dbo.HEAD_LST h INNER JOIN dbo.INVO_LST i ON h.TAG = i.TAG AND h.NUMBER = i.NUMBER
        WHERE i.TAG = 22 AND h.DATE_N <= @dt2 AND i.MEGH_MAR <> 0
        GROUP BY i.CODE, i.ANBAR
        HAVING i.ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))

        UNION ALL

        -- ورودی از انتقال (TAG 5 - انبار مقصد)
        SELECT i.CODE, SUM(i.MEGHk), SUM(i.MABL_K), i.ANBARF
        FROM dbo.HEAD_LST h INNER JOIN dbo.INVO_LST i ON h.TAG = i.TAG AND h.NUMBER = i.NUMBER
        WHERE i.TAG = 5 AND h.DATE_N <= @dt2
        GROUP BY i.CODE, i.ANBARF
        HAVING i.ANBARF LIKE CAST(@ANBAR AS NVARCHAR(10))

        UNION ALL

        -- ورودی از تبدیل کالا (TAG 30 — انبار و کالای مقصد)
        --
        -- ⚠️ برخلاف همه‌ی شاخه‌های بالا، کد کالا از N_RASID می‌آید نه از
        -- CODE: روی برگه‌ی تبدیل، CODE کالای مبدأ است و کالای مقصد در
        -- N_RASID نشسته. مقدارش هم MEGH_MAR است، که اینجا «مرجوعی»
        -- نیست — مقدارِ ورود است (توضیح در 41-item-conversion.sql).
        -- همان Server/Database/21-mogha-anbar-tiebreak-fix.sql ِ سفیر؛ بی این سه شاخه، برگه‌ی تبدیل
        -- از دیدِ این تابع (مغایرتِ انبار، AUD-33 ِ ممیز) اصلاً ثبت نشده بود.
        SELECT i.N_RASID, SUM(i.MEGH_MAR), SUM(i.MABL_K), CAST(i.ANBARF AS INT)
        FROM dbo.HEAD_LST h INNER JOIN dbo.INVO_LST i ON h.TAG = i.TAG AND h.NUMBER = i.NUMBER
        WHERE i.TAG = 30 AND h.DATE_N <= @dt2
              AND i.N_RASID IS NOT NULL AND i.ANBARF IS NOT NULL AND i.MEGH_MAR > 0
        GROUP BY i.N_RASID, CAST(i.ANBARF AS INT)
        HAVING CAST(i.ANBARF AS INT) LIKE CAST(@ANBAR AS NVARCHAR(10))

        UNION ALL

        -- انبارگردانی (ورودی)
        SELECT l.CODE, SUM((l.MOG - l.NUM3) * -1), SUM(ABS(l.MOG - l.NUM3) * l.MABL), a.GRD_ANBAR
        FROM dbo.ANBGRD_LST l INNER JOIN dbo.ANBGRD_HEAD a ON l.GRD_NUM = a.GRD_NUM
        WHERE a.GRD_DATE <= @dt2 AND a.N_S IS NOT NULL
              AND a.GRD_ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))
        GROUP BY l.CODE, a.GRD_ANBAR
        HAVING SUM((l.MOG - l.NUM3) * -1) >= 0

        UNION ALL

        -- برگشت فروش (TAG مجازی 4): کالا از مشتری به انبار برمی‌گردد (ورودی)
        SELECT i.CODE, SUM(i.MEGH_MAR), SUM(i.MABL * i.MEGH_MAR), i.ANBAR
        FROM dbo.BACK_HEAD bh
             INNER JOIN dbo.INVO_LST i ON bh.ta = i.TAG AND bh.NUMBER1 = i.NUMBER
        WHERE bh.ta + 2 = 4 AND i.MEGH_MAR <> 0 AND bh.DATE_N <= @dt2
        GROUP BY i.CODE, i.ANBAR
        HAVING i.ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))
    ),
    avl AS (
        SELECT CODE, SUM(NULLIF(MEG, 0)) AS SMEGH, SUM(SumOfMABL_A) AS SMABLA, ANBAR
        FROM avl_sub
        GROUP BY CODE, ANBAR
    ),
    fr_sub AS (
        -- فروش، انتقال، برگشت خرید، سایر خروجی (TAG 2,5,8,10,11,26)
        SELECT i.CODE, SUM(i.MEGHk) AS MEG, i.ANBAR
        FROM dbo.HEAD_LST h INNER JOIN dbo.INVO_LST i ON h.TAG = i.TAG AND h.NUMBER = i.NUMBER
        WHERE i.TAG IN (2, 5, 8, 10, 11, 26) AND h.DATE_N <= @dt2
        GROUP BY i.CODE, i.ANBAR
        HAVING i.ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))

        UNION ALL

        -- خروجی از تبدیل کالا (TAG 30 — انبار و کالای مبدأ)
        --
        -- عمداً جدا از فهرست بالا: آن‌جا فرمول MEGHk است و درست هم هست،
        -- ولی اگر ۳۰ را داخلش می‌گذاشتیم، شاخه‌ی ورودِ بالا هم همان
        -- ردیف را با CODE مبدأ می‌دید و کالای مبدأ دو بار شمرده می‌شد.
        SELECT i.CODE, SUM(i.MEGHk), i.ANBAR
        FROM dbo.HEAD_LST h INNER JOIN dbo.INVO_LST i ON h.TAG = i.TAG AND h.NUMBER = i.NUMBER
        WHERE i.TAG = 30 AND h.DATE_N <= @dt2
        GROUP BY i.CODE, i.ANBAR
        HAVING i.ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))

        UNION ALL

        -- انبارگردانی (خروجی)
        SELECT l.CODE, SUM(l.MOG - l.NUM3), a.GRD_ANBAR
        FROM dbo.ANBGRD_LST l INNER JOIN dbo.ANBGRD_HEAD a ON l.GRD_NUM = a.GRD_NUM
        WHERE a.GRD_DATE <= @dt2 AND a.N_S IS NOT NULL
              AND a.GRD_ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))
        GROUP BY l.CODE, a.GRD_ANBAR
        HAVING SUM(l.MOG - l.NUM3) > 0

        UNION ALL

        -- تعمیر (TAG 20)
        SELECT i.CODE, SUM(i.MEGHK), i.ANBAR
        FROM dbo.HEAD_LST h INNER JOIN dbo.INVO_LST i ON h.TAG = i.TAG AND h.NUMBER = i.NUMBER
        WHERE i.TAG = 20 AND h.DATE_N <= @dt2 AND (h.TAMIR = 1 OR h.TAMIR = 4)
        GROUP BY i.CODE, i.ANBAR
        HAVING i.ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))

        UNION ALL

        -- برگشت خرید (TAG مجازی 3): کالا به تأمین‌کننده برمی‌گردد (خروجی)
        SELECT i.CODE, SUM(i.MEGH_MAR) AS MEG, i.ANBAR
        FROM dbo.BACK_HEAD bh
             INNER JOIN dbo.INVO_LST i ON bh.ta = i.TAG AND bh.NUMBER1 = i.NUMBER
        WHERE bh.ta + 2 = 3 AND i.MEGH_MAR <> 0 AND bh.DATE_N <= @dt2
        GROUP BY i.CODE, i.ANBAR
        HAVING i.ANBAR LIKE CAST(@ANBAR AS NVARCHAR(10))
    ),
    fr AS (
        SELECT CODE, SUM(MEG) AS MEG, ANBAR
        FROM fr_sub
        GROUP BY CODE, ANBAR
    ),
    -- مرتب‌سازی مطابق کارت انبار: DATE_N، BARGAH (از TAGCOD)، NUMBER
    lastav_base AS (
        SELECT i.CODE, i.ANBAR, i.AVRAGE AS AVRAGE, h.DATE_N, t.BARGAH, i.NUMBER, i.ID
        FROM dbo.INVO_LST i
             INNER JOIN dbo.HEAD_LST h ON i.NUMBER = h.NUMBER AND i.TAG = h.TAG
             INNER JOIN dbo.TAGCOD t ON i.TAG = t.CODE
        WHERE h.DATE_N <= @dt2 AND i.TAG IN (1, 7, 9, 24)

        UNION ALL

        -- برگشت به انبار (TAG 32/33): AVRAGE نرخِ منجمدِ خروج است؛ میانگینِ بعد از ورود در AVRAGE2
        SELECT i.CODE, i.ANBAR, i.AVRAGE2, h.DATE_N, t.BARGAH, i.NUMBER, i.ID
        FROM dbo.INVO_LST i
             INNER JOIN dbo.HEAD_LST h ON i.NUMBER = h.NUMBER AND i.TAG = h.TAG
             INNER JOIN dbo.TAGCOD t ON i.TAG = t.CODE
        WHERE h.DATE_N <= @dt2 AND i.TAG IN (32, 33)

        UNION ALL

        -- وارده از انتقال (ANBARF = انبار مقصد)
        SELECT i.CODE, i.ANBARF, i.AVRAGE2, h.DATE_N, t.BARGAH, i.NUMBER, i.ID
        FROM dbo.INVO_LST i
             INNER JOIN dbo.HEAD_LST h ON i.NUMBER = h.NUMBER AND i.TAG = h.TAG
             INNER JOIN dbo.TAGCOD t ON i.TAG = t.CODE
        WHERE h.DATE_N <= @dt2 AND i.TAG = 5

        UNION ALL

        -- وارده از تبدیل کالا: نرخِ کالای مقصد در AVRAGE2 نشسته، همان‌جا
        -- که انتقالی هم می‌نشیند. BARGAH از TAGCOD کد ۳۱ می‌آید چون این
        -- رویداد سمتِ *ورود* است و باید با ورودها مرتب شود، نه با خروجِ
        -- همان برگه.
        SELECT i.N_RASID, CAST(i.ANBARF AS INT), i.AVRAGE2, h.DATE_N, t.BARGAH, i.NUMBER, i.ID
        FROM dbo.INVO_LST i
             INNER JOIN dbo.HEAD_LST h ON i.NUMBER = h.NUMBER AND i.TAG = h.TAG
             INNER JOIN dbo.TAGCOD t ON t.CODE = 31
        WHERE h.DATE_N <= @dt2 AND i.TAG = 30
              AND i.N_RASID IS NOT NULL AND i.ANBARF IS NOT NULL
    ),
    -- وقتی یک سند یک کالا را در چند ردیف با نرخ‌های متفاوت ثبت کرده
    -- (مثلاً دو محموله‌ی هم‌روز با نرخ فرق)، ردیف‌ها در
    -- (DATE_N,BARGAH,NUMBER) کاملاً هم‌تراز می‌شوند و بدون تای‌برک نهایی،
    -- ROW_NUMBER بین اجراهای مختلف می‌تواند هرکدام را انتخاب کند —
    -- نتیجه‌ی MABLK بدون هیچ تغییری در داده، بین دو اجرای پشت‌سرهم عوض
    -- می‌شد. id DESC (آخرین ردیفی که نوشته شده) درست است: نرخِ روی id
    -- بزرگ‌تر همان نرخی است که اسناد *بعدی* (AVRAGE2شان) واقعاً استفاده
    -- کرده‌اند — یعنی موتور نرخ میانگین بعد از پردازش هر دو ردیف همین
    -- سند، روی همین عدد نهایی نشسته. تأیید شد: با این تای‌برک، MABLK
    -- کد ۳۰۹۲/انبار۳ دقیقاً با مانده‌ی حسابداری برابر شد (تا ریال).
    lastav AS (
        SELECT CODE, ANBAR, AVRAGE,
               ROW_NUMBER() OVER (PARTITION BY CODE, ANBAR ORDER BY DATE_N DESC, BARGAH DESC, NUMBER DESC, ID DESC) AS rn
        FROM lastav_base
    ),
    kart_anbar AS (
        SELECT
            sf.CODE,
            sf.ANBAR,
            ROUND(ISNULL(ISNULL(avl.SMEGH, 0) - ISNULL(fr.MEG, 0), 0), 2) AS MAND,
            ISNULL(
                COALESCE(la.AVRAGE, sf.FI_A, 0) *
                ROUND(ISNULL(ISNULL(avl.SMEGH, 0) - ISNULL(fr.MEG, 0), 0), 2),
                0
            ) AS MABLK
        FROM dbo.STUF_FSK sf
        INNER JOIN avl ON sf.CODE = avl.CODE AND sf.ANBAR = avl.ANBAR
        LEFT  JOIN fr  ON sf.CODE = fr.CODE  AND sf.ANBAR = fr.ANBAR
        LEFT  JOIN (SELECT CODE, ANBAR, AVRAGE FROM lastav WHERE rn = 1) la
               ON sf.CODE = la.CODE AND sf.ANBAR = la.ANBAR
        WHERE sf.ANBAR = @ANBAR
    ),
    hesab AS (
        SELECT d.HES_K, d.HES_M, SUM(d.BED - d.BES) AS mand, d.HES_T, d.HES
        FROM dbo.DEED_DTL d INNER JOIN dbo.DEED_HED h ON d.N_S = h.N_S
        WHERE h.DATE_S <= @dt2 AND d.HES_K = @KOL AND d.HES_M = @ANBAR
        GROUP BY d.HES_K, d.HES_M, d.HES_T, d.HES
    )
    SELECT
        ka.CODE,
        ROUND(ka.MABLK, 0)                                                             AS MABLK,
        ka.MAND,
        ISNULL(he.mand, 0)                                                             AS mab,
        CASE WHEN (ka.MABLK - ISNULL(he.mand, 0)) > 0
             THEN ROUND(ka.MABLK - ISNULL(he.mand, 0), 0)
             ELSE 0 END                                                                AS tafBED,
        CASE WHEN (ka.MABLK - ISNULL(he.mand, 0)) <= 0
             THEN ROUND(ka.MABLK - ISNULL(he.mand, 0), 0) * -1
             ELSE 0 END                                                                AS TAFBES,
        he.HES_T,
        he.HES_K,
        he.HES_M,
        he.HES
    FROM kart_anbar ka
    LEFT JOIN hesab he ON ka.CODE = he.HES_T
);"); } catch { }

                    try { ExecuteMigration(db, $@"
IF NOT EXISTS (SELECT 1 FROM sys.objects
               WHERE object_id = OBJECT_ID(N'dbo.IVO_EXTENDED') AND type = 'U')
BEGIN
    CREATE TABLE [dbo].[IVO_EXTENDED] (
        [seq]  INT      IDENTITY(1,1) NOT NULL CONSTRAINT PK_IVO_EXTENDED PRIMARY KEY CLUSTERED,
        [id]   BIGINT   NOT NULL,
        [FLD1] FLOAT    NULL CONSTRAINT DF_IVO_EXTENDED_FLD1  DEFAULT ((0)),
        [FLD2] FLOAT    NULL CONSTRAINT DF_IVO_EXTENDED_FLD2  DEFAULT ((0)),
        [FLD3] FLOAT    NULL CONSTRAINT DF_IVO_EXTENDED_FLD3  DEFAULT ((0)),
        [FLD4] FLOAT    NULL CONSTRAINT DF_IVO_EXTENDED_FLD4  DEFAULT ((0)),
        [FLD5] FLOAT    NULL CONSTRAINT DF_IVO_EXTENDED_FLD5  DEFAULT ((0)),
        [FLD6] FLOAT    NULL CONSTRAINT DF_IVO_EXTENDED_FLD6  DEFAULT ((0)),
        [FLD7] FLOAT    NULL CONSTRAINT DF_IVO_EXTENDED_FLD7  DEFAULT ((0)),
        [FLD8] FLOAT    NULL CONSTRAINT DF_IVO_EXTENDED_FLD8  DEFAULT ((0)),
        [FLD9] FLOAT    NULL CONSTRAINT DF_IVO_EXTENDED_FLD9  DEFAULT ((0)),
        [FLD10] FLOAT   NULL CONSTRAINT DF_IVO_EXTENDED_FLD10 DEFAULT ((0)),
        [FLD11] NVARCHAR(50) NULL CONSTRAINT DF_IVO_EXTENDED_FLD11 DEFAULT (N''),  -- کلی فرم
        [FLD12] FLOAT   NULL CONSTRAINT DF_IVO_EXTENDED_FLD12 DEFAULT ((0)),  -- استاف
        [FLD13] FLOAT   NULL CONSTRAINT DF_IVO_EXTENDED_FLD13 DEFAULT ((0)),  -- اشیرشیا
        [FLD14] NVARCHAR(50) NULL CONSTRAINT DF_IVO_EXTENDED_FLD14 DEFAULT (N''),  -- ذرات سوخته
        [CRT]   DATETIME NULL CONSTRAINT DF_IVO_EXTENDED_CRT  DEFAULT (GETDATE()),
        [UID]   INT      NULL,
        CONSTRAINT [FK_IVO_EXTENDED_INVO_LST] FOREIGN KEY ([id])
            REFERENCES [dbo].[INVO_LST] ([id])
            ON UPDATE CASCADE ON DELETE CASCADE
    );
    CREATE INDEX IX_IVO_EXTENDED_id ON dbo.IVO_EXTENDED (id);
    PRINT 'IVO_EXTENDED created with new structure.';
END
ELSE
BEGIN
    -- ============================================================
    -- CASE B: Table exists — migrate step by step
    -- ============================================================

    -- Step 1: Drop the PRIMARY KEY on id
    --   NOTE: The FK (FK_IVO_EXTENDED_INVO_LST) points FROM id TO INVO_LST.id
    --   No other table points TO IVO_EXTENDED.id, so the PK can be dropped
    --   without touching the FK constraint.
    DECLARE @pkName NVARCHAR(256);
    SELECT @pkName = kc.name
    FROM sys.key_constraints kc
    JOIN sys.index_columns ic
        ON ic.object_id = kc.parent_object_id AND ic.index_id = kc.unique_index_id
    JOIN sys.columns c
        ON c.object_id = ic.object_id AND c.column_id = ic.column_id
    WHERE kc.parent_object_id = OBJECT_ID('dbo.IVO_EXTENDED')
      AND kc.type = 'PK'
      AND c.name = 'id';

    IF @pkName IS NOT NULL
    BEGIN
        EXEC('ALTER TABLE dbo.IVO_EXTENDED DROP CONSTRAINT [' + @pkName + ']');
        PRINT 'Dropped PK: ' + @pkName;
    END

    -- Step 2a: Add seq IDENTITY column (separate guard from Step 2b so a partial-run is recoverable)
    IF NOT EXISTS (SELECT 1 FROM sys.columns
                   WHERE object_id = OBJECT_ID('dbo.IVO_EXTENDED') AND name = 'seq')
    BEGIN
        ALTER TABLE dbo.IVO_EXTENDED ADD [seq] INT IDENTITY(1,1) NOT NULL;
        PRINT 'Added seq column.';
    END

    -- Step 2b: Add PK on seq (guarded independently so re-run fixes a partially-run script)
    IF NOT EXISTS (SELECT 1 FROM sys.key_constraints
                   WHERE name = 'PK_IVO_EXTENDED'
                     AND parent_object_id = OBJECT_ID('dbo.IVO_EXTENDED'))
    BEGIN
        ALTER TABLE dbo.IVO_EXTENDED
            ADD CONSTRAINT PK_IVO_EXTENDED PRIMARY KEY CLUSTERED ([seq]);
        PRINT 'Added PK constraint on seq.';
    END

    -- Step 3: Index on id for fast parent-record lookups
    IF NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE name = 'IX_IVO_EXTENDED_id'
                     AND object_id = OBJECT_ID('dbo.IVO_EXTENDED'))
    BEGIN
        CREATE INDEX IX_IVO_EXTENDED_id ON dbo.IVO_EXTENDED (id);
        PRINT 'Created index IX_IVO_EXTENDED_id.';
    END

    -- Step 4: Add FLD11 with DEFAULT ((0))
    IF COL_LENGTH('dbo.IVO_EXTENDED', 'FLD11') IS NOT NULL AND (SELECT system_type_id FROM sys.columns WHERE object_id = OBJECT_ID('dbo.IVO_EXTENDED') AND name = 'FLD11') = 62
    BEGIN
        ALTER TABLE dbo.IVO_EXTENDED DROP CONSTRAINT IF EXISTS DF_IVO_EXTENDED_FLD11;
        ALTER TABLE dbo.IVO_EXTENDED ALTER COLUMN [FLD11] NVARCHAR(50) NULL;
        ALTER TABLE dbo.IVO_EXTENDED ADD CONSTRAINT DF_IVO_EXTENDED_FLD11 DEFAULT (N'') FOR [FLD11];
        PRINT 'Altered FLD11 to NVARCHAR(50)';
    END
    ELSE IF COL_LENGTH('dbo.IVO_EXTENDED', 'FLD11') IS NULL
    BEGIN
        ALTER TABLE dbo.IVO_EXTENDED ADD [FLD11] NVARCHAR(50) NULL CONSTRAINT DF_IVO_EXTENDED_FLD11 DEFAULT (N'');
        PRINT 'Added FLD11 (کلی فرم).';
    END
    -- Step 5: Add FLD12 with DEFAULT ((0))
    IF NOT EXISTS (SELECT 1 FROM sys.columns
                   WHERE object_id = OBJECT_ID('dbo.IVO_EXTENDED') AND name = 'FLD12')
    BEGIN
        ALTER TABLE dbo.IVO_EXTENDED ADD [FLD12] FLOAT NULL CONSTRAINT DF_IVO_EXTENDED_FLD12 DEFAULT ((0));
        PRINT 'Added FLD12 (استاف).';
    END

    -- Step 6: Add FLD13 with DEFAULT ((0))
    IF NOT EXISTS (SELECT 1 FROM sys.columns
                   WHERE object_id = OBJECT_ID('dbo.IVO_EXTENDED') AND name = 'FLD13')
    BEGIN
        ALTER TABLE dbo.IVO_EXTENDED ADD [FLD13] FLOAT NULL CONSTRAINT DF_IVO_EXTENDED_FLD13 DEFAULT ((0));
        PRINT 'Added FLD13 (اشیرشیا).';
    END

    -- Step 7: Add FLD14 with DEFAULT ((0))
    IF COL_LENGTH('dbo.IVO_EXTENDED', 'FLD14') IS NOT NULL AND (SELECT system_type_id FROM sys.columns WHERE object_id = OBJECT_ID('dbo.IVO_EXTENDED') AND name = 'FLD14') = 62
    BEGIN
        ALTER TABLE dbo.IVO_EXTENDED DROP CONSTRAINT IF EXISTS DF_IVO_EXTENDED_FLD14;
        ALTER TABLE dbo.IVO_EXTENDED ALTER COLUMN [FLD14] NVARCHAR(50) NULL;
        ALTER TABLE dbo.IVO_EXTENDED ADD CONSTRAINT DF_IVO_EXTENDED_FLD14 DEFAULT (N'') FOR [FLD14];
        PRINT 'Altered FLD14 to NVARCHAR(50)';
    END
    ELSE IF COL_LENGTH('dbo.IVO_EXTENDED', 'FLD14') IS NULL
    BEGIN
        ALTER TABLE dbo.IVO_EXTENDED ADD [FLD14] NVARCHAR(50) NULL CONSTRAINT DF_IVO_EXTENDED_FLD14 DEFAULT (N'');
        PRINT 'Added FLD14 (ذرات سوخته).';
    END
END
"); } catch { }
                }

                //پورسانت ویزیتور به تفکیک انبارِ ارسال بار
                //هزینه‌ی پورسانتِ باری که از دفتر یزد رفته باید از بارِ کارخانه جدا شود؛ ملاکِ دقیق،
                //انبارِ خودِ سطرهای فاکتور است نه واحدِ کاربرِ ثبت‌کننده (DEPATMAN). اگر یک فاکتور از
                //چند انبار بار شده باشد، پورسانتِ فاکتور به نسبتِ مبلغ خالصِ سطرهای هر انبار تسهیم می‌شود.
                //مبنای مبلغ عیناً همان چیزی است که dbo.CalculateVisitorPorsant استفاده می‌کند:
                //MABL_K - N_MOIN روی سطرهای غیرجایزه (JAY = 0).
                try { ExecuteMigration(db, @"IF OBJECT_ID(N'dbo.VISITOR_PORSANT_ANBAR', N'V') IS NOT NULL
                                       PRINT N'Preserving VISITOR_PORSANT_ANBAR for CREATE OR ALTER'"); } catch { }
                try
                {
                    ExecuteMigration(db, @"CREATE OR ALTER VIEW dbo.VISITOR_PORSANT_ANBAR
AS
SELECT
    vd.ID                        AS PORSANT_ID,
    vd.NUMBER,
    vd.TAG,
    vd.CUST_NO,
    sh.ANBAR,
    ISNULL(ta.NAMES, N'نامشخص')  AS ANBAR_NAME,
    sh.MABL_ANBAR,
    tot.MABL_KOL,
    tot.ANBAR_COUNT,
    CASE WHEN ISNULL(tot.MABL_KOL, 0) = 0 THEN 0
         ELSE sh.MABL_ANBAR / tot.MABL_KOL
    END                          AS RATIO,
    CASE WHEN ISNULL(tot.MABL_KOL, 0) = 0 THEN 0
         ELSE ROUND(ISNULL(vd.PURSANT, 0) * sh.MABL_ANBAR / tot.MABL_KOL, 0)
    END                          AS PURSANT_ANBAR
FROM dbo.VISITOR_DTL vd
    INNER JOIN
    (
        SELECT il.NUMBER, il.TAG, ISNULL(il.ANBAR, -1) AS ANBAR,
               SUM(il.MABL_K - ISNULL(il.N_MOIN, 0)) AS MABL_ANBAR
        FROM dbo.INVO_LST il
        WHERE ISNULL(il.JAY, 0) = 0
        GROUP BY il.NUMBER, il.TAG, ISNULL(il.ANBAR, -1)
    ) sh
        ON sh.NUMBER = vd.NUMBER AND sh.TAG = vd.TAG
    INNER JOIN
    (
        SELECT il.NUMBER, il.TAG,
               SUM(il.MABL_K - ISNULL(il.N_MOIN, 0)) AS MABL_KOL,
               COUNT(DISTINCT ISNULL(il.ANBAR, -1)) AS ANBAR_COUNT
        FROM dbo.INVO_LST il
        WHERE ISNULL(il.JAY, 0) = 0
        GROUP BY il.NUMBER, il.TAG
    ) tot
        ON tot.NUMBER = vd.NUMBER AND tot.TAG = vd.TAG
    LEFT OUTER JOIN dbo.TCOD_ANBAR ta
        ON ta.CODE = sh.ANBAR"); } catch { }

                //پورسانتِ پشتِ هر فاکتور برای پنجره‌ی جستجو در گردش کالا (F12)
                //KALAS سطرِ کالاست؛ پورسانت سطحِ فاکتور است، پس برای هر سطر همان پورسانتِ فاکتورش
                //تکرار می‌شود. اگر فاکتور بیش از یک ویزیتور داشته باشد، مبالغ جمع و نام‌ها کنار هم می‌آیند.
                try { ExecuteMigration(db, @"IF OBJECT_ID(N'dbo.KALAS_PORSANT', N'V') IS NOT NULL
                                       PRINT N'Preserving KALAS_PORSANT for CREATE OR ALTER'"); } catch { }
                try
                {
                    ExecuteMigration(db, @"CREATE OR ALTER VIEW dbo.KALAS_PORSANT
AS
SELECT k.*,
       v.PRS_VISITOR,
       CASE WHEN v.PRS_VISITOR_COUNT > 1
            THEN ISNULL(ch.NAME, v.PRS_VISITOR) + N' (+' + CAST(v.PRS_VISITOR_COUNT - 1 AS NVARCHAR(10)) + N')'
            ELSE ISNULL(ch.NAME, v.PRS_VISITOR)
       END AS PRS_VISITOR_NAME,
       v.PRS_DARSAD,
       v.PRS_PURSANT
FROM dbo.KALAS k
    LEFT OUTER JOIN
    (
        SELECT vd.NUMBER,
               vd.TAG,
               SUM(ISNULL(vd.PURSANT, 0)) AS PRS_PURSANT,
               SUM(ISNULL(vd.DARSAD, 0))  AS PRS_DARSAD,
               MIN(vd.CUST_NO)            AS PRS_VISITOR,
               COUNT(*)                   AS PRS_VISITOR_COUNT
        FROM dbo.VISITOR_DTL vd
        GROUP BY vd.NUMBER, vd.TAG
    ) v
        ON v.NUMBER = k.NUMBER AND v.TAG = k.TAG
    LEFT OUTER JOIN dbo.CUST_HESAB ch
        ON ch.hes = v.PRS_VISITOR"); } catch { }

                if (isCustomCall) //1405/04/12
                {

                    //Ctrl + F8 - دفتر تفضیلی - پشتیبانی از ملاحظات برگشت خرید
                    try { ExecuteMigration(db, @"
CREATE OR ALTER FUNCTION [dbo].[Q_GARDESH_KHFR_DAFTAR_SUB1] (
    @Forms___F_MENU_KOL_MOIN_TAFZIL___DT1 bigint,
    @Forms___F_MENU_KOL_MOIN_TAFZIL___DT2 bigint,
    @Forms___F_MENU_KOL_MOIN_TAFZIL___HTTAF nvarchar(50)
)
RETURNS TABLE AS RETURN (
    SELECT dbo.uiif(dbo.HEAD_LST.MAS,'=',0,dbo.HEAD_LST.DATE_N,dbo.UDATEADD(dbo.HEAD_LST.DATE_N, dbo.HEAD_LST.MAS) ) AS SDATE, dbo.HEAD_LST.NUMBER AS N_S, dbo.HEAD_LST.CUST_NO, dbo.CUST_HESAB.NAME, dbo.STUF_DEF.NAME + ' - ' + ISNULL(dbo.INVO_LST.MANDAH, ' ') + ' - ' + ISNULL(dbo.HEAD_LST.MOLAH, ' ') AS SHARH, dbo.HEAD_LST.MAS, dbo.HEAD_LST.DATE_N, dbo.INVO_LST.MEGHk - dbo.INVO_LST.MEGH_MAR AS MEGK, dbo.INVO_LST.MABL, 0 AS bes, (dbo.INVO_LST.MEGHk - dbo.INVO_LST.MEGH_MAR) * dbo.INVO_LST.MABL - ISNULL(dbo.INVO_LST.N_MOIN, 0) + ISNULL(dbo.INVO_LST.IMBAA, 0) AS bed, dbo.INVO_LST.RADIF, dbo.INVO_LST.NUMBER,dbo.INVO_LST.N_MOIN, dbo.INVO_LST.IMBAA
    FROM dbo.CUST_HESAB INNER JOIN dbo.HEAD_LST INNER JOIN dbo.STUF_DEF INNER JOIN dbo.INVO_LST ON dbo.STUF_DEF.CODE = dbo.INVO_LST.CODE ON dbo.HEAD_LST.TAG = dbo.INVO_LST.TAG AND dbo.HEAD_LST.NUMBER = dbo.INVO_LST.NUMBER ON dbo.CUST_HESAB.hes = dbo.HEAD_LST.CUST_NO
    WHERE (dbo.HEAD_LST.DATE_N BETWEEN @Forms___F_MENU_KOL_MOIN_TAFZIL___DT1 AND @Forms___F_MENU_KOL_MOIN_TAFZIL___DT2) AND (dbo.HEAD_LST.TAG = 2 OR dbo.HEAD_LST.TAG = 26 OR dbo.HEAD_LST.TAG = 4 OR dbo.HEAD_LST.TAG = 23) AND (dbo.HEAD_LST.CUST_NO = @Forms___F_MENU_KOL_MOIN_TAFZIL___HTTAF)

    UNION

    SELECT dbo.UDATEADD(dbo.HEAD_LST.DATE_N, dbo.HEAD_LST.MAS) AS SDATE, dbo.HEAD_LST.NUMBER AS N_S, dbo.HEAD_LST.CUST_NO, dbo.CUST_HESAB.NAME, dbo.STUF_DEF.NAME + ' - ' + ISNULL(dbo.INVO_LST.MANDAH,' ' ) + ' - ' + ISNULL(dbo.HEAD_LST.MOLAH,' ') AS SHARH, dbo.HEAD_LST.MAS, dbo.HEAD_LST.DATE_N, dbo.INVO_LST.MEGHk - dbo.INVO_LST.MEGH_MAR AS MEGK, dbo.INVO_LST.MABL, (dbo.INVO_LST.MEGHk - dbo.INVO_LST.MEGH_MAR) * dbo.INVO_LST.MABL AS bes, 0 AS bed, dbo.INVO_LST.RADIF, dbo.INVO_LST.NUMBER,0 as N_MOIN,0 as IMBAA
    FROM dbo.CUST_HESAB INNER JOIN dbo.HEAD_LST INNER JOIN dbo.STUF_DEF INNER JOIN dbo.INVO_LST ON dbo.STUF_DEF.CODE = dbo.INVO_LST.CODE ON dbo.HEAD_LST.TAG = dbo.INVO_LST.TAG AND dbo.HEAD_LST.NUMBER = dbo.INVO_LST.NUMBER ON dbo.CUST_HESAB.hes = dbo.HEAD_LST.CUST_NO
    WHERE (dbo.HEAD_LST.DATE_N BETWEEN @Forms___F_MENU_KOL_MOIN_TAFZIL___DT1 AND @Forms___F_MENU_KOL_MOIN_TAFZIL___DT2) AND (dbo.HEAD_LST.TAG = 1 OR dbo.HEAD_LST.TAG = 24 OR dbo.HEAD_LST.TAG = 3 OR dbo.HEAD_LST.TAG = 25) AND (dbo.HEAD_LST.CUST_NO = @Forms___F_MENU_KOL_MOIN_TAFZIL___HTTAF)

    UNION

    SELECT dbo.DEED_HED.DATE_S AS SDATE, dbo.DEED_HED.N_S, dbo.DEED_DTL.HES, dbo.CUST_HESAB.NAME, dbo.DEED_DTL.SHARH, 0 AS mas, dbo.DEED_HED.DATE_S AS SARDATE, 0 AS MEGHk, dbo.DEED_DTL.BES + dbo.DEED_DTL.BED AS mabl, dbo.DEED_DTL.BES, dbo.DEED_DTL.BED, dbo.DEED_DTL.id, 1 AS TNUMBER, 0 AS N_MOIN, 0 AS IMBAA
    FROM dbo.CUST_HESAB INNER JOIN dbo.DEED_HED INNER JOIN dbo.DEED_DTL ON dbo.DEED_HED.N_S = dbo.DEED_DTL.N_S ON dbo.CUST_HESAB.hes = dbo.DEED_DTL.HES LEFT OUTER JOIN dbo.PAY_GETD ON dbo.DEED_DTL.N_SERI = dbo.PAY_GETD.N_SERI AND dbo.DEED_DTL.BANK = dbo.PAY_GETD.BANK
    WHERE (( dbo.DEED_DTL.HES = @Forms___F_MENU_KOL_MOIN_TAFZIL___HTTAF) AND (dbo.DEED_HED.DATE_S BETWEEN @Forms___F_MENU_KOL_MOIN_TAFZIL___DT1 AND @Forms___F_MENU_KOL_MOIN_TAFZIL___DT2) AND (dbo.DEED_DTL.RADIF IS NULL)) OR (( dbo.DEED_DTL.HES = @Forms___F_MENU_KOL_MOIN_TAFZIL___HTTAF) AND (dbo.DEED_HED.DATE_S BETWEEN @Forms___F_MENU_KOL_MOIN_TAFZIL___DT1 AND @Forms___F_MENU_KOL_MOIN_TAFZIL___DT2) AND (dbo.DEED_HED.NO_S = 0))

    UNION

    SELECT DATE_S, 0 AS mas, HES, NAME, SHARH, MAS AS Expr3, DATE_S AS Expr1, 0 AS MEGHk, MABL, dbo.UIIF(MAND, '>=', 0, 0, ABS(MAND)) AS Expr4, dbo.UIIF(MAND, '>=', 0, MAND, 0) AS Expr5, Expr1 AS Expr2, 0 AS number,0 as N_MOIN,0 as IMBAA
    FROM dbo.Q_GARDESH_KHFR_MAND(@Forms___F_MENU_KOL_MOIN_TAFZIL___DT1, @Forms___F_MENU_KOL_MOIN_TAFZIL___HTTAF) Q_GARDESH_KHFR_MAND
)"); } catch { }

                    try { ExecuteMigration(db, @"
CREATE OR ALTER FUNCTION [dbo].[Q_GARDESH_KHFR_DAFTAR_SUB]
   (@Forms___F_MENU_KOL_MOIN_TAFZIL___DT1 bigint,
   @Forms___F_MENU_KOL_MOIN_TAFZIL___DT2 bigint,
   @Forms___F_MENU_KOL_MOIN_TAFZIL___HTTAF nvarchar(50)
   )
   RETURNS TABLE
   AS
   RETURN ( SELECT     dbo.UDATEADD(dbo.HEAD_LST.DATE_N, dbo.HEAD_LST.MAS) AS SDATE, dbo.HEAD_LST.NUMBER AS N_S, dbo.HEAD_LST.CUST_NO, dbo.CUST_HESAB.NAME,
                         dbo.STUF_DEF.NAME + ' - ' +ISNULL(dbo.INVO_LST.MANDAH,' ' ) + ' - ' + ISNULL(dbo.HEAD_LST.MOLAH,' ' ) AS SHARH, dbo.HEAD_LST.MAS, dbo.HEAD_LST.DATE_N,
                         dbo.INVO_LST.MEGHk - dbo.INVO_LST.MEGH_MAR AS MEGK, dbo.INVO_LST.MABL, 0 AS bes, (dbo.INVO_LST.MEGHk - dbo.INVO_LST.MEGH_MAR)
                         * dbo.INVO_LST.MABL AS bed, dbo.INVO_LST.RADIF, dbo.INVO_LST.NUMBER
   FROM         dbo.CUST_HESAB INNER JOIN
                         dbo.HEAD_LST INNER JOIN
                         dbo.STUF_DEF INNER JOIN
                         dbo.INVO_LST ON dbo.STUF_DEF.CODE = dbo.INVO_LST.CODE ON dbo.HEAD_LST.TAG = dbo.INVO_LST.TAG AND
                         dbo.HEAD_LST.NUMBER = dbo.INVO_LST.NUMBER ON dbo.CUST_HESAB.hes = dbo.HEAD_LST.CUST_NO
   WHERE     (dbo.HEAD_LST.DATE_N BETWEEN @Forms___F_MENU_KOL_MOIN_TAFZIL___DT1 AND @Forms___F_MENU_KOL_MOIN_TAFZIL___DT2) AND
                         (dbo.HEAD_LST.TAG = 2 OR dbo.HEAD_LST.TAG = 26 OR dbo.HEAD_LST.TAG = 4 OR dbo.HEAD_LST.TAG = 23) AND (dbo.HEAD_LST.CUST_NO = @Forms___F_MENU_KOL_MOIN_TAFZIL___HTTAF)
   UNION
   SELECT     dbo.UDATEADD(dbo.HEAD_LST.DATE_N, dbo.HEAD_LST.MAS) AS SDATE, dbo.HEAD_LST.NUMBER AS N_S, dbo.HEAD_LST.CUST_NO, dbo.CUST_HESAB.NAME,
                         dbo.STUF_DEF.NAME + ' - ' + ISNULL(dbo.INVO_LST.MANDAH,' ' ) + ' - ' + ISNULL(dbo.HEAD_LST.MOLAH,' ') AS SHARH, dbo.HEAD_LST.MAS, dbo.HEAD_LST.DATE_N,
                         dbo.INVO_LST.MEGHk - dbo.INVO_LST.MEGH_MAR AS MEGK, dbo.INVO_LST.MABL, (dbo.INVO_LST.MEGHk - dbo.INVO_LST.MEGH_MAR)
                         * dbo.INVO_LST.MABL AS bes, 0 AS bed, dbo.INVO_LST.RADIF, dbo.INVO_LST.NUMBER
   FROM         dbo.CUST_HESAB INNER JOIN
                         dbo.HEAD_LST INNER JOIN
                         dbo.STUF_DEF INNER JOIN
                         dbo.INVO_LST ON dbo.STUF_DEF.CODE = dbo.INVO_LST.CODE ON dbo.HEAD_LST.TAG = dbo.INVO_LST.TAG AND
                         dbo.HEAD_LST.NUMBER = dbo.INVO_LST.NUMBER ON dbo.CUST_HESAB.hes = dbo.HEAD_LST.CUST_NO
   WHERE     (dbo.HEAD_LST.DATE_N BETWEEN @Forms___F_MENU_KOL_MOIN_TAFZIL___DT1 AND @Forms___F_MENU_KOL_MOIN_TAFZIL___DT2) AND
                         (dbo.HEAD_LST.TAG = 1 OR dbo.HEAD_LST.TAG = 24 OR dbo.HEAD_LST.TAG = 3 OR dbo.HEAD_LST.TAG = 25) AND (dbo.HEAD_LST.CUST_NO = @Forms___F_MENU_KOL_MOIN_TAFZIL___HTTAF)
   UNION
   SELECT     ISNULL(dbo.PAY_GETD.DATE_S, dbo.DEED_HED.DATE_S) AS SDATE, dbo.DEED_HED.N_S, RTRIM(CAST(dbo.DEED_DTL.HES_K AS nvarchar))
                      + '-' + RTRIM(CAST(dbo.DEED_DTL.HES_M AS nvarchar)) + '-' + RTRIM(CAST(dbo.DEED_DTL.HES_T AS nvarchar)) AS HES, dbo.TDETA_HES.NAME,
                      dbo.DEED_DTL.SHARH, 0 AS mas, dbo.DEED_HED.DATE_S AS SARDATE, 0 AS MEGHk, dbo.DEED_DTL.BES + dbo.DEED_DTL.BED AS mabl,
                      dbo.DEED_DTL.BES, dbo.DEED_DTL.BED, dbo.DEED_DTL.RADIF, dbo.TDETA_HES.TNUMBER
FROM         dbo.TDETA_HES INNER JOIN
                      dbo.DEED_HED INNER JOIN
                      dbo.DEED_DTL ON dbo.DEED_HED.N_S = dbo.DEED_DTL.N_S ON dbo.TDETA_HES.TNUMBER = dbo.DEED_DTL.HES_T AND
                      dbo.TDETA_HES.NUMBER = dbo.DEED_DTL.HES_M AND dbo.TDETA_HES.N_KOL = dbo.DEED_DTL.HES_K LEFT OUTER JOIN
                      dbo.PAY_GETD ON dbo.DEED_DTL.N_SERI = dbo.PAY_GETD.N_SERI AND dbo.DEED_DTL.BANK = dbo.PAY_GETD.BANK
WHERE     (RTRIM(CAST(dbo.DEED_DTL.HES_K AS nvarchar)) + '-' + RTRIM(CAST(dbo.DEED_DTL.HES_M AS nvarchar))
                      + '-' + RTRIM(CAST(dbo.DEED_DTL.HES_T AS nvarchar)) = @Forms___F_MENU_KOL_MOIN_TAFZIL___HTTAF) AND (dbo.DEED_DTL.RADIF IS NULL)
                      AND (dbo.DEED_HED.DATE_S BETWEEN @Forms___F_MENU_KOL_MOIN_TAFZIL___DT1 AND @Forms___F_MENU_KOL_MOIN_TAFZIL___DT2)
   UNION
   SELECT     DATE_S, 0 AS mas, HES, NAME, SHARH, MAS AS Expr3, DATE_S AS Expr1, 0 AS MEGHk, MABL, dbo.UIIF(MAND, '>=', 0, 0, ABS(MAND)) AS Expr4,
                         dbo.UIIF(MAND, '>=', 0, MAND, 0) AS Expr5, Expr1 AS Expr2, 0 AS number
   FROM         dbo.Q_GARDESH_KHFR_MAND(@Forms___F_MENU_KOL_MOIN_TAFZIL___DT1, @Forms___F_MENU_KOL_MOIN_TAFZIL___HTTAF)
                        Q_GARDESH_KHFR_MAND)
"); } catch { }

                    //Ctrl + F8 - دفتر تفضیلی - همیشه اجرا می‌شود تا امضای صحیح روی DB باشد
                    try { ExecuteMigration(db, $@"
CREATE OR ALTER PROC [dbo].[usp_TafzilLedger]
    @FromDate     INT,
    @ToDate       INT,
    @TafzilCode   nvarchar(50),
    @SortExpr     nvarchar(400) = N'DATE_S, BED DESC'
AS
BEGIN
    SET ARITHABORT ON;
    SET NOCOUNT ON;

    ----------------------------------------------------------
    -- 0) کنترل امنیت و پیش‌فرض‌ها
    ----------------------------------------------------------
    DECLARE @SafeSort nvarchar(400);
    IF ISNULL(@SortExpr, '') = '' SET @SortExpr = 'DATE_S, BED DESC';

    -- وایت‌لیست
    IF NOT EXISTS (
        SELECT 1 FROM (VALUES
            ('N_S'),('DATE_S'),('BED'),('BES'),('SHARH'),('NO_S'),('id'),
            ('N_S DESC'),('DATE_S DESC'),('BED DESC'),('BES DESC'),('NO_S DESC')
        ) AS ValidCols(ColName) WHERE CHARINDEX(ColName, @SortExpr) > 0
    )
        SET @SafeSort = 'DATE_S, N_S';
    ELSE
        SET @SafeSort = @SortExpr;

    ----------------------------------------------------------
    -- 1) ساخت جدول موقت
    ----------------------------------------------------------
    CREATE TABLE #TempLedger (
        pk_id       bigint IDENTITY(1,1),
        RowNum      int,
        N_S         int,
        DATE_S      int,
        MONTH_S     AS ((DATE_S % 10000) / 100),
        SHARH       nvarchar(MAX),
        BED         float DEFAULT 0,
        BES         float DEFAULT 0,
        DiffAmt     AS (BED - BES),
        RunningSum  float DEFAULT 0,
        TASH        nvarchar(10),
        NO_S        int,
        N_SERI      nvarchar(50),
        HES         nvarchar(50),
        HES_K       nvarchar(50),
        HES_M       nvarchar(50),
        HES_T       nvarchar(50),
        HES_T2      nvarchar(50),
        TAFZILN     nvarchar(200),
        BANK        nvarchar(100),
        [NUMBER]    nvarchar(50),
        TAG         nvarchar(MAX),
        ARZD        nvarchar(50),
        base        int,
        SourceID    bigint
    );

    ----------------------------------------------------------
    -- 2) درج تراکنش‌های جاری (بدون محاسبه قبلی‌ها)
    ----------------------------------------------------------
    -- فقط بازه انتخابی را می‌آوریم
    INSERT INTO #TempLedger (
        N_S, DATE_S, SHARH, BED, BES, NO_S, N_SERI, HES,
        HES_K, HES_M, HES_T, HES_T2, TAFZILN, BANK, [NUMBER], TAG, ARZD, base, SourceID
    )
    SELECT
        N_S, DATE_S, SHARH, BED, BES, NO_S, N_SERI, @TafzilCode,
        HES_K, HES_M, HES_T, HES_T2, TAFZILN, BANK, [NUMBER], TAG, ARZD, base, id
    FROM dbo.QDAFTARTAFZIL2_H(@FromDate, @ToDate, @TafzilCode);

    ----------------------------------------------------------
    -- 3) اعمال سورت داینامیک
    ----------------------------------------------------------
    DECLARE @SQL nvarchar(MAX);

    -- همه رکوردها را شماره‌گذاری کن
    SET @SQL = N'
        UPDATE T
        SET RowNum = SortedData.NewRowID
        FROM #TempLedger T
        INNER JOIN (
            SELECT pk_id, ROW_NUMBER() OVER (ORDER BY ' + @SafeSort + N') AS NewRowID
            FROM #TempLedger
        ) SortedData ON T.pk_id = SortedData.pk_id;
    ';

    EXEC sp_executesql @SQL;

    ----------------------------------------------------------
    -- 4) محاسبه مانده در خط (Quirky Update)
    ----------------------------------------------------------
    CREATE CLUSTERED INDEX [IX_TempLedger_Sort] ON #TempLedger (RowNum);

    DECLARE @RunningTotal float = 0;

    -- آپدیت دقیق و سریع
    UPDATE #TempLedger
    SET @RunningTotal = RunningSum = @RunningTotal + DiffAmt
    FROM #TempLedger WITH (INDEX(IX_TempLedger_Sort))
    OPTION (MAXDOP 1);

    ----------------------------------------------------------
    -- 5) خروجی نهایی
    ----------------------------------------------------------
    SELECT
        N_S, DATE_S, MONTH_S, HES_K, HES_M, HES_T, HES_T2, TAFZILN, SHARH,
        BED, BES,
        ABS(RunningSum) AS MAND,
        CASE
            WHEN RunningSum > 0 THEN N'بد'
            WHEN RunningSum < 0 THEN N'بس'
            ELSE N'--'
        END AS TASH,
        HES, NO_S, N_SERI, BANK, [NUMBER], TAG, ARZD, base, SourceID AS id
    FROM #TempLedger
    ORDER BY RowNum;
DROP TABLE #TempLedger;
END
"); } catch { }
                }

                if (isCustomCall)
                {
                    try
                    {
                        ExecuteMigration(db, @"
-- ثبت دسترسی‌های تفکیک‌شده جدید در TFORMS
IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'PFRSKB')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'PFRSKB', N'پیش فاکتور سایر کاربران را بتواند ببیند', 3, 5, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'FRBSKB')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'FRBSKB', N'فاکتور برگشت فروش سایر کاربران را بتواند ببیند', 3, 5, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'KHMOST_SKB')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'KHMOST_SKB', N'فاکتور خرید مستقیم سایر کاربران را بتواند ببیند', 3, 5, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'KHBSKB')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'KHBSKB', N'فاکتور برگشت خرید سایر کاربران را بتواند ببیند', 3, 5, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'RASSKB')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'RASSKB', N'برگه رسید انبار سایر کاربران را بتواند ببیند', 3, 6, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'HAVSKB')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'HAVSKB', N'برگه حواله انبار سایر کاربران را بتواند ببیند', 3, 6, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'VRO_TOL_SKB')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'VRO_TOL_SKB', N'برگه ورود کالای ساخته شده دیگران را ببیند', 3, 3, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'KHO_MAVA_SKB')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'KHO_MAVA_SKB', N'برگه خروج مواد اولیه دیگران را ببیند', 3, 3, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'KALA_GARDESH_SKB')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'KALA_GARDESH_SKB', N'گردش کالا و اسناد سایر کاربران را در F12 ببیند', 3, 6, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'SANAD_SEEALL')
    INSERT INTO dbo.TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
    VALUES (N'SANAD_SEEALL', N'اسناد حسابداری ثبت شده توسط دیگران را ببیند', 3, 2, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());

-- سازگاری دسترسی‌های کاربران قبلی: اگر کاربری دسترسی FRSKB داشته، دسترسی‌های جدید نیز برای او فعال شود
IF EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'FRSKB')
BEGIN
    DECLARE @FrskbId INT = (SELECT IDH FROM dbo.TFORMS WHERE FORMNAME = N'FRSKB');
    
    INSERT INTO dbo.SAL_CHEK (USERCO, [OBJECT], RUN, SEE, INP, UPD, DEL, CRT)
    SELECT S.USERCO, T.IDH, S.RUN, S.SEE, S.INP, S.UPD, S.DEL, GETDATE()
    FROM dbo.SAL_CHEK S
    CROSS JOIN dbo.TFORMS T
    WHERE S.[OBJECT] = @FrskbId
      AND T.FORMNAME IN (N'PFRSKB', N'FRBSKB', N'KHSKB', N'KHMOST_SKB', N'KHBSKB', N'RASSKB', N'HAVSKB', N'VRO_TOL_SKB', N'KHO_MAVA_SKB', N'KALA_GARDESH_SKB', N'SANAD_SEEALL')
      AND NOT EXISTS (
          SELECT 1 FROM dbo.SAL_CHEK E WHERE E.USERCO = S.USERCO AND E.[OBJECT] = T.IDH
      );
END
");
                    }
                    catch (Exception) { }

                    try
                    {
                        ExecuteMigration(db, @"IF NOT EXISTS (SELECT 1 FROM dbo.TFORMS WHERE FORMNAME = N'IRAN_SALES_MAP')
                                     INSERT INTO TFORMS (FORMNAME, CAPTION, kind, GRP, IDH, CRT)
                                     VALUES ('IRAN_SALES_MAP', N'گزارش فروش روی نقشه ایران', 3, 5, (SELECT ISNULL(MAX(IDH),0)+1 FROM dbo.TFORMS), GETDATE());");
                    }
                    catch (Exception) { }

                    // اصلاح ویوی لیست بدهکاران و بستانکاران جهت دریافت تلفن، موبایل و آدرس از حساب مشتری سطوح مختلف (CUST_HESAB)
                    try
                    {
                        ExecuteMigration(db, @"
CREATE OR ALTER VIEW [dbo].[Q_BEDEHBESTANH_MAIN] AS
SELECT
    dbo.Q_BEDEHBESTANHA.TAFZIL,
    dbo.Q_BEDEHBESTANHA.HES_K,
    dbo.Q_BEDEHBESTANHA.HES_M,
    dbo.Q_BEDEHBESTANHA.SumOfBED,
    dbo.Q_BEDEHBESTANHA.SumOfBES,
    dbo.Q_BEDEHBESTANHA.BEDBES,
    dbo.Q_BEDEHBESTANHA.NAME,
    dbo.Q_BEDEHBESTANHA.MOIN,
    dbo.UIIF(dbo.Q_BEDEHBESTANHA.BEDBES, '>', 0, dbo.Q_BEDEHBESTANHA.BEDBES, 0) AS BEDM,
    dbo.UIIF(dbo.Q_BEDEHBESTANHA.BEDBES, '<', 0, dbo.Q_BEDEHBESTANHA.BEDBES * - 1, 0) AS BESM,
    dbo.Q_BEDEHBESTANHA.HES_T,
    COALESCE(NULLIF(LTRIM(RTRIM(CUST_HESAB_1.ADDRESS)), ''), dbo.Q_BEDEHBESTANHA.ADDRESS) AS ADDRESS,
    COALESCE(NULLIF(LTRIM(RTRIM(CUST_HESAB_1.TEL)), ''), NULLIF(LTRIM(RTRIM(CUST_HESAB_1.MOBILE)), ''), dbo.Q_BEDEHBESTANHA.TEL) AS TEL,
    COALESCE(NULLIF(LTRIM(RTRIM(CUST_HESAB_1.CODE_E)), ''), dbo.Q_BEDEHBESTANHA.CODE_E) AS CODE_E,
    COALESCE(NULLIF(LTRIM(RTRIM(CUST_HESAB_1.TOZIH)), ''), dbo.Q_BEDEHBESTANHA.TOZIH) AS TOZIH,
    dbo.Q_BEDEHBESTANHA.HES,
    COALESCE(NULLIF(LTRIM(RTRIM(CUST_HESAB_1.ECODE)), ''), dbo.Q_BEDEHBESTANHA.ECODE) AS ECODE,
    COALESCE(CUST_HESAB_1.CUST_COD, dbo.Q_BEDEHBESTANHA.CUST_COD) AS CUST_COD,
    COALESCE(NULLIF(LTRIM(RTRIM(CUST_HESAB_1.ROUTE_NAME)), ''), dbo.Q_BEDEHBESTANHA.ROUTE_NAME) AS ROUTE_NAME,
    dbo.Visit_route.HES AS VCOD,
    dbo.CUST_HESAB.NAME AS VNAME,
    dbo.Q_BEDEHBESTANHA.HES_T2,
    dbo.Q_BEDEHBESTANHA.HES_T3,
    ISNULL(CUST_HESAB_1.NAME, dbo.Q_BEDEHBESTANHA.TAFZIL) AS tafname,
    COALESCE(CUST_HESAB_1.Latitude, dbo.Q_BEDEHBESTANHA.Latitude) AS Latitude,
    COALESCE(CUST_HESAB_1.Longitude, dbo.Q_BEDEHBESTANHA.Longitude) AS Longitude,
    dbo.Q_BEDEHBESTANHA.HES_T4,
    CUST_HESAB_1.Latitude * CUST_HESAB_1.Longitude AS charjm,
    ROUND(dbo.UIIF(dbo.Q_BEDEHBESTANHA.BEDBES, N'>', 0, dbo.Q_BEDEHBESTANHA.BEDBES, 0) / dbo.UIIF(CUST_HESAB_1.Latitude * CUST_HESAB_1.Longitude, N'>', 0, CUST_HESAB_1.Latitude * CUST_HESAB_1.Longitude, 1), 0) AS mah,
    COALESCE(NULLIF(LTRIM(RTRIM(CUST_HESAB_1.MOBILE)), ''), dbo.Q_BEDEHBESTANHA.MOBILE) AS MOBILE,
    CUST_HESAB_1.OSTANID,
    CUST_HESAB_1.SHAHRID
FROM dbo.Q_BEDEHBESTANHA
LEFT OUTER JOIN dbo.CUST_HESAB CUST_HESAB_1 ON CUST_HESAB_1.hes = dbo.Q_BEDEHBESTANHA.HES
LEFT OUTER JOIN dbo.Visit_route ON dbo.Visit_route.ROUTE_NAME = COALESCE(NULLIF(LTRIM(RTRIM(CUST_HESAB_1.ROUTE_NAME)), ''), dbo.Q_BEDEHBESTANHA.ROUTE_NAME)
LEFT OUTER JOIN dbo.CUST_HESAB ON dbo.CUST_HESAB.hes = dbo.Visit_route.HES;
");
                    }
                    catch (Exception) { }
                }

                // آخرین قدم و بیرون از isCustomCall: هر فرمی که بالاتر (یا در اجرای حقوق) ساخته شد، برای همه‌ی
                // کاربران در «تعیین سطح دسترسی» ِ WPF دیده شود. یک INSERT ... NOT EXISTS است و تکرارش بی‌خطر.
                try
                {
                    CompleteFormPermissionRowsScript(db);
                }
                catch (Exception ex)
                {
                    LogNonBlockingMigrationFailure(nameof(CompleteFormPermissionRowsScript), db.Database, ex);
                }
            }
        }

        private static void LogNonBlockingMigrationFailure(string migrationName, string databaseName, Exception exception)
        {
            var message = $"[{DateTime.Now:O}] Non-blocking migration '{migrationName}' failed for database '{databaseName}'.{Environment.NewLine}{exception}{Environment.NewLine}";
            System.Diagnostics.Trace.TraceError(message);

            try
            {
                const string logDirectory = @"C:\Correct";
                Directory.CreateDirectory(logDirectory);
                File.AppendAllText(Path.Combine(logDirectory, "ErrorApplicationMine.txt"), message);
            }
            catch (Exception logException)
            {
                System.Diagnostics.Trace.TraceError($"Could not persist migration failure log: {logException}");
            }
        }

        private static void TreasuryDocumentReportViewsScript(SqlConnection db, bool previewOnly)
        {
            const string script = @"
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @PaymentNeedsFix bit = CASE
    WHEN OBJECT_ID(N'dbo.sanadpar_sub', N'V') IS NULL THEN 1
    WHEN CHARINDEX(N'MrCorrect: treasury document rows v4',
                   ISNULL(OBJECT_DEFINITION(OBJECT_ID(N'dbo.sanadpar_sub')), N'')) = 0 THEN 1
    ELSE 0
END;

DECLARE @ReceiptNeedsFix bit = CASE
    WHEN OBJECT_ID(N'dbo.sanaddar_sub', N'V') IS NULL THEN 1
    WHEN CHARINDEX(N'MrCorrect: treasury document rows v4',
                   ISNULL(OBJECT_DEFINITION(OBJECT_ID(N'dbo.sanaddar_sub')), N'')) = 0 THEN 1
    ELSE 0
END;

IF @PREVIEW_ONLY = 1
BEGIN
    SELECT N'dbo.sanadpar_sub' AS VIEW_NAME,
           @PaymentNeedsFix AS NEEDS_FIX,
           OBJECT_ID(N'dbo.sanadpar_sub', N'V') AS VIEW_OBJECT_ID
    UNION ALL
    SELECT N'dbo.sanaddar_sub',
           @ReceiptNeedsFix,
           OBJECT_ID(N'dbo.sanaddar_sub', N'V');
    RETURN;
END;

IF @PaymentNeedsFix = 0 AND @ReceiptNeedsFix = 0
    RETURN;

IF OBJECT_ID(N'dbo.PGET_HED', N'U') IS NULL
   OR OBJECT_ID(N'dbo.PGET_LST', N'U') IS NULL
   OR OBJECT_ID(N'dbo.PAY_GETP', N'U') IS NULL
   OR OBJECT_ID(N'dbo.PAY_GETD', N'U') IS NULL
   OR OBJECT_ID(N'dbo.CUST_HESAB') IS NULL
   OR OBJECT_ID(N'dbo.TCOD_BANKS', N'U') IS NULL
    RETURN;

BEGIN TRY
    BEGIN TRANSACTION;

    IF @PaymentNeedsFix = 1
    EXEC(N'
CREATE OR ALTER VIEW dbo.sanadpar_sub
AS
-- MrCorrect: treasury document rows v4
SELECT PGET_HED.MOLAH,
       CASE WHEN PGET_LST.NAHVA IN (2, 6) THEN PAYP.DATE_S ELSE PAYD.DATE_S END AS DATE_S,
       CASE WHEN PGET_LST.NAHVA IN (2, 6) THEN PAYP.SHOBEH ELSE PAYD.SHOBEH END AS SHOBEH,
       CASE WHEN PGET_LST.NAHVA IN (2, 6) THEN PAYP.MABL ELSE PAYD.MABL END AS mabld,
       CASE WHEN PGET_LST.NAHVA IN (2, 6) THEN PAYP.N_HESAB ELSE PAYD.N_HESAB END AS N_HESAB,
       PGET_LST.ID,
       PGET_LST.DATE,
       PGET_LST.RADIF,
       PGET_LST.NO_AM,
       PGET_LST.NAHVA,
       PGET_LST.FHES_K,
       PGET_LST.FHES_M,
       PGET_LST.FHES_T,
       PGET_LST.THES_K,
       PGET_LST.THES_M,
       PGET_LST.THES_T,
       PGET_LST.SHARH,
       PGET_LST.MABL,
       PGET_LST.N_SERI,
       PGET_LST.BANK,
       PGET_LST.IDH,
       PGET_LST.FHES,
       PGET_LST.THES,
       PGET_LST.ARZD,
       PGET_LST.FHES_T2,
       PGET_LST.THES_T2,
       PGET_LST.FHES_T3,
       PGET_LST.THES_T3,
       PGET_LST.FHES_T4,
       PGET_LST.THES_T4,
       PGET_LST.CRT,
       PGET_LST.UID,
       CUST_HESAB.hes,
       CUST_HESAB.NAME,
       TCOD_BANKS.NAMES,
       PGET_HED.IDK
FROM dbo.PGET_HED
INNER JOIN dbo.PGET_LST
    ON PGET_HED.ID = PGET_LST.ID
   AND PGET_HED.DATE = PGET_LST.DATE
OUTER APPLY
(
    -- چک پرداختی عادی (2) و غیرتجاری (6) هر دو در PAY_GETP ساخته می‌شوند.
    SELECT TOP (1) P.DATE_S, P.SHOBEH, P.MABL, P.N_HESAB
    FROM dbo.PAY_GETP AS P
    WHERE PGET_LST.NAHVA IN (2, 6)
      AND P.N_SERI = PGET_LST.N_SERI
      AND P.BANK = PGET_LST.BANK
    ORDER BY CASE WHEN ISNULL(P.MABL, 0) = ISNULL(PGET_LST.MABL, 0) THEN 0 ELSE 1 END,
             P.DATE_S DESC
) AS PAYP
OUTER APPLY
(
    -- واگذاری/برگشت چک مشتری از PAY_GETD می‌آید؛ NAHVA=6 جزو این مسیر نیست.
    SELECT TOP (1) D.DATE_S, D.SHOBEH, D.MABL, D.N_HESAB
    FROM dbo.PAY_GETD AS D
    WHERE PGET_LST.NAHVA > 3
      AND PGET_LST.NAHVA <> 6
      AND D.N_SERI = PGET_LST.N_SERI
      AND D.BANK = PGET_LST.BANK
    ORDER BY CASE WHEN ISNULL(D.MABL, 0) = ISNULL(PGET_LST.MABL, 0) THEN 0 ELSE 1 END,
             D.DATE_S DESC
) AS PAYD
LEFT OUTER JOIN dbo.CUST_HESAB
    ON PGET_LST.FHES = CUST_HESAB.hes
LEFT OUTER JOIN dbo.TCOD_BANKS
    ON PGET_LST.BANK = TCOD_BANKS.CODE
WHERE PGET_LST.NO_AM = 2
  AND (PGET_LST.NAHVA = 2 OR PGET_LST.NAHVA > 3);
');

    IF @ReceiptNeedsFix = 1
    EXEC(N'
CREATE OR ALTER VIEW dbo.sanaddar_sub
AS
-- MrCorrect: treasury document rows v4
SELECT PGET_HED.MOLAH,
       CASE WHEN PGET_LST.NAHVA IN (2, 6) THEN PAYD.DATE_S ELSE PAYP.DATE_S END AS DATE_S,
       CASE WHEN PGET_LST.NAHVA IN (2, 6) THEN PAYD.SHOBEH ELSE PAYP.SHOBEH END AS SHOBEH,
       CASE WHEN PGET_LST.NAHVA IN (2, 6) THEN PAYD.MABL ELSE PAYP.MABL END AS mabld,
       CASE WHEN PGET_LST.NAHVA IN (2, 6) THEN PAYD.N_HESAB ELSE PAYP.N_HESAB END AS N_HESAB,
       PGET_LST.ID,
       PGET_LST.DATE,
       PGET_LST.RADIF,
       PGET_LST.NO_AM,
       PGET_LST.NAHVA,
       PGET_LST.FHES_K,
       PGET_LST.FHES_M,
       PGET_LST.FHES_T,
       PGET_LST.THES_K,
       PGET_LST.THES_M,
       PGET_LST.THES_T,
       PGET_LST.SHARH,
       PGET_LST.MABL,
       PGET_LST.N_SERI,
       PGET_LST.BANK,
       PGET_LST.IDH,
       PGET_LST.FHES,
       PGET_LST.THES,
       PGET_LST.ARZD,
       PGET_LST.FHES_T2,
       PGET_LST.THES_T2,
       PGET_LST.FHES_T3,
       PGET_LST.THES_T3,
       PGET_LST.FHES_T4,
       PGET_LST.THES_T4,
       PGET_LST.CRT,
       PGET_LST.UID,
       CUST_HESAB.hes,
       CUST_HESAB.NAME,
       TCOD_BANKS.NAMES,
       PGET_HED.IDK
FROM dbo.PGET_HED
INNER JOIN dbo.PGET_LST
    ON PGET_HED.ID = PGET_LST.ID
   AND PGET_HED.DATE = PGET_LST.DATE
OUTER APPLY
(
    -- چک دریافتی عادی (2) و غیرتجاری (6) هر دو در PAY_GETD ساخته می‌شوند.
    SELECT TOP (1) D.DATE_S, D.SHOBEH, D.MABL, D.N_HESAB
    FROM dbo.PAY_GETD AS D
    WHERE PGET_LST.NAHVA IN (2, 6)
      AND D.N_SERI = PGET_LST.N_SERI
      AND D.BANK = PGET_LST.BANK
    ORDER BY CASE WHEN ISNULL(D.MABL, 0) = ISNULL(PGET_LST.MABL, 0) THEN 0 ELSE 1 END,
             D.DATE_S DESC
) AS PAYD
OUTER APPLY
(
    -- برگشت چک پرداختی از PAY_GETP می‌آید؛ NAHVA=6 جزو این مسیر نیست.
    SELECT TOP (1) P.DATE_S, P.SHOBEH, P.MABL, P.N_HESAB
    FROM dbo.PAY_GETP AS P
    WHERE PGET_LST.NAHVA > 3
      AND PGET_LST.NAHVA <> 6
      AND P.N_SERI = PGET_LST.N_SERI
      AND P.BANK = PGET_LST.BANK
    ORDER BY CASE WHEN ISNULL(P.MABL, 0) = ISNULL(PGET_LST.MABL, 0) THEN 0 ELSE 1 END,
             P.DATE_S DESC
) AS PAYP
LEFT OUTER JOIN dbo.CUST_HESAB
    ON PGET_LST.FHES = CUST_HESAB.hes
LEFT OUTER JOIN dbo.TCOD_BANKS
    ON PGET_LST.BANK = TCOD_BANKS.CODE
WHERE PGET_LST.NO_AM = 1
  AND (PGET_LST.NAHVA = 2 OR PGET_LST.NAHVA > 3);
');

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0
        ROLLBACK TRANSACTION;
    THROW;
END CATCH;";

            try
            {
                ExecuteMigration(db, script, new { PREVIEW_ONLY = previewOnly });
            }
            catch (Exception ex)
            {
                throw new Exception("خطای اصلاح نماهای گزارش اسناد خزانه‌داری.", ex);
            }
        }
    }
}
