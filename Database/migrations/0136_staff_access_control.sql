-- 0136: staff access control.
--   * New permission modules "Dashboard" and "Messages" are code-driven
--     (Classes/PermissionCode.cs); here we only SEED them so existing staff
--     keep what they have today. Every role that can already view at least
--     one module gets Dashboard + Messages CanView = 1 (they see the
--     dashboard/messages now, before this change gated them).
--   * Per-user course scoping: a staff user can be limited to specific
--     courses (and, on a separate screen, specific batches). No row / flag
--     off = unrestricted, so every existing user is unaffected.
-- Re-runnable. Demo DB: apply as-is (no Proton data seeded).
--
-- No USE statement -- see Database/tools/apply-migrations.ps1 / ENVIRONMENTS.md.

-- ---------- Seed Dashboard + Messages for current staff roles ----------
-- Any role with an existing CanView=1 on any module is an active staff role
-- that sees the dashboard today; grant it the two new view perms so nothing
-- disappears for them. MASTERADMIN bypasses permissions in code anyway.
INSERT INTO usr.RolePermission (UserTypeID, ModuleCode, CanView, CanAdd, CanEdit, CanDelete)
SELECT DISTINCT r.UserTypeID, m.ModuleCode, 1, 0, 0, 0
FROM usr.RolePermission r
CROSS JOIN (VALUES ('Dashboard'), ('Messages')) AS m(ModuleCode)
WHERE r.CanView = 1
  AND NOT EXISTS (SELECT 1 FROM usr.RolePermission x
                  WHERE x.UserTypeID = r.UserTypeID AND x.ModuleCode = m.ModuleCode)
GO

-- ---------- Per-user access tables ----------
IF OBJECT_ID('usr.UserAccess') IS NULL
BEGIN
    CREATE TABLE [usr].[UserAccess](
        [UserID]            [varchar](50) NOT NULL,
        [RestrictToCourses] [bit]         NOT NULL DEFAULT (0),
        [UpdatedDate]       [datetime]    NOT NULL DEFAULT (GETDATE()),
        CONSTRAINT [PK_usr_UserAccess] PRIMARY KEY CLUSTERED ([UserID] ASC)
    )
END
GO

IF OBJECT_ID('usr.UserCourseAccess') IS NULL
BEGIN
    CREATE TABLE [usr].[UserCourseAccess](
        [UserID]   [varchar](50) NOT NULL,
        [CourseID] [varchar](20) NOT NULL,
        CONSTRAINT [PK_usr_UserCourseAccess] PRIMARY KEY CLUSTERED ([UserID], [CourseID])
    )
END
GO

IF OBJECT_ID('usr.UserBatchAccess') IS NULL
BEGIN
    CREATE TABLE [usr].[UserBatchAccess](
        [UserID]     [varchar](50) NOT NULL,
        [ScheduleID] [varchar](20) NOT NULL,
        CONSTRAINT [PK_usr_UserBatchAccess] PRIMARY KEY CLUSTERED ([UserID], [ScheduleID])
    )
END
GO

-- ---------- Read: a user's access profile (three single-set sprocs) ----------
IF OBJECT_ID('usr.UserAccess_Get') IS NOT NULL DROP PROCEDURE usr.UserAccess_Get
GO
CREATE PROCEDURE [usr].[UserAccess_Get]
(
    @APIKey VARCHAR(100),
    @UserID VARCHAR(50)
)
AS
BEGIN
    SET NOCOUNT ON
    IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
        THROW 50000, 'Invalid API Key', 1;
    SELECT ISNULL((SELECT RestrictToCourses FROM usr.UserAccess WHERE UserID = @UserID), 0) AS RestrictToCourses;
END
GO

