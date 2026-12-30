-- 0137: range-check written-answer marks.
-- edu.ExamAttemptAnswer_GradeWritten (last defined in 0054) saved any
-- @MarksAwarded, so a marker could post -50 or 9999 and publish an invalid
-- total. Same proc as 0054 plus: the question must belong to the attempt's
-- exam, and 0 <= marks <= ExamQuestion.Marks. Used by Admin ExamGrading,
-- Lecturer ExamReview and both online-assignment marking screens.
-- Re-runnable. Demo DB: apply as-is (no data).
--
-- No USE statement -- see Database/tools/apply-migrations.ps1 / ENVIRONMENTS.md.

IF OBJECT_ID('edu.ExamAttemptAnswer_GradeWritten') IS NOT NULL
    DROP PROCEDURE edu.ExamAttemptAnswer_GradeWritten
GO
CREATE PROCEDURE [edu].[ExamAttemptAnswer_GradeWritten]
(
    @APIKey varchar(100),
    @AttemptID varchar(20),
    @QuestionID varchar(20),
    @MarksAwarded decimal(8,2)
)
AS
BEGIN
    SET NOCOUNT ON
    BEGIN TRY
        IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
        BEGIN
            ;THROW 50000, 'Invalid API Key', 1;
        END

        IF NOT EXISTS (SELECT 1 FROM edu.ExamAttemptAnswer WHERE AttemptID = @AttemptID AND QuestionID = @QuestionID)
        BEGIN
            ;THROW 50000, 'Answer row not found', 1;
        END

        -- 0137: marks must be within 0..the question's own marks, so a crafted
        -- request can't publish a negative or above-maximum total.
        DECLARE @MaxMarks decimal(8,2)
        SELECT @MaxMarks = q.Marks
        FROM edu.ExamAttempt att
        JOIN edu.ExamQuestion q ON q.ExamID = att.ExamID AND q.QuestionID = @QuestionID
        WHERE att.AttemptID = @AttemptID

        IF @MaxMarks IS NULL
        BEGIN
            ;THROW 50000, 'This question is not part of this attempt''s exam', 1;
        END

        IF @MarksAwarded < 0 OR @MarksAwarded > @MaxMarks
        BEGIN
            ;THROW 50000, 'Marks must be between 0 and the question''s maximum marks', 1;
        END

        IF EXISTS (SELECT 1 FROM edu.ExamAttempt WHERE AttemptID = @AttemptID AND IsFullyGraded = 1)
        BEGIN
            ;THROW 50000, 'This attempt is already fully graded -- reject it first to re-grade', 1;
        END

        BEGIN TRANSACTION

        -- IsCorrect left NULL for Written answers: correctness is not binary for free-text,
        -- only a numeric mark is meaningful, so IsCorrect is intentionally not derived here.
        UPDATE edu.ExamAttemptAnswer
        SET MarksAwarded = @MarksAwarded
        WHERE AttemptID = @AttemptID AND QuestionID = @QuestionID

        -- Driven from ExamQuestion (not ExamAttemptAnswer) so an unanswered Written question still counts as ungraded
        DECLARE @UngradedWritten int
        SELECT @UngradedWritten = COUNT(*)
        FROM edu.ExamQuestion q
        JOIN edu.ExamAttempt att ON att.ExamID = q.ExamID
        LEFT JOIN edu.ExamAttemptAnswer aa ON aa.AttemptID = att.AttemptID AND aa.QuestionID = q.QuestionID
        WHERE att.AttemptID = @AttemptID
          AND q.QuestionType = 'Written'
          AND q.IsActive = 'A'
          AND aa.MarksAwarded IS NULL

        IF @UngradedWritten = 0
        BEGIN
            DECLARE @Total decimal(8,2)
            SELECT @Total = SUM(MarksAwarded) FROM edu.ExamAttemptAnswer WHERE AttemptID = @AttemptID AND MarksAwarded IS NOT NULL

            UPDATE edu.ExamAttempt
            SET TotalMarksAwarded = @Total, IsFullyGraded = 1, UpdatedDate = GETDATE()
            WHERE AttemptID = @AttemptID
        END

        COMMIT TRANSACTION
    END TRY
    BEGIN CATCH
        DECLARE @ERROR_MESSAGE VARCHAR(4000) = ERROR_MESSAGE();
        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
        RAISERROR('%s. Script: edu.ExamAttemptAnswer_GradeWritten', 16, 1, @ERROR_MESSAGE);
    END CATCH
END
GO
