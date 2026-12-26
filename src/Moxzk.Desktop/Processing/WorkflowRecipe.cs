namespace Moxzk.Desktop.Processing;

public enum StepPolicy { Skip, Review, Automatic }
public enum WorkflowStep { Detect, Read, Translate, Clean, Fit }
public enum ReadingEngine { Local = 0, Google = 1, OneOcr = 2, Japanese = 3, Chinese = 4, English = 5 }
// Retain the saved numeric values. Only value 2 previously authorized sending a full page.
public enum ImageInputMode { None = 0, Crops = 1, Page = 2 }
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
    internal WorkflowRecipe ForSingleStep(WorkflowStep step, bool forceLocalReader = false) => this with
    {
        Detect = step == WorkflowStep.Detect ? StepPolicy.Automatic : StepPolicy.Skip,
        Read = step == WorkflowStep.Read ? StepPolicy.Automatic : StepPolicy.Skip,
        Translate = step == WorkflowStep.Translate ? StepPolicy.Automatic : StepPolicy.Skip,
        Clean = step == WorkflowStep.Clean ? StepPolicy.Automatic : StepPolicy.Skip,
        Fit = step == WorkflowStep.Fit ? StepPolicy.Automatic : StepPolicy.Skip,
        Reader = forceLocalReader && Reader == ReadingEngine.Google ? ReadingEngine.Local : Reader
    };
    public void Validate(bool requireWork = false)
    {
        if (Enum.GetValues<WorkflowStep>().Any(s => !Enum.IsDefined(Policy(s))) ||
            !Enum.IsDefined(Reader) || !Enum.IsDefined(Images) || !Enum.IsDefined(Traversal) ||
            requireWork && Enum.GetValues<WorkflowStep>().All(s => Policy(s) == StepPolicy.Skip))
            throw new InvalidDataException("เลือกขั้นตอนและนโยบายการทำงานให้ถูกต้อง");
    }
    public static WorkflowRecipe DetectOnly => new() { Detect = StepPolicy.Review, Read = StepPolicy.Skip, Translate = StepPolicy.Skip, Clean = StepPolicy.Skip, Fit = StepPolicy.Skip };
    public static WorkflowRecipe ReadOnly => new() { Detect = StepPolicy.Skip, Read = StepPolicy.Review, Translate = StepPolicy.Skip, Clean = StepPolicy.Skip, Fit = StepPolicy.Skip };
    public static WorkflowRecipe TranslateOnly => new() { Detect = StepPolicy.Skip, Read = StepPolicy.Skip, Clean = StepPolicy.Skip };
    public static WorkflowRecipe FullAutomatic => new() { Detect = StepPolicy.Automatic, Read = StepPolicy.Automatic, Clean = StepPolicy.Automatic };
}
