-- 0134: student application forms (Placement Exam Application and
-- University Application). One row per (StudentID, AppType); the form
-- fields live in DataJSON (shape = Areas/Admin/Models/StudentApplication.cs)
-- so adding a field later needs no schema change. Kept separate from
-- mst.Student on purpose: editing an application never changes the
-- profile or its verified passport data.
-- Status: Draft -> Submitted (locked) -> Unlocked (admin reopened) -> Submitted ...
-- Also adds two option-list sprocs (all active programs / intakes across
-- universities) for the University Application dropdowns.
-- Re-runnable. Demo DB: apply as-is (no Proton data seeded).
--
-- No USE statement -- see Database/tools/apply-migrations.ps1 / ENVIRONMENTS.md.

IF OBJECT_ID('edu.StudentApplication') IS NULL
BEGIN
    CREATE TABLE [edu].[StudentApplication](
        [StudentID]     [varchar](20)   NOT NULL,
        [AppType]       [varchar](10)   NOT NULL,   -- EXAM | UNIV
        [DataJSON]      [nvarchar](max) NOT NULL,
        [Status]        [varchar](15)   NOT NULL DEFAULT ('Draft'),
        [SubmittedDate] [datetime]      NULL,
        [UnlockedBy]    [varchar](20)   NULL,
        [UnlockedDate]  [datetime]      NULL,
        [CreatedDate]   [datetime]      NOT NULL DEFAULT (GETDATE()),
        [UpdatedDate]   [datetime]      NULL,
        CONSTRAINT [PK_edu_StudentApplication] PRIMARY KEY CLUSTERED ([StudentID] ASC, [AppType] ASC),
        CONSTRAINT [CK_edu_StudentApplication_Type] CHECK ([AppType] IN ('EXAM', 'UNIV'))
    )
END
GO

IF OBJECT_ID('edu.StudentApplication_Get') IS NOT NULL DROP PROCEDURE edu.StudentApplication_Get
GO
CREATE PROCEDURE [edu].[StudentApplication_Get]
(
    @APIKey    VARCHAR(100),
    @StudentID VARCHAR(20),
    @AppType   VARCHAR(10)
)
AS
BEGIN
    SET NOCOUNT ON
    BEGIN TRY
        IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
            THROW 50000, 'Invalid API Key', 1;

        SELECT StudentID, AppType, DataJSON, Status, SubmittedDate, UnlockedBy, UnlockedDate, CreatedDate, UpdatedDate
        FROM edu.StudentApplication
        WHERE StudentID = @StudentID AND AppType = @AppType;
    END TRY
    BEGIN CATCH
        DECLARE @ERROR_MESSAGE VARCHAR(4000) = ERROR_MESSAGE();
        RAISERROR('%s. Script: edu.StudentApplication_Get', 16, 1, @ERROR_MESSAGE);
    END CATCH
END
GO

-- Saves a draft, or submits when @Submit = 1. Refuses any change while the
-- application is Submitted (only an admin unlock reopens it).
IF OBJECT_ID('edu.StudentApplication_Save') IS NOT NULL DROP PROCEDURE edu.StudentApplication_Save
GO
CREATE PROCEDURE [edu].[StudentApplication_Save]
(
    @APIKey    VARCHAR(100),
    @StudentID VARCHAR(20),
    @AppType   VARCHAR(10),
    @DataJSON  NVARCHAR(MAX),
    @Submit    BIT = 0,
    @RetValue  VARCHAR(50) = '' OUT
)
AS
BEGIN
    SET NOCOUNT ON
    BEGIN TRY
        BEGIN TRANSACTION

        IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
            THROW 50000, 'Invalid API Key', 1;

        IF EXISTS (SELECT 1 FROM edu.StudentApplication WITH (UPDLOCK, HOLDLOCK)
                   WHERE StudentID = @StudentID AND AppType = @AppType AND Status = 'Submitted')
            THROW 50000, 'This application has been submitted and is locked for review.', 1;

        DECLARE @NewStatus VARCHAR(15) = CASE WHEN @Submit = 1 THEN 'Submitted' ELSE NULL END

        IF EXISTS (SELECT 1 FROM edu.StudentApplication WHERE StudentID = @StudentID AND AppType = @AppType)
            UPDATE edu.StudentApplication
            SET DataJSON      = @DataJSON,
                Status        = ISNULL(@NewStatus, Status),
                SubmittedDate = CASE WHEN @Submit = 1 THEN GETDATE() ELSE SubmittedDate END,
                UpdatedDate   = GETDATE()
            WHERE StudentID = @StudentID AND AppType = @AppType
        ELSE
            INSERT INTO edu.StudentApplication (StudentID, AppType, DataJSON, Status, SubmittedDate, CreatedDate)
            VALUES (@StudentID, @AppType, @DataJSON, ISNULL(@NewStatus, 'Draft'),
                    CASE WHEN @Submit = 1 THEN GETDATE() END, GETDATE())

        SET @RetValue = ISNULL(@NewStatus, 'Draft')
        COMMIT TRANSACTION
    END TRY
    BEGIN CATCH
        DECLARE @ERROR_MESSAGE VARCHAR(4000) = ERROR_MESSAGE();
        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
        RAISERROR('%s. Script: edu.StudentApplication_Save', 16, 1, @ERROR_MESSAGE);
    END CATCH