IF OBJECT_ID('usr.UserCourseAccess_List') IS NOT NULL DROP PROCEDURE usr.UserCourseAccess_List
GO
CREATE PROCEDURE [usr].[UserCourseAccess_List]
(
    @APIKey VARCHAR(100),
    @UserID VARCHAR(50)
)
AS
BEGIN
    SET NOCOUNT ON
    IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
        THROW 50000, 'Invalid API Key', 1;
    SELECT CourseID FROM usr.UserCourseAccess WHERE UserID = @UserID;
END
GO

IF OBJECT_ID('usr.UserBatchAccess_List') IS NOT NULL DROP PROCEDURE usr.UserBatchAccess_List
GO
CREATE PROCEDURE [usr].[UserBatchAccess_List]
(
    @APIKey VARCHAR(100),
    @UserID VARCHAR(50)
)
AS
BEGIN
    SET NOCOUNT ON
    IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
        THROW 50000, 'Invalid API Key', 1;
    SELECT ScheduleID FROM usr.UserBatchAccess WHERE UserID = @UserID;
END
GO

-- ---------- Write: set the restrict flag ----------
IF OBJECT_ID('usr.UserAccess_SetRestrict') IS NOT NULL DROP PROCEDURE usr.UserAccess_SetRestrict
GO
CREATE PROCEDURE [usr].[UserAccess_SetRestrict]
(
    @APIKey   VARCHAR(100),
    @UserID   VARCHAR(50),
    @Restrict BIT,
    @RetValue VARCHAR(50) = '' OUT
)
AS
BEGIN
    SET NOCOUNT ON
    IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
        THROW 50000, 'Invalid API Key', 1;

    IF EXISTS (SELECT 1 FROM usr.UserAccess WHERE UserID = @UserID)
        UPDATE usr.UserAccess SET RestrictToCourses = @Restrict, UpdatedDate = GETDATE() WHERE UserID = @UserID
    ELSE
        INSERT INTO usr.UserAccess (UserID, RestrictToCourses) VALUES (@UserID, @Restrict)
    SET @RetValue = CAST(@Restrict AS VARCHAR(1))
END
GO

-- ---------- Write: replace a user's allowed courses ----------
-- @CourseIDs: comma-separated CourseID list ('' clears).
IF OBJECT_ID('usr.UserCourseAccess_Set') IS NOT NULL DROP PROCEDURE usr.UserCourseAccess_Set
GO
CREATE PROCEDURE [usr].[UserCourseAccess_Set]
(
    @APIKey    VARCHAR(100),
    @UserID    VARCHAR(50),
    @CourseIDs NVARCHAR(MAX) = '',
    @RetValue  VARCHAR(50) = '' OUT
)
AS
BEGIN
    SET NOCOUNT ON
    BEGIN TRY
        BEGIN TRANSACTION
        IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
            THROW 50000, 'Invalid API Key', 1;

        DELETE FROM usr.UserCourseAccess WHERE UserID = @UserID;
        INSERT INTO usr.UserCourseAccess (UserID, CourseID)
        SELECT DISTINCT @UserID, LTRIM(RTRIM(value))
        FROM STRING_SPLIT(ISNULL(@CourseIDs, ''), ',')
        WHERE LTRIM(RTRIM(value)) <> ''
          AND EXISTS (SELECT 1 FROM edu.Course c WHERE c.CourseID = LTRIM(RTRIM(value)));

        SET @RetValue = CAST(@@ROWCOUNT AS VARCHAR(10))
        COMMIT TRANSACTION
    END TRY
    BEGIN CATCH
        DECLARE @ERROR_MESSAGE VARCHAR(4000) = ERROR_MESSAGE();
        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
        RAISERROR('%s. Script: usr.UserCourseAccess_Set', 16, 1, @ERROR_MESSAGE);
    END CATCH
END
GO

