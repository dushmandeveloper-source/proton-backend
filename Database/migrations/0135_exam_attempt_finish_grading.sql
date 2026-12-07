-- 0135: admin "Finish grading" for exam attempts stuck in the grading queue.
-- An attempt only becomes IsFullyGraded when every active Written question
-- has a mark, but a question the student left blank has no answer row, so
-- nothing can ever mark it -- the attempt can never reach review/release.
-- Seen live 2026-12-07: attempts with no answers saved at all, and one whose
-- exam's questions were deactivated after it was taken.
-- This proc closes grading: blank/unanswered questions count as 0, the total
-- is the sum of marks awarded. It refuses while any written answer the
-- student actually typed is still unmarked (that must be marked first).
-- Re-runnable. Demo DB: apply as-is.
--
-- No USE statement -- see Database/tools/apply-migrations.ps1 / ENVIRONMENTS.md.

IF OBJECT_ID('edu.ExamAttempt_FinishGrading') IS NOT NULL DROP PROCEDURE edu.ExamAttempt_FinishGrading
GO
CREATE PROCEDURE [edu].[ExamAttempt_FinishGrading]
(
    @APIKey    VARCHAR(100),
    @AttemptID VARCHAR(20),
    @LogUserID VARCHAR(20) = '',
    @RetValue  VARCHAR(50) = '' OUT
)
AS
BEGIN
    SET NOCOUNT ON
    BEGIN TRY
        BEGIN TRANSACTION

        IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A')
            THROW 50000, 'Invalid API Key', 1;

        DECLARE @Status VARCHAR(20), @IsFullyGraded BIT
        SELECT @Status = Status, @IsFullyGraded = IsFullyGraded
        FROM edu.ExamAttempt WITH (UPDLOCK, HOLDLOCK) WHERE AttemptID = @AttemptID

        IF @Status IS NULL
            THROW 50000, 'Attempt not found', 1;
        IF @Status NOT IN ('Submitted', 'Expired', 'Terminated')
            THROW 50000, 'The attempt has not been submitted yet', 1;
        IF @IsFullyGraded = 1
            THROW 50000, 'This attempt is already fully graded', 1;

        IF EXISTS (SELECT 1 FROM edu.ExamAttemptAnswer
                   WHERE AttemptID = @AttemptID AND MarksAwarded IS NULL
                     AND ISNULL(WrittenAnswerText, '') <> '')
            THROW 50000, 'Mark every written answer first', 1;

        -- Blank answers (no option chosen / no text) -> 0
        UPDATE edu.ExamAttemptAnswer SET MarksAwarded = 0
        WHERE AttemptID = @AttemptID AND MarksAwarded IS NULL

        DECLARE @Total DECIMAL(8,2) = ISNULL((SELECT SUM(MarksAwarded) FROM edu.ExamAttemptAnswer WHERE AttemptID = @AttemptID), 0)

        UPDATE edu.ExamAttempt
        SET TotalMarksAwarded = @Total, IsFullyGraded = 1, UpdatedDate = GETDATE()
        WHERE AttemptID = @AttemptID

        SET @RetValue = CAST(@Total AS VARCHAR(50))
        COMMIT TRANSACTION
    END TRY
    BEGIN CATCH
        DECLARE @ERROR_MESSAGE VARCHAR(4000) = ERROR_MESSAGE();
        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
        RAISERROR('%s. Script: edu.ExamAttempt_FinishGrading', 16, 1, @ERROR_MESSAGE);
    END CATCH
END
GO
