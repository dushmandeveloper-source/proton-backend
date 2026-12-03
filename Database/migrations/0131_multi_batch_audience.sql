-- 0131: one exam sitting / online assignment for several batches, or for
-- hand-picked students with no batch ("standalone").
--
--   edu.ExamScheduleBatch   exam sitting  <-> batch (many)
--   edu.ExamAssignmentBatch assignment    <-> batch (many) + the module it sits
--                                          under in that batch's classroom
--
-- The existing tables keep their meaning:
--   edu.ExamScheduleStudent / edu.ExamAssignmentStudent = chosen students.
--   With batches they narrow it to those students; with no batches they are
--   the whole audience (standalone).
-- edu.ExamSchedule.CourseScheduleID stays as the first linked batch (lists,
-- delete guards). edu.Exam.AssignmentScheduleID stays the assignment's HOME
-- batch: the classroom it was created from, whose lecturers own/edit it.
-- Existing single-batch links are copied in, so nothing changes for them.

IF OBJECT_ID('edu.ExamScheduleBatch') IS NULL
BEGIN
    CREATE TABLE [edu].[ExamScheduleBatch](
        [ScheduleID]       [varchar](20) NOT NULL,
        [CourseScheduleID] [varchar](20) NOT NULL,
        [CreatedDate]      [datetime]    NOT NULL CONSTRAINT [DF_edu_ExamScheduleBatch_Created] DEFAULT (GETDATE()),
        CONSTRAINT [PK_edu_ExamScheduleBatch] PRIMARY KEY CLUSTERED ([ScheduleID] ASC, [CourseScheduleID] ASC),
        CONSTRAINT [FK_edu_ExamScheduleBatch_Schedule] FOREIGN KEY ([ScheduleID])
            REFERENCES [edu].[ExamSchedule]([ScheduleID]) ON DELETE CASCADE,
        CONSTRAINT [FK_edu_ExamScheduleBatch_Batch] FOREIGN KEY ([CourseScheduleID])
            REFERENCES [edu].[CourseSchedule]([ScheduleID]) ON DELETE CASCADE
    )
    CREATE INDEX [IX_edu_ExamScheduleBatch_Batch] ON [edu].[ExamScheduleBatch]([CourseScheduleID])
END
GO

IF OBJECT_ID('edu.ExamAssignmentBatch') IS NULL
BEGIN
    CREATE TABLE [edu].[ExamAssignmentBatch](
        [ExamID]           [varchar](20) NOT NULL,
        [CourseScheduleID] [varchar](20) NOT NULL,
        [ModuleID]         [varchar](20) NULL,   -- NULL = General
        [CreatedDate]      [datetime]    NOT NULL CONSTRAINT [DF_edu_ExamAssignmentBatch_Created] DEFAULT (GETDATE()),
        CONSTRAINT [PK_edu_ExamAssignmentBatch] PRIMARY KEY CLUSTERED ([ExamID] ASC, [CourseScheduleID] ASC),
        CONSTRAINT [FK_edu_ExamAssignmentBatch_Exam] FOREIGN KEY ([ExamID])
            REFERENCES [edu].[Exam]([ExamID]) ON DELETE CASCADE,
        CONSTRAINT [FK_edu_ExamAssignmentBatch_Batch] FOREIGN KEY ([CourseScheduleID])
            REFERENCES [edu].[CourseSchedule]([ScheduleID]) ON DELETE CASCADE
    )
    CREATE INDEX [IX_edu_ExamAssignmentBatch_Batch] ON [edu].[ExamAssignmentBatch]([CourseScheduleID])
END
GO

-- Copy the existing single-batch links (idempotent).
INSERT INTO edu.ExamScheduleBatch (ScheduleID, CourseScheduleID)
SELECT s.ScheduleID, s.CourseScheduleID
FROM edu.ExamSchedule s
JOIN edu.CourseSchedule cs ON cs.ScheduleID = s.CourseScheduleID
WHERE NOT EXISTS (SELECT 1 FROM edu.ExamScheduleBatch x WHERE x.ScheduleID = s.ScheduleID AND x.CourseScheduleID = s.CourseScheduleID)
GO

INSERT INTO edu.ExamAssignmentBatch (ExamID, CourseScheduleID, ModuleID)
SELECT e.ExamID, e.AssignmentScheduleID, NULLIF(e.AssignmentModuleID, '')
FROM edu.Exam e
JOIN edu.CourseSchedule cs ON cs.ScheduleID = e.AssignmentScheduleID
WHERE e.IsAssignment = 1
  AND NOT EXISTS (SELECT 1 FROM edu.ExamAssignmentBatch x WHERE x.ExamID = e.ExamID AND x.CourseScheduleID = e.AssignmentScheduleID)