-- ---------- Write: replace a user's allowed batches ----------
IF OBJECT_ID('usr.UserBatchAccess_Set') IS NOT NULL DROP PROCEDURE usr.UserBatchAccess_Set
GO
CREATE PROCEDURE [usr].[UserBatchAccess_Set]
(
    @APIKey      VARCHAR(100),
    @UserID      VARCHAR(50),
    @ScheduleIDs NVARCHAR(MAX) = '',
    @RetValue    VARCHAR(50) = '' OUT
)
AS
BEGIN
    SET NOCOUNT ON
    BEGIN TRY
        BEGIN TRANSACTION
        IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
            THROW 50000, 'Invalid API Key', 1;

        DELETE FROM usr.UserBatchAccess WHERE UserID = @UserID;
        INSERT INTO usr.UserBatchAccess (UserID, ScheduleID)
        SELECT DISTINCT @UserID, LTRIM(RTRIM(value))
        FROM STRING_SPLIT(ISNULL(@ScheduleIDs, ''), ',')
        WHERE LTRIM(RTRIM(value)) <> ''
          AND EXISTS (SELECT 1 FROM edu.CourseSchedule s WHERE s.ScheduleID = LTRIM(RTRIM(value)));

        SET @RetValue = CAST(@@ROWCOUNT AS VARCHAR(10))
        COMMIT TRANSACTION
    END TRY
    BEGIN CATCH
        DECLARE @ERROR_MESSAGE VARCHAR(4000) = ERROR_MESSAGE();
        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
        RAISERROR('%s. Script: usr.UserBatchAccess_Set', 16, 1, @ERROR_MESSAGE);
    END CATCH
END
GO

-- ---------- Allocation screen: staff users assigned to a batch / course ----------
IF OBJECT_ID('usr.UserBatchAccess_ListForBatch') IS NOT NULL DROP PROCEDURE usr.UserBatchAccess_ListForBatch
GO
CREATE PROCEDURE [usr].[UserBatchAccess_ListForBatch]
(
    @APIKey     VARCHAR(100),
    @ScheduleID VARCHAR(20)
)
AS
BEGIN
    SET NOCOUNT ON
    IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
        THROW 50000, 'Invalid API Key', 1;
    SELECT b.UserID, u.FullName, u.Email
    FROM usr.UserBatchAccess b
    JOIN usr.Users u ON u.UserID = b.UserID
    WHERE b.ScheduleID = @ScheduleID
    ORDER BY u.FullName;
END
GO

-- ---------- Allocation screen: replace the staff users assigned to a batch ----------
-- @UserIDs: comma-separated UserID list ('' clears the batch's assignments).
IF OBJECT_ID('usr.UserBatchAccess_SetForBatch') IS NOT NULL DROP PROCEDURE usr.UserBatchAccess_SetForBatch
GO
CREATE PROCEDURE [usr].[UserBatchAccess_SetForBatch]
(
    @APIKey     VARCHAR(100),
    @ScheduleID VARCHAR(20),
    @UserIDs    NVARCHAR(MAX) = '',
    @RetValue   VARCHAR(50) = '' OUT
)
AS
BEGIN
    SET NOCOUNT ON
    BEGIN TRY
        BEGIN TRANSACTION
        IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
            THROW 50000, 'Invalid API Key', 1;

        DELETE FROM usr.UserBatchAccess WHERE ScheduleID = @ScheduleID;
        INSERT INTO usr.UserBatchAccess (UserID, ScheduleID)
        SELECT DISTINCT LTRIM(RTRIM(value)), @ScheduleID
        FROM STRING_SPLIT(ISNULL(@UserIDs, ''), ',')
        WHERE LTRIM(RTRIM(value)) <> ''
          AND EXISTS (SELECT 1 FROM usr.Users u WHERE u.UserID = LTRIM(RTRIM(value)));

        SET @RetValue = CAST(@@ROWCOUNT AS VARCHAR(10))
        COMMIT TRANSACTION
    END TRY
    BEGIN CATCH
        DECLARE @ERROR_MESSAGE VARCHAR(4000) = ERROR_MESSAGE();
        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
        RAISERROR('%s. Script: usr.UserBatchAccess_SetForBatch', 16, 1, @ERROR_MESSAGE);
    END CATCH
END
GO
