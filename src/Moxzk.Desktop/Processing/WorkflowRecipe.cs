namespace Moxzk.Desktop.Processing;

public enum StepPolicy { Skip, Review, Automatic }
public enum WorkflowStep { Detect, Read, Translate, Clean, Fit }
public enum ReadingEngine { Local, Google }
public enum ImageInputMode { None, Crops, CropsAndPage }
public enum WorkflowTraversal { ByStage, ByPage }

public sealed record WorkflowRecipe
{
    public StepPolicy Detect { get; init; } = StepPolicy.Automatic;
    public StepPolicy Read { get; init; } = StepPolicy.Automatic;
    public StepPolicy Translate { get; init; } = StepPolicy.Automatic;
    public StepPolicy Clean { get; init; } = StepPolicy.Automatic;
    public StepPolicy Fit { get; init; } = StepPolicy.Automatic;
    public ReadingEngine Reader { get; init; } = ReadingEngine.Local;
    public bool ReadOverview { get; init; }
    public ImageInputMode Images { get; init; }
    public WorkflowTraversal Traversal { get; init; }

    public StepPolicy Policy(WorkflowStep step) => step switch
    { WorkflowStep.Detect => Detect, WorkflowStep.Read => Read, WorkflowStep.Translate => Translate,
        WorkflowStep.Clean => Clean, _ => Fit };
    public void Validate(bool requireWork = false)
    {
        if (Enum.GetValues<WorkflowStep>().Any(s => !Enum.IsDefined(Policy(s))) ||
            !Enum.IsDefined(Reader) || !Enum.IsDefined(Images) || !Enum.IsDefined(Traversal) ||
            requireWork && Enum.GetValues<WorkflowStep>().All(s => Policy(s) == StepPolicy.Skip))
            throw new InvalidDataException("เลือกขั้นตอนและนโยบายการทำงานให้ถูกต้อง / Select workflow steps.");
    }
    public static WorkflowRecipe DetectOnly => new() { Detect = StepPolicy.Review, Read = StepPolicy.Skip, Translate = StepPolicy.Skip, Clean = StepPolicy.Skip, Fit = StepPolicy.Skip };
    public static WorkflowRecipe ReadOnly => new() { Detect = StepPolicy.Skip, Read = StepPolicy.Review, Translate = StepPolicy.Skip, Clean = StepPolicy.Skip, Fit = StepPolicy.Skip };
    public static WorkflowRecipe TranslateOnly => new() { Detect = StepPolicy.Skip, Read = StepPolicy.Skip, Clean = StepPolicy.Skip };
    public static WorkflowRecipe FullAutomatic => new() { Detect = StepPolicy.Automatic, Read = StepPolicy.Automatic, Clean = StepPolicy.Automatic };
}