GO

-- ---------- Exam sitting batches ----------
IF OBJECT_ID('edu.ExamScheduleBatch_Set') IS NOT NULL DROP PROCEDURE edu.ExamScheduleBatch_Set
GO
CREATE PROCEDURE [edu].[ExamScheduleBatch_Set]
(
    @APIKey         VARCHAR(100),
    @ScheduleID     VARCHAR(20),
    @BatchIDsJSON   NVARCHAR(MAX) = '[]'
)
AS
BEGIN
    SET NOCOUNT ON
    BEGIN TRY
        BEGIN TRANSACTION
        IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
        BEGIN
            ;THROW 50000, 'Invalid API Key', 1;
        END

        DELETE FROM edu.ExamScheduleBatch WHERE ScheduleID = @ScheduleID

        INSERT INTO edu.ExamScheduleBatch (ScheduleID, CourseScheduleID)
        SELECT DISTINCT @ScheduleID, j.[value]
        FROM OPENJSON(ISNULL(NULLIF(@BatchIDsJSON, ''), '[]')) j
        JOIN edu.CourseSchedule cs ON cs.ScheduleID = j.[value]

        -- Keep the legacy single link = first batch (lists, delete guards).
        UPDATE edu.ExamSchedule
           SET CourseScheduleID = (SELECT TOP 1 j.[value]
                                   FROM OPENJSON(ISNULL(NULLIF(@BatchIDsJSON, ''), '[]')) j
                                   JOIN edu.CourseSchedule cs ON cs.ScheduleID = j.[value]
                                   ORDER BY CAST(j.[key] AS INT))
         WHERE ScheduleID = @ScheduleID

        COMMIT TRANSACTION
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
        DECLARE @ERROR_MESSAGE VARCHAR(4000) = ERROR_MESSAGE();
        RAISERROR('%s. Script: edu.ExamScheduleBatch_Set', 16, 1, @ERROR_MESSAGE);
    END CATCH
END
GO

-- @ScheduleID NULL = every link (one call for a whole list page).
IF OBJECT_ID('edu.ExamScheduleBatch_List') IS NOT NULL DROP PROCEDURE edu.ExamScheduleBatch_List
GO
CREATE PROCEDURE [edu].[ExamScheduleBatch_List]
(
    @APIKey     VARCHAR(100),
    @ScheduleID VARCHAR(20) = NULL
)
AS
BEGIN
    SET NOCOUNT ON
    BEGIN TRY
        IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
        BEGIN
            ;THROW 50000, 'Invalid API Key', 1;
        END

        SELECT x.ScheduleID AS OwnerID, x.CourseScheduleID, CAST(NULL AS VARCHAR(20)) AS ModuleID,
               cs.ScheduleName AS BatchName, c.CourseTitle
        FROM edu.ExamScheduleBatch x
        JOIN edu.CourseSchedule cs ON cs.ScheduleID = x.CourseScheduleID
        LEFT JOIN edu.Course c ON c.CourseID = cs.CourseID
        WHERE @ScheduleID IS NULL OR x.ScheduleID = @ScheduleID
        ORDER BY x.ScheduleID, x.CreatedDate, cs.ScheduleName
    END TRY
    BEGIN CATCH
        DECLARE @ERROR_MESSAGE VARCHAR(4000) = ERROR_MESSAGE();
        RAISERROR('%s. Script: edu.ExamScheduleBatch_List', 16, 1, @ERROR_MESSAGE);
    END CATCH
END
GO

