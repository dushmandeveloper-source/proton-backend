-- 0132: website banner / festival schedules (syst.SiteBanner StartsAt/EndsAt)
-- are typed in the admin as Sri Lanka wall-clock time, but SiteBanner_List
-- compared them with GETDATE() -- the hosting server's US clock, ~10.5 h
-- behind. A festival set to start "Dec 4, 9:59 AM" didn't show until the
-- evening. Now compares with Sri Lanka time. Signature unchanged.

IF OBJECT_ID('syst.SiteBanner_List') IS NOT NULL DROP PROCEDURE syst.SiteBanner_List
GO
-- @PublicOnly = 1: only active rows inside their schedule window (public site).
CREATE PROCEDURE [syst].[SiteBanner_List] (@APIKey VARCHAR(100), @Placement VARCHAR(20) = '', @PublicOnly BIT = 0)
AS
BEGIN
    SET NOCOUNT ON
    -- Schedules are entered in Sri Lanka time (UTC+5:30, no DST); GETDATE() is the host's US clock.
    DECLARE @Now DATETIME = DATEADD(MINUTE, 330, GETUTCDATE())
    BEGIN TRY
        IF NOT EXISTS (SELECT 1 FROM syst.APIKey WHERE KeyValue = @APIKey AND ActiveStatus = 'A') BEGIN ;THROW 50000, 'Invalid API Key', 1; END
        SELECT BannerID, Placement, Title, TitleChinese, Subtitle, SubtitleChinese, ImageURL, LinkURL, SortOrder, StartsAt, EndsAt, IsActive, CreatedDate, UpdatedDate
        FROM syst.SiteBanner
        WHERE (ISNULL(@Placement, '') = '' OR Placement = @Placement)
          AND (@PublicOnly = 0 OR (IsActive = 'A'
                                   AND (StartsAt IS NULL OR StartsAt <= @Now)
                                   AND (EndsAt IS NULL OR EndsAt > @Now)))
        ORDER BY Placement, SortOrder, BannerID
    END TRY
    BEGIN CATCH
        DECLARE @ERROR_MESSAGE VARCHAR(4000) = ERROR_MESSAGE(); RAISERROR('%s. Script: syst.SiteBanner_List', 16, 1, @ERROR_MESSAGE);
    END CATCH
END
GO

