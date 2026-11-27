namespace Moxzk.Desktop.Views;

internal sealed record ThinkingChoice(string Level)
{
    public override string ToString() => Level switch
    {
        "minimal" => "น้อยที่สุด",
        "low" => "ต่ำ",
        "medium" => "ปานกลาง",
        "high" => "สูง",
        "xhigh" => "สูงมาก",
        _ => "ตามโมเดล"
    };
}
