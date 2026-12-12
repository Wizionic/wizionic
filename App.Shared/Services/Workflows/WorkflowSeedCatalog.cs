using App.Core.Workflows;

namespace App.Shared.Services.Workflows;

public static class WorkflowSeedCatalog
{
    public static IReadOnlyList<WorkflowRecord> CreateSamples(string? preferredModel)
    {
        var model = string.IsNullOrWhiteSpace(preferredModel)
            ? "lemonade/Qwen3.5-4B-GGUF"
            : preferredModel.Trim();

        return new[]
        {
            Make(new WorkflowDocument
            {
                Id = "nightly-inspiration",
                Name = "Nightly inspiration",
                Enabled = false,
                Trigger = new WorkflowTrigger { Type = "cron", Expression = "0 21 * * *" },
                Orchestrator = new WorkflowOrchestration
                {
                    Strategy = "fallback_chain",
                    PreferredModel = model,
                    FallbackModel = model
                },
                ExecuteSkill = new WorkflowExecuteSkill
                {
                    Id = "positive-inspiration-image",
                    UserMessage = "Nightly scheduled inspiration run"
                },
                Calendar = new WorkflowCalendarProjection
                {
                    Project = true,
                    Title = "Nightly inspiration",
                    Color = "#7c3aed"
                }
            }),
            Make(new WorkflowDocument
            {
                Id = "weekday-focus-plan",
                Name = "Weekday morning plan",
                Enabled = false,
                Trigger = new WorkflowTrigger { Type = "cron", Expression = "30 8 * * 1-5" },
                Orchestrator = new WorkflowOrchestration
                {
                    Strategy = "fallback_chain",
                    PreferredModel = model
                },
                ExecuteSkill = new WorkflowExecuteSkill
                {
                    Id = "weekly-planning-block",
                    UserMessage = "Weekday morning planning"
                },
                Calendar = new WorkflowCalendarProjection
                {
                    Project = true,
                    Title = "Weekday morning plan"
                }
            }),
            Make(new WorkflowDocument
            {
                Id = "morning-routine",
                Name = "Morning routine",
                Enabled = false,
                Trigger = new WorkflowTrigger { Type = "manual" },
                Orchestrator = new WorkflowOrchestration
                {
                    Strategy = "fallback_chain",
                    PreferredModel = model,
                    FallbackModel = model
                },
                Steps =
                [
                    new WorkflowStep
                    {
                        SkillId = "weekly-planning-block",
                        UserMessage = "Plan the day."
                    },
                    new WorkflowStep
                    {
                        SkillId = "positive-inspiration-image",
                        UserMessage = "Create an uplifting image for the plan.",
                        UsePreviousResult = true
                    }
                ],
                Calendar = new WorkflowCalendarProjection
                {
                    Project = false,
                    Title = "Morning routine",
                    Color = "#2563eb"
                }
            }),
            Make(new WorkflowDocument
            {
                Id = "image-to-3d",
                Name = "Image to 3D model",
                Enabled = false,
                Trigger = new WorkflowTrigger { Type = "manual" },
                Orchestrator = new WorkflowOrchestration
                {
                    Strategy = "fallback_chain",
                    PreferredModel = model,
                    FallbackModel = model
                },
                Steps =
                [
                    new WorkflowStep
                    {
                        SkillId = "create-concept-image",
                        UserMessage = "Create a single centered product concept on a plain background."
                    },
                    new WorkflowStep
                    {
                        SkillId = "make-it-3d",
                        UserMessage = "Turn the concept image into a 3D model.",
                        UsePreviousResult = true
                    }
                ],
                Calendar = new WorkflowCalendarProjection
                {
                    Project = false,
                    Title = "Image to 3D model",
                    Color = "#0f766e"
                }
            }),
            Make(new WorkflowDocument
            {
                Id = "daily-notes-calendar-backup",
                Name = "Daily notes & calendar backup",
                Enabled = false,
                Trigger = new WorkflowTrigger { Type = "cron", Expression = "0 2 * * *" },
                Orchestrator = new WorkflowOrchestration
                {
                    Strategy = "fallback_chain",
                    PreferredModel = model
                },
                ExecuteSkill = new WorkflowExecuteSkill
                {
                    Id = "backup-notes-calendar",
                    UserMessage = "Create the scheduled notes and calendar backup."
                },
                Calendar = new WorkflowCalendarProjection
                {
                    Project = true,
                    Title = "Daily notes & calendar backup",
                    Color = "#0f766e"
                }
            })
        };
    }

    private static WorkflowRecord Make(WorkflowDocument doc) => new()
    {
        Id = doc.Id,
        Name = doc.Name,
        Yaml = WorkflowMarkdown.Serialize(doc),
        Enabled = doc.Enabled,
        UpdatedAtUtc = DateTimeOffset.UtcNow
    };
}
