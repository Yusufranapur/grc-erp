/*  Setup-SqlLogin.sql — production database + app-pool login for G&R Construction ERP V2.1.
    Run in SSMS connected to your SQL instance (.\SQLEXPRESS01) as a sysadmin.
    The app (running as the IIS app-pool identity) then migrates + seeds the schema on first start.

    If you changed the IIS app-pool name in Setup-IIS.ps1, change 'IIS APPPOOL\GRC-ERP' below to match.
*/

-- 1) Clean production database (separate from the dev DB 'GRC_ERP', which holds test data).
IF DB_ID('GRC_ERP_Prod') IS NULL
    CREATE DATABASE [GRC_ERP_Prod];
GO

-- 2) Windows login for the IIS app-pool identity (no password — integrated auth, matches the connection string).
IF SUSER_ID('IIS APPPOOL\GRC-ERP') IS NULL
    CREATE LOGIN [IIS APPPOOL\GRC-ERP] FROM WINDOWS;
GO

-- 3) Grant it ownership of the app DB so EF Core migrations + seeding can run.
USE [GRC_ERP_Prod];
GO
IF USER_ID('IIS APPPOOL\GRC-ERP') IS NULL
    CREATE USER [IIS APPPOOL\GRC-ERP] FOR LOGIN [IIS APPPOOL\GRC-ERP];
GO
ALTER ROLE db_owner ADD MEMBER [IIS APPPOOL\GRC-ERP];
GO

PRINT 'Done: GRC_ERP_Prod ready, app-pool login granted db_owner.';