-- ---------- Assignment batches ----------
-- @BatchesJSON = [{"id":"CS0001","moduleId":"BM0003"}, ...]
IF OBJECT_ID('edu.ExamAssignmentBatch_Set') IS NOT NULL DROP PROCEDURE edu.ExamAssignmentBatch_Set
GO
CREATE PROCEDURE [edu].[ExamAssignmentBatch_Set]
(
    @APIKey       VARCHAR(100),
    @ExamID       VARCHAR(20),
    @BatchesJSON  NVARCHAR(MAX) = '[]'
)
AS
BEGIN
    SET NOCOUNT ON
    BEGIN TRY
        BEGIN TRANSACTION
        IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
        BEGIN
            ;THROW 50000, 'Invalid API Key', 1;
        END

        DELETE FROM edu.ExamAssignmentBatch WHERE ExamID = @ExamID

        ;WITH j AS (
            SELECT id, NULLIF(moduleId, '') AS moduleId,
                   ROW_NUMBER() OVER (PARTITION BY id ORDER BY (SELECT 0)) AS rn
            FROM OPENJSON(ISNULL(NULLIF(@BatchesJSON, ''), '[]'))
                 WITH (id VARCHAR(20) '$.id', moduleId VARCHAR(20) '$.moduleId')
        )
        INSERT INTO edu.ExamAssignmentBatch (ExamID, CourseScheduleID, ModuleID)
        SELECT @ExamID, j.id,
               -- only a module that really belongs to that batch
               (SELECT m.ModuleID FROM edu.BatchModule m WHERE m.ModuleID = j.moduleId AND m.ScheduleID = j.id)
        FROM j
        JOIN edu.CourseSchedule cs ON cs.ScheduleID = j.id
        WHERE j.rn = 1

        COMMIT TRANSACTION
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
        DECLARE @ERROR_MESSAGE VARCHAR(4000) = ERROR_MESSAGE();
        RAISERROR('%s. Script: edu.ExamAssignmentBatch_Set', 16, 1, @ERROR_MESSAGE);
    END CATCH
END
GO

IF OBJECT_ID('edu.ExamAssignmentBatch_List') IS NOT NULL DROP PROCEDURE edu.ExamAssignmentBatch_List
GO
CREATE PROCEDURE [edu].[ExamAssignmentBatch_List]
(
    @APIKey VARCHAR(100),
    @ExamID VARCHAR(20) = NULL
)
AS
BEGIN
    SET NOCOUNT ON
    BEGIN TRY
        IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
        BEGIN
            ;THROW 50000, 'Invalid API Key', 1;
        END

        SELECT x.ExamID AS OwnerID, x.CourseScheduleID, x.ModuleID,
               cs.ScheduleName AS BatchName, c.CourseTitle
        FROM edu.ExamAssignmentBatch x
        JOIN edu.CourseSchedule cs ON cs.ScheduleID = x.CourseScheduleID
        LEFT JOIN edu.Course c ON c.CourseID = cs.CourseID
        WHERE @ExamID IS NULL OR x.ExamID = @ExamID
        ORDER BY x.ExamID, x.CreatedDate, cs.ScheduleName
    END TRY
    BEGIN CATCH
        DECLARE @ERROR_MESSAGE VARCHAR(4000) = ERROR_MESSAGE();
        RAISERROR('%s. Script: edu.ExamAssignmentBatch_List', 16, 1, @ERROR_MESSAGE);
    END CATCH
END
GO

-- ---------- Picker data ----------
-- Every active student with each active batch they belong to (one row per
-- student+batch; BatchID NULL = in no batch). Same registration -> batch rule
-- as edu.ExamSchedule_BatchStudents.
IF OBJECT_ID('edu.Audience_Students') IS NOT NULL DROP PROCEDURE edu.Audience_Students
GO
CREATE PROCEDURE [edu].[Audience_Students]
(
    @APIKey VARCHAR(100)
)
AS
BEGIN
    SET NOCOUNT ON
    BEGIN TRY
        IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
        BEGIN
            ;THROW 50000, 'Invalid API Key', 1;
        END

        SELECT s.StudentID, u.FullName, u.Email, b.ScheduleID AS BatchID
        FROM mst.Student s
        JOIN usr.Users u ON u.UserID = s.UserID
        OUTER APPLY (
            SELECT DISTINCT cs.ScheduleID
            FROM mst.CourseRegistration r
            JOIN edu.CourseSchedule cs ON cs.CourseID = r.CourseID AND (r.ScheduleID IS NULL OR r.ScheduleID = cs.ScheduleID)
            WHERE r.StudentID = s.StudentID AND r.IsActive = 'A' AND cs.IsActive = 'A'
        ) b
        WHERE s.IsActive = 'A'
        ORDER BY u.FullName
    END TRY
    BEGIN CATCH
        DECLARE @ERROR_MESSAGE VARCHAR(4000) = ERROR_MESSAGE();
        RAISERROR('%s. Script: edu.Audience_Students', 16, 1, @ERROR_MESSAGE);
    END CATCH
END
GO