END
GO

IF OBJECT_ID('edu.StudentApplication_Unlock') IS NOT NULL DROP PROCEDURE edu.StudentApplication_Unlock
GO
CREATE PROCEDURE [edu].[StudentApplication_Unlock]
(
    @APIKey    VARCHAR(100),
    @StudentID VARCHAR(20),
    @AppType   VARCHAR(10),
    @LogUserID VARCHAR(20) = '',
    @RetValue  VARCHAR(50) = '' OUT
)
AS
BEGIN
    SET NOCOUNT ON
    BEGIN TRY
        IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
            THROW 50000, 'Invalid API Key', 1;

        UPDATE edu.StudentApplication
        SET Status = 'Unlocked', UnlockedBy = NULLIF(@LogUserID, ''), UnlockedDate = GETDATE(), UpdatedDate = GETDATE()
        WHERE StudentID = @StudentID AND AppType = @AppType AND Status = 'Submitted'

        SET @RetValue = CAST(@@ROWCOUNT AS VARCHAR(10))
    END TRY
    BEGIN CATCH
        DECLARE @ERROR_MESSAGE VARCHAR(4000) = ERROR_MESSAGE();
        RAISERROR('%s. Script: edu.StudentApplication_Unlock', 16, 1, @ERROR_MESSAGE);
    END CATCH
END
GO

-- Every active program of every active university, for the application dropdowns.
IF OBJECT_ID('edu.UniversityProgram_ListAll') IS NOT NULL DROP PROCEDURE edu.UniversityProgram_ListAll
GO
CREATE PROCEDURE [edu].[UniversityProgram_ListAll]
(
    @APIKey VARCHAR(100)
)
AS
BEGIN
    SET NOCOUNT ON
    BEGIN TRY
        IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
            THROW 50000, 'Invalid API Key', 1;

        SELECT p.ProgramID, p.UniversityID, u.Name AS UniversityName, p.ProgramLevel, p.ProgramName
        FROM edu.UniversityProgram p
        JOIN edu.University u ON u.UniversityID = p.UniversityID
        WHERE p.IsActive = 'A' AND u.IsActive = 'A'
        ORDER BY p.ProgramName, u.Name;
    END TRY
    BEGIN CATCH
        DECLARE @ERROR_MESSAGE VARCHAR(4000) = ERROR_MESSAGE();
        RAISERROR('%s. Script: edu.UniversityProgram_ListAll', 16, 1, @ERROR_MESSAGE);
    END CATCH
END
GO

IF OBJECT_ID('edu.UniversityIntake_ListAll') IS NOT NULL DROP PROCEDURE edu.UniversityIntake_ListAll
GO
CREATE PROCEDURE [edu].[UniversityIntake_ListAll]
(
    @APIKey VARCHAR(100)
)
AS
BEGIN
    SET NOCOUNT ON
    BEGIN TRY
        IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
            THROW 50000, 'Invalid API Key', 1;

        SELECT i.IntakeID, i.UniversityID, i.IntakeName, i.ApplicationDeadline
        FROM edu.UniversityIntake i
        JOIN edu.University u ON u.UniversityID = i.UniversityID
        WHERE i.IsActive = 'A' AND u.IsActive = 'A'
        ORDER BY i.SortOrder, i.IntakeName;
    END TRY
    BEGIN CATCH
        DECLARE @ERROR_MESSAGE VARCHAR(4000) = ERROR_MESSAGE();
        RAISERROR('%s. Script: edu.UniversityIntake_ListAll', 16, 1, @ERROR_MESSAGE);
    END CATCH
END
GO
