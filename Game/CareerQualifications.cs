using Tarian.Companion;

namespace SE2TARIAN.Game;

internal static class CareerQualifications
{
    internal static QualificationView[] Read(TrainingState? state) => SkillTree.Jobs.Select(job =>
        new QualificationView(job.Name, SkillTree.Find(job.Skill)?.Name ?? job.Skill,
            state?.Levels.GetValueOrDefault(job.Skill) ?? 0, job.Level, job.Work)).ToArray();
}
