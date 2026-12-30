namespace Yaat.Client.Services;

/// <param name="NotGraded">
/// The student had traffic and issued no command, so the session has no grade: <c>Grade</c> is then "N/A" and
/// <c>Score</c> means nothing. Defaults to false for a peer whose build does not know it.
/// </param>
public record SessionReportDto(
    bool SoloTrainingMode,
    double ScenarioElapsedSeconds,
    int Score,
    string Grade,
    List<SoloTrainingScoreBucketDto> ScoreBuckets,
    List<SoloTrainingEventDto> ActiveEvents,
    List<SoloTrainingEventDto> Timeline,
    List<string> CoachingNotes,
    ApproachReportDto ApproachReport,
    List<AircraftDebriefDto> AircraftDebriefs,
    bool NotGraded = false
);