-- Every active module of every batch (module picker per batch).
IF OBJECT_ID('edu.BatchModule_ListAll') IS NOT NULL DROP PROCEDURE edu.BatchModule_ListAll
GO
CREATE PROCEDURE [edu].[BatchModule_ListAll]
(
    @APIKey VARCHAR(100)
)
AS
BEGIN
    SET NOCOUNT ON
    BEGIN TRY
        IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
        BEGIN
            ;THROW 50000, 'Invalid API Key', 1;
        END

        SELECT m.ModuleID, m.ScheduleID, m.ModuleName, m.ModuleDate, m.SortOrder
        FROM edu.BatchModule m
        WHERE m.IsActive = 'A'
        ORDER BY m.ScheduleID, m.SortOrder, m.ModuleName
    END TRY
    BEGIN CATCH
        DECLARE @ERROR_MESSAGE VARCHAR(4000) = ERROR_MESSAGE();
        RAISERROR('%s. Script: edu.BatchModule_ListAll', 16, 1, @ERROR_MESSAGE);
    END CATCH
END
GO

-- ---------- Who sees an exam sitting ----------
-- A student sees a sitting when it has chosen students and they are one of
-- them, or it has none and they are registered in one of its batches.
IF OBJECT_ID('edu.ExamScheduleSegment_ListForStudent') IS NOT NULL DROP PROCEDURE edu.ExamScheduleSegment_ListForStudent
GO
CREATE PROCEDURE [edu].[ExamScheduleSegment_ListForStudent]
(
    @APIKey    VARCHAR(100),
    @StudentID VARCHAR(20),
    @FromDate  DATE,
    @ToDate    DATE
)
AS
BEGIN
    SET NOCOUNT ON
    BEGIN TRY
        IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
        BEGIN
            ;THROW 50000, 'Invalid API Key', 1;
        END

        ;WITH myBatches AS (
            SELECT DISTINCT cs.ScheduleID, cs.ScheduleName
            FROM mst.CourseRegistration r
            JOIN edu.CourseSchedule cs ON cs.CourseID = r.CourseID AND (r.ScheduleID IS NULL OR cs.ScheduleID = r.ScheduleID)
            WHERE r.StudentID = @StudentID AND r.IsActive = 'A'
        ),
        mine AS (
            SELECT sch.ScheduleID
            FROM edu.ExamSchedule sch
            WHERE sch.IsActive = 'A'
              AND (
                    EXISTS (SELECT 1 FROM edu.ExamScheduleStudent x WHERE x.ScheduleID = sch.ScheduleID AND x.StudentID = @StudentID)
                 OR (NOT EXISTS (SELECT 1 FROM edu.ExamScheduleStudent x WHERE x.ScheduleID = sch.ScheduleID)
                     AND EXISTS (SELECT 1 FROM edu.ExamScheduleBatch b JOIN myBatches mb ON mb.ScheduleID = b.CourseScheduleID
                                 WHERE b.ScheduleID = sch.ScheduleID))
              )
        )
        SELECT seg.SegmentID,
               seg.ScheduleID,
               sch.ExamID,
               e.ExamTitle,
               sch.ScheduleName,
               mb.ScheduleID AS CourseScheduleID,
               ISNULL(mb.ScheduleName, '') AS BatchName,
               sch.Location,
               seg.StartDate,
               seg.EndDate,
               seg.DaysOfWeek,
               seg.StartTime,
               seg.EndTime,
               seg.ExceptionDates,
               seg.TimeOverrides,
               seg.MeetingLink,
               ISNULL(instr.InstructorNames, '') AS InstructorNames
        FROM mine
        JOIN edu.ExamSchedule sch ON sch.ScheduleID = mine.ScheduleID
        JOIN edu.Exam e ON e.ExamID = sch.ExamID
        JOIN edu.ExamScheduleSegment seg ON seg.ScheduleID = sch.ScheduleID
        -- the student's own batch among the sitting's batches (none = standalone)
        OUTER APPLY (
            SELECT TOP 1 mb.ScheduleID, mb.ScheduleName
            FROM edu.ExamScheduleBatch b JOIN myBatches mb ON mb.ScheduleID = b.CourseScheduleID
            WHERE b.ScheduleID = sch.ScheduleID
            ORDER BY mb.ScheduleName
        ) mb
        OUTER APPLY (
            SELECT STRING_AGG(u.FullName, ', ') AS InstructorNames
            FROM edu.ExamScheduleInstructor esi
            JOIN usr.Users u ON u.UserID = esi.UserID
            WHERE esi.ScheduleID = sch.ScheduleID
        ) instr
        WHERE seg.StartDate <= @ToDate
          AND seg.EndDate >= @FromDate
        ORDER BY seg.StartDate, seg.StartTime;
    END TRY
    BEGIN CATCH
        DECLARE @ERROR_MESSAGE VARCHAR(4000) = ERROR_MESSAGE();
        RAISERROR('%s. Script: edu.ExamScheduleSegment_ListForStudent', 16, 1, @ERROR_MESSAGE);
    END CATCH
END
GO
